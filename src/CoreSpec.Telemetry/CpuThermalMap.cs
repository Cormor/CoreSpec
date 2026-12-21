using CoreSpec.Native;

namespace CoreSpec.Telemetry;

// HWiNFO core labels identify physical cores, not the logical-thread labels
// drawn by the console. The shared readings carry no Windows group identity.
internal sealed class CpuThermalMap
{
    private readonly record struct Address(int Physical, string? LocalKey, string? AbsoluteKey, string? Origin);
    private readonly Address[] _bySlot = Array.Empty<Address>();

    internal CpuThermalMap(CpuTopology topology, int groups)
    {
        if (groups != 1 || topology.PhysicalCoreCount <= 0) return;

        var cores = topology.Cores;
        var addresses = new Address[cores.Count];
        var ordinals = new Dictionary<int, (CoreClusterType Cluster, Address Address)>();
        int nextP = 0, nextE = 0;
        for (int i = 0; i < cores.Count; i++)
        {
            var core = cores[i];
            if (core.Group != 0 || core.CoreIndex < 0 || core.LogicalIndex != i) return;
            if (!ordinals.TryGetValue(core.CoreIndex, out var entry))
            {
                var address = core.Cluster switch
                {
                    CoreClusterType.Performance => new Address(core.CoreIndex, $"P{nextP++}", $"P{core.CoreIndex}", "P0"),
                    CoreClusterType.Efficiency => new Address(core.CoreIndex, $"E{nextE++}", $"E{core.CoreIndex}", "E0"),
                    _ => new Address(core.CoreIndex, null, null, null)
                };
                entry = (core.Cluster, address);
                ordinals.Add(core.CoreIndex, entry);
            }
            if (entry.Cluster != core.Cluster) return;
            addresses[i] = entry.Address;
        }
        if (ordinals.Count == topology.PhysicalCoreCount) _bySlot = addresses;
    }

    internal double? Lookup(int slot, CoreSample sample, CpuThermalSnapshot temperatures)
    {
        if ((uint)slot >= _bySlot.Length || sample.Index != slot)
            return null;
        if (temperatures.TempSource == "afterburner")
        {
            // Afterburner exports 1-based CPU1..CPUN (mapped to 0-based keys) without SMT topology metadata.
            // Only populate per-core readings when entries cover every logical slot (single-group, non-HT);
            // otherwise keep PackageTempC only to avoid mis-mapping sibling threads.
            if (temperatures.CoreTempsC.Count >= _bySlot.Length &&
                temperatures.CoreTempsC.TryGetValue(sample.Index, out double abValue))
            {
                return abValue;
            }
            return null;
        }
        if (temperatures.TempSource != "hwinfo")
            return null;
        var address = _bySlot[slot];
        if (temperatures.ClusterCoreTempsC is { } clusters && address.LocalKey != null)
        {
            // Some providers number E cores relative to E0, others use the
            // physical number. A missing E0 alone is not proof of either.
            if (clusters.ContainsKey(address.Origin!) || address.LocalKey == address.AbsoluteKey)
            {
                if (clusters.TryGetValue(address.LocalKey, out double clustered)) return clustered;
            }
        }
        return temperatures.CoreTempsC.TryGetValue(address.Physical, out double value) ? value : null;
    }

    internal CpuTelemetry Apply(CpuTelemetry cpu, CpuThermalSnapshot temperatures)
    {
        CoreSample[]? updated = null;
        for (int i = 0; i < cpu.Cores.Count; i++)
        {
            var core = cpu.Cores[i];
            double? reading = Lookup(i, core, temperatures);
            if (core.TempC == reading) continue;
            updated ??= cpu.Cores.ToArray();
            updated[i] = core with { TempC = reading };
        }
        if (updated == null && temperatures.PackageTempC == cpu.PackageTempC &&
            temperatures.TempSource == cpu.TempSource) return cpu;
        return cpu with
        {
            PackageTempC = temperatures.PackageTempC,
            Cores = updated ?? cpu.Cores,
            TempSource = temperatures.TempSource
        };
    }
}
