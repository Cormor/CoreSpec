using CoreSpec.Control;

namespace CoreSpec.Host;

internal static partial class Program
{
    // Private settings and the real Form.Close → WebView2 → C29 → host path.
    // Inspect the tray decisions, never call the application's exit/UAC actions.
    private static async Task<bool> ExerciseCloseChoicesAsync(MainConsoleHost host, SettingsStore store, bool paused,
        Func<Task> capture)
    {
        var original = store.Load();
        var window = host.WindowForm ?? throw new InvalidOperationException("主控台尚未打开");
        uint browser = host.CurrentBrowserPid;
        const string field = "document.querySelector('#govTrim input[name=ramThresholdPct]')";
        const string open = "document.getElementById('draftDialog').open";
        const string preserved = field + "?.value === '71' && document.getElementById('govDirtyStatus').dataset.dirty === 'true'";

        void ApplyClosePreferences(int delay, bool gpu = false, bool tray = true)
        {
            var current = store.Update(s =>
            {
                s.L2IdleDisposeSec = delay;
                s.HardwareGpuAccel = gpu;
                s.MinimizeToTrayOnClose = tray;
            });
            host.NotifyExternalSettingsChanged(current, paused);
        }

        async Task RequireAsync(string expression, string error)
        {
            if (host.State != L2LifecycleState.Active || host.CurrentBrowserPid != browser ||
                !await WaitForPageAsync(host, expression)) throw new InvalidOperationException(error);
        }

        async Task CheckPromptAsync(string effect, bool tray = false)
        {
            await RequireAsync(open + " && document.activeElement.id==='draftContinue'" +
                " && document.getElementById('draftKinds').textContent.includes('治理参数')" +
                $" && document.getElementById('draftEffect').textContent.includes('{effect}')" +
                $" && document.getElementById('draftMinimize').hidden === {(tray ? "true" : "false")}",
                "关闭前未说明编辑影响：" + effect);
        }

        async Task ChooseAsync(string id)
        {
            await host.EvaluateScriptAsync($"document.getElementById('{id}').click()");
            for (int i = 0; i < 80 && host.HasCloseRequest; ++i) await Task.Delay(25);
            if (host.HasCloseRequest) throw new InvalidOperationException("关闭前选择未送达：" + id);
        }

        try
        {
            await host.EvaluateScriptAsync(
                "document.querySelector('.nav-item[data-view=governance]').click();" +
                "document.querySelector('[data-gov-tab=overview]').click();" +
                "document.getElementById('govCancel')?.click();document.getElementById('govReset').click()");
            await RequireAsync("!!" + field, "找不到编辑控件");
            await host.EvaluateScriptAsync("(()=>{const el=" + field +
                ";el.value='71';el.dispatchEvent(new Event('input',{bubbles:true}));" +
                "document.querySelector('.nav-item[data-view=settings]').click()})()");
            await RequireAsync(preserved, "切换页面后丢失了原编辑");
            ApplyClosePreferences(20);
            await RequireAsync("document.getElementById('idleCloseEffect').textContent.includes('20 秒')",
                "页面未显示当前关窗策略");
            window.Close();
            await CheckPromptAsync("20 秒");
            await capture();
            await ChooseAsync("draftContinue");
            await RequireAsync("!" + open + " && " + preserved, "继续编辑没有保留草稿");

            foreach (bool exit in new[] { true, false })
            {
                var answer = host.ConfirmTrayDepartureAsync(exit, null);
                await CheckPromptAsync(exit ? "退出核鉴" : "管理员", tray: true);
                await ChooseAsync("draftContinue");
                if (await answer.WaitAsync(TimeSpan.FromSeconds(2)))
                    throw new InvalidOperationException("托盘取消触发了离开操作");
            }

            foreach (var (delay, gpu, tray, wording) in new[]
            {
                (0, false, true, "立即释放"), (-1, true, true, "加速"), (20, false, false, "退出核鉴")
            })
            {
                ApplyClosePreferences(delay, gpu, tray);
                window.Close();
                await CheckPromptAsync(wording);
                await ChooseAsync("draftContinue");
                await RequireAsync("!" + open + " && " + preserved, "取消关窗时丢失草稿：" + wording);
            }

            ApplyClosePreferences(10);
            window.Close();
            await CheckPromptAsync("10 秒");
            await ChooseAsync("draftMinimize");
            if (window.WindowState != FormWindowState.Minimized || host.State != L2LifecycleState.Active)
                throw new InvalidOperationException("最小化保留误入释放计时");
            var leaveMinimized = host.ConfirmTrayDepartureAsync(true, null);
            await CheckPromptAsync("退出核鉴", tray: true);
            await ChooseAsync("draftContinue");
            if (await leaveMinimized.WaitAsync(TimeSpan.FromSeconds(2)) ||
                window.WindowState != FormWindowState.Minimized)
                throw new InvalidOperationException("取消托盘退出时未保留最小化窗口");
            await host.ShowOrActivateAsync();
            await RequireAsync("!document.hidden && " + preserved, "从最小化恢复时丢失草稿");

            window.Close();
            await CheckPromptAsync("10 秒");
            await ChooseAsync("draftProceed");
            await WaitForStateAsync(host, L2LifecycleState.Suspended, 5000);
            var receipt = host.SuspendedPage;
            if (receipt?.HasEdits != true || await host.ConfirmTrayDepartureAsync(true, null) ||
                await host.ConfirmTrayDepartureAsync(false, null))
                throw new InvalidOperationException("挂起时未保护待提交编辑");
            ReadRendererState(host, expectSuspended: true);
            await host.ShowOrActivateAsync();
            ReadRendererState(host, expectSuspended: false);
            await RequireAsync("!document.hidden && " + preserved, "宽限期内重开丢失草稿");
            if (await host.ConfirmTrayDepartureAsync(true, receipt))
                throw new InvalidOperationException("复用了先前收起时的托盘决定");

            // Form.Close hides synchronously and then yields for the web
            // receipt. Race it with a settings write in this isolated profile.
            ApplyClosePreferences(-1);
            window.Close();
            store.Update(s => { s.L2IdleDisposeSec = 0; s.HardwareGpuAccel = true; });
            await WaitForStateAsync(host, L2LifecycleState.Suspended, 5000);
            if (host.SuspendedPage?.HasEdits != true)
                throw new InvalidOperationException("迟到的释放设置覆盖了挂起草稿");
            await host.ShowOrActivateAsync();
            await RequireAsync("!document.hidden && " + preserved, "加速设置变化导致重开时丢失草稿");
            if (host.CurrentBrowserPid != browser)
                throw new InvalidOperationException("暂存草稿时重建了浏览器");
            window.Close();
            await CheckPromptAsync("加速");
            await ChooseAsync("draftContinue");

            await host.EvaluateScriptAsync("document.getElementById('govReset').click()");
            await RequireAsync("document.getElementById('govDirtyStatus').dataset.dirty==='false'", "放弃修改未清除草稿");
            return true;
        }
        finally
        {
            ApplyClosePreferences(original.L2IdleDisposeSec, original.HardwareGpuAccel, original.MinimizeToTrayOnClose);
        }
    }
}
