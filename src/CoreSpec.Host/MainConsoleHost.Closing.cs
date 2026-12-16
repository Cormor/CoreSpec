namespace CoreSpec.Host;

public sealed partial class MainConsoleHost
{
    private ConsoleCloseCheck? _closeCheck;
    private UnansweredClose? _unansweredClose;
    internal Action<string>? CloseNotice { get; init; }
    internal bool HasCloseRequest => _closeCheck != null;

    private void CancelCloseCheck()
    {
        _unansweredClose = null;
        var check = _closeCheck;
        _closeCheck = null;
        if (check == null) return;
        check.Cancel();
        PostJsonToUi(new { type = "window.closeCancel", id = check.Id }, check.Page);
    }

    private bool AcceptCloseDecision(BrowserGeneration page, string? id, string? choice)
    {
        if (_closeCheck is not { } check || !check.Answer(page, id, choice)) return false;
        if (choice == "prompt" && (_windowMinimized || check.Plan.IsTrayAction && _form?.ContainsFocus != true))
            CloseNotice?.Invoke("还有未提交的编辑，请从任务栏切回主控台选择如何处理。");
        return true;
    }

    // No lifecycle lock while waiting for a user. Open, shutdown and browser
    // recovery remain independent and invalidate the old request.
    private async Task<CloseAnswer> AskBeforeLeavingAsync(ClosePlan plan)
    {
        if (_forceClosing) return CloseAnswer.Cancel;
        if (_closeCheck is { } active)
        {
            if (!active.Prompted || active.Result.IsCompleted) return CloseAnswer.Cancel;
            // A second X dismisses the question, never answers "discard".
            // This also recovers the host if a renderer freezes after opening
            // the prompt. A different gesture needs a fresh question.
            CancelCloseCheck();
            if (active.Plan == plan) return CloseAnswer.Cancel;
        }
        if (plan.Reason == "retain" || _state != L2LifecycleState.Active ||
            !_webViewReady || _generation.Failed) return CloseAnswer.Proceed;

        var check = _closeCheck = new ConsoleCloseCheck(_generation, plan);
        try
        {
            PostJsonToUi(new { type = "window.closeCheck", id = check.Id, plan.Reason, plan.Seconds }, check.Page);
            if (await Task.WhenAny(check.Result, Task.Delay(1500)) != check.Result)
                check.ExpireIfSilent();
            var answer = await check.Result;
            if (_forceClosing || _closeCheck != check || !check.Page.CanDeliverTo(_generation) ||
                _state != L2LifecycleState.Active || !_webViewReady)
                return CloseAnswer.Cancel;
            if (answer != CloseAnswer.Unanswered)
            {
                _unansweredClose = null;
                return answer;
            }

            // Don't equate a slow renderer with a clean page. Allow an
            // explicit retry of the same gesture if it is still unresponsive.
            PostJsonToUi(new { type = "window.closeCancel", id = check.Id }, check.Page);
            _logger.Warn("WebView2", "No response to edit check before " + plan.Reason);
            long now = Environment.TickCount64;
            if (_unansweredClose?.Matches(check.Page, plan, now) == true)
            {
                _unansweredClose = null;
                return CloseAnswer.Proceed;
            }
            _unansweredClose = new(check.Page, plan, now);
            CloseNotice?.Invoke("页面未响应，已保留主控台。15 秒内再次执行相同操作时，若仍无响应，未提交的编辑将丢失。");
            return CloseAnswer.Cancel;
        }
        finally
        {
            if (_closeCheck == check) _closeCheck = null;
        }
    }

    private async Task CloseFromWindowAsync()
    {
        var plan = ClosePlan.ForWindow(_settingsStore.Load(), _browserHardwareAccel);
        var answer = await AskBeforeLeavingAsync(plan);
        if (answer == CloseAnswer.Cancel || _forceClosing || _form is not { IsDisposed: false }) return;
        if (answer == CloseAnswer.Minimize)
        {
            _form.WindowState = FormWindowState.Minimized;
            return;
        }
        if (plan != ClosePlan.ForWindow(_settingsStore.Load(), _browserHardwareAccel))
        {
            CloseNotice?.Invoke("关窗方式刚刚发生变化。已保留主控台，请重新选择。");
            return;
        }

        CaptureFormGeometry(debouncePersist: false);
        FlushPendingWorkspaceState();
        if (plan.Reason == "exit") _uiSync.Post(_ => _onRequestExit(), null);
        else await SuspendToTrayAsync(plan);
    }

    internal async Task<bool> ConfirmTrayDepartureAsync(bool exit, ConsoleSuspension? consent)
    {
        // A dormant page cannot be queried. Its existing suspension receipt
        // suffices, but consent from the menu belongs to that occurrence only.
        if (_forceClosing || consent != null && consent != SuspendedPage) return false;
        if (SuspendedPage is { } page)
            return page.CanRelease(SuspendedPage, consent == page);
        if (_state == L2LifecycleState.Active && _suspension != null) return false;
        return await AskBeforeLeavingAsync(new ClosePlan(exit ? "trayExit" : "trayElevate")) == CloseAnswer.Proceed;
    }
}
