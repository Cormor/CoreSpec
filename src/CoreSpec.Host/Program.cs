using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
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
        // 0. Pure zero-window/zero-focus built-in dummy target for single-file --verify-offscreen
        if (args.Any(a => string.Equals(a, "--verify-dummy-target", StringComparison.OrdinalIgnoreCase)))
        {
            return RunVerifyDummyTarget(args);
        }

        // 1. --task-op MUST execute first with zero window, zero Mutex, and strict exit codes (0/21/22/23)
        if (TaskOpHandler.HasTaskOpFlag(args))
        {
            return TaskOpHandler.Execute(args, Environment.ProcessPath, new ComElevatedTaskStore());
        }

        // 1.5 --apply-update MUST execute before ApplicationConfiguration.Initialize() and SingleInstanceManager
        if (SelfUpdateApplier.HasApplyUpdateFlag(args))
        {
            return SelfUpdateApplier.ExecuteApplyUpdate(args);
        }

        // 1.6 Post-update stage cleanup runs asynchronously without blocking launch
        string? cleanupStagePath = SelfUpdateApplier.ExtractCleanupStageArg(args);
        if (!string.IsNullOrWhiteSpace(cleanupStagePath))
        {
            SelfUpdateApplier.TryScheduleCleanupStage(cleanupStagePath);
        }

        ApplicationConfiguration.Initialize();
        // Explicitly install WindowsFormsSynchronizationContext on the STA main thread BEFORE any
        // ToolStripItem/Component constructor runs (which otherwise installs base SynchronizationContext
        // via AsyncOperationManager, routing startup _uiSync.Post onto an MTA ThreadPool thread).
        if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext)
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        }

        var handoff = ElevatedHandoffArgs.Parse(args);
        bool startMinimized = false;
        bool autostartElevated = false;
        bool uninstall = false;
        bool noUac = false;
        bool elevatedHandoff = handoff.IsElevatedHandoff;
        uint handoffPid = handoff.HandoffPid;
        int selfBenchSec = 0;
        bool warmExit = false;
        string? benchOutPath = null;
        string? verifyOffscreenDir = null;
        string? testTargetOverride = null;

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
            else if (a.Equals("--warm-exit", StringComparison.OrdinalIgnoreCase))
                warmExit = true;
            else if (a.StartsWith("--out=", StringComparison.OrdinalIgnoreCase))
                benchOutPath = a["--out=".Length..];
            else if (a.StartsWith("--verify-offscreen=", StringComparison.OrdinalIgnoreCase))
                verifyOffscreenDir = a["--verify-offscreen=".Length..];
            else if (a.StartsWith("--test-target=", StringComparison.OrdinalIgnoreCase))
                testTargetOverride = a["--test-target=".Length..];
        }

        if (uninstall)
            return RunUninstall(benchOutPath, noUac);

        if (selfBenchSec > 0)
            return RunSelfBench(selfBenchSec, benchOutPath, warmExit);

        if (!string.IsNullOrWhiteSpace(verifyOffscreenDir))
            return RunOffscreenVerification(verifyOffscreenDir, testTargetOverride);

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

    internal static GovernanceSession IsolatedGovernance(SystemTelemetryEngine engine, ProcessController controller, string dir)
    {
        var recovery = new GovernanceRecoveryLedger(Path.Combine(dir, "verify-recovery.json"));
        var state = recovery.GetSnapshot();
        if (recovery.LastLoadError != null || state.Restraints.Count != 0 || state.OriginalPowerPlanGuid != null)
            throw new InvalidDataException("验证目录存在不可用或非空的恢复账本。");
        var session = new GovernanceSession(engine, controller,
            store: new GovernanceStore(Path.Combine(dir, "verify-governance.json")), ledger: recovery,
            log: new GovernanceActionLog(Path.Combine(dir, "logs", "governance-actions.jsonl")),
            power: new GovernanceSession.ReadOnlyPlans(), config: new GovernanceConfig { MasterEnabled = false });
        session.Attach();
        return session;
    }

    internal sealed record ZeroGpuAuditResult(bool Ok, string Mode, bool BrowserArgsVerified, int TotalWebViewCount, int HardwareGpuSubprocessCount);

    private static List<uint> CollectWebViewDescendantPids()
    {
        using var reader = new NtSystemSnapshotReader();
        var rows = new List<RawProcessRecord>();
        reader.ReadAllProcesses(rows, out bool complete);
        uint self = (uint)Environment.ProcessId;
        if (!complete || !rows.Any(r => r.Pid == self)) throw new InvalidOperationException("无法核验完整的进程树。");
        var children = rows.ToLookup(r => r.ParentPid);
        var seen = new HashSet<uint> { self };
        var pending = new Queue<uint>();
        pending.Enqueue(self);
        var pids = new List<uint>();
        while (pending.TryDequeue(out uint parent))
            foreach (var child in children[parent])
                if (seen.Add(child.Pid))
                {
                    if (child.Name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) pids.Add(child.Pid);
                    pending.Enqueue(child.Pid);
                }
        return pids;
    }

    private static int CountWebViewDescendants() => CollectWebViewDescendantPids().Count;

    private static unsafe string? TryReadProcessCommandLine(uint pid)
    {
        IntPtr h = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        IntPtr buf = Marshal.AllocHGlobal(8192);
        try
        {
            uint len = 8192;
            int st = NtApi.NtQueryInformationProcess(h, NativeConstants.ProcessCommandLineInformation, buf, len, out uint need);
            if ((st == NativeConstants.STATUS_INFO_LENGTH_MISMATCH || st == NativeConstants.STATUS_BUFFER_TOO_SMALL) && need > len && need <= 262_144)
            { buf = Marshal.ReAllocHGlobal(buf, (IntPtr)need); st = NtApi.NtQueryInformationProcess(h, NativeConstants.ProcessCommandLineInformation, buf, need, out _); }
            if (st != 0) return null;
            var us = *(UNICODE_STRING*)buf;
            return us.Buffer == IntPtr.Zero || us.Length == 0 ? "" : Marshal.PtrToStringUni(us.Buffer, Math.Min(us.Length / 2, 16384));
        }
        finally { Marshal.FreeHGlobal(buf); Kernel32Api.CloseHandle(h); }
    }

    internal static bool HasExactSwitchToken(string cmdLine, string flag)
    {
        for (int i = 0; (i = cmdLine.IndexOf(flag, i, StringComparison.OrdinalIgnoreCase)) >= 0; i += flag.Length)
        {
            int end = i + flag.Length;
            if ((i == 0 || char.IsWhiteSpace(cmdLine[i - 1]) || cmdLine[i - 1] == '"') &&
                (end == cmdLine.Length || char.IsWhiteSpace(cmdLine[end]) || cmdLine[end] == '"')) return true;
        }
        return false;
    }

    /// <summary>4-state Fail-Closed 0-GPU classifier: unreadable cmdline or unknown renderer fails closed.</summary>
    internal static ZeroGpuAuditResult AuditWebView2ZeroGpu(bool requireWebView = true)
    {
        var pids = CollectWebViewDescendantPids();
        if (pids.Count == 0) return new(!requireWebView, "no_webview", !requireWebView, 0, 0);
        bool sawBrowser = false, browserArgsOk = true, sawSoftGpu = false;
        int hwGpuCount = 0;
        foreach (uint pid in pids)
        {
            string? cmd = TryReadProcessCommandLine(pid);
            if (cmd == null) return new(false, "unverified_fail_closed", false, pids.Count, hwGpuCount + 1);
            if (!cmd.Contains("--type=", StringComparison.OrdinalIgnoreCase))
            {
                sawBrowser = true;
                if (!HasExactSwitchToken(cmd, "--disable-gpu") || !HasExactSwitchToken(cmd, "--disable-gpu-compositing")) browserArgsOk = false;
            }
            else if (HasExactSwitchToken(cmd, "--type=gpu-process"))
            {
                bool isSoft = cmd.Contains("swiftshader", StringComparison.OrdinalIgnoreCase) ||
                              HasExactSwitchToken(cmd, "--use-angle=warp") || HasExactSwitchToken(cmd, "--use-angle=d3d11-warp") ||
                              HasExactSwitchToken(cmd, "--use-angle=d3d11-warp-webgl") || HasExactSwitchToken(cmd, "--use-gl=disabled") || HasExactSwitchToken(cmd, "--disable-gpu");
                if (isSoft) sawSoftGpu = true; else hwGpuCount++;
            }
        }
        if (!sawBrowser) browserArgsOk = false;
        string mode = hwGpuCount > 0 ? "hardware_gpu_detected" : (sawSoftGpu ? "software_only" : "no_gpu_process");
        return new(browserArgsOk && hwGpuCount == 0, mode, browserArgsOk, pids.Count, hwGpuCount);
    }

    private static int RunSelfBench(int seconds, string? outPath, bool warmExit = false)
    {
        // Headless zero-window benchmark of L0 tray icon rendering + 1Hz native telemetry engine
        var assets = new EmbeddedAssetStore();
        var palette = DesignTokenPaletteLoader.Load(assets, "telemetry", "dark", "standard");
        using var trayRenderer = new TrayIconRenderer();
        using var engine = new SystemTelemetryEngine();

        string dirBench = Path.Combine(Path.GetTempPath(), "CoreSpec-bench-" + Guid.NewGuid().ToString("N"));
        var controller = new ProcessController(new SuspendedLedgerStore(Path.Combine(dirBench, "ledger.json")),
            new BoundedLogger(Path.Combine(dirBench, "logs")));
        var session = IsolatedGovernance(engine, controller, dirBench);
        using var governance = session.Engine;
        _ = CountWebViewDescendants();

        long warmGpuFrames = 0;
        bool warmGpuReleased = true;
        if (warmExit)
        {
            engine.SetTier1Active(true);
            engine.SetHardwareViewActive(true);
            engine.EnsureHardwareSensorsSampledNow();
            var warmSw = Stopwatch.StartNew();
            while (engine.GpuSampledFrames < 2 && warmSw.ElapsedMilliseconds < 4000) Thread.Sleep(50);
            warmGpuFrames = engine.GpuSampledFrames;
            engine.SetHardwareViewActive(false);
            engine.SetTier1Active(false);
            warmGpuReleased = engine.WaitForGpuResourcesReleasedAsync(3000).GetAwaiter().GetResult() &&
                              engine.IsGpuSamplerReleased && CountWebViewDescendants() == 0;
            Thread.Sleep(500);
        }
        bool warmExitOk = !warmExit || (warmGpuFrames > 0 && warmGpuReleased);
        // Warmup 2 ticks & all 4 tray styles so process-global GDI+ font cache and initial async refresh settle before hdlStart
        string[] styles = { "bars", "rings", "matrix", "digits" };
        engine.SampleOnce();
        foreach (string st in styles)
        {
            _ = trayRenderer.Render(engine.GetLatestRawFrame(), st, palette);
        }
        Thread.Sleep(1050);
        engine.SampleOnce();
        Thread.Sleep(1950);
        int webViewStart = CountWebViewDescendants();

        IntPtr hCur = Kernel32Api.GetCurrentProcess();
        uint gdiStart = User32Api.GetGuiResources(hCur, NativeConstants.GR_GDIOBJECTS);
        uint usrStart = User32Api.GetGuiResources(hCur, NativeConstants.GR_USEROBJECTS);
        Kernel32Api.GetProcessHandleCount(hCur, out uint hdlStart);

        var cpuSamples = new List<double>(seconds);
        var wsSamples = new List<double>(seconds);
        var msSamples = new List<double>(seconds);
        int maxWebViewCount = webViewStart;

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

        int webViewEnd = CountWebViewDescendants();
        maxWebViewCount = Math.Max(maxWebViewCount, webViewEnd);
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
            webViewStart, webViewEnd,
            maxWebViewProcessCount = maxWebViewCount,
            warmExit, warmGpuFrames, warmGpuReleased, warmExitOk,
            pass = warmExitOk &&
                   cpuSamples.Average() < 0.10 &&
                   wsSamples.Min() > 0 && wsSamples.Max() < 45.0 &&
                   ((int)gdiEnd - (int)gdiStart) <= 0 &&
                   ((int)usrEnd - (int)usrStart) <= 0 &&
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

    private static int RunVerifyDummyTarget(string[] args)
    {
        int seconds = 45;
        foreach (string a in args)
        {
            if (a.StartsWith("--seconds=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(a["--seconds=".Length..], out int s))
            {
                seconds = Math.Clamp(s, 1, 300);
            }
        }
        Thread.Sleep(seconds * 1000);
        return 0;
    }

    private sealed class OffscreenTargetProcess : IDisposable
    {
        private IntPtr _jobHandle;
        public Process? Proc { get; }
        public uint Pid { get; }
        public long CreateTime { get; }

        public OffscreenTargetProcess(string? targetOverride)
        {
            string? exePath = null;
            var args = new List<string>();
            if (!string.IsNullOrWhiteSpace(targetOverride) && File.Exists(targetOverride))
            {
                exePath = targetOverride;
                args.Add("--seconds");
                args.Add("120");
            }
            else
            {
                string sibling = Path.Combine(AppContext.BaseDirectory, "CoreSpec.TestTarget.exe");
                if (File.Exists(sibling))
                {
                    exePath = sibling;
                    args.Add("--seconds");
                    args.Add("120");
                }
                else
                {
                    exePath = Environment.ProcessPath;
                    args.Add("--verify-dummy-target");
                    args.Add("--seconds=120");
                }
            }

            if (string.IsNullOrWhiteSpace(exePath))
                throw new InvalidOperationException("Unable to locate offscreen verification target executable.");

            _jobHandle = Kernel32Api.CreateJobObjectW(IntPtr.Zero, null);
            if (_jobHandle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                limits.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                if (!Kernel32Api.SetInformationJobObject(
                    _jobHandle,
                    9, // JobObjectExtendedLimitInformation
                    ref limits,
                    (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                var psi = new ProcessStartInfo(exePath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                foreach (string a in args) psi.ArgumentList.Add(a);

                Proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start verification dummy target.");
                if (!Kernel32Api.AssignProcessToJobObject(_jobHandle, Proc.Handle))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                Pid = (uint)Proc.Id;
                if (!Kernel32Api.GetProcessTimes(Proc.Handle, out var ctFt, out _, out _, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                CreateTime = ctFt.ToInt64();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                if (Proc != null && !Proc.HasExited)
                    Proc.Kill(entireProcessTree: true);
            }
            catch
            {
            }
            Proc?.Dispose();
            if (_jobHandle != IntPtr.Zero)
            {
                Kernel32Api.CloseHandle(_jobHandle);
                _jobHandle = IntPtr.Zero;
            }
        }
    }

    private static int RunOffscreenVerification(string outDir, string? testTargetOverride = null)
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
                using var targetGuard = new OffscreenTargetProcess(testTargetOverride);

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
                    onRequestExit: () => { }, governanceEngine: verifyEngine) { Governance = governance };
                governance.Changed += consoleHost.PushGovernanceState;
                consoleHost.ConfigureOffscreenVerification(offscreenOrigin, Path.Combine(outDir, "webview2-udf"));

                void OnVerifyFrameCaptured(FullCapturedFrame f)
                {
                    syncCtx.Post(_ => consoleHost.PushLiveFrame(f), null);
                }
                void OnVerifyFastFrameCaptured(FastTelemetrySnapshot fast)
                {
                    consoleHost.PushFastFrame(fast);
                }

                engine.FrameCaptured += OnVerifyFrameCaptured;
                engine.FastFrameCaptured += OnVerifyFastFrameCaptured;
                try
                {
                engine.Start();

                await consoleHost.ShowOrActivateAsync();
                bool ready = await consoleHost.WaitUiReadyAsync(20000);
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
                string clipGpuCockpit = await consoleHost.EvaluateScriptAsync("(() => window.__coreSpecTest?.verifyZeroClipping ? window.__coreSpecTest.verifyZeroClipping() : { ok: false, error: 'missing verifyZeroClipping' })()");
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
                await Snap("09_l2_overview_cv_dark.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'dark', 'overview', 'color-vision'); document.documentElement.dataset.palette = 'telemetry'; document.documentElement.dataset.theme = 'dark'; document.documentElement.dataset.a11y = 'color-vision'; const b = document.getElementById('btnA11y'); if (b) b.setAttribute('aria-pressed', 'true'); window.dispatchEvent(new Event('resize')); })()", 600);
                await Snap("10_l2_overview_cv_light.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'light', 'overview', 'color-vision'); document.documentElement.dataset.palette = 'telemetry'; document.documentElement.dataset.theme = 'light'; document.documentElement.dataset.a11y = 'color-vision'; const b = document.getElementById('btnA11y'); if (b) b.setAttribute('aria-pressed', 'true'); window.dispatchEvent(new Event('resize')); })()", 600);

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

                await Snap("09_l2_about_dark.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'dark', 'about', 'standard'); document.documentElement.dataset.a11y = 'standard'; const b = document.getElementById('btnA11y'); if (b) b.setAttribute('aria-pressed', 'false'); const m = document.querySelector('.main-area'); const sc = document.getElementById('aboutSupportCard'); if (m && sc) m.scrollTop = Math.max(0, sc.offsetTop + sc.offsetHeight - m.clientHeight + 16); })()", 650);
                string aboutAuditDark = await consoleHost.EvaluateScriptAsync(aboutQrAuditJs);
                await Snap("09b_l2_about_gold.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('gold', 'dark', 'about', 'standard'); const m = document.querySelector('.main-area'); const sc = document.getElementById('aboutSupportCard'); if (m && sc) m.scrollTop = Math.max(0, sc.offsetTop + sc.offsetHeight - m.clientHeight + 16); })()", 550);
                string aboutAuditGold = await consoleHost.EvaluateScriptAsync(aboutQrAuditJs);
                await Snap("09c_l2_about_light.png", "(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'light', 'about', 'standard'); const m = document.querySelector('.main-area'); const sc = document.getElementById('aboutSupportCard'); if (m && sc) m.scrollTop = Math.max(0, sc.offsetTop + sc.offsetHeight - m.clientHeight + 16); })()", 550);
                string aboutAuditLight = await consoleHost.EvaluateScriptAsync(aboutQrAuditJs);
                await consoleHost.EvaluateScriptAsync("(() => { const m = document.querySelector('.main-area'); if (m) m.scrollTop = 0; })()");

                // Reset back to telemetry/dark/standard for responsive resolution checks
                await consoleHost.EvaluateScriptAsync("(() => { window.__coreSpecTest?.setThemeAndView?.('telemetry', 'dark', 'overview', 'standard'); document.documentElement.dataset.palette = 'telemetry'; document.documentElement.dataset.theme = 'dark'; document.documentElement.dataset.a11y = 'standard'; const b = document.getElementById('btnA11y'); if (b) b.setAttribute('aria-pressed', 'false'); window.dispatchEvent(new Event('resize')); })()");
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

                consoleHost.ResizeForVerification(1440, 900);
                await Task.Delay(120);
                await consoleHost.EvaluateScriptAsync("document.querySelector('#overviewHeaderModeSeg [data-header-mode=\"standard\"]')?.click()");
                await Task.Delay(250);
                await WaitTwoRafAsync();

                // Refresh sample so target process is indexed cleanly before P0 64-bit V8 end-to-end check
                var preP0Frame = engine.SampleOnce(forceProcessScan: true);
                consoleHost.PushLiveFrame(preP0Frame);
                await Task.Delay(250);
                string targetCtStr = targetGuard.CreateTime.ToString(CultureInfo.InvariantCulture);

                // Async frontend verification hooks (P0 64-bit, header stability, column drag isolation, net replay, topbar, workspace roundtrip, and v1.3 hard gates)
                var selfCheckSw = Stopwatch.StartNew();
                await consoleHost.EvaluateScriptAsync($@"(() => {{
                    const out = {{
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

                bool p0ControlOk = IsHookOk(selfChecksRaw, "p0Control64Bit") && targetGuard.Proc is { HasExited: false };
                bool zeroClippingOk =
                    IsHookOk(clip1440Std) &&
                    IsHookOk(clip1440Compact) &&
                    IsHookOk(clip1440Collapsed) &&
                    IsHookOk(clipHw) &&
                    IsHookOk(clipNet) && (clipGov == null || IsHookOk(clipGov)) &&
                    IsHookOk(clipStartup) &&
                    IsHookOk(clipSettings) &&
                    IsHookOk(clip1280) &&
                    IsHookOk(clip960);
                bool headerStabilityOk = IsHookOk(selfChecksRaw, "headerJumpZero");
                bool tablePersistenceOk = IsHookOk(selfChecksRaw, "tablePersistence");
                bool netReplayOk = IsHookOk(selfChecksRaw, "netReplay60s");
                bool samplingSwitchOk = IsHookOk(selfChecksRaw, "samplingSwitch");
                bool topbarOverflowOk = IsHookOk(selfChecksRaw, "topbarNoOverflow") && IsHookOk(topbar960);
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
                    targetGuard.Proc is { HasExited: false };

                // Query WebView2 child process count before close
                uint browserPidBeforeClose = consoleHost.CurrentBrowserPid;

                // 3. Test 3 full Open -> Suspend -> Dispose(BrowserProcessExited) -> Reopen cycles
                bool allCyclesClean = true;
                var cycleResults = new List<object>();
                for (int c = 1; c <= 3; c++)
                {
                    uint cyclePid = consoleHost.CurrentBrowserPid;
                    IntPtr browser = cyclePid == 0 ? IntPtr.Zero : Kernel32Api.OpenProcess(
                        NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION | NativeConstants.SYNCHRONIZE, false, cyclePid);
                    bool osExited;
                    try
                    {
                        await consoleHost.DisposeWebViewAsync();
                        osExited = browser != IntPtr.Zero &&
                            await Task.Run(() => Kernel32Api.WaitForSingleObject(browser, 3000)) == 0 &&
                            Kernel32Api.GetExitCodeProcess(browser, out uint code) && code != 259;
                    }
                    finally { if (browser != IntPtr.Zero) Kernel32Api.CloseHandle(browser); }
                    bool exitedZero = osExited && consoleHost.State == L2LifecycleState.Unloaded && consoleHost.CurrentBrowserPid == 0;
                    allCyclesClean &= exitedZero;
                    if (c < 3)
                    {
                        await consoleHost.ShowOrActivateAsync();
                        bool reReady = await consoleHost.WaitUiReadyAsync(15000);
                        allCyclesClean &= reReady && consoleHost.CurrentBrowserPid != 0;
                        CheckFocus($"L2_Cycle_{c}");
                        cycleResults.Add(new { cycle = c, browserPidBeforeClose = cyclePid, osExited, disposedClean = exitedZero, reopenedReady = reReady, newBrowserPid = consoleHost.CurrentBrowserPid });
                    }
                    else
                    {
                        cycleResults.Add(new { cycle = c, browserPidBeforeClose = cyclePid, osExited, disposedClean = exitedZero, reopenedReady = true, newBrowserPid = 0 });
                    }
                }

                // Verify WebView2 child count is 0 after final unload
                var finalFrame = engine.SampleOnce();
                int residualWebViewCount = CountWebViewDescendants();

                bool ruleEditorOk = IsHookOk(ruleEditorAudit ?? "");
                bool aboutSupportQrOk = IsHookOk(aboutAuditDark) && IsHookOk(aboutAuditGold) && IsHookOk(aboutAuditLight);
                bool allGatesPassed = ready && allCyclesClean && advancedControlsOk && governanceRoundtripOk && ruleEditorOk && aboutSupportQrOk &&
                    focusPreserved && zeroGpuAudit.Ok && stickyHeadersOk && IsHookOk(clipGpuCockpit) &&
                    residualWebViewCount == 0 &&
                    p0ControlOk &&
                    zeroClippingOk &&
                    headerStabilityOk &&
                    tablePersistenceOk &&
                    netReplayOk &&
                    samplingSwitchOk &&
                    topbarOverflowOk &&
                    workspaceRoundtripOk &&
                    horizontalScrollbarOk &&
                    latticeSmoothnessOk &&
                    controlStateMatrixOk;

                var report = new
                {
                    ok = allGatesPassed,
                    allCyclesClean, advancedControlsOk, governanceRoundtripOk,
                    advancedControls = new { cpuSets, cpuIds, clearOnly = cpuIds.Length == 0, io, memory, boost, trim },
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
                    zeroGpuAudit,
                    residualWebViewCount,
                    hardGates = new
                    {
                        allCyclesClean, advancedControlsOk, governanceRoundtripOk, ruleEditorOk, aboutSupportQrOk, zeroGpuOk = zeroGpuAudit.Ok, stickyHeadersOk,
                        p0ControlOk,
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
                    zeroClippingDetails = new { clip1440Std, clip1440Compact, clip1440Collapsed, clipHw, clipGpuCockpit, clipNet, clipGov, ruleEditorAudit, clipStartup, clipSettings, clip1280, clip960, aboutAuditDark, aboutAuditGold, aboutAuditLight },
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
                    engine.FrameCaptured -= OnVerifyFrameCaptured;
                    engine.FastFrameCaptured -= OnVerifyFastFrameCaptured;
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
