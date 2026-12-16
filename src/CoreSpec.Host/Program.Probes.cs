using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

internal static partial class Program
{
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

    private static List<RawProcessRecord> ReadVerificationProcesses()
    {
        using var reader = new NtSystemSnapshotReader();
        var rows = new List<RawProcessRecord>();
        reader.ReadAllProcesses(rows, out bool complete);
        if (!complete || !rows.Any(r => r.Pid == Environment.ProcessId))
            throw new InvalidOperationException("无法核验完整的进程树。");
        return rows;
    }

    internal static HashSet<(uint Pid, long Created)> IdentifyWebViews(IEnumerable<RawProcessRecord> rows,
        uint self, IReadOnlySet<(uint Pid, long Created)>? closing = null)
    {
        var children = rows.ToLookup(r => r.ParentPid);
        var seen = new HashSet<uint> { self };
        var pending = new Queue<uint>();
        pending.Enqueue(self);
        var identities = new HashSet<(uint, long)>();
        // The renderer's parent may already have exited. Retain ownership
        // across that break in the tree, never across PID reuse.
        if (closing != null)
        {
            foreach (var row in rows)
            {
                if (!closing.Contains((row.Pid, row.CreateTime)) || !seen.Add(row.Pid)) continue;
                identities.Add((row.Pid, row.CreateTime));
                pending.Enqueue(row.Pid);
            }
        }
        while (pending.TryDequeue(out uint parent))
            foreach (var child in children[parent])
                if (seen.Add(child.Pid))
                {
                    if (child.Name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        if (child.CreateTime <= 0) throw new InvalidOperationException("无法核实浏览器进程的创建时间。");
                        identities.Add((child.Pid, child.CreateTime));
                    }
                    pending.Enqueue(child.Pid);
                }
        return identities;
    }

    private static HashSet<(uint Pid, long Created)> CaptureWebViews(uint expectedRoot = 0) =>
        RequireRoot(IdentifyWebViews(ReadVerificationProcesses(), (uint)Environment.ProcessId), expectedRoot);

    private static HashSet<(uint Pid, long Created)> RequireRoot(HashSet<(uint Pid, long Created)> tree, uint root)
    {
        if (root != 0 && !tree.Any(row => row.Pid == root))
            throw new InvalidOperationException("无法核实本次主控台的浏览器进程。");
        return tree;
    }

    private static async Task<int> WaitForWebViewsAsync(HashSet<(uint Pid, long Created)> closing)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var remaining = IdentifyWebViews(ReadVerificationProcesses(), (uint)Environment.ProcessId, closing);
            if (remaining.Count == 0 || clock.ElapsedMilliseconds >= 3000) return remaining.Count;
            await Task.Delay(60);
        }
    }

    private static int CountWebViewDescendants() => CaptureWebViews().Count;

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
        var pids = CaptureWebViews().Select(row => row.Pid).ToArray();
        if (pids.Length == 0) return new(!requireWebView, "no_webview", !requireWebView, 0, 0);
        bool sawBrowser = false, browserArgsOk = true, sawSoftGpu = false;
        int hwGpuCount = 0;
        foreach (uint pid in pids)
        {
            string? cmd = TryReadProcessCommandLine(pid);
            if (cmd == null) return new(false, "unverified_fail_closed", false, pids.Length, hwGpuCount + 1);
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
        return new(browserArgsOk && hwGpuCount == 0, mode, browserArgsOk, pids.Length, hwGpuCount);
    }

    private static int RunSelfBench(int seconds, string? outPath, bool warmExit = false)
    {
        // Headless zero-window benchmark of L0 tray icon rendering + 1Hz native telemetry engine
        var assets = new EmbeddedAssetStore();
        var palette = DesignTokenPaletteLoader.Load(assets, "telemetry", "dark", "standard");
        using var trayRenderer = new TrayIconRenderer();
        using var engine = new SystemTelemetryEngine(_nvml.Open);

        string dirBench = Path.Combine(Path.GetTempPath(), "CoreSpec-bench-" + Guid.NewGuid().ToString("N"));
        var controller = new ProcessController(new SuspendedLedgerStore(Path.Combine(dirBench, "ledger.json")),
            new BoundedLogger(Path.Combine(dirBench, "logs")), engine.GetOwnedProcessIds);
        var session = IsolatedGovernance(engine, controller, dirBench);
        using var governance = session.Engine;
        _ = CountWebViewDescendants();

        long warmGpuFrames = 0;
        int adapters = 0, pciBoundSensors = 0;
        double activeHostPrivateWsMb = 0;
        bool warmGpuReleased = true;
        if (warmExit)
        {
            engine.SetTier1Active(true);
            engine.SetHardwareViewActive(true);
            engine.EnsureHardwareSensorsSampledNow();
            var warmSw = Stopwatch.StartNew();
            while (engine.GpuSampledFrames < 2 && warmSw.ElapsedMilliseconds < 4000) Thread.Sleep(50);
            warmGpuFrames = engine.GpuSampledFrames;
            var gpu = engine.LatestGpu;
            adapters = gpu.Devices.Count;
            pciBoundSensors = gpu.Devices.Count(d => d.Sensors is { Source: "nvml", PciBound: true });
            var mem = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
            if (Kernel32Api.K32GetProcessMemoryInfo(Kernel32Api.GetCurrentProcess(), ref mem, mem.cb))
                activeHostPrivateWsMb = Math.Round(mem.PrivateWorkingSetSize / 1048576d, 2);
            engine.SetHardwareViewActive(false);
            engine.SetTier1Active(false);
            warmGpuReleased = engine.WaitForGpuResourcesReleasedAsync(3000).GetAwaiter().GetResult() &&
                              engine.IsGpuSamplerReleased && _nvml.Exited && CountWebViewDescendants() == 0;
            Thread.Sleep(500);
        }
        bool warmExitOk = !warmExit || (warmGpuFrames > 0 && warmGpuReleased && _nvml.Mode != "worker-failed");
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

        var finalMemory = new PROCESS_MEMORY_COUNTERS_EX2 { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>() };
        Kernel32Api.K32GetProcessMemoryInfo(hCur, ref finalMemory, finalMemory.cb);
        var report = new
        {
            seconds,
            logicalCores = engine.Topology.LogicalCoreCount,
            finalPrivateCommitMb = Math.Round(finalMemory.PrivateUsage / 1048576d, 2),
            gpu = new { adapters, pciBoundSensors, activeHostPrivateWsMb, _nvml.Mode, _nvml.Replies,
                _nvml.SensorCount, _nvml.PeakWorkerPrivateWsMb, _nvml.Exited },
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
        if (args.Contains("--wait-owner", StringComparer.Ordinal))
        {
            if (!Console.IsInputRedirected) return 2;
            var owner = Task.Run(Console.OpenStandardInput().ReadByte);
            if (!owner.Wait(5000) || owner.Result != 1) return 2;
        }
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

}
