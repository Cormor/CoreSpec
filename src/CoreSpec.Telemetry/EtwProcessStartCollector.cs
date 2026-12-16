using System.Runtime.InteropServices;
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
    // Classic kernel "Process" event class (MSNT_SystemTrace); opcode 1 = Start.
    public static readonly Guid ProcessEventClassGuid = new("3d6fa8d0-fe05-11d0-9dda-00c04fd7ba7c");
    private const byte ProcessStartOpcode = 1;
    private const uint SystemLoggerMode = 0x02000000; // EVENT_TRACE_SYSTEM_LOGGER_MODE
    private const uint ProcessFlag = 0x00000001;      // EVENT_TRACE_FLAG_PROCESS
    private const uint UseMsFlushTimer = 0x00000010;

    private readonly string _sessionName;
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

    public EtwProcessStartCollector(string sessionName = DefaultSessionName) =>
        _sessionName = string.IsNullOrWhiteSpace(sessionName) ? DefaultSessionName : sessionName;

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
                // The name is unique to this product: a leftover from an earlier CoreSpec run
                // that did not stop cleanly. Stop that session and take the name over once.
                StopByName();
                status = StartSession(out session);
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
            ulong trace = EtwApi.OpenTraceW(ref logfile);
            if (trace == EtwApi.INVALID_PROCESSTRACE_HANDLE)
            {
                int err = Marshal.GetLastWin32Error();
                FreeLoggerName();
                StopSessionLocked();
                LastError = $"无法打开进程启动事件通道（错误代码 {err}）";
                return false;
            }
            _traceHandle = trace;
            _running = true;
            LastError = "";
            _traceThread = new Thread(TraceThreadMain) { IsBackground = true, Name = "CoreSpec.EtwProcStart" };
            _traceThread.Start(trace);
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
                EtwApi.CloseTrace(_traceHandle);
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
            InitProperties(props, (uint)total, (uint)size);
            return EtwApi.StartTraceW(out session, _sessionName, props);
        }
        finally { Marshal.FreeHGlobal(props); }
    }

    private void StopByName() => Control(0, _sessionName);

    private void StopSessionLocked()
    {
        if (_sessionHandle == 0) return;
        Control(_sessionHandle, null);
        _sessionHandle = 0;
    }

    private static void Control(ulong handle, string? name)
    {
        int size = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>(), total = size + 512;
        IntPtr props = Marshal.AllocHGlobal(total);
        try
        {
            InitProperties(props, (uint)total, (uint)size);
            EtwApi.ControlTraceW(handle, name, props, EtwApi.EVENT_TRACE_CONTROL_STOP);
        }
        finally { Marshal.FreeHGlobal(props); }
    }

    private static void InitProperties(IntPtr ptr, uint total, uint size)
    {
        new Span<byte>((void*)ptr, (int)total).Clear();
        var p = (EVENT_TRACE_PROPERTIES*)ptr;
        p->Wnode.BufferSize = total;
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
