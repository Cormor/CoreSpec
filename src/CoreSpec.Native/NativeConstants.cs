namespace CoreSpec.Native;

public static class NativeConstants
{
    public const int ProcessMemoryPriority = 0;
    public const int ProcessIoPriority = 33;
    public const uint PROCESS_SET_QUOTA = 0x0100u;
    public const uint PROCESS_SET_LIMITED_INFORMATION = 0x2000u;
    public const uint ACCESS_SCHEME = 16u;
    public const int TokenUser = 1;
    public const int TokenPrivileges = 3;
    public const int TokenType = 8;
    public const int TokenSessionId = 12;
    public const int TokenHasRestrictions = 21;
    public const int TokenIntegrityLevel = 25;
    public const uint SECURITY_MANDATORY_MEDIUM_RID = 0x2000u;
    public const uint SECURITY_MANDATORY_HIGH_RID = 0x3000u;
    public const uint DISABLE_MAX_PRIVILEGE = 0x1u;
    public const uint SE_GROUP_INTEGRITY = 0x00000020u;
    public const int WinBuiltinAdministratorsSid = 26;
    public const int WinMediumLabelSid = 67;
    public const uint HANDLE_FLAG_INHERIT = 0x00000001u;
    public const uint CREATE_SUSPENDED = 0x00000004u;
    public const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000u;
    public const uint STARTF_USESTDHANDLES = 0x00000100u;
    public static readonly IntPtr PROC_THREAD_ATTRIBUTE_HANDLE_LIST = new(0x00020002);
    public const uint WM_QUIT = 0x0012u;
    public const uint PM_NOREMOVE = 0;
    public const uint CREATE_NO_WINDOW = 0x08000000;

    public const int STATUS_SUCCESS = 0;
    public const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
    public const int STATUS_INVALID_PARAMETER = unchecked((int)0xC000000D);
    public const int STATUS_ACCESS_DENIED = unchecked((int)0xC0000022);
    public const int STATUS_BUFFER_OVERFLOW = unchecked((int)0x80000005);
    public const int STATUS_BUFFER_TOO_SMALL = unchecked((int)0xC0000023);
    public const int STATUS_PRIVILEGE_NOT_HELD = unchecked((int)0xC0000061);
    public const int STATUS_NOT_SUPPORTED = unchecked((int)0xC00000BB);

    public const int SystemPerformanceInformation = 2;
    public const int SystemProcessInformation = 5;
    public const int SystemProcessorPerformanceInformation = 8;

    public const int ProcessCommandLineInformation = 60;
    public const int ProcessPowerThrottling = 4;
    public const int ProcessProtectionLevelInfo = 7;
    public const uint PROTECTION_LEVEL_NONE = 0xfffffffe;
    public const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    public const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    public const int ProcessorInformation = 11;

    public const uint PROCESS_TERMINATE = 0x0001;
    public const uint PROCESS_SUSPEND_RESUME = 0x0800;
    public const uint PROCESS_SET_INFORMATION = 0x0200;
    public const uint PROCESS_QUERY_INFORMATION = 0x0400;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint SYNCHRONIZE = 0x00100000;

    public const uint IDLE_PRIORITY_CLASS = 0x00000040;
    public const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;
    public const uint NORMAL_PRIORITY_CLASS = 0x00000020;
    public const uint ABOVE_NORMAL_PRIORITY_CLASS = 0x00008000;
    public const uint HIGH_PRIORITY_CLASS = 0x00000080;
    public const uint REALTIME_PRIORITY_CLASS = 0x00000100;

    public const int ERROR_INVALID_FUNCTION = 1;
    public const int ERROR_ACCESS_DENIED = 5;
    public const int ERROR_NOT_SUPPORTED = 50;
    public const int ERROR_INVALID_PARAMETER = 87;
    public const int ERROR_INSUFFICIENT_BUFFER = 122;
    public const int ERROR_MORE_DATA = 234;
    public const int ERROR_NO_TOKEN = 1008;

    public const int JobObjectExtendedLimitInformation = 9;
    public const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000u;

    public const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;
    public const uint LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR = 0x00000100;
    public const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x00000800;

    // Storage IOCTLs & File Mapping
    public const uint GENERIC_READ = 0x80000000u;
    public const uint FILE_SHARE_READ = 0x00000001u;
    public const uint FILE_SHARE_WRITE = 0x00000002u;
    public const uint OPEN_EXISTING = 3u;
    public const uint FILE_ATTRIBUTE_NORMAL = 0x00000080u;
    public const uint FILE_MAP_READ = 0x0004u;

    public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000u;
    public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400u;
    public const uint PropertyStandardQuery = 0u;
    public const uint StorageAdapterTemperatureProperty = 51u;
    public const uint StorageDeviceTemperatureProperty = 52u;

    public const int AF_INET = 2;
    public const int AF_INET6 = 23;
    public const int TCP_TABLE_OWNER_PID_ALL = 5;
    public const int UDP_TABLE_OWNER_PID = 1;

    public const uint IF_TYPE_SOFTWARE_LOOPBACK = 24;
    public const uint IF_OPER_STATUS_UP = 1;

    // PDH
    public const uint PDH_FMT_DOUBLE = 0x00000200;
    public const uint PDH_FMT_NOCAP100 = 0x00008000;
    public const uint PDH_MORE_DATA = 0x800007D2;
    public const uint PDH_CSTATUS_VALID_DATA = 0x00000000;
    public const uint PDH_CSTATUS_NEW_DATA = 0x00000001;
    // PdhMsg.h: an absent instance is not the same as an invalid reading.
    public const uint PDH_CSTATUS_NO_INSTANCE = 0x800007D1;
    public const uint PDH_CALC_NEGATIVE_DENOMINATOR = 0x800007D6;
    public const uint PDH_CALC_NEGATIVE_TIMEBASE = 0x800007D7;
    public const uint PDH_CALC_NEGATIVE_VALUE = 0x800007D8;
    public const uint PDH_CSTATUS_INVALID_DATA = 0xC0000BBA;

    // SCM
    public const uint SC_MANAGER_ENUMERATE_SERVICE = 0x0004;
    public const uint SC_MANAGER_CONNECT = 0x0001;
    public const uint SERVICE_WIN32 = 0x00000030;
    public const uint SERVICE_STATE_ALL = 0x00000003;
    public const uint SERVICE_ACTIVE = 0x00000001;
    public const uint SC_ENUM_PROCESS_INFO = 0;
    public const uint SERVICE_QUERY_STATUS = 0x0004;
    public const uint SERVICE_QUERY_CONFIG = 0x0001;
    public const uint SERVICE_ENUMERATE_DEPENDENTS = 0x0008;
    public const uint SERVICE_START = 0x0010;
    public const uint SERVICE_STOP = 0x0020;
    public const uint SERVICE_CONTROL_STOP = 0x00000001;
    public const uint SERVICE_CONFIG_DESCRIPTION = 1;
    public const uint SERVICE_CONFIG_DELAYED_AUTO_START_INFO = 3;
    public const uint SERVICE_BOOT_START = 0;
    public const uint SERVICE_SYSTEM_START = 1;
    public const uint SERVICE_AUTO_START = 2;
    public const uint SERVICE_DEMAND_START = 3;
    public const uint SERVICE_DISABLED = 4;

    // Win32 UI / Hooks / Flyout
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int SW_SHOWNOACTIVATE = 4;
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int MA_NOACTIVATE = 3;
    public const int WM_DISPLAYCHANGE = 0x007E;
    public const int WM_SETTINGCHANGE = 0x001A;
    public const int WM_APP = 0x8000;
    public const int WM_LBUTTONDOWN = 0x0201;
    public const int WM_RBUTTONDOWN = 0x0204;
    public const int WM_MBUTTONDOWN = 0x0207;
    public const int WM_NCLBUTTONDOWN = 0x00A1;
    public const int WH_MOUSE_LL = 14;
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    public const int SM_CXSMICON = 49;
    public const uint PW_RENDERFULLCONTENT = 0x00000002;
    public const uint GR_GDIOBJECTS = 0;
    public const uint GR_USEROBJECTS = 1;

    // Cross-IL security & handoff
    public const uint LABEL_SECURITY_INFORMATION = 0x00000010u;
    public const int SE_KERNEL_OBJECT = 6;
    public const uint SDDL_REVISION_1 = 1u;
    public const uint WAIT_OBJECT_0 = 0u;
    public const uint WAIT_TIMEOUT = 0x00000102u;

    // Multi-monitor DPI & positioning
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const int WM_DPICHANGED = 0x02E0;
    public const uint SWP_NOSIZE = 0x0001u;
    public const uint SWP_NOMOVE = 0x0002u;
    public const uint SWP_NOZORDER = 0x0004u;
    public const uint SWP_NOACTIVATE = 0x0010u;
    public const int MDT_EFFECTIVE_DPI = 0;
    public const int SM_SWAPBUTTON = 23;
    public const int VK_LBUTTON = 0x01;
    public const int VK_RBUTTON = 0x02;

    // Privileges, Tokens, UIPI & Shell COM
    public const uint TOKEN_ASSIGN_PRIMARY = 0x0001u;
    public const uint TOKEN_DUPLICATE = 0x0002u;
    public const uint TOKEN_IMPERSONATE = 0x0004u;
    public const uint TOKEN_QUERY = 0x0008u;
    public const uint TOKEN_ADJUST_PRIVILEGES = 0x0020u;
    public const uint TOKEN_ADJUST_DEFAULT = 0x0080u;
    public const uint TOKEN_ADJUST_SESSIONID = 0x0100u;
    public const uint MAXIMUM_ALLOWED = 0x02000000u;

    public const int TokenElevationType = 18;
    public const int TokenElevationTypeDefault = 1;
    public const int TokenElevationTypeFull = 2;
    public const int TokenElevationTypeLimited = 3;

    public const uint SE_PRIVILEGE_ENABLED = 0x00000002u;
    public const int ERROR_NOT_ALL_ASSIGNED = 1300;
    public const int SecurityIdentification = 1;
    public const int SecurityImpersonation = 2;
    public const int TokenPrimary = 1;
    public const int TokenImpersonation = 2;

    public const uint LOGON_WITH_PROFILE = 0x00000001u;
    public const uint STARTF_USESHOWWINDOW = 0x00000001u;
    public const ushort SW_SHOWNORMAL = 1;

    public const uint MSGFLT_ALLOW = 1u;
    public const uint ASFW_ANY = 0xFFFFFFFFu;
    public const uint COINIT_APARTMENTTHREADED = 0x2u;

    public const uint IF_TYPE_TUNNEL = 131;
}
