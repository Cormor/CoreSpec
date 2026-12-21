using System.Runtime.InteropServices;

namespace CoreSpec.Native;

[StructLayout(LayoutKind.Sequential, Size = 48)]
public struct SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION
{
    public long IdleTime;
    public long KernelTime;
    public long UserTime;
    public long DpcTime;
    public long InterruptTime;
    public uint InterruptCount;
    public uint Reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct PERFORMANCE_INFORMATION
{
    public uint cb;
    public nuint CommitTotal;
    public nuint CommitLimit;
    public nuint CommitPeak;
    public nuint PhysicalTotal;
    public nuint PhysicalAvailable;
    public nuint SystemCache;
    public nuint KernelTotal;
    public nuint KernelPaged;
    public nuint KernelNonpaged;
    public nuint PageSize;
    public uint HandleCount;
    public uint ProcessCount;
    public uint ThreadCount;
}

[StructLayout(LayoutKind.Sequential)]
public struct PROCESS_MEMORY_COUNTERS_EX
{
    public uint cb;
    public uint PageFaultCount;
    public nuint PeakWorkingSetSize;
    public nuint WorkingSetSize;
    public nuint QuotaPeakPagedPoolUsage;
    public nuint QuotaPagedPoolUsage;
    public nuint QuotaPeakNonPagedPoolUsage;
    public nuint QuotaNonPagedPoolUsage;
    public nuint PagefileUsage;
    public nuint PeakPagefileUsage;
    public nuint PrivateUsage;
}

[StructLayout(LayoutKind.Sequential)]
public struct MEMORYSTATUSEX
{
    public uint dwLength;
    public uint dwMemoryLoad;
    public ulong ullTotalPhys;
    public ulong ullAvailPhys;
    public ulong ullTotalPageFile;
    public ulong ullAvailPageFile;
    public ulong ullTotalVirtual;
    public ulong ullAvailVirtual;
    public ulong ullAvailExtendedVirtual;
}

[StructLayout(LayoutKind.Sequential)]
public struct PROCESSOR_POWER_INFORMATION
{
    public uint Number;
    public uint MaxMhz;
    public uint CurrentMhz;
    public uint MhzLimit;
    public uint MaxIdleState;
    public uint CurrentIdleState;
}

[StructLayout(LayoutKind.Sequential)]
public struct PROCESS_POWER_THROTTLING_STATE
{
    public uint Version;
    public uint ControlMask;
    public uint StateMask;
}

[StructLayout(LayoutKind.Sequential)]
public struct UNICODE_STRING
{
    public ushort Length;
    public ushort MaximumLength;
    public IntPtr Buffer;
}

[StructLayout(LayoutKind.Sequential)]
public struct FILETIME
{
    public uint dwLowDateTime;
    public uint dwHighDateTime;

    public long ToInt64() => ((long)dwHighDateTime << 32) | dwLowDateTime;
}

[StructLayout(LayoutKind.Sequential)]
public struct PDH_FMT_COUNTERVALUE_DOUBLE
{
    public uint CStatus;
    public uint Padding;
    public double DoubleValue;
}

// x64 stride = 24 bytes (szName @ 0, CStatus @ 8, Padding @ 12, DoubleValue @ 16)
[StructLayout(LayoutKind.Explicit, Size = 24)]
public struct PDH_FMT_COUNTERVALUE_ITEM_DOUBLE
{
    [FieldOffset(0)]
    public IntPtr szName;
    [FieldOffset(8)]
    public uint CStatus;
    [FieldOffset(16)]
    public double DoubleValue;
}

[StructLayout(LayoutKind.Sequential)]
public struct MIB_TCPROW_OWNER_PID
{
    public uint State;
    public uint LocalAddr;
    public uint LocalPort;
    public uint RemoteAddr;
    public uint RemotePort;
    public uint OwningPid;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct MIB_TCP6ROW_OWNER_PID
{
    public fixed byte LocalAddr[16];
    public uint LocalScopeId;
    public uint LocalPort;
    public fixed byte RemoteAddr[16];
    public uint RemoteScopeId;
    public uint RemotePort;
    public uint State;
    public uint OwningPid;
}

[StructLayout(LayoutKind.Sequential)]
public struct MIB_UDPROW_OWNER_PID
{
    public uint LocalAddr;
    public uint LocalPort;
    public uint OwningPid;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct MIB_UDP6ROW_OWNER_PID
{
    public fixed byte LocalAddr[16];
    public uint LocalScopeId;
    public uint LocalPort;
    public uint OwningPid;
}

// Official Windows SDK MIB_IF_ROW2 layout (x64, total size = 1352 bytes = 0x548)
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public unsafe struct MIB_IF_ROW2
{
    public ulong InterfaceLuid;
    public uint InterfaceIndex;
    public Guid InterfaceGuid;
    public fixed char Alias[257];
    public fixed char Description[257];
    public uint PhysicalAddressLength;
    public fixed byte PhysicalAddress[32];
    public fixed byte PermanentPhysicalAddress[32];
    public uint Mtu;
    public uint Type;
    public uint TunnelType;
    public uint MediaType;
    public uint PhysicalMediumType;
    public uint AccessType;
    public uint DirectionType;
    public byte InterfaceAndOperStatusFlags;
    public uint OperStatus;
    public uint AdminStatus;
    public uint MediaConnectState;
    public Guid NetworkGuid;
    public uint ConnectionType;
    public ulong TransmitLinkSpeed;
    public ulong ReceiveLinkSpeed;
    public ulong InOctets;
    public ulong InUcastPkts;
    public ulong InNUcastPkts;
    public ulong InDiscards;
    public ulong InErrors;
    public ulong InUnknownProtos;
    public ulong InUcastOctets;
    public ulong InMulticastOctets;
    public ulong InBroadcastOctets;
    public ulong OutOctets;
    public ulong OutUcastPkts;
    public ulong OutNUcastPkts;
    public ulong OutDiscards;
    public ulong OutErrors;
    public ulong OutUcastOctets;
    public ulong OutMulticastOctets;
    public ulong OutBroadcastOctets;
    public ulong OutQLen;
}

[StructLayout(LayoutKind.Sequential)]
public struct SERVICE_STATUS_PROCESS
{
    public uint dwServiceType;
    public uint dwCurrentState;
    public uint dwControlsAccepted;
    public uint dwWin32ExitCode;
    public uint dwServiceSpecificExitCode;
    public uint dwCheckPoint;
    public uint dwWaitHint;
    public uint dwProcessId;
    public uint dwServiceFlags;
}

[StructLayout(LayoutKind.Sequential)]
public struct SERVICE_STATUS
{
    public uint dwServiceType;
    public uint dwCurrentState;
    public uint dwControlsAccepted;
    public uint dwWin32ExitCode;
    public uint dwServiceSpecificExitCode;
    public uint dwCheckPoint;
    public uint dwWaitHint;
}

// x64 stride = 56 bytes
[StructLayout(LayoutKind.Sequential)]
public struct ENUM_SERVICE_STATUS_PROCESS
{
    public IntPtr lpServiceName;
    public IntPtr lpDisplayName;
    public SERVICE_STATUS_PROCESS ServiceStatusProcess;
}

[StructLayout(LayoutKind.Sequential)]
public struct POINT
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
public struct RECT
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

[StructLayout(LayoutKind.Sequential)]
public struct MONITORINFO
{
    public uint cbSize;
    public RECT rcMonitor;
    public RECT rcWork;
    public uint dwFlags;
}

[StructLayout(LayoutKind.Sequential)]
public struct MSLLHOOKSTRUCT
{
    public POINT pt;
    public uint mouseData;
    public uint flags;
    public uint time;
    public nuint dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
{
    public long PerProcessUserTimeLimit;
    public long PerJobUserTimeLimit;
    public uint LimitFlags;
    public nuint MinimumWorkingSetSize;
    public nuint MaximumWorkingSetSize;
    public uint ActiveProcessLimit;
    public nuint Affinity;
    public uint PriorityClass;
    public uint SchedulingClass;
}

[StructLayout(LayoutKind.Sequential)]
public struct IO_COUNTERS
{
    public ulong ReadOperationCount;
    public ulong WriteOperationCount;
    public ulong OtherOperationCount;
    public ulong ReadTransferCount;
    public ulong WriteTransferCount;
    public ulong OtherTransferCount;
}

[StructLayout(LayoutKind.Sequential)]
public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
{
    public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
    public IO_COUNTERS IoInfo;
    public nuint ProcessMemoryLimit;
    public nuint JobMemoryLimit;
    public nuint PeakProcessMemoryUsed;
    public nuint PeakJobMemoryUsed;
}

[StructLayout(LayoutKind.Sequential)]
public struct LUID
{
    public uint LowPart;
    public int HighPart;
}

[StructLayout(LayoutKind.Sequential)]
public struct LUID_AND_ATTRIBUTES
{
    public LUID Luid;
    public uint Attributes;
}

[StructLayout(LayoutKind.Sequential)]
public struct TOKEN_PRIVILEGES
{
    public uint PrivilegeCount;
    public LUID_AND_ATTRIBUTES Privileges;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct STARTUPINFOW
{
    public uint cb;
    public IntPtr lpReserved;
    public IntPtr lpDesktop;
    public IntPtr lpTitle;
    public uint dwX;
    public uint dwY;
    public uint dwXSize;
    public uint dwYSize;
    public uint dwXCountChars;
    public uint dwYCountChars;
    public uint dwFillAttribute;
    public uint dwFlags;
    public ushort wShowWindow;
    public ushort cbReserved2;
    public IntPtr lpReserved2;
    public IntPtr hStdInput;
    public IntPtr hStdOutput;
    public IntPtr hStdError;
}

// x64 ABI: 112 bytes (104-byte STARTUPINFOW + 8-byte lpAttributeList)
[StructLayout(LayoutKind.Sequential)]
public struct STARTUPINFOEXW
{
    public STARTUPINFOW StartupInfo;
    public IntPtr lpAttributeList;
}

[StructLayout(LayoutKind.Sequential)]
public struct PROCESS_INFORMATION
{
    public IntPtr hProcess;
    public IntPtr hThread;
    public uint dwProcessId;
    public uint dwThreadId;
}

[StructLayout(LayoutKind.Sequential)]
public struct STORAGE_PROPERTY_QUERY
{
    public uint PropertyId;
    public uint QueryType;
    public uint AdditionalParameters;
}

// x64 ABI: 24 bytes (DiskNumber @ 0, 4B alignment pad @ 4, StartingOffset @ 8, ExtentLength @ 16)
[StructLayout(LayoutKind.Sequential)]
public struct DISK_EXTENT
{
    public uint DiskNumber;
    public long StartingOffset;
    public long ExtentLength;
}

// x64 ABI: 32 bytes (NumberOfDiskExtents @ 0, 4B alignment pad @ 4, Extents[0] @ 8)
[StructLayout(LayoutKind.Sequential)]
public struct VOLUME_DISK_EXTENTS
{
    public uint NumberOfDiskExtents;
    public DISK_EXTENT Extents;
}

// x64 ABI: 16 bytes
[StructLayout(LayoutKind.Sequential)]
public struct STORAGE_TEMPERATURE_INFO
{
    public ushort Index;
    public short Temperature;
    public short OverThreshold;
    public short UnderThreshold;
    public byte OverThresholdChangable;
    public byte UnderThresholdChangable;
    public byte EventGenerated;
    public byte Reserved0;
    public uint Reserved1;
}

// x64 ABI: 24-byte header + 16-byte STORAGE_TEMPERATURE_INFO[0] = 40 bytes total
[StructLayout(LayoutKind.Sequential)]
public struct STORAGE_TEMPERATURE_DATA_DESCRIPTOR
{
    public uint Version;
    public uint Size;
    public short CriticalTemperature;
    public short WarningTemperature;
    public ushort InfoCount;
    public byte Reserved0_0;
    public byte Reserved0_1;
    public uint Reserved1_0;
    public uint Reserved1_1;
    public STORAGE_TEMPERATURE_INFO TemperatureInfo;
}

// x64 ABI: 48 bytes
[StructLayout(LayoutKind.Sequential)]
public struct MEMORY_BASIC_INFORMATION
{
    public IntPtr BaseAddress;
    public IntPtr AllocationBase;
    public uint AllocationProtect;
    public ushort PartitionId;
    public nuint RegionSize;
    public uint State;
    public uint Protect;
    public uint Type;
}

// HWiNFO Shared Memory v2 (Pack = 1 strictly required: poll_time @ 0x0C, total = 44 bytes)
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct HWiNFO_SENSORS_SHARED_MEM2
{
    public uint dwSignature;
    public uint dwVersion;
    public uint dwRevision;
    public long poll_time;
    public uint dwOffsetOfSensorSection;
    public uint dwSizeOfSensorElement;
    public uint dwNumSensorElements;
    public uint dwOffsetOfReadingSection;
    public uint dwSizeOfReadingElement;
    public uint dwNumReadingElements;
}

// HWiNFO Sensor Element (Pack = 1, total = 264 bytes)
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct HWiNFO_SENSORS_SENSOR_ELEMENT
{
    public uint dwSensorID;
    public uint dwSensorInst;
    public fixed byte szSensorNameOrig[128];
    public fixed byte szSensorNameUser[128];
}

// HWiNFO Reading Element (Pack = 1 strictly required: Value @ 0x11C, total = 316 bytes)
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct HWiNFO_SENSORS_READING_ELEMENT
{
    public uint tReading;
    public uint dwSensorIndex;
    public uint dwReadingID;
    public fixed byte szLabelOrig[128];
    public fixed byte szLabelUser[128];
    public fixed byte szUnit[16];
    public double Value;
    public double ValueMin;
    public double ValueMax;
    public double ValueAvg;
}

// MSI Afterburner MAHMSharedMemory v2 Header (Pack = 1, total = 32 bytes)
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct MAHM_SHARED_MEMORY_HEADER
{
    public uint dwSignature;
    public uint dwVersion;
    public uint dwHeaderSize;
    public uint dwNumEntries;
    public uint dwEntrySize;
    public int time;
    public uint dwNumGpuEntries;
    public uint dwGpuEntrySize;
}

// MSI Afterburner MAHMSharedMemory v2 Entry (Pack = 1, total = 1324 bytes)
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct MAHM_SHARED_MEMORY_ENTRY
{
    public fixed byte szSrcName[260];
    public fixed byte szSrcUnits[260];
    public fixed byte szLocalizedSrcName[260];
    public fixed byte szLocalizedSrcUnits[260];
    public fixed byte szRecommendedFormat[260];
    public float data;
    public float minLimit;
    public float maxLimit;
    public uint dwFlags;
    public uint dwGpu;
    public uint dwSrcId;
}

[StructLayout(LayoutKind.Sequential)]
public struct MEMORY_PRIORITY_INFORMATION
{
    public uint MemoryPriority;
}

[StructLayout(LayoutKind.Sequential)]
public struct PROCESS_MEMORY_COUNTERS_EX2
{
    public uint cb;
    public uint PageFaultCount;
    public nuint PeakWorkingSetSize;
    public nuint WorkingSetSize;
    public nuint QuotaPeakPagedPoolUsage;
    public nuint QuotaPagedPoolUsage;
    public nuint QuotaPeakNonPagedPoolUsage;
    public nuint QuotaNonPagedPoolUsage;
    public nuint PagefileUsage;
    public nuint PeakPagefileUsage;
    public nuint PrivateUsage;
    public nuint PrivateWorkingSetSize;
    public ulong SharedCommitUsage;
}

[StructLayout(LayoutKind.Sequential)]
public struct MSG
{
    public IntPtr hwnd;
    public uint message;
    public IntPtr wParam;
    public IntPtr lParam;
    public uint time;
    public POINT pt;
}

[StructLayout(LayoutKind.Sequential)]
public struct SID_AND_ATTRIBUTES
{
    public IntPtr Sid;
    public uint Attributes;
}

[StructLayout(LayoutKind.Sequential)]
public struct TOKEN_MANDATORY_LABEL
{
    public SID_AND_ATTRIBUTES Label;
}

[StructLayout(LayoutKind.Sequential)]
public struct TOKEN_USER
{
    public SID_AND_ATTRIBUTES User;
}

// Official WDK d3dkmthk.h x64 ABI structs
[StructLayout(LayoutKind.Sequential)]
public struct D3DKMT_OPENADAPTERFROMLUID { public LUID AdapterLuid; public uint hAdapter; }

[StructLayout(LayoutKind.Sequential)]
public struct D3DKMT_CLOSEADAPTER { public uint hAdapter; }

// x64 ABI: 24 bytes (hAdapter @ 0, Type @ 4, pPrivateDriverData @ 8, PrivateDriverDataSize @ 16)
[StructLayout(LayoutKind.Sequential)]
public struct D3DKMT_QUERYADAPTERINFO
{
    public uint hAdapter, Type;
    public IntPtr pPrivateDriverData;
    public uint PrivateDriverDataSize;
}

// Official WDK D3DKMT_ADAPTERADDRESS: exact 12 bytes
[StructLayout(LayoutKind.Sequential)]
public struct D3DKMT_ADAPTERADDRESS { public uint BusNumber, DeviceNumber, FunctionNumber; }

[StructLayout(LayoutKind.Sequential)]
public struct D3DKMT_ADAPTERTYPE { public uint Value; }

// Official winsvc.h x64 ABI structs
[StructLayout(LayoutKind.Sequential)]
public struct QUERY_SERVICE_CONFIGW
{
    public uint dwServiceType, dwStartType, dwErrorControl;
    public IntPtr lpBinaryPathName, lpLoadOrderGroup;
    public uint dwTagId;
    public IntPtr lpDependencies, lpServiceStartName, lpDisplayName;
}

[StructLayout(LayoutKind.Sequential)]
public struct SERVICE_DESCRIPTIONW { public IntPtr lpDescription; }

[StructLayout(LayoutKind.Sequential)]
public struct SERVICE_DELAYED_AUTO_START_INFO { public int fDelayedAutostart; }

[StructLayout(LayoutKind.Sequential)]
public struct ENUM_SERVICE_STATUSW
{
    public IntPtr lpServiceName, lpDisplayName;
    public SERVICE_STATUS ServiceStatus;
}
