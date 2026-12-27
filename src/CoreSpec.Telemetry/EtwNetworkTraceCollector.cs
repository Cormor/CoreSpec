using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

// Called only under the collector lifecycle lock. No timer runs in the tray.
internal sealed class EtwStartGate
{
    private int _conflicts;
    private long _nextAttempt;

    internal bool Allows(string status, long tickMs) =>
        status == "paused_tier0" || (status == "error" && _conflicts > 0 && tickMs >= _nextAttempt);

    internal void RecordStart(uint result, long tickMs)
    {
        if (result != EtwApi.ERROR_ALREADY_EXISTS)
        {
            // In particular, a later provider/reader failure must not inherit an old retry.
            _conflicts = 0;
            return;
        }
        _conflicts = Math.Min(_conflicts + 1, 3);
        _nextAttempt = tickMs + (_conflicts switch { 1 => 5000, 2 => 15000, _ => 60000 });
    }
}

public readonly record struct ParsedNetPacket(
    uint Pid,
    uint SizeBytes,
    bool IsSend,
    bool IsUdp,
    bool IsIpv6,
    bool IsLoopback,
    int LocalPort,
    int RemotePort);

public readonly record struct PidNetRate(
    double PhysDownBytesSec,
    double PhysUpBytesSec,
    double LoopbackBytesSec)
{
    public double PhysTotalBytesSec => PhysDownBytesSec + PhysUpBytesSec;
}

public readonly record struct PidDeltaBytes(
    long PhysDownBytes,
    long PhysUpBytes,
    long LoopbackBytes);

public sealed record EtwPidDeltaBatch(
    IReadOnlyDictionary<uint, PidDeltaBytes> PidDeltas,
    long EventCountWindow,
    long EventsLost);

public sealed record EtwConnRatesResult(
    IReadOnlyDictionary<TcpConnRateKey, (double DownBytesSec, double UpBytesSec)> TcpConnRates,
    IReadOnlyDictionary<UdpConnRateKey, (double DownBytesSec, double UpBytesSec)> UdpConnRates);

public readonly record struct TcpConnRateKey(uint Pid, int LocalPort, int RemotePort);
public readonly record struct UdpConnRateKey(uint Pid, int LocalPort);

public sealed record EtwHarvestResult(
    IReadOnlyDictionary<uint, PidNetRate> PidRates,
    IReadOnlyDictionary<TcpConnRateKey, (double DownBytesSec, double UpBytesSec)> TcpConnRates,
    IReadOnlyDictionary<UdpConnRateKey, (double DownBytesSec, double UpBytesSec)> UdpConnRates,
    long EventsLost,
    double EventsPerSec);

/// <summary>
/// Pure P/Invoke Windows ETW real-time per-process network telemetry collector.
/// Session: "CoreSpec_NetTrace_v1"
/// Provider: Microsoft-Windows-Kernel-Network {7dd42a49-5329-4832-8dfd-43d979153a88}
/// Keywords: 0x10 (KERNEL_NETWORK_KEYWORD_IPV4) | 0x20 (KERNEL_NETWORK_KEYWORD_IPV6), Level: 4 (Informational)
///
/// Verified against Windows 11 host via:
///   wevtutil gp Microsoft-Windows-Kernel-Network /ge:true
///   (Get-WinEvent -ListProvider 'Microsoft-Windows-Kernel-Network').Events
///
/// Exact verified binary payload (UserData) layouts (version 0):
/// - Event 10 (TCPv4 Send), 11 (TCPv4 Recv), 42 (UDPv4 Send), 43 (UDPv4 Recv) [min 20 bytes]:
///     +0  (4B) PID   : win:UInt32 (true owning process ID; NEVER use EventHeader.ProcessId)
///     +4  (4B) size  : win:UInt32 (payload bytes)
///     +8  (4B) daddr : win:UInt32 / win:IPv4 (network byte order)
///     +12 (4B) saddr : win:UInt32 / win:IPv4 (network byte order)
///     +16 (2B) dport : win:UInt16 / win:Port (big-endian -> Ntohs)
///     +18 (2B) sport : win:UInt16 / win:Port (big-endian -> Ntohs)
///     (+20.. optional startime/endtime/seqnum/connid)
///
/// - Event 26 (TCPv6 Send), 27 (TCPv6 Recv), 58 (UDPv6 Send), 59 (UDPv6 Recv) [min 44 bytes]:
///     +0  (4B)  PID   : win:UInt32
///     +4  (4B)  size  : win:UInt32
///     +8  (16B) daddr : win:Binary(16) / win:IPv6
///     +24 (16B) saddr : win:Binary(16) / win:IPv6
///     +40 (2B)  dport : win:UInt16 / win:Port (big-endian -> Ntohs)
///     +42 (2B)  sport : win:UInt16 / win:Port (big-endian -> Ntohs)
///     (+44.. optional startime/endtime/seqnum/connid)
///
/// Direction mapping:
/// - Send (10, 26, 42, 58): LocalPort = sport, RemotePort = dport
/// - Recv (11, 27, 43, 59): LocalPort = dport, RemotePort = sport
/// </summary>
internal interface IEtwSessionOps
{
    uint StartTrace(out ulong handle, string sessionName, IntPtr props);
    uint ControlTrace(ulong handle, string? sessionName, IntPtr props, uint controlCode);
    uint EnableTrace(ulong handle, ref Guid providerId, uint controlCode, byte level, ulong matchAnyKeyword);
    ulong OpenTrace(ref EVENT_TRACE_LOGFILEW logfile);
    uint CloseTrace(ulong traceHandle);
    int GetLastWin32Error();
}

internal sealed class NativeEtwSessionOps : IEtwSessionOps
{
    public static readonly NativeEtwSessionOps Instance = new();

    public uint StartTrace(out ulong handle, string sessionName, IntPtr props) =>
        EtwApi.StartTraceW(out handle, sessionName, props);

    public uint ControlTrace(ulong handle, string? sessionName, IntPtr props, uint controlCode) =>
        EtwApi.ControlTraceW(handle, sessionName, props, controlCode);

    public uint EnableTrace(ulong handle, ref Guid providerId, uint controlCode, byte level, ulong matchAnyKeyword) =>
        EtwApi.EnableTraceEx2(handle, ref providerId, controlCode, level, matchAnyKeyword, 0, 0, IntPtr.Zero);

    public ulong OpenTrace(ref EVENT_TRACE_LOGFILEW logfile) =>
        EtwApi.OpenTraceW(ref logfile);

    public uint CloseTrace(ulong traceHandle) =>
        EtwApi.CloseTrace(traceHandle);

    public int GetLastWin32Error() => Marshal.GetLastWin32Error();
}

internal static unsafe class EtwSessionQueryHelper
{
    public const int QueryExtraBufferBytes = 4096;
    public const int MaxQueryBufferBytes = 65536;

    public static bool TryQuerySession(
        IEtwSessionOps ops,
        string sessionName,
        out EVENT_TRACE_PROPERTIES props,
        out string logFileName)
    {
        props = default;
        logFileName = "";
        int propsStructSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
        int totalSize = propsStructSize + QueryExtraBufferBytes;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            IntPtr propsPtr = Marshal.AllocHGlobal(totalSize);
            try
            {
                new Span<byte>((void*)propsPtr, totalSize).Clear();
                var header = (EVENT_TRACE_PROPERTIES*)propsPtr;
                header->Wnode.BufferSize = (uint)totalSize;
                header->LoggerNameOffset = (uint)propsStructSize;

                uint status = ops.ControlTrace(0, sessionName, propsPtr, EtwApi.EVENT_TRACE_CONTROL_QUERY);
                if (status == EtwApi.ERROR_MORE_DATA && attempt == 0)
                {
                    uint needed = header->Wnode.BufferSize;
                    if (needed > (uint)totalSize && needed <= (uint)MaxQueryBufferBytes)
                    {
                        totalSize = (int)needed;
                        continue;
                    }
                    return false;
                }

                if (status != EtwApi.ERROR_SUCCESS)
                    return false;

                props = *header;
                if (!TryReadBoundedUnicodeString(propsPtr, totalSize, propsStructSize, props.LogFileNameOffset, out logFileName))
                    return false;

                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(propsPtr);
            }
        }

        return false;
    }

    internal static bool TryReadBoundedUnicodeString(
        IntPtr basePtr,
        int totalSize,
        int minOffset,
        uint offset,
        out string value)
    {
        value = "";
        if (offset == 0) return true;
        if (offset < (uint)minOffset || offset > (uint)(totalSize - 2) || (offset & 1u) != 0)
            return false;

        int maxChars = (totalSize - (int)offset) / 2;
        if (maxChars <= 0) return false;

        char* start = (char*)((byte*)basePtr + offset);
        int len = 0;
        while (len < maxChars && start[len] != '\0')
            len++;

        // Fail-closed if the string is not NUL-terminated within the buffer.
        if (len == maxChars)
            return false;

        value = len == 0 ? "" : new string(start, 0, len);
        return true;
    }

    public static uint StopVerifiedSessionByName(IEtwSessionOps ops, string sessionName)
    {
        int propsStructSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
        int totalSize = propsStructSize + QueryExtraBufferBytes;
        IntPtr propsPtr = Marshal.AllocHGlobal(totalSize);
        try
        {
            new Span<byte>((void*)propsPtr, totalSize).Clear();
            var header = (EVENT_TRACE_PROPERTIES*)propsPtr;
            header->Wnode.BufferSize = (uint)totalSize;
            header->LoggerNameOffset = (uint)propsStructSize;
            return ops.ControlTrace(0, sessionName, propsPtr, EtwApi.EVENT_TRACE_CONTROL_STOP);
        }
        finally
        {
            Marshal.FreeHGlobal(propsPtr);
        }
    }
}

public sealed unsafe class EtwNetworkTraceCollector : IDisposable
{
    public const string DefaultSessionName = "CoreSpec_NetTrace_v1";
    public static readonly Guid SessionGuid = new("6E4B9D2A-7F1C-4E83-A5B2-3C9F1D8E4A71");
    public static readonly Guid KernelNetworkProviderGuid = new("7dd42a49-5329-4832-8dfd-43d979153a88");
    private const ulong KernelNetworkKeywords = 0x10UL | 0x20UL;
    private const uint ForbiddenNetLogFileModes =
        EtwApi.EVENT_TRACE_FILE_MODE_SEQUENTIAL |
        EtwApi.EVENT_TRACE_FILE_MODE_CIRCULAR |
        EtwApi.EVENT_TRACE_FILE_MODE_APPEND |
        EtwApi.EVENT_TRACE_FILE_MODE_NEWFILE |
        EtwApi.EVENT_TRACE_FILE_MODE_PREALLOCATE |
        EtwApi.EVENT_TRACE_BUFFERING_MODE |
        EtwApi.EVENT_TRACE_PRIVATE_LOGGER_MODE |
        EtwApi.EVENT_TRACE_SYSTEM_LOGGER_MODE;

    private readonly string _sessionName;
    private readonly bool _allowOrphanReclaim;
    private readonly bool _cleanupLegacySession;
    private readonly Func<bool>? _hasOtherLiveSameUserInstance;
    private readonly Func<bool>? _hasOtherLiveAnyInstance;
    private readonly IEtwSessionOps _ops;
    private readonly bool _startConsumerThread;
    private readonly object _lifecycleLock = new();
    private readonly EtwStartGate _startGate = new();
    private bool _legacyCleanupAttempted;

    private readonly ConcurrentDictionary<uint, PidAccumulator> _pidAccum = new();
    private readonly ConcurrentDictionary<TcpConnRateKey, ConnAccumulator> _tcpConnAccum = new();
    private readonly ConcurrentDictionary<UdpConnRateKey, ConnAccumulator> _udpConnAccum = new();

    private ulong _sessionHandle;
    private ulong _traceHandle = EtwApi.INVALID_PROCESSTRACE_HANDLE;
    private Thread? _traceThread;
    private IntPtr _loggerNamePtr;

    // Strong GC roots for unmanaged callbacks until ProcessTrace thread exits
    private EtwApi.EventRecordCallback? _recordCallback;
    private EtwApi.EventTraceBufferCallback? _bufferCallback;

    private volatile bool _running;
    private volatile bool _stopping;
    private volatile bool _consumerExited;
    private volatile int _connectionScope; // 0 = off, -1 = all, >0 = focused PID only
    private volatile string _status;
    private volatile string _lastError = "";

    private long _eventCountWindow;
    private long _eventsLost;
    private double _eventsPerSec;
    private bool _disposed;

    public string SessionName => _sessionName;
    public bool IsElevated { get; }
    public string Status => _running && _consumerExited ? "error" : _status;
    public string LastError => _lastError;
    public bool IsActive => _running && !_consumerExited && _status == "active";
    public long EventsLost => Volatile.Read(ref _eventsLost);
    public double EventsPerSec => Volatile.Read(ref _eventsPerSec);

    public static string GetCurrentUserSessionName()
    {
        try
        {
            string? sid = WindowsIdentity.GetCurrent().User?.Value;
            if (!string.IsNullOrWhiteSpace(sid))
                return $"{DefaultSessionName}_{sid}";
        }
        catch
        {
        }
        return DefaultSessionName;
    }

    public EtwNetworkTraceCollector(
        string sessionName = DefaultSessionName,
        bool allowOrphanReclaim = false,
        Func<bool>? hasOtherLiveSameUserInstance = null,
        bool cleanupLegacySession = false,
        Func<bool>? hasOtherLiveAnyInstance = null)
        : this(
            sessionName,
            allowOrphanReclaim,
            hasOtherLiveSameUserInstance,
            cleanupLegacySession,
            hasOtherLiveAnyInstance,
            NativeEtwSessionOps.Instance,
            isElevatedOverride: null,
            startConsumerThread: true)
    {
    }

    internal EtwNetworkTraceCollector(
        string sessionName,
        bool allowOrphanReclaim,
        Func<bool>? hasOtherLiveSameUserInstance,
        bool cleanupLegacySession,
        Func<bool>? hasOtherLiveAnyInstance,
        IEtwSessionOps ops,
        bool? isElevatedOverride = null,
        bool startConsumerThread = false)
    {
        _sessionName = string.IsNullOrWhiteSpace(sessionName) ? DefaultSessionName : sessionName;
        _allowOrphanReclaim = allowOrphanReclaim;
        _hasOtherLiveSameUserInstance = hasOtherLiveSameUserInstance;
        _cleanupLegacySession = cleanupLegacySession;
        _hasOtherLiveAnyInstance = hasOtherLiveAnyInstance;
        _ops = ops ?? NativeEtwSessionOps.Instance;
        _startConsumerThread = startConsumerThread;
        IsElevated = isElevatedOverride ?? DetectIsElevated();
        _status = IsElevated ? "paused_tier0" : "elevation_required";
        if (!IsElevated)
        {
            _lastError = "查看单进程网速需要管理员权限";
        }
    }

    public static Guid ComputeSessionGuid(string? sessionName)
    {
        if (string.IsNullOrWhiteSpace(sessionName) ||
            string.Equals(sessionName, DefaultSessionName, StringComparison.OrdinalIgnoreCase))
        {
            return SessionGuid;
        }
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{SessionGuid:D}|{sessionName.Trim().ToUpperInvariant()}"), hash);
        Span<byte> bytes = hash[..16];
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // version 5 style deterministic tag
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }

    public static bool IsOwnedNetworkSession(
        in EVENT_TRACE_PROPERTIES props,
        string? logFileName,
        bool allowLegacySignature,
        string? sessionName = null)
    {
        if ((props.LogFileMode & EtwApi.EVENT_TRACE_REAL_TIME_MODE) == 0) return false;
        if ((props.LogFileMode & ForbiddenNetLogFileModes) != 0) return false;
        if (!string.IsNullOrEmpty(logFileName)) return false;

        if (props.Wnode.Guid == SessionGuid ||
            (!string.IsNullOrWhiteSpace(sessionName) && props.Wnode.Guid == ComputeSessionGuid(sessionName)))
            return true;

        if (!allowLegacySignature)
            return false;

        // Legacy v2.7.2 CoreSpec_NetTrace_v1 had random Wnode.Guid; Windows ETW may auto-raise
        // MinimumBuffers/MaximumBuffers on multi-core hosts and set EVENT_TRACE_USE_PAGED_MEMORY.
        return props.BufferSize == 64 &&
               props.FlushTimer == 1 &&
               props.EnableFlags == 0 &&
               props.Wnode.ClientContext == 1 &&
               props.MinimumBuffers >= 4 &&
               props.MaximumBuffers >= 32;
    }

    public static bool TryCleanupOrphanSession(string sessionName, bool allowLegacySignature) =>
        TryCleanupOrphanSession(sessionName, allowLegacySignature, NativeEtwSessionOps.Instance);

    internal static bool TryCleanupOrphanSession(string sessionName, bool allowLegacySignature, IEtwSessionOps ops)
    {
        if (string.IsNullOrWhiteSpace(sessionName)) return false;
        if (!EtwSessionQueryHelper.TryQuerySession(ops, sessionName, out var queried, out string logFileName))
            return false;
        if (!IsOwnedNetworkSession(in queried, logFileName, allowLegacySignature, sessionName))
            return false;
        uint stopStatus = EtwSessionQueryHelper.StopVerifiedSessionByName(ops, sessionName);
        return stopStatus == EtwApi.ERROR_SUCCESS || stopStatus == EtwApi.ERROR_WMI_INSTANCE_NOT_FOUND;
    }

    public static bool DetectIsElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(id);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public void SetConnectionTrackingEnabled(bool enabled) => SetConnectionScope(enabled ? -1 : 0);

    /// <summary>
    /// Sets connection-bucket scope: 0 = disabled, -1 = all PIDs, &gt;0 = single focused PID only.
    /// Never affects _pidAccum; clears connection buckets immediately on any scope change.
    /// </summary>
    public void SetConnectionScope(int scope)
    {
        int normalized = scope < 0 ? -1 : scope;
        if (Interlocked.Exchange(ref _connectionScope, normalized) != normalized)
            ClearConnectionBuckets();
    }

    public int ConnectionScope => _connectionScope;

    public void ClearConnectionBuckets()
    {
        if (!_tcpConnAccum.IsEmpty) _tcpConnAccum.Clear();
        if (!_udpConnAccum.IsEmpty) _udpConnAccum.Clear();
    }

    public bool Start()
    {
        lock (_lifecycleLock)
        {
            if (_disposed || !IsElevated) return false;
            if (_running) return IsActive;
            if (!_startGate.Allows(_status, Environment.TickCount64)) return false;
            // A previous native callback may still be unwinding after a bounded Stop.
            if (_traceThread?.IsAlive == true) return false;

            _stopping = false;
            TryCleanupLegacySessionOnceLocked();

            int propsStructSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
            int totalSize = propsStructSize + 512;
            IntPtr propsPtr = Marshal.AllocHGlobal(totalSize);
            try
            {
                InitTraceProperties(propsPtr, (uint)totalSize, (uint)propsStructSize, _sessionName);
                uint status = _ops.StartTrace(out ulong sessionHandle, _sessionName, propsPtr);

                if (status == EtwApi.ERROR_ALREADY_EXISTS && CanAttemptOrphanReclaimLocked())
                {
                    bool allowLegacy = IsCoreSpecNetSessionName(_sessionName);
                    if (TryCleanupOrphanSession(_sessionName, allowLegacy, _ops))
                    {
                        InitTraceProperties(propsPtr, (uint)totalSize, (uint)propsStructSize, _sessionName);
                        status = _ops.StartTrace(out sessionHandle, _sessionName, propsPtr);
                    }
                }

                _startGate.RecordStart(status, Environment.TickCount64);

                if (status == EtwApi.ERROR_ALREADY_EXISTS)
                {
                    // Either another live CoreSpec owns the session or a foreign session collided.
                    _status = "error";
                    _lastError = "单进程网速采集通道正被占用，将自动重试。仍可查看网卡总速率。";
                    return false;
                }

                if (status == EtwApi.ERROR_ACCESS_DENIED)
                {
                    _status = "elevation_required";
                    _lastError = "查看单进程网速需要管理员权限";
                    return false;
                }

                if (status != EtwApi.ERROR_SUCCESS)
                {
                    _status = "error";
                    _lastError = $"实时单进程网速采集启动失败（错误代码 {status}）";
                    return false;
                }

                _sessionHandle = sessionHandle;

                Guid provider = KernelNetworkProviderGuid;
                uint enableStatus = _ops.EnableTrace(
                    _sessionHandle,
                    ref provider,
                    EtwApi.EVENT_CONTROL_CODE_ENABLE_PROVIDER,
                    EtwApi.TRACE_LEVEL_INFORMATION,
                    KernelNetworkKeywords);

                if (enableStatus != EtwApi.ERROR_SUCCESS)
                {
                    StopSessionLocked();
                    _status = enableStatus == EtwApi.ERROR_ACCESS_DENIED ? "elevation_required" : "error";
                    _lastError = _status == "elevation_required"
                        ? "查看单进程网速需要管理员权限"
                        : $"无法订阅系统网络流量事件（错误代码 {enableStatus}）";
                    return false;
                }

                _recordCallback = OnEventRecord;
                _bufferCallback = OnBufferCallback;
                _loggerNamePtr = Marshal.StringToHGlobalUni(_sessionName);

                var logfile = new EVENT_TRACE_LOGFILEW
                {
                    LoggerName = _loggerNamePtr,
                    ProcessTraceMode = EtwApi.PROCESS_TRACE_MODE_REAL_TIME | EtwApi.PROCESS_TRACE_MODE_EVENT_RECORD,
                    BufferCallback = Marshal.GetFunctionPointerForDelegate(_bufferCallback),
                    EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_recordCallback)
                };

                ulong traceHandle = _ops.OpenTrace(ref logfile);
                if (traceHandle == EtwApi.INVALID_PROCESSTRACE_HANDLE)
                {
                    int err = _ops.GetLastWin32Error();
                    FreeLoggerName();
                    StopSessionLocked();
                    _status = err == EtwApi.ERROR_ACCESS_DENIED ? "elevation_required" : "error";
                    _lastError = _status == "elevation_required"
                        ? "查看单进程网速需要管理员权限"
                        : $"无法打开实时网络流量读取通道（错误代码 {err}）";
                    return false;
                }

                _traceHandle = traceHandle;
                _consumerExited = false;
                _running = true;
                _status = "active";
                _lastError = "";

                if (_startConsumerThread)
                {
                    _traceThread = new Thread(TraceThreadMain)
                    {
                        IsBackground = true,
                        Name = "CoreSpec.EtwNetTrace"
                    };
                    _traceThread.Start(traceHandle);
                }
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(propsPtr);
            }
        }
    }

    // Called by the existing sampler, never by the consumer thread that Stop joins.
    internal bool ReapFailedConsumer()
    {
        if (!_consumerExited || !_running) return false;
        lock (_lifecycleLock)
        {
            if (!_consumerExited || !_running || _stopping) return false;
            _lastError = "单进程网速读取中断，仍可查看网卡总速率。";
            Stop("error");
            return true;
        }
    }

    public void Stop(string nextStatus = "paused_tier0")
    {
        lock (_lifecycleLock)
        {
            if (!_running && _sessionHandle == 0 && _traceHandle == EtwApi.INVALID_PROCESSTRACE_HANDLE)
            {
                // Closing/reopening a window does not reset terminal errors or conflict cooldown.
                return;
            }

            // Strict 4-step shutdown:
            // 1. _stopping = true (BufferCallback returns 0)
            _stopping = true;
            _running = false;

            // 2. ControlTraceW(STOP)
            StopSessionLocked();

            // 3. CloseTrace
            if (_traceHandle != EtwApi.INVALID_PROCESSTRACE_HANDLE)
            {
                _ops.CloseTrace(_traceHandle);
                _traceHandle = EtwApi.INVALID_PROCESSTRACE_HANDLE;
            }

            // 4. Join dedicated OS thread before releasing GC roots / native string
            bool joined = true;
            if (_traceThread != null && _traceThread.IsAlive)
            {
                joined = _traceThread.Join(1500);
            }
            if (joined)
            {
                _traceThread = null;
                FreeLoggerName();
                _recordCallback = null;
                _bufferCallback = null;
            }

            _pidAccum.Clear();
            _tcpConnAccum.Clear();
            _udpConnAccum.Clear();

            if (_status != "elevation_required")
            {
                _status = nextStatus;
            }
        }
    }

    public void RecordEventsPerSec(double evPerSec) => Volatile.Write(ref _eventsPerSec, evPerSec);

    /// <summary>
    /// Layer 1 exclusive harvest: atomically collects raw PID byte deltas and event counts.
    /// NEVER touches _tcpConnAccum or _udpConnAccum (owned exclusively by HarvestConnRates).
    /// Idle PID buckets survive at least 3000ms wall-clock / 30 harvests to guard against 1s ETW FlushTimer jitter.
    /// </summary>
    public EtwPidDeltaBatch HarvestPidDeltaBytes()
    {
        long nowTickMs = Environment.TickCount64;
        long evCount = Interlocked.Exchange(ref _eventCountWindow, 0);

        var pidDeltas = new Dictionary<uint, PidDeltaBytes>(_pidAccum.Count);
        foreach (var kv in _pidAccum)
        {
            var acc = kv.Value;
            long pd = Interlocked.Exchange(ref acc.PhysDown, 0);
            long pu = Interlocked.Exchange(ref acc.PhysUp, 0);
            long lb = Interlocked.Exchange(ref acc.Loopback, 0);

            if (pd == 0 && pu == 0 && lb == 0)
            {
                int idle = Interlocked.Increment(ref acc.IdleHarvests);
                long lastActive = Volatile.Read(ref acc.LastActiveTickMs);
                if (lastActive == 0)
                {
                    Volatile.Write(ref acc.LastActiveTickMs, nowTickMs);
                }
                else if (nowTickMs - lastActive >= 3000 || idle >= 30)
                {
                    _pidAccum.TryRemove(kv.Key, out _);
                }
                continue;
            }

            Volatile.Write(ref acc.LastActiveTickMs, nowTickMs);
            Interlocked.Exchange(ref acc.IdleHarvests, 0);
            pidDeltas[kv.Key] = new PidDeltaBytes(pd, pu, lb);
        }

        return new EtwPidDeltaBatch(pidDeltas, evCount, EventsLost);
    }

    /// <summary>
    /// Layer 3 connection refresh exclusive harvest: atomically computes per-connection TCP/UDP rates.
    /// NEVER touches _pidAccum or _eventCountWindow.
    /// </summary>
    public EtwConnRatesResult HarvestConnRates(double connDtSec)
    {
        if (_connectionScope == 0)
        {
            return new EtwConnRatesResult(EmptyTcpRates, EmptyUdpRates);
        }

        double safeDt = Math.Max(0.1, connDtSec);
        var tcpMap = new Dictionary<TcpConnRateKey, (double, double)>(_tcpConnAccum.Count);
        foreach (var kv in _tcpConnAccum)
        {
            var acc = kv.Value;
            long d = Interlocked.Exchange(ref acc.Down, 0);
            long u = Interlocked.Exchange(ref acc.Up, 0);
            if (d == 0 && u == 0)
            {
                if (Interlocked.Increment(ref acc.IdleHarvests) >= 2)
                    _tcpConnAccum.TryRemove(kv.Key, out _);
                continue;
            }
            Interlocked.Exchange(ref acc.IdleHarvests, 0);
            tcpMap[kv.Key] = (Math.Round(d / safeDt, 1, MidpointRounding.AwayFromZero), Math.Round(u / safeDt, 1, MidpointRounding.AwayFromZero));
        }

        var udpMap = new Dictionary<UdpConnRateKey, (double, double)>(_udpConnAccum.Count);
        foreach (var kv in _udpConnAccum)
        {
            var acc = kv.Value;
            long d = Interlocked.Exchange(ref acc.Down, 0);
            long u = Interlocked.Exchange(ref acc.Up, 0);
            if (d == 0 && u == 0)
            {
                if (Interlocked.Increment(ref acc.IdleHarvests) >= 2)
                    _udpConnAccum.TryRemove(kv.Key, out _);
                continue;
            }
            Interlocked.Exchange(ref acc.IdleHarvests, 0);
            udpMap[kv.Key] = (Math.Round(d / safeDt, 1, MidpointRounding.AwayFromZero), Math.Round(u / safeDt, 1, MidpointRounding.AwayFromZero));
        }

        return new EtwConnRatesResult(tcpMap, udpMap);
    }

    /// <summary>
    /// Compatibility facade combining PID and connection harvest over a shared dtSec interval.
    /// </summary>
    public EtwHarvestResult HarvestRates(double dtSec)
    {
        double safeDt = Math.Max(0.1, dtSec);
        var pidBatch = HarvestPidDeltaBytes();
        double evPerSec = Math.Round(pidBatch.EventCountWindow / safeDt, 1, MidpointRounding.AwayFromZero);
        Volatile.Write(ref _eventsPerSec, evPerSec);

        var pidRates = new Dictionary<uint, PidNetRate>(pidBatch.PidDeltas.Count);
        foreach (var kv in pidBatch.PidDeltas)
        {
            pidRates[kv.Key] = new PidNetRate(
                PhysDownBytesSec: Math.Round(kv.Value.PhysDownBytes / safeDt, 1, MidpointRounding.AwayFromZero),
                PhysUpBytesSec: Math.Round(kv.Value.PhysUpBytes / safeDt, 1, MidpointRounding.AwayFromZero),
                LoopbackBytesSec: Math.Round(kv.Value.LoopbackBytes / safeDt, 1, MidpointRounding.AwayFromZero));
        }

        var connRates = HarvestConnRates(safeDt);
        return new EtwHarvestResult(pidRates, connRates.TcpConnRates, connRates.UdpConnRates, pidBatch.EventsLost, evPerSec);
    }

    /// <summary>
    /// Pure managed parser for Microsoft-Windows-Kernel-Network ETW UserData payloads.
    /// Zero unmanaged dependencies; directly unit-testable.
    /// </summary>
    public static bool TryParseNetworkEvent(ushort eventId, ReadOnlySpan<byte> userData, out ParsedNetPacket packet)
    {
        packet = default;

        bool isIpv6;
        bool isSend;
        bool isUdp;

        switch (eventId)
        {
            case 10: isIpv6 = false; isSend = true; isUdp = false; break;  // TCPv4 Send
            case 11: isIpv6 = false; isSend = false; isUdp = false; break; // TCPv4 Recv
            case 42: isIpv6 = false; isSend = true; isUdp = true; break;   // UDPv4 Send
            case 43: isIpv6 = false; isSend = false; isUdp = true; break;  // UDPv4 Recv
            case 26: isIpv6 = true; isSend = true; isUdp = false; break;   // TCPv6 Send
            case 27: isIpv6 = true; isSend = false; isUdp = false; break;  // TCPv6 Recv
            case 58: isIpv6 = true; isSend = true; isUdp = true; break;    // UDPv6 Send
            case 59: isIpv6 = true; isSend = false; isUdp = true; break;   // UDPv6 Recv
            default:
                return false;
        }

        int minLen = isIpv6 ? 44 : 20;
        if (userData.Length < minLen)
            return false;

        uint pid = BinaryPrimitives.ReadUInt32LittleEndian(userData.Slice(0, 4));
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(userData.Slice(4, 4));

        bool isLoopback;
        int dport;
        int sport;

        if (!isIpv6)
        {
            // IPv4 daddr @ +8 (4B), saddr @ +12 (4B), dport @ +16 (2B BE), sport @ +18 (2B BE)
            isLoopback = userData[8] == 127 || userData[12] == 127;
            dport = BinaryPrimitives.ReadUInt16BigEndian(userData.Slice(16, 2));
            sport = BinaryPrimitives.ReadUInt16BigEndian(userData.Slice(18, 2));
        }
        else
        {
            // IPv6 daddr @ +8 (16B), saddr @ +24 (16B), dport @ +40 (2B BE), sport @ +42 (2B BE)
            isLoopback = IsIpv6Loopback(userData.Slice(8, 16)) || IsIpv6Loopback(userData.Slice(24, 16));
            dport = BinaryPrimitives.ReadUInt16BigEndian(userData.Slice(40, 2));
            sport = BinaryPrimitives.ReadUInt16BigEndian(userData.Slice(42, 2));
        }

        // Send: local=sport, remote=dport; Recv: local=dport, remote=sport
        int localPort = isSend ? sport : dport;
        int remotePort = isSend ? dport : sport;

        packet = new ParsedNetPacket(pid, size, isSend, isUdp, isIpv6, isLoopback, localPort, remotePort);
        return true;
    }

    private static bool IsIpv6Loopback(ReadOnlySpan<byte> addr)
    {
        if (addr.Length < 16) return false;

        // Check ::1
        bool zeros0To9 = true;
        for (int i = 0; i < 10; i++)
        {
            if (addr[i] != 0)
            {
                zeros0To9 = false;
                break;
            }
        }
        if (!zeros0To9) return false;

        if (addr[10] == 0 && addr[11] == 0 && addr[12] == 0 && addr[13] == 0 && addr[14] == 0 && addr[15] == 1)
            return true;

        // Check ::ffff:127.x.x.x (IPv4-mapped IPv6 loopback)
        if (addr[10] == 0xFF && addr[11] == 0xFF && addr[12] == 127)
            return true;

        return false;
    }

    private void TraceThreadMain(object? state)
    {
        if (state is not ulong handle || handle == EtwApi.INVALID_PROCESSTRACE_HANDLE)
            return;

        try
        {
            ulong[] handles = { handle };
            EtwApi.ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // Keep background OS trace thread crash-free
        }
        finally
        {
            // The join can time out. Start still checks IsAlive, so this pointer cannot
            // refer to a new consumer. Do not block on the lock held by Stop/Join.
            _consumerExited = true;
            if (_stopping) FreeLoggerName();
            GC.KeepAlive(_recordCallback);
            GC.KeepAlive(_bufferCallback);
        }
    }

    private uint OnBufferCallback(IntPtr logfilePtr)
    {
        if (_stopping) return 0;
        if (logfilePtr != IntPtr.Zero)
        {
            var lf = *(EVENT_TRACE_LOGFILEW*)logfilePtr;
            if (lf.EventsLost > 0)
            {
                Interlocked.Add(ref _eventsLost, lf.EventsLost);
            }
        }
        return 1; // Continue processing
    }

    private void OnEventRecord(IntPtr recordPtr)
    {
        if (_stopping || recordPtr == IntPtr.Zero) return;

        var rec = (EVENT_RECORD*)recordPtr;
        if (rec->EventHeader.ProviderId != KernelNetworkProviderGuid)
            return;

        ushort eventId = rec->EventHeader.EventDescriptor.Id;
        ushort dataLen = rec->UserDataLength;
        if (rec->UserData == IntPtr.Zero || dataLen < 20)
            return;

        var span = new ReadOnlySpan<byte>((void*)rec->UserData, dataLen);
        if (!TryParseNetworkEvent(eventId, span, out var pkt))
            return;

        AccumulateParsedPacket(in pkt);
    }

    internal void AccumulateParsedPacket(in ParsedNetPacket pkt)
    {
        Interlocked.Increment(ref _eventCountWindow);
        if (pkt.SizeBytes == 0) return;

        if (!_pidAccum.TryGetValue(pkt.Pid, out var pidAcc))
        {
            pidAcc = _pidAccum.GetOrAdd(pkt.Pid, static _ => new PidAccumulator());
        }
        if (pkt.IsLoopback)
        {
            Interlocked.Add(ref pidAcc.Loopback, pkt.SizeBytes);
        }
        else if (pkt.IsSend)
        {
            Interlocked.Add(ref pidAcc.PhysUp, pkt.SizeBytes);
        }
        else
        {
            Interlocked.Add(ref pidAcc.PhysDown, pkt.SizeBytes);
        }

        int scope = _connectionScope;
        if (scope < 0 || (scope > 0 && pkt.Pid == (uint)scope))
        {
            if (pkt.IsUdp)
            {
                var uKey = new UdpConnRateKey(pkt.Pid, pkt.LocalPort);
                if (!_udpConnAccum.TryGetValue(uKey, out var cAcc))
                {
                    cAcc = _udpConnAccum.GetOrAdd(uKey, static _ => new ConnAccumulator());
                }
                if (pkt.IsSend) Interlocked.Add(ref cAcc.Up, pkt.SizeBytes);
                else Interlocked.Add(ref cAcc.Down, pkt.SizeBytes);
            }
            else
            {
                var tKey = new TcpConnRateKey(pkt.Pid, pkt.LocalPort, pkt.RemotePort);
                if (!_tcpConnAccum.TryGetValue(tKey, out var cAcc))
                {
                    cAcc = _tcpConnAccum.GetOrAdd(tKey, static _ => new ConnAccumulator());
                }
                if (pkt.IsSend) Interlocked.Add(ref cAcc.Up, pkt.SizeBytes);
                else Interlocked.Add(ref cAcc.Down, pkt.SizeBytes);
            }
        }
    }

    private static bool IsCoreSpecNetSessionName(string name) =>
        string.Equals(name, DefaultSessionName, StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(DefaultSessionName + "_", StringComparison.OrdinalIgnoreCase);

    private bool CanAttemptOrphanReclaimLocked()
    {
        if (!_allowOrphanReclaim) return false;
        if (_hasOtherLiveSameUserInstance != null)
        {
            try
            {
                if (_hasOtherLiveSameUserInstance()) return false;
            }
            catch
            {
                // Fail-closed: cannot prove no other live CoreSpec exists.
                return false;
            }
        }
        return true;
    }

    private void TryCleanupLegacySessionOnceLocked()
    {
        if (_legacyCleanupAttempted || !_cleanupLegacySession) return;
        _legacyCleanupAttempted = true;
        if (string.Equals(_sessionName, DefaultSessionName, StringComparison.OrdinalIgnoreCase)) return;
        if (_hasOtherLiveAnyInstance == null) return;
        try
        {
            if (_hasOtherLiveAnyInstance()) return;
            TryCleanupOrphanSession(DefaultSessionName, allowLegacySignature: true, _ops);
        }
        catch
        {
            // Never block primary session startup on legacy cleanup.
        }
    }

    private static void InitTraceProperties(IntPtr propsPtr, uint totalSize, uint propsStructSize, string? sessionName = null)
    {
        new Span<byte>((void*)propsPtr, (int)totalSize).Clear();
        var props = (EVENT_TRACE_PROPERTIES*)propsPtr;
        props->Wnode.BufferSize = totalSize;
        props->Wnode.Guid = ComputeSessionGuid(sessionName);
        props->Wnode.Flags = EtwApi.WNODE_FLAG_TRACED_GUID;
        props->Wnode.ClientContext = 1; // QPC
        props->BufferSize = 64;         // 64 KB
        props->MinimumBuffers = 4;
        props->MaximumBuffers = 32;
        props->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE;
        props->FlushTimer = 1;          // 1s kernel flush to prevent 10-60s zero-then-spike artifacts
        props->LoggerNameOffset = propsStructSize; // 120 on x64
    }

    private void StopSessionLocked()
    {
        if (_sessionHandle == 0) return;
        int propsStructSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
        int totalSize = propsStructSize + 512;
        IntPtr propsPtr = Marshal.AllocHGlobal(totalSize);
        try
        {
            InitTraceProperties(propsPtr, (uint)totalSize, (uint)propsStructSize, _sessionName);
            _ops.ControlTrace(_sessionHandle, null, propsPtr, EtwApi.EVENT_TRACE_CONTROL_STOP);
        }
        finally
        {
            Marshal.FreeHGlobal(propsPtr);
            _sessionHandle = 0;
        }
    }

    private void FreeLoggerName()
    {
        var pointer = Interlocked.Exchange(ref _loggerNamePtr, IntPtr.Zero);
        if (pointer != IntPtr.Zero) Marshal.FreeHGlobal(pointer);
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            _disposed = true;
            Stop("paused_tier0");
        }
    }

    private static readonly IReadOnlyDictionary<TcpConnRateKey, (double, double)> EmptyTcpRates =
        new Dictionary<TcpConnRateKey, (double, double)>(0);
    private static readonly IReadOnlyDictionary<UdpConnRateKey, (double, double)> EmptyUdpRates =
        new Dictionary<UdpConnRateKey, (double, double)>(0);

    private sealed class PidAccumulator
    {
        public long PhysDown;
        public long PhysUp;
        public long Loopback;
        public int IdleHarvests;
        public long LastActiveTickMs;
    }

    private sealed class ConnAccumulator
    {
        public long Down;
        public long Up;
        public int IdleHarvests;
    }
}
