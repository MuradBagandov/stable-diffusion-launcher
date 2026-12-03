using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

internal sealed class ResourceTarget
{
    internal readonly LaunchSession Session;
    internal readonly Guid? JobId;
    internal readonly int? LegacyPid;
    internal readonly long LegacyStarted;

    internal ResourceTarget(LaunchSession session)
    {
        Session = session;
        JobId = session.JobId;
        LegacyPid = session.LegacyRootId;
        LegacyStarted = session.LegacyRootStarted;
    }
}

internal sealed class ProcessReading
{
    internal int Pid;
    internal string Name;
    internal double? Cpu, Ram, Gpu, Vram;
}

internal sealed class SessionReading
{
    internal LaunchSession Session;
    internal int? Count;
    internal bool Partial;
    internal readonly List<ProcessReading> Processes = new List<ProcessReading>();
    internal double? Cpu, Ram, Gpu, Vram;
    internal ulong? GpuAdapterId;
}

internal sealed class SessionResources : IDisposable
{
    private static readonly Regex AdapterInstance = new Regex(@"^luid_0x([0-9a-f]{1,8})_0x([0-9a-f]{1,8})_", RegexOptions.IgnoreCase);
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        internal uint Size, PageFaultCount;
        internal UIntPtr PeakWorkingSetSize, WorkingSetSize;
        internal UIntPtr QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage;
        internal UIntPtr QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage;
        internal UIntPtr PagefileUsage, PeakPagefileUsage;
    }

    [DllImport("psapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, ref MemoryCounters counters, uint size);

    private sealed class CpuSample
    {
        internal long Started, ProcessorTicks, Timestamp;
    }

    private Dictionary<int, CpuSample> previous = new Dictionary<int, CpuSample>();
    private GpuCounters gpu;

    internal List<SessionReading> Sample(IList<ResourceTarget> targets)
    {
        var current = new Dictionary<int, CpuSample>();
        SessionProcessTree tree = targets.Any(target => target.JobId.HasValue) ? SessionProcessTree.Read() : null;
        var readings = targets.Select(target => Measure(target, tree, current)).ToList();
        var ids = new HashSet<int>(readings.SelectMany(item => item.Processes).Select(item => item.Pid));
        previous = current;

        if (gpu == null && ids.Count > 0) gpu = new GpuCounters();
        GpuReading graphics = gpu?.Sample(ids) ?? new GpuReading();
        foreach (SessionReading item in readings)
        {
            foreach (ProcessReading process in item.Processes)
            {
                process.Gpu = BusiestEngine(graphics.Engines, new[] { process.Pid });
                process.Vram = SumGpuMemory(graphics.Memory, new[] { process.Pid });
            }
            if (item.Processes.Count != 0)
            {
                var pids = item.Processes.Select(process => process.Pid).ToArray();
                item.Cpu = SumKnown(item.Processes.Select(process => process.Cpu), 100);
                item.Ram = SumKnown(item.Processes.Select(process => process.Ram), double.MaxValue);
                item.Gpu = BusiestEngine(graphics.Engines, pids);
                item.Vram = SumGpuMemory(graphics.Memory, pids);
                item.GpuAdapterId = UsedAdapter(graphics.Memory ?? graphics.Engines, pids);
            }
        }
        return readings;
    }

    private SessionReading Measure(ResourceTarget target, SessionProcessTree tree, Dictionary<int, CpuSample> current)
    {
        var reading = new SessionReading { Session = target.Session };
        try
        {
            using (LaunchJob job = target.JobId.HasValue ? LaunchJob.Open(target.JobId.Value) : null)
            {
                if (job != null)
                {
                    int[] ids = tree.WebUiProcesses(job.ProcessIds()).OrderBy(id => id).ToArray();
                    reading.Count = ids.Length;
                    foreach (int id in ids) ReadProcess(reading, id, job, 0, current);
                    reading.Partial = reading.Processes.Count != reading.Count;
                    return reading;
                }
            }
        }
        catch (Win32Exception) { }

        if (target.LegacyPid.HasValue)
        {
            reading.Partial = true;
            ReadProcess(reading, target.LegacyPid.Value, null, target.LegacyStarted, current);
            if (reading.Processes.Count > 0) reading.Count = reading.Processes.Count;
        }
        return reading;
    }

    private void ReadProcess(SessionReading reading, int id, LaunchJob job, long legacyStarted,
        Dictionary<int, CpuSample> current)
    {
        try
        {
            using (Process process = Process.GetProcessById(id))
            {
                if (process.HasExited || (job != null && !job.Contains(process))) return;
                long started = process.StartTime.ToUniversalTime().Ticks;
                if (job == null && started != legacyStarted) return;
                var snapshot = new CpuSample
                {
                    Started = started, ProcessorTicks = process.TotalProcessorTime.Ticks,
                    Timestamp = Stopwatch.GetTimestamp()
                };
                double? cpu = null;
                CpuSample earlier;
                if (previous.TryGetValue(id, out earlier) && earlier.Started == started &&
                    snapshot.Timestamp > earlier.Timestamp && snapshot.ProcessorTicks >= earlier.ProcessorTicks)
                {
                    double elapsed = (snapshot.Timestamp - earlier.Timestamp) / (double)Stopwatch.Frequency;
                    double spent = (snapshot.ProcessorTicks - earlier.ProcessorTicks) / (double)TimeSpan.TicksPerSecond;
                    cpu = Math.Min(100, 100 * spent / elapsed / Environment.ProcessorCount);
                }
                current[id] = snapshot;
                reading.Processes.Add(new ProcessReading
                {
                    Pid = id, Name = process.ProcessName, Cpu = cpu, Ram = ReadWorkingSet(process)
                });
            }
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    private static double? ReadWorkingSet(Process process)
    {
        var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf(typeof(MemoryCounters)) };
        if (!GetProcessMemoryInfo(process.Handle, ref counters, counters.Size)) return null;
        return counters.WorkingSetSize.ToUInt64();
    }

    private static double? SumKnown(IEnumerable<double?> values, double maximum)
    {
        double?[] snapshot = values.ToArray();
        if (snapshot.Any(value => !value.HasValue)) return null;
        return Math.Min(maximum, snapshot.Sum(value => value.GetValueOrDefault()));
    }

    private static IEnumerable<KeyValuePair<string, double>> Instances(Dictionary<int, Dictionary<string, double>> source, int pid)
    {
        Dictionary<string, double> values;
        return source.TryGetValue(pid, out values) ? values : Enumerable.Empty<KeyValuePair<string, double>>();
    }

    private static double? BusiestEngine(Dictionary<int, Dictionary<string, double>> source, IEnumerable<int> ids)
    {
        if (source == null) return null;
        return Math.Min(100, ids.SelectMany(id => Instances(source, id)).GroupBy(engine => engine.Key)
            .Select(engine => engine.Sum(item => item.Value)).DefaultIfEmpty(0).Max());
    }

    private static double? SumGpuMemory(Dictionary<int, Dictionary<string, double>> source, IEnumerable<int> ids)
    {
        return source == null ? (double?)null : ids.SelectMany(id => Instances(source, id)).Sum(item => item.Value);
    }

    private static ulong? UsedAdapter(Dictionary<int, Dictionary<string, double>> source, IEnumerable<int> ids)
    {
        if (source == null) return null;
        var adapters = ids.SelectMany(id => Instances(source, id)).Where(item => item.Value > 0)
            .Select(item => AdapterInstance.Match(item.Key)).Where(match => match.Success)
            .Select(match => (ulong)uint.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) << 32 |
                uint.Parse(match.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).Distinct().Take(2).ToArray();
        return adapters.Length == 1 ? adapters[0] : (ulong?)null;
    }

    public void Dispose()
    {
        gpu?.Dispose();
    }
}
