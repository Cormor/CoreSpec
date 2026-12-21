namespace CoreSpec.Telemetry;

// One-second ETW rate window. Callers hold SyncRoot when combining
// suppression, harvest and publication of a new PID rate snapshot.
internal sealed class EtwRollingByteWindow
{
    internal static readonly IReadOnlyDictionary<uint, PidNetRate> EmptyRates = new Dictionary<uint, PidNetRate>(0);

    private sealed record Slice(
        long StartTickMs,
        long EndTickMs,
        IReadOnlyDictionary<uint, PidDeltaBytes> Deltas,
        long EventsInSlice);

    private readonly List<Slice> _slices = new(16);
    private readonly Dictionary<uint, (double PhysDown, double PhysUp, double Loopback)> _totalsScratch = new();
    private long _prevTickMs;
    private bool _dirty = true;
    private long _lastComputedTickMs = long.MinValue;
    private double _lastEventsPerSec;
    private IReadOnlyDictionary<uint, PidNetRate> _lastRates = EmptyRates;
    public double CurrentEventsPerSec { get; private set; }

    internal object SyncRoot { get; } = new();
    private Dictionary<uint, long>? _blockedUntil;

    public void Clear()
    {
        lock (SyncRoot)
        {
            _slices.Clear();
            _totalsScratch.Clear();
            _blockedUntil = null;
            _prevTickMs = 0;
            _dirty = true;
            _lastComputedTickMs = long.MinValue;
            _lastEventsPerSec = 0;
            _lastRates = EmptyRates;
            CurrentEventsPerSec = 0;
        }
    }

    // Called under SyncRoot. Never mutate a published dictionary or the caller's deltas.
    public IReadOnlyDictionary<uint, PidNetRate> SuppressPid(uint pid, long nowTickMs)
    {
        BlockPid(pid, nowTickMs);
        if (!_lastRates.ContainsKey(pid)) return _lastRates;
        var filtered = new Dictionary<uint, PidNetRate>(_lastRates);
        filtered.Remove(pid);
        return _lastRates = filtered;
    }

    public IReadOnlyDictionary<uint, PidNetRate> SuppressExited(
        List<(uint Pid, long CreateTime)> departed, long nowTickMs)
    {
        Dictionary<uint, PidNetRate>? filtered = null;
        foreach (var item in departed)
        {
            BlockPid(item.Pid, nowTickMs);
            if (_lastRates.ContainsKey(item.Pid))
                (filtered ??= new Dictionary<uint, PidNetRate>(_lastRates)).Remove(item.Pid);
        }
        if (filtered != null) _lastRates = filtered;
        return _lastRates;
    }

    private void BlockPid(uint pid, long nowTickMs)
    {
        (_blockedUntil ??= new())[pid] = nowTickMs + 1000;
        _dirty = true;
    }

    // Under SyncRoot, immediately after GetSmoothedRates. A missing bucket is
    // zero only for a valid harvest, not a slice blocked by PID reuse.
    internal PidNetRate? FocusRate(uint pid)
    {
        if (_slices.Count == 0 || (_blockedUntil != null && _blockedUntil.TryGetValue(pid, out long until) &&
            _slices[^1].StartTickMs < until)) return null;
        return _lastRates.TryGetValue(pid, out var rate) ? rate : default(PidNetRate);
    }

    // The first connection harvest crossing the quarantine may still contain
    // bytes from the old owner even when the one-second PID window is clean.
    public HashSet<uint>? GetBlockedConnections(long previousTick)
    {
        lock (SyncRoot)
        {
            if (_blockedUntil == null) return null;
            HashSet<uint>? result = null;
            foreach (var entry in _blockedUntil)
                if (previousTick < entry.Value) (result ??= new()).Add(entry.Key);
            return result;
        }
    }

    public void Push(EtwPidDeltaBatch raw, long nowTickMs, long defaultInitialSpanMs = 100)
    {
        long startTick = _prevTickMs > 0
            ? _prevTickMs
            : nowTickMs - Math.Clamp(defaultInitialSpanMs, 10, 1000);
        if (startTick >= nowTickMs)
            startTick = nowTickMs - 1;
        _prevTickMs = nowTickMs;
        _slices.Add(new Slice(startTick, nowTickMs, raw.PidDeltas, raw.EventCountWindow));
        _dirty = true;

        long windowStart = nowTickMs - 1000;
        while (_slices.Count > 0 && _slices[0].EndTickMs <= windowStart)
        {
            _slices.RemoveAt(0);
        }
    }

    public IReadOnlyDictionary<uint, PidNetRate> GetSmoothedRates(long nowTickMs, out double eventsPerSec,
        long lastConnectionTickMs = long.MaxValue)
    {
        long windowStart = nowTickMs - 1000;
        while (_slices.Count > 0 && _slices[0].EndTickMs <= windowStart)
        {
            _slices.RemoveAt(0);
            _dirty = true;
        }

        if (_blockedUntil != null)
        {
            // Expire only after the final crossing batch has rotated out, otherwise
            // a later recalculation would resurrect bytes from the old instance.
            long firstStart = _slices.Count != 0 ? _slices[0].StartTickMs : _prevTickMs;
            foreach (var block in _blockedUntil)
                if (block.Value <= firstStart && block.Value <= lastConnectionTickMs) _blockedUntil.Remove(block.Key);
            if (_blockedUntil.Count == 0) _blockedUntil = null;
        }

        if (_slices.Count == 0)
        {
            eventsPerSec = 0;
            CurrentEventsPerSec = 0;
            _lastEventsPerSec = 0;
            _lastComputedTickMs = nowTickMs;
            _lastRates = EmptyRates;
            _dirty = false;
            return EmptyRates;
        }

        if (!_dirty && nowTickMs == _lastComputedTickMs)
        {
            eventsPerSec = _lastEventsPerSec;
            CurrentEventsPerSec = _lastEventsPerSec;
            return _lastRates;
        }

        long earliest = Math.Max(_slices[0].StartTickMs, windowStart);
        long latest = Math.Max(nowTickMs, _slices[^1].EndTickMs);
        double spanSec = Math.Max(1.0, (latest - earliest) / 1000.0);

        _totalsScratch.Clear();
        double totalEvents = 0;
        for (int i = 0; i < _slices.Count; i++)
        {
            var s = _slices[i];
            double weight = 1.0;
            if (s.StartTickMs < windowStart)
            {
                long sliceLen = Math.Max(1, s.EndTickMs - s.StartTickMs);
                weight = Math.Clamp((s.EndTickMs - windowStart) / (double)sliceLen, 0.0, 1.0);
            }
            if (weight <= 0.0) continue;

            totalEvents += s.EventsInSlice * weight;
            foreach (var kv in s.Deltas)
            {
                if (_blockedUntil != null && _blockedUntil.TryGetValue(kv.Key, out long until) &&
                    s.StartTickMs < until) continue;
                _totalsScratch.TryGetValue(kv.Key, out var cur);
                _totalsScratch[kv.Key] = (
                    cur.PhysDown + kv.Value.PhysDownBytes * weight,
                    cur.PhysUp + kv.Value.PhysUpBytes * weight,
                    cur.Loopback + kv.Value.LoopbackBytes * weight);
            }
        }

        eventsPerSec = Math.Round(totalEvents / spanSec, 1, MidpointRounding.AwayFromZero);
        CurrentEventsPerSec = eventsPerSec;

        IReadOnlyDictionary<uint, PidNetRate> rates;
        if (_totalsScratch.Count == 0)
        {
            rates = EmptyRates;
        }
        else
        {
            var dict = new Dictionary<uint, PidNetRate>(_totalsScratch.Count);
            foreach (var kv in _totalsScratch)
            {
                double pd = kv.Value.PhysDown / spanSec;
                double pu = kv.Value.PhysUp / spanSec;
                double lp = kv.Value.Loopback / spanSec;
                dict[kv.Key] = new PidNetRate(pd, pu, lp);
            }
            rates = dict;
        }

        _lastRates = rates;
        _lastEventsPerSec = eventsPerSec;
        _lastComputedTickMs = nowTickMs;
        _dirty = false;
        return rates;
    }
}
