using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

internal sealed class SessionProcessTree
{
    private static readonly HashSet<string> DesktopNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "opera", "opera_gx", "opera_crashreporter", "opera_autoupdate", "browser_assistant",
        "chrome", "chromium", "msedge", "msedgewebview2", "firefox", "waterfox",
        "brave", "vivaldi", "librewolf", "palemoon", "thorium", "iexplore", "explorer"
    };

    private static readonly Lazy<string> DefaultBrowser = new Lazy<string>(FindDefaultBrowser);
    private readonly Dictionary<int, ProcessEntry> processes = new Dictionary<int, ProcessEntry>();

    internal static SessionProcessTree Read(bool required = false)
    {
        var tree = new SessionProcessTree();
        using (SafeFileHandle snapshot = CreateToolhelp32Snapshot(2, 0)) // TH32CS_SNAPPROCESS
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
            if (snapshot.IsInvalid || !Process32First(snapshot, ref entry))
            {
                if (required) throw new Win32Exception(Marshal.GetLastWin32Error());
                return tree;
            }
            do { tree.processes[entry.Id] = entry; }
            while (Process32Next(snapshot, ref entry));
        }
        return tree;
    }

    internal IEnumerable<int> WebUiProcesses(int[] ids, IEnumerable<int> protectedIds = null)
    {
        var excluded = Descendants(ids.Where(IsDesktopProcess).Concat(protectedIds ?? Enumerable.Empty<int>()),
            ids.Where(processes.ContainsKey).ToLookup(id => processes[id].Parent));
        return ids.Where(id => !excluded.Contains(id));
    }

    private static HashSet<int> Descendants(IEnumerable<int> roots, ILookup<int, int> children)
    {
        var descendants = new HashSet<int>();
        var pending = new Queue<int>(roots);
        while (pending.Count > 0)
        {
            int id = pending.Dequeue();
            if (!descendants.Add(id)) continue;
            foreach (int child in children[id]) pending.Enqueue(child);
        }
        return descendants;
    }

    internal IEnumerable<int> WebUiDescendants(int root)
    {
        var children = processes.Values.ToLookup(entry => entry.Parent, entry => entry.Id);
        return WebUiProcesses(Descendants(new[] { root }, children).ToArray());
    }

    private bool IsDesktopProcess(int id)
    {
        string image = processes.TryGetValue(id, out ProcessEntry entry) ? entry.Image : ReadProcessName(id);
        if (string.IsNullOrEmpty(image)) return false;
        string stem = Path.GetFileNameWithoutExtension(image);
        if (DesktopNames.Contains(stem)) return true;

        // Some registered browsers use a generic launcher.exe. Match its full path to
        // avoid excluding an executable with the same name from the WebUI installation.
        string registered = DefaultBrowser.Value;
        if (registered == null || !string.Equals(stem, Path.GetFileNameWithoutExtension(registered), StringComparison.OrdinalIgnoreCase))
            return false;
        using (SafeFileHandle process = OpenProcess(0x1000, false, id)) // PROCESS_QUERY_LIMITED_INFORMATION
        {
            var path = new StringBuilder(32768);
            int length = path.Capacity;
            return !process.IsInvalid && QueryFullProcessImageName(process, 0, path, ref length) &&
                string.Equals(registered, path.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string ReadProcessName(int id)
    {
        try
        {
            using (Process process = Process.GetProcessById(id)) return process.ProcessName;
        }
        catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException ||
            exception is Win32Exception) { return null; }
    }

    private static string FindDefaultBrowser()
    {
        var executable = new StringBuilder(1024);
        uint length = (uint)executable.Capacity;
        int result = AssocQueryString(0x1000, 2, "http", "open", executable, ref length); // ASSOCF_IS_PROTOCOL, ASSOCSTR_EXECUTABLE
        if (result != 0 && length > executable.Capacity && length <= 32768)
        {
            executable = new StringBuilder((int)length);
            result = AssocQueryString(0x1000, 2, "http", "open", executable, ref length);
        }
        if (result != 0) return null;
        string path = executable.ToString().Trim('"');
        return Path.IsPathRooted(path) ? path : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        internal uint Size, Usage;
        internal int Id;
        internal UIntPtr DefaultHeap;
        internal uint Module, Threads;
        internal int Parent, Priority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        internal string Image;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, int process);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int id);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeFileHandle process, uint flags, StringBuilder image, ref int length);

    [DllImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(uint flags, uint field, string protocol, string verb, StringBuilder output, ref uint length);
}
