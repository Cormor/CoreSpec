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
            ? Round1(u) : null;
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
                ? Math.Round(info.NominalMaxMhz / 1000.0 * (pct / 100.0), 2, MidpointRounding.AwayFromZero) : null;
            frequencySum += frequency;
            string cluster = info.Cluster switch
            {
                CoreClusterType.Performance => "P",
                CoreClusterType.Efficiency => "E",
                _ => "U"
            };
            var (cTot, cUsr, cKrn, cDpc, cIsr) = ReconcileTenths(busyPct, userPct, kernelPct, dpcPct, isrPct);
            cores[slot] = new CoreSample(info.LogicalIndex, info.Label, cluster, cTot,
                cUsr, cKrn, cDpc, cIsr,
                frequency, null);
        }
        if (!progressed) return Missing(utility);

        double Percentage(double part) => Math.Clamp(part * 100.0 / total, 0, 100);
        double time = Percentage(active);
        var (tTot, tUsr, tKrn, tDpc, tIsr) = ReconcileTenths(
            time, Percentage(user), Percentage(kernel), Percentage(dpc), Percentage(isr));
        return new CpuTelemetry(_topology.CpuBrand, _topology.LogicalCoreCount, _topology.PhysicalCoreCount,
            _topology.IsHeterogeneous, _topology.PCoreCount, _topology.ECoreCount, _topology.BaseClockGhz,
            CurrentFreqGhz: frequencySum is double sum ? Math.Round(sum / cores.Length, 2, MidpointRounding.AwayFromZero) : null,
            TimePct: tTot, UtilityPct: utility,
            EquivCores: Math.Round(time / 100.0 * cores.Length, 2, MidpointRounding.AwayFromZero),
            UserPct: tUsr, KernelPurePct: tKrn,
            DpcPct: tDpc, IsrPct: tIsr,
            PackageTempC: null, Cores: cores);
    }

    private static double Round1(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    // Largest-remainder (Hamilton) reconciliation in integer tenths so displayed
    // breakdown parts always sum exactly to the displayed total (0.1% precision).
    internal static (double Total, double User, double Kernel, double Dpc, double Isr) ReconcileTenths(
        double totalPct, double userPct, double kernelPct, double dpcPct, double isrPct)
    {
        int totalTenths = (int)Math.Clamp(Math.Round(totalPct * 10.0, MidpointRounding.AwayFromZero), 0, 1000);
        Span<double> raw = stackalloc double[4]
        {
            Math.Clamp(userPct, 0, 100) * 10.0,
            Math.Clamp(kernelPct, 0, 100) * 10.0,
            Math.Clamp(dpcPct, 0, 100) * 10.0,
            Math.Clamp(isrPct, 0, 100) * 10.0
        };
        Span<int> floors = stackalloc int[4];
        Span<double> remainders = stackalloc double[4];
        int floorSum = 0;
        for (int i = 0; i < 4; i++)
        {
            floors[i] = (int)Math.Floor(raw[i]);
            remainders[i] = raw[i] - floors[i];
            floorSum += floors[i];
        }

        int diff = totalTenths - floorSum;
        while (diff > 0)
        {
            int best = -1;
            double bestRem = -1;
            for (int i = 0; i < 4; i++)
            {
                if (raw[i] <= 0 && floors[i] == 0) continue;
                if (remainders[i] > bestRem)
                {
                    bestRem = remainders[i];
                    best = i;
                }
            }
            if (best < 0) best = 0;
            floors[best]++;
            remainders[best] = -1;
            diff--;
        }
        while (diff < 0)
        {
            int best = -1;
            double smallestRem = double.MaxValue;
            for (int i = 0; i < 4; i++)
            {
                if (floors[i] <= 0) continue;
                if (remainders[i] < smallestRem)
                {
                    smallestRem = remainders[i];
                    best = i;
                }
            }
            if (best < 0) break;
            floors[best]--;
            remainders[best] = double.MaxValue;
            diff++;
        }

        return (totalTenths / 10.0, floors[0] / 10.0, floors[1] / 10.0, floors[2] / 10.0, floors[3] / 10.0);
    }
}
