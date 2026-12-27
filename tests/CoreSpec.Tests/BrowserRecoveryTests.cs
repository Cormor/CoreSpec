using System.Reflection;
using System.Windows.Forms;
using CoreSpec.Host;
using CoreSpec.Native;
using Xunit;

namespace CoreSpec.Tests;

[Collection("WinForms UI")]
public sealed class BrowserRecoveryTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, true)]
    public void ChangedAccelerationDoesNotDiscardAnUnconfirmedDraft(bool? hasEdits, bool reuse)
    {
        var page = new ConsoleSuspension();
        page.Acknowledge(page.Id, hasEdits, true);
        Assert.Equal(reuse, page.CanReuse(sameAcceleration: false));
        Assert.True(page.CanReuse(sameAcceleration: true));
    }

    [Fact]
    public async Task SlowSuspendDoesNotHoldTheWindowOrWakeItsSuccessor()
    {
        var owner = new BrowserGeneration();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<BrowserGeneration>(TaskCreationOptions.RunContinuationsAsynchronously);
        int sent = 0;
        Task<bool> Request() { sent++; return completion.Task; }
        Task<bool?> Suspend() => owner.RequestSuspendAsync(Request, late.SetResult, late.SetException, 1);
        Assert.Null(await Suspend().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Null(await Suspend());
        Assert.Equal(1, sent);
        Assert.False(late.Task.IsCompleted);
        completion.SetResult(true);
        Assert.Same(owner, await late.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(owner.ShouldWakeLate(owner, L2LifecycleState.Active, null, false));
        Assert.False(owner.ShouldWakeLate(owner, L2LifecycleState.Active, new ConsoleSuspension(), false));
        Assert.False(owner.ShouldWakeLate(owner, L2LifecycleState.Suspended, null, false));
        Assert.False(owner.ShouldWakeLate(new BrowserGeneration(), L2LifecycleState.Active, null, false));
        Assert.False(owner.ShouldWakeLate(owner, L2LifecycleState.Active, null, true));
        Assert.True(owner.TryFail(owner, L2LifecycleState.Active));
        Assert.False(owner.ShouldWakeLate(owner, L2LifecycleState.Active, null, false));
    }

    [Fact]
    public async Task LateRuntimeExceptionIsObservedAndDoesNotGrantRelease()
    {
        var owner = new BrowserGeneration();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fault = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = new ConsoleSuspension();
        page.SuspendAccepted = await owner.RequestSuspendAsync(() => completion.Task, _ => throw new Exception(),
            fault.SetResult, 1);
        page.AwaitingRuntime = page.SuspendAccepted == null;
        Assert.True(page.ShouldResume);
        Assert.False(page.CanRelease(page, false));
        completion.SetException(new InvalidOperationException("renderer disconnected"));
        Assert.IsType<InvalidOperationException>(await fault.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void OnlyAnEditReportForThisCloseCanCompleteThePageHandshake()
    {
        var page = new ConsoleSuspension();
        page.Acknowledge("another-close", false, true);
        page.Acknowledge(page.Id, null, true);
        Assert.False(page.Acknowledged.IsCompleted);
        Assert.Null(page.PageHidden);
        Assert.True(page.NeedsConfirmation);

        page.Acknowledge(page.Id, true, false);
        Assert.False(page.Acknowledged.IsCompleted);
        Assert.False(page.PageHidden);
        Assert.True(page.HasEdits);
        page.Acknowledge("another-close", false, true);
        Assert.False(page.Acknowledged.IsCompleted);
        page.Acknowledge(page.Id, false, true);
        page.Acknowledge(page.Id, false, false);
        Assert.True(page.Acknowledged.IsCompletedSuccessfully);
        Assert.True(page.HasEdits);
        Assert.True(page.PageHidden);
        Assert.Null(page.SuspendAccepted);
        Assert.False(page.CanRelease(page, false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public void ReleaseChoiceDoesNotDependOnWhetherTheRuntimeCouldFreezeThePage(bool? accepted)
    {
        var page = new ConsoleSuspension { SuspendAccepted = accepted };
        Assert.False(page.CanRelease(page, false));
        page.Acknowledge(page.Id, false, true);
        Assert.True(page.CanRelease(page, false));
        Assert.True(page.PageHidden);
        Assert.Equal(accepted, page.SuspendAccepted);
    }

    [Fact]
    public void ReleasePermissionBelongsToOneCloseEvenWhenTheSamePageWasReused()
    {
        var first = new ConsoleSuspension();
        var second = new ConsoleSuspension();
        first.Acknowledge(first.Id, false);
        second.Acknowledge(first.Id, false);
        second.Acknowledge(second.Id, null);
        Assert.True(first.CanRelease(first, false));
        Assert.False(first.CanRelease(null, true));
        Assert.False(first.CanRelease(second, true));
        Assert.False(second.CanRelease(second, false));
        second.Acknowledge(second.Id, true);
        second.Acknowledge(second.Id, false); // no stale clean reply can clear a draft
        Assert.False(second.CanRelease(second, false));
        Assert.True(second.CanRelease(second, true));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(null, true)]
    public void TrayReleaseRequestsExplicitDiscardOnlyForEditsOrUnknownState(bool? edits, bool submenu)
    {
        var page = new ConsoleSuspension();
        page.Acknowledge(page.Id, edits);
        var calls = new List<bool>();
        Exception? error = null;
        using var item = page.CreateMenuItem(confirm =>
        {
            calls.Add(confirm);
            return Task.CompletedTask;
        }, ex => error = ex);
        Assert.Equal(submenu, item.HasDropDownItems);
        if (submenu)
        {
            var choice = Assert.Single(item.DropDownItems.Cast<ToolStripItem>());
            Assert.Contains("舍弃", choice.Text);
            Assert.Empty(calls);
            choice.PerformClick();
        }
        else item.PerformClick();
        Assert.Null(error);
        Assert.Equal(submenu, Assert.Single(calls));
    }

    [Fact]
    public void TrayReleaseCatchesAsyncFailureWithoutRetryingBehindTheUsersBack()
    {
        var page = new ConsoleSuspension();
        page.Acknowledge(page.Id, false);
        var failure = new InvalidOperationException("simulated controller failure");
        int attempts = 0;
        Exception? reported = null;
        using var item = page.CreateMenuItem(_ =>
        {
            attempts++;
            return Task.FromException(failure);
        }, ex => reported = ex);
        item.PerformClick();
        Assert.Equal(1, attempts);
        Assert.Same(failure, reported);
    }

    [Fact]
    public void ExitAuditFollowsAnOrphanedRendererButNeverAReusedPid()
    {
        var root = new RawProcessRecord { Pid = 12, ParentPid = 9, CreateTime = 100, Name = "msedgewebview2.exe" };
        var renderer = root with { Pid = 15, ParentPid = 12, CreateTime = 110 };
        var external = root with { Pid = 42, ParentPid = 35 };
        var tracked = Program.IdentifyWebViews(new[] { root, renderer, external }, 9);
        Assert.Equal(2, tracked.Count);
        Assert.Equal((15u, 110L), Assert.Single(Program.IdentifyWebViews(new[] { renderer, external }, 9, tracked)));
        Assert.Empty(Program.IdentifyWebViews(new[] { renderer with { CreateTime = 111 } }, 9, tracked));
        Assert.Throws<InvalidOperationException>(() =>
            Program.IdentifyWebViews(new[] { root with { CreateTime = 0 } }, 9));
    }

    [Theory]
    [InlineData(L2LifecycleState.Initializing)]
    [InlineData(L2LifecycleState.Disposing)]
    [InlineData(L2LifecycleState.WaitingBrowserExit)]
    [InlineData(L2LifecycleState.Unloaded)]
    public void MissingControlsDuringTransitionsDoNotRequestASecondBrowser(L2LifecycleState state)
    {
        var generation = new BrowserGeneration();
        Assert.False(generation.TryFail(generation, state));
        Assert.False(generation.NeedsReplacement(state, hasControls: false));
        Assert.False(generation.CanOfferRetry(generation, state, exiting: false));
    }

    [Theory]
    [InlineData(L2LifecycleState.Active, true)]
    [InlineData(L2LifecycleState.Suspended, false)]
    public void DuplicateExitNotificationsAreCoalescedAndOnlyVisibleHostMayOfferRetry(
        L2LifecycleState state, bool offerRetry)
    {
        var generation = new BrowserGeneration();
        Assert.False(generation.NeedsReplacement(state, hasControls: true));
        Assert.True(generation.NeedsReplacement(state, hasControls: false));
        Assert.True(generation.TryFail(generation, state));
        Assert.False(generation.TryFail(generation, state));
        Assert.False(generation.CanDeliverTo(generation));
        Assert.True(generation.NeedsReplacement(state, hasControls: true));
        Assert.Equal(offerRetry, generation.CanOfferRetry(generation, state, exiting: false));
        Assert.False(generation.CanOfferRetry(generation, state, exiting: true));
    }

    [Fact]
    public void OldEventsAndQueuedRetryCannotReplaceAnAlreadyReopenedBrowser()
    {
        var old = new BrowserGeneration();
        var reopened = new BrowserGeneration();
        const L2LifecycleState state = L2LifecycleState.Active;
        Assert.False(old.TryFail(reopened, state));
        Assert.False(old.Failed);
        Assert.False(old.CanDeliverTo(reopened));
        Assert.True(old.TryFail(old, state));
        Assert.False(old.CanOfferRetry(reopened, state, exiting: false));
        Assert.False(reopened.NeedsReplacement(state, hasControls: true));
        Assert.True(reopened.CanDeliverTo(reopened));
    }

    [Fact]
    public void NativeRetryIsKeyboardAccessibleAndDoesNotShowAWindowOrLoopOnFailure()
    {
        using var form = new Form();
        int attempts = 0, failures = 0;
        var retry = MainConsoleHost.AttachRetryButton(form, () =>
        {
            attempts++;
            return Task.FromException(new InvalidOperationException("Simulated browser failure"));
        }, _ => failures++);
        Assert.False(form.Visible);
        Assert.Equal(0, attempts);
        Assert.Same(retry, form.AcceptButton);
        Assert.True(retry.TabStop);
        Assert.Equal("重新打开主控台", retry.AccessibleName);

        // Raise only the managed event on the hidden control; no OS input or real browser.
        var click = typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        click.Invoke(retry, new object[] { EventArgs.Empty });
        click.Invoke(retry, new object[] { EventArgs.Empty });
        Assert.Equal(1, attempts);
        Assert.Equal(1, failures);
        Assert.False(form.Visible);
    }

    [Fact]
    public void AutoRecoveryPolicyLimitsRepeatedFailuresAndResetsAfterWindow()
    {
        var policy = new BrowserAutoRecoveryPolicy();
        Assert.True(policy.TryAcquire(10_000, out int a1, out int d1));
        Assert.Equal(1, a1);
        Assert.Equal(600, d1);

        Assert.True(policy.TryAcquire(15_000, out int a2, out int d2));
        Assert.Equal(2, a2);
        Assert.Equal(2000, d2);

        // 3rd attempt within 60s window is blocked to prevent crash loops.
        Assert.False(policy.TryAcquire(20_000, out int a3, out int d3));
        Assert.Equal(2, a3);
        Assert.Equal(0, d3);

        // After the oldest attempt ages out (>= 60_000ms), recovery is allowed again.
        Assert.True(policy.TryAcquire(70_000, out int a4, out int d4));
        Assert.Equal(2, a4);
        Assert.Equal(2000, d4);
    }

    [Fact]
    public void NativeRetryCustomTextPreservesAccessibilityContract()
    {
        using var form = new Form();
        var retry = MainConsoleHost.AttachRetryButton(
            form,
            () => Task.CompletedTask,
            _ => { },
            "主控台连接已中断，正在自动恢复… (立即重开 &R)");
        Assert.Contains("自动恢复", retry.Text);
        Assert.Equal("重新打开主控台", retry.AccessibleName);
        Assert.Same(retry, form.AcceptButton);
        Assert.True(retry.TabStop);
    }
}
