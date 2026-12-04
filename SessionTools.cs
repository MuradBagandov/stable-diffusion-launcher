using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;

internal static class SessionTools
{
    internal static string Describe(LaunchSession session, bool includeArguments)
    {
        string time = session.RequestedAt == default(DateTime) ? "—" : session.RequestedAt.ToLocalTime().ToString("g");
        string uptime = session.Uptime?.ToString(@"d\.hh\:mm\:ss", CultureInfo.InvariantCulture) ?? "—";
        var fields = new List<string>
        {
            session.Caption,
            "Состояние    " + session.Status,
            "Установка    " + Path.GetDirectoryName(session.BatchPath),
            "Профиль    " + (session.Profile ?? "Из BAT-файла"),
            "Порт    " + (session.Port == 0 ? "—" : session.Port.ToString(CultureInfo.InvariantCulture)),
            "Адрес    " + (session.AnnouncedAddress?.AbsoluteUri ?? "—"),
            "Начало работы    " + time,
            "Время работы (дни.часы:минуты:секунды)    " + uptime
        };
        if (session.RecoveryLimit > 0) fields.Add("Попытки автовосстановления    " + session.RecoveryAttempt + " / " + session.RecoveryLimit);
        if (!string.IsNullOrEmpty(session.LastFailure)) fields.Add("Последняя ошибка    " + session.LastFailure);
        if (includeArguments) fields.Add("\nПрименённые аргументы\n" + (session.Arguments ?? "Недоступны для этого сеанса"));
        return string.Join(Environment.NewLine, fields);
    }

    internal static string CheckInstallation(string batchPath, string arguments)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(batchPath));
        var rows = new List<string> { folder, "" };
        if (!File.Exists(batchPath)) return folder + "\n\nФайл webui-user.bat не найден.";
        string python = PythonPath(batchPath);
        rows.Add(python == null ? "Python    Путь не подтверждён. Проверьте PYTHON в webui-user.bat и переменную PATH." : "Python    " + python);
        string data = Resolve(folder, Argument(arguments, "--data-dir"), folder);
        string models = Resolve(folder, Argument(arguments, "--models-dir"), Path.Combine(data, "models"));
        string checkpoints = Resolve(folder, Argument(arguments, "--ckpt-dir"), Path.Combine(models, "Stable-diffusion"));
        AddFolder(rows, "Папка данных", data);
        AddFolder(rows, "Папка моделей", models);
        AddFolder(rows, "Папка контрольных точек", checkpoints);
        string checkpoint = Argument(arguments, "--ckpt");
        if (!string.IsNullOrWhiteSpace(checkpoint))
        {
            string path = Resolve(folder, checkpoint, null);
            rows.Add("Модель из --ckpt    " + (File.Exists(path) ? path : "Файл не найден · " + path));
        }
        try
        {
            string volume = Path.GetPathRoot(data);
            var drive = new DriveInfo(volume);
            if (drive.IsReady) rows.Add("Свободно на диске " + volume + "    " +
                (drive.AvailableFreeSpace / (1024d * 1024 * 1024)).ToString("0.0", CultureInfo.CurrentCulture) + " ГБ");
        }
        catch (Exception exception) when (exception is IOException || exception is ArgumentException || exception is UnauthorizedAccessException)
        { rows.Add("Свободное место    Недоступно"); }
        return string.Join(Environment.NewLine, rows);
    }

    private static void AddFolder(List<string> rows, string label, string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) rows.Add(label + "    Не найдена · " + folder);
            else
            {
                using (var files = Directory.EnumerateFileSystemEntries(folder).GetEnumerator()) files.MoveNext();
                rows.Add(label + "    Доступна · " + folder);
            }
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        { rows.Add(label + "    " + exception.Message); }
    }

    internal static string LatestImageDirectory(LaunchSession session)
    {
        var candidates = new[] { "txt2img", "img2img", "extras" }.Select(session.ResultsDirectory)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).ToList();
        if (candidates.Count == 0) return session.ResultsDirectory("txt2img");
        return candidates.OrderByDescending(LastImageUpdate).First();
    }

    private static DateTime LastImageUpdate(string directory)
    {
        DateTime newest = Directory.GetLastWriteTimeUtc(directory);
        foreach (string child in Directory.EnumerateDirectories(directory).Take(1000))
        {
            DateTime stamp = Directory.GetLastWriteTimeUtc(child);
            if (stamp > newest) newest = stamp;
        }
        return newest;
    }

    internal static void WriteReport(string destination, LaunchSession session, string sessionSummary, string retainedLog)
    {
        if (string.Equals(Path.GetFullPath(destination), Path.GetFullPath(session.LogPath), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Выберите отдельный файл для отчёта.");
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string logHeader = session.ReadLogHeader();
            string info = sessionSummary + "\r\n\r\nЛаунчер    " + typeof(SessionTools).Assembly.GetName().Version +
                "\r\nWindows    " + Environment.OSVersion.VersionString +
                "\r\nWebUI    " + (ExtractWebUiVersion(logHeader) ?? InstalledWebUiVersion(session.BatchPath) ?? "недоступна") +
                "\r\nPython    " + PythonVersion(session.BatchPath, logHeader) +
                "\r\nВидеокарты\r\n" + VideoAdapters();
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                using (var text = new StreamWriter(archive.CreateEntry("session.txt").Open(), new UTF8Encoding(true))) text.Write(info);
                using (var input = OpenLog(session.LogPath))
                {
                    if (input != null)
                        using (Stream entry = archive.CreateEntry("launch.log").Open()) input.CopyTo(entry);
                    else if (!string.IsNullOrEmpty(retainedLog))
                        using (var text = new StreamWriter(archive.CreateEntry("launch.log").Open(), new UTF8Encoding(true)))
                            text.Write(retainedLog);
                }
            }
            if (File.Exists(destination)) File.Replace(temporary, destination, null);
            else File.Move(temporary, destination);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static FileStream OpenLog(string path)
    {
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static string ReadLogHeader(string path)
    {
        using (var stream = OpenLog(path))
        {
            if (stream == null) return "";
            using (var log = new StreamReader(stream, Encoding.UTF8, true))
            {
                var buffer = new char[64 * 1024];
                int count = log.ReadBlock(buffer, 0, buffer.Length);
                return new string(buffer, 0, count);
            }
        }
    }

    internal static string LoggedWebUiVersion(string logPath)
    {
        try { return ExtractWebUiVersion(ReadLogHeader(logPath)); }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { return null; }
    }

    internal static string ExtractWebUiVersion(string log)
    {
        Match version = Regex.Match(log, @"(?im)^\s*Version:\s*([^\r\n]+)");
        Match commit = Regex.Match(log, @"(?im)^\s*Commit hash:\s*([^\r\n]+)");
        if (!version.Success) return commit.Success ? commit.Groups[1].Value.Trim() : null;
        string value = version.Groups[1].Value.Trim();
        return commit.Success ? value + " · " + commit.Groups[1].Value.Trim() : value;
    }

    internal static string InstalledWebUiVersion(string batchPath)
    {
        try { return ReadGitVersion(batchPath); }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
            exception is ArgumentException || exception is NotSupportedException) { return null; }
    }

    private static string ReadGitVersion(string batchPath)
    {
        string head = Path.Combine(Path.GetDirectoryName(batchPath), ".git", "HEAD");
        if (!File.Exists(head)) return null;
        string value = File.ReadAllText(head).Trim();
        if (Regex.IsMatch(value, @"^[0-9a-f]{40,64}$", RegexOptions.IgnoreCase)) return value;
        if (!Regex.IsMatch(value, @"^ref: refs/heads/[-A-Za-z0-9_./]+$") || value.Contains("..")) return null;
        string git = Path.GetDirectoryName(head);
        string reference = value.Substring(5);
        string loose = Path.Combine(git, reference);
        string commit = File.Exists(loose) ? File.ReadAllText(loose).Trim() : null;
        string packed = Path.Combine(git, "packed-refs");
        if (commit == null && File.Exists(packed))
            commit = File.ReadLines(packed).FirstOrDefault(line => line.EndsWith(" " + reference, StringComparison.Ordinal))?.Split(' ')[0];
        return Regex.IsMatch(commit ?? "", @"^[0-9a-f]{40,64}$", RegexOptions.IgnoreCase)
            ? reference.Substring(11) + " · " + commit : "ветка " + reference.Substring(11);
    }

    private static string PythonVersion(string batchPath, string log)
    {
        Match version = Regex.Match(log, @"(?im)^\s*Python\s+(\d+\.\d+(?:\.\d+)?[^\r\n]*)");
        if (version.Success) return version.Groups[1].Value.Trim();
        string python = PythonPath(batchPath);
        return python == null ? "недоступна" : FileVersionInfo.GetVersionInfo(python).ProductVersion ?? "недоступна";
    }

    private static string PythonPath(string batchPath)
    {
        if (!File.Exists(batchPath)) return null;
        string content = File.ReadAllText(batchPath, Encoding.Default);
        Match configured = Regex.Match(content, @"(?im)^\s*@?set\s+""?PYTHON\s*=\s*([^\r\n]*)");
        string value = configured.Success ? configured.Groups[1].Value.Trim(' ', '\t', '"') : "";
        string folder = Path.GetDirectoryName(batchPath);
        if (!string.IsNullOrWhiteSpace(value))
        {
            value = Environment.ExpandEnvironmentVariables(value.Replace("%~dp0", folder + Path.DirectorySeparatorChar));
            if (value.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
            string local = Path.Combine(folder, value);
            if (File.Exists(local)) return local;
            if (value.IndexOfAny(new[] { '\\', '/' }) >= 0) return null;
        }
        string executable = string.IsNullOrWhiteSpace(value) || value.Equals("python", StringComparison.OrdinalIgnoreCase) ? "python.exe" : value;
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string path = Path.Combine(entry.Trim('"'), executable);
            if (File.Exists(path)) return Path.GetFullPath(path);
        }
        return null;
    }

    private static string Argument(string arguments, string name)
    {
        var option = new ArgumentOption { Name = name, Names = new[] { name }, Kind = 't' };
        return ArgumentText.Find(ArgumentText.Parse(arguments), option).LastOrDefault()?.Values.LastOrDefault();
    }

    private static string Resolve(string folder, string value, string fallback)
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : Path.GetFullPath(Path.Combine(folder, value));
    }

    private static string VideoAdapters()
    {
        const string unavailable = "Сведения о видеокарте недоступны.";
        try
        {
            using (var query = new ManagementObjectSearcher("SELECT Name, DriverVersion FROM Win32_VideoController"))
            {
                query.Options.Timeout = TimeSpan.FromSeconds(3);
                var adapters = new List<string>();
                using (var result = query.Get())
                    foreach (ManagementObject adapter in result)
                        using (adapter) adapters.Add(Convert.ToString(adapter["Name"], CultureInfo.CurrentCulture) +
                            " · драйвер " + Convert.ToString(adapter["DriverVersion"], CultureInfo.CurrentCulture));
                return adapters.Count == 0 ? unavailable : string.Join(Environment.NewLine, adapters);
            }
        }
        catch (Exception) { return unavailable; }
    }
}
