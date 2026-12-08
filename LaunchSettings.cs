using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class StartupProfile
{
    public string Name { get; set; }
    public string Arguments { get; set; }
    public override string ToString() { return Name; }
}

internal sealed class Installation
{
    public string BatchPath { get; set; }
    public string Draft { get; set; }
    public string Baseline { get; set; }
    public string PreviousArguments { get; set; }
    public override string ToString() { return Path.GetDirectoryName(BatchPath); }
}

internal sealed class LaunchSettings
{
    private static readonly string Location = Path.Combine(Path.GetDirectoryName(LauncherState.Location), "launch-settings.json");
    public List<Installation> Installations { get; set; } = new List<Installation>();
    public List<StartupProfile> Profiles { get; set; } = new List<StartupProfile>();
    public string SelectedProfile { get; set; }
    public string SelectedParameterProfile { get; set; }
    public bool Notifications { get; set; } = true;
    public bool GenerationNotifications { get; set; } = true;
    public bool GlobalHotkey { get; set; } = true;
    public int RecoveryLimit { get; set; }
    public bool StartAtLogon { get; set; }
    public string LogonBatch { get; set; }
    public string LogonProfile { get; set; }

    internal static LaunchSettings Read()
    {
        return File.Exists(Location) ? ReadJson<LaunchSettings>(Location) ?? new LaunchSettings() : new LaunchSettings();
    }

    internal Installation Find(string batchPath)
    {
        return Installations.FirstOrDefault(item => string.Equals(item.BatchPath, batchPath, StringComparison.OrdinalIgnoreCase));
    }

    internal Installation Remember(string batchPath)
    {
        Installation item = Find(batchPath);
        if (item != null) return item;
        item = new Installation { BatchPath = batchPath };
        Installations.Add(item);
        return item;
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Location));
        WriteJson(Location, this);
    }

    internal static T ReadJson<T>(string path)
    {
        return new JavaScriptSerializer().Deserialize<T>(File.ReadAllText(path, Encoding.UTF8));
    }

    internal static void WriteJson(string path, object value)
    {
        SessionFiles.Write(path, new JavaScriptSerializer().Serialize(value));
    }
}

internal sealed class SessionDetails
{
    public string Name { get; set; }
    public string Profile { get; set; }
    public string Arguments { get; set; }
    public string WebUiVersion { get; set; }
    public bool IsBenchmark { get; set; }
    public int RecoveryLimit { get; set; }
    public int RecoveryAttempt { get; set; }
    public List<ArgumentFinding> ArgumentFindings { get; set; }
}
