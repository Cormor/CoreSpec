using System.Diagnostics;
using Counter = CoreSpec.Native.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION;

namespace CoreSpec.Telemetry;

/// <summary>
/// Keeps a dense set of counters for all active processors. The engine serializes
/// reads and measurements; only fast-window invalidation can arrive on a UI thread.
/// </summary>
internal sealed class CpuTimeSampler
{
    private readonly CpuTopology _topology;
    private readonly Counter[] _previous;
    private readonly CpuPerfSlidingWindow _window;
    private bool _primed;
    internal Counter[] Buffer { get; }
    internal int WindowCount { get { lock (_window) return _window.Count; } }

    internal CpuTimeSampler(CpuTopology topology)
    {
        _topology = topology;
        Buffer = new Counter[topology.LogicalCoreCount];
        _previous = new Counter[Buffer.Length];
        _window = new CpuPerfSlidingWindow(Buffer.Length);
    }

    private bool Complete(int count) =>
        count > 0 && count == Buffer.Length && count == _topology.Cores.Count;

    internal void ClearWindow()
    {
        lock (_window) _window.Clear();
    }

    internal void Prime(int readCount)
    {
        ClearWindow();
        _primed = Complete(readCount);
        if (_primed) Buffer.CopyTo(_previous, 0);
    }

    internal static double? ProcessUtilityScale(CpuTelemetry cpu) =>
        cpu.TimeAvailable && cpu.TimePct > 1 && cpu.UtilityPct is double utility
            ? Math.Clamp(utility / cpu.TimePct, 0.5, 2.0) : null;

    internal CpuTelemetry Measure(int readCount, PdhSampleResult pdh, bool smooth, long ticks)
    {
        double? utility = pdh.CpuUtilityPct is double u && double.IsFinite(u) && u >= 0
            ? Math.Round(u, 1) : null;
        if (!Complete(readCount))
        {
            // A failed later group may have left a valid-looking prefix. Neither
            // return that prefix nor allow it to enter the next interval.
            Prime(0);
            return Missing(utility);
        }

        CpuTelemetry result;
        if (_primed)
        {
            var baseline = _previous;
            if (smooth)
            {
                lock (_window)
                {
                    if (_window.TryGetBaseline(ticks, Stopwatch.Frequency, out int count, out var values)
                        && Complete(count)) baseline = values;
                }
            }
            result = Delta(baseline, pdh.CorePerfPct, utility);
        }
        else result = Missing(utility);

        Buffer.CopyTo(_previous, 0);
        _primed = true;
        if (smooth)
        {
            lock (_window) _window.Record(ticks, Buffer, Stopwatch.Frequency);
        }
        return result;
    }

    private CpuTelemetry Missing(double? utility) => new(
        _topology.CpuBrand, _topology.LogicalCoreCount, _topology.PhysicalCoreCount,
        _topology.IsHeterogeneous, _topology.PCoreCount, _topology.ECoreCount, _topology.BaseClockGhz,
        null, 0, utility, 0, 0, 0, 0, 0, null, Array.Empty<CoreSample>()) { TimeAvailable = false };

    private CpuTelemetry Delta(Counter[] baseline, IReadOnlyDictionary<int, double> performance, double? utility)
    {
        double total = 0, active = 0, user = 0, kernel = 0, dpc = 0, isr = 0;
        double? frequencySum = 0;
        var cores = new CoreSample[Buffer.Length];
        bool progressed = false;
        for (int slot = 0; slot < cores.Length; slot++)
        {
            ref readonly var current = ref Buffer[slot];
            ref readonly var prior = ref baseline[slot];
            var info = _topology.Cores[slot];
            progressed |= current.KernelTime > prior.KernelTime || current.UserTime > prior.UserTime;
            CpuPerfSlidingWindow.ComputeDeltaBreakdown(in current, in prior,
                out var busyPct, out var userPct, out var kernelPct, out var dpcPct, out var isrPct,
                out var elapsed, out var busy, out var usr, out var sys, out var deferred, out var interrupts);
            total += elapsed;
            active += busy;
            user += usr;
            kernel += sys;
            dpc += deferred;
            isr += interrupts;

            double? frequency = info.NominalMaxMhz > 0 &&
                performance.TryGetValue(info.LogicalIndex, out double pct) && double.IsFinite(pct) && pct > 0
                ? Math.Round(info.NominalMaxMhz / 1000.0 * (pct / 100.0), 2) : null;
            frequencySum += frequency;
            string cluster = info.Cluster switch
            {
                CoreClusterType.Performance => "P",
                CoreClusterType.Efficiency => "E",
                _ => "U"
            };
            cores[slot] = new CoreSample(info.LogicalIndex, info.Label, cluster, Math.Round(busyPct, 1),
                Math.Round(userPct, 1), Math.Round(kernelPct, 1), Math.Round(dpcPct, 1), Math.Round(isrPct, 1),
                frequency, null);
        }
        if (!progressed) return Missing(utility);

        double Percentage(double part) => Math.Clamp(part * 100.0 / total, 0, 100);
        double time = Percentage(active);
        return new CpuTelemetry(_topology.CpuBrand, _topology.LogicalCoreCount, _topology.PhysicalCoreCount,
            _topology.IsHeterogeneous, _topology.PCoreCount, _topology.ECoreCount, _topology.BaseClockGhz,
            CurrentFreqGhz: frequencySum is double sum ? Math.Round(sum / cores.Length, 2) : null,
            TimePct: Math.Round(time, 1), UtilityPct: utility,
            EquivCores: Math.Round(time / 100.0 * cores.Length, 2),
            UserPct: Math.Round(Percentage(user), 1), KernelPurePct: Math.Round(Percentage(kernel), 1),
            DpcPct: Math.Round(Percentage(dpc), 1), IsrPct: Math.Round(Percentage(isr), 1),
            PackageTempC: null, Cores: cores);
    }
}
