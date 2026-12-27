using System.Diagnostics;
using System.Runtime.InteropServices;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

/// <summary>
/// Manages CoreSpec's own CPU placement (hard affinity to E-cores by default on hybrid CPUs,
/// CPU Sets fallback when E-cores span multiple processor groups, and zero affinity mutation
/// on non-hybrid / uniform CPUs), tier-aware priority/EcoQoS, and synchronized placement for
/// owned child processes (--nvml-worker and msedgewebview2.exe tree).
/// Lock order: _policyLock -> SystemTelemetryEngine._stateLock (strictly unidirectional).
/// </summary>
internal sealed class SelfSchedulerPolicy : IDisposable
{
    internal enum SelfAffinityMode
    {
        None = 0,
        HardAffinity = 1,
        CpuSetsFallback = 2
    }

    internal readonly record struct SelfAffinityPlan(
        SelfAffinityMode Mode,
        ushort Group,
        ulong HardMask,
        uint[] CpuSetIds)
    {
        internal bool IsSupported => Mode != SelfAffinityMode.None;
    }

    internal enum AffinityApplyStatus
    {
        Failed = 0,
        Applied = 1,
        NoOpTerminal = 2
    }

    internal readonly record struct AffinityApplyOutcome(
        AffinityApplyStatus Status,
        ulong EffectiveHardMask = 0,
        bool UsedCpuSetsFallback = false,
        bool HardUnlockFailed = false,
        int UnlockWin32Error = 0)
    {
        internal bool IsTerminal => Status != AffinityApplyStatus.Failed;
    }

    internal readonly record struct SelfSchedulerState(
        bool ApplyEfficiencyAffinity,
        uint PriorityClass,
        bool EcoQoS);

    internal const int MinHardAffinityECores = 4;
    internal const int MaxAffinityRetryAttempts = 3;

    private readonly object _policyLock = new();
    private readonly uint _hostPid = (uint)Environment.ProcessId;
    private readonly long _hostCreateTime;
    private readonly SelfAffinityPlan _plan;
    private readonly int _topologyTierCount;
    private readonly BoundedLogger? _logger;
    private readonly Dictionary<(uint Pid, long CreateTime), long> _appliedChildren = new();
    private readonly Dictionary<(uint Pid, long CreateTime), (int Attempts, long RecordedAtTicks)> _childFailureCounts = new();

    private SystemTelemetryEngine? _engine;
    private bool _preferEfficiencyCores;
    private bool? _lastAppliedAffinityMode;
    private int _selfFailureCount;
    private bool _selfAffinityTerminalFailed;
    private bool _hasPinnedInSession;
    private bool _loggedUnsupportedOrZeroIntersection;
    private bool _loggedPlanSummary;
    private long _browserEpoch;
    private CancellationTokenSource? _webViewPassCts;
    private uint _lastAppliedPriority;
    private bool? _lastAppliedEcoQoS;
    private bool _disposed;

    internal Action<uint, long, CancellationToken>? WebViewTreeDispatcherForTest { get; set; }

    internal SelfAffinityPlan Plan => _plan;
    internal bool HasEfficiencyCores => _plan.IsSupported;
    internal ulong EfficiencyHardAffinityMask => _plan.HardMask;
    internal uint[] EfficiencyCpuSetIds => _plan.CpuSetIds;

    internal SelfSchedulerPolicy(CpuTopology topology, bool preferEfficiencyCores, BoundedLogger? logger = null)
    {
        _preferEfficiencyCores = preferEfficiencyCores;
        _logger = logger;
        _topologyTierCount = CountEfficiencyTiers(topology);
        _plan = BuildAffinityPlan(topology);
        _hostCreateTime = CaptureCurrentProcessCreateTime();
    }

    private static int CountEfficiencyTiers(CpuTopology? topology)
    {
        if (topology == null || topology.Cores.Count == 0) return 0;
        var tiers = new HashSet<byte>();
        for (int i = 0; i < topology.Cores.Count; i++)
            tiers.Add(topology.Cores[i].EfficiencyClass);
        return tiers.Count;
    }

    private static long CaptureCurrentProcessCreateTime()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        try
        {
            return Kernel32Api.GetProcessTimes(Kernel32Api.GetCurrentProcess(), out var ct, out _, out _, out _)
                ? ct.ToInt64()
                : 0;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return 0;
        }
    }

    internal static SelfAffinityPlan BuildAffinityPlan(CpuTopology? topology)
    {
        var empty = new SelfAffinityPlan(SelfAffinityMode.None, 0, 0, Array.Empty<uint>());
        if (topology == null ||
            !topology.IsHeterogeneous ||
            topology.ECoreCount <= 0 ||
            topology.PCoreCount <= 0 ||
            topology.Cores.Count == 0)
        {
            return empty;
        }

        bool hasPCore = false;
        int pCoreCount = 0;
        var pLlcIndices = new HashSet<byte>();
        var tiers = new HashSet<byte>();
        var eCores = new List<CoreTopologyInfo>();
        for (int i = 0; i < topology.Cores.Count; i++)
        {
            var c = topology.Cores[i];
            tiers.Add(c.EfficiencyClass);
            if (c.Cluster == CoreClusterType.Performance)
            {
                hasPCore = true;
                pCoreCount++;
                pLlcIndices.Add(c.LastLevelCacheIndex);
            }
            else if (c.Cluster == CoreClusterType.Efficiency)
            {
                eCores.Add(c);
            }
        }

        if (!hasPCore || eCores.Count == 0) return empty;

        // On 3+ tier hybrid CPUs (e.g. Intel P+E+LP-E), exclude the lowest LP-E tier
        // and keep only regular E-cores so CoreSpec never locks itself onto a tiny island.
        byte minEClass = eCores[0].EfficiencyClass;
        byte maxEClass = eCores[0].EfficiencyClass;
        for (int i = 1; i < eCores.Count; i++)
        {
            byte ec = eCores[i].EfficiencyClass;
            if (ec < minEClass) minEClass = ec;
            if (ec > maxEClass) maxEClass = ec;
        }
        if (maxEClass > minEClass)
            eCores.RemoveAll(c => c.EfficiencyClass == minEClass);

        // Exclude cores marked Parked or RealTime in SYSTEM_CPU_SET_INFORMATION.AllFlags.
        // Always keep the unfiltered regular E-core list as a safe fallback if all were flagged.
        var unavailableIds = CpuTopologyDetector.GetUnavailableAffinityCpuSetIds(topology);
        if (unavailableIds.Count > 0)
        {
            var availableECores = new List<CoreTopologyInfo>(eCores.Count);
            for (int i = 0; i < eCores.Count; i++)
            {
                if (!unavailableIds.Contains(eCores[i].CpuSetId))
                    availableECores.Add(eCores[i]);
            }
            if (availableECores.Count > 0)
                eCores = availableECores;
        }

        eCores.Sort(static (a, b) => a.LogicalIndex.CompareTo(b.LogicalIndex));
        var cpuSetIds = new uint[eCores.Count];
        var seenIds = new HashSet<uint>(eCores.Count);
        var groups = new HashSet<ushort>();
        ulong hardMask = 0;
        bool singleGroupBitsValid = true;
        ushort firstGroup = eCores[0].Group;
        bool anyECoreSharesPLlc = false;

        for (int i = 0; i < eCores.Count; i++)
        {
            var c = eCores[i];
            // Unverified/degraded topologies (e.g. CpuSetId == 0) must never be guessed or partially applied.
            if (c.CpuSetId == 0 || !seenIds.Add(c.CpuSetId)) return empty;
            if (c.LogicalProcessorIndex is < 0 or >= 64) return empty;
            if (c.LogicalIndex != c.Group * 64 + c.LogicalProcessorIndex) return empty;

            if (pLlcIndices.Contains(c.LastLevelCacheIndex))
                anyECoreSharesPLlc = true;

            cpuSetIds[i] = c.CpuSetId;
            groups.Add(c.Group);
            if (c.Group == firstGroup)
            {
                ulong bit = 1UL << c.LogicalProcessorIndex;
                if ((hardMask & bit) != 0) singleGroupBitsValid = false;
                hardMask |= bit;
            }
        }

        // On 2-tier hybrid CPUs like Intel Lunar Lake (4P + 4 LP-E, no shared L3 on the LP-E island),
        // downgrade to soft CPU Sets instead of hard-locking onto an isolated L3-less island.
        bool isIsolatedFourCoreLpeIsland =
            tiers.Count == 2 &&
            pCoreCount >= 4 &&
            eCores.Count == 4 &&
            !anyECoreSharesPLlc;

        if (groups.Count == 1 && singleGroupBitsValid && hardMask != 0 &&
            eCores.Count >= MinHardAffinityECores && !isIsolatedFourCoreLpeIsland)
            return new SelfAffinityPlan(SelfAffinityMode.HardAffinity, firstGroup, hardMask, cpuSetIds);

        return new SelfAffinityPlan(SelfAffinityMode.CpuSetsFallback, 0, 0, cpuSetIds);
    }

    internal static uint[] ExtractEfficiencyCpuSetIds(CpuTopology? topology) =>
        BuildAffinityPlan(topology).CpuSetIds;

    internal static ulong ResolveEffectiveHardMask(ulong requestedMask, ulong systemMask) =>
        requestedMask & systemMask;

    internal static SelfSchedulerState DecideSelfState(
        bool hasEfficiencyCores,
        bool preferEfficiencyCores,
        bool interactive,
        bool probeActive)
    {
        bool useECores = hasEfficiencyCores && preferEfficiencyCores;
        if (interactive)
            return new SelfSchedulerState(useECores, NativeConstants.NORMAL_PRIORITY_CLASS, EcoQoS: false);
        return new SelfSchedulerState(useECores, NativeConstants.BELOW_NORMAL_PRIORITY_CLASS, EcoQoS: !probeActive);
    }

    internal void ApplyInitialSelfPolicy()
    {
        ulong? updatedMask = null;
        SystemTelemetryEngine? engine = null;
        lock (_policyLock)
        {
            if (_disposed) return;
            LogPlanSummaryLocked();
            if (!_plan.IsSupported && !_loggedUnsupportedOrZeroIntersection)
            {
                _loggedUnsupportedOrZeroIntersection = true;
                _logger?.Info("Scheduler",
                    "Uniform/non-hybrid CPU detected; skipping E-core hard affinity (keeping OS default affinity; Priority/EcoQoS still active).");
            }
            RefreshSelfLocked(out updatedMask);
            engine = _engine;
        }
        if (updatedMask.HasValue && _hostCreateTime > 0)
            engine?.UpdateCachedProcessAffinity(_hostPid, _hostCreateTime, updatedMask.Value);
    }

    internal void AttachEngine(SystemTelemetryEngine engine)
    {
        ulong? updatedMask = null;
        lock (_policyLock)
        {
            if (_disposed || ReferenceEquals(_engine, engine)) return;
            DetachEngineLocked();
            _engine = engine;
            engine.SchedulerActivityChanged += OnEngineActivityChanged;
            engine.ProcessScanCompleted += OnProcessScanCompleted;
            engine.OwnedWebViewBrowserPidChanged += OnWebViewBrowserChanged;
            LogPlanSummaryLocked();
            if (!_plan.IsSupported && !_loggedUnsupportedOrZeroIntersection)
            {
                _loggedUnsupportedOrZeroIntersection = true;
                _logger?.Info("Scheduler",
                    "Uniform/non-hybrid CPU detected; skipping E-core hard affinity (keeping OS default affinity; Priority/EcoQoS still active).");
            }
            RefreshSelfLocked(out updatedMask);
        }
        if (updatedMask.HasValue && _hostCreateTime > 0)
            engine.UpdateCachedProcessAffinity(_hostPid, _hostCreateTime, updatedMask.Value);
    }

    private void LogPlanSummaryLocked()
    {
        if (_loggedPlanSummary) return;
        _loggedPlanSummary = true;
        string webViewMode = _plan.IsSupported ? _plan.Mode.ToString() : "Default";
        _logger?.Info("Scheduler",
            $"Topology tiers={_topologyTierCount} eCores={_plan.CpuSetIds.Length} hostMode={_plan.Mode} webViewMode={webViewMode} group={_plan.Group} mask=0x{_plan.HardMask:X} preferECores={_preferEfficiencyCores}");
    }

    internal void SetPreferEfficiencyCores(bool enabled)
    {
        IReadOnlyList<ProcessEntry>? snapshot = null;
        SystemTelemetryEngine? engine = null;
        ulong? updatedSelfMask = null;
        uint browserPid = 0;
        long browserEpoch = 0;
        CancellationToken webViewCt = default;
        bool dispatchWebView = false;
        lock (_policyLock)
        {
            if (_disposed) return;
            if (_preferEfficiencyCores == enabled) return;
            if (_preferEfficiencyCores && !enabled) _hasPinnedInSession = true;
            _preferEfficiencyCores = enabled;
            _appliedChildren.Clear();
            _childFailureCounts.Clear();
            _selfFailureCount = 0;
            _selfAffinityTerminalFailed = false;
            RefreshSelfLocked(out updatedSelfMask);
            engine = _engine;
            snapshot = engine?.GetLatestRawFrame()?.AllProcesses;
            browserPid = engine?.OwnedWebViewBrowserPid ?? 0;
            if (browserPid != 0 && HasEfficiencyCores)
            {
                browserEpoch = ++_browserEpoch;
                webViewCt = ResetWebViewPassCtsLocked();
                dispatchWebView = true;
            }
            else
            {
                CancelAndDisposeWebViewPassCtsLocked();
            }
        }
        if (updatedSelfMask.HasValue && _hostCreateTime > 0)
            engine?.UpdateCachedProcessAffinity(_hostPid, _hostCreateTime, updatedSelfMask.Value);
        if (snapshot is { Count: > 0 })
            ApplyToOwnedEntries(snapshot, scanStartTicks: 0);
        if (dispatchWebView)
            DispatchWebViewTree(browserPid, browserEpoch, webViewCt);
    }

    internal uint[]? GetActiveChildCpuSetIds()
    {
        lock (_policyLock)
        {
            return HasEfficiencyCores && _preferEfficiencyCores ? _plan.CpuSetIds : null;
        }
    }

    internal void ApplyToNewChildHandle(IntPtr childHandle)
    {
        if (childHandle == IntPtr.Zero || !OperatingSystem.IsWindows()) return;
        bool pin;
        bool onlyUnlockIfMatches;
        lock (_policyLock)
        {
            if (_disposed || !_plan.IsSupported) return;
            pin = _preferEfficiencyCores;
            onlyUnlockIfMatches = !pin && !_hasPinnedInSession;
        }
        var outcome = ApplyAffinityToHandle(childHandle, _plan, pin, onlyUnlockIfMatches);
        lock (_policyLock)
        {
            if (_disposed) return;
            if (pin && (outcome.Status == AffinityApplyStatus.Applied || outcome.EffectiveHardMask != 0))
                _hasPinnedInSession = true;
        }
        if (!outcome.IsTerminal)
            _logger?.Warn("Scheduler", $"New child handle affinity apply failed (pin={pin}).");
    }

    internal static bool ApplyCpuSetsToHandle(IntPtr processHandle, uint[]? cpuSetIds)
    {
        if (processHandle == IntPtr.Zero || !OperatingSystem.IsWindows()) return false;
        try
        {
            return cpuSetIds is { Length: > 0 }
                ? Kernel32Api.SetProcessDefaultCpuSets(processHandle, cpuSetIds, (uint)cpuSetIds.Length)
                : Kernel32Api.SetProcessDefaultCpuSets(processHandle, null, 0);
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    internal static AffinityApplyOutcome ApplyAffinityToHandle(
        IntPtr processHandle,
        SelfAffinityPlan plan,
        bool pinToECores,
        bool onlyUnlockIfMatchesECoreMask = false)
    {
        if (processHandle == IntPtr.Zero || !OperatingSystem.IsWindows() || !plan.IsSupported)
            return new AffinityApplyOutcome(AffinityApplyStatus.NoOpTerminal);

        if (pinToECores)
        {
            if (plan.Mode == SelfAffinityMode.HardAffinity)
            {
                if (TryGetSingleGroupAffinity(processHandle, out ushort group) && group == plan.Group)
                {
                    if (!Kernel32Api.GetProcessAffinityMask(processHandle, out nuint currentMask, out nuint sysMask) ||
                        sysMask == 0)
                        return new AffinityApplyOutcome(AffinityApplyStatus.Failed);

                    ulong effectiveMask = ResolveEffectiveHardMask(plan.HardMask, (ulong)sysMask);
                    if (effectiveMask == 0)
                        return new AffinityApplyOutcome(AffinityApplyStatus.NoOpTerminal);

                    // Best-effort clear any legacy soft CPU Sets so hard affinity owns placement cleanly.
                    ApplyCpuSetsToHandle(processHandle, null);

                    if ((ulong)currentMask == effectiveMask)
                        return new AffinityApplyOutcome(AffinityApplyStatus.NoOpTerminal, EffectiveHardMask: effectiveMask);

                    if (!Kernel32Api.SetProcessAffinityMask(processHandle, (nuint)effectiveMask))
                        return new AffinityApplyOutcome(AffinityApplyStatus.Failed);

                    if (!Kernel32Api.GetProcessAffinityMask(processHandle, out nuint actualMask, out _) ||
                        (ulong)actualMask != effectiveMask)
                        return new AffinityApplyOutcome(AffinityApplyStatus.Failed);

                    return new AffinityApplyOutcome(AffinityApplyStatus.Applied, EffectiveHardMask: (ulong)actualMask);
                }

                // Multi-group process or process currently scheduled on another processor group.
                if (plan.CpuSetIds.Length > 0)
                {
                    return ApplyCpuSetsToHandle(processHandle, plan.CpuSetIds)
                        ? new AffinityApplyOutcome(AffinityApplyStatus.Applied, UsedCpuSetsFallback: true)
                        : new AffinityApplyOutcome(AffinityApplyStatus.Failed);
                }
                return new AffinityApplyOutcome(AffinityApplyStatus.NoOpTerminal);
            }

            // CpuSetsFallback mode (E-cores span multiple processor groups).
            return ApplyCpuSetsToHandle(processHandle, plan.CpuSetIds)
                ? new AffinityApplyOutcome(AffinityApplyStatus.Applied, UsedCpuSetsFallback: true)
                : new AffinityApplyOutcome(AffinityApplyStatus.Failed);
        }

        // pinToECores == false: unlock
        bool clearedSets = ApplyCpuSetsToHandle(processHandle, null);
        if (plan.Mode == SelfAffinityMode.HardAffinity)
        {
            if (TryGetSingleGroupAffinity(processHandle, out ushort group) && group == plan.Group &&
                Kernel32Api.GetProcessAffinityMask(processHandle, out nuint currentMask, out nuint sysMask) &&
                sysMask != 0)
            {
                ulong eMaskInSys = ResolveEffectiveHardMask(plan.HardMask, (ulong)sysMask);
                if (onlyUnlockIfMatchesECoreMask &&
                    (eMaskInSys == 0 || (ulong)currentMask != eMaskInSys))
                {
                    // Preserve user-specified custom mask (e.g. `start /affinity 0xF`).
                    return new AffinityApplyOutcome(AffinityApplyStatus.NoOpTerminal);
                }

                if ((ulong)currentMask == (ulong)sysMask)
                    return new AffinityApplyOutcome(AffinityApplyStatus.NoOpTerminal, EffectiveHardMask: (ulong)sysMask);

                if (!Kernel32Api.SetProcessAffinityMask(processHandle, sysMask))
                    return new AffinityApplyOutcome(AffinityApplyStatus.Failed);

                bool readbackOk = Kernel32Api.GetProcessAffinityMask(processHandle, out nuint actualMask, out _);
                return new AffinityApplyOutcome(
                    AffinityApplyStatus.Applied,
                    EffectiveHardMask: readbackOk ? (ulong)actualMask : (ulong)sysMask);
            }

            return new AffinityApplyOutcome(
                clearedSets ? AffinityApplyStatus.Applied : AffinityApplyStatus.NoOpTerminal,
                UsedCpuSetsFallback: clearedSets);
        }

        return new AffinityApplyOutcome(
            clearedSets ? AffinityApplyStatus.Applied : AffinityApplyStatus.NoOpTerminal,
            UsedCpuSetsFallback: clearedSets);
    }

    private static bool TryGetSingleGroupAffinity(IntPtr processHandle, out ushort group)
    {
        group = 0;
        ushort groupCount = 16;
        ushort[] groups = new ushort[16];
        if (!Kernel32Api.GetProcessGroupAffinity(processHandle, ref groupCount, groups) || groupCount != 1)
            return false;
        group = groups[0];
        return true;
    }

    private void OnEngineActivityChanged()
    {
        ulong? updatedSelfMask = null;
        SystemTelemetryEngine? engine = null;
        lock (_policyLock)
        {
            if (_disposed) return;
            RefreshSelfLocked(out updatedSelfMask);
            engine = _engine;
        }
        if (updatedSelfMask.HasValue && _hostCreateTime > 0)
            engine?.UpdateCachedProcessAffinity(_hostPid, _hostCreateTime, updatedSelfMask.Value);
    }

    private void RefreshSelfLocked(out ulong? updatedSelfMask)
    {
        updatedSelfMask = null;
        var (interactive, probeActive) = _engine?.GetSchedulerActivityState() ?? (false, false);
        var target = DecideSelfState(HasEfficiencyCores, _preferEfficiencyCores, interactive, probeActive);

        if (!OperatingSystem.IsWindows()) return;

        IntPtr self = Kernel32Api.GetCurrentProcess();
        if (HasEfficiencyCores && !_selfAffinityTerminalFailed && _lastAppliedAffinityMode != target.ApplyEfficiencyAffinity)
        {
            bool onlyUnlockIfMatches = !target.ApplyEfficiencyAffinity && !_hasPinnedInSession;
            var outcome = ApplyAffinityToHandle(self, _plan, target.ApplyEfficiencyAffinity, onlyUnlockIfMatches);
            if (outcome.IsTerminal)
            {
                _selfFailureCount = 0;
                _selfAffinityTerminalFailed = false;
                _lastAppliedAffinityMode = target.ApplyEfficiencyAffinity;
                if (target.ApplyEfficiencyAffinity &&
                    (outcome.Status == AffinityApplyStatus.Applied || outcome.EffectiveHardMask != 0))
                {
                    _hasPinnedInSession = true;
                }
                if (outcome.IsTerminal && outcome.EffectiveHardMask != 0)
                    updatedSelfMask = outcome.EffectiveHardMask;

                if (target.ApplyEfficiencyAffinity)
                {
                    if (outcome.UsedCpuSetsFallback)
                        _logger?.Info("Scheduler", $"Self CPU Sets pinned to {_plan.CpuSetIds.Length} E-cores (multi-group fallback).");
                    else if (outcome.EffectiveHardMask != 0)
                        _logger?.Info("Scheduler", $"Self hard affinity pinned to E-core mask 0x{outcome.EffectiveHardMask:X} (group {_plan.Group}).");
                    else if (!_loggedUnsupportedOrZeroIntersection)
                    {
                        _loggedUnsupportedOrZeroIntersection = true;
                        _logger?.Warn("Scheduler", "Self E-core mask has zero intersection with system affinity mask; skipping affinity mutation.");
                    }
                }
                else if (outcome.Status == AffinityApplyStatus.Applied)
                {
                    _logger?.Info("Scheduler", outcome.UsedCpuSetsFallback
                        ? "Self E-core CPU Sets cleared (all cores allowed)."
                        : $"Self hard affinity restored to 0x{outcome.EffectiveHardMask:X} (all available cores).");
                }
            }
            else
            {
                _selfFailureCount++;
                if (_selfFailureCount == 1)
                {
                    _logger?.Warn("Scheduler",
                        $"Self affinity apply attempt {_selfFailureCount}/{MaxAffinityRetryAttempts} failed (targetPreferECores={target.ApplyEfficiencyAffinity}).");
                }
                if (_selfFailureCount >= MaxAffinityRetryAttempts)
                {
                    _selfAffinityTerminalFailed = true;
                    _lastAppliedAffinityMode = target.ApplyEfficiencyAffinity;
                    _logger?.Warn("Scheduler",
                        $"Giving up on self affinity mutation after {_selfFailureCount} attempts (targetPreferECores={target.ApplyEfficiencyAffinity}).");
                }
            }
        }

        if (_lastAppliedPriority != target.PriorityClass)
        {
            if (Kernel32Api.SetPriorityClass(self, target.PriorityClass))
                _lastAppliedPriority = target.PriorityClass;
        }

        if (_lastAppliedEcoQoS != target.EcoQoS)
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = NativeConstants.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = NativeConstants.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = target.EcoQoS ? NativeConstants.PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u
            };
            try
            {
                if (Kernel32Api.SetProcessInformation(self, NativeConstants.ProcessPowerThrottling, ref state,
                        (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>()))
                {
                    _lastAppliedEcoQoS = target.EcoQoS;
                }
            }
            catch (EntryPointNotFoundException)
            {
                _lastAppliedEcoQoS = target.EcoQoS;
            }
        }
    }

    private IntPtr OpenChildForAffinity(uint pid)
    {
        if (_plan.Mode == SelfAffinityMode.CpuSetsFallback)
        {
            return Kernel32Api.OpenProcess(
                NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION | NativeConstants.PROCESS_SET_LIMITED_INFORMATION,
                false,
                pid);
        }

        IntPtr hProc = Kernel32Api.OpenProcess(
            NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION |
            NativeConstants.PROCESS_SET_INFORMATION |
            NativeConstants.PROCESS_SET_LIMITED_INFORMATION,
            false,
            pid);
        if (hProc != IntPtr.Zero) return hProc;

        return Kernel32Api.OpenProcess(
            NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION | NativeConstants.PROCESS_SET_INFORMATION,
            false,
            pid);
    }

    private static unsafe bool IsProcessImageNamed(IntPtr hProc, string expectedFileName)
    {
        if (hProc == IntPtr.Zero || !OperatingSystem.IsWindows()) return false;
        char* buf = stackalloc char[1024];
        uint len = 1024;
        if (!Kernel32Api.QueryFullProcessImageNameW(hProc, 0, buf, ref len) || len == 0)
            return false;
        ReadOnlySpan<char> fullPath = new(buf, (int)len);
        int sep = fullPath.LastIndexOfAny('\\', '/');
        ReadOnlySpan<char> fileName = sep >= 0 ? fullPath[(sep + 1)..] : fullPath;
        return fileName.Equals(expectedFileName.AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    private CancellationToken ResetWebViewPassCtsLocked()
    {
        CancelAndDisposeWebViewPassCtsLocked();
        _webViewPassCts = new CancellationTokenSource();
        return _webViewPassCts.Token;
    }

    private void CancelAndDisposeWebViewPassCtsLocked()
    {
        var prev = _webViewPassCts;
        _webViewPassCts = null;
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
    }

    private void DispatchWebViewTree(uint browserPid, long epoch, CancellationToken ct)
    {
        var testDispatcher = WebViewTreeDispatcherForTest;
        if (testDispatcher != null)
        {
            testDispatcher(browserPid, epoch, ct);
            return;
        }
        if (!OperatingSystem.IsWindows()) return;
        // Run off the STA UI thread so OpenProcess / affinity calls never stall UI messages.
        _ = Task.Run(() => ApplyWebViewTreeAsync(browserPid, epoch, ct));
    }

    private void OnWebViewBrowserChanged(uint browserPid)
    {
        long epoch;
        CancellationToken ct;
        lock (_policyLock)
        {
            epoch = ++_browserEpoch;
            if (_disposed) return;
            _appliedChildren.Clear();
            _childFailureCounts.Clear();
            if (browserPid == 0 || !HasEfficiencyCores)
            {
                CancelAndDisposeWebViewPassCtsLocked();
                return;
            }
            ct = ResetWebViewPassCtsLocked();
        }

        DispatchWebViewTree(browserPid, epoch, ct);
    }

    internal bool RecordChildOutcomeLocked(uint pid, long createTime, bool isNvmlWorker, AffinityApplyOutcome outcome, long? recordedAtTicks = null)
    {
        var key = (pid, createTime);
        long stamp = recordedAtTicks ?? Stopwatch.GetTimestamp();
        if (outcome.IsTerminal)
        {
            _childFailureCounts.Remove(key);
            _appliedChildren[key] = stamp;
            return true;
        }

        int attempts = (_childFailureCounts.TryGetValue(key, out var prev) ? prev.Attempts : 0) + 1;
        _childFailureCounts[key] = (attempts, stamp);
        string role = isNvmlWorker ? "nvml-worker" : "child/WebView2";
        string reason = outcome.HardUnlockFailed
            ? $"hard-affinity unlock failed (win32={outcome.UnlockWin32Error}, setsApplied={outcome.UsedCpuSetsFallback})"
            : "affinity apply failed";

        if (attempts >= MaxAffinityRetryAttempts)
        {
            _appliedChildren[key] = stamp;
            _childFailureCounts.Remove(key);
            _logger?.Warn("Scheduler",
                $"Giving up on {role} pid={pid} ct={createTime} after {attempts} attempts: {reason}.");
            return true;
        }

        if (attempts == 1)
        {
            _logger?.Warn("Scheduler",
                $"Attempt {attempts}/{MaxAffinityRetryAttempts} for {role} pid={pid} ct={createTime}: {reason}.");
        }
        return false;
    }

    internal bool RecordChildOutcomeForTest(uint pid, long createTime, bool isNvmlWorker, AffinityApplyOutcome outcome, long? recordedAtTicks = null)
    {
        lock (_policyLock)
        {
            return RecordChildOutcomeLocked(pid, createTime, isNvmlWorker, outcome, recordedAtTicks);
        }
    }

    internal bool IsChildAppliedForTest(uint pid, long createTime)
    {
        lock (_policyLock)
            return _appliedChildren.ContainsKey((pid, createTime));
    }

    internal int GetChildFailureCountForTest(uint pid, long createTime)
    {
        lock (_policyLock)
            return _childFailureCounts.TryGetValue((pid, createTime), out var state) ? state.Attempts : 0;
    }

    internal void PruneOwnedEntriesForTest(IReadOnlyList<ProcessEntry> entries, long scanStartTicks)
    {
        lock (_policyLock)
            PruneStaleChildrenLocked(entries, scanStartTicks);
    }

    private bool ApplyToVerifiedChildHandle(
        IntPtr hProc,
        uint pid,
        long createTime,
        bool isNvmlWorker,
        long? requiredBrowserEpoch,
        out ulong? updatedMask,
        out SystemTelemetryEngine? engine)
    {
        updatedMask = null;
        engine = null;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            bool pin;
            bool onlyUnlockIfMatches;
            lock (_policyLock)
            {
                if (_disposed || !HasEfficiencyCores) return false;
                if (requiredBrowserEpoch.HasValue && _browserEpoch != requiredBrowserEpoch.Value) return false;
                pin = _preferEfficiencyCores;
                onlyUnlockIfMatches = !pin && !_hasPinnedInSession;
            }

            // Never hold _policyLock across cross-process Win32 affinity syscalls.
            // Both --nvml-worker and owned msedgewebview2.exe tree follow the unified host affinity plan
            // (HardAffinity on healthy >=4 single-group E-cores, CpuSetsFallback otherwise).
            var outcome = ApplyAffinityToHandle(hProc, _plan, pin, onlyUnlockIfMatches);

            lock (_policyLock)
            {
                if (_disposed || !HasEfficiencyCores) return false;
                if (requiredBrowserEpoch.HasValue && _browserEpoch != requiredBrowserEpoch.Value) return false;
                if (_preferEfficiencyCores != pin)
                {
                    // Preference flipped while syscall was in flight; re-apply once with updated state.
                    continue;
                }

                RecordChildOutcomeLocked(pid, createTime, isNvmlWorker, outcome);
                if (pin && (outcome.Status == AffinityApplyStatus.Applied || outcome.EffectiveHardMask != 0))
                    _hasPinnedInSession = true;
                if (outcome.IsTerminal && outcome.EffectiveHardMask != 0)
                {
                    updatedMask = outcome.EffectiveHardMask;
                    engine = _engine;
                }
                return true;
            }
        }

        return true;
    }

    private async Task ApplyWebViewTreeAsync(uint browserPid, long epoch, CancellationToken ct)
    {
        try
        {
            if (ct.IsCancellationRequested) return;
            lock (_policyLock)
            {
                if (_disposed || epoch != _browserEpoch || !HasEfficiencyCores) return;
            }

            IntPtr hProc = OpenChildForAffinity(browserPid);
            if (hProc == IntPtr.Zero) return;
            ulong? updatedMask = null;
            long browserCt = 0;
            SystemTelemetryEngine? engine = null;
            try
            {
                if (!Kernel32Api.GetProcessTimes(hProc, out var ctTime, out _, out _, out _) || ctTime.ToInt64() <= 0)
                    return;
                if (!IsProcessImageNamed(hProc, "msedgewebview2.exe"))
                    return;
                browserCt = ctTime.ToInt64();
                if (!ApplyToVerifiedChildHandle(hProc, browserPid, browserCt, isNvmlWorker: false, epoch, out updatedMask, out engine))
                    return;
            }
            finally { Kernel32Api.CloseHandle(hProc); }

            if (updatedMask.HasValue && browserCt > 0)
                engine?.UpdateCachedProcessAffinity(browserPid, browserCt, updatedMask.Value);

            using var reader = new NtSystemSnapshotReader();
            ApplyWebViewDescendantsPass(reader, browserPid, browserCt, epoch);
            await Task.Delay(350, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;
            ApplyWebViewDescendantsPass(reader, browserPid, browserCt, epoch);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger?.Warn("Scheduler", $"WebView2 affinity pass failed: {ex.GetType().Name}");
        }
    }

    private void ApplyWebViewDescendantsPass(NtSystemSnapshotReader reader, uint browserPid, long browserCt, long epoch)
    {
        SystemTelemetryEngine? engine;
        lock (_policyLock)
        {
            if (_disposed || epoch != _browserEpoch || !HasEfficiencyCores) return;
            engine = _engine;
        }

        List<(uint Pid, long CreateTime)>? pending = null;
        try
        {
            var raw = new List<RawProcessRecord>(256);
            reader.ReadAllProcesses(raw, out bool isComplete);
            if (!isComplete || raw.Count == 0) return;

            var firstChild = new Dictionary<uint, int>(raw.Count);
            var nextSibling = new int[raw.Count];
            long actualRootCt = 0;
            for (int i = 0; i < raw.Count; i++)
            {
                var item = raw[i];
                if (item.Pid == browserPid) actualRootCt = item.CreateTime;
                nextSibling[i] = firstChild.GetValueOrDefault(item.ParentPid, -1);
                firstChild[item.ParentPid] = i;
            }
            if (actualRootCt != browserCt) return;

            var nvmlWorker = engine?.NvmlWorker;
            var visited = new HashSet<uint> { _hostPid, browserPid };
            var stack = new Stack<(uint Pid, long CreateTime)>();
            stack.Push((browserPid, browserCt));

            lock (_policyLock)
            {
                if (_disposed || epoch != _browserEpoch || !HasEfficiencyCores) return;
                while (stack.TryPop(out var root))
                {
                    for (int i = firstChild.GetValueOrDefault(root.Pid, -1); i >= 0; i = nextSibling[i])
                    {
                        var child = raw[i];
                        if (child.Pid == 0 || child.CreateTime < root.CreateTime) continue;
                        if (!visited.Add(child.Pid)) continue;
                        if (nvmlWorker.HasValue && nvmlWorker.Value.Matches(child.Pid, child.CreateTime)) continue;
                        stack.Push((child.Pid, child.CreateTime));
                        if (_appliedChildren.ContainsKey((child.Pid, child.CreateTime))) continue;
                        (pending ??= new List<(uint, long)>()).Add((child.Pid, child.CreateTime));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.Warn("Scheduler", $"WebView2 descendant snapshot failed: {ex.GetType().Name}");
            return;
        }

        if (pending == null) return;
        List<(uint Pid, long CreateTime, ulong Mask)>? cacheUpdates = null;
        foreach (var (pid, expectedCt) in pending)
        {
            IntPtr hProc = OpenChildForAffinity(pid);
            if (hProc == IntPtr.Zero) continue;
            try
            {
                if (!Kernel32Api.GetProcessTimes(hProc, out var actualCt, out _, out _, out _) ||
                    actualCt.ToInt64() != expectedCt)
                    continue;
                if (!ApplyToVerifiedChildHandle(hProc, pid, expectedCt, isNvmlWorker: false, epoch, out ulong? updatedMask, out var updatedEngine))
                    break;
                if (updatedMask.HasValue)
                {
                    engine ??= updatedEngine;
                    (cacheUpdates ??= new List<(uint, long, ulong)>()).Add((pid, expectedCt, updatedMask.Value));
                }
            }
            finally { Kernel32Api.CloseHandle(hProc); }
        }

        if (cacheUpdates != null && engine != null)
        {
            for (int i = 0; i < cacheUpdates.Count; i++)
            {
                var (pid, ct, mask) = cacheUpdates[i];
                engine.UpdateCachedProcessAffinity(pid, ct, mask);
            }
        }
    }

    private void OnProcessScanCompleted(IReadOnlyList<ProcessEntry> entries, long scanStartTicks) =>
        ApplyToOwnedEntries(entries, scanStartTicks);

    private void PruneStaleChildrenLocked(IReadOnlyList<ProcessEntry> entries, long scanStartTicks)
    {
        if (scanStartTicks <= 0 || (_appliedChildren.Count == 0 && _childFailureCounts.Count == 0))
            return;

        var alive = new HashSet<(uint, long)>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e.IsSelfOrOwned && e.Pid != _hostPid && e.CreateTime > 0)
                alive.Add((e.Pid, e.CreateTime));
        }

        if (_appliedChildren.Count > 0)
        {
            List<(uint, long)>? staleApplied = null;
            foreach (var kv in _appliedChildren)
            {
                if (!alive.Contains(kv.Key) && kv.Value < scanStartTicks)
                    (staleApplied ??= new List<(uint, long)>()).Add(kv.Key);
            }
            if (staleApplied != null)
            {
                for (int i = 0; i < staleApplied.Count; i++)
                    _appliedChildren.Remove(staleApplied[i]);
            }
        }

        if (_childFailureCounts.Count > 0)
        {
            List<(uint, long)>? staleFailures = null;
            foreach (var kv in _childFailureCounts)
            {
                if (!alive.Contains(kv.Key) && kv.Value.RecordedAtTicks < scanStartTicks)
                    (staleFailures ??= new List<(uint, long)>()).Add(kv.Key);
            }
            if (staleFailures != null)
            {
                for (int i = 0; i < staleFailures.Count; i++)
                    _childFailureCounts.Remove(staleFailures[i]);
            }
        }
    }

    private void ApplyToOwnedEntries(IReadOnlyList<ProcessEntry> entries, long scanStartTicks)
    {
        if (!OperatingSystem.IsWindows()) return;
        List<(uint Pid, long CreateTime, bool IsNvmlWorker)>? pending = null;
        SystemTelemetryEngine? engine = null;
        lock (_policyLock)
        {
            if (_disposed || !HasEfficiencyCores) return;
            engine = _engine;
            var nvmlWorker = engine?.NvmlWorker;

            PruneStaleChildrenLocked(entries, scanStartTicks);

            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (!e.IsSelfOrOwned || e.Pid == _hostPid || e.CreateTime <= 0) continue;
                var key = (e.Pid, e.CreateTime);
                if (_appliedChildren.ContainsKey(key)) continue;
                bool isWorker = nvmlWorker.HasValue && nvmlWorker.Value.Matches(e.Pid, e.CreateTime);
                (pending ??= new List<(uint, long, bool)>()).Add((e.Pid, e.CreateTime, isWorker));
            }
        }

        if (pending == null) return;
        List<(uint Pid, long CreateTime, ulong Mask)>? cacheUpdates = null;

        foreach (var (pid, expectedCt, isWorker) in pending)
        {
            IntPtr hProc = OpenChildForAffinity(pid);
            if (hProc == IntPtr.Zero) continue;
            try
            {
                // Verify exact process lifetime before mutating affinity (zero PID-reuse TOCTOU).
                if (!Kernel32Api.GetProcessTimes(hProc, out var actualCt, out _, out _, out _) ||
                    actualCt.ToInt64() != expectedCt)
                    continue;
                if (!ApplyToVerifiedChildHandle(hProc, pid, expectedCt, isWorker, requiredBrowserEpoch: null, out ulong? updatedMask, out var updatedEngine))
                    break;
                if (updatedMask.HasValue)
                {
                    engine ??= updatedEngine;
                    (cacheUpdates ??= new List<(uint, long, ulong)>()).Add((pid, expectedCt, updatedMask.Value));
                }
            }
            finally { Kernel32Api.CloseHandle(hProc); }
        }

        if (cacheUpdates != null && engine != null)
        {
            for (int i = 0; i < cacheUpdates.Count; i++)
            {
                var (pid, ct, mask) = cacheUpdates[i];
                engine.UpdateCachedProcessAffinity(pid, ct, mask);
            }
        }
    }

    private void DetachEngineLocked()
    {
        if (_engine == null) return;
        _engine.SchedulerActivityChanged -= OnEngineActivityChanged;
        _engine.ProcessScanCompleted -= OnProcessScanCompleted;
        _engine.OwnedWebViewBrowserPidChanged -= OnWebViewBrowserChanged;
        _engine = null;
    }

    public void Dispose()
    {
        lock (_policyLock)
        {
            if (_disposed) return;
            _disposed = true;
            CancelAndDisposeWebViewPassCtsLocked();
            DetachEngineLocked();
            _appliedChildren.Clear();
            _childFailureCounts.Clear();
        }
    }
}
