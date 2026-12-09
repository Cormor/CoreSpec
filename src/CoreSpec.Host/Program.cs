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
        ApplicationConfiguration.Initialize();

        bool startMinimized = false;
        bool uninstall = false;
        int selfBenchSec = 0;
        string? benchOutPath = null;
        string? verifyOffscreenDir = null;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
                startMinimized = true;
            else if (a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase))
                uninstall = true;
            else if (a.StartsWith("--self-bench=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(a["--self-bench=".Length..], out int sec))
                selfBenchSec = Math.Clamp(sec, 3, 300);
            else if (a.StartsWith("--out=", StringComparison.OrdinalIgnoreCase))
                benchOutPath = a["--out=".Length..];
            else if (a.StartsWith("--verify-offscreen=", StringComparison.OrdinalIgnoreCase))
                verifyOffscreenDir = a["--verify-offscreen=".Length..];
        }

        if (uninstall)
            return RunUninstall(benchOutPath);

        if (selfBenchSec > 0)
            return RunSelfBench(selfBenchSec, benchOutPath);

        if (!string.IsNullOrWhiteSpace(verifyOffscreenDir))
            return RunOffscreenVerification(verifyOffscreenDir);

        // Normal single-instance runtime mode
        using var singleInstance = new SingleInstanceManager();
        if (!singleInstance.IsPrimary)
        {
            if (!startMinimized)
            {
                singleInstance.SendCommandToPrimary("SHOW_L2");
            }
            return 0;
        }

        var logger = new BoundedLogger();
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

        engine.Start();
        logger.Info("App", $"CoreSpec started pid={Environment.ProcessId} minimized={startMinimized} assets={assets.AssetCount}");

        using var ctx = new TrayApplicationContext(
            engine, processCtrl, startupMgr, serviceMgr, autoStart,
            settingsStore, assets, logger, singleInstance, startMinimized);

        Application.Run(ctx);
        return 0;
    }

    private static int RunUninstall(string? outPath)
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

        var autoStart = new AutoStartManager();
        var autoRes = autoStart.SetEnabled(false);
        bool webViewCleaned = MainConsoleHost.TryDeleteDirectoryWithRetries(CoreSpecPaths.WebView2UserDataDir);
        bool userConfigPreserved = Directory.Exists(CoreSpecPaths.UserConfigDir) || !File.Exists(CoreSpecPaths.SettingsFilePath);

        var report = new
        {
            ok = autoRes.Ok && webViewCleaned,
            primarySignaled,
            primaryExited,
            autoStartRemoved = !autoStart.GetStatus().Enabled,
            webViewCacheCleaned = webViewCleaned,
            webViewCachePath = CoreSpecPaths.WebView2UserDataDir,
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
        return report.ok ? 0 : 1;
    }

    private static int RunSelfBench(int seconds, string? outPath)
    {
        // Headless zero-window benchmark of L0 tray icon rendering + 1Hz native telemetry engine
        var assets = new EmbeddedAssetStore();
        var palette = DesignTokenPaletteLoader.Load(assets, "telemetry", "dark", "standard");
        using var trayRenderer = new TrayIconRenderer();
        using var engine = new SystemTelemetryEngine();

        // Warmup 2 ticks
        engine.SampleOnce();
        trayRenderer.Render(engine.GetLatestRawFrame(), "bars", palette);
        Thread.Sleep(300);
        engine.SampleOnce();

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

        string[] styles = { "bars", "rings", "matrix", "digits" };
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

                // 1. Capture L1 pure-native GDI+ Flyout HUD offscreen
                var palCyan = DesignTokenPaletteLoader.Load(assets, "telemetry", "dark", "standard");
                using (var flyout = new FlyoutHudForm(palCyan))
                {
                    flyout.UpdateTelemetry(frame, engine.GetTopProcessesForFlyout("cpu", 5));
                    flyout.ShowAtOffscreenForVerification(offscreenOrigin);
                    Application.DoEvents();
                    await Task.Delay(120);
                    CheckFocus("L1_Flyout_Show");
                    using var bmp = flyout.CaptureToBitmap();
                    string p = Path.Combine(outDir, "01_l1_flyout_cyan.png");
                    bmp.Save(p, ImageFormat.Png);
                    capturedFiles.Add(p);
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
                    await Task.Delay(350);
                    var f = engine.SampleOnce();
                    consoleHost.PushLiveFrame(f);
                }
                await Task.Delay(450);

                async Task Snap(string fileName, string? jsBefore = null, int waitMs = 450)
                {
                    if (!string.IsNullOrEmpty(jsBefore))
                    {
                        await consoleHost.EvaluateScriptAsync(jsBefore);
                    }
                    await Task.Delay(waitMs);
                    CheckFocus(fileName);
                    byte[] png = await consoleHost.CaptureScreenshotPngAsync();
                    string path = Path.Combine(outDir, fileName);
                    await File.WriteAllBytesAsync(path, png);
                    capturedFiles.Add(path);
                }

                await Snap("02_l2_overview_cyan.png");
                await Snap("03_l2_drawer_open.png", "window.__coreSpecTest && window.__coreSpecTest.openFirstDrawer()", 650);
                await Snap("04_l2_hardware_gpu.png", "window.__coreSpecTest && window.__coreSpecTest.switchView('hardware')", 900);
                await Snap("05_l2_network_ports.png", "window.__coreSpecTest && window.__coreSpecTest.switchView('network')", 700);
                await Snap("06_l2_startup_services.png", "window.__coreSpecTest && window.__coreSpecTest.switchView('startup')", 700);
                await Snap("07_l2_settings_gold.png", "window.__coreSpecTest && window.__coreSpecTest.setThemeAndView('gold','dark','settings')", 600);
                await Snap("08_l2_overview_light.png", "window.__coreSpecTest && window.__coreSpecTest.setThemeAndView('gold','light','overview')", 600);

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
                    logicalCores = engine.Topology.LogicalCoreCount,
                    pCores = engine.Topology.PCoreCount,
                    eCores = engine.Topology.ECoreCount,
                    totalProcessesObserved = finalFrame.TotalProcessCount,
                    browserPidFirstRun = browserPidBeforeClose,
                    residualWebViewCount,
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
