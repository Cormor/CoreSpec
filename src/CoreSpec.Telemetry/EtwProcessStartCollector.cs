using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

/// <summary>
/// Real-time process-start notifications so permanent governance rules can act within
/// milliseconds of creation. Uses a private system-logger session (EVENT_TRACE_SYSTEM_LOGGER_MODE,
/// up to 8 may coexist) with the kernel PROCESS flag; on this class of machines the
/// Microsoft-Windows-Kernel-Process provider did not deliver ProcessStart to user sessions.
/// Requires elevation. Only the new PID and its parent PID are surfaced; consumers re-verify.
/// </summary>
public sealed unsafe class EtwProcessStartCollector : IDisposable
{
    public const string DefaultSessionName = "CoreSpec_GovProcStart_v1";
    public static readonly Guid SessionGuid = new("9B2D5F71-4C3A-4E6D-8F19-2A7E6C4D1B85");
    // Classic kernel "Process" event class (MSNT_SystemTrace); opcode 1 = Start.
    public static readonly Guid ProcessEventClassGuid = new("3d6fa8d0-fe05-11d0-9dda-00c04fd7ba7c");
    private const byte ProcessStartOpcode = 1;
    private const uint SystemLoggerMode = EtwApi.EVENT_TRACE_SYSTEM_LOGGER_MODE; // EVENT_TRACE_SYSTEM_LOGGER_MODE
    private const uint ProcessFlag = 0x00000001;      // EVENT_TRACE_FLAG_PROCESS
    private const uint UseMsFlushTimer = EtwApi.EVENT_TRACE_USE_MS_FLUSH_TIMER;
    private const uint ForbiddenFileModes =
        EtwApi.EVENT_TRACE_FILE_MODE_SEQUENTIAL |
        EtwApi.EVENT_TRACE_FILE_MODE_CIRCULAR |
        EtwApi.EVENT_TRACE_FILE_MODE_APPEND |
        EtwApi.EVENT_TRACE_FILE_MODE_NEWFILE |
        EtwApi.EVENT_TRACE_FILE_MODE_PREALLOCATE |
        EtwApi.EVENT_TRACE_BUFFERING_MODE |
        EtwApi.EVENT_TRACE_PRIVATE_LOGGER_MODE;

    private readonly string _sessionName;
    private readonly IEtwSessionOps _ops;
    private readonly bool _startConsumerThread;
    private readonly object _lifecycleLock = new();
    private ulong _sessionHandle;
    private ulong _traceHandle = EtwApi.INVALID_PROCESSTRACE_HANDLE;
    private Thread? _traceThread;
    private IntPtr _loggerNamePtr;
    private EtwApi.EventRecordCallback? _recordCallback;
    private EtwApi.EventTraceBufferCallback? _bufferCallback;
    private volatile bool _running, _stopping;
    private bool _disposed;

    public event Action<uint, uint>? ProcessStarted;
    /// <summary>Raised when the consumer ends without Stop (session stopped externally).</summary>
    public event Action? UnexpectedlyStopped;
    private long _eventsSeen;
    internal long EventsSeen => Interlocked.Read(ref _eventsSeen);
    internal Guid LastProvider;
    internal ushort LastEventId;
    internal uint TraceStatus = uint.MaxValue;
    public bool IsActive => _running;
    public string LastError { get; private set; } = "";

    public EtwProcessStartCollector(string sessionName = DefaultSessionName)
        : this(sessionName, NativeEtwSessionOps.Instance, startConsumerThread: true)
    {
    }

    internal EtwProcessStartCollector(string sessionName, IEtwSessionOps ops, bool startConsumerThread = false)
    {
        _sessionName = string.IsNullOrWhiteSpace(sessionName) ? DefaultSessionName : sessionName;
        _ops = ops ?? NativeEtwSessionOps.Instance;
        _startConsumerThread = startConsumerThread;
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
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    public static bool IsOwnedProcStartSession(in EVENT_TRACE_PROPERTIES props, string? logFileName, string? sessionName = null)
    {
        uint requiredMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE | SystemLoggerMode;
        if ((props.LogFileMode & requiredMode) != requiredMode) return false;
        if ((props.LogFileMode & ForbiddenFileModes) != 0) return false;
        if (!string.IsNullOrEmpty(logFileName)) return false;

        if (props.Wnode.Guid == SessionGuid ||
            (!string.IsNullOrWhiteSpace(sessionName) && props.Wnode.Guid == ComputeSessionGuid(sessionName)))
            return true;

        return props.BufferSize == 16 &&
               props.EnableFlags == ProcessFlag &&
               props.FlushTimer == 100 &&
               props.Wnode.ClientContext == 1 &&
               (props.LogFileMode & UseMsFlushTimer) != 0;
    }

    public static bool TryCleanupOrphanSession(string sessionName) =>
        TryCleanupOrphanSession(sessionName, NativeEtwSessionOps.Instance);

    internal static bool TryCleanupOrphanSession(string sessionName, IEtwSessionOps ops)
    {
        if (string.IsNullOrWhiteSpace(sessionName)) return false;
        if (!EtwSessionQueryHelper.TryQuerySession(ops, sessionName, out var queried, out string logFileName))
            return false;
        if (!IsOwnedProcStartSession(in queried, logFileName, sessionName))
            return false;
        uint stopStatus = EtwSessionQueryHelper.StopVerifiedSessionByName(ops, sessionName);
        return stopStatus == EtwApi.ERROR_SUCCESS || stopStatus == EtwApi.ERROR_WMI_INSTANCE_NOT_FOUND;
    }

    public bool Start()
    {
        lock (_lifecycleLock)
        {
            if (_disposed) return false;
            if (_running) return true;
            if (_traceThread?.IsAlive == true) return false;
            _stopping = false;
            uint status = StartSession(out ulong session);
            if (status == EtwApi.ERROR_ALREADY_EXISTS)
            {
                // Fail-closed: verify queried properties belong to CoreSpec before stopping once.
                if (TryCleanupOrphanSession(_sessionName, _ops))
                {
                    status = StartSession(out session);
                }
            }
            if (status != EtwApi.ERROR_SUCCESS)
            {
                LastError = $"进程启动事件通道启动失败（错误代码 {status}）";
                return false;
            }
            _sessionHandle = session;
            _recordCallback = OnEventRecord;
            _bufferCallback = _ => _stopping ? 0u : 1u;
            _loggerNamePtr = Marshal.StringToHGlobalUni(_sessionName);
            var logfile = new EVENT_TRACE_LOGFILEW
            {
                LoggerName = _loggerNamePtr,
                ProcessTraceMode = EtwApi.PROCESS_TRACE_MODE_REAL_TIME | EtwApi.PROCESS_TRACE_MODE_EVENT_RECORD,
                BufferCallback = Marshal.GetFunctionPointerForDelegate(_bufferCallback),
                EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_recordCallback)
            };
            ulong trace = _ops.OpenTrace(ref logfile);
            if (trace == EtwApi.INVALID_PROCESSTRACE_HANDLE)
            {
                int err = _ops.GetLastWin32Error();
                FreeLoggerName();
                StopSessionLocked();
                LastError = $"无法打开进程启动事件通道（错误代码 {err}）";
                return false;
            }
            _traceHandle = trace;
            _running = true;
            LastError = "";
            if (_startConsumerThread)
            {
                _traceThread = new Thread(TraceThreadMain) { IsBackground = true, Name = "CoreSpec.EtwProcStart" };
                _traceThread.Start(trace);
            }
            return true;
        }
    }

    public void Stop()
    {
        lock (_lifecycleLock)
        {
            if (!_running && _sessionHandle == 0 && _traceHandle == EtwApi.INVALID_PROCESSTRACE_HANDLE) return;
            _stopping = true;
            _running = false;
            StopSessionLocked();
            if (_traceHandle != EtwApi.INVALID_PROCESSTRACE_HANDLE)
            {
                _ops.CloseTrace(_traceHandle);
                _traceHandle = EtwApi.INVALID_PROCESSTRACE_HANDLE;
            }
            if (_traceThread == null || !_traceThread.IsAlive || _traceThread.Join(1500))
            {
                _traceThread = null;
                FreeLoggerName();
                _recordCallback = null;
                _bufferCallback = null;
            }
        }
    }

    /// <summary>Parses Process_TypeGroup1 (x64): UniqueProcessKey (8), ProcessId (UInt32), ParentId (UInt32).</summary>
    public static bool TryParseProcessStart(byte opcode, ReadOnlySpan<byte> data, out uint pid, out uint parentPid)
    {
        pid = parentPid = 0;
        if (opcode != ProcessStartOpcode || data.Length < 16) return false;
        pid = MemoryMarshal.Read<uint>(data[8..]);
        parentPid = MemoryMarshal.Read<uint>(data[12..]);
        return pid > 4;
    }

    private void OnEventRecord(IntPtr recordPtr)
    {
        if (_stopping || recordPtr == IntPtr.Zero) return;
        var rec = (EVENT_RECORD*)recordPtr;
        Interlocked.Increment(ref _eventsSeen);
        LastProvider = rec->EventHeader.ProviderId;
        LastEventId = rec->EventHeader.EventDescriptor.Opcode;
        if (rec->EventHeader.ProviderId != ProcessEventClassGuid || rec->UserData == IntPtr.Zero) return;
        var span = new ReadOnlySpan<byte>((void*)rec->UserData, rec->UserDataLength);
        if (!TryParseProcessStart(rec->EventHeader.EventDescriptor.Opcode, span, out uint pid, out uint parent)) return;
        try { ProcessStarted?.Invoke(pid, parent); }
        catch { /* keep the consumer thread alive */ }
    }

    private void TraceThreadMain(object? state)
    {
        if (state is not ulong handle) return;
        try { TraceStatus = EtwApi.ProcessTrace(new[] { handle }, 1, IntPtr.Zero, IntPtr.Zero); }
        catch (Exception ex) { LastError = ex.GetType().Name; }
        finally
        {
            _running = false;
            // ProcessTrace has returned, so the logger name is no longer referenced.
            FreeLoggerName();
            if (!_stopping) try { UnexpectedlyStopped?.Invoke(); } catch { }
            GC.KeepAlive(_recordCallback);
            GC.KeepAlive(_bufferCallback);
        }
    }

    private uint StartSession(out ulong session)
    {
        int size = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>(), total = size + 512;
        IntPtr props = Marshal.AllocHGlobal(total);
        try
        {
            InitProperties(props, (uint)total, (uint)size, _sessionName);
            return _ops.StartTrace(out session, _sessionName, props);
        }
        finally { Marshal.FreeHGlobal(props); }
    }

    private void StopSessionLocked()
    {
        if (_sessionHandle == 0) return;
        Control(_sessionHandle, null);
        _sessionHandle = 0;
    }

    private void Control(ulong handle, string? name)
    {
        int size = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>(), total = size + 512;
        IntPtr props = Marshal.AllocHGlobal(total);
        try
        {
            InitProperties(props, (uint)total, (uint)size, name ?? _sessionName);
            _ops.ControlTrace(handle, name, props, EtwApi.EVENT_TRACE_CONTROL_STOP);
        }
        finally { Marshal.FreeHGlobal(props); }
    }

    private static void InitProperties(IntPtr ptr, uint total, uint size, string? sessionName = null)
    {
        new Span<byte>((void*)ptr, (int)total).Clear();
        var p = (EVENT_TRACE_PROPERTIES*)ptr;
        p->Wnode.BufferSize = total;
        p->Wnode.Guid = ComputeSessionGuid(sessionName);
        p->Wnode.Flags = EtwApi.WNODE_FLAG_TRACED_GUID;
        p->Wnode.ClientContext = 1;
        p->BufferSize = 16;
        p->MinimumBuffers = 2;
        p->MaximumBuffers = 8;
        // Real-time buffers are delivered when full or on the flush timer; flush every 100 ms
        // (EVENT_TRACE_USE_MS_FLUSH_TIMER) so a start event reaches us well inside the window.
        p->LogFileMode = EtwApi.EVENT_TRACE_REAL_TIME_MODE | SystemLoggerMode | UseMsFlushTimer;
        p->EnableFlags = ProcessFlag;
        p->FlushTimer = 100;
        p->LoggerNameOffset = size;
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
            Stop();
        }
    }
}
