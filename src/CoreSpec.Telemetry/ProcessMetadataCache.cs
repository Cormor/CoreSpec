using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

public sealed record ProcessMeta(
    string ExePath,
    string Publisher,
    string Description,
    bool IsCritical,
    ulong AffinityMask = 0);

/// <summary>
/// Bounded asynchronous metadata resolver keyed by (uint Pid, long CreateTime) to prevent PID-reuse mismatch.
/// Also maintains a low-frequency SCM PID->services map for svchost.exe and on-demand single-process deep inspection.
/// </summary>
public sealed class ProcessMetadataCache : IDisposable
{
    private readonly record struct ProcKey(uint Pid, long CreateTime);
    private readonly record struct PathMeta(string Publisher, string Description);
    private readonly record struct AffinityOverride(ulong Mask, long Seq);

    private readonly ConcurrentDictionary<ProcKey, ProcessMeta> _procCache = new();
    private readonly ConcurrentDictionary<ProcKey, AffinityOverride> _affinityOverrides = new();
    private long _affinityOverrideSeq;
    private const long InFlight = long.MaxValue;
    private const int FailureCooldownMs = 30_000;
    private readonly ConcurrentDictionary<ProcKey, long> _pendingOrRetryAt = new();
    private readonly ConcurrentDictionary<string, PathMeta> _pathCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly Channel<ProcKey> _channel;
    private readonly Func<uint, long, ProcessMeta?> _resolve;
    private readonly Func<long> _now;

    private readonly CancellationTokenSource _cts = new();
    private readonly object _workerLock = new();
    private readonly Dictionary<int, Task> _activeWorkerTasks = new(2);
    private int _nextWorkerId;
    private int _activeWorkers;
    private int _busyWorkers;
    private readonly int _idleTimeoutMs;

    private const int DefaultIdleTimeoutMs = 5_000;
    private const int MaxPathCacheEntries = 512;

    private volatile Dictionary<uint, List<string>> _servicesByPid = new();
    private volatile Dictionary<uint, string> _serviceSummaryByPid = new();
    private long _lastServiceRefreshTick;
    private int _serviceRefreshRunning;
    private volatile bool _disposed;

    public ProcessMetadataCache() : this(2048, null, static () => Environment.TickCount64, DefaultIdleTimeoutMs) { }

    internal ProcessMetadataCache(int capacity, Func<uint, long, ProcessMeta?>? resolve, Func<long> now, int idleTimeoutMs = DefaultIdleTimeoutMs)
    {
        _resolve = resolve ?? ((pid, created) => ResolveProcessMeta(new ProcKey(pid, created)));
        _now = now;
        _idleTimeoutMs = Math.Max(50, idleTimeoutMs);
        // DropWrite reports success even when the item was discarded. Wait + TryWrite
        // reports rejection immediately, without making the scanner wait for space.
        _channel = Channel.CreateBounded<ProcKey>(capacity);
    }

    internal int ActiveWorkerCount
    {
        get { lock (_workerLock) return _activeWorkers; }
    }

    public ProcessMeta? TryGetCached(uint pid, long createTime)
    {
        if (pid <= 4 || _disposed) return null;
        return _procCache.TryGetValue(new ProcKey(pid, createTime), out var meta) ? meta : null;
    }

    public ProcessMeta? GetOrSchedule(uint pid, long createTime)
    {
        if (pid == 0 || pid == 4 || _disposed) return null;
        var key = new ProcKey(pid, createTime);
        if (_procCache.TryGetValue(key, out var meta))
            return meta;

        if (_pendingOrRetryAt.TryGetValue(key, out long retryAt))
        {
            if (retryAt == InFlight || _now() < retryAt ||
                !_pendingOrRetryAt.TryUpdate(key, InFlight, retryAt))
                return null;
        }
        else if (!_pendingOrRetryAt.TryAdd(key, InFlight))
            return null;

        // A previous worker may have completed between the first lookup and our claim.
        if (_procCache.TryGetValue(key, out meta) || !_channel.Writer.TryWrite(key))
            _pendingOrRetryAt.TryRemove(key, out _);
        else
            EnsureWorkerStarted();
        return meta;
    }

    private void EnsureWorkerStarted()
    {
        lock (_workerLock)
        {
            if (_disposed) return;
            if (_activeWorkers == 0 ||
                (_activeWorkers < 2 && (Volatile.Read(ref _busyWorkers) >= _activeWorkers || _channel.Reader.Count > 16)))
            {
                _activeWorkers++;
                int workerId = ++_nextWorkerId;
                CancellationToken ct = _cts.Token;
                Task workerTask = Task.Run(() => WorkerLoopAsync(ct, workerId));
                _activeWorkerTasks[workerId] = workerTask;
            }
        }
    }

    public int CachedCount => _procCache.Count;
    public int EnqueuedCount => _pendingOrRetryAt.Count(pair => pair.Value == InFlight);

    public void PruneExited(HashSet<(uint Pid, long CreateTime)> aliveKeys)
    {
        if (_procCache.Count > aliveKeys.Count + 64)
        {
            foreach (var kv in _procCache)
            {
                var k = kv.Key;
                if (!aliveKeys.Contains((k.Pid, k.CreateTime)))
                {
                    _procCache.TryRemove(k, out _);
                }
            }
        }
        if (_pendingOrRetryAt.Count > aliveKeys.Count + 64)
        {
            foreach (var kv in _pendingOrRetryAt)
            {
                var k = kv.Key;
                // Only workers release in-flight keys. Never remove a concurrent retry.
                if (kv.Value != InFlight && !aliveKeys.Contains((k.Pid, k.CreateTime)))
                    _pendingOrRetryAt.TryRemove(kv);
            }
        }
        if (_affinityOverrides.Count > aliveKeys.Count + 64)
        {
            foreach (var kv in _affinityOverrides)
            {
                var k = kv.Key;
                if (!aliveKeys.Contains((k.Pid, k.CreateTime)))
                    _affinityOverrides.TryRemove(k, out _);
            }
        }
    }

    public void RefreshServiceMapIfDue()
    {
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastServiceRefreshTick) < 10_000 && _servicesByPid.Count > 0)
            return;

        Volatile.Write(ref _lastServiceRefreshTick, now);
        try
        {
            var svcMap = ReadActiveServicesByPid();
            var summaryMap = BuildServiceSummaryMap(svcMap);
            _serviceSummaryByPid = summaryMap;
            _servicesByPid = svcMap;
        }
        catch
        {
        }
    }

    public void TriggerServiceMapRefreshIfDue()
    {
        if (_disposed) return;
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastServiceRefreshTick) < 10_000 && _servicesByPid.Count > 0)
            return;

        if (Interlocked.CompareExchange(ref _serviceRefreshRunning, 1, 0) != 0)
            return;

        Volatile.Write(ref _lastServiceRefreshTick, now);
        _ = Task.Run(() =>
        {
            try
            {
                if (!_disposed)
                {
                    var svcMap = ReadActiveServicesByPid();
                    var summaryMap = BuildServiceSummaryMap(svcMap);
                    _serviceSummaryByPid = summaryMap;
                    _servicesByPid = svcMap;
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _serviceRefreshRunning, 0);
            }
        });
    }

    public IReadOnlyList<string> GetServicesForPid(uint pid)
    {
        var map = _servicesByPid;
        return map.TryGetValue(pid, out var list) ? list : Array.Empty<string>();
    }

    public string GetServiceSummaryForPid(uint pid)
    {
        var map = _serviceSummaryByPid;
        return map.TryGetValue(pid, out string? summary) ? summary : "";
    }

    public string? TryResolveExePath(uint pid, long createTime)
    {
        if (pid <= 4 || _disposed) return null;
        if (createTime > 0 &&
            _procCache.TryGetValue(new ProcKey(pid, createTime), out var cached) &&
            !string.IsNullOrEmpty(cached.ExePath))
        {
            return cached.ExePath;
        }

        IntPtr hProc = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return null;

        try
        {
            if (createTime > 0 &&
                (!Kernel32Api.GetProcessTimes(hProc, out var ct, out _, out _, out _) ||
                 ct.ToInt64() != createTime))
            {
                return null;
            }

            string exePath = QueryExePath(hProc);
            return string.IsNullOrEmpty(exePath) ? null : exePath;
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    private static Dictionary<uint, string> BuildServiceSummaryMap(Dictionary<uint, List<string>> map)
    {
        var summaries = new Dictionary<uint, string>(map.Count);
        foreach (var kv in map)
        {
            var list = kv.Value;
            if (list.Count == 0) continue;
            summaries[kv.Key] = list.Count <= 3
                ? string.Join(", ", list)
                : $"{list[0]}, {list[1]}, {list[2]} +{list.Count - 3}";
        }
        return summaries;
    }

    public static unsafe Dictionary<uint, List<string>> ReadActiveServicesByPid()
    {
        var map = new Dictionary<uint, List<string>>();
        IntPtr scm = Advapi32Api.OpenSCManagerW(null, null, NativeConstants.SC_MANAGER_ENUMERATE_SERVICE);
        if (scm == IntPtr.Zero) return map;

        try
        {
            uint bytesNeeded = 0;
            uint returned = 0;
            uint resumeHandle = 0;

            Advapi32Api.EnumServicesStatusExW(
                scm,
                NativeConstants.SC_ENUM_PROCESS_INFO,
                NativeConstants.SERVICE_WIN32,
                NativeConstants.SERVICE_ACTIVE,
                IntPtr.Zero,
                0,
                out bytesNeeded,
                out returned,
                ref resumeHandle,
                null);

            if (bytesNeeded == 0 || bytesNeeded > 16 * 1024 * 1024)
                return map;

            IntPtr buf = Marshal.AllocHGlobal((int)bytesNeeded);
            try
            {
                resumeHandle = 0;
                if (!Advapi32Api.EnumServicesStatusExW(
                    scm,
                    NativeConstants.SC_ENUM_PROCESS_INFO,
                    NativeConstants.SERVICE_WIN32,
                    NativeConstants.SERVICE_ACTIVE,
                    buf,
                    bytesNeeded,
                    out _,
                    out returned,
                    ref resumeHandle,
                    null))
                {
                    return map;
                }

                // x64 ENUM_SERVICE_STATUS_PROCESS stride = 56 bytes
                var entries = (ENUM_SERVICE_STATUS_PROCESS*)buf;
                for (uint i = 0; i < returned; i++)
                {
                    uint pid = entries[i].ServiceStatusProcess.dwProcessId;
                    if (pid == 0) continue;
                    string? svcName = Marshal.PtrToStringUni(entries[i].lpServiceName);
                    if (string.IsNullOrEmpty(svcName)) continue;

                    if (!map.TryGetValue(pid, out var list))
                    {
                        list = new List<string>(2);
                        map[pid] = list;
                    }
                    list.Add(svcName);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        finally
        {
            Advapi32Api.CloseServiceHandle(scm);
        }

        return map;
    }

    // Both the inspector and GPU probe use read-only handles. A failed open
    // may fall back to limited query; never retry by requesting write access.
    public static Microsoft.Win32.SafeHandles.SafeProcessHandle? OpenForInspection(
        uint pid, long expectedCreateTime, out string reason, out int error) =>
        OpenForInspection(pid, expectedCreateTime, out reason, out error, out _);

    public static Microsoft.Win32.SafeHandles.SafeProcessHandle? OpenForInspection(
        uint pid, long expectedCreateTime, out string reason, out int error, out bool fullQuery)
    {
        fullQuery = false;
        error = 0;
        if (pid <= 4 || expectedCreateTime <= 0)
        {
            reason = pid <= 4 ? "kernel_pseudo" : "unverified";
            return null;
        }

        IntPtr raw = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_INFORMATION, false, pid);
        fullQuery = raw != IntPtr.Zero;
        if (raw == IntPtr.Zero && Marshal.GetLastWin32Error() == NativeConstants.ERROR_ACCESS_DENIED)
            raw = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (raw == IntPtr.Zero)
        {
            error = Marshal.GetLastWin32Error();
            reason = error == NativeConstants.ERROR_INVALID_PARAMETER ? "exited" : QueryFailure(error);
            return null;
        }

        var handle = new Microsoft.Win32.SafeHandles.SafeProcessHandle(raw, ownsHandle: true);
        bool verified = Kernel32Api.GetProcessTimes(raw, out var ct, out _, out _, out _);
        if (!verified) error = Marshal.GetLastWin32Error();
        reason = InspectionIdentity(expectedCreateTime, verified, ct.ToInt64(), error);
        if (reason == "ok" && Kernel32Api.GetExitCodeProcess(raw, out var code) && code != 259 /* STILL_ACTIVE */)
            reason = "exited";
        if (reason == "ok") return handle;
        handle.Dispose();
        return null;
    }

    internal static string InspectionIdentity(long expected, bool verified, long actual, int error)
    {
        if (!verified) return error == NativeConstants.ERROR_ACCESS_DENIED ? "access_denied" : "unverified";
        if (expected <= 0 || actual <= 0) return "unverified";
        return actual == expected ? "ok" : "exited";
    }

    private static string QueryFailure(int error) => error switch
    {
        NativeConstants.ERROR_ACCESS_DENIED => "access_denied",
        NativeConstants.ERROR_NOT_SUPPORTED or NativeConstants.ERROR_INVALID_FUNCTION or 127 => "unsupported",
        _ => "unknown"
    };

    public static bool? QueryCritical(IntPtr process)
    {
        try { return Kernel32Api.IsProcessCritical(process, out bool critical) ? critical : null; }
        catch (EntryPointNotFoundException) { Marshal.SetLastPInvokeError(127); return null; }
    }

    // WinBase.h: 0 is WINTCB_LIGHT, not "none". SAME is a creation flag,
    // and unrecognized values are not evidence that a process is unprotected.
    internal static bool? DecodeProtectionLevel(uint level) => level switch
    {
        NativeConstants.PROTECTION_LEVEL_NONE => false,
        <= 8 => true,
        _ => null
    };

    private static bool? QueryWindowsProtection(IntPtr process, out string failure)
    {
        failure = "unknown";
        try
        {
            if (Kernel32Api.GetProcessInformation(process, NativeConstants.ProcessProtectionLevelInfo,
                out uint level, sizeof(uint))) return DecodeProtectionLevel(level);
            int error = Marshal.GetLastWin32Error();
            failure = error == NativeConstants.ERROR_INVALID_PARAMETER ? "unsupported" : QueryFailure(error);
        }
        catch (EntryPointNotFoundException) { failure = "unsupported"; }
        return null;
    }

    private static readonly Lazy<(byte[]? UserSid, uint SessionId, bool HasSessionId)> SelfIdentity = new(CaptureSelfIdentity);

    private static unsafe (byte[]? UserSid, uint SessionId, bool HasSessionId) CaptureSelfIdentity()
    {
        bool hasSession = Kernel32Api.ProcessIdToSessionId((uint)Environment.ProcessId, out uint sessionId);
        if (!Advapi32Api.OpenProcessToken(Kernel32Api.GetCurrentProcess(), NativeConstants.TOKEN_QUERY, out var selfToken))
            return (null, sessionId, hasSession);
        try
        {
            byte* buf = stackalloc byte[128];
            if (!Advapi32Api.GetTokenInformation(selfToken, NativeConstants.TokenUser, (IntPtr)buf, 128, out _))
                return (null, sessionId, hasSession);
            IntPtr sidPtr = ((TOKEN_USER*)buf)->User.Sid;
            if (sidPtr == IntPtr.Zero) return (null, sessionId, hasSession);
            uint len = Advapi32Api.GetLengthSid(sidPtr);
            if (len is 0 or > 128) return (null, sessionId, hasSession);
            var copy = new byte[len];
            Marshal.Copy(sidPtr, copy, 0, (int)len);
            return (copy, sessionId, hasSession);
        }
        finally
        {
            Kernel32Api.CloseHandle(selfToken);
        }
    }

    private static unsafe void QueryScopeContext(IntPtr hProc, uint? snapshotSessionId, out uint? sessionId, out bool? isCrossScopeCandidate)
    {
        sessionId = snapshotSessionId;
        isCrossScopeCandidate = null;
        var self = SelfIdentity.Value;

        if (!Advapi32Api.OpenProcessToken(hProc, NativeConstants.TOKEN_QUERY, out var token))
        {
            int err = Marshal.GetLastWin32Error();
            if (sessionId.HasValue && self.HasSessionId && sessionId.Value != self.SessionId)
                isCrossScopeCandidate = true;
            else if (err == NativeConstants.ERROR_ACCESS_DENIED)
                isCrossScopeCandidate = true;
            return;
        }

        try
        {
            uint tokenSession = 0;
            bool hasSession = Advapi32Api.GetTokenInformation(token, NativeConstants.TokenSessionId, (IntPtr)(&tokenSession), sizeof(uint), out _);
            if (hasSession) sessionId = tokenSession;
            if (sessionId.HasValue && self.HasSessionId && sessionId.Value != self.SessionId)
            {
                isCrossScopeCandidate = true;
                return;
            }

            bool userChecked = false;
            if (self.UserSid != null)
            {
                byte* userBuf = stackalloc byte[128];
                if (Advapi32Api.GetTokenInformation(token, NativeConstants.TokenUser, (IntPtr)userBuf, 128, out _))
                {
                    IntPtr targetSid = ((TOKEN_USER*)userBuf)->User.Sid;
                    if (targetSid != IntPtr.Zero)
                    {
                        userChecked = true;
                        fixed (byte* ownSidPtr = self.UserSid)
                        {
                            if (!Advapi32Api.EqualSid(targetSid, (IntPtr)ownSidPtr))
                            {
                                isCrossScopeCandidate = true;
                                return;
                            }
                        }
                    }
                }
            }

            byte* labelBuf = stackalloc byte[128];
            if (Advapi32Api.GetTokenInformation(token, NativeConstants.TokenIntegrityLevel, (IntPtr)labelBuf, 128, out _))
            {
                IntPtr labelSid = ((TOKEN_MANDATORY_LABEL*)labelBuf)->Label.Sid;
                IntPtr countPtr = labelSid != IntPtr.Zero ? Advapi32Api.GetSidSubAuthorityCount(labelSid) : IntPtr.Zero;
                if (countPtr != IntPtr.Zero)
                {
                    byte subCount = Marshal.ReadByte(countPtr);
                    if (subCount > 0)
                    {
                        IntPtr ridPtr = Advapi32Api.GetSidSubAuthority(labelSid, (uint)subCount - 1);
                        if (ridPtr != IntPtr.Zero)
                        {
                            uint integrity = (uint)Marshal.ReadInt32(ridPtr);
                            if (integrity > NativeConstants.SECURITY_MANDATORY_HIGH_RID)
                            {
                                isCrossScopeCandidate = true;
                                return;
                            }
                            if (userChecked && hasSession && self.HasSessionId)
                                isCrossScopeCandidate = false;
                        }
                    }
                }
            }
        }
        finally
        {
            Kernel32Api.CloseHandle(token);
        }
    }

    public ProcessDetailInfo InspectProcessDetail(
        uint pid,
        long createTime,
        string name,
        string? riskLevel,
        bool isSuspended,
        IReadOnlyList<NetworkConnectionEntry> connections,
        CpuTopology? topology = null,
        bool? isSelfOrOwned = null,
        uint? snapshotSessionId = null)
    {
        using var process = OpenForInspection(pid, createTime, out string readReason, out _);
        var cached = createTime > 0 && readReason != "exited" ? GetOrSchedule(pid, createTime) : null;
        string exePath = cached?.ExePath ?? "";
        string publisher = cached?.Publisher ?? "";
        string description = cached?.Description ?? "";
        string cmdLine, cmdDenyReason;
        bool cmdDenied;
        ulong affMask = 0, sysMask = 0;
        string priorityName = "未知";
        bool? isCritical = null, isEcoMode = null, boostDisabled = null, windowsProtected = null;
        uint? sessionId = snapshotSessionId;
        bool? isCrossScopeCandidate = null;
        bool effectiveSuspended = isSuspended;
        int? io = null, memory = null;
        uint[]? ids = null;
        Dictionary<string, string>? failures = null;
        void Failed(string field, string reason) => (failures ??= new())[field] = reason;

        if (process is not null)
        {
            IntPtr hProc = process.DangerousGetHandle();
            if (string.IsNullOrEmpty(exePath))
            {
                exePath = QueryExePath(hProc);
                if (!string.IsNullOrEmpty(exePath))
                {
                    var pm = ReadPathMeta(exePath);
                    publisher = pm.Publisher;
                    description = pm.Description;
                }
            }

            isCritical = QueryCritical(hProc);
            if (isCritical == null) Failed("isCritical", QueryFailure(Marshal.GetLastWin32Error()));
            windowsProtected = QueryWindowsProtection(hProc, out var protectionFailure);
            if (windowsProtected == null) Failed("isWindowsProtected", protectionFailure);
            if (Kernel32Api.GetProcessAffinityMask(hProc, out nuint pmMask, out nuint smMask))
            {
                affMask = pmMask;
                sysMask = smMask;
                if (pmMask == 0 || smMask == 0) Failed("affinityMask", "unknown");
            }
            else Failed("affinityMask", QueryFailure(Marshal.GetLastWin32Error()));

            uint pri = Kernel32Api.GetPriorityClass(hProc);
            if (pri == 0) Failed("priorityName", QueryFailure(Marshal.GetLastWin32Error()));
            priorityName = PriorityToLabel(pri);
            isEcoMode = InspectEcoMode(hProc, pri, out var ecoFailure);
            if (isEcoMode == null) Failed("isEcoMode", ecoFailure);
            io = QueryIoPriority(hProc, out var ioFailure);
            if (io == null) Failed("ioPriority", ioFailure);
            memory = QueryMemoryPriority(hProc);
            if (memory == null) Failed("memoryPriority", QueryFailure(Marshal.GetLastWin32Error()));
            boostDisabled = QueryPriorityBoostDisabled(hProc);
            if (boostDisabled == null) Failed("priorityBoostDisabled", QueryFailure(Marshal.GetLastWin32Error()));
            ids = QueryDefaultCpuSets(hProc);
            if (ids == null) Failed("defaultCpuSetIds", QueryFailure(Marshal.GetLastWin32Error()));

            (cmdLine, cmdDenied, cmdDenyReason) = QueryCommandLine(hProc);
            if (cmdDenyReason == "exited" || ioFailure == "exited") readReason = "exited";
            if (readReason != "exited")
                QueryScopeContext(hProc, snapshotSessionId, out sessionId, out isCrossScopeCandidate);
        }
        else
        {
            var self = SelfIdentity.Value;
            if (readReason != "exited" && sessionId.HasValue && self.HasSessionId && sessionId.Value != self.SessionId)
                isCrossScopeCandidate = true;
            cmdDenied = true;
            cmdDenyReason = readReason;
            cmdLine = readReason switch
            {
                "kernel_pseudo" => "系统内核伪进程（无启动命令行）",
                "exited" => "进程已退出或进程号已被系统复用",
                "access_denied" => "系统拒绝读取此进程的启动参数",
                _ => "未能核实进程身份，无法读取启动参数"
            };
        }

        if (pid > 4 && createTime > 0 && readReason != "exited" &&
            NtSystemSnapshotReader.TryReadSingleProcessState(pid, createTime, out bool actualSuspended, out _, out _, out bool foundInOs) && foundInOs)
            effectiveSuspended = actualSuspended;

        // A search or GPU result can arrive between two full process scans.
        // Only the same, verified lifetime can give a placeholder its real name.
        if (riskLevel == null && readReason == "ok" && Path.GetFileName(exePath) is { Length: > 0 } image)
            name = image;
        return new ProcessDetailInfo(
            Pid: pid,
            CreateTime: createTime,
            Name: name,
            ExePath: exePath,
            CommandLine: cmdLine,
            CommandLineAccessDenied: cmdDenied,
            Publisher: publisher,
            Description: description,
            AffinityMask: affMask,
            SystemAffinityMask: sysMask,
            PriorityName: priorityName,
            IsCritical: isCritical,
            IsSuspended: effectiveSuspended,
            IsEcoMode: isEcoMode,
            RiskLevel: InspectionRisk(pid, name, riskLevel, isCritical, isSelfOrOwned),
            Services: readReason is "exited" or "unverified" ? Array.Empty<string>() : GetServicesForPid(pid),
            Connections: connections,
            CommandLineDenyReason: cmdDenyReason,
            IoPriority: io, MemoryPriority: memory, PriorityBoostDisabled: boostDisabled,
            DefaultCpuSetIds: ids, DefaultCpuSetLogicalIndices: MapCpuSetIdsToLogicalIndices(ids, topology),
            ReadReason: readReason, ReadFailures: failures, IsSelfOrOwned: isSelfOrOwned,
            IsWindowsProtected: windowsProtected, SessionId: sessionId,
            IsCrossScopeCandidate: isCrossScopeCandidate);
    }

    internal static string? InspectionRisk(uint pid, string name, string? snapshotRisk, bool? critical, bool? owned)
    {
        if (critical == true || owned == true) return "L3";
        if (snapshotRisk != null) return snapshotRisk;
        var byImage = ProcessClassifier.GetRiskLevel(pid, name, false, false);
        return byImage == "L0" ? null : byImage;
    }

    public static int? QueryIoPriority(IntPtr process) => QueryIoPriority(process, out _);

    public static string NtReadFailure(int status) => status switch
    {
        NativeConstants.STATUS_ACCESS_DENIED or NativeConstants.STATUS_PRIVILEGE_NOT_HELD => "access_denied",
        NativeConstants.STATUS_NOT_SUPPORTED or unchecked((int)0xC0000002) or unchecked((int)0xC0000003) => "unsupported",
        unchecked((int)0xC000010A) => "exited", // STATUS_PROCESS_IS_TERMINATING
        _ => "unknown"
    };

    private static unsafe int? QueryIoPriority(IntPtr process, out string failure)
    {
        int value = 0;
        try
        {
            int status = NtApi.NtQueryInformationProcess(process, NativeConstants.ProcessIoPriority,
                (IntPtr)(&value), sizeof(int), out uint length);
            failure = NtReadFailure(status);
            return status == NativeConstants.STATUS_SUCCESS && length == sizeof(int) ? value : null;
        }
        catch (EntryPointNotFoundException) { failure = "unsupported"; return null; }
    }

    public static int? QueryMemoryPriority(IntPtr process)
    {
        MEMORY_PRIORITY_INFORMATION info = default;
        try
        {
            return Kernel32Api.GetProcessInformation(process, NativeConstants.ProcessMemoryPriority,
                ref info, sizeof(uint)) ? (int)info.MemoryPriority : null;
        }
        catch (EntryPointNotFoundException) { Marshal.SetLastPInvokeError(127); return null; }
    }

    public static bool? QueryPriorityBoostDisabled(IntPtr process)
    {
        try { return Kernel32Api.GetProcessPriorityBoost(process, out bool disabled) ? disabled : null; }
        catch (EntryPointNotFoundException) { Marshal.SetLastPInvokeError(127); return null; }
    }

    public static uint[]? QueryDefaultCpuSets(IntPtr process)
    {
        try
        {
            if (!Kernel32Api.GetProcessDefaultCpuSets(process, null, 0, out uint count) &&
                (count == 0 || Marshal.GetLastWin32Error() != NativeConstants.ERROR_INSUFFICIENT_BUFFER))
                return null;
            if (count == 0) return Array.Empty<uint>();
            var ids = new uint[count];
            if (!Kernel32Api.GetProcessDefaultCpuSets(process, ids, count, out uint used) || used > count)
                return null;
            return used == count ? ids : ids[..(int)used];
        }
        catch (EntryPointNotFoundException) { Marshal.SetLastPInvokeError(127); return null; }
    }

    public static IReadOnlyList<int>? MapCpuSetIdsToLogicalIndices(IReadOnlyList<uint>? ids, CpuTopology? topology)
    {
        if (ids == null) return null;
        if (ids.Count == 0) return Array.Empty<int>();
        if (topology == null) return null;
        var lookup = new Dictionary<uint, int>();
        foreach (var core in topology.Cores)
            if (!lookup.TryAdd(core.CpuSetId, core.LogicalIndex)) return null;
        var result = new int[ids.Count];
        for (int i = 0; i < ids.Count; i++)
            if (!lookup.TryGetValue(ids[i], out result[i])) return null;
        return result;
    }

    private async Task WorkerLoopAsync(CancellationToken ct, int workerId)
    {
        bool unregistered = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                while (_channel.Reader.TryRead(out var key))
                {
                    if (ct.IsCancellationRequested) return;
                    long beforeResolveSeq = Volatile.Read(ref _affinityOverrideSeq);
                    ProcessMeta? meta = null;
                    Interlocked.Increment(ref _busyWorkers);
                    try
                    {
                        meta = _resolve(key.Pid, key.CreateTime);
                    }
                    catch
                    {
                        // Same cooldown as a transient read failure.
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _busyWorkers);
                    }
                    if (ct.IsCancellationRequested) return;
                    if (meta == null)
                        _pendingOrRetryAt[key] = _now() + FailureCooldownMs;
                    else
                    {
                        if (_affinityOverrides.TryGetValue(key, out var ov) &&
                            (ov.Seq > beforeResolveSeq || (meta.AffinityMask == 0 && ov.Mask != 0)))
                        {
                            meta = meta with { AffinityMask = ov.Mask };
                        }
                        _procCache[key] = meta;
                        // Re-check after publishing to _procCache so an UpdateCachedAffinityMask racing
                        // between the pre-store lookup and _procCache[key] = meta is never lost.
                        if (_affinityOverrides.TryGetValue(key, out var postOv) &&
                            postOv.Seq > beforeResolveSeq &&
                            postOv.Mask != meta.AffinityMask)
                        {
                            _procCache.TryUpdate(key, meta with { AffinityMask = postOv.Mask }, meta);
                        }
                        _pendingOrRetryAt.TryRemove(key, out _);
                    }
                }

                bool hasMore;
                using (var idleCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    idleCts.CancelAfter(_idleTimeoutMs);
                    try
                    {
                        hasMore = await _channel.Reader.WaitToReadAsync(idleCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (ct.IsCancellationRequested) return;
                        lock (_workerLock)
                        {
                            if (!_disposed && _channel.Reader.TryPeek(out _))
                                continue;
                            // Decrement and remove atomically inside the same lock as TryPeek
                            // so EnsureWorkerStarted() can never observe an exiting worker as alive.
                            _activeWorkers = Math.Max(0, _activeWorkers - 1);
                            _activeWorkerTasks.Remove(workerId);
                            unregistered = true;
                            return;
                        }
                    }
                }
                if (!hasMore) return;
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!unregistered)
            {
                lock (_workerLock)
                {
                    _activeWorkers = Math.Max(0, _activeWorkers - 1);
                    _activeWorkerTasks.Remove(workerId);
                }
            }
        }
    }

    private ProcessMeta? ResolveProcessMeta(ProcKey key)
    {
        IntPtr hProc = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, key.Pid);
        if (hProc == IntPtr.Zero)
        {
            return new ProcessMeta("", "", "", false);
        }

        try
        {
            if (!Kernel32Api.GetProcessTimes(hProc, out var ct, out _, out _, out _))
                return null;
            if (key.CreateTime != 0 && ct.ToInt64() != key.CreateTime)
                return null; // PID reused before metadata worker ran

            bool isCrit = false;
            Kernel32Api.IsProcessCritical(hProc, out isCrit);

            ulong affMask = 0;
            if (Kernel32Api.GetProcessAffinityMask(hProc, out nuint pmMask, out _))
            {
                affMask = pmMask;
            }

            string exePath = QueryExePath(hProc);
            if (string.IsNullOrEmpty(exePath))
                return new ProcessMeta("", "", "", isCrit, affMask);

            var pm = ReadPathMeta(exePath);
            return new ProcessMeta(exePath, pm.Publisher, pm.Description, isCrit, affMask);
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    private PathMeta ReadPathMeta(string exePath)
    {
        if (_pathCache.TryGetValue(exePath, out var existing))
            return existing;

        string pub = "";
        string desc = "";
        try
        {
            if (File.Exists(exePath))
            {
                var fvi = FileVersionInfo.GetVersionInfo(exePath);
                pub = (fvi.CompanyName ?? "").Trim();
                desc = (fvi.FileDescription ?? "").Trim();
            }
        }
        catch
        {
        }

        var created = new PathMeta(pub, desc);
        if (_pathCache.Count < MaxPathCacheEntries)
        {
            _pathCache[exePath] = created;
        }
        return created;
    }

    private static unsafe string QueryExePath(IntPtr hProc)
    {
        char* buf = stackalloc char[1024];
        uint len = 1024;
        if (Kernel32Api.QueryFullProcessImageNameW(hProc, 0, buf, ref len) && len > 0)
        {
            return new string(buf, 0, (int)len);
        }
        return "";
    }

    private static unsafe (string CommandLine, bool AccessDenied, string DenyReason) QueryCommandLine(IntPtr hProc)
    {
        uint bufSize = 4096;
        IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            int status = NtApi.NtQueryInformationProcess(
                hProc,
                NativeConstants.ProcessCommandLineInformation,
                buf,
                bufSize,
                out uint needed);

            if ((status == NativeConstants.STATUS_INFO_LENGTH_MISMATCH ||
                 status == NativeConstants.STATUS_BUFFER_OVERFLOW ||
                 status == NativeConstants.STATUS_BUFFER_TOO_SMALL) &&
                needed > bufSize && needed <= 1024 * 1024)
            {
                buf = Marshal.ReAllocHGlobal(buf, (IntPtr)needed);
                bufSize = needed;
                status = NtApi.NtQueryInformationProcess(
                    hProc,
                    NativeConstants.ProcessCommandLineInformation,
                    buf,
                    bufSize,
                    out _);
            }

            if (status != NativeConstants.STATUS_SUCCESS)
            {
                return NtReadFailure(status) switch
                {
                    "exited" => ("进程正在退出", true, "exited"),
                    "access_denied" => ("系统拒绝读取此进程的启动参数", true, "access_denied"),
                    "unsupported" => ("系统不支持查询启动参数", true, "unsupported"),
                    _ => ("未能读取启动参数", true, "unknown")
                };
            }

            var us = *(UNICODE_STRING*)buf;
            if (us.Buffer == IntPtr.Zero || us.Length == 0)
                return ("", false, "none");

            int chars = Math.Min(us.Length / 2, 16384);
            string s = Marshal.PtrToStringUni(us.Buffer, chars) ?? "";
            return (s, false, "none");
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    internal ulong TryGetKnownAffinityMask(uint pid, long createTime)
    {
        if (pid <= 4 || createTime <= 0 || _disposed) return 0;
        var key = new ProcKey(pid, createTime);
        if (_procCache.TryGetValue(key, out var existing) && existing.AffinityMask != 0)
            return existing.AffinityMask;
        return _affinityOverrides.TryGetValue(key, out var ov) ? ov.Mask : 0;
    }

    internal void UpdateCachedAffinityMask(uint pid, long createTime, ulong affinityMask)
    {
        if (pid <= 4 || createTime <= 0 || affinityMask == 0 || _disposed) return;
        var key = new ProcKey(pid, createTime);
        long seq = Interlocked.Increment(ref _affinityOverrideSeq);
        _affinityOverrides.AddOrUpdate(
            key,
            new AffinityOverride(affinityMask, seq),
            (_, prev) => seq >= prev.Seq ? new AffinityOverride(affinityMask, seq) : prev);
        while (_procCache.TryGetValue(key, out var existing))
        {
            if (existing.AffinityMask == affinityMask) break;
            if (_affinityOverrides.TryGetValue(key, out var latest) && latest.Seq > seq) break;
            if (_procCache.TryUpdate(key, existing with { AffinityMask = affinityMask }, existing))
                break;
        }
    }

    internal static bool QueryIsEcoMode(IntPtr hProc, uint priorityClass) =>
        InspectEcoMode(hProc, priorityClass, out _) == true;

    private static bool? InspectEcoMode(IntPtr hProc, uint priorityClass, out string failure)
    {
        var state = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = NativeConstants.PROCESS_POWER_THROTTLING_CURRENT_VERSION
        };
        bool? throttled;
        try
        {
            bool ok = Kernel32Api.GetProcessInformation(hProc, NativeConstants.ProcessPowerThrottling,
                ref state, (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            failure = ok ? "unknown" : QueryFailure(Marshal.GetLastWin32Error());
            throttled = ok ? (state.StateMask & NativeConstants.PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0 : null;
        }
        catch (EntryPointNotFoundException) { failure = "unsupported"; throttled = null; }
        return ResolveEcoMode(priorityClass, throttled);
    }

    internal static bool? ResolveEcoMode(uint priorityClass, bool? throttled) =>
        priorityClass == NativeConstants.IDLE_PRIORITY_CLASS || throttled == true ? true :
        priorityClass == 0 ? null : throttled;

    public static string PriorityToLabel(uint priorityClass) => priorityClass switch
    {
        NativeConstants.IDLE_PRIORITY_CLASS => "低 / 效率",
        NativeConstants.BELOW_NORMAL_PRIORITY_CLASS => "低于标准",
        NativeConstants.NORMAL_PRIORITY_CLASS => "标准",
        NativeConstants.ABOVE_NORMAL_PRIORITY_CLASS => "高于标准",
        NativeConstants.HIGH_PRIORITY_CLASS => "高",
        NativeConstants.REALTIME_PRIORITY_CLASS => "实时",
        _ => "未知"
    };

    public void Dispose()
    {
        Task[] tasks;
        lock (_workerLock)
        {
            if (_disposed) return;
            _disposed = true;
            _channel.Writer.TryComplete();
            _cts.Cancel();
            tasks = _activeWorkerTasks.Values.ToArray();
        }
        try { if (tasks.Length > 0) Task.WaitAll(tasks, 500); } catch { }
        _cts.Dispose();
    }
}
