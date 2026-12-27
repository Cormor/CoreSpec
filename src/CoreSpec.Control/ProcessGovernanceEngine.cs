using System.Globalization;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using static CoreSpec.Native.NativeConstants;
using Key = System.ValueTuple<uint, long>;

namespace CoreSpec.Control;

public sealed record GovernanceControlState(
    uint PriorityClass, ulong AffinityMask, uint[] CpuSetIds, int? IoPriority = 2, ulong SystemAffinityMask = 0,
    int? MemoryPriority = null, bool? PriorityBoostDisabled = null, bool? EcoMode = null, ushort? AffinityGroup = null);
public sealed record GovernanceCommand(string Action, string? Priority = null, int Value = 0,
    ulong Mask = 0, uint[]? Sets = null, ushort? Group = null);

public interface IGovernanceControlAdapter
{
    GovernanceControlState? TryReadCurrentControlState(uint pid, long ct);
    GovernanceControlState? TryReadCurrentControlState(uint pid, long ct, bool allowCrossScope) =>
        TryReadCurrentControlState(pid, ct);
    string? TryQueryVerifiedExePath(uint pid, long ct);
    string? TryQueryVerifiedExePath(uint pid, long ct, bool allowCrossScope) =>
        TryQueryVerifiedExePath(pid, ct);
    ControlActionResult Apply(uint pid, long ct, GovernanceCommand command);
    ControlActionResult Apply(uint pid, long ct, GovernanceCommand command, bool allowCrossScope) =>
        Apply(pid, ct, command);
    bool HasExited(uint pid, long ct) => false;
    /// <summary>Creation time and verified image path of a just-started process, or null.</summary>
    (long CreateTime, string Path)? TryIdentifyNewProcess(uint pid) => null;
    (long CreateTime, string Path)? TryIdentifyNewProcess(uint pid, bool allowCrossScope) =>
        TryIdentifyNewProcess(pid);
    /// <summary>Returns verified (ParentPid, ParentCreateTime) for an instance if ancestorCt &lt;= expectedCreateTime.</summary>
    (uint ParentPid, long CreateTime)? TryGetParentProcess(uint pid, long expectedCreateTime) => null;
    bool TryAcquireVerifiedMediumToken(out IntPtr token);
    bool LaunchDeElevatedNoFocus(string path, IntPtr token);
    void ReleaseToken(IntPtr token);
    void PruneVerifiedPathCache(IReadOnlySet<(uint Pid, long CreateTime)> alive) { }
    void InvalidateVerifiedPathCache() { }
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
    private static readonly Lazy<(byte[]? UserSid, uint SessionId)> SelfIdentity = new(CaptureSelfIdentity);
    private readonly record struct CachedPathEntry(string? Path, long ExpiresAtTickMs);
    private const int MaxVerifiedPathCacheEntries = 4096;
    private const long TransientScopeCacheTtlMs = 60_000;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(uint Pid, long CreateTime, bool AllowCrossScope), CachedPathEntry> _verifiedPathCache = new();

    private static unsafe (byte[]? UserSid, uint SessionId) CaptureSelfIdentity()
    {
        if (!Kernel32Api.ProcessIdToSessionId((uint)Environment.ProcessId, out uint sessionId))
            return (null, 0);
        if (!Advapi32Api.OpenProcessToken(Kernel32Api.GetCurrentProcess(), TOKEN_QUERY, out var selfToken))
            return (null, sessionId);
        try
        {
            byte* buf = stackalloc byte[128];
            if (!Advapi32Api.GetTokenInformation(selfToken, TokenUser, (IntPtr)buf, 128, out _))
                return (null, sessionId);
            IntPtr sidPtr = ((TOKEN_USER*)buf)->User.Sid;
            if (sidPtr == IntPtr.Zero) return (null, sessionId);
            uint len = Advapi32Api.GetLengthSid(sidPtr);
            if (len is 0 or > 128) return (null, sessionId);
            var copy = new byte[len];
            Marshal.Copy(sidPtr, copy, 0, (int)len);
            return (copy, sessionId);
        }
        finally { Kernel32Api.CloseHandle(selfToken); }
    }

    internal int VerifiedPathCacheCountForTest => _verifiedPathCache.Count;

    public void InvalidateVerifiedPathCache() => _verifiedPathCache.Clear();

    public void PruneVerifiedPathCache(IReadOnlySet<(uint Pid, long CreateTime)> alive)
    {
        if (_verifiedPathCache.Count == 0) return;
        long nowTick = Environment.TickCount64;
        foreach (var kv in _verifiedPathCache)
        {
            if (!alive.Contains((kv.Key.Pid, kv.Key.CreateTime)) ||
                (kv.Value.ExpiresAtTickMs != long.MaxValue && nowTick >= kv.Value.ExpiresAtTickMs))
            {
                _verifiedPathCache.TryRemove(kv.Key, out _);
            }
        }
    }

    private static unsafe T? Verified<T>(uint pid, long ct, Func<IntPtr, string, uint, T?> read,
        out string? scope, uint access = 0, bool allowCrossScope = false, bool forWrite = false) where T : class
    {
        scope = null;
        if (pid == Environment.ProcessId) { scope = ProcessGovernanceEngine.ScopeSelf; return null; }
        if (ct <= 0 || pid <= 4) return null;
        var h = Kernel32Api.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | access, false, pid);
        if (h == IntPtr.Zero)
        {
            if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED)
                scope = allowCrossScope && forWrite && !SelfElevated.Value
                    ? ProcessGovernanceEngine.ScopeNeedsAdmin
                    : ProcessGovernanceEngine.ScopeDenied;
            return null;
        }
        try
        {
            char* buf = stackalloc char[1024];
            uint n = 1024, integrity = 0;
            if (!Kernel32Api.GetProcessTimes(h, out var start, out _, out _, out _) || start.ToInt64() != ct ||
                !Kernel32Api.IsProcessCritical(h, out bool critical)) return null;
            if (critical) { scope = ProcessGovernanceEngine.ScopeCritical; return null; }
            if (!Kernel32Api.QueryFullProcessImageNameW(h, 0, buf, ref n) || n == 0) return null;
            string path = new(buf, 0, (int)n);
            if (string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            { scope = ProcessGovernanceEngine.ScopeSelf; return null; }
            if (ProcessGovernanceEngine.Protected(pid, Path.GetFileName(path)))
            { scope = ProcessGovernanceEngine.ScopeProtected; return null; }

            bool checkScope = !allowCrossScope || (forWrite && !SelfElevated.Value);
            if (checkScope)
            {
                var self = SelfIdentity.Value;
                if (self.UserSid == null) return null;
                uint own = self.SessionId;
                if (!Kernel32Api.ProcessIdToSessionId(pid, out var session)) return null;
                if (own != session)
                {
                    scope = allowCrossScope ? ProcessGovernanceEngine.ScopeNeedsAdmin : ProcessGovernanceEngine.ScopeOtherSession;
                    return null;
                }
                if (!Advapi32Api.OpenProcessToken(h, TOKEN_QUERY, out var token))
                {
                    if (Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED)
                        scope = allowCrossScope ? ProcessGovernanceEngine.ScopeNeedsAdmin : ProcessGovernanceEngine.ScopeDenied;
                    return null;
                }
                try
                {
                    byte* userBuf = stackalloc byte[128];
                    if (!Advapi32Api.GetTokenInformation(token, TokenUser, (IntPtr)userBuf, 128, out _)) return null;
                    IntPtr targetSid = ((TOKEN_USER*)userBuf)->User.Sid;
                    if (targetSid == IntPtr.Zero) return null;
                    fixed (byte* ownSidPtr = self.UserSid)
                    {
                        if (!Advapi32Api.EqualSid(targetSid, (IntPtr)ownSidPtr))
                        {
                            scope = allowCrossScope ? ProcessGovernanceEngine.ScopeNeedsAdmin : ProcessGovernanceEngine.ScopeOtherUser;
                            return null;
                        }
                    }
                    byte* data = stackalloc byte[128];
                    uint sid = 0;
                    if (!Advapi32Api.GetTokenInformation(token, TokenSessionId, (IntPtr)(&sid), 4, out _)) return null;
                    if (sid != own)
                    {
                        scope = allowCrossScope ? ProcessGovernanceEngine.ScopeNeedsAdmin : ProcessGovernanceEngine.ScopeOtherSession;
                        return null;
                    }
                    if (!Advapi32Api.GetTokenInformation(token, TokenIntegrityLevel, (IntPtr)data, 128, out _)) return null;
                    var label = ((TOKEN_MANDATORY_LABEL*)data)->Label.Sid;
                    var count = Advapi32Api.GetSidSubAuthorityCount(label);
                    if (count == IntPtr.Zero || Marshal.ReadByte(count) == 0) return null;
                    var rid = Advapi32Api.GetSidSubAuthority(label, (uint)Marshal.ReadByte(count) - 1);
                    if (rid == IntPtr.Zero) return null;
                    integrity = (uint)Marshal.ReadInt32(rid);
                    // Same-user administrator processes are in scope (up to High); System and above require ForceScope.
                    if (integrity > SECURITY_MANDATORY_HIGH_RID)
                    {
                        scope = allowCrossScope ? ProcessGovernanceEngine.ScopeNeedsAdmin : ProcessGovernanceEngine.ScopeElevated;
                        return null;
                    }
                    // A standard-rights CoreSpec cannot write to them; say so instead of retrying.
                    if (integrity > SECURITY_MANDATORY_MEDIUM_RID && !SelfElevated.Value)
                    { scope = ProcessGovernanceEngine.ScopeNeedsAdmin; return null; }
                }
                finally { Kernel32Api.CloseHandle(token); }
            }
            return read(h, path, integrity);
        }
        finally { Kernel32Api.CloseHandle(h); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInfo
    {
        public IntPtr ExitStatus;
        public IntPtr PebBaseAddress;
        public nuint AffinityMask;
        public IntPtr BasePriority;
        public nuint UniqueProcessId;
        public nuint InheritedFromUniqueProcessId;
    }

    public unsafe (uint ParentPid, long CreateTime)? TryGetParentProcess(uint pid, long expectedCreateTime)
    {
        if (pid <= 4 || expectedCreateTime <= 0) return null;
        IntPtr h = Kernel32Api.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        uint parentPid;
        try
        {
            if (!Kernel32Api.GetProcessTimes(h, out var start, out _, out _, out _) ||
                start.ToInt64() != expectedCreateTime)
                return null;

            ProcessBasicInfo pbi = default;
            int status = NtApi.NtQueryInformationProcess(
                h, 0 /* ProcessBasicInformation */,
                (IntPtr)(&pbi), (uint)sizeof(ProcessBasicInfo), out _);
            if (status != STATUS_SUCCESS) return null;
            ulong rawParent = pbi.InheritedFromUniqueProcessId;
            if (rawParent == 0 || rawParent > uint.MaxValue) return null;
            parentPid = (uint)rawParent;
        }
        finally { Kernel32Api.CloseHandle(h); }

        if (parentPid == pid || parentPid <= 4) return null;
        IntPtr hp = Kernel32Api.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, parentPid);
        if (hp == IntPtr.Zero) return null;
        try
        {
            if (!Kernel32Api.GetProcessTimes(hp, out var parentStart, out _, out _, out _))
                return null;
            long parentCt = parentStart.ToInt64();
            if (parentCt <= 0 || parentCt > expectedCreateTime) return null;
            return (parentPid, parentCt);
        }
        finally { Kernel32Api.CloseHandle(hp); }
    }

    public (long CreateTime, string Path)? TryIdentifyNewProcess(uint pid) => TryIdentifyNewProcess(pid, false);
    public (long CreateTime, string Path)? TryIdentifyNewProcess(uint pid, bool allowCrossScope)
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
        return TryQueryVerifiedExePath(pid, ct, allowCrossScope) is string path ? (ct, path) : null;
    }

    public string? TryQueryVerifiedExePath(uint pid, long ct) => TryQueryVerifiedExePath(pid, ct, false);
    public string? TryQueryVerifiedExePath(uint pid, long ct, bool allowCrossScope)
    {
        if (ct <= 0 || pid <= 4 || pid == Environment.ProcessId) return null;
        var key = (pid, ct, allowCrossScope);
        long nowTick = Environment.TickCount64;
        if (_verifiedPathCache.TryGetValue(key, out var cached) &&
            (cached.ExpiresAtTickMs == long.MaxValue || nowTick < cached.ExpiresAtTickMs))
        {
            return cached.Path;
        }

        string? result = Verified(pid, ct, (_, path, _) => path, out string? scope, allowCrossScope: allowCrossScope);
        if (result != null)
        {
            CacheVerifiedPath(key, new CachedPathEntry(result, long.MaxValue));
        }
        else if (scope != null)
        {
            long ttl = ProcessGovernanceEngine.ScopeReprobeMs(scope) < 0
                ? long.MaxValue
                : nowTick + TransientScopeCacheTtlMs;
            CacheVerifiedPath(key, new CachedPathEntry(null, ttl));
        }
        return result;
    }

    private void CacheVerifiedPath((uint Pid, long CreateTime, bool AllowCrossScope) key, CachedPathEntry entry)
    {
        if (_verifiedPathCache.Count >= MaxVerifiedPathCacheEntries && !_verifiedPathCache.ContainsKey(key))
        {
            long nowTick = Environment.TickCount64;
            foreach (var kv in _verifiedPathCache)
            {
                if (kv.Value.ExpiresAtTickMs != long.MaxValue && nowTick >= kv.Value.ExpiresAtTickMs)
                    _verifiedPathCache.TryRemove(kv.Key, out _);
            }
            if (_verifiedPathCache.Count >= MaxVerifiedPathCacheEntries)
                _verifiedPathCache.Clear();
        }
        _verifiedPathCache[key] = entry;
    }
    public GovernanceControlState? TryReadCurrentControlState(uint pid, long ct) =>
        TryReadCurrentControlState(pid, ct, false);
    public GovernanceControlState? TryReadCurrentControlState(uint pid, long ct, bool allowCrossScope) =>
        Verified<GovernanceControlState>(pid, ct, (h, _, _) =>
        {
            uint priority = Kernel32Api.GetPriorityClass(h);
            if (priority == 0 || !Kernel32Api.GetProcessAffinityMask(h, out var mask, out var sysMask)) return null;
            var ids = ProcessMetadataCache.QueryDefaultCpuSets(h);
            if (ids == null) return null;
            var throttle = new PROCESS_POWER_THROTTLING_STATE { Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION };
            bool? eco = Kernel32Api.GetProcessInformation(h, ProcessPowerThrottling, ref throttle,
                (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>())
                ? (throttle.StateMask & 1) != 0 : null;
            return new(priority, mask, ids, ProcessMetadataCache.QueryIoPriority(h), sysMask,
                ProcessMetadataCache.QueryMemoryPriority(h), ProcessMetadataCache.QueryPriorityBoostDisabled(h), eco);
        }, out _, allowCrossScope: allowCrossScope);

    public ControlActionResult Apply(uint pid, long ct, GovernanceCommand command) =>
        Apply(pid, ct, command, false);
    public ControlActionResult Apply(uint pid, long ct, GovernanceCommand command, bool allowCrossScope) =>
        Verified<ControlActionResult>(pid, ct, (h, path, integrity) =>
        {
            string name = Path.GetFileName(path);
            var c = _controller;
            bool reqScope = !allowCrossScope;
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
                case "priority": return c.SetPriority(pid, ct, command.Priority!, name, true, reqScope);
                case "io": return Confirm(c.SetIoPriority(pid, ct, command.Value, name, true, reqScope),
                    () => ProcessMetadataCache.QueryIoPriority(h) == command.Value);
                case "memory": return Confirm(c.SetMemoryPriority(pid, ct, (uint)command.Value, name, true, reqScope),
                    () => ProcessMetadataCache.QueryMemoryPriority(h) == command.Value);
                case "boost": return Confirm(c.SetPriorityBoost(pid, ct, command.Value != 0, name, true, reqScope),
                    () => ProcessMetadataCache.QueryPriorityBoostDisabled(h) == (command.Value != 0));
                case "eco": return Confirm(c.SetEcoMode(pid, ct, command.Value != 0, name, true, reqScope), EcoVerified);
                case "affinity": return c.SetAffinity(pid, ct, command.Mask, name, true, reqScope, command.Group);
                case "gpu_priority":
                    return command.Value is < 0 or > 3 || ProcessClassifier.IsGpuPriorityProtected(pid, name)
                        ? ControlActionResult.Fail("BLOCKED_PROTECTED", 0, "受保护目标或非法 GPU 永久档位")
                        : c.SetGpuPriority(pid, ct, command.Value, confirmedRealtime: false, displayName: name, requireAutoGovernanceScope: reqScope);
                case "sets": return c.SetCpuSets(pid, ct, command.Sets, name, true, reqScope);
                case "trim_ws": return c.TrimWorkingSet(pid, ct, name, true, reqScope);
                case "terminate": return c.TerminateProcess(pid, ct, name, true, reqScope);
                case "restart":
                    if (allowCrossScope)
                        return ControlActionResult.Fail("RESTART_ELEVATED", 0, "强制启用目标不支持自动重启，未结束进程");
                    if (path != command.Priority || !ProcessGovernanceEngine.SafeExe(path)) return null;
                    // Relaunch uses a standard-rights token. Never end an administrator process
                    // that cannot come back with its original rights.
                    if (integrity > SECURITY_MANDATORY_MEDIUM_RID)
                        return ControlActionResult.Fail("RESTART_ELEVATED", 0, "无法以原有管理员权限重启，未结束进程");
                    var kill = c.TerminateProcess(pid, ct, name, true, reqScope);
                    return kill.Ok && Kernel32Api.WaitForSingleObject(h, 3000) != 0
                        ? ControlActionResult.Fail("EXIT_UNCONFIRMED", 0, "无法确认退出") : kill;
                case "suspend":
                    if (c.Ledger.LoadAll().Any(x => x.Pid == pid && x.CreateTime == ct)) return null;
                    var result = c.SuspendProcess(pid, ct, name, true, reqScope);
                    if (!result.Ok || new SuspendedLedgerStore(c.Ledger.FilePath).LoadAll()
                        .Any(x => x.Pid == pid && x.CreateTime == ct)) return result;
                    c.ResumeProcess(pid, ct, name, true, reqScope);
                    return ControlActionResult.Fail("LEDGER_FAILED", 0, "挂起账本写入失败");
                default: return null;
            }
        }, out var scope, command.Action == "restart" ? 0x00100000u : 0, allowCrossScope: allowCrossScope, forWrite: true) ??
        (scope != null
            ? ControlActionResult.Fail(scope, 0, ProcessGovernanceEngine.ScopeReason(scope))
            : ControlActionResult.Fail("UNVERIFIED", 0, "未通过自动治理安全校验"));
}

public sealed class ProcessGovernanceEngine : IDisposable, IAsyncDisposable
{
    private const string Balance = "ProBalance", Limit = "CpuLimiter", WatchOwner = "Watchdog";
    public const string ScopeSelf = "SCOPE_SELF", ScopeElevated = "SCOPE_ELEVATED", ScopeOtherUser = "SCOPE_OTHER_USER",
        ScopeOtherSession = "SCOPE_OTHER_SESSION", ScopeCritical = "SCOPE_CRITICAL",
        ScopeProtected = "SCOPE_PROTECTED", ScopeDenied = "SCOPE_DENIED", ScopeNeedsAdmin = "SCOPE_NEEDS_ADMIN";
    internal static bool IsScope(string? code) => code is ScopeSelf or ScopeElevated or ScopeOtherUser or ScopeOtherSession
        or ScopeCritical or ScopeProtected or ScopeDenied or ScopeNeedsAdmin;
    // -1: fixed for the lifetime of the process instance. Access stripping and the critical flag
    // can change at run time, so those are re-probed after a long back-off.
    internal const string RepeatedUnverified = "UNVERIFIED_REPEATED";
    internal const int RepeatedUnverifiedRounds = 5;
    internal static long ScopeReprobeMs(string code) =>
        code is ScopeDenied or ScopeCritical or RepeatedUnverified ? 600000 : -1;
    public static string ScopeReason(string code) => code switch
    {
        ScopeSelf => "核鉴自身及内嵌界面进程（防界面死锁 · 永久锁定，强制启用不生效）",
        ScopeElevated => "目标以 SYSTEM 或更高完整性级别运行，超出自动治理范围",
        ScopeNeedsAdmin => "核鉴未以管理员身份运行，无法调整管理员或跨用户/系统进程",
        ScopeOtherUser => "目标属于其他用户或系统账户，超出自动治理范围",
        ScopeOtherSession => "目标运行在其他会话（如系统服务），超出自动治理范围",
        ScopeCritical => "系统关键进程（永久锁定，强制启用不生效）",
        ScopeProtected => "系统核心保护进程（永久锁定，强制启用不生效）",
        ScopeDenied => "系统拒绝访问目标进程",
        RepeatedUnverified => "连续 5 次无法核实目标身份或状态（如 vmmem 等特殊进程）",
        _ => code
    };
    public static string BuildHardProtectedDetail(ProcessEntry p) =>
        ProcessClassifier.IsRestartableShellL1(p.Name)
            ? "桌面外壳进程（永久锁定，强制启用不生效）"
            : ScopeReason(ScopeProtected);
    private readonly IGovernanceControlAdapter _control;
    private readonly IPowerPlanAdapter _power;
    private readonly IForegroundProcessProvider _foreground;
    private readonly GovernanceRecoveryLedger _ledger;
    private readonly GovernanceActionLog _log;
    private readonly Func<long> _clock;
    private readonly IReadOnlyList<CoreTopologyInfo> _cores;
    private readonly HashSet<uint> _uniqueSetIds;
    private readonly Lazy<uint[][]> _instanceSets;
    private readonly record struct EngineWorkItem(GovernanceInputSnapshot? Frame, bool IsConfigRecalc);

    private readonly object _writer = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private volatile Channel<EngineWorkItem>? _queue;
    private Task _reader = Task.CompletedTask;
    private bool _foregroundStarted;
    private bool _disposed;
    private GovernanceConfig _config = new();
    private CompiledGovernanceRuleSet _compiled = new(new GovernanceConfig());
    private GovernanceInputSnapshot? _lastAsyncFrame;
    private long _lastSeq = -1, _lastTime, _revision, _balanceCount, _trimCount;
    private double _mem;
    private bool _performanceSession, _powerActive;
    private string _powerName = "";
    private int _matchedInstanceCount, _appliedInstanceCount, _skippedInstanceCount;
    private volatile GovernanceSummarySnapshot _summary = new(false, false, 0, 0, false, 0, false, "", 0, 0, 0, 0);

    /// <summary>Raised after a frame or fast-start event finishes updating engine target state.</summary>
    public event Action? EngineFrameProcessed;

    /// <summary>
    /// Raised when governance applies, observes, or restores a verified hard affinity mask for a process.
    /// Lock order: _writer -> SystemTelemetryEngine._stateLock (strictly unidirectional).
    /// </summary>
    public event Action<uint, long, ulong>? ProcessAffinityUpdated;

    private void NotifyAffinityUpdated(uint pid, long createTime, ulong affinityMask)
    {
        if (pid <= 4 || createTime <= 0 || affinityMask == 0) return;
        try { ProcessAffinityUpdated?.Invoke(pid, createTime, affinityMask); } catch { }
    }

    public long ConfigRevision => Interlocked.Read(ref _revision);

    private sealed class Target
    {
        public long Revision = -1, Retry, TrimAfter, BalanceAfter, LimitAfter, LimitUntil;
        public int LimitCooldown;
        public int Slot = -1;
        public string ProcessName = "";
        public string? VerifiedPath;
        public string? AppliedRuleId, AppliedSetsRuleId, WatchdogIoRuleId, ActiveLimiterRuleId;
        public ulong? AppliedHardAffinityMask;
        public ushort? AppliedAffinityGroup;
        public uint[]? AppliedSets;
        public bool AppliedWithForceScope;
        public long Born, CalibrateAfter;
        public bool CalibrateStopped;
        // Instance-level scope gate result (SCOPE_*) and when it may be re-probed.
        public string? Scope;
        public long ScopeRetry;
        public bool ScopeCrossScopeAttempted;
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
    private int _webviewInitRefCount;
    private long _webviewInitDeadlineMs;
    private uint _ownedBrowserPid;
    private const long WebViewInitWatchdogMs = 15_000;
    private const int MaxOwnedParentChainHops = 4;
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
        _config = GovernanceStore.NormalizePreservingQuarantined(config);
        _compiled = GovernanceRuleMatcher.Compile(_config);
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
            _config.Rules.Count(r => r.Enabled && !r.IsQuarantined),
            _config.CpuLimiterRules.Count(r => r.Enabled && !r.IsQuarantined),
            _config.WatchdogRules.Count(r => r.Enabled && !r.IsQuarantined), _log.Count,
            _matchedInstanceCount, _appliedInstanceCount, _skippedInstanceCount);
    }
    internal static bool NeedsForegroundHook(GovernanceConfig config) =>
        config.MasterEnabled &&
        ((config.ProBalance.Enabled && config.ProBalance.ExcludeForeground) ||
         (config.SmartTrim.Enabled && config.SmartTrim.ExcludeForeground));

    private void Start()
    {
        Publish();
        if (!_config.MasterEnabled) return;
        if (NeedsForegroundHook(_config))
        {
            _foreground.Start();
            _foregroundStarted = true;
        }
        var queue = Channel.CreateBounded<EngineWorkItem>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true
        });
        _reader = Task.Run(async () =>
        {
            await foreach (var item in queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                bool processed = false;
                lock (_writer)
                {
                    try
                    {
                        if (item.Frame != null)
                        {
                            ProcessFrame(item.Frame, item.IsConfigRecalc);
                            processed = true;
                        }
                    }
                    catch (Exception ex) { Error("snapshot", ex); }
                }
                if (processed)
                {
                    try { EngineFrameProcessed?.Invoke(); } catch { }
                }
            }
        });
        _queue = queue;
    }

    public void OnSnapshotCaptured(GovernanceInputSnapshot frame)
    {
        if (frame.IsCompleteProcessScan)
            Volatile.Write(ref _lastAsyncFrame, frame);
        _queue?.Writer.TryWrite(new EngineWorkItem(frame, IsConfigRecalc: false));
    }

    public void ProcessSnapshotForTest(GovernanceInputSnapshot frame)
    {
        lock (_writer) { if (_queue != null) ProcessFrame(frame, isConfigRecalc: false); }
    }

    internal void ProcessConfigRecalcForTest(GovernanceInputSnapshot frame)
    {
        lock (_writer) { if (_queue != null) ProcessFrame(frame, isConfigRecalc: true); }
    }

    // Detach first, complete this generation and wait without holding the writer lock.
    private async Task Drain()
    {
        var queue = _queue;
        _queue = null;
        queue?.Writer.TryComplete();
        await _reader.ConfigureAwait(false);
        if (_foregroundStarted)
        {
            _foregroundStarted = false;
            _foreground.Stop();
        }
    }

    public void ReloadConfig(GovernanceConfig config)
    {
        var next = GovernanceStore.NormalizePreservingQuarantined(config);
        var nextCompiled = GovernanceRuleMatcher.Compile(next);
        _lifecycle.Wait();
        try
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ProcessGovernanceEngine));
            Drain().GetAwaiter().GetResult();
            lock (_writer)
            {
                RestoreAll();
                // Deterministic cross-rule detached permanent target rollback (never relies on DropOldest queue).
                RestoreDetachedPermanentTargets(next, nextCompiled);
                _config = next;
                _compiled = nextCompiled;
                Interlocked.Increment(ref _revision);
                // Preserve fixed-lifetime scope codes on fresh Target objects so non-force edits
                // do not re-log hundreds of skipped system processes; all other dirty state is reset.
                var preservedScopes = new List<(Key Key, string Scope, long Retry, bool CrossTried)>();
                foreach (var kv in _targets)
                {
                    if (kv.Value.Scope is { } sc && ScopeReprobeMs(sc) < 0)
                        preservedScopes.Add((kv.Key, sc, kv.Value.ScopeRetry, kv.Value.ScopeCrossScopeAttempted));
                }
                _targets.Clear();
                foreach (var p in preservedScopes)
                    _targets[p.Key] = new Target { Scope = p.Scope, ScopeRetry = p.Retry, ScopeCrossScopeAttempted = p.CrossTried };
                _conflicts.Clear();
                _control.InvalidateVerifiedPathCache();
                _matchedInstanceCount = 0;
                _appliedInstanceCount = 0;
                _skippedInstanceCount = 0;
                var valid = next.WatchdogRules.Select(r => "w:" + r.Id)
                    .Concat(next.Rules.Select(r => "k:" + r.Id)).ToHashSet();
                foreach (var key in _budgets.Keys.Where(k => !valid.Contains(k)).ToArray()) _budgets.Remove(key);
                Start();
                var cachedFrame = Volatile.Read(ref _lastAsyncFrame);
                if (next.MasterEnabled && cachedFrame != null && cachedFrame.IsCompleteProcessScan && Fresh(cachedFrame.TimestampMs))
                    _queue?.Writer.TryWrite(new EngineWorkItem(cachedFrame, IsConfigRecalc: true));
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

    private void RestoreDetachedPermanentTargets(GovernanceConfig next, CompiledGovernanceRuleSet nextCompiled)
    {
        // MasterEnabled == false only restores temporary restraints (RestoreAll); never forcibly reverts permanent rules.
        if (!next.MasterEnabled) return;

        bool multiGroupHost = HasMultipleGroups();
        foreach (var (key, t) in _targets)
        {
            if (t.AppliedHardAffinityMask is null && t.AppliedSets is not { Length: > 0 }) continue;
            uint pid = key.Item1;
            long ct = key.Item2;
            if (_control.HasExited(pid, ct)) continue;

            string? path = t.VerifiedPath;
            if (string.IsNullOrEmpty(path))
            {
                path = _control.TryQueryVerifiedExePath(pid, ct, t.AppliedWithForceScope);
                if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(t.ProcessName) &&
                    !Path.GetFileName(path).Equals(t.ProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    path = null;
                }
            }

            // Safety guard: if path is unavailable and the next config has enabled path-based rules,
            // conservatively skip rollback so we do not falsely detach a still-matching path rule.
            if (string.IsNullOrEmpty(path) && nextCompiled.HasEnabledPathRules)
                continue;

            string name = !string.IsNullOrEmpty(t.ProcessName)
                ? t.ProcessName
                : (!string.IsNullOrEmpty(path) ? Path.GetFileName(path) : "");
            if (string.IsNullOrEmpty(name)) continue;

            var arb = GovernanceRuleArbiter.Evaluate(nextCompiled, name, path);
            var nextWinner = arb.PrimaryWinner?.Compiled.Rule as ProcessRule;
            bool forceFlag = t.AppliedWithForceScope;
            // If previously applied via ForceScope and the new winner no longer allows ForceScope,
            // check whether the target is reachable under standard scope; if not, it effectively detached.
            bool scopeDetached = forceFlag && nextWinner != null && !nextWinner.ForceScope &&
                _control.TryReadCurrentControlState(pid, ct, allowCrossScope: false) == null;

            // 1. Detached hard affinity rollback
            if (t.AppliedHardAffinityMask is ulong prevMask)
            {
                bool sameRuleHardToSoft = !string.IsNullOrEmpty(t.AppliedRuleId) &&
                    nextWinner != null &&
                    string.Equals(nextWinner.Id, t.AppliedRuleId, StringComparison.OrdinalIgnoreCase) &&
                    nextWinner.AffinityMask == null &&
                    !string.Equals(nextWinner.CpuSetMode, "none", StringComparison.OrdinalIgnoreCase);

                bool detachedAffinity = nextWinner == null || nextWinner.AffinityMask == null || scopeDetached;
                if (detachedAffinity)
                {
                    var cur = _control.TryReadCurrentControlState(pid, ct, forceFlag);
                    if (cur != null && cur.SystemAffinityMask != 0)
                    {
                        bool cannotVerifyMultiGroup = multiGroupHost && t.AppliedAffinityGroup != null &&
                            !sameRuleHardToSoft && cur.AffinityGroup != t.AppliedAffinityGroup;
                        if (cannotVerifyMultiGroup)
                        {
                            _log.Record("Always", name, pid, t.AppliedRuleId ?? "", "affinity", "SKIPPED",
                                "多处理器组无法核实同组亲和掩码，保守跳过脱离回退");
                        }
                        else if (cur.AffinityMask != prevMask)
                        {
                            if (cur.AffinityMask != 0) NotifyAffinityUpdated(pid, ct, cur.AffinityMask);
                            _log.Record("Always", name, pid, t.AppliedRuleId ?? "", "affinity", "SKIPPED",
                                "硬亲和已被外部修改，跳过脱离回退");
                        }
                        else
                        {
                            var res = _control.Apply(pid, ct, new("affinity", Mask: cur.SystemAffinityMask), forceFlag);
                            var rb = res.Ok ? _control.TryReadCurrentControlState(pid, ct, forceFlag) : null;
                            if (rb is { AffinityMask: > 0 }) NotifyAffinityUpdated(pid, ct, rb.AffinityMask);
                            bool confirmed = rb != null && rb.AffinityMask == cur.SystemAffinityMask;
                            _log.Record("Always", name, pid, t.AppliedRuleId ?? "", "affinity",
                                confirmed ? "SUCCESS" : "FAILED",
                                confirmed ? "脱离规则→恢复默认硬亲和" : (res.Ok ? "回读未确认" : res.ErrorCode));
                        }
                    }
                }
            }

            // 2. Detached permanent CPU Sets rollback (empty array clears default CPU Sets directly)
            if (t.AppliedSets is { Length: > 0 } prevSets)
            {
                bool detachedSets = nextWinner == null || scopeDetached ||
                    (string.Equals(nextWinner.CpuSetMode, "none", StringComparison.OrdinalIgnoreCase) && !nextWinner.InstanceBalance);
                bool tempOwnsSets = _active.Values.Any(r =>
                    r.Pid == pid && r.CreateTime == ct && Owned(r) && r.AppliedCpuSetIds != null);
                if (detachedSets && !tempOwnsSets)
                {
                    var cur = _control.TryReadCurrentControlState(pid, ct, forceFlag);
                    if (cur != null)
                    {
                        if (!Same(cur.CpuSetIds, prevSets))
                        {
                            if (cur.CpuSetIds.Length > 0)
                            {
                                _log.Record("Always", name, pid, t.AppliedSetsRuleId ?? "", "sets", "SKIPPED",
                                    "默认 CPU Sets 已被外部修改，跳过脱离回退");
                            }
                        }
                        else
                        {
                            var res = _control.Apply(pid, ct, new("sets", Sets: Array.Empty<uint>()), forceFlag);
                            bool confirmed = res.Ok &&
                                _control.TryReadCurrentControlState(pid, ct, forceFlag) is { } rb &&
                                rb.CpuSetIds.Length == 0;
                            _log.Record("Always", name, pid, t.AppliedSetsRuleId ?? "", "sets",
                                confirmed ? "SUCCESS" : "FAILED",
                                confirmed ? "脱离规则→清除默认软核" : (res.Ok ? "回读未确认" : res.ErrorCode));
                        }
                    }
                }
            }
        }
    }

    private void Error(string action, Exception ex) =>
        _log.Record("Engine", "", 0, "", action, "FAILED", ex.GetType().Name);

    public static bool Protected(uint pid, string name) =>
        pid == Environment.ProcessId || pid <= 4 || ProcessClassifier.IsStaticL3(pid, name) ||
        ProcessClassifier.IsRestartableShellL1(name) || GovernanceStore.IsProtectedName(name);
    private static bool Eligible(ProcessEntry p) => p.CreateTime > 0 && !p.IsSelfOrOwned && !p.IsCritical &&
        p.RiskLevel != "L3" && !Protected(p.Pid, p.Name);
    internal static bool SafeExe(string path) => !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && !path[2..].Contains(':') &&
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        !Protected(uint.MaxValue, Path.GetFileName(path)) && File.Exists(path) &&
        !HandoffStateStore.HasReparsePointInPath(path);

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

    private void LogRegexTimeoutTripped(CompiledRule cr)
    {
        if (!cr.TryClaimTripLog()) return;
        string category = cr.Kind switch
        {
            "Limiter" => Limit,
            "Watchdog" => WatchOwner,
            _ => "Always"
        };
        _log.Record(category, "", 0, cr.Rule.Id, "regex", "SKIPPED", "正则超时已熔断，修改保存后恢复");
    }

    private sealed record Candidate(ProcessEntry Process, string? Path, ProcessRule[] Rules,
        CpuLimiterRule[] Limiters, WatchdogRule[] Watches, ProcessArbitrationResult Arbitration,
        bool PathFromForce = false)
    {
        public bool Conflict => Arbitration.HasConflict;
        public bool Performance => Arbitration.HasPerformanceMode;
        public bool Exempt => Arbitration.ExcludeFromProBalance;
    }

    private Candidate Resolve(ProcessEntry p, bool needPath, FrameRegexBudget? regexBudget = null)
    {
        bool aggregate = _compiled.HasAggregateOrInstanceCountRules && (
            _compiled.Rules.Any(cr => cr.IsActive && cr.Rule is ProcessRule pr &&
                (pr.MaxInstances > 0 || pr.InstanceBalance || pr.PerformanceMode) &&
                cr.HasNonPathCondition && cr.Match(p.Name, null, null, out _, out _, allowPath: false)) ||
            _compiled.Watchdogs.Any(cr => cr.IsActive && cr.Rule is WatchdogRule wr &&
                wr.Metric == "instance_count" && cr.HasNonPathCondition && cr.Match(p.Name, null, null, out _, out _, allowPath: false)));

        bool eligible = Eligible(p);
        string? path = (needPath || aggregate) && eligible ? _control.TryQueryVerifiedExePath(p.Pid, p.CreateTime, false) : null;
        if (path != null && !Path.GetFileName(path).Equals(p.Name, StringComparison.OrdinalIgnoreCase)) path = null;
        string normPath = path != null ? GovernanceRuleMatcher.NormalizePathForMatch(path) : "";

        var arb = GovernanceRuleArbiter.Evaluate(
            _compiled, p.Name, path, normPath,
            includeDisabledPreview: false,
            regexBudget: regexBudget,
            onRegexTimeoutTripped: LogRegexTimeoutTripped);

        bool pathFromForce = false;
        if (path == null && eligible && _compiled.HasEnabledForceScopeRules)
        {
            bool hasForcePathNeed = _compiled.HasEnabledForceScopePathRules &&
                _compiled.CoarseNeedsForceVerifiedPath(p.Name, p.ExePath, regexBudget, LogRegexTimeoutTripped);
            bool hasEffectiveForceRule = arb.EffectivePermanentHits.Any(h => ((ProcessRule)h.Compiled.Rule).ForceScope);
            bool needsForceAggOrCut = hasEffectiveForceRule && (needPath ||
                arb.EffectivePermanentHits.Any(h => h.Compiled.Rule is ProcessRule { ForceScope: true } pr &&
                    (pr.MaxInstances > 0 || pr.InstanceBalance || pr.PerformanceMode)));
            if (hasForcePathNeed || needsForceAggOrCut)
            {
                string? forcePath = _control.TryQueryVerifiedExePath(p.Pid, p.CreateTime, true);
                if (forcePath != null && !Path.GetFileName(forcePath).Equals(p.Name, StringComparison.OrdinalIgnoreCase))
                    forcePath = null;
                if (forcePath != null)
                {
                    path = forcePath;
                    normPath = GovernanceRuleMatcher.NormalizePathForMatch(forcePath);
                    pathFromForce = true;
                    arb = GovernanceRuleArbiter.Evaluate(
                        _compiled, p.Name, path, normPath,
                        includeDisabledPreview: false,
                        regexBudget: regexBudget,
                        onRegexTimeoutTripped: LogRegexTimeoutTripped,
                        pathFromForce: true);
                }
            }
        }

        return new(
            p, path,
            arb.EffectivePermanentHits.Select(h => (ProcessRule)h.Compiled.Rule).ToArray(),
            arb.MatchedLimiters.Select(h => (CpuLimiterRule)h.Compiled.Rule).ToArray(),
            arb.MatchedWatchdogs.Select(h => (WatchdogRule)h.Compiled.Rule).ToArray(),
            arb,
            pathFromForce);
    }

    private void ProcessFrame(GovernanceInputSnapshot frame, bool isConfigRecalc = false)
    {
        long now = isConfigRecalc ? _clock() : frame.TimestampMs;
        if (!_config.MasterEnabled) return;
        if (!isConfigRecalc && frame.Seq <= _lastSeq) return;
        if (!frame.IsCompleteProcessScan)
        {
            if (!isConfigRecalc)
                foreach (var state in _targets.Values) state.Holds.Clear();
            return;
        }
        if (!Fresh(frame.TimestampMs)) return;
        if (!isConfigRecalc)
        {
            if (_lastSeq >= 0 && now < _lastTime) return;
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
        }
        else
        {
            // Keep _lastTime fresh for Execute() freshness check without advancing frame sequence or holds.
            if (_lastTime <= 0) _lastTime = frame.TimestampMs;
        }

        var alive = frame.Processes.Select(Id).ToHashSet();
        _control.PruneVerifiedPathCache(alive);
        foreach (var key in _active.Keys.Where(k => !alive.Contains(k.Item1)).ToArray())
            Forget(_active[key]);
        // Keep targets created by a start event that this (older) snapshot does not list yet.
        foreach (var key in _targets.Keys.Where(k => !alive.Contains(k) &&
            !(_targets[k].Born > 0 && now - _targets[k].Born < 5000)).ToArray()) _targets.Remove(key);
        RefreshOwned(frame.Processes);

        var regexBudget = _compiled.HasEnabledRegexRules ? new FrameRegexBudget() : null;
        bool NeedsPath(ProcessEntry proc)
        {
            if (!_compiled.HasEnabledPathRules || !Eligible(proc)) return false;
            return _compiled.CoarseNeedsVerifiedPath(proc.Name, proc.ExePath, regexBudget, LogRegexTimeoutTripped);
        }

        var rows = frame.Processes.Select(p => Resolve(p, NeedsPath(p), regexBudget)).ToArray();
        var excess = new Dictionary<Key, (string RuleId, bool ForceScope)>();
        var slots = new Dictionary<Key, int>();
        foreach (var r in _config.Rules.Where(r => r.Enabled && !r.IsQuarantined && (r.MaxInstances > 0 || r.InstanceBalance)))
        {
            var group = rows.Where(c => c.Path != null && (!c.PathFromForce || r.ForceScope) && c.Rules.Contains(r) && Eligible(c.Process))
                .OrderBy(c => c.Process.CreateTime).ThenBy(c => c.Process.Pid).ToArray();
            for (int i = 0; i < group.Length; i++)
            {
                if (i >= r.MaxInstances) excess.TryAdd(Id(group[i].Process), (r.Id, r.ForceScope));
                else if (r.InstanceBalance && group[i].Rules.First() == r) slots[Id(group[i].Process)] = i;
            }
        }
        var counts = rows.Where(c => c.Path != null && !c.PathFromForce).SelectMany(c => c.Watches).Where(w => w.Metric == "instance_count")
            .GroupBy(w => w.Id).ToDictionary(g => g.Key, g => g.Count());
        uint foreground = isConfigRecalc ? 0 : _foreground.GetForegroundProcessId();
        bool performance = false;

        int matchedInstances = 0, appliedInstances = 0, skippedInstances = 0;

        foreach (var row in rows)
        {
            if (!Fresh(frame.TimestampMs)) return;
            var p = row.Process;
            if (!isConfigRecalc && p.RatesPending && _targets.TryGetValue(Id(p), out var prior) && prior.Holds.Count > 0)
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
            bool anyRuleMatched = row.Rules.Length > 0 || row.Limiters.Length > 0 || row.Watches.Length > 0;
            if (!Eligible(p) || _owned.ContainsKey(p.Pid))
            {
                if (!anyRuleMatched && !string.IsNullOrEmpty(p.ExePath) && _compiled.HasEnabledPathRules)
                {
                    // Align SkippedInstanceCount with BuildObservationSnapshot using cached ExePath (zero OpenProcess handles).
                    var roArb = GovernanceRuleArbiter.Evaluate(_compiled, p.Name, p.ExePath,
                        regexBudget: regexBudget, onRegexTimeoutTripped: LogRegexTimeoutTripped);
                    anyRuleMatched = roArb.EffectivePermanentHits.Count > 0 || roArb.MatchedLimiters.Count > 0 || roArb.MatchedWatchdogs.Count > 0;
                }
                if (anyRuleMatched) { matchedInstances++; skippedInstances++; }
                continue;
            }
            try
            {
                var state = State(p);
                state.ProcessName = p.Name;
                if (!string.IsNullOrEmpty(row.Path)) state.VerifiedPath = row.Path;

                if (row.Conflict)
                    foreach (var r in row.Rules.Where(r => r.KeepRunning).Cast<GovernanceRule>()
                        .Concat(row.Watches.Where(w => w.Action == "restart"))) Suppress(r, p.Name, p.Pid);
                var ban = row.Arbitration.DisallowedRule;
                bool hasExcess = excess.TryGetValue(Id(p), out var excessEntry);
                if (ban != null || hasExcess)
                {
                    string banRule = ban?.Id ?? excessEntry.RuleId;
                    bool banForce = ban != null ? ban.ForceScope : excessEntry.ForceScope;
                    if (now >= state.Retry && !SkippedScope(state, now, banForce))
                    {
                        state.Retry = now + 60000;
                        if (!Execute(p, "Always", banRule, new("terminate"), out var banCode, quietScope: true, allowCrossScope: banForce))
                        {
                            if (IsScope(banCode)) MarkScope(p, state, banRule, banCode!, now, banForce);
                            else if (banForce && banCode == "ACCESS_DENIED") MarkScope(p, state, banRule, ScopeDenied, now, true);
                        }
                    }
                    if (anyRuleMatched)
                    {
                        matchedInstances++;
                        if (state.Scope != null) skippedInstances++;
                        else appliedInstances++;
                    }
                    continue;
                }
                performance |= row.Path != null && row.Rules.Any(r => r.PerformanceMode && (!row.PathFromForce || r.ForceScope));
                Always(row, state, slots.GetValueOrDefault(Id(p), -1), now);
                if (!isConfigRecalc)
                {
                    Recalibrate(row, state, now);
                    if (Watch(row, state, counts, now))
                    {
                        if (anyRuleMatched) { matchedInstances++; appliedInstances++; }
                        continue;
                    }
                    LimitCpu(row, state, now);
                    bool pbBackground = PassesForegroundGate(_config.ProBalance.ExcludeForeground, foreground, p.Pid);
                    ProBalance(row, state, now, frame.CpuTotalPct, pbBackground);
                    bool trimBackground = PassesForegroundGate(_config.SmartTrim.ExcludeForeground, foreground, p.Pid);
                    if (_config.SmartTrim.Enabled && trimBackground && !row.Exempt) Trim(p, state, now);
                }

                if (anyRuleMatched)
                {
                    matchedInstances++;
                    if (state.Scope != null) skippedInstances++;
                    else if (state.Revision == _revision || row.Rules.Any(r => GovernanceRuleArbiter.IsWhitelistRule(r)) || row.Limiters.Length > 0 || row.Watches.Length > 0)
                        appliedInstances++;
                }
            }
            catch (Exception ex) { Error("target", ex); }
        }
        if (!Fresh(frame.TimestampMs)) return;
        _matchedInstanceCount = matchedInstances;
        _appliedInstanceCount = appliedInstances;
        _skippedInstanceCount = skippedInstances;
        ManagePower(performance && _config.PerformanceMode.Enabled);
        if (!isConfigRecalc) KeepRunning(rows, now);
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

    private static string? PriorityKey(uint priority) =>
        priority == HIGH_PRIORITY_CLASS ? "high" : Level(priority);

    private bool HasMultipleGroups() => _cores.Any(c => c.Group > 0);

    internal static string SanitizeRuleTag(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        // Avoid all 5 GovernanceActionLog.Field redaction triggers:
        // ".exe ", '"', " --", ":\\", "commandline" (case-insensitive), and cap at <= 24 chars.
        string s = raw
            .Replace(":\\", "/", StringComparison.Ordinal)
            .Replace("\"", "", StringComparison.Ordinal)
            .Replace(" --", "-", StringComparison.Ordinal);
        s = Regex.Replace(s, "commandline", "cmdline", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        s = Regex.Replace(s, @"\s+", "");
        if (s.Length > 24) s = s[..23] + "…";
        return s;
    }

    private string FormatRuleTag(string ruleId)
    {
        if (string.IsNullOrEmpty(ruleId)) return "";
        GovernanceRule? r = (GovernanceRule?)_config.Rules.FirstOrDefault(x => string.Equals(x.Id, ruleId, StringComparison.OrdinalIgnoreCase))
            ?? (GovernanceRule?)_config.CpuLimiterRules.FirstOrDefault(x => string.Equals(x.Id, ruleId, StringComparison.OrdinalIgnoreCase))
            ?? _config.WatchdogRules.FirstOrDefault(x => string.Equals(x.Id, ruleId, StringComparison.OrdinalIgnoreCase));
        if (r == null) return "";
        string note = (r.Note ?? "").Trim();
        if (note.Length > 0)
        {
            string noteTag = SanitizeRuleTag(note);
            if (noteTag.Length > 0) return noteTag;
        }
        string raw = r.MatchMode switch
        {
            "path" => Path.GetFileName(r.Pattern),
            "dir" => (Path.GetFileName(r.Pattern.TrimEnd('\\', '/')) is { Length: > 0 } leaf ? leaf : r.Pattern.TrimEnd('\\', '/').TrimEnd(':')) + "/",
            _ => r.Pattern
        };
        int extraCount = r.ExtraMatches?.Count(e => e != null && !string.IsNullOrWhiteSpace(e.Pattern)) ?? 0;
        string tag = SanitizeRuleTag(raw);
        if (extraCount > 0)
        {
            string suffix = $"(+{extraCount})";
            tag = tag.Length + suffix.Length <= 24 ? tag + suffix : tag[..(24 - suffix.Length - 1)] + "…" + suffix;
        }
        return tag;
    }

    private string FormatCommandDetail(string ruleId, GovernanceCommand command)
    {
        string value = command.Action switch
        {
            "affinity" => $"0x{command.Mask:X}" + (command.Group is ushort g && g > 0 ? $"(G{g})" : ""),
            "sets" => command.Sets is { Length: > 0 } s ? $"软核({s.Length}线程)" : "软核",
            "priority" => command.Priority switch
            {
                "idle" => "低", "below_normal" => "低于标准", "normal" => "标准",
                "above_normal" => "高于标准", "high" => "高", _ => command.Priority ?? ""
            },
            "io" => $"I/O={command.Value}",
            "memory" => $"内存={command.Value}",
            "gpu_priority" => $"GPU={command.Value}",
            "boost" => command.Value != 0 ? "禁动态提升" : "开动态提升",
            "eco" => command.Value != 0 ? "效率开" : "效率关",
            "trim_ws" => "修剪工作集",
            "suspend" => "已挂起",
            "terminate" => "已结束",
            _ => command.Action
        };
        string tag = FormatRuleTag(ruleId);
        return string.IsNullOrEmpty(tag) ? value : $"{tag}→{value}";
    }

    private bool Execute(ProcessEntry p, string category, string rule, GovernanceCommand command) =>
        Execute(p, category, rule, command, out _);

    // quietScope: the caller records one SKIPPED entry for SCOPE_* instead of a FAILED entry per attempt.
    private bool Execute(ProcessEntry p, string category, string rule, GovernanceCommand command,
        out string? code, bool quietScope = false, bool allowCrossScope = false)
    {
        code = null;
        if (!Fresh(_lastTime) && category != "Manual") return false;
        if (command.Action == "sets" && command.Sets is not { Length: > 0 })
        {
            _log.Record(category, p.Name, p.Pid, rule, command.Action, "SKIPPED", "没有可用的目标 CPU Sets");
            return false;
        }
        var result = _control.Apply(p.Pid, p.CreateTime, command, allowCrossScope);
        bool ok = result.Ok;
        code = result.Ok ? null : result.ErrorCode;
        if (ok && command.Action is "sets" or "affinity" or "priority")
        {
            var current = _control.TryReadCurrentControlState(p.Pid, p.CreateTime, allowCrossScope);
            if (command.Action == "affinity" && current is { AffinityMask: > 0 })
                NotifyAffinityUpdated(p.Pid, p.CreateTime, current.AffinityMask);
            ok = current != null && command.Action switch
            {
                "sets" => Same(current.CpuSetIds, command.Sets!),
                "affinity" => current.AffinityMask == command.Mask,
                _ => PriorityKey(current.PriorityClass) == command.Priority
            };
        }
        if (quietScope && IsScope(code)) return false;
        _log.Record(category, p.Name, p.Pid, rule, command.Action, ok ? "SUCCESS" : "FAILED",
            ok ? FormatCommandDetail(rule, command) : (result.Ok ? "回读未确认" : result.ErrorCode));
        return ok;
    }

    private static bool SkippedScope(Target t, long now, bool allowCrossScope = false)
    {
        if (t.Scope == null || now >= t.ScopeRetry) return false;
        // Re-probe once when a rule gains ForceScope for a previously fixed-skipped instance.
        // Permanent hard locks (SCOPE_SELF / SCOPE_PROTECTED) are never overridden by ForceScope.
        if (allowCrossScope && !t.ScopeCrossScopeAttempted && t.Scope is not (ScopeProtected or ScopeSelf)) return false;
        return true;
    }

    // One SKIPPED entry per instance and config revision; a failed re-probe only extends the wait.
    private void MarkScope(ProcessEntry p, Target t, string rule, string code, long now, bool allowCrossScope = false)
    {
        bool first = t.Scope == null || (allowCrossScope && !t.ScopeCrossScopeAttempted);
        long delay = ScopeReprobeMs(code);
        t.Scope = code;
        t.ScopeRetry = delay < 0 ? long.MaxValue : now + delay;
        t.ScopeCrossScopeAttempted |= allowCrossScope;
        if (first)
            _log.Record("Always", p.Name, p.Pid, rule, "rule", "SKIPPED",
                $"{ScopeReason(code)}；{(delay < 0 ? "此实例不再重试" : "10 分钟后重新检查")}");
    }

    private void Always(Candidate row, Target target, int slot, long now)
    {
        if (row.Rules.Length == 0) return;
        var p = row.Process;
        var r = row.Rules[0];
        bool allowCrossScope = r.ForceScope;
        if (now < target.Retry || SkippedScope(target, now, allowCrossScope) ||
            (target.Revision == _revision && target.Slot == slot)) return;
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
            applied = Execute(p, "Always", r.Id, command, out var code, quietScope: true, allowCrossScope: allowCrossScope);
            anyApplied |= applied;
            anyUnverified |= code == "UNVERIFIED";
            if (applied || (code is not null and not "UNVERIFIED" && !IsScope(code))) { target.Scope = null; target.Unverified = 0; }
            if (applied) return true;
            if (IsScope(code)) { MarkScope(p, target, r.Id, code!, now, allowCrossScope); scoped = true; return false; }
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
        // Pre-read current state to fold no-op writes (e.g. child processes inheriting "*" affinity).
        // If unreadable (out of scope or denied), cur stays null so Run() records accurate SCOPE_*.
        var cur = _control.TryReadCurrentControlState(p.Pid, p.CreateTime, allowCrossScope);
        bool prioStale = false;
        void SetSets(uint[] sets)
        {
            if (cur != null && Same(cur.CpuSetIds, sets))
            {
                target.AppliedSets = sets;
                target.AppliedSetsRuleId = r.Id;
                target.AppliedWithForceScope = allowCrossScope;
                return;
            }
            ok &= Run(new("sets", Sets: sets), out bool applied);
            if (applied)
            {
                target.AppliedSets = sets;
                target.AppliedSetsRuleId = r.Id;
                target.AppliedWithForceScope = allowCrossScope;
            }
        }
        if (r.EcoMode is bool eco)
        {
            bool ecoMatches = cur?.EcoMode == eco &&
                (r.CpuPriority != null || cur.PriorityClass == (eco ? IDLE_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS));
            if (!ecoMatches)
            {
                ok &= Run(new("eco", Value: eco ? 1 : 0), out bool ecoApplied);
                if (ecoApplied) prioStale = true; // SetEcoMode also alters PriorityClass.
            }
        }
        if (r.CpuPriority != null && (cur == null || prioStale || PriorityKey(cur.PriorityClass) != r.CpuPriority))
            Set(new("priority", r.CpuPriority));
        if (r.MemoryPriority is int memory && (cur == null || cur.MemoryPriority != memory))
            Set(new("memory", Value: memory));
        if (r.IoPriority is int io && !watchIoActive && (cur == null || cur.IoPriority != io))
            Set(new("io", Value: io));
        if (r.GpuPriority is int gp && gp is >= 0 and <= 3 && !ProcessClassifier.IsGpuPriorityProtected(p.Pid, p.Name))
            Set(new("gpu_priority", Value: gp));
        if (r.PriorityBoostDisabled is bool disabled && (cur == null || cur.PriorityBoostDisabled != disabled))
            Set(new("boost", Value: disabled ? 1 : 0));
        if (r.AffinityMask is ulong mask)
        {
            bool multiGroup = HasMultipleGroups() && r.AffinityGroup != null;
            if (cur != null && !multiGroup && cur.AffinityMask == mask)
            {
                target.AppliedHardAffinityMask = mask;
                target.AppliedAffinityGroup = r.AffinityGroup;
                target.AppliedRuleId = r.Id;
                target.AppliedWithForceScope = allowCrossScope;
                NotifyAffinityUpdated(p.Pid, p.CreateTime, cur.AffinityMask);
            }
            else
            {
                if (cur is { AffinityMask: > 0 })
                    NotifyAffinityUpdated(p.Pid, p.CreateTime, cur.AffinityMask);
                ok &= Run(new("affinity", Mask: mask, Group: r.AffinityGroup), out bool applied);
                if (applied)
                {
                    target.AppliedHardAffinityMask = mask;
                    target.AppliedAffinityGroup = r.AffinityGroup;
                    target.AppliedRuleId = r.Id;
                    target.AppliedWithForceScope = allowCrossScope;
                }
            }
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

    public void BeginOwnedWebViewInit()
    {
        lock (_writer)
        {
            _webviewInitRefCount++;
            _webviewInitDeadlineMs = _clock() + WebViewInitWatchdogMs;
        }
    }

    public void RegisterOwnedWebViewTree(uint browserPid, IReadOnlyList<(uint Pid, long CreateTime)> ownedEntries)
    {
        lock (_writer)
        {
            _ownedBrowserPid = browserPid;
            if (browserPid == 0) return;
            if (ownedEntries != null)
            {
                for (int i = 0; i < ownedEntries.Count; i++)
                {
                    var (entryPid, entryCt) = ownedEntries[i];
                    if (entryPid > 4 && entryCt >= 0)
                        _owned[entryPid] = entryCt;
                }
            }
            if (!_owned.ContainsKey(browserPid))
                _owned[browserPid] = 0;
        }
    }

    public void EndOwnedWebViewInit()
    {
        lock (_writer)
        {
            if (_webviewInitRefCount > 0) _webviewInitRefCount--;
            if (_webviewInitRefCount == 0) _webviewInitDeadlineMs = 0;
        }
    }

    private bool TryAbsorbOwnedWebViewDescendant(uint pid, long ct)
    {
        var chain = new List<(uint Pid, long Ct)>(MaxOwnedParentChainHops + 1) { (pid, ct) };
        uint curPid = pid;
        long curCt = ct;
        for (int hop = 0; hop < MaxOwnedParentChainHops; hop++)
        {
            var parentInfo = _control.TryGetParentProcess(curPid, curCt);
            if (parentInfo is not (uint parentPid, long parentCt))
                return false;
            if (parentPid <= 4 || parentPid == curPid || parentCt <= 0 || parentCt > curCt)
                return false;

            bool matchesOwnedBrowser = parentPid == _ownedBrowserPid &&
                (!_owned.TryGetValue(parentPid, out long browserCt) || browserCt == 0 || browserCt == parentCt);
            bool isKnownOwnedAncestor =
                parentPid == (uint)Environment.ProcessId ||
                matchesOwnedBrowser ||
                (_owned.TryGetValue(parentPid, out long knownCt) && (knownCt == 0 || knownCt == parentCt));

            if (isKnownOwnedAncestor)
            {
                if (matchesOwnedBrowser && (!_owned.TryGetValue(parentPid, out long prevCt) || prevCt == 0))
                    _owned[parentPid] = parentCt;
                for (int i = 0; i < chain.Count; i++)
                    _owned[chain[i].Pid] = chain[i].Ct;
                return true;
            }

            bool seen = false;
            for (int i = 0; i < chain.Count; i++)
            {
                if (chain[i].Pid == parentPid) { seen = true; break; }
            }
            if (seen) return false;
            chain.Add((parentPid, parentCt));
            curPid = parentPid;
            curCt = parentCt;
        }
        return false;
    }

    private static bool IsOwnedChild(string name, uint parent, long ct, Dictionary<uint, long> owned) =>
        name.Equals(WebViewImage, StringComparison.OrdinalIgnoreCase) &&
        owned.TryGetValue(parent, out long parentCt) && parentCt <= ct;

    private void RefreshOwned(IReadOnlyList<ProcessEntry> rows)
    {
        var next = new Dictionary<uint, long> { [(uint)Environment.ProcessId] = 0 };
        foreach (var p in rows)
        {
            if (p.IsSelfOrOwned ||
                (p.Pid == _ownedBrowserPid && _ownedBrowserPid != 0 && p.Name.Equals(WebViewImage, StringComparison.OrdinalIgnoreCase)) ||
                (_owned.TryGetValue(p.Pid, out long ct) && (ct == p.CreateTime || (ct == 0 && p.Pid == _ownedBrowserPid))))
            {
                next[p.Pid] = p.CreateTime;
            }
        }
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
        bool applied = false;
        lock (_writer)
        {
            if (_queue == null || !_config.MasterEnabled) return;
            try { applied = StartFast(pid, parentPid, 0, 0); }
            catch (Exception ex) { Error("start", ex); }
        }
        if (applied)
        {
            try { EngineFrameProcessed?.Invoke(); } catch { }
        }
    }

    private bool StartFast(uint pid, uint parent, long expectedCt, int attempt)
    {
        if (!Fresh(_lastTime) || !_config.Rules.Any(r => r.Enabled && !r.IsQuarantined)) return false;
        long now = _clock();
        bool viaForceProbe = false;
        var id = _control.TryIdentifyNewProcess(pid, false);
        if (id == null && _compiled.HasEnabledForceScopeRules)
        {
            id = _control.TryIdentifyNewProcess(pid, true);
            viaForceProbe = id != null;
        }
        // Out-of-scope or already gone: the regular frame path classifies it.
        if (id is not (long ct, string path)) return false;
        if (expectedCt != 0 && ct != expectedCt) return false; // PID reused
        if (DateTime.UtcNow - DateTime.FromFileTimeUtc(ct) > TimeSpan.FromSeconds(10)) return false;
        string name = Path.GetFileName(path);
        if (name.Equals(WebViewImage, StringComparison.OrdinalIgnoreCase))
        {
            // Defense 1: Gate msedgewebview2.exe fast-start while CoreSpec is initializing its own WebView2 (15s watchdog).
            if (_webviewInitRefCount > 0 && now < _webviewInitDeadlineMs)
                return false;
            if ((_owned.TryGetValue(pid, out long existingCt) && (existingCt == ct || existingCt == 0)) ||
                (_ownedBrowserPid != 0 && pid == _ownedBrowserPid) ||
                IsOwnedChild(name, parent, ct, _owned))
            {
                _owned[pid] = ct;
                return false;
            }
            // Defense 2: 0-2s descendant tree parent-chain trace (up to 4 hops) to absorb grandchild WebView2 processes.
            if (_ownedBrowserPid != 0 && TryAbsorbOwnedWebViewDescendant(pid, ct))
                return false;
        }
        var p = new ProcessEntry($"{pid}:{ct}", pid, parent, ct, name, name, "app", "L0", false, false, false, false,
            0, null, 0, 0, 0, 0, null, false, 0, 0, 0, 0, 0, 0, "", "", "", "", path, "", Array.Empty<double>());
        if (!Eligible(p)) return false;
        var row = Resolve(p, true);
        // Instance limits, bans and per-instance balancing need the full process list.
        if (row.Rules.Length == 0 || row.Conflict || row.Rules[0].InstanceBalance) return false;
        // When identified only via cross-scope probe, strictly require the winning rule itself to opt in.
        if (viaForceProbe && !row.Rules[0].ForceScope) return false;
        var target = State(p);
        target.ProcessName = name;
        target.VerifiedPath = row.Path ?? path;
        if (target.Born == 0) target.Born = now;
        if (target.Revision == _revision || SkippedScope(target, now, row.Rules[0].ForceScope)) return false;
        target.Retry = 0;
        // The repeated-UNVERIFIED threshold is tuned to 2 s frames; fast retries do not count.
        int unverified = target.Unverified;
        Always(row, target, -1, now);
        if (target.Revision != _revision) target.Unverified = unverified;
        if (target.Revision != _revision && target.Scope == null && attempt < FastRetryMs.Length)
            ScheduleFastRetry(pid, parent, ct, attempt);
        return true;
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
    // re-apply once when reverted. Per-rule RecalibrateAffinity overrides global default.
    private void Recalibrate(Candidate row, Target t, long now)
    {
        if (t.Revision != _revision || t.CalibrateStopped || row.Rules.Length == 0 ||
            (t.AppliedHardAffinityMask is null && t.AppliedSets is null)) return;
        var r = row.Rules[0];
        if (!(r.RecalibrateAffinity ?? _config.RecalibrateAffinity)) return;
        if (t.CalibrateAfter == 0) { t.CalibrateAfter = now + 60000; return; }
        if (now < t.CalibrateAfter) return;
        t.CalibrateAfter = now + 60000;
        var p = row.Process;
        var key = Id(p);
        if (_active.ContainsKey((key, Balance)) || _active.ContainsKey((key, Limit)) || _active.ContainsKey((key, WatchOwner))) return;
        bool allowCrossScope = r.ForceScope;
        var cur = _control.TryReadCurrentControlState(p.Pid, p.CreateTime, allowCrossScope);
        if (cur == null) return;
        void Fix(GovernanceCommand command)
        {
            if (t.CalibrateStopped || t.Denied.Contains(command.Action)) return;
            if (Execute(p, "Always", r.Id, command, out var code, quietScope: true, allowCrossScope: allowCrossScope)) return;
            if (code != "ACCESS_DENIED" && !IsScope(code)) return; // transient: try next round
            t.CalibrateStopped = true;
            _log.Record("Always", p.Name, p.Pid, r.Id, command.Action, "SKIPPED", IsScope(code)
                ? $"{ScopeReason(code!)}；已停止运行中校准"
                : "设置被改回后无法重新写入（进程可能已锁定），保留现状并停止校准");
        }
        if (t.AppliedHardAffinityMask is ulong mask)
        {
            if (cur.AffinityMask != mask)
            {
                if (cur.AffinityMask != 0) NotifyAffinityUpdated(p.Pid, p.CreateTime, cur.AffinityMask);
                Fix(new("affinity", Mask: mask, Group: r.AffinityGroup));
            }
            else if (cur.AffinityMask != 0)
            {
                NotifyAffinityUpdated(p.Pid, p.CreateTime, cur.AffinityMask);
            }
        }
        if (t.AppliedSets is uint[] sets && !Same(cur.CpuSetIds, sets)) Fix(new("sets", Sets: sets));
    }

    private void Suppress(GovernanceRule r, string name, uint pid)
    {
        if (_conflicts.Add(r.Id))
            _log.Record("Conflict", name, pid, r.Id, r is WatchdogRule ? "restart" : "KeepRunning",
                "CONFLICT_SUPPRESSED", "同一目标存在终止规则");
    }
    private bool Conflicts(string name, string path) =>
        GovernanceRuleArbiter.Evaluate(_compiled, name, path).HasConflict;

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
            if (row.PathFromForce)
            {
                var compiledWatch = _compiled.Watchdogs.FirstOrDefault(w => string.Equals(w.Rule.Id, rule.Id, StringComparison.OrdinalIgnoreCase));
                if (compiledWatch == null || !compiledWatch.HasNonPathCondition ||
                    !compiledWatch.Match(p.Name, null, null, out _, out _, allowPath: false))
                    continue;
            }
            // A missing rate is not a low reading and must not rearm a
            // manually restored watchdog during the same load burst.
            if (p.RatesPending && UsesProcessRate(rule)) continue;
            if (rule.Metric == "instance_count" && (row.Path == null || row.PathFromForce)) continue;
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
                var compiledWatch = _compiled.Watchdogs.FirstOrDefault(w => string.Equals(w.Rule.Id, rule.Id, StringComparison.OrdinalIgnoreCase));
                if (path == null || !SafeExe(path) || compiledWatch == null ||
                    !compiledWatch.Match(Path.GetFileName(path), path, null, out _, out bool timedOut) || timedOut) return;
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
        foreach (var cr in _compiled.Rules.Where(x => x.IsActive && ((ProcessRule)x.Rule).KeepRunning))
        {
            if (cr.RegexTimeoutTripped) continue; // Fail-Closed: tripped regex rule never launches
            var r = (ProcessRule)cr.Rule;
            string path = r.KeepRunningPath, name = Path.GetFileName(path);
            // Unified arbiter: respects First-Match Wins for both KeepRunning eligibility and Conflicts.
            var arb = GovernanceRuleArbiter.Evaluate(_compiled, name, path);
            if (!arb.EffectivePermanentHits.Any(h => string.Equals(h.Compiled.Rule.Id, r.Id, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (arb.HasConflict) { Suppress(r, name, 0); continue; }
            bool needsPath = cr.HasPathCondition;
            if (!seen.Add(path)) continue;

            // R14-A: Fail-Closed liveness check — if regex evaluation times out (to == true),
            // we cannot confirm the process has exited, so treat as indeterminate and skip launch.
            bool aliveOrIndeterminate = false;
            foreach (var c in rows)
            {
                if (!c.Process.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (!needsPath || c.Path == null) { aliveOrIndeterminate = true; break; }
                bool matched = cr.Match(name, c.Path, null, out _, out bool to);
                if (to)
                {
                    if (cr.RegexTimeoutTripped) LogRegexTimeoutTripped(cr);
                    aliveOrIndeterminate = true;
                    break;
                }
                if (matched) { aliveOrIndeterminate = true; break; }
            }
            if (aliveOrIndeterminate) continue;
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
            if (row.PathFromForce)
            {
                var compiledLimiter = _compiled.Limiters.FirstOrDefault(l => string.Equals(l.Rule.Id, r.Id, StringComparison.OrdinalIgnoreCase));
                if (compiledLimiter == null || !compiledLimiter.HasNonPathCondition ||
                    !compiledLimiter.Match(p.Name, null, null, out _, out _, allowPath: false))
                    continue;
            }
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
            if (ApplyTemporary(p, record, r.Id)) state.ActiveLimiterRuleId = r.Id;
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
        if (r.Owner == Limit && _targets.TryGetValue((r.Pid, r.CreateTime), out var tl))
            tl.ActiveLimiterRuleId = null;
    }

    private bool Restore(GovernanceRestraintRecord r)
    {
        try
        {
            if (_control.HasExited(r.Pid, r.CreateTime)) { Forget(r); return true; }
            var pending = r;
            bool RestoreOne(Func<GovernanceControlState, bool> original,
                Func<GovernanceControlState, bool> applied, GovernanceCommand cmd, bool released,
                Action release, Func<GovernanceControlState, bool>? readable = null,
                Action<GovernanceControlState>? onObserved = null)
            {
                var state = _control.TryReadCurrentControlState(r.Pid, r.CreateTime);
                if (state == null || (readable != null && !readable(state))) return false;
                onObserved?.Invoke(state);
                if (original(state)) { release(); return true; }
                if (released) return false;
                if (!applied(state)) { release(); return false; }
                if (!_control.Apply(r.Pid, r.CreateTime, cmd).Ok) return false;
                if (_control.TryReadCurrentControlState(r.Pid, r.CreateTime) is not { } check)
                    return false;
                onObserved?.Invoke(check);
                if (!original(check)) return false;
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
                    () => pending = pending with { AffinityReleased = true },
                    onObserved: x => NotifyAffinityUpdated(r.Pid, r.CreateTime, x.AffinityMask));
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

    private const int MaxInstancesPerRuleObservation = 200;

    private readonly record struct HardProtectionInfo(bool IsProtected, string? ScopeCode, string StatusLabel, string Detail);

    private HardProtectionInfo ClassifyHardProtection(ProcessEntry p)
    {
        if (p.IsSelfOrOwned || _owned.ContainsKey(p.Pid) || p.Pid == (uint)Environment.ProcessId)
            return new(true, ScopeSelf, "自身保护", ScopeReason(ScopeSelf));
        if (p.IsCritical)
            return new(true, ScopeCritical, "系统关键", ScopeReason(ScopeCritical));
        if (!Eligible(p))
            return new(true, ScopeProtected, "系统硬锁", BuildHardProtectedDetail(p));
        return new(false, null, "", "");
    }

    /// <summary>
    /// Builds a read-only observation snapshot of all configured rules and live processes.
    /// Zero OpenProcess calls and zero system writes; safe in both active and standby (MasterEnabled == false) modes.
    /// </summary>
    public GovernanceObservationSnapshot BuildObservationSnapshot(
        IReadOnlyList<ProcessEntry>? processes,
        long sampleSeq,
        long timestampMs,
        bool live,
        string reason,
        bool includeAllProcessEntries = true,
        string? onlyProcessKey = null)
    {
        lock (_writer)
        {
            long configRev = Interlocked.Read(ref _revision);
            var cfg = _config;
            var compiled = _compiled;
            long now = _clock();
            var staticHollow = GovernanceRuleArbiter.ComputeStaticHollowWarnings(compiled);

            var ruleBuckets = new Dictionary<string, List<MatchedInstanceItem>>(StringComparer.OrdinalIgnoreCase);
            var ruleShadowSources = new Dictionary<string, Dictionary<string, (int Rank, string Pattern, bool PassThrough, bool Hollow, int Count, string Note)>>(StringComparer.OrdinalIgnoreCase);
            var liveHollowWarnings = new Dictionary<string, string>(staticHollow, StringComparer.OrdinalIgnoreCase);
            foreach (var cr in compiled.Rules.Concat(compiled.Limiters).Concat(compiled.Watchdogs))
                ruleBuckets[cr.Rule.Id] = new List<MatchedInstanceItem>();

            var byProcess = new Dictionary<string, ProcessObservation>(StringComparer.Ordinal);
            var perfTriggers = new List<PerformanceTriggerItem>();

            var matchedKeys = new HashSet<string>(StringComparer.Ordinal);
            var appliedKeys = new HashSet<string>(StringComparer.Ordinal);
            var skippedKeys = new HashSet<string>(StringComparer.Ordinal);

            if (live && processes is { Count: > 0 })
            {
                // Pre-compute watch instance counts for instance_count watchdogs (non-protected targets).
                var watchInstanceCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                bool hasInstanceCountWatchdog = compiled.Watchdogs.Any(w => w.IsActive && ((WatchdogRule)w.Rule).Metric == "instance_count");
                // R05-C: Enforce 50ms per-snapshot regex budget in observation path too (skip remaining without mutating/tripping).
                var obsRegexBudget = compiled.HasEnabledRegexRules ? new FrameRegexBudget() : null;

                var evalRows = new List<(ProcessEntry Proc, string CreateTimeStr, string Key, string ExePath, string NormPath, HardProtectionInfo HardProt, Target? Target, ProcessArbitrationResult Arb)>(processes.Count);
                for (int i = 0; i < processes.Count; i++)
                {
                    var p = processes[i];
                    if (p.Pid == 0) continue;
                    string ctStr = p.CreateTime.ToString(CultureInfo.InvariantCulture);
                    string procKey = $"{p.Pid}:{ctStr}";
                    var hardProt = ClassifyHardProtection(p);
                    _targets.TryGetValue(Id(p), out var target);
                    string exePath = !string.IsNullOrEmpty(target?.VerifiedPath) ? target.VerifiedPath : (p.ExePath ?? "");
                    string normPath = GovernanceRuleMatcher.NormalizePathForMatch(exePath);

                    var arb = GovernanceRuleArbiter.Evaluate(
                        compiled, p.Name, exePath, normPath,
                        includeDisabledPreview: true,
                        regexBudget: obsRegexBudget,
                        onRegexTimeoutTripped: null,
                        tripOnBudgetExceeded: false);

                    if (hasInstanceCountWatchdog && !hardProt.IsProtected && !string.IsNullOrEmpty(exePath))
                    {
                        foreach (var w in arb.MatchedWatchdogs)
                        {
                            if (((WatchdogRule)w.Compiled.Rule).Metric == "instance_count")
                                watchInstanceCounts[w.Compiled.Rule.Id] = watchInstanceCounts.GetValueOrDefault(w.Compiled.Rule.Id) + 1;
                        }
                    }

                    evalRows.Add((p, ctStr, procKey, exePath, normPath, hardProt, target, arb));
                }

                foreach (var row in evalRows)
                {
                    var p = row.Proc;
                    var key = Id(p);
                    var target = row.Target;
                    var arb = row.Arb;
                    var hardProt = row.HardProt;
                    var procEntries = new List<ProcessObservationEntry>();
                    bool needsAdminHint = false;
                    bool hasEnabledRuleHit = false;
                    bool procApplied = false;
                    bool procSkipped = false;

                    bool hasActiveBalance = _active.TryGetValue((key, Balance), out var balRec) && Owned(balRec);
                    bool hasActiveLimit = _active.TryGetValue((key, Limit), out var limRec) && Owned(limRec);
                    bool hasActiveWatchIo = _active.TryGetValue((key, WatchOwner), out var watchRec) && Owned(watchRec);

                    // R18-B: Identify pre-cut Disallowed rule so it reports as effective (never hidden as shadowed
                    // even when carrying scheduling fields) and suppresses other non-disallowed rules in observation.
                    var disallowedHit = arb.EffectivePermanentHits.FirstOrDefault(h => ((ProcessRule)h.Compiled.Rule).Disallowed);

                    // 1. Enabled permanent rules (primary + overlays + active disallowed rule)
                    for (int idx = 0; idx < arb.EffectivePermanentHits.Count; idx++)
                    {
                        var hit = arb.EffectivePermanentHits[idx];
                        var pr = (ProcessRule)hit.Compiled.Rule;
                        bool isPrimary = idx == 0;
                        bool isActiveDisallowed = disallowedHit != null && ReferenceEquals(hit, disallowedHit);

                        // R05-A: Collect PerformanceMode trigger BEFORE skipping shadowed scheduling duplicates
                        // so a non-primary rule with both scheduling + PerformanceMode still reports its trigger
                        // (unless target is actively terminated by a Disallowed rule).
                        if (disallowedHit == null && pr.PerformanceMode && !hardProt.IsProtected && !string.IsNullOrEmpty(row.ExePath))
                        {
                            perfTriggers.Add(new PerformanceTriggerItem(
                                p.Pid, row.CreateTimeStr, p.Name, row.ExePath, pr.Id, hit.Compiled.Rank, pr.Note ?? ""));
                        }

                        // If a non-primary hit also appears in ShadowedPermanentHits, render it via the shadowed branch
                        // to avoid duplicates — EXCEPT the active Disallowed rule itself which always takes precedence.
                        if (!isPrimary && !isActiveDisallowed &&
                            arb.ShadowedPermanentHits.Any(s => string.Equals(s.Compiled.Rule.Id, pr.Id, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        hasEnabledRuleHit = true;
                        var item = BuildPermanentInstanceItem(
                            p, row.CreateTimeStr, row.ExePath, row.NormPath, hardProt,
                            target, pr, hit.Compiled.Rank, hit.MatchSpan, isPrimary,
                            hasActiveBalance, hasActiveLimit, arb.ConflictSource,
                            disallowedHit?.Compiled, cfg.MasterEnabled, configRev, now);

                        ruleBuckets[pr.Id].Add(item);
                        if (item.ScopeCode == ScopeNeedsAdmin) needsAdminHint = true;
                        if (item.Status is "applied" or "partial_denied") procApplied = true;
                        if (item.Status == "skipped_scope") procSkipped = true;

                        string role = isActiveDisallowed
                            ? "primary"
                            : (disallowedHit != null && cfg.MasterEnabled && !hardProt.IsProtected
                                ? "shadowed"
                                : (isPrimary ? "primary" : "overlay"));
                        procEntries.Add(new ProcessObservationEntry(
                            pr.Id, "Rule", hit.Compiled.Rank, GovernanceRuleMatcher.FormatPatternLabel(pr),
                            FormatRuleLabel(pr), role, item.Status, item.StatusLabel, item.Detail,
                            pr.Note ?? "", item.ScopeCode));
                    }

                    // 2. Shadowed / PassThrough-cut enabled permanent rules
                    foreach (var sh in arb.ShadowedPermanentHits)
                    {
                        var pr = (ProcessRule)sh.Compiled.Rule;
                        // R18-B: Active Disallowed rule was already emitted in branch 1.
                        if (disallowedHit != null && string.Equals(pr.Id, disallowedHit.Compiled.Rule.Id, StringComparison.OrdinalIgnoreCase))
                            continue;
                        hasEnabledRuleHit = true;

                        if (sh.HollowShadow && !liveHollowWarnings.ContainsKey(sh.Winner.Rule.Id))
                        {
                            liveHollowWarnings[sh.Winner.Rule.Id] =
                                $"未配置任何动作或策略却排在 #{sh.Compiled.Rank}「{GovernanceRuleMatcher.FormatRuleDisplayName(pr)}」之前，命中后将直接拦截下方规则；若需白名单请改用「不干预放行」，否则建议下移或删除。";
                        }

                        if (!ruleShadowSources.TryGetValue(pr.Id, out var srcMap))
                            ruleShadowSources[pr.Id] = srcMap = new(StringComparer.OrdinalIgnoreCase);
                        var effectiveWinner = (!sh.PassThroughCut && disallowedHit != null && cfg.MasterEnabled && !hardProt.IsProtected)
                            ? disallowedHit.Compiled
                            : sh.Winner;
                        bool effectiveHollow = ReferenceEquals(effectiveWinner, sh.Winner) && sh.HollowShadow;
                        string winnerDisplayPattern = GovernanceRuleMatcher.FormatPatternLabel(effectiveWinner.Rule);
                        string winnerNote = effectiveWinner.Rule.Note ?? "";
                        if (srcMap.TryGetValue(effectiveWinner.Rule.Id, out var curSrc))
                            srcMap[effectiveWinner.Rule.Id] = curSrc with { Count = curSrc.Count + 1, Hollow = curSrc.Hollow || effectiveHollow };
                        else
                            srcMap[effectiveWinner.Rule.Id] = (effectiveWinner.Rank, winnerDisplayPattern, sh.PassThroughCut, effectiveHollow, 1, winnerNote);

                        string status;
                        string statusLabel;
                        string detail;
                        string? scopeCode = hardProt.IsProtected ? hardProt.ScopeCode : null;
                        bool itemIsProtected = hardProt.IsProtected;
                        string shWinnerDisplay = GovernanceRuleMatcher.FormatRuleDisplayName(sh.Winner.Rule);
                        if (!cfg.MasterEnabled)
                        {
                            status = "standby";
                            statusLabel = sh.PassThroughCut ? $"待机 · 将被 #{sh.Winner.Rank} 截断" : $"待机 · 将被 #{sh.Winner.Rank} 遮蔽";
                            detail = sh.PassThroughCut
                                ? $"开启治理后将被 #{sh.Winner.Rank}「{shWinnerDisplay}」不干预放行截断"
                                : $"开启治理后将被 #{sh.Winner.Rank}「{shWinnerDisplay}」遮蔽";
                        }
                        else if (hardProt.IsProtected)
                        {
                            status = "skipped_scope";
                            statusLabel = hardProt.StatusLabel;
                            detail = hardProt.Detail;
                            procSkipped = true;
                        }
                        else if (!sh.PassThroughCut && disallowedHit != null)
                        {
                            if (target?.Scope != null)
                            {
                                status = "skipped_scope";
                                statusLabel = target.Scope switch
                                {
                                    ScopeSelf => "自身保护",
                                    ScopeCritical => "系统关键",
                                    ScopeProtected => "系统硬锁",
                                    _ => "范围跳过"
                                };
                                scopeCode = target.Scope;
                                if (target.Scope is ScopeSelf or ScopeCritical or ScopeProtected)
                                    itemIsProtected = true;
                                detail = ScopeReason(target.Scope);
                                if (target.Scope == ScopeNeedsAdmin) needsAdminHint = true;
                                procSkipped = true;
                            }
                            else
                            {
                                status = "shadowed";
                                statusLabel = $"被 #{disallowedHit.Compiled.Rank} 禁止压制";
                                detail = $"同目标命中 #{disallowedHit.Compiled.Rank}「{GovernanceRuleMatcher.FormatRuleDisplayName(disallowedHit.Compiled.Rule)}」禁止运行规则，本规则已跳过";
                            }
                        }
                        else
                        {
                            status = "shadowed";
                            statusLabel = sh.PassThroughCut
                                ? $"被 #{sh.Winner.Rank} 放行截断"
                                : $"被 #{sh.Winner.Rank} 遮蔽";
                            detail = sh.PassThroughCut
                                ? $"已被 #{sh.Winner.Rank}「{shWinnerDisplay}」不干预放行截断"
                                : $"已被 #{sh.Winner.Rank}「{shWinnerDisplay}」优先接管";
                        }

                        var item = new MatchedInstanceItem(
                            Pid: p.Pid,
                            CreateTime: row.CreateTimeStr,
                            Name: p.Name,
                            ExePath: row.ExePath,
                            NormalizedPath: row.NormPath,
                            MatchSpan: sh.MatchSpan,
                            Status: status,
                            StatusLabel: statusLabel,
                            Detail: detail,
                            IsProtected: itemIsProtected,
                            ScopeCode: scopeCode,
                            DeniedActions: Array.Empty<string>(),
                            WinnerRuleId: effectiveWinner.Rule.Id,
                            WinnerRank: effectiveWinner.Rank,
                            WinnerPattern: winnerDisplayPattern,
                            PassThroughCut: sh.PassThroughCut,
                            ConflictRuleId: arb.ConflictSource?.RuleId,
                            ConflictRank: arb.ConflictSource?.Rank,
                            MetricText: null,
                            ActiveProgressBucket: null,
                            WinnerNote: string.IsNullOrWhiteSpace(winnerNote) ? null : winnerNote);

                        ruleBuckets[pr.Id].Add(item);
                        procEntries.Add(new ProcessObservationEntry(
                            pr.Id, "Rule", sh.Compiled.Rank, GovernanceRuleMatcher.FormatPatternLabel(pr),
                            FormatRuleLabel(pr), "shadowed",
                            item.Status, item.StatusLabel, item.Detail,
                            pr.Note ?? "", item.ScopeCode));
                    }

                    // 3. Disabled permanent rules (standby preview only)
                    foreach (var hit in arb.DisabledPermanentHits)
                    {
                        var pr = (ProcessRule)hit.Compiled.Rule;
                        var item = new MatchedInstanceItem(
                            Pid: p.Pid, CreateTime: row.CreateTimeStr, Name: p.Name,
                            ExePath: row.ExePath, NormalizedPath: row.NormPath, MatchSpan: hit.MatchSpan,
                            Status: "standby", StatusLabel: "规则已停用", Detail: "规则处于停用状态，未执行",
                            IsProtected: hardProt.IsProtected, ScopeCode: hardProt.IsProtected ? hardProt.ScopeCode : null,
                            DeniedActions: Array.Empty<string>(), WinnerRuleId: null, WinnerRank: null, WinnerPattern: null,
                            PassThroughCut: false, ConflictRuleId: null, ConflictRank: null,
                            MetricText: null, ActiveProgressBucket: null);
                        ruleBuckets[pr.Id].Add(item);
                    }

                    // 4. Enabled Limiters
                    foreach (var hit in arb.MatchedLimiters)
                    {
                        var lr = (CpuLimiterRule)hit.Compiled.Rule;
                        hasEnabledRuleHit = true;
                        var item = BuildLimiterInstanceItem(
                            p, row.CreateTimeStr, row.ExePath, row.NormPath, hardProt,
                            target, lr, hit.MatchSpan, hasActiveLimit, cfg.MasterEnabled, now);
                        ruleBuckets[lr.Id].Add(item);
                        if (item.ScopeCode == ScopeNeedsAdmin) needsAdminHint = true;
                        if (item.Status is "applied" or "partial_denied" or "temp_or_retry") procApplied = true;
                        if (item.Status == "skipped_scope") procSkipped = true;
                        procEntries.Add(new ProcessObservationEntry(
                            lr.Id, "Limiter", hit.Compiled.Rank, GovernanceRuleMatcher.FormatPatternLabel(lr),
                            $"限流 ≥{lr.CpuThresholdPct:0.#}%", "automation", item.Status, item.StatusLabel, item.Detail,
                            lr.Note ?? "", item.ScopeCode));
                    }

                    foreach (var hit in arb.DisabledLimiters)
                    {
                        var lr = (CpuLimiterRule)hit.Compiled.Rule;
                        ruleBuckets[lr.Id].Add(new MatchedInstanceItem(
                            p.Pid, row.CreateTimeStr, p.Name, row.ExePath, row.NormPath, hit.MatchSpan,
                            "standby", "规则已停用", "限流规则处于停用状态，未执行",
                            hardProt.IsProtected, hardProt.IsProtected ? hardProt.ScopeCode : null,
                            Array.Empty<string>(), null, null, null, false, null, null,
                            p.RatesPending ? "CPU 待采样" : $"CPU {p.CpuPct:0.0}%", null));
                    }

                    // 5. Enabled Watchdogs
                    foreach (var hit in arb.MatchedWatchdogs)
                    {
                        var wr = (WatchdogRule)hit.Compiled.Rule;
                        hasEnabledRuleHit = true;
                        int instCount = watchInstanceCounts.GetValueOrDefault(wr.Id);
                        var item = BuildWatchdogInstanceItem(
                            p, row.CreateTimeStr, row.ExePath, row.NormPath, hardProt,
                            target, wr, hit.MatchSpan, hasActiveWatchIo ? watchRec : null,
                            instCount, arb.ConflictSource, cfg.MasterEnabled, now);
                        ruleBuckets[wr.Id].Add(item);
                        if (item.ScopeCode == ScopeNeedsAdmin) needsAdminHint = true;
                        if (item.Status is "applied" or "partial_denied" or "temp_or_retry") procApplied = true;
                        if (item.Status == "skipped_scope") procSkipped = true;
                        procEntries.Add(new ProcessObservationEntry(
                            wr.Id, "Watchdog", hit.Compiled.Rank, GovernanceRuleMatcher.FormatPatternLabel(wr),
                            $"看门狗 {wr.Metric}→{wr.Action}", "automation", item.Status, item.StatusLabel, item.Detail,
                            wr.Note ?? "", item.ScopeCode));
                    }

                    foreach (var hit in arb.DisabledWatchdogs)
                    {
                        var wr = (WatchdogRule)hit.Compiled.Rule;
                        ruleBuckets[wr.Id].Add(new MatchedInstanceItem(
                            p.Pid, row.CreateTimeStr, p.Name, row.ExePath, row.NormPath, hit.MatchSpan,
                            "standby", "规则已停用", "看门狗规则处于停用状态，未执行",
                            hardProt.IsProtected, hardProt.IsProtected ? hardProt.ScopeCode : null,
                            Array.Empty<string>(), null, null, null, false, null, null,
                            FormatWatchdogMetric(wr, p, 0), null));
                    }

                    if (hasEnabledRuleHit)
                    {
                        matchedKeys.Add(row.Key);
                        if (procApplied) appliedKeys.Add(row.Key);
                        if (procSkipped && !procApplied) skippedKeys.Add(row.Key);
                    }

                    if (procEntries.Count > 0 && (includeAllProcessEntries || (!string.IsNullOrEmpty(onlyProcessKey) && string.Equals(row.Key, onlyProcessKey, StringComparison.Ordinal))))
                    {
                        byProcess[row.Key] = new ProcessObservation(
                            Key: row.Key,
                            Pid: p.Pid,
                            CreateTime: row.CreateTimeStr,
                            EffectiveSummary: BuildProcessEffectiveSummary(procEntries, cfg.MasterEnabled),
                            NeedsAdminHint: needsAdminHint,
                            Entries: procEntries.ToArray());
                    }
                }
            }

            // Build per-rule observations with deterministic ordering and 200-item cap.
            var byRule = new Dictionary<string, RuleObservation>(StringComparer.OrdinalIgnoreCase);
            foreach (var cr in compiled.Rules.Concat(compiled.Limiters).Concat(compiled.Watchdogs))
            {
                var list = ruleBuckets[cr.Rule.Id];
                int total = list.Count;
                int effectiveCount = 0, skippedCount = 0, shadowedCount = 0, protectedSkippedCount = 0, selfSkippedCount = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    var inst = list[i];
                    switch (inst.Status)
                    {
                        case "applied":
                        case "partial_denied":
                        case "temp_or_retry":
                            effectiveCount++;
                            break;
                        case "skipped_scope":
                            skippedCount++;
                            if (inst.IsProtected || inst.ScopeCode is ScopeSelf or ScopeCritical or ScopeProtected)
                                protectedSkippedCount++;
                            if (inst.ScopeCode == ScopeSelf)
                                selfSkippedCount++;
                            break;
                        case "shadowed":
                            shadowedCount++;
                            break;
                    }
                }

                list.Sort(CompareObservationInstances);
                int truncated = Math.Max(0, total - MaxInstancesPerRuleObservation);
                var capped = truncated > 0 ? list.GetRange(0, MaxInstancesPerRuleObservation).ToArray() : list.ToArray();

                LiveShadowSource[] shadowSources = Array.Empty<LiveShadowSource>();
                if (ruleShadowSources.TryGetValue(cr.Rule.Id, out var sMap) && sMap.Count > 0)
                {
                    shadowSources = sMap
                        .OrderBy(kv => kv.Value.Rank)
                        .Select(kv => new LiveShadowSource(kv.Key, kv.Value.Rank, kv.Value.Pattern, kv.Value.PassThrough, kv.Value.Hollow, kv.Value.Count, kv.Value.Note))
                        .ToArray();
                }

                liveHollowWarnings.TryGetValue(cr.Rule.Id, out string? hollowWarn);
                byRule[cr.Rule.Id] = new RuleObservation(
                    RuleId: cr.Rule.Id,
                    Kind: cr.Kind,
                    Rank: cr.Rank,
                    Enabled: cr.Rule.Enabled,
                    Quarantined: cr.IsQuarantined,
                    InvalidReason: cr.Rule.InvalidReason,
                    RegexTimeoutTripped: cr.RegexTimeoutTripped,
                    TotalMatchedCount: total,
                    EffectiveCount: effectiveCount,
                    SkippedCount: skippedCount,
                    ShadowedCount: shadowedCount,
                    TruncatedCount: truncated,
                    HollowShadowWarning: hollowWarn,
                    LiveShadowedBy: shadowSources,
                    Instances: capped,
                    ProtectedSkippedCount: protectedSkippedCount,
                    SelfSkippedCount: selfSkippedCount);
            }

            var countsObj = new GovernanceSummaryCounts(matchedKeys.Count, appliedKeys.Count, skippedKeys.Count);
            if (live)
            {
                _matchedInstanceCount = countsObj.MatchedInstances;
                _appliedInstanceCount = countsObj.AppliedInstances;
                _skippedInstanceCount = countsObj.SkippedInstances;
                Publish();
            }

            return new GovernanceObservationSnapshot(
                ConfigRevision: configRev,
                SampleSeq: sampleSeq,
                TimestampMs: timestampMs,
                Live: live,
                Reason: live ? "" : reason,
                MasterEnabled: cfg.MasterEnabled,
                SummaryCounts: countsObj,
                PerformanceTriggers: perfTriggers.OrderBy(x => x.RuleRank).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Pid).ToArray(),
                ByRule: byRule,
                ByProcess: byProcess,
                ByProcessComplete: includeAllProcessEntries);
        }
    }

    private static MatchedInstanceItem BuildPermanentInstanceItem(
        ProcessEntry p,
        string createTimeStr,
        string exePath,
        string normPath,
        HardProtectionInfo hardProt,
        Target? target,
        ProcessRule pr,
        int rank,
        int[]? matchSpan,
        bool isPrimary,
        bool hasActiveBalance,
        bool hasActiveLimit,
        ConflictSourceInfo? conflict,
        CompiledRule? disallowedCompiled,
        bool masterEnabled,
        long configRev,
        long now)
    {
        string status;
        string statusLabel;
        string detail;
        string? scopeCode = null;
        string[] denied = Array.Empty<string>();
        string? winnerRuleId = null;
        int? winnerRank = null;
        string? winnerPattern = null;
        string? winnerNote = null;
        string? conflictRuleId = pr.KeepRunning ? conflict?.RuleId : null;
        int? conflictRank = pr.KeepRunning ? conflict?.Rank : null;
        bool isProtected = hardProt.IsProtected;

        if (!masterEnabled)
        {
            status = "standby";
            statusLabel = "待机未执行";
            detail = "智能治理总开关已关闭，仅实时预览命中";
            if (hardProt.IsProtected) scopeCode = hardProt.ScopeCode;
        }
        else if (hardProt.IsProtected)
        {
            status = "skipped_scope";
            statusLabel = hardProt.StatusLabel;
            scopeCode = hardProt.ScopeCode;
            detail = hardProt.Detail;
        }
        else if (target?.Scope != null)
        {
            status = "skipped_scope";
            statusLabel = target.Scope switch
            {
                ScopeSelf => "自身保护",
                ScopeCritical => "系统关键",
                ScopeProtected => "系统硬锁",
                _ => "范围跳过"
            };
            scopeCode = target.Scope;
            if (target.Scope is ScopeSelf or ScopeCritical or ScopeProtected)
                isProtected = true;
            long delay = ScopeReprobeMs(target.Scope);
            detail = pr.ForceScope && target.Scope == ScopeDenied
                ? "强制启用仍被系统拒绝访问（可能受内核保护）；10 分钟后重新检查"
                : $"{ScopeReason(target.Scope)}；{(delay < 0 ? "此实例不再重试" : "10 分钟后重新检查")}";
        }
        else if (disallowedCompiled != null)
        {
            if (string.Equals(pr.Id, disallowedCompiled.Rule.Id, StringComparison.OrdinalIgnoreCase))
            {
                status = "applied";
                statusLabel = "禁止运行";
                detail = "禁止运行规则生效（已触发或将终止该实例）";
            }
            else
            {
                status = "shadowed";
                statusLabel = $"被 #{disallowedCompiled.Rank} 禁止压制";
                detail = $"同目标命中 #{disallowedCompiled.Rank}「{GovernanceRuleMatcher.FormatRuleDisplayName(disallowedCompiled.Rule)}」禁止运行规则，本规则已跳过";
                winnerRuleId = disallowedCompiled.Rule.Id;
                winnerRank = disallowedCompiled.Rank;
                winnerPattern = GovernanceRuleMatcher.FormatPatternLabel(disallowedCompiled.Rule);
                winnerNote = string.IsNullOrWhiteSpace(disallowedCompiled.Rule.Note) ? null : disallowedCompiled.Rule.Note;
                conflictRuleId = disallowedCompiled.Rule.Id;
                conflictRank = disallowedCompiled.Rank;
            }
        }
        else if (isPrimary && GovernanceRuleArbiter.IsWhitelistRule(pr))
        {
            status = "applied";
            statusLabel = "白名单";
            detail = "命中即停（不调整进程，停止匹配后续永久规则）";
        }
        else if (pr.KeepRunning && conflict != null)
        {
            status = "shadowed";
            statusLabel = "冲突抑制";
            string conflictDisplay = !string.IsNullOrWhiteSpace(conflict.Note) ? conflict.Note.Trim() : conflict.Pattern;
            detail = $"保活已被 #{conflict.Rank}「{conflictDisplay}」终止规则抑制";
        }
        else if (isPrimary && (hasActiveBalance || hasActiveLimit))
        {
            status = "temp_or_retry";
            statusLabel = hasActiveLimit ? "限流接管中" : "ProBalance 接管中";
            detail = hasActiveLimit ? "当前正由 CPU 限流临时接管，结束后恢复永久规则" : "当前正由 ProBalance 临时降权接管";
        }
        else
        {
            var deniedList = target != null && target.Denied.Count > 0 ? target.Denied.OrderBy(x => x, StringComparer.Ordinal).ToList() : new List<string>();
            bool gpuSkippedProtected = pr.GpuPriority.HasValue && ProcessClassifier.IsGpuPriorityProtected(p.Pid, p.Name);
            if (gpuSkippedProtected && !deniedList.Contains("gpu_priority"))
                deniedList.Add("gpu_priority");

            if (deniedList.Count > 0)
            {
                status = "partial_denied";
                statusLabel = "部分生效";
                denied = deniedList.ToArray();
                detail = gpuSkippedProtected && deniedList.Count == 1
                    ? "其余项已生效；系统音频/核心进程跳过 GPU 优先级"
                    : $"部分项受限已跳过：{string.Join("、", denied)}";
            }
            else if (isPrimary && target != null && target.Revision != configRev && target.Retry > now && GovernanceRuleArbiter.HasSchedulingActions(pr))
            {
                status = "temp_or_retry";
                statusLabel = "退避重试中";
                detail = "写入暂未确认，等待退避重试";
            }
            else
            {
                status = "applied";
                statusLabel = "已生效";
                string summary = FormatRuleLabel(pr);
                detail = string.IsNullOrEmpty(summary) ? "规则已生效" : $"已生效：{summary}";
            }
        }

        return new MatchedInstanceItem(
            Pid: p.Pid,
            CreateTime: createTimeStr,
            Name: p.Name,
            ExePath: exePath,
            NormalizedPath: normPath,
            MatchSpan: matchSpan,
            Status: status,
            StatusLabel: statusLabel,
            Detail: detail,
            IsProtected: isProtected,
            ScopeCode: scopeCode,
            DeniedActions: denied,
            WinnerRuleId: winnerRuleId,
            WinnerRank: winnerRank,
            WinnerPattern: winnerPattern,
            PassThroughCut: false,
            ConflictRuleId: conflictRuleId,
            ConflictRank: conflictRank,
            MetricText: null,
            ActiveProgressBucket: null,
            WinnerNote: winnerNote);
    }

    private static MatchedInstanceItem BuildLimiterInstanceItem(
        ProcessEntry p,
        string createTimeStr,
        string exePath,
        string normPath,
        HardProtectionInfo hardProt,
        Target? target,
        CpuLimiterRule lr,
        int[]? matchSpan,
        bool hasActiveLimit,
        bool masterEnabled,
        long now)
    {
        string cpuText = p.RatesPending ? "CPU 待采样" : $"CPU {p.CpuPct:0.0}%";
        string status;
        string statusLabel;
        string detail;
        string metricText = $"{cpuText} / 阈值 {lr.CpuThresholdPct:0.#}%";
        int? bucket = null;
        string? scopeCode = null;
        bool isProtected = hardProt.IsProtected;

        if (!masterEnabled)
        {
            status = "standby";
            statusLabel = "待机未执行";
            detail = "智能治理总开关已关闭，仅预览命中";
            if (hardProt.IsProtected) scopeCode = hardProt.ScopeCode;
        }
        else if (hardProt.IsProtected)
        {
            status = "skipped_scope";
            statusLabel = hardProt.StatusLabel;
            scopeCode = hardProt.ScopeCode;
            detail = hardProt.Detail;
        }
        else if (target?.Scope != null)
        {
            status = "skipped_scope";
            statusLabel = target.Scope switch
            {
                ScopeSelf => "自身保护",
                ScopeCritical => "系统关键",
                ScopeProtected => "系统硬锁",
                _ => "范围跳过"
            };
            scopeCode = target.Scope;
            if (target.Scope is ScopeSelf or ScopeCritical or ScopeProtected)
                isProtected = true;
            detail = ScopeReason(target.Scope);
        }
        else if (hasActiveLimit && target != null && now < target.LimitUntil &&
                 (string.IsNullOrEmpty(target.ActiveLimiterRuleId) || string.Equals(target.ActiveLimiterRuleId, lr.Id, StringComparison.OrdinalIgnoreCase)))
        {
            int rem = Math.Max(0, (int)Math.Ceiling((target.LimitUntil - now) / 1000.0));
            status = "temp_or_retry";
            statusLabel = "限流中";
            metricText = $"限流中 · 剩 {rem}s";
            detail = $"{cpuText}，正在执行 CPU 限流（剩余 {rem}s）";
            bucket = rem;
        }
        else if (target != null && target.LimitAfter > now && target.LimitCooldown > 0 && target.LimitAfter - now <= target.LimitCooldown * 1000L + 5000L)
        {
            int rem = Math.Max(0, (int)Math.Ceiling((target.LimitAfter - now) / 1000.0));
            status = "temp_or_retry";
            statusLabel = "冷却中";
            metricText = $"冷却中 · 剩 {rem}s";
            detail = $"限流冷却中（剩余 {rem}s）";
            bucket = rem;
        }
        else if (target != null && target.Holds.TryGetValue("l:" + lr.Id, out long holdStart))
        {
            int held = Math.Clamp((int)((now - holdStart) / 1000L), 0, lr.TriggerSeconds);
            status = "temp_or_retry";
            statusLabel = "持续超限";
            metricText = $"{cpuText} · 持续 {held}/{lr.TriggerSeconds}s";
            detail = $"持续超过 {lr.CpuThresholdPct:0.#}% 阈值（{held}/{lr.TriggerSeconds}s）";
            bucket = held;
        }
        else
        {
            status = "applied";
            statusLabel = "监测中";
            detail = $"实时监测中（阈值 ≥ {lr.CpuThresholdPct:0.#}% 持续 {lr.TriggerSeconds}s）";
        }

        return new MatchedInstanceItem(
            p.Pid, createTimeStr, p.Name, exePath, normPath, matchSpan,
            status, statusLabel, detail, isProtected, scopeCode,
            Array.Empty<string>(), null, null, null, false, null, null,
            metricText, bucket);
    }

    private static MatchedInstanceItem BuildWatchdogInstanceItem(
        ProcessEntry p,
        string createTimeStr,
        string exePath,
        string normPath,
        HardProtectionInfo hardProt,
        Target? target,
        WatchdogRule wr,
        int[]? matchSpan,
        GovernanceRestraintRecord? activeWatchIo,
        int instanceCount,
        ConflictSourceInfo? conflict,
        bool masterEnabled,
        long now)
    {
        string metric = FormatWatchdogMetric(wr, p, instanceCount);
        string status;
        string statusLabel;
        string detail;
        string metricText = metric;
        int? bucket = null;
        string? scopeCode = null;
        bool isProtected = hardProt.IsProtected;

        if (!masterEnabled)
        {
            status = "standby";
            statusLabel = "待机未执行";
            detail = "智能治理总开关已关闭，仅预览命中";
            if (hardProt.IsProtected) scopeCode = hardProt.ScopeCode;
        }
        else if (hardProt.IsProtected)
        {
            status = "skipped_scope";
            statusLabel = hardProt.StatusLabel;
            scopeCode = hardProt.ScopeCode;
            detail = hardProt.Detail;
        }
        else if (target?.Scope != null && wr.Action != "log")
        {
            status = "skipped_scope";
            statusLabel = target.Scope switch
            {
                ScopeSelf => "自身保护",
                ScopeCritical => "系统关键",
                ScopeProtected => "系统硬锁",
                _ => "范围跳过"
            };
            scopeCode = target.Scope;
            if (target.Scope is ScopeSelf or ScopeCritical or ScopeProtected)
                isProtected = true;
            detail = ScopeReason(target.Scope);
        }
        else if (wr.Action == "restart" && conflict != null)
        {
            status = "shadowed";
            statusLabel = "冲突抑制";
            string conflictDisplay = !string.IsNullOrWhiteSpace(conflict.Note) ? conflict.Note.Trim() : conflict.Pattern;
            detail = $"重启已被 #{conflict.Rank}「{conflictDisplay}」终止规则抑制";
        }
        else if (wr.Action == "lower_io" && activeWatchIo != null &&
                 (target?.WatchdogIoRuleId == null || string.Equals(target.WatchdogIoRuleId, wr.Id, StringComparison.OrdinalIgnoreCase)))
        {
            status = "temp_or_retry";
            if (target != null && target.Holds.TryGetValue("wr:" + wr.Id, out long wrStart))
            {
                int held = Math.Clamp((int)((now - wrStart) / 1000L), 0, 5);
                statusLabel = "I/O 降档恢复中";
                metricText = $"I/O 降档 · 回落 {held}/5s";
                detail = $"I/O 优先级已降档，负载回落恢复倒计时 {held}/5s";
                bucket = held;
            }
            else
            {
                statusLabel = "I/O 降档中";
                metricText = $"I/O 降档中 · {metric}";
                detail = $"I/O 优先级已临时降至 {activeWatchIo.AppliedIoPriority}（原 {activeWatchIo.OriginalIoPriority}）";
                bucket = 0;
            }
        }
        else if (target != null && target.Holds.TryGetValue("w:" + wr.Id, out long holdStart))
        {
            int held = Math.Clamp((int)((now - holdStart) / 1000L), 0, wr.DurationSeconds);
            status = "temp_or_retry";
            statusLabel = "持续超限";
            metricText = $"{metric} · 持续 {held}/{wr.DurationSeconds}s";
            detail = $"指标持续达标（{held}/{wr.DurationSeconds}s）";
            bucket = held;
        }
        else
        {
            status = "applied";
            statusLabel = "监测中";
            detail = $"实时监测中（{metric} / 阈值 {wr.Threshold:0.##}）";
        }

        return new MatchedInstanceItem(
            p.Pid, createTimeStr, p.Name, exePath, normPath, matchSpan,
            status, statusLabel, detail, isProtected, scopeCode,
            Array.Empty<string>(), null, null, null, false,
            wr.Action == "restart" ? conflict?.RuleId : null,
            wr.Action == "restart" ? conflict?.Rank : null,
            metricText, bucket);
    }

    private static string FormatWatchdogMetric(WatchdogRule wr, ProcessEntry p, int instanceCount) => wr.Metric switch
    {
        "cpu_pct" => p.RatesPending ? "CPU 待采样" : $"CPU {p.CpuPct:0.0}%",
        "private_ws_mb" => $"私有内存 {p.PrivateWsMb:0.0} MiB",
        "commit_mb" => $"提交内存 {p.CommitMb:0.0} MiB",
        "io_mb_sec" => p.RatesPending ? "I/O 待采样" : $"I/O {p.IoReadMbSec + p.IoWriteMbSec:0.1} MB/s",
        "instance_count" => $"实例数 {instanceCount}",
        _ => wr.Metric
    };

    private static string FormatRuleLabel(ProcessRule r)
    {
        var parts = new List<string>(4);
        if (r.Disallowed) parts.Add("禁止运行");
        if (r.CpuPriority != null) parts.Add($"优先级:{r.CpuPriority}");
        if (r.AffinityMask is ulong m) parts.Add($"硬亲和:0x{m:X}");
        if (!string.Equals(r.CpuSetMode, "none", StringComparison.OrdinalIgnoreCase)) parts.Add($"软核:{r.CpuSetMode}");
        if (r.EcoMode is bool eco) parts.Add(eco ? "效率模式开" : "效率模式关");
        if (r.IoPriority is int io) parts.Add($"I/O:{io}");
        if (r.GpuPriority is int gp) parts.Add($"GPU:{gp}");
        if (r.ExcludeFromProBalance) parts.Add("免 ProBalance");
        if (r.PerformanceMode) parts.Add("性能模式");
        if (r.KeepRunning) parts.Add("自动保活");
        if (r.MaxInstances is int max) parts.Add($"上限:{max}");
        if (r.InstanceBalance) parts.Add("多实例均衡");
        if (r.ForceScope) parts.Add("强制启用");
        if (GovernanceRuleArbiter.IsWhitelistRule(r)) parts.Add("白名单（不调整）");
        int extraCount = r.ExtraMatches?.Count(e => e != null && !string.IsNullOrWhiteSpace(e.Pattern)) ?? 0;
        if (extraCount > 0) parts.Add($"(+{extraCount})");
        return string.Join(" · ", parts);
    }

    private static string BuildProcessEffectiveSummary(List<ProcessObservationEntry> entries, bool masterEnabled)
    {
        if (!masterEnabled) return $"待机命中 {entries.Count} 条规则（总开关未开启）";
        var primary = entries.FirstOrDefault(e => e.Role is "primary" or "passthrough");
        if (primary != null)
        {
            string title = !string.IsNullOrWhiteSpace(primary.Note) ? $"「{primary.Note.Trim()}」" : "";
            return $"主规则 #{primary.Rank}{title}（{primary.StatusLabel}）" + (entries.Count > 1 ? $" · 共命中 {entries.Count} 条" : "");
        }
        var first = entries[0];
        string firstTitle = !string.IsNullOrWhiteSpace(first.Note) ? $"「{first.Note.Trim()}」" : "";
        return $"命中 #{first.Rank}{firstTitle}（{first.StatusLabel}）" + (entries.Count > 1 ? $" · 共命中 {entries.Count} 条" : "");
    }

    private static int StatusSortOrder(string status) => status switch
    {
        "partial_denied" => 0,
        "temp_or_retry" => 1,
        "applied" => 2,
        "standby" => 3,
        "shadowed" => 4,
        "skipped_scope" => 5,
        _ => 6
    };

    private static int CompareObservationInstances(MatchedInstanceItem a, MatchedInstanceItem b)
    {
        int c = StatusSortOrder(a.Status).CompareTo(StatusSortOrder(b.Status));
        if (c != 0) return c;
        c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        if (c != 0) return c;
        c = a.Pid.CompareTo(b.Pid);
        if (c != 0) return c;
        return string.Compare(a.CreateTime, b.CreateTime, StringComparison.Ordinal);
    }

    /// <summary>
    /// Computes a stable 64-bit FNV-1a digest for observation deduplication.
    /// Deliberately excludes wall-clock timestamps, sampleSeq, and fluctuating non-countdown metrics
    /// so steady-state frames push 0 bytes over IPC.
    /// </summary>
    public static ulong ComputeObservationDigest(GovernanceObservationSnapshot obs)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong h = offset;

        void MixLong(long v)
        {
            unchecked
            {
                ulong uv = (ulong)v;
                for (int i = 0; i < 8; i++)
                {
                    h ^= (uv >> (i * 8)) & 0xFF;
                    h *= prime;
                }
            }
        }
        void MixString(string? s)
        {
            if (s == null) { MixLong(-1); return; }
            MixLong(s.Length);
            unchecked
            {
                for (int i = 0; i < s.Length; i++)
                {
                    h ^= (byte)(s[i] & 0xFF);
                    h *= prime;
                    h ^= (byte)(s[i] >> 8);
                    h *= prime;
                }
            }
        }

        MixLong(obs.ConfigRevision);
        MixLong(obs.MasterEnabled ? 1 : 0);
        MixLong(obs.Live ? 1 : 0);
        MixLong(obs.ByProcessComplete ? 1 : 0);
        MixString(obs.Reason);
        MixLong(obs.SummaryCounts.MatchedInstances);
        MixLong(obs.SummaryCounts.AppliedInstances);
        MixLong(obs.SummaryCounts.SkippedInstances);

        MixLong(obs.PerformanceTriggers.Length);
        foreach (var pt in obs.PerformanceTriggers)
        {
            MixLong(pt.Pid);
            MixString(pt.CreateTime);
            MixString(pt.RuleId);
            MixLong(pt.RuleRank);
            MixString(pt.RuleNote);
        }

        foreach (var kv in obs.ByRule.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var r = kv.Value;
            MixString(r.RuleId);
            MixLong(r.Rank);
            MixLong(r.Enabled ? 1 : 0);
            MixLong(r.Quarantined ? 1 : 0);
            MixLong(r.RegexTimeoutTripped ? 1 : 0);
            MixLong(r.TotalMatchedCount);
            MixLong(r.EffectiveCount);
            MixLong(r.SkippedCount);
            MixLong(r.ShadowedCount);
            MixLong(r.ProtectedSkippedCount);
            MixLong(r.SelfSkippedCount);
            MixString(r.HollowShadowWarning);
            MixLong(r.LiveShadowedBy.Length);
            foreach (var src in r.LiveShadowedBy)
            {
                MixString(src.RuleId);
                MixLong(src.Rank);
                MixString(src.Note);
                MixLong(src.PassThrough ? 1 : 0);
                MixLong(src.Hollow ? 1 : 0);
                MixLong(src.Count);
            }
            foreach (var inst in r.Instances)
            {
                MixLong(inst.Pid);
                MixString(inst.CreateTime);
                MixString(inst.Status);
                MixString(inst.ScopeCode);
                MixLong(inst.DeniedActions.Length);
                foreach (var da in inst.DeniedActions) MixString(da);
                MixString(inst.WinnerRuleId);
                MixLong(inst.WinnerRank ?? -1);
                MixString(inst.WinnerNote);
                MixLong(inst.PassThroughCut ? 1 : 0);
                MixString(inst.ConflictRuleId);
                MixLong(inst.ConflictRank ?? -1);
                MixLong(inst.MatchSpan != null ? inst.MatchSpan[0] : -1);
                MixLong(inst.MatchSpan != null ? inst.MatchSpan[1] : -1);
                MixLong(inst.ActiveProgressBucket ?? -1);
            }
        }

        MixLong(obs.ByProcess.Count);
        foreach (var kv in obs.ByProcess.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            MixString(kv.Key);
            MixLong(kv.Value.NeedsAdminHint ? 1 : 0);
        }
        return h;
    }
}
