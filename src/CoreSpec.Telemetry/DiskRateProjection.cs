namespace CoreSpec.Telemetry;

// The disk worker publishes a fresh list per query; the fast loop can read
// that same list many times. Cache only the immutable counter projection.
// Labels, capacity and temperature have their own lifetime on the hardware page.
internal sealed class DiskRateProjection
{
    private IReadOnlyList<PdhLogicalDiskSample>? _source;
    private DiskTelemetry? _value;

    internal DiskTelemetry Read(IReadOnlyList<PdhLogicalDiskSample> samples)
    {
        if (ReferenceEquals(samples, _source)) return _value!;
        var value = Project(samples);
        _source = samples;
        return _value = value;
    }

    private static double? Round(double? value, int digits) =>
        value.HasValue ? Math.Round(value.Value, digits) : null;

    private static DiskTelemetry Project(IReadOnlyList<PdhLogicalDiskSample> samples)
    {
        if (samples.Count == 0)
            return new(null, null, null, null, null, Array.Empty<DiskDriveTelemetry>());

        // Addition propagates a missing counter only to the affected sum.
        // Maximum latency means the highest *observed* drive latency.
        double? read = 0, write = 0, iops = 0, queue = 0, maxLatency = null;
        var drives = new DiskDriveTelemetry[samples.Count];
        for (int i = 0; i < drives.Length; i++)
        {
            var row = samples[i];
            double? r = row.ReadBytesSec / 1048576.0;
            double? w = row.WriteBytesSec / 1048576.0;
            double? ms = row.AvgSecPerTransfer * 1000;
            read += r;
            write += w;
            iops += row.ReadIops + row.WriteIops;
            queue += row.QueueLength;
            if (ms.HasValue && (!maxLatency.HasValue || ms > maxLatency)) maxLatency = ms;
            drives[i] = new DiskDriveTelemetry(
                Name: row.DriveName, Label: "",
                ReadMbSec: r, WriteMbSec: w,
                ReadIops: Round(row.ReadIops, 1), WriteIops: Round(row.WriteIops, 1),
                AvgLatencyMs: Round(ms, 2), QueueDepth: Round(row.QueueLength, 2),
                ActivePct: Round(row.DiskTimePct, 1),
                TotalGb: 0, FreeGb: 0, TempC: null);
        }
        return new(read, write, Round(iops, 1), Round(maxLatency, 2), Round(queue, 2), drives);
    }
}
