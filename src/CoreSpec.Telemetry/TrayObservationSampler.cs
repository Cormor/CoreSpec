using System.Diagnostics;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

// Unlike a continuous process tracker this has no resident reader, sample
// buffer, polling timer or metadata queue. The engine owns the gate under
// its history lock; each admitted observation owns its short-lived reader.
internal sealed class TrayObservationSampler
{
    private struct Signal
    {
        private long? _last;
        private int _below;

        internal void Observe(double? reading, double threshold)
        {
            // A gap is not a quiet tick and breaks the three-tick streak.
            if (!reading.HasValue || reading.Value >= threshold) _below = 0;
            else if (_last.HasValue && ++_below >= 3) _last = null;
        }

        internal bool Admit(long now)
        {
            if (_last.HasValue && now - _last.Value < 60_000) return false;
            _last = now;
            _below = 0;
            return true;
        }
    }

    private Signal _cpu, _physical, _commit, _disk;
    private long? _last;
    private long? _lastDiskStamp;

    private bool ObserveDisk(double? total, long? stamp)
    {
        // Legacy readings have no source timestamp and count once per tick.
        if (stamp.HasValue && stamp == _lastDiskStamp) return false;
        if (stamp - _lastDiskStamp is < 0 or > 1500)
            _disk.Observe(null, LoadPressure.DiskSpike);
        _lastDiskStamp = stamp;
        _disk.Observe(total, LoadPressure.DiskSpike);
        return total.HasValue;
    }

    internal string? Choose(HistoryTickSummary tick, long nowMs, bool busy)
    {
        _cpu.Observe(tick.CpuTimePct, LoadPressure.CpuSpike);
        _physical.Observe(tick.PhysicalUsedPct, LoadPressure.PhysicalCritical);
        _commit.Observe(tick.CommitPct, LoadPressure.TrayCommitSpike);
        if (tick.BreakBefore) ObserveDisk(null, null);
        if (tick.RateSamples is { } samples)
        {
            for (int i = 0; i < samples.Count; i++)
            {
                var point = samples[i];
                if (point.DiskSampled)
                    ObserveDisk(point.DiskReadMbSec + point.DiskWriteMbSec, point.TimestampMs);
            }
        }
        bool diskMeasured = ObserveDisk(tick.DiskTotalMbSec, tick.DiskTimestampMs);
        if (busy || !SystemTelemetryEngine.Tier0SpikeDue(_last, nowMs)) return null;

        // An old pending spike can land on a later tick. Do not start a new
        // observation for it or let an unrelated warning choose its metric.
        string? metric = tick.HasSpike && tick.SpikeTimestampMs == tick.TimestampMs
            ? tick.SpikeType switch
            {
                "CPU" when tick.CpuTimePct.HasValue && _cpu.Admit(nowMs) => "cpu",
                "DISK" when diskMeasured && _disk.Admit(nowMs) => "disk",
                "COMMIT" when tick.CommitPct.HasValue && _commit.Admit(nowMs) => "commit",
                _ => null
            } : null;
        if (metric == null && tick.Pressure is { Metric: "mem", Level: "crit" } &&
            tick.PhysicalUsedPct >= LoadPressure.PhysicalCritical && _physical.Admit(nowMs)) metric = "mem";
        if (metric != null) _last = nowMs;
        return metric;
    }

    internal static async Task<TrayObservation?> CaptureAsync(string metric, long tickStart, int cores,
        double capacityGiB, Func<bool> current, CancellationToken stop)
    {
        if (!current() || Milliseconds(tickStart, Stopwatch.GetTimestamp()) > 500) return null;
        using var reader = new NtSystemSnapshotReader();
        var first = new List<RawProcessRecord>(512);
        reader.ReadAllProcesses(first, out bool complete);
        long start = Stopwatch.GetTimestamp();
        double delay = Milliseconds(tickStart, start);
        if (!complete || delay > 500 || !current()) return null;
        List<RawProcessRecord>? second = null;
        double window = 0;
        if (metric is "cpu" or "disk")
        {
            await Task.Delay(700, stop).ConfigureAwait(false);
            if (!current() || Milliseconds(start, Stopwatch.GetTimestamp()) > 1500) return null;
            second = new List<RawProcessRecord>(first.Count);
            reader.ReadAllProcesses(second, out complete);
            window = Milliseconds(start, Stopwatch.GetTimestamp());
            if (!complete || !current()) return null;
        }
        return Summarize(metric, delay, window, cores, capacityGiB, first, second);
    }

    private static double Milliseconds(long start, long end) =>
        (end - start) * 1000d / Stopwatch.Frequency;

    internal static TrayObservation? Summarize(string metric, double delay, double window, int cores,
        double capacityGiB, List<RawProcessRecord> first, List<RawProcessRecord>? second)
    {
        if (!double.IsFinite(delay) || delay is < 0 or > 500 || first.Count == 0) return null;
        const double MiB = 1024d * 1024;
        HistoryLeader? best = null;
        if (metric is "mem" or "commit")
        {
            if (capacityGiB <= 0 || !double.IsFinite(capacityGiB) || window != 0) return null;
            double floor = Math.Max(256, capacityGiB * 1024 * .05);
            foreach (var row in first)
            {
                double value = metric == "mem" ? row.WorkingSetPrivateBytes / MiB : row.PrivateCommitBytes / MiB;
                if (value >= floor) Consider(row, value);
            }
        }
        else if (metric is "cpu" or "disk")
        {
            if (second == null || second.Count == 0 || cores <= 0 ||
                !double.IsFinite(window) || window is < 350 or > 1500) return null;
            var before = new Dictionary<uint, RawProcessRecord>(first.Count);
            foreach (var row in first)
                if (row.Pid != 0 && row.CreateTime > 0) before[row.Pid] = row;
            foreach (var row in second)
            {
                if (!before.TryGetValue(row.Pid, out var old) || old.CreateTime != row.CreateTime) continue;
                if (metric == "cpu")
                {
                    if (old.UserTime < 0 || old.KernelTime < 0 ||
                        row.UserTime < old.UserTime || row.KernelTime < old.KernelTime) continue;
                    double cpu = (double)(row.UserTime - old.UserTime) + (row.KernelTime - old.KernelTime);
                    double percent = cpu / (window * TimeSpan.TicksPerMillisecond * cores) * 100;
                    if (percent is >= 10 and <= 105) Consider(row, Math.Min(percent, 100));
                }
                else
                {
                    if (old.ReadTransferBytes < 0 || old.WriteTransferBytes < 0 ||
                        row.ReadTransferBytes < old.ReadTransferBytes || row.WriteTransferBytes < old.WriteTransferBytes) continue;
                    double bytes = (double)(row.ReadTransferBytes - old.ReadTransferBytes) +
                                   (row.WriteTransferBytes - old.WriteTransferBytes);
                    double rate = (bytes / MiB) * 1000 / window;
                    if (rate >= 32) Consider(row, rate);
                }
            }
        }
        else return null;
        return new(metric, (int)Math.Round(delay), (int)Math.Round(window), best);

        void Consider(RawProcessRecord row, double value)
        {
            if (row.Pid == 0 || row.CreateTime <= 0 || string.IsNullOrWhiteSpace(row.Name) ||
                value <= (best?.Value ?? 0)) return;
            best = new HistoryLeader(row.Name, row.Pid, value);
        }
    }
}
