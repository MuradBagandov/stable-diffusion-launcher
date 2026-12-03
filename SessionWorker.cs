using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;

internal sealed class SessionFiles
{
    internal static readonly string Root = Path.Combine(Path.GetDirectoryName(LauncherState.Location), "sessions");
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
    internal static Process Start(SessionFiles files)
    {
        // A running worker must not keep the user's launcher EXE locked when they replace it with an update.
        string worker = Path.Combine(SessionFiles.Root, "worker-" + Assembly.GetExecutingAssembly().GetName().Version + ".exe");
        if (!File.Exists(worker))
            AtomicFile.Write(worker, File.ReadAllBytes(Assembly.GetExecutingAssembly().Location));

        return Process.Start(new ProcessStartInfo(worker, "--session-worker " + files.Id.ToString("N"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = files.DirectoryPath
        });
    }

    internal static void Run(Guid id)
    {
        bool firstWorker;
        using (var mutex = new Mutex(true, @"Local\StableDiffusionLauncher-worker-" + id.ToString("N"), out firstWorker))
            if (firstWorker) RunSession(new SessionFiles(id));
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
                    using (Process root = BatchFile.Launch(copy, files.Log, job))
                    {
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
                            for (int i = 0; i < 4 && !File.Exists(files.StopRequest); i++) Thread.Sleep(125);
                        }
                        root.WaitForExit();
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
