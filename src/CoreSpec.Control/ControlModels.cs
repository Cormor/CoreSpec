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
    long CreateTime,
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
    bool RequiresElevation);

public sealed record WindowsServiceEntry(
    string Name,
    string DisplayName,
    string Status,        // "Running", "Stopped", "StartPending", "StopPending", "Paused"
    uint Pid,
    bool IsCritical,
    bool CanStop);

public sealed class AppSettings
{
    public string Palette { get; set; } = "telemetry";         // "telemetry" | "gold"
    public string Theme { get; set; } = "dark";                // "dark" | "light"
    public string A11y { get; set; } = "standard";             // "standard" | "color-vision"
    public bool ReducedMotion { get; set; } = false;
    public string TrayStyle { get; set; } = "bars";            // "bars" | "rings" | "matrix" | "digits"
    public int L2IdleDisposeSec { get; set; } = 20;            // 0 = immediate, 10, 20, -1 = never
    public bool HardwareGpuAccel { get; set; } = false;        // Default OFF to protect background GPU workloads
    public bool MinimizeToTrayOnClose { get; set; } = true;
}
