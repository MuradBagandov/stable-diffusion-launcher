using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

internal sealed class AdvisorGpu
{
    internal readonly string Name;
    internal readonly uint Vendor;
    internal readonly double MemoryGiB;
    internal readonly ulong? AdapterId;

    internal AdvisorGpu(string name, uint vendor, double memoryGiB) : this(name, vendor, memoryGiB, null) { }

    internal AdvisorGpu(string name, uint vendor, double memoryGiB, ulong? adapterId)
    {
        Name = name;
        Vendor = vendor;
        MemoryGiB = memoryGiB;
        AdapterId = adapterId;
    }

    public override string ToString()
    {
        return Name + (MemoryGiB >= 1 ? " · " + MemoryGiB.ToString("0.#") + " ГБ выделенной VRAM" : " · объём выделенной VRAM не определён");
    }
}

internal static class AdvisorHardware
{
    internal static string Summary(out double memoryGiB)
    {
        string cpu = "Процессор";
        try
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                cpu = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? cpu;
        }
        catch (Exception exception) when (exception is System.IO.IOException || exception is UnauthorizedAccessException ||
            exception is System.Security.SecurityException) { }
        memoryGiB = GetPhysicallyInstalledSystemMemory(out ulong kib) ? kib / 1048576d : 0;
        string ram = memoryGiB > 0 ? memoryGiB.ToString("0.#") + " ГБ" : "не определена";
        return cpu + " · " + Environment.ProcessorCount + " логических ЦП · ОЗУ " + ram;
    }

    internal static List<AdvisorGpu> VideoAdapters()
    {
        var adapters = new List<AdvisorGpu>();
        Guid factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        try
        {
            if (CreateDXGIFactory1(ref factoryId, out IntPtr factory) < 0 || factory == IntPtr.Zero) return adapters;
            try
            {
                var enumerate = Method<EnumAdapters1>(factory, 12); // IDXGIFactory1::EnumAdapters1
                for (uint index = 0; enumerate(factory, index, out IntPtr adapter) == 0 && adapter != IntPtr.Zero; index++)
                {
                    try
                    {
                        if (Method<GetDesc1>(adapter, 10)(adapter, out AdapterDescription details) == 0 && (details.Flags & 2) == 0)
                            adapters.Add(new AdvisorGpu(details.Description.Trim(), details.VendorId,
                                details.DedicatedVideoMemory.ToUInt64() / 1073741824d, (ulong)details.AdapterIdHigh << 32 | details.AdapterIdLow));
                    }
                    finally { Marshal.Release(adapter); }
                }
            }
            finally { Marshal.Release(factory); }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        return adapters;
    }

    private static T Method<T>(IntPtr instance, int index) where T : Delegate
    {
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), index * IntPtr.Size));
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalKilobytes);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid interfaceId, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1(IntPtr factory, uint index, out IntPtr adapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1(IntPtr adapter, out AdapterDescription description);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Description;
        internal uint VendorId, DeviceId, SubSystemId, Revision;
        internal UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        internal uint AdapterIdLow, AdapterIdHigh, Flags;
    }
}
