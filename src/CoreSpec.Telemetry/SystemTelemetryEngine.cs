using System.Diagnostics;
using System.Globalization;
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

    private readonly ProcessorGroupPlan _cpuGroups;
    private readonly CpuTimeSampler _cpuTime;
    private readonly CpuThermalMap _thermalMap;

    private readonly StorageTemperatureReader _storageTemp = new();
    private readonly CpuThermalBridgeReader _cpuThermal = new();
    private readonly object _hwSyncLock = new();
    private int _hwCleanupInFlight;
    private int _hwCleanupDispatchedCount;
    internal int HwCleanupTimeoutMsForTest = 1500;
    private readonly DriveCapacityCache _driveCapacity;
    private volatile DiskDetails _diskDetails = DiskDetails.Empty;
    private volatile CpuThermalSnapshot _cachedCpuThermal = CpuThermalSnapshot.Unavailable;
    private long _lastDiskTempTickMs;
    private long _lastCpuTempTickMs;
    private int _diskTempRefreshRunning;
    private int _cpuTempRefreshRunning;

    private readonly object _selectedProcLock = new();
    private uint? _selectedPid;
    private long? _selectedCreateTime;
    private long _selectionStartTicks;

    private readonly object _netFocusLock = new();
    private volatile NetworkFocusHistory? _netFocus;
    private long _netFocusEpoch;
    private long _focusProjectionId;
    private (uint Pid, long Created)? _lastExitedFocus;
    private bool _frozenFocusActive;
    public long NetworkFocusEpoch => Interlocked.Read(ref _netFocusEpoch);

    private readonly record struct ProcIdentityCacheEntry(
        long CreateTime,
        string Key,
        string FamilyKey,
        string Category,
        string RiskLevel,
        bool MetaResolved,
        bool HasServices,
        bool IsCritical,
        bool IsSelfOrOwned);

    private readonly List<RawProcessRecord> _rawProcBuf = new(1024);
    private OwnedProcessIndex _ownedProcesses = new();
    // Only synchronous consumers under _procScanLock; never publish this mutable index.
    private readonly HashSet<(uint Pid, long CreateTime)> _aliveKeysScratch = new();
    private readonly Dictionary<(uint Pid, long CreateTime), PrevProcSample> _prevProcs = new(1024);
    private readonly Dictionary<(uint Pid, long CreateTime), ProcHistoryRing> _procHistory = new(1024);
    // One identity per PID. A generation change invalidates every cached property together.
    private readonly Dictionary<uint, ProcIdentityCacheEntry> _procIdentityCache = new(1024);
    private readonly List<(uint Pid, long CreateTime)> _pruneProcKeysScratch = new();

    // 60s native ring buffer
    private readonly HistoryFrame?[] _ring = new HistoryFrame?[HistoryCapacity];
    private int _ringHead;
    private int _ringCount;
    private long _timelineVersion;
    // Two-tier bounded replay frame pinning (<= 60 immutable HistoryFrame refs, zero deep copy)
    private Dictionary<long, HistoryFrame>? _reviewWindowFrames;
    private List<HistoryTickSummary>? _reviewWindowTimeline;
    private Dictionary<long, HistoryFrame>? _pinnedReplayWindowFrames;
    private List<HistoryTickSummary>? _pinnedReplayTimeline;
    private HistoryFrame? _pinnedReplayFrame;
    private readonly List<SpikeEvent> _spikes = new(MaxSpikes);
    private readonly TrayObservationSampler _trayObservations = new();
    private bool _followUpEnabled = true;
    private bool _followUpBusy;
    private int _followUpEpoch;
    internal int FollowUpEpoch => Volatile.Read(ref _followUpEpoch);

    // Jobs publish only into the interval they captured. Swapping this reference
    // never takes a collector lock, including during a rapid pause/resume/pause.
    private volatile SensorInterval _sensors = new();

    internal sealed class SensorInterval
    {
        internal readonly NetSpikeBaseline Baseline = new();
        internal readonly DiskRateProjection DiskRates = new();
        internal readonly RateHistory Rates = new();
        internal readonly MemoryCache Memory = new();
        internal readonly RateClock AdapterClock = new(), DiskClock = new();
        internal long? DiskMeasured, AdapterMeasured;
        internal DiskTelemetry? Disk;
        internal bool BreakBefore;
        internal volatile bool PrimeDisk;
        internal volatile PdhSampleResult? Fast;
        internal sealed record AdapterReading(NetworkTelemetry Data, bool HasPhysicalRate);
        internal volatile AdapterReading? Network;
        internal volatile IReadOnlyList<PdhLogicalDiskSample>? Disks;
        internal volatile PdhDiskBatch? DiskBatch;
        internal long FastDue, AdapterStamp;
        internal bool ResetCpu;       // _sampleLock
        private bool _resetProcesses; // _procScanLock
        internal volatile bool PrimeFast;
        internal volatile bool PrimeAdapters;
        internal readonly bool Rebased;
        private readonly long _startedMs;

        internal SensorInterval(bool rebase = false, long startedMs = 0, bool continuingGovernance = false)
        {
            Rebased = PrimeFast = PrimeAdapters = rebase;
            PrimeDisk = BreakBefore = rebase;
            // Governance still measures CPU while the presentation is paused.
            // Only its uninterrupted NT counters can cross the pause edge.
            ResetCpu = _resetProcesses = rebase && !continuingGovernance;
            _startedMs = startedMs;
        }

        internal bool TakeProcessPrimer(bool complete)
        {
            if (!complete || !_resetProcesses) return false;
            _resetProcesses = false;
            return true;
        }

        // Do not strand all telemetry if a provider hangs or never returns data.
        internal bool Waiting(long nowMs) => (PrimeFast || PrimeAdapters) && nowMs - _startedMs < 1000;
        internal bool Priming(long nowMs) => Waiting(nowMs) || (PrimeDisk && nowMs - _startedMs < 1000);
        internal long WarmupDeadline => _startedMs + 1000;

        private long? _lastBaselineStamp;
        internal void RecordNetwork(long nowMs, double? mbps, bool valid, long? stamp = null)
        {
            if (!valid || !mbps.HasValue || (stamp.HasValue && stamp == _lastBaselineStamp)) return;
            _lastBaselineStamp = stamp;
            Baseline.Add(nowMs, mbps.Value);
        }

        // The fast collector can observe an older disk query while the disk
        // worker is still resetting. Do not clone fast samples on each UI tick.
        internal IReadOnlyList<PdhLogicalDiskSample> CurrentDisks(PdhSampleResult sample) =>
            Disks ?? (Rebased ? Array.Empty<PdhLogicalDiskSample>() : sample.Disks);

        internal PdhDiskBatch CurrentDiskBatch(PdhSampleResult sample) =>
            DiskBatch ?? (Rebased ? PdhDiskBatch.Empty : new PdhDiskBatch(sample.Disks, Array.Empty<PdhPhysicalDiskSample>()));
    }

    private static readonly PdhSampleResult NoPdh = new(null, new Dictionary<int, double>(0),
        null, null, null, Array.Empty<PdhLogicalDiskSample>());

    // 1000ms rolling ETW PID byte window & 1Hz history accumulator
    private readonly EtwRollingByteWindow _etwWindow = new();
    private volatile IReadOnlyDictionary<uint, PidNetRate> _latestSmoothedPidRates = new Dictionary<uint, PidNetRate>(0);
    private readonly HistoryAccumulator _history = new();
    private int _discardNextPidHarvest;

    // Fast Layer 1 PDH throttle (>= 500ms) & Layer 2 EWMA serial backpressure
    private int _fastPdhRefreshRunning;
    private long _lastProcScanTickMs;
    private double _ewmaProcScanMs = 8.0;
    private int _procScanRunning;
    private long _lastUiPushTickMs;
    private long _prevConnHarvestTicks;
    private long _prevProcScanTicks;
    private long _frameSeq;
    internal double LastProcessScanDtSec { get; private set; }
    private volatile IReadOnlyList<ProcessEntry> _latestAllProcesses = Array.Empty<ProcessEntry>();
    // The fast path must not mix counts, names and ratios from different scans.
    private volatile ProcessMemoryReadings? _processMemory;
    private long _nextHistoryCommitTickMs;
    private long _procHistoryEpoch;
    private int _tier1BuffersTrimmed;
    private readonly object _procScanLock = new();

    // Sample duration sliding window for P95
    private readonly double[] _sampleDurations = new double[60];
    private int _sampleDurationHead;
    private int _sampleDurationCount;

    // Async decoupled connection table & adapter refresh
    private static readonly NetworkTelemetry EmptyNetworkTelemetry = new(
        null, null, null, null, 0, 0, 0, 0, 0,
        Array.Empty<NetworkAdapterTelemetry>(),
        Array.Empty<NetworkConnectionEntry>());
    private static readonly DiskTelemetry EmptyDiskTelemetry =
        new(null, null, null, null, null, Array.Empty<DiskDriveTelemetry>());
    private long _lastConnRefreshTick;
    private int _connRefreshRunning;
    private int _adapterRefreshRunning;
    private int _diskRefreshRunning;

    // Fast verified NtQuerySystemInformation(2) memory path + Layer 3 slow process/thread/handle cache
    private static readonly uint PerfInfoSize = (uint)Marshal.SizeOf<PERFORMANCE_INFORMATION>();
    private static readonly uint MemoryStatusExSize = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();

    internal sealed record CachedSlowPerfSnapshot(
        int TotalProcesses,
        int TotalThreads,
        uint TotalHandles,
        double PageBytes,
        double PhysicalTotalPages,
        double? SystemCacheGb,
        bool NtSysPerfVerified);

    // Slow queries and a synchronous fallback can overlap. Order publications
    // by request, not by completion. No provider work is done under this lock.
    internal sealed class MemoryCache
    {
        private long _issued, _published;
        private volatile CachedSlowPerfSnapshot? _current;
        private long _lastSuccessMs;
        internal CachedSlowPerfSnapshot? Current => _current;
        internal long LastSuccessMs => Volatile.Read(ref _lastSuccessMs);
        internal long Begin() => Interlocked.Increment(ref _issued);

        internal void Complete(long ticket, CachedSlowPerfSnapshot? value)
        {
            lock (this)
            {
                if (ticket <= _published) return;
                _published = ticket;
                if (value != null)
                {
                    _current = value;
                    Volatile.Write(ref _lastSuccessMs, Environment.TickCount64);
                }
                else if (Current is { SystemCacheGb: not null } previous)
                    _current = previous with { SystemCacheGb = null };
            }
        }

        internal void Retire()
        {
            lock (this)
            {
                _published = long.MaxValue;
                _current = null;
            }
        }
    }

    private long _prevTimestampTicks;
    private int _tickCounter;
    private readonly uint _hostPid = (uint)Environment.ProcessId;
    private readonly uint _selfSessionId = QuerySelfSessionId();
    private volatile WebViewRegistration _browser = new(0);
    private Dictionary<uint, long>? _ownedSnapshotTree;
    private int _browserExitPending;
    private long _lastIdleCompactionTick;
    private volatile bool _tier1Active;
    private volatile bool _governanceActive;
    private volatile bool _governanceNeedsProbe;
    private int _governanceScanIntervalMs = 2000;
    private int _uiBuffersTrimmed;
    private int _tier0SensorBatchRunning;
    private readonly SystemResponsivenessProbe _responsiveness = new();
    private int _probeUpdatePending;
    private Func<GovernanceSummarySnapshot?>? _governanceSummaryProvider;
    private long _lastGovernanceTickMs;
    private volatile bool _flyoutVisible;
    private readonly GpuViewSession _gpuView = new();
    private bool _hardwareViewActive => _gpuView.Visible;
    private volatile bool _forceConnRefresh;
    private volatile bool _hasPortSearch;
    private volatile bool _paused;
    private volatile int _sampleIntervalMs = 1000;
    private volatile string _netTraceMode = "tier1_only"; // "tier1_only" | "always_on"
    private volatile string _activeView = "overview";
    private long _tier0IdleSinceTick;
    private long _etwIdleSinceTick;

    private long _prevSelfProcCpu100ns;
    private long _prevSelfCpuTicks;
    private long? _lastTier0SpikeScanTick;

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
    public event Action? SchedulerActivityChanged;
    public event Action<uint>? OwnedWebViewBrowserPidChanged;

    public CpuTopology Topology => _topology;
    public uint SelfSessionId => _selfSessionId;
    public bool IsElevated => _etw.IsElevated;
    public int SampleIntervalMs => _sampleIntervalMs;
    public string PerProcessNetStatus => _etw.Status;
    public string PerProcessNetError => _etw.LastError;
    public bool IsTier1OrFlyoutActive => _tier1Active || _flyoutVisible;
    public bool IsGpuSamplerReleased => !_gpuSampler.HasActiveHandles && !_gpuSampler.IsLoopRunning;
    public long GpuSampledFrames => _gpuSampler.SampledFrames;
    public GpuTelemetry LatestGpu => _gpuSampler.Latest;
    public NvmlProcessIdentity NvmlWorker => _gpuSampler.NvmlWorker;
    public uint OwnedWebViewBrowserPid => _browser.Pid;
    internal object HwSyncLockForTest => _hwSyncLock;
    internal int HwCleanupInFlightForTest => Volatile.Read(ref _hwCleanupInFlight);
    internal int HwCleanupDispatchedCountForTest => Volatile.Read(ref _hwCleanupDispatchedCount);
    public Task<bool> WaitForGpuResourcesReleasedAsync(int timeoutMs = 3000) => _gpuSampler.WaitForResourcesReleasedAsync(timeoutMs);
    internal bool IsTier1BuffersTrimmedForTest => Volatile.Read(ref _tier1BuffersTrimmed) == 1;
    internal bool IsUiBuffersTrimmedForTest => Volatile.Read(ref _uiBuffersTrimmed) == 1;
    internal bool CanReclaimBrowserBurstForTest => CanReclaimBrowserBurst;
    internal int GovernanceScanIntervalMsForTest => Volatile.Read(ref _governanceScanIntervalMs);
    internal bool GovernanceNeedsProbeForTest => _governanceNeedsProbe;
    internal bool HasNtProcessBufferForTest => _ntReader.HasProcessBuffer;
    internal void SetTier0IdleSinceTickForTest(long tickMs) => Volatile.Write(ref _tier0IdleSinceTick, tickMs);
    internal long LastProcScanTickMsForTest => Volatile.Read(ref _lastProcScanTickMs);
    internal FullCapturedFrame RunTier0TickForTest(long nowTick) => RunTier0Tick(nowTick);
    internal long SelectionStartTicksForTest
    {
        get { lock (_selectedProcLock) return _selectionStartTicks; }
    }

    internal void InjectFocusReadingForTest(long timestampMs, PidNetRate? rate)
    {
        lock (_netFocusLock)
            RecordFocusReadingLocked(_netFocus ?? throw new InvalidOperationException(), timestampMs, rate);
    }

    internal void InjectProcessFrameForTest(FullCapturedFrame frame)
    {
        bool retired;
        lock (_stateLock)
        {
            _latestFrame = frame;
            retired = PublishProcessOwnersLocked(frame.AllProcesses, frame.ProcessScanStartTicks);
        }
        if (retired) ApplyViewDemand();
    }

    internal List<HistoryTopProcess> BuildHistoryProcessSliceForTest(List<ProcessEntry> allEntries) => BuildHistoryProcessSlice(allEntries);
    public string? TryResolveExePath(uint pid, long createTime) => _meta.TryResolveExePath(pid, createTime);
    internal (uint? Pid, long Created, bool Port) NetworkDemandForTest
    {
        get { lock (_netFocusLock) return (_netFocus?.Pid, _netFocus?.Created ?? 0, _hasPortSearch); }
    }

    public void SetPortSearchActive(bool active)
    {
        if (active == _hasPortSearch) return;
        _hasPortSearch = active;
        if (active) RequestImmediateConnectionRefresh();
    }

    public SystemTelemetryEngine() : this(null, null) { }

    public SystemTelemetryEngine(
        Func<CancellationToken, INvmlSource?>? openNvml,
        EtwNetworkTraceCollector? etwCollector = null)
        : this(openNvml, new DriveCapacityCache(), etwCollector) { }

    internal SystemTelemetryEngine(
        Func<CancellationToken, INvmlSource?>? openNvml,
        DriveCapacityCache driveCapacity,
        EtwNetworkTraceCollector? etwCollector = null)
    {
        _driveCapacity = driveCapacity;
        _topology = CpuTopologyDetector.Detect(out _cpuGroups);
        _ntReader = new NtSystemSnapshotReader();
        _pdh = new PdhTelemetryCollector(readCorePerformance: _cpuGroups.GroupCount == 1 && _topology.BaseClockGhz > 0);
        // Construction already primed and read the disk query. Do not issue a
        // third read at startup or date that batch with the first UI timestamp.
        PublishDisk(_sensors, _pdh.CachedDiskBatch);
        _sensors.DiskClock.Start(Environment.TickCount64, 1000, coldStart: true);
        _net = new NetworkTelemetryCollector();
        _meta = new ProcessMetadataCache();
        _etw = etwCollector ?? new EtwNetworkTraceCollector();
        _stabilizer = new ProcessProjectionStabilizer(topology: _topology);
        _gpuSampler = new GpuTelemetrySampler(() => _latestAllProcesses, null, openNvml);

        _cpuTime = new CpuTimeSampler(_topology);
        _thermalMap = new CpuThermalMap(_topology, _cpuGroups.GroupCount);
    }

    public void Start()
    {
        if (_disposed || _loopTask != null) return;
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

    public void SetGovernanceActive(bool active) => SetGovernanceActive(active, active, 2000);

    public void SetGovernanceActive(bool active, bool needsResponsivenessProbe, int scanIntervalMs = 2000)
    {
        bool effectiveProbe = active && needsResponsivenessProbe;
        int clampedInterval = Math.Clamp(scanIntervalMs, 500, 3000);
        bool activeChanged;
        bool probeChanged;
        bool intervalShrank;
        lock (_stateLock)
        {
            if (_disposed) return;
            activeChanged = active != _governanceActive;
            probeChanged = effectiveProbe != _governanceNeedsProbe;
            intervalShrank = clampedInterval < _governanceScanIntervalMs;
            if (!activeChanged && !probeChanged && clampedInterval == _governanceScanIntervalMs)
                return;

            _governanceActive = active;
            _governanceNeedsProbe = effectiveProbe;
            Volatile.Write(ref _governanceScanIntervalMs, clampedInterval);
            if (activeChanged && active)
            {
                Interlocked.Exchange(ref _tier1BuffersTrimmed, 0);
                Interlocked.Exchange(ref _uiBuffersTrimmed, 0);
                Volatile.Write(ref _lastGovernanceTickMs, 0);
            }
        }
        if (activeChanged || probeChanged)
        {
            UpdateProbeAsync();
            NotifySchedulerActivityChanged();
        }
        if (activeChanged || intervalShrank) SignalWake();
    }

    public (bool Interactive, bool ProbeActive) GetSchedulerActivityState()
    {
        lock (_stateLock)
        {
            return (_tier1Active || _flyoutVisible, NeedsProbe(_paused, _tier1Active, _governanceNeedsProbe));
        }
    }

    private void NotifySchedulerActivityChanged()
    {
        try { SchedulerActivityChanged?.Invoke(); } catch { }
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
                if (NeedsProbe(_paused, _tier1Active, _governanceNeedsProbe)) _responsiveness.Start();
                else _responsiveness.Stop();
            }
        });
    }

    public void SetTier1Active(bool active)
    {
        bool changed;
        lock (_stateLock)
        {
            changed = _tier1Active != active;
            _tier1Active = active;
            if (changed && !_flyoutVisible) ResetHistoryBoundaryLocked();
        }
        if (changed)
        {
            ApplyViewDemand();
            UpdateProbeAsync();
            NotifySchedulerActivityChanged();
        }
        if (active)
        {
            _net.InvalidateAdapterTopology();
            Interlocked.Exchange(ref _tier1BuffersTrimmed, 0);
            Interlocked.Exchange(ref _uiBuffersTrimmed, 0);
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
        bool wasActive;
        bool changed;
        lock (_stateLock)
        {
            wasActive = _tier1Active || _flyoutVisible;
            changed = _flyoutVisible != visible;
            _flyoutVisible = visible;
            if (wasActive != (_tier1Active || visible)) ResetHistoryBoundaryLocked();
        }
        if (changed) NotifySchedulerActivityChanged();
        if (visible)
        {
            Interlocked.Exchange(ref _tier1BuffersTrimmed, 0);
            Interlocked.Exchange(ref _uiBuffersTrimmed, 0);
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

    // Changes and preview ownership are serialized by _stateLock. A preview
    // can outlive a pause toggle, but never the page visit that requested it.
    internal sealed class GpuViewSession
    {
        private volatile bool _visible;
        private volatile GpuTelemetry _frozen = GpuTelemetry.Disabled;
        private int _epoch;
        private bool _priming;

        internal bool Visible => _visible;
        internal int Epoch => Volatile.Read(ref _epoch);
        internal GpuTelemetry Frozen => _frozen;

        internal void Apply(GpuTelemetrySampler sampler, bool visible, bool paused)
        {
            if (_visible != visible)
            {
                Interlocked.Increment(ref _epoch);
                _visible = visible;
                _priming = false;
            }
            if (!visible || !paused) _frozen = GpuTelemetry.Disabled;
            else if (sampler.Latest is { Enabled: true } sample) _frozen = sample;
            sampler.SetActive(visible && (!paused || _priming));
        }

        internal bool BeginPreview(GpuTelemetrySampler sampler, int epoch)
        {
            if (!_visible || epoch != _epoch) return false;
            _priming = true;
            sampler.SetActive(true);
            return true;
        }

        internal void EndPreview(GpuTelemetrySampler sampler, int epoch, bool paused)
        {
            if (epoch != _epoch) return;
            _priming = false;
            Apply(sampler, _visible, paused);
        }
    }

    public void SetHardwareViewActive(bool active)
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _gpuView.Apply(_gpuSampler, active, _paused);
            if (!active) ClearHardwareCachesAndFrameState();
        }
        if (active) SignalWake();
        else CleanupHardwareResourcesNonBlocking();
    }

    /// <summary>
    /// Explicit first frame on a background worker. Release a paused GPU
    /// preview before waiting for the slower disk and CPU thermal reads.
    /// </summary>
    public void EnsureHardwareSensorsSampledNow()
    {
        int epoch = _gpuView.Epoch;
        if (_disposed || !_hardwareViewActive) return;
        bool hwLockTaken = false;
        try
        {
            Monitor.TryEnter(_hwSyncLock, 5500, ref hwLockTaken);
            if (!hwLockTaken)
            {
                Trace.TraceWarning("TelemetryEngine.EnsureHardwareSensorsSampledNow: timed out waiting for _hwSyncLock (5500ms); skipping preview.");
                return;
            }
            lock (_stateLock)
            {
                if (_disposed || !_gpuView.BeginPreview(_gpuSampler, epoch)) return;
            }
            GpuTelemetry gpu;
            try
            {
                // A paused view gets one preview only. Allow the worker's
                // handshake + first read budgets, but remain cancellable on leave.
                _gpuSampler.EnsureSampledNow(_paused ? 5000 : 1200);
                gpu = _gpuSampler.Latest;
            }
            finally
            {
                lock (_stateLock) _gpuView.EndPreview(_gpuSampler, epoch, _paused);
            }
            if (_disposed || epoch != _gpuView.Epoch) return;

            var cpuTherm = _cpuThermal.Sample(forceRefresh: true);
            long nowMs = Environment.TickCount64;
            lock (_stateLock)
            {
                if (_disposed || epoch != _gpuView.Epoch) return;
                _cachedCpuThermal = cpuTherm;
                Volatile.Write(ref _lastCpuTempTickMs, nowMs);

                if (_latestFrame != null)
                {
                    _latestFrame = _latestFrame with
                    {
                        Cpu = InjectCpuThermal(_latestFrame.Cpu, cpuTherm),
                        Gpu = gpu
                    };
                }
            }
        }
        finally
        {
            if (hwLockTaken) Monitor.Exit(_hwSyncLock);
        }
        SampleDiskDetails(epoch, preview: true);
    }

    // A slow volume must never hold the lock used for GPU/CPU reads or disposal.
    // Only the disk worker and the explicit first preview can reach this path.
    private void SampleDiskDetails(int epoch, bool preview)
    {
        bool Current() => !_disposed && _hardwareViewActive && _gpuView.Epoch == epoch && (preview || !_paused);
        if (!Current()) return;
        var capacity = _driveCapacity.Read(Environment.TickCount64);
        if (!Current()) return;
        bool hwLockTaken = false;
        try
        {
            Monitor.TryEnter(_hwSyncLock, 1500, ref hwLockTaken);
            if (!hwLockTaken)
            {
                Trace.TraceWarning("TelemetryEngine.SampleDiskDetails: timed out waiting for _hwSyncLock (1500ms); skipping disk temp refresh.");
                return;
            }
            if (!Current()) return;
            var temps = _storageTemp.ReadDrives(capacity.Names, forceRefresh: preview);
            lock (_stateLock)
            {
                if (!Current()) return;
                _diskDetails = new DiskDetails(capacity, temps);
                if (preview)
                {
                    Volatile.Write(ref _lastDiskTempTickMs, Environment.TickCount64);
                    if (_latestFrame != null)
                        _latestFrame = _latestFrame with { Disk = _diskDetails.Apply(_latestFrame.Disk) };
                }
            }
        }
        finally
        {
            if (hwLockTaken) Monitor.Exit(_hwSyncLock);
        }
    }

    public void SetSelectedProcess(uint? pid, long? createTime = null)
    {
        if (pid is not > 0) { pid = null; createTime = null; }
        lock (_selectedProcLock)
        {
            // View changes resend the same selection. Only a new lifetime
            // needs a new lower bound for authoritative process scans.
            if (_selectedPid == pid && _selectedCreateTime == createTime) return;
            _selectedPid = pid;
            _selectedCreateTime = createTime;
            _selectionStartTicks = createTime is > 0 ? Stopwatch.GetTimestamp() : 0;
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

        long queryStartTicks = Stopwatch.GetTimestamp();
        bool ntOk = NtSystemSnapshotReader.TryReadSingleProcessState(
            pid, createTime, out bool ntSuspended, out int ntBasePriority, out _, out bool foundInOs);

        if (ntOk && !foundInOs && createTime > 0)
        {
            bool retired;
            lock (_stateLock)
            {
                // Exact lookup is direct evidence even if no other rows survive.
                lock (_netFocusLock)
                {
                    retired = _netFocus is { } focus && focus.Pid == pid && focus.Created == createTime &&
                        queryStartTicks > focus.StartedTicks;
                    if (retired) RetireNetworkFocusLocked();
                }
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
            if (retired) ApplyViewDemand();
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

    public void UpdateCachedProcessAffinity(uint pid, long createTime, ulong affinityMask)
    {
        if (pid <= 4 || createTime <= 0 || affinityMask == 0) return;
        _meta.UpdateCachedAffinityMask(pid, createTime, affinityMask);
        lock (_stateLock)
        {
            if (_latestFrame == null || _latestFrame.AllProcesses.Count == 0) return;
            var list = _latestFrame.AllProcesses;
            List<ProcessEntry>? updated = null;
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (p.Pid == pid && p.CreateTime == createTime && p.AffinityMask != affinityMask)
                {
                    updated ??= new List<ProcessEntry>(list);
                    updated[i] = p with { AffinityMask = affinityMask };
                }
            }
            if (updated != null)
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
            }
            if (_tier1Active || _flyoutVisible) SignalWake();
        }
    }

    // Only authoritative process publication can retire a subscription.
    // A late projection or a scan already superseded by pause must not do so.
    private bool PublishProcessOwnersLocked(IReadOnlyList<ProcessEntry> rows, long scanStartedTicks,
        HashSet<(uint Pid, long CreateTime)>? alive = null)
    {
        lock (_netFocusLock)
        {
            _latestAllProcesses = rows;
            if (_netFocus == null || !_netFocus.ConfirmsExit(rows, scanStartedTicks, alive)) return false;
            RetireNetworkFocusLocked();
            return true;
        }
    }

    private void RetireNetworkFocusLocked()
    {
        var focus = _netFocus!;
        // A minimized browser can still request this same drawer on resume.
        // Remember only its retired identity, never a process row or callback.
        _lastExitedFocus = (focus.Pid, focus.Created);
        _netFocus = null;
        Interlocked.Increment(ref _netFocusEpoch);
    }

    internal static bool NeedsBucketReset(int scope, uint? previousPid, long previousCreated, uint? pid, long created) =>
        scope > 0 && scope == pid && (previousPid != pid || previousCreated != created);

    public void SetNetworkFocus(uint? pid, long createTime = 0, Action<long>? onConnectionsReady = null)
    {
        uint? nextPid = pid is > 0 && createTime > 0 ? pid : null;
        long nextCt = nextPid.HasValue ? createTime : 0L;
        bool changed;
        lock (_netFocusLock)
        {
            if (_disposed || (nextPid.HasValue && _lastExitedFocus == (nextPid.Value, nextCt))) return;
            changed = _netFocus?.Pid != nextPid || (_netFocus?.Created ?? 0) != nextCt;
            if (changed)
            {
                // Scope changes already reset buckets in SetConnectionScope.
                // Only a PID retained with a different lifetime needs an explicit reset.
                if (NeedsBucketReset(_etw.ConnectionScope, _netFocus?.Pid, _netFocus?.Created ?? 0, nextPid, nextCt))
                    _etw.ClearConnectionBuckets();
                long subscriptionId = Interlocked.Increment(ref _netFocusEpoch);
                _netFocus = nextPid.HasValue
                    ? new NetworkFocusHistory(nextPid.Value, nextCt, subscriptionId, onConnectionsReady) : null;
            }
        }
        ApplyViewDemand();
        if (changed && nextPid.HasValue) RequestImmediateConnectionRefresh();
    }

    internal static bool NeedsProbe(bool paused, bool console, bool governance) =>
        governance || (console && !paused);

    internal static int ConnectionScope(bool paused, bool console, string view, uint? focusPid) =>
        paused || !console ? 0 :
        string.Equals(view, "network", StringComparison.OrdinalIgnoreCase) ? -1 :
        (int)focusPid.GetValueOrDefault();

    public void ApplyViewDemand()
    {
        // Serialize the decision and write so a concurrent view change cannot
        // restore a stale non-zero scope after pause has returned.
        lock (_netFocusLock)
            _etw.SetConnectionScope(ConnectionScope(_paused, _tier1Active, _activeView, _netFocus?.Pid));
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
        SignalWake(); // Adapter cadence follows the setting even in the tray.
    }

    public void SetTrayFollowUp(bool enabled)
    {
        lock (_stateLock)
        {
            if (_followUpEnabled == enabled) return;
            _followUpEnabled = enabled;
            Interlocked.Increment(ref _followUpEpoch);
        }
    }

    public void SetNetTraceMode(string mode)
    {
        string normalized = string.Equals(mode, "always_on", StringComparison.OrdinalIgnoreCase)
            ? "always_on"
            : "tier1_only";
        if (_netTraceMode == normalized) return;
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

    private static uint QuerySelfSessionId() =>
        Kernel32Api.ProcessIdToSessionId((uint)Environment.ProcessId, out uint sessionId) ? sessionId : 0u;

    public void ReleaseReviewPin()
    {
        lock (_stateLock)
        {
            _reviewWindowFrames = null;
            _reviewWindowTimeline = null;
        }
    }

    public void ClearReplayPin()
    {
        lock (_stateLock)
        {
            _pinnedReplayWindowFrames = null;
            _pinnedReplayTimeline = null;
            _pinnedReplayFrame = null;
            _reviewWindowFrames = null;
            _reviewWindowTimeline = null;
        }
    }

    public void SetOwnedWebViewBrowserPid(uint pid)
    {
        lock (_stateLock)
        {
            if (_browser.Pid == pid) return;
            var registration = new WebViewRegistration(pid);
            // EnsureCoreWebView2Async can finish after capture, even while
            // paused. Publish a new list without editing a reader's snapshot.
            var rows = OwnedProcessIndex.Adopt(_latestAllProcesses, _hostPid, registration);
            if (!ReferenceEquals(rows, _latestAllProcesses))
            {
                if (_latestFrame is { } frame && ReferenceEquals(frame.AllProcesses, _latestAllProcesses))
                    _latestFrame = frame with { AllProcesses = rows };
                _latestAllProcesses = rows;
            }
            _browser = registration;
            _ownedSnapshotTree = null;
            Interlocked.Exchange(ref _browserExitPending, pid == 0 ? 1 : 0);
        }
        try { OwnedWebViewBrowserPidChanged?.Invoke(pid); } catch { }
    }

    public IReadOnlyList<(uint Pid, long CreateTime)> SetOwnedWebViewBrowserPidAndSnapshotTree(uint pid)
    {
        if (pid == 0)
        {
            SetOwnedWebViewBrowserPid(0);
            return Array.Empty<(uint, long)>();
        }

        var rawSnapshot = new List<RawProcessRecord>(512);
        if (!_disposed)
        {
            try { _ntReader.ReadAllProcesses(rawSnapshot, out _); }
            catch { rawSnapshot.Clear(); }
        }

        var registration = new WebViewRegistration(pid);
        var treeIndex = new OwnedProcessIndex();
        var ownedSet = treeIndex.Refresh(rawSnapshot, _hostPid, registration);

        var ownedEntries = new List<(uint Pid, long CreateTime)>(Math.Max(4, ownedSet.Count));
        var snapTree = new Dictionary<uint, long>(Math.Max(4, ownedSet.Count));
        for (int i = 0; i < rawSnapshot.Count; i++)
        {
            var r = rawSnapshot[i];
            if (r.Pid == 0 || r.Pid == _hostPid || !ownedSet.Contains(r.Pid)) continue;
            if (r.CreateTime > 0)
            {
                ownedEntries.Add((r.Pid, r.CreateTime));
                snapTree[r.Pid] = r.CreateTime;
            }
            else
            {
                snapTree.TryAdd(r.Pid, 0);
            }
        }
        snapTree.TryAdd(pid, 0);

        lock (_stateLock)
        {
            var rows = OwnedProcessIndex.Adopt(_latestAllProcesses, _hostPid, registration);
            if (!ReferenceEquals(rows, _latestAllProcesses))
            {
                if (_latestFrame is { } frame && ReferenceEquals(frame.AllProcesses, _latestAllProcesses))
                    _latestFrame = frame with { AllProcesses = rows };
                _latestAllProcesses = rows;
            }
            _browser = registration;
            _ownedSnapshotTree = snapTree;
            Interlocked.Exchange(ref _browserExitPending, 0);
        }
        try { OwnedWebViewBrowserPidChanged?.Invoke(pid); } catch { }
        return ownedEntries;
    }

    public IReadOnlySet<uint> GetOwnedProcessIds()
    {
        WebViewRegistration browser;
        IReadOnlyList<ProcessEntry> rows;
        Dictionary<uint, long>? snapTree;
        lock (_stateLock) { browser = _browser; rows = _latestAllProcesses; snapTree = _ownedSnapshotTree; }
        var ids = OwnedProcessIndex.ControlIds(rows, _hostPid, browser, NvmlWorker.Pid);
        if (snapTree is { Count: > 0 })
        {
            var merged = new HashSet<uint>(ids);
            foreach (uint ownedPid in snapTree.Keys) merged.Add(ownedPid);
            return merged;
        }
        return ids;
    }

    public void SetPaused(bool paused)
    {
        // Serialize the transition with final history and UI publication, not
        // with sensor collection. In-flight scans may still feed governance.
        lock (_stateLock)
        {
            if (_disposed || _paused == paused) return;
            var previous = _sensors;
            var next = new SensorInterval(rebase: true, startedMs: Environment.TickCount64,
                continuingGovernance: paused && _governanceActive);
            lock (previous.Rates)
                next.Rates.CarryTail(previous.Rates, previous.BreakBefore, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            previous.Memory.Retire();
            _sensors = next;
            _paused = paused;
            lock (_netFocusLock)
            {
                _frozenFocusActive = paused && _etw.IsActive && _netFocus != null;
                if (_netFocus != null)
                {
                    if (!paused) _netFocus.Interrupt();
                    Interlocked.Increment(ref _netFocusEpoch);
                }
                if (paused) _net.BeginRefresh(); // invalidate queued tables without waiting for native reads
            }
            Volatile.Write(ref _nextHistoryCommitTickMs, 0);
            _gpuView.Apply(_gpuSampler, _hardwareViewActive, paused);
            ResetHistoryBoundaryLocked();
            Interlocked.Exchange(ref _discardNextPidHarvest, 1);
        }

        ApplyViewDemand();
        UpdateProbeAsync();
        NotifySchedulerActivityChanged();
        if (paused)
        {
            // Stop joins the consumer. Keep it off the STA, including when the
            // engine is used manually without Start() and has no running loop.
            if (_etw.IsElevated) _ = Task.Run(StopEtwIfStillPaused);
        }
        else
        {
            _forceConnRefresh = true;
            ClearCpuSlidingWindow();
        }
        SignalWake();
    }

    private void StopEtwIfStillPaused()
    {
        lock (_sampleLock)
        {
            if (_disposed || !_paused) return;
            // Preserve terminal consumer failures and 183 cooldown. Never stop
            // by name or reset the collector's retry state on a UI transition.
            if (_etw.IsActive) _etw.Stop("paused_tier0");
            else _etw.ReapFailedConsumer();
            _etwWindow.Clear();
            _latestSmoothedPidRates = EtwRollingByteWindow.EmptyRates;
            _etw.RecordEventsPerSec(0);
        }
    }

    private void ResetHistoryBoundaryLocked()
    {
        Interlocked.Increment(ref _followUpEpoch);
        _history.Reset(Stopwatch.GetTimestamp());
        _processMemory = null;
        Volatile.Write(ref _lastProcScanTickMs, 0);
        Volatile.Write(ref _lastUiPushTickMs, 0);
    }

    public bool IsPaused => _paused;

    private void ClearCpuSlidingWindow() => _cpuTime.ClearWindow();

    private void ClearHardwareCachesAndFrameState()
    {
        lock (_stateLock)
        {
            _diskDetails = DiskDetails.Empty;
            Volatile.Write(ref _lastDiskTempTickMs, 0);

            _cachedCpuThermal = CpuThermalSnapshot.Unavailable;
            Volatile.Write(ref _lastCpuTempTickMs, 0);

            if (_latestFrame != null)
            {
                _latestFrame = _latestFrame with
                {
                    Cpu = StripCpuTemperatures(_latestFrame.Cpu),
                    Disk = DiskDetails.Empty.Apply(_latestFrame.Disk),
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

        if (Interlocked.CompareExchange(ref _hwCleanupInFlight, 1, 0) != 0)
            return;

        Interlocked.Increment(ref _hwCleanupDispatchedCount);
        int timeoutMs = Volatile.Read(ref HwCleanupTimeoutMsForTest);
        _ = Task.Run(() =>
        {
            bool bgLockTaken = false;
            try
            {
                Monitor.TryEnter(_hwSyncLock, timeoutMs, ref bgLockTaken);
                if (!bgLockTaken)
                {
                    Trace.TraceWarning("TelemetryEngine.CleanupHardwareResourcesNonBlocking: timed out waiting for _hwSyncLock ({0}ms); skipping deferred cleanup.", timeoutMs);
                    return;
                }
                if (!_hardwareViewActive || _disposed)
                {
                    _storageTemp.ClearCache();
                    _cpuThermal.Reset();
                }
            }
            catch
            {
            }
            finally
            {
                if (bgLockTaken) Monitor.Exit(_hwSyncLock);
                Interlocked.Exchange(ref _hwCleanupInFlight, 0);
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

    private long NextUiTick()
    {
        if (!IsTier1OrFlyoutActive) return long.MaxValue;
        long last = Volatile.Read(ref _lastUiPushTickMs);
        return last == 0 ? 0 : last + _sampleIntervalMs;
    }

    private int NextDelay(long now)
    {
        var interval = _sensors;
        bool warming = interval.Priming(now);
        long network = interval.AdapterClock.Due(SamplingClock.AdapterPeriod(_sampleIntervalMs));
        long disk = interval.DiskClock.Due(1000);
        bool tier0Busy = Volatile.Read(ref _tier0SensorBatchRunning) != 0;
        // Overdue workers signal on exit. Never spin while a provider hangs.
        if (network <= now && (Volatile.Read(ref _adapterRefreshRunning) != 0 || tier0Busy)) network = long.MaxValue;
        if (disk <= now && (Volatile.Read(ref _diskRefreshRunning) != 0 || tier0Busy)) disk = long.MaxValue;
        return SamplingClock.Delay(now,
            warming ? interval.WarmupDeadline : Volatile.Read(ref _nextHistoryCommitTickMs),
            warming ? long.MaxValue : NextUiTick(), network, disk);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int delay = NextDelay(Environment.TickCount64);
                if (_paused && !_governanceActive)
                {
                    // Resume, changes in governance demand and cancellation all
                    // wake the loop; a paused idle tray needs no polling timer.
                    delay = Timeout.Infinite;
                }
                else if (_paused && _governanceActive)
                {
                    int govInterval = Volatile.Read(ref _governanceScanIntervalMs);
                    long elapsed = Environment.TickCount64 - Volatile.Read(ref _lastGovernanceTickMs);
                    delay = (int)Math.Clamp(govInterval - elapsed, 1, govInterval);
                }
                bool requested = await _wakeSignal.WaitAsync(delay, ct).ConfigureAwait(false);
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
                var interval = _sensors;
                long now = Environment.TickCount64;
                if (interval.Priming(now))
                {
                    lock (_sampleLock)
                    {
                        if (_paused || interval != _sensors || _disposed) continue;
                        try { PrepareCpuInterval(interval); }
                        catch (Exception ex) { Trace.TraceWarning("CPU primer: {0}", ex.GetType().Name); }
                        TriggerSensorRefreshesLocked(isTier1Now, includeFastPdh: true, Environment.TickCount64);
                    }
                    continue;
                }
                if (now < Volatile.Read(ref _nextHistoryCommitTickMs) && now < NextUiTick() &&
                    !(isTier1Now && requested))
                {
                    // A rate deadline alone needs neither a process scan nor an
                    // ETW harvest, CPU sample, UI push or a history row.
                    lock (_sampleLock) TriggerSensorRefreshesLocked(isTier1Now, includeFastPdh: false, Environment.TickCount64);
                    continue;
                }
                if (!isTier1Now)
                {
                    try
                    {
                        var tier0Frame = RunTier0Tick(now);
                        if (!_paused && !_disposed && interval == _sensors)
                            FrameCaptured?.Invoke(tier0Frame);
                    }
                    catch
                    {
                        // Keep sampler resilient against transient OS errors
                    }
                    continue;
                }

                long fastStartTicks = Stopwatch.GetTimestamp();
                FastTelemetrySnapshot? fastOut = null;
                bool launchLayer2 = false;
                Layer2Inputs? layer2Inputs = null;
                bool layer2HandedOff = false;

                try
                {
                    var governance = ReadGovernanceSummary();
                    lock (_sampleLock)
                    {
                        if (_paused || interval != _sensors) continue;
                        RunTier1Layer1TickLocked(governance, out fastOut, out launchLayer2, out layer2Inputs);
                    }

                    if (fastOut != null && !_paused && !_disposed && _history.IsCurrent(fastStartTicks))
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
            if (_disposed) throw new ObjectDisposedException(nameof(SystemTelemetryEngine));
            // Manual readers without a running loop own their history clock.
            // A live snapshot request must not reset the resident deadline.
            frame = SampleOnceLocked(forceProcessScan, governance, forceCommitHistory: _loopTask == null, out pending, out scanned);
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
        SpikeEvent? Spike,
        IReadOnlyDictionary<uint, PidNetRate>? SpikeRates,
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
        double? PhysNetMbps,
        double AvgRecentNetMbps,
        bool Recordable,
        bool HasPhysicalRate);

    // Called under _sampleLock, never under the UI transition lock.
    private void PrepareCpuInterval(SensorInterval interval)
    {
        if (!interval.ResetCpu) return;
        _prevTimestampTicks = 0;
        _prevSelfCpuTicks = 0;
        _cpuTime.Prime(ReadCpuCounters());
        interval.ResetCpu = false;
    }

    private Layer1Sensors CollectLayer1SensorsLocked(bool isTier1, bool synchronousPdh, bool triggerConnRefresh)
    {
        long swStart = Stopwatch.GetTimestamp();
        var interval = _sensors;
        long nowUtcMs, nowTickMs;
        DiskTelemetry diskTelemetry;
        SensorInterval.AdapterReading? rates;
        lock (interval.Rates)
        {
            nowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            nowTickMs = Environment.TickCount64;
            diskTelemetry = SamplingClock.Fresh(interval.DiskMeasured, nowTickMs)
                ? interval.Disk ?? EmptyDiskTelemetry : EmptyDiskTelemetry;
            rates = SamplingClock.Fresh(interval.AdapterMeasured, nowTickMs) ? interval.Network : null;
        }
        string timeLabel = DateTime.Now.ToString("HH:mm:ss");
        bool recordable = !interval.Priming(nowTickMs);
        PrepareCpuInterval(interval);
        double dtSec = _prevTimestampTicks > 0
            ? Math.Max(0.05, (swStart - _prevTimestampTicks) / (double)Stopwatch.Frequency)
            : 1.0;
        _prevTimestampTicks = swStart;
        double wall100ns = dtSec * 10_000_000.0;
        _tickCounter++;

        // Capture the subscription before harvest. A switch away and back to
        // the same PID/CT is a new subscription, not a continuation.
        var focus = _tier1Active && !_paused ? _netFocus : null;
        var focusRows = _latestAllProcesses;
        bool focusPrimed = focus != null && _etw.IsActive;
        PidNetRate? focusRate = null;

        // Manage ETW lifecycle with Tier-0 20s grace gating
        ManageEtwLifecycle(isTier1, nowTickMs);

        // Single-harvest boundary: ONLY Layer 1 harvests PID raw deltas into the 1000ms rolling byte window
        bool discardHarvest = Interlocked.Exchange(ref _discardNextPidHarvest, 0) != 0;
        EtwPidDeltaBatch? rawPidHarvest = !_paused && _etw.IsActive ? _etw.HarvestPidDeltaBytes() : null;
        if (discardHarvest)
        {
            // The first harvest may span the entire pause. Never report it as one second of traffic.
            _etwWindow.Clear();
            _latestSmoothedPidRates = EtwRollingByteWindow.EmptyRates;
            _etw.ClearConnectionBuckets();
            _etw.RecordEventsPerSec(0);
        }
        else if (rawPidHarvest != null)
        {
            // Publish atomically with respect to Layer 2 identity invalidation. No other
            // lock is acquired inside this section, including during ETW shutdown.
            double smoothedEventsPerSec;
            lock (_etwWindow.SyncRoot)
            {
                _etwWindow.Push(rawPidHarvest, nowTickMs, Math.Clamp((long)Math.Round(dtSec * 1000.0), 50, 1000));
                _latestSmoothedPidRates = _etwWindow.GetSmoothedRates(nowTickMs, out smoothedEventsPerSec,
                    _etw.ConnectionScope != 0 ? Volatile.Read(ref _lastConnRefreshTick) : long.MaxValue);
                if (focus != null && focusPrimed && recordable)
                    focusRate = _etwWindow.FocusRate(focus.Pid);
            }
            _etw.RecordEventsPerSec(smoothedEventsPerSec);
        }
        else if (!_etw.IsActive && _latestSmoothedPidRates.Count > 0)
        {
            _etwWindow.Clear();
            _latestSmoothedPidRates = EtwRollingByteWindow.EmptyRates;
        }

        // 1. CPU per-core performance via NtQuerySystemInformation(8) (~0.1ms)
        int cpuRead = ReadCpuCounters();

        // 2. Fast English PDH counters: synchronous on cold start or forced process scan, otherwise async Layer 3 >= 500ms (Tier-1) / 1000ms (Tier-0)
        PdhSampleResult pdhRes;
        var cachedPdh = interval.Fast;
        if (!interval.PrimeFast && (synchronousPdh || (!interval.Rebased && cachedPdh == null)))
        {
            cachedPdh = _pdh.CollectFast();
            interval.Fast = cachedPdh;
            Volatile.Write(ref interval.FastDue, nowTickMs + 1000);
        }
        pdhRes = cachedPdh ?? NoPdh;

        // 3. Compute exact CPU per-core and aggregate metrics (with 300ms 4-slot sliding window when Tier-1 < 300ms)
        var cpuTelemetry = ComputeCpuTelemetry(cpuRead, pdhRes, isTier1, swStart);
        if (_hardwareViewActive && isTier1)
        {
            cpuTelemetry = InjectCpuThermal(cpuTelemetry, _cachedCpuThermal);
        }

        // 4. PDH counters and hardware details have independent availability.
        if (_hardwareViewActive && isTier1)
        {
            diskTelemetry = _diskDetails.Apply(diskTelemetry);
        }

        // 5. Network & GPU telemetry (Layer 3 background refreshes scheduled post-measurement)

        var connections = _net.Connections;
        var netTelemetry = (rates?.Data ?? EmptyNetworkTelemetry) with
        {
            ActiveTcpCount = connections.Tcp,
            ActiveUdpCount = connections.Udp,
            LoopbackConnCount = connections.Loopback,
            LanConnCount = connections.Lan,
            WanConnCount = connections.Wan,
            Connections = isTier1 ? connections.Rows : Array.Empty<NetworkConnectionEntry>(),
            IsElevated = _etw.IsElevated,
            PerProcessNetStatus = _etw.Status,
            PerProcessNetError = _etw.LastError,
            EtwEventsLost = rawPidHarvest?.EventsLost ?? _etw.EventsLost,
            EtwEventsPerSec = _etw.IsActive ? _etwWindow.CurrentEventsPerSec : 0
        };

        if (focus != null)
        {
            lock (_netFocusLock)
            {
                if (focus == _netFocus && interval == _sensors && !_paused && _tier1Active)
                {
                    var latest = _latestAllProcesses;
                    // An unconfirmed owner is a gap, not proof of an exit.
                    // Age the existing points even when this harvest is missing.
                    bool confirmed = focus.Matches(latest) &&
                        (ReferenceEquals(focusRows, latest) || focus.Matches(focusRows));
                    RecordFocusReadingLocked(focus, nowUtcMs, confirmed && _etw.IsActive ? focusRate : null);
                }
            }
        }

        double? physNetMbps = netTelemetry.PhysicalDownMbps + netTelemetry.PhysicalUpMbps;
        double avgRecentNetMbps = interval.Baseline.Average(nowTickMs);

        // Lock-free read of isolated async GPU sampler (zero PDH/NVML work on Layer-1)
        GpuTelemetry gpuTelemetry = _hardwareViewActive && isTier1
            ? (_paused ? _gpuView.Frozen : _gpuSampler.Latest)
            : GpuTelemetry.Disabled;

        return new Layer1Sensors(
            swStart, nowUtcMs, nowTickMs, timeLabel, dtSec, wall100ns,
            cpuTelemetry, pdhRes, diskTelemetry, netTelemetry, gpuTelemetry,
            physNetMbps, avgRecentNetMbps, recordable, rates?.HasPhysicalRate == true);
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
        if (Volatile.Read(ref _browserExitPending) != 0) ReclaimBrowserBurstIfIdle(nowTick);
        return frame;
    }

    private bool CanReclaimBrowserBurst =>
        !_disposed && !_tier1Active && !_flyoutVisible && !_paused &&
        _browser.Pid == 0 &&
        (_governanceActive
            ? Volatile.Read(ref _uiBuffersTrimmed) != 0
            : Volatile.Read(ref _tier1BuffersTrimmed) != 0);

    internal static bool ShouldCompactBrowserBurst(long heap, long committed, long fragmented, long sinceLastMs)
    {
        const long MiB = 1024 * 1024;
        // Repeated open/close can leave a sparse heap even when the live
        // allocation count stays small. Never compact for commit alone.
        return sinceLastMs >= 120_000 && (heap >= 32 * MiB || fragmented >= 8 * MiB ||
            (committed >= 24 * MiB && (heap >= 16 * MiB || fragmented >= committed / 5)));
    }

    private void ReclaimBrowserBurstIfIdle(long nowTick)
    {
        // A one-shot decision on the existing idle loop. Don't block the STA,
        // hold a sampling lock, wait for finalizers or evict live working pages.
        long idleSince = Volatile.Read(ref _tier0IdleSinceTick);
        if (!CanReclaimBrowserBurst || idleSince == 0 || nowTick - idleSince < Tier0EtwGraceMs ||
            Interlocked.Exchange(ref _browserExitPending, 0) == 0) return;
        var memory = GC.GetGCMemoryInfo();
        long elapsed = _lastIdleCompactionTick == 0 ? long.MaxValue : nowTick - _lastIdleCompactionTick;
        if (!ShouldCompactBrowserBurst(GC.GetTotalMemory(false), memory.TotalCommittedBytes,
                memory.FragmentedBytes, elapsed) || !CanReclaimBrowserBurst) return;

        _lastIdleCompactionTick = nowTick;
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
            System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    private FullCapturedFrame RunTier0TickLocked(long nowTick, GovernanceSummarySnapshot? governance)
    {
        var s = CollectLayer1SensorsLocked(isTier1: false, synchronousPdh: false, triggerConnRefresh: false);

        var memTelemetry = ComputeMemoryTelemetryWithPerf(s.Pdh, null,
            out int procCountOut, out int totalThreads, out uint totalHandles);
        var (healthLevel, healthReason) = EvaluateHealth(s.Cpu, memTelemetry, s.Disk);

        MergeTier0SpikeIfDue(s, memTelemetry);

        var selfOverhead = MeasureSelfOverhead(s.SwStart, procSelfCpuPct: null, hostWsMb: 0, webViewWsMb: 0, webViewCount: 0, measureSelfProcessFallback: true);
        CommitHistoryIfDue(s, memTelemetry, procCountOut, totalThreads, totalHandles, selfOverhead,
            governance, allowReuseLastTopProcs: false, forceCommit: false, trayTick: true);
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
            if (_paused || !_history.IsCurrent(s.SwStart)) return captured;
            _latestFrame = _hardwareViewActive
                ? captured
                : captured with
                {
                    Cpu = StripCpuTemperatures(captured.Cpu),
                    Disk = DiskDetails.Empty.Apply(captured.Disk),
                    Gpu = new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>())
                };
        }

        // Independent of ETW/elevation: trim Tier-1 (or UI-only under active governance) buffers after 20s Tier-0 idle grace
        if (!(_tier1Active || _flyoutVisible))
        {
            long idleSince = Volatile.Read(ref _tier0IdleSinceTick);
            if (idleSince == 0)
            {
                Volatile.Write(ref _tier0IdleSinceTick, nowTick);
            }
            else if ((nowTick - idleSince) >= Tier0EtwGraceMs)
            {
                if (!_governanceActive && Volatile.Read(ref _tier1BuffersTrimmed) == 0)
                    TrimTier1WorkingBuffers();
                else if (_governanceActive && Volatile.Read(ref _uiBuffersTrimmed) == 0)
                    TrimUiOnlyWorkingBuffers();
            }
        }

        return captured;
    }

    /// <summary>
    /// Releases UI-only working buffers after Tier-0 idle grace while governance remains active,
    /// keeping _ntReader buffer, _prevProcs, and _procIdentityCache intact for continuous governance rates.
    /// </summary>
    internal bool TrimUiOnlyWorkingBuffers()
    {
        if (_disposed || _tier1Active || _flyoutVisible || _paused || !_governanceActive ||
            Volatile.Read(ref _uiBuffersTrimmed) != 0 || Volatile.Read(ref _procScanRunning) != 0)
            return false;

        bool procLockTaken = false;
        try
        {
            Monitor.TryEnter(_procScanLock, ref procLockTaken);
            if (!procLockTaken)
                return false;

            if (_disposed || _tier1Active || _flyoutVisible || _paused || !_governanceActive ||
                Volatile.Read(ref _uiBuffersTrimmed) != 0 || Volatile.Read(ref _procScanRunning) != 0)
                return false;

            _procHistory.Clear();
            _procHistory.TrimExcess();
            _net.TrimConnectionBuffer();
        }
        finally
        {
            if (procLockTaken) Monitor.Exit(_procScanLock);
        }

        lock (_stateLock)
        {
            if (_disposed || _tier1Active || _flyoutVisible || _paused || !_governanceActive)
                return false;

            _latestAllProcesses = Array.Empty<ProcessEntry>();
            if (_latestFrame != null && _latestFrame.AllProcesses.Count > 0)
            {
                _latestFrame = _latestFrame with { AllProcesses = Array.Empty<ProcessEntry>() };
            }
            _stabilizer.TrimBuffers();
            Interlocked.Exchange(ref _uiBuffersTrimmed, 1);
        }

        return true;
    }

    /// <summary>
    /// Releases Tier-1/Layer-2 native & managed working buffers after Tier-0 idle grace.
    /// Enforces strict unidirectional lock order (_sampleLock -> _procScanLock -> _stateLock) with
    /// zero-blocking TryEnter on _procScanLock and double-checked inactive state guards.
    /// </summary>
    internal bool TrimTier1WorkingBuffers()
    {
        if (_disposed || _tier1Active || _flyoutVisible || _governanceActive || _paused ||
            Volatile.Read(ref _tier1BuffersTrimmed) != 0 || Volatile.Read(ref _procScanRunning) != 0)
            return false;

        bool procLockTaken = false;
        try
        {
            Monitor.TryEnter(_procScanLock, ref procLockTaken);
            if (!procLockTaken)
                return false;

            if (_disposed || _tier1Active || _flyoutVisible || _governanceActive || _paused ||
                Volatile.Read(ref _tier1BuffersTrimmed) != 0 || Volatile.Read(ref _procScanRunning) != 0)
                return false;

            _ntReader.ReleaseProcessBuffer();
            _rawProcBuf.Clear();
            _ownedProcesses = new();
            _aliveKeysScratch.Clear();
            _aliveKeysScratch.TrimExcess();
            if (_rawProcBuf.Capacity > 64) _rawProcBuf.Capacity = 0;
            _prevProcs.Clear();
            _prevProcs.TrimExcess();
            _procHistory.Clear();
            _procHistory.TrimExcess();
            _procIdentityCache.Clear();
            _procIdentityCache.TrimExcess();
            _pruneProcKeysScratch.Clear();
            _pruneProcKeysScratch.TrimExcess();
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
        Interlocked.Exchange(ref _uiBuffersTrimmed, 0);

        var s = CollectLayer1SensorsLocked(isTier1: true, synchronousPdh: false, triggerConnRefresh: true);

        var memTelemetry = ComputeMemoryTelemetryWithPerf(
            s.Pdh, _processMemory,
            out int procCountOut, out int totalThreads, out uint totalHandles);

        var (healthLevel, healthReason) = EvaluateHealth(s.Cpu, memTelemetry, s.Disk);

        var layer1Spike = DetectSystemSpike(
            s.NowUtcMs, s.TimeLabel, s.Cpu, memTelemetry, s.Disk, s.Net, s.AvgRecentNetMbps, tier1: true);
        var spikeRates = layer1Spike?.Kind == "NET" && s.Net.PerProcessNetStatus == "active"
            ? _latestSmoothedPidRates : null;
        if (s.Recordable) MergePendingSpike(layer1Spike, s.SwStart);

        CommitHistoryIfDue(s, memTelemetry, procCountOut, totalThreads, totalHandles, null,
            governance, allowReuseLastTopProcs: true, forceCommit: false);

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
                    layer1Spike, spikeRates,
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
                layer1Spike, spikeRates,
                FireFrameCaptured: true);
        }

        if (tUi < 500 || !launchLayer2)
        {
            try
            {
                long fastSeq = Interlocked.Increment(ref _frameSeq);
                IReadOnlyDictionary<string, double[]>? pidNetRates = null;
                IReadOnlyDictionary<string, string>? pidNetCreateTimes = null;
                if (tUi < 250 && _etw.IsActive)
                {
                    bool overview = string.Equals(_activeView, "overview", StringComparison.OrdinalIgnoreCase);
                    uint? pid = null;
                    long? created = null;
                    if (!overview)
                    {
                        lock (_selectedProcLock) { pid = _selectedPid; created = _selectedCreateTime; }
                    }
                    // Read the published identity snapshot first: the process scanner
                    // retires stale rates before publishing a new PID generation.
                    var rows = _latestAllProcesses;
                    var rates = _latestSmoothedPidRates;
                    if (ReferenceEquals(rows, _latestAllProcesses))
                        (pidNetRates, pidNetCreateTimes) = ProjectFastRates(rows, rates, overview, pid, created);
                }

                var (focusEpoch, fastFocus) = ResolveNetworkFocus(fast: true);
                fastOut = new FastTelemetrySnapshot(
                    FrameSeq: fastSeq,
                    TimestampMs: s.NowUtcMs,
                    TimeLabel: s.TimeLabel,
                    HealthLevel: healthLevel,
                    HealthReason: healthReason,
                    Cpu: s.Cpu,
                    Memory: memTelemetry,
                    Disk: s.Disk,
                    Network: s.Net with
                    {
                        Connections = Array.Empty<NetworkConnectionEntry>(),
                        Focus = fastFocus,
                        FocusEpoch = focusEpoch
                    },
                    PidNetRates: pidNetRates,
                    PidNetCreateTimes: pidNetCreateTimes);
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

    internal static (IReadOnlyDictionary<string, double[]>? Rates, IReadOnlyDictionary<string, string>? Created)
        ProjectFastRates(IReadOnlyList<ProcessEntry> rows, IReadOnlyDictionary<uint, PidNetRate> rates,
            bool overview, uint? selectedPid, long? selectedCreated)
    {
        if (rates.Count == 0 || (!overview &&
            (selectedPid is not > 0 || selectedCreated is not > 0 || !rates.ContainsKey(selectedPid.Value))))
            return default;
        Dictionary<string, double[]>? values = null;
        Dictionary<string, string>? created = null;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Pid == 0 || row.CreateTime <= 0 ||
                (!overview && (row.Pid != selectedPid || row.CreateTime != selectedCreated)) ||
                !rates.TryGetValue(row.Pid, out var r) ||
                (r.PhysDownBytesSec < 1 && r.PhysUpBytesSec < 1 && r.LoopbackBytesSec < 1))
                continue;
            string key = row.Pid.ToString(CultureInfo.InvariantCulture);
            (values ??= new())[key] = new[]
            {
                Math.Round(r.PhysDownBytesSec, 1, MidpointRounding.AwayFromZero),
                Math.Round(r.PhysUpBytesSec, 1, MidpointRounding.AwayFromZero),
                Math.Round(r.LoopbackBytesSec, 1, MidpointRounding.AwayFromZero)
            };
            (created ??= new())[key] = row.CreateTime.ToString(CultureInfo.InvariantCulture);
            if (!overview) break;
        }
        return (values, created);
    }

    private void LaunchLayer2ScanAsync(Layer2Inputs inputs)
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (_disposed || _paused || !_history.IsCurrent(inputs.StartTicks)) return;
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
                        respectPaused: true, source: inputs);
                    if (inputs.Spike != null && scanSpike != null && !ReferenceEquals(inputs.Spike, scanSpike))
                    {
                        lock (_stateLock)
                        {
                            if (!_disposed && !_paused && _history.EnrichSpike(
                                inputs.StartTicks, inputs.Spike, scanSpike, _ring, _spikes))
                                _timelineVersion++;
                        }
                    }
                }

                double scanMs = (Stopwatch.GetTimestamp() - procStart) * 1000.0 / Stopwatch.Frequency;
                _ewmaProcScanMs = (_ewmaProcScanMs * 0.75) + (scanMs * 0.25);
                PublishGovernance(pending);
                if (pending is { IsCompleteProcessScan: false }) return;

                if (!_disposed && !_paused && _history.IsCurrent(inputs.StartTicks))
                {
                    try { ProcessScanCompleted?.Invoke(frame.AllProcesses, frame.ProcessScanStartTicks); } catch { }
                    if (inputs.FireFrameCaptured && !_paused && _history.IsCurrent(inputs.StartTicks))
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
            Interlocked.Exchange(ref _uiBuffersTrimmed, 0);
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
                if (s.Recordable) MergePendingSpike(scanSpike, s.SwStart);
            }
            if (pending is { IsCompleteProcessScan: false } || isolate || (_paused && _governanceActive))
                return frame;
            scanned = true;
            CommitHistoryIfDue(s, frame.Memory, frame.TotalProcessCount, frame.TotalThreadCount,
                frame.TotalHandleCount, frame.Self, governance, allowReuseLastTopProcs: true, forceCommit: forceCommitHistory);
            ScheduleLayer3BackgroundRefreshes(isTier1, scheduleFastPdh: !forceProcessScan, s.NowTickMs, triggerConnRefresh: false);
            return frame;
        }

        var memTelemetry = ComputeMemoryTelemetryWithPerf(s.Pdh, null,
            out int procCountOut, out int totalThreads, out uint totalHandles);
        var (healthLevel, healthReason) = EvaluateHealth(s.Cpu, memTelemetry, s.Disk);

        MergeTier0SpikeIfDue(s, memTelemetry);

        var selfOverhead = MeasureSelfOverhead(s.SwStart, procSelfCpuPct: null, hostWsMb: 0, webViewWsMb: 0, webViewCount: 0, measureSelfProcessFallback: true);
        CommitHistoryIfDue(s, memTelemetry, procCountOut, totalThreads, totalHandles, selfOverhead,
            governance, allowReuseLastTopProcs: false, forceCommit: forceCommitHistory);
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
            if (!(_paused && _governanceActive) && _history.IsCurrent(s.SwStart))
            {
                _latestFrame = _hardwareViewActive
                    ? captured
                    : captured with
                    {
                        Cpu = StripCpuTemperatures(captured.Cpu),
                        Disk = DiskDetails.Empty.Apply(captured.Disk),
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
            int intervalMs = Volatile.Read(ref _governanceScanIntervalMs);
            if (!_governanceActive || _disposed || (last != 0 && nowTick - last < Math.Max(0, intervalMs - 50))) return null;
            // Keep the ordinary retry interval if a native read throws.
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
                var interval = _sensors;
                PrepareCpuInterval(interval);
                var pdh = interval.Fast ?? NoPdh;
                cpu = ComputeCpuTelemetry(ReadCpuCounters(),
                    pdh, false, Stopwatch.GetTimestamp());
                used = ComputeMemoryTelemetry(pdh, null).PhysicalUsedPct;
            }
            var browserAtStart = _browser;
            var scan = ReadProcessesLocked(nowTick, 2, cpu, false, false, governanceOnly: true);
            if (scan.Primer)
            {
                // Governance enabled during pause has no running sampling
                // clock. Allow a real counter interval, not a 1 ms retry.
                if (!_paused) Interlocked.CompareExchange(ref _lastGovernanceTickMs, last, nowTick);
                return null;
            }
            var browser = _browser;
            IReadOnlyList<ProcessEntry> rows = scan.Entries.AsReadOnly();
            if (scan.Complete && !ReferenceEquals(browserAtStart, browser))
                rows = OwnedProcessIndex.Adopt(rows, _hostPid, browser);
            return new GovernanceInputSnapshot(Interlocked.Increment(ref _frameSeq), utc, cpu.TimeAvailable ? cpu.TimePct : null,
                used, scan.Complete, rows);
        }
    }

    internal sealed record ProcessMemoryReadings(double? CompressedBytes, int InversionCount,
        double TopRatio, string? TopName);

    internal static (double? Ratio, bool High) EvaluateCommit(double commitMb, double privateWsMb)
    {
        // A fully paged-out process can still hold a large commit charge.
        double? ratio = privateWsMb > 0 ? commitMb / privateWsMb : null;
        return (ratio, commitMb >= 500 && (privateWsMb == 0 || ratio >= 3));
    }

    private readonly record struct ProcessScan(
        List<ProcessEntry> Entries, bool Complete, long HistoryEpoch, double IntervalSec,
        int TotalThreads, uint TotalHandles, ProcessMemoryReadings? ProcessMemory, double? SelfCpu,
        double HostWsMb, double WebViewWsMb, int WebViewCount, long ScanStartTicks, bool Primer, bool Cold);

    private ProcessScan ReadProcessesLocked(long nowTickMs, double dtSec, CpuTelemetry cpuTelemetry,
        bool forceCommitHistory, bool triggerTier1Extras, bool governanceOnly)
    {
        var interval = _sensors;
        long procScanTicks = Stopwatch.GetTimestamp();
        var browser = _browser;
        _ntReader.ReadAllProcesses(_rawProcBuf, out bool complete);
        bool primer = interval.TakeProcessPrimer(complete);
        if (primer)
        {
            _prevProcs.Clear();
            foreach (var ring in _procHistory.Values) ring.DiscardPending();
            _prevProcScanTicks = 0;
        }
        double procDtSec = _prevProcScanTicks > 0
            ? Math.Max(0.05, (procScanTicks - _prevProcScanTicks) / (double)Stopwatch.Frequency)
            : Math.Max(0.05, dtSec);
        double procWall100ns = procDtSec * 10_000_000.0;

        if (!complete)
            return new ProcessScan(new(), false, 0, procDtSec, 0, 0, null, null, 0, 0, 0, 0, false, false);
        // A cold dictionary is shared by a first open, idle reclamation and a
        // pause boundary. One newly observed PID is not a cold process scan.
        bool cold = _prevProcs.Count == 0;
        _prevProcScanTicks = procScanTicks;
        LastProcessScanDtSec = procDtSec;

        if (!governanceOnly && triggerTier1Extras)
            _meta.TriggerServiceMapRefreshIfDue();

        var ownedPids = _ownedProcesses.Refresh(_rawProcBuf, _hostPid, browser);
        var sensorWorker = _gpuSampler.NvmlWorker;
        var aliveKeys = _aliveKeysScratch;
        aliveKeys.Clear();
        aliveKeys.EnsureCapacity(_rawProcBuf.Count);
        var allEntries = new List<ProcessEntry>(Math.Max(640, _rawProcBuf.Count));
        var connections = governanceOnly ? null : _net.Connections;

        double? memCompPrivateBytes = null;
        int totalThreads = 0;
        uint totalHandles = 0;
        int inversionCount = 0;
        double topInversionRatio = 0;
        string? topInversionName = null;

        double? selfCpuSum = 0;
        double hostWsMb = 0;
        double webViewWsMb = 0;
        int webViewCount = 0;

        double? utilScale = CpuTimeSampler.ProcessUtilityScale(cpuTelemetry);

        var pidNetRates = governanceOnly ? null : _latestSmoothedPidRates;
        long procHistEpoch = Volatile.Read(ref _procHistoryEpoch);
        bool recordCpu = !_paused && !interval.Waiting(nowTickMs);

            foreach (var raw in _rawProcBuf)
            {
                if (raw.Pid == 0) continue;

                var key = (raw.Pid, raw.CreateTime);
                aliveKeys.Add(key);

                totalThreads += (int)raw.ThreadCount;
                totalHandles += raw.HandleCount;

                if (raw.WorkingSetPrivateBytes >= 0 && raw.Name.Equals("Memory Compression", StringComparison.OrdinalIgnoreCase))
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

                bool havePrevious = _prevProcs.TryGetValue(key, out var prev) && raw.CreateTime > 0;
                if (havePrevious)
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

                bool knownIdentity = _procIdentityCache.TryGetValue(raw.Pid, out var procId);
                bool reused = knownIdentity && procId.CreateTime != raw.CreateTime;
                if (reused)
                {
                    procId = default;
                    if (_etw.IsActive)
                    {
                        lock (_etwWindow.SyncRoot)
                            _latestSmoothedPidRates = _etwWindow.SuppressPid(raw.Pid, Environment.TickCount64);
                    }
                }

                double netDownBps = 0, netUpBps = 0, netTotalBps = 0, netLoopBps = 0;
                if (!reused && raw.CreateTime > 0 && pidNetRates != null && pidNetRates.TryGetValue(raw.Pid, out var nr))
                {
                    netDownBps = nr.PhysDownBytesSec;
                    netUpBps = nr.PhysUpBytesSec;
                    netTotalBps = nr.PhysTotalBytesSec;
                    netLoopBps = nr.LoopbackBytesSec;
                }

                double? cpuUtilPct = havePrevious && utilScale is double scale
                    ? Math.Round(Math.Min(100.0, cpuPct * scale), 2, MidpointRounding.AwayFromZero) : null;
                var (commitRatio, isInversion) = EvaluateCommit(commitMb, privateWsMb);
                if (isInversion)
                {
                    inversionCount++;
                    if (commitRatio is double ratio && ratio > topInversionRatio)
                    {
                        topInversionRatio = ratio;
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
                    if (recordCpu && havePrevious)
                        histRing.AccumulateSample(cpuPct, procHistEpoch, forceCommitHistory);
                }

                var meta = governanceOnly
                    ? _meta.TryGetCached(raw.Pid, raw.CreateTime)
                    : _meta.GetOrSchedule(raw.Pid, raw.CreateTime);
                string svcSummary = _meta.GetServiceSummaryForPid(raw.Pid);
                bool hasServices = svcSummary.Length > 0;
                bool metaResolved = meta != null;
                bool isCritical = meta?.IsCritical ?? false;
                bool isSensor = sensorWorker.Matches(raw.Pid, raw.CreateTime);
                bool isSelfOrOwned = isSensor || ownedPids.Contains(raw.Pid);

                if (isSelfOrOwned)
                {
                    selfCpuSum = havePrevious ? selfCpuSum + cpuPct : null;
                    if (raw.Pid == _hostPid || isSensor) hostWsMb += privateWsMb;
                    else
                    {
                        webViewWsMb += privateWsMb;
                        webViewCount++;
                    }
                }

                if (!knownIdentity || reused ||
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
                        raw.CreateTime, procKeyStr, familyKeyStr, category, riskLevel,
                        metaResolved, hasServices, isCritical, isSelfOrOwned);
                    _procIdentityCache[raw.Pid] = procId;
                }

                var netAgg = connections?.GetAggregate(raw.Pid, raw.CreateTime);
                bool isEcoMode = raw.BasePriority <= 4 && raw.Pid > 4;

                double netDownRounded = Math.Round(netDownBps, 1, MidpointRounding.AwayFromZero);
                double netUpRounded = Math.Round(netUpBps, 1, MidpointRounding.AwayFromZero);
                double netTotalRounded = Math.Round(netDownRounded + netUpRounded, 1, MidpointRounding.AwayFromZero);
                double netLoopRounded = Math.Round(netLoopBps, 1, MidpointRounding.AwayFromZero);
                double ioReadRounded = Math.Round(ioReadMbSec, 2, MidpointRounding.AwayFromZero);
                double ioWriteRounded = Math.Round(ioWriteMbSec, 2, MidpointRounding.AwayFromZero);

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
                    CpuPct: Math.Round(cpuPct, 2, MidpointRounding.AwayFromZero),
                    CpuUtilityPct: cpuUtilPct,
                    EquivCores: Math.Round(coresUsed, 2, MidpointRounding.AwayFromZero),
                    PrivateWsMb: privateWsMb < 0.1 ? privateWsMb : Math.Round(privateWsMb, 1, MidpointRounding.AwayFromZero),
                    WorkingSetMb: Math.Round(workingSetMb, 1, MidpointRounding.AwayFromZero),
                    CommitMb: commitMb < 0.1 ? commitMb : Math.Round(commitMb, 1, MidpointRounding.AwayFromZero),
                    CommitRatio: commitRatio is >= 0.01 ? Math.Round(commitRatio.Value, 3, MidpointRounding.AwayFromZero) : commitRatio,
                    IsCommitInversion: isInversion,
                    IoReadMbSec: ioReadRounded,
                    IoWriteMbSec: ioWriteRounded,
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
                    NetDownBytesSec: netDownRounded,
                    NetUpBytesSec: netUpRounded,
                    NetTotalBytesSec: netTotalRounded,
                    NetLoopbackBytesSec: netLoopRounded,
                    RowState: "normal",
                    AffinityMask: meta is { AffinityMask: > 0 } ? meta.AffinityMask : _meta.TryGetKnownAffinityMask(raw.Pid, raw.CreateTime),
                    SparkPeak: Math.Round(histRing?.PeakCpu() ?? 0, 2, MidpointRounding.AwayFromZero),
                    RatesPending: !havePrevious,
                    SessionId: raw.SessionId);

                allEntries.Add(entry);

                _prevProcs[key] = new PrevProcSample(
                    raw.UserTime, raw.KernelTime, raw.ReadTransferBytes, raw.WriteTransferBytes,
                    cpuPct, commitMb, prevCpuPct, prevCommitMb,
                    HasRate: havePrevious, CanCompareCpu: havePrevious && prev.HasRate);
            }

        if (!governanceOnly && triggerTier1Extras)
            TriggerConnectionsRefreshIfDue(allEntries, nowTickMs);
        PruneExitedProcessDictionaries(aliveKeys);
        _meta.PruneExited(aliveKeys);
        return new ProcessScan(allEntries, complete, procHistEpoch, procDtSec, totalThreads,
            totalHandles, new ProcessMemoryReadings(memCompPrivateBytes, inversionCount, topInversionRatio, topInversionName),
            selfCpuSum, hostWsMb, webViewWsMb, webViewCount, procScanTicks, primer, cold);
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
        bool respectPaused = false,
        Layer2Inputs? source = null)
    {
        var browserAtStart = _browser;
        var (allEntries, complete, procHistEpoch, procDtSec, totalThreads, totalHandles,
            processMemory,
            selfCpuSum, hostWsMb, webViewWsMb, webViewCount, procScanStartTicks, primer, cold) =
            ReadProcessesLocked(nowTickMs, dtSec, cpuTelemetry, forceCommitHistory, triggerTier1Extras,
                governanceOnly: respectPaused && _paused);

        var memTelemetry = ComputeMemoryTelemetry(pdhRes, processMemory);
        // ProcessEntry is a record; CpuHist here is always Array.Empty<double>().
        // Copy the container before exposing the UI list to any other consumers.
        pending = !complete || (!primer && GovernanceSnapshotCaptured != null)
            ? new GovernanceInputSnapshot(preAllocatedFrameSeq, nowUtcMs,
                cpuTelemetry.TimeAvailable ? cpuTelemetry.TimePct : null,
                memTelemetry.PhysicalUsedPct, complete, Array.AsReadOnly(allEntries.ToArray()))
            : null;
        if (_governanceActive && !primer) Volatile.Write(ref _lastGovernanceTickMs, nowTickMs);
        var (healthLevel, healthReason) = EvaluateHealth(cpuTelemetry, memTelemetry, diskTelemetry);

        // Async scans can add context to the triggering sample, never redetect
        // a different peak with a newer commit reading or network baseline.
        detectedSpike = null;
        if (complete && source == null)
            detectedSpike = DetectSpike(nowUtcMs, timeLabel, cpuTelemetry, memTelemetry,
                diskTelemetry, netTelemetry, _sensors.Baseline.Average(nowTickMs), allEntries);
        else if (complete && source?.Spike is { } original &&
            (original.Kind != "NET" || ReferenceEquals(source.SpikeRates, _latestSmoothedPidRates)))
            detectedSpike = WithConcurrentProcess(original, allEntries);

        long nextCommit = Volatile.Read(ref _nextHistoryCommitTickMs);
        long lastSliceEpoch = _history.LastSliceEpoch;
        bool dueForHistorySlice = complete && !_paused && _history.IsCurrent(swStart) && (
            forceCommitHistory ||
            nextCommit == 0 || lastSliceEpoch < 0 ||
            (procHistEpoch != lastSliceEpoch &&
             (nextCommit - nowTickMs <= 550 || procDtSec >= 0.85)));
        List<HistoryTopProcess>? historySlice = null;
        if (dueForHistorySlice)
        {
            historySlice = BuildHistoryProcessSlice(allEntries);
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

        bool focusRetired = false;
        lock (_stateLock)
        {
            // A scan that started before registration must not publish the
            // previous ownership flags over the newly corrected live frame.
            if (complete && !ReferenceEquals(browserAtStart, _browser))
            {
                var rows = OwnedProcessIndex.Adopt(allEntries, _hostPid, _browser);
                if (!ReferenceEquals(rows, allEntries))
                {
                    captured = captured with { AllProcesses = rows };
                    if (pending != null) pending = pending with { Processes = rows };
                }
            }
            if (complete && (!respectPaused || !_paused) && _history.IsCurrent(swStart))
            {
                if (ReferenceEquals(browserAtStart, _browser))
                    _ownedSnapshotTree = null;
                _latestFrame = _hardwareViewActive
                    ? captured
                    : captured with
                    {
                        Cpu = StripCpuTemperatures(captured.Cpu),
                        Disk = DiskDetails.Empty.Apply(captured.Disk),
                        Gpu = new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>())
                    };
                _processMemory = processMemory;
                focusRetired = PublishProcessOwnersLocked(captured.AllProcesses, procScanStartTicks, _aliveKeysScratch);
                if (!_paused)
                    _history.Publish(swStart, procHistEpoch, historySlice, _aliveKeysScratch);
                if (cold && allEntries.Count != 0 && CanCompleteFirstRates)
                    _ = CompleteFirstRatesAsync(swStart, procScanStartTicks);
            }
        }

        if (focusRetired) ApplyViewDemand();
        return captured;
    }

    private const int FirstRateWindowMs = 300;

    private bool CanCompleteFirstRates => _loopTask != null && !_disposed && !_paused &&
        (_tier1Active || _flyoutVisible) && _sampleIntervalMs > FirstRateWindowMs;

    // A slow refresh preference must not leave a newly opened ranking blank
    // for up to five seconds. Wake the existing sampler once, never run a second
    // scanner. A newer scan, pause, close or reopen supersedes this request.
    private async Task CompleteFirstRatesAsync(long intervalStart, long scanStart)
    {
        await Task.Delay(FirstRateWindowMs).ConfigureAwait(false);
        lock (_stateLock)
        {
            if (!CanCompleteFirstRates || !_history.IsCurrent(intervalStart) ||
                _latestFrame?.ProcessScanStartTicks != scanStart || Volatile.Read(ref _procScanRunning) != 0)
                return;

            Volatile.Write(ref _lastProcScanTickMs, 0);
            Volatile.Write(ref _lastUiPushTickMs, 0);
        }
        SignalWake();
    }

    private SelfOverheadTelemetry MeasureSelfOverhead(
        long swStart,
        double? procSelfCpuPct,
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
            SelfCpuPct: Math.Round(procSelfCpuPct.GetValueOrDefault(), 2, MidpointRounding.AwayFromZero),
            CpuPending: !procSelfCpuPct.HasValue,
            HostPrivateWsMb: Math.Round(hostWsMb, 1, MidpointRounding.AwayFromZero),
            WebViewPrivateWsMb: Math.Round(webViewWsMb, 1, MidpointRounding.AwayFromZero),
            WebViewProcessCount: webViewCount,
            SampleDurationMs: Math.Round(sampleMs, 2, MidpointRounding.AwayFromZero),
            SampleP95Ms: Math.Round(sampleP95, 2, MidpointRounding.AwayFromZero),
            GdiObjects: gdi,
            UserObjects: usr,
            HandleCount: hCount);
    }

    internal static bool Tier0SpikeDue(long? last, long now) =>
        !last.HasValue || now - last.Value >= 15_000;

    private void MergeTier0SpikeIfDue(in Layer1Sensors sensors, MemoryTelemetry memory)
    {
        if (!sensors.Recordable || !Tier0SpikeDue(_lastTier0SpikeScanTick, sensors.NowTickMs)) return;
        var spike = DetectTier0SystemSpike(sensors.NowUtcMs, sensors.TimeLabel, sensors.Cpu,
            memory, sensors.Disk, sensors.Net, sensors.AvgRecentNetMbps);
        if (MergePendingSpike(spike, sensors.SwStart)) _lastTier0SpikeScanTick = sensors.NowTickMs;
    }

    private bool MergePendingSpike(SpikeEvent? candidate, long startTicks)
    {
        if (candidate == null) return false;
        lock (_stateLock)
        {
            if (_paused || !_history.IsCurrent(startTicks)) return false;
            _history.Merge(startTicks, candidate);
            return true;
        }
    }

    private void CommitHistoryIfDue(
        in Layer1Sensors sensors, MemoryTelemetry memTelemetry, int processCount,
        int threadCount, uint handleCount, SelfOverheadTelemetry? self,
        GovernanceSummarySnapshot? governance, bool allowReuseLastTopProcs, bool forceCommit, bool trayTick = false)
    {
        long nowTickMs = sensors.NowTickMs;
        if (!sensors.Recordable || _paused || !_history.IsCurrent(sensors.SwStart)) return;
        if (!forceCommit && nowTickMs < Volatile.Read(ref _nextHistoryCommitTickMs))
            return;

        // Fast ticks use the most recent completed self sample, not the one at playback time.
        self ??= GetLatestRawFrame()?.Self;
        if (self == null) return;

        var cpuTelemetry = sensors.Cpu;
        var diskTelemetry = sensors.Disk;
        var netTelemetry = sensors.Net;
        double? physNetMbps = sensors.PhysNetMbps;

        var responsiveness = _responsiveness.GetSnapshot();
        var tickSummary = new HistoryTickSummary(
            TimestampMs: sensors.NowUtcMs,
            TimeLabel: sensors.TimeLabel,
            CpuTimePct: cpuTelemetry.TimeAvailable ? cpuTelemetry.TimePct : null,
            CpuUtilityPct: cpuTelemetry.UtilityPct,
            EquivCores: cpuTelemetry.TimeAvailable ? cpuTelemetry.EquivCores : null,
            PhysicalUsedPct: memTelemetry.PhysicalTotalGb > 0 ? memTelemetry.PhysicalUsedPct : null,
            CommitPct: memTelemetry.CommitPct,
            DiskTotalMbSec: diskTelemetry.TotalReadMbSec + diskTelemetry.TotalWriteMbSec,
            NetPhysicalMbps: physNetMbps,
            HasSpike: false,
            SpikeLabel: null,
            DiskReadMbSec: diskTelemetry.TotalReadMbSec,
            DiskWriteMbSec: diskTelemetry.TotalWriteMbSec,
            NetDownMbps: netTelemetry.PhysicalDownMbps,
            NetUpMbps: netTelemetry.PhysicalUpMbps,
            NetLoopbackMbps: netTelemetry.LoopbackDownMbps + netTelemetry.LoopbackUpMbps,
            PerProcessNetRecorded: netTelemetry.PerProcessNetStatus == "active",
            ResponsivenessPct: responsiveness.ResponsivenessPct,
            Pressure: LoadPressure.Evaluate(cpuTelemetry, memTelemetry, diskTelemetry));

        var coreLoads = new double[cpuTelemetry.Cores.Count];
        for (int i = 0; i < coreLoads.Length; i++) coreLoads[i] = cpuTelemetry.Cores[i].TotalPct;
        var netSummaryForHistory = netTelemetry with { Connections = Array.Empty<NetworkConnectionEntry>(), Focus = null };
        var readings = new HistoryReadings(cpuTelemetry, memTelemetry, HistoryReadings.DeviceReadingsOnly(sensors.Gpu),
            self, processCount, threadCount, handleCount, responsiveness.P95LatencyMs, governance);

        lock (_stateLock)
        {
            if (_paused || !_history.IsCurrent(sensors.SwStart)) return;
            Volatile.Write(ref _nextHistoryCommitTickMs,
                SamplingClock.Next(forceCommit ? 0 : _nextHistoryCommitTickMs, nowTickMs, 1000));
            var interval = _sensors;
            lock (interval.Rates)
            {
                var samples = interval.Rates.Take(tickSummary.TimestampMs,
                    diskTelemetry.RateTimestampMs, netTelemetry.RateTimestampMs);
                long first = Math.Min(samples?[0].TimestampMs ?? tickSummary.TimestampMs,
                    Math.Min(diskTelemetry.RateTimestampMs ?? tickSummary.TimestampMs,
                        netTelemetry.RateTimestampMs ?? tickSummary.TimestampMs));
                tickSummary = tickSummary with
                {
                    DiskTimestampMs = diskTelemetry.RateTimestampMs,
                    NetTimestampMs = netTelemetry.RateTimestampMs,
                    BreakBefore = interval.BreakBefore,
                    RateSamples = samples,
                    PriorRateSamples = interval.Rates.TakePrior(first)
                };
                interval.BreakBefore = false;
            }
            // No gap where a late scan could see neither the pending event nor its slot.
            var rates = tickSummary.PerProcessNetRecorded ? _latestSmoothedPidRates : EtwRollingByteWindow.EmptyRates;
            var (spike, topProcs) = _history.Take(sensors.SwStart, allowReuseLastTopProcs, rates);
            var historyFrame = new HistoryFrame(tickSummary, coreLoads, topProcs, diskTelemetry, netSummaryForHistory)
            {
                Readings = readings
            };
            var committed = AppendHistoryLocked(historyFrame, spike);
            if (trayTick && _followUpEnabled && !_disposed && !IsTier1OrFlyoutActive &&
                _trayObservations.Choose(committed, nowTickMs, _followUpBusy) is { } metric)
                ObserveAfterLoadLocked(committed, metric, sensors.SwStart, cpuTelemetry.LogicalCores,
                    metric == "mem" ? memTelemetry.PhysicalTotalGb : memTelemetry.CommitLimitGb.GetValueOrDefault());
            interval.RecordNetwork(nowTickMs, physNetMbps, sensors.HasPhysicalRate, netTelemetry.RateTimestampMs);
            Interlocked.Increment(ref _procHistoryEpoch);
        }
    }

    private void ObserveAfterLoadLocked(HistoryTickSummary tick, string metric, long start, int cores, double capacityGiB)
    {
        int epoch = FollowUpEpoch;
        var stop = _cts.Token;
        _followUpBusy = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await TrayObservationSampler.CaptureAsync(metric, start, cores, capacityGiB,
                    () => !_disposed && FollowUpEpoch == epoch, stop).ConfigureAwait(false);
                if (result != null) TryPublishObservation(tick, epoch, result);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning("Tray observation: {0}", ex.GetType().Name);
            }
            finally { lock (_stateLock) _followUpBusy = false; }
        });
    }

    internal bool TryPublishObservation(HistoryTickSummary tick, int epoch, TrayObservation observation)
    {
        lock (_stateLock)
        {
            if (_disposed || _paused || IsTier1OrFlyoutActive || !_followUpEnabled || epoch != FollowUpEpoch)
                return false;
            // A wall-clock adjustment can duplicate a timestamp. Only ever
            // annotate the exact admitted sample, never its replacement.
            int slot = -1;
            for (int i = 0; i < _ring.Length; i++)
            {
                var summary = _ring[i]?.Summary;
                if (summary?.TimestampMs != tick.TimestampMs) continue;
                if (slot >= 0 || !ReferenceEquals(summary, tick)) return false;
                slot = i;
            }
            if (slot < 0) return false;
            _ring[slot] = _ring[slot]! with { Summary = tick with { FollowUp = observation } };
            _timelineVersion++;
            return true;
        }
    }

    private HistoryTickSummary AppendHistoryLocked(HistoryFrame frame, SpikeEvent? spike)
    {
        if (spike != null)
        {
            frame = frame with { RecordedSpike = spike, Summary = frame.Summary with
            {
                HasSpike = true, SpikeLabel = spike.Summary,
                SpikeType = spike.Kind, SpikeTimestampMs = spike.TimestampMs, SpikeValue = spike.Value
            } };
            _spikes.Insert(0, spike);
            if (_spikes.Count > MaxSpikes) _spikes.RemoveAt(_spikes.Count - 1);
        }
        _ring[_ringHead] = frame;
        _ringHead = (_ringHead + 1) % HistoryCapacity;
        if (_ringCount < HistoryCapacity) _ringCount++;
        _timelineVersion++;
        return frame.Summary;
    }

    public TelemetrySnapshot BuildSnapshot(TelemetryViewFilter? filter = null, int? replayOffsetSec = null)
    {
        var snapFilter = (filter ?? new TelemetryViewFilter()).ToSnapshot();
        return BuildSnapshot(snapFilter, replayOffsetSec ?? 0, suspendedLedgerCount: 0);
    }

    public TelemetrySnapshot BuildSnapshot(
        TelemetryViewFilterSnapshot filter,
        int replayOffsetSec = 0,
        int suspendedLedgerCount = 0,
        long replayTimestampMs = 0)
    {
        // Older telemetry callers use "processes" for the same process table.
        bool isOverview = string.Equals(filter.ActiveView, "overview", StringComparison.OrdinalIgnoreCase)
            || string.Equals(filter.ActiveView, "processes", StringComparison.OrdinalIgnoreCase);
        FullCapturedFrame? frame;
        List<HistoryTickSummary> timeline;
        List<SpikeEvent> spikesCopy;
        long timelineVersion;
        HistoryFrame? replayFrame = null;

        lock (_stateLock)
        {
            frame = _latestFrame;
            timeline = BuildTimelineLocked();
            spikesCopy = _spikes.ToList();
            timelineVersion = _timelineVersion;
            bool wantsReplay = replayOffsetSec > 0 || replayTimestampMs > 0;
            if (!wantsReplay)
            {
                _pinnedReplayWindowFrames = null;
                _pinnedReplayTimeline = null;
                _pinnedReplayFrame = null;
            }
            else if (_ringCount > 1 || _pinnedReplayFrame != null || _reviewWindowFrames != null ||
                     (replayTimestampMs > 0 && _ringCount > 0))
            {
                static int FindTimelineOffset(List<HistoryTickSummary> tl, long ts)
                {
                    for (int i = tl.Count - 1; i >= 0; i--)
                    {
                        if (tl[i].TimestampMs == ts) return tl.Count - 1 - i;
                    }
                    return -1;
                }

                // Tier 1: pinned replay window (keeps frame & arrow navigation stable regardless of live ring turnover)
                if (_pinnedReplayWindowFrames != null && _pinnedReplayTimeline is { Count: > 0 } pinnedTl)
                {
                    if (replayTimestampMs > 0)
                    {
                        if (_pinnedReplayWindowFrames.TryGetValue(replayTimestampMs, out var pinnedHit))
                        {
                            replayFrame = pinnedHit;
                            _pinnedReplayFrame = pinnedHit;
                            timeline = pinnedTl;
                            int off = FindTimelineOffset(pinnedTl, replayTimestampMs);
                            replayOffsetSec = off >= 0 ? off : 0;
                        }
                    }
                    else if (replayOffsetSec > 0 && pinnedTl.Count > 1)
                    {
                        int off = Math.Clamp(replayOffsetSec, 1, pinnedTl.Count - 1);
                        long ts = pinnedTl[pinnedTl.Count - 1 - off].TimestampMs;
                        if (_pinnedReplayWindowFrames.TryGetValue(ts, out var pinnedHit))
                        {
                            replayFrame = pinnedHit;
                            _pinnedReplayFrame = pinnedHit;
                            timeline = pinnedTl;
                            replayOffsetSec = off;
                        }
                    }
                }

                // Tier 2: live ring (captures a bounded <=60-frame immutable reference window on first hit)
                if (replayFrame == null && _ringCount > 0 && (replayTimestampMs > 0 || _ringCount > 1))
                {
                    int hitOffset = -1;
                    if (replayTimestampMs > 0)
                    {
                        if (replayOffsetSec > 0 && replayOffsetSec < _ringCount &&
                            timeline[_ringCount - 1 - replayOffsetSec].TimestampMs == replayTimestampMs)
                        {
                            hitOffset = replayOffsetSec;
                        }
                        else
                        {
                            hitOffset = FindTimelineOffset(timeline, replayTimestampMs);
                        }
                    }
                    else if (replayOffsetSec > 0 && _ringCount > 1)
                    {
                        hitOffset = Math.Clamp(replayOffsetSec, 1, _ringCount - 1);
                    }

                    if (hitOffset >= 0 && hitOffset < _ringCount)
                    {
                        int idx = (_ringHead - 1 - hitOffset + HistoryCapacity) % HistoryCapacity;
                        if (_ring[idx] is { } ringHit)
                        {
                            var snapMap = new Dictionary<long, HistoryFrame>(_ringCount);
                            int start = (_ringHead - _ringCount + HistoryCapacity) % HistoryCapacity;
                            for (int i = 0; i < _ringCount; i++)
                            {
                                var rf = _ring[(start + i) % HistoryCapacity];
                                if (rf != null) snapMap[rf.Summary.TimestampMs] = rf;
                            }
                            _pinnedReplayWindowFrames = snapMap;
                            _pinnedReplayTimeline = timeline;
                            _pinnedReplayFrame = ringHit;
                            replayFrame = ringHit;
                            replayOffsetSec = hitOffset;
                        }
                    }
                }

                // Tier 3: review dialog window (promotes to pinned replay window if target already rotated out of live ring)
                if (replayFrame == null && replayTimestampMs > 0 &&
                    _reviewWindowFrames != null && _reviewWindowTimeline is { Count: > 0 } revTl &&
                    _reviewWindowFrames.TryGetValue(replayTimestampMs, out var revHit))
                {
                    _pinnedReplayWindowFrames = _reviewWindowFrames;
                    _pinnedReplayTimeline = revTl;
                    _pinnedReplayFrame = revHit;
                    replayFrame = revHit;
                    timeline = revTl;
                    int off = FindTimelineOffset(revTl, replayTimestampMs);
                    replayOffsetSec = off >= 0 ? off : 0;
                }
            }
        }

        if (replayFrame != null)
        {
            var recorded = replayFrame.Readings ?? throw new InvalidOperationException("Missing history readings");
            var histProcsRaw = replayFrame.TopProcesses.Select(hp => new ProcessEntry(
                Key: $"{hp.Pid}:{hp.CreateTime}",
                Pid: hp.Pid,
                ParentPid: hp.ParentPid,
                CreateTime: hp.CreateTime,
                Name: hp.Name,
                FamilyKey: ProcessClassifier.GetFamilyKey(hp.Name),
                Category: hp.Category ?? ProcessClassifier.ClassifyCategory(hp.Pid, hp.Name, "", 0),
                RiskLevel: hp.RiskLevel ?? ProcessClassifier.GetRiskLevel(hp.Pid, hp.Name, false, hp.Pid == _hostPid),
                IsCritical: hp.IsCritical,
                IsSelfOrOwned: hp.IsSelfOrOwned,
                IsSuspended: hp.IsSuspended,
                IsEcoMode: hp.IsEcoMode,
                CpuPct: hp.CpuPct,
                CpuUtilityPct: hp.RatesPending ? null : hp.CpuUtilityPct,
                EquivCores: hp.EquivCores,
                PrivateWsMb: hp.PrivateWsMb,
                WorkingSetMb: hp.WorkingSetMb,
                CommitMb: hp.CommitMb,
                CommitRatio: hp.CommitRatio,
                IsCommitInversion: hp.IsCommitInversion,
                IoReadMbSec: hp.IoReadMbSec,
                IoWriteMbSec: hp.IoWriteMbSec,
                Threads: hp.Threads,
                Handles: hp.Handles,
                BasePriority: hp.BasePriority,
                ActiveConnections: hp.ActiveConnections,
                PrimaryNetDomain: "-",
                PortsSummary: "-",
                Publisher: "",
                Description: HistoryChangeText(hp),
                ExePath: "",
                ServicesSummary: "",
                CpuHist: Array.Empty<double>(),
                NetDownBytesSec: hp.NetDownBytesSec,
                NetUpBytesSec: hp.NetUpBytesSec,
                NetTotalBytesSec: Math.Round(hp.NetDownBytesSec + hp.NetUpBytesSec, 1, MidpointRounding.AwayFromZero),
                NetLoopbackBytesSec: hp.NetLoopbackBytesSec,
                RowState: "normal",
                AffinityMask: hp.AffinityMask,
                SparkPeak: hp.SparkPeak,
                RatesPending: hp.RatesPending)).ToList();

            // The drawer may target a row hidden by search, but never resolve a replay
            // identity against a live PID, selected-process cache or another frame.
            var historicalSelection = string.IsNullOrEmpty(filter.SelectedKey) ? null :
                histProcsRaw.FirstOrDefault(p => p.Pid != 0 && p.CreateTime > 0 &&
                    string.Equals(p.Key, filter.SelectedKey, StringComparison.Ordinal));
            bool? selectedLiveAlive = null;
            if (historicalSelection != null)
            {
                lock (_stateLock)
                {
                    var liveProcs = _latestFrame?.AllProcesses;
                    bool alive = false;
                    if (liveProcs is { Count: > 0 })
                    {
                        for (int i = 0; i < liveProcs.Count; i++)
                        {
                            var lp = liveProcs[i];
                            if (lp.Pid == historicalSelection.Pid && lp.CreateTime == historicalSelection.CreateTime)
                            {
                                alive = true;
                                break;
                            }
                        }
                    }
                    selectedLiveAlive = alive;
                }
            }
            // True 60s historical Disk & Network summaries (NEVER reuse LIVE Disk/Network!)
            var histDisk = replayFrame.DiskSummary ?? new DiskTelemetry(
                TotalReadMbSec: replayFrame.Summary.DiskReadMbSec,
                TotalWriteMbSec: replayFrame.Summary.DiskWriteMbSec,
                TotalIops: null,
                MaxLatencyMs: null,
                TotalQueueDepth: null,
                Drives: Array.Empty<DiskDriveTelemetry>());

            var histNet = replayFrame.NetworkSummary ?? new NetworkTelemetry(
                PhysicalDownMbps: replayFrame.Summary.NetDownMbps,
                PhysicalUpMbps: replayFrame.Summary.NetUpMbps,
                LoopbackDownMbps: replayFrame.Summary.NetLoopbackMbps,
                LoopbackUpMbps: replayFrame.Summary.NetLoopbackMbps.HasValue ? 0 : null,
                ActiveTcpCount: 0,
                ActiveUdpCount: 0,
                LoopbackConnCount: 0,
                LanConnCount: 0,
                WanConnCount: 0,
                Adapters: Array.Empty<NetworkAdapterTelemetry>(),
                Connections: Array.Empty<NetworkConnectionEntry>(),
                IsElevated: false,
                PerProcessNetStatus: replayFrame.Summary.PerProcessNetRecorded ? "active" : "paused_tier0");

            histNet = histNet with
            {
                Connections = Array.Empty<NetworkConnectionEntry>(),
                Focus = null,
                FocusEpoch = NetworkFocusEpoch,
                TotalConnectionCount = 0,
                FilteredConnectionCount = 0
            };
            IReadOnlyList<ProcessEntry> histProjected;
            TailSummary histTail;
            if (isOverview)
            {
                (histProjected, histTail) = _stabilizer.Project(histProcsRaw, filter, isReplay: true);
            }
            else
            {
                histProjected = ProjectPageRows(histProcsRaw, filter.ActiveView, recorded.Gpu, histNet, spikesCopy, historicalSelection);
                histTail = EmptyPageTail;
            }

            return new TelemetrySnapshot(
                TimestampMs: replayFrame.Summary.TimestampMs,
                TimeLabel: replayFrame.Summary.TimeLabel,
                IsReplay: true,
                ReplayOffsetSec: replayOffsetSec,
                TotalProcessCount: recorded.Processes,
                TotalThreadCount: recorded.Threads,
                TotalHandleCount: recorded.Handles,
                HealthLevel: EvaluateHealth(recorded.Cpu, recorded.Memory, histDisk).Level,
                HealthReason: replayFrame.Summary.Pressure is { } pressure
                    ? $"历史 · {replayFrame.Summary.TimeLabel} · {pressure.Describe()}"
                    : $"历史回放 · {replayFrame.Summary.TimeLabel}",
                Cpu: recorded.Cpu,
                Memory: recorded.Memory,
                Disk: histDisk,
                Network: histNet,
                Gpu: recorded.Gpu,
                Self: recorded.Self,
                Processes: histProjected,
                Tail: histTail,
                Timeline: timeline,
                Spikes: spikesCopy,
                SuspendedLedgerCount: suspendedLedgerCount,
                FrameSeq: 0,
                SelectedProcess: historicalSelection,
                TimelineVersion: timelineVersion,
                ResponsivenessPct: replayFrame.Summary.ResponsivenessPct,
                ResponsivenessP95Ms: recorded.P95,
                Governance: recorded.Governance,
                SelectedLiveAlive: selectedLiveAlive,
                SelfSessionId: _selfSessionId);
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

        var (focusEpoch, focusOut) = ResolveNetworkFocus(fast: false);
        // Read after the focus readiness flag, never pair a completed first
        // refresh with a connection cache read before its publication.
        var netOut = ProjectNetworkConnections(frame, filter, _net.Connections, focusEpoch, focusOut);

        CpuTelemetry cpuOut;
        DiskTelemetry diskOut;
        GpuTelemetry gpuOut;
        if (_hardwareViewActive)
        {
            cpuOut = InjectCpuThermal(frame.Cpu, _cachedCpuThermal);
            diskOut = _diskDetails.Apply(frame.Disk);
            var gpuLatest = _paused ? _gpuView.Frozen : _gpuSampler.Latest;
            gpuOut = gpuLatest.Enabled ? gpuLatest : frame.Gpu;
        }
        else
        {
            cpuOut = StripCpuTemperatures(frame.Cpu);
            diskOut = DiskDetails.Empty.Apply(frame.Disk);
            gpuOut = GpuTelemetry.Disabled;
        }

        var (selectedProc, selectionEnd) = ResolveSelectedProcess(frame, filter.SelectedKey);
        IReadOnlyList<ProcessEntry> projectedOut;
        TailSummary tail;
        if (isOverview)
        {
            var projection = _stabilizer.Project(frame.AllProcesses, filter, isReplay: false);
            tail = projection.Tail;
            projectedOut = filter.IncludeCpuHist || !string.IsNullOrEmpty(filter.SelectedKey)
                ? HydrateCpuHist(projection.Selected, filter.IncludeCpuHist, filter.SelectedKey)
                : projection.Selected;
        }
        else
        {
            projectedOut = ProjectPageRows(frame.AllProcesses, filter.ActiveView, gpuOut, netOut, spikesCopy, selectedProc);
            tail = EmptyPageTail;
        }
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
            SelectionEnd: replayOffsetSec == 0 ? selectionEnd : null,
            TimelineVersion: timelineVersion,
            ResponsivenessPct: responsiveness.ResponsivenessPct,
            ResponsivenessP95Ms: responsiveness.P95LatencyMs,
            Governance: ReadGovernanceSummary(),
            SelfSessionId: _selfSessionId);
    }

    private static readonly TailSummary EmptyPageTail = new(0, 0, 0, 0, 0, 0, 0);

    // Drill-downs must not depend on which processes happen to be in the
    // overview top N. A reused PID is not an identity match.
    internal static IReadOnlyList<ProcessEntry> ProjectPageRows(
        IReadOnlyList<ProcessEntry> captured, string view, GpuTelemetry gpu,
        NetworkTelemetry network, IReadOnlyList<SpikeEvent> spikes, ProcessEntry? selected)
    {
        HashSet<(uint, long)>? identities = null;
        if (view.Equals("hardware", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var row in gpu.Processes)
                if (row.CreateTime > 0) (identities ??= new()).Add((row.Pid, row.CreateTime));
        }
        else if (view.Equals("settings", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var row in spikes)
                if (row.CulpritCreateTime > 0) (identities ??= new()).Add((row.CulpritPid, row.CulpritCreateTime));
        }
        else if (view.Equals("network", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var row in network.Connections)
                if (row.CreateTime > 0) (identities ??= new()).Add((row.Pid, row.CreateTime));
        }

        List<ProcessEntry>? result = null;
        for (int i = 0; i < captured.Count; i++)
        {
            var row = captured[i];
            if (selected != null && row.Key == selected.Key)
                (result ??= new()).Add(selected); // includes the selected CPU history
            else if (row.IsSuspended || identities?.Contains((row.Pid, row.CreateTime)) == true)
                (result ??= new()).Add(row);
        }
        return result is null ? Array.Empty<ProcessEntry>() : result;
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
        WebViewRegistration browser;
        IReadOnlyList<ProcessEntry> rows;
        Dictionary<uint, long>? snapTree;
        lock (_stateLock) { frame = _latestFrame; browser = _browser; rows = _latestAllProcesses; snapTree = _ownedSnapshotTree; }

        var match = frame?.AllProcesses.FirstOrDefault(p => p.Pid == pid && (createTime == 0 || p.CreateTime == createTime));
        string name = match?.Name ?? $"PID {pid}";
        bool suspended = match?.IsSuspended ?? false;
        long ct = match?.CreateTime ?? createTime;
        // Self and owned roots are known even before the next scan. For other
        // processes, including unobserved WebView descendants, keep null until
        // a snapshot identifies this exact lifetime.
        // A tray-only frame may have no process list. The last complete
        // scan can still establish ownership, never a fresh L0 clearance.
        bool knownOwner = pid == _hostPid || NvmlWorker.Matches(pid, ct) || browser.Matches(pid, ct) ||
            (snapTree != null && snapTree.TryGetValue(pid, out long snapCt) && (snapCt <= 0 || ct <= 0 || snapCt == ct)) ||
            (ct > 0 && !ReferenceEquals(frame?.AllProcesses, rows) &&
             rows.Any(p => p.Pid == pid && p.CreateTime == ct && p.IsSelfOrOwned));
        bool? owned = knownOwner ? true : match?.IsSelfOrOwned;

        var conns = _net.GetProcessConnections(pid, ct);
        var detail = _meta.InspectProcessDetail(pid, ct, name, match?.RiskLevel, suspended, conns, _topology, owned, match?.SessionId);
        if (detail.ReadReason == "ok" && detail.AffinityMask != 0 && ct > 0)
            UpdateCachedProcessAffinity(pid, ct, detail.AffinityMask);
        if (owned == true || ReferenceEquals(browser, _browser)) return detail;

        // The on-demand query may have straddled late WebView registration.
        // Only strengthen protection, and only for the exact lifetime.
        lock (_stateLock) { browser = _browser; rows = _latestAllProcesses; snapTree = _ownedSnapshotTree; }
        if (browser.Matches(pid, ct) ||
            (snapTree != null && snapTree.TryGetValue(pid, out long snapCt2) && (snapCt2 <= 0 || ct <= 0 || snapCt2 == ct)) ||
            (ct > 0 && rows.Any(p => p.Pid == pid && p.CreateTime == ct && p.IsSelfOrOwned)))
            return detail with { IsSelfOrOwned = true, RiskLevel = "L3" };
        return detail;
    }

    internal static NetworkTelemetry ProjectNetworkConnections(FullCapturedFrame frame,
        TelemetryViewFilterSnapshot filter, NetworkTelemetryCollector.ConnectionSnapshot connections,
        long focusEpoch, NetworkFocusTelemetry? focusOut)
    {
        bool includeConnections = string.Equals(filter.ActiveView, "network", StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<NetworkConnectionEntry> visible = Array.Empty<NetworkConnectionEntry>();
        int totalCount = connections.Rows.Count, filteredCount = totalCount;
        if (includeConnections)
        {
            (visible, totalCount, filteredCount) = FilterSortConnections(connections.Rows, filter);
        }
        if (focusOut is { ConnectionsPending: false })
        {
            focusOut = ProjectFocusConnections(focusOut, connections, includeConnections, out var top);
            if (!includeConnections)
            {
                visible = top;
                filteredCount = visible.Count;
            }
        }
        return frame.Network with
        {
            ActiveTcpCount = connections.Tcp,
            ActiveUdpCount = connections.Udp,
            LoopbackConnCount = connections.Loopback,
            LanConnCount = connections.Lan,
            WanConnCount = connections.Wan,
            Connections = visible,
            TotalConnectionCount = totalCount,
            FilteredConnectionCount = filteredCount,
            SampledAtMs = frame.TimestampMs,
            Focus = focusOut,
            FocusEpoch = focusEpoch
        };
    }

    internal static NetworkFocusTelemetry ProjectFocusConnections(NetworkFocusTelemetry focus,
        NetworkTelemetryCollector.ConnectionSnapshot connections, bool networkPage,
        out IReadOnlyList<NetworkConnectionEntry> top)
    {
        var owned = connections.GetRows(focus.Pid, focus.CreateTime);
        top = owned.Count <= 1 ? owned : owned.OrderByDescending(c => c.DownBytesSec + c.UpBytesSec)
            .ThenBy(c => c.LocalPort).Take(200).ToArray();
        return focus with { ConnectionCount = owned.Count, Connections = networkPage ? top : null };
    }

    private void RecordFocusReadingLocked(NetworkFocusHistory focus, long timestampMs, PidNetRate? rate)
    {
        if (focus.Observe(timestampMs, rate)) Interlocked.Increment(ref _netFocusEpoch);
    }

    // Projection may run many times for the same frame or finish out of
    // order. Never sample, or erase another subscription, while projecting.
    private (long Epoch, NetworkFocusTelemetry? Focus) ResolveNetworkFocus(bool fast)
    {
        lock (_netFocusLock)
        {
            var focus = _netFocus;
            var active = _paused ? _frozenFocusActive : _etw.IsActive;
            return (_netFocusEpoch, focus != null && focus.Matches(_latestAllProcesses)
                ? focus.Project(active, fast, ++_focusProjectionId) : null);
        }
    }

    public IReadOnlyList<ProcessEntry> GetTopProcessesForFlyout(string sortBy, int count = 5)
    {
        FullCapturedFrame? frame;
        lock (_stateLock) frame = _latestFrame;
        return frame == null ? Array.Empty<ProcessEntry>() : GetTopProcessesForFlyout(frame, sortBy, count);
    }

    public static IReadOnlyList<ProcessEntry> GetTopProcessesForFlyout(FullCapturedFrame frame, string sortBy, int count = 5)
    {
        bool useEtwNet = string.Equals(frame.Network.PerProcessNetStatus, "active", StringComparison.OrdinalIgnoreCase);
        IEnumerable<ProcessEntry> q = sortBy switch
        {
            "mem" => frame.AllProcesses.OrderByDescending(p => p.PrivateWsMb).ThenByDescending(p => p.CommitMb),
            "commit" => frame.AllProcesses.OrderByDescending(p => p.CommitMb),
            "disk" => frame.AllProcesses.Where(p => !p.RatesPending).OrderByDescending(p => p.IoReadMbSec + p.IoWriteMbSec),
            "net" => useEtwNet
                ? frame.AllProcesses.OrderByDescending(p => p.NetTotalBytesSec).ThenByDescending(p => p.ActiveConnections).ThenByDescending(p => p.RatesPending ? (double?)null : p.CpuPct)
                : frame.AllProcesses.OrderByDescending(p => p.ActiveConnections).ThenByDescending(p => p.RatesPending ? (double?)null : p.CpuPct),
            _ => frame.AllProcesses.Where(p => !p.RatesPending).OrderByDescending(p => p.CpuPct).ThenByDescending(p => p.PrivateWsMb)
        };
        return q.Take(count).ToList();
    }

    public FullCapturedFrame? GetLatestRawFrame()
    {
        lock (_stateLock) return _latestFrame;
    }

    internal static bool WantsEtw(bool paused, bool isTier1, string mode) =>
        !paused && (isTier1 || string.Equals(mode, "always_on", StringComparison.OrdinalIgnoreCase));

    private void ManageEtwLifecycle(bool isTier1, long nowTickMs)
    {
        // A manual sample while paused must neither start a session nor perform
        // the potentially blocking consumer reap on its caller's thread.
        if (_paused || !_etw.IsElevated) return;
        if (_etw.ReapFailedConsumer())
        {
            _etwWindow.Clear();
            _latestSmoothedPidRates = new Dictionary<uint, PidNetRate>(0);
            return;
        }

        bool wantEtw = WantsEtw(_paused, isTier1, _netTraceMode);
        if (wantEtw)
        {
            Volatile.Write(ref _etwIdleSinceTick, 0);
            if (!_paused && !_etw.IsActive) // Start checks privilege, terminal failures and conflict cooldown under lock.
            {
                _etw.Start();
            }
            ApplyViewDemand();
        }
        else if (!_paused && _etw.IsActive)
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
        TriggerSensorRefreshesLocked(isTier1, includeFastPdh: scheduleFastPdh || _sensors.PrimeFast, nowTickMs);
        if (isTier1 && _hardwareViewActive)
        {
            TriggerHardwareSensorsRefreshIfDue(nowTickMs);
        }
        if (triggerConnRefresh && isTier1)
        {
            _meta.TriggerServiceMapRefreshIfDue();
            TriggerConnectionsRefreshIfDue(_latestAllProcesses, nowTickMs);
        }
    }

    private void TriggerHardwareSensorsRefreshIfDue(long nowTickMs)
    {
        if (_disposed || _paused || !_hardwareViewActive) return;

        if ((_lastDiskTempTickMs == 0 || (nowTickMs - Volatile.Read(ref _lastDiskTempTickMs)) >= StorageTemperatureReader.DefaultThrottleMs) &&
            Interlocked.CompareExchange(ref _diskTempRefreshRunning, 1, 0) == 0)
        {
            int epoch = _gpuView.Epoch;
            Volatile.Write(ref _lastDiskTempTickMs, nowTickMs);
            _ = Task.Run(() =>
            {
                try { SampleDiskDetails(epoch, preview: false); }
                catch (Exception ex) { Trace.TraceWarning("Disk sensors: {0}", ex.GetType().Name); }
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
                bool cpuLockTaken = false;
                try
                {
                    Monitor.TryEnter(_hwSyncLock, 1500, ref cpuLockTaken);
                    if (!cpuLockTaken)
                    {
                        Trace.TraceWarning("TelemetryEngine.CpuTempRefresh: timed out waiting for _hwSyncLock (1500ms); skipping CPU temp refresh.");
                        return;
                    }
                    if (_paused) return;
                    if (_disposed || !_hardwareViewActive)
                    {
                        _cpuThermal.Reset();
                        return;
                    }
                    var cpuSnap = _cpuThermal.Sample(forceRefresh: false);
                    lock (_stateLock)
                    {
                        if (!_disposed && !_paused && _hardwareViewActive)
                        {
                            _cachedCpuThermal = cpuSnap;
                        }
                    }
                    if (_disposed || !_hardwareViewActive)
                    {
                        _cpuThermal.Reset();
                    }
                }
                catch
                {
                }
                finally
                {
                    if (cpuLockTaken) Monitor.Exit(_hwSyncLock);
                    Interlocked.Exchange(ref _cpuTempRefreshRunning, 0);
                }
            });
        }
    }

    // Unified Layer-3 scheduler serialized by _sampleLock. Claims per-source single-flight flags
    // so Tier-0 and Tier-1 never overlap on the same provider.
    // Tier-0 coalesces all due sources onto 1 background task; Tier-1 coalesces Adapters+FastPdh
    // while keeping Disk isolated so Perfdisk geometry rescans cannot delay fast Tier-1 frames.
    private void TriggerSensorRefreshesLocked(bool isTier1, bool includeFastPdh, long now)
    {
        var interval = _sensors;
        if (_disposed || _paused) return;

        int adapterPeriod = SamplingClock.AdapterPeriod(_sampleIntervalMs);
        bool wantFast = includeFastPdh && (now + 25 >= Volatile.Read(ref interval.FastDue));
        bool wantAdapter = now >= interval.AdapterClock.Due(adapterPeriod);
        bool wantDisk = now >= interval.DiskClock.Due(1000);
        if (!wantFast && !wantAdapter && !wantDisk) return;

        if (!isTier1)
        {
            if (Interlocked.CompareExchange(ref _tier0SensorBatchRunning, 1, 0) != 0) return;

            bool runAdapter = wantAdapter && Interlocked.CompareExchange(ref _adapterRefreshRunning, 1, 0) == 0;
            bool runFast = wantFast && Interlocked.CompareExchange(ref _fastPdhRefreshRunning, 1, 0) == 0;
            bool runDisk = wantDisk && Interlocked.CompareExchange(ref _diskRefreshRunning, 1, 0) == 0;
            if (!runAdapter && !runFast && !runDisk)
            {
                Interlocked.Exchange(ref _tier0SensorBatchRunning, 0);
                return;
            }

            if (runAdapter)
                interval.AdapterClock.Start(now, adapterPeriod, coldStart: !interval.Rebased && interval.AdapterStamp == 0);
            if (runFast)
                Volatile.Write(ref interval.FastDue, SamplingClock.Next(Volatile.Read(ref interval.FastDue), now, 1000));
            if (runDisk)
                interval.DiskClock.Start(now, 1000, coldStart: false);

            _ = Task.Run(() => RunSensorBatchAsync(interval, runAdapter, runFast, runDisk, isTier0Batch: true));
            return;
        }

        bool t1Adapter = wantAdapter && Interlocked.CompareExchange(ref _adapterRefreshRunning, 1, 0) == 0;
        bool t1Fast = wantFast && Interlocked.CompareExchange(ref _fastPdhRefreshRunning, 1, 0) == 0;
        if (t1Adapter || t1Fast)
        {
            if (t1Adapter)
                interval.AdapterClock.Start(now, adapterPeriod, coldStart: !interval.Rebased && interval.AdapterStamp == 0);
            if (t1Fast)
                Volatile.Write(ref interval.FastDue, SamplingClock.Next(Volatile.Read(ref interval.FastDue), now, 1000));
            _ = Task.Run(() => RunSensorBatchAsync(interval, t1Adapter, t1Fast, runDisk: false, isTier0Batch: false));
        }

        if (wantDisk && Interlocked.CompareExchange(ref _diskRefreshRunning, 1, 0) == 0)
        {
            interval.DiskClock.Start(now, 1000, coldStart: false);
            _ = Task.Run(() => RunSensorBatchAsync(interval, runAdapter: false, runFast: false, runDisk: true, isTier0Batch: false));
        }
    }

    private async Task RunSensorBatchAsync(
        SensorInterval interval,
        bool runAdapter,
        bool runFast,
        bool runDisk,
        bool isTier0Batch)
    {
        bool primeAdapter = runAdapter && interval.PrimeAdapters;
        bool primeFast = runFast && interval.PrimeFast;
        bool primeDisk = runDisk && interval.PrimeDisk;
        bool anyPrimed = false;

        try
        {
            if (_disposed || _paused || interval != _sensors) return;

            if (primeAdapter || primeFast || primeDisk)
            {
                if (primeAdapter)
                {
                    try
                    {
                        interval.AdapterStamp = Stopwatch.GetTimestamp();
                        _net.CollectAdapters(1, includeConnections: false, resetRates: true, out _);
                        anyPrimed = true;
                    }
                    catch (Exception ex)
                    {
                        interval.AdapterStamp = 0;
                        interval.PrimeAdapters = true;
                        PublishNetwork(interval, EmptyNetworkTelemetry, false);
                        Trace.TraceWarning("Adapter primer: {0}", ex.GetType().Name);
                        runAdapter = false;
                        Interlocked.Exchange(ref _adapterRefreshRunning, 0);
                    }
                }
                if (primeFast)
                {
                    try
                    {
                        _pdh.PrimeFast();
                        anyPrimed = true;
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning("CPU counter primer: {0}", ex.GetType().Name);
                        runFast = false;
                        Interlocked.Exchange(ref _fastPdhRefreshRunning, 0);
                    }
                }
                if (primeDisk)
                {
                    try
                    {
                        _pdh.PrimeDisk();
                        anyPrimed = true;
                    }
                    catch (Exception ex)
                    {
                        PublishDisk(interval, PdhDiskBatch.Empty);
                        Trace.TraceWarning("Disk counter primer: {0}", ex.GetType().Name);
                        runDisk = false;
                        Interlocked.Exchange(ref _diskRefreshRunning, 0);
                    }
                }

                if (anyPrimed)
                {
                    await Task.Delay(150).ConfigureAwait(false);
                    if (_disposed || _paused || interval != _sensors) return;
                }
            }

            if (runAdapter)
            {
                try
                {
                    long stamp = Stopwatch.GetTimestamp();
                    long prev = interval.AdapterStamp;
                    double dt = prev > 0 ? Math.Max(0.1, (stamp - prev) / (double)Stopwatch.Frequency) : 1.0;
                    interval.AdapterStamp = stamp;
                    var collected = _net.CollectAdapters(dt, includeConnections: false, resetRates: dt > 1.5, out bool valid);
                    PublishNetwork(interval, collected, valid);
                    interval.PrimeAdapters = false;
                }
                catch (Exception ex)
                {
                    interval.AdapterStamp = 0;
                    interval.PrimeAdapters = true;
                    PublishNetwork(interval, EmptyNetworkTelemetry, false);
                    Trace.TraceWarning("Adapter counters: {0}", ex.GetType().Name);
                }
                finally
                {
                    Interlocked.Exchange(ref _adapterRefreshRunning, 0);
                    runAdapter = false;
                }
            }

            if (runFast)
            {
                try
                {
                    if (_disposed || _paused || interval != _sensors) return;
                    var reading = _pdh.CollectFast();
                    if (_disposed || _paused || interval != _sensors) return;
                    interval.Fast = reading;
                    interval.PrimeFast = false;
                    long now = Environment.TickCount64;
                    long last = interval.Memory.LastSuccessMs;
                    if (last == 0 || now - last >= 1950)
                        RefreshSlowPerfSnapshot(interval.Memory);
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning("CPU counters: {0}", ex.GetType().Name);
                }
                finally
                {
                    Interlocked.Exchange(ref _fastPdhRefreshRunning, 0);
                    runFast = false;
                }
            }

            if (runDisk)
            {
                try
                {
                    if (_disposed || _paused || interval != _sensors) return;
                    PublishDisk(interval, _pdh.RefreshDiskBatch());
                    interval.PrimeDisk = false;
                }
                catch (Exception ex)
                {
                    PublishDisk(interval, PdhDiskBatch.Empty);
                    Trace.TraceWarning("Disk counters: {0}", ex.GetType().Name);
                }
                finally
                {
                    Interlocked.Exchange(ref _diskRefreshRunning, 0);
                    runDisk = false;
                }
            }
        }
        finally
        {
            if (runAdapter) Interlocked.Exchange(ref _adapterRefreshRunning, 0);
            if (runFast) Interlocked.Exchange(ref _fastPdhRefreshRunning, 0);
            if (runDisk) Interlocked.Exchange(ref _diskRefreshRunning, 0);
            if (isTier0Batch) Interlocked.Exchange(ref _tier0SensorBatchRunning, 0);

            if (!_paused && !_disposed)
            {
                long nowTick = Environment.TickCount64;
                if (anyPrimed || interval != _sensors ||
                    interval.AdapterClock.Due(SamplingClock.AdapterPeriod(_sampleIntervalMs)) <= nowTick ||
                    interval.DiskClock.Due(1000) <= nowTick)
                {
                    SignalWake();
                }
            }
        }
    }

    private static void PublishNetwork(SensorInterval interval, NetworkTelemetry reading, bool valid)
    {
        lock (interval.Rates)
        {
            long time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            interval.AdapterMeasured = Environment.TickCount64;
            interval.Network = new(reading with { RateTimestampMs = time }, valid);
            interval.Rates.Add(new(time, null, null, reading.PhysicalDownMbps, reading.PhysicalUpMbps,
                reading.LoopbackDownMbps + reading.LoopbackUpMbps,
                DiskSampled: false, NetSampled: true));
        }
    }

    private static void PublishDisk(SensorInterval interval, PdhDiskBatch batch)
    {
        interval.Disks = batch.Logical;
        interval.DiskBatch = batch;
        var reading = interval.DiskRates.Read(interval.CurrentDiskBatch(NoPdh));
        lock (interval.Rates)
        {
            long time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            interval.DiskMeasured = Environment.TickCount64;
            interval.Disk = reading with { RateTimestampMs = time };
            interval.Rates.Add(new(time, reading.TotalReadMbSec, reading.TotalWriteMbSec, null, null, null,
                DiskSampled: true, NetSampled: false));
        }
    }

    private void TriggerConnectionsRefreshIfDue(IReadOnlyList<ProcessEntry> processes, long nowTickMs)
    {
        if (_disposed || _paused || processes.Count == 0) return;
        bool hasFocus = _netFocus != null;
        long cadenceMs = (string.Equals(_activeView, "network", StringComparison.OrdinalIgnoreCase) || hasFocus)
            ? 1000
            : (_hasPortSearch ? 4000 : 8000);
        bool forced = _forceConnRefresh;
        if (!forced && (nowTickMs - Volatile.Read(ref _lastConnRefreshTick) < cadenceMs))
            return;

        if (Interlocked.CompareExchange(ref _connRefreshRunning, 1, 0) != 0)
            return;

        long generation, focusSubscriptionId;
        lock (_netFocusLock)
        {
            if (_disposed || _paused)
            {
                Interlocked.Exchange(ref _connRefreshRunning, 0);
                return;
            }
            generation = _net.BeginRefresh();
            _forceConnRefresh = false;
            focusSubscriptionId = _netFocus is { ConnectionsPending: true } pending ? pending.SubscriptionId : 0;
        }
        var blocked = _etwWindow.GetBlockedConnections(Volatile.Read(ref _lastConnRefreshTick));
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
                if (!_disposed && !_paused && _net.IsCurrentRefresh(generation))
                {
                    // Build just one identity map per actual connection refresh, not per process scan.
                    // The published list is immutable; do not capture the reused native scan buffer.
                    var owners = CapturedProcessIdentity.IndexOwners(processes);
                    if (blocked != null)
                    {
                        tcpRates = tcpRates?.Where(kv => !blocked.Contains(kv.Key.Pid)).ToDictionary(kv => kv.Key, kv => kv.Value);
                        udpRates = udpRates?.Where(kv => !blocked.Contains(kv.Key.Pid)).ToDictionary(kv => kv.Key, kv => kv.Value);
                    }
                    if (_net.RefreshConnections(generation, owners, tcpRates, udpRates) && focusSubscriptionId != 0)
                        CompleteFocusRefresh(focusSubscriptionId, owners, generation);
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _connRefreshRunning, 0);
                // A switch during an in-flight refresh may already have used
                // its wake-up while the gate was busy. Honour that request.
                if (_forceConnRefresh && !_disposed && !_paused && _tier1Active) SignalWake();
            }
        });
    }

    // Readiness belongs to the subscription, not to a wall-clock segment.
    // Pause invalidates the table ticket separately from clock changes.
    internal void CompleteFocusRefresh(long subscriptionId,
        IReadOnlyDictionary<uint, CapturedProcessIdentity> owners, long? generation = null)
    {
        Action<long>? notify;
        lock (_netFocusLock)
        {
            var focus = _netFocus;
            if (_disposed || _paused || focus == null || focus.SubscriptionId != subscriptionId ||
                !focus.ConnectionsPending || (generation.HasValue && !_net.IsCurrentRefresh(generation.Value)) ||
                !owners.TryGetValue(focus.Pid, out var owner) || owner.CreateTime != focus.Created ||
                !focus.Matches(_latestAllProcesses)) return;
            notify = focus.ConnectionsReady();
        }
        notify?.Invoke(subscriptionId);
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

            if (!p.RatesPending)
            {
                InsertTopCpu(topCpu, ref nCpu, CapCpu, p);
                InsertTopDisk(topDisk, ref nDisk, CapDisk, p);
            }
            InsertTopNet(topNet, ref nNet, CapNet, p);
            InsertTopCommit(topCommit, ref nCommit, CapCommit, p);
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
                    DeltaCpuPct: prev.CanCompareCpu ? Math.Round(p.CpuPct - prev.PrevCpuPct, 2, MidpointRounding.AwayFromZero) : null,
                    DeltaCommitMb: prev.HasRate ? Math.Round(p.CommitMb - prev.PrevCommitMb, 1, MidpointRounding.AwayFromZero) : null,
                    IoMbSec: Math.Round(p.IoReadMbSec + p.IoWriteMbSec, 2, MidpointRounding.AwayFromZero),
                    NetDownBytesSec: p.NetDownBytesSec,
                    NetUpBytesSec: p.NetUpBytesSec,
                    NetLoopbackBytesSec: p.NetLoopbackBytesSec,
                    ActiveConnections: p.ActiveConnections,
                    IoReadMbSec: p.IoReadMbSec,
                    IoWriteMbSec: p.IoWriteMbSec,
                    CpuUtilityPct: p.CpuUtilityPct,
                    WorkingSetMb: p.WorkingSetMb,
                    IsEcoMode: p.IsEcoMode,
                    IsSuspended: p.IsSuspended,
                    IsCritical: p.IsCritical,
                    IsSelfOrOwned: p.IsSelfOrOwned,
                    RiskLevel: p.RiskLevel,
                    Category: p.Category,
                    ParentPid: p.ParentPid,
                    Threads: p.Threads,
                    Handles: p.Handles,
                    BasePriority: p.BasePriority,
                    CommitRatio: p.CommitRatio,
                    IsCommitInversion: p.IsCommitInversion,
                    SparkPeak: p.SparkPeak,
                    AffinityMask: p.AffinityMask,
                    RatesPending: p.RatesPending));
            }
        }

        AppendUnique(topCpu, nCpu);
        AppendUnique(topNet, nNet);
        AppendUnique(topCommit, nCommit);
        AppendUnique(topDisk, nDisk);

        return slice;
    }

    internal static string HistoryChangeText(HistoryTopProcess row)
    {
        string cpu = !row.RatesPending && row.DeltaCpuPct is double d
            ? $"{d:+0.0;-0.0;0} 个百分点" : "—";
        string commit = row.DeltaCommitMb is double mb ? $"{mb:+0;-0;0} MiB" : "—";
        return $"回放 ΔCPU {cpu} / Δ提交 {commit}";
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

    private int ReadCpuCounters() => _ntReader.ReadProcessorPerformance(_cpuTime.Buffer, _cpuGroups);

    private CpuTelemetry ComputeCpuTelemetry(int readCount, PdhSampleResult pdh, bool isTier1, long swNowTicks) =>
        _cpuTime.Measure(readCount, pdh, isTier1 && _sampleIntervalMs < 300, swNowTicks);

    private static bool HasPageScale(in PERFORMANCE_INFORMATION perf) =>
        perf.PageSize > 0 && perf.PhysicalTotal > 0 && perf.PhysicalAvailable <= perf.PhysicalTotal;

    private void RefreshSlowPerfSnapshot(MemoryCache cache)
    {
        long ticket = cache.Begin();
        var perf = new PERFORMANCE_INFORMATION { cb = PerfInfoSize };
        if (Kernel32Api.K32GetPerformanceInfo(ref perf, PerfInfoSize) && HasPageScale(perf))
            cache.Complete(ticket, ReadPageScale(perf));
        else cache.Complete(ticket, null);
    }

    private CachedSlowPerfSnapshot ReadPageScale(in PERFORMANCE_INFORMATION perf)
    {
        const double GiB = 1024.0 * 1024.0 * 1024.0;
        double pageBytes = perf.PageSize;
        bool verified = perf.PhysicalTotal <= uint.MaxValue && perf.CommitLimit > 0 && perf.CommitLimit <= uint.MaxValue &&
                        _ntReader.TryReadSystemPerformance(out var fastCheck) &&
                        fastCheck.CommitLimit == (uint)perf.CommitLimit &&
                        fastCheck.CommittedPages > 0;

        return new CachedSlowPerfSnapshot(
            TotalProcesses: (int)perf.ProcessCount,
            TotalThreads: (int)perf.ThreadCount,
            TotalHandles: perf.HandleCount,
            PageBytes: pageBytes,
            PhysicalTotalPages: perf.PhysicalTotal,
            SystemCacheGb: (perf.SystemCache * pageBytes) / GiB,
            NtSysPerfVerified: verified);
    }

    private MemoryTelemetry ComputeMemoryTelemetry(PdhSampleResult pdh, ProcessMemoryReadings? processes) =>
        ComputeMemoryTelemetryWithPerf(pdh, processes, out _, out _, out _);

    private MemoryTelemetry ComputeMemoryTelemetryWithPerf(
        PdhSampleResult pdh,
        ProcessMemoryReadings? processes,
        out int totalProcesses,
        out int totalThreads,
        out uint totalHandles)
    {
        const double GiB = 1024.0 * 1024.0 * 1024.0;
        var cache = _sensors.Memory;
        var cached = cache.Current;
        if (cached is { NtSysPerfVerified: true } &&
            _ntReader.TryReadSystemPerformance(out var sysPerf) &&
            sysPerf.AvailablePages <= cached.PhysicalTotalPages && sysPerf.CommitLimit > 0)
        {
            totalProcesses = cached.TotalProcesses;
            totalThreads = cached.TotalThreads;
            totalHandles = cached.TotalHandles;
            double scale = cached.PageBytes / GiB;
            return BuildMemoryTelemetry(pdh, processes,
                cached.PhysicalTotalPages * scale, sysPerf.AvailablePages * scale,
                sysPerf.CommittedPages * scale, sysPerf.CommitLimit * scale,
                sysPerf.PeakCommitment * scale, sysPerf.PagedPoolPages * scale,
                sysPerf.NonPagedPoolPages * scale, cached.SystemCacheGb);
        }

        long ticket = cache.Begin();
        var perf = new PERFORMANCE_INFORMATION { cb = PerfInfoSize };
        bool hasPerf = Kernel32Api.K32GetPerformanceInfo(ref perf, PerfInfoSize);
        totalProcesses = hasPerf ? (int)perf.ProcessCount : 0;
        totalThreads = hasPerf ? (int)perf.ThreadCount : 0;
        totalHandles = hasPerf ? perf.HandleCount : 0;
        if (hasPerf && HasPageScale(perf))
        {
            cache.Complete(ticket, ReadPageScale(perf));
            return ProjectSystemMemory(pdh, processes, perf, default);
        }

        cache.Complete(ticket, null);
        var status = new MEMORYSTATUSEX { dwLength = MemoryStatusExSize };
        if (!Kernel32Api.GlobalMemoryStatusEx(ref status)) status = default;
        return ProjectSystemMemory(pdh, processes, default, status);
    }

    internal static MemoryTelemetry ProjectSystemMemory(PdhSampleResult pdh, ProcessMemoryReadings? processes,
        in PERFORMANCE_INFORMATION perf, in MEMORYSTATUSEX status)
    {
        const double GiB = 1024.0 * 1024.0 * 1024.0;
        if (HasPageScale(perf))
        {
            double scale = perf.PageSize / GiB;
            return BuildMemoryTelemetry(pdh, processes,
                perf.PhysicalTotal * scale, perf.PhysicalAvailable * scale,
                perf.CommitTotal * scale, perf.CommitLimit * scale,
                perf.CommitPeak * scale, perf.KernelPaged * scale,
                perf.KernelNonpaged * scale, perf.SystemCache * scale);
        }

        // ullTotalPageFile/ullAvailPageFile can be process-scoped. Never
        // subtract these unsigned values or use them to signal system pressure.
        bool valid = status.ullTotalPhys > 0 && status.ullAvailPhys <= status.ullTotalPhys;
        return BuildMemoryTelemetry(pdh, processes,
            valid ? status.ullTotalPhys / GiB : 0, valid ? status.ullAvailPhys / GiB : 0,
            null, null, null, null, null, null);
    }

    private static MemoryTelemetry BuildMemoryTelemetry(
        PdhSampleResult pdh,
        ProcessMemoryReadings? processes,
        double physTotalGb,
        double physAvailGb,
        double? commitChargeGb,
        double? commitLimitGb,
        double? commitPeakGb,
        double? kernelPagedGb,
        double? kernelNonPagedGb,
        double? systemCacheGb)
    {
        const double GiB = 1024.0 * 1024.0 * 1024.0;
        static double? Round(double? value, int digits = 2) =>
            value.HasValue ? Math.Round(value.Value, digits, MidpointRounding.AwayFromZero) : null;

        double physUsedGb = Math.Max(0, physTotalGb - physAvailGb);
        double physUsedPct = physTotalGb > 0 ? Math.Clamp(physUsedGb / physTotalGb * 100.0, 0, 100) : 0;
        double physTotalRounded = Math.Round(physTotalGb, 2, MidpointRounding.AwayFromZero);
        double physAvailRounded = Math.Round(physAvailGb, 2, MidpointRounding.AwayFromZero);
        // Reconcile used = total - available at 2 decimals so Used + Available == Total.
        double physUsedRounded = physTotalRounded > 0
            ? Math.Max(0, Math.Round(physTotalRounded - physAvailRounded, 2, MidpointRounding.AwayFromZero))
            : Math.Round(physUsedGb, 2, MidpointRounding.AwayFromZero);
        if (commitLimitGb is <= 0) commitLimitGb = null;
        double? commitPct = commitLimitGb is double limit && commitChargeGb is double used
            ? Math.Clamp(used / limit * 100.0, 0, 100) : null;
        double? pagefileLimitGb = commitLimitGb is double cap ? Math.Max(0, cap - physTotalGb) : null;
        double? compressedGb = processes?.CompressedBytes / GiB;

        bool hasSplit = physTotalGb > 0 && pdh.StandbyBytes is >= 0 && pdh.FreeBytes is >= 0;
        double? standbyGb = hasSplit ? Math.Clamp(pdh.StandbyBytes!.Value / GiB, 0, physAvailGb) : null;
        double? freeGb = hasSplit ? Math.Clamp(pdh.FreeBytes!.Value / GiB, 0, physAvailGb) : null;
        double? modifiedGb = physTotalGb > 0 && pdh.ModifiedBytes is double bytes && bytes >= 0
            ? Math.Clamp(bytes / GiB, 0, physUsedGb) : null;
        double workingActiveGb = Math.Max(0, physUsedGb - modifiedGb.GetValueOrDefault() - compressedGb.GetValueOrDefault());

        return new MemoryTelemetry(
            PhysicalTotalGb: physTotalRounded,
            PhysicalUsedGb: physUsedRounded,
            PhysicalAvailableGb: physAvailRounded,
            PhysicalUsedPct: Math.Round(physUsedPct, 1, MidpointRounding.AwayFromZero),
            CommitChargeGb: Round(commitChargeGb),
            CommitLimitGb: Round(commitLimitGb),
            CommitPeakGb: Round(commitPeakGb),
            CommitPct: Round(commitPct, 1),
            PagefileLimitGb: Round(pagefileLimitGb),
            WorkingActiveGb: Math.Round(workingActiveGb, 2, MidpointRounding.AwayFromZero),
            ModifiedGb: Round(modifiedGb),
            StandbyGb: Round(standbyGb),
            FreeGb: Round(freeGb),
            CompressedGb: Round(compressedGb),
            KernelPagedGb: Round(kernelPagedGb),
            KernelNonPagedGb: Round(kernelNonPagedGb),
            SystemCacheGb: Round(systemCacheGb),
            HasDetailedStandbySplit: hasSplit,
            InversionCount: processes?.InversionCount,
            TopInversionRatio: Math.Round(processes?.TopRatio ?? 0, 1, MidpointRounding.AwayFromZero),
            TopInversionName: processes?.TopName);
    }

    private static (string Level, string Reason) EvaluateHealth(CpuTelemetry cpu, MemoryTelemetry mem, DiskTelemetry disk)
    {
        if (LoadPressure.Evaluate(cpu, mem, disk) is { } pressure)
            return (pressure.Level, pressure.Describe());
        if (mem.PhysicalTotalGb <= 0) return ("unknown", "物理内存暂无读数");
        if (!cpu.TimeAvailable)
            return ("unknown", $"CPU 时间暂无读数 · 物理内存 {mem.PhysicalUsedPct:0}%");
        return ("healthy", $"运行平稳（CPU {cpu.TimePct:0}% · 物理 {mem.PhysicalUsedPct:0}%）");
    }

    public static SpikeEvent? DetectTier0SystemSpike(
        long tsMs, string timeLabel, CpuTelemetry cpu, MemoryTelemetry mem,
        DiskTelemetry disk, NetworkTelemetry net, double recent10sAvgNetMbps) =>
        DetectSystemSpike(tsMs, timeLabel, cpu, mem, disk, net, recent10sAvgNetMbps, tier1: false);

    private static SpikeEvent? DetectSystemSpike(
        long tsMs, string timeLabel, CpuTelemetry cpu, MemoryTelemetry mem,
        DiskTelemetry disk, NetworkTelemetry net, double recent10sAvgNetMbps, bool tier1)
    {
        if (cpu.TimeAvailable && cpu.TimePct >= LoadPressure.CpuSpike)
            return new SpikeEvent(tsMs, timeLabel, "CPU", $"整机 CPU 尖峰 {cpu.TimePct:0.#}%", "整机系统", 0, cpu.TimePct);
        if (mem.CommitPct is double commit && commit >= (tier1 ? 85.0 : LoadPressure.TrayCommitSpike))
            return new SpikeEvent(tsMs, timeLabel, "COMMIT", $"整机虚拟提交偏高 {commit:0.#}%", "整机系统", 0, commit);
        if ((disk.TotalReadMbSec + disk.TotalWriteMbSec) is double diskTotal && diskTotal >= LoadPressure.DiskSpike)
            return new SpikeEvent(tsMs, timeLabel, "DISK", $"整机磁盘吞吐 {diskTotal:0.#} MiB/s", "整机系统", 0, diskTotal);
        if ((net.PhysicalDownMbps + net.PhysicalUpMbps) is double physNetMbps &&
            IsNetSpikeCondition(physNetMbps, recent10sAvgNetMbps))
            return new SpikeEvent(tsMs, timeLabel, "NET", $"网络流量尖峰 {physNetMbps:0.0} Mbps", "整机网络", 0, physNetMbps);
        return null;
    }

    public static SpikeEvent? DetectSpike(
        long tsMs, string timeLabel, CpuTelemetry cpu, MemoryTelemetry mem, DiskTelemetry disk,
        NetworkTelemetry net, double recent10sAvgNetMbps, IReadOnlyList<ProcessEntry> procs)
    {
        var system = DetectSystemSpike(tsMs, timeLabel, cpu, mem, disk, net, recent10sAvgNetMbps, tier1: true);
        return system == null ? null : WithConcurrentProcess(system, procs);
    }

    internal static SpikeEvent WithConcurrentProcess(SpikeEvent system, IReadOnlyList<ProcessEntry> procs)
    {
        ProcessEntry? best = null;
        double highest = 0;
        for (int i = 0; i < procs.Count; i++)
        {
            var row = procs[i];
            double value = system.Kind switch
            {
                "CPU" when !row.RatesPending => row.CpuPct,
                "COMMIT" => row.CommitMb,
                "DISK" when !row.RatesPending => row.IoReadMbSec + row.IoWriteMbSec,
                "NET" => row.NetTotalBytesSec,
                _ => 0
            };
            if (double.IsFinite(value) && value > highest)
            {
                best = row;
                highest = value;
            }
        }
        // Neither a first scan with all-zero deltas nor an unverifiable leader
        // justifies naming an arbitrary process, even if it has open sockets.
        if (best == null || best.Pid == 0 || best.CreateTime <= 0) return system;
        return system with
        {
            Summary = $"{system.Summary} · 同期进程 {best.Name}",
            CulpritName = best.Name,
            CulpritPid = best.Pid,
            CulpritCreateTime = best.CreateTime
        };
    }

    /// <summary>
    /// Internal test hook to inject a deterministic historical frame into the 60s ring buffer
    /// for verifying true multi-dimensional Disk/Network replay and NET spike isolation.
    /// </summary>
    internal void InjectHistoryFrameForTest(HistoryFrame frame, SpikeEvent? spike = null)
    {
        // Older synthetic tests provide only a compact summary; never consult live sensors for it.
        if (frame.Readings == null)
        {
            var tick = frame.Summary;
            var cpu = new CpuTelemetry("", frame.CoreLoads.Length, 0, false, 0, 0, 0, 0,
                tick.CpuTimePct ?? 0, tick.CpuUtilityPct, tick.EquivCores ?? 0, 0, 0, 0, 0, null, Array.Empty<CoreSample>())
                { TimeAvailable = tick.CpuTimePct.HasValue };
            var memory = new MemoryTelemetry(0, 0, 0, tick.PhysicalUsedPct ?? 0, null, null, null, tick.CommitPct,
                null, 0, null, null, null, null, null, null, null, false, null, 0, null);
            frame = frame with { Readings = new HistoryReadings(cpu, memory, GpuTelemetry.Disabled,
                new SelfOverheadTelemetry(0, 0, 0, 0, 0, 0, 0, 0, 0, 0), 0, 0, 0, null, null) };
        }
        lock (_stateLock) AppendHistoryLocked(frame, spike);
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
            foreach (var pair in _procIdentityCache)
            {
                var k = (pair.Key, pair.Value.CreateTime);
                if (!alive.Contains(k)) _pruneProcKeysScratch.Add(k);
            }
            if (_etw.IsActive && _pruneProcKeysScratch.Count != 0)
            {
                lock (_etwWindow.SyncRoot)
                    _latestSmoothedPidRates = _etwWindow.SuppressExited(_pruneProcKeysScratch, Environment.TickCount64);
            }
            for (int i = 0; i < _pruneProcKeysScratch.Count; i++) _procIdentityCache.Remove(_pruneProcKeysScratch[i].Pid);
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

    // L1 only needs the immutable summaries, never projections or process history.
    public (long Version, IReadOnlyList<HistoryTickSummary>? Ticks) ReadFlyoutHistory(long knownVersion)
    {
        lock (_stateLock)
        {
            return (_timelineVersion, knownVersion == _timelineVersion ? null : BuildTimelineLocked());
        }
    }

    public HistoryLeaders[] ReadHistoryLeaders(long[] timestamps)
    {
        if (timestamps.Length is < 1 or > HistoryCapacity)
            throw new ArgumentOutOfRangeException(nameof(timestamps));

        // Take only immutable references; matching and process scans stay off the sampler lock.
        // Also snapshot the current <=60-frame ring into _reviewWindowFrames so clicking "回看此刻"
        // stays pinned even if the user studies the review dialog for >60s.
        var frames = new HistoryFrame?[HistoryCapacity];
        lock (_stateLock)
        {
            Array.Copy(_ring, frames, HistoryCapacity);
            if (_ringCount > 0)
            {
                var reviewMap = new Dictionary<long, HistoryFrame>(_ringCount);
                var reviewTl = new List<HistoryTickSummary>(_ringCount);
                int start = (_ringHead - _ringCount + HistoryCapacity) % HistoryCapacity;
                for (int i = 0; i < _ringCount; i++)
                {
                    var rf = _ring[(start + i) % HistoryCapacity];
                    if (rf != null)
                    {
                        reviewTl.Add(rf.Summary);
                        reviewMap[rf.Summary.TimestampMs] = rf;
                    }
                }
                _reviewWindowFrames = reviewMap;
                _reviewWindowTimeline = reviewTl;
            }
        }

        var positions = new Dictionary<long, int>(timestamps.Length);
        for (int i = 0; i < timestamps.Length; i++)
            if (!positions.TryAdd(timestamps[i], i)) positions[timestamps[i]] = -1;

        var matched = new HistoryFrame?[timestamps.Length];
        foreach (var frame in frames)
        {
            if (frame == null || !positions.TryGetValue(frame.Summary.TimestampMs, out int i) || i < 0)
                continue;
            if (matched[i] == null) matched[i] = frame;
            else
            {
                matched[i] = null;
                positions[frame.Summary.TimestampMs] = -1; // ambiguous even if a third copy follows
            }
        }
        var result = new HistoryLeaders[timestamps.Length];
        for (int i = 0; i < timestamps.Length; i++)
            result[i] = HistoryLeaders.Project(timestamps[i], matched[i]);
        return result;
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
        lock (_netFocusLock)
        {
            _netFocus = null;
            Interlocked.Increment(ref _netFocusEpoch);
        }
        lock (_stateLock)
        {
            _pinnedReplayWindowFrames = null;
            _pinnedReplayTimeline = null;
            _pinnedReplayFrame = null;
            _reviewWindowFrames = null;
            _reviewWindowTimeline = null;
            _ownedSnapshotTree = null;
            _sensors.Memory.Retire();
            _gpuView.Apply(_gpuSampler, visible: false, paused: true);
        }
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
        bool hwLockTaken = false;
        try
        {
            Monitor.TryEnter(_hwSyncLock, 1500, ref hwLockTaken);
            if (hwLockTaken)
            {
                _cpuThermal.Dispose();
                _storageTemp.ClearCache();
            }
            else
            {
                Trace.TraceWarning("TelemetryEngine.Dispose: timed out waiting for _hwSyncLock (1500ms); skipping _cpuThermal/_storageTemp cleanup to avoid exit deadlock.");
            }
        }
        finally
        {
            if (hwLockTaken) Monitor.Exit(_hwSyncLock);
        }
        _pdh.Dispose();
        _ntReader.Dispose();
    }

    internal int CpuSlidingWindowCountForTest => _cpuTime.WindowCount;

    internal void InjectCpuThermalForTest(CpuThermalSnapshot snapshot)
    {
        _cachedCpuThermal = snapshot;
    }

    private CpuTelemetry InjectCpuThermal(CpuTelemetry cpu, CpuThermalSnapshot thermal)
    {
        if (!_hardwareViewActive || thermal.TempSource == "unavailable")
            return StripCpuTemperatures(cpu);

        return _thermalMap.Apply(cpu, thermal);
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

    private (ProcessEntry? Row, SelectionEnd? End) ResolveSelectedProcess(FullCapturedFrame frame, string? selectedKey)
    {
        var rows = frame.AllProcesses;
        if (rows.Count == 0) return default;

        uint pid;
        long ct = 0;
        if (!string.IsNullOrWhiteSpace(selectedKey))
        {
            var trimmed = selectedKey.AsSpan().Trim();
            int colon = trimmed.IndexOf(':');
            var pidPart = colon < 0 ? trimmed : trimmed[..colon];
            if (!uint.TryParse(pidPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid) || pid == 0)
                return default;
            if (colon >= 0)
                long.TryParse(trimmed[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out ct);
        }
        else
        {
            lock (_selectedProcLock)
            {
                if (!_selectedPid.HasValue) return default;
                pid = _selectedPid.Value;
                ct = _selectedCreateTime.GetValueOrDefault();
            }
        }

        // Read the raw scan once, before any filtering, limit or hover grace.
        // Legacy PID-only queries can supply a row but never an exit verdict.
        bool reused = false;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Pid != pid) continue;
            if (ct <= 0 || row.CreateTime == ct) return (HydrateSingleCpuHist(row), null);
            if (row.CreateTime <= 0) return default;
            reused = true;
        }

        // Incomplete scans have no start tick and are not published. A tray
        // trim can retain the previous tick but clears the rows (guard above).
        if (ct <= 0 || selectedKey == null || selectedKey != $"{pid}:{ct}") return default;
        lock (_selectedProcLock)
        {
            if (_selectedPid != pid || _selectedCreateTime != ct ||
                _selectionStartTicks <= 0 || frame.ProcessScanStartTicks <= _selectionStartTicks)
                return default;
        }
        return (null, new SelectionEnd(selectedKey, reused ? "PID_REUSED" : "PROCESS_NOT_FOUND"));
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
        double PrevCommitMb,
        bool HasRate,
        bool CanCompareCpu);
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
