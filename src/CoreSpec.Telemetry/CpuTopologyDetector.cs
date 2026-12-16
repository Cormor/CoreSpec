using System.Buffers.Binary;
using CoreSpec.Native;
using Microsoft.Win32;

namespace CoreSpec.Telemetry;

public static class CpuTopologyDetector
{
    public static CpuTopology Detect() => Detect(out _);

    internal static CpuTopology Detect(out ProcessorGroupPlan plan)
    {
        plan = ProcessorGroupPlan.Detect();
        return Build(ReadCpuBrand(), plan, ReadCpuSets(), ReadPowerInformation(plan), Environment.ProcessorCount);
    }

    internal static CpuTopology Build(string brand, ProcessorGroupPlan plan, ReadOnlySpan<byte> records,
        ReadOnlySpan<PROCESSOR_POWER_INFORMATION> power, int fallbackCount)
    {
        var raw = ParseCpuSets(records, plan);
        var nominal = MapNominalMhz(plan, power);
        bool verified = raw.Count > 0 && plan.GroupCount > 0;
        if (raw.Count == 0)
        {
            // No physical-core grouping or writable identity can be inferred from counts.
            foreach (var segment in plan.Segments)
                for (int bit = 0; bit < segment.Count; bit++)
                    raw.Add(new RawCpuSet(0, segment.Group, bit, -1, 0, 0));

            if (raw.Count == 0)
            {
                // Capacity only. Without verified active groups, class 8 is unavailable.
                int capacity = Math.Clamp(fallbackCount, 1, ushort.MaxValue * 64);
                for (int i = 0; i < capacity; i++)
                    raw.Add(new RawCpuSet(0, (ushort)(i / 64), i % 64, -1, 0, 0));
            }
        }

        byte maxClass = raw.Max(c => c.EfficiencyClass);
        bool mixed = raw.Any(c => c.EfficiencyClass != maxClass);
        int p = 0, e = 0;
        var cores = new List<CoreTopologyInfo>(raw.Count);
        for (int slot = 0; slot < raw.Count; slot++)
        {
            var item = raw[slot];
            CoreClusterType cluster = !mixed ? CoreClusterType.Unified :
                item.EfficiencyClass == maxClass ? CoreClusterType.Performance : CoreClusterType.Efficiency;
            string label = cluster switch
            {
                CoreClusterType.Performance => $"P{p++}",
                CoreClusterType.Efficiency => $"E{e++}",
                _ => $"C{item.LogicalIndex}"
            };
            cores.Add(new CoreTopologyInfo(item.LogicalIndex, item.CoreIndex, item.EfficiencyClass,
                cluster, label, nominal.Length == 0 ? 0u : nominal[slot], verified ? item.Id : 0u,
                item.Group, item.Bit, item.LastLevelCacheIndex));
        }

        int physical = raw[0].CoreIndex < 0 ? 0 : raw.Select(c => (c.Group, c.CoreIndex)).Distinct().Count();
        double baseGhz = nominal.Length == 0 ? 0 : Math.Round(nominal.Max() / 1000.0, 2);
        return new CpuTopology(brand, cores.Count, physical, mixed, p, e, baseGhz, cores);
    }

    private readonly record struct RawCpuSet(uint Id, ushort Group, int Bit, int CoreIndex,
        byte LastLevelCacheIndex, byte EfficiencyClass)
    {
        internal int LogicalIndex => Group * 64 + Bit;
    }

    private static List<RawCpuSet> ParseCpuSets(ReadOnlySpan<byte> data, ProcessorGroupPlan plan)
    {
        var rows = new List<RawCpuSet>();
        var ids = new HashSet<uint>();
        while (!data.IsEmpty)
        {
            if (data.Length < 8) return new();
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data);
            if (size < 8 || size > data.Length) return new();
            // Unknown future record types are skipped by their declared size.
            if (BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) == 0)
            {
                if (size < 32) return new();
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
                ushort group = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
                if (id == 0 || !ids.Add(id) || data[14] >= 64 || data[15] >= 64) return new();
                rows.Add(new RawCpuSet(id, group, data[14], data[15], data[16], data[18]));
            }
            data = data[(int)size..];
        }

        if (plan.GroupCount != 0 && rows.Count != plan.LogicalProcessorCount) return new();
        rows.Sort(static (a, b) => a.LogicalIndex.CompareTo(b.LogicalIndex));
        int groupIndex = 0, bit = 0;
        foreach (var row in rows)
        {
            if (row.Group != groupIndex)
            {
                if (bit == 0 || row.Group != groupIndex + 1) return new();
                groupIndex++;
                bit = 0;
            }
            if (row.Bit != bit++) return new();
            if (plan.GroupCount != 0 &&
                (groupIndex >= plan.GroupCount || row.Bit >= plan.Segments[groupIndex].Count)) return new();
        }
        return rows;
    }

    private static unsafe byte[] ReadCpuSets()
    {
        try
        {
            Kernel32Api.GetSystemCpuSetInformation(IntPtr.Zero, 0, out uint needed, IntPtr.Zero, 0);
            if (needed == 0 || needed > 4 * 1024 * 1024) return Array.Empty<byte>();
            byte[] buffer = new byte[needed];
            fixed (byte* ptr = buffer)
            {
                if (!Kernel32Api.GetSystemCpuSetInformation((IntPtr)ptr, needed, out uint returned, IntPtr.Zero, 0)
                    || returned > needed) return Array.Empty<byte>();
                return returned == needed ? buffer : buffer[..(int)returned];
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return Array.Empty<byte>();
        }
    }

    private static unsafe PROCESSOR_POWER_INFORMATION[] ReadPowerInformation(ProcessorGroupPlan plan)
    {
        // This API supplies Number but not Group. Never assume its numbering
        // matches group * 64 + bit or even a dense cross-group ordering.
        if (plan.GroupCount != 1) return Array.Empty<PROCESSOR_POWER_INFORMATION>();
        var records = new PROCESSOR_POWER_INFORMATION[plan.LogicalProcessorCount];
        try
        {
            fixed (PROCESSOR_POWER_INFORMATION* buffer = records)
            {
                uint bytes = checked((uint)(records.Length * sizeof(PROCESSOR_POWER_INFORMATION)));
                if (NtApi.CallNtPowerInformation(NativeConstants.ProcessorInformation, IntPtr.Zero, 0,
                    (IntPtr)buffer, bytes) == NativeConstants.STATUS_SUCCESS)
                    return records;
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { }
        return Array.Empty<PROCESSOR_POWER_INFORMATION>();
    }

    private static uint[] MapNominalMhz(ProcessorGroupPlan plan, ReadOnlySpan<PROCESSOR_POWER_INFORMATION> power)
    {
        if (plan.GroupCount != 1 || power.Length != plan.LogicalProcessorCount) return Array.Empty<uint>();
        var result = new uint[power.Length];
        foreach (var record in power)
        {
            if (record.Number >= result.Length || record.MaxMhz == 0 || result[record.Number] != 0)
                return Array.Empty<uint>();
            result[record.Number] = record.MaxMhz;
        }
        return result;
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
        return "x64 Processor";
    }
}
