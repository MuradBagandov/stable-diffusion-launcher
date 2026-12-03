using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

internal sealed class GpuCounters : IDisposable
{
    private const uint MoreData = 0x800007d2;
    private const uint DoubleFormat = 0x00000200;
    private IntPtr query, engines, memory;

    internal GpuCounters()
    {
        try
        {
            if (PdhOpenQuery(null, UIntPtr.Zero, out query) != 0) return;
            if (PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", UIntPtr.Zero, out engines) != 0)
                engines = IntPtr.Zero;
            if (PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Dedicated Usage", UIntPtr.Zero, out memory) != 0)
                memory = IntPtr.Zero;
            if (engines == IntPtr.Zero && memory == IntPtr.Zero) Dispose();
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { Dispose(); }
    }

    internal GpuReading Sample(HashSet<int> tracked)
    {
        if (query == IntPtr.Zero || tracked.Count == 0 || PdhCollectQueryData(query) != 0)
            return new GpuReading();
        return new GpuReading
        {
            Engines = Read(engines, tracked),
            Memory = Read(memory, tracked)
        };
    }

    private static Dictionary<int, Dictionary<string, double>> Read(IntPtr counter, HashSet<int> tracked)
    {
        if (counter == IntPtr.Zero) return null;
        uint length = 0, count = 0;
        uint status = PdhGetFormattedCounterArray(counter, DoubleFormat, ref length, out count, IntPtr.Zero);
        if (status != MoreData || length == 0 || length > int.MaxValue) return null;
        IntPtr buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (PdhGetFormattedCounterArray(counter, DoubleFormat, ref length, out count, buffer) != 0) return null;
            var result = new Dictionary<int, Dictionary<string, double>>();
            bool valid = false;
            int stride = Marshal.SizeOf(typeof(CounterItem));
            for (int i = 0; i < count && (long)(i + 1) * stride <= length; i++)
            {
                var item = (CounterItem)Marshal.PtrToStructure(IntPtr.Add(buffer, i * stride), typeof(CounterItem));
                if (item.Value.Status > 1 || item.Value.Number < 0 ||
                    double.IsNaN(item.Value.Number) || double.IsInfinity(item.Value.Number)) continue;
                valid = true;
                string name = Marshal.PtrToStringUni(item.Name);
                int pid;
                if (name == null || !name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) continue;
                int split = name.IndexOf('_', 4);
                if (split < 0 || !int.TryParse(name.Substring(4, split - 4), out pid) || !tracked.Contains(pid)) continue;
                Dictionary<string, double> values;
                if (!result.TryGetValue(pid, out values))
                    result.Add(pid, values = new Dictionary<string, double>());
                values[name.Substring(split + 1)] = item.Value.Number;
            }
            return valid ? result : null;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        if (query == IntPtr.Zero) return;
        PdhCloseQuery(query);
        query = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        internal uint Status;
        internal double Number;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        internal IntPtr Name;
        internal CounterValue Value;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string source, UIntPtr user, out IntPtr query);

    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string path, UIntPtr user, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint length, out uint count, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}

internal sealed class GpuReading
{
    internal Dictionary<int, Dictionary<string, double>> Engines, Memory;
}
