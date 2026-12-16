using CoreSpec.Control;

namespace CoreSpec.Host;

// The origin of an action stays native. The page can answer a question, not
// choose an operation, resume a stale handoff or request a privileged action.
internal readonly record struct ClosePlan(string Reason, int Seconds = 0)
{
    internal static ClosePlan ForWindow(AppSettings settings, bool browserAcceleration)
    {
        if (!settings.MinimizeToTrayOnClose) return new("exit");
        if (settings.HardwareGpuAccel != browserAcceleration) return new("rebuild");
        return settings.L2IdleDisposeSec switch
        {
            < 0 => new("retain"),
            0 => new("release"),
            int delay => new("timed", delay)
        };
    }

    internal bool IsTrayAction => Reason is "trayExit" or "trayElevate";
}

internal enum CloseAnswer { Cancel, Minimize, Proceed, Unanswered }

internal readonly record struct UnansweredClose(BrowserGeneration Page, ClosePlan Plan, long AtMs)
{
    internal bool Matches(BrowserGeneration page, ClosePlan plan, long nowMs) =>
        Page.CanDeliverTo(page) && plan == Plan && nowMs - AtMs is >= 0 and <= 15000;
}

// Owned by the browser's STA. Only the initial response is time limited.
// A user reading the dialog must never be timed out into losing edits.
internal sealed class ConsoleCloseCheck
{
    private readonly TaskCompletionSource<CloseAnswer> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal ConsoleCloseCheck(BrowserGeneration page, ClosePlan plan) =>
        (Page, Plan) = (page, plan);

    internal string Id { get; } = Guid.NewGuid().ToString("N");
    internal BrowserGeneration Page { get; }
    internal ClosePlan Plan { get; }
    internal bool Prompted { get; private set; }
    internal Task<CloseAnswer> Result => _result.Task;
    internal void Cancel() => _result.TrySetResult(CloseAnswer.Cancel);

    internal bool Answer(BrowserGeneration page, string? id, string? choice)
    {
        if (id != Id || !Page.CanDeliverTo(page) || Result.IsCompleted) return false;
        switch (choice)
        {
            case "prompt" when !Prompted:
                Prompted = true;
                return true;
            case "minimize" when Prompted && !Plan.IsTrayAction:
                return _result.TrySetResult(CloseAnswer.Minimize);
            case "proceed": return _result.TrySetResult(CloseAnswer.Proceed);
            case "cancel": return _result.TrySetResult(CloseAnswer.Cancel);
            default: return false;
        }
    }

    internal void ExpireIfSilent()
    {
        if (!Prompted) _result.TrySetResult(CloseAnswer.Unanswered);
    }
}
