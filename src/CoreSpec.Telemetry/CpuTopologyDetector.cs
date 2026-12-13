using System.Runtime.InteropServices;
using CoreSpec.Native;
using Microsoft.Win32;

namespace CoreSpec.Telemetry;

public static class CpuTopologyDetector
{
    public static unsafe CpuTopology Detect()
    {
        string brand = ReadCpuBrand();

        // 1. Read SYSTEM_CPU_SET_INFORMATION first to obtain true full-machine logical core count
        // (Environment.ProcessorCount in .NET 6 reflects current process affinity mask, which may be restricted!)
        var rawCores = ReadCpuSets();
        int logicalCount = rawCores.Count > 0 ? rawCores.Count : Math.Max(1, Environment.ProcessorCount);

        // 2. Read nominal MaxMhz for ALL machine logical cores via CallNtPowerInformation(11)
        uint[] maxMhzByCore = ReadNominalMaxMhz(logicalCount);

        if (rawCores.Count == 0)
        {
            // Safe fallback if API unavailable on older SKU
            var fallback = new List<CoreTopologyInfo>(logicalCount);
            for (int i = 0; i < logicalCount; i++)
            {
                uint mhz = i < maxMhzByCore.Length ? maxMhzByCore[i] : 3000;
                fallback.Add(new CoreTopologyInfo(i, i, 0, CoreClusterType.Unified, $"C{i}", mhz, 0u, (ushort)(i / 64), i % 64, 0));
            }
            double baseGhzFallback = fallback.Count > 0 ? Math.Round(fallback.Max(c => c.NominalMaxMhz) / 1000.0, 2) : 3.0;
            return new CpuTopology(brand, logicalCount, logicalCount, false, 0, 0, baseGhzFallback, fallback);
        }

        // Group by EfficiencyClass: if >1 distinct values, highest EfficiencyClass = P-Core, others = E-Core
        var distinctClasses = rawCores.Select(c => c.EfficiencyClass).Distinct().OrderBy(x => x).ToList();
        bool isHeterogeneous = distinctClasses.Count > 1;
        byte maxEffClass = distinctClasses[^1];

        var sorted = rawCores.OrderBy(c => c.LogicalIndex).ToList();
        var cores = new List<CoreTopologyInfo>(sorted.Count);
        int pIdx = 0;
        int eIdx = 0;

        foreach (var item in sorted)
        {
            CoreClusterType cluster;
            string label;
            if (isHeterogeneous)
            {
                if (item.EfficiencyClass == maxEffClass)
                {
                    cluster = CoreClusterType.Performance;
                    label = $"P{pIdx++}";
                }
                else
                {
                    cluster = CoreClusterType.Efficiency;
                    label = $"E{eIdx++}";
                }
            }
            else
            {
                cluster = CoreClusterType.Unified;
                label = $"C{item.LogicalIndex}";
            }

            uint mhz = item.LogicalIndex < maxMhzByCore.Length ? maxMhzByCore[item.LogicalIndex] : 3000;
            cores.Add(new CoreTopologyInfo(
                item.LogicalIndex, item.CoreIndex, item.EfficiencyClass, cluster, label, mhz,
                CpuSetId: item.Id, Group: item.Group, LogicalProcessorIndex: item.LocalLogicalIndex, LastLevelCacheIndex: item.LastLevelCacheIndex));
        }

        int physicalCores = sorted.Select(c => (c.Group, c.CoreIndex)).Distinct().Count();
        if (physicalCores <= 0) physicalCores = cores.Count;

        double baseGhz = cores.Count > 0 ? Math.Round(cores.Max(c => c.NominalMaxMhz) / 1000.0, 2) : 3.0;
        if (baseGhz <= 0.1) baseGhz = 3.0;

        return new CpuTopology(
            CpuBrand: brand,
            LogicalCoreCount: cores.Count,
            PhysicalCoreCount: physicalCores,
            IsHeterogeneous: isHeterogeneous,
            PCoreCount: pIdx,
            ECoreCount: eIdx,
            BaseClockGhz: baseGhz,
            Cores: cores);
    }

    private readonly record struct RawCpuSet(uint Id, ushort Group, int LogicalIndex, int LocalLogicalIndex, int CoreIndex, byte LastLevelCacheIndex, byte EfficiencyClass);

    private static unsafe List<RawCpuSet> ReadCpuSets()
    {
        var result = new List<RawCpuSet>();
        Kernel32Api.GetSystemCpuSetInformation(IntPtr.Zero, 0, out uint needed, IntPtr.Zero, 0);
        if (needed == 0 || needed > 4 * 1024 * 1024)
            return result;

        IntPtr buf = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!Kernel32Api.GetSystemCpuSetInformation(buf, needed, out uint returned, IntPtr.Zero, 0))
                return result;

            byte* ptr = (byte*)buf;
            uint offset = 0;
            while (offset + 24 <= returned)
            {
                uint size = *(uint*)(ptr + offset);
                uint type = *(uint*)(ptr + offset + 4);
                if (size < 24 || offset + size > returned)
                    break;

                if (type == 0) // CpuSetInformation
                {
                    // Exact Windows SDK SYSTEM_CPU_SET_INFORMATION layout:
                    // +0 Size (4), +4 Type (4), +8 Id (4), +12 Group (2),
                    // +14 LogicalProcessorIndex (1), +15 CoreIndex (1),
                    // +16 LastLevelCacheIndex (1), +17 NumaNodeIndex (1), +18 EfficiencyClass (1)
                    uint id = *(uint*)(ptr + offset + 8);
                    ushort group = *(ushort*)(ptr + offset + 12);
                    byte logicalIdx = *(ptr + offset + 14);
                    byte coreIdx = *(ptr + offset + 15);
                    byte llcIdx = *(ptr + offset + 16);
                    byte effClass = *(ptr + offset + 18);
                    int globalLogical = group * 64 + logicalIdx;
                    result.Add(new RawCpuSet(id, group, globalLogical, logicalIdx, coreIdx, llcIdx, effClass));
                }

                offset += size;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }

        return result;
    }

    private static unsafe uint[] ReadNominalMaxMhz(int logicalCount)
    {
        uint[] res = new uint[logicalCount];
        int structSize = sizeof(PROCESSOR_POWER_INFORMATION);
        uint bufSize = (uint)(logicalCount * structSize);
        IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            int status = NtApi.CallNtPowerInformation(
                NativeConstants.ProcessorInformation,
                IntPtr.Zero,
                0,
                buf,
                bufSize);

            if (status == NativeConstants.STATUS_SUCCESS)
            {
                var arr = (PROCESSOR_POWER_INFORMATION*)buf;
                for (int i = 0; i < logicalCount; i++)
                {
                    uint idx = arr[i].Number;
                    if (idx < (uint)logicalCount)
                        res[idx] = arr[i].MaxMhz;
                    else
                        res[i] = arr[i].MaxMhz;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
        return res;
    }

    private static string ReadCpuBrand()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string? name = key?.GetValue("ProcessorNameString") as string;
            if (!string.IsNullOrWhiteSpace(name))
                return System.Text.RegularExpressions.Regex.Replace(name.Trim(), @"\s+", " ");
        }
        catch
        {
        }
        return $"x64 Processor ({Environment.ProcessorCount} Logical Cores)";
    }
}
