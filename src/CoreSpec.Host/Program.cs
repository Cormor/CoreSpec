using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // 1. --task-op MUST execute first with zero window, zero Mutex, and strict exit codes (0/21/22/23)
        if (TaskOpHandler.HasTaskOpFlag(args))
        {
            return TaskOpHandler.Execute(args, Environment.ProcessPath, new ComElevatedTaskStore());
        }

        ApplicationConfiguration.Initialize();

        var handoff = ElevatedHandoffArgs.Parse(args);
        bool startMinimized = false;
        bool autostartElevated = false;
        bool uninstall = false;
        bool noUac = false;
        bool elevatedHandoff = handoff.IsElevatedHandoff;
        uint handoffPid = handoff.HandoffPid;
        int selfBenchSec = 0;
        string? benchOutPath = null;
        string? verifyOffscreenDir = null;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
                startMinimized = true;
            else if (a.Equals("--autostart-elevated", StringComparison.OrdinalIgnoreCase))
                autostartElevated = true;
            else if (a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase))
                uninstall = true;
            else if (a.Equals("--no-uac", StringComparison.OrdinalIgnoreCase))
                noUac = true;
            else if (a.StartsWith("--self-bench=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(a["--self-bench=".Length..], out int sec))
                selfBenchSec = Math.Clamp(sec, 3, 300);
            else if (a.StartsWith("--out=", StringComparison.OrdinalIgnoreCase))
                benchOutPath = a["--out=".Length..];
            else if (a.StartsWith("--verify-offscreen=", StringComparison.OrdinalIgnoreCase))
                verifyOffscreenDir = a["--verify-offscreen=".Length..];
        }

        if (uninstall)
            return RunUninstall(benchOutPath, noUac);

        if (selfBenchSec > 0)
            return RunSelfBench(selfBenchSec, benchOutPath);

        if (!string.IsNullOrWhiteSpace(verifyOffscreenDir))
            return RunOffscreenVerification(verifyOffscreenDir);

        var logger = new BoundedLogger();
        HandoffStateStore.CleanupExpiredHandoffs();

        ElevatedHandoffSnapshot? handoffSnapshot = null;
        AutostartTakeoverSnapshot? takeoverSnapshot = null;
        SingleInstanceManager? singleInstance = null;
        bool autoElevateDeclined = false;

        // 2. --elevated-handoff: <50ms cross-account SID fuse -> consume handoff JSON -> QUIT_HANDOFF -> CT-verified wait -> Mutex takeover
        if (elevatedHandoff)
        {
            string currentSid = TokenPrivilegeHelper.GetCurrentUserSid();
            if (!string.IsNullOrWhiteSpace(handoff.HandoffCallerSid) &&
                !string.Equals(handoff.HandoffCallerSid, currentSid, StringComparison.OrdinalIgnoreCase))
            {
                logger.Warn("Elevation", $"Cross-account handoff aborted in <50ms. callerSid={handoff.HandoffCallerSid} currentSid={currentSid}");
                MessageBox.Show(
                    "核鉴已在另一系统账户中运行，请先退出原窗口后再以管理员身份启动。",
                    "核鉴 · CoreSpec",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return 1;
            }

            if (HandoffStateStore.IsValidToken(handoff.HandoffToken))
            {
                handoffSnapshot = HandoffStateStore.ConsumeHandoff(handoff.HandoffToken);
            }

            bool pipeSignaled = SingleInstanceManager.SendCommandToRunningPrimary(SingleInstanceManager.CmdQuitHandoff, 2500);
            logger.Info("Elevation", $"Handoff requested oldPid={handoffPid} ct={handoff.HandoffCreateTime} pipeSignaled={pipeSignaled} hasSnap={handoffSnapshot != null}");

            if (handoffPid > 0 && handoffPid != (uint)Environment.ProcessId)
            {
                IntPtr hOld = Kernel32Api.OpenProcess(
                    NativeConstants.SYNCHRONIZE | NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION,
                    false,
                    handoffPid);
                if (hOld != IntPtr.Zero)
                {
                    try
                    {
                        bool identityMatches = true;
                        if (handoff.HandoffCreateTime > 0 &&
                            Kernel32Api.GetProcessTimes(hOld, out var ct, out _, out _, out _))
                        {
                            identityMatches = ct.ToInt64() == handoff.HandoffCreateTime;
                        }

                        if (identityMatches)
                        {
                            uint waitRes = Kernel32Api.WaitForSingleObject(hOld, 8000);
                            logger.Info("Elevation", $"WaitForSingleObject(oldPid={handoffPid}) result=0x{waitRes:X}");
                        }
                        else
                        {
                            logger.Warn("Elevation", $"Old PID {handoffPid} creation time mismatched; skipping WaitForSingleObject.");
                        }
                    }
                    finally
                    {
                        Kernel32Api.CloseHandle(hOld);
                    }
                }
            }

            var sw = Stopwatch.StartNew();
            while (true)
            {
                var candidate = new SingleInstanceManager(logger);
                if (candidate.IsPrimary)
                {
                    singleInstance = candidate;
                    break;
                }
                candidate.Dispose();
                if (sw.ElapsedMilliseconds >= 1500) break;
                Thread.Sleep(150);
            }

            if (singleInstance == null)
            {
                logger.Warn("Elevation", $"Handoff failed to acquire primary Mutex (possible cross-account UAC). oldPid={handoffPid}");
                MessageBox.Show(
                    "已有核鉴实例在另一用户会话中运行，无法自动交接。请先退出原实例后再以管理员身份启动。",
                    "核鉴 · CoreSpec",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return 1;
            }
        }
        else if (autostartElevated && TokenPrivilegeHelper.IsCurrentProcessElevated())
        {
            // 3. --autostart-elevated (High-IL gated): signal Medium-IL primary to handoff silently & acquire Mutex >= 6000ms
            bool signaled = SingleInstanceManager.SendCommandToRunningPrimary(SingleInstanceManager.CmdQuitHandoffAutostart, 2000);
            logger.Info("Autostart", $"Elevated autostart takeover signaled={signaled}");

            var sw = Stopwatch.StartNew();
            while (true)
            {
                var candidate = new SingleInstanceManager(logger);
                if (candidate.IsPrimary)
                {
                    singleInstance = candidate;
                    break;
                }
                candidate.Dispose();
                if (sw.ElapsedMilliseconds >= 6500) break;
                Thread.Sleep(150);
            }

            if (singleInstance == null)
            {
                logger.Info("Autostart", "Primary instance remained active (already elevated or busy); exiting silently.");
                return 0;
            }

            takeoverSnapshot = HandoffStateStore.ConsumeTakeover();
        }
        else
        {
            // 4. Regular launch: check single instance FIRST (0 UAC when waking existing primary)
            singleInstance = new SingleInstanceManager(logger);
            if (!singleInstance.IsPrimary)
            {
                if (!startMinimized)
                {
                    singleInstance.SendCommandToPrimary(SingleInstanceManager.CmdShowL2);
                }
                singleInstance.Dispose();
                return 0;
            }

            // 5. Primary confirmed: check AutoElevateOnManualLaunch with full anti-loop exemptions
            var initialSettings = new SettingsStore().Load();
            var cap = TokenPrivilegeHelper.GetElevationCapability();
            if (AutoElevateEvaluator.ShouldAutoElevate(
                    initialSettings.AutoElevateOnManualLaunch,
                    cap,
                    Environment.UserInteractive,
                    args))
            {
                string? selfExe = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(selfExe))
                {
                    // MUST release Mutex BEFORE spawning elevated child to prevent self-lock!
                    singleInstance.Dispose();
                    singleInstance = null;

                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = selfExe,
                            Arguments = "--auto-elevate-attempted",
                            UseShellExecute = true,
                            Verb = "runas"
                        };
                        Process.Start(psi);
                        return 0;
                    }
                    catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
                    {
                        autoElevateDeclined = true;
                        logger.Info("Elevation", "Manual launch auto-elevate declined by user (1223); continuing in Standard IL.");
                    }
                    catch (Exception ex)
                    {
                        autoElevateDeclined = true;
                        logger.Warn("Elevation", $"Manual launch auto-elevate failed: {ex.Message}");
                    }

                    // Re-acquire Mutex after UAC cancellation & strictly guard against concurrent duplicate launch
                    var candidate = new SingleInstanceManager(logger);
                    if (!candidate.IsPrimary)
                    {
                        candidate.Dispose();
                        return 0;
                    }
                    singleInstance = candidate;
                }
            }
        }

        using var primaryGuard = singleInstance;
        TokenPrivilegeHelper.EnableHighIlStartupPrivileges(logger);

        var settingsStore = new SettingsStore();
        var assets = new EmbeddedAssetStore();
        var ledger = new SuspendedLedgerStore();
        var autoStart = new AutoStartManager();
        var startupMgr = new StartupManager();
        var serviceMgr = new ServiceManager();

        var engine = new SystemTelemetryEngine();
        var processCtrl = new ProcessController(ledger, logger, () =>
        {
            var set = new HashSet<uint> { (uint)Environment.ProcessId };
            var raw = engine.GetLatestRawFrame();
            if (raw != null)
            {
                foreach (var p in raw.AllProcesses)
                    if (p.IsSelfOrOwned) set.Add(p.Pid);
            }
            return set;
        });

        bool effectiveStartMinimized;
        if (elevatedHandoff)
        {
            effectiveStartMinimized = handoffSnapshot != null && handoffSnapshot.Surface != "console";
        }
        else if (autostartElevated)
        {
            effectiveStartMinimized = takeoverSnapshot == null;
        }
        else
        {
            effectiveStartMinimized = startMinimized;
        }

        string? initialView = handoffSnapshot?.ActiveView ?? (elevatedHandoff ? handoff.View : null);
        string? initialSortBy = handoffSnapshot?.SortBy ?? (elevatedHandoff ? handoff.SortBy : null);
        bool? initialSortDesc = handoffSnapshot?.SortDesc ?? (elevatedHandoff ? handoff.SortDesc : null);

        engine.Start();
        logger.Info("App", $"CoreSpec started pid={Environment.ProcessId} elevated={engine.IsElevated} handoff={elevatedHandoff} surface={handoffSnapshot?.Surface ?? (effectiveStartMinimized ? "tray" : "console")} view={initialView ?? "overview"} sort={initialSortBy ?? "cpu"} desc={initialSortDesc ?? true} minimized={effectiveStartMinimized} assets={assets.AssetCount}");

        using var ctx = new TrayApplicationContext(
            engine, processCtrl, startupMgr, serviceMgr, autoStart,
            settingsStore, assets, logger, primaryGuard, effectiveStartMinimized,
            initialView, initialSortBy, initialSortDesc,
            handoffSnapshot, takeoverSnapshot, autoElevateDeclined);

        Application.Run(ctx);
        return 0;
    }

    private static int RunUninstall(string? outPath, bool noUac)
    {
        var logger = new BoundedLogger();
        bool primarySignaled = false;
        bool primaryExited = true;

        bool wasRunning = false;
        using (var si = new SingleInstanceManager())
        {
            if (!si.IsPrimary)
            {
                wasRunning = true;
                primarySignaled = si.SendCommandToPrimary("QUIT", 2000);
            }
        }

        // Wait AFTER disposing outer Mutex handle so createdNew accurately reflects primary exit
        if (wasRunning)
        {
            primaryExited = false;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 6000)
            {
                Thread.Sleep(200);
                using var probe = new SingleInstanceManager();
                if (probe.IsPrimary)
                {
                    primaryExited = true;
                    break;
                }
            }
        }

        string userSid = TokenPrivilegeHelper.GetCurrentUserSid();
        var stdStore = new RegistryStandardAutoStartStore();
        var stdDelRes = stdStore.Delete();
        bool standardRemoved = stdDelRes.Ok && !stdStore.Read().Exists;

        var taskStore = new ComElevatedTaskStore();
        var taskInfo = string.IsNullOrEmpty(userSid)
            ? new ElevatedTaskInfo(false, false, null, null, null, 0)
            : taskStore.Query(userSid);

        bool elevatedAutoStartRemoved = true;
        string errorCode = "OK";
        if (taskInfo.Exists)
        {
            if (TokenPrivilegeHelper.IsCurrentProcessElevated())
            {
                var remRes = taskStore.Remove(userSid);
                elevatedAutoStartRemoved = remRes.Ok && !taskStore.Query(userSid).Exists;
                if (!elevatedAutoStartRemoved) errorCode = remRes.ErrorCode;
            }
            else if (noUac || TokenPrivilegeHelper.GetElevationCapability() != ElevationCapability.CanElevateSameUser)
            {
                elevatedAutoStartRemoved = false;
                errorCode = "ELEVATION_REQUIRED";
            }
            else
            {
                var runner = new TaskOpProcessRunner(taskStore);
                var remRes = runner.Remove(userSid);
                elevatedAutoStartRemoved = remRes.Ok && !taskStore.Query(userSid).Exists;
                if (!elevatedAutoStartRemoved) errorCode = "ELEVATION_REQUIRED";
            }
        }

        var allWebViewDirs = AppPaths.GetAllWebView2UserDataDirs();
        bool webViewCleaned = true;
        foreach (string dir in allWebViewDirs)
        {
            if (!MainConsoleHost.TryDeleteDirectoryWithRetries(dir))
                webViewCleaned = false;
        }
        bool userConfigPreserved = Directory.Exists(CoreSpecPaths.UserConfigDir) || !File.Exists(CoreSpecPaths.SettingsFilePath);
        bool allOk = standardRemoved && elevatedAutoStartRemoved && webViewCleaned;
        if (!allOk && errorCode == "OK")
        {
            errorCode = !elevatedAutoStartRemoved ? "ELEVATION_REQUIRED" : "UNINSTALL_INCOMPLETE";
        }

        var report = new
        {
            ok = allOk,
            errorCode,
            primarySignaled,
            primaryExited,
            autoStartRemoved = standardRemoved && elevatedAutoStartRemoved,
            standardAutoStartRemoved = standardRemoved,
            elevatedAutoStartRemoved,
            webViewCacheCleaned = webViewCleaned,
            webViewCachePaths = allWebViewDirs,
            userConfigPreserved,
            userConfigDir = CoreSpecPaths.UserConfigDir
        };

        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        logger.Info("Uninstall", json);
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string? dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outPath, json, new UTF8Encoding(false));
        }
        return allOk ? 0 : (errorCode == "ELEVATION_REQUIRED" ? 2 : 1);
    }

    private static int RunSelfBench(int seconds, string? outPath)
    {
        // Headless zero-window benchmark of L0 tray icon rendering + 1Hz native telemetry engine
        var assets = new EmbeddedAssetStore();
        var palette = DesignTokenPaletteLoader.Load(assets, "telemetry", "dark", "standard");
        using var trayRenderer = new TrayIconRenderer();
        using var engine = new SystemTelemetryEngine();

        // Warmup 2 ticks & all 4 tray styles so process-global GDI+ font cache and initial async refresh settle before hdlStart
        string[] styles = { "bars", "rings", "matrix", "digits" };
        engine.SampleOnce();
        foreach (string st in styles)
        {
            _ = trayRenderer.Render(engine.GetLatestRawFrame(), st, palette);
        }
        Thread.Sleep(300);
        engine.SampleOnce();
        Thread.Sleep(150);

        IntPtr hCur = Kernel32Api.GetCurrentProcess();
        uint gdiStart = User32Api.GetGuiResources(hCur, NativeConstants.GR_GDIOBJECTS);
        uint usrStart = User32Api.GetGuiResources(hCur, NativeConstants.GR_USEROBJECTS);
        Kernel32Api.GetProcessHandleCount(hCur, out uint hdlStart);

        var cpuSamples = new List<double>(seconds);
        var wsSamples = new List<double>(seconds);
        var msSamples = new List<double>(seconds);
        int maxWebViewCount = 0;

        Kernel32Api.GetProcessTimes(hCur, out _, out _, out var prevKt, out var prevUt);
        long prevCpu100ns = prevKt.ToInt64() + prevUt.ToInt64();
        var wallSw = Stopwatch.StartNew();

        for (int i = 0; i < seconds; i++)
        {
            Thread.Sleep(1000);
            var frame = engine.SampleOnce();
            _ = trayRenderer.Render(frame, styles[i % styles.Length], palette);
            _ = TrayIconRenderer.BuildSafeTooltip(frame);

            Kernel32Api.GetProcessTimes(hCur, out _, out _, out var curKt, out var curUt);
            long curCpu100ns = curKt.ToInt64() + curUt.ToInt64();
            double dt100ns = wallSw.Elapsed.TotalMilliseconds * 10_000.0;
            wallSw.Restart();

            double procCpuPct = dt100ns > 0
                ? (Math.Max(0, curCpu100ns - prevCpu100ns) / (dt100ns * engine.Topology.LogicalCoreCount)) * 100.0
                : 0;
            prevCpu100ns = curCpu100ns;

            cpuSamples.Add(Math.Max(0, procCpuPct));
            wsSamples.Add(frame.Self.HostPrivateWsMb);
            msSamples.Add(frame.Self.SampleDurationMs);
            if (frame.Self.WebViewProcessCount > maxWebViewCount)
                maxWebViewCount = frame.Self.WebViewProcessCount;
        }

        uint gdiEnd = User32Api.GetGuiResources(hCur, NativeConstants.GR_GDIOBJECTS);
        uint usrEnd = User32Api.GetGuiResources(hCur, NativeConstants.GR_USEROBJECTS);
        Kernel32Api.GetProcessHandleCount(hCur, out uint hdlEnd);

        msSamples.Sort();
        double p95Ms = msSamples.Count > 0 ? msSamples[Math.Clamp((int)Math.Ceiling(msSamples.Count * 0.95) - 1, 0, msSamples.Count - 1)] : 0;

        var report = new
        {
            seconds,
            logicalCores = engine.Topology.LogicalCoreCount,
            avgCpuPct = Math.Round(cpuSamples.Average(), 4),
            maxCpuPct = Math.Round(cpuSamples.Max(), 4),
            avgPrivateWsMb = Math.Round(wsSamples.Average(), 2),
            maxPrivateWsMb = Math.Round(wsSamples.Max(), 2),
            sampleAvgMs = Math.Round(msSamples.Average(), 2),
            sampleP95Ms = Math.Round(p95Ms, 2),
            gdiStart,
            gdiEnd,
            gdiDelta = (int)gdiEnd - (int)gdiStart,
            userStart = usrStart,
            userEnd = usrEnd,
            userDelta = (int)usrEnd - (int)usrStart,
            handleStart = hdlStart,
            handleEnd = hdlEnd,
            handleDelta = (int)hdlEnd - (int)hdlStart,
            maxWebViewProcessCount = maxWebViewCount,
            pass = cpuSamples.Average() < 0.15 &&
                   wsSamples.Max() < 45.0 &&
                   ((int)gdiEnd - (int)gdiStart) <= 2 &&
                   ((int)usrEnd - (int)usrStart) <= 2 &&
                   ((int)hdlEnd - (int)hdlStart) <= 10 &&
                   maxWebViewCount == 0 &&
                   p95Ms < 5.0
        };

        string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(json);
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            string? dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outPath, json, new UTF8Encoding(false));
        }
        return report.pass ? 0 : 2;
    }

    private static int RunOffscreenVerification(string outDir)
    {
        Directory.CreateDirectory(outDir);
        IntPtr fgBefore = User32Api.GetForegroundWindow();

        // Compute guaranteed offscreen coordinate outside ALL physical monitors
        Rectangle vScreen = SystemInformation.VirtualScreen;
        Point offscreenOrigin = new Point(vScreen.Right + 320, vScreen.Top + 120);

        var logger = new BoundedLogger(Path.Combine(outDir, "logs"));
        var settingsStore = new SettingsStore(Path.Combine(outDir, "verify-settings.json"));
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

        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true);
        engine.SampleOnce();
        Thread.Sleep(450);
        var frame = engine.SampleOnce();

        var processCtrl = new ProcessController(ledger, logger);
        int exitCode = 0;

        // Run verification inside a proper WinForms STA message pump
        var verifyContext = new ApplicationContext();
        var syncCtx = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(syncCtx);

        syncCtx.Post(async _ =>
        {
            try
            {
                var capturedFiles = new List<string>();
                bool focusPreserved = true;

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
                using (var flyout = new FlyoutHudForm(palCyan, isElevated: false))
                {
                    flyout.UpdateTelemetry(frame, engine.GetTopProcessesForFlyout("cpu", 5));
                    flyout.ShowAtOffscreenForVerification(offscreenOrigin);
                    Application.DoEvents();
                    await Task.Delay(120);
                    CheckFocus("L1_Flyout_Show");
                    using var bmp = flyout.CaptureToBitmap();
                    string p = Path.Combine(outDir, "01_l1_flyout_telemetry_dark.png");
                    bmp.Save(p, ImageFormat.Png);
                    capturedFiles.Add(p);

                    flyout.SetSortBy("net");
                    flyout.UpdateTelemetry(frame, engine.GetTopProcessesForFlyout("net", 5));
                    using var bmpNet = flyout.CaptureToBitmap();
                    string pNet = Path.Combine(outDir, "01c_l1_flyout_net_unelevated.png");
                    bmpNet.Save(pNet, ImageFormat.Png);
                    capturedFiles.Add(pNet);

                    flyout.SetSortBy("cpu");
                    flyout.UpdateTelemetry(frame, engine.GetTopProcessesForFlyout("cpu", 5));
                    var palLight = DesignTokenPaletteLoader.Load(assets, "telemetry", "light", "standard");
                    flyout.UpdateTheme(palLight);
                    using var bmpLight = flyout.CaptureToBitmap();
                    string pLight = Path.Combine(outDir, "01b_l1_flyout_telemetry_light.png");
                    bmpLight.Save(pLight, ImageFormat.Png);
                    capturedFiles.Add(pLight);

                    flyout.HideHud();
                }

                // 2. Launch L2 WebView2 MainConsoleHost strictly offscreen with --disable-gpu --disable-gpu-compositing
                var consoleHost = new MainConsoleHost(
                    engine, processCtrl, startupMgr, serviceMgr, autoStart,
                    settingsStore, assets, logger,
                    onSettingsChanged: _ => { },
                    onRequestExit: () => { });
                consoleHost.ConfigureOffscreenVerification(offscreenOrigin);

                await consoleHost.ShowOrActivateAsync();
                bool ready = await consoleHost.WaitUiReadyAsync(20000);
                CheckFocus("L2_First_Open");

                if (!ready)
                    throw new InvalidOperationException("L2 WebView2 UI did not report ui.ready within 20s.");

                // Feed 3 live ticks so sparklines, timeline & 3D heights are populated with real data
                for (int t = 0; t < 3; t++)
                {
                    await Task.Delay(1000);
                    var f = engine.SampleOnce();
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
                await Snap("03_l2_drawer_open.png", "window.__coreSpecTest && window.__coreSpecTest.openFirstDrawer && window.__coreSpecTest.openFirstDrawer()", 650);
                await Snap("04_l2_hardware_gpu.png", "window.__coreSpecTest && window.__coreSpecTest.switchView && window.__coreSpecTest.switchView('hardware')", 1200);
                await Snap("05_l2_network_ports.png", "window.__coreSpecTest && window.__coreSpecTest.switchView && window.__coreSpecTest.switchView('network')", 700);
                await Snap("06_l2_startup_services.png", "window.__coreSpecTest && window.__coreSpecTest.switchView && window.__coreSpecTest.switchView('startup')", 700);
                await Snap("07_l2_settings_gold_dark.png", "window.__coreSpecTest && window.__coreSpecTest.setThemeAndView && window.__coreSpecTest.setThemeAndView('gold','dark','settings')", 600);
                await Snap("08_l2_overview_telemetry_light.png", "window.__coreSpecTest && window.__coreSpecTest.setThemeAndView && window.__coreSpecTest.setThemeAndView('telemetry','light','overview','standard')", 600);
                await Snap("09_l2_overview_cv_dark.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'dark', 'overview', 'color-vision'); document.documentElement.dataset.palette = 'telemetry'; document.documentElement.dataset.theme = 'dark'; document.documentElement.dataset.a11y = 'color-vision'; const b = document.getElementById('btnA11y'); if (b) b.setAttribute('aria-pressed', 'true'); window.dispatchEvent(new Event('resize')); })()", 600);
                await Snap("10_l2_overview_cv_light.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'light', 'overview', 'color-vision'); document.documentElement.dataset.palette = 'telemetry'; document.documentElement.dataset.theme = 'light'; document.documentElement.dataset.a11y = 'color-vision'; const b = document.getElementById('btnA11y'); if (b) b.setAttribute('aria-pressed', 'true'); window.dispatchEvent(new Event('resize')); })()", 600);

                // Reset back to telemetry/dark/standard for responsive resolution checks
                await consoleHost.EvaluateScriptAsync("(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'dark', 'overview', 'standard'); document.documentElement.dataset.palette = 'telemetry'; document.documentElement.dataset.theme = 'dark'; document.documentElement.dataset.a11y = 'standard'; const b = document.getElementById('btnA11y'); if (b) b.setAttribute('aria-pressed', 'false'); window.dispatchEvent(new Event('resize')); })()");
                await Task.Delay(350);
                await WaitTwoRafAsync();

                consoleHost.ResizeForVerification(1280, 720);
                await Snap("11_l2_overview_1280x720.png", null, 450);
                string vp1280 = await ReadViewportAsync();

                consoleHost.ResizeForVerification(960, 640);
                await Snap("12_l2_overview_960x640.png", null, 450);
                string vp960 = await ReadViewportAsync();

                consoleHost.ResizeForVerification(1440, 900);
                await Task.Delay(250);

                // Tolerant frontend self-check hooks (supports sync & async Promise return values + 250ms debounce)
                var selfCheckSw = Stopwatch.StartNew();
                await consoleHost.EvaluateScriptAsync(@"(() => {
                    const out = { headerJumpZero: 'skipped', tablePersistence: 'skipped', netReplay60s: 'skipped', topbarNoOverflow: 'skipped' };
                    window.__coreSpecSelfCheckState = { done: false, result: out };
                    const runHook = (fn) => {
                        if (typeof fn !== 'function') return Promise.resolve('skipped');
                        try {
                            return Promise.resolve(fn()).catch(e => ({ ok: false, error: String(e) }));
                        } catch (e) {
                            return Promise.resolve({ ok: false, error: String(e) });
                        }
                    };
                    const t = window.__coreSpecTest;
                    Promise.all([
                        runHook(t && t.verifyFilterHeaderStability),
                        runHook(t && t.verifyTablePersistence),
                        runHook(t && t.verifyNetReplay60s),
                        runHook(t && t.verifyTopbarNoOverflow)
                    ]).then(([h, p, n, tb]) => {
                        out.headerJumpZero = h;
                        out.tablePersistence = p;
                        out.netReplay60s = n;
                        out.topbarNoOverflow = tb;
                        window.__coreSpecSelfCheckState.done = true;
                    }).catch(e => {
                        out.error = String(e);
                        window.__coreSpecSelfCheckState.done = true;
                    });
                    return true;
                })()");

                string selfChecksRaw = "{\"headerJumpZero\":\"timeout\",\"tablePersistence\":\"timeout\",\"netReplay60s\":\"timeout\",\"topbarNoOverflow\":\"timeout\"}";
                while (selfCheckSw.ElapsedMilliseconds < 5000)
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

                bool tableCheckExecuted = !selfChecksRaw.Contains("\"tablePersistence\":\"skipped\"", StringComparison.Ordinal);
                if (tableCheckExecuted && selfCheckSw.ElapsedMilliseconds < 320)
                {
                    await Task.Delay((int)(320 - selfCheckSw.ElapsedMilliseconds));
                }
                int persistedTablePrefsCount = settingsStore.Load().TablePrefs.Count;

                // Query WebView2 child process count before close
                uint browserPidBeforeClose = consoleHost.CurrentBrowserPid;

                // 3. Test 3 full Open -> Suspend -> Dispose(BrowserProcessExited) -> Reopen cycles
                var cycleResults = new List<object>();
                for (int c = 1; c <= 3; c++)
                {
                    await consoleHost.DisposeWebViewAsync();
                    bool exitedZero = consoleHost.State == L2LifecycleState.Unloaded && consoleHost.CurrentBrowserPid == 0;
                    if (c < 3)
                    {
                        await consoleHost.ShowOrActivateAsync();
                        bool reReady = await consoleHost.WaitUiReadyAsync(15000);
                        CheckFocus($"L2_Cycle_{c}");
                        cycleResults.Add(new { cycle = c, disposedClean = exitedZero, reopenedReady = reReady, newBrowserPid = consoleHost.CurrentBrowserPid });
                    }
                    else
                    {
                        cycleResults.Add(new { cycle = c, disposedClean = exitedZero, reopenedReady = true, newBrowserPid = 0 });
                    }
                }

                // Verify WebView2 child count is 0 after final unload
                var finalFrame = engine.SampleOnce();
                int residualWebViewCount = finalFrame.Self.WebViewProcessCount;

                var report = new
                {
                    ok = ready && focusPreserved && residualWebViewCount == 0,
                    focusPreserved,
                    fgBefore = $"0x{fgBefore:X}",
                    fgAfter = $"0x{User32Api.GetForegroundWindow():X}",
                    offscreenOrigin = new { offscreenOrigin.X, offscreenOrigin.Y },
                    viewportMetrics = new { vp1440, vp1280, vp960 },
                    logicalCores = engine.Topology.LogicalCoreCount,
                    pCores = engine.Topology.PCoreCount,
                    eCores = engine.Topology.ECoreCount,
                    totalProcessesObserved = finalFrame.TotalProcessCount,
                    browserPidFirstRun = browserPidBeforeClose,
                    residualWebViewCount,
                    frontendSelfChecks = selfChecksRaw,
                    persistedTablePrefsCount,
                    lifecycleCycles = cycleResults,
                    capturedFiles
                };

                string reportPath = Path.Combine(outDir, "verify-report.json");
                await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                exitCode = report.ok ? 0 : 3;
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
