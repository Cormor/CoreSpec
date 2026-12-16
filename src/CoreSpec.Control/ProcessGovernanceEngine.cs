using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Channels;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using static CoreSpec.Native.NativeConstants;
using Key = System.ValueTuple<uint, long>;

namespace CoreSpec.Control;

public sealed record GovernanceControlState(
    uint PriorityClass, ulong AffinityMask, uint[] CpuSetIds, int? IoPriority = 2, ulong SystemAffinityMask = 0);
public sealed record GovernanceCommand(string Action, string? Priority = null, int Value = 0,
    ulong Mask = 0, uint[]? Sets = null, ushort? Group = null);

public interface IGovernanceControlAdapter
{
    GovernanceControlState? TryReadCurrentControlState(uint pid, long ct);
    string? TryQueryVerifiedExePath(uint pid, long ct);
    ControlActionResult Apply(uint pid, long ct, GovernanceCommand command);
    bool HasExited(uint pid, long ct) => false;
    /// <summary>Creation time and verified image path of a just-started process, or null.</summary>
    (long CreateTime, string Path)? TryIdentifyNewProcess(uint pid) => null;
    bool TryAcquireVerifiedMediumToken(out IntPtr token);
    bool LaunchDeElevatedNoFocus(string path, IntPtr token);
    void ReleaseToken(IntPtr token);
}

public interface IForegroundProcessProvider
{
    uint GetForegroundProcessId();
    void Start() { }
    void Stop() { }
}

public sealed class WindowsForegroundProcessProvider : IForegroundProcessProvider
{
    private Thread? _thread;
    private uint _threadId, _pid;
    private void Refresh()
    {
        User32Api.GetWindowThreadProcessId(User32Api.GetForegroundWindow(), out uint pid);
        Volatile.Write(ref _pid, pid);
    }
    public uint GetForegroundProcessId()
    {
        Refresh(); // Also covers installation failure and delayed/out-of-order events.
        return Volatile.Read(ref _pid);
    }
    public void Start()
    {
        if (_thread != null) return;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = Kernel32Api.GetCurrentThreadId();
            User32Api.PeekMessageW(out _, IntPtr.Zero, 0, 0, 0);
            User32Api.WinEventDelegate callback = (_, _, _, _, _, _, _) => Refresh();
            var hook = User32Api.SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, callback, 0, 0, WINEVENT_OUTOFCONTEXT);
            ready.Set();
            if (hook == IntPtr.Zero) return;
            try { while (User32Api.GetMessageW(out _, IntPtr.Zero, 0, 0) > 0) { } }
            finally { User32Api.UnhookWinEvent(hook); GC.KeepAlive(callback); }
        }) { IsBackground = true, Name = "CoreSpec.Foreground" };
        _thread.Start();
        ready.Wait();
    }
    public void Stop()
    {
        if (_thread == null) return;
        if (_thread.IsAlive && User32Api.PostThreadMessageW(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero))
            _thread.Join();
        if (!_thread.IsAlive) _thread = null;
    }
}

public sealed class GovernanceControlAdapter : IGovernanceControlAdapter
{
    private readonly ProcessController _controller;
    public GovernanceControlAdapter(ProcessController controller) => _controller = controller;

    public bool TryAcquireVerifiedMediumToken(out IntPtr token)
    {
        token = IntPtr.Zero;
        if (!TokenPrivilegeHelper.IsCurrentProcessElevated()) return true;
        return TokenPrivilegeHelper.TryEnablePrivilege(TokenPrivilegeHelper.SeImpersonatePrivilege) &&
            _controller.TryAcquireVerifiedMediumToken(out token, out _);
    }
    public void ReleaseToken(IntPtr token)
    {
        if (token != IntPtr.Zero) Kernel32Api.CloseHandle(token);
    }
    public bool LaunchDeElevatedNoFocus(string path, IntPtr token) =>
        _controller.LaunchDeElevatedNoFocus(path, token, out _, out _, out _);

    public bool HasExited(uint pid, long ct)
    {
        const uint STILL_ACTIVE = 259;
        const uint WAIT_OBJECT_0 = 0;

        IntPtr h = Kernel32Api.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, false, pid);
        bool hasSync = h != IntPtr.Zero;
        if (!hasSync)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_INVALID_PARAMETER) return true;
            h = Kernel32Api.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return Marshal.GetLastWin32Error() == ERROR_INVALID_PARAMETER;
        }
        try
        {
            if (Kernel32Api.GetProcessTimes(h, out var start, out _, out _, out _) && start.ToInt64() != ct)
                return true;
            if (hasSync)
                return Kernel32Api.WaitForSingleObject(h, 0) == WAIT_OBJECT_0;
            return Kernel32Api.GetExitCodeProcess(h, out uint exitCode) && exitCode != STILL_ACTIVE;
        }
        finally { Kernel32Api.CloseHandle(h); }
    }

    // Keep this identity handle alive across the call. ProcessController independently
    // repeats its checks on the combined-access handle used for each actual write.
    // scope is set only when a gate API succeeded and its comparison definitively excludes
    // this process instance (see ProcessGovernanceEngine.ScopeReprobeMs). API failures,
    // identity races and a null from read stay unclassified (transient UNVERIFIED).
    private static readonly Lazy<bool> SelfElevated = new(TokenPrivilegeHelper.IsCurrentProcessElevated);

    private static unsafe T? Verified<T>(uint pid, long ct, Func<IntPtr, string, uint, T?> read,
        out string? scope, uint access = 0) where T : class
    {
        scope = null;
        if (ct <= 0 || pid <= 4 || pid == Environment.ProcessId) return null;
        var h = Kernel32Api.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | access, false, pid);
        if (h == IntPtr.Zero)
        {
            if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) scope = ProcessGovernanceEngine.ScopeDenied;
            return null;
        }
        try
        {
            char* buf = stackalloc char[1024];
            uint n = 1024, integrity = 0;
            if (!Kernel32Api.GetProcessTimes(h, out var start, out _, out _, out _) || start.ToInt64() != ct ||
                !Kernel32Api.IsProcessCritical(h, out bool critical)) return null;
            if (critical) { scope = ProcessGovernanceEngine.ScopeCritical; return null; }
            if (!Kernel32Api.QueryFullProcessImageNameW(h, 0, buf, ref n) || n == 0 ||
                !Kernel32Api.ProcessIdToSessionId(pid, out var session) ||
                !Kernel32Api.ProcessIdToSessionId((uint)Environment.ProcessId, out var own)) return null;
            if (own != session) { scope = ProcessGovernanceEngine.ScopeOtherSession; return null; }
            if (!Advapi32Api.OpenProcessToken(h, TOKEN_QUERY, out var token))
            {
                if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED) scope = ProcessGovernanceEngine.ScopeDenied;
                return null;
            }
            try
            {
                using var current = WindowsIdentity.GetCurrent();
                WindowsIdentity target;
                try { target = new WindowsIdentity(token); }
                catch (Exception) { return null; }
                using (target)
                {
                    if (current.User == null || target.User == null) return null;
                    if (!target.User.Equals(current.User)) { scope = ProcessGovernanceEngine.ScopeOtherUser; return null; }
                }
                byte* data = stackalloc byte[128];
                uint sid = 0;
                if (!Advapi32Api.GetTokenInformation(token, TokenSessionId, (IntPtr)(&sid), 4, out _)) return null;
                if (sid != own) { scope = ProcessGovernanceEngine.ScopeOtherSession; return null; }
                if (!Advapi32Api.GetTokenInformation(token, TokenIntegrityLevel, (IntPtr)data, 128, out _)) return null;
                var label = ((TOKEN_MANDATORY_LABEL*)data)->Label.Sid;
                var count = Advapi32Api.GetSidSubAuthorityCount(label);
                if (count == IntPtr.Zero || Marshal.ReadByte(count) == 0) return null;
                var rid = Advapi32Api.GetSidSubAuthority(label, (uint)Marshal.ReadByte(count) - 1);
                if (rid == IntPtr.Zero) return null;
                integrity = (uint)Marshal.ReadInt32(rid);
                // Same-user administrator processes are in scope (up to High); System and above never.
                if (integrity > SECURITY_MANDATORY_HIGH_RID) { scope = ProcessGovernanceEngine.ScopeElevated; return null; }
                // A standard-rights CoreSpec cannot write to them; say so instead of retrying.
                if (integrity > SECURITY_MANDATORY_MEDIUM_RID && !SelfElevated.Value)
                { scope = ProcessGovernanceEngine.ScopeNeedsAdmin; return null; }
            }
            finally { Kernel32Api.CloseHandle(token); }
            string path = new(buf, 0, (int)n);
            if (ProcessGovernanceEngine.Protected(pid, Path.GetFileName(path)) ||
                string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            { scope = ProcessGovernanceEngine.ScopeProtected; return null; }
            return read(h, path, integrity);
        }
        finally { Kernel32Api.CloseHandle(h); }
    }

    public (long CreateTime, string Path)? TryIdentifyNewProcess(uint pid)
    {
        if (pid <= 4) return null;
        var h = Kernel32Api.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        long ct;
        try
        {
            if (!Kernel32Api.GetProcessTimes(h, out var start, out _, out _, out _)) return null;
            ct = start.ToInt64();
        }
        finally { Kernel32Api.CloseHandle(h); }
        return TryQueryVerifiedExePath(pid, ct) is string path ? (ct, path) : null;
    }

    public string? TryQueryVerifiedExePath(uint pid, long ct) => Verified(pid, ct, (_, path, _) => path, out _);
    public GovernanceControlState? TryReadCurrentControlState(uint pid, long ct) =>
        Verified<GovernanceControlState>(pid, ct, (h, _, _) =>
        {
            uint priority = Kernel32Api.GetPriorityClass(h);
            if (priority == 0 || !Kernel32Api.GetProcessAffinityMask(h, out var mask, out var sysMask)) return null;
            var ids = ProcessMetadataCache.QueryDefaultCpuSets(h);
            return ids == null ? null : new(priority, mask, ids, ProcessMetadataCache.QueryIoPriority(h), sysMask);
        }, out _);

    public ControlActionResult Apply(uint pid, long ct, GovernanceCommand command) =>
        Verified<ControlActionResult>(pid, ct, (h, path, integrity) =>
        {
            string name = Path.GetFileName(path);
            var c = _controller;
            ControlActionResult Confirm(ControlActionResult result, Func<bool> verified) =>
                !result.Ok || verified() ? result : ControlActionResult.Fail("READBACK_FAILED", 0, "回读未确认");
            bool EcoVerified()
            {
                var rb = new PROCESS_POWER_THROTTLING_STATE { Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION };
                bool enabled = command.Value != 0;
                return Kernel32Api.GetPriorityClass(h) == (enabled ? IDLE_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS) &&
                    Kernel32Api.GetProcessInformation(h, ProcessPowerThrottling, ref rb,
                        (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>()) &&
                    ((rb.StateMask & 1) != 0) == enabled;
            }
            switch (command.Action)
            {
                case "priority": return c.SetPriority(pid, ct, command.Priority!, name, true, true);
                case "io": return Confirm(c.SetIoPriority(pid, ct, command.Value, name, true, true),
                    () => ProcessMetadataCache.QueryIoPriority(h) == command.Value);
                case "memory": return Confirm(c.SetMemoryPriority(pid, ct, (uint)command.Value, name, true, true),
                    () => ProcessMetadataCache.QueryMemoryPriority(h) == command.Value);
                case "boost": return Confirm(c.SetPriorityBoost(pid, ct, command.Value != 0, name, true, true),
                    () => ProcessMetadataCache.QueryPriorityBoostDisabled(h) == (command.Value != 0));
                case "eco": return Confirm(c.SetEcoMode(pid, ct, command.Value != 0, name, true, true), EcoVerified);
                case "affinity": return c.SetAffinity(pid, ct, command.Mask, name, true, true, command.Group);
                case "gpu_priority":
                    return command.Value is < 0 or > 3 || ProcessClassifier.IsGpuPriorityProtected(pid, name)
                        ? ControlActionResult.Fail("BLOCKED_PROTECTED", 0, "受保护目标或非法 GPU 永久档位")
                        : c.SetGpuPriority(pid, ct, command.Value, confirmedRealtime: false, displayName: name, requireAutoGovernanceScope: true);
                case "sets": return c.SetCpuSets(pid, ct, command.Sets, name, true, true);
                case "trim_ws": return c.TrimWorkingSet(pid, ct, name, true, true);
                case "terminate": return c.TerminateProcess(pid, ct, name, true, true);
                case "restart":
                    if (path != command.Priority || !ProcessGovernanceEngine.SafeExe(path)) return null;
                    // Relaunch uses a standard-rights token. Never end an administrator process
                    // that cannot come back with its original rights.
                    if (integrity > SECURITY_MANDATORY_MEDIUM_RID)
                        return ControlActionResult.Fail("RESTART_ELEVATED", 0, "无法以原有管理员权限重启，未结束进程");
                    var kill = c.TerminateProcess(pid, ct, name, true, true);
                    return kill.Ok && Kernel32Api.WaitForSingleObject(h, 3000) != 0
                        ? ControlActionResult.Fail("EXIT_UNCONFIRMED", 0, "无法确认退出") : kill;
                case "suspend":
                    if (c.Ledger.LoadAll().Any(x => x.Pid == pid && x.CreateTime == ct)) return null;
                    var result = c.SuspendProcess(pid, ct, name, true, true);
                    if (!result.Ok || new SuspendedLedgerStore(c.Ledger.FilePath).LoadAll()
                        .Any(x => x.Pid == pid && x.CreateTime == ct)) return result;
                    c.ResumeProcess(pid, ct, name, true, true);
                    return ControlActionResult.Fail("LEDGER_FAILED", 0, "挂起账本写入失败");
                default: return null;
            }
        }, out var scope, command.Action == "restart" ? 0x00100000u : 0) ??
        (scope != null
            ? ControlActionResult.Fail(scope, 0, ProcessGovernanceEngine.ScopeReason(scope))
            : ControlActionResult.Fail("UNVERIFIED", 0, "未通过自动治理安全校验"));
}

public sealed class ProcessGovernanceEngine : IDisposable, IAsyncDisposable
{
    private const string Balance = "ProBalance", Limit = "CpuLimiter", WatchOwner = "Watchdog";
    internal const string ScopeElevated = "SCOPE_ELEVATED", ScopeOtherUser = "SCOPE_OTHER_USER",
        ScopeOtherSession = "SCOPE_OTHER_SESSION", ScopeCritical = "SCOPE_CRITICAL",
        ScopeProtected = "SCOPE_PROTECTED", ScopeDenied = "SCOPE_DENIED", ScopeNeedsAdmin = "SCOPE_NEEDS_ADMIN";
    internal static bool IsScope(string? code) => code is ScopeElevated or ScopeOtherUser or ScopeOtherSession
        or ScopeCritical or ScopeProtected or ScopeDenied or ScopeNeedsAdmin;
    // -1: fixed for the lifetime of the process instance. Access stripping and the critical flag
    // can change at run time, so those are re-probed after a long back-off.
    internal const string RepeatedUnverified = "UNVERIFIED_REPEATED";
    internal const int RepeatedUnverifiedRounds = 5;
    internal static long ScopeReprobeMs(string code) =>
        code is ScopeDenied or ScopeCritical or RepeatedUnverified ? 600000 : -1;
    internal static string ScopeReason(string code) => code switch
    {
        ScopeElevated => "目标以 SYSTEM 或更高完整性级别运行，超出自动治理范围",
        ScopeNeedsAdmin => "核鉴未以管理员身份运行，无法调整管理员进程",
        ScopeOtherUser => "目标属于其他用户或系统账户，超出自动治理范围",
        ScopeOtherSession => "目标运行在其他会话（如系统服务），超出自动治理范围",
        ScopeCritical => "目标是系统关键进程",
        ScopeProtected => "目标在保护名单内",
        ScopeDenied => "系统拒绝访问目标进程",
        RepeatedUnverified => "连续 5 次无法核实目标身份或状态（如 vmmem 等特殊进程）",
        _ => code
    };
    private readonly IGovernanceControlAdapter _control;
    private readonly IPowerPlanAdapter _power;
    private readonly IForegroundProcessProvider _foreground;
    private readonly GovernanceRecoveryLedger _ledger;
    private readonly GovernanceActionLog _log;
    private readonly Func<long> _clock;
    private readonly IReadOnlyList<CoreTopologyInfo> _cores;
    private readonly HashSet<uint> _uniqueSetIds;
    private readonly Lazy<uint[][]> _instanceSets;
    private readonly object _writer = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private volatile Channel<GovernanceInputSnapshot>? _queue;
    private Task _reader = Task.CompletedTask;
    private bool _disposed;
    private GovernanceConfig _config = new();
    private long _lastSeq = -1, _lastTime, _revision, _balanceCount, _trimCount;
    private double _mem;
    private bool _performanceSession, _powerActive;
    private string _powerName = "";
    private volatile GovernanceSummarySnapshot _summary = new(false, false, 0, 0, false, 0, false, "", 0, 0, 0, 0);

    private sealed class Target
    {
        public long Revision = -1, Retry, TrimAfter, BalanceAfter, LimitAfter, LimitUntil;
        public int LimitCooldown;
        public int Slot = -1;
        public string? AppliedRuleId, WatchdogIoRuleId;
        public ulong? AppliedHardAffinityMask;
        public uint[]? AppliedSets;
        public long Born, CalibrateAfter;
        public bool CalibrateStopped;
        // Instance-level scope gate result (SCOPE_*) and when it may be re-probed.
        public string? Scope;
        public long ScopeRetry;
        public int Unverified;
        public readonly HashSet<string> Denied = new(StringComparer.Ordinal);
        public readonly HashSet<string> SuppressedWatchdogRules = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, long> Holds = new();
        public bool Held(string id, bool condition, long now, int seconds)
        {
            if (!condition) { Holds.Remove(id); return false; }
            if (!Holds.TryGetValue(id, out long start)) Holds[id] = start = now;
            return now - start >= seconds * 1000L;
        }
    }
    private sealed class Budget
    {
        public long Next;
        public readonly Queue<long> Attempts = new();
        public bool Take(long now, int window, int max, int cooldown)
        {
            while (Attempts.TryPeek(out long t) && now - t >= window * 1000L) Attempts.Dequeue();
            if (now < Next || Attempts.Count >= max) return false;
            Attempts.Enqueue(now);
            Next = now + 1000L * (cooldown < 0 ? Attempts.Count switch { 1 => 5, 2 => 15, _ => 45 } : cooldown);
            return true;
        }
    }
    private readonly Dictionary<Key, Target> _targets = new();
    private readonly Dictionary<string, Budget> _budgets = new();
    private readonly HashSet<string> _conflicts = new();
    private readonly Dictionary<(Key, string), GovernanceRestraintRecord> _active = new();
    // CoreSpec's own WebView2 tree (pid -> createTime), seeded with this process. The telemetry
    // owner flag lags behind new children; this closure keeps rules off our own UI processes.
    private Dictionary<uint, long> _owned = new() { [(uint)Environment.ProcessId] = 0 };
    private const string WebViewImage = "msedgewebview2.exe";
    private static readonly int[] FastRetryMs = { 250, 500, 1000, 2000 };

    public ProcessGovernanceEngine(ProcessController controller, CpuTopology topology, GovernanceConfig config,
        GovernanceRecoveryLedger? ledger = null, GovernanceActionLog? log = null,
        IPowerPlanAdapter? power = null, IForegroundProcessProvider? foreground = null, Func<long>? clockMs = null)
        : this(new GovernanceControlAdapter(controller), topology, config, ledger, log, power, foreground, clockMs) { }

    public ProcessGovernanceEngine(IGovernanceControlAdapter control, CpuTopology topology, GovernanceConfig config,
        GovernanceRecoveryLedger? ledger = null, GovernanceActionLog? log = null,
        IPowerPlanAdapter? power = null, IForegroundProcessProvider? foreground = null, Func<long>? clockMs = null)
    {
        _control = control;
        _cores = topology.Cores;
        _uniqueSetIds = _cores.GroupBy(c => c.CpuSetId)
            .Where(g => g.Key != 0 && g.Count() == 1).Select(g => g.Key).ToHashSet();
        _instanceSets = new(BuildInstanceSets);
        _ledger = ledger ?? new();
        _log = log ?? new();
        _power = power ?? new PowerPlanManager();
        _foreground = foreground ?? new WindowsForegroundProcessProvider();
        _clock = clockMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _config = GovernanceStore.NormalizeAndValidate(config);
        RecoverOrphanedStateFromLedger();
        Start();
    }

    public GovernanceSummarySnapshot GetSummary() => _summary;
    private static bool Owned(GovernanceRestraintRecord r) =>
        (r.OriginalPriorityClass != null && !r.PriorityReleased) ||
        (r.OriginalAffinityMask != null && !r.AffinityReleased) ||
        (r.OriginalCpuSetIds != null && !r.CpuSetsReleased) ||
        (r.OriginalIoPriority != null && !r.IoPriorityReleased);
    public IReadOnlyList<GovernanceRestraintRecord> GetActiveRestraints() =>
        _ledger.GetSnapshot().Restraints.Where(Owned).ToArray();
    private void Publish()
    {
        _summary = new(_config.MasterEnabled, _config.ProBalance.Enabled,
            _active.Values.Where(Owned).Select(r => (r.Pid, r.CreateTime)).Distinct().Count(),
            _balanceCount, _config.SmartTrim.Enabled, _trimCount, _powerActive, _powerName,
            _config.Rules.Count(r => r.Enabled), _config.CpuLimiterRules.Count(r => r.Enabled),
            _config.WatchdogRules.Count(r => r.Enabled), _log.Count);
    }
    private void Start()
    {
        Publish();
        if (!_config.MasterEnabled) return;
        _foreground.Start();
        var queue = Channel.CreateBounded<GovernanceInputSnapshot>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true
        });
        _reader = Task.Run(async () =>
        {
            await foreach (var frame in queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                lock (_writer)
                {
                    try { ProcessFrame(frame); }
                    catch (Exception ex) { Error("snapshot", ex); }
                }
            }
        });
        _queue = queue;
    }

    public void OnSnapshotCaptured(GovernanceInputSnapshot frame) => _queue?.Writer.TryWrite(frame);
    public void ProcessSnapshotForTest(GovernanceInputSnapshot frame)
    {
        lock (_writer) { if (_queue != null) ProcessFrame(frame); }
    }

    // Detach first, complete this generation and wait without holding the writer lock.
    private async Task Drain()
    {
        var queue = _queue;
        _queue = null;
        queue?.Writer.TryComplete();
        await _reader.ConfigureAwait(false);
        if (queue != null) _foreground.Stop();
    }

    public void ReloadConfig(GovernanceConfig config)
    {
        var next = GovernanceStore.NormalizeAndValidate(config);
        _lifecycle.Wait();
        try
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ProcessGovernanceEngine));
            Drain().GetAwaiter().GetResult();
            lock (_writer)
            {
                RestoreAll();
                RestoreSwitchedHardAffinities(next);
                _config = next;
                _revision++;
                _targets.Clear();
                _conflicts.Clear();
                var valid = next.WatchdogRules.Select(r => "w:" + r.Id)
                    .Concat(next.Rules.Select(r => "k:" + r.Id)).ToHashSet();
                foreach (var key in _budgets.Keys.Where(k => !valid.Contains(k)).ToArray()) _budgets.Remove(key);
                Start();
            }
        }
        finally { _lifecycle.Release(); }
    }

    public Task RestoreAllTemporaryStatesAsync() => StopAsync(false);
    private async Task StopAsync(bool dispose)
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            await Drain().ConfigureAwait(false);
            lock (_writer)
            {
                _disposed = dispose;
                RestoreAll();
                Publish();
            }
        }
        finally { _lifecycle.Release(); }
    }
    public void Dispose() => StopAsync(true).GetAwaiter().GetResult();
    public ValueTask DisposeAsync() => new(StopAsync(true));

    private static bool PassesForegroundGate(bool excludeForeground, uint foregroundPid, uint targetPid) =>
        !excludeForeground || (foregroundPid != 0 && foregroundPid != targetPid);

    private void RestoreSwitchedHardAffinities(GovernanceConfig next)
    {
        foreach (var (key, t) in _targets)
        {
            if (t.AppliedHardAffinityMask is not ulong prevMask || string.IsNullOrEmpty(t.AppliedRuleId)) continue;
            var nr = next.Rules.FirstOrDefault(r => r.Enabled && string.Equals(r.Id, t.AppliedRuleId, StringComparison.OrdinalIgnoreCase));
            if (nr == null || nr.AffinityMask != null || nr.CpuSetMode == "none") continue;
            var cur = _control.TryReadCurrentControlState(key.Item1, key.Item2);
            if (cur == null || cur.AffinityMask != prevMask || cur.SystemAffinityMask == 0) continue;
            _control.Apply(key.Item1, key.Item2, new("affinity", Mask: cur.SystemAffinityMask));
        }
    }

    private void Error(string action, Exception ex) =>
        _log.Record("Engine", "", 0, "", action, "FAILED", ex.GetType().Name);

    internal static bool Protected(uint pid, string name) =>
        pid == Environment.ProcessId || pid <= 4 || ProcessClassifier.IsStaticL3(pid, name) ||
        ProcessClassifier.IsRestartableShellL1(name) || GovernanceStore.IsProtectedName(name);
    private static bool Eligible(ProcessEntry p) => p.CreateTime > 0 && !p.IsSelfOrOwned && !p.IsCritical &&
        p.RiskLevel != "L3" && !Protected(p.Pid, p.Name);
    internal static bool SafeExe(string path) => !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && !path[2..].Contains(':') &&
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        !Protected(uint.MaxValue, Path.GetFileName(path)) && File.Exists(path) &&
        !HandoffStateStore.HasReparsePointInPath(path);

    private static bool Match(GovernanceRule r, string name, string? path) => r.Enabled && r.MatchMode switch
    {
        "path" => string.Equals(r.Pattern, path, StringComparison.OrdinalIgnoreCase),
        "name" => string.Equals(r.Pattern, name, StringComparison.OrdinalIgnoreCase),
        "wildcard" => FileSystemName.MatchesSimpleExpression(r.Pattern, name, true),
        _ => false
    };
    private static Key Id(ProcessEntry p) => (p.Pid, p.CreateTime);
    private Target State(ProcessEntry p)
    {
        if (!_targets.TryGetValue(Id(p), out var target)) _targets.Add(Id(p), target = new());
        return target;
    }
    private Budget Rate(string key)
    {
        if (!_budgets.TryGetValue(key, out var budget)) _budgets.Add(key, budget = new());
        return budget;
    }
    private bool Fresh(long time)
    {
        long now = _clock();
        return time >= 0 && now >= time && now - time <= 5000;
    }

    private sealed record Candidate(ProcessEntry Process, string? Path, ProcessRule[] Rules,
        CpuLimiterRule[] Limiters, WatchdogRule[] Watches)
    {
        public bool Conflict => Rules.Any(r => r.Disallowed || r.MaxInstances > 0) || Watches.Any(w => w.Action == "terminate");
        public bool Performance => Rules.Any(r => r.PerformanceMode);
        public bool Exempt => Performance || Rules.Any(r => r.ExcludeFromProBalance);
    }

    private Candidate Resolve(ProcessEntry p, bool needPath)
    {
        bool aggregate = _config.Rules.Any(r => (r.MaxInstances > 0 || r.InstanceBalance || r.PerformanceMode)
            && Match(r, p.Name, null)) || _config.WatchdogRules.Any(r => r.Metric == "instance_count" && Match(r, p.Name, null));
        string? path = (needPath || aggregate) && Eligible(p) ? _control.TryQueryVerifiedExePath(p.Pid, p.CreateTime) : null;
        if (path != null && !Path.GetFileName(path).Equals(p.Name, StringComparison.OrdinalIgnoreCase)) path = null;
        bool Matches(GovernanceRule rule) => Match(rule, p.Name, path);
        return new(p, path, _config.Rules.Where(Matches).ToArray(), // 配置列表顺序即优先级：靠前者优先生效
            _config.CpuLimiterRules.Where(Matches).ToArray(), _config.WatchdogRules.Where(Matches).ToArray());
    }

    private void ProcessFrame(GovernanceInputSnapshot frame)
    {
        long now = frame.TimestampMs;
        if (!_config.MasterEnabled || frame.Seq <= _lastSeq) return;
        if (!frame.IsCompleteProcessScan)
        {
            foreach (var state in _targets.Values) state.Holds.Clear();
            return;
        }
        if (!Fresh(now) || (_lastSeq >= 0 && now < _lastTime)) return;
        if (now - _lastTime > 5000)
            foreach (var state in _targets.Values) state.Holds.Clear();
        else if (frame.CpuTotalPct is null)
        {
            // Also break holds on targets short-circuited by an earlier rule.
            foreach (var state in _targets.Values)
            {
                state.Holds.Remove("balance");
                state.Holds.Remove("restoreTotal");
            }
        }
        _lastSeq = frame.Seq;
        _lastTime = now;
        _mem = frame.PhysicalMemUsedPct;
        var alive = frame.Processes.Select(Id).ToHashSet();
        foreach (var key in _active.Keys.Where(k => !alive.Contains(k.Item1)).ToArray())
            Forget(_active[key]);
        // Keep targets created by a start event that this (older) snapshot does not list yet.
        foreach (var key in _targets.Keys.Where(k => !alive.Contains(k) &&
            !(_targets[k].Born > 0 && now - _targets[k].Born < 5000)).ToArray()) _targets.Remove(key);
        RefreshOwned(frame.Processes);

        var pathNames = _config.Rules.Cast<GovernanceRule>().Concat(_config.CpuLimiterRules).Concat(_config.WatchdogRules)
            .Where(r => r.Enabled && r.MatchMode == "path").Select(r => Path.GetFileName(r.Pattern))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = frame.Processes.Select(p => Resolve(p, pathNames.Contains(p.Name))).ToArray();
        var excess = new Dictionary<Key, string>();
        var slots = new Dictionary<Key, int>();
        foreach (var r in _config.Rules.Where(r => r.Enabled && (r.MaxInstances > 0 || r.InstanceBalance)))
        {
            var group = rows.Where(c => c.Path != null && c.Rules.Contains(r) && Eligible(c.Process))
                .OrderBy(c => c.Process.CreateTime).ThenBy(c => c.Process.Pid).ToArray();
            for (int i = 0; i < group.Length; i++)
            {
                if (i >= r.MaxInstances) excess.TryAdd(Id(group[i].Process), r.Id);
                else if (r.InstanceBalance && group[i].Rules.First() == r) slots[Id(group[i].Process)] = i;
            }
        }
        var counts = rows.Where(c => c.Path != null).SelectMany(c => c.Watches).Where(w => w.Metric == "instance_count")
            .GroupBy(w => w.Id).ToDictionary(g => g.Key, g => g.Count());
        uint foreground = _foreground.GetForegroundProcessId();
        bool performance = false;
        foreach (var row in rows)
        {
            if (!Fresh(now)) return;
            var p = row.Process;
            if (p.RatesPending && _targets.TryGetValue(Id(p), out var prior) && prior.Holds.Count > 0)
            {
                // Break rate continuity even if a different rule handles this
                // frame first, or a path-based rule cannot currently match.
                prior.Holds.Remove("balance");
                prior.Holds.Remove("restoreProcess");
                foreach (var r in _config.CpuLimiterRules) prior.Holds.Remove("l:" + r.Id);
                foreach (var r in _config.WatchdogRules)
                {
                    if (!UsesProcessRate(r)) continue;
                    prior.Holds.Remove("w:" + r.Id);
                    prior.Holds.Remove("wr:" + r.Id);
                }
            }
            if (!Eligible(p) || _owned.ContainsKey(p.Pid)) continue;
            try
            {
                var state = State(p);
                if (row.Conflict)
                    foreach (var r in row.Rules.Where(r => r.KeepRunning).Cast<GovernanceRule>()
                        .Concat(row.Watches.Where(w => w.Action == "restart"))) Suppress(r, p.Name, p.Pid);
                var ban = row.Rules.FirstOrDefault(r => r.Disallowed);
                if (ban != null || excess.ContainsKey(Id(p)))
                {
                    if (now >= state.Retry && !SkippedScope(state, now))
                    {
                        state.Retry = now + 60000;
                        string banRule = ban?.Id ?? excess[Id(p)];
                        if (!Execute(p, "Always", banRule, new("terminate"), out var banCode, quietScope: true) &&
                            IsScope(banCode)) MarkScope(p, state, banRule, banCode!, now);
                    }
                    continue;
                }
                performance |= row.Performance && row.Path != null;
                Always(row, state, slots.GetValueOrDefault(Id(p), -1), now);
                if (_config.RecalibrateAffinity) Recalibrate(row, state, now);
                if (Watch(row, state, counts, now)) continue;
                LimitCpu(row, state, now);
                bool pbBackground = PassesForegroundGate(_config.ProBalance.ExcludeForeground, foreground, p.Pid);
                ProBalance(row, state, now, frame.CpuTotalPct, pbBackground);
                bool trimBackground = PassesForegroundGate(_config.SmartTrim.ExcludeForeground, foreground, p.Pid);
                if (_config.SmartTrim.Enabled && trimBackground && !row.Exempt) Trim(p, state, now);
            }
            catch (Exception ex) { Error("target", ex); }
        }
        if (!Fresh(now)) return;
        ManagePower(performance && _config.PerformanceMode.Enabled);
        KeepRunning(rows, now);
        Publish();
    }

    private static string? Level(uint priority) => priority switch
    {
        IDLE_PRIORITY_CLASS => "idle", BELOW_NORMAL_PRIORITY_CLASS => "below_normal",
        NORMAL_PRIORITY_CLASS => "normal", ABOVE_NORMAL_PRIORITY_CLASS => "above_normal", _ => null
    };
    private static bool Same(uint[] a, uint[] b) => a.Length == b.Length && a.ToHashSet().SetEquals(b);
    private uint[] CompleteSets(IEnumerable<CoreTopologyInfo> cores)
    {
        var ids = cores.Select(c => c.CpuSetId).ToArray();
        return ids.All(_uniqueSetIds.Contains) ? ids : Array.Empty<uint>();
    }

    private uint[][] BuildInstanceSets()
    {
        // Missing physical identities cannot form a catch-all core. Keep
        // incomplete slots empty rather than assigning their instances elsewhere.
        if (_cores.Any(c => c.CoreIndex < 0)) return Array.Empty<uint[]>();
        return _cores.GroupBy(c => (c.Group, c.CoreIndex))
            .OrderBy(g => g.Key.Group).ThenBy(g => g.Key.CoreIndex)
            .Select(group => CompleteSets(group)).ToArray();
    }

    private uint[] EfficiencySets() => CompleteSets(_cores.Where(c => c.Cluster == CoreClusterType.Efficiency));

    private uint[] RuleSets(ProcessRule rule)
    {
        if (rule.CpuSetMode == "e_cores") return EfficiencySets();
        if (rule.CpuSetMode == "p_cores") return CompleteSets(_cores.Where(c => c.Cluster == CoreClusterType.Performance));
        if (rule.CpuSetMode != "custom") return Array.Empty<uint>();
        if (rule.CpuSetIds.Count > 0)
            return rule.CpuSetIds.All(_uniqueSetIds.Contains) ? rule.CpuSetIds.ToArray() : Array.Empty<uint>();
        var requested = rule.CpuSetIndices.ToHashSet();
        var cores = _cores.Where(c => requested.Contains(c.LogicalIndex)).ToArray();
        if (cores.Length != requested.Count || cores.Select(c => c.LogicalIndex).Distinct().Count() != requested.Count)
            return Array.Empty<uint>();
        return CompleteSets(cores);
    }

    private bool Execute(ProcessEntry p, string category, string rule, GovernanceCommand command) =>
        Execute(p, category, rule, command, out _);

    // quietScope: the caller records one SKIPPED entry for SCOPE_* instead of a FAILED entry per attempt.
    private bool Execute(ProcessEntry p, string category, string rule, GovernanceCommand command,
        out string? code, bool quietScope = false)
    {
        code = null;
        if (!Fresh(_lastTime) && category != "Manual") return false;
        if (command.Action == "sets" && command.Sets is not { Length: > 0 })
        {
            _log.Record(category, p.Name, p.Pid, rule, command.Action, "SKIPPED", "没有可用的目标 CPU Sets");
            return false;
        }
        var result = _control.Apply(p.Pid, p.CreateTime, command);
        bool ok = result.Ok;
        code = result.Ok ? null : result.ErrorCode;
        if (ok && command.Action is "sets" or "affinity" or "priority")
        {
            var current = _control.TryReadCurrentControlState(p.Pid, p.CreateTime);
            ok = current != null && command.Action switch
            {
                "sets" => Same(current.CpuSetIds, command.Sets!),
                "affinity" => current.AffinityMask == command.Mask,
                _ => (current.PriorityClass == HIGH_PRIORITY_CLASS ? "high" : Level(current.PriorityClass)) == command.Priority
            };
        }
        if (quietScope && IsScope(code)) return false;
        _log.Record(category, p.Name, p.Pid, rule, command.Action, ok ? "SUCCESS" : "FAILED",
            result.Ok && !ok ? "回读未确认" : result.ErrorCode);
        return ok;
    }

    private static bool SkippedScope(Target t, long now) => t.Scope != null && now < t.ScopeRetry;

    // One SKIPPED entry per instance and config revision; a failed re-probe only extends the wait.
    private void MarkScope(ProcessEntry p, Target t, string rule, string code, long now)
    {
        bool first = t.Scope == null;
        long delay = ScopeReprobeMs(code);
        t.Scope = code;
        t.ScopeRetry = delay < 0 ? long.MaxValue : now + delay;
        if (first)
            _log.Record("Always", p.Name, p.Pid, rule, "rule", "SKIPPED",
                $"{ScopeReason(code)}；{(delay < 0 ? "此实例不再重试" : "10 分钟后重新检查")}");
    }

    private void Always(Candidate row, Target target, int slot, long now)
    {
        if (row.Rules.Length == 0 || now < target.Retry || SkippedScope(target, now) ||
            (target.Revision == _revision && target.Slot == slot)) return;
        var p = row.Process;
        var r = row.Rules[0];
        if (_active.ContainsKey((Id(p), Balance)) || _active.ContainsKey((Id(p), Limit))) return;
        bool watchIoActive = _active.TryGetValue((Id(p), WatchOwner), out var wRec) && Owned(wRec) && wRec.OriginalIoPriority != null;
        target.Retry = now + 60000;
        bool ok = true, scoped = false, anyApplied = false, anyUnverified = false;
        // applied: the write was confirmed. Returns true when applied or the action is known to be denied.
        bool Run(GovernanceCommand command, out bool applied)
        {
            applied = false;
            if (scoped) return false;
            if (target.Denied.Contains(command.Action)) return true;
            applied = Execute(p, "Always", r.Id, command, out var code, quietScope: true);
            anyApplied |= applied;
            anyUnverified |= code == "UNVERIFIED";
            if (applied || (code is not null and not "UNVERIFIED" && !IsScope(code))) { target.Scope = null; target.Unverified = 0; }
            if (applied) return true;
            if (IsScope(code)) { MarkScope(p, target, r.Id, code!, now); scoped = true; return false; }
            // gpu_priority maps unknown NTSTATUS values to ACCESS_DENIED, so it keeps the normal back-off.
            if (code == "ACCESS_DENIED" && command.Action != "gpu_priority")
            {
                target.Denied.Add(command.Action);
                _log.Record("Always", p.Name, p.Pid, r.Id, command.Action, "SKIPPED", "系统拒绝该项修改；此实例不再重试该项");
                return true;
            }
            return false;
        }
        void Set(GovernanceCommand command) => ok &= Run(command, out _);
        void SetSets(uint[] sets)
        {
            ok &= Run(new("sets", Sets: sets), out bool applied);
            if (applied) target.AppliedSets = sets;
        }
        if (r.EcoMode is bool eco) Set(new("eco", Value: eco ? 1 : 0));
        if (r.CpuPriority != null) Set(new("priority", r.CpuPriority));
        if (r.MemoryPriority is int memory) Set(new("memory", Value: memory));
        if (r.IoPriority is int io && !watchIoActive) Set(new("io", Value: io));
        if (r.GpuPriority is int gp && gp is >= 0 and <= 3 && !ProcessClassifier.IsGpuPriorityProtected(p.Pid, p.Name))
            Set(new("gpu_priority", Value: gp));
        if (r.PriorityBoostDisabled is bool disabled) Set(new("boost", Value: disabled ? 1 : 0));
        if (r.AffinityMask is ulong mask)
        {
            ok &= Run(new("affinity", Mask: mask, Group: r.AffinityGroup), out bool applied);
            if (applied) { target.AppliedHardAffinityMask = mask; target.AppliedRuleId = r.Id; }
        }
        if (scoped) return;
        if (slot >= 0)
        {
            var groups = _instanceSets.Value;
            var sets = groups.Length == 0 ? Array.Empty<uint>() : groups[slot % groups.Length];
            if (sets.Length > 0) SetSets(sets);
            else _log.Record("Always", p.Name, p.Pid, r.Id, "sets", "SKIPPED", groups.Length == 0
                ? "多实例均衡：无法确认物理核分组" : "多实例均衡：目标物理核的 CPU Set ID 缺失或重复");
        }
        else if (r.CpuSetMode != "none")
        {
            var sets = RuleSets(r);
            if (sets.Length > 0) SetSets(sets);
            else _log.Record("Always", p.Name, p.Pid, r.Id, "sets", "SKIPPED", "无法完整匹配规则指定的 CPU Sets");
        }
        // Some instances never pass identity checks (e.g. minimal processes without an image path).
        // After repeated transient failures, fall back to the long re-probe instead of every minute.
        if (ok || anyApplied) target.Unverified = 0;
        else if (anyUnverified && ++target.Unverified >= RepeatedUnverifiedRounds)
            MarkScope(p, target, r.Id, RepeatedUnverified, now);
        if (ok && !(r.IoPriority.HasValue && watchIoActive)) { target.Revision = _revision; target.Slot = slot; target.Retry = 0; }
    }

    private static bool IsOwnedChild(string name, uint parent, long ct, Dictionary<uint, long> owned) =>
        name.Equals(WebViewImage, StringComparison.OrdinalIgnoreCase) &&
        owned.TryGetValue(parent, out long parentCt) && parentCt <= ct;

    private void RefreshOwned(IReadOnlyList<ProcessEntry> rows)
    {
        var next = new Dictionary<uint, long> { [(uint)Environment.ProcessId] = 0 };
        foreach (var p in rows)
            if (p.IsSelfOrOwned || (_owned.TryGetValue(p.Pid, out long ct) && ct == p.CreateTime)) next[p.Pid] = p.CreateTime;
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var p in rows)
                if (!next.ContainsKey(p.Pid) && IsOwnedChild(p.Name, p.ParentPid, p.CreateTime, next))
                { next[p.Pid] = p.CreateTime; grew = true; }
        }
        _owned = next;
    }

    /// <summary>
    /// Start-event fast path: applies the first matching permanent rule to a process within
    /// milliseconds of creation, before late-start protections can lock it. The process is
    /// re-identified and goes through the same eligibility and scope checks as a frame.
    /// </summary>
    public void OnProcessStarted(uint pid, uint parentPid)
    {
        lock (_writer)
        {
            if (_queue == null || !_config.MasterEnabled) return;
            try { StartFast(pid, parentPid, 0, 0); }
            catch (Exception ex) { Error("start", ex); }
        }
    }

    private void StartFast(uint pid, uint parent, long expectedCt, int attempt)
    {
        if (!Fresh(_lastTime) || !_config.Rules.Any(r => r.Enabled)) return;
        long now = _clock();
        var id = _control.TryIdentifyNewProcess(pid);
        // Out-of-scope or already gone: the regular frame path classifies it.
        if (id is not (long ct, string path)) return;
        if (expectedCt != 0 && ct != expectedCt) return; // PID reused
        if (DateTime.UtcNow - DateTime.FromFileTimeUtc(ct) > TimeSpan.FromSeconds(10)) return;
        string name = Path.GetFileName(path);
        if (IsOwnedChild(name, parent, ct, _owned)) { _owned[pid] = ct; return; }
        var p = new ProcessEntry($"{pid}:{ct}", pid, parent, ct, name, name, "app", "L0", false, false, false, false,
            0, null, 0, 0, 0, 0, null, false, 0, 0, 0, 0, 0, 0, "", "", "", "", path, "", Array.Empty<double>());
        if (!Eligible(p)) return;
        var row = Resolve(p, true);
        // Instance limits, bans and per-instance balancing need the full process list.
        if (row.Rules.Length == 0 || row.Conflict || row.Rules[0].InstanceBalance) return;
        var target = State(p);
        if (target.Born == 0) target.Born = now;
        if (target.Revision == _revision || SkippedScope(target, now)) return;
        target.Retry = 0;
        // The repeated-UNVERIFIED threshold is tuned to 2 s frames; fast retries do not count.
        int unverified = target.Unverified;
        Always(row, target, -1, now);
        if (target.Revision != _revision) target.Unverified = unverified;
        if (target.Revision != _revision && target.Scope == null && attempt < FastRetryMs.Length)
            ScheduleFastRetry(pid, parent, ct, attempt);
    }

    private void ScheduleFastRetry(uint pid, uint parent, long ct, int attempt)
    {
        long revision = _revision;
        _ = Task.Delay(FastRetryMs[attempt]).ContinueWith(_ =>
        {
            lock (_writer)
            {
                if (_queue == null || _revision != revision || !_config.MasterEnabled) return;
                try { StartFast(pid, parent, ct, attempt + 1); }
                catch (Exception ex) { Error("start", ex); }
            }
        }, TaskScheduler.Default);
    }

    // Optional: every 60 s re-check hard affinity / CPU Sets written by a permanent rule and
    // re-apply once when reverted. Temporary controls own the attribute while active.
    private void Recalibrate(Candidate row, Target t, long now)
    {
        if (t.Revision != _revision || t.CalibrateStopped || row.Rules.Length == 0 ||
            (t.AppliedHardAffinityMask is null && t.AppliedSets is null)) return;
        if (t.CalibrateAfter == 0) { t.CalibrateAfter = now + 60000; return; }
        if (now < t.CalibrateAfter) return;
        t.CalibrateAfter = now + 60000;
        var p = row.Process;
        var key = Id(p);
        if (_active.ContainsKey((key, Balance)) || _active.ContainsKey((key, Limit)) || _active.ContainsKey((key, WatchOwner))) return;
        var cur = _control.TryReadCurrentControlState(p.Pid, p.CreateTime);
        if (cur == null) return;
        var r = row.Rules[0];
        void Fix(GovernanceCommand command)
        {
            if (t.CalibrateStopped || t.Denied.Contains(command.Action)) return;
            if (Execute(p, "Always", r.Id, command, out var code, quietScope: true)) return;
            if (code != "ACCESS_DENIED" && !IsScope(code)) return; // transient: try next round
            t.CalibrateStopped = true;
            _log.Record("Always", p.Name, p.Pid, r.Id, command.Action, "SKIPPED", IsScope(code)
                ? $"{ScopeReason(code!)}；已停止运行中校准"
                : "设置被改回后无法重新写入（进程可能已锁定），保留现状并停止校准");
        }
        if (t.AppliedHardAffinityMask is ulong mask && cur.AffinityMask != mask)
            Fix(new("affinity", Mask: mask, Group: r.AffinityGroup));
        if (t.AppliedSets is uint[] sets && !Same(cur.CpuSetIds, sets)) Fix(new("sets", Sets: sets));
    }

    private void Suppress(GovernanceRule r, string name, uint pid)
    {
        if (_conflicts.Add(r.Id))
            _log.Record("Conflict", name, pid, r.Id, r is WatchdogRule ? "restart" : "KeepRunning",
                "CONFLICT_SUPPRESSED", "同一目标存在终止规则");
    }
    private bool Conflicts(string name, string path) =>
        _config.Rules.Any(r => (r.Disallowed || r.MaxInstances > 0) && Match(r, name, path)) ||
        _config.WatchdogRules.Any(r => r.Action == "terminate" && Match(r, name, path));

    private static bool UsesProcessRate(WatchdogRule rule) => rule.Metric is "cpu_pct" or "io_mb_sec";

    private bool Watch(Candidate row, Target state, Dictionary<string, int> counts, long now)
    {
        var p = row.Process;
        if (_active.TryGetValue((Id(p), WatchOwner), out var orphanWatch) && Owned(orphanWatch) &&
            !row.Watches.Any(w => w.Action == "lower_io" &&
                (state.WatchdogIoRuleId == null || string.Equals(state.WatchdogIoRuleId, w.Id, StringComparison.OrdinalIgnoreCase))))
            Restore(orphanWatch);
        foreach (var rule in row.Watches)
        {
            // A missing rate is not a low reading and must not rearm a
            // manually restored watchdog during the same load burst.
            if (p.RatesPending && UsesProcessRate(rule)) continue;
            if (rule.Metric == "instance_count" && row.Path == null) continue;
            string key = "w:" + rule.Id;
            double value = rule.Metric switch
            {
                "cpu_pct" => p.CpuPct, "private_ws_mb" => p.PrivateWsMb, "commit_mb" => p.CommitMb,
                "io_mb_sec" => p.IoReadMbSec + p.IoWriteMbSec, "instance_count" => counts.GetValueOrDefault(rule.Id),
                _ => double.NaN
            };
            bool breached = value >= rule.Threshold;
            if (rule.Action == "lower_io")
            {
                if (!breached) state.SuppressedWatchdogRules.Remove(rule.Id);
                if (_active.TryGetValue((Id(p), WatchOwner), out var activeWatch))
                {
                    if (!Owned(activeWatch)) continue; // Respect external override; never double-add
                    if ((state.WatchdogIoRuleId == null || string.Equals(state.WatchdogIoRuleId, rule.Id, StringComparison.OrdinalIgnoreCase)) &&
                        state.Held("wr:" + rule.Id, !breached, now, 5))
                    {
                        if (Restore(activeWatch)) state.Holds.Remove("wr:" + rule.Id);
                    }
                    continue;
                }
                if (state.SuppressedWatchdogRules.Contains(rule.Id)) continue;
                if (!state.Held(key, breached, now, rule.DurationSeconds)) continue;
                if (!Rate(key).Take(now, 3600, rule.MaxTriggersPerHour, rule.CooldownSeconds)) continue;
                state.Holds.Remove(key);
                var oldState = _control.TryReadCurrentControlState(p.Pid, p.CreateTime);
                int targetIo = rule.TargetIoPriority;
                if (oldState?.IoPriority is not int origIo || origIo <= targetIo || origIo > 3) continue; // Lower-only & skip unreadable
                var ioRec = NewRecord(p, WatchOwner, now) with { OriginalIoPriority = origIo, AppliedIoPriority = targetIo };
                if (ApplyTemporary(p, ioRec, rule.Id)) state.WatchdogIoRuleId = rule.Id;
                continue;
            }
            if (!state.Held(key, breached, now, rule.DurationSeconds) ||
                (row.Conflict && rule.Action == "restart") || (p.IsSuspended && rule.Action == "suspend")) continue;
            if (!Rate(key).Take(now, 3600, rule.MaxTriggersPerHour, rule.CooldownSeconds)) continue;
            state.Holds.Remove(key);
            switch (rule.Action)
            {
                case "log":
                    _log.Record("Watchdog", p.Name, p.Pid, rule.Id, "log", "SUCCESS", $"{rule.Metric}: {value:F2}");
                    break;
                case "restart":
                    Restart(p, rule);
                    return true;
                case "terminate":
                    Execute(p, "Watchdog", rule.Id, new("terminate"));
                    return true;
                default:
                    var cmd = rule.Action switch
                    {
                        "lower_priority" => new GovernanceCommand("priority", "below_normal"),
                        "ecore_cpusets" => new GovernanceCommand("sets", Sets: EfficiencySets()),
                        _ => new GovernanceCommand(rule.Action)
                    };
                    if (cmd.Action is "priority" or "sets" && _active.Values.Any(r => r.Pid == p.Pid &&
                        (cmd.Action == "priority" ? r.AppliedPriorityClass != null : r.AppliedCpuSetIds != null)))
                    {
                        _log.Record("Watchdog", p.Name, p.Pid, rule.Id, rule.Action, "SKIPPED", "属性正在临时调控");
                        break;
                    }
                    // A watchdog CPU Sets write takes over the attribute; calibration must not undo it.
                    if (Execute(p, "Watchdog", rule.Id, cmd) && cmd.Action == "sets") state.CalibrateStopped = true;
                    if (cmd.Action == "suspend") return true;
                    break;
            }
        }
        return false;
    }

    private void Restart(ProcessEntry p, WatchdogRule rule)
    {
        bool ok = false;
        bool suppressed = false;
        try
        {
            if (!_control.TryAcquireVerifiedMediumToken(out var token)) return;
            try
            {
                string? path = _control.TryQueryVerifiedExePath(p.Pid, p.CreateTime);
                if (path == null || !SafeExe(path) || !Match(rule, Path.GetFileName(path), path)) return;
                if (Conflicts(Path.GetFileName(path), path)) { suppressed = true; Suppress(rule, p.Name, p.Pid); return; }
                if (!Fresh(_lastTime) || !_control.Apply(p.Pid, p.CreateTime, new("restart", path)).Ok) return;
                ok = _control.LaunchDeElevatedNoFocus(path, token);
            }
            finally { _control.ReleaseToken(token); }
        }
        finally
        {
            if (!suppressed) _log.Record("Watchdog", p.Name, p.Pid, rule.Id, "restart", ok ? "SUCCESS" : "FAILED", "");
        }
    }

    private void KeepRunning(Candidate[] rows, long now)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _config.Rules.Where(r => r.Enabled && r.KeepRunning))
        {
            string path = r.KeepRunningPath, name = Path.GetFileName(path);
            if (Conflicts(name, path)) { Suppress(r, name, 0); continue; }
            if (!seen.Add(path) || rows.Any(c => c.Process.Name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                (r.MatchMode != "path" || c.Path == null || Match(r, name, c.Path)))) continue;
            if (!Fresh(now) || !Rate("k:" + r.Id).Take(now, 600, 3, -1)) continue;
            bool ok = SafeExe(path) && _control.LaunchDeElevatedNoFocus(path, IntPtr.Zero);
            _log.Record("KeepRunning", name, 0, r.Id, "launch", ok ? "SUCCESS" : "FAILED", "");
        }
    }

    private bool Trim(ProcessEntry p, Target state, long now, bool manual = false)
    {
        var trim = _config.SmartTrim;
        if (!(p.PrivateWsMb >= trim.MinWorkingSetMb) || now < state.TrimAfter ||
            !(_mem >= trim.RamThresholdPct)) return false;
        uint fg = _foreground.GetForegroundProcessId();
        if (!PassesForegroundGate(trim.ExcludeForeground, fg, p.Pid)) return false;
        state.TrimAfter = now + trim.CooldownMin * 60000L;
        if (!Execute(p, manual ? "Manual" : "SmartTrim", "", new("trim_ws"))) return false;
        _trimCount++;
        return true;
    }
    public int TriggerSmartTrimNow(IReadOnlyList<ProcessEntry> procs)
    {
        lock (_writer)
        {
            if (_queue == null || !Fresh(_lastTime)) return 0;
            uint fg = _foreground.GetForegroundProcessId();
            int count = 0;
            foreach (var p in procs)
                if (PassesForegroundGate(_config.SmartTrim.ExcludeForeground, fg, p.Pid) && Eligible(p) && !Resolve(p, true).Exempt &&
                    Trim(p, State(p), _clock(), true)) count++;
            Publish();
            return count;
        }
    }

    private static GovernanceRestraintRecord NewRecord(ProcessEntry p, string owner, long now) =>
        new() { Pid = p.Pid, CreateTime = p.CreateTime, ProcessName = p.Name, Owner = owner, AppliedUtcMs = now };

    private bool ApplyTemporary(ProcessEntry p, GovernanceRestraintRecord r, string rule)
    {
        if (r.Owner == Balance)
        {
            uint fg = _foreground.GetForegroundProcessId();
            if (!PassesForegroundGate(_config.ProBalance.ExcludeForeground, fg, p.Pid)) return false;
        }
        _ledger.UpsertRestraint(r); // Write-ahead: a crash can occur between any two attributes.
        _active.Add((Id(p), r.Owner), r);
        bool ok = true;
        if (r.AppliedPriorityClass is uint priority)
            ok &= Execute(p, r.Owner, rule, new("priority", Level(priority)));
        if (r.AppliedAffinityMask is ulong mask)
            ok &= Execute(p, r.Owner, rule, new("affinity", Mask: mask));
        if (r.AppliedCpuSetIds is { } ids)
            ok &= Execute(p, r.Owner, rule, new("sets", Sets: ids));
        if (r.AppliedIoPriority is int apIo)
            ok &= Execute(p, r.Owner, rule, new("io", Value: apIo));
        if (!ok) Restore(r);
        return ok;
    }

    private void LimitCpu(Candidate row, Target state, long now)
    {
        var p = row.Process;
        if (_active.TryGetValue((Id(p), Limit), out var current))
        {
            if (Owned(current) && now >= state.LimitUntil && Restore(current))
                state.LimitAfter = now + 1000L * state.LimitCooldown;
            return;
        }
        if (p.RatesPending || now < state.LimitAfter) return;
        foreach (var r in row.Limiters)
        {
            if (!state.Held("l:" + r.Id, p.CpuPct >= r.CpuThresholdPct, now, r.TriggerSeconds)) continue;
            foreach (var other in row.Limiters) state.Holds.Remove("l:" + other.Id);
            state.LimitAfter = now + 60000;
            if (r.TargetMode == "ecore" && _active.TryGetValue((Id(p), Balance), out var otherOwner) &&
                otherOwner.AppliedCpuSetIds != null && !Restore(otherOwner)) return;
            var old = _control.TryReadCurrentControlState(p.Pid, p.CreateTime);
            if (old == null) return;
            var record = NewRecord(p, Limit, now);
            if (r.TargetMode == "ecore")
            {
                var ids = EfficiencySets();
                if (ids.Length == 0 || Same(ids, old.CpuSetIds)) return;
                record = record with { OriginalCpuSetIds = old.CpuSetIds, AppliedCpuSetIds = ids };
            }
            else
            {
                ulong mask = old.AffinityMask;
                for (int i = 0; i < r.ReduceCoresBy && (mask & (mask - 1)) != 0; i++) mask &= mask - 1;
                if (mask == 0 || mask == old.AffinityMask) return;
                record = record with { OriginalAffinityMask = old.AffinityMask, AppliedAffinityMask = mask };
            }
            state.LimitUntil = now + 1000L * r.RestrictSeconds;
            state.LimitCooldown = r.CooldownSeconds;
            ApplyTemporary(p, record, r.Id);
            break;
        }
    }

    private void ProBalance(Candidate row, Target state, long now, double? total, bool background)
    {
        var p = row.Process;
        var b = _config.ProBalance;
        bool eligible = b.Enabled && background && !row.Exempt &&
            (!b.ExcludeServices || (p.Category != "service" && string.IsNullOrEmpty(p.ServicesSummary)));
        if (_active.TryGetValue((Id(p), Balance), out var active))
        {
            if (!Owned(active)) return;
            bool totalLow = state.Held("restoreTotal", total is double t && t < b.RestoreTotalThresholdPct, now, b.RestoreHoldSec);
            bool processLow = state.Held("restoreProcess", !p.RatesPending && p.CpuPct < b.ProcessCpuThresholdPct, now, b.RestoreHoldSec);
            if (!eligible || totalLow || processLow)
            {
                if (Restore(active)) state.BalanceAfter = now + 1000L * b.CooldownSec;
                state.Holds.Remove("restoreTotal");
                state.Holds.Remove("restoreProcess");
            }
            return;
        }
        if (!state.Held("balance", eligible && !p.RatesPending && now >= state.BalanceAfter && total is double value && value >= b.CpuTotalThresholdPct &&
            p.CpuPct >= b.ProcessCpuThresholdPct, now, b.TriggerHoldSec)) return;
        state.Holds.Remove("balance");
        state.BalanceAfter = now + 60000;
        var old = _control.TryReadCurrentControlState(p.Pid, p.CreateTime);
        if (old == null) return;
        var record = NewRecord(p, Balance, now);
        if (b.Action != "ecore" && Level(old.PriorityClass) != null && old.PriorityClass != IDLE_PRIORITY_CLASS)
        {
            uint priority = b.Action == "idle" ? IDLE_PRIORITY_CLASS : BELOW_NORMAL_PRIORITY_CLASS;
            if (priority != old.PriorityClass)
                record = record with { OriginalPriorityClass = old.PriorityClass, AppliedPriorityClass = priority };
        }
        if (b.Action is "ecore" or "both" && (!_active.TryGetValue((Id(p), Limit), out var owner) ||
            owner.AppliedCpuSetIds == null))
        {
            var sets = EfficiencySets();
            if (sets.Length > 0 && !Same(old.CpuSetIds, sets))
                record = record with { OriginalCpuSetIds = old.CpuSetIds, AppliedCpuSetIds = sets };
        }
        if ((record.AppliedPriorityClass != null || record.AppliedCpuSetIds != null) &&
            ApplyTemporary(p, record, "")) _balanceCount++;
    }

    private void Forget(GovernanceRestraintRecord r)
    {
        _ledger.RemoveRestraint(r.Pid, r.CreateTime, r.Owner);
        _active.Remove(((r.Pid, r.CreateTime), r.Owner));
        if (r.Owner == WatchOwner && _targets.TryGetValue((r.Pid, r.CreateTime), out var t))
            t.WatchdogIoRuleId = null;
    }

    private bool Restore(GovernanceRestraintRecord r)
    {
        try
        {
            if (_control.HasExited(r.Pid, r.CreateTime)) { Forget(r); return true; }
            var pending = r;
            bool RestoreOne(Func<GovernanceControlState, bool> original,
                Func<GovernanceControlState, bool> applied, GovernanceCommand cmd, bool released,
                Action release, Func<GovernanceControlState, bool>? readable = null)
            {
                var state = _control.TryReadCurrentControlState(r.Pid, r.CreateTime);
                if (state == null || (readable != null && !readable(state))) return false;
                if (original(state)) { release(); return true; }
                if (released) return false;
                if (!applied(state)) { release(); return false; }
                if (!_control.Apply(r.Pid, r.CreateTime, cmd).Ok) return false;
                if (_control.TryReadCurrentControlState(r.Pid, r.CreateTime) is not { } check || !original(check))
                    return false;
                release();
                return true;
            }
            bool ok = true;
            if (r.OriginalPriorityClass is uint pri)
                ok &= Level(pri) is string level && RestoreOne(x => x.PriorityClass == pri,
                    x => x.PriorityClass == r.AppliedPriorityClass, new("priority", level), r.PriorityReleased,
                    () => pending = pending with { PriorityReleased = true });
            if (r.OriginalAffinityMask is ulong mask)
                ok &= RestoreOne(x => x.AffinityMask == mask, x => x.AffinityMask == r.AppliedAffinityMask,
                    new("affinity", Mask: mask), r.AffinityReleased,
                    () => pending = pending with { AffinityReleased = true });
            if (r.OriginalCpuSetIds is { } ids)
                ok &= ids.All(_uniqueSetIds.Contains) &&
                    RestoreOne(x => Same(x.CpuSetIds, ids), x => Same(x.CpuSetIds, r.AppliedCpuSetIds!),
                        new("sets", Sets: ids), r.CpuSetsReleased,
                        () => pending = pending with { CpuSetsReleased = true });
            if (r.OriginalIoPriority is int origIo)
                ok &= origIo is >= 1 and <= 3 && RestoreOne(
                    x => x.IoPriority == origIo, x => x.IoPriority == r.AppliedIoPriority,
                    new("io", Value: origIo), r.IoPriorityReleased,
                    () => pending = pending with { IoPriorityReleased = true },
                    readable: x => x.IoPriority.HasValue);
            if (ok) Forget(r);
            else if (pending != r)
            {
                _ledger.UpsertRestraint(pending);
                _active[((r.Pid, r.CreateTime), r.Owner)] = pending;
            }
            _log.Record(r.Owner, r.ProcessName, r.Pid, "", "restore", ok ? "SUCCESS" : "RETAINED",
                ok ? "" : "未确认恢复或当前值已改变，保留记录");
            return ok;
        }
        catch (Exception ex) { Error("restore", ex); return false; }
    }

    public void RecoverOrphanedStateFromLedger()
    {
        lock (_writer)
        {
            if (_queue != null || _disposed) return;
            foreach (var r in _ledger.GetSnapshot().Restraints) _active[((r.Pid, r.CreateTime), r.Owner)] = r;
            RestoreAll();
            Publish();
        }
    }

    public ActiveWatchdogIoInfo? TryGetActiveWatchdogIo(uint pid, long createTime)
    {
        if (pid == 0 || createTime <= 0) return null;
        lock (_writer)
        {
            if (_disposed || !_active.TryGetValue(((pid, createTime), WatchOwner), out var r) ||
                !Owned(r) || r.OriginalIoPriority is not int orig || r.AppliedIoPriority is not int ap)
                return null;
            string ruleId = _targets.TryGetValue((pid, createTime), out var t) ? t.WatchdogIoRuleId ?? "" : "";
            return new(ruleId, orig, ap);
        }
    }

    public bool RestoreWatchdog(uint pid, long createTime)
    {
        if (pid == 0 || createTime <= 0) return false;
        lock (_writer)
        {
            if (_disposed || !_active.TryGetValue(((pid, createTime), WatchOwner), out var r)) return false;
            string? ruleId = _targets.TryGetValue((pid, createTime), out var t) ? t.WatchdogIoRuleId : null;
            bool ok = Restore(r);
            if (ok && t != null && !string.IsNullOrEmpty(ruleId))
            {
                t.SuppressedWatchdogRules.Add(ruleId);
                t.Holds.Remove("wr:" + ruleId);
                t.WatchdogIoRuleId = null;
            }
            Publish();
            return ok;
        }
    }

    public void RestoreProBalanceNow()
    {
        lock (_writer)
        {
            if (_disposed) return;
            foreach (var r in _active.Values.Where(r => r.Owner == Balance).ToArray())
                if (Restore(r) && _targets.TryGetValue((r.Pid, r.CreateTime), out var state))
                {
                    state.BalanceAfter = _clock() + _config.ProBalance.CooldownSec * 1000L;
                    state.Holds.Clear();
                }
            Publish();
        }
    }

    private void RestoreAll()
    {
        foreach (var r in _active.Values.ToArray()) Restore(r);
        ManagePower(false);
    }

    private void ManagePower(bool requested)
    {
        try
        {
            if (requested && _performanceSession) return;
            if (!requested && !_performanceSession && !_powerActive &&
                _ledger.GetSnapshot().OriginalPowerPlanGuid == null) return;
            _performanceSession = requested;
            var ledger = _ledger.GetSnapshot();
            if (ledger.OriginalPowerPlanGuid != null)
            {
                if (requested) return; // Unresolved recovery must never be overwritten.
                RestorePower(ledger);
                return;
            }
            if (!requested) return;
            var plans = _power.ListPowerPlans();
            var target = Guid.TryParse(_config.PerformanceMode.TargetPlanGuid, out var configured)
                ? configured : PowerPlanManager.FindBestPerformancePlanGuid(plans);
            var plan = plans.FirstOrDefault(p => Guid.TryParse(p.Guid, out var id) && id == target);
            if (plan == null || !target.HasValue || _power.GetActivePowerPlanGuid() is not Guid original ||
                !plans.Any(p => Guid.TryParse(p.Guid, out var id) && id == original))
            {
                _log.Record("PerformanceMode", "", 0, "", "switch", "FAILED", "电源方案不可用");
                return;
            }
            if (original != target)
            {
                _ledger.SetPowerPlanState(original, target.Value);
                if (_power.GetActivePowerPlanGuid() != original || !Fresh(_lastTime) ||
                    !_power.SetActivePowerPlan(target.Value, out _) || _power.GetActivePowerPlanGuid() != target)
                {
                    _log.Record("PerformanceMode", "", 0, "", "switch", "FAILED", "切换未确认");
                    return;
                }
            }
            _powerActive = true;
            _powerName = plan.Name;
            _log.Record("PerformanceMode", "", 0, "", "switch", "SUCCESS", plan.Name);
        }
        catch (Exception ex) { Error("power", ex); }
        finally
        {
            if (!requested) { _powerActive = false; _powerName = ""; }
        }
    }

    private void RestorePower(GovernanceRecoveryState state)
    {
        if (!Guid.TryParse(state.OriginalPowerPlanGuid, out var original) ||
            !Guid.TryParse(state.ActiveTargetPowerPlanGuid, out var applied)) return;
        var plans = _power.ListPowerPlans();
        bool Known(Guid id) => plans.Any(p => Guid.TryParse(p.Guid, out var value) && id == value);
        var current = _power.GetActivePowerPlanGuid();
        if (current == null) return;
        if (current != applied && current != original)
        {
            _ledger.ClearPowerPlanState();
            _log.Record("PerformanceMode", "", 0, "", "restore", "SKIPPED", "用户已切换电源方案");
            return;
        }
        bool ok = current == original || (Known(original) && Known(applied) &&
            _power.GetActivePowerPlanGuid() == applied && _power.SetActivePowerPlan(original, out _) &&
            _power.GetActivePowerPlanGuid() == original);
        if (ok) _ledger.ClearPowerPlanState();
        _log.Record("PerformanceMode", "", 0, "", "restore", ok ? "SUCCESS" : "RETAINED", "");
    }
}
