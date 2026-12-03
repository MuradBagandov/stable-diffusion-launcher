using System;
using System.Globalization;
using System.IO;

internal sealed class LaunchComparison
{
    internal sealed class Run
    {
        internal DateTime StartedAt;
        internal string Profile, Arguments, Version;
        internal int Port;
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
            Arguments = session.Arguments, Version = SessionTools.LoggedWebUiVersion(session.LogPath) ?? session.StartupWebUiVersion
        };
        return new LaunchComparison(FindPrevious(session.BatchPath, failed.StartedAt), failed, session.LastFailure ?? session.Status);
    }

    private static Run FindPrevious(string batchPath, DateTime before)
    {
        if (!Directory.Exists(SessionFiles.Root) || before == default(DateTime)) return null;
        Run best = null;
        foreach (string folder in Directory.EnumerateDirectories(SessionFiles.Root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out Guid id)) continue;
            var files = new SessionFiles(id);
            if (!File.Exists(files.Ready) || !File.Exists(files.Request)) continue;

            try
            {
                DateTime startedAt = File.GetCreationTimeUtc(files.Request);
                if (startedAt >= before || best != null && startedAt <= best.StartedAt) continue;
                string[] request = File.ReadAllLines(files.Request);
                if (request.Length < 2 || !string.Equals(request[0], batchPath, StringComparison.OrdinalIgnoreCase)) continue;
                var details = File.Exists(files.Details) ? LaunchSettings.ReadJson<SessionDetails>(files.Details) : null;
                if (details?.IsBenchmark == true) continue;
                int.TryParse(request[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port);
                string version = File.ReadAllText(files.Ready).Trim();
                best = new Run
                {
                    StartedAt = startedAt, Port = port, Profile = details?.Profile, Arguments = details?.Arguments,
                    Version = version.Length > 0 ? version : details?.WebUiVersion
                };
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
                exception is ArgumentException || exception is InvalidOperationException)
            {
                // A missing or unreadable older record does not prevent comparison with another run.
            }
        }
        return best;
    }
}
