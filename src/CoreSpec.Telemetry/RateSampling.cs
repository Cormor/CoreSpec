namespace CoreSpec.Telemetry;

// Advance from the planned time, not the worker's completion. After a stall
// take one real reading and start a fresh interval, never run catch-up ticks.
internal static class SamplingClock
{
    internal static long Next(long due, long now, int period) =>
        due == 0 || now - due >= period / 2 ? now + period : due + period;

    internal static int AdapterPeriod(int setting) =>
        setting <= 250 ? 250 : setting <= 1000 ? 500 : 1000;

    internal static int Delay(long now, long history, long ui, long network, long disk) =>
        (int)Math.Clamp(Math.Min(Math.Min(history, ui), Math.Min(network, disk)) - now, 1, 1000);

    internal static bool Fresh(long? stamp, long now) =>
        stamp.HasValue && now - stamp.Value is >= 0 and <= 1500;
}

// A lane belongs to the current running interval. The single-flight guard
// lives on the engine so a retired worker cannot overlap its replacement.
internal sealed class RateClock
{
    private long _next;
    private long _started;

    internal long Due(int period)
    {
        long planned = Volatile.Read(ref _next);
        return Math.Min(planned, Volatile.Read(ref _started) + period);
    }

    internal void Start(long now, int period, bool coldStart)
    {
        long due = Due(period);
        Volatile.Write(ref _started, now);
        // Keep the steady-state asynchronous read ahead of the history
        // boundary, rather than letting the two race for the same tick.
        Volatile.Write(ref _next, coldStart ? now + period - 100 : SamplingClock.Next(due, now, period));
    }
}

// Only scalar readings cross the one-second boundary. The engine takes this
// object's lock to publish a batch or snapshot the two sources together;
// no sampling, I/O or calls back into the engine happen under this lock.
internal sealed class RateHistory
{
    private const int Limit = 8;
    private readonly HistoryRateSample[] _pending = new HistoryRateSample[Limit + 2];
    private int _count;
    private long _previous;
    private long? _previousDisk, _previousNetwork;
    private HistoryRateSample[]? _prior;

    // Called only at an interval boundary, with the previous publication
    // lock held. Retain numeric samples, never the old worker or device lists.
    internal void CarryTail(RateHistory previous, bool split, long now)
    {
        var tail = previous.Take(now + 1, null, null);
        if (tail == null)
        {
            _prior = previous._prior;
            return;
        }
        if (split) tail[0] = tail[0] with { BreakBefore = true };
        var earlier = previous.TakePrior(tail[0].TimestampMs);
        int keep = Math.Min(earlier?.Length ?? 0, Limit - tail.Length);
        if (keep == 0)
        {
            _prior = tail;
            return;
        }
        _prior = new HistoryRateSample[keep + tail.Length];
        Array.Copy(earlier!, earlier!.Length - keep, _prior, 0, keep);
        tail.CopyTo(_prior, keep);
    }

    internal HistoryRateSample[]? TakePrior(long first)
    {
        var prior = _prior;
        _prior = null;
        if (prior == null) return null;
        int count = prior.Length;
        while (count > 0 && prior[count - 1].TimestampMs >= first) count--;
        if (count == 0) return null;
        return count == prior.Length ? prior : prior[..count];
    }

    internal void Add(HistoryRateSample sample)
    {
        if (_count > 0)
        {
            ref var last = ref _pending[_count - 1];
            if (sample.TimestampMs == last.TimestampMs)
            {
                last = sample with
                {
                    DiskSampled = last.DiskSampled || sample.DiskSampled,
                    NetSampled = last.NetSampled || sample.NetSampled,
                    DiskReadMbSec = sample.DiskSampled ? sample.DiskReadMbSec : last.DiskReadMbSec,
                    DiskWriteMbSec = sample.DiskSampled ? sample.DiskWriteMbSec : last.DiskWriteMbSec,
                    NetDownMbps = sample.NetSampled ? sample.NetDownMbps : last.NetDownMbps,
                    NetUpMbps = sample.NetSampled ? sample.NetUpMbps : last.NetUpMbps,
                    NetLoopbackMbps = sample.NetSampled ? sample.NetLoopbackMbps : last.NetLoopbackMbps
                };
                return;
            }
            if (sample.TimestampMs < last.TimestampMs) _count = 0;
        }
        if (_count == _pending.Length)
        {
            Array.Copy(_pending, 1, _pending, 0, --_count);
        }
        _pending[_count++] = sample;
    }

    internal HistoryRateSample[]? Take(long timestamp, long? disk, long? network)
    {
        int count = 0, consumed = 0;
        while (consumed < _count && _pending[consumed].TimestampMs <= timestamp)
        {
            var point = _pending[consumed++];
            if (point.TimestampMs < _previous) continue;
            bool d = point.DiskSampled && point.TimestampMs != disk && point.TimestampMs != _previousDisk;
            bool n = point.NetSampled && point.TimestampMs != network && point.TimestampMs != _previousNetwork;
            if (!d && !n) continue;
            var extra = new HistoryRateSample(point.TimestampMs,
                d ? point.DiskReadMbSec : null, d ? point.DiskWriteMbSec : null,
                n ? point.NetDownMbps : null, n ? point.NetUpMbps : null, n ? point.NetLoopbackMbps : null, d, n);
            // A publication can follow the frame snapshot within the same UTC
            // millisecond. The next tick owns only the as-yet-unseen source.
            if (point.TimestampMs == timestamp)
            {
                _pending[--consumed] = extra;
                break;
            }
            _pending[count++] = extra;
        }
        var result = count == 0 ? null : _pending[Math.Max(0, count - Limit)..count];
        _count -= consumed;
        if (_count > 0) Array.Copy(_pending, consumed, _pending, 0, _count);
        _previous = timestamp;
        _previousDisk = disk;
        _previousNetwork = network;
        return result;
    }
}
