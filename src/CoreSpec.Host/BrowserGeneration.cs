using CoreSpec.Control;

namespace CoreSpec.Host;

public enum L2LifecycleState
{
    Unloaded,
    Initializing,
    Active,
    Suspended,
    Disposing,
    WaitingBrowserExit
}

// One producer at a time per lane. Only the slot (not the first JSON payload)
// is rooted by the STA callback. A retired slot can never drain its successor.
internal sealed class LiveFrameSlot
{
    private readonly object _gate = new();
    private Action? _pending;
    private long _revision = -1;
    private bool _retired;
    private int _building;

    internal bool TryBuild() => Interlocked.CompareExchange(ref _building, 1, 0) == 0;
    internal void EndBuild() => Interlocked.Exchange(ref _building, 0);

    internal void Publish(long revision, Action deliver, Action<Action> dispatch)
    {
        lock (_gate)
        {
            if (_retired || revision < _revision) return;
            _revision = revision;
            bool scheduled = _pending != null;
            _pending = deliver;
            if (scheduled) return;
        }

        try { dispatch(Drain); }
        catch
        {
            // The producer still owns the build gate. A failed Post must
            // not strand the slot waiting for a callback that will never run.
            lock (_gate) _pending = null;
            throw;
        }
    }

    private void Drain()
    {
        Action? deliver;
        lock (_gate)
        {
            deliver = _pending;
            _pending = null;
        }
        deliver?.Invoke();
    }

    internal void Retire()
    {
        lock (_gate)
        {
            _retired = true;
            _pending = null;
        }
    }
}

// One token per WebView, not per activation: a normal suspend also clears _webViewReady.
internal sealed class BrowserGeneration
{
    // STA-only state belongs to this page, not the next controller. Do not
    // enumerate power plans or retain a whole report for a hidden window.
    internal AutoStartStatusDto? PendingAutoStart { get; set; }
    internal (string Id, ControlActionResult Reply)? PendingAutoStartReply { get; set; }
    internal bool GovernanceDirty { get; set; }
    internal AppSettings? InitialSettingsUpdate { get; set; }
    internal (uint Pid, long Created)? RequestedNetworkFocus { get; set; }

    // Keep at most one uncompleted browser request per controller. The
    // WebView2 task is not cancelable and must not hold the lifecycle gate
    // indefinitely. All callbacks (including a late completion) run on STA.
    private bool _suspendPending;
    internal async Task<bool?> RequestSuspendAsync(Func<Task<bool>> request,
        Action<BrowserGeneration> lateSuccess, Action<Exception> lateFailure, int timeoutMs = 500)
    {
        if (_suspendPending) return null;
        var operation = request();
        if (operation.IsCompleted || await Task.WhenAny(operation, Task.Delay(timeoutMs)) == operation)
            return await operation;
        _suspendPending = true;
        _ = ObserveLateSuspendAsync(operation, lateSuccess, lateFailure);
        return null;
    }

    private async Task ObserveLateSuspendAsync(Task<bool> operation, Action<BrowserGeneration> success,
        Action<Exception> failure)
    {
        try
        {
            if (await operation) success(this);
        }
        catch (Exception ex) { failure(ex); }
        finally { _suspendPending = false; }
    }

    internal bool ShouldWakeLate(BrowserGeneration current, L2LifecycleState state,
        ConsoleSuspension? hidden, bool exiting) =>
        !exiting && hidden == null && state == L2LifecycleState.Active && CanDeliverTo(current);

    private LiveFrameSlot _full = new(), _fast = new();
    internal LiveFrameSlot Full => Volatile.Read(ref _full);
    internal LiveFrameSlot Fast => Volatile.Read(ref _fast);

    internal void ResetLiveFrames()
    {
        Interlocked.Exchange(ref _full, new LiveFrameSlot()).Retire();
        Interlocked.Exchange(ref _fast, new LiveFrameSlot()).Retire();
    }

    private volatile bool _failed;
    internal bool Failed => _failed;
    internal bool CanDeliverTo(BrowserGeneration current) => ReferenceEquals(this, current) && !Failed;

    internal bool TryFail(BrowserGeneration current, L2LifecycleState state)
    {
        if (!ReferenceEquals(current, this) || Failed ||
            state is not (L2LifecycleState.Active or L2LifecycleState.Suspended)) return false;
        _failed = true;
        return true;
    }

    internal bool NeedsReplacement(L2LifecycleState state, bool hasControls) =>
        (state is L2LifecycleState.Active or L2LifecycleState.Suspended) && (Failed || !hasControls);

    internal bool CanOfferRetry(BrowserGeneration current, L2LifecycleState state, bool exiting) =>
        ReferenceEquals(current, this) && Failed && state == L2LifecycleState.Active && !exiting;
}

// Sliding-window rate limiter for automatic WebView2 crash recovery.
// Prevents infinite crash loops when an external injector (e.g. RTSS) crashes every launch.
internal sealed class BrowserAutoRecoveryPolicy
{
    internal const int MaxAttempts = 2;
    internal const long WindowMs = 60_000;
    private static readonly int[] BackoffDelaysMs = [600, 2000];

    private readonly object _gate = new();
    private readonly Queue<long> _attempts = new();

    internal bool TryAcquire(long nowMs, out int attempt, out int delayMs)
    {
        lock (_gate)
        {
            while (_attempts.Count > 0 && nowMs - _attempts.Peek() >= WindowMs)
                _attempts.Dequeue();

            if (_attempts.Count >= MaxAttempts)
            {
                attempt = _attempts.Count;
                delayMs = 0;
                return false;
            }

            _attempts.Enqueue(nowMs);
            attempt = _attempts.Count;
            delayMs = BackoffDelaysMs[Math.Min(attempt - 1, BackoffDelaysMs.Length - 1)];
            return true;
        }
    }
}
