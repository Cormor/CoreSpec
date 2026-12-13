using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

/// <summary>
/// Core real-time Windows telemetry engine (v1.1).
/// Single background adaptive loop, reused unmanaged buffers, monotonic Stopwatch delta,
/// Tier-0/Tier-1 strict gating, pure P/Invoke ETW per-process network telemetry,
/// async decoupled DriveInfo/Connections/SCM refresh, wall-clock ProcessProjectionStabilizer,
/// and true 60-second multi-dimensional replay ring buffer.
/// </summary>
public sealed class SystemTelemetryEngine : IDisposable
{
    private const int HistoryCapacity = 60;
    private const int ProcHistoryLength = 15;
    private const int MaxSpikes = 20;
    private const long Tier0EtwGraceMs = 20_000;

    private readonly CpuTopology _topology;
    private readonly NtSystemSnapshotReader _ntReader;
    private readonly PdhTelemetryCollector _pdh;
    private readonly NetworkTelemetryCollector _net;
    private readonly ProcessMetadataCache _meta;
    private readonly EtwNetworkTraceCollector _etw;
    private readonly ProcessProjectionStabilizer _stabilizer;
    private readonly GpuTelemetrySampler _gpuSampler;

    private readonly SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] _prevCpuPerf;
    private readonly SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] _currCpuPerf;
    private bool _hasPrevCpu;
    private readonly CpuPerfSlidingWindow _cpuWindow;
    private readonly object _cpuWindowLock = new();

    private readonly StorageTemperatureReader _storageTemp = new();
    private readonly CpuThermalBridgeReader _cpuThermal = new();
    private readonly object _hwSyncLock = new();
    private volatile IReadOnlyDictionary<string, StorageDriveTempReading> _cachedDiskTemps =
        new Dictionary<string, StorageDriveTempReading>(0, StringComparer.OrdinalIgnoreCase);
    private volatile CpuThermalSnapshot _cachedCpuThermal = CpuThermalSnapshot.Unavailable;
    private long _lastDiskTempTickMs;
    private long _lastCpuTempTickMs;
    private int _diskTempRefreshRunning;
    private int _cpuTempRefreshRunning;

    private readonly object _selectedProcLock = new();
    private uint? _selectedPid;
    private long? _selectedCreateTime;

    private readonly object _netFocusLock = new();
    private uint? _netFocusPid;
    private long _netFocusCreateTime;
    private readonly Queue<NetworkRatePoint> _netFocusHistory = new(64);
    private long _lastFocusHistTickMs;

    private readonly record struct ProcIdentityCacheEntry(
        string Key,
        string FamilyKey,
        string Category,
        string RiskLevel,
        bool MetaResolved,
        bool HasServices,
        bool IsCritical,
        bool IsSelfOrOwned);

    private readonly List<RawProcessRecord> _rawProcBuf = new(1024);
    private readonly Dictionary<(uint Pid, long CreateTime), PrevProcSample> _prevProcs = new(1024);
    private readonly Dictionary<(uint Pid, long CreateTime), ProcHistoryRing> _procHistory = new(1024);
    private readonly Dictionary<(uint Pid, long CreateTime), ProcIdentityCacheEntry> _procIdentityCache = new(1024);
    private readonly List<(uint Pid, long CreateTime)> _pruneProcKeysScratch = new();

    // 60s native ring buffer
    private readonly HistoryFrame?[] _ring = new HistoryFrame?[HistoryCapacity];
    // HistoryTickSummary carries the percentage only. Preserve the other two
    // readings at the same ring index instead of mixing live and replay data.
    private readonly (double? P95, GovernanceSummarySnapshot? Governance)[] _ringExtras =
        new (double?, GovernanceSummarySnapshot?)[HistoryCapacity];
    private int _ringHead;
    private int _ringCount;
    private long _timelineVersion;
    private readonly List<SpikeEvent> _spikes = new(MaxSpikes);

    // Recent 10s physical network Mbps window for NET spike detection (1Hz wall-clock invariant)
    private readonly double[] _recentNetMbps = new double[10];
    private int _recentNetHead;
    private int _recentNetCount;

    // 1000ms rolling ETW PID byte window & 1Hz history accumulator
    private readonly EtwRollingByteWindow _etwWindow = new();
    private volatile IReadOnlyDictionary<uint, PidNetRate> _latestSmoothedPidRates = new Dictionary<uint, PidNetRate>(0);
    private SpikeEvent? _pendingHistorySpike;
    private List<HistoryTopProcess> _lastHistoryTopProcesses = new(0);

    // Fast Layer 1 PDH throttle (>= 500ms) & Layer 2 EWMA serial backpressure
    private long _lastFastPdhTickMs;
    private int _fastPdhRefreshRunning;
    private PdhSampleResult? _cachedFastPdh;
    private long _lastDiskPdhTickMs;
    private long _lastProcScanTickMs;
    private double _ewmaProcScanMs = 8.0;
    private int _procScanRunning;
    private long _lastUiPushTickMs;
    private long _lastTier0TickMs;
    private long _prevConnHarvestTicks;
    private long _prevProcScanTicks;
    private long _frameSeq;
    internal double LastProcessScanDtSec { get; private set; }
    private volatile IReadOnlyList<ProcessEntry> _latestAllProcesses = Array.Empty<ProcessEntry>();
    private volatile IReadOnlyDictionary<uint, string> _latestPidNameMap = new Dictionary<uint, string>(0);
    private double _lastMemCompBytes;
    private int _lastInversionCount;
    private double _lastTopInversionRatio;
    private string? _lastTopInversionName;
    private long _nextHistoryCommitTickMs;
    private long _lastHistorySliceEpoch;
    private long _procHistoryEpoch;
    private int _tier1BuffersTrimmed;
    private readonly object _procScanLock = new();
    private readonly object _histLock = new();

    // Sample duration sliding window for P95
    private readonly double[] _sampleDurations = new double[60];
    private int _sampleDurationHead;
    private int _sampleDurationCount;

    // Async decoupled 30s drive capacity cache
    private volatile Dictionary<string, (string Label, double TotalGb, double FreeGb)> _driveSpaceCache = new(StringComparer.OrdinalIgnoreCase);
    private long _lastDriveSpaceTick;
    private int _driveRefreshRunning;

    // Async decoupled connection table & adapter refresh
    private static readonly NetworkTelemetry EmptyNetworkTelemetry = new(
        0, 0, 0, 0, 0, 0, 0, 0, 0,
        Array.Empty<NetworkAdapterTelemetry>(),
        Array.Empty<NetworkConnectionEntry>());
    private long _lastConnRefreshTick;
    private int _connRefreshRunning;
    private long _lastAdapterRefreshTick;
    private long _prevAdapterStampTicks;
    private int _adapterRefreshRunning;

    // Fast verified NtQuerySystemInformation(2) memory path + Layer 3 slow process/thread/handle cache
    private static readonly uint PerfInfoSize = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>();
    private static readonly uint MemoryStatusExSize = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();

    private sealed record CachedSlowPerfSnapshot(
        int TotalProcesses,
        int TotalThreads,
        uint TotalHandles,
        double PageBytes,
        double PhysicalTotalPages,
        double SystemCacheGb,
        bool NtSysPerfVerified);

    private volatile CachedSlowPerfSnapshot? _cachedSlowPerf;
    private long _lastSlowPerfRefreshTickMs;

    private long _prevTimestampTicks;
    private int _tickCounter;
    private readonly uint _hostPid = (uint)Environment.ProcessId;
    private volatile int _ownedWebViewBrowserPid;
    private volatile bool _tier1Active;
    private volatile bool _governanceActive;
    private readonly SystemResponsivenessProbe _responsiveness = new();
    private int _probeUpdatePending;
    private Func<GovernanceSummarySnapshot?>? _governanceSummaryProvider;
    private long _lastGovernanceTickMs;
    private volatile bool _flyoutVisible;
    private volatile bool _hardwareViewActive;
    private volatile bool _forceConnRefresh;
    private volatile bool _hasPortSearch;
    private volatile bool _paused;
    private volatile int _sampleIntervalMs = 1000;
    private volatile string _netTraceMode = "tier1_only"; // "tier1_only" | "always_on"
    private volatile string _activeView = "overview";
    private long _tier0IdleSinceTick;
    private long _etwIdleSinceTick;

    private volatile NetworkTelemetry _cachedNetTelemetry = EmptyNetworkTelemetry;
    private long _prevSelfProcCpu100ns;
    private long _prevSelfCpuTicks;
    private long _lastTier0SpikeScanTick;

    private readonly object _sampleLock = new();
    private readonly object _stateLock = new();
    private FullCapturedFrame? _latestFrame;

    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;
    private volatile bool _disposed;

    public event Action<FullCapturedFrame>? FrameCaptured;
    public event Action<FastTelemetrySnapshot>? FastFrameCaptured;
    public event Action<IReadOnlyList<ProcessEntry>, long>? ProcessScanCompleted;
    public event Action<GovernanceInputSnapshot>? GovernanceSnapshotCaptured;

    public CpuTopology Topology => _topology;
    public bool IsElevated => _etw.IsElevated;
    public int SampleIntervalMs => _sampleIntervalMs;
    public string PerProcessNetStatus => _etw.Status;
    public string PerProcessNetError => _etw.LastError;
    public bool IsTier1OrFlyoutActive => _tier1Active || _flyoutVisible;
    public bool IsGpuSamplerReleased => !_gpuSampler.HasActiveHandles && !_gpuSampler.IsLoopRunning;
    public long GpuSampledFrames => _gpuSampler.SampledFrames;
    public Task<bool> WaitForGpuResourcesReleasedAsync(int timeoutMs = 3000) => _gpuSampler.WaitForResourcesReleasedAsync(timeoutMs);
    internal bool IsTier1BuffersTrimmedForTest => Volatile.Read(ref _tier1BuffersTrimmed) == 1;
    internal bool HasNtProcessBufferForTest => _ntReader.HasProcessBuffer;
    internal void SetTier0IdleSinceTickForTest(long tickMs) => Volatile.Write(ref _tier0IdleSinceTick, tickMs);
    internal long LastProcScanTickMsForTest => Volatile.Read(ref _lastProcScanTickMs);
    internal FullCapturedFrame RunTier0TickForTest(long nowTick) => RunTier0Tick(nowTick);
    internal List<HistoryTopProcess> BuildHistoryProcessSliceForTest(List<ProcessEntry> allEntries) => BuildHistoryProcessSlice(allEntries);
    public string? TryResolveExePath(uint pid, long createTime) => _meta.TryResolveExePath(pid, createTime);
    public void SetPortSearchActive(bool active) => _hasPortSearch = active;

    public SystemTelemetryEngine()
    {
        _topology = CpuTopologyDetector.Detect();
        _ntReader = new NtSystemSnapshotReader();
        _pdh = new PdhTelemetryCollector();
        _net = new NetworkTelemetryCollector();
        _meta = new ProcessMetadataCache();
        _etw = new EtwNetworkTraceCollector();
        _stabilizer = new ProcessProjectionStabilizer();
        _gpuSampler = new GpuTelemetrySampler(() => _latestAllProcesses);

        int n = Math.Max(1, _topology.LogicalCoreCount);
        _prevCpuPerf = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[n];
        _currCpuPerf = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[n];
        _cpuWindow = new CpuPerfSlidingWindow(n);
    }

    public void Start()
    {
        if (_disposed || _loopTask != null) return;
        TriggerDriveSpaceRefreshIfDue();
        SampleOnce();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void SetGovernanceSummaryProvider(Func<GovernanceSummarySnapshot?>? provider) =>
        Volatile.Write(ref _governanceSummaryProvider, provider);

    private GovernanceSummarySnapshot? ReadGovernanceSummary()
    {
        try { return Volatile.Read(ref _governanceSummaryProvider)?.Invoke(); }
        catch (Exception ex)
        {
            Trace.TraceWarning("Governance summary: {0}", ex.GetType().Name);
            return null;
        }
    }

    public void SetGovernanceActive(bool active)
    {
        if (_disposed || active == _governanceActive) return;
        _governanceActive = active;
        if (active)
        {
            Interlocked.Exchange(ref _tier1BuffersTrimmed, 0);
            Volatile.Write(ref _lastGovernanceTickMs, 0);
        }
        UpdateProbeAsync();
        SignalWake();
    }

    // Start waits for a Win32 message queue and Stop joins its thread. Neither
    // belongs on the UI thread. Coalesce bursts and always read the latest flags.
    private void UpdateProbeAsync()
    {
        if (Interlocked.Exchange(ref _probeUpdatePending, 1) != 0) return;
        _ = Task.Run(() =>
        {
            lock (_responsiveness)
            {
                Interlocked.Exchange(ref _probeUpdatePending, 0);
                if (_disposed) return;
                if (_tier1Active || _governanceActive) _responsiveness.Start();
                else _responsiveness.Stop();
            }
        });
    }

    public void SetTier1Active(bool active)
    {
        bool changed = _tier1Active != active;
        _tier1Active = active;
        if (changed)
        {
            ApplyViewDemand();
            UpdateProbeAsync();
        }
        if (active)
        {
            Interlocked.Exchange(ref _tier1BuffersTrimmed, 0);
            Volatile.Write(ref _tier0IdleSinceTick, 0);
            Volatile.Write(ref _etwIdleSinceTick, 0);
            _forceConnRefresh = true;
            ClearCpuSlidingWindow();
            Volatile.Write(ref _lastProcScanTickMs, 0);
            Volatile.Write(ref _lastUiPushTickMs, 0);
            SignalWake();
        }
        else if (!_flyoutVisible)
        {
            long now = Environment.TickCount64;
            if (Volatile.Read(ref _tier0IdleSinceTick) == 0)
                Volatile.Write(ref _tier0IdleSinceTick, now);
            if (Volatile.Read(ref _etwIdleSinceTick) == 0)
                Volatile.Write(ref _etwIdleSinceTick, now);
        }
    }

    public void SetFlyoutVisible(bool visible)
    {
        bool wasActive = _tier1Active || _flyoutVisible;
        _flyoutVisible = visible;
        if (visible)
        {
            Interlocked.Exchange(ref _tier1BuffersTrimmed, 0);
            Volatile.Write(ref _tier0IdleSinceTick, 0);
            Volatile.Write(ref _etwIdleSinceTick, 0);
            if (!wasActive)
            {
                ClearCpuSlidingWindow();
                Volatile.Write(ref _lastProcScanTickMs, 0);
                SignalWake();
            }
        }
        else if (!_tier1Active)
        {
            long now = Environment.TickCount64;
            if (Volatile.Read(ref _tier0IdleSinceTick) == 0)
                Volatile.Write(ref _tier0IdleSinceTick, now);
            if (Volatile.Read(ref _etwIdleSinceTick) == 0)
                Volatile.Write(ref _etwIdleSinceTick, now);
        }
    }

    public void SetHardwareViewActive(bool active)
    {
        if (active)
        {
            _hardwareViewActive = true;
            _gpuSampler.SetActive(true);
            SignalWake();
            return;
        }

        _hardwareViewActive = false;
        _gpuSampler.SetActive(false);
        ClearHardwareCachesAndFrameState();
        CleanupHardwareResourcesNonBlocking();
    }

    /// <summary>
    /// On-demand synchronous sampling of GPU, physical disk IOCTL temperatures, and CPU thermal bridge.
    /// Strictly gated by _hardwareViewActive == true; safe to call from background Task.Run (never UI thread)
    /// so Hardware first frame, paused mode, and 5s cadence show sensors immediately.
    /// </summary>
    public void EnsureHardwareSensorsSampledNow()
    {
        if (_disposed || !_hardwareViewActive) return;

        lock (_hwSyncLock)
        {
            if (_disposed || !_hardwareViewActive)
            {
                _gpuSampler.SetActive(false);
                _storageTemp.ClearCache();
                _cpuThermal.Reset();
                return;
            }

            _gpuSampler.SetActive(true);
            _gpuSampler.EnsureSampledNow();
            var gpu = _gpuSampler.Latest;

            var driveNames = GetFixedDriveNamesSnapshot();
            var diskTemps = _storageTemp.ReadDrives(driveNames, forceRefresh: true);
            var cpuTherm = _cpuThermal.Sample(forceRefresh: true);

            if (!_hardwareViewActive || _disposed)
            {
                _gpuSampler.SetActive(false);
                _storageTemp.ClearCache();
                _cpuThermal.Reset();
                return;
            }

            long nowMs = Environment.TickCount64;
            lock (_stateLock)
            {
                if (_hardwareViewActive && !_disposed)
                {
                    _cachedDiskTemps = diskTemps;
                    Volatile.Write(ref _lastDiskTempTickMs, nowMs);

                    _cachedCpuThermal = cpuTherm;
                    Volatile.Write(ref _lastCpuTempTickMs, nowMs);

                    if (_latestFrame != null)
                    {
                        _latestFrame = _latestFrame with
                        {
                            Cpu = InjectCpuThermal(_latestFrame.Cpu, cpuTherm),
                            Disk = InjectDiskTemps(_latestFrame.Disk, diskTemps),
                            Gpu = gpu
                        };
                    }
                }
            }

            if (!_hardwareViewActive || _disposed)
            {
                _gpuSampler.SetActive(false);
                _storageTemp.ClearCache();
                _cpuThermal.Reset();
            }
        }
    }

    public void SetSelectedProcess(uint? pid, long? createTime = null)
    {
        lock (_selectedProcLock)
        {
            if (pid.HasValue && pid.Value > 0)
            {
                _selectedPid = pid.Value;
                _selectedCreateTime = createTime;
            }
            else
            {
                _selectedPid = null;
                _selectedCreateTime = null;
            }
        }
    }

    /// <summary>
    /// Immediately probes kernel thread WaitReason (suspended) and ProcessPowerThrottling (EcoMode)
    /// for the specified process and updates _latestFrame.AllProcesses so drawer/controls never go stale
    /// even when sampling is paused.
    /// </summary>
    public void RefreshProcessControlState(uint pid, long createTime)
    {
        if (_disposed || pid <= 4) return;

        bool ntOk = NtSystemSnapshotReader.TryReadSingleProcessState(
            pid, createTime, out bool ntSuspended, out int ntBasePriority, out _, out bool foundInOs);

        if (ntOk && !foundInOs && createTime > 0)
        {
            lock (_stateLock)
            {
                if (_latestFrame != null && _latestFrame.AllProcesses.Count > 0)
                {
                    var filtered = _latestFrame.AllProcesses
                        .Where(p => !(p.Pid == pid && p.CreateTime == createTime))
                        .ToList();
                    if (filtered.Count != _latestFrame.AllProcesses.Count)
                    {
                        _latestFrame = _latestFrame with { AllProcesses = filtered };
                        _latestAllProcesses = filtered;
                    }
                }
            }
            return;
        }

        bool hasHandle = false;
        bool actualEcoMode = ntBasePriority <= 4;
        int actualBasePri = ntBasePriority;
        ulong? actualAffMask = null;

        IntPtr hProc = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc != IntPtr.Zero)
        {
            try
            {
                if (Kernel32Api.GetProcessTimes(hProc, out var ctFt, out _, out _, out _) &&
                    (createTime <= 0 || ctFt.ToInt64() == createTime))
                {
                    hasHandle = true;
                    uint pri = Kernel32Api.GetPriorityClass(hProc);
                    if (pri != 0)
                    {
                        actualEcoMode = ProcessMetadataCache.QueryIsEcoMode(hProc, pri);
                        if (!foundInOs)
                            actualBasePri = PriorityClassToBasePriority(pri);
                    }
                    if (Kernel32Api.GetProcessAffinityMask(hProc, out nuint pmMask, out _))
                    {
                        actualAffMask = pmMask;
                        _meta.UpdateCachedAffinityMask(pid, createTime > 0 ? createTime : ctFt.ToInt64(), pmMask);
                    }
                }
            }
            finally
            {
                Kernel32Api.CloseHandle(hProc);
            }
        }

        if (!foundInOs && !hasHandle) return;

        lock (_stateLock)
        {
            if (_latestFrame == null || _latestFrame.AllProcesses.Count == 0)
                return;

            var list = _latestFrame.AllProcesses;
            var updated = new List<ProcessEntry>(list.Count);
            bool changed = false;

            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (p.Pid == pid && (createTime <= 0 || p.CreateTime == createTime))
                {
                    updated.Add(p with
                    {
                        IsSuspended = foundInOs ? ntSuspended : p.IsSuspended,
                        IsEcoMode = hasHandle ? actualEcoMode : (foundInOs ? ntBasePriority <= 4 : p.IsEcoMode),
                        BasePriority = foundInOs ? actualBasePri : (hasHandle ? actualBasePri : p.BasePriority),
                        AffinityMask = actualAffMask ?? p.AffinityMask
                    });
                    changed = true;
                }
                else
                {
                    updated.Add(p);
                }
            }

            if (changed)
            {
                _latestFrame = _latestFrame with { AllProcesses = updated };
                _latestAllProcesses = updated;
            }
        }
    }

    public void SetActiveView(string activeView)
    {
        string next = string.IsNullOrWhiteSpace(activeView) ? "overview" : activeView.Trim();
        bool changed = !string.Equals(_activeView, next, StringComparison.OrdinalIgnoreCase);
        _activeView = next;
        ApplyViewDemand();
        if (changed && (next.Equals("overview", StringComparison.OrdinalIgnoreCase) ||
                        next.Equals("network", StringComparison.OrdinalIgnoreCase)))
        {
            Volatile.Write(ref _lastProcScanTickMs, 0);
            if (next.Equals("network", StringComparison.OrdinalIgnoreCase))
            {
                _forceConnRefresh = true;
                Volatile.Write(ref _lastAdapterRefreshTick, 0);
            }
            if (_tier1Active || _flyoutVisible) SignalWake();
        }
    }

    public void SetNetworkFocus(uint? pid, long createTime = 0)
    {
        uint? nextPid = pid is > 0 ? pid : null;
        long nextCt = nextPid.HasValue ? createTime : 0L;
        bool changed;
        lock (_netFocusLock)
        {
            changed = _netFocusPid != nextPid || _netFocusCreateTime != nextCt;
            if (changed)
            {
                _netFocusPid = nextPid;
                _netFocusCreateTime = nextCt;
                _netFocusHistory.Clear();
                _lastFocusHistTickMs = 0;
            }
        }
        if (changed) _etw.ClearConnectionBuckets();
        ApplyViewDemand();
        if (nextPid.HasValue)
        {
            _forceConnRefresh = true;
            if (_tier1Active || _flyoutVisible) SignalWake();
        }
    }

    public void ApplyViewDemand()
    {
        uint? focusPid;
        lock (_netFocusLock) focusPid = _netFocusPid;
        int scope = !_tier1Active ? 0
            : (string.Equals(_activeView, "network", StringComparison.OrdinalIgnoreCase) ? -1
            : (focusPid.HasValue ? (int)focusPid.Value : 0));
        _etw.SetConnectionScope(scope);
    }

    internal static int ComputeEffectiveLayer2IntervalMs(int baseTProc, string? activeView, bool flyoutVisible) =>
        (!flyoutVisible && IsLowFreqLayer2View(activeView))
            ? Math.Max(baseTProc, 2000)
            : baseTProc;

    private static bool IsLowFreqLayer2View(string? activeView) =>
        string.Equals(activeView, "hardware", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(activeView, "startup", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(activeView, "settings", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(activeView, "about", StringComparison.OrdinalIgnoreCase);

    public void SetSampleIntervalMs(int intervalMs)
    {
        int clamped = Math.Clamp(intervalMs <= 0 ? 1000 : intervalMs, 100, 5000);
        _sampleIntervalMs = clamped;
        ClearCpuSlidingWindow();
        Volatile.Write(ref _lastUiPushTickMs, 0);
        Volatile.Write(ref _lastProcScanTickMs, 0);
        if (_tier1Active || _flyoutVisible)
            SignalWake();
    }

    public void SetNetTraceMode(string mode)
    {
        string normalized = string.Equals(mode, "always_on", StringComparison.OrdinalIgnoreCase)
            ? "always_on"
            : "tier1_only";
        _netTraceMode = normalized;
        if (normalized == "always_on")
        {
            Volatile.Write(ref _etwIdleSinceTick, 0);
            SignalWake();
        }
    }

    public void NotifyProcessTerminated(int pid, long createTime)
    {
        if (pid > 0) _stabilizer.NotifyProcessTerminated((uint)pid, createTime);
    }

    public void NotifyProcessTerminated(uint pid, long createTime)
    {
        if (pid > 0) _stabilizer.NotifyProcessTerminated(pid, createTime);
    }

    public void RequestImmediateConnectionRefresh()
    {
        _forceConnRefresh = true;
        if (_tier1Active || _flyoutVisible) SignalWake();
    }

    public void SetOwnedWebViewBrowserPid(uint pid)
    {
        _ownedWebViewBrowserPid = unchecked((int)pid);
    }

    public void SetPaused(bool paused)
    {
        // Serialize the transition with final history and UI publication, not
        // with sensor collection. In-flight scans may still feed governance.
        lock (_stateLock) _paused = paused;
        SignalWake();
        if (!paused)
        {
            ClearCpuSlidingWindow();
        }
    }
    public bool IsPaused => _paused;

    private void ClearCpuSlidingWindow()
    {
        lock (_cpuWindowLock)
        {
            _cpuWindow.Clear();
        }
    }

    private void ClearHardwareCachesAndFrameState()
    {
        lock (_stateLock)
        {
            _cachedDiskTemps = new Dictionary<string, StorageDriveTempReading>(0, StringComparer.OrdinalIgnoreCase);
            Volatile.Write(ref _lastDiskTempTickMs, 0);

            _cachedCpuThermal = CpuThermalSnapshot.Unavailable;
            Volatile.Write(ref _lastCpuTempTickMs, 0);

            if (_latestFrame != null)
            {
                _latestFrame = _latestFrame with
                {
                    Cpu = StripCpuTemperatures(_latestFrame.Cpu),
                    Disk = StripDiskTemperatures(_latestFrame.Disk),
                    Gpu = GpuTelemetry.Disabled
                };
            }
        }
    }

    private void CleanupHardwareResourcesNonBlocking()
    {
        bool lockTaken = false;
        try
        {
            Monitor.TryEnter(_hwSyncLock, ref lockTaken);
            if (lockTaken)
            {
                if (!_hardwareViewActive || _disposed)
                {
                    _gpuSampler.SetActive(false);
                    _storageTemp.ClearCache();
                    _cpuThermal.Reset();
                }
                return;
            }
        }
        finally
        {
            if (lockTaken) Monitor.Exit(_hwSyncLock);
        }

        _ = Task.Run(() =>
        {
            try
            {
                lock (_hwSyncLock)
                {
                    if (!_hardwareViewActive || _disposed)
                    {
                        _gpuSampler.SetActive(false);
                        _storageTemp.ClearCache();
                        _cpuThermal.Reset();
                    }
                }
            }
            catch
            {
            }
        });
    }

    private void SignalWake()
    {
        if (_disposed) return;
        try
        {
            if (_wakeSignal.CurrentCount == 0)
                _wakeSignal.Release();
        }
        catch (SemaphoreFullException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                bool isTier1Before = _tier1Active || _flyoutVisible;
                int delay = isTier1Before && !_paused ? Math.Clamp(_sampleIntervalMs, 100, 1000) : 1000;
                if (_paused && _governanceActive)
                {
                    long elapsed = Environment.TickCount64 - Volatile.Read(ref _lastGovernanceTickMs);
                    delay = (int)Math.Clamp(2000 - elapsed, 1, 2000);
                }
                await _wakeSignal.WaitAsync(delay, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;
                if (_paused)
                {
                    if (_governanceActive)
                    {
                        try
                        {
                            GovernanceInputSnapshot? pending;
                            lock (_sampleLock)
                                pending = ScanGovernanceIfDueLocked(Environment.TickCount64, null);
                            PublishGovernance(pending);
                        }
                        catch (Exception ex) { Trace.TraceWarning("Governance scan: {0}", ex.GetType().Name); }
                    }
                    continue;
                }

                bool isTier1Now = _tier1Active || _flyoutVisible;
                if (!isTier1Now)
                {
                    long nowTick = Environment.TickCount64;
                    if (_lastTier0TickMs > 0 && nowTick - _lastTier0TickMs < 850)
                        continue;
                    _lastTier0TickMs = nowTick;

                    try
                    {
                        var tier0Frame = RunTier0Tick(nowTick);
                        if (!_paused && !_disposed)
                            FrameCaptured?.Invoke(tier0Frame);
                    }
                    catch
                    {
                        // Keep sampler resilient against transient OS errors
                    }
                    continue;
                }

                FastTelemetrySnapshot? fastOut = null;
                bool launchLayer2 = false;
                Layer2Inputs? layer2Inputs = null;
                bool layer2HandedOff = false;

                try
                {
                    var governance = ReadGovernanceSummary();
                    lock (_sampleLock)
                    {
                        if (_paused) continue;
                        RunTier1Layer1TickLocked(governance, out fastOut, out launchLayer2, out layer2Inputs);
                    }

                    if (fastOut != null && !_paused && !_disposed)
                    {
                        try
                        {
                            FastFrameCaptured?.Invoke(fastOut);
                        }
                        catch
                        {
                            // Keep Layer 2 scheduling resilient even if a fast-frame subscriber throws
                        }
                    }

                    if (launchLayer2)
                    {
                        if (layer2Inputs != null && !_paused && !_disposed)
                        {
                            try
                            {
                                LaunchLayer2ScanAsync(layer2Inputs);
                                layer2HandedOff = true;
                            }
                            catch
                            {
                                Interlocked.Exchange(ref _procScanRunning, 0);
                            }
                        }
                        else
                        {
                            Interlocked.Exchange(ref _procScanRunning, 0);
                        }
                    }
                }
                catch
                {
                    if (launchLayer2 && !layer2HandedOff)
                    {
                        Interlocked.Exchange(ref _procScanRunning, 0);
                    }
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
        FullCapturedFrame frame;
        GovernanceInputSnapshot? pending;
        bool scanned;
        var governance = ReadGovernanceSummary();
        lock (_sampleLock)
        {
            frame = SampleOnceLocked(forceProcessScan, governance, forceCommitHistory: true, out pending, out scanned);
        }
        PublishGovernance(pending);
        if (scanned) ProcessScanCompleted?.Invoke(frame.AllProcesses, frame.ProcessScanStartTicks);
        return frame;
    }

    private void PublishGovernance(GovernanceInputSnapshot? pending)
    {
        if (pending == null || _disposed) return;
        try { GovernanceSnapshotCaptured?.Invoke(pending); }
        catch (Exception ex) { Trace.TraceWarning("Governance subscriber: {0}", ex.GetType().Name); }
    }

    private sealed record Layer2Inputs(
        long FrameSeq,
        long StartTicks,
        long UtcMs,
        long TickMs,
        string TimeLabel,
        double DtSec,
        double Wall100ns,
        CpuTelemetry Cpu,
        PdhSampleResult Pdh,
        DiskTelemetry Disk,
        NetworkTelemetry Net,
        GpuTelemetry Gpu,
        bool FireFrameCaptured);

    private readonly record struct Layer1Sensors(
        long SwStart,
        long NowUtcMs,
        long NowTickMs,
        string TimeLabel,
        double DtSec,
        double Wall100ns,
        CpuTelemetry Cpu,
        PdhSampleResult Pdh,
        DiskTelemetry Disk,
        NetworkTelemetry Net,
        GpuTelemetry Gpu,
        double PhysNetMbps,
        double AvgRecentNetMbps);

    private Layer1Sensors CollectLayer1SensorsLocked(bool isTier1, bool synchronousPdh, bool triggerConnRefresh)
    {
        long swStart = Stopwatch.GetTimestamp();
        long nowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long nowTickMs = Environment.TickCount64;
        string timeLabel = DateTime.Now.ToString("HH:mm:ss");

        double dtSec = _prevTimestampTicks > 0
            ? Math.Max(0.05, (swStart - _prevTimestampTicks) / (double)Stopwatch.Frequency)
            : 1.0;
        _prevTimestampTicks = swStart;
        double wall100ns = dtSec * 10_000_000.0;
        _tickCounter++;

        // Manage ETW lifecycle with Tier-0 20s grace gating
        ManageEtwLifecycle(isTier1, nowTickMs);

        // Single-harvest boundary: ONLY Layer 1 harvests PID raw deltas into the 1000ms rolling byte window
        EtwPidDeltaBatch? rawPidHarvest = _etw.IsActive ? _etw.HarvestPidDeltaBytes() : null;
        if (rawPidHarvest != null)
        {
            _etwWindow.Push(rawPidHarvest, nowTickMs, Math.Clamp((long)Math.Round(dtSec * 1000.0), 50, 1000));
            var smoothed = _etwWindow.GetSmoothedRates(nowTickMs, out double smoothedEventsPerSec);
            _latestSmoothedPidRates = smoothed;
            _etw.RecordEventsPerSec(smoothedEventsPerSec);
        }
        else if (!_etw.IsActive && _latestSmoothedPidRates.Count > 0)
        {
            _latestSmoothedPidRates = new Dictionary<uint, PidNetRate>(0);
        }

        // 1. CPU per-core performance via NtQuerySystemInformation(8) (~0.1ms)
        int cpuRead = _ntReader.ReadProcessorPerformance(_currCpuPerf);

        // 2. Fast English PDH counters: synchronous on cold start or forced process scan, otherwise async Layer 3 >= 500ms (Tier-1) / 1000ms (Tier-0)
        PdhSampleResult pdhRes;
        var cachedPdh = _cachedFastPdh;
        if (cachedPdh == null || synchronousPdh)
        {
            pdhRes = _pdh.CollectFast();
            _cachedFastPdh = pdhRes;
            Volatile.Write(ref _lastFastPdhTickMs, nowTickMs);
        }
        else
        {
            pdhRes = cachedPdh;
        }

        // 3. Compute exact CPU per-core and aggregate metrics (with 300ms 4-slot sliding window when Tier-1 < 300ms)
        var cpuTelemetry = ComputeCpuTelemetry(cpuRead, pdhRes, isTier1, swStart);
        if (_hardwareViewActive && isTier1)
        {
            cpuTelemetry = InjectCpuThermal(cpuTelemetry, _cachedCpuThermal);
        }

        // 4. Compute disk telemetry from cached Layer 3 drive space + disk PDH (refreshes scheduled post-measurement)
        var diskTelemetry = ComputeDiskTelemetry(pdhRes);
        if (_hardwareViewActive && isTier1)
        {
            diskTelemetry = InjectDiskTemps(diskTelemetry, _cachedDiskTemps);
        }

        // 5. Network & GPU telemetry (Layer 3 background refreshes scheduled post-measurement)

        var netTelemetry = _cachedNetTelemetry with
        {
            IsElevated = _etw.IsElevated,
            PerProcessNetStatus = _etw.Status,
            PerProcessNetError = _etw.LastError,
            EtwEventsLost = rawPidHarvest?.EventsLost ?? _etw.EventsLost,
            EtwEventsPerSec = _etw.IsActive ? _etwWindow.CurrentEventsPerSec : 0
        };

        double physNetMbps = netTelemetry.PhysicalDownMbps + netTelemetry.PhysicalUpMbps;
        double avgRecentNetMbps = GetRecentNetAverageMbps();

        // Lock-free read of isolated async GPU sampler (zero PDH/NVML work on Layer-1)
        GpuTelemetry gpuTelemetry = (_hardwareViewActive && isTier1) ? _gpuSampler.Latest : GpuTelemetry.Disabled;

        return new Layer1Sensors(
            swStart, nowUtcMs, nowTickMs, timeLabel, dtSec, wall100ns,
            cpuTelemetry, pdhRes, diskTelemetry, netTelemetry, gpuTelemetry,
            physNetMbps, avgRecentNetMbps);
    }

    private void TriggerFastPdhRefreshIfDue(bool isTier1, long nowTickMs)
    {
        if (_disposed) return;
        const long cadenceMs = 1000;
        if (nowTickMs - Volatile.Read(ref _lastFastPdhTickMs) < cadenceMs)
            return;

        if (Interlocked.CompareExchange(ref _fastPdhRefreshRunning, 1, 0) != 0)
            return;

        Volatile.Write(ref _lastFastPdhTickMs, nowTickMs);
        _ = Task.Run(() =>
        {
            try
            {
                if (!_disposed)
                {
                    var fast = _pdh.CollectFast();
                    if (!_disposed) _cachedFastPdh = fast;
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _fastPdhRefreshRunning, 0);
            }
        });
    }

    private FullCapturedFrame RunTier0Tick(long nowTick)
    {
        FullCapturedFrame frame;
        GovernanceInputSnapshot? pending;
        var governance = ReadGovernanceSummary();
        lock (_sampleLock)
        {
            frame = RunTier0TickLocked(nowTick, governance);
            pending = ScanGovernanceIfDueLocked(nowTick, frame);
        }
        PublishGovernance(pending);
        return frame;
    }

    private FullCapturedFrame RunTier0TickLocked(long nowTick, GovernanceSummarySnapshot? governance)
    {
        var s = CollectLayer1SensorsLocked(isTier1: false, synchronousPdh: false, triggerConnRefresh: false);

        var memTelemetry = ComputeMemoryTelemetryWithPerf(s.Pdh, 0, 0, 0, null,
            out int procCountOut, out int totalThreads, out uint totalHandles);
        var (healthLevel, healthReason) = EvaluateHealth(s.Cpu, memTelemetry, s.Disk);

        bool rawSpikeCondition =
            s.Cpu.TimePct >= 85.0 ||
            memTelemetry.CommitPct >= 88.0 ||
            (s.Disk.TotalReadMbSec + s.Disk.TotalWriteMbSec) >= 400.0 ||
            IsNetSpikeCondition(s.PhysNetMbps, s.AvgRecentNetMbps);
        bool spikeTriggered = rawSpikeCondition && (s.NowTickMs - _lastTier0SpikeScanTick >= 15_000);
        if (spikeTriggered)
        {
            _lastTier0SpikeScanTick = s.NowTickMs;
            var tier0Spike = DetectTier0SystemSpike(
                s.NowUtcMs, s.TimeLabel, s.Cpu, memTelemetry, s.Disk, s.Net, s.AvgRecentNetMbps);
            MergePendingSpike(tier0Spike);
        }

        CommitHistoryIfDue(
            s.NowUtcMs, s.NowTickMs, s.TimeLabel, s.Cpu, memTelemetry, s.Disk, s.Net,
            s.PhysNetMbps, governance, allowReuseLastTopProcs: false, forceCommit: false);

        var selfOverhead = MeasureSelfOverhead(s.SwStart, procSelfCpuPct: 0, hostWsMb: 0, webViewWsMb: 0, webViewCount: 0, measureSelfProcessFallback: true);
        ScheduleLayer3BackgroundRefreshes(isTier1: false, scheduleFastPdh: true, s.NowTickMs, triggerConnRefresh: false);
        long frameSeq = Interlocked.Increment(ref _frameSeq);

        var captured = new FullCapturedFrame(
            TimestampMs: s.NowUtcMs,
            TimeLabel: s.TimeLabel,
            TotalProcessCount: procCountOut,
            TotalThreadCount: totalThreads,
            TotalHandleCount: totalHandles,
            HealthLevel: healthLevel,
            HealthReason: healthReason,
            Cpu: s.Cpu,
            Memory: memTelemetry,
            Disk: s.Disk,
            Network: s.Net,
            Gpu: s.Gpu,
            Self: selfOverhead,
            AllProcesses: Array.Empty<ProcessEntry>(),
            FrameSeq: frameSeq);

        lock (_stateLock)
        {
            if (_paused) return captured;
            _latestFrame = _hardwareViewActive
                ? captured
                : captured with
                {
                    Cpu = StripCpuTemperatures(captured.Cpu),
                    Disk = StripDiskTemperatures(captured.Disk),
                    Gpu = new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>())
                };
        }

        // Independent of ETW/elevation: trim Tier-1 working buffers after 20s Tier-0 idle grace
        if (!(_tier1Active || _flyoutVisible || _governanceActive))
        {
            long idleSince = Volatile.Read(ref _tier0IdleSinceTick);
            if (idleSince == 0)
            {
                Volatile.Write(ref _tier0IdleSinceTick, nowTick);
            }
            else if (Volatile.Read(ref _tier1BuffersTrimmed) == 0 && (nowTick - idleSince) >= Tier0EtwGraceMs)
            {
                TrimTier1WorkingBuffers();
            }
        }

        return captured;
    }

    /// <summary>
    /// Releases Tier-1/Layer-2 native & managed working buffers after Tier-0 idle grace.
    /// Enforces strict unidirectional lock order (_sampleLock -> _procScanLock -> _stateLock) with
    /// zero-blocking TryEnter on _procScanLock and double-checked inactive state guards.
    /// </summary>
    internal bool TrimTier1WorkingBuffers()
    {
        if (_disposed || _tier1Active || _flyoutVisible || _governanceActive || Volatile.Read(ref _procScanRunning) != 0)
            return false;

        bool procLockTaken = false;
        try
        {
            Monitor.TryEnter(_procScanLock, ref procLockTaken);
            if (!procLockTaken)
                return false;

            if (_disposed || _tier1Active || _flyoutVisible || _governanceActive || Volatile.Read(ref _procScanRunning) != 0)
                return false;

            _ntReader.ReleaseProcessBuffer();
            _rawProcBuf.Clear();
            if (_rawProcBuf.Capacity > 64) _rawProcBuf.Capacity = 0;
            _prevProcs.Clear();
            _prevProcs.TrimExcess();
            _procHistory.Clear();
            _procHistory.TrimExcess();
            _procIdentityCache.Clear();
            _procIdentityCache.TrimExcess();
            _pruneProcKeysScratch.Clear();
            _pruneProcKeysScratch.TrimExcess();
            _latestPidNameMap = new Dictionary<uint, string>(0);
            _net.TrimConnectionBuffer();
        }
        finally
        {
            if (procLockTaken) Monitor.Exit(_procScanLock);
        }

        lock (_stateLock)
        {
            if (_disposed || _tier1Active || _flyoutVisible || _governanceActive || _paused)
                return false;

            _latestAllProcesses = Array.Empty<ProcessEntry>();
            if (_latestFrame != null && _latestFrame.AllProcesses.Count > 0)
            {
                _latestFrame = _latestFrame with { AllProcesses = Array.Empty<ProcessEntry>() };
            }
            _stabilizer.TrimBuffers();
            Interlocked.Exchange(ref _tier1BuffersTrimmed, 1);
        }

        if (!_disposed && !_tier1Active && !_flyoutVisible && !_governanceActive)
        {
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);
                Kernel32Api.SetProcessWorkingSetSizeEx(
                    Kernel32Api.GetCurrentProcess(),
                    unchecked((nuint)(nint)(-1)),
                    unchecked((nuint)(nint)(-1)),
                    0);
            }
            catch
            {
            }
        }

        return true;
    }

    private void RunTier1Layer1TickLocked(
        GovernanceSummarySnapshot? governance,
        out FastTelemetrySnapshot? fastOut,
        out bool launchLayer2,
        out Layer2Inputs? layer2Inputs)
    {
        fastOut = null;
        launchLayer2 = false;
        layer2Inputs = null;
        Interlocked.Exchange(ref _tier1BuffersTrimmed, 0);

        var s = CollectLayer1SensorsLocked(isTier1: true, synchronousPdh: false, triggerConnRefresh: true);

        var memTelemetry = ComputeMemoryTelemetry(
            s.Pdh,
            _lastMemCompBytes,
            _lastInversionCount,
            _lastTopInversionRatio,
            _lastTopInversionName);

        var (healthLevel, healthReason) = EvaluateHealth(s.Cpu, memTelemetry, s.Disk);

        var layer1Spike = DetectTier0SystemSpike(
            s.NowUtcMs, s.TimeLabel, s.Cpu, memTelemetry, s.Disk, s.Net, s.AvgRecentNetMbps);
        MergePendingSpike(layer1Spike);

        CommitHistoryIfDue(
            s.NowUtcMs, s.NowTickMs, s.TimeLabel, s.Cpu, memTelemetry, s.Disk, s.Net,
            s.PhysNetMbps, governance, allowReuseLastTopProcs: true, forceCommit: false);

        double layer1Ms = (Stopwatch.GetTimestamp() - s.SwStart) * 1000.0 / Stopwatch.Frequency;
        RecordSampleDurationAndGetP95(layer1Ms);
        ScheduleLayer3BackgroundRefreshes(isTier1: true, scheduleFastPdh: true, s.NowTickMs, triggerConnRefresh: true);

        int tUi = Math.Clamp(_sampleIntervalMs, 100, 5000);
        int uiTol = Math.Min(25, Math.Max(4, tUi / 10));
        long lastUiPushTickMs = Volatile.Read(ref _lastUiPushTickMs);
        bool uiDue = lastUiPushTickMs == 0 || (s.NowTickMs - lastUiPushTickMs + uiTol >= tUi);
        long lastProcScanTickMs = Volatile.Read(ref _lastProcScanTickMs);
        if (!uiDue)
        {
            if (_governanceActive && (lastProcScanTickMs == 0 || s.NowTickMs - lastProcScanTickMs >= 1950) &&
                Interlocked.CompareExchange(ref _procScanRunning, 1, 0) == 0)
            {
                Volatile.Write(ref _lastProcScanTickMs, s.NowTickMs);
                launchLayer2 = true;
                long layer2Seq = Interlocked.Increment(ref _frameSeq);
                layer2Inputs = new Layer2Inputs(
                    layer2Seq, s.SwStart, s.NowUtcMs, s.NowTickMs, s.TimeLabel,
                    s.DtSec, s.Wall100ns, s.Cpu, s.Pdh, s.Disk, s.Net, s.Gpu,
                    FireFrameCaptured: false);
            }
            return;
        }

        Volatile.Write(ref _lastUiPushTickMs, s.NowTickMs);

        int scanBudgetCap = tUi < 500 ? 650 : 950;
        int adaptiveScanFloor = Math.Min(scanBudgetCap, Math.Max(200, (int)Math.Ceiling(_ewmaProcScanMs * 5.0)));
        int baseTProc = Math.Clamp(Math.Max(tUi, adaptiveScanFloor), 200, 5000);
        int tProc = ComputeEffectiveLayer2IntervalMs(baseTProc, _activeView, _flyoutVisible);
        if (_governanceActive && tProc > 2000) tProc = 2000;
        int procTol = Math.Min(25, Math.Max(8, tProc / 10));
        bool procDue = lastProcScanTickMs == 0 || (s.NowTickMs - lastProcScanTickMs + procTol >= tProc);

        if (procDue && Interlocked.CompareExchange(ref _procScanRunning, 1, 0) == 0)
        {
            Volatile.Write(ref _lastProcScanTickMs, s.NowTickMs);
            launchLayer2 = true;
            long layer2Seq = Interlocked.Increment(ref _frameSeq);
            layer2Inputs = new Layer2Inputs(
                layer2Seq, s.SwStart, s.NowUtcMs, s.NowTickMs, s.TimeLabel,
                s.DtSec, s.Wall100ns, s.Cpu, s.Pdh, s.Disk, s.Net, s.Gpu,
                FireFrameCaptured: true);
        }

        if (tUi < 500 || !launchLayer2)
        {
            try
            {
                long fastSeq = Interlocked.Increment(ref _frameSeq);
                IReadOnlyDictionary<string, double[]>? pidNetRates = null;
                if (tUi < 250 && _etw.IsActive)
                {
                    var rates = _latestSmoothedPidRates;
                    if (rates.Count > 0)
                    {
                        var dict = new Dictionary<string, double[]>();
                        foreach (var kv in rates)
                        {
                            if (kv.Value.PhysDownBytesSec >= 1.0 ||
                                kv.Value.PhysUpBytesSec >= 1.0 ||
                                kv.Value.LoopbackBytesSec >= 1.0)
                            {
                                dict[kv.Key.ToString(CultureInfo.InvariantCulture)] = new[]
                                {
                                    Math.Round(kv.Value.PhysDownBytesSec, 1),
                                    Math.Round(kv.Value.PhysUpBytesSec, 1),
                                    Math.Round(kv.Value.LoopbackBytesSec, 1)
                                };
                            }
                        }
                        if (dict.Count > 0) pidNetRates = dict;
                    }
                }

                fastOut = new FastTelemetrySnapshot(
                    FrameSeq: fastSeq,
                    TimestampMs: s.NowUtcMs,
                    TimeLabel: s.TimeLabel,
                    HealthLevel: healthLevel,
                    HealthReason: healthReason,
                    Cpu: s.Cpu,
                    Memory: memTelemetry,
                    Disk: s.Disk,
                    Network: s.Net with { Connections = Array.Empty<NetworkConnectionEntry>() },
                    PidNetRates: pidNetRates);
            }
            catch
            {
                if (launchLayer2)
                {
                    Interlocked.Exchange(ref _procScanRunning, 0);
                    launchLayer2 = false;
                    layer2Inputs = null;
                }
                throw;
            }
        }
    }

    private void LaunchLayer2ScanAsync(Layer2Inputs inputs)
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed || _paused) return;
                long procStart = Stopwatch.GetTimestamp();
                FullCapturedFrame frame;
                GovernanceInputSnapshot? pending;
                lock (_procScanLock)
                {
                    frame = BuildFullFrameWithProcessScanLocked(
                        inputs.FrameSeq,
                        inputs.StartTicks, inputs.UtcMs, inputs.TickMs, inputs.TimeLabel,
                        inputs.DtSec, inputs.Wall100ns, inputs.Cpu, inputs.Pdh,
                        inputs.Disk, inputs.Net, inputs.Gpu,
                        forceCommitHistory: false,
                        triggerTier1Extras: false,
                        out var scanSpike, out pending,
                        respectPaused: true);
                    MergePendingSpike(scanSpike);
                }

                double scanMs = (Stopwatch.GetTimestamp() - procStart) * 1000.0 / Stopwatch.Frequency;
                _ewmaProcScanMs = (_ewmaProcScanMs * 0.75) + (scanMs * 0.25);
                PublishGovernance(pending);
                if (pending is { IsCompleteProcessScan: false }) return;

                if (!_disposed && !_paused)
                {
                    try { ProcessScanCompleted?.Invoke(frame.AllProcesses, frame.ProcessScanStartTicks); } catch { }
                    if (inputs.FireFrameCaptured && !_paused)
                    {
                        try { FrameCaptured?.Invoke(frame); } catch { }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _procScanRunning, 0);
            }
        });
    }

    private FullCapturedFrame SampleOnceLocked(bool forceProcessScan, GovernanceSummarySnapshot? governance, bool forceCommitHistory,
        out GovernanceInputSnapshot? pending, out bool scanned)
    {
        scanned = false;
        bool isolate = _paused && _governanceActive;
        if (isolate && !forceProcessScan && GetLatestRawFrame() is { } frozen)
        {
            pending = ScanGovernanceIfDueLocked(Environment.TickCount64, null);
            return frozen;
        }
        bool isTier1 = !isolate && (_tier1Active || _flyoutVisible);
        bool needFullProcs = forceProcessScan || isTier1;
        var s = CollectLayer1SensorsLocked(isTier1, synchronousPdh: forceProcessScan, triggerConnRefresh: false);

        if (needFullProcs)
        {
            Interlocked.Exchange(ref _tier1BuffersTrimmed, 0);
            long scanFrameSeq = Interlocked.Increment(ref _frameSeq);
            FullCapturedFrame frame;
            lock (_procScanLock)
            {
                frame = BuildFullFrameWithProcessScanLocked(
                    scanFrameSeq,
                    s.SwStart, s.NowUtcMs, s.NowTickMs, s.TimeLabel,
                    s.DtSec, s.Wall100ns, s.Cpu, s.Pdh, s.Disk, s.Net, s.Gpu,
                    forceCommitHistory, triggerTier1Extras: isTier1, out var scanSpike, out pending,
                    respectPaused: _governanceActive);
                MergePendingSpike(scanSpike);
            }
            if (pending is { IsCompleteProcessScan: false } || isolate || (_paused && _governanceActive))
                return frame;
            scanned = true;
            CommitHistoryIfDue(
                s.NowUtcMs, s.NowTickMs, s.TimeLabel, s.Cpu, frame.Memory, s.Disk, s.Net,
                s.PhysNetMbps, governance, allowReuseLastTopProcs: true, forceCommit: forceCommitHistory);
            ScheduleLayer3BackgroundRefreshes(isTier1, scheduleFastPdh: !forceProcessScan, s.NowTickMs, triggerConnRefresh: false);
            return frame;
        }

        var memTelemetry = ComputeMemoryTelemetryWithPerf(s.Pdh, 0, 0, 0, null,
            out int procCountOut, out int totalThreads, out uint totalHandles);
        var (healthLevel, healthReason) = EvaluateHealth(s.Cpu, memTelemetry, s.Disk);

        bool rawSpikeCondition =
            s.Cpu.TimePct >= 85.0 ||
            memTelemetry.CommitPct >= 88.0 ||
            (s.Disk.TotalReadMbSec + s.Disk.TotalWriteMbSec) >= 400.0 ||
            IsNetSpikeCondition(s.PhysNetMbps, s.AvgRecentNetMbps);
        bool spikeTriggered = rawSpikeCondition && (s.NowTickMs - _lastTier0SpikeScanTick >= 15_000);
        if (spikeTriggered)
        {
            _lastTier0SpikeScanTick = s.NowTickMs;
            var tier0Spike = DetectTier0SystemSpike(
                s.NowUtcMs, s.TimeLabel, s.Cpu, memTelemetry, s.Disk, s.Net, s.AvgRecentNetMbps);
            MergePendingSpike(tier0Spike);
        }

        CommitHistoryIfDue(
            s.NowUtcMs, s.NowTickMs, s.TimeLabel, s.Cpu, memTelemetry, s.Disk, s.Net,
            s.PhysNetMbps, governance, allowReuseLastTopProcs: false, forceCommit: forceCommitHistory);

        var selfOverhead = MeasureSelfOverhead(s.SwStart, procSelfCpuPct: 0, hostWsMb: 0, webViewWsMb: 0, webViewCount: 0, measureSelfProcessFallback: true);
        ScheduleLayer3BackgroundRefreshes(isTier1, scheduleFastPdh: !forceProcessScan, s.NowTickMs, triggerConnRefresh: false);
        long frameSeq = Interlocked.Increment(ref _frameSeq);

        var captured = new FullCapturedFrame(
            TimestampMs: s.NowUtcMs,
            TimeLabel: s.TimeLabel,
            TotalProcessCount: procCountOut,
            TotalThreadCount: totalThreads,
            TotalHandleCount: totalHandles,
            HealthLevel: healthLevel,
            HealthReason: healthReason,
            Cpu: s.Cpu,
            Memory: memTelemetry,
            Disk: s.Disk,
            Network: s.Net,
            Gpu: s.Gpu,
            Self: selfOverhead,
            AllProcesses: Array.Empty<ProcessEntry>(),
            FrameSeq: frameSeq);

        lock (_stateLock)
        {
            if (!(_paused && _governanceActive))
            {
                _latestFrame = _hardwareViewActive
                    ? captured
                    : captured with
                    {
                        Cpu = StripCpuTemperatures(captured.Cpu),
                        Disk = StripDiskTemperatures(captured.Disk),
                        Gpu = new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>())
                    };
            }
        }
        pending = ScanGovernanceIfDueLocked(s.NowTickMs, captured);
        return captured;
    }

    // Called under _sampleLock. Tier-0 reuses Layer 1; while paused only CPU
    // and physical memory are sampled. No UI publication, replay or SCM/ETW work.
    private GovernanceInputSnapshot? ScanGovernanceIfDueLocked(long nowTick, FullCapturedFrame? frame)
    {
        if (!_governanceActive || _disposed) return null;
        lock (_procScanLock)
        {
            long last = Volatile.Read(ref _lastGovernanceTickMs);
            if (!_governanceActive || _disposed || (last != 0 && nowTick - last < 2000)) return null;
            Volatile.Write(ref _lastGovernanceTickMs, nowTick);
            Interlocked.Exchange(ref _tier1BuffersTrimmed, 0);
            long utc = frame?.TimestampMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            CpuTelemetry cpu;
            double used;
            if (frame != null)
            {
                cpu = frame.Cpu;
                used = frame.Memory.PhysicalUsedPct;
            }
            else
            {
                var pdh = _cachedFastPdh ??= _pdh.CollectFast();
                cpu = ComputeCpuTelemetry(_ntReader.ReadProcessorPerformance(_currCpuPerf),
                    pdh, false, Stopwatch.GetTimestamp());
                used = ComputeMemoryTelemetry(pdh, 0, 0, 0, null).PhysicalUsedPct;
            }
            var scan = ReadProcessesLocked(nowTick, 2, cpu, false, false, governanceOnly: true);
            return new GovernanceInputSnapshot(Interlocked.Increment(ref _frameSeq), utc, cpu.TimePct,
                used, scan.Complete, scan.Entries.AsReadOnly());
        }
    }

    private readonly record struct ProcessScan(
        List<ProcessEntry> Entries, bool Complete, long HistoryEpoch, double IntervalSec,
        int TotalThreads, uint TotalHandles, double MemCompBytes, int InversionCount,
        double TopInversionRatio, string? TopInversionName, double SelfCpu,
        double HostWsMb, double WebViewWsMb, int WebViewCount, long ScanStartTicks);

    private ProcessScan ReadProcessesLocked(long nowTickMs, double dtSec, CpuTelemetry cpuTelemetry,
        bool forceCommitHistory, bool triggerTier1Extras, bool governanceOnly)
    {
        long procScanTicks = Stopwatch.GetTimestamp();
        double procDtSec = _prevProcScanTicks > 0
            ? Math.Max(0.05, (procScanTicks - _prevProcScanTicks) / (double)Stopwatch.Frequency)
            : Math.Max(0.05, dtSec);
        double procWall100ns = procDtSec * 10_000_000.0;

        _ntReader.ReadAllProcesses(_rawProcBuf, out bool complete);
        if (!complete)
            return new ProcessScan(new(), false, 0, procDtSec, 0, 0, 0, 0, 0, null, 0, 0, 0, 0, 0);
        _prevProcScanTicks = procScanTicks;
        LastProcessScanDtSec = procDtSec;

        if (!governanceOnly)
        {
            var pidNameMap = new Dictionary<uint, string>(_rawProcBuf.Count);
            foreach (var r in _rawProcBuf) pidNameMap[r.Pid] = r.Name;
            _latestPidNameMap = pidNameMap;
            if (triggerTier1Extras)
            {
                _meta.TriggerServiceMapRefreshIfDue();
                TriggerConnectionsRefreshIfDue(pidNameMap, nowTickMs);
            }
        }

        var ownedPids = CollectOwnedPids(_rawProcBuf, _hostPid, unchecked((uint)_ownedWebViewBrowserPid));
        var aliveKeys = new HashSet<(uint Pid, long CreateTime)>(_rawProcBuf.Count);
        var allEntries = new List<ProcessEntry>(Math.Max(640, _rawProcBuf.Count));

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

        double utilScale = cpuTelemetry.TimePct > 1.0
            ? Math.Clamp(cpuTelemetry.UtilityPct / cpuTelemetry.TimePct, 0.5, 2.0)
            : 1.0;

        var pidNetRates = governanceOnly ? null : _latestSmoothedPidRates;
        long procHistEpoch = Volatile.Read(ref _procHistoryEpoch);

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
                    coresUsed = (dUser + dKern) / procWall100ns;
                    coresUsed = Math.Clamp(coresUsed, 0.0, _topology.LogicalCoreCount);
                    cpuPct = (coresUsed / _topology.LogicalCoreCount) * 100.0;

                    long dRead = Math.Max(0, raw.ReadTransferBytes - prev.ReadTransferBytes);
                    long dWrite = Math.Max(0, raw.WriteTransferBytes - prev.WriteTransferBytes);
                    ioReadMbSec = dRead / (procDtSec * 1024.0 * 1024.0);
                    ioWriteMbSec = dWrite / (procDtSec * 1024.0 * 1024.0);

                    prevCpuPct = prev.LastCpuPct;
                    prevCommitMb = prev.LastCommitMb;
                }

                double netDownBps = 0, netUpBps = 0, netTotalBps = 0, netLoopBps = 0;
                if (pidNetRates != null && pidNetRates.TryGetValue(raw.Pid, out var nr))
                {
                    netDownBps = nr.PhysDownBytesSec;
                    netUpBps = nr.PhysUpBytesSec;
                    netTotalBps = nr.PhysTotalBytesSec;
                    netLoopBps = nr.LoopbackBytesSec;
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

                ProcHistoryRing? histRing = null;
                if (!governanceOnly)
                {
                    if (!_procHistory.TryGetValue(key, out histRing))
                    {
                        histRing = new ProcHistoryRing(ProcHistoryLength);
                        _procHistory[key] = histRing;
                    }
                    histRing.AccumulateSample(cpuPct, procHistEpoch, forceCommitHistory);
                }

                var meta = _meta.GetOrSchedule(raw.Pid, raw.CreateTime);
                string svcSummary = _meta.GetServiceSummaryForPid(raw.Pid);
                bool hasServices = svcSummary.Length > 0;
                bool metaResolved = meta != null;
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

                if (!_procIdentityCache.TryGetValue(key, out var procId) ||
                    procId.MetaResolved != metaResolved ||
                    procId.HasServices != hasServices ||
                    procId.IsCritical != isCritical ||
                    procId.IsSelfOrOwned != isSelfOrOwned)
                {
                    string procKeyStr = procId.Key ?? $"{raw.Pid}:{raw.CreateTime}";
                    string familyKeyStr = procId.FamilyKey ?? ProcessClassifier.GetFamilyKey(raw.Name);
                    string riskLevel = ProcessClassifier.GetRiskLevel(raw.Pid, raw.Name, isCritical, isSelfOrOwned);
                    string category = ProcessClassifier.ClassifyCategory(raw.Pid, raw.Name, meta?.ExePath ?? "", hasServices ? 1 : 0);
                    procId = new ProcIdentityCacheEntry(
                        procKeyStr, familyKeyStr, category, riskLevel,
                        metaResolved, hasServices, isCritical, isSelfOrOwned);
                    _procIdentityCache[key] = procId;
                }

                var netAgg = governanceOnly ? null : _net.GetProcessAggregate(raw.Pid);
                bool isEcoMode = raw.BasePriority <= 4 && raw.Pid > 4;

                var entry = new ProcessEntry(
                    Key: procId.Key,
                    Pid: raw.Pid,
                    ParentPid: raw.ParentPid,
                    CreateTime: raw.CreateTime,
                    Name: raw.Name,
                    FamilyKey: procId.FamilyKey,
                    Category: procId.Category,
                    RiskLevel: procId.RiskLevel,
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
                    CpuHist: Array.Empty<double>(),
                    NetDownBytesSec: Math.Round(netDownBps, 1),
                    NetUpBytesSec: Math.Round(netUpBps, 1),
                    NetTotalBytesSec: Math.Round(netTotalBps, 1),
                    NetLoopbackBytesSec: Math.Round(netLoopBps, 1),
                    RowState: "normal",
                    AffinityMask: meta?.AffinityMask ?? 0,
                    SparkPeak: Math.Round(histRing?.PeakCpu() ?? 0, 2));

                allEntries.Add(entry);

                _prevProcs[key] = new PrevProcSample(
                    raw.UserTime, raw.KernelTime, raw.ReadTransferBytes, raw.WriteTransferBytes,
                    cpuPct, commitMb, prevCpuPct, prevCommitMb);
            }

        PruneExitedProcessDictionaries(aliveKeys);
        _meta.PruneExited(aliveKeys);
        return new ProcessScan(allEntries, complete, procHistEpoch, procDtSec, totalThreads,
            totalHandles, memCompPrivateBytes, inversionCount, topInversionRatio, topInversionName,
            selfCpuSum, hostWsMb, webViewWsMb, webViewCount, procScanTicks);
    }

    private FullCapturedFrame BuildFullFrameWithProcessScanLocked(
        long preAllocatedFrameSeq,
        long swStart,
        long nowUtcMs,
        long nowTickMs,
        string timeLabel,
        double dtSec,
        double wall100ns,
        CpuTelemetry cpuTelemetry,
        PdhSampleResult pdhRes,
        DiskTelemetry diskTelemetry,
        NetworkTelemetry netTelemetry,
        GpuTelemetry gpuTelemetry,
        bool forceCommitHistory,
        bool triggerTier1Extras,
        out SpikeEvent? detectedSpike,
        out GovernanceInputSnapshot? pending,
        bool respectPaused = false)
    {
        var (allEntries, complete, procHistEpoch, procDtSec, totalThreads, totalHandles,
            memCompPrivateBytes, inversionCount, topInversionRatio, topInversionName,
            selfCpuSum, hostWsMb, webViewWsMb, webViewCount, procScanStartTicks) =
            ReadProcessesLocked(nowTickMs, dtSec, cpuTelemetry, forceCommitHistory, triggerTier1Extras,
                governanceOnly: respectPaused && _paused);

        _lastMemCompBytes = memCompPrivateBytes;
        _lastInversionCount = inversionCount;
        _lastTopInversionRatio = topInversionRatio;
        _lastTopInversionName = topInversionName;

        var memTelemetry = ComputeMemoryTelemetry(pdhRes, memCompPrivateBytes, inversionCount, topInversionRatio, topInversionName);
        // ProcessEntry is a record; CpuHist here is always Array.Empty<double>().
        // Copy the container before exposing the UI list to any other consumers.
        pending = !complete || GovernanceSnapshotCaptured != null
            ? new GovernanceInputSnapshot(preAllocatedFrameSeq, nowUtcMs, cpuTelemetry.TimePct,
                memTelemetry.PhysicalUsedPct, complete, Array.AsReadOnly(allEntries.ToArray()))
            : null;
        if (_governanceActive) Volatile.Write(ref _lastGovernanceTickMs, nowTickMs);
        var (healthLevel, healthReason) = EvaluateHealth(cpuTelemetry, memTelemetry, diskTelemetry);

        double avgRecentNetMbps = GetRecentNetAverageMbps();
        detectedSpike = complete ? DetectSpike(nowUtcMs, timeLabel, cpuTelemetry, memTelemetry, diskTelemetry, netTelemetry, avgRecentNetMbps, allEntries) : null;

        long nextCommit = Volatile.Read(ref _nextHistoryCommitTickMs);
        bool dueForHistorySlice = complete && (!respectPaused || !_paused) && (
            forceCommitHistory ||
            nextCommit == 0 ||
            (procHistEpoch != Volatile.Read(ref _lastHistorySliceEpoch) &&
             (nextCommit - nowTickMs <= 550 || procDtSec >= 0.85)));
        List<HistoryTopProcess>? historySlice = null;
        if (dueForHistorySlice)
        {
            historySlice = BuildHistoryProcessSlice(allEntries);
            Volatile.Write(ref _lastHistorySliceEpoch, procHistEpoch);
        }

        var selfOverhead = MeasureSelfOverhead(swStart, selfCpuSum, hostWsMb, webViewWsMb, webViewCount, measureSelfProcessFallback: false);
        long frameSeq = preAllocatedFrameSeq;

        var captured = new FullCapturedFrame(
            TimestampMs: nowUtcMs,
            TimeLabel: timeLabel,
            TotalProcessCount: allEntries.Count,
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
            AllProcesses: allEntries,
            FrameSeq: frameSeq,
            ProcessScanStartTicks: procScanStartTicks);

        lock (_stateLock)
        {
            if (complete && (!respectPaused || !_paused))
            {
                _latestFrame = _hardwareViewActive
                    ? captured
                    : captured with
                    {
                        Cpu = StripCpuTemperatures(captured.Cpu),
                        Disk = StripDiskTemperatures(captured.Disk),
                        Gpu = new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>())
                    };
                _latestAllProcesses = allEntries;
                if (historySlice != null)
                {
                    lock (_histLock)
                    {
                        _lastHistoryTopProcesses = historySlice;
                    }
                }
            }
        }

        return captured;
    }

    private SelfOverheadTelemetry MeasureSelfOverhead(
        long swStart,
        double procSelfCpuPct,
        double hostWsMb,
        double webViewWsMb,
        int webViewCount,
        bool measureSelfProcessFallback)
    {
        double sampleMs = (Stopwatch.GetTimestamp() - swStart) * 1000.0 / Stopwatch.Frequency;
        double sampleP95 = RecordSampleDurationAndGetP95(sampleMs);

        if (measureSelfProcessFallback)
        {
            IntPtr hSelf = Kernel32Api.GetCurrentProcess();
            uint cbEx2 = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX2>();
            var pmcEx2 = new PROCESS_MEMORY_COUNTERS_EX2 { cb = cbEx2 };
            long? privateBytes = null;
            try
            {
                if (Kernel32Api.K32GetProcessMemoryInfo(hSelf, ref pmcEx2, cbEx2) &&
                    pmcEx2.cb == cbEx2 && pmcEx2.PrivateWorkingSetSize > 0)
                    privateBytes = (long)pmcEx2.PrivateWorkingSetSize;
            }
            catch (EntryPointNotFoundException) { /* Older kernel32: use class 5 below. */ }
            // PrivateUsage is committed memory, not resident private pages.
            privateBytes ??= _ntReader.TryReadSelfPrivateWorkingSetBytes();
            hostWsMb = (privateBytes ?? 0) / (1024.0 * 1024.0);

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
                        procSelfCpuPct = (d100ns / (selfDt100ns * _topology.LogicalCoreCount)) * 100.0;
                    }
                }
                _prevSelfProcCpu100ns = cur100ns;
                _prevSelfCpuTicks = nowTicks;
            }
        }

        IntPtr hCur = Kernel32Api.GetCurrentProcess();
        uint gdi = User32Api.GetGuiResources(hCur, NativeConstants.GR_GDIOBJECTS);
        uint usr = User32Api.GetGuiResources(hCur, NativeConstants.GR_USEROBJECTS);
        Kernel32Api.GetProcessHandleCount(hCur, out uint hCount);

        return new SelfOverheadTelemetry(
            HostPid: _hostPid,
            SelfCpuPct: Math.Round(procSelfCpuPct, 2),
            HostPrivateWsMb: Math.Round(hostWsMb, 1),
            WebViewPrivateWsMb: Math.Round(webViewWsMb, 1),
            WebViewProcessCount: webViewCount,
            SampleDurationMs: Math.Round(sampleMs, 2),
            SampleP95Ms: Math.Round(sampleP95, 2),
            GdiObjects: gdi,
            UserObjects: usr,
            HandleCount: hCount);
    }

    private void MergePendingSpike(SpikeEvent? candidate)
    {
        if (candidate == null || _paused) return;
        lock (_histLock)
        {
            _pendingHistorySpike = PickStickySpike(_pendingHistorySpike, candidate);
        }
    }

    private static int SpikeKindRank(string? kind) => (kind ?? "").ToUpperInvariant() switch
    {
        "CPU" => 3,
        "COMMIT" => 3,
        "MEM" => 3,
        "DISK" => 2,
        "NET" => 1,
        _ => 0
    };

    private static SpikeEvent PickStickySpike(SpikeEvent? existing, SpikeEvent candidate)
    {
        if (existing == null) return candidate;
        int exRank = SpikeKindRank(existing.Kind);
        int caRank = SpikeKindRank(candidate.Kind);
        if (caRank > exRank) return candidate;
        if (caRank == exRank && candidate.Value >= existing.Value) return candidate;
        return existing;
    }

    private void CommitHistoryIfDue(
        long nowUtcMs,
        long nowTickMs,
        string timeLabel,
        CpuTelemetry cpuTelemetry,
        MemoryTelemetry memTelemetry,
        DiskTelemetry diskTelemetry,
        NetworkTelemetry netTelemetry,
        double physNetMbps,
        GovernanceSummarySnapshot? governance,
        bool allowReuseLastTopProcs,
        bool forceCommit)
    {
        if (_paused && (!forceCommit || _governanceActive)) return;
        if (!forceCommit && _nextHistoryCommitTickMs != 0 && (nowTickMs + 30 < _nextHistoryCommitTickMs))
            return;

        if (_nextHistoryCommitTickMs == 0)
            Volatile.Write(ref _nextHistoryCommitTickMs, nowTickMs + 1000);
        else if (!forceCommit)
            Volatile.Write(ref _nextHistoryCommitTickMs, Math.Max(nowTickMs + 970, _nextHistoryCommitTickMs + 1000));
        else
            Volatile.Write(ref _nextHistoryCommitTickMs, nowTickMs + 1000);

        // 1Hz wall-clock invariant for 10s moving-average baseline & process sparkline epochs
        RecordRecentNetMbps(physNetMbps);
        Interlocked.Increment(ref _procHistoryEpoch);

        SpikeEvent? spike;
        List<HistoryTopProcess> topProcs;
        lock (_histLock)
        {
            spike = _pendingHistorySpike;
            _pendingHistorySpike = null;

            if (allowReuseLastTopProcs && _lastHistoryTopProcesses.Count > 0)
            {
                var rates = _latestSmoothedPidRates;
                topProcs = new List<HistoryTopProcess>(_lastHistoryTopProcesses.Count);
                foreach (var hp in _lastHistoryTopProcesses)
                {
                    if (rates.TryGetValue(hp.Pid, out var nr))
                    {
                        topProcs.Add(hp with
                        {
                            NetDownBytesSec = Math.Round(nr.PhysDownBytesSec, 1),
                            NetUpBytesSec = Math.Round(nr.PhysUpBytesSec, 1),
                            NetLoopbackBytesSec = Math.Round(nr.LoopbackBytesSec, 1)
                        });
                    }
                    else
                    {
                        topProcs.Add(hp);
                    }
                }
            }
            else
            {
                topProcs = new List<HistoryTopProcess>(0);
            }
        }

        var responsiveness = _responsiveness.GetSnapshot();
        var tickSummary = new HistoryTickSummary(
            TimestampMs: nowUtcMs,
            TimeLabel: timeLabel,
            CpuTimePct: cpuTelemetry.TimePct,
            CpuUtilityPct: cpuTelemetry.UtilityPct,
            EquivCores: cpuTelemetry.EquivCores,
            PhysicalUsedPct: memTelemetry.PhysicalUsedPct,
            CommitPct: memTelemetry.CommitPct,
            DiskTotalMbSec: Math.Round(diskTelemetry.TotalReadMbSec + diskTelemetry.TotalWriteMbSec, 1),
            NetPhysicalMbps: Math.Round(physNetMbps, 2),
            HasSpike: spike != null,
            SpikeLabel: spike?.Summary,
            DiskReadMbSec: diskTelemetry.TotalReadMbSec,
            DiskWriteMbSec: diskTelemetry.TotalWriteMbSec,
            NetDownMbps: netTelemetry.PhysicalDownMbps,
            NetUpMbps: netTelemetry.PhysicalUpMbps,
            NetLoopbackMbps: Math.Round(netTelemetry.LoopbackDownMbps + netTelemetry.LoopbackUpMbps, 2),
            PerProcessNetRecorded: _etw.IsActive,
            SpikeType: spike?.Kind ?? "",
            ResponsivenessPct: responsiveness.ResponsivenessPct);

        var coreLoads = new double[cpuTelemetry.Cores.Count];
        for (int i = 0; i < coreLoads.Length; i++) coreLoads[i] = cpuTelemetry.Cores[i].TotalPct;
        var netSummaryForHistory = netTelemetry with { Connections = Array.Empty<NetworkConnectionEntry>() };
        var historyFrame = new HistoryFrame(tickSummary, coreLoads, topProcs, diskTelemetry, netSummaryForHistory);

        lock (_stateLock)
        {
            if (_paused && (!forceCommit || _governanceActive)) return;
            _ring[_ringHead] = historyFrame;
            _ringExtras[_ringHead] = (responsiveness.P95LatencyMs, governance);
            _ringHead = (_ringHead + 1) % HistoryCapacity;
            if (_ringCount < HistoryCapacity) _ringCount++;
            _timelineVersion++;
            if (spike != null)
            {
                _spikes.Insert(0, spike);
                if (_spikes.Count > MaxSpikes) _spikes.RemoveAt(_spikes.Count - 1);
            }
        }
    }

    public TelemetrySnapshot BuildSnapshot(TelemetryViewFilter? filter = null, int? replayOffsetSec = null)
    {
        var snapFilter = (filter ?? new TelemetryViewFilter()).ToSnapshot();
        return BuildSnapshot(snapFilter, replayOffsetSec ?? 0, suspendedLedgerCount: 0);
    }

    public TelemetrySnapshot BuildSnapshot(
        TelemetryViewFilterSnapshot filter,
        int replayOffsetSec = 0,
        int suspendedLedgerCount = 0)
    {
        bool isPortSearch = !string.IsNullOrEmpty(filter.Search) && filter.Search.TrimStart().StartsWith(':');
        if (replayOffsetSec == 0)
        {
            _hasPortSearch = isPortSearch;
        }
        if (isPortSearch)
        {
            _forceConnRefresh = true;
        }

        FullCapturedFrame? frame;
        List<HistoryTickSummary> timeline;
        List<SpikeEvent> spikesCopy;
        long timelineVersion;
        HistoryFrame? replayFrame = null;
        (double? P95, GovernanceSummarySnapshot? Governance) replayExtras = default;

        lock (_stateLock)
        {
            frame = _latestFrame;
            timeline = BuildTimelineLocked();
            spikesCopy = _spikes.ToList();
            timelineVersion = _timelineVersion;
            if (replayOffsetSec > 0 && _ringCount > 1)
            {
                int offset = Math.Clamp(replayOffsetSec, 1, _ringCount - 1);
                int idx = (_ringHead - 1 - offset + HistoryCapacity * 2) % HistoryCapacity;
                replayFrame = _ring[idx];
                replayExtras = _ringExtras[idx];
            }
        }

        if (frame == null)
        {
            frame = SampleOnce();
            lock (_stateLock)
            {
                timeline = BuildTimelineLocked();
                spikesCopy = _spikes.ToList();
                timelineVersion = _timelineVersion;
            }
        }

        bool includeConnections = string.Equals(filter.ActiveView, "network", StringComparison.OrdinalIgnoreCase);

        if (replayFrame != null)
        {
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

            var histProcsRaw = replayFrame.TopProcesses.Select(hp => new ProcessEntry(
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
                IoReadMbSec: hp.IoReadMbSec > 0 || hp.IoWriteMbSec > 0 ? hp.IoReadMbSec : hp.IoMbSec,
                IoWriteMbSec: hp.IoWriteMbSec,
                Threads: 0,
                Handles: 0,
                BasePriority: 8,
                ActiveConnections: hp.ActiveConnections,
                PrimaryNetDomain: "-",
                PortsSummary: "-",
                Publisher: "",
                Description: $"回放 ΔCPU {hp.DeltaCpuPct:+0.0;-0.0;0}% / Δ提交 {hp.DeltaCommitMb:+0;-0;0}MB",
                ExePath: "",
                ServicesSummary: "",
                CpuHist: Array.Empty<double>(),
                NetDownBytesSec: hp.NetDownBytesSec,
                NetUpBytesSec: hp.NetUpBytesSec,
                NetTotalBytesSec: Math.Round(hp.NetDownBytesSec + hp.NetUpBytesSec, 1),
                NetLoopbackBytesSec: hp.NetLoopbackBytesSec,
                RowState: "normal",
                AffinityMask: 0)).ToList();

            var (histProjected, histTail) = _stabilizer.Project(histProcsRaw, filter, isReplay: true);

            // True 60s historical Disk & Network summaries (NEVER reuse LIVE Disk/Network!)
            var histDisk = replayFrame.DiskSummary ?? new DiskTelemetry(
                TotalReadMbSec: replayFrame.Summary.DiskReadMbSec,
                TotalWriteMbSec: replayFrame.Summary.DiskWriteMbSec,
                TotalIops: 0,
                MaxLatencyMs: 0,
                TotalQueueDepth: 0,
                Drives: Array.Empty<DiskDriveTelemetry>());

            var histNet = replayFrame.NetworkSummary ?? new NetworkTelemetry(
                PhysicalDownMbps: replayFrame.Summary.NetDownMbps,
                PhysicalUpMbps: replayFrame.Summary.NetUpMbps,
                LoopbackDownMbps: replayFrame.Summary.NetLoopbackMbps,
                LoopbackUpMbps: 0,
                ActiveTcpCount: 0,
                ActiveUdpCount: 0,
                LoopbackConnCount: 0,
                LanConnCount: 0,
                WanConnCount: 0,
                Adapters: Array.Empty<NetworkAdapterTelemetry>(),
                Connections: Array.Empty<NetworkConnectionEntry>(),
                IsElevated: _etw.IsElevated,
                PerProcessNetStatus: replayFrame.Summary.PerProcessNetRecorded ? "active" : _etw.Status,
                PerProcessNetError: _etw.LastError);

            return new TelemetrySnapshot(
                TimestampMs: replayFrame.Summary.TimestampMs,
                TimeLabel: replayFrame.Summary.TimeLabel,
                IsReplay: true,
                ReplayOffsetSec: replayOffsetSec,
                TotalProcessCount: frame.TotalProcessCount,
                TotalThreadCount: frame.TotalThreadCount,
                TotalHandleCount: frame.TotalHandleCount,
                HealthLevel: frame.HealthLevel,
                HealthReason: $"历史回放 · -{replayOffsetSec}s ({replayFrame.Summary.TimeLabel})",
                Cpu: histCpu,
                Memory: frame.Memory with
                {
                    PhysicalUsedPct = replayFrame.Summary.PhysicalUsedPct,
                    CommitPct = replayFrame.Summary.CommitPct
                },
                Disk: histDisk,
                Network: histNet with
                {
                    Connections = Array.Empty<NetworkConnectionEntry>(),
                    TotalConnectionCount = 0,
                    FilteredConnectionCount = 0
                },
                Gpu: frame.Gpu,
                Self: frame.Self,
                Processes: histProjected,
                Tail: histTail,
                Timeline: timeline,
                Spikes: spikesCopy,
                SuspendedLedgerCount: suspendedLedgerCount,
                FrameSeq: frame.FrameSeq,
                SelectedProcess: null,
                TimelineVersion: timelineVersion,
                ResponsivenessPct: replayFrame.Summary.ResponsivenessPct,
                ResponsivenessP95Ms: replayExtras.P95,
                Governance: replayExtras.Governance);
        }

        var (projected, tail) = _stabilizer.Project(frame.AllProcesses, filter, isReplay: false);
        IReadOnlyList<ProcessEntry> projectedOut = (filter.IncludeCpuHist || !string.IsNullOrEmpty(filter.SelectedKey))
            ? HydrateCpuHist(projected, filter.IncludeCpuHist, filter.SelectedKey)
            : projected;

        var rawConns = _net.CurrentConnections;
        var focusOut = ResolveNetworkFocus(frame.AllProcesses, frame.TimestampMs);
        NetworkTelemetry netOut;
        if (includeConnections)
        {
            var (filteredConns, totalConnCount, filteredConnCount) = FilterSortConnections(rawConns, filter);
            netOut = frame.Network with
            {
                Connections = filteredConns,
                TotalConnectionCount = totalConnCount,
                FilteredConnectionCount = filteredConnCount,
                SampledAtMs = frame.TimestampMs,
                Focus = focusOut
            };
        }
        else if (focusOut != null)
        {
            var focusConns = rawConns
                .Where(c => c.Pid == focusOut.Pid)
                .OrderByDescending(c => c.DownBytesSec + c.UpBytesSec)
                .ThenBy(c => c.LocalPort)
                .Take(200)
                .ToList();
            netOut = frame.Network with
            {
                Connections = focusConns,
                TotalConnectionCount = focusConns.Count,
                FilteredConnectionCount = focusConns.Count,
                SampledAtMs = frame.TimestampMs,
                Focus = focusOut
            };
        }
        else
        {
            netOut = frame.Network with
            {
                Connections = Array.Empty<NetworkConnectionEntry>(),
                TotalConnectionCount = rawConns.Count,
                FilteredConnectionCount = rawConns.Count,
                SampledAtMs = frame.TimestampMs,
                Focus = null
            };
        }

        CpuTelemetry cpuOut;
        DiskTelemetry diskOut;
        GpuTelemetry gpuOut;
        if (_hardwareViewActive)
        {
            cpuOut = InjectCpuThermal(frame.Cpu, _cachedCpuThermal);
            diskOut = InjectDiskTemps(frame.Disk, _cachedDiskTemps);
            var gpuLatest = _gpuSampler.Latest;
            gpuOut = gpuLatest.Enabled ? gpuLatest : frame.Gpu;
        }
        else
        {
            cpuOut = StripCpuTemperatures(frame.Cpu);
            diskOut = StripDiskTemperatures(frame.Disk);
            gpuOut = GpuTelemetry.Disabled;
        }

        ProcessEntry? selectedProc = ResolveSelectedProcess(frame.AllProcesses, filter.SelectedKey);
        var responsiveness = _responsiveness.GetSnapshot();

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
            Cpu: cpuOut,
            Memory: frame.Memory,
            Disk: diskOut,
            Network: netOut,
            Gpu: gpuOut,
            Self: frame.Self,
            Processes: projectedOut,
            Tail: tail,
            Timeline: timeline,
            Spikes: spikesCopy,
            SuspendedLedgerCount: suspendedLedgerCount,
            FrameSeq: frame.FrameSeq,
            SelectedProcess: selectedProc,
            TimelineVersion: timelineVersion,
            ResponsivenessPct: responsiveness.ResponsivenessPct,
            ResponsivenessP95Ms: responsiveness.P95LatencyMs,
            Governance: ReadGovernanceSummary());
    }

    private IReadOnlyList<ProcessEntry> HydrateCpuHist(
        IReadOnlyList<ProcessEntry> projected,
        bool includeAll,
        string? selectedKey)
    {
        if (projected.Count == 0) return projected;
        var list = new List<ProcessEntry>(projected.Count);
        lock (_procScanLock)
        {
            for (int i = 0; i < projected.Count; i++)
            {
                var p = projected[i];
                if ((includeAll || string.Equals(p.Key, selectedKey, StringComparison.Ordinal)) &&
                    _procHistory.TryGetValue((p.Pid, p.CreateTime), out var ring))
                {
                    list.Add(p with { CpuHist = ring.CopyCpu() });
                }
                else
                {
                    list.Add(p);
                }
            }
        }
        return list;
    }

    public static (IReadOnlyList<NetworkConnectionEntry> Connections, int TotalCount, int FilteredCount) FilterSortConnections(
        IReadOnlyList<NetworkConnectionEntry> allConns,
        TelemetryViewFilterSnapshot filter)
    {
        int totalCount = allConns.Count;
        if (totalCount == 0)
            return (Array.Empty<NetworkConnectionEntry>(), 0, 0);

        string domainFilter = (filter.NetDomain ?? "").Trim();
        bool filterByDomain = !string.IsNullOrEmpty(domainFilter) &&
                              !domainFilter.Equals("ALL", StringComparison.OrdinalIgnoreCase);

        string q = (filter.NetSearch ?? "").Trim();
        bool filterBySearch = !string.IsNullOrEmpty(q);

        IEnumerable<NetworkConnectionEntry> query = allConns;
        if (filterByDomain)
        {
            query = query.Where(c => string.Equals(c.Domain, domainFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (filterBySearch)
        {
            int exactPort = 0;
            bool isExactPort = q.StartsWith(':') && q.Length > 1 &&
                               int.TryParse(q.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out exactPort) &&
                               exactPort > 0;
            if (isExactPort)
            {
                query = query.Where(c => c.LocalPort == exactPort || c.RemotePort == exactPort);
            }
            else
            {
                query = query.Where(c =>
                    c.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.Pid.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal) ||
                    c.Protocol.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.State.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.Domain.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.LocalAddress.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.LocalPort.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal) ||
                    c.RemoteAddress.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.RemotePort.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.Ordinal) ||
                    $"{c.LocalAddress}:{c.LocalPort}".Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    $"{c.RemoteAddress}:{c.RemotePort}".Contains(q, StringComparison.OrdinalIgnoreCase));
            }
        }

        var filtered = query.ToList();
        int filteredCount = filtered.Count;
        if (filteredCount == 0)
            return (Array.Empty<NetworkConnectionEntry>(), totalCount, 0);

        string sortKey = (filter.NetSortBy ?? "downBytesSec").Trim().ToLowerInvariant();
        bool desc = filter.NetSortDesc;

        IOrderedEnumerable<NetworkConnectionEntry> ordered = sortKey switch
        {
            "processname" => desc
                ? filtered.OrderByDescending(c => c.ProcessName, StringComparer.OrdinalIgnoreCase)
                : filtered.OrderBy(c => c.ProcessName, StringComparer.OrdinalIgnoreCase),
            "pid" => desc ? filtered.OrderByDescending(c => c.Pid) : filtered.OrderBy(c => c.Pid),
            "protocol" => desc
                ? filtered.OrderByDescending(c => c.Protocol, StringComparer.OrdinalIgnoreCase)
                : filtered.OrderBy(c => c.Protocol, StringComparer.OrdinalIgnoreCase),
            "state" => desc
                ? filtered.OrderByDescending(c => c.State, StringComparer.OrdinalIgnoreCase)
                : filtered.OrderBy(c => c.State, StringComparer.OrdinalIgnoreCase),
            "domain" => desc
                ? filtered.OrderByDescending(c => c.Domain, StringComparer.OrdinalIgnoreCase)
                : filtered.OrderBy(c => c.Domain, StringComparer.OrdinalIgnoreCase),
            "upbytessec" => desc ? filtered.OrderByDescending(c => c.UpBytesSec) : filtered.OrderBy(c => c.UpBytesSec),
            "localendpoint" => desc
                ? filtered.OrderByDescending(c => c.LocalAddress, StringComparer.OrdinalIgnoreCase).ThenByDescending(c => c.LocalPort)
                : filtered.OrderBy(c => c.LocalAddress, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.LocalPort),
            "remoteendpoint" => desc
                ? filtered.OrderByDescending(c => c.RemoteAddress, StringComparer.OrdinalIgnoreCase).ThenByDescending(c => c.RemotePort)
                : filtered.OrderBy(c => c.RemoteAddress, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.RemotePort),
            _ => desc ? filtered.OrderByDescending(c => c.DownBytesSec) : filtered.OrderBy(c => c.DownBytesSec)
        };

        var top200 = ordered
            .ThenByDescending(c => c.DownBytesSec + c.UpBytesSec)
            .ThenBy(c => c.Pid)
            .ThenBy(c => c.LocalPort)
            .Take(200)
            .ToList();

        return (top200, totalCount, filteredCount);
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
        return _meta.InspectProcessDetail(pid, ct, name, risk, suspended, conns, _topology);
    }

    private NetworkFocusTelemetry? ResolveNetworkFocus(IReadOnlyList<ProcessEntry> allProcesses, long nowUtcMs)
    {
        uint? focusPid;
        long focusCt;
        lock (_netFocusLock) { focusPid = _netFocusPid; focusCt = _netFocusCreateTime; }
        if (!focusPid.HasValue) return null;

        ProcessEntry? match = null;
        for (int i = 0; i < allProcesses.Count; i++)
        {
            if (allProcesses[i].Pid == focusPid.Value) { match = allProcesses[i]; break; }
        }
        if (match == null || (focusCt > 0 && match.CreateTime != focusCt))
        {
            lock (_netFocusLock) { _netFocusHistory.Clear(); _lastFocusHistTickMs = 0; }
            _etw.ClearConnectionBuckets();
            return null;
        }

        bool etwActive = _etw.IsActive;
        double? down = etwActive ? match.NetDownBytesSec : null;
        double? up = etwActive ? match.NetUpBytesSec : null;
        NetworkRatePoint[] histCopy;
        long tickMs = Environment.TickCount64;
        lock (_netFocusLock)
        {
            if (_netFocusPid != focusPid || _netFocusCreateTime != focusCt) return null;
            if (etwActive && (_lastFocusHistTickMs == 0 || tickMs - _lastFocusHistTickMs >= 950))
            {
                _lastFocusHistTickMs = tickMs;
                _netFocusHistory.Enqueue(new NetworkRatePoint(nowUtcMs, down, up));
                while (_netFocusHistory.Count > HistoryCapacity) _netFocusHistory.Dequeue();
            }
            histCopy = _netFocusHistory.ToArray();
        }
        return new NetworkFocusTelemetry(match.Pid, match.CreateTime, etwActive, down, up, histCopy);
    }

    public IReadOnlyList<ProcessEntry> GetTopProcessesForFlyout(string sortBy, int count = 5)
    {
        FullCapturedFrame? frame;
        lock (_stateLock) frame = _latestFrame;
        if (frame == null) return Array.Empty<ProcessEntry>();

        bool useEtwNet = _etw.IsActive;
        IEnumerable<ProcessEntry> q = sortBy switch
        {
            "mem" => frame.AllProcesses.OrderByDescending(p => p.PrivateWsMb).ThenByDescending(p => p.CommitMb),
            "commit" => frame.AllProcesses.OrderByDescending(p => p.CommitMb),
            "disk" => frame.AllProcesses.OrderByDescending(p => p.IoReadMbSec + p.IoWriteMbSec),
            "net" => useEtwNet
                ? frame.AllProcesses.OrderByDescending(p => p.NetTotalBytesSec).ThenByDescending(p => p.ActiveConnections).ThenByDescending(p => p.CpuPct)
                : frame.AllProcesses.OrderByDescending(p => p.ActiveConnections).ThenByDescending(p => p.CpuPct),
            _ => frame.AllProcesses.OrderByDescending(p => p.CpuPct).ThenByDescending(p => p.PrivateWsMb)
        };
        return q.Take(count).ToList();
    }

    public FullCapturedFrame? GetLatestRawFrame()
    {
        lock (_stateLock) return _latestFrame;
    }

    private void ManageEtwLifecycle(bool isTier1, long nowTickMs)
    {
        if (!_etw.IsElevated) return;

        bool wantEtw = isTier1 || string.Equals(_netTraceMode, "always_on", StringComparison.OrdinalIgnoreCase);
        if (wantEtw)
        {
            Volatile.Write(ref _etwIdleSinceTick, 0);
            if (!_etw.IsActive && _etw.Status != "error")
            {
                _etw.Start();
            }
            ApplyViewDemand();
        }
        else if (_etw.IsActive)
        {
            _etw.SetConnectionScope(0);
            long idleSince = Volatile.Read(ref _etwIdleSinceTick);
            if (idleSince == 0)
            {
                Volatile.Write(ref _etwIdleSinceTick, nowTickMs);
            }
            else if (nowTickMs - idleSince >= Tier0EtwGraceMs)
            {
                _etw.Stop("paused_tier0");
                _etwWindow.Clear();
                _latestSmoothedPidRates = new Dictionary<uint, PidNetRate>(0);
            }
        }
    }

    private void ScheduleLayer3BackgroundRefreshes(
        bool isTier1,
        bool scheduleFastPdh,
        long nowTickMs,
        bool triggerConnRefresh)
    {
        if (_disposed) return;
        if (scheduleFastPdh)
            TriggerFastPdhRefreshIfDue(isTier1, nowTickMs);
        TriggerDriveSpaceRefreshIfDue();
        TriggerAdapterRefreshIfDue(isTier1, nowTickMs);
        if (isTier1 && _hardwareViewActive)
        {
            TriggerHardwareSensorsRefreshIfDue(nowTickMs);
        }
        if (triggerConnRefresh && isTier1)
        {
            _meta.TriggerServiceMapRefreshIfDue();
            TriggerConnectionsRefreshIfDue(_latestPidNameMap, nowTickMs);
        }
    }

    private void TriggerHardwareSensorsRefreshIfDue(long nowTickMs)
    {
        if (_disposed || !_hardwareViewActive) return;

        if ((_lastDiskTempTickMs == 0 || (nowTickMs - Volatile.Read(ref _lastDiskTempTickMs)) >= StorageTemperatureReader.DefaultThrottleMs) &&
            Interlocked.CompareExchange(ref _diskTempRefreshRunning, 1, 0) == 0)
        {
            Volatile.Write(ref _lastDiskTempTickMs, nowTickMs);
            _ = Task.Run(() =>
            {
                try
                {
                    lock (_hwSyncLock)
                    {
                        if (_disposed || !_hardwareViewActive)
                        {
                            _storageTemp.ClearCache();
                            return;
                        }
                        var driveNames = GetFixedDriveNamesSnapshot();
                        var temps = _storageTemp.ReadDrives(driveNames, forceRefresh: false);
                        lock (_stateLock)
                        {
                            if (!_disposed && _hardwareViewActive)
                            {
                                _cachedDiskTemps = temps;
                            }
                        }
                        if (_disposed || !_hardwareViewActive)
                        {
                            _storageTemp.ClearCache();
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref _diskTempRefreshRunning, 0);
                }
            });
        }

        if ((_lastCpuTempTickMs == 0 || (nowTickMs - Volatile.Read(ref _lastCpuTempTickMs)) >= CpuThermalBridgeReader.DefaultThrottleMs) &&
            Interlocked.CompareExchange(ref _cpuTempRefreshRunning, 1, 0) == 0)
        {
            Volatile.Write(ref _lastCpuTempTickMs, nowTickMs);
            _ = Task.Run(() =>
            {
                try
                {
                    lock (_hwSyncLock)
                    {
                        if (_disposed || !_hardwareViewActive)
                        {
                            _cpuThermal.Reset();
                            return;
                        }
                        var cpuSnap = _cpuThermal.Sample(forceRefresh: false);
                        lock (_stateLock)
                        {
                            if (!_disposed && _hardwareViewActive)
                            {
                                _cachedCpuThermal = cpuSnap;
                            }
                        }
                        if (_disposed || !_hardwareViewActive)
                        {
                            _cpuThermal.Reset();
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref _cpuTempRefreshRunning, 0);
                }
            });
        }
    }

    private void TriggerAdapterRefreshIfDue(bool isTier1, long nowTickMs)
    {
        if (_disposed) return;
        bool isNetView = string.Equals(_activeView, "network", StringComparison.OrdinalIgnoreCase);
        long cadenceMs = isTier1 ? (isNetView ? (_sampleIntervalMs <= 250 ? 250 : 500) : 1000) : 2000;
        if (_lastAdapterRefreshTick != 0 && (nowTickMs - Volatile.Read(ref _lastAdapterRefreshTick) < cadenceMs))
            return;

        if (Interlocked.CompareExchange(ref _adapterRefreshRunning, 1, 0) != 0)
            return;

        Volatile.Write(ref _lastAdapterRefreshTick, nowTickMs);
        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed) return;
                long stamp = Stopwatch.GetTimestamp();
                long prev = Volatile.Read(ref _prevAdapterStampTicks);
                double dt = prev > 0 ? Math.Max(0.1, (stamp - prev) / (double)Stopwatch.Frequency) : 1.0;
                Volatile.Write(ref _prevAdapterStampTicks, stamp);

                var collected = _net.CollectAdapters(dt);
                if (!_disposed)
                    _cachedNetTelemetry = collected;

                long nowMs = Environment.TickCount64;
                long diskPdhCadenceMs = (isTier1 && _hardwareViewActive) ? 1000 : 2000;
                if (_lastDiskPdhTickMs == 0 || (nowMs - Volatile.Read(ref _lastDiskPdhTickMs)) >= diskPdhCadenceMs)
                {
                    Volatile.Write(ref _lastDiskPdhTickMs, nowMs);
                    _pdh.RefreshDiskSamples();
                }

                if (_lastSlowPerfRefreshTickMs == 0 || (nowMs - Volatile.Read(ref _lastSlowPerfRefreshTickMs)) >= 2000)
                {
                    RefreshSlowPerfSnapshot();
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _adapterRefreshRunning, 0);
            }
        });
    }

    private void TriggerConnectionsRefreshIfDue(IReadOnlyDictionary<uint, string> pidNameMap, long nowTickMs)
    {
        if (_disposed) return;
        bool hasFocus;
        lock (_netFocusLock) hasFocus = _netFocusPid.HasValue;
        long cadenceMs = (string.Equals(_activeView, "network", StringComparison.OrdinalIgnoreCase) || hasFocus)
            ? 1000
            : (_hasPortSearch ? 4000 : 8000);
        bool forced = _forceConnRefresh;
        if (!forced && (nowTickMs - Volatile.Read(ref _lastConnRefreshTick) < cadenceMs))
            return;

        if (Interlocked.CompareExchange(ref _connRefreshRunning, 1, 0) != 0)
            return;

        _forceConnRefresh = false;
        Volatile.Write(ref _lastConnRefreshTick, nowTickMs);

        long stamp = Stopwatch.GetTimestamp();
        long prevStamp = Volatile.Read(ref _prevConnHarvestTicks);
        double connDtSec = prevStamp > 0 ? Math.Max(0.2, (stamp - prevStamp) / (double)Stopwatch.Frequency) : 1.0;
        Volatile.Write(ref _prevConnHarvestTicks, stamp);

        // Single-harvest boundary: connection buckets are ONLY harvested here when connections refresh runs
        var connHarvest = _etw.IsActive ? _etw.HarvestConnRates(connDtSec) : null;
        var tcpRates = connHarvest?.TcpConnRates;
        var udpRates = connHarvest?.UdpConnRates;

        _ = Task.Run(() =>
        {
            try
            {
                if (!_disposed)
                {
                    _net.RefreshConnections(pidNameMap, tcpRates, udpRates);
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _connRefreshRunning, 0);
            }
        });
    }

    private void TriggerDriveSpaceRefreshIfDue()
    {
        if (_disposed) return;
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastDriveSpaceTick) < 30_000 && _driveSpaceCache.Count > 0)
            return;

        if (Interlocked.CompareExchange(ref _driveRefreshRunning, 1, 0) != 0)
            return;

        Volatile.Write(ref _lastDriveSpaceTick, now);
        _ = Task.Run(() =>
        {
            try
            {
                var next = new Dictionary<string, (string Label, double TotalGb, double FreeGb)>(StringComparer.OrdinalIgnoreCase);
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
                if (!_disposed) _driveSpaceCache = next;
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _driveRefreshRunning, 0);
            }
        });
    }

    private List<HistoryTopProcess> BuildHistoryProcessSlice(List<ProcessEntry> allEntries)
    {
        if (allEntries.Count == 0) return new List<HistoryTopProcess>(0);

        // Single linear pass selecting Union of Top 25 CPU ∪ Top 15 Net ∪ Top 10 Commit ∪ Top 10 Disk (deduplicated)
        const int CapCpu = 25;
        const int CapNet = 15;
        const int CapCommit = 10;
        const int CapDisk = 10;

        var topCpu = new ProcessEntry[CapCpu];
        int nCpu = 0;
        var topNet = new ProcessEntry[CapNet];
        int nNet = 0;
        var topCommit = new ProcessEntry[CapCommit];
        int nCommit = 0;
        var topDisk = new ProcessEntry[CapDisk];
        int nDisk = 0;

        for (int i = 0; i < allEntries.Count; i++)
        {
            var p = allEntries[i];

            InsertTopCpu(topCpu, ref nCpu, CapCpu, p);
            InsertTopNet(topNet, ref nNet, CapNet, p);
            InsertTopCommit(topCommit, ref nCommit, CapCommit, p);
            InsertTopDisk(topDisk, ref nDisk, CapDisk, p);
        }

        var picked = new HashSet<string>(CapCpu + CapNet + CapCommit + CapDisk, StringComparer.Ordinal);
        var slice = new List<HistoryTopProcess>(Math.Min(allEntries.Count, 48));

        void AppendUnique(ProcessEntry[] arr, int count)
        {
            for (int i = 0; i < count; i++)
            {
                var p = arr[i];
                if (!picked.Add(p.Key)) continue;
                var prev = _prevProcs.TryGetValue((p.Pid, p.CreateTime), out var pr) ? pr : default;
                slice.Add(new HistoryTopProcess(
                    Pid: p.Pid,
                    CreateTime: p.CreateTime,
                    Name: p.Name,
                    CpuPct: p.CpuPct,
                    EquivCores: p.EquivCores,
                    PrivateWsMb: p.PrivateWsMb,
                    CommitMb: p.CommitMb,
                    DeltaCpuPct: Math.Round(p.CpuPct - prev.PrevCpuPct, 2),
                    DeltaCommitMb: Math.Round(p.CommitMb - prev.PrevCommitMb, 1),
                    IoMbSec: Math.Round(p.IoReadMbSec + p.IoWriteMbSec, 2),
                    NetDownBytesSec: p.NetDownBytesSec,
                    NetUpBytesSec: p.NetUpBytesSec,
                    NetLoopbackBytesSec: p.NetLoopbackBytesSec,
                    ActiveConnections: p.ActiveConnections,
                    IoReadMbSec: p.IoReadMbSec,
                    IoWriteMbSec: p.IoWriteMbSec));
            }
        }

        AppendUnique(topCpu, nCpu);
        AppendUnique(topNet, nNet);
        AppendUnique(topCommit, nCommit);
        AppendUnique(topDisk, nDisk);

        return slice;
    }

    private static void InsertTopCpu(ProcessEntry[] arr, ref int count, int cap, ProcessEntry item)
    {
        if (count == cap)
        {
            var last = arr[count - 1];
            if (item.CpuPct < last.CpuPct || (item.CpuPct == last.CpuPct && item.CommitMb <= last.CommitMb))
                return;
        }
        int pos = count < cap ? count++ : count - 1;
        while (pos > 0)
        {
            var prev = arr[pos - 1];
            if (item.CpuPct < prev.CpuPct || (item.CpuPct == prev.CpuPct && item.CommitMb <= prev.CommitMb))
                break;
            arr[pos] = prev;
            pos--;
        }
        arr[pos] = item;
    }

    private static void InsertTopNet(ProcessEntry[] arr, ref int count, int cap, ProcessEntry item)
    {
        if (count == cap)
        {
            var last = arr[count - 1];
            if (item.NetTotalBytesSec < last.NetTotalBytesSec ||
                (item.NetTotalBytesSec == last.NetTotalBytesSec && item.ActiveConnections <= last.ActiveConnections))
                return;
        }
        int pos = count < cap ? count++ : count - 1;
        while (pos > 0)
        {
            var prev = arr[pos - 1];
            if (item.NetTotalBytesSec < prev.NetTotalBytesSec ||
                (item.NetTotalBytesSec == prev.NetTotalBytesSec && item.ActiveConnections <= prev.ActiveConnections))
                break;
            arr[pos] = prev;
            pos--;
        }
        arr[pos] = item;
    }

    private static void InsertTopCommit(ProcessEntry[] arr, ref int count, int cap, ProcessEntry item)
    {
        if (count == cap && item.CommitMb <= arr[count - 1].CommitMb)
            return;
        int pos = count < cap ? count++ : count - 1;
        while (pos > 0 && item.CommitMb > arr[pos - 1].CommitMb)
        {
            arr[pos] = arr[pos - 1];
            pos--;
        }
        arr[pos] = item;
    }

    private static void InsertTopDisk(ProcessEntry[] arr, ref int count, int cap, ProcessEntry item)
    {
        double io = item.IoReadMbSec + item.IoWriteMbSec;
        if (count == cap && io <= (arr[count - 1].IoReadMbSec + arr[count - 1].IoWriteMbSec))
            return;
        int pos = count < cap ? count++ : count - 1;
        while (pos > 0 && io > (arr[pos - 1].IoReadMbSec + arr[pos - 1].IoWriteMbSec))
        {
            arr[pos] = arr[pos - 1];
            pos--;
        }
        arr[pos] = item;
    }

    public static bool IsNetSpikeCondition(double currentPhysMbps, double recent10sAvgMbps)
    {
        if (currentPhysMbps >= 50.0) return true;
        if (currentPhysMbps >= 16.0 && recent10sAvgMbps > 0.01 && currentPhysMbps >= recent10sAvgMbps * 3.0)
            return true;
        return false;
    }

    private double GetRecentNetAverageMbps()
    {
        if (_recentNetCount == 0) return 0;
        double sum = 0;
        for (int i = 0; i < _recentNetCount; i++) sum += _recentNetMbps[i];
        return sum / _recentNetCount;
    }

    private void RecordRecentNetMbps(double mbps)
    {
        _recentNetMbps[_recentNetHead] = mbps;
        _recentNetHead = (_recentNetHead + 1) % _recentNetMbps.Length;
        if (_recentNetCount < _recentNetMbps.Length) _recentNetCount++;
    }

    private CpuTelemetry ComputeCpuTelemetry(int readCount, PdhSampleResult pdh, bool isTier1, long swNowTicks)
    {
        int n = Math.Min(readCount, _topology.Cores.Count);
        var coreSamples = new List<CoreSample>(_topology.Cores.Count);

        bool useSlidingWindow = isTier1 && _sampleIntervalMs < 300;
        SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[]? baselineArr = null;
        int baselineCount = 0;

        lock (_cpuWindowLock)
        {
            if (useSlidingWindow &&
                _cpuWindow.TryGetBaseline(swNowTicks, Stopwatch.Frequency, out int winCount, out var winArr))
            {
                baselineArr = winArr;
                baselineCount = winCount;
            }
        }

        bool hasBaseline = baselineArr != null && baselineCount > 0;
        if (!hasBaseline && _hasPrevCpu)
        {
            baselineArr = _prevCpuPerf;
            baselineCount = _prevCpuPerf.Length;
            hasBaseline = true;
        }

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

            if (hasBaseline && i < n && i < baselineCount)
            {
                CpuPerfSlidingWindow.ComputeDeltaBreakdown(
                    in _currCpuPerf[i],
                    in baselineArr![i],
                    out totalPct, out userPct, out kernelPurePct, out dpcPct, out isrPct,
                    out long dTotal, out long dActive, out long dUser, out long dKernelPure, out long dDpc, out long dIsr);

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
                TempC: null));
        }

        if (readCount > 0)
        {
            Array.Copy(_currCpuPerf, _prevCpuPerf, readCount);
            _hasPrevCpu = true;
            if (useSlidingWindow)
            {
                lock (_cpuWindowLock)
                {
                    _cpuWindow.Record(swNowTicks, _currCpuPerf.AsSpan(0, readCount), Stopwatch.Frequency);
                }
            }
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
            PackageTempC: null,
            Cores: coreSamples,
            TempSource: "unavailable");
    }

    private CachedSlowPerfSnapshot? RefreshSlowPerfSnapshot()
    {
        const double GiB = 1024.0 * 1024.0 * 1024.0;
        var perf = new PERFORMANCE_INFORMATION { cb = PerfInfoSize };
        if (!Kernel32Api.K32GetPerformanceInfo(ref perf, PerfInfoSize))
            return _cachedSlowPerf;

        double pageBytes = perf.PageSize > 0 ? perf.PageSize : 4096.0;
        bool verified = perf.PhysicalTotal <= uint.MaxValue &&
                        _ntReader.TryReadSystemPerformance(out var fastCheck) &&
                        fastCheck.CommitLimit == (uint)perf.CommitLimit &&
                        fastCheck.CommittedPages > 0;

        var next = new CachedSlowPerfSnapshot(
            TotalProcesses: (int)perf.ProcessCount,
            TotalThreads: (int)perf.ThreadCount,
            TotalHandles: perf.HandleCount,
            PageBytes: pageBytes,
            PhysicalTotalPages: perf.PhysicalTotal,
            SystemCacheGb: (perf.SystemCache * pageBytes) / GiB,
            NtSysPerfVerified: verified);
        _cachedSlowPerf = next;
        Volatile.Write(ref _lastSlowPerfRefreshTickMs, Environment.TickCount64);
        return next;
    }

    private MemoryTelemetry ComputeMemoryTelemetry(
        PdhSampleResult pdh,
        double memCompPrivateBytes,
        int inversionCount,
        double topInversionRatio,
        string? topInversionName) =>
        ComputeMemoryTelemetryWithPerf(pdh, memCompPrivateBytes, inversionCount, topInversionRatio, topInversionName,
            out _, out _, out _);

    private MemoryTelemetry ComputeMemoryTelemetryWithPerf(
        PdhSampleResult pdh,
        double memCompPrivateBytes,
        int inversionCount,
        double topInversionRatio,
        string? topInversionName,
        out int totalProcesses,
        out int totalThreads,
        out uint totalHandles)
    {
        const double GiB = 1024.0 * 1024.0 * 1024.0;

        var cached = _cachedSlowPerf;
        if (cached is { NtSysPerfVerified: true } &&
            _ntReader.TryReadSystemPerformance(out var sysPerf))
        {
            totalProcesses = cached.TotalProcesses;
            totalThreads = cached.TotalThreads;
            totalHandles = cached.TotalHandles;

            var msFast = new MEMORYSTATUSEX { dwLength = MemoryStatusExSize };
            Kernel32Api.GlobalMemoryStatusEx(ref msFast);

            double pageBytesF = cached.PageBytes;
            return BuildMemoryTelemetry(
                pdh,
                memCompPrivateBytes,
                inversionCount,
                topInversionRatio,
                topInversionName,
                physTotalGb: (cached.PhysicalTotalPages * pageBytesF) / GiB,
                physAvailGb: (sysPerf.AvailablePages * pageBytesF) / GiB,
                commitChargeGb: (sysPerf.CommittedPages * pageBytesF) / GiB,
                commitLimitGb: (sysPerf.CommitLimit * pageBytesF) / GiB,
                commitPeakGb: (sysPerf.PeakCommitment * pageBytesF) / GiB,
                kernelPagedGb: (sysPerf.PagedPoolPages * pageBytesF) / GiB,
                kernelNonPagedGb: (sysPerf.NonPagedPoolPages * pageBytesF) / GiB,
                systemCacheGb: cached.SystemCacheGb,
                fallbackMemLoadPct: msFast.dwMemoryLoad);
        }

        var perf = new PERFORMANCE_INFORMATION { cb = PerfInfoSize };
        bool hasPerf = Kernel32Api.K32GetPerformanceInfo(ref perf, PerfInfoSize);
        totalProcesses = hasPerf ? (int)perf.ProcessCount : 0;
        totalThreads = hasPerf ? (int)perf.ThreadCount : 0;
        totalHandles = hasPerf ? perf.HandleCount : 0;

        var ms = new MEMORYSTATUSEX { dwLength = MemoryStatusExSize };
        Kernel32Api.GlobalMemoryStatusEx(ref ms);

        double pageBytes = hasPerf && perf.PageSize > 0 ? perf.PageSize : 4096.0;
        if (hasPerf)
        {
            bool verified = perf.PhysicalTotal <= uint.MaxValue &&
                            _ntReader.TryReadSystemPerformance(out var fastCheck) &&
                            fastCheck.CommitLimit == (uint)perf.CommitLimit &&
                            fastCheck.CommittedPages > 0;
            _cachedSlowPerf = new CachedSlowPerfSnapshot(
                TotalProcesses: totalProcesses,
                TotalThreads: totalThreads,
                TotalHandles: totalHandles,
                PageBytes: pageBytes,
                PhysicalTotalPages: perf.PhysicalTotal,
                SystemCacheGb: (perf.SystemCache * pageBytes) / GiB,
                NtSysPerfVerified: verified);
            Volatile.Write(ref _lastSlowPerfRefreshTickMs, Environment.TickCount64);
        }
        double commitChargeGb = hasPerf ? (perf.CommitTotal * pageBytes) / GiB : Math.Max(0, (ms.ullTotalPageFile - ms.ullAvailPageFile) / GiB);
        return BuildMemoryTelemetry(
            pdh,
            memCompPrivateBytes,
            inversionCount,
            topInversionRatio,
            topInversionName,
            physTotalGb: hasPerf ? (perf.PhysicalTotal * pageBytes) / GiB : ms.ullTotalPhys / GiB,
            physAvailGb: hasPerf ? (perf.PhysicalAvailable * pageBytes) / GiB : ms.ullAvailPhys / GiB,
            commitChargeGb: commitChargeGb,
            commitLimitGb: hasPerf ? (perf.CommitLimit * pageBytes) / GiB : ms.ullTotalPageFile / GiB,
            commitPeakGb: hasPerf ? (perf.CommitPeak * pageBytes) / GiB : commitChargeGb,
            kernelPagedGb: hasPerf ? (perf.KernelPaged * pageBytes) / GiB : 0,
            kernelNonPagedGb: hasPerf ? (perf.KernelNonpaged * pageBytes) / GiB : 0,
            systemCacheGb: hasPerf ? (perf.SystemCache * pageBytes) / GiB : 0,
            fallbackMemLoadPct: ms.dwMemoryLoad);
    }

    private static MemoryTelemetry BuildMemoryTelemetry(
        PdhSampleResult pdh,
        double memCompPrivateBytes,
        int inversionCount,
        double topInversionRatio,
        string? topInversionName,
        double physTotalGb,
        double physAvailGb,
        double commitChargeGb,
        double commitLimitGb,
        double commitPeakGb,
        double kernelPagedGb,
        double kernelNonPagedGb,
        double systemCacheGb,
        uint fallbackMemLoadPct)
    {
        const double GiB = 1024.0 * 1024.0 * 1024.0;
        double physUsedGb = Math.Max(0, physTotalGb - physAvailGb);
        double physUsedPct = physTotalGb > 0 ? Math.Clamp((physUsedGb / physTotalGb) * 100.0, 0, 100) : fallbackMemLoadPct;
        double commitPct = commitLimitGb > 0 ? Math.Clamp((commitChargeGb / commitLimitGb) * 100.0, 0, 100) : 0;
        double pagefileLimitGb = Math.Max(0, commitLimitGb - physTotalGb);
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
        var driveCache = _driveSpaceCache;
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

            driveCache.TryGetValue(d.DriveName, out var cap);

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
                TempC: null));
        }

        return new DiskTelemetry(
            TotalReadMbSec: Math.Round(sumR, 2),
            TotalWriteMbSec: Math.Round(sumW, 2),
            TotalIops: Math.Round(sumIops, 1),
            MaxLatencyMs: Math.Round(maxLat, 2),
            TotalQueueDepth: Math.Round(sumQ, 2),
            Drives: drives);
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

    public static SpikeEvent? DetectTier0SystemSpike(
        long tsMs,
        string timeLabel,
        CpuTelemetry cpu,
        MemoryTelemetry mem,
        DiskTelemetry disk,
        NetworkTelemetry net,
        double recent10sAvgNetMbps)
    {
        if (cpu.TimePct >= 85.0)
            return new SpikeEvent(tsMs, timeLabel, "CPU", $"整机 CPU 尖峰 {cpu.TimePct:0}%", "整机系统", 0, cpu.TimePct);
        if (mem.CommitPct >= 88.0)
            return new SpikeEvent(tsMs, timeLabel, "COMMIT", $"整机虚拟提交偏高 {mem.CommitPct:0}%", "整机系统", 0, mem.CommitPct);
        double diskTotal = Math.Round(disk.TotalReadMbSec + disk.TotalWriteMbSec, 1);
        if (diskTotal >= 400.0)
            return new SpikeEvent(tsMs, timeLabel, "DISK", $"整机磁盘吞吐 {diskTotal} MB/s", "整机系统", 0, diskTotal);
        double physNetMbps = Math.Round(net.PhysicalDownMbps + net.PhysicalUpMbps, 1);
        if (IsNetSpikeCondition(physNetMbps, recent10sAvgNetMbps))
            return new SpikeEvent(tsMs, timeLabel, "NET", $"网络流量尖峰 {physNetMbps:0.0} Mbps", "整机网络", 0, physNetMbps);
        return null;
    }

    public static SpikeEvent? DetectSpike(
        long tsMs,
        string timeLabel,
        CpuTelemetry cpu,
        MemoryTelemetry mem,
        DiskTelemetry disk,
        NetworkTelemetry net,
        double recent10sAvgNetMbps,
        IReadOnlyList<ProcessEntry> procs)
    {
        if (cpu.TimePct >= 85.0 && procs.Count > 0)
        {
            var top = procs[0];
            for (int i = 1; i < procs.Count; i++)
            {
                if (procs[i].CpuPct > top.CpuPct) top = procs[i];
            }
            return new SpikeEvent(tsMs, timeLabel, "CPU", $"CPU 尖峰 {cpu.TimePct:0}% ({top.Name})", top.Name, top.Pid, cpu.TimePct);
        }
        if (mem.CommitPct >= 85.0 && procs.Count > 0)
        {
            var top = procs[0];
            for (int i = 1; i < procs.Count; i++)
            {
                if (procs[i].CommitMb > top.CommitMb) top = procs[i];
            }
            return new SpikeEvent(tsMs, timeLabel, "COMMIT", $"高虚拟提交 {mem.CommitPct:0}% ({top.Name})", top.Name, top.Pid, mem.CommitPct);
        }
        if (disk.TotalReadMbSec + disk.TotalWriteMbSec >= 400.0 && procs.Count > 0)
        {
            var top = procs[0];
            double topIo = top.IoReadMbSec + top.IoWriteMbSec;
            for (int i = 1; i < procs.Count; i++)
            {
                double io = procs[i].IoReadMbSec + procs[i].IoWriteMbSec;
                if (io > topIo)
                {
                    top = procs[i];
                    topIo = io;
                }
            }
            double total = Math.Round(disk.TotalReadMbSec + disk.TotalWriteMbSec, 1);
            return new SpikeEvent(tsMs, timeLabel, "DISK", $"磁盘吞吐 {total} MB/s ({top.Name})", top.Name, top.Pid, total);
        }

        double physNetMbps = Math.Round(net.PhysicalDownMbps + net.PhysicalUpMbps, 1);
        if (IsNetSpikeCondition(physNetMbps, recent10sAvgNetMbps))
        {
            ProcessEntry? topNet = null;
            if (procs.Count > 0)
            {
                topNet = procs[0];
                for (int i = 1; i < procs.Count; i++)
                {
                    var cand = procs[i];
                    if (cand.NetTotalBytesSec > topNet.NetTotalBytesSec ||
                        (cand.NetTotalBytesSec == topNet.NetTotalBytesSec && cand.ActiveConnections > topNet.ActiveConnections))
                    {
                        topNet = cand;
                    }
                }
            }
            string culpritName = topNet?.Name ?? "整机网络";
            uint culpritPid = topNet?.Pid ?? 0;
            return new SpikeEvent(tsMs, timeLabel, "NET", $"网络流量尖峰 {physNetMbps:0.0} Mbps ({culpritName})", culpritName, culpritPid, physNetMbps);
        }

        return null;
    }

    /// <summary>
    /// Internal test hook to inject a deterministic historical frame into the 60s ring buffer
    /// for verifying true multi-dimensional Disk/Network replay and NET spike isolation.
    /// </summary>
    internal void InjectHistoryFrameForTest(HistoryFrame frame, SpikeEvent? spike = null)
    {
        lock (_stateLock)
        {
            _ring[_ringHead] = frame;
            _ringExtras[_ringHead] = default;
            _ringHead = (_ringHead + 1) % HistoryCapacity;
            if (_ringCount < HistoryCapacity) _ringCount++;
            _timelineVersion++;
            if (spike != null)
            {
                _spikes.Insert(0, spike);
                if (_spikes.Count > MaxSpikes) _spikes.RemoveAt(_spikes.Count - 1);
            }
        }
    }

    private static HashSet<uint> CollectOwnedPids(List<RawProcessRecord> raw, uint hostPid, uint webViewBrowserPid)
    {
        var owned = new HashSet<uint> { hostPid };
        // Propagate child PIDs ONLY from WebView2 browser tree (never from hostPid, so verification dummy target child is not guarded)
        if (webViewBrowserPid != 0)
        {
            var webTree = new HashSet<uint> { webViewBrowserPid };
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (var r in raw)
                {
                    if (webTree.Contains(r.ParentPid) && r.Pid != 0)
                        webTree.Add(r.Pid);
                }
            }
            owned.UnionWith(webTree);
        }
        return owned;
    }

    private void PruneExitedProcessDictionaries(HashSet<(uint Pid, long CreateTime)> alive)
    {
        if (_prevProcs.Count > alive.Count + 64)
        {
            _pruneProcKeysScratch.Clear();
            foreach (var k in _prevProcs.Keys)
            {
                if (!alive.Contains(k)) _pruneProcKeysScratch.Add(k);
            }
            for (int i = 0; i < _pruneProcKeysScratch.Count; i++) _prevProcs.Remove(_pruneProcKeysScratch[i]);
        }
        if (_procHistory.Count > alive.Count + 64)
        {
            _pruneProcKeysScratch.Clear();
            foreach (var k in _procHistory.Keys)
            {
                if (!alive.Contains(k)) _pruneProcKeysScratch.Add(k);
            }
            for (int i = 0; i < _pruneProcKeysScratch.Count; i++) _procHistory.Remove(_pruneProcKeysScratch[i]);
        }
        if (_procIdentityCache.Count > alive.Count + 64)
        {
            _pruneProcKeysScratch.Clear();
            foreach (var k in _procIdentityCache.Keys)
            {
                if (!alive.Contains(k)) _pruneProcKeysScratch.Add(k);
            }
            for (int i = 0; i < _pruneProcKeysScratch.Count; i++) _procIdentityCache.Remove(_pruneProcKeysScratch[i]);
        }
        _pruneProcKeysScratch.Clear();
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
        _hardwareViewActive = false;
        _gpuSampler.Dispose();
        _cts.Cancel();
        SignalWake();
        try { _loopTask?.Wait(1200); } catch { }
        _cts.Dispose();
        _wakeSignal.Dispose();
        lock (_responsiveness) _responsiveness.Dispose();
        _etw.Dispose();
        _meta.Dispose();
        _net.Dispose();
        lock (_hwSyncLock)
        {
            _cpuThermal.Dispose();
            _storageTemp.ClearCache();
            _pdh.Dispose();
        }
        _ntReader.Dispose();
    }

    private IReadOnlyList<string> GetFixedDriveNamesSnapshot()
    {
        var cache = _driveSpaceCache;
        if (cache.Count > 0)
            return cache.Keys.ToList();

        var list = new List<string>();
        try
        {
            foreach (var di in DriveInfo.GetDrives())
            {
                if (di.DriveType != DriveType.Fixed) continue;
                try
                {
                    if (!di.IsReady) continue;
                    list.Add(di.Name.TrimEnd('\\').ToUpperInvariant());
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        return list;
    }

    internal int CpuSlidingWindowCountForTest
    {
        get { lock (_cpuWindowLock) return _cpuWindow.Count; }
    }

    internal void InjectCpuThermalForTest(CpuThermalSnapshot snapshot)
    {
        _cachedCpuThermal = snapshot;
    }

    private CpuTelemetry InjectCpuThermal(CpuTelemetry cpu, CpuThermalSnapshot thermal)
    {
        if (!_hardwareViewActive || thermal.TempSource == "unavailable")
            return StripCpuTemperatures(cpu);

        if (thermal.TempSource == "acpi_zone")
        {
            // NEVER spoof CoreSample.TempC from ACPI ThermalZone!
            var cleanCores = cpu.Cores.Any(c => c.TempC.HasValue)
                ? cpu.Cores.Select(c => c.TempC.HasValue ? c with { TempC = null } : c).ToList()
                : cpu.Cores;
            return cpu with
            {
                PackageTempC = thermal.PackageTempC,
                Cores = cleanCores,
                TempSource = "acpi_zone"
            };
        }

        // HWiNFO source: map per-core readings accurately if present
        bool exactLogicalCount = thermal.CoreTempsC.Count == _topology.LogicalCoreCount;
        var updatedCores = new List<CoreSample>(cpu.Cores.Count);
        for (int i = 0; i < cpu.Cores.Count; i++)
        {
            var c = cpu.Cores[i];
            var topo = i < _topology.Cores.Count ? _topology.Cores[i] : null;
            double? coreTemp = null;

            if (thermal.ClusterCoreTempsC != null &&
                thermal.ClusterCoreTempsC.TryGetValue(c.Label, out double tCluster))
            {
                coreTemp = tCluster;
            }
            else if (exactLogicalCount && thermal.CoreTempsC.TryGetValue(c.Index, out double tLogical))
            {
                coreTemp = tLogical;
            }
            else if (topo != null && thermal.CoreTempsC.TryGetValue(topo.CoreIndex, out double tPhys))
            {
                coreTemp = tPhys;
            }
            else if (thermal.CoreTempsC.TryGetValue(c.Index, out double tIdx))
            {
                coreTemp = tIdx;
            }

            updatedCores.Add(c.TempC == coreTemp ? c : c with { TempC = coreTemp });
        }

        return cpu with
        {
            PackageTempC = thermal.PackageTempC,
            Cores = updatedCores,
            TempSource = thermal.TempSource
        };
    }

    private static CpuTelemetry StripCpuTemperatures(CpuTelemetry cpu)
    {
        bool anyCoreHasTemp = cpu.Cores.Any(c => c.TempC.HasValue);
        if (!cpu.PackageTempC.HasValue && cpu.TempSource == "unavailable" && !anyCoreHasTemp)
            return cpu;

        var strippedCores = anyCoreHasTemp
            ? cpu.Cores.Select(c => c.TempC.HasValue ? c with { TempC = null } : c).ToList()
            : cpu.Cores;

        return cpu with
        {
            PackageTempC = null,
            Cores = strippedCores,
            TempSource = "unavailable"
        };
    }

    private DiskTelemetry InjectDiskTemps(
        DiskTelemetry disk,
        IReadOnlyDictionary<string, StorageDriveTempReading> temps)
    {
        if (!_hardwareViewActive)
            return StripDiskTemperatures(disk);

        if (disk.Drives.Count == 0 || temps.Count == 0)
            return disk;

        var updated = new List<DiskDriveTelemetry>(disk.Drives.Count);
        for (int i = 0; i < disk.Drives.Count; i++)
        {
            var d = disk.Drives[i];
            if (temps.TryGetValue(d.Name, out var r))
            {
                updated.Add(d with
                {
                    TempC = r.TempC,
                    TempStatus = r.TempStatus,
                    TempWarningC = r.WarningTempC,
                    TempCriticalC = r.CriticalTempC
                });
            }
            else
            {
                updated.Add(d with
                {
                    TempC = null,
                    TempStatus = "unsupported",
                    TempWarningC = null,
                    TempCriticalC = null
                });
            }
        }
        return disk with { Drives = updated };
    }

    private static DiskTelemetry StripDiskTemperatures(DiskTelemetry disk)
    {
        bool anyTemp = false;
        for (int i = 0; i < disk.Drives.Count; i++)
        {
            var d = disk.Drives[i];
            if (d.TempC.HasValue || d.TempStatus != "unsupported" || d.TempWarningC.HasValue || d.TempCriticalC.HasValue)
            {
                anyTemp = true;
                break;
            }
        }
        if (!anyTemp) return disk;

        var cleared = disk.Drives.Select(d => d with
        {
            TempC = null,
            TempStatus = "unsupported",
            TempWarningC = null,
            TempCriticalC = null
        }).ToList();
        return disk with { Drives = cleared };
    }

    private ProcessEntry? ResolveSelectedProcess(IReadOnlyList<ProcessEntry> allProcesses, string? selectedKey)
    {
        if (allProcesses.Count == 0) return null;

        ProcessEntry? match = null;
        if (!string.IsNullOrWhiteSpace(selectedKey))
        {
            string trimmed = selectedKey.Trim();
            int colon = trimmed.IndexOf(':');
            if (colon > 0)
            {
                string pidPart = trimmed[..colon].Trim();
                string ctPart = trimmed[(colon + 1)..].Trim();
                if (uint.TryParse(pidPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint pid) && pid > 0)
                {
                    if (long.TryParse(ctPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ct) && ct > 0)
                    {
                        match = allProcesses.FirstOrDefault(p => p.Pid == pid && p.CreateTime == ct);
                    }
                    else
                    {
                        match = allProcesses.FirstOrDefault(p => p.Pid == pid);
                    }
                }
            }
            else if (uint.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint pidOnly) && pidOnly > 0)
            {
                match = allProcesses.FirstOrDefault(p => p.Pid == pidOnly);
            }
        }
        else
        {
            uint? selPid;
            long? selCt;
            lock (_selectedProcLock)
            {
                selPid = _selectedPid;
                selCt = _selectedCreateTime;
            }

            if (selPid is > 0)
            {
                if (selCt is > 0)
                {
                    match = allProcesses.FirstOrDefault(p => p.Pid == selPid.Value && p.CreateTime == selCt.Value);
                }
                else
                {
                    match = allProcesses.FirstOrDefault(p => p.Pid == selPid.Value);
                }
            }
        }

        if (match == null) return null;
        return HydrateSingleCpuHist(match);
    }

    private ProcessEntry HydrateSingleCpuHist(ProcessEntry entry)
    {
        lock (_procScanLock)
        {
            if (_procHistory.TryGetValue((entry.Pid, entry.CreateTime), out var ring))
            {
                return entry with { CpuHist = ring.CopyCpu() };
            }
        }
        return entry;
    }

    private static int PriorityClassToBasePriority(uint priorityClass) => priorityClass switch
    {
        NativeConstants.IDLE_PRIORITY_CLASS => 4,
        NativeConstants.BELOW_NORMAL_PRIORITY_CLASS => 6,
        NativeConstants.NORMAL_PRIORITY_CLASS => 8,
        NativeConstants.ABOVE_NORMAL_PRIORITY_CLASS => 10,
        NativeConstants.HIGH_PRIORITY_CLASS => 13,
        NativeConstants.REALTIME_PRIORITY_CLASS => 24,
        _ => 8
    };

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
        private int _head;
        private int _count;
        private long _lastEpoch;
        private double _currentEpochPeak;

        public ProcHistoryRing(int capacity)
        {
            _cpu = new double[capacity];
        }

        public void AccumulateSample(double cpu, long epochSec, bool forceCommit)
        {
            double rounded = Math.Round(cpu, 2);
            if (forceCommit)
            {
                CommitValue(rounded);
                _lastEpoch = epochSec;
                _currentEpochPeak = 0;
                return;
            }

            if (_lastEpoch == 0)
            {
                _lastEpoch = epochSec;
                _currentEpochPeak = rounded;
                return;
            }

            if (epochSec > _lastEpoch)
            {
                CommitValue(_currentEpochPeak);
                _lastEpoch = epochSec;
                _currentEpochPeak = rounded;
            }
            else if (rounded > _currentEpochPeak)
            {
                _currentEpochPeak = rounded;
            }
        }

        private void CommitValue(double val)
        {
            _cpu[_head] = val;
            _head = (_head + 1) % _cpu.Length;
            if (_count < _cpu.Length) _count++;
        }

        public double PeakCpu()
        {
            double peak = _currentEpochPeak;
            for (int i = 0; i < _count; i++)
            {
                if (_cpu[i] > peak) peak = _cpu[i];
            }
            return peak;
        }

        public double[] CopyCpu()
        {
            var res = new double[_count];
            int start = (_head - _count + _cpu.Length) % _cpu.Length;
            for (int i = 0; i < _count; i++)
                res[i] = _cpu[(start + i) % _cpu.Length];
            return res;
        }
    }

    internal sealed class EtwRollingByteWindow
    {
        private static readonly IReadOnlyDictionary<uint, PidNetRate> EmptyRates = new Dictionary<uint, PidNetRate>(0);

        private sealed record Slice(
            long StartTickMs,
            long EndTickMs,
            IReadOnlyDictionary<uint, PidDeltaBytes> Deltas,
            long EventsInSlice);

        private readonly List<Slice> _slices = new(16);
        private readonly Dictionary<uint, (double PhysDown, double PhysUp, double Loopback)> _totalsScratch = new();
        private long _prevTickMs;
        private bool _dirty = true;
        private long _lastComputedTickMs = long.MinValue;
        private double _lastEventsPerSec;
        private IReadOnlyDictionary<uint, PidNetRate> _lastRates = EmptyRates;
        public double CurrentEventsPerSec { get; private set; }

        public void Clear()
        {
            _slices.Clear();
            _totalsScratch.Clear();
            _prevTickMs = 0;
            _dirty = true;
            _lastComputedTickMs = long.MinValue;
            _lastEventsPerSec = 0;
            _lastRates = EmptyRates;
            CurrentEventsPerSec = 0;
        }

        public void Push(EtwPidDeltaBatch raw, long nowTickMs, long defaultInitialSpanMs = 100)
        {
            long startTick = _prevTickMs > 0
                ? _prevTickMs
                : nowTickMs - Math.Clamp(defaultInitialSpanMs, 10, 1000);
            if (startTick >= nowTickMs)
                startTick = nowTickMs - 1;
            _prevTickMs = nowTickMs;
            _slices.Add(new Slice(startTick, nowTickMs, raw.PidDeltas, raw.EventCountWindow));
            _dirty = true;

            long windowStart = nowTickMs - 1000;
            while (_slices.Count > 0 && _slices[0].EndTickMs <= windowStart)
            {
                _slices.RemoveAt(0);
            }
        }

        public IReadOnlyDictionary<uint, PidNetRate> GetSmoothedRates(long nowTickMs, out double eventsPerSec)
        {
            long windowStart = nowTickMs - 1000;
            while (_slices.Count > 0 && _slices[0].EndTickMs <= windowStart)
            {
                _slices.RemoveAt(0);
                _dirty = true;
            }

            if (_slices.Count == 0)
            {
                eventsPerSec = 0;
                CurrentEventsPerSec = 0;
                _lastEventsPerSec = 0;
                _lastComputedTickMs = nowTickMs;
                _lastRates = EmptyRates;
                _dirty = false;
                return EmptyRates;
            }

            if (!_dirty && nowTickMs == _lastComputedTickMs)
            {
                eventsPerSec = _lastEventsPerSec;
                CurrentEventsPerSec = _lastEventsPerSec;
                return _lastRates;
            }

            long earliest = Math.Max(_slices[0].StartTickMs, windowStart);
            long latest = Math.Max(nowTickMs, _slices[^1].EndTickMs);
            double spanSec = Math.Max(1.0, (latest - earliest) / 1000.0);

            _totalsScratch.Clear();
            double totalEvents = 0;
            for (int i = 0; i < _slices.Count; i++)
            {
                var s = _slices[i];
                double weight = 1.0;
                if (s.StartTickMs < windowStart)
                {
                    long sliceLen = Math.Max(1, s.EndTickMs - s.StartTickMs);
                    weight = Math.Clamp((s.EndTickMs - windowStart) / (double)sliceLen, 0.0, 1.0);
                }
                if (weight <= 0.0) continue;

                totalEvents += s.EventsInSlice * weight;
                foreach (var kv in s.Deltas)
                {
                    _totalsScratch.TryGetValue(kv.Key, out var cur);
                    _totalsScratch[kv.Key] = (
                        cur.PhysDown + kv.Value.PhysDownBytes * weight,
                        cur.PhysUp + kv.Value.PhysUpBytes * weight,
                        cur.Loopback + kv.Value.LoopbackBytes * weight);
                }
            }

            eventsPerSec = Math.Round(totalEvents / spanSec, 1);
            CurrentEventsPerSec = eventsPerSec;

            IReadOnlyDictionary<uint, PidNetRate> rates;
            if (_totalsScratch.Count == 0)
            {
                rates = EmptyRates;
            }
            else
            {
                var dict = new Dictionary<uint, PidNetRate>(_totalsScratch.Count);
                foreach (var kv in _totalsScratch)
                {
                    double pd = kv.Value.PhysDown / spanSec;
                    double pu = kv.Value.PhysUp / spanSec;
                    double lp = kv.Value.Loopback / spanSec;
                    dict[kv.Key] = new PidNetRate(pd, pu, lp);
                }
                rates = dict;
            }

            _lastRates = rates;
            _lastEventsPerSec = eventsPerSec;
            _lastComputedTickMs = nowTickMs;
            _dirty = false;
            return rates;
        }
    }

    /// <summary>
    /// 4-slot physical SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION sliding window (<4 KB)
    /// used strictly when isTier1 && _sampleIntervalMs < 300 to eliminate Windows 15.625ms
    /// clock quantization sawtooth by selecting the baseline slot in [260ms, 600ms] closest to 300ms.
    /// </summary>
    internal sealed class CpuPerfSlidingWindow
    {
        public const int SlotCount = 4;
        public const double MinBaselineAgeMs = 260.0;
        public const double MaxBaselineAgeMs = 600.0;
        public const double TargetBaselineAgeMs = 300.0;
        public const double MinRecordIntervalMs = 70.0;

        private readonly long[] _timestamps = new long[SlotCount];
        private readonly int[] _readCounts = new int[SlotCount];
        private readonly SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[][] _slots;
        private int _head;
        private int _count;

        public CpuPerfSlidingWindow(int coreCapacity)
        {
            int cap = Math.Max(1, coreCapacity);
            _slots = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[SlotCount][];
            for (int i = 0; i < SlotCount; i++)
                _slots[i] = new SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[cap];
        }

        public int Count => _count;

        public void Clear()
        {
            _head = 0;
            _count = 0;
            Array.Clear(_timestamps, 0, _timestamps.Length);
            Array.Clear(_readCounts, 0, _readCounts.Length);
        }

        public void Record(
            long timestampTicks,
            ReadOnlySpan<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION> currPerf,
            double stopwatchFrequency = 0)
        {
            if (currPerf.IsEmpty) return;

            if (stopwatchFrequency > 0 && _count > 0)
            {
                int lastIdx = (_head - 1 + SlotCount) % SlotCount;
                double elapsedMs = (timestampTicks - _timestamps[lastIdx]) * 1000.0 / stopwatchFrequency;
                if (elapsedMs >= 0 && elapsedMs < MinRecordIntervalMs)
                    return;
            }

            int copyLen = Math.Min(currPerf.Length, _slots[_head].Length);
            currPerf.Slice(0, copyLen).CopyTo(_slots[_head]);
            _timestamps[_head] = timestampTicks;
            _readCounts[_head] = copyLen;

            _head = (_head + 1) % SlotCount;
            if (_count < SlotCount) _count++;
        }

        public bool TryGetBaseline(
            long nowTicks,
            double stopwatchFrequency,
            out int readCount,
            out SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] perf)
        {
            readCount = 0;
            perf = Array.Empty<SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>();
            if (_count == 0 || stopwatchFrequency <= 0) return false;

            int bestIdx = -1;
            double bestDist = double.MaxValue;

            for (int i = 0; i < _count; i++)
            {
                int slotIdx = (_head - 1 - i + SlotCount * 2) % SlotCount;
                if (_readCounts[slotIdx] <= 0)
                    continue;

                double ageMs = (nowTicks - _timestamps[slotIdx]) * 1000.0 / stopwatchFrequency;
                if (ageMs >= MinBaselineAgeMs && ageMs <= MaxBaselineAgeMs)
                {
                    double dist = Math.Abs(ageMs - TargetBaselineAgeMs);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestIdx = slotIdx;
                    }
                }
            }

            if (bestIdx < 0) return false;

            readCount = _readCounts[bestIdx];
            perf = _slots[bestIdx];
            return true;
        }

        public static void ComputeDeltaBreakdown(
            in SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION curr,
            in SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION prev,
            out double totalPct,
            out double userPct,
            out double kernelPurePct,
            out double dpcPct,
            out double isrPct,
            out long dTotal,
            out long dActive,
            out long dUser,
            out long dKernelPure,
            out long dDpc,
            out long dIsr)
        {
            long dIdle = Math.Max(0, curr.IdleTime - prev.IdleTime);
            long dKernel = Math.Max(0, curr.KernelTime - prev.KernelTime);
            dUser = Math.Max(0, curr.UserTime - prev.UserTime);
            dDpc = Math.Max(0, curr.DpcTime - prev.DpcTime);
            dIsr = Math.Max(0, curr.InterruptTime - prev.InterruptTime);

            dTotal = Math.Max(1, dKernel + dUser);
            dActive = Math.Max(0, (dKernel - dIdle) + dUser);
            dKernelPure = Math.Max(0, dKernel - dIdle - dDpc - dIsr);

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

            double partsSum = userPct + kernelPurePct + dpcPct + isrPct;
            if (partsSum > 100.0)
            {
                double s = 100.0 / partsSum;
                userPct *= s;
                kernelPurePct *= s;
                dpcPct *= s;
                isrPct *= s;
            }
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
    IReadOnlyList<ProcessEntry> AllProcesses,
    long FrameSeq = 0,
    long ProcessScanStartTicks = 0);
