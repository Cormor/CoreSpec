using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

internal static partial class Program
{
    private static int RunOffscreenVerification(string outDir, int observeIdleSec)
    {
        outDir = Path.GetFullPath(outDir.Trim());
        Directory.CreateDirectory(outDir);
        IntPtr fgBefore = User32Api.GetForegroundWindow();

        // Generate 4 styles x 5 sizes (16/20/24/28/32) x 2 taskbar themes x 3 loads tray preview grid
        string trayGridPath = Path.Combine(outDir, "tray-preview-grid.png");
        TrayIconRenderer.GenerateTrayPreviewGrid(trayGridPath);

        // Compute guaranteed offscreen coordinate outside ALL physical monitors
        Rectangle vScreen = SystemInformation.VirtualScreen;
        Point offscreenOrigin = new Point(vScreen.Right + 320, vScreen.Top + 120);

        var logger = new BoundedLogger(Path.Combine(outDir, "logs"));
        string settingsPath = Path.Combine(outDir, "verify-settings.json");
        var settingsStore = new SettingsStore(settingsPath);
        settingsStore.Save(new AppSettings
        {
            Palette = "telemetry",
            Theme = "dark",
            A11y = "standard",
            HardwareGpuAccel = false,
            L2IdleDisposeSec = 0
        });

        var assets = new EmbeddedAssetStore();
        var ledger = new SuspendedLedgerStore(Path.Combine(outDir, "verify-ledger.json"));
        var autoStart = new AutoStartManager("CoreSpec_Verify_Unused");
        var startupMgr = new StartupManager();
        var serviceMgr = new ServiceManager();

        using var engine = new SystemTelemetryEngine(_nvml.Open);
        engine.SetTier1Active(true);
        var firstScan = engine.SampleOnce();
        Thread.Sleep(450);
        var frame = engine.SampleOnce();

        var processCtrl = new ProcessController(ledger, logger, engine.GetOwnedProcessIds);
        int exitCode = 0;

        // Run verification inside a proper WinForms STA message pump
        var verifyContext = new ApplicationContext();
        var syncCtx = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(syncCtx);

        syncCtx.Post(async _ =>
        {
            try
            {
                var governance = IsolatedGovernance(engine, processCtrl, outDir);
                using var verifyEngine = governance.Engine;
                var rule = new ProcessRule { Pattern = "CoreSpec.TestTarget.exe", Enabled = false };
                governance.Save(governance.Config with { Rules = new() { rule } });
                var roundtrip = new GovernanceStore(Path.Combine(outDir, "verify-governance.json")).Load();
                bool governanceRoundtripOk = !roundtrip.MasterEnabled && roundtrip.Rules.Count == 1 &&
                    roundtrip.Rules[0].Id == rule.Id && roundtrip.Rules[0].Pattern == rule.Pattern && !roundtrip.Rules[0].Enabled;
                governance.Save(new GovernanceConfig());
                var capturedFiles = new List<string> { trayGridPath };
                bool focusPreserved = true;
                using var targetGuard = new OffscreenTargetProcess();

                void CheckFocus(string step)
                {
                    IntPtr fgNow = User32Api.GetForegroundWindow();
                    if (fgBefore != IntPtr.Zero && fgNow != fgBefore)
                    {
                        focusPreserved = false;
                        logger.Warn("Verify", $"Foreground window changed at {step}: before=0x{fgBefore:X} now=0x{fgNow:X}");
                    }
                }

                // 1. Capture L1 pure-native GDI+ Flyout HUD offscreen (dark + light + un-elevated net ranking)
                var palCyan = DesignTokenPaletteLoader.Load(assets, "telemetry", "dark", "standard");
                using (var flyout = new FlyoutHudForm(palCyan, isElevated: false, readHistory: engine.ReadFlyoutHistory))
                {
                    flyout.UpdateTelemetry(firstScan, SystemTelemetryEngine.GetTopProcessesForFlyout(firstScan, "cpu"));
                    using (var waiting = flyout.CaptureToBitmap())
                    {
                        string path = Path.Combine(outDir, "01f_l1_waiting_for_rates.png");
                        waiting.Save(path, ImageFormat.Png);
                        capturedFiles.Add(path);
                    }
                    flyout.UpdateTelemetry(frame, SystemTelemetryEngine.GetTopProcessesForFlyout(frame, "cpu", 5));
                    flyout.ShowAtOffscreenForVerification(offscreenOrigin);
                    Application.DoEvents();
                    await Task.Delay(120);
                    CheckFocus("L1_Flyout_Show");
                    using var bmp = flyout.CaptureToBitmap();
                    string p = Path.Combine(outDir, "01_l1_flyout_telemetry_dark.png");
                    bmp.Save(p, ImageFormat.Png);
                    capturedFiles.Add(p);

                    flyout.SetSortBy("net");
                    flyout.UpdateTelemetry(frame, SystemTelemetryEngine.GetTopProcessesForFlyout(frame, "net", 5));
                    using var bmpNet = flyout.CaptureToBitmap();
                    string pNet = Path.Combine(outDir, "01c_l1_flyout_net_unelevated.png");
                    bmpNet.Save(pNet, ImageFormat.Png);
                    capturedFiles.Add(pNet);

                    flyout.SetSortBy("cpu");
                    flyout.UpdateTelemetry(frame, SystemTelemetryEngine.GetTopProcessesForFlyout(frame, "cpu", 5));
                    var palLight = DesignTokenPaletteLoader.Load(assets, "telemetry", "light", "standard");
                    flyout.UpdateTheme(palLight);
                    using var bmpLight = flyout.CaptureToBitmap();
                    string pLight = Path.Combine(outDir, "01b_l1_flyout_telemetry_light.png");
                    bmpLight.Save(pLight, ImageFormat.Png);
                    capturedFiles.Add(pLight);

                    flyout.HideHud();
                }

                // 2. Launch L2 WebView2 MainConsoleHost strictly offscreen with --disable-gpu --disable-gpu-compositing
                AppSettings? appliedSettings = null;
                var consoleHost = new MainConsoleHost(
                    engine, processCtrl, startupMgr, serviceMgr, autoStart,
                    settingsStore, assets, logger,
                    onSettingsChanged: current => appliedSettings = current,
                    onRequestExit: () => { }, governanceEngine: verifyEngine) { Governance = governance };
                governance.Changed += consoleHost.PushGovernanceState;
                consoleHost.ConfigureControlVerification(offscreenOrigin, Path.Combine(outDir, "webview2-udf"), targetGuard);

                engine.FrameCaptured += consoleHost.PushLiveFrame;
                engine.FastFrameCaptured += consoleHost.PushFastFrame;
                try
                {
                engine.Start();

                var openWatch = Stopwatch.StartNew();
                await consoleHost.ShowOrActivateAsync();
                bool ready = await consoleHost.WaitUiReadyAsync(20000);
                long firstReadyMs = openWatch.ElapsedMilliseconds;
                CheckFocus("L2_First_Open");

                if (!ready)
                    throw new InvalidOperationException("L2 WebView2 UI did not report ui.ready within 20s.");

                // Feed 3 live ticks so sparklines, timeline & 3D heights are populated with real data
                for (int t = 0; t < 3; t++)
                {
                    await Task.Delay(1000);
                    var f = engine.SampleOnce(forceProcessScan: true);
                    consoleHost.PushLiveFrame(f);
                }
                await Task.Delay(450);

                async Task WaitTwoRafAsync()
                {
                    await consoleHost.EvaluateScriptAsync("(() => { window.__coreSpecRafCount = 0; const tick = () => { window.__coreSpecRafCount++; if (window.__coreSpecRafCount < 2) requestAnimationFrame(tick); }; requestAnimationFrame(tick); })()");
                    var swRaf = Stopwatch.StartNew();
                    while (swRaf.ElapsedMilliseconds < 500)
                    {
                        string rafRes = await consoleHost.EvaluateScriptAsync("window.__coreSpecRafCount");
                        if (int.TryParse(rafRes, out int count) && count >= 2) break;
                        await Task.Delay(25);
                    }
                }

                async Task<string> ReadViewportAsync()
                {
                    return await consoleHost.EvaluateScriptAsync("JSON.stringify({ innerWidth: window.innerWidth, innerHeight: window.innerHeight, dpr: window.devicePixelRatio })");
                }

                async Task<string> RunHorizontalScrollbarCheckAsync(string viewportLabel)
                {
                    await Task.Delay(120);
                    await WaitTwoRafAsync();
                    var swHoriz = Stopwatch.StartNew();
                    await consoleHost.EvaluateScriptAsync(@"(() => {
                        const v = window.__corespecVerify || window.__coreSpecTest;
                        const t = window.__coreSpecTest;
                        const fn = (v && v.verifyHorizontalScrollbarAutoHide) || (t && t.verifyHorizontalScrollbarAutoHide);
                        window.__coreSpecHorizCheckState = { done: false, result: { ok: false, error: 'missing verifyHorizontalScrollbarAutoHide' } };
                        (async () => {
                            try {
                                if (typeof fn === 'function') {
                                    window.__coreSpecHorizCheckState.result = await Promise.resolve(fn());
                                }
                            } catch (e) {
                                window.__coreSpecHorizCheckState.result = { ok: false, error: String(e) };
                            } finally {
                                window.__coreSpecHorizCheckState.done = true;
                            }
                        })();
                        return true;
                    })()");

                    string raw = $"{{\"ok\":false,\"error\":\"timeout at {viewportLabel}\"}}";
                    while (swHoriz.ElapsedMilliseconds < 25000)
                    {
                        string pollJson = await consoleHost.EvaluateScriptAsync("window.__coreSpecHorizCheckState");
                        if (!string.IsNullOrWhiteSpace(pollJson) && pollJson != "null")
                        {
                            try
                            {
                                using var hDoc = JsonDocument.Parse(pollJson);
                                if (hDoc.RootElement.ValueKind == JsonValueKind.Object &&
                                    hDoc.RootElement.TryGetProperty("done", out var doneEl) &&
                                    doneEl.ValueKind == JsonValueKind.True &&
                                    hDoc.RootElement.TryGetProperty("result", out var resEl))
                                {
                                    raw = resEl.GetRawText();
                                    break;
                                }
                            }
                            catch
                            {
                            }
                        }
                        await Task.Delay(50);
                    }
                    return raw;
                }

                async Task Snap(string fileName, string? jsBefore = null, int waitMs = 450)
                {
                    if (!string.IsNullOrEmpty(jsBefore))
                    {
                        await consoleHost.EvaluateScriptAsync(jsBefore);
                    }
                    await Task.Delay(waitMs);
                    await WaitTwoRafAsync();
                    CheckFocus(fileName);
                    byte[] png = await consoleHost.CaptureScreenshotPngAsync();
                    string path = Path.Combine(outDir, fileName);
                    await File.WriteAllBytesAsync(path, png);
                    capturedFiles.Add(path);
                }

                // Multi-theme & views (1440x900)
                consoleHost.ResizeForVerification(1440, 900);
                await Snap("02_l2_overview_telemetry_dark_1440x900.png");
                string vp1440 = await ReadViewportAsync();
                string clip1440Std = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");

                await consoleHost.EvaluateScriptAsync("document.querySelector('#overviewHeaderModeSeg [data-header-mode=\"compact\"]')?.click()");
                await Task.Delay(120);
                await WaitTwoRafAsync();
                string clip1440Compact = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");

                await consoleHost.EvaluateScriptAsync("document.querySelector('#overviewHeaderModeSeg [data-header-mode=\"collapsed\"]')?.click()");
                await Task.Delay(120);
                await WaitTwoRafAsync();
                string clip1440Collapsed = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");

                await consoleHost.EvaluateScriptAsync("(document.querySelector('#overviewCollapsedModeSeg [data-header-mode=\"standard\"]') || document.querySelector('#overviewHeaderModeSeg [data-header-mode=\"standard\"]'))?.click()");
                await Task.Delay(120);
                await WaitTwoRafAsync();

                await Snap("03_l2_drawer_open.png", "window.__coreSpecTest && window.__coreSpecTest.openFirstDrawer && window.__coreSpecTest.openFirstDrawer()", 650);
                await Snap("04_l2_hardware_gpu.png", "window.__coreSpecTest && window.__coreSpecTest.switchView && window.__coreSpecTest.switchView('hardware')", 1200);
                string clipHw = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");
                await Snap("04b_l2_hardware_gpu_cockpit.png", "window.__coreSpecTest?.setHardwareSubTab?.('gpu')", 1200);
                var worker = engine.NvmlWorker;
                var hardwareFrame = engine.GetLatestRawFrame();
                var sensorAudit = new
                {
                    _nvml.Mode, _nvml.Replies,
                    pciBindings = engine.LatestGpu.Devices.Count(d => d.Sensors is { Source: "nvml", PciBound: true }),
                    workerActive = worker.Pid != 0,
                    workerAccounted = hardwareFrame?.AllProcesses.Any(p => worker.Matches(p.Pid, p.CreateTime) && p.IsSelfOrOwned) == true,
                    hostPrivateWsMb = hardwareFrame?.Self.HostPrivateWsMb,
                    webViewPrivateWsMb = hardwareFrame?.Self.WebViewPrivateWsMb
                };
                string clipGpuCockpit = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");
                await Snap("04c_l2_hardware_disk.png", "window.__coreSpecTest?.setHardwareSubTab?.('disk')", 600);
                var drives = engine.GetLatestRawFrame()?.Disk.Drives;
                var diskAudit = new
                {
                    counterRows = drives?.Count ?? 0,
                    capacityRows = drives?.Count(d => d.TotalGb > 0) ?? 0,
                    temperatureRows = drives?.Count(d => d.TempC.HasValue) ?? 0,
                    rendered = await consoleHost.EvaluateScriptAsync(
                        "(() => {const t = document.getElementById('hwDiskTableBody'); return {rows:t.rows.length, capacity:t.querySelectorAll('td[title*=\"GiB\"]').length, permissionButtons:t.querySelectorAll('button.hw-temp-permission').length};})()")
                };
                await consoleHost.EvaluateScriptAsync("window.__coreSpecTest?.setHardwareSubTab?.('all')");
                await Snap("05_l2_network_ports.png", "window.__coreSpecTest && window.__coreSpecTest.switchView && window.__coreSpecTest.switchView('network')", 700);
                string clipNet = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");
                string? clipGov = null, ruleEditorAudit = null;
                if (await consoleHost.EvaluateScriptAsync("!!document.getElementById('view-governance')") == "true")
                {
                    await Snap("05b_l2_governance.png", "window.__coreSpecTest.switchView('governance')", 700);
                    clipGov = await consoleHost.EvaluateScriptAsync("document.getElementById('view-governance').getClientRects().length ? window.__coreSpecTest.verifyZeroClipping() : {ok:false}");
                    string isHeteroJs = engine.Topology.IsHeterogeneous ? "true" : "false", isSmtJs = engine.Topology.LogicalCoreCount > engine.Topology.PhysicalCoreCount ? "true" : "false";
                    await Snap("05c_l2_rule_editor.png",
                        "(() => { document.querySelector('[data-gov-tab=\"rules\"]')?.click(); document.querySelector('[data-new-rule=\"Rule\"]')?.click(); document.querySelector('#govEditor .re-affinity [data-segment=\"hard\"]')?.click(); document.querySelector('#govEditor .re-preset-btn[data-preset=\"p\"]')?.click(); document.activeElement?.blur?.(); const m = document.querySelector('.main-area'); if (m) m.scrollTop = m.scrollHeight; })()", 650);
                    ruleEditorAudit = await consoleHost.EvaluateScriptAsync(
                        $"(() => {{ const f = document.getElementById('govEditor'); const btns = Array.from(f?.querySelectorAll('.core-check') || []); const checkedCount = f?.querySelectorAll('.core-check.checked').length ?? 0; const txts = btns.map(b => b.textContent.trim()); const presets = Array.from(f?.querySelectorAll('.re-preset-btn') || []).map(b => b.textContent.trim()); const clip = window.__coreSpecTest?.verifyZeroClipping?.() || {{ ok: false }}; const ok = Boolean(f && !f.hidden && btns.length === {engine.Topology.LogicalCoreCount} && txts.every(t => t && !/undefined|nan/i.test(t)) && (presets.includes('仅物理核') === {isSmtJs}) && (!{isHeteroJs} || (presets.includes('仅性能核 (P)') && presets.includes('仅能效核 (E)') && checkedCount === {engine.Topology.PCoreCount})) && clip.ok); return {{ ok, coreCount: btns.length, checkedCount, sample: txts.slice(0, 6), presets, hetero: {isHeteroJs}, smt: {isSmtJs}, clip }}; }})()");
                    await Snap("05d_l2_rule_editor_light.png",
                        "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'light', null, 'standard'); const m = document.querySelector('.main-area'); if (m) m.scrollTop = m.scrollHeight; })()", 500);
                    await consoleHost.EvaluateScriptAsync("(() => { document.getElementById('govCancel')?.click(); window.__coreSpecTest?.setThemeAndView?.('telemetry', 'dark', 'governance', 'standard'); const m = document.querySelector('.main-area'); if (m) m.scrollTop = 0; })()");
                }
                await Snap("06_l2_startup_services.png", "window.__coreSpecTest && window.__coreSpecTest.switchView && window.__coreSpecTest.switchView('startup')", 700);
                string clipStartup = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");
                await Snap("07_l2_settings_gold_dark.png", "window.__coreSpecTest && window.__coreSpecTest.setThemeAndView && window.__coreSpecTest.setThemeAndView('gold','dark','settings')", 600);
                string clipSettings = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");
                await Snap("08_l2_overview_telemetry_light.png", "window.__coreSpecTest && window.__coreSpecTest.setThemeAndView && window.__coreSpecTest.setThemeAndView('telemetry','light','overview','standard')", 600);
                await Snap("09_l2_overview_cv_dark.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'dark', 'overview', 'color-vision'); document.documentElement.dataset.palette = 'telemetry'; document.documentElement.dataset.theme = 'dark'; document.documentElement.dataset.a11y = 'color-vision'; window.dispatchEvent(new Event('resize')); })()", 600);
                await Snap("10_l2_overview_cv_light.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'light', 'overview', 'color-vision'); document.documentElement.dataset.palette = 'telemetry'; document.documentElement.dataset.theme = 'light'; document.documentElement.dataset.a11y = 'color-vision'; window.dispatchEvent(new Event('resize')); })()", 600);

                // About view & Support QR 3-theme visual + DOM gate (telemetry dark / gold dark / telemetry light)
                const string aboutQrAuditJs = @"(() => {
                    const card = document.getElementById('aboutSupportCard');
                    const btn = document.getElementById('btnSupportStandard');
                    const patterns = Array.from(document.querySelectorAll('#aboutSupportCard .support-code-pattern'));
                    const marks = Array.from(document.querySelectorAll('#aboutSupportCard .support-code-marks'));
                    const codes = Array.from(document.querySelectorAll('#aboutSupportCard .support-code'));
                    const imgs = [...patterns, ...marks];
                    const imgsOk = imgs.length === 4 && imgs.every(i => i.complete && i.naturalWidth > 0 && i.naturalHeight > 0);
                    const theme = document.documentElement.dataset.theme;
                    const marksUnfiltered = marks.length === 2 && marks.every(m => getComputedStyle(m).filter === 'none');
                    const btnVisible = Boolean(btn && getComputedStyle(btn).display !== 'none');
                    let themeBehaviorOk = false;
                    let stdToggleOk = true;
                    if (theme === 'dark') {
                        const darkInverted = patterns.length === 2 && patterns.every(p => getComputedStyle(p).filter.includes('invert(1)'));
                        const darkBg = codes.length === 2 && codes.every(c => getComputedStyle(c).backgroundColor === 'rgb(0, 0, 0)');
                        if (btn && btnVisible) {
                            btn.click();
                            const pressedAfter = btn.getAttribute('aria-pressed') === 'true';
                            const stdPatternsClear = patterns.every(p => { const f = getComputedStyle(p).filter; return f === 'none' || f.includes('invert(0)'); });
                            const stdBgWhite = codes.every(c => getComputedStyle(c).backgroundColor === 'rgb(255, 255, 255)');
                            btn.click();
                            const restored = btn.getAttribute('aria-pressed') === 'false' && patterns.every(p => getComputedStyle(p).filter.includes('invert(1)'));
                            stdToggleOk = pressedAfter && stdPatternsClear && stdBgWhite && restored;
                        } else {
                            stdToggleOk = false;
                        }
                        themeBehaviorOk = btnVisible && darkInverted && darkBg && stdToggleOk;
                    } else {
                        const lightClear = patterns.length === 2 && patterns.every(p => { const f = getComputedStyle(p).filter; return f === 'none' || f.includes('invert(0)'); });
                        const lightBgWhite = codes.length === 2 && codes.every(c => getComputedStyle(c).backgroundColor === 'rgb(255, 255, 255)');
                        themeBehaviorOk = !btnVisible && lightClear && lightBgWhite;
                    }
                    const clip = window.__coreSpecTest?.verifyZeroClipping?.() || { ok: false };
                    const noHOverflow = Boolean(card && card.scrollWidth <= card.clientWidth + 1);
                    return { ok: imgsOk && marksUnfiltered && themeBehaviorOk && clip.ok && noHOverflow, theme, imgsOk, marksUnfiltered, btnVisible, stdToggleOk, themeBehaviorOk, noHOverflow, clip };
                })()";

                await Snap("09_l2_about_dark.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'dark', 'about', 'standard'); document.documentElement.dataset.a11y = 'standard'; const m = document.querySelector('.main-area'); const sc = document.getElementById('aboutSupportCard'); if (m && sc) m.scrollTop = Math.max(0, sc.offsetTop + sc.offsetHeight - m.clientHeight + 16); })()", 650);
                string aboutAuditDark = await consoleHost.EvaluateScriptAsync(aboutQrAuditJs);
                await Snap("09b_l2_about_gold.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('gold', 'dark', 'about', 'standard'); const m = document.querySelector('.main-area'); const sc = document.getElementById('aboutSupportCard'); if (m && sc) m.scrollTop = Math.max(0, sc.offsetTop + sc.offsetHeight - m.clientHeight + 16); })()", 550);
                string aboutAuditGold = await consoleHost.EvaluateScriptAsync(aboutQrAuditJs);
                await Snap("09c_l2_about_light.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'light', 'about', 'standard'); const m = document.querySelector('.main-area'); const sc = document.getElementById('aboutSupportCard'); if (m && sc) m.scrollTop = Math.max(0, sc.offsetTop + sc.offsetHeight - m.clientHeight + 16); })()", 550);
                string aboutAuditLight = await consoleHost.EvaluateScriptAsync(aboutQrAuditJs);
                await Snap("09d_getting_started.png", "document.querySelector('.main-area').scrollTop = 0", 250);
                await consoleHost.EvaluateScriptAsync("(() => { const m = document.querySelector('.main-area'); if (m) m.scrollTop = 0; })()");

                // Reset back to telemetry/dark/standard for responsive resolution checks
                await consoleHost.EvaluateScriptAsync("(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'dark', 'overview', 'standard'); document.documentElement.dataset.palette = 'telemetry'; document.documentElement.dataset.theme = 'dark'; document.documentElement.dataset.a11y = 'standard'; window.dispatchEvent(new Event('resize')); })()");
                await Task.Delay(350);
                await WaitTwoRafAsync();

                consoleHost.ResizeForVerification(1280, 720);
                await Task.Delay(120);
                await consoleHost.EvaluateScriptAsync("document.querySelector('#overviewHeaderModeSeg [data-header-mode=\"compact\"]')?.click()");
                await Task.Delay(120);
                await WaitTwoRafAsync();
                await Snap("11_l2_overview_1280x720.png", null, 450);
                string vp1280 = await ReadViewportAsync();
                string clip1280 = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");

                consoleHost.ResizeForVerification(960, 640);
                await Task.Delay(120);
                await consoleHost.EvaluateScriptAsync("document.querySelector('#overviewHeaderModeSeg [data-header-mode=\"compact\"]')?.click()");
                await Task.Delay(120);
                await WaitTwoRafAsync();
                await Snap("12_l2_overview_960x640.png", null, 450);
                string vp960 = await ReadViewportAsync();
                string clip960 = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");
                string topbar960 = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyTopbarNoOverflow ? window.__coreSpecTest.verifyTopbarNoOverflow() : { ok: false, error: 'missing verifyTopbarNoOverflow' })()");

                consoleHost.ResizeForVerification(744, 520);
                await Task.Delay(160);
                await WaitTwoRafAsync();
                await Snap("13_l2_half_screen.png", null, 300);
                string vpHalf = await ReadViewportAsync();
                string clipHalf = await consoleHost.EvaluateScriptAsync("window.__coreSpecTest.verifyZeroClipping()");
                string topbarHalf = await consoleHost.EvaluateScriptAsync("window.__coreSpecTest.verifyTopbarNoOverflow()");
                await consoleHost.EvaluateScriptAsync("document.getElementById('btnTopViewMenu').click()");
                await Snap("13b_view_menu.png", null, 250);
                await consoleHost.EvaluateScriptAsync("Array.from(document.querySelectorAll('.portal-menu-item')).find(e => e.textContent.includes('键盘速查'))?.click()");
                await Snap("13c_keyboard.png", null, 250);
                bool shortcutGuide = await consoleHost.EvaluateScriptAsync(@"(() => {
                    const panel = document.getElementById('shortcutDialog');
                    const ok = panel.open && panel.contains(document.activeElement) &&
                        panel.scrollWidth <= panel.clientWidth + 1 && panel.scrollHeight <= panel.clientHeight + 1;
                    panel.querySelector('[data-dialog-close]').click();
                    return ok && !panel.open && document.activeElement.id === 'btnTopViewMenu';
                })()") == "true";
                await consoleHost.EvaluateScriptAsync("document.getElementById('btnCmdPalette').click()");
                await Snap("14_quick_find.png", null, 420);
                string quickFind = await consoleHost.EvaluateScriptAsync(@"(() => {
                    const input = document.getElementById('cmdInput');
                    const focused = document.activeElement === input;
                    input.value = 'GPU';
                    input.dispatchEvent(new Event('input', {bubbles:true}));
                    const found = document.querySelector('#cmdList [aria-selected=true]')?.textContent.includes('显卡');
                    input.dispatchEvent(new KeyboardEvent('keydown', {key:'Escape', bubbles:true, cancelable:true}));
                    return {ok: focused && found && !document.getElementById('cmdModal').open, focused, found};
                })()");
                await WaitTwoRafAsync();

                // Use the browser's own processes, never a hardcoded user application.
                // A single-process environment can't exercise the group branch.
                string? instanceGroup = null;
                if (engine.GetLatestRawFrame()?.AllProcesses.Count(p => p.CreateTime > 0 &&
                    string.Equals(p.Name, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) >= 2)
                {
                    async Task<bool> WaitOption(string type)
                    {
                        var watch = Stopwatch.StartNew();
                        do
                        {
                            string ready = await consoleHost.EvaluateScriptAsync(
                                $"!!document.querySelector('#cmdList [data-process={type}]')");
                            if (ready == "true") return true;
                            await Task.Delay(50);
                        } while (watch.ElapsedMilliseconds < 4000);
                        return false;
                    }
                    await consoleHost.EvaluateScriptAsync(@"(() => {
                        document.getElementById('btnCmdPalette').click();
                        const input = document.getElementById('cmdInput');
                        input.value = 'msedgewebview2.exe';
                        input.dispatchEvent(new Event('input', {bubbles:true}));
                    })()");
                    if (await WaitOption("group"))
                    {
                        await consoleHost.EvaluateScriptAsync("document.querySelector('#cmdList [data-process=group]').click()");
                        await WaitOption("instance");
                    }
                    await Snap("14b_process_instances.png", null, 150);
                    instanceGroup = await consoleHost.EvaluateScriptAsync(@"(() => {
                        const input = document.getElementById('cmdInput');
                        const items = [...document.querySelectorAll('#cmdList [data-process=instance]')];
                        const fits = items.length >= 2 && items.every(el => el.querySelectorAll('.cmd-meter').length === 2 &&
                            el.textContent.includes('PID ') && el.scrollWidth <= el.clientWidth + 1);
                        document.querySelector('#cmdModal [data-cmd-back]').click();
                        const restored = input.value === 'msedgewebview2.exe' && document.activeElement === input &&
                            !!document.querySelector('#cmdList [data-process=group][aria-selected=true]');
                        input.dispatchEvent(new KeyboardEvent('keydown', {key:'Escape', bubbles:true, cancelable:true}));
                        return {ok: fits && restored && !document.getElementById('cmdModal').open, fits, restored, rows:items.length};
                    })()");
                    await WaitTwoRafAsync();
                }

                await consoleHost.EvaluateScriptAsync("document.getElementById('btnReview').click()");
                await Snap("15_load_review.png", null, 420);
                await consoleHost.EvaluateScriptAsync(@"(() => {
                    const slider = document.getElementById('reviewCursor');
                    const cpu = document.querySelector('#reviewDialog .review-track strong');
                    // A rebase can be present at either end of the window.
                    // Pin the most recent measured point, not a missing one.
                    for (let i = Number(slider.max); i > 0; --i) {
                        slider.value = String(i);
                        slider.dispatchEvent(new Event('input'));
                        if (cpu.textContent.includes('%')) break;
                    }
                    document.getElementById('reviewPin').click();
                    slider.value = String(Math.floor(Number(slider.max) * .5));
                    slider.dispatchEvent(new Event('input'));
                })()");
                await Snap("15b_load_delta.png", null, 240);
                await consoleHost.EvaluateScriptAsync(@"(() => {
                    const peers = document.getElementById('reviewPeers');
                    if (peers.offsetWidth) peers.click();
                })()");
                await Snap("15c_history_peers.png", null, 220);
                string narrowReview = await consoleHost.EvaluateScriptAsync(@"(() => {
                    const dialog = document.getElementById('reviewDialog');
                    const rows = [...dialog.querySelectorAll('.review-track')];
                    const peers = document.getElementById('reviewPeers');
                    const columns = rows.every(r => r.querySelector('.review-leader')?.offsetWidth > 0);
                    const fits = dialog.scrollWidth <= dialog.clientWidth + 1 && dialog.scrollHeight <= dialog.clientHeight + 1;
                    const pressed = peers.getAttribute('aria-pressed') === 'true';
                    return {ok: dialog.open && rows.length === 5 && fits && columns &&
                        (!peers.offsetWidth || pressed), fits, columns, pressed, width: innerWidth};
                })()");
                consoleHost.ResizeForVerification(1440, 900);
                await Snap("16_history_full.png", null, 320);
                string loadReview = await consoleHost.EvaluateScriptAsync(@"(() => {
                    const dialog = document.getElementById('reviewDialog');
                    const slider = document.getElementById('reviewCursor');
                    const before = slider.value;
                    const rows = dialog.querySelectorAll('.review-track');
                    const recorded = [...rows].filter(row => row.querySelector('.review-leader small')?.textContent.includes('PID ')).length;
                    slider.value = '0';
                    slider.dispatchEvent(new Event('input'));
                    const clock = document.getElementById('reviewClock').textContent;
                    const fits = dialog.scrollWidth <= dialog.clientWidth + 1 && dialog.scrollHeight <= dialog.clientHeight + 1;
                    const firstCpu = rows[0].children[2].textContent;
                    const firstDelta = rows[0].children[3].textContent;
                    const firstCorrect = firstCpu === '—' ? firstDelta === '—' : firstDelta.includes('百分点');
                    const memoryCompared = rows[1].children[3].textContent.includes('百分点');
                    // Also require a real two-reading CPU comparison. Don't
                    // weaken this gate when there is a gap at the first tick.
                    let compared = firstDelta.includes('百分点');
                    for (let i = 1; !compared && i <= Number(slider.max); ++i) {
                        slider.value = String(i);
                        slider.dispatchEvent(new Event('input'));
                        compared = rows[0].children[2].textContent.includes('%') &&
                            rows[0].children[3].textContent.includes('百分点');
                    }
                    const pinned = document.getElementById('reviewPin').getAttribute('aria-pressed') === 'true' &&
                        document.getElementById('reviewCompare').textContent === '较基准' &&
                        document.getElementById('reviewReference').textContent.includes('基准') &&
                        firstCorrect && compared && memoryCompared;
                    const ok = dialog.open && rows.length === 5 && before !== '0' && clock && fits && pinned;
                    dialog.querySelector('[data-dialog-close]').click();
                    return {ok: !!ok && !dialog.open, clock, fits, pinned, recorded, firstCpu, firstDelta, compared, memoryCompared};
                })()");

                consoleHost.ResizeForVerification(1440, 900);
                await Task.Delay(120);
                await consoleHost.EvaluateScriptAsync("document.querySelector('#overviewHeaderModeSeg [data-header-mode=\"standard\"]')?.click()");
                await Task.Delay(250);
                await WaitTwoRafAsync();
                await Snap("17_overview_history.png", null, 200);

                // Refresh sample so target process is indexed cleanly before P0 64-bit V8 end-to-end check
                var preP0Frame = engine.SampleOnce(forceProcessScan: true);
                // Independently enumerate this isolated host's real browser
                // subtree. Never use its own protection flags to choose a row.
                var browserRoot = consoleHost.CurrentBrowserPid;
                var webTree = CaptureWebViews(browserRoot);
                var webRows = preP0Frame.AllProcesses.Where(p => webTree.Contains((p.Pid, p.CreateTime))).ToArray();
                var controllerOwners = engine.GetOwnedProcessIds();
                var ownershipAudit = new
                {
                    root = webRows.Any(p => p.Pid == browserRoot),
                    observed = webTree.Count,
                    stable = webRows.Length,
                    projected = webRows.Count(p => p.IsSelfOrOwned && p.RiskLevel == "L3"),
                    controlled = webRows.Count(p => controllerOwners.Contains(p.Pid)),
                    dummyOwned = controllerOwners.Contains(targetGuard.Pid)
                };
                bool ownershipOk = ownershipAudit.root && ownershipAudit.stable > 1 &&
                    ownershipAudit.projected == ownershipAudit.stable && ownershipAudit.controlled == ownershipAudit.stable &&
                    !ownershipAudit.dummyOwned;
                var browserBorn = webTree.Single(p => p.Pid == browserRoot).Created.ToString(CultureInfo.InvariantCulture);
                var affinityAudit = new
                {
                    engine.Topology.AffinityFilterSupported,
                    engine.Topology.ClusterFilterSupported,
                    total = preP0Frame.AllProcesses.Count,
                    withKnownMask = preP0Frame.AllProcesses.Count(p => p.AffinityMask != 0)
                };
                consoleHost.PushLiveFrame(preP0Frame);
                await Task.Delay(250);
                string targetCtStr = targetGuard.CreateTime.ToString(CultureInfo.InvariantCulture);
                // Keep FILETIME exact across the JS boundary. System examples
                // and our own host/browser are only read, never controlled.
                string selfBorn = Kernel32Api.GetProcessTimes(Kernel32Api.GetCurrentProcess(),
                    out var selfCreation, out var selfExit, out var selfKernel, out var selfUser) && selfCreation.ToInt64() > 0
                    ? selfCreation.ToInt64().ToString(CultureInfo.InvariantCulture) : "";

                // Async frontend verification hooks (P0 64-bit, header stability, column drag isolation, net replay, topbar, workspace roundtrip, and v1.3 hard gates)
                var selfCheckSw = Stopwatch.StartNew();
                await consoleHost.EvaluateScriptAsync($@"(() => {{
                    const out = {{
                        visibleSurfaces: {{ ok: false, error: 'not run' }},
                        p0Control64Bit: {{ ok: false, error: 'missing verifyP0Control64Bit' }},
                        headerJumpZero: {{ ok: false, error: 'missing verifyFilterHeaderStability' }},
                        tablePersistence: {{ ok: false, error: 'missing verifyTablePersistence' }},
                        netReplay60s: {{ ok: false, error: 'missing verifyNetReplay60s' }},
                        samplingSwitch: {{ ok: false, error: 'missing verifyLiveSamplingFrequencySwitch' }},
                        topbarNoOverflow: {{ ok: false, error: 'missing verifyTopbarNoOverflow' }},
                        workspaceRoundtrip: {{ ok: false, error: 'not run' }},
                        horizontalScrollbarAutoHide: {{ ok: false, error: 'missing verifyHorizontalScrollbarAutoHide' }},
                        latticeAnd01sSmoothness: {{ ok: false, error: 'missing verifyLatticeAnd01sSmoothness' }},
                        controlStateMatrix: {{ ok: false, error: 'missing verifyControlStateMatrix' }}
                    }};
                    window.__coreSpecSelfCheckState = {{ done: false, result: out }};
                    const runHook = (fn, ...args) => {{
                        if (typeof fn !== 'function') return Promise.resolve({{ ok: false, error: 'missing hook' }});
                        try {{
                            return Promise.resolve(fn(...args)).catch(e => ({{ ok: false, error: String(e) }}));
                        }} catch (e) {{
                            return Promise.resolve({{ ok: false, error: String(e) }});
                        }}
                    }};
                    const t = window.__coreSpecTest;
                    const v = window.__corespecVerify || window.__coreSpecTest;
                    const wsVerify = async () => {{
                        let hookRes = {{ ok: true }};
                        if (typeof t?.verifyWorkspaceStateRoundtrip === 'function') {{
                            hookRes = await t.verifyWorkspaceStateRoundtrip();
                        }}
                        if (window.CoreSpecBridge && typeof window.CoreSpecBridge.invoke === 'function') {{
                            const r = await window.CoreSpecBridge.invoke('workspace.save', {{
                                timelineMetric: 'net',
                                processSearch: 'ws_disk_verify',
                                aboutTechExpanded: true,
                                immediate: false
                            }});
                            return {{
                                ok: Boolean(hookRes && hookRes.ok && r && r.ok),
                                hook: hookRes,
                                staged: Boolean(r && r.ok)
                            }};
                        }}
                        return {{ ok: false, error: 'missing CoreSpecBridge' }};
                    }};
                    (async () => {{
                        try {{
                            out.visibleSurfaces = await runHook(t?.verifyVisibleSurfaces, {Environment.ProcessId}, '{selfBorn}',
                                {{ pid:{browserRoot},createTime:'{browserBorn}' }});
                            out.p0Control64Bit = await runHook(t && t.verifyP0Control64Bit, {targetGuard.Pid}, '{targetCtStr}');
                            out.headerJumpZero = await runHook(t && t.verifyFilterHeaderStability);
                            out.tablePersistence = await runHook(t && t.verifyTablePersistence);
                            out.netReplay60s = await runHook(t && t.verifyNetReplay60s);
                            out.samplingSwitch = await runHook(t && t.verifyLiveSamplingFrequencySwitch);
                            out.topbarNoOverflow = await runHook(t && t.verifyTopbarNoOverflow);
                            out.workspaceRoundtrip = await runHook(wsVerify);
                            out.horizontalScrollbarAutoHide = await runHook((v && v.verifyHorizontalScrollbarAutoHide) || (t && t.verifyHorizontalScrollbarAutoHide));
                            out.latticeAnd01sSmoothness = await runHook((v && v.verifyLatticeAnd01sSmoothness) || (t && t.verifyLatticeAnd01sSmoothness));
                            const csmFn = (v && v.verifyControlStateMatrix) || (t && t.verifyControlStateMatrix);
                            out.controlStateMatrix = await (typeof csmFn === 'function' && csmFn.length >= 2
                                ? runHook(csmFn, {targetGuard.Pid}, '{targetCtStr}')
                                : runHook(csmFn, {{ targetPid: {targetGuard.Pid}, targetCreateTime: '{targetCtStr}' }}));
                            if (typeof t?.verifyStickyHeaders === 'function') out.stickyHeaders = await runHook(t.verifyStickyHeaders);
                        }} catch (e) {{
                            out.error = String(e);
                        }} finally {{
                            window.__coreSpecSelfCheckState.done = true;
                        }}
                    }})();
                    return true;
                }})()");

                string selfChecksRaw = "{\"p0Control64Bit\":{\"ok\":false,\"error\":\"timeout\"},\"headerJumpZero\":{\"ok\":false},\"tablePersistence\":{\"ok\":false},\"netReplay60s\":{\"ok\":false},\"samplingSwitch\":{\"ok\":false},\"topbarNoOverflow\":{\"ok\":false},\"workspaceRoundtrip\":{\"ok\":false},\"horizontalScrollbarAutoHide\":{\"ok\":false},\"latticeAnd01sSmoothness\":{\"ok\":false},\"controlStateMatrix\":{\"ok\":false}}";
                while (selfCheckSw.ElapsedMilliseconds < 65000)
                {
                    string pollJson = await consoleHost.EvaluateScriptAsync("window.__coreSpecSelfCheckState");
                    if (!string.IsNullOrWhiteSpace(pollJson) && pollJson != "null")
                    {
                        try
                        {
                            using var stateDoc = JsonDocument.Parse(pollJson);
                            if (stateDoc.RootElement.ValueKind == JsonValueKind.Object &&
                                stateDoc.RootElement.TryGetProperty("done", out var doneEl) &&
                                doneEl.ValueKind == JsonValueKind.True &&
                                stateDoc.RootElement.TryGetProperty("result", out var resEl))
                            {
                                selfChecksRaw = resEl.GetRawText();
                                break;
                            }
                        }
                        catch
                        {
                        }
                    }
                    await Task.Delay(60);
                }

                CheckFocus("L2_FrontendChecks");
                // Multi-resolution horizontal scrollbar auto-hide coverage (1440x900 already ran inside selfCheckSw)
                consoleHost.ResizeForVerification(1280, 720);
                string horiz1280 = await RunHorizontalScrollbarCheckAsync("1280x720");

                consoleHost.ResizeForVerification(960, 640);
                string horiz960 = await RunHorizontalScrollbarCheckAsync("960x640");

                consoleHost.ResizeForVerification(1440, 900);
                await Task.Delay(120);
                await WaitTwoRafAsync();

                await Task.Delay(120);
                consoleHost.FlushPendingWorkspaceState();
                var savedDiskSettings = settingsStore.Load();
                bool diskSaveVerified =
                    string.Equals(savedDiskSettings.Workspace.TimelineMetric, "net", StringComparison.Ordinal) &&
                    string.Equals(savedDiskSettings.Workspace.ProcessSearch, "ws_disk_verify", StringComparison.Ordinal) &&
                    savedDiskSettings.Workspace.AboutTechExpanded;

                // Restore clean default workspace state via frontend IPC and verify disk persistence end-to-end
                await consoleHost.EvaluateScriptAsync(@"(() => {
                    window.__coreSpecWsRestoreState = { done: false, ok: false };
                    (async () => {
                        try {
                            if (window.CoreSpecBridge && typeof window.CoreSpecBridge.invoke === 'function') {
                                const r = await window.CoreSpecBridge.invoke('workspace.save', {
                                    timelineMetric: 'cpu',
                                    processSearch: '',
                                    aboutTechExpanded: false,
                                    immediate: true
                                });
                                window.__coreSpecWsRestoreState.ok = Boolean(r && r.ok);
                            }
                        } finally {
                            window.__coreSpecWsRestoreState.done = true;
                        }
                    })();
                    return true;
                })()");
                var wsRestoreSw = Stopwatch.StartNew();
                bool restoreRpcOk = false;
                while (wsRestoreSw.ElapsedMilliseconds < 5000)
                {
                    string restoreJson = await consoleHost.EvaluateScriptAsync("window.__coreSpecWsRestoreState");
                    if (!string.IsNullOrWhiteSpace(restoreJson) && restoreJson != "null")
                    {
                        try
                        {
                            using var rDoc = JsonDocument.Parse(restoreJson);
                            if (rDoc.RootElement.ValueKind == JsonValueKind.Object &&
                                rDoc.RootElement.TryGetProperty("done", out var doneEl) &&
                                doneEl.ValueKind == JsonValueKind.True)
                            {
                                restoreRpcOk = rDoc.RootElement.TryGetProperty("ok", out var okEl) &&
                                               okEl.ValueKind == JsonValueKind.True;
                                break;
                            }
                        }
                        catch
                        {
                        }
                    }
                    await Task.Delay(30);
                }

                consoleHost.FlushPendingWorkspaceState();
                var restoredDiskSettings = settingsStore.Load();
                bool diskRestoreVerified =
                    restoreRpcOk &&
                    string.Equals(restoredDiskSettings.Workspace.TimelineMetric, "cpu", StringComparison.Ordinal) &&
                    string.Equals(restoredDiskSettings.Workspace.ProcessSearch, "", StringComparison.Ordinal) &&
                    !restoredDiskSettings.Workspace.AboutTechExpanded;

                int persistedTablePrefsCount = restoredDiskSettings.TablePrefs.Count;

                static bool IsHookOk(string rawJson, string? propName = null)
                {
                    if (string.IsNullOrWhiteSpace(rawJson)) return false;
                    try
                    {
                        using var d = JsonDocument.Parse(rawJson);
                        var el = d.RootElement;
                        if (!string.IsNullOrEmpty(propName))
                        {
                            if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(propName, out el))
                                return false;
                        }
                        return el.ValueKind == JsonValueKind.Object &&
                               el.TryGetProperty("ok", out var okEl) &&
                               okEl.ValueKind == JsonValueKind.True;
                    }
                    catch
                    {
                        return false;
                    }
                }

                static string ExtractSubHookRaw(string rawJson, string propName)
                {
                    if (string.IsNullOrWhiteSpace(rawJson)) return "{\"ok\":false,\"error\":\"empty\"}";
                    try
                    {
                        using var d = JsonDocument.Parse(rawJson);
                        if (d.RootElement.ValueKind == JsonValueKind.Object &&
                            d.RootElement.TryGetProperty(propName, out var sub))
                        {
                            return sub.GetRawText();
                        }
                    }
                    catch
                    {
                    }
                    return "{\"ok\":false,\"error\":\"missing property\"}";
                }

                var visibleSurfaces = JsonSerializer.Deserialize<JsonElement>(ExtractSubHookRaw(selfChecksRaw, "visibleSurfaces"));
                bool visibleSurfacesOk = IsHookOk(selfChecksRaw, "visibleSurfaces");
                bool p0ControlOk = IsHookOk(selfChecksRaw, "p0Control64Bit") && targetGuard.Owns(targetGuard.Pid, targetGuard.CreateTime);
                bool zeroClippingOk =
                    IsHookOk(clip1440Std) &&
                    IsHookOk(clip1440Compact) &&
                    IsHookOk(clip1440Collapsed) &&
                    IsHookOk(clipHw) &&
                    IsHookOk(clipNet) && (clipGov == null || IsHookOk(clipGov)) &&
                    IsHookOk(clipStartup) &&
                    IsHookOk(clipSettings) &&
                    IsHookOk(clip1280) &&
                    IsHookOk(clip960) && IsHookOk(clipHalf);
                bool headerStabilityOk = IsHookOk(selfChecksRaw, "headerJumpZero");
                bool tablePersistenceOk = IsHookOk(selfChecksRaw, "tablePersistence");
                bool netReplayOk = IsHookOk(selfChecksRaw, "netReplay60s");
                bool samplingSwitchOk = IsHookOk(selfChecksRaw, "samplingSwitch");
                bool topbarOverflowOk = IsHookOk(selfChecksRaw, "topbarNoOverflow") && IsHookOk(topbar960) && IsHookOk(topbarHalf);
                bool workspaceRoundtripOk = IsHookOk(selfChecksRaw, "workspaceRoundtrip") && diskSaveVerified && diskRestoreVerified;
                string horiz1440 = ExtractSubHookRaw(selfChecksRaw, "horizontalScrollbarAutoHide");
                bool horiz1440Ok = IsHookOk(horiz1440);
                bool horiz1280Ok = IsHookOk(horiz1280);
                bool horiz960Ok = IsHookOk(horiz960);
                bool horizontalScrollbarOk = horiz1440Ok && horiz1280Ok && horiz960Ok;
                bool latticeSmoothnessOk = IsHookOk(selfChecksRaw, "latticeAnd01sSmoothness");
                bool controlStateMatrixOk = IsHookOk(selfChecksRaw, "controlStateMatrix");
                bool stickyHeadersOk = !selfChecksRaw.Contains("\"stickyHeaders\"") || IsHookOk(selfChecksRaw, "stickyHeaders");
                var zeroGpuAudit = AuditWebView2ZeroGpu();

                uint targetPid = targetGuard.Pid;
                long targetCt = targetGuard.CreateTime;
                if (!targetGuard.Owns(targetPid, targetCt))
                    throw new InvalidOperationException("已失去验收替身，停止控制测试。");
                var cpuIds = engine.Topology.Cores.Select(x => x.CpuSetId).Where(x => x != 0).Take(1).ToArray();
                var cpuSets = processCtrl.SetCpuSets(targetPid, targetCt, cpuIds);
                var io = processCtrl.SetIoPriority(targetPid, targetCt, 1);
                var memory = processCtrl.SetMemoryPriority(targetPid, targetCt, 3);
                var boost = processCtrl.SetPriorityBoost(targetPid, targetCt, true);
                var trim = processCtrl.TrimWorkingSet(targetPid, targetCt);
                static bool Verified(ControlActionResult r) => r.Ok && r.Data != null &&
                    JsonSerializer.SerializeToElement(r.Data).TryGetProperty("readbackVerified", out var verified) &&
                    verified.ValueKind == JsonValueKind.True;
                static bool Restricted(ControlActionResult r) => !r.Ok &&
                    (r.ErrorCode is "ACCESS_DENIED" or "UNSUPPORTED" ||
                     r.Win32Error is 5 or 1314 or unchecked((int)0xC0000022) or unchecked((int)0xC0000061));
                bool ioReadbackOk = Verified(io) &&
                    JsonSerializer.SerializeToElement(io.Data).GetProperty("actualIoPriority").GetInt32() == 1;
                bool advancedControlsOk = Verified(memory) && Verified(boost) && trim.Ok &&
                    (Verified(cpuSets) || Restricted(cpuSets)) && (ioReadbackOk || Restricted(io)) &&
                    targetGuard.Owns(targetGuard.Pid, targetGuard.CreateTime);

                // Capture a mature native history without starting any additional sampler or window.
                long requestedTick = 0;
                var trendFrame = await WaitForProcessRatesAsync(engine);
                var rateAudit = CheckProcessRates(firstScan, frame, trendFrame);
                if (trendFrame != null)
                {
                    using var hud = new FlyoutHudForm(palCyan, engine.IsElevated, readHistory: engine.ReadFlyoutHistory);
                    hud.UpdateTelemetry(trendFrame, SystemTelemetryEngine.GetTopProcessesForFlyout(trendFrame, "cpu"));
                    using var image = hud.CaptureToBitmap();
                    string path = Path.Combine(outDir, "01d_l1_flyout_trends.png");
                    image.Save(path, ImageFormat.Png);
                    capturedFiles.Add(path);

                    // Exercise the hit target even on a quiet machine. Only the
                    // offscreen copy gets a synthetic alert; L2 reads the real ring.
                    var preview = engine.ReadFlyoutHistory(-1).Ticks!.ToArray();
                    if (preview.Length < 2) throw new InvalidOperationException("缺少回顾所需的历史采样。");
                    var alertCpu = trendFrame.Cpu with { TimeAvailable = true, TimePct = 95, EquivCores = trendFrame.Cpu.LogicalCores * .95 };
                    var trigger = LoadPressure.Evaluate(alertCpu, trendFrame.Memory, trendFrame.Disk)!.Value;
                    preview[^1] = preview[^1] with { CpuTimePct = 95, Pressure = trigger };
                    using var alert = new FlyoutHudForm(palCyan, readHistory: _ => (1, preview));
                    alert.ReviewLoadRequested += timestamp => requestedTick = timestamp;
                    alert.UpdateTelemetry(trendFrame with { Cpu = alertCpu, HealthLevel = trigger.Level },
                        SystemTelemetryEngine.GetTopProcessesForFlyout(trendFrame, "cpu"));
                    using var alertImage = alert.CaptureToBitmap();
                    string samplePath = Path.Combine(outDir, "01e_l1_alert_simulated.png");
                    alertImage.Save(samplePath, ImageFormat.Png);
                    capturedFiles.Add(samplePath);
                    var hit = alert.ReviewBounds;
                    if (!alert.TryReviewAt(Point.Round(new PointF(hit.Left + hit.Width / 2, hit.Top + hit.Height / 2))) ||
                        requestedTick != preview[^1].TimestampMs)
                        throw new InvalidOperationException("快览事件没有返回绘制的历史刻度。");
                }

                // In a private profile, keep the controller warm and change a
                // preference while suspended. Then request a different render
                // mode, checking disposal without ever launching a GPU browser.
                uint browserPidBeforeClose = consoleHost.CurrentBrowserPid;
                var initialPrefs = settingsStore.Load();
                bool closeChoicesOk = await ExerciseCloseChoicesAsync(consoleHost, settingsStore, engine.IsPaused,
                    () => Snap("29_close_choices.png"));
                CheckFocus("CloseChoices");
                string testUnit = initialPrefs.NetRateUnit == "bits" ? "bytes" : "bits";
                settingsStore.Update(s => s.L2IdleDisposeSec = -1);
                await consoleHost.SuspendToTrayAsync();
                var initialSleep = ReadRendererState(consoleHost, expectSuspended: true);
                bool reusedSettings = consoleHost.State == L2LifecycleState.Suspended;
                // Synthetic notifications only. Never register a real login
                // action, enable the governance engine or modify user rules.
                var simulated = OffscreenVerification.AutoStartDisabled;
                consoleHost.NotifyAutoStartChanged(simulated);
                consoleHost.NotifyAutoStartChanged(simulated with { Mode = "standard", Enabled = true });
                governance.Save(new GovernanceConfig { ProBalance = new() { CpuTotalThresholdPct = 91 } });
                // Simulate a previously unreadable file that another editor
                // repaired. Don't let a renderer settings.save mask stale state.
                using (File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
                    settingsStore.Load();
                bool repairedSettings = settingsStore.IsSessionOnly;
                int testInterval = initialPrefs.SampleIntervalMs == 500 ? 1000 : 500;
                new SettingsStore(settingsPath).Update(s =>
                {
                    s.NetRateUnit = testUnit;
                    s.SampleIntervalMs = testInterval;
                    s.TrayFollowUp = !initialPrefs.TrayFollowUp;
                });
                appliedSettings = null;
                var retainedSleep = ReadRendererState(consoleHost, expectSuspended: true);
                await consoleHost.ShowOrActivateAsync();
                var resumedPage = ReadRendererState(consoleHost, expectSuspended: false);
                Task<bool> WaitForUi(string predicate) => WaitForPageAsync(consoleHost, predicate);
                bool browserSleepOk = initialSleep.IsSuspended && retainedSleep.IsSuspended && !resumedPage.IsSuspended &&
                    await WaitForUi("!document.hidden");
                const string unitSelector = "document.querySelector('input[name=netRateUnit]:checked')?.value";
                reusedSettings &= consoleHost.CurrentBrowserPid == browserPidBeforeClose &&
                    await WaitForUi($"{unitSelector} === '{testUnit}'");
                const string followUpSelector = "document.getElementById('btnTrayFollowUp').getAttribute('aria-checked')";
                repairedSettings &= !settingsStore.IsSessionOnly && engine.SampleIntervalMs == testInterval &&
                    appliedSettings?.TrayFollowUp == !initialPrefs.TrayFollowUp &&
                    await WaitForUi($"{followUpSelector} === '{(!initialPrefs.TrayFollowUp).ToString().ToLowerInvariant()}'");
                bool resumedTrayState = await WaitForUi("window.__coreSpecTest.hasResumedTrayState()");
                governance.Save(new GovernanceConfig());
                await consoleHost.EvaluateScriptAsync("document.getElementById('btnToggleGpuAccel').click()");
                bool renderChangeSaved = await WaitForUi("document.getElementById('gpuAccelStateLabel').textContent === '下次开启'") &&
                    settingsStore.Load().HardwareGpuAccel;

                // 3. Test 3 full Open -> Suspend -> Dispose(BrowserProcessExited) -> Reopen cycles
                bool allCyclesClean = true;
                bool trayTargetRestored = false;
                bool trayReviewRestored = false;
                var cycleResults = new List<object>();
                for (int c = 1; c <= 3; c++)
                {
                    uint cyclePid = consoleHost.CurrentBrowserPid;
                    var closing = CaptureWebViews(cyclePid);
                    int tracked = closing.Count;
                    IntPtr browser = cyclePid == 0 ? IntPtr.Zero : Kernel32Api.OpenProcess(
                        NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION | NativeConstants.SYNCHRONIZE, false, cyclePid);
                    bool osExited;
                    try
                    {
                        if (c == 1)
                        {
                            await consoleHost.SuspendToTrayAsync();
                            settingsStore.Update(s =>
                            {
                                s.HardwareGpuAccel = initialPrefs.HardwareGpuAccel;
                                s.NetRateUnit = initialPrefs.NetRateUnit;
                                s.L2IdleDisposeSec = initialPrefs.L2IdleDisposeSec;
                                s.SampleIntervalMs = initialPrefs.SampleIntervalMs;
                                s.TrayFollowUp = initialPrefs.TrayFollowUp;
                            });
                            appliedSettings = null;
                            if (consoleHost.State != L2LifecycleState.Unloaded)
                            {
                                renderChangeSaved = false;
                                await consoleHost.DisposeWebViewAsync();
                            }
                        }
                        else await consoleHost.DisposeWebViewAsync();
                        osExited = browser != IntPtr.Zero &&
                            await Task.Run(() => Kernel32Api.WaitForSingleObject(browser, 3000)) == 0 &&
                            Kernel32Api.GetExitCodeProcess(browser, out uint code) && code != 259;
                    }
                    finally { if (browser != IntPtr.Zero) Kernel32Api.CloseHandle(browser); }
                    int remaining = await WaitForWebViewsAsync(closing);
                    bool exitedZero = osExited && remaining == 0 && consoleHost.State == L2LifecycleState.Unloaded && consoleHost.CurrentBrowserPid == 0;
                    allCyclesClean &= exitedZero;
                    if (c < 3)
                    {
                        openWatch.Restart();
                        if (c == 1)
                        {
                            // Boot a cold console with a tray target, then repeat the normal
                            // activation before navigation has completed. The target must survive.
                            await consoleHost.ShowOrActivateAsync(targetPid, targetCt);
                            await consoleHost.ShowOrActivateAsync();
                        }
                        else await consoleHost.ShowLoadReviewAsync(requestedTick);
                        bool reReady = await consoleHost.WaitUiReadyAsync(15000);
                        long reopenReadyMs = openWatch.ElapsedMilliseconds;
                        allCyclesClean &= reReady && consoleHost.CurrentBrowserPid != 0;
                        if (c == 1 && reReady)
                        {
                            repairedSettings &= engine.SampleIntervalMs == initialPrefs.SampleIntervalMs &&
                                appliedSettings?.TrayFollowUp == initialPrefs.TrayFollowUp &&
                                await WaitForUi($"{followUpSelector} === '{initialPrefs.TrayFollowUp.ToString().ToLowerInvariant()}'");
                            string check = $"window.__coreSpecTest?.hasLiveDrawer({targetPid}, '{targetCtStr}')";
                            for (int t = 0; t < 50 && !trayTargetRestored; t++)
                            {
                                await Task.Delay(70);
                                trayTargetRestored = await consoleHost.EvaluateScriptAsync(check) == "true";
                            }
                        }
                        if (c == 2 && reReady)
                        {
                            string check = $"document.getElementById('reviewDialog').open && document.getElementById('reviewClock').dataset.timestampMs === '{requestedTick}'";
                            for (int t = 0; t < 50 && !trayReviewRestored; t++)
                            {
                                await Task.Delay(70);
                                trayReviewRestored = await consoleHost.EvaluateScriptAsync(check) == "true";
                            }
                            if (trayReviewRestored) await Snap("18_tray_review.png", "true", 300);
                        }
                        CheckFocus($"L2_Cycle_{c}");
                        cycleResults.Add(new { cycle = c, browserPidBeforeClose = cyclePid, tracked, remaining, osExited, disposedClean = exitedZero, reopenedReady = reReady, reopenReadyMs, newBrowserPid = consoleHost.CurrentBrowserPid });
                    }
                    else
                    {
                        cycleResults.Add(new { cycle = c, browserPidBeforeClose = cyclePid, tracked, remaining, osExited, disposedClean = exitedZero, reopenedReady = true, newBrowserPid = 0 });
                    }
                }

                targetGuard.Dispose();
                bool dummyExited = targetGuard.Exited;
                // Verify WebView2 child count is 0 after final unload
                var finalFrame = engine.SampleOnce();
                var unloadedHost = observeIdleSec > 0 ? await ObserveUnloadedHostAsync(engine, observeIdleSec) : null;
                int residualWebViewCount = CountWebViewDescendants();

                bool ruleEditorOk = IsHookOk(ruleEditorAudit ?? "");
                bool aboutSupportQrOk = IsHookOk(aboutAuditDark) && IsHookOk(aboutAuditGold) && IsHookOk(aboutAuditLight);
                bool allGatesPassed = ready && allCyclesClean && advancedControlsOk && trayTargetRestored && trayReviewRestored && dummyExited && governanceRoundtripOk && ruleEditorOk && aboutSupportQrOk &&
                    focusPreserved && zeroGpuAudit.Ok && browserSleepOk && closeChoicesOk && reusedSettings && resumedTrayState && repairedSettings && renderChangeSaved && shortcutGuide && stickyHeadersOk && IsHookOk(clipGpuCockpit) &&
                    residualWebViewCount == 0 && _nvml.Exited && engine.IsGpuSamplerReleased && rateAudit.Ok &&
                    p0ControlOk &&
                    zeroClippingOk &&
                    headerStabilityOk &&
                    tablePersistenceOk &&
                    netReplayOk &&
                    samplingSwitchOk &&
                    IsHookOk(quickFind) && (instanceGroup == null || IsHookOk(instanceGroup)) &&
                    IsHookOk(narrowReview) && IsHookOk(loadReview) && visibleSurfacesOk && ownershipOk &&
                    topbarOverflowOk &&
                    workspaceRoundtripOk &&
                    horizontalScrollbarOk &&
                    latticeSmoothnessOk &&
                    controlStateMatrixOk;

                var report = new
                {
                    ok = allGatesPassed,
                    allCyclesClean, advancedControlsOk, trayTargetRestored, trayReviewRestored, requestedTick, dummyExited, governanceRoundtripOk,
                    advancedControls = new { cpuSets, cpuIds, clearOnly = cpuIds.Length == 0, io, memory, boost, trim },
                    focusPreserved,
                    fgBefore = $"0x{fgBefore:X}",
                    fgAfter = $"0x{User32Api.GetForegroundWindow():X}",
                    offscreenOrigin = new { offscreenOrigin.X, offscreenOrigin.Y },
                    viewportMetrics = new { vp1440, vp1280, vp960, vpHalf },
                    quickFind, instanceGroup, narrowReview, loadReview, visibleSurfaces, ownershipAudit, sensorAudit, diskAudit, affinityAudit, rateAudit,
                    sensorsReleased = _nvml.Exited && engine.IsGpuSamplerReleased,
                    cpuReadings = new[] { hardwareFrame, preP0Frame }.Select(f => new
                    {
                        timestampMs = f?.TimestampMs, timeAvailable = f?.Cpu.TimeAvailable,
                        timePct = f?.Cpu.TimePct, utilityPct = f?.Cpu.UtilityPct,
                        baseClockGhz = f?.Cpu.BaseClockGhz, currentFreqGhz = f?.Cpu.CurrentFreqGhz,
                        cores = f?.Cpu.Cores.Count,
                        clocks = f?.Cpu.Cores.Count(c => c.FreqGhz.HasValue)
                    }),
                    logicalCores = engine.Topology.LogicalCoreCount,
                    pCores = engine.Topology.PCoreCount,
                    eCores = engine.Topology.ECoreCount,
                    totalProcessesObserved = finalFrame.TotalProcessCount,
                    browserPidFirstRun = browserPidBeforeClose,
                    firstReadyMs,
                    unloadedHost,
                    zeroGpuAudit,
                    browserSleep = new { initialSleep, retainedSleep, resumedPage },
                    residualWebViewCount,
                    hardGates = new
                    {
                        processRatesOk = rateAudit.Ok, visibleSurfacesOk, ownershipOk,
                        allCyclesClean, advancedControlsOk, trayTargetRestored, trayReviewRestored, dummyExited, governanceRoundtripOk, ruleEditorOk, aboutSupportQrOk, zeroGpuOk = zeroGpuAudit.Ok, stickyHeadersOk,
                        reusedSettings, resumedTrayState, browserSleepOk, closeChoicesOk, repairedSettings, renderChangeSaved, shortcutGuide, p0ControlOk,
                        zeroClippingOk,
                        headerStabilityOk,
                        tablePersistenceOk,
                        netReplayOk,
                        samplingSwitchOk,
                        topbarOverflowOk,
                        workspaceRoundtripOk,
                        horizontalScrollbarOk,
                        latticeSmoothnessOk,
                        controlStateMatrixOk
                    },
                    zeroClippingDetails = new { clip1440Std, clip1440Compact, clip1440Collapsed, clipHw, clipGpuCockpit, clipNet, clipGov, ruleEditorAudit, clipStartup, clipSettings, clip1280, clip960, clipHalf, topbarHalf, aboutAuditDark, aboutAuditGold, aboutAuditLight },
                    horizontalScrollbarDetails = new
                    {
                        ok = horizontalScrollbarOk,
                        vp1440Ok = horiz1440Ok,
                        vp1280Ok = horiz1280Ok,
                        vp960Ok = horiz960Ok,
                        vp1440 = horiz1440,
                        vp1280 = horiz1280,
                        vp960 = horiz960
                    },
                    topbar960,
                    frontendSelfChecks = selfChecksRaw,
                    workspaceDiskVerify = new
                    {
                        diskSaveVerified,
                        diskRestoreVerified,
                        savedMetric = savedDiskSettings.Workspace.TimelineMetric,
                        savedSearch = savedDiskSettings.Workspace.ProcessSearch,
                        savedAboutTechExpanded = savedDiskSettings.Workspace.AboutTechExpanded,
                        restoredMetric = restoredDiskSettings.Workspace.TimelineMetric,
                        restoredSearch = restoredDiskSettings.Workspace.ProcessSearch,
                        restoredAboutTechExpanded = restoredDiskSettings.Workspace.AboutTechExpanded
                    },
                    persistedTablePrefsCount,
                    lifecycleCycles = cycleResults,
                    capturedFiles
                };

                string reportPath = Path.Combine(outDir, "verify-report.json");
                await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                exitCode = report.ok ? 0 : 3;
                }
                finally
                {
                    engine.FrameCaptured -= consoleHost.PushLiveFrame;
                    engine.FastFrameCaptured -= consoleHost.PushFastFrame;
                }
            }
            catch (Exception ex)
            {
                logger.Error("Verify", ex.ToString());
                File.WriteAllText(Path.Combine(outDir, "verify-error.txt"), ex.ToString(), new UTF8Encoding(false));
                exitCode = 4;
            }
            finally
            {
                verifyContext.ExitThread();
            }
        }, null);

        Application.Run(verifyContext);
        return exitCode;
    }
}
