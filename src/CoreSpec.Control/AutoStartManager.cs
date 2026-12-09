using Microsoft.Win32;

namespace CoreSpec.Control;

public sealed record AutoStartStatus(bool Enabled, string? RegisteredCommand, string CurrentExecutablePath, bool PathMatches);

/// <summary>
/// Manages optional Windows login autostart under HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// Default OFF per delivery.md. Always reads back actual registry state and uses Environment.ProcessPath.
/// </summary>
public sealed class AutoStartManager
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly string _valueName;

    public AutoStartManager(string valueName = "CoreSpec")
    {
        _valueName = valueName;
    }

    public AutoStartStatus GetStatus(string? overrideExePath = null)
    {
        string exePath = overrideExePath ?? Environment.ProcessPath ?? "";
        string expectedCmd = BuildCommand(exePath);

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunSubKey, writable: false);
            string? val = key?.GetValue(_valueName) as string;
            bool exists = !string.IsNullOrWhiteSpace(val);
            bool matches = exists && string.Equals(val!.Trim(), expectedCmd, StringComparison.OrdinalIgnoreCase);
            return new AutoStartStatus(exists, val, exePath, matches);
        }
        catch
        {
            return new AutoStartStatus(false, null, exePath, false);
        }
    }

    public ControlActionResult SetEnabled(bool enable, string? overrideExePath = null)
    {
        string exePath = overrideExePath ?? Environment.ProcessPath ?? "";
        if (enable && string.IsNullOrWhiteSpace(exePath))
        {
            return ControlActionResult.Fail("INVALID_EXE_PATH", 0, "无法解析当前可执行文件路径。");
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunSubKey, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunSubKey, writable: true);

            if (key == null)
                return ControlActionResult.Fail("REGISTRY_OPEN_FAILED", 0, "无法打开当前用户自启注册表项。");

            if (enable)
            {
                string cmd = BuildCommand(exePath);
                key.SetValue(_valueName, cmd, RegistryValueKind.String);
                var verify = GetStatus(exePath);
                if (!verify.Enabled || !verify.PathMatches)
                {
                    return ControlActionResult.Fail("READBACK_MISMATCH", 0, "写入登录自启后回读不一致。", verify);
                }
                return ControlActionResult.Success("已开启开机登录时静默启动（进托盘）。", verify);
            }
            else
            {
                if (key.GetValue(_valueName) != null)
                {
                    key.DeleteValue(_valueName, throwOnMissingValue: false);
                }
                var verify = GetStatus(exePath);
                if (verify.Enabled)
                {
                    return ControlActionResult.Fail("READBACK_STILL_EXISTS", 0, "关闭自启后注册表项仍存在。", verify);
                }
                return ControlActionResult.Success("已关闭开机登录时启动并清理注册表项。", verify);
            }
        }
        catch (UnauthorizedAccessException)
        {
            return ControlActionResult.Fail("ACCESS_DENIED", 5, "无权写入当前用户登录自启注册表项。");
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("REGISTRY_ERROR", 0, $"更新开机自启失败：{ex.Message}");
        }
    }

    public static string BuildCommand(string exePath) => $"\"{exePath}\" --minimized";
}
