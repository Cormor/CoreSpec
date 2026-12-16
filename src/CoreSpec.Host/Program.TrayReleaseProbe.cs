using System.Diagnostics;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

internal static partial class Program
{
    // Exercise the same menu click without installing an icon in the user's
    // notification area. No test can infer reclaimed memory from State alone.
    private static async Task ClickReleaseItemAsync(MainConsoleHost host)
    {
        var page = host.SuspendedPage ?? throw new InvalidOperationException("未保留已收起的页面");
        if (page.NeedsConfirmation) throw new InvalidOperationException("页面没有确认编辑已清空");
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var item = page.CreateMenuItem(async discard =>
        {
            bool released = await host.ReleaseFromTrayAsync(page, discard);
            done.TrySetResult(released && !discard);
        }, ex => done.TrySetException(ex));
        item.PerformClick();
        if (!await done.Task.WaitAsync(TimeSpan.FromSeconds(10)) || await host.ReleaseFromTrayAsync(page, true))
            throw new InvalidOperationException("释放命令没有恰好生效一次");
    }

    private static async Task<object> ExerciseTrayReleaseAsync(MainConsoleHost host, SystemTelemetryEngine engine,
        SettingsStore settings, IntPtr foreground)
    {
        async Task CheckPageAsync()
        {
            string? cmd = TryReadProcessCommandLine(host.CurrentBrowserPid);
            if (cmd == null || !HasExactSwitchToken(cmd, "--disable-gpu-shader-disk-cache") ||
                HasExactSwitchToken(cmd, "--disable-gpu") || HasExactSwitchToken(cmd, "--disable-gpu-compositing"))
                throw new InvalidOperationException("无法确认浏览器已接收允许加速的参数");
            var pref = settings.Load();
            if (engine.IsElevated || !pref.HardwareGpuAccel || pref.Palette != "gold" ||
                pref.L2IdleDisposeSec != -1 || pref.SampleIntervalMs != 500 || pref.NetTraceMode != "always_on" ||
                foreground != User32Api.GetForegroundWindow() ||
                await host.EvaluateScriptAsync("!document.hidden && document.documentElement.dataset.palette==='gold' && document.getElementById('appShell').clientWidth>0") != "true")
                throw new InvalidOperationException("重开时配置、权限、前台或可见内容不符");
        }

        await CheckPageAsync();
        uint browser = host.CurrentBrowserPid;
        // The isolated editor starts with governance off. Create a draft,
        // never save it, and prove it survives an ordinary warm resume.
        await host.EvaluateScriptAsync("document.querySelector('.nav-item[data-view=governance]').click()");
        const string field = "document.querySelector('#govTrim input[name=ramThresholdPct]')";
        for (int n = 0; n < 50 && await host.EvaluateScriptAsync("!!" + field) != "true"; ++n)
            await Task.Delay(100);
        if (await host.EvaluateScriptAsync("(()=>{const el=" + field +
            ";el.focus({preventScroll:true});el.value='71';el.dispatchEvent(new Event('input',{bubbles:true}));return document.activeElement===el && document.getElementById('govDirtyStatus').dataset.dirty==='true'})()") != "true")
            throw new InvalidOperationException("未形成待提交编辑");

        await CloseToTrayAsync(host);
        var initial = ReadRendererState(host, expectSuspended: true);
        var draft = host.SuspendedPage ?? throw new InvalidOperationException("主控台未保留");
        if (draft.HasEdits != true || await host.ReleaseFromTrayAsync(draft, false))
            throw new InvalidOperationException("未保护待提交编辑");
        var retained = await ObserveConsoleAsync(engine, 22);
        var beforeResume = ReadRendererState(host, expectSuspended: true);
        if (engine.IsTier1OrFlyoutActive || host.SuspendedPage != draft || host.CurrentBrowserPid != browser ||
            foreground != User32Api.GetForegroundWindow())
            throw new InvalidOperationException("保留期间出现错误的释放、采样或前台变化");
        var clock = Stopwatch.StartNew();
        await host.ShowOrActivateAsync();
        var awake = ReadRendererState(host, expectSuspended: false);
        if (host.CurrentBrowserPid != browser || await host.ReleaseFromTrayAsync(draft, true) ||
            !await WaitForPageAsync(host, "!document.hidden && document.activeElement===" + field +
                " && document.activeElement.value==='71' && document.activeElement.offsetWidth>0"))
            throw new InvalidOperationException("未恢复原页面编辑");
        long warmResumeMs = clock.ElapsedMilliseconds;

        await host.EvaluateScriptAsync("document.getElementById('govReset').click();document.querySelector('.nav-item[data-view=overview]').click()");
        var closing = CaptureWebViews(browser);
        if (closing.Count == 0) throw new InvalidOperationException("未跟踪到待释放的浏览器");
        await CloseToTrayAsync(host);
        var beforeRelease = ReadRendererState(host, expectSuspended: true);
        if (await host.ReleaseFromTrayAsync(draft, true))
            throw new InvalidOperationException("过期菜单释放了第二次收起的页面");
        clock.Restart();
        await ClickReleaseItemAsync(host);
        int remaining = await WaitForWebViewsAsync(closing);
        if (remaining != 0 || engine.IsTier1OrFlyoutActive || engine.IsPaused)
            throw new InvalidOperationException("单次释放后有残留或改变了采样");
        long releaseMs = clock.ElapsedMilliseconds;
        clock.Restart();
        await host.ShowOrActivateAsync();
        if (!await host.WaitUiReadyAsync(15000) || host.CurrentBrowserPid == 0 ||
            closing.Overlaps(CaptureWebViews(host.CurrentBrowserPid)))
            throw new InvalidOperationException("单次释放后没有创建新页面");
        long reopenMs = clock.ElapsedMilliseconds;
        await CheckPageAsync();
        return new { warmResumeMs, initial, retained, beforeResume, awake, beforeRelease,
            releaseMs, tracked = closing.Count, remaining, reopenMs,
            draftPreserved = true, staleRejected = true, preferencesPreserved = true, accelerationAllowed = true };
    }
}
