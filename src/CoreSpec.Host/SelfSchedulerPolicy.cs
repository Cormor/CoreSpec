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
        bool UsedCpuSetsFallback = false)
    {
        internal bool IsTerminal => Status != AffinityApplyStatus.Failed;
    }

    internal readonly record struct SelfSchedulerState(
        bool ApplyEfficiencyAffinity,
        uint PriorityClass,
        bool EcoQoS);

    private readonly object _policyLock = new();
    private readonly uint _hostPid = (uint)Environment.ProcessId;
    private readonly long _hostCreateTime;
    private readonly SelfAffinityPlan _plan;
    private readonly BoundedLogger? _logger;
    private readonly HashSet<(uint Pid, long CreateTime)> _appliedChildren = new();

    private SystemTelemetryEngine? _engine;
    private bool _preferEfficiencyCores;
    private bool? _lastAppliedAffinityMode;
    private bool _hasPinnedInSession;
    private bool _loggedUnsupportedOrZeroIntersection;
    private uint _lastAppliedPriority;
    private bool? _lastAppliedEcoQoS;
    private bool _disposed;

    internal SelfAffinityPlan Plan => _plan;
    internal bool HasEfficiencyCores => _plan.IsSupported;
    internal ulong EfficiencyHardAffinityMask => _plan.HardMask;
    internal uint[] EfficiencyCpuSetIds => _plan.CpuSetIds;

    internal SelfSchedulerPolicy(CpuTopology topology, bool preferEfficiencyCores, BoundedLogger? logger = null)
    {
        _preferEfficiencyCores = preferEfficiencyCores;
        _logger = logger;
        _plan = BuildAffinityPlan(topology);
        _hostCreateTime = CaptureCurrentProcessCreateTime();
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
        var eCores = new List<CoreTopologyInfo>();
        for (int i = 0; i < topology.Cores.Count; i++)
        {
            var c = topology.Cores[i];
            if (c.Cluster == CoreClusterType.Performance) hasPCore = true;
            else if (c.Cluster == CoreClusterType.Efficiency) eCores.Add(c);
        }

        if (!hasPCore || eCores.Count == 0) return empty;

        eCores.Sort(static (a, b) => a.LogicalIndex.CompareTo(b.LogicalIndex));
        var cpuSetIds = new uint[eCores.Count];
        var seenIds = new HashSet<uint>(eCores.Count);
        var groups = new HashSet<ushort>();
        ulong hardMask = 0;
        bool singleGroupBitsValid = true;
        ushort firstGroup = eCores[0].Group;

        for (int i = 0; i < eCores.Count; i++)
        {
            var c = eCores[i];
            // Unverified/degraded topologies (e.g. CpuSetId == 0) must never be guessed or partially applied.
            if (c.CpuSetId == 0 || !seenIds.Add(c.CpuSetId)) return empty;
            if (c.LogicalProcessorIndex is < 0 or >= 64) return empty;
            if (c.LogicalIndex != c.Group * 64 + c.LogicalProcessorIndex) return empty;

            cpuSetIds[i] = c.CpuSetId;
            groups.Add(c.Group);
            if (c.Group == firstGroup)
            {
                ulong bit = 1UL << c.LogicalProcessorIndex;
                if ((hardMask & bit) != 0) singleGroupBitsValid = false;
                hardMask |= bit;
            }
        }

        if (groups.Count == 1 && singleGroupBitsValid && hardMask != 0)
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

    internal void SetPreferEfficiencyCores(bool enabled)
    {
        IReadOnlyList<ProcessEntry>? snapshot = null;
        SystemTelemetryEngine? engine = null;
        ulong? updatedSelfMask = null;
        lock (_policyLock)
        {
            if (_disposed) return;
            if (_preferEfficiencyCores == enabled) return;
            if (_preferEfficiencyCores && !enabled) _hasPinnedInSession = true;
            _preferEfficiencyCores = enabled;
            _appliedChildren.Clear();
            RefreshSelfLocked(out updatedSelfMask);
            engine = _engine;
            snapshot = engine?.GetLatestRawFrame()?.AllProcesses;
        }
        if (updatedSelfMask.HasValue && _hostCreateTime > 0)
            engine?.UpdateCachedProcessAffinity(_hostPid, _hostCreateTime, updatedSelfMask.Value);
        if (snapshot is { Count: > 0 })
            ApplyToOwnedEntries(snapshot);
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
        lock (_policyLock)
        {
            if (_disposed || !_plan.IsSupported) return;
            bool pin = _preferEfficiencyCores;
            bool onlyUnlockIfMatches = !pin && !_hasPinnedInSession;
            var outcome = ApplyAffinityToHandle(childHandle, _plan, pin, onlyUnlockIfMatches);
            if (pin && (outcome.Status == AffinityApplyStatus.Applied || outcome.EffectiveHardMask != 0))
                _hasPinnedInSession = true;
        }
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
        if (HasEfficiencyCores && _lastAppliedAffinityMode != target.ApplyEfficiencyAffinity)
        {
            bool onlyUnlockIfMatches = !target.ApplyEfficiencyAffinity && !_hasPinnedInSession;
            var outcome = ApplyAffinityToHandle(self, _plan, target.ApplyEfficiencyAffinity, onlyUnlockIfMatches);
            if (outcome.IsTerminal)
            {
                _lastAppliedAffinityMode = target.ApplyEfficiencyAffinity;
                if (target.ApplyEfficiencyAffinity &&
                    (outcome.Status == AffinityApplyStatus.Applied || outcome.EffectiveHardMask != 0))
                {
                    _hasPinnedInSession = true;
                }
                if (outcome.Status == AffinityApplyStatus.Applied && outcome.EffectiveHardMask != 0)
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

    private void OnWebViewBrowserChanged(uint browserPid)
    {
        lock (_policyLock)
        {
            if (_disposed) return;
            _appliedChildren.Clear();
            if (browserPid == 0 || !HasEfficiencyCores) return;
        }

        if (!OperatingSystem.IsWindows()) return;
        IntPtr hProc = OpenChildForAffinity(browserPid);
        if (hProc == IntPtr.Zero) return;
        ulong? updatedMask = null;
        long createTime = 0;
        SystemTelemetryEngine? engine = null;
        try
        {
            if (!Kernel32Api.GetProcessTimes(hProc, out var ct, out _, out _, out _) || ct.ToInt64() <= 0)
                return;
            createTime = ct.ToInt64();
            // Apply under _policyLock using live preference so concurrent SetPreferEfficiencyCores
            // toggles can never be overwritten by a stale snapshot.
            lock (_policyLock)
            {
                if (_disposed || !HasEfficiencyCores) return;
                bool pin = _preferEfficiencyCores;
                bool onlyUnlockIfMatches = !pin && !_hasPinnedInSession;
                var outcome = ApplyAffinityToHandle(hProc, _plan, pin, onlyUnlockIfMatches);
                if (outcome.IsTerminal)
                {
                    _appliedChildren.Add((browserPid, createTime));
                    if (pin && (outcome.Status == AffinityApplyStatus.Applied || outcome.EffectiveHardMask != 0))
                        _hasPinnedInSession = true;
                    if (outcome.Status == AffinityApplyStatus.Applied && outcome.EffectiveHardMask != 0)
                    {
                        updatedMask = outcome.EffectiveHardMask;
                        engine = _engine;
                    }
                }
            }
        }
        finally { Kernel32Api.CloseHandle(hProc); }

        if (updatedMask.HasValue && createTime > 0)
            engine?.UpdateCachedProcessAffinity(browserPid, createTime, updatedMask.Value);
    }

    private void OnProcessScanCompleted(IReadOnlyList<ProcessEntry> entries, long _) =>
        ApplyToOwnedEntries(entries);

    private void ApplyToOwnedEntries(IReadOnlyList<ProcessEntry> entries)
    {
        if (!OperatingSystem.IsWindows()) return;
        List<(uint Pid, long CreateTime)>? pending = null;
        lock (_policyLock)
        {
            if (_disposed || !HasEfficiencyCores) return;

            if (_appliedChildren.Count > 0)
            {
                var alive = new HashSet<(uint, long)>(entries.Count);
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (e.IsSelfOrOwned && e.Pid != _hostPid && e.CreateTime > 0)
                        alive.Add((e.Pid, e.CreateTime));
                }
                _appliedChildren.RemoveWhere(k => !alive.Contains(k));
            }

            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (!e.IsSelfOrOwned || e.Pid == _hostPid || e.CreateTime <= 0) continue;
                var key = (e.Pid, e.CreateTime);
                if (_appliedChildren.Contains(key)) continue;
                (pending ??= new List<(uint, long)>()).Add(key);
            }
        }

        if (pending == null) return;
        List<(uint Pid, long CreateTime, ulong Mask)>? cacheUpdates = null;
        SystemTelemetryEngine? engine = null;

        foreach (var (pid, expectedCt) in pending)
        {
            IntPtr hProc = OpenChildForAffinity(pid);
            if (hProc == IntPtr.Zero) continue;
            try
            {
                // Verify exact process lifetime before mutating affinity (zero PID-reuse TOCTOU).
                if (!Kernel32Api.GetProcessTimes(hProc, out var actualCt, out _, out _, out _) ||
                    actualCt.ToInt64() != expectedCt)
                    continue;
                // Re-read live preference atomically under _policyLock so a concurrent
                // SetPreferEfficiencyCores toggle can never be overwritten by a stale snapshot.
                lock (_policyLock)
                {
                    if (_disposed || !HasEfficiencyCores) break;
                    bool pin = _preferEfficiencyCores;
                    bool onlyUnlockIfMatches = !pin && !_hasPinnedInSession;
                    var outcome = ApplyAffinityToHandle(hProc, _plan, pin, onlyUnlockIfMatches);
                    if (outcome.IsTerminal)
                    {
                        _appliedChildren.Add((pid, expectedCt));
                        if (pin && (outcome.Status == AffinityApplyStatus.Applied || outcome.EffectiveHardMask != 0))
                            _hasPinnedInSession = true;
                        if (outcome.Status == AffinityApplyStatus.Applied && outcome.EffectiveHardMask != 0)
                        {
                            engine = _engine;
                            (cacheUpdates ??= new List<(uint, long, ulong)>()).Add((pid, expectedCt, outcome.EffectiveHardMask));
                        }
                    }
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
            DetachEngineLocked();
            _appliedChildren.Clear();
        }
    }
}
