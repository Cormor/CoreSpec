using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

internal static partial class Program
{
    private static NvmlSession _nvml = null!;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains(NvmlSession.Argument, StringComparer.Ordinal))
            return args.Length == 1 ? NvmlSession.Run() : 2;

        // 0. Pure zero-window/zero-focus built-in dummy target for single-file --verify-offscreen
        if (args.Any(a => string.Equals(a, "--verify-dummy-target", StringComparison.OrdinalIgnoreCase)))
        {
            return RunVerifyDummyTarget(args);
        }

        // Diagnostics are disjoint from real startup, installation and system actions.
        if (args.Length != 0 && DiagnosticRun.Requested(args))
        {
            var run = DiagnosticRun.Parse(args);
            if (run == null || !NvmlSession.IsStandardProcess()) return 2;
            _nvml = new NvmlSession(measure: run.BenchSeconds > 0);
            InitializeWindowsForms();
            if (run.BenchSeconds > 0) return RunSelfBench(run.BenchSeconds, run.Output, run.WarmExit);
            return run.Cycles > 0
                ? RunResidencyProbe(run)
                : RunOffscreenVerification(run.Directory!, run.IdleSeconds);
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

        _nvml = new NvmlSession();

        // 1.6 Post-update stage cleanup runs asynchronously without blocking launch
        string? cleanupStagePath = SelfUpdateApplier.ExtractCleanupStageArg(args);
        if (!string.IsNullOrWhiteSpace(cleanupStagePath))
        {
            SelfUpdateApplier.TryScheduleCleanupStage(cleanupStagePath);
        }

        InitializeWindowsForms();

        var handoff = ElevatedHandoffArgs.Parse(args);
        bool startMinimized = false;
        bool autostartElevated = false;
        bool uninstall = false;
        bool noUac = false;
        bool elevatedHandoff = handoff.IsElevatedHandoff;
        uint handoffPid = handoff.HandoffPid;
        string? uninstallReport = null;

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
            else if (a.StartsWith("--out=", StringComparison.OrdinalIgnoreCase))
                uninstallReport = a["--out=".Length..];
        }

        if (uninstall)
            return RunUninstall(uninstallReport, noUac);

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

        var engine = new SystemTelemetryEngine(_nvml.Open);
        var processCtrl = new ProcessController(ledger, logger, engine.GetOwnedProcessIds);

        // Apply self hard affinity BEFORE engine.Start() so the initial synchronous SampleOnce()
        // captures the real pinned affinity mask rather than a transient pre-pin full mask.
        var schedulerSettings = settingsStore.Load();
        var schedulerPolicy = new SelfSchedulerPolicy(engine.Topology, schedulerSettings.PreferEfficiencyCores, logger);
        schedulerPolicy.ApplyInitialSelfPolicy();
        _nvml.SetChildAffinityApplier(schedulerPolicy.ApplyToNewChildHandle);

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

        TrayApplicationContext ctx;
        try
        {
            ctx = new TrayApplicationContext(
                engine, processCtrl, startupMgr, serviceMgr, autoStart,
                settingsStore, assets, logger, primaryGuard, effectiveStartMinimized,
                initialView, initialSortBy, initialSortDesc,
                handoffSnapshot, takeoverSnapshot, autoElevateDeclined,
                governanceEngine: null,
                registerChildCpuSetsProvider: null,
                registerChildAffinityApplier: _nvml.SetChildAffinityApplier,
                preInitializedSchedulerPolicy: schedulerPolicy);
        }
        catch
        {
            schedulerPolicy.Dispose();
            throw;
        }
        using (ctx)
        {
            Application.Run(ctx);
        }
        return 0;
    }

    private static void InitializeWindowsForms()
    {
        ApplicationConfiguration.Initialize();
        // Explicitly install WindowsFormsSynchronizationContext on the STA main thread BEFORE any
        // ToolStripItem/Component constructor runs (which otherwise installs base SynchronizationContext
        // via AsyncOperationManager, routing startup _uiSync.Post onto an MTA ThreadPool thread).
        if (SynchronizationContext.Current is not WindowsFormsSynchronizationContext)
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        }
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
}
