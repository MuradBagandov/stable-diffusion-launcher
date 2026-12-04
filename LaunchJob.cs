using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal sealed class LaunchJob : IDisposable
{
    private const uint CreateSuspended = 0x00000004;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateNoWindow = 0x08000000;
    private const int UseStandardHandles = 0x0100;
    private const uint JobQuery = 0x0004;
    private const uint QueryProcess = 0x0400;
    private const uint Synchronize = 0x00100000;
    private const uint Terminate = 0x0001;
    private const uint Cancelled = 1223;

    private readonly SafeFileHandle handle;
    private readonly Dictionary<int, SafeFileHandle> protectedProcesses = new Dictionary<int, SafeFileHandle>();
    internal readonly Guid Id;

    private LaunchJob(Guid id, SafeFileHandle handle)
    {
        Id = id;
        this.handle = handle;
    }

    private static string Name(Guid id)
    {
        return @"Local\StableDiffusionLauncher-" + id.ToString("N");
    }

    internal static LaunchJob Create(Guid id)
    {
        SafeFileHandle handle = CreateJobObject(IntPtr.Zero, Name(id));
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }
        return new LaunchJob(id, handle);
    }

    internal static LaunchJob Open(Guid id)
    {
        SafeFileHandle handle = OpenJobObject(JobQuery, false, Name(id));
        if (!handle.IsInvalid) return new LaunchJob(id, handle);
        handle.Dispose();
        return null;
    }

    internal bool Contains(Process process)
    {
        bool member;
        if (!IsProcessInJob(process.Handle, handle, out member))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return member;
    }

    internal int[] ProcessIds()
    {
        int capacity = 16;
        while (true)
        {
            int length = checked(8 + capacity * IntPtr.Size);
            IntPtr buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (QueryJobProcessIds(handle, 3, buffer, length, IntPtr.Zero))
                {
                    int count = Marshal.ReadInt32(buffer, 4);
                    var ids = new int[count];
                    for (int i = 0; i < count; i++)
                        ids[i] = Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size).ToInt32();
                    return ids;
                }
                int error = Marshal.GetLastWin32Error();
                if (error != 234) throw new Win32Exception(error);
                capacity = Math.Max(checked(capacity * 2), Marshal.ReadInt32(buffer));
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    internal Process Start(ProcessStartInfo start, IntPtr input, IntPtr output)
    {
        string environment = string.Concat(start.EnvironmentVariables.Cast<DictionaryEntry>()
            .OrderBy(item => (string)item.Key, StringComparer.OrdinalIgnoreCase)
            .Select(item => item.Key + "=" + item.Value + "\0")) + "\0";
        var commandLine = new StringBuilder("\"" + start.FileName + "\" " + start.Arguments);
        var startup = new StartupInfo
        {
            Size = Marshal.SizeOf(typeof(StartupInfo)), Flags = UseStandardHandles,
            Input = input, Output = output, Error = output
        };
        ProcessInfo info;
        IntPtr nativeEnvironment = Marshal.StringToHGlobalUni(environment);
        try
        {
            // The first BAT instruction runs only after its process has joined the job.
            if (!CreateProcess(start.FileName, commandLine, IntPtr.Zero, IntPtr.Zero, true,
                CreateSuspended | CreateUnicodeEnvironment | CreateNoWindow, nativeEnvironment,
                start.WorkingDirectory, ref startup, out info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.FreeHGlobal(nativeEnvironment); }

        Process process = null;
        bool started = false;
        try
        {
            if (!AssignProcessToJobObject(handle, info.Process))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            process = Process.GetProcessById(info.ProcessId);
            if (process.Handle == IntPtr.Zero) throw new InvalidOperationException("Не удалось открыть процесс BAT.");
            if (ResumeThread(info.Thread) == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
            started = true;
            return process;
        }
        finally
        {
            if (!started)
            {
                TerminateProcess(info.Process, Cancelled);
                process?.Dispose();
            }
            CloseHandle(info.Thread);
            CloseHandle(info.Process);
        }
    }

    internal int[] WebUiProcessIds(bool required = false)
    {
        int[] ids = ProcessIds();
        if (ids.Length == 0) return ids;
        int[] running = ids.Where(IsAlive).ToArray();
        int[] webUi = SessionProcessTree.Read(required).WebUiProcesses(running, protectedProcesses.Keys).ToArray();
        foreach (int id in running.Except(webUi))
        {
            if (protectedProcesses.ContainsKey(id)) continue;
            // Keep the process identity so children remain protected after their browser parent exits.
            SafeFileHandle process = OpenProcess(QueryProcess, false, id);
            if (IsMember(process)) protectedProcesses.Add(id, process);
            else process.Dispose();
        }
        return webUi;
    }

    private static bool IsAlive(int id)
    {
        using (SafeFileHandle process = OpenProcess(Synchronize, false, id))
        {
            // Some job implementations still list an exited process while a caller holds its handle.
            const int invalidParameter = 87;
            if (process.IsInvalid) return Marshal.GetLastWin32Error() != invalidParameter;
            return WaitForSingleObject(process, 0) != 0;
        }
    }

    internal void Stop()
    {
        var wait = Stopwatch.StartNew();
        while (true)
        {
            int[] ids = WebUiProcessIds(true);
            if (ids.Length == 0) return;
            if (wait.ElapsedMilliseconds >= 7000)
                throw new InvalidOperationException("Не удалось подтвердить остановку процессов Stable Diffusion.");
            foreach (int id in ids)
            {
                using (SafeFileHandle process = OpenProcess(QueryProcess | Terminate, false, id))
                    if (IsMember(process)) TerminateMember(process, Cancelled);
            }
            Thread.Sleep(80);
        }
    }

    private bool IsMember(SafeFileHandle process)
    {
        return !process.IsInvalid && IsProcessHandleInJob(process, handle, out bool member) && member;
    }

    public void Dispose()
    {
        foreach (SafeFileHandle process in protectedProcesses.Values) process.Dispose();
        handle.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        internal int Size;
        internal IntPtr Reserved, Desktop, Title;
        internal int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        internal short ShowWindow, ReservedSize;
        internal IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        internal IntPtr Process, Thread;
        internal int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);

    [DllImport("kernel32.dll", EntryPoint = "OpenJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenJobObject(uint access, bool inherit, string name);

    [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)]
    private static extern bool QueryJobProcessIds(SafeFileHandle job, int kind, IntPtr information,
        int length, IntPtr returnedLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(IntPtr process, SafeFileHandle job, out bool member);

    [DllImport("kernel32.dll", EntryPoint = "IsProcessInJob", SetLastError = true)]
    private static extern bool IsProcessHandleInJob(SafeFileHandle process, SafeFileHandle job, out bool member);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", EntryPoint = "TerminateProcess", SetLastError = true)]
    private static extern bool TerminateMember(SafeFileHandle process, uint exitCode);

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string workingDirectory,
        ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);
}
