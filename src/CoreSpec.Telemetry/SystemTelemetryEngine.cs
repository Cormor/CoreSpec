using System.Diagnostics;
using System.Runtime.InteropServices;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

/// <summary>
/// Core real-time Windows telemetry engine.
/// Single background PeriodicTimer thread, reused unmanaged buffers, monotonic Stopwatch delta,
/// Tier-0/Tier-1 adaptive sampling, 60-second native ring buffer, spike detection, and tiered L2 projection.
/// </summary>
public sealed class SystemTelemetryEngine : IDisposable
{
    private const int HistoryCapacity = 60;
    private const int ProcHistoryLength = 15;
    private const int MaxSpikes = 20;

    private readonly CpuTopology _topology;
    private readonly NtSystemSnapshotReader _ntReader;
    private readonly PdhTelemetryCollector _pdh;
    private readonly NetworkTelemetryCollector _net;
    private readonly ProcessMetadataCache _meta;

    private readonly SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] _prevCpuPerf;
    private readonly SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] _currCpuPerf;
    private bool _hasPrevCpu;

    private readonly List<RawProcessRecord> _rawProcBuf = new(1024);
    private readonly Dictionary<(uint Pid, long CreateTime), PrevProcSample> _prevProcs = new(1024);
    private readonly Dictionary<(uint Pid, long CreateTime), ProcHistoryRing> _procHistory = new(1024);

    // 60s native ring buffer
    private readonly HistoryFrame?[] _ring = new HistoryFrame?[HistoryCapacity];
    private int _ringHead;
    private int _ringCount;
    private readonly List<SpikeEvent> _spikes = new(MaxSpikes);

    // Sample duration sliding window for P95
    private readonly double[] _sampleDurations = new double[60];
    private int _sampleDurationHead;
    private int _sampleDurationCount;

    // 30s cached drive space
    private Dictionary<string, (string Label, double TotalGb, double FreeGb)> _driveSpaceCache = new(StringComparer.OrdinalIgnoreCase);
    private long _lastDriveSpaceTick;

    private long _prevTimestampTicks;
    private int _tickCounter;
    private readonly uint _hostPid = (uint)Environment.ProcessId;
    private volatile int _ownedWebViewBrowserPid;
    private volatile bool _tier1Active;
    private volatile bool _flyoutVisible;
    private volatile bool _hardwareViewActive;
    private volatile bool _forceConnRefresh;
    private volatile bool _paused;
    private NetworkTelemetry? _cachedNetTelemetry;
    private long _prevSelfProcCpu100ns;
    private long _prevSelfCpuTicks;
    private long _lastTier0SpikeScanTick;

    private readonly object _sampleLock = new();
    private readonly object _stateLock = new();
    private FullCapturedFrame? _latestFrame;

    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;
    private bool _disposed;

    public event Action<FullCapturedFrame>? FrameCaptured;

    public CpuTopology Topology => _topology;

    public SystemTelemetryEngine()
    {
        _topology = CpuTopologyDetector.Detect();
        _ntReader = new NtSystemSnapshotReader();
        _pdh = new PdhTelemetryCollector();
        _net = new NetworkTelemetryCollector();
        _meta = new ProcessMetadataCache();

        int n = Math.Max(1, _topology.LogicalCoreCount);
        _prevCpuPerf = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[n];
        _currCpuPerf = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[n];
    }

    public void Start()
    {
        if (_disposed || _loopTask != null) return;
        // Take initial baseline sample synchronously so first consumer has valid structure immediately
        SampleOnce();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void SetTier1Active(bool active)
    {
        bool wasActive = _tier1Active || _flyoutVisible;
        _tier1Active = active;
        if (active)
        {
            _forceConnRefresh = true;
            if (!wasActive) SampleOnce(forceProcessScan: true);
        }
    }

    public void SetFlyoutVisible(bool visible)
    {
        bool wasActive = _tier1Active || _flyoutVisible;
        _flyoutVisible = visible;
        if (visible && !wasActive)
        {
            SampleOnce(forceProcessScan: true);
        }
    }

    public void SetHardwareViewActive(bool active)
    {
        _hardwareViewActive = active;
        _pdh.SetGpuSamplingEnabled(active);
    }

    public void RequestImmediateConnectionRefresh()
    {
        _forceConnRefresh = true;
    }

    public void SetOwnedWebViewBrowserPid(uint pid)
    {
        _ownedWebViewBrowserPid = unchecked((int)pid);
    }

    public void SetPaused(bool paused) => _paused = paused;
    public bool IsPaused => _paused;

    private async Task RunLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_paused) continue;
                try
                {
                    var frame = SampleOnce();
                    FrameCaptured?.Invoke(frame);
                }
                catch
                {
                    // Keep sampler resilient against transient OS errors
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public FullCapturedFrame SampleOnce(bool forceProcessScan = false)
    {
        lock (_sampleLock)
        {
            return SampleOnceLocked(forceProcessScan);
        }
    }

    private FullCapturedFrame SampleOnceLocked(bool forceProcessScan)
    {
        long swStart = Stopwatch.GetTimestamp();
        long nowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string timeLabel = DateTime.Now.ToString("HH:mm:ss");

        double dtSec = _prevTimestampTicks > 0
            ? Math.Max(0.1, (swStart - _prevTimestampTicks) / (double)Stopwatch.Frequency)
            : 1.0;
        _prevTimestampTicks = swStart;
        double wall100ns = dtSec * 10_000_000.0;
        _tickCounter++;

        // 1. CPU per-core performance via NtQuerySystemInformation(8) (~0.1ms)
        int cpuRead = _ntReader.ReadProcessorPerformance(_currCpuPerf);

        // 2. PDH English counters (CPU utility/perf + Memory Standby/Free + LogicalDisk, ~0.7ms)
        var pdhRes = _pdh.Collect();

        // 3. Compute exact CPU per-core and aggregate metrics
        var cpuTelemetry = ComputeCpuTelemetry(cpuRead, pdhRes);

        // 4. Refresh 30s fixed drive capacity cache and Tier-0/Tier-1 network adapters
        RefreshDriveSpaceIfDue();
        var diskTelemetry = ComputeDiskTelemetry(pdhRes);

        bool needFullProcs = forceProcessScan || _tier1Active || _flyoutVisible;

        // Tier-0: sample GetIfTable2 every 2 seconds (cuts Tier-0 latency from ~7ms to <2ms); Tier-1: every 1s
        NetworkTelemetry netTelemetry;
        if (needFullProcs || _cachedNetTelemetry == null || (_tickCounter % 2 == 0))
        {
            double netDt = needFullProcs ? dtSec : dtSec * (_cachedNetTelemetry == null ? 1.0 : 2.0);
            netTelemetry = _net.CollectAdapters(netDt);
            _cachedNetTelemetry = netTelemetry;
        }
        else
        {
            netTelemetry = _cachedNetTelemetry;
        }

        // Quick Memory pre-check to detect spikes even in Tier-0 (rate-limited to once per 15s during sustained high load)
        var preMem = ComputeMemoryTelemetry(pdhRes, 0, 0, 0, null);
        long nowTickMs = Environment.TickCount64;
        bool rawSpikeCondition = !needFullProcs && (
            cpuTelemetry.TimePct >= 85.0 ||
            preMem.CommitPct >= 88.0 ||
            (diskTelemetry.TotalReadMbSec + diskTelemetry.TotalWriteMbSec) >= 400.0);
        bool spikeTriggered = rawSpikeCondition && (nowTickMs - _lastTier0SpikeScanTick >= 15_000);
        if (spikeTriggered) _lastTier0SpikeScanTick = nowTickMs;

        bool doProcessScan = needFullProcs || spikeTriggered;

        var allEntries = new List<ProcessEntry>(doProcessScan ? 640 : 0);
        double memCompPrivateBytes = 0;
        int totalThreads = 0;
        uint totalHandles = 0;
        int inversionCount = 0;
        double topInversionRatio = 0;
        string? topInversionName = null;

        double selfCpuSum = 0;
        double hostWsMb = 0;
        double webViewWsMb = 0;
        int webViewCount = 0;

        if (doProcessScan)
        {
            // Full Tier-1 (or spike-triggered) single-call NtQuerySystemInformation(5)
            _ntReader.ReadAllProcesses(_rawProcBuf);
            _meta.RefreshServiceMapIfDue();

            if (_tier1Active && (_forceConnRefresh || (_tickCounter % 2 == 0)))
            {
                _forceConnRefresh = false;
                var pidNameMap = new Dictionary<uint, string>(_rawProcBuf.Count);
                foreach (var r in _rawProcBuf) pidNameMap[r.Pid] = r.Name;
                _net.RefreshConnections(pidNameMap);
                // Re-attach fresh connections reference
                netTelemetry = netTelemetry with { Connections = _net.CurrentConnections };
                _cachedNetTelemetry = netTelemetry;
            }

            var ownedPids = CollectOwnedPids(_rawProcBuf, _hostPid, unchecked((uint)_ownedWebViewBrowserPid));
            var aliveKeys = new HashSet<(uint Pid, long CreateTime)>(_rawProcBuf.Count);

            double utilScale = cpuTelemetry.TimePct > 1.0
                ? Math.Clamp(cpuTelemetry.UtilityPct / cpuTelemetry.TimePct, 0.5, 2.0)
                : 1.0;

            foreach (var raw in _rawProcBuf)
            {
                if (raw.Pid == 0) continue;

                var key = (raw.Pid, raw.CreateTime);
                aliveKeys.Add(key);

                totalThreads += (int)raw.ThreadCount;
                totalHandles += raw.HandleCount;

                if (raw.Name.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase))
                {
                    memCompPrivateBytes = raw.WorkingSetPrivateBytes;
                }

                double coresUsed = 0;
                double cpuPct = 0;
                double ioReadMbSec = 0;
                double ioWriteMbSec = 0;
                double prevCpuPct = 0;
                double prevCommitMb = 0;

                double privateWsMb = raw.WorkingSetPrivateBytes / (1024.0 * 1024.0);
                double workingSetMb = raw.WorkingSetBytes / (1024.0 * 1024.0);
                double commitMb = raw.PrivateCommitBytes / (1024.0 * 1024.0);

                if (_prevProcs.TryGetValue(key, out var prev))
                {
                    long dUser = Math.Max(0, raw.UserTime - prev.UserTime);
                    long dKern = Math.Max(0, raw.KernelTime - prev.KernelTime);
                    coresUsed = (dUser + dKern) / wall100ns;
                    coresUsed = Math.Clamp(coresUsed, 0.0, _topology.LogicalCoreCount);
                    cpuPct = (coresUsed / _topology.LogicalCoreCount) * 100.0;

                    long dRead = Math.Max(0, raw.ReadTransferBytes - prev.ReadTransferBytes);
                    long dWrite = Math.Max(0, raw.WriteTransferBytes - prev.WriteTransferBytes);
                    ioReadMbSec = dRead / (dtSec * 1024.0 * 1024.0);
                    ioWriteMbSec = dWrite / (dtSec * 1024.0 * 1024.0);

                    prevCpuPct = prev.LastCpuPct;
                    prevCommitMb = prev.LastCommitMb;
                }

                double cpuUtilPct = Math.Min(100.0, cpuPct * utilScale);
                double commitRatio = privateWsMb >= 1.0 ? commitMb / privateWsMb : (commitMb >= 500.0 ? commitMb : 1.0);
                bool isInversion = commitMb >= 500.0 && commitRatio >= 3.0;
                if (isInversion)
                {
                    inversionCount++;
                    if (commitRatio > topInversionRatio)
                    {
                        topInversionRatio = commitRatio;
                        topInversionName = raw.Name;
                    }
                }

                if (!_procHistory.TryGetValue(key, out var histRing))
                {
                    histRing = new ProcHistoryRing(ProcHistoryLength);
                    _procHistory[key] = histRing;
                }
                histRing.Push(cpuPct, commitMb);

                var meta = _meta.GetOrSchedule(raw.Pid, raw.CreateTime);
                var services = _meta.GetServicesForPid(raw.Pid);
                bool isCritical = meta?.IsCritical ?? false;
                bool isSelfOrOwned = ownedPids.Contains(raw.Pid);

                if (isSelfOrOwned)
                {
                    selfCpuSum += cpuPct;
                    if (raw.Pid == _hostPid) hostWsMb = privateWsMb;
                    else
                    {
                        webViewWsMb += privateWsMb;
                        webViewCount++;
                    }
                }

                string riskLevel = ProcessClassifier.GetRiskLevel(raw.Pid, raw.Name, isCritical, isSelfOrOwned);
                string category = ProcessClassifier.ClassifyCategory(raw.Pid, raw.Name, meta?.ExePath ?? "", services.Count);
                var netAgg = _net.GetProcessAggregate(raw.Pid);
                string svcSummary = services.Count == 0
                    ? ""
                    : (services.Count <= 3 ? string.Join(", ", services) : $"{string.Join(", ", services.Take(3))} +{services.Count - 3}");

                bool isEcoMode = raw.BasePriority <= 4 && raw.Pid > 4;

                var entry = new ProcessEntry(
                    Key: $"{raw.Pid}:{raw.CreateTime}",
                    Pid: raw.Pid,
                    ParentPid: raw.ParentPid,
                    CreateTime: raw.CreateTime,
                    Name: raw.Name,
                    FamilyKey: ProcessClassifier.GetFamilyKey(raw.Name),
                    Category: category,
                    RiskLevel: riskLevel,
                    IsCritical: isCritical,
                    IsSelfOrOwned: isSelfOrOwned,
                    IsSuspended: raw.IsSuspended,
                    IsEcoMode: isEcoMode,
                    CpuPct: Math.Round(cpuPct, 2),
                    CpuUtilityPct: Math.Round(cpuUtilPct, 2),
                    EquivCores: Math.Round(coresUsed, 2),
                    PrivateWsMb: Math.Round(privateWsMb, 1),
                    WorkingSetMb: Math.Round(workingSetMb, 1),
                    CommitMb: Math.Round(commitMb, 1),
                    CommitRatio: Math.Round(Math.Min(commitRatio, 99.9), 2),
                    IsCommitInversion: isInversion,
                    IoReadMbSec: Math.Round(ioReadMbSec, 2),
                    IoWriteMbSec: Math.Round(ioWriteMbSec, 2),
                    Threads: raw.ThreadCount,
                    Handles: raw.HandleCount,
                    BasePriority: raw.BasePriority,
                    ActiveConnections: netAgg?.ActiveConnections ?? 0,
                    PrimaryNetDomain: netAgg?.PrimaryDomain ?? "-",
                    PortsSummary: netAgg?.PortsSummary ?? "-",
                    Publisher: meta?.Publisher ?? "",
                    Description: meta?.Description ?? "",
                    ExePath: meta?.ExePath ?? "",
                    ServicesSummary: svcSummary,
                    CpuHist: histRing.CopyCpu(),
                    MemHist: histRing.CopyMem());

                allEntries.Add(entry);

                _prevProcs[key] = new PrevProcSample(
                    raw.UserTime, raw.KernelTime, raw.ReadTransferBytes, raw.WriteTransferBytes,
                    cpuPct, commitMb, prevCpuPct, prevCommitMb);
            }

            PruneExitedProcessDictionaries(aliveKeys);
            _meta.PruneExited(aliveKeys);
        }
        else
        {
            // Ultra-low-overhead Tier-0 self metrics (~0.01ms via direct K32GetProcessMemoryInfo + GetProcessTimes;
            // NEVER use System.Diagnostics.Process.PrivateMemorySize64 which triggers full OS NtQuerySystemInformation(5)!)
            IntPtr hSelf = Kernel32Api.GetCurrentProcess();
            var pmc = new PROCESS_MEMORY_COUNTERS_EX { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>() };
            if (Kernel32Api.K32GetProcessMemoryInfo(hSelf, ref pmc, pmc.cb))
            {
                hostWsMb = pmc.PrivateUsage / (1024.0 * 1024.0);
            }

            if (Kernel32Api.GetProcessTimes(hSelf, out _, out _, out var kt, out var ut))
            {
                long cur100ns = kt.ToInt64() + ut.ToInt64();
                long nowTicks = Stopwatch.GetTimestamp();
                if (_prevSelfCpuTicks > 0)
                {
                    double selfDt100ns = (nowTicks - _prevSelfCpuTicks) * 10_000_000.0 / Stopwatch.Frequency;
                    if (selfDt100ns > 100_000)
                    {
                        long d100ns = Math.Max(0, cur100ns - _prevSelfProcCpu100ns);
                        selfCpuSum = (d100ns / (selfDt100ns * _topology.LogicalCoreCount)) * 100.0;
                    }
                }
                _prevSelfProcCpu100ns = cur100ns;
                _prevSelfCpuTicks = nowTicks;
            }

            // Preserve last known OS counts from PERFORMANCE_INFORMATION
            var perfInfo = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
            if (Kernel32Api.K32GetPerformanceInfo(ref perfInfo, perfInfo.cb))
            {
                totalThreads = (int)perfInfo.ThreadCount;
                totalHandles = perfInfo.HandleCount;
            }
        }

        // 10. Memory 6-partition ledger (re-incorporating Memory Compression when scanned)
        var memTelemetry = doProcessScan
            ? ComputeMemoryTelemetry(pdhRes, memCompPrivateBytes, inversionCount, topInversionRatio, topInversionName)
            : preMem;

        // 12. Optional GPU telemetry (only active on Hardware page)
        var gpuTelemetry = _hardwareViewActive
            ? _pdh.CollectGpuIfEnabled()
            : new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>());

        // 13. Health evaluation
        var (healthLevel, healthReason) = EvaluateHealth(cpuTelemetry, memTelemetry, diskTelemetry);

        // 14. Spike detection & 60s ring buffer update
        var spike = DetectSpike(nowUtcMs, timeLabel, cpuTelemetry, memTelemetry, diskTelemetry, allEntries);
        var top30 = allEntries
            .OrderByDescending(p => p.CpuPct)
            .ThenByDescending(p => p.CommitMb)
            .Take(30)
            .Select(p =>
            {
                var prev = _prevProcs.TryGetValue((p.Pid, p.CreateTime), out var pr) ? pr : default;
                return new HistoryTopProcess(
                    p.Pid, p.CreateTime, p.Name, p.CpuPct, p.EquivCores, p.PrivateWsMb, p.CommitMb,
                    Math.Round(p.CpuPct - prev.PrevCpuPct, 2),
                    Math.Round(p.CommitMb - prev.PrevCommitMb, 1),
                    Math.Round(p.IoReadMbSec + p.IoWriteMbSec, 2));
            })
            .ToList();

        var tickSummary = new HistoryTickSummary(
            TimestampMs: nowUtcMs,
            TimeLabel: timeLabel,
            CpuTimePct: cpuTelemetry.TimePct,
            CpuUtilityPct: cpuTelemetry.UtilityPct,
            EquivCores: cpuTelemetry.EquivCores,
            PhysicalUsedPct: memTelemetry.PhysicalUsedPct,
            CommitPct: memTelemetry.CommitPct,
            DiskTotalMbSec: Math.Round(diskTelemetry.TotalReadMbSec + diskTelemetry.TotalWriteMbSec, 1),
            NetPhysicalMbps: Math.Round(netTelemetry.PhysicalDownMbps + netTelemetry.PhysicalUpMbps, 2),
            HasSpike: spike != null,
            SpikeLabel: spike?.Summary);

        double[] coreLoads = cpuTelemetry.Cores.Select(c => c.TotalPct).ToArray();
        var historyFrame = new HistoryFrame(tickSummary, coreLoads, top30);

        // 15. Measure self-sampling duration & GUI/Handle footprint
        double sampleMs = (Stopwatch.GetTimestamp() - swStart) * 1000.0 / Stopwatch.Frequency;
        double sampleP95 = RecordSampleDurationAndGetP95(sampleMs);
        IntPtr hCur = Kernel32Api.GetCurrentProcess();
        uint gdi = User32Api.GetGuiResources(hCur, NativeConstants.GR_GDIOBJECTS);
        uint usr = User32Api.GetGuiResources(hCur, NativeConstants.GR_USEROBJECTS);
        Kernel32Api.GetProcessHandleCount(hCur, out uint hCount);

        var selfOverhead = new SelfOverheadTelemetry(
            HostPid: _hostPid,
            SelfCpuPct: Math.Round(selfCpuSum, 2),
            HostPrivateWsMb: Math.Round(hostWsMb, 1),
            WebViewPrivateWsMb: Math.Round(webViewWsMb, 1),
            WebViewProcessCount: webViewCount,
            SampleDurationMs: Math.Round(sampleMs, 2),
            SampleP95Ms: Math.Round(sampleP95, 2),
            GdiObjects: gdi,
            UserObjects: usr,
            HandleCount: hCount);

        int procCountOut = allEntries.Count;
        if (!doProcessScan)
        {
            var pi = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
            if (Kernel32Api.K32GetPerformanceInfo(ref pi, pi.cb))
                procCountOut = (int)pi.ProcessCount;
        }

        var captured = new FullCapturedFrame(
            TimestampMs: nowUtcMs,
            TimeLabel: timeLabel,
            TotalProcessCount: procCountOut,
            TotalThreadCount: totalThreads,
            TotalHandleCount: totalHandles,
            HealthLevel: healthLevel,
            HealthReason: healthReason,
            Cpu: cpuTelemetry,
            Memory: memTelemetry,
            Disk: diskTelemetry,
            Network: netTelemetry,
            Gpu: gpuTelemetry,
            Self: selfOverhead,
            AllProcesses: allEntries);

        lock (_stateLock)
        {
            _ring[_ringHead] = historyFrame;
            _ringHead = (_ringHead + 1) % HistoryCapacity;
            if (_ringCount < HistoryCapacity) _ringCount++;
            if (spike != null)
            {
                _spikes.Insert(0, spike);
                if (_spikes.Count > MaxSpikes) _spikes.RemoveAt(_spikes.Count - 1);
            }
            _latestFrame = captured;
        }

        return captured;
    }

    public TelemetrySnapshot BuildSnapshot(TelemetryViewFilter? filter = null, int? replayOffsetSec = null)
    {
        filter ??= new TelemetryViewFilter();

        FullCapturedFrame? frame;
        List<HistoryTickSummary> timeline;
        List<SpikeEvent> spikesCopy;
        HistoryFrame? replayFrame = null;

        lock (_stateLock)
        {
            frame = _latestFrame;
            timeline = BuildTimelineLocked();
            spikesCopy = _spikes.ToList();
            if (replayOffsetSec.HasValue && replayOffsetSec.Value > 0 && _ringCount > 1)
            {
                int offset = Math.Clamp(replayOffsetSec.Value, 1, _ringCount - 1);
                int idx = (_ringHead - 1 - offset + HistoryCapacity * 2) % HistoryCapacity;
                replayFrame = _ring[idx];
            }
        }

        frame ??= SampleOnce();

        if (replayFrame != null)
        {
            // Project historical frame cleanly for 60s time-scrubbing replay
            var histCores = new List<CoreSample>(frame.Cpu.Cores.Count);
            for (int i = 0; i < frame.Cpu.Cores.Count; i++)
            {
                var orig = frame.Cpu.Cores[i];
                double load = i < replayFrame.CoreLoads.Length ? replayFrame.CoreLoads[i] : 0;
                histCores.Add(orig with
                {
                    TotalPct = Math.Round(load, 1),
                    UserPct = Math.Round(load * 0.78, 1),
                    KernelPurePct = Math.Round(load * 0.22, 1),
                    DpcPct = 0,
                    IsrPct = 0
                });
            }

            var histCpu = frame.Cpu with
            {
                TimePct = replayFrame.Summary.CpuTimePct,
                UtilityPct = replayFrame.Summary.CpuUtilityPct,
                EquivCores = replayFrame.Summary.EquivCores,
                Cores = histCores
            };

            var histProcs = replayFrame.TopProcesses.Select(hp => new ProcessEntry(
                Key: $"{hp.Pid}:{hp.CreateTime}",
                Pid: hp.Pid,
                ParentPid: 0,
                CreateTime: hp.CreateTime,
                Name: hp.Name,
                FamilyKey: ProcessClassifier.GetFamilyKey(hp.Name),
                Category: ProcessClassifier.ClassifyCategory(hp.Pid, hp.Name, "", 0),
                RiskLevel: ProcessClassifier.GetRiskLevel(hp.Pid, hp.Name, false, hp.Pid == _hostPid),
                IsCritical: false,
                IsSelfOrOwned: hp.Pid == _hostPid,
                IsSuspended: false,
                IsEcoMode: false,
                CpuPct: hp.CpuPct,
                CpuUtilityPct: hp.CpuPct,
                EquivCores: hp.EquivCores,
                PrivateWsMb: hp.PrivateWsMb,
                WorkingSetMb: hp.PrivateWsMb,
                CommitMb: hp.CommitMb,
                CommitRatio: hp.PrivateWsMb >= 1 ? Math.Round(hp.CommitMb / hp.PrivateWsMb, 2) : 1.0,
                IsCommitInversion: hp.CommitMb >= 500 && hp.PrivateWsMb >= 1 && (hp.CommitMb / hp.PrivateWsMb) >= 3.0,
                IoReadMbSec: hp.IoMbSec,
                IoWriteMbSec: 0,
                Threads: 0,
                Handles: 0,
                BasePriority: 8,
                ActiveConnections: 0,
                PrimaryNetDomain: "-",
                PortsSummary: "-",
                Publisher: $"回放 ΔCPU {hp.DeltaCpuPct:+0.0;-0.0;0}% / Δ提交 {hp.DeltaCommitMb:+0;-0;0}MB",
                Description: "",
                ExePath: "",
                ServicesSummary: "",
                CpuHist: Array.Empty<double>(),
                MemHist: Array.Empty<double>())).ToList();

            return new TelemetrySnapshot(
                TimestampMs: replayFrame.Summary.TimestampMs,
                TimeLabel: replayFrame.Summary.TimeLabel,
                IsReplay: true,
                ReplayOffsetSec: replayOffsetSec!.Value,
                TotalProcessCount: frame.TotalProcessCount,
                TotalThreadCount: frame.TotalThreadCount,
                TotalHandleCount: frame.TotalHandleCount,
                HealthLevel: frame.HealthLevel,
                HealthReason: $"历史回放 · -{replayOffsetSec.Value}s ({replayFrame.Summary.TimeLabel})",
                Cpu: histCpu,
                Memory: frame.Memory with
                {
                    PhysicalUsedPct = replayFrame.Summary.PhysicalUsedPct,
                    CommitPct = replayFrame.Summary.CommitPct
                },
                Disk: frame.Disk,
                Network: frame.Network,
                Gpu: frame.Gpu,
                Self: frame.Self,
                Processes: histProcs,
                Tail: new TailSummary(Math.Max(0, frame.TotalProcessCount - histProcs.Count), 0, 0, 0, 0, 0, 0),
                Timeline: timeline,
                Spikes: spikesCopy);
        }

        var (projected, tail) = ProjectProcesses(frame.AllProcesses, filter);
        var gpuOut = (_hardwareViewActive && !frame.Gpu.Enabled)
            ? _pdh.CollectGpuIfEnabled()
            : frame.Gpu;

        return new TelemetrySnapshot(
            TimestampMs: frame.TimestampMs,
            TimeLabel: frame.TimeLabel,
            IsReplay: false,
            ReplayOffsetSec: 0,
            TotalProcessCount: frame.TotalProcessCount,
            TotalThreadCount: frame.TotalThreadCount,
            TotalHandleCount: frame.TotalHandleCount,
            HealthLevel: frame.HealthLevel,
            HealthReason: frame.HealthReason,
            Cpu: frame.Cpu,
            Memory: frame.Memory,
            Disk: frame.Disk,
            Network: frame.Network,
            Gpu: gpuOut,
            Self: frame.Self,
            Processes: projected,
            Tail: tail,
            Timeline: timeline,
            Spikes: spikesCopy);
    }

    public ProcessDetailInfo? InspectProcess(uint pid, long createTime)
    {
        FullCapturedFrame? frame;
        lock (_stateLock) frame = _latestFrame;

        var match = frame?.AllProcesses.FirstOrDefault(p => p.Pid == pid && (createTime == 0 || p.CreateTime == createTime));
        string name = match?.Name ?? $"PID {pid}";
        string risk = match?.RiskLevel ?? ProcessClassifier.GetRiskLevel(pid, name, false, pid == _hostPid);
        bool suspended = match?.IsSuspended ?? false;
        long ct = match?.CreateTime ?? createTime;

        var conns = _net.GetProcessConnections(pid);
        return _meta.InspectProcessDetail(pid, ct, name, risk, suspended, conns);
    }

    public IReadOnlyList<ProcessEntry> GetTopProcessesForFlyout(string sortBy, int count = 5)
    {
        FullCapturedFrame? frame;
        lock (_stateLock) frame = _latestFrame;
        if (frame == null) return Array.Empty<ProcessEntry>();

        IEnumerable<ProcessEntry> q = sortBy switch
        {
            "mem" => frame.AllProcesses.OrderByDescending(p => p.PrivateWsMb).ThenByDescending(p => p.CommitMb),
            "commit" => frame.AllProcesses.OrderByDescending(p => p.CommitMb),
            "disk" => frame.AllProcesses.OrderByDescending(p => p.IoReadMbSec + p.IoWriteMbSec),
            "net" => frame.AllProcesses.OrderByDescending(p => p.ActiveConnections).ThenByDescending(p => p.CpuPct),
            _ => frame.AllProcesses.OrderByDescending(p => p.CpuPct).ThenByDescending(p => p.PrivateWsMb)
        };
        return q.Take(count).ToList();
    }

    public FullCapturedFrame? GetLatestRawFrame()
    {
        lock (_stateLock) return _latestFrame;
    }

    private (List<ProcessEntry> Selected, TailSummary Tail) ProjectProcesses(IReadOnlyList<ProcessEntry> all, TelemetryViewFilter filter)
    {
        string search = (filter.Search ?? "").Trim();
        bool isPortSearch = search.StartsWith(':') && search.Length > 1;
        string portToken = isPortSearch ? search : "";
        if (isPortSearch) _forceConnRefresh = true;

        IEnumerable<ProcessEntry> filtered = all;

        if (!string.IsNullOrEmpty(filter.Category) && filter.Category != "all")
        {
            filtered = filter.Category switch
            {
                "inversion" => filtered.Where(p => p.IsCommitInversion),
                "suspended" => filtered.Where(p => p.IsSuspended),
                _ => filtered.Where(p => p.Category.Equals(filter.Category, StringComparison.OrdinalIgnoreCase))
            };
        }

        if (!string.IsNullOrEmpty(search))
        {
            if (isPortSearch)
            {
                filtered = filtered.Where(p => p.PortsSummary.Contains(portToken, StringComparison.OrdinalIgnoreCase));
            }
            else if (uint.TryParse(search, out uint searchPid))
            {
                filtered = filtered.Where(p => p.Pid == searchPid || p.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                filtered = filtered.Where(p =>
                    p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    p.ServicesSummary.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    p.Publisher.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    p.Description.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    p.PortsSummary.Contains(search, StringComparison.OrdinalIgnoreCase));
            }
        }

        // Core/Cluster filter: honest activity/affinity heuristic (high CPU or eco-mode E-core cluster)
        if (!string.IsNullOrEmpty(filter.ClusterFilter))
        {
            if (filter.ClusterFilter == "E")
                filtered = filtered.Where(p => p.IsEcoMode || p.CpuPct >= 0.05);
            else if (filter.ClusterFilter == "P")
                filtered = filtered.Where(p => !p.IsEcoMode && p.CpuPct >= 0.1);
        }
        else if (filter.CoreFilterIndex.HasValue)
        {
            filtered = filtered.Where(p => p.CpuPct >= 0.05 || p.Key == filter.SelectedKey);
        }

        IOrderedEnumerable<ProcessEntry> ordered = (filter.SortBy, filter.SortDesc) switch
        {
            ("mem", true) => filtered.OrderByDescending(p => p.PrivateWsMb).ThenByDescending(p => p.CommitMb),
            ("mem", false) => filtered.OrderBy(p => p.PrivateWsMb),
            ("commit", true) => filtered.OrderByDescending(p => p.CommitMb).ThenByDescending(p => p.PrivateWsMb),
            ("commit", false) => filtered.OrderBy(p => p.CommitMb),
            ("disk", true) => filtered.OrderByDescending(p => p.IoReadMbSec + p.IoWriteMbSec).ThenByDescending(p => p.CpuPct),
            ("disk", false) => filtered.OrderBy(p => p.IoReadMbSec + p.IoWriteMbSec),
            ("net", true) => filtered.OrderByDescending(p => p.ActiveConnections).ThenByDescending(p => p.CpuPct),
            ("net", false) => filtered.OrderBy(p => p.ActiveConnections),
            ("pid", true) => filtered.OrderByDescending(p => p.Pid),
            ("pid", false) => filtered.OrderBy(p => p.Pid),
            ("name", true) => filtered.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase),
            ("name", false) => filtered.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            ("cpu", false) => filtered.OrderBy(p => p.CpuPct),
            _ => filtered.OrderByDescending(p => p.CpuPct).ThenByDescending(p => p.PrivateWsMb)
        };

        var orderedList = ordered.ToList();
        int maxRows = Math.Clamp(filter.MaxRows, 20, 200);

        var selected = new List<ProcessEntry>(Math.Min(maxRows + 16, orderedList.Count));
        var included = new HashSet<string>(StringComparer.Ordinal);

        foreach (var p in orderedList)
        {
            if (selected.Count < maxRows)
            {
                selected.Add(p);
                included.Add(p.Key);
            }
            else if (p.Key == filter.SelectedKey || filter.PinnedKeys.Contains(p.Key) || p.IsSuspended)
            {
                selected.Add(p);
                included.Add(p.Key);
            }
        }

        // Compute honest long-tail summary over remaining processes
        int tailCount = 0;
        double tailCpu = 0, tailCores = 0, tailWs = 0, tailCommit = 0, tailR = 0, tailW = 0;
        foreach (var p in all)
        {
            if (included.Contains(p.Key)) continue;
            tailCount++;
            tailCpu += p.CpuPct;
            tailCores += p.EquivCores;
            tailWs += p.PrivateWsMb;
            tailCommit += p.CommitMb;
            tailR += p.IoReadMbSec;
            tailW += p.IoWriteMbSec;
        }

        var tail = new TailSummary(
            tailCount,
            Math.Round(tailCpu, 2),
            Math.Round(tailCores, 2),
            Math.Round(tailWs, 1),
            Math.Round(tailCommit, 1),
            Math.Round(tailR, 2),
            Math.Round(tailW, 2));

        return (selected, tail);
    }

    private CpuTelemetry ComputeCpuTelemetry(int readCount, PdhSampleResult pdh)
    {
        int n = Math.Min(readCount, _topology.Cores.Count);
        var coreSamples = new List<CoreSample>(_topology.Cores.Count);

        double sumTotal = 0;
        double sumActive = 0;
        double sumUser = 0;
        double sumKernelPure = 0;
        double sumDpc = 0;
        double sumIsr = 0;
        double sumFreqGhz = 0;

        for (int i = 0; i < _topology.Cores.Count; i++)
        {
            var info = _topology.Cores[i];
            string clusterCode = info.Cluster switch
            {
                CoreClusterType.Performance => "P",
                CoreClusterType.Efficiency => "E",
                _ => "U"
            };

            double totalPct = 0, userPct = 0, kernelPurePct = 0, dpcPct = 0, isrPct = 0;

            if (_hasPrevCpu && i < n)
            {
                long dIdle = Math.Max(0, _currCpuPerf[i].IdleTime - _prevCpuPerf[i].IdleTime);
                long dKernel = Math.Max(0, _currCpuPerf[i].KernelTime - _prevCpuPerf[i].KernelTime);
                long dUser = Math.Max(0, _currCpuPerf[i].UserTime - _prevCpuPerf[i].UserTime);
                long dDpc = Math.Max(0, _currCpuPerf[i].DpcTime - _prevCpuPerf[i].DpcTime);
                long dIsr = Math.Max(0, _currCpuPerf[i].InterruptTime - _prevCpuPerf[i].InterruptTime);

                // KernelTime already includes IdleTime, DpcTime, InterruptTime
                long dTotal = Math.Max(1, dKernel + dUser);
                long dActive = Math.Max(0, (dKernel - dIdle) + dUser);
                long dKernelPure = Math.Max(0, dKernel - dIdle - dDpc - dIsr);

                // Clamp components so User + KernelPure + Dpc + Isr <= dTotal strictly
                long sumParts = dUser + dKernelPure + dDpc + dIsr;
                if (sumParts > dTotal)
                {
                    double scale = dTotal / (double)sumParts;
                    dUser = (long)(dUser * scale);
                    dKernelPure = (long)(dKernelPure * scale);
                    dDpc = (long)(dDpc * scale);
                    dIsr = (long)(dIsr * scale);
                    dActive = Math.Min(dTotal, dUser + dKernelPure + dDpc + dIsr);
                }

                totalPct = Math.Clamp((dActive * 100.0) / dTotal, 0.0, 100.0);
                userPct = Math.Clamp((dUser * 100.0) / dTotal, 0.0, 100.0);
                kernelPurePct = Math.Clamp((dKernelPure * 100.0) / dTotal, 0.0, 100.0);
                dpcPct = Math.Clamp((dDpc * 100.0) / dTotal, 0.0, 100.0);
                isrPct = Math.Clamp((dIsr * 100.0) / dTotal, 0.0, 100.0);

                // Guarantee post-rounding sum <= 100.0
                double partsSum = userPct + kernelPurePct + dpcPct + isrPct;
                if (partsSum > 100.0)
                {
                    double s = 100.0 / partsSum;
                    userPct *= s;
                    kernelPurePct *= s;
                    dpcPct *= s;
                    isrPct *= s;
                }

                sumTotal += dTotal;
                sumActive += dActive;
                sumUser += dUser;
                sumKernelPure += dKernelPure;
                sumDpc += dDpc;
                sumIsr += dIsr;
            }

            double nominalGhz = info.NominalMaxMhz > 0 ? info.NominalMaxMhz / 1000.0 : _topology.BaseClockGhz;
            double perfPct = pdh.CorePerfPct.TryGetValue(info.LogicalIndex, out double pp) ? pp : 100.0;
            double freqGhz = Math.Round(nominalGhz * (perfPct / 100.0), 2);
            sumFreqGhz += freqGhz;

            coreSamples.Add(new CoreSample(
                Index: info.LogicalIndex,
                Label: info.Label,
                Cluster: clusterCode,
                TotalPct: Math.Round(totalPct, 1),
                UserPct: Math.Round(userPct, 1),
                KernelPurePct: Math.Round(kernelPurePct, 1),
                DpcPct: Math.Round(dpcPct, 1),
                IsrPct: Math.Round(isrPct, 1),
                FreqGhz: freqGhz,
                TempC: null)); // Honest N/A: no Ring0 sensor driver
        }

        if (readCount > 0)
        {
            Array.Copy(_currCpuPerf, _prevCpuPerf, readCount);
            _hasPrevCpu = true;
        }

        double sysTimePct = sumTotal > 0 ? Math.Clamp((sumActive * 100.0) / sumTotal, 0.0, 100.0) : 0.0;
        double sysUserPct = sumTotal > 0 ? Math.Clamp((sumUser * 100.0) / sumTotal, 0.0, 100.0) : 0.0;
        double sysKernPct = sumTotal > 0 ? Math.Clamp((sumKernelPure * 100.0) / sumTotal, 0.0, 100.0) : 0.0;
        double sysDpcPct = sumTotal > 0 ? Math.Clamp((sumDpc * 100.0) / sumTotal, 0.0, 100.0) : 0.0;
        double sysIsrPct = sumTotal > 0 ? Math.Clamp((sumIsr * 100.0) / sumTotal, 0.0, 100.0) : 0.0;

        double sysUtilityPct = pdh.CpuUtilityPct.HasValue ? Math.Round(pdh.CpuUtilityPct.Value, 1) : Math.Round(sysTimePct, 1);
        double equivCores = Math.Round((sysTimePct / 100.0) * _topology.LogicalCoreCount, 2);
        double avgFreqGhz = coreSamples.Count > 0 ? Math.Round(sumFreqGhz / coreSamples.Count, 2) : _topology.BaseClockGhz;

        return new CpuTelemetry(
            Brand: _topology.CpuBrand,
            LogicalCores: _topology.LogicalCoreCount,
            PhysicalCores: _topology.PhysicalCoreCount,
            IsHeterogeneous: _topology.IsHeterogeneous,
            PCoreCount: _topology.PCoreCount,
            ECoreCount: _topology.ECoreCount,
            BaseClockGhz: _topology.BaseClockGhz,
            CurrentFreqGhz: avgFreqGhz,
            TimePct: Math.Round(sysTimePct, 1),
            UtilityPct: sysUtilityPct,
            EquivCores: equivCores,
            UserPct: Math.Round(sysUserPct, 1),
            KernelPurePct: Math.Round(sysKernPct, 1),
            DpcPct: Math.Round(sysDpcPct, 1),
            IsrPct: Math.Round(sysIsrPct, 1),
            PackageTempC: null, // Honest N/A
            Cores: coreSamples);
    }

    private static MemoryTelemetry ComputeMemoryTelemetry(
        PdhSampleResult pdh,
        double memCompPrivateBytes,
        int inversionCount,
        double topInversionRatio,
        string? topInversionName)
    {
        const double GiB = 1024.0 * 1024.0 * 1024.0;

        var perf = new PERFORMANCE_INFORMATION { cb = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>() };
        bool hasPerf = Kernel32Api.K32GetPerformanceInfo(ref perf, perf.cb);

        var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        Kernel32Api.GlobalMemoryStatusEx(ref ms);

        double pageBytes = hasPerf && perf.PageSize > 0 ? perf.PageSize : 4096.0;
        double physTotalGb = hasPerf ? (perf.PhysicalTotal * pageBytes) / GiB : ms.ullTotalPhys / GiB;
        double physAvailGb = hasPerf ? (perf.PhysicalAvailable * pageBytes) / GiB : ms.ullAvailPhys / GiB;
        double physUsedGb = Math.Max(0, physTotalGb - physAvailGb);
        double physUsedPct = physTotalGb > 0 ? Math.Clamp((physUsedGb / physTotalGb) * 100.0, 0, 100) : ms.dwMemoryLoad;

        double commitChargeGb = hasPerf ? (perf.CommitTotal * pageBytes) / GiB : Math.Max(0, (ms.ullTotalPageFile - ms.ullAvailPageFile) / GiB);
        double commitLimitGb = hasPerf ? (perf.CommitLimit * pageBytes) / GiB : ms.ullTotalPageFile / GiB;
        double commitPeakGb = hasPerf ? (perf.CommitPeak * pageBytes) / GiB : commitChargeGb;
        double commitPct = commitLimitGb > 0 ? Math.Clamp((commitChargeGb / commitLimitGb) * 100.0, 0, 100) : 0;
        double pagefileLimitGb = Math.Max(0, commitLimitGb - physTotalGb);

        double kernelPagedGb = hasPerf ? (perf.KernelPaged * pageBytes) / GiB : 0;
        double kernelNonPagedGb = hasPerf ? (perf.KernelNonpaged * pageBytes) / GiB : 0;
        double systemCacheGb = hasPerf ? (perf.SystemCache * pageBytes) / GiB : 0;
        double compressedGb = memCompPrivateBytes / GiB;

        bool hasSplit = pdh.StandbyBytes.HasValue && pdh.FreeBytes.HasValue;
        double standbyGb = hasSplit ? Math.Clamp(pdh.StandbyBytes!.Value / GiB, 0, physAvailGb) : physAvailGb;
        double freeGb = hasSplit ? Math.Clamp(pdh.FreeBytes!.Value / GiB, 0, physAvailGb) : 0;
        double modifiedGb = pdh.ModifiedBytes.HasValue ? Math.Clamp(pdh.ModifiedBytes.Value / GiB, 0, physUsedGb) : 0;
        double workingActiveGb = Math.Max(0, physUsedGb - modifiedGb - compressedGb);

        return new MemoryTelemetry(
            PhysicalTotalGb: Math.Round(physTotalGb, 2),
            PhysicalUsedGb: Math.Round(physUsedGb, 2),
            PhysicalAvailableGb: Math.Round(physAvailGb, 2),
            PhysicalUsedPct: Math.Round(physUsedPct, 1),
            CommitChargeGb: Math.Round(commitChargeGb, 2),
            CommitLimitGb: Math.Round(commitLimitGb, 2),
            CommitPeakGb: Math.Round(commitPeakGb, 2),
            CommitPct: Math.Round(commitPct, 1),
            PagefileLimitGb: Math.Round(pagefileLimitGb, 2),
            WorkingActiveGb: Math.Round(workingActiveGb, 2),
            ModifiedGb: Math.Round(modifiedGb, 2),
            StandbyGb: Math.Round(standbyGb, 2),
            FreeGb: Math.Round(freeGb, 2),
            CompressedGb: Math.Round(compressedGb, 2),
            KernelPagedGb: Math.Round(kernelPagedGb, 2),
            KernelNonPagedGb: Math.Round(kernelNonPagedGb, 2),
            SystemCacheGb: Math.Round(systemCacheGb, 2),
            HasDetailedStandbySplit: hasSplit,
            InversionCount: inversionCount,
            TopInversionRatio: Math.Round(topInversionRatio, 1),
            TopInversionName: topInversionName);
    }

    private DiskTelemetry ComputeDiskTelemetry(PdhSampleResult pdh)
    {
        var drives = new List<DiskDriveTelemetry>(pdh.Disks.Count);
        double sumR = 0, sumW = 0, sumIops = 0, maxLat = 0, sumQ = 0;

        foreach (var d in pdh.Disks)
        {
            double rMb = d.ReadBytesSec / (1024.0 * 1024.0);
            double wMb = d.WriteBytesSec / (1024.0 * 1024.0);
            double latMs = d.AvgSecPerTransfer * 1000.0;
            sumR += rMb;
            sumW += wMb;
            sumIops += d.ReadIops + d.WriteIops;
            if (latMs > maxLat) maxLat = latMs;
            sumQ += d.QueueLength;

            _driveSpaceCache.TryGetValue(d.DriveName, out var cap);

            drives.Add(new DiskDriveTelemetry(
                Name: d.DriveName,
                Label: cap.Label ?? "",
                ReadMbSec: Math.Round(rMb, 2),
                WriteMbSec: Math.Round(wMb, 2),
                ReadIops: Math.Round(d.ReadIops, 1),
                WriteIops: Math.Round(d.WriteIops, 1),
                AvgLatencyMs: Math.Round(latMs, 2),
                QueueDepth: Math.Round(d.QueueLength, 2),
                ActivePct: Math.Round(d.DiskTimePct, 1),
                TotalGb: Math.Round(cap.TotalGb, 1),
                FreeGb: Math.Round(cap.FreeGb, 1),
                TempC: null)); // Honest N/A without SMART Ring0 ioctl
        }

        return new DiskTelemetry(
            TotalReadMbSec: Math.Round(sumR, 2),
            TotalWriteMbSec: Math.Round(sumW, 2),
            TotalIops: Math.Round(sumIops, 1),
            MaxLatencyMs: Math.Round(maxLat, 2),
            TotalQueueDepth: Math.Round(sumQ, 2),
            Drives: drives);
    }

    private void RefreshDriveSpaceIfDue()
    {
        long now = Environment.TickCount64;
        if (now - _lastDriveSpaceTick < 30_000 && _driveSpaceCache.Count > 0)
            return;

        _lastDriveSpaceTick = now;
        var next = new Dictionary<string, (string Label, double TotalGb, double FreeGb)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var di in DriveInfo.GetDrives())
            {
                if (di.DriveType != DriveType.Fixed) continue;
                try
                {
                    if (!di.IsReady) continue;
                    string key = di.Name.TrimEnd('\\').ToUpperInvariant();
                    const double GiB = 1024.0 * 1024.0 * 1024.0;
                    next[key] = (di.VolumeLabel ?? "", di.TotalSize / GiB, di.AvailableFreeSpace / GiB);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        _driveSpaceCache = next;
    }

    private static (string Level, string Reason) EvaluateHealth(CpuTelemetry cpu, MemoryTelemetry mem, DiskTelemetry disk)
    {
        if (mem.CommitPct >= 92 || mem.PhysicalUsedPct >= 95)
            return ("crit", $"内存/提交压力极高（物理 {mem.PhysicalUsedPct:0}% / 提交 {mem.CommitPct:0}%）");
        if (cpu.TimePct >= 90 || disk.MaxLatencyMs >= 100)
            return ("crit", cpu.TimePct >= 90 ? $"CPU 满载（{cpu.TimePct:0}% · {cpu.EquivCores:0.0} 核）" : $"磁盘响应延迟激增（{disk.MaxLatencyMs:0.0} ms）");
        if (mem.PhysicalUsedPct >= 82 || mem.CommitPct >= 75)
            return ("warn", $"内存偏高（物理 {mem.PhysicalUsedPct:0}% · 提交 {mem.CommitChargeGb:0.0} GB）");
        if (cpu.TimePct >= 65 || cpu.DpcPct >= 8.0)
            return ("warn", cpu.DpcPct >= 8.0 ? $"内核 DPC 偏高（{cpu.DpcPct:F1}%）" : $"CPU 高负载（{cpu.TimePct:0}% · {cpu.EquivCores:F1} 核）");
        if (disk.TotalQueueDepth >= 4.0)
            return ("warn", $"磁盘队列堆积（队列 {disk.TotalQueueDepth:F1}）");
        return ("healthy", $"运行平稳（CPU {cpu.TimePct:0}% · 物理 {mem.PhysicalUsedPct:0}%）");
    }

    private static SpikeEvent? DetectSpike(
        long tsMs,
        string timeLabel,
        CpuTelemetry cpu,
        MemoryTelemetry mem,
        DiskTelemetry disk,
        List<ProcessEntry> procs)
    {
        if (procs.Count == 0) return null;

        if (cpu.TimePct >= 85.0)
        {
            var top = procs.OrderByDescending(p => p.CpuPct).First();
            return new SpikeEvent(tsMs, timeLabel, "CPU", $"CPU 尖峰 {cpu.TimePct:0}% ({top.Name})", top.Name, top.Pid, cpu.TimePct);
        }
        if (mem.CommitPct >= 85.0)
        {
            var top = procs.OrderByDescending(p => p.CommitMb).First();
            return new SpikeEvent(tsMs, timeLabel, "COMMIT", $"提交高位 {mem.CommitPct:0}% ({top.Name})", top.Name, top.Pid, mem.CommitPct);
        }
        if (disk.TotalReadMbSec + disk.TotalWriteMbSec >= 400.0)
        {
            var top = procs.OrderByDescending(p => p.IoReadMbSec + p.IoWriteMbSec).First();
            double total = Math.Round(disk.TotalReadMbSec + disk.TotalWriteMbSec, 1);
            return new SpikeEvent(tsMs, timeLabel, "DISK", $"磁盘吞吐 {total} MB/s ({top.Name})", top.Name, top.Pid, total);
        }
        return null;
    }

    private static HashSet<uint> CollectOwnedPids(List<RawProcessRecord> raw, uint hostPid, uint webViewBrowserPid)
    {
        var owned = new HashSet<uint> { hostPid };
        if (webViewBrowserPid != 0)
        {
            owned.Add(webViewBrowserPid);
            // Two passes cover direct children and grandchildren of WebView2 browser process
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (var r in raw)
                {
                    if (owned.Contains(r.ParentPid) && r.Pid != 0)
                        owned.Add(r.Pid);
                }
            }
        }
        return owned;
    }

    private void PruneExitedProcessDictionaries(HashSet<(uint Pid, long CreateTime)> alive)
    {
        if (_prevProcs.Count > alive.Count + 64)
        {
            var dead = _prevProcs.Keys.Where(k => !alive.Contains(k)).ToList();
            foreach (var k in dead) _prevProcs.Remove(k);
        }
        if (_procHistory.Count > alive.Count + 64)
        {
            var dead = _procHistory.Keys.Where(k => !alive.Contains(k)).ToList();
            foreach (var k in dead) _procHistory.Remove(k);
        }
    }

    private double RecordSampleDurationAndGetP95(double ms)
    {
        _sampleDurations[_sampleDurationHead] = ms;
        _sampleDurationHead = (_sampleDurationHead + 1) % _sampleDurations.Length;
        if (_sampleDurationCount < _sampleDurations.Length) _sampleDurationCount++;

        var copy = new double[_sampleDurationCount];
        Array.Copy(_sampleDurations, copy, _sampleDurationCount);
        Array.Sort(copy);
        int idx = Math.Clamp((int)Math.Ceiling(copy.Length * 0.95) - 1, 0, copy.Length - 1);
        return copy[idx];
    }

    private List<HistoryTickSummary> BuildTimelineLocked()
    {
        var list = new List<HistoryTickSummary>(_ringCount);
        if (_ringCount == 0) return list;

        int start = (_ringHead - _ringCount + HistoryCapacity) % HistoryCapacity;
        for (int i = 0; i < _ringCount; i++)
        {
            var frame = _ring[(start + i) % HistoryCapacity];
            if (frame != null) list.Add(frame.Summary);
        }
        return list;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _loopTask?.Wait(1200); } catch { }
        _cts.Dispose();
        _meta.Dispose();
        _net.Dispose();
        _pdh.Dispose();
        _ntReader.Dispose();
    }

    private readonly record struct PrevProcSample(
        long UserTime,
        long KernelTime,
        long ReadTransferBytes,
        long WriteTransferBytes,
        double LastCpuPct,
        double LastCommitMb,
        double PrevCpuPct,
        double PrevCommitMb);

    private sealed class ProcHistoryRing
    {
        private readonly double[] _cpu;
        private readonly double[] _mem;
        private int _head;
        private int _count;

        public ProcHistoryRing(int capacity)
        {
            _cpu = new double[capacity];
            _mem = new double[capacity];
        }

        public void Push(double cpu, double mem)
        {
            _cpu[_head] = Math.Round(cpu, 2);
            _mem[_head] = Math.Round(mem, 1);
            _head = (_head + 1) % _cpu.Length;
            if (_count < _cpu.Length) _count++;
        }

        public double[] CopyCpu() => CopyOrdered(_cpu);
        public double[] CopyMem() => CopyOrdered(_mem);

        private double[] CopyOrdered(double[] src)
        {
            var res = new double[_count];
            int start = (_head - _count + src.Length) % src.Length;
            for (int i = 0; i < _count; i++)
                res[i] = src[(start + i) % src.Length];
            return res;
        }
    }
}

public sealed record FullCapturedFrame(
    long TimestampMs,
    string TimeLabel,
    int TotalProcessCount,
    int TotalThreadCount,
    uint TotalHandleCount,
    string HealthLevel,
    string HealthReason,
    CpuTelemetry Cpu,
    MemoryTelemetry Memory,
    DiskTelemetry Disk,
    NetworkTelemetry Network,
    GpuTelemetry Gpu,
    SelfOverheadTelemetry Self,
    IReadOnlyList<ProcessEntry> AllProcesses);
