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

    private readonly ConcurrentDictionary<ProcKey, ProcessMeta> _procCache = new();
    private readonly ConcurrentDictionary<ProcKey, byte> _enqueued = new();
    private readonly ConcurrentDictionary<string, PathMeta> _pathCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly Channel<ProcKey> _channel = Channel.CreateBounded<ProcKey>(new BoundedChannelOptions(2048)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = false,
        SingleWriter = false
    });

    private readonly CancellationTokenSource _cts = new();
    private readonly Task[] _workers;

    private const int MaxPathCacheEntries = 512;

    private volatile Dictionary<uint, List<string>> _servicesByPid = new();
    private volatile Dictionary<uint, string> _serviceSummaryByPid = new();
    private long _lastServiceRefreshTick;
    private int _serviceRefreshRunning;
    private bool _disposed;

    public ProcessMetadataCache()
    {
        _workers = new Task[2];
        for (int i = 0; i < _workers.Length; i++)
        {
            _workers[i] = Task.Run(() => WorkerLoopAsync(_cts.Token));
        }
    }

    public ProcessMeta? GetOrSchedule(uint pid, long createTime)
    {
        if (pid == 0 || pid == 4 || _disposed) return null;
        var key = new ProcKey(pid, createTime);
        if (_procCache.TryGetValue(key, out var meta))
            return meta;

        if (_enqueued.TryAdd(key, 0))
        {
            if (!_channel.Writer.TryWrite(key))
            {
                _enqueued.TryRemove(key, out _);
            }
        }
        return null;
    }

    public int CachedCount => _procCache.Count;
    public int EnqueuedCount => _enqueued.Count;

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
                    _enqueued.TryRemove(k, out _);
                }
            }
        }
        if (_enqueued.Count > aliveKeys.Count + 64)
        {
            foreach (var kv in _enqueued)
            {
                var k = kv.Key;
                if (!aliveKeys.Contains((k.Pid, k.CreateTime)))
                    _enqueued.TryRemove(k, out _);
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

    public unsafe ProcessDetailInfo InspectProcessDetail(
        uint pid,
        long createTime,
        string name,
        string riskLevel,
        bool isSuspended,
        IReadOnlyList<NetworkConnectionEntry> connections,
        CpuTopology? topology = null)
    {
        string exePath = "";
        string cmdLine = "";
        bool cmdDenied = false;
        string cmdDenyReason = "none";
        string publisher = "";
        string description = "";
        ulong affMask = 0;
        ulong sysMask = 0;
        string priorityName = "未知";
        bool isCritical = false;
        bool isEcoMode = false;
        bool effectiveSuspended = isSuspended;
        int? io = null, memory = null;
        bool? boostDisabled = null;
        uint[]? ids = null;

        var cached = GetOrSchedule(pid, createTime);
        if (cached != null)
        {
            exePath = cached.ExePath;
            publisher = cached.Publisher;
            description = cached.Description;
            isCritical = cached.IsCritical;
        }

        if (pid > 4)
        {
            IntPtr hProc = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc != IntPtr.Zero)
            {
                try
                {
                    // Guard against PID reuse
                    if (Kernel32Api.GetProcessTimes(hProc, out var ct, out _, out _, out _) &&
                        (createTime == 0 || ct.ToInt64() == createTime))
                    {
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

                        if (Kernel32Api.IsProcessCritical(hProc, out bool crit))
                            isCritical = crit;

                        if (Kernel32Api.GetProcessAffinityMask(hProc, out nuint pmMask, out nuint smMask))
                        {
                            affMask = pmMask;
                            sysMask = smMask;
                        }

                        uint pri = Kernel32Api.GetPriorityClass(hProc);
                        priorityName = PriorityToLabel(pri);
                        isEcoMode = QueryIsEcoMode(hProc, pri);
                        io = QueryIoPriority(hProc);
                        memory = QueryMemoryPriority(hProc);
                        boostDisabled = QueryPriorityBoostDisabled(hProc);
                        ids = QueryDefaultCpuSets(hProc);

                        if (NtSystemSnapshotReader.TryReadSingleProcessState(pid, createTime, out bool actualSuspended, out _, out _, out bool foundInOs) && foundInOs)
                        {
                            effectiveSuspended = actualSuspended;
                        }

                        // On-demand command line via NtQueryInformationProcess(ProcessCommandLineInformation = 60)
                        (cmdLine, cmdDenied, cmdDenyReason) = QueryCommandLine(hProc);
                    }
                    else
                    {
                        cmdDenied = true;
                        cmdDenyReason = "exited";
                        cmdLine = "进程已退出或进程号已被系统复用";
                    }
                }
                finally
                {
                    Kernel32Api.CloseHandle(hProc);
                }
            }
            else
            {
                int err = Marshal.GetLastWin32Error();
                cmdDenied = true;
                if (err == NativeConstants.ERROR_INVALID_PARAMETER)
                {
                    cmdDenyReason = "exited";
                    cmdLine = "进程已退出";
                }
                else
                {
                    cmdDenyReason = "access_denied";
                    cmdLine = "权限不足，切换为管理员后可查看完整启动参数";
                }
            }
        }
        else
        {
            cmdDenied = true;
            cmdDenyReason = "kernel_pseudo";
            cmdLine = "系统内核伪进程（无启动命令行）";
        }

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
            RiskLevel: isCritical ? "L3" : riskLevel,
            Services: GetServicesForPid(pid),
            Connections: connections,
            CommandLineDenyReason: cmdDenyReason,
            IoPriority: io, MemoryPriority: memory, PriorityBoostDisabled: boostDisabled,
            DefaultCpuSetIds: ids, DefaultCpuSetLogicalIndices: MapCpuSetIdsToLogicalIndices(ids, topology));
    }

    public static unsafe int? QueryIoPriority(IntPtr process)
    {
        int value = 0;
        try
        {
            return NtApi.NtQueryInformationProcess(process, NativeConstants.ProcessIoPriority,
                (IntPtr)(&value), sizeof(int), out uint length) == 0 && length == sizeof(int) ? value : null;
        }
        catch (EntryPointNotFoundException) { return null; }
    }

    public static int? QueryMemoryPriority(IntPtr process)
    {
        MEMORY_PRIORITY_INFORMATION info = default;
        try
        {
            return Kernel32Api.GetProcessInformation(process, NativeConstants.ProcessMemoryPriority,
                ref info, sizeof(uint)) ? (int)info.MemoryPriority : null;
        }
        catch (EntryPointNotFoundException) { return null; }
    }

    public static bool? QueryPriorityBoostDisabled(IntPtr process)
    {
        try { return Kernel32Api.GetProcessPriorityBoost(process, out bool disabled) ? disabled : null; }
        catch (EntryPointNotFoundException) { return null; }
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
        catch (EntryPointNotFoundException) { return null; }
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

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var key in _channel.Reader.ReadAllAsync(ct))
            {
                try
                {
                    var meta = ResolveProcessMeta(key);
                    if (meta != null)
                    {
                        _procCache[key] = meta;
                    }
                }
                catch
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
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
                if (status == unchecked((int)0xC000010A)) // STATUS_PROCESS_IS_TERMINATING
                    return ("进程正在退出", true, "exited");
                return ("权限不足，切换为管理员后可查看完整启动参数", true, "access_denied");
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

    internal void UpdateCachedAffinityMask(uint pid, long createTime, ulong affinityMask)
    {
        if (pid <= 4 || createTime <= 0) return;
        var key = new ProcKey(pid, createTime);
        if (_procCache.TryGetValue(key, out var existing))
        {
            _procCache[key] = existing with { AffinityMask = affinityMask };
        }
    }

    internal static bool QueryIsEcoMode(IntPtr hProc, uint priorityClass)
    {
        var state = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = NativeConstants.PROCESS_POWER_THROTTLING_CURRENT_VERSION
        };
        if (Kernel32Api.GetProcessInformation(
                hProc,
                NativeConstants.ProcessPowerThrottling,
                ref state,
                (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>()) &&
            (state.StateMask & NativeConstants.PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0)
        {
            return true;
        }
        return priorityClass == NativeConstants.IDLE_PRIORITY_CLASS;
    }

    public static string PriorityToLabel(uint priorityClass) => priorityClass switch
    {
        NativeConstants.IDLE_PRIORITY_CLASS => "低 / 效率",
        NativeConstants.BELOW_NORMAL_PRIORITY_CLASS => "低于标准",
        NativeConstants.NORMAL_PRIORITY_CLASS => "标准",
        NativeConstants.ABOVE_NORMAL_PRIORITY_CLASS => "高于标准",
        NativeConstants.HIGH_PRIORITY_CLASS => "高",
        NativeConstants.REALTIME_PRIORITY_CLASS => "实时",
        _ => "标准"
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _channel.Writer.TryComplete();
        _cts.Cancel();
        try { Task.WaitAll(_workers, 500); } catch { }
        _cts.Dispose();
    }
}
