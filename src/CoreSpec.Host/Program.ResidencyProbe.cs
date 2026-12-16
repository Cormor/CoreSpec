using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Microsoft.Web.WebView2.WinForms;

namespace CoreSpec.Host;

internal static partial class Program
{
    // Exercise the normal console lifecycle without the screenshots, synthetic
    // process controls, CDP traffic or report objects of the full verification.
    private static int RunResidencyProbe(DiagnosticRun run)
    {
        string dir = Path.GetFullPath(run.Directory!);
        Directory.CreateDirectory(dir);
        using var context = new ApplicationContext();
        var ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        int exitCode = 4;
        ui.Post(async _ =>
        {
            try
            {
                var report = await ExerciseConsoleAsync(dir, run);
                await File.WriteAllTextAsync(Path.Combine(dir, "residency-report.json"),
                    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                exitCode = 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(dir, "residency-error.txt"), ex.ToString(), new UTF8Encoding(false));
            }
            finally { context.ExitThread(); }
        }, null);
        Application.Run(context);
        return exitCode;
    }

    private static async Task<object> ExerciseConsoleAsync(string dir, DiagnosticRun run)
    {
        int cycles = run.Cycles, interval = run.IntervalMs, consoleSeconds = run.ConsoleSeconds;
        int seconds = run.IdleSeconds > 0 ? run.IdleSeconds : 65;
        IntPtr foreground = User32Api.GetForegroundWindow();
        var log = new BoundedLogger(Path.Combine(dir, "logs"));
        var settings = new SettingsStore(Path.Combine(dir, "verify-settings.json"));
        var prefs = new AppSettings { SampleIntervalMs = interval };
        if (run.ObserveTrayRelease)
        {
            prefs.L2IdleDisposeSec = -1;
            prefs.Palette = "gold";
            prefs.TrayStyle = "matrix";
            prefs.OverviewHeaderMode = "standard";
            prefs.HardwareGpuAccel = true;
            prefs.NetTraceMode = "always_on";
        }
        else if (!run.ObserveDefaultClose) prefs.L2IdleDisposeSec = 0;
        settings.Save(prefs);
        using var engine = new SystemTelemetryEngine(_nvml.Open);
        TelemetryPreferences.Apply(engine, prefs);
        var control = new ProcessController(new SuspendedLedgerStore(Path.Combine(dir, "verify-ledger.json")), log, engine.GetOwnedProcessIds);
        var governance = IsolatedGovernance(engine, control, dir);
        using var disabledEngine = governance.Engine;
        var console = new MainConsoleHost(engine, control, new StartupManager(), new ServiceManager(),
            new AutoStartManager("CoreSpec_Verify_Unused"), settings, new EmbeddedAssetStore(), log, _ => { },
            () => { }, governanceEngine: disabledEngine) { Governance = governance };
        var screen = SystemInformation.VirtualScreen;
        console.ConfigureOffscreenVerification(new Point(screen.Right + 320, screen.Top + 120), Path.Combine(dir, "webview2-udf"));
        engine.FrameCaptured += console.PushLiveFrame;
        engine.FastFrameCaptured += console.PushFastFrame;
        var timings = new List<object>(cycles);
        object? consoleReadings = null;
        object? trayRelease = null;
        object? warmCycle = null;
        long? warmResumeMs = null;
        try
        {
            engine.Start();
            for (int n = 1; n <= cycles; n++)
            {
                var watch = Stopwatch.StartNew();
                await console.ShowOrActivateAsync();
                if (!await console.WaitUiReadyAsync(15000) || console.CurrentBrowserPid == 0)
                    throw new InvalidOperationException("控制台未就绪");
                long readyMs = watch.ElapsedMilliseconds;
                if (await console.EvaluateScriptAsync(
                        "['__installCoreSpecChecks','__coreSpecTest','__corespecVerify','__coreSpecLiveStats'].every(key => !(key in window))") != "true")
                    throw new InvalidOperationException("非自检的主控台暴露了验收接口。");
                if (consoleSeconds > 0 && n == 1) console.ResizeForVerification(1440, 900);
                await Task.Delay(2500);
                if (consoleSeconds > 0 && n == 1)
                {
                    var viewport = await console.EvaluateScriptAsync("({width:innerWidth,height:innerHeight,dpr:devicePixelRatio,hidden:document.hidden})");
                    var live = await ObserveConsoleAsync(engine, consoleSeconds);
                    await console.EvaluateScriptAsync("document.getElementById('btnFreeze').click()");
                    await Task.Delay(1200);
                    if (!engine.IsPaused) throw new InvalidOperationException("暂停状态未同步");
                    var paused = await ObserveConsoleAsync(engine, consoleSeconds);
                    await console.EvaluateScriptAsync("document.getElementById('btnFreeze').click()");
                    await Task.Delay(1200);
                    if (engine.IsPaused) throw new InvalidOperationException("恢复状态未同步");
                    consoleReadings = new { viewport, interval, live, paused };
                }
                if (foreground != User32Api.GetForegroundWindow()) throw new InvalidOperationException("前台窗口发生变化");
                if (run.ObserveTrayRelease)
                    trayRelease = await ExerciseTrayReleaseAsync(console, engine, settings, foreground);
                else if (run.ObserveDefaultClose && n == 1)
                {
                    uint browser = console.CurrentBrowserPid;
                    bool paused = engine.IsPaused;
                    await CloseToTrayAsync(console);
                    var initial = ReadRendererState(console, expectSuspended: true);
                    await Task.Delay(1000);
                    var retained = ReadRendererState(console, expectSuspended: true);
                    watch.Restart();
                    await console.ShowOrActivateAsync();
                    var awake = ReadRendererState(console, expectSuspended: false);
                    if (console.CurrentBrowserPid != browser || console.State != L2LifecycleState.Active ||
                        engine.IsPaused != paused || !engine.IsTier1OrFlyoutActive ||
                        !await WaitForPageAsync(console, "!document.hidden && !!document.getElementById('appShell')"))
                        throw new InvalidOperationException("宽限期内未恢复原主控台");
                    warmResumeMs = watch.ElapsedMilliseconds;
                    warmCycle = new { initial, retained, awake };
                }
                var closing = CaptureWebViews(console.CurrentBrowserPid);
                int tracked = closing.Count;
                watch.Restart();
                long? suspendedMs = null;
                RendererState? beforeUnload = null;
                if (run.ObserveDefaultClose)
                {
                    await CloseToTrayAsync(console);
                    suspendedMs = watch.ElapsedMilliseconds;
                    if (engine.IsTier1OrFlyoutActive) throw new InvalidOperationException("挂起后仍按主窗采样");
                    int graceMs = prefs.L2IdleDisposeSec * 1000;
                    await Task.Delay(Math.Max(0, graceMs - 1500));
                    beforeUnload = ReadRendererState(console, expectSuspended: true);
                    await WaitForStateAsync(console, L2LifecycleState.Unloaded, 11500);
                    if (watch.ElapsedMilliseconds < graceMs - 250)
                        throw new InvalidOperationException("早于默认保留时间卸载");
                }
                else if (run.ObserveTrayRelease)
                {
                    await CloseToTrayAsync(console);
                    suspendedMs = watch.ElapsedMilliseconds;
                    beforeUnload = ReadRendererState(console, expectSuspended: true);
                    await ClickReleaseItemAsync(console);
                }
                else await console.SuspendToTrayAsync();
                long closeMs = watch.ElapsedMilliseconds;
                int remaining = await WaitForWebViewsAsync(closing);
                if (console.State != L2LifecycleState.Unloaded || tracked == 0 || remaining != 0)
                    throw new InvalidOperationException("主控台未完整卸载");
                timings.Add(new { cycle = n, readyMs, suspendedMs, beforeUnload, closeMs, tracked, remaining });
            }
            var idle = await ObserveUnloadedHostAsync(engine, seconds);
            if (engine.IsTier1OrFlyoutActive || CountWebViewDescendants() != 0 || foreground != User32Api.GetForegroundWindow())
                throw new InvalidOperationException("未保持卸载状态或前台窗口发生变化");
            return new { ok = true, prefs.L2IdleDisposeSec, warmResumeMs, warmCycle, timings, consoleReadings, trayRelease, unloadedHost = idle };
        }
        finally
        {
            engine.FrameCaptured -= console.PushLiveFrame;
            engine.FastFrameCaptured -= console.PushFastFrame;
            await console.DisposeWebViewAsync();
        }
    }

    private sealed record RendererState(bool? PageHidden, bool? RequestAccepted, bool IsSuspended, string? MemoryTarget);

    // The DOM visibility notification can arrive after the native Resume.
    private static async Task<bool> WaitForPageAsync(MainConsoleHost host, string predicate)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            if (await host.EvaluateScriptAsync(predicate) == "true") return true;
            await Task.Delay(50);
        }
        return false;
    }

    // The host window can be hidden even though its renderer is still awake.
    // Never execute script or navigate to inspect a sleeping page: that can wake it.
    private static RendererState ReadRendererState(MainConsoleHost host, bool expectSuspended)
    {
        var page = host.SuspendedPage;
        var core = host.WindowForm?.Controls.OfType<WebView2>().SingleOrDefault()?.CoreWebView2
            ?? throw new InvalidOperationException("没有可检查的 WebView2 主控台");
        string? target = null;
        try { target = core.MemoryUsageTargetLevel.ToString(); }
        catch (NotImplementedException) { } // Optional on older runtimes.
        var sample = new RendererState(page?.PageHidden, page?.SuspendAccepted, core.IsSuspended, target);
        if (sample.IsSuspended != expectSuspended ||
            (expectSuspended && (sample.PageHidden != true || sample.RequestAccepted != true)))
            throw new InvalidOperationException($"WebView2 未进入预期{(expectSuspended ? "挂起" : "恢复")}状态：{sample}");
        return sample;
    }

    private static Task CloseToTrayAsync(MainConsoleHost console)
    {
        console.WindowForm!.Close();
        return WaitForStateAsync(console, L2LifecycleState.Suspended, 5000);
    }

    private static async Task WaitForStateAsync(MainConsoleHost console, L2LifecycleState state, int timeoutMs)
    {
        long end = Environment.TickCount64 + timeoutMs;
        while (console.State != state && Environment.TickCount64 < end) await Task.Delay(25);
        if (console.State != state) throw new TimeoutException($"窗口未进入 {state}，实际为 {console.State}");
    }

    private static async Task<object> ObserveConsoleAsync(SystemTelemetryEngine engine, int seconds)
    {
        uint pid = (uint)Environment.ProcessId;
        var start = ReadVerificationProcesses();
        long allocation = GC.GetTotalAllocatedBytes(false);
        var watch = Stopwatch.StartNew();
        int fullFrames = 0, fastFrames = 0;
        void CountFull(FullCapturedFrame _) => Interlocked.Increment(ref fullFrames);
        void CountFast(FastTelemetrySnapshot _) => Interlocked.Increment(ref fastFrames);
        engine.FrameCaptured += CountFull;
        engine.FastFrameCaptured += CountFast;
        try { await Task.Delay(TimeSpan.FromSeconds(seconds)); }
        finally
        {
            engine.FrameCaptured -= CountFull;
            engine.FastFrameCaptured -= CountFast;
        }
        var end = ReadVerificationProcesses();
        watch.Stop();
        var allocated = GC.GetTotalAllocatedBytes(false) - allocation;
        var members = IdentifyWebViews(start, pid);
        bool sameTree = members.Count != 0 && members.SetEquals(IdentifyWebViews(end, pid));
        var first = start.Where(r => r.Pid == pid || members.Contains((r.Pid, r.CreateTime)))
            .ToDictionary(r => (r.Pid, r.CreateTime));
        long hostTime = 0, browserTime = 0, hostWs = 0, browserWs = 0;
        foreach (var row in end)
        {
            if (!first.TryGetValue((row.Pid, row.CreateTime), out var old)) continue;
            long elapsed = (row.UserTime - old.UserTime) + (row.KernelTime - old.KernelTime);
            if (row.Pid == pid) { hostTime = elapsed; hostWs = row.WorkingSetPrivateBytes; }
            else { browserTime += elapsed; browserWs += row.WorkingSetPrivateBytes; }
        }
        double Cpu(long ticks) => Math.Round(100.0 * ticks / (watch.Elapsed.Ticks * (double)engine.Topology.LogicalCoreCount), 4);
        return new
        {
            sameTree, processes = members.Count, elapsedMs = watch.ElapsedMilliseconds,
            fullFrames, fastFrames, hostAllocationMb = Math.Round(allocated / 1048576d, 2),
            hostCpuPct = Cpu(hostTime), webCpuPct = Cpu(browserTime), totalCpuPct = Cpu(hostTime + browserTime),
            hostPrivateWsMb = Math.Round(hostWs / 1048576d, 2), webPrivateWsMb = Math.Round(browserWs / 1048576d, 2)
        };
    }

    private static async Task<object> ObserveUnloadedHostAsync(SystemTelemetryEngine engine, int seconds)
    {
        // Observe existing Tier-0 frames, never drive the engine, GC or working set from the probe.
        var samples = new List<(long Ms, double Ws)>(seconds + 2);
        using var host = Process.GetCurrentProcess();
        var checkpoints = new List<object>();
        long allocationStart = GC.GetTotalAllocatedBytes(precise: false);
        var cpuStart = host.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        int[] marks = { 2, 5, 10, 20, 25, 35, 60, 65, 120, 180, 300 };
        int next = 0;
        double? finalPrivateCommitMb = null;
        object ReadCheckpoint(long elapsedMs)
        {
            var gc = GC.GetGCMemoryInfo();
            var counters = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
            finalPrivateCommitMb = null;
            if (Kernel32Api.K32GetProcessMemoryInfo(Kernel32Api.GetCurrentProcess(), ref counters, counters.cb))
                finalPrivateCommitMb = Math.Round(counters.PrivateUsage / 1048576d, 2);
            return new
            {
                elapsedMs,
                privateCommitMb = finalPrivateCommitMb,
                lastGcCommittedMb = Math.Round(gc.TotalCommittedBytes / 1048576d, 2),
                lastGcHeapMb = Math.Round(gc.HeapSizeBytes / 1048576d, 2),
                lastGcFragmentedMb = Math.Round(gc.FragmentedBytes / 1048576d, 2),
                allocatedMb = Math.Round((GC.GetTotalAllocatedBytes(false) - allocationStart) / 1048576d, 2),
                fullCollections = GC.CollectionCount(2)
            };
        }
        checkpoints.Add(ReadCheckpoint(0));
        void Observe(FullCapturedFrame frame)
        {
            lock (samples)
            {
                if (!clock.IsRunning) return;
                long elapsedMs = clock.ElapsedMilliseconds;
                samples.Add((elapsedMs, frame.Self.HostPrivateWsMb));
                if (next < marks.Length && elapsedMs >= marks[next] * 1000)
                {
                    checkpoints.Add(ReadCheckpoint(elapsedMs));
                    next++;
                }
            }
        }
        engine.FrameCaptured += Observe;
        try { await Task.Delay(seconds * 1000); }
        finally { engine.FrameCaptured -= Observe; }
        clock.Stop();
        host.Refresh();
        var cpu = host.TotalProcessorTime - cpuStart;
        (long Ms, double Ws)[] records;
        lock (samples)
        {
            records = samples.ToArray();
            checkpoints.Add(ReadCheckpoint(clock.ElapsedMilliseconds));
        }
        var steady = records.Where(s => s.Ms >= clock.ElapsedMilliseconds - 10000).ToArray();
        if (steady.Length == 0 || records.Any(s => s.Ws <= 0 || !double.IsFinite(s.Ws)))
            throw new InvalidOperationException("常驻观测出现无效工作集读数或最后 10 秒缺测。");
        return new
        {
            elapsedMs = clock.ElapsedMilliseconds,
            frames = records.Length,
            avgCpuPct = Math.Round(100 * cpu.TotalMilliseconds / clock.Elapsed.TotalMilliseconds /
                Math.Max(1, engine.Topology.LogicalCoreCount), 4),
            avgPrivateWsMb = Math.Round(records.Average(s => s.Ws), 2),
            last10sPrivateWsMb = Math.Round(steady.Average(s => s.Ws), 2),
            finalPrivateCommitMb = finalPrivateCommitMb ?? Math.Round(host.PrivateMemorySize64 / 1048576d, 2),
            managedHeapMb = Math.Round(GC.GetTotalMemory(false) / 1048576d, 2),
            checkpoints,
            samples = records.Select(s => new { elapsedMs = s.Ms, privateWsMb = s.Ws })
        };
    }
}
