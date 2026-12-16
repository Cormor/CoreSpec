using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace CoreSpec.Control;

public sealed record AutoStartStatusDto(
    string Mode,
    bool Enabled,
    bool PathMatches,
    bool RegisteredFileExists,
    string RegisteredDirHint,
    bool HasConflict,
    string CurrentExecutablePath,
    bool IsInUserWritableDir,
    bool IsVolatileTempLocation,
    bool ElevatedSupported);

public sealed record AutoStartStatus(
    bool Enabled,
    string? RegisteredCommand,
    string CurrentExecutablePath,
    bool PathMatches,
    string Mode = "off",
    bool RegisteredFileExists = true,
    string RegisteredDirHint = "",
    bool HasConflict = false,
    bool IsInUserWritableDir = false,
    bool IsVolatileTempLocation = false,
    bool ElevatedSupported = false)
{
    public AutoStartStatusDto ToClientDto() => new(
        Mode: Mode,
        Enabled: Enabled,
        PathMatches: PathMatches,
        RegisteredFileExists: RegisteredFileExists,
        RegisteredDirHint: RegisteredDirHint,
        HasConflict: HasConflict,
        CurrentExecutablePath: CurrentExecutablePath,
        IsInUserWritableDir: IsInUserWritableDir,
        IsVolatileTempLocation: IsVolatileTempLocation,
        ElevatedSupported: ElevatedSupported);
}

public interface IStandardAutoStartStore
{
    (bool Exists, string? Command) Read();
    ControlActionResult Write(string command);
    ControlActionResult Delete();
}

public interface IElevatedTaskOpRunner
{
    ControlActionResult Install(string userSid, string exePath);
    ControlActionResult Remove(string userSid);
}

public sealed class RegistryStandardAutoStartStore : IStandardAutoStartStore
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly string _valueName;

    public RegistryStandardAutoStartStore(string valueName = "CoreSpec")
    {
        _valueName = string.IsNullOrWhiteSpace(valueName) ? "CoreSpec" : valueName;
    }

    public (bool Exists, string? Command) Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunSubKey, writable: false);
            string? val = key?.GetValue(_valueName) as string;
            bool exists = !string.IsNullOrWhiteSpace(val);
            return (exists, val);
        }
        catch
        {
            return (false, null);
        }
    }

    public ControlActionResult Write(string command)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunSubKey, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunSubKey, writable: true);
            if (key == null)
                return ControlActionResult.Fail("REGISTRY_OPEN_FAILED", 0, "无法打开当前用户自启设置项。");

            key.SetValue(_valueName, command, RegistryValueKind.String);
            return ControlActionResult.Success("已更新当前用户开机自启设置。");
        }
        catch (UnauthorizedAccessException)
        {
            return ControlActionResult.Fail("ACCESS_DENIED", 5, "无权更新当前用户开机自启设置。");
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("REGISTRY_ERROR", 0, $"更新开机自启失败：{ex.Message}");
        }
    }

    public ControlActionResult Delete()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunSubKey, writable: true);
            if (key != null && key.GetValue(_valueName) != null)
            {
                key.DeleteValue(_valueName, throwOnMissingValue: false);
            }
            return ControlActionResult.Success("已清除标准权限开机自启设置。");
        }
        catch (UnauthorizedAccessException)
        {
            return ControlActionResult.Fail("ACCESS_DENIED", 5, "无权清理当前用户开机自启设置。");
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("REGISTRY_ERROR", 0, $"清理开机自启失败：{ex.Message}");
        }
    }
}

public sealed class TaskOpProcessRunner : IElevatedTaskOpRunner
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly IElevatedTaskStore _inProcStore;
    private readonly Func<ElevationCapability> _capabilityProvider;
    private readonly Func<string?> _exePathProvider;

    public TaskOpProcessRunner(
        IElevatedTaskStore? inProcStore = null,
        Func<ElevationCapability>? capabilityProvider = null,
        Func<string?>? exePathProvider = null)
    {
        _inProcStore = inProcStore ?? new ComElevatedTaskStore();
        _capabilityProvider = capabilityProvider ?? TokenPrivilegeHelper.GetElevationCapability;
        _exePathProvider = exePathProvider ?? (() => Environment.ProcessPath);
    }

    public ControlActionResult Install(string userSid, string exePath) =>
        RunOp("install-elevated-autostart", userSid, exePath);

    public ControlActionResult Remove(string userSid) =>
        RunOp("remove-elevated-autostart", userSid, null);

    private ControlActionResult RunOp(string op, string userSid, string? exePath)
    {
        var cap = _capabilityProvider();
        if (cap == ElevationCapability.AlreadyElevated)
        {
            return op == "install-elevated-autostart"
                ? _inProcStore.Install(userSid, exePath ?? "")
                : _inProcStore.Remove(userSid);
        }

        if (cap == ElevationCapability.StandardUserCannotAutoElevate)
        {
            return ControlActionResult.Fail(
                "STANDARD_USER_NOT_SUPPORTED",
                0,
                "当前系统账户为标准账户，无法使用免确认管理员权限自启。请切换至标准权限自启或使用管理员账户。");
        }

        string? selfExe = _exePathProvider();
        if (string.IsNullOrWhiteSpace(selfExe) || !File.Exists(selfExe))
        {
            return ControlActionResult.Fail("INVALID_EXE_PATH", 0, "无法定位当前程序文件。");
        }

        string localDir = Path.GetFullPath(CoreSpecPaths.LocalAppDir);
        Directory.CreateDirectory(localDir);
        if (HandoffStateStore.HasReparsePointInPath(localDir))
        {
            return ControlActionResult.Fail("UNSAFE_PATH", 0, "本机临时目录存在不安全的符号链接，已取消操作。");
        }

        string token = Guid.NewGuid().ToString("N");
        string resultFile = Path.Combine(localDir, $"taskop-{token}.json");
        string args = $"--task-op={op} --expected-sid={userSid} --result-file=\"{resultFile}\"";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = selfExe,
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return ControlActionResult.Fail("ELEVATION_FAILED", 0, "未能启动系统授权子任务。");
            }

            if (!proc.WaitForExit(10_000))
            {
                return ControlActionResult.Fail("TASK_OP_TIMEOUT", 0, "等待自启配置任务完成超时。");
            }

            if (proc.ExitCode == TaskOpHandler.ExitCrossAccountUacUnsupported)
            {
                return ControlActionResult.Fail(
                    "CROSS_ACCOUNT_UAC_UNSUPPORTED",
                    0,
                    "您在权限确认框中切换了其他系统账户。免确认管理员自启仅支持为当前登录的管理员账户配置。");
            }

            if (proc.ExitCode == TaskOpHandler.ExitInvalidArgs)
            {
                return ControlActionResult.Fail("INVALID_ARGS", 0, "自启配置参数校验未通过。");
            }

            if (File.Exists(resultFile))
            {
                try
                {
                    string json = File.ReadAllText(resultFile);
                    var payload = JsonSerializer.Deserialize<TaskOpResultPayload>(json, JsonOpts);
                    if (payload != null)
                    {
                        return payload.Ok
                            ? ControlActionResult.Success(payload.Message)
                            : ControlActionResult.Fail(payload.ErrorCode, payload.Win32Error, payload.Message);
                    }
                }
                catch
                {
                }
            }

            return proc.ExitCode == 0
                ? ControlActionResult.Success("已完成管理员权限开机自启设置。")
                : ControlActionResult.Fail("OP_FAILED", proc.ExitCode, "系统计划任务操作未能完成。");
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            return ControlActionResult.Fail("UAC_CANCELLED", 1223, "已取消系统权限确认，原有开机自启设置保持不变。");
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("ELEVATION_FAILED", 0, $"发起权限确认失败：{ex.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(resultFile))
                    File.Delete(resultFile);
            }
            catch
            {
            }
        }
    }
}

/// <summary>
/// Manages mutually-exclusive 3-state Windows login autostart: off / standard (HKCU Run) / elevated (Task Scheduler 2.0 COM).
/// Default OFF per delivery.md. Always reads back actual registry &amp; task state and uses Environment.ProcessPath.
/// </summary>
public sealed class AutoStartManager
{
    private int _writing;
    private static readonly ControlActionResult Busy = ControlActionResult.Fail(
        "AUTOSTART_BUSY", 0, "正在更改开机自启，请等待本次操作完成后再试。");
    private readonly IStandardAutoStartStore _standardStore;
    private readonly IElevatedTaskStore _elevatedStore;
    private readonly IElevatedTaskOpRunner _taskOpRunner;
    private readonly Func<ElevationCapability> _capabilityProvider;
    private readonly Func<string> _userSidProvider;
    private readonly Func<string, bool> _fileExistsProbe;

    public AutoStartManager(string valueName = "CoreSpec")
        : this(
            new RegistryStandardAutoStartStore(valueName),
            new ComElevatedTaskStore(),
            new TaskOpProcessRunner(),
            TokenPrivilegeHelper.GetElevationCapability,
            TokenPrivilegeHelper.GetCurrentUserSid)
    {
    }

    public AutoStartManager(
        IStandardAutoStartStore standardStore,
        IElevatedTaskStore elevatedStore,
        IElevatedTaskOpRunner taskOpRunner,
        Func<ElevationCapability> capabilityProvider,
        Func<string> userSidProvider,
        Func<string, bool>? fileExistsProbe = null)
    {
        _standardStore = standardStore;
        _elevatedStore = elevatedStore;
        _taskOpRunner = taskOpRunner;
        _capabilityProvider = capabilityProvider;
        _userSidProvider = userSidProvider;
        _fileExistsProbe = fileExistsProbe ?? File.Exists;
    }

    public AutoStartStatus GetStatus(string? overrideExePath = null)
    {
        string exePath = overrideExePath ?? Environment.ProcessPath ?? "";
        string expectedStdCmd = BuildCommand(exePath);
        string userSid = _userSidProvider();
        var capability = _capabilityProvider();
        bool elevatedSupported = capability != ElevationCapability.StandardUserCannotAutoElevate;
        bool isWritable = IsInUserWritableDirectory(exePath);
        bool isVolatile = IsVolatileTempDirectory(exePath);

        var (stdExists, stdCmd) = _standardStore.Read();
        var elevInfo = string.IsNullOrEmpty(userSid)
            ? new ElevatedTaskInfo(false, false, null, null, null, 0)
            : _elevatedStore.Query(userSid);

        bool elevActive = elevInfo.Exists && elevInfo.Enabled;
        bool hasConflict = stdExists && elevInfo.Exists;

        if (elevInfo.Exists)
        {
            string regExe = elevInfo.Command ?? "";
            bool matches = elevActive &&
                !string.IsNullOrWhiteSpace(exePath) &&
                string.Equals(regExe.Trim(), exePath.Trim(), StringComparison.OrdinalIgnoreCase);
            bool regFileExists = string.IsNullOrWhiteSpace(regExe) ? false : _fileExistsProbe(regExe);
            string dirHint = (!matches && !string.IsNullOrWhiteSpace(regExe))
                ? FormatMiddleElidedPath(regExe)
                : "";
            string regCmd = string.IsNullOrWhiteSpace(regExe)
                ? ""
                : $"\"{regExe}\" {ElevatedAutoStartTaskXmlBuilder.TaskArguments}";

            return new AutoStartStatus(
                Enabled: elevActive,
                RegisteredCommand: regCmd,
                CurrentExecutablePath: exePath,
                PathMatches: matches,
                Mode: elevActive ? "elevated" : "off",
                RegisteredFileExists: regFileExists,
                RegisteredDirHint: dirHint,
                HasConflict: hasConflict,
                IsInUserWritableDir: isWritable,
                IsVolatileTempLocation: isVolatile,
                ElevatedSupported: elevatedSupported);
        }

        if (stdExists)
        {
            string regExe = ExtractExecutablePath(stdCmd);
            bool matches = !string.IsNullOrWhiteSpace(exePath) &&
                string.Equals(stdCmd!.Trim(), expectedStdCmd, StringComparison.OrdinalIgnoreCase);
            bool regFileExists = string.IsNullOrWhiteSpace(regExe) ? false : _fileExistsProbe(regExe);
            string dirHint = (!matches && !string.IsNullOrWhiteSpace(regExe))
                ? FormatMiddleElidedPath(regExe)
                : "";

            return new AutoStartStatus(
                Enabled: true,
                RegisteredCommand: stdCmd,
                CurrentExecutablePath: exePath,
                PathMatches: matches,
                Mode: "standard",
                RegisteredFileExists: regFileExists,
                RegisteredDirHint: dirHint,
                HasConflict: false,
                IsInUserWritableDir: isWritable,
                IsVolatileTempLocation: isVolatile,
                ElevatedSupported: elevatedSupported);
        }

        return new AutoStartStatus(
            Enabled: false,
            RegisteredCommand: null,
            CurrentExecutablePath: exePath,
            PathMatches: true,
            Mode: "off",
            RegisteredFileExists: true,
            RegisteredDirHint: "",
            HasConflict: false,
            IsInUserWritableDir: isWritable,
            IsVolatileTempLocation: isVolatile,
            ElevatedSupported: elevatedSupported);
    }

    public ControlActionResult SetEnabled(bool enable, string? overrideExePath = null) =>
        SetMode(enable ? "standard" : "off", repairPath: true, overrideExePath: overrideExePath);

    public ControlActionResult SetMode(string? mode, bool repairPath = false, string? overrideExePath = null)
    {
        if (Interlocked.CompareExchange(ref _writing, 1, 0) != 0) return Busy;
        try { return ChangeMode(mode, repairPath, overrideExePath); }
        finally { Volatile.Write(ref _writing, 0); }
    }

    // Reserve before scheduling: a second click cannot sit in the thread
    // pool and prompt again when the first operation finishes. Status reads
    // remain independent, including those made during UI initialization.
    public async Task<ControlActionResult> SetModeAsync(string? mode, bool repairPath = false)
    {
        if (Interlocked.CompareExchange(ref _writing, 1, 0) != 0) return Busy;
        try { return await Task.Run(() => ChangeMode(mode, repairPath, null)); }
        finally { Volatile.Write(ref _writing, 0); }
    }

    private ControlActionResult ChangeMode(string? mode, bool repairPath, string? overrideExePath)
    {
        string targetMode = (mode ?? "").Trim().ToLowerInvariant();
        if (targetMode is not ("off" or "standard" or "elevated"))
            return ControlActionResult.Fail("INVALID_MODE", 0, $"不支持的自启模式：{mode}");

        string exePath = overrideExePath ?? Environment.ProcessPath ?? "";
        if (targetMode != "off")
        {
            try
            {
                ElevatedAutoStartTaskXmlBuilder.ValidateExecutablePath(exePath);
            }
            catch (Exception ex)
            {
                return ControlActionResult.Fail("INVALID_EXE_PATH", 0, ex.Message);
            }
        }

        string userSid = _userSidProvider();
        var capability = _capabilityProvider();

        if (targetMode == "elevated")
        {
            if (capability == ElevationCapability.StandardUserCannotAutoElevate)
            {
                return ControlActionResult.Fail(
                    "STANDARD_USER_NOT_SUPPORTED",
                    0,
                    "当前系统账户为标准账户，无法开启免确认管理员权限开机自启，请改用标准权限。",
                    GetStatus(exePath));
            }

            if (!ElevatedAutoStartTaskXmlBuilder.IsValidSid(userSid))
                return ControlActionResult.Fail("INVALID_SID", 0, "无法识别当前系统账户。", GetStatus(exePath));

            var cur = GetStatus(exePath);
            if (!repairPath && cur.Mode == "elevated" && cur.PathMatches && !cur.HasConflict)
                return ControlActionResult.Success("已处于管理员权限开机自动启动状态。", cur);

            // Step 1 (standard/off -> elevated): Install Task Scheduler task FIRST (if UAC cancelled, HKCU Run stays untouched!)
            var installRes = _taskOpRunner.Install(userSid, exePath);
            if (!installRes.Ok)
            {
                return ControlActionResult.Fail(installRes.ErrorCode, installRes.Win32Error, installRes.Message, GetStatus(exePath));
            }

            // Step 2: Delete HKCU\Run after elevated task succeeded
            var delStd = _standardStore.Delete();
            var verify = GetStatus(exePath);
            if (!delStd.Ok || verify.HasConflict)
            {
                return ControlActionResult.Fail(
                    "CONFLICT_CLEANUP_FAILED",
                    delStd.Win32Error,
                    "管理员权限开机自启已开启，但清理旧的标准权限自启项失败，请重试关闭残留项。",
                    verify);
            }

            if (verify.Mode != "elevated" || !verify.Enabled || !verify.PathMatches)
            {
                return ControlActionResult.Fail("READBACK_MISMATCH", 0, "开启管理员开机自启后回读状态不匹配。", verify);
            }

            return ControlActionResult.Success("已开启管理员权限开机自动启动（下次登录生效，无需再次确认）。", verify);
        }

        if (targetMode == "standard")
        {
            var elevBefore = string.IsNullOrEmpty(userSid)
                ? new ElevatedTaskInfo(false, false, null, null, null, 0)
                : _elevatedStore.Query(userSid);

            // Step 1 (elevated -> standard): MUST remove elevated task FIRST; if UAC cancelled, NEVER write HKCU\Run!
            if (elevBefore.Exists)
            {
                if (capability == ElevationCapability.StandardUserCannotAutoElevate)
                {
                    return ControlActionResult.Fail(
                        "STANDARD_USER_NOT_SUPPORTED",
                        0,
                        "切换前需要先移除管理员权限开机自启，当前标准账户无权操作。",
                        GetStatus(exePath));
                }

                var remRes = _taskOpRunner.Remove(userSid);
                if (!remRes.Ok)
                {
                    return ControlActionResult.Fail(remRes.ErrorCode, remRes.Win32Error, remRes.Message, GetStatus(exePath));
                }
            }

            // Step 2: Write HKCU\Run and read back
            var writeRes = _standardStore.Write(BuildCommand(exePath));
            if (!writeRes.Ok)
            {
                return ControlActionResult.Fail(writeRes.ErrorCode, writeRes.Win32Error, writeRes.Message, GetStatus(exePath));
            }

            var verify = GetStatus(exePath);
            if (verify.Mode != "standard" || !verify.Enabled || !verify.PathMatches || verify.HasConflict)
            {
                return ControlActionResult.Fail("READBACK_MISMATCH", 0, "写入标准权限开机自启后回读状态不一致。", verify);
            }

            return ControlActionResult.Success("已开启标准权限开机自动启动（静默驻留托盘）。", verify);
        }

        // targetMode == "off"
        var elevCheck = string.IsNullOrEmpty(userSid)
            ? new ElevatedTaskInfo(false, false, null, null, null, 0)
            : _elevatedStore.Query(userSid);

        if (elevCheck.Exists)
        {
            if (capability == ElevationCapability.StandardUserCannotAutoElevate)
            {
                return ControlActionResult.Fail(
                    "STANDARD_USER_NOT_SUPPORTED",
                    0,
                    "关闭管理员权限开机自启需要管理员确认。",
                    GetStatus(exePath));
            }

            var remRes = _taskOpRunner.Remove(userSid);
            if (!remRes.Ok)
            {
                return ControlActionResult.Fail(remRes.ErrorCode, remRes.Win32Error, remRes.Message, GetStatus(exePath));
            }
        }

        var delRes = _standardStore.Delete();
        if (!delRes.Ok)
        {
            return ControlActionResult.Fail(delRes.ErrorCode, delRes.Win32Error, delRes.Message, GetStatus(exePath));
        }

        var finalStatus = GetStatus(exePath);
        if (finalStatus.Enabled || finalStatus.HasConflict)
        {
            return ControlActionResult.Fail("READBACK_STILL_EXISTS", 0, "关闭开机自启后仍有自启配置残留。", finalStatus);
        }

        return ControlActionResult.Success("已关闭开机自动启动并清理全部自启配置。", finalStatus);
    }

    public static string BuildCommand(string exePath) => $"\"{exePath}\" --minimized";

    public static string ExtractExecutablePath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return "";
        string trimmed = command.Trim();
        if (trimmed.StartsWith("\"", StringComparison.Ordinal))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1) return trimmed[1..endQuote];
        }
        int sp = trimmed.IndexOf(' ');
        return sp > 0 ? trimmed[..sp] : trimmed;
    }

    public static string FormatMiddleElidedPath(string path, int maxLen = 46)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= maxLen) return path;
        string root = Path.GetPathRoot(path) ?? "";
        string file = Path.GetFileName(path);
        string? parentDir = Path.GetDirectoryName(path);
        string parentName = !string.IsNullOrEmpty(parentDir) ? Path.GetFileName(parentDir) : "";
        string tail = string.IsNullOrEmpty(parentName) ? file : Path.Combine(parentName, file);
        string candidate = $"{root}...\\{tail}";
        if (candidate.Length <= maxLen) return candidate;
        return $"{root}...\\{file}";
    }

    public static bool IsVolatileTempDirectory(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        string norm = NormalizeDirComparison(exePath);

        foreach (string? envDir in new[]
        {
            Path.GetTempPath(),
            Environment.GetEnvironmentVariable("TEMP"),
            Environment.GetEnvironmentVariable("TMP")
        })
        {
            if (!string.IsNullOrWhiteSpace(envDir) &&
                norm.StartsWith(NormalizeDirComparison(envDir), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return norm.Contains(@"\appdata\local\temp\", StringComparison.OrdinalIgnoreCase) ||
               norm.Contains(@"\windows\temp\", StringComparison.OrdinalIgnoreCase) ||
               norm.Contains(@"\inetcache\", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsInUserWritableDirectory(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        if (IsVolatileTempDirectory(exePath)) return true;

        string norm = NormalizeDirComparison(exePath);
        foreach (string userDir in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        })
        {
            if (!string.IsNullOrWhiteSpace(userDir) &&
                norm.StartsWith(NormalizeDirComparison(userDir), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return norm.Contains(@"\downloads\", StringComparison.OrdinalIgnoreCase) ||
               norm.Contains(@"\desktop\", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDirComparison(string p)
    {
        try
        {
            string full = Path.GetFullPath(p).Replace('/', '\\');
            return full.EndsWith("\\", StringComparison.Ordinal) ? full : full + "\\";
        }
        catch
        {
            return p.Replace('/', '\\');
        }
    }
}
