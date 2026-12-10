using Microsoft.Win32;

namespace CoreSpec.Control;

/// <summary>
/// Full-scope Windows Startup items reader & reversible toggler using native 12-byte StartupApproved binary flags.
/// Never deletes original Run keys or shortcut files.
/// </summary>
public sealed class StartupManager
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolderPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    public IReadOnlyList<StartupItemEntry> ListAll()
    {
        var list = new List<StartupItemEntry>();

        ReadRegScope(Registry.CurrentUser, RunPath, ApprovedRunPath, "HKCU_RUN", "当前用户注册表", false, list);
        ReadRegScope(Registry.LocalMachine, RunPath, ApprovedRunPath, "HKLM_RUN", "所有用户注册表", true, list);
        ReadRegScope(Registry.LocalMachine, Run32Path, ApprovedRun32Path, "HKLM_RUN32", "32 位兼容注册表", true, list);

        ReadFolderScope(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Registry.CurrentUser, ApprovedFolderPath, "USER_STARTUP", "当前用户启动文件夹", false, list);

        ReadFolderScope(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Registry.LocalMachine, ApprovedFolderPath, "COMMON_STARTUP", "公共启动文件夹", true, list);

        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    public ControlActionResult SetItemEnabled(string scope, string name, bool enable)
    {
        if (string.IsNullOrWhiteSpace(name))
            return ControlActionResult.Fail("INVALID_NAME", 0, "启动项名称为空。");

        (RegistryKey root, string approvedSubKey, bool isMachine, string scopeDisplay) = scope switch
        {
            "HKCU_RUN" => (Registry.CurrentUser, ApprovedRunPath, false, "当前用户注册表"),
            "HKLM_RUN" => (Registry.LocalMachine, ApprovedRunPath, true, "所有用户注册表"),
            "HKLM_RUN32" => (Registry.LocalMachine, ApprovedRun32Path, true, "32 位兼容注册表"),
            "USER_STARTUP" => (Registry.CurrentUser, ApprovedFolderPath, false, "当前用户启动文件夹"),
            "COMMON_STARTUP" => (Registry.LocalMachine, ApprovedFolderPath, true, "公共启动文件夹"),
            _ => (Registry.CurrentUser, "", false, "")
        };

        if (string.IsNullOrEmpty(approvedSubKey))
            return ControlActionResult.Fail("INVALID_SCOPE", 0, $"未知的启动项作用域：{scope}");

        try
        {
            using var key = root.OpenSubKey(approvedSubKey, writable: true)
                ?? root.CreateSubKey(approvedSubKey, writable: true);
            if (key == null)
                return ControlActionResult.Fail(isMachine ? "ELEVATION_REQUIRED" : "REGISTRY_ERROR", 5,
                    isMachine ? "修改系统级启动项需要管理员权限。" : "无法写入启动项状态表。");

            byte[] payload = BuildStartupApprovedBytes(enable);
            key.SetValue(name, payload, RegistryValueKind.Binary);

            // Readback check
            var readback = key.GetValue(name) as byte[];
            bool actualEnabled = ParseStartupApprovedEnabled(readback);
            if (actualEnabled != enable)
            {
                return ControlActionResult.Fail("READBACK_MISMATCH", 0, $"启动项 {name} 写入后回读状态不匹配。");
            }

            return ControlActionResult.Success(
                enable ? $"已启用启动项「{name}」（系统标准启动项开关）。" : $"已禁用启动项「{name}」（可随时无损恢复）。",
                new { scope, name, enabled = actualEnabled });
        }
        catch (UnauthorizedAccessException)
        {
            return ControlActionResult.Fail("ELEVATION_REQUIRED", 5, $"权限不足：修改{scopeDisplay}下的「{name}」需要以管理员身份运行。");
        }
        catch (System.Security.SecurityException)
        {
            return ControlActionResult.Fail("ELEVATION_REQUIRED", 5, $"权限不足：修改{scopeDisplay}下的「{name}」需要以管理员身份运行。");
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("REGISTRY_ERROR", 0, $"更新启动项失败：{ex.Message}");
        }
    }

    public static byte[] BuildStartupApprovedBytes(bool enable)
    {
        byte[] buf = new byte[12];
        if (enable)
        {
            buf[0] = 0x02;
        }
        else
        {
            buf[0] = 0x03;
            long ft = DateTime.UtcNow.ToFileTimeUtc();
            BitConverter.TryWriteBytes(buf.AsSpan(4, 8), ft);
        }
        return buf;
    }

    public static bool ParseStartupApprovedEnabled(byte[]? raw)
    {
        if (raw == null || raw.Length < 4) return true;
        // Windows convention: even first byte (0x02, 0x06) = Enabled; odd first byte (0x03, 0x01, 0x07) = Disabled
        return (raw[0] & 0x01) == 0;
    }

    private static void ReadRegScope(
        RegistryKey root,
        string runSubKey,
        string approvedSubKey,
        string scope,
        string scopeLabel,
        bool requiresElevation,
        List<StartupItemEntry> output)
    {
        try
        {
            using var runKey = root.OpenSubKey(runSubKey, writable: false);
            if (runKey == null) return;
            using var approvedKey = root.OpenSubKey(approvedSubKey, writable: false);

            foreach (string valueName in runKey.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(valueName)) continue;
                string cmd = runKey.GetValue(valueName)?.ToString() ?? "";
                var approvedRaw = approvedKey?.GetValue(valueName) as byte[];
                bool enabled = ParseStartupApprovedEnabled(approvedRaw);

                output.Add(new StartupItemEntry(
                    Id: $"{scope}:{valueName}",
                    Name: valueName,
                    Command: cmd,
                    Scope: scope,
                    ScopeLabel: scopeLabel,
                    Enabled: enabled,
                    RequiresElevation: requiresElevation));
            }
        }
        catch
        {
        }
    }

    private static void ReadFolderScope(
        string folderPath,
        RegistryKey approvedRoot,
        string approvedSubKey,
        string scope,
        string scopeLabel,
        bool requiresElevation,
        List<StartupItemEntry> output)
    {
        try
        {
            if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) return;
            using var approvedKey = approvedRoot.OpenSubKey(approvedSubKey, writable: false);

            foreach (string file in Directory.EnumerateFiles(folderPath))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var approvedRaw = approvedKey?.GetValue(fileName) as byte[];
                bool enabled = ParseStartupApprovedEnabled(approvedRaw);

                output.Add(new StartupItemEntry(
                    Id: $"{scope}:{fileName}",
                    Name: fileName,
                    Command: file,
                    Scope: scope,
                    ScopeLabel: scopeLabel,
                    Enabled: enabled,
                    RequiresElevation: requiresElevation));
            }
        }
        catch
        {
        }
    }
}
