using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;
using CoreSpec.Control;
using CoreSpec.Host;
using Xunit;

namespace CoreSpec.Tests;

[Collection("WinForms UI")]
public sealed class ConsoleCloseTests
{
    [Fact]
    public void SilentRetryIsBriefAndOnlyForTheOriginalPageAndPlan()
    {
        var page = new BrowserGeneration();
        var plan = new ClosePlan("timed", 20);
        var missed = new UnansweredClose(page, plan, 100);
        Assert.True(missed.Matches(page, plan, 15100));
        Assert.False(missed.Matches(page, plan, 15101));
        Assert.False(missed.Matches(page, plan, 99));
        Assert.False(missed.Matches(new BrowserGeneration(), plan, 200));
        Assert.False(missed.Matches(page, new ClosePlan("timed", 10), 200));
        Assert.False(missed.Matches(page, new ClosePlan("trayElevate"), 200));
        page.TryFail(page, L2LifecycleState.Active);
        Assert.False(missed.Matches(page, plan, 200));
    }

    [Theory]
    [InlineData(true, false, false, -1, "retain", 0)]
    [InlineData(true, true, true, -1, "retain", 0)]
    [InlineData(true, false, false, 0, "release", 0)]
    [InlineData(true, true, true, 10, "timed", 10)]
    [InlineData(true, false, false, 20, "timed", 20)]
    [InlineData(true, false, false, 600, "timed", 600)]
    [InlineData(true, true, false, -1, "rebuild", 0)]
    [InlineData(true, false, true, 20, "rebuild", 0)]
    [InlineData(true, true, false, 0, "rebuild", 0)]
    [InlineData(false, false, false, -1, "exit", 0)]
    [InlineData(false, true, false, 20, "exit", 0)]
    public void NativeWindowPolicyDescribesActualLossAndNeverChangesSettings(
        bool toTray, bool requestedGpu, bool runningGpu, int idle, string reason, int seconds)
    {
        var settings = new AppSettings
        {
            MinimizeToTrayOnClose = toTray,
            HardwareGpuAccel = requestedGpu,
            L2IdleDisposeSec = idle
        };
        var plan = ClosePlan.ForWindow(settings, runningGpu);
        Assert.Equal(new ClosePlan(reason, seconds), plan);
        Assert.False(plan.IsTrayAction);
        Assert.Equal(idle, settings.L2IdleDisposeSec);
        Assert.Equal(toTray, settings.MinimizeToTrayOnClose);
        Assert.Equal(requestedGpu, settings.HardwareGpuAccel);
    }

    [Fact]
    public async Task ReplyRequiresThisRequestAndALiveMatchingGeneration()
    {
        var page = new BrowserGeneration();
        var next = new BrowserGeneration();
        var old = new ConsoleCloseCheck(page, new ClosePlan("release"));
        var current = new ConsoleCloseCheck(page, old.Plan);
        Assert.NotEqual(old.Id, current.Id);
        Assert.False(current.Answer(page, null, "cancel"));
        Assert.False(current.Answer(page, old.Id, "prompt"));
        Assert.False(current.Answer(next, current.Id, "proceed"));
        Assert.False(current.Prompted);
        Assert.True(page.TryFail(page, L2LifecycleState.Active));
        Assert.False(current.Answer(page, current.Id, "proceed"));
        Assert.False(current.Result.IsCompleted);
        current.Cancel();
        Assert.Equal(CloseAnswer.Cancel, await current.Result);
    }

    [Theory]
    [InlineData("exit")]
    [InlineData("trayExit")]
    [InlineData("trayElevate")]
    [InlineData("elevate")]
    [InlineData("minimize")]
    [InlineData("PROCEED")]
    [InlineData("proceed ")]
    [InlineData(null)]
    public void PageCannotSpecifyAnOperationOrMinimizeWithoutAPrompt(string? choice)
    {
        var page = new BrowserGeneration();
        var plan = new ClosePlan("timed", 20);
        var check = new ConsoleCloseCheck(page, plan);
        Assert.False(check.Answer(page, check.Id, choice));
        Assert.False(check.Result.IsCompleted);
        Assert.False(check.Prompted);
        Assert.Equal(plan, check.Plan);
    }

    [Theory]
    [InlineData("release")]
    [InlineData("timed")]
    [InlineData("rebuild")]
    [InlineData("exit")]
    public async Task PromptDoesNotExpireWhileUserReadsAndMinimizeIsFinal(string reason)
    {
        var page = new BrowserGeneration();
        var check = new ConsoleCloseCheck(page, new ClosePlan(reason, reason == "timed" ? 20 : 0));
        Assert.True(check.Answer(page, check.Id, "prompt"));
        Assert.False(check.Answer(page, check.Id, "prompt"));
        check.ExpireIfSilent();
        Assert.False(check.Result.IsCompleted);
        Assert.True(check.Answer(page, check.Id, "minimize"));
        Assert.False(check.Answer(page, check.Id, "proceed"));
        check.Cancel();
        Assert.Equal(CloseAnswer.Minimize, await check.Result);
    }

    [Theory]
    [InlineData("trayExit")]
    [InlineData("trayElevate")]
    public async Task TrayPromptAllowsCancellationButNeverMinimizesOrChangesAction(string reason)
    {
        var page = new BrowserGeneration();
        var check = new ConsoleCloseCheck(page, new ClosePlan(reason));
        Assert.True(check.Plan.IsTrayAction);
        Assert.True(check.Answer(page, check.Id, "prompt"));
        Assert.False(check.Answer(page, check.Id, "minimize"));
        Assert.False(check.Answer(page, check.Id, "exit"));
        Assert.False(check.Answer(page, check.Id, "trayElevate"));
        Assert.True(check.Answer(page, check.Id, "cancel"));
        Assert.False(check.Answer(page, check.Id, "proceed"));
        Assert.Equal(CloseAnswer.Cancel, await check.Result);
        Assert.Equal(reason, check.Plan.Reason);
    }

    [Fact]
    public async Task SilentCheckIsNotConsentAndLateAnswersCannotReverseIt()
    {
        var page = new BrowserGeneration();
        var check = new ConsoleCloseCheck(page, new ClosePlan("exit"));
        check.ExpireIfSilent();
        Assert.False(check.Answer(page, check.Id, "prompt"));
        Assert.False(check.Answer(page, check.Id, "proceed"));
        Assert.Equal(CloseAnswer.Unanswered, await check.Result);
        var retry = new ConsoleCloseCheck(page, check.Plan);
        Assert.False(retry.Answer(page, check.Id, "proceed"));
        Assert.True(retry.Answer(page, retry.Id, "proceed"));
        retry.ExpireIfSilent();
        Assert.False(retry.Answer(page, retry.Id, "cancel"));
        Assert.Equal(CloseAnswer.Proceed, await retry.Result);
    }

    [Fact]
    public async Task NativeCancellationEndsAnOpenPromptWithoutConsumingANewRequest()
    {
        var page = new BrowserGeneration();
        var check = new ConsoleCloseCheck(page, new ClosePlan("release"));
        Assert.True(check.Answer(page, check.Id, "prompt"));
        check.Cancel();
        check.Cancel();
        Assert.False(check.Answer(page, check.Id, "proceed"));
        Assert.Equal(CloseAnswer.Cancel, await check.Result);
        var next = new ConsoleCloseCheck(page, check.Plan);
        Assert.False(next.Answer(page, check.Id, "cancel"));
        Assert.True(next.Answer(page, next.Id, "prompt"));
        Assert.True(next.Answer(page, next.Id, "proceed"));
        Assert.Equal(CloseAnswer.Proceed, await next.Result);
    }

    [Theory]
    [InlineData("退出核鉴", "舍弃未提交的编辑并退出")]
    [InlineData("切换为管理员运行", "舍弃未提交的编辑并切换管理员")]
    public void ReusedTrayParentCannotDiscardOrReuseAnotherSuspension(string title, string confirmLabel)
    {
        var calls = new List<ConsoleSuspension?>();
        using var item = ConsoleSuspension.DepartureItem(title, calls.Add);
        var unknown = new ConsoleSuspension();
        var edited = new ConsoleSuspension();
        edited.Acknowledge(edited.Id, true, true);
        foreach (var page in new[] { unknown, edited })
        {
            calls.Clear();
            ConsoleSuspension.BindDeparture(item, page, confirmLabel, calls.Add);
            var child = Assert.Single(item.DropDownItems.Cast<ToolStripItem>());
            Assert.Equal(confirmLabel, child.Text);
            item.PerformClick();
            Assert.Empty(calls);
            child.PerformClick();
            Assert.Same(page, Assert.Single(calls));
        }

        var lastChoice = item.DropDownItems[0];
        var clean = new ConsoleSuspension();
        clean.Acknowledge(clean.Id, false, true);
        foreach (var page in new ConsoleSuspension?[] { clean, null })
        {
            calls.Clear();
            ConsoleSuspension.BindDeparture(item, page, confirmLabel, calls.Add);
            Assert.True(lastChoice.IsDisposed);
            Assert.False(item.HasDropDownItems);
            item.PerformClick();
            Assert.Null(Assert.Single(calls));
        }
    }

    // Exercise the actual host decision and IPC code without creating a Form, a
    // WebView, a telemetry engine, a controller or an elevation target.
    private sealed class CloseHost : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), $"CoreSpec-close-{Guid.NewGuid():N}");
        internal readonly MainConsoleHost Host;
        internal readonly System.Collections.Concurrent.ConcurrentQueue<JsonElement> Messages = new();
        internal readonly List<string> Notices = new();
        internal int ExitCalls;

        internal CloseHost()
        {
            Directory.CreateDirectory(_dir);
            Host = new MainConsoleHost(null!, null!, null!, null!, null!,
                new SettingsStore(Path.Combine(_dir, "settings.json")), null!, new BoundedLogger(_dir),
                _ => { }, () => ExitCalls++) { CloseNotice = Notices.Add };
            Host.OutboundMessageObserverForTest = json =>
            {
                using var doc = JsonDocument.Parse(json);
                Messages.Enqueue(doc.RootElement.Clone());
            };
            Set("_state", L2LifecycleState.Active);
            Set("_webViewReady", true);
        }

        private static FieldInfo Field(string name) =>
            typeof(MainConsoleHost).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

        internal void Set(string name, object? value) => Field(name).SetValue(Host, value);
        internal ConsoleCloseCheck Pending => Assert.IsType<ConsoleCloseCheck>(Field("_closeCheck").GetValue(Host));

        internal async Task Reply(string id, string choice, bool accepted)
        {
            string request = Guid.NewGuid().ToString("N");
            // Extraneous fields must not redefine the native action.
            var payload = JsonSerializer.SerializeToElement(new { id, choice, reason = "trayExit", exit = true });
            await Host.DispatchCommandForTestAsync(request, "ui.closeDecision", payload);
            var reply = Assert.Single(Messages.Where(m => m.TryGetProperty("reqId", out var key) && key.GetString() == request));
            Assert.Equal(accepted, reply.GetProperty("ok").GetBoolean());
            Assert.Equal(accepted ? "OK" : "STALE_CLOSE", reply.GetProperty("code").GetString());
        }

        public void Dispose()
        {
            (Field("_closeCheck").GetValue(Host) as ConsoleCloseCheck)?.Cancel();
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public async Task TrayGestureIgnoresDoubleClickAndSecondGestureDismissesAnOpenPrompt()
    {
        using var fx = new CloseHost();
        await fx.Reply("forged", "proceed", false);
        var pending = fx.Host.ConfirmTrayDepartureAsync(true, null);
        var first = fx.Pending;
        Assert.Equal("trayExit", first.Plan.Reason);
        Assert.False(await fx.Host.ConfirmTrayDepartureAsync(true, null));
        Assert.Same(first, fx.Pending);
        await fx.Reply(first.Id, "prompt", true);
        first.ExpireIfSilent();
        Assert.False(pending.IsCompleted);
        Assert.False(await fx.Host.ConfirmTrayDepartureAsync(true, null));
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(3)));
        await fx.Reply(first.Id, "proceed", false);
        Assert.Contains(fx.Messages, m => m.GetProperty("type").GetString() == "window.closeCancel" &&
            m.GetProperty("id").GetString() == first.Id);
        Assert.Equal(0, fx.ExitCalls);
    }

    [Fact]
    public async Task ChangingActionRequiresANewDecisionAndHonorsNeitherStaleNorForgedConsent()
    {
        using var fx = new CloseHost();
        var exit = fx.Host.ConfirmTrayDepartureAsync(true, null);
        string oldId = fx.Pending.Id;
        await fx.Reply(oldId, "prompt", true);
        var elevation = fx.Host.ConfirmTrayDepartureAsync(false, null);
        var current = fx.Pending;
        Assert.NotEqual(oldId, current.Id);
        Assert.False(await exit.WaitAsync(TimeSpan.FromSeconds(3)));
        await fx.Reply(oldId, "proceed", false);
        await fx.Reply(current.Id, "prompt", true);
        await fx.Reply(current.Id, "minimize", false);
        Assert.Equal("trayElevate", current.Plan.Reason);
        Assert.False(elevation.IsCompleted);
        await fx.Reply(current.Id, "proceed", true);
        Assert.True(await elevation.WaitAsync(TimeSpan.FromSeconds(3)));
        await fx.Reply(current.Id, "proceed", false);
        Assert.Equal(0, fx.ExitCalls);
    }

    [Fact]
    public async Task OnlyTwoSilentAttemptsOnTheSamePageAndSamePlanCanProceed()
    {
        using var fx = new CloseHost();
        async Task<bool> SilentAttempt(bool exit)
        {
            var ask = fx.Host.ConfirmTrayDepartureAsync(exit, null);
            fx.Pending.ExpireIfSilent(); // deterministic deadline, no sleeps
            return await ask.WaitAsync(TimeSpan.FromSeconds(3));
        }

        Assert.False(await SilentAttempt(true));
        Assert.False(await SilentAttempt(false));
        fx.Set("_generation", new BrowserGeneration());
        Assert.False(await SilentAttempt(false));
        Assert.True(await SilentAttempt(false));
        Assert.False(await SilentAttempt(false)); // consent consumed
        Assert.Equal(4, fx.Notices.Count);
        var ask = fx.Host.ConfirmTrayDepartureAsync(false, null);
        await fx.Reply(fx.Pending.Id, "cancel", true);
        Assert.False(await ask.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(await SilentAttempt(false));
        Assert.Equal(0, fx.ExitCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TrayConsentIsBoundToOneDormantPageAndNeverQueriesIt(bool exit)
    {
        using var fx = new CloseHost();
        var first = new ConsoleSuspension();
        var second = new ConsoleSuspension();
        fx.Set("_suspension", first);
        fx.Set("_webViewReady", false);
        // Hidden but still draining the receipt: not yet safe to leave.
        Assert.False(await fx.Host.ConfirmTrayDepartureAsync(exit, null));
        Assert.False(await fx.Host.ConfirmTrayDepartureAsync(exit, first));
        fx.Set("_state", L2LifecycleState.Suspended);
        Assert.False(await fx.Host.ConfirmTrayDepartureAsync(exit, null));
        first.Acknowledge(first.Id, true, true);
        Assert.False(await fx.Host.ConfirmTrayDepartureAsync(exit, null));
        Assert.True(await fx.Host.ConfirmTrayDepartureAsync(exit, first));
        fx.Set("_suspension", second);
        Assert.False(await fx.Host.ConfirmTrayDepartureAsync(exit, first));
        second.Acknowledge(second.Id, false, true);
        Assert.True(await fx.Host.ConfirmTrayDepartureAsync(exit, null));
        fx.Set("_forceClosing", true);
        Assert.False(await fx.Host.ConfirmTrayDepartureAsync(exit, second));
        Assert.Empty(fx.Messages);
        Assert.Equal(0, fx.ExitCalls);
    }
}
