using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

internal sealed class LaunchComparison
{
    private static readonly string LastSuccessfulPath = Path.Combine(Path.GetDirectoryName(LauncherState.Location),
        "last-successful-launches.json");

    internal sealed class Run
    {
        public DateTime StartedAt;
        public string Profile, Arguments, Version;
        public int Port;
    }

    internal readonly Run Previous, Failed;
    internal readonly string Error;

    private LaunchComparison(Run previous, Run failed, string error)
    {
        Previous = previous;
        Failed = failed;
        Error = error;
    }

    internal static LaunchComparison Read(LaunchSession session)
    {
        var failed = new Run
        {
            StartedAt = session.RequestedAt, Profile = session.Profile, Port = session.Port,
            Arguments = session.Arguments, Version = SessionTools.ExtractWebUiVersion(session.ReadLogHeader()) ?? session.StartupWebUiVersion
        };
        return new LaunchComparison(FindPrevious(session.BatchPath, failed.StartedAt), failed, session.LastFailure ?? session.Status);
    }

    private static Run FindPrevious(string batchPath, DateTime before)
    {
        if (string.IsNullOrEmpty(batchPath) || before == default(DateTime)) return null;
        Run best = null;
        if (ReadSaved().TryGetValue(batchPath, out Run saved) && saved != null && saved.StartedAt < before) best = saved;
        foreach (SessionFiles files in SessionFiles.Existing())
        {
            Run candidate = ReadSuccessful(files, out string path);
            if (candidate == null || candidate.StartedAt >= before || best != null && candidate.StartedAt <= best.StartedAt ||
                !string.Equals(path, batchPath, StringComparison.OrdinalIgnoreCase)) continue;
            best = candidate;
        }
        return best;
    }

    internal static void RememberSuccessful(SessionFiles files)
    {
        Run completed = ReadSuccessful(files, out string path);
        if (completed == null) return;
        var saved = ReadSaved();
        if (saved.TryGetValue(path, out Run previous) && previous != null && previous.StartedAt >= completed.StartedAt) return;
        saved[path] = completed;
        try { LaunchSettings.WriteJson(LastSuccessfulPath, saved); }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { }
    }

    private static Dictionary<string, Run> ReadSaved()
    {
        try
        {
            if (File.Exists(LastSuccessfulPath))
            {
                var previous = LaunchSettings.ReadJson<Dictionary<string, Run>>(LastSuccessfulPath);
                if (previous != null) return new Dictionary<string, Run>(previous, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
            exception is ArgumentException || exception is InvalidOperationException) { }
        return new Dictionary<string, Run>(StringComparer.OrdinalIgnoreCase);
    }

    private static Run ReadSuccessful(SessionFiles files, out string batchPath)
    {
        batchPath = null;
        try
        {
            if (!File.Exists(files.Ready) || !File.Exists(files.Request)) return null;
            string[] request = File.ReadAllLines(files.Request);
            if (request.Length < 2 || !string.Equals(Path.GetFileName(request[0]), BatchFile.Name, StringComparison.OrdinalIgnoreCase)) return null;
            var details = File.Exists(files.Details) ? LaunchSettings.ReadJson<SessionDetails>(files.Details) : null;
            if (details?.IsBenchmark == true) return null;
            batchPath = request[0];
            int.TryParse(request[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port);
            string version = File.ReadAllText(files.Ready).Trim();
            return new Run
            {
                StartedAt = File.GetCreationTimeUtc(files.Request), Port = port, Profile = details?.Profile,
                Arguments = details?.Arguments, Version = version.Length > 0 ? version : details?.WebUiVersion
            };
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
            exception is ArgumentException || exception is InvalidOperationException) { return null; }
    }
}
