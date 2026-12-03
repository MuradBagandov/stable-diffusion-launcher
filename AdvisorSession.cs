using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

internal sealed class AdvisorSession
{
    private static readonly Regex TorchVersion = new Regex(@"^\s*(?:py)?torch(?:\s+version)?\s*[:=]+\s*(\d+(?:\.\d+)+(?:[+.-][\w.-]+)?)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex DeviceName = new Regex(@"^\s*(?:torch\s+)?device\s*:\s*([^\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex AttentionName = new Regex(@"Applying attention optimization:\s*([\w-]+)", RegexOptions.IgnoreCase);
    internal readonly LaunchSession Session;
    internal readonly string[] Errors;
    internal readonly SessionReading Resources;
    internal readonly double? PeakRam, PeakVram;
    internal readonly List<ArgumentToken> Arguments;
    internal readonly string Status, Generation, Caption;
    internal readonly bool MatchesDraft;
    internal string Version, Torch, Device, Attention, Checkpoint, AttentionSetting;

    internal AdvisorSession(LaunchSession session, string batchPath, LaunchJournal journal, ResourceOverview monitor)
    {
        Session = session;
        Caption = session.Caption;
        MatchesDraft = string.Equals(session.BatchPath, batchPath, StringComparison.OrdinalIgnoreCase);
        Status = session.Status;
        Generation = session.Generation?.Text;
        Resources = monitor.LatestReading(session);
        PeakRam = monitor.PeakMemory(session, false);
        PeakVram = monitor.PeakMemory(session, true);
        Errors = journal.AdvisorErrors();
        if (Errors.Length == 0 && !string.IsNullOrWhiteSpace(session.LastFailure)) Errors = new[] { session.LastFailure };
        Attention = journal.AdvisorAttention();
        Version = session.StartupWebUiVersion;
        try { if (session.Arguments != null) Arguments = ArgumentText.Parse(session.Arguments); }
        catch (FormatException) { }
    }

    internal async Task LoadDetails()
    {
        string logPath = Session.LogPath;
        var logTask = Task.Run(() => ReadHeader(logPath));
        var optionsTask = Session.ReadAdvisorOptions();
        string header = await logTask;
        Version = SessionTools.ExtractWebUiVersion(header) ?? Version;
        Torch = MatchText(TorchVersion, header);
        Device = MatchText(DeviceName, header);
        if (Attention == null) Attention = AttentionFromLog(header);
        var options = await optionsTask;
        if (options == null) return;
        if (options.TryGetValue("sd_model_checkpoint", out object checkpoint)) Checkpoint = checkpoint as string;
        if (options.TryGetValue("cross_attention_optimization", out object attention)) AttentionSetting = attention as string;
    }

    internal AdvisorGpu FindGpu(IEnumerable<AdvisorGpu> adapters)
    {
        AdvisorGpu detected = Resources?.GpuAdapterId is ulong id ? adapters.FirstOrDefault(adapter => adapter.AdapterId == id) : null;
        if (detected != null || string.IsNullOrEmpty(Device)) return detected;
        var names = adapters.Where(adapter => Device.IndexOf(adapter.Name, StringComparison.OrdinalIgnoreCase) >= 0).Take(2).ToArray();
        return names.Length == 1 ? names[0] : null;
    }

    internal static string AttentionFromLog(string line) { return MatchText(AttentionName, line); }

    private static string MatchText(Regex pattern, string content)
    {
        Match match = pattern.Matches(content).Cast<Match>().LastOrDefault();
        return match?.Groups[1].Value.Trim();
    }

    private static string ReadHeader(string path)
    {
        try { return SessionTools.ReadLogHeader(path); }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException) { return ""; }
    }

    public override string ToString() { return Caption + (MatchesDraft ? "" : " · другая установка"); }
}
