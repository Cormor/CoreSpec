using System.Runtime.InteropServices;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

/// <summary>
/// Manages CoreSpec's own CPU placement (E-cores by default on hybrid CPUs),
/// tier-aware priority/EcoQoS, and E-core CPU Sets for owned child processes
/// (--nvml-worker and msedgewebview2.exe tree).
/// Lock order: _policyLock -> SystemTelemetryEngine._stateLock (strictly unidirectional).
/// </summary>
internal sealed class SelfSchedulerPolicy : IDisposable
{
    internal readonly record struct SelfSchedulerState(
        bool ApplyEfficiencyCpuSets,
        uint PriorityClass,
        bool EcoQoS);

    private readonly object _policyLock = new();
    private readonly uint _hostPid = (uint)Environment.ProcessId;
    private readonly uint[] _eCoreCpuSetIds;
    private readonly BoundedLogger? _logger;
    private readonly HashSet<(uint Pid, long CreateTime)> _appliedChildren = new();

    private SystemTelemetryEngine? _engine;
    private bool _preferEfficiencyCores;
    private bool? _lastAppliedCpuSetsMode;
    private uint _lastAppliedPriority;
    private bool? _lastAppliedEcoQoS;
    private bool _disposed;

    internal bool HasEfficiencyCores => _eCoreCpuSetIds.Length > 0;
    internal uint[] EfficiencyCpuSetIds => _eCoreCpuSetIds;

    internal SelfSchedulerPolicy(CpuTopology topology, bool preferEfficiencyCores, BoundedLogger? logger = null)
    {
        _preferEfficiencyCores = preferEfficiencyCores;
        _logger = logger;
        _eCoreCpuSetIds = ExtractEfficiencyCpuSetIds(topology);
    }

    internal static uint[] ExtractEfficiencyCpuSetIds(CpuTopology? topology)
    {
        if (topology is not { IsHeterogeneous: true }) return Array.Empty<uint>();
        return topology.Cores
            .Where(c => c.Cluster == CoreClusterType.Efficiency && c.CpuSetId != 0)
            .OrderBy(c => c.LogicalIndex)
            .Select(c => c.CpuSetId)
            .Distinct()
            .ToArray();
    }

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

    internal void AttachEngine(SystemTelemetryEngine engine)
    {
        lock (_policyLock)
        {
            if (_disposed || ReferenceEquals(_engine, engine)) return;
            DetachEngineLocked();
            _engine = engine;
            engine.SchedulerActivityChanged += OnEngineActivityChanged;
            engine.ProcessScanCompleted += OnProcessScanCompleted;
            engine.OwnedWebViewBrowserPidChanged += OnWebViewBrowserChanged;
            RefreshSelfLocked();
        }
    }

    internal void SetPreferEfficiencyCores(bool enabled)
    {
        IReadOnlyList<ProcessEntry>? snapshot = null;
        lock (_policyLock)
        {
            if (_disposed) return;
            if (_preferEfficiencyCores == enabled) return;
            _preferEfficiencyCores = enabled;
            _appliedChildren.Clear();
            RefreshSelfLocked();
            snapshot = _engine?.GetLatestRawFrame()?.AllProcesses;
        }
        if (snapshot is { Count: > 0 })
            ApplyToOwnedEntries(snapshot);
    }

    internal uint[]? GetActiveChildCpuSetIds()
    {
        lock (_policyLock)
        {
            return HasEfficiencyCores && _preferEfficiencyCores ? _eCoreCpuSetIds : null;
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

    private void OnEngineActivityChanged()
    {
        lock (_policyLock)
        {
            if (_disposed) return;
            RefreshSelfLocked();
        }
    }

    private void RefreshSelfLocked()
    {
        var (interactive, probeActive) = _engine?.GetSchedulerActivityState() ?? (false, false);
        var target = DecideSelfState(HasEfficiencyCores, _preferEfficiencyCores, interactive, probeActive);

        if (!OperatingSystem.IsWindows()) return;

        IntPtr self = Kernel32Api.GetCurrentProcess();
        if (HasEfficiencyCores && _lastAppliedCpuSetsMode != target.ApplyEfficiencyCpuSets)
        {
            uint[]? ids = target.ApplyEfficiencyCpuSets ? _eCoreCpuSetIds : null;
            if (ApplyCpuSetsToHandle(self, ids))
            {
                _lastAppliedCpuSetsMode = target.ApplyEfficiencyCpuSets;
                _logger?.Info("Scheduler", target.ApplyEfficiencyCpuSets
                    ? $"Self CPU Sets pinned to {ids!.Length} E-cores."
                    : "Self CPU Sets cleared (all cores allowed).");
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

    private void OnWebViewBrowserChanged(uint browserPid)
    {
        lock (_policyLock)
        {
            if (_disposed) return;
            _appliedChildren.Clear();
            if (browserPid == 0 || !HasEfficiencyCores) return;
        }

        if (!OperatingSystem.IsWindows()) return;
        IntPtr hProc = Kernel32Api.OpenProcess(
            NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION | NativeConstants.PROCESS_SET_LIMITED_INFORMATION,
            false,
            browserPid);
        if (hProc == IntPtr.Zero) return;
        try
        {
            if (!Kernel32Api.GetProcessTimes(hProc, out var ct, out _, out _, out _) || ct.ToInt64() <= 0)
                return;
            // Apply under _policyLock using the live preference so concurrent SetPreferEfficiencyCores
            // toggles can never be overwritten by a stale CPU-set snapshot.
            lock (_policyLock)
            {
                if (_disposed || !HasEfficiencyCores) return;
                uint[]? currentIds = _preferEfficiencyCores ? _eCoreCpuSetIds : null;
                if (ApplyCpuSetsToHandle(hProc, currentIds))
                    _appliedChildren.Add((browserPid, ct.ToInt64()));
            }
        }
        finally { Kernel32Api.CloseHandle(hProc); }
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
        foreach (var (pid, expectedCt) in pending)
        {
            IntPtr hProc = Kernel32Api.OpenProcess(
                NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION | NativeConstants.PROCESS_SET_LIMITED_INFORMATION,
                false,
                pid);
            if (hProc == IntPtr.Zero) continue;
            try
            {
                // Verify exact process lifetime before mutating CPU Sets (zero PID-reuse TOCTOU).
                if (!Kernel32Api.GetProcessTimes(hProc, out var actualCt, out _, out _, out _) ||
                    actualCt.ToInt64() != expectedCt)
                    continue;
                // Re-read current preference and apply atomically under _policyLock so a concurrent
                // SetPreferEfficiencyCores toggle can never be overwritten by a stale snapshot.
                lock (_policyLock)
                {
                    if (_disposed || !HasEfficiencyCores) return;
                    uint[]? currentIds = _preferEfficiencyCores ? _eCoreCpuSetIds : null;
                    if (ApplyCpuSetsToHandle(hProc, currentIds))
                        _appliedChildren.Add((pid, expectedCt));
                }
            }
            finally { Kernel32Api.CloseHandle(hProc); }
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
