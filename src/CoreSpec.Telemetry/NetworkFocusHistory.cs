namespace CoreSpec.Telemetry;

// One subscription, not a per-process cache. The engine guards mutations with
// _netFocusLock. Published arrays are never edited, including on re-subscribe.
internal sealed class NetworkFocusHistory
{
    private const int WindowMs = 60_000;
    private const int MaxPoints = 1024; // 600 UI ticks at 100 ms, plus history ticks and bounded wake bursts.
    private readonly Queue<NetworkRatePoint> _points = new(64);
    private NetworkRatePoint[]? _snapshot;
    private NetworkRatePoint? _last;
    private long? _observedAtMs;
    private bool _interrupted = true;
    private double _loopback;
    private Action<long>? _onConnectionsReady;
    internal bool ConnectionsPending { get; private set; } = true;

    internal uint Pid { get; }
    internal long Created { get; }
    internal long SubscriptionId { get; }
    internal long StartedTicks { get; } = System.Diagnostics.Stopwatch.GetTimestamp();

    internal NetworkFocusHistory(uint pid, long created, long subscriptionId, Action<long>? onConnectionsReady = null)
    {
        Pid = pid;
        Created = created;
        SubscriptionId = subscriptionId;
        _onConnectionsReady = onConnectionsReady;
    }

    // Called only after a complete table publication for this subscription.
    // Return the one-shot notification to the engine for dispatch outside its lock.
    internal Action<long>? ConnectionsReady()
    {
        ConnectionsPending = false;
        var notify = _onConnectionsReady;
        _onConnectionsReady = null;
        return notify;
    }

    internal bool Matches(IReadOnlyList<ProcessEntry> rows)
    {
        if (Pid == 0 || Created <= 0) return false;
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Pid == Pid) return rows[i].CreateTime == Created;
        return false;
    }

    // Called only on complete raw scans, not trimmed buffers or filtered projections.
    // The previous process list may have been trimmed before this subscription.
    internal bool ConfirmsExit(IReadOnlyList<ProcessEntry> rows, long scanStartedTicks,
        HashSet<(uint Pid, long CreateTime)>? alive)
    {
        if (scanStartedTicks <= StartedTicks || rows.Count == 0 || alive?.Contains((Pid, Created)) == true)
            return false;
        bool hasIdentity = false;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Pid == Pid && (row.CreateTime <= 0 || row.CreateTime == Created)) return false;
            if (row.Pid > 0 && row.CreateTime > 0) hasIdentity = true;
        }
        return hasIdentity;
    }

    internal void Clear()
    {
        _points.Clear();
        _snapshot = null;
        _last = null;
        _observedAtMs = null;
        _interrupted = true;
    }

    internal void Interrupt() => _interrupted = true;

    // A backwards wall clock starts a new time domain even on a missing reading.
    internal bool Observe(long timestampMs, PidNetRate? reading)
    {
        bool rollback = _observedAtMs is long previous && timestampMs < previous;
        if (rollback) Clear();
        // The window advances through missing harvests, not through projections.
        _observedAtMs = timestampMs;
        while (_points.Count > 0 && timestampMs - _points.Peek().T > WindowMs)
        {
            _points.Dequeue();
            _snapshot = null;
        }
        if (!reading.HasValue)
        {
            Interrupt();
            return rollback;
        }
        if (_last?.T == timestampMs) return false;
        // Layer 1 harvests on the independent 1 Hz history deadline even
        // when UI pushes are five seconds apart. Don't bridge sleep/stalls.
        bool split = _interrupted || _last == null || timestampMs - _last.T > 1500;
        _last = new NetworkRatePoint(timestampMs, Math.Round(reading.Value.PhysDownBytesSec, 1, MidpointRounding.AwayFromZero),
            Math.Round(reading.Value.PhysUpBytesSec, 1, MidpointRounding.AwayFromZero), split);
        _loopback = Math.Round(reading.Value.LoopbackBytesSec, 1, MidpointRounding.AwayFromZero);
        if (_points.Count == MaxPoints) _points.Dequeue();
        _points.Enqueue(_last);
        _snapshot = null;
        _interrupted = false;
        return rollback;
    }

    internal NetworkFocusTelemetry Project(bool active, bool fast, long projectionId)
    {
        var current = active && !_interrupted ? _last : null;
        var history = fast
            ? (current == null ? Array.Empty<NetworkRatePoint>() : new[] { current })
            : (_snapshot ??= _points.ToArray());
        return new NetworkFocusTelemetry(Pid, Created, active, current?.DownBytesSec, current?.UpBytesSec,
            history, current?.T, LoopbackBytesSec: current == null ? null : _loopback,
            ConnectionsPending: ConnectionsPending, SubscriptionId: SubscriptionId, ProjectionId: projectionId,
            ObservedAtMs: _observedAtMs);
    }
}
