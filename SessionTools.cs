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
                return JournalRecords.StripPrefixes(new string(buffer, 0, count)).TrimStart('\ufeff');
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
        try
        {
            string python = InstallationPython.FindInterpreter(BatchFile.Read(batchPath), out _);
            return python == null ? "недоступна" : FileVersionInfo.GetVersionInfo(python).ProductVersion ?? "недоступна";
        }
        catch (Exception exception) when (InstallationCheck.IsReadError(exception)) { return "недоступна"; }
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
