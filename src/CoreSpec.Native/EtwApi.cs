using System.Runtime.InteropServices;

namespace CoreSpec.Native;

public static class EtwApi
{
    public const ulong INVALID_PROCESSTRACE_HANDLE = unchecked((ulong)-1);

    public const uint WNODE_FLAG_TRACED_GUID = 0x00020000;
    public const uint EVENT_TRACE_FILE_MODE_SEQUENTIAL = 0x00000001;
    public const uint EVENT_TRACE_FILE_MODE_CIRCULAR = 0x00000002;
    public const uint EVENT_TRACE_FILE_MODE_APPEND = 0x00000004;
    public const uint EVENT_TRACE_FILE_MODE_NEWFILE = 0x00000008;
    public const uint EVENT_TRACE_USE_MS_FLUSH_TIMER = 0x00000010;
    public const uint EVENT_TRACE_FILE_MODE_PREALLOCATE = 0x00000020;
    public const uint EVENT_TRACE_REAL_TIME_MODE = 0x00000100;
    public const uint EVENT_TRACE_BUFFERING_MODE = 0x00000400;
    public const uint EVENT_TRACE_PRIVATE_LOGGER_MODE = 0x00000800;
    public const uint EVENT_TRACE_USE_PAGED_MEMORY = 0x01000000;
    public const uint EVENT_TRACE_SYSTEM_LOGGER_MODE = 0x02000000;
    public const uint PROCESS_TRACE_MODE_REAL_TIME = 0x00000100;
    public const uint PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;

    public const uint EVENT_TRACE_CONTROL_QUERY = 0;
    public const uint EVENT_TRACE_CONTROL_STOP = 1;
    public const uint EVENT_CONTROL_CODE_DISABLE_PROVIDER = 0;
    public const uint EVENT_CONTROL_CODE_ENABLE_PROVIDER = 1;

    public const uint ERROR_SUCCESS = 0;
    public const uint ERROR_ACCESS_DENIED = 5;
    public const uint ERROR_ALREADY_EXISTS = 183;
    public const uint ERROR_MORE_DATA = 234;
    public const uint ERROR_WMI_INSTANCE_NOT_FOUND = 4201;

    public const byte TRACE_LEVEL_INFORMATION = 4;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void EventRecordCallback(IntPtr eventRecord);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate uint EventTraceBufferCallback(IntPtr logfile);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern uint StartTraceW(
        out ulong traceHandle,
        string instanceName,
        IntPtr properties);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern uint ControlTraceW(
        ulong traceHandle,
        string? instanceName,
        IntPtr properties,
        uint controlCode);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    public static extern uint EnableTraceEx2(
        ulong traceHandle,
        ref Guid providerId,
        uint controlCode,
        byte level,
        ulong matchAnyKeyword,
        ulong matchAllKeyword,
        uint timeout,
        IntPtr enableParameters);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ulong OpenTraceW(ref EVENT_TRACE_LOGFILEW logfile);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    public static extern uint ProcessTrace(
        [In] ulong[] handleArray,
        uint handleCount,
        IntPtr startTime,
        IntPtr endTime);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    public static extern uint CloseTrace(ulong traceHandle);
}

[StructLayout(LayoutKind.Sequential)]
public struct WNODE_HEADER
{
    public uint BufferSize;
    public uint ProviderId;
    public ulong HistoricalContext;
    public long TimeStamp;
    public Guid Guid;
    public uint ClientContext;
    public uint Flags;
}

// Exact x64 layout: 120 bytes (WNODE_HEADER 48 + 72 bytes).
// LoggerNameOffset = 120 points to the trailing null-terminated UTF-16 session name buffer.
[StructLayout(LayoutKind.Sequential)]
public struct EVENT_TRACE_PROPERTIES
{
    public WNODE_HEADER Wnode;
    public uint BufferSize;
    public uint MinimumBuffers;
    public uint MaximumBuffers;
    public uint MaximumFileSize;
    public uint LogFileMode;
    public uint FlushTimer;
    public uint EnableFlags;
    public int AgeLimit;
    public uint NumberOfBuffers;
    public uint FreeBuffers;
    public uint EventsLost;
    public uint BuffersWritten;
    public uint LogBuffersLost;
    public uint RealTimeBuffersLost;
    public IntPtr LoggerThreadId;
    public uint LogFileNameOffset;
    public uint LoggerNameOffset;
}

[StructLayout(LayoutKind.Sequential)]
public struct EVENT_DESCRIPTOR
{
    public ushort Id;
    public byte Version;
    public byte Channel;
    public byte Level;
    public byte Opcode;
    public ushort Task;
    public ulong Keyword;
}

// Exact x64 layout: 80 bytes
[StructLayout(LayoutKind.Sequential)]
public struct EVENT_HEADER
{
    public ushort Size;
    public ushort HeaderType;
    public ushort Flags;
    public ushort EventProperty;
    public uint ThreadId;
    public uint ProcessId;
    public long TimeStamp;
    public Guid ProviderId;
    public EVENT_DESCRIPTOR EventDescriptor;
    public uint KernelTime;
    public uint UserTime;
    public Guid ActivityId;
}

[StructLayout(LayoutKind.Sequential)]
public struct ETW_BUFFER_CONTEXT
{
    public byte ProcessorNumber;
    public byte Alignment;
    public ushort LoggerId;
}

// Exact x64 layout: 112 bytes
[StructLayout(LayoutKind.Sequential)]
public struct EVENT_RECORD
{
    public EVENT_HEADER EventHeader;
    public ETW_BUFFER_CONTEXT BufferContext;
    public ushort ExtendedDataCount;
    public ushort UserDataLength;
    public IntPtr ExtendedData;
    public IntPtr UserData;
    public IntPtr UserContext;
}

// Exact x64 layout: 448 bytes matching evntrace.h _EVENT_TRACE_LOGFILEW.
[StructLayout(LayoutKind.Explicit, Size = 448)]
public struct EVENT_TRACE_LOGFILEW
{
    [FieldOffset(0)]
    public IntPtr LogFileName;

    [FieldOffset(8)]
    public IntPtr LoggerName;

    [FieldOffset(16)]
    public long CurrentTime;

    [FieldOffset(24)]
    public uint BuffersRead;

    [FieldOffset(28)]
    public uint ProcessTraceMode;

    [FieldOffset(400)]
    public IntPtr BufferCallback;

    [FieldOffset(408)]
    public uint BufferSize;

    [FieldOffset(412)]
    public uint Filled;

    [FieldOffset(416)]
    public uint EventsLost;

    [FieldOffset(424)]
    public IntPtr EventRecordCallback;

    [FieldOffset(432)]
    public uint IsKernelTrace;

    [FieldOffset(440)]
    public IntPtr Context;
}
