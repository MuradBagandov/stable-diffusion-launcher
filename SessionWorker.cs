using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal sealed class SessionFiles
{
    internal static readonly string Root = Path.Combine(Path.GetDirectoryName(LauncherState.Location), "sessions");
    private static readonly HashSet<string> MetadataNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "launch.log", "request.txt", "worker.txt", "result.txt", "stop", "selective-stop",
        "address.txt", "closed", "close-on-stop", "details.json", "ready.txt"
    };
    internal readonly Guid Id;
    internal readonly string DirectoryPath;

    internal SessionFiles(Guid id)
    {
        Id = id;
        DirectoryPath = Path.Combine(Root, id.ToString("N"));
    }

    internal string FilePath(string name) { return Path.Combine(DirectoryPath, name); }
    internal string Log { get { return FilePath("launch.log"); } }
    internal string Request { get { return FilePath("request.txt"); } }
    internal string Worker { get { return FilePath("worker.txt"); } }
    internal string Result { get { return FilePath("result.txt"); } }
    internal string StopRequest { get { return FilePath("stop"); } }
    internal string SelectiveStop { get { return FilePath("selective-stop"); } }
    internal string Address { get { return FilePath("address.txt"); } }
    internal string Closed { get { return FilePath("closed"); } }
    internal string CloseOnStop { get { return FilePath("close-on-stop"); } }
    internal string Details { get { return FilePath("details.json"); } }
    internal string Ready { get { return FilePath("ready.txt"); } }
    internal string WorkerMutex { get { return @"Local\StableDiffusionLauncher-worker-" + Id.ToString("N"); } }

    internal static IEnumerable<SessionFiles> Existing()
    {
        if (!Directory.Exists(Root) || (File.GetAttributes(Root) & FileAttributes.ReparsePoint) != 0) yield break;
        foreach (string directory in Directory.GetDirectories(Root).OrderBy(Directory.GetCreationTimeUtc))
            if (Guid.TryParseExact(Path.GetFileName(directory), "N", out Guid id) &&
                (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0) yield return new SessionFiles(id);
    }

    internal bool TryCleanup(bool finished)
    {
        try
        {
            if (!Directory.Exists(DirectoryPath)) return true;
            if ((File.GetAttributes(Root) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(DirectoryPath) & FileAttributes.ReparsePoint) != 0) return false;
            if (!finished && !File.Exists(Result) && !File.Exists(Closed))
            {
                if (File.Exists(Request) || Directory.GetLastWriteTimeUtc(DirectoryPath) > DateTime.UtcNow.AddSeconds(-30)) return false;
                if (!File.Exists(Details) && Directory.EnumerateFileSystemEntries(DirectoryPath).Any()) return false;
            }
            if (Mutex.TryOpenExisting(WorkerMutex, out Mutex running))
            {
                running.Dispose();
                return false;
            }
            using (Process worker = File.Exists(Worker) ? SessionWorker.FindProcess(File.ReadAllLines(Worker)) : null)
                if (worker != null) return false;
            using (LaunchJob job = LaunchJob.Open(Id))
                if (job != null && job.WebUiProcessIds().Length != 0) return false;

            LaunchComparison.RememberSuccessful(this);
            foreach (string path in Directory.GetFiles(DirectoryPath))
            {
                if (path == Result || path == Closed) continue;
                if (IsManagedFile(path)) File.Delete(path);
            }
            string[] remaining = Directory.GetFileSystemEntries(DirectoryPath);
            if (remaining.Any(path => path != Result && path != Closed && IsManagedFile(path))) return false;
            File.Delete(Result);
            File.Delete(Closed);
            if (remaining.All(path => path == Result || path == Closed)) Directory.Delete(DirectoryPath);
            return true;
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
            exception is Win32Exception || exception is System.Security.SecurityException) { return false; }
    }

    private static bool IsManagedFile(string path)
    {
        string name = Path.GetFileName(path);
        if (MetadataNames.Contains(name)) return true;
        const int temporarySuffixLength = 37;
        int suffix = name.Length - temporarySuffixLength;
        return suffix > 0 && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
            name[suffix] == '.' && Guid.TryParseExact(name.Substring(suffix + 1, 32), "N", out _) &&
            MetadataNames.Contains(name.Substring(0, suffix));
    }

    internal string BatchCopy(string source)
    {
        return Path.Combine(Path.GetDirectoryName(source), "sd-launcher-" + Id.ToString("N") + ".bat");
    }

    internal static void Write(string path, string value)
    {
        AtomicFile.Write(path, new UTF8Encoding(false).GetBytes(value));
    }
}

internal static class SessionWorker
{
    private static readonly string CurrentWorker = Path.Combine(SessionFiles.Root,
        "worker-" + Assembly.GetExecutingAssembly().GetName().Version + ".exe");

    internal static void PruneOldCopies()
    {
        try
        {
            if (!Directory.Exists(SessionFiles.Root) || (File.GetAttributes(SessionFiles.Root) & FileAttributes.ReparsePoint) != 0 ||
                Directory.EnumerateDirectories(SessionFiles.Root).Any(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _))) return;
            foreach (string file in Directory.GetFiles(SessionFiles.Root, "worker-*.exe"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!string.Equals(Path.GetExtension(file), ".exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(file, CurrentWorker, StringComparison.OrdinalIgnoreCase) ||
                    !Version.TryParse(name.Substring("worker-".Length), out _)) continue;
                try { File.Delete(file); }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { }
            }
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { }
    }

    internal static Process Start(SessionFiles files)
    {
        // A running worker must not keep the user's launcher EXE locked when they replace it with an update.
        if (!File.Exists(CurrentWorker))
            AtomicFile.Write(CurrentWorker, File.ReadAllBytes(Assembly.GetExecutingAssembly().Location));

        return Process.Start(new ProcessStartInfo(CurrentWorker, "--session-worker " + files.Id.ToString("N"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = files.DirectoryPath
        });
    }

    internal static void Run(Guid id)
    {
        var files = new SessionFiles(id);
        bool firstWorker;
        using (var mutex = new Mutex(true, files.WorkerMutex, out firstWorker))
            if (firstWorker) RunSession(files);
    }

    private static void RunSession(SessionFiles files)
    {
        string copy = null;
        try
        {
            string batch = File.ReadAllLines(files.Request)[0];
            if (!string.Equals(Path.GetFileName(batch), BatchFile.Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Путь к BAT для сеанса недействителен.");
            copy = files.BatchCopy(batch);
            using (Process self = Process.GetCurrentProcess())
                SessionFiles.Write(files.Worker, self.Id.ToString(CultureInfo.InvariantCulture) + "\n" +
                    self.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));

            if (File.Exists(files.StopRequest))
            {
                SessionFiles.Write(files.Result, "stopped");
                return;
            }

            // The worker retains the job handle while WebUI runs, even if the launcher closes.
            using (var job = LaunchJob.Create(files.Id))
            {
                try
                {
                    // Children inherit the pipe rather than the log file, so an open browser cannot retain the log.
                    using (var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable, 64 * 1024))
                    using (var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable))
                    using (var log = new FileStream(files.Log, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    using (Process root = BatchFile.Launch(copy, job, input.ClientSafePipeHandle.DangerousGetHandle(),
                        output.ClientSafePipeHandle.DangerousGetHandle()))
                    {
                        input.DisposeLocalCopyOfClientHandle();
                        output.DisposeLocalCopyOfClientHandle();
                        var buffer = new byte[64 * 1024];
                        var journal = new SessionLogWriter(log, Encoding.GetEncoding(BatchFile.OemCodePage()));
                        bool stopped = false;
                        while (true)
                        {
                            if (File.Exists(files.StopRequest))
                            {
                                job.Stop();
                                stopped = true;
                                break;
                            }
                            if (job.WebUiProcessIds().Length == 0) break;
                            for (int i = 0; i < 4 && !File.Exists(files.StopRequest); i++)
                            {
                                DrainLog(output, journal, buffer);
                                journal.Flush();
                                Thread.Sleep(125);
                            }
                        }
                        root.WaitForExit();
                        DrainLog(output, journal, buffer);
                        journal.Flush(finished: true);
                        SessionFiles.Write(files.Result, stopped ? "stopped" : root.ExitCode.ToString(CultureInfo.InvariantCulture));
                    }
                }
                catch
                {
                    job.Stop();
                    throw;
                }
            }
        }
        catch (Exception exception)
        {
            try { SessionFiles.Write(files.Result, "error\n" + exception.Message); }
            catch (Exception) { }
        }
        finally
        {
            if (copy != null)
            {
                try { File.Delete(copy); }
                catch (Exception) { }
            }
        }
    }

    private static void DrainLog(AnonymousPipeServerStream output, SessionLogWriter log, byte[] buffer)
    {
        int remaining = 1024 * 1024;
        // A browser may still hold the pipe's writer after the BAT exits. Read available bytes without waiting for EOF.
        while (remaining > 0)
        {
            if (!PeekNamedPipe(output.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out uint available, IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 109 || error == 233) break;
                throw new Win32Exception(error);
            }
            if (available == 0) break;
            int count = output.Read(buffer, 0, (int)Math.Min(available, Math.Min(buffer.Length, remaining)));
            if (count == 0) break;
            log.Write(buffer, count);
            remaining -= count;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PeekNamedPipe(SafePipeHandle pipe, IntPtr buffer, uint size, IntPtr read,
        out uint available, IntPtr remaining);

    internal static void StopPrevious(SessionFiles files)
    {
        var wait = Stopwatch.StartNew();
        while (!File.Exists(files.Worker) && !File.Exists(files.Result))
        {
            if (wait.ElapsedMilliseconds >= 7000)
                throw new InvalidOperationException("Не удалось определить процесс управления прежним сеансом.");
            Thread.Sleep(125);
        }
        using (Process worker = File.Exists(files.Worker) ? FindProcess(File.ReadAllLines(files.Worker), true) : null)
        {
            // An older worker treats the stop file as a request to terminate the entire job.
            // Wait for the BAT to start, then stop only WebUI and retire that worker by its verified identity.
            while (true)
            {
                using (LaunchJob job = LaunchJob.Open(files.Id))
                {
                    if (worker == null || worker.HasExited || job != null && (File.Exists(files.Log) || job.ProcessIds().Length > 0))
                    {
                        job?.Stop();
                        break;
                    }
                }
                if (wait.ElapsedMilliseconds >= 7000)
                    throw new InvalidOperationException("Не удалось подтвердить запуск прежнего сеанса для его остановки.");
                Thread.Sleep(125);
            }
            if (worker != null && !worker.HasExited)
            {
                try { worker.Kill(); }
                catch (InvalidOperationException) when (worker.HasExited) { }
                if (!worker.WaitForExit(3000)) throw new InvalidOperationException("Не удалось завершить прежний процесс управления сеансом.");
            }
        }
        SessionFiles.Write(files.Result, "stopped");
        string[] request = File.ReadAllLines(files.Request);
        if (request.Length != 0 && string.Equals(Path.GetFileName(request[0]), BatchFile.Name, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(files.BatchCopy(request[0])); }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { }
        }
    }

    internal static Process FindProcess(string[] identity, bool pin = false)
    {
        int pid;
        long created;
        if (identity.Length < 2 || !int.TryParse(identity[0], out pid) || !long.TryParse(identity[1], out created))
            return null;

        Process found = null;
        try
        {
            found = Process.GetProcessById(pid);
            if ((pin && found.Handle == IntPtr.Zero) || found.HasExited || found.StartTime.ToUniversalTime().Ticks != created)
                return null;
            Process result = found;
            found = null;
            return result;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (Win32Exception) { return null; }
        finally { found?.Dispose(); }
    }

    internal static int RequestedPort(OptionOccurrence option)
    {
        if (option == null) return 7860;
        if (!int.TryParse(option.Values.LastOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) ||
            port < 1 || port > 65535) throw new FormatException("Для --port укажите число от 1 до 65535.");
        return port;
    }

    internal static int ChoosePort(int preferred, IEnumerable<int> reserved)
    {
        var unavailable = new HashSet<int>(reserved);
        try
        {
            unavailable.UnionWith(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(address => address.Port));
        }
        catch (NetworkInformationException) { }
        catch (NotImplementedException) { }

        for (int port = preferred; port <= 65535; port++)
            if (!unavailable.Contains(port) && CanBind(port)) return port;
        for (int port = 1024; port < preferred; port++)
            if (!unavailable.Contains(port) && CanBind(port)) return port;
        throw new IOException("Не удалось найти свободный порт для Stable Diffusion.");
    }

    private static bool CanBind(int port)
    {
        try
        {
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.ExclusiveAddressUse = true;
                socket.Bind(new IPEndPoint(IPAddress.Any, port));
                return true;
            }
        }
        catch (SocketException) { return false; }
    }
}
