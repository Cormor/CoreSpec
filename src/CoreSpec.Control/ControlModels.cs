using System.Text.Json.Serialization;
using CoreSpec.Telemetry;

namespace CoreSpec.Control;

public sealed record ControlActionResult(
    bool Ok,
    string ErrorCode,
    int Win32Error,
    string Message,
    object? Data = null)
{
    public static ControlActionResult Success(string message, object? data = null) =>
        new(true, "OK", 0, message, data);

    public static ControlActionResult Fail(string errorCode, int win32Error, string message, object? data = null) =>
        new(false, errorCode, win32Error, message, data);
}

public sealed record SuspendedLedgerEntry(
    uint Pid,
    [property: JsonConverter(typeof(Int64StringJsonConverter))] long CreateTime,
    string Name,
    string SuspendedAtIso);

public sealed record TreeKillNodeResult(
    uint Pid,
    string Name,
    bool Ok,
    string ErrorCode,
    string Message);

public sealed record StartupItemEntry(
    string Id,
    string Name,
    string Command,
    string Scope,         // "HKCU_RUN", "HKLM_RUN", "HKLM_RUN32", "USER_STARTUP", "COMMON_STARTUP"
    string ScopeLabel,
    bool Enabled,
    bool RequiresElevation,
    string? ExecutablePath = null,
    string FileDescription = "",
    string Publisher = "",
    bool? FileExists = null,
    string? DisabledAtUtc = null,
    string SignatureStatus = "无法验证",
    string SignatureTarget = "宿主 EXE",
    bool IsMicrosoftSigned = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconKey = null);

public sealed record WindowsServiceEntry(
    string Name,
    string DisplayName,
    string Status,        // "Running", "Stopped", "StartPending", "StopPending", "Paused"
    uint Pid,
    bool IsCritical,
    bool CanStop,
    string StartType = "未知",
    string Account = "",
    string Description = "",
    string ImagePath = "",
    string? ServiceDll = null,
    string SignatureStatus = "无法验证",
    string SignatureTarget = "宿主 EXE",
    bool IsMicrosoftSigned = false,
    int DependentCount = 0,
    [property: JsonConverter(typeof(Int64StringJsonConverter))] long CreateTime = 0,
    string ProcessName = "",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconKey = null);

public sealed class ColumnPref
{
    public string Id { get; set; } = "";
    public bool Visible { get; set; } = true;
    public int WidthPx { get; set; } = 96;
    public int Order { get; set; }
}

public sealed class TablePref
{
    public string SortBy { get; set; } = "";
    public bool SortDesc { get; set; } = true;
    public bool WidthsCustomized { get; set; } = false;
    public List<ColumnPref> Columns { get; set; } = new();
}

public sealed class WorkspaceState
{
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public int? WindowWidth { get; set; }
    public int? WindowHeight { get; set; }
    public string WindowState { get; set; } = "normal";          // "normal" | "maximized"
    public string ActiveView { get; set; } = "overview";         // "overview" | "hardware" | "network" | "startup" | "settings" | "about"
    public string GovernanceSubTab { get; set; } = "overview";
    public string HardwareSubTab { get; set; } = "all";          // "all" | "cpu" | "memory" | "gpu" | "disk"
    public string DiskViewMode { get; set; } = "physical";       // "physical" | "logical"
    public bool? RailCollapsed { get; set; }
    public string ClusterFilter { get; set; } = "all";           // "all" | "P" | "E"
    public int? CoreFilterIndex { get; set; }
    public double? CameraYaw { get; set; }
    public double? CameraPitch { get; set; }
    public double? CameraZoom { get; set; }
    public string TimelineMetric { get; set; } = "cpu";          // "cpu" | "mem" | "disk" | "net"
    public string ProcessCategory { get; set; } = "all";
    public string ProcessSearch { get; set; } = "";
    public string NetDomain { get; set; } = "ALL";
    public string NetSearch { get; set; } = "";
    public string ServiceSearch { get; set; } = "";
    public bool AboutTechExpanded { get; set; } = false;
    public string DrawerTab { get; set; } = "overview";
    public string FlyoutSortBy { get; set; } = "cpu";
    public bool FlyoutPinned { get; set; } = false;
    public int? FlyoutX { get; set; }
    public int? FlyoutY { get; set; }
}

public sealed class AppSettings
{
    public string Palette { get; set; } = "telemetry";         // "telemetry" | "gold"
    public string Theme { get; set; } = "dark";                // "dark" | "light"
    public string A11y { get; set; } = "standard";             // "standard" | "color-vision"
    public bool ReducedMotion { get; set; } = false;
    public string TrayStyle { get; set; } = "bars";            // "bars" | "rings" | "matrix" | "digits"
    public int L2IdleDisposeSec { get; set; } = 20;            // 0 = immediate, 10, 20, -1 = never
    public bool HardwareGpuAccel { get; set; } = false;        // Default OFF to protect background GPU workloads
    public bool PreferEfficiencyCores { get; set; } = true;    // Default ON on hybrid CPUs to stay off P-cores
    public bool MinimizeToTrayOnClose { get; set; } = true;

    // v1.1 / v1.2 extensions (100% backward compatible with legacy settings.json)
    public int TablePrefsVersion { get; set; } = 2;
    public Dictionary<string, TablePref> TablePrefs { get; set; } = new(StringComparer.Ordinal);
    public string NetTraceMode { get; set; } = "tier1_only";   // "tier1_only" | "always_on"
    public bool TrayFollowUp { get; set; } = true;
    public string NetRateUnit { get; set; } = "bytes";         // "bytes" | "bits"
    public int SampleIntervalMs { get; set; } = 1000;          // [100, 5000]
    public string OverviewHeaderMode { get; set; } = "auto";   // "auto" | "standard" | "compact" | "collapsed"
    public int OverviewHeaderHeightPx { get; set; } = 248;     // clamped [148, 360]
    public string ThemeFollowMode { get; set; } = "manual";    // "system" | "manual"
    public bool AutoElevateOnManualLaunch { get; set; } = false;
    public WorkspaceState Workspace { get; set; } = new();
}
