using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

internal enum LaunchPhase
{
    Idle, Starting, Ready, Stopping, Stopped, Finished, Failed
}

internal enum DeferredAction { None, Stop, Restart }

internal enum LogProgress { None, Steps, Total }

internal sealed class LogLine
{
    private static readonly Regex ProgressLine = new Regex(
        @"^\s*(?<total>Total progress:\s*)?(?<percent>[0-9]{1,3})%\s*\|.*\|\s*\d+/\d+\s*\[",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal readonly string Text;
    internal readonly bool Error;
    internal readonly bool Warning;
    internal readonly LogProgress Progress;
    internal readonly int Percent;

    internal LogLine(string text, bool error = false) : this(text, error, false) { }

    internal LogLine(string text, bool error, bool warning)
    {
        Text = text;
        Error = error;
        Warning = !error && (warning || Regex.IsMatch(text, @"\b(?:WARNING|[A-Za-z]+Warning)\b", RegexOptions.IgnoreCase));
        if (Error || Warning || text.IndexOf('%') < 0) return;
        Match progress = ProgressLine.Match(text);
        if (progress.Success)
        {
            Progress = progress.Groups["total"].Success ? LogProgress.Total : LogProgress.Steps;
            Percent = int.Parse(progress.Groups["percent"].Value, CultureInfo.InvariantCulture);
        }
    }
}

internal sealed class LaunchSession : IDisposable
{
    private const int TailSize = 384 * 1024;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding Oem = Encoding.GetEncoding(BatchFile.OemCodePage());
    private static readonly Regex Ansi = new Regex(@"\x1b\[[0-?]*[ -/]*[@-~]");
    private static readonly Regex ServerAddress = new Regex(
        @"(?:Running on local URL:\s*|Uvicorn running on\s+)(https?\\?://[^\s]+)", RegexOptions.IgnoreCase);
    private static readonly Regex ErrorLine = new Regex(
        @"^\s*(?:Traceback\b|Launch unsuccessful\b|Couldn't launch\b|Unable to create venv\b|ERROR\b|FATAL\b|[A-Za-z]+Error:)",
        RegexOptions.IgnoreCase);

    private static readonly string LegacyLogPath = Path.Combine(Path.GetDirectoryName(LauncherState.Location), "launch.log");
    private static readonly string LegacyIdentity = Path.ChangeExtension(LegacyLogPath, ".session");
    private readonly byte[] readBuffer = new byte[64 * 1024];
    private readonly List<byte> line = new List<byte>();
    private readonly List<LogLine> pending = new List<LogLine>();
    private readonly SessionFiles files;
    private readonly int number;
    private LaunchJob legacyJob;
    private Process process;
    private long offset;
    private bool afterCarriageReturn, sawError, readWarning, finishedReading, workerChecked, legacyWriter;
    private bool filesCleaned;
    private string retainedLogHeader;
    private DateTime completedAt, nextCleanup;
    private Uri candidate;
    private Task<bool> probe;
    private Task<string> stopTask;
    private Task<GenerationReading> progressProbe;
    private DateTime nextProgressProbe;
    private DateTime progressRequestedAt, deferredSince;
    private int deferredIdleSamples;
    private bool sawGeneration;
    private int idleProgressSamples;
    private string generationRun, completedGenerationRun;
    private SessionDetails details = new SessionDetails();
    private WebUiSession webUi;
    private DateTime nextProbe, requestedAt;

    internal LaunchPhase Phase { get; private set; }
    internal int Number { get { return number; } }
    internal Uri Address { get; private set; }
    internal Uri AnnouncedAddress { get { return candidate; } }
    internal string Status { get; private set; }
    internal string LastFailure { get; private set; }
    internal DateTime RequestedAt { get { return requestedAt; } }
    internal TimeSpan? Uptime
    {
        get
        {
            if (requestedAt == default(DateTime)) return null;
            DateTime until = IsActive ? DateTime.UtcNow : completedAt;
            return until >= requestedAt ? until - requestedAt : (TimeSpan?)null;
        }
    }
    internal int RecoveryLimit { get { return details.RecoveryLimit; } }
    internal int RecoveryAttempt { get { return details.RecoveryAttempt; } }
    internal DateTime? RecoveryDue { get; private set; }
    internal bool RunObserved { get; private set; }
    internal DeferredAction Deferred { get; private set; }
    internal string BatchPath { get; private set; }
    internal int Port { get; private set; }
    internal string Name { get { return details.Name; } }
    internal string Profile { get { return details.Profile; } }
    internal string Arguments { get { return details.Arguments; } }
    internal string StartupWebUiVersion { get { return details.WebUiVersion; } }
    internal bool IsBenchmark { get { return details.IsBenchmark; } }
    internal GenerationReading Generation { get; private set; }
    internal bool UsesGenerationApi { get { return webUi?.ApiEnabled == true; } }
    internal bool CanGenerate { get { return Phase == LaunchPhase.Ready && Address != null && UsesGenerationApi; } }
    internal bool Announce { get; private set; }
    internal LaunchPhase AnnouncedPhase;
    internal bool RestartRequested;
    internal bool CloseRequested { get; set; }
    internal Guid? JobId { get { return files != null ? files.Id : legacyJob?.Id; } }
    internal int? LegacyRootId { get { return files == null ? process?.Id : null; } }
    internal long LegacyRootStarted { get; private set; }
    internal string LogPath { get { return files == null ? LegacyLogPath : files.Log; } }
    internal bool IsActive { get { return Phase == LaunchPhase.Starting || Phase == LaunchPhase.Ready || Phase == LaunchPhase.Stopping; } }
    internal bool CanStop { get { return IsActive && Phase != LaunchPhase.Stopping && (files != null || legacyJob != null || process != null); } }
    internal string Caption
    {
        get
        {
            if (!string.IsNullOrEmpty(Name))
                return Name + (candidate != null ? " · " + candidate.Port : Port > 0 ? " · " + Port : "") +
                    (IsActive ? "" : " · завершён");
            if (candidate == null) return files != null && number > 0 ? "Сеанс " + number : "Прежний сеанс";
            return candidate.AbsoluteUri.TrimEnd('/') + (IsActive ? "" : " · завершён");
        }
    }

    private LaunchSession(SessionFiles files, string batchPath, int number)
    {
        this.files = files;
        this.number = number;
        BatchPath = batchPath;
        Status = "Журнал последнего запуска";
    }

    internal static LaunchSession New(string batchPath, int number, string arguments, string profile, string name,
        int recoveryLimit = 0, int recoveryAttempt = 0)
    {
        return new LaunchSession(new SessionFiles(Guid.NewGuid()), batchPath, number)
        {
            Announce = true,
            details = new SessionDetails { Arguments = arguments, Profile = profile, Name = name,
                RecoveryLimit = recoveryLimit, RecoveryAttempt = recoveryAttempt }
        };
    }

    internal static IEnumerable<LaunchSession> RestoreAll(string fallbackPath)
    {
        int number = 0;
        string legacyClosed = Path.Combine(SessionFiles.Root, "legacy-closed");
        if ((File.Exists(LegacyLogPath) || File.Exists(LegacyIdentity)) &&
            (!File.Exists(legacyClosed) || File.GetLastWriteTimeUtc(LegacyIdentity) > File.GetLastWriteTimeUtc(legacyClosed) ||
                File.GetLastWriteTimeUtc(LegacyLogPath) > File.GetLastWriteTimeUtc(legacyClosed)))
        {
            var legacy = new LaunchSession(null, fallbackPath, ++number);
            legacy.RestoreLegacy();
            yield return legacy;
        }

        foreach (SessionFiles files in SessionFiles.Existing().ToArray())
        {
            if (files.TryCleanup(false)) continue;
            if (!File.Exists(files.Request) || File.Exists(files.Closed)) continue;
            var session = new LaunchSession(files, fallbackPath, ++number);
            session.Restore();
            yield return session;
        }
        SessionWorker.PruneOldCopies();
    }

    private void Restore()
    {
        try
        {
            string[] request = File.ReadAllLines(files.Request);
            BatchPath = request[0];
            int port;
            if (request.Length > 1 && int.TryParse(request[1], out port)) Port = port;
            requestedAt = File.GetCreationTimeUtc(files.Request);
            RestoreDetails(files.Details);
            string copy = files.BatchCopy(BatchPath);
            if (webUi == null && File.Exists(copy)) RestoreCopy(copy);
            if (File.Exists(files.Address)) candidate = LocalAddress(File.ReadAllText(files.Address));
            if (File.Exists(LogPath)) ReadTail();
            Phase = File.Exists(files.StopRequest) ? LaunchPhase.Stopping : LaunchPhase.Starting;
            RunObserved = Phase == LaunchPhase.Starting && !File.Exists(files.Result);
            CloseRequested = Phase == LaunchPhase.Stopping && File.Exists(files.CloseOnStop);
            Status = CloseRequested ? "Закрывается сеанс…" :
                Phase == LaunchPhase.Stopping ? "Останавливается Stable Diffusion…" : "Проверка сеанса…";
        }
        catch (Exception exception)
        {
            Phase = LaunchPhase.Failed;
            Status = "Не удалось восстановить сеанс";
            pending.Add(new LogLine("[Лаунчер] " + exception.Message, true));
        }
    }

    private void RestoreLegacy()
    {
        try
        {
            RestoreDetails(Path.Combine(SessionFiles.Root, "legacy-details.json"));
            if (File.Exists(LogPath)) ReadTail();
            string[] identity = File.Exists(LegacyIdentity) ? File.ReadAllLines(LegacyIdentity) : new string[0];
            if (identity.Length > 2) candidate = LocalAddress(identity[2]);
            Guid jobId;
            if (identity.Length > 3 && Guid.TryParseExact(identity[3], "N", out jobId))
                legacyJob = LaunchJob.Open(jobId);

            // The previous launcher could lose access to the named job when its last handle closed.
            process = SessionWorker.FindProcess(identity);
            if (process != null) LegacyRootStarted = process.StartTime.ToUniversalTime().Ticks;
            if (legacyJob == null && process == null)
            {
                legacyWriter = HasLegacyWriter();
                if (!legacyWriter) return;
            }
            Phase = LaunchPhase.Starting;
            Status = "Проверка прежнего сеанса…";
        }
        catch (Exception exception)
        {
            Dispose();
            pending.Add(new LogLine("[Лаунчер] Не удалось восстановить сеанс. " + exception.Message, true));
        }
    }

    private bool HasLegacyWriter()
    {
        try
        {
            using (new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) { }
            return false;
        }
        catch (IOException exception) { return (exception.HResult & 65535) == 32; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private void ReadTail()
    {
        try
        {
            using (var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long start = Math.Max(0, stream.Length - TailSize);
                if (start == 0) return;
                stream.Position = start;
                int value;
                while ((value = stream.ReadByte()) != -1 && value != '\n' && value != '\r') { }
                offset = stream.Position;
                pending.Add(new LogLine("[Лаунчер] Показан конец журнала. Полный вывод доступен в файле."));
            }
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        {
            pending.Add(new LogLine("[Лаунчер] Журнал временно недоступен. " + exception.Message, true));
            readWarning = true;
        }
    }

    private string DetailsPath { get { return files?.Details ?? Path.Combine(SessionFiles.Root, "legacy-details.json"); } }

    private void RestoreCopy(string file)
    {
        try
        {
            string arguments = BatchFile.ReadContents(file).Arguments;
            webUi = new WebUiSession(BatchPath, arguments);
            details.Arguments = arguments;
        }
        catch (Exception exception) when (exception is IOException || exception is ArgumentException ||
            exception is UnauthorizedAccessException || exception is FormatException)
        {
            pending.Add(new LogLine("[Лаунчер] Аргументы прежнего сеанса недоступны. " + exception.Message, true));
        }
    }

    private void RestoreDetails(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            details = LaunchSettings.ReadJson<SessionDetails>(path) ?? new SessionDetails();
            QueueArgumentFindings();
            if (details.Arguments != null) webUi = new WebUiSession(BatchPath, details.Arguments);
        }
        catch (Exception exception) when (exception is IOException || exception is ArgumentException ||
            exception is UnauthorizedAccessException || exception is InvalidOperationException || exception is FormatException)
        {
            pending.Add(new LogLine("[Лаунчер] Сведения о сеансе недоступны. " + exception.Message, true));
        }
    }

    internal void Rename(string name)
    {
        var updated = new SessionDetails { Name = name, Profile = details.Profile, Arguments = details.Arguments,
            WebUiVersion = details.WebUiVersion, IsBenchmark = details.IsBenchmark,
            RecoveryLimit = details.RecoveryLimit, RecoveryAttempt = details.RecoveryAttempt, ArgumentFindings = details.ArgumentFindings };
        if (!filesCleaned)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DetailsPath));
            LaunchSettings.WriteJson(DetailsPath, updated);
        }
        details = updated;
    }

    internal void Defer(DeferredAction action)
    {
        if (action != DeferredAction.None && (Phase != LaunchPhase.Ready || !UsesGenerationApi))
            throw new InvalidOperationException("Отложенное действие доступно в готовом сеансе с --api.");
        Deferred = action;
        deferredSince = DateTime.UtcNow;
        deferredIdleSamples = 0;
        if (action != DeferredAction.None)
            pending.Add(new LogLine(action == DeferredAction.Stop ? "[Лаунчер] Запланирована остановка после генерации." :
                "[Лаунчер] Запланирован перезапуск после генерации."));
    }

    internal DeferredAction TakeIdleAction()
    {
        if (Deferred == DeferredAction.None || deferredIdleSamples < 2 || Generation?.Busy != false || progressProbe != null)
            return DeferredAction.None;
        DeferredAction action = Deferred;
        Deferred = DeferredAction.None;
        return action;
    }

    internal bool PollGeneration()
    {
        if (Phase != LaunchPhase.Ready || !UsesGenerationApi)
        {
            Generation = null;
            progressProbe = null;
            sawGeneration = false;
            idleProgressSamples = 0;
            return false;
        }
        if (progressProbe != null)
        {
            if (!progressProbe.IsCompleted) return false;
            Generation = progressProbe.Status == TaskStatus.RanToCompletion ? progressProbe.Result : new GenerationReading("API недоступен");
            progressProbe = null;
            if (Deferred != DeferredAction.None && progressRequestedAt >= deferredSince)
                deferredIdleSamples = Generation.Busy == false ? deferredIdleSamples + 1 : 0;
            // Give the caller a chance to act on this exact response before starting another probe.
            return ConfirmGenerationFinished(Generation);
        }
        if (DateTime.UtcNow < nextProgressProbe) return false;
        progressRequestedAt = DateTime.UtcNow;
        nextProgressProbe = progressRequestedAt.AddSeconds(2);
        var address = Address;
        var options = webUi;
        int port = Port;
        progressProbe = Task.Run(() => options.ReadGeneration(address, port));
        return false;
    }

    internal string CustomizationPath(bool appearance) { return webUi?.CustomizationPath(appearance); }

    internal Task<CustomizationChoices> ReadCustomizationChoices()
    {
        var options = webUi;
        Uri address = Address;
        int port = Port;
        return options == null || address == null ? Task.FromResult(new CustomizationChoices()) :
            Task.Run(() => options.ReadCustomizationChoices(address, port));
    }

    private bool ConfirmGenerationFinished(GenerationReading reading)
    {
        if (reading.Busy != false)
        {
            idleProgressSamples = 0;
            if (reading.Busy == true)
            {
                if (!sawGeneration || reading.RunId != null) generationRun = reading.RunId;
                sawGeneration = true;
            }
            return false;
        }

        // WebUI may briefly go idle between stages of one generation.
        if (!sawGeneration || ++idleProgressSamples < 3) return false;
        sawGeneration = false;
        idleProgressSamples = 0;
        if (generationRun != null && generationRun == completedGenerationRun) return false;
        completedGenerationRun = generationRun;
        return true;
    }

    internal Task SubmitGeneration(GenerationRequest request, CancellationToken cancellation)
    {
        if (!CanGenerate) throw new InvalidOperationException("Нужен готовый сеанс с включённым --api.");
        Uri address = Address;
        int port = Port;
        return Task.Run(() => webUi.Submit(address, port, request, cancellation), cancellation);
    }

    internal Task InterruptGeneration()
    {
        if (!CanGenerate) throw new InvalidOperationException("Нужен готовый сеанс с включённым --api.");
        Uri address = Address;
        int port = Port;
        return Task.Run(() => webUi.Interrupt(address, port));
    }

    internal Task<string> ReadCheckpoint(CancellationToken cancellation)
    {
        if (!CanGenerate) throw new InvalidOperationException("Нужен готовый сеанс с включённым --api.");
        Uri address = Address;
        int port = Port;
        return Task.Run(() => webUi.Checkpoint(address, port, cancellation), cancellation);
    }

    internal Task<Dictionary<string, object>> ReadAdvisorOptions()
    {
        if (!CanGenerate) return Task.FromResult<Dictionary<string, object>>(null);
        WebUiSession options = webUi;
        Uri address = Address;
        int port = Port;
        return Task.Run(() => options.ReadAdvisorOptions(address, port));
    }

    internal void SetBenchmark()
    {
        Announce = false;
        details.IsBenchmark = true;
    }

    internal bool ScheduleRecovery()
    {
        if (!RunObserved || RecoveryDue.HasValue || RecoveryAttempt >= Math.Min(10, RecoveryLimit)) return false;
        RecoveryDue = DateTime.UtcNow.AddSeconds(3);
        Status = "Автовосстановление · попытка " + (RecoveryAttempt + 1) + " из " + RecoveryLimit;
        pending.Add(new LogLine("[Лаунчер] " + Status));
        return true;
    }

    internal void CancelRecovery()
    {
        RecoveryDue = null;
    }

    internal string ResultsDirectory(string kind)
    {
        return (webUi ?? new WebUiSession(BatchPath, BatchFile.Read(BatchPath).Arguments)).ResultsDirectory(kind);
    }

    internal void PrepareArguments(string arguments)
    {
        details.Arguments = arguments;
        details.WebUiVersion = SessionTools.InstalledWebUiVersion(BatchPath);
    }

    internal void RecordArgumentFindings(List<ArgumentFinding> findings)
    {
        details.ArgumentFindings = findings.Count == 0 ? null : findings;
        QueueArgumentFindings();
    }

    private void QueueArgumentFindings()
    {
        if (details.ArgumentFindings == null) return;
        foreach (ArgumentFinding finding in details.ArgumentFindings)
        {
            if (finding == null || string.IsNullOrEmpty(finding.Message)) continue;
            string severity = finding.Severity == ArgumentSeverity.Error ? "ошибка" :
                finding.Severity == ArgumentSeverity.Warning ? "предупреждение" : "примечание";
            pending.Add(new LogLine("[Лаунчер] Проверка аргументов · " + severity + " · " + finding.Message,
                finding.Severity == ArgumentSeverity.Error, finding.Severity == ArgumentSeverity.Warning));
        }
    }

    private void SaveLaunchRequest()
    {
        requestedAt = DateTime.UtcNow;
        Directory.CreateDirectory(files.DirectoryPath);
        LaunchSettings.WriteJson(files.Details, details);
        SessionFiles.Write(files.Request, BatchPath + "\n" + Port.ToString(CultureInfo.InvariantCulture));
    }

    internal void Start(BatchFile batch, string arguments, int port)
    {
        Port = port;
        details.Arguments = arguments;
        webUi = new WebUiSession(batch.Path, arguments);
        SaveLaunchRequest();
        SessionFiles.Write(files.SelectiveStop, "1");
        string copy = files.BatchCopy(batch.Path);
        batch.WriteSessionCopy(copy, arguments);
        try { process = SessionWorker.Start(files); }
        catch
        {
            File.Delete(copy);
            throw;
        }

        RunObserved = true;
        workerChecked = true;
        Phase = LaunchPhase.Starting;
        Status = "Запускается Stable Diffusion…";
        pending.Add(new LogLine("[Лаунчер] Папка " + Path.GetDirectoryName(batch.Path) + " · порт " + port));
    }

    internal void Stop(bool restarting)
    {
        if (!CanStop) return;
        Deferred = DeferredAction.None;
        CancelRecovery();
        LastFailure = null;
        if (files != null) RequestWorkerStop();
        else if (legacyJob != null) StopJobInBackground(legacyJob.Id);
        else
        {
            if (process.HasExited || process.Handle == IntPtr.Zero)
                throw new InvalidOperationException("Прежний сеанс уже завершён.");
            int pid = process.Id;
            long started = LegacyRootStarted;
            StopInBackground(() => StopLegacyTree(pid, started));
        }
        Phase = LaunchPhase.Stopping;
        Address = null;
        probe = null;
        RestartRequested = restarting;
        Status = restarting ? "Перезапускается Stable Diffusion…" : "Останавливается Stable Diffusion…";
        pending.Add(new LogLine("[Лаунчер] " + Status));
    }

    private void RequestWorkerStop()
    {
        if (File.Exists(files.SelectiveStop)) SessionFiles.Write(files.StopRequest, "stop");
        else StopInBackground(() => SessionWorker.StopPrevious(files));
    }

    private void StopInBackground(Action stop)
    {
        stopTask = Task.Run(() =>
        {
            try { stop(); return null; }
            catch (Exception exception) { return exception.Message; }
        });
    }

    private void StopJobInBackground(Guid id)
    {
        StopInBackground(() =>
        {
            using (LaunchJob job = LaunchJob.Open(id)) job?.Stop();
        });
    }

    internal bool StopForExit()
    {
        RestartRequested = false;
        Deferred = DeferredAction.None;
        CancelRecovery();
        if (Phase == LaunchPhase.Stopping) return true;
        if (IsActive)
        {
            if (!CanStop) throw new InvalidOperationException("Не удалось определить процесс прежнего сеанса.");
            Stop(false);
            return true;
        }

        using (Process worker = FindWorker())
        {
            if (worker != null)
            {
                RequestWorkerStop();
                return true;
            }
        }
        using (var job = files == null ? null : LaunchJob.Open(files.Id))
        {
            if (job == null || job.WebUiProcessIds().Length == 0) return false;
            StopJobInBackground(files.Id);
            return true;
        }
    }

    internal bool HasProcesses()
    {
        if (IsActive || stopTask != null) return true;
        using (Process worker = FindWorker()) if (worker != null) return true;
        using (var job = files == null ? null : LaunchJob.Open(files.Id))
            return job != null && job.WebUiProcessIds().Length > 0;
    }

    private Process FindWorker()
    {
        return files != null && File.Exists(files.Worker) ? SessionWorker.FindProcess(File.ReadAllLines(files.Worker)) : null;
    }

    internal void RequestClose()
    {
        if (CloseRequested) return;
        if (!CanStop && Phase != LaunchPhase.Stopping)
            throw new InvalidOperationException("Не удалось определить процесс этого сеанса. Его журнал доступен для просмотра.");

        if (files != null) SessionFiles.Write(files.CloseOnStop, "close");
        try
        {
            if (Phase != LaunchPhase.Stopping) Stop(false);
            RestartRequested = false;
            CloseRequested = true;
            Status = "Закрывается сеанс…";
        }
        catch
        {
            if (files != null) File.Delete(files.CloseOnStop);
            throw;
        }
    }

    private static void StopLegacyTree(int pid, long started)
    {
        using (Process root = SessionWorker.FindProcess(new[] { pid.ToString(CultureInfo.InvariantCulture),
            started.ToString(CultureInfo.InvariantCulture) }, true))
        {
            if (root == null) return;
            StopUntrackedDescendants(root, started);
        }
    }

    private static void StopUntrackedDescendants(Process root, long started)
    {
        DateTime capturedAt = DateTime.UtcNow;
        var members = new List<Process>();
        try
        {
            foreach (int id in SessionProcessTree.Read(true).WebUiDescendants(root.Id))
            {
                Process member = null;
                try
                {
                    member = Process.GetProcessById(id);
                    if (member.Handle == IntPtr.Zero) continue;
                    long created = member.StartTime.ToUniversalTime().Ticks;
                    if (created < started || created > capturedAt.Ticks || member.HasExited) continue;
                    members.Add(member);
                    member = null;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                finally { member?.Dispose(); }
            }
            foreach (Process member in members)
            {
                try { if (!member.HasExited) member.Kill(); }
                catch (InvalidOperationException) when (member.HasExited) { }
            }
            var wait = Stopwatch.StartNew();
            if (members.Any(member => !member.WaitForExit(Math.Max(0, 7000 - (int)wait.ElapsedMilliseconds))))
                throw new InvalidOperationException("Завершение прежнего сеанса не подтверждено.");
        }
        finally { foreach (Process member in members) member.Dispose(); }
    }

    internal void ReportStartFailure(string message)
    {
        Phase = LaunchPhase.Failed;
        Status = "Не удалось запустить Stable Diffusion";
        LastFailure = message;
        pending.Add(new LogLine("[Лаунчер] " + message, true));
        if (files != null)
        {
            try
            {
                if (!File.Exists(files.Request)) SaveLaunchRequest();
                SessionFiles.Write(files.Result, "error\n" + message);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { }
        }
    }

    internal void CloseTab()
    {
        if (files != null)
        {
            if (!filesCleaned && Directory.Exists(files.DirectoryPath)) SessionFiles.Write(files.Closed, "closed");
        }
        else
        {
            Directory.CreateDirectory(SessionFiles.Root);
            SessionFiles.Write(Path.Combine(SessionFiles.Root, "legacy-closed"), "closed");
        }
        finishedReading = true;
    }

    internal IList<LogLine> Poll()
    {
        if (stopTask != null && !stopTask.IsCompleted) ReadOutput(false);
        else
        {
            PollStop();
            if (IsActive)
            {
                if (files != null) PollWorker();
                else PollLegacy();
            }
            else if (!finishedReading) finishedReading = ReadOutput(true);
        }

        CleanupFinished();
        LogLine[] updates = pending.ToArray();
        pending.Clear();
        return updates;
    }

    internal string ReadLogHeader()
    {
        if (retainedLogHeader != null) return retainedLogHeader;
        try { return SessionTools.ReadLogHeader(LogPath); }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { return ""; }
    }

    internal bool CleanupFinished()
    {
        if (files == null || filesCleaned) return true;
        if (IsActive || !finishedReading || stopTask != null || DateTime.UtcNow < nextCleanup) return false;
        nextCleanup = DateTime.UtcNow.AddSeconds(3);
        string header = ReadLogHeader();
        if (completedAt == default(DateTime) && File.Exists(files.Result)) completedAt = File.GetLastWriteTimeUtc(files.Result);
        if (files.TryCleanup(true))
        {
            retainedLogHeader = header;
            filesCleaned = true;
            SessionWorker.PruneOldCopies();
        }
        return filesCleaned;
    }

    private void PollStop()
    {
        if (stopTask == null) return;
        string error = stopTask.Result;
        stopTask = null;
        if (error == null) return;
        RestartRequested = false;
        CloseRequested = false;
        if (Phase == LaunchPhase.Stopping) Phase = LaunchPhase.Starting;
        Status = "Не удалось остановить сеанс";
        LastFailure = error;
        pending.Add(new LogLine("[Лаунчер] " + error, true));
    }

    private void PollWorker()
    {
        if (!workerChecked && File.Exists(files.Worker))
        {
            process = FindWorker();
            workerChecked = true;
        }
        if (File.Exists(files.Result))
        {
            bool workerRunning = process != null && !process.HasExited;
            if (!ReadOutput(!workerRunning) || workerRunning) return;
            string result = File.ReadAllText(files.Result);
            int code;
            if (result == "stopped") Finish(null, true);
            else if (int.TryParse(result, out code)) Finish(code, false);
            else
            {
                Dispose();
                Phase = LaunchPhase.Failed;
                RestartRequested = false;
                CloseRequested = false;
                Deferred = DeferredAction.None;
                Status = "Ошибка сеанса";
                LastFailure = result.StartsWith("error\n") ? result.Substring(6) : result;
                pending.Add(new LogLine("[Лаунчер] " + LastFailure, true));
            }
            return;
        }

        if ((process == null || process.HasExited) && (workerChecked || DateTime.UtcNow - requestedAt > TimeSpan.FromSeconds(15)))
        {
            if (File.Exists(files.Result)) return;
            if (!ReadOutput(true)) return;
            Dispose();
            Phase = LaunchPhase.Failed;
            RestartRequested = false;
            CloseRequested = false;
            Deferred = DeferredAction.None;
            Status = "Связь с сеансом потеряна";
            LastFailure = "Процесс управления сеансом завершился без результата.";
            pending.Add(new LogLine("[Лаунчер] " + LastFailure, true));
            return;
        }

        ReadOutput(false);
        if (Phase != LaunchPhase.Stopping) CheckReadiness();
    }

    private void PollLegacy()
    {
        bool running = legacyJob != null ? legacyJob.WebUiProcessIds().Length != 0 :
            (process != null && !process.HasExited) || (legacyWriter && HasLegacyWriter());
        if (!ReadOutput(!running) || running)
        {
            if (running && Phase != LaunchPhase.Stopping) CheckReadiness();
            return;
        }
        int? exitCode;
        try { exitCode = process?.ExitCode; }
        catch (InvalidOperationException) { exitCode = null; }
        Finish(exitCode, Phase == LaunchPhase.Stopping);
    }

    private bool ReadOutput(bool flush)
    {
        if (!File.Exists(LogPath)) return true;
        try
        {
            using (var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                stream.Position = offset;
                int count = stream.Read(readBuffer, 0, readBuffer.Length);
                offset += count;
                for (int i = 0; i < count; i++) ReadByte(readBuffer[i]);
                bool atEnd = offset >= stream.Length;
                if (flush && atEnd && line.Count > 0) ReadLine();
                readWarning = false;
                return atEnd;
            }
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        {
            if (!readWarning) pending.Add(new LogLine("[Лаунчер] Журнал временно недоступен. " + exception.Message, true));
            readWarning = true;
            return true;
        }
    }

    private void ReadByte(byte value)
    {
        if (value == '\n' || value == '\r')
        {
            if (value != '\n' || !afterCarriageReturn) ReadLine();
            afterCarriageReturn = value == '\r';
            return;
        }

        afterCarriageReturn = false;
        line.Add(value);
        if (line.Count >= readBuffer.Length) ReadLine();
    }

    private void ReadLine()
    {
        byte[] bytes = line.ToArray();
        line.Clear();
        string text;
        try { text = Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { text = Oem.GetString(bytes); }
        text = text.TrimStart('\ufeff');
        if (text.IndexOf('\x1b') >= 0) text = Ansi.Replace(text, "");
        bool error = ErrorLine.IsMatch(text) || LaunchDiagnostics.Describe(text) != null;
        sawError |= error;
        pending.Add(new LogLine(text, error));
        Match match = ServerAddress.Match(text);
        if (!match.Success) return;
        Uri address = LocalAddress(match.Groups[1].Value.Replace(@"\:", ":"));
        if (address == null || address == candidate) return;
        candidate = address;
        if (files != null)
        {
            try { SessionFiles.Write(files.Address, address.AbsoluteUri); }
            catch (Exception) { }
        }
        probe = null;
        nextProbe = DateTime.MinValue;
    }

    private static Uri LocalAddress(string text)
    {
        Uri address;
        if (!Uri.TryCreate(text, UriKind.Absolute, out address) ||
            (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps) ||
            address.UserInfo.Length != 0) return null;

        string host = address.DnsSafeHost.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return address;
        IPAddress ip;
        if (!IPAddress.TryParse(host, out ip)) return null;
        if (IPAddress.Any.Equals(ip)) return new UriBuilder(address) { Host = "127.0.0.1" }.Uri;
        if (IPAddress.IPv6Any.Equals(ip)) return new UriBuilder(address) { Host = "::1" }.Uri;
        if (IPAddress.IsLoopback(ip)) return address;
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(network => network.GetIPProperties().UnicastAddresses
                .Any(local => local.Address.Equals(ip))) ? address : null;
        }
        catch (NetworkInformationException) { return null; }
    }

    private void CheckReadiness()
    {
        if (candidate == null || candidate == Address) return;
        if (probe != null)
        {
            if (!probe.IsCompleted) return;
            bool available = probe.Status == TaskStatus.RanToCompletion && probe.Result;
            probe = null;
            if (available)
            {
                Address = candidate;
                Phase = LaunchPhase.Ready;
                Status = "Stable Diffusion готова к работе";
                pending.Add(new LogLine("[Лаунчер] Локальный адрес " + Address.AbsoluteUri));
                SaveReadiness();
            }
            return;
        }

        if (DateTime.UtcNow < nextProbe) return;
        nextProbe = DateTime.UtcNow.AddSeconds(1);
        Uri address = candidate;
        probe = Task.Run(() => Responds(address));
    }

    private void SaveReadiness()
    {
        if (files == null || details.IsBenchmark || File.Exists(files.Ready)) return;
        try
        {
            string version = SessionTools.LoggedWebUiVersion(LogPath) ?? StartupWebUiVersion;
            SessionFiles.Write(files.Ready, version ?? "");
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { }
    }

    private static bool Responds(Uri address)
    {
        try
        {
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.Method = "HEAD";
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = 900;
            using (var response = (HttpWebResponse)request.GetResponse())
                return (int)response.StatusCode < 500;
        }
        catch (WebException exception)
        {
            // HTTP auth and API-only endpoints may return 401 or 405 to a bare readiness check.
            using (var response = exception.Response as HttpWebResponse)
                return exception.Status == WebExceptionStatus.TrustFailure ||
                    (response != null && (int)response.StatusCode < 500);
        }
    }

    private void Finish(int? exitCode, bool stopped)
    {
        Dispose();
        Deferred = DeferredAction.None;
        finishedReading = true;
        probe = null;
        Address = null;
        if (stopped)
        {
            Phase = LaunchPhase.Stopped;
            Status = "Stable Diffusion остановлена";
            pending.Add(new LogLine("[Лаунчер] " + Status + "."));
            return;
        }

        bool failure = exitCode.GetValueOrDefault() != 0 || (Phase != LaunchPhase.Ready && sawError) || RunObserved && RecoveryLimit > 0;
        Phase = failure ? LaunchPhase.Failed : LaunchPhase.Finished;
        Status = failure ? "Запуск завершился с ошибкой" : "Процесс Stable Diffusion завершён";
        string exitDetail = exitCode.HasValue ? "Код выхода " + exitCode + "." : "Код выхода недоступен.";
        if (failure) LastFailure = Status + ". " + exitDetail;
        pending.Add(new LogLine("[Лаунчер] " + Status + ". " + exitDetail, failure));
    }

    public void Dispose()
    {
        process?.Dispose();
        process = null;
        legacyJob?.Dispose();
        legacyJob = null;
    }
}
