namespace CoreSpec.Telemetry;

// Accessed under the sample lock. Slow sampling may leave fewer than ten valid points.
internal sealed class NetSpikeBaseline
{
    private readonly (long Tick, double Mbps)[] _samples = new (long, double)[10];
    private int _next;
    private int _count;

    internal double Average(long nowTickMs)
    {
        double sum = 0;
        int valid = 0;
        for (int i = 0; i < _count; i++)
        {
            var sample = _samples[i];
            if (nowTickMs - sample.Tick is < 0 or > 10_000) continue;
            sum += sample.Mbps;
            valid++;
        }
        return valid == 0 ? 0 : sum / valid;
    }

    internal void Add(long nowTickMs, double mbps)
    {
        if (!double.IsFinite(mbps) || mbps < 0) return;
        _samples[_next] = (nowTickMs, mbps);
        _next = (_next + 1) % _samples.Length;
        if (_count < _samples.Length) _count++;
    }
}
