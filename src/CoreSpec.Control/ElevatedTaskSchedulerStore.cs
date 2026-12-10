using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using CoreSpec.Native;

namespace CoreSpec.Control;

public sealed record ElevatedTaskInfo(
    bool Exists,
    bool Enabled,
    string? Command,
    string? Arguments,
    string? Sddl,
    int State);

public interface IElevatedTaskStore
{
    ElevatedTaskInfo Query(string userSid);
    ControlActionResult Install(string userSid, string exePath);
    ControlActionResult Remove(string userSid);
}

/// <summary>
/// Pure-managed Task Scheduler 2.0 XML builder and SDDL validator (unit-testable without COM).
/// </summary>
public static class ElevatedAutoStartTaskXmlBuilder
{
    public const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    public const string FolderName = "Lixing";
    public const string FolderPath = @"\Lixing";
    public const string TaskNamePrefix = "CoreSpec_ElevatedAutoStart_";
    public const string TaskArguments = "--minimized --autostart-elevated";
    public const string FolderSddl = "D:PAI(A;CI;FA;;;SY)(A;CI;FA;;;BA)(A;CI;FR;;;AU)";

    private static readonly Regex SidRegex = new(@"^S-1-[0-9]+(?:-[0-9]+)+$", RegexOptions.Compiled);

    public static bool IsValidSid(string? sid) =>
        !string.IsNullOrWhiteSpace(sid) && SidRegex.IsMatch(sid.Trim());

    public static string GetTaskName(string userSid)
    {
        if (!IsValidSid(userSid))
            throw new ArgumentException("Invalid Windows user SID.", nameof(userSid));
        return TaskNamePrefix + userSid.Trim();
    }

    public static string GetTaskPath(string userSid) => $@"{FolderPath}\{GetTaskName(userSid)}";

    public static string BuildTaskSddl(string ownerUserSid)
    {
        if (!IsValidSid(ownerUserSid))
            throw new ArgumentException("Invalid Windows user SID.", nameof(ownerUserSid));
        return $"D:PAI(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;{ownerUserSid.Trim()})";
    }

    public static void ValidateExecutablePath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            throw new ArgumentException("可执行文件路径不能为空。", nameof(exePath));
        if (exePath.Any(char.IsControl))
            throw new ArgumentException("可执行文件路径包含非法控制字符。", nameof(exePath));
        if (!Path.IsPathFullyQualified(exePath))
            throw new ArgumentException("可执行文件路径必须为绝对路径。", nameof(exePath));

        string[] parts = exePath.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p == ".."))
            throw new ArgumentException("可执行文件路径不允许包含相对回溯段。", nameof(exePath));
    }

    public static string BuildTaskXml(string exePath, string ownerUserSid)
    {
        ValidateExecutablePath(exePath);
        if (!IsValidSid(ownerUserSid))
            throw new ArgumentException("无效的系统用户标识。", nameof(ownerUserSid));

        string sid = ownerUserSid.Trim();
        XNamespace ns = TaskNamespace;

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-16", null),
            new XElement(ns + "Task",
                new XAttribute("version", "1.2"),
                new XElement(ns + "RegistrationInfo",
                    new XElement(ns + "Author", "Lixing CoreSpec"),
                    new XElement(ns + "Description", "核鉴 CoreSpec 管理员权限开机静默自启")),
                new XElement(ns + "Triggers",
                    new XElement(ns + "LogonTrigger",
                        // Strict XSD sequence: <Enabled> MUST precede <UserId>
                        new XElement(ns + "Enabled", "true"),
                        new XElement(ns + "UserId", sid))),
                new XElement(ns + "Principals",
                    new XElement(ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(ns + "UserId", sid),
                        new XElement(ns + "LogonType", "InteractiveToken"),
                        new XElement(ns + "RunLevel", "HighestAvailable"))),
                new XElement(ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "AllowHardTerminate", "false"),
                    new XElement(ns + "StartWhenAvailable", "false"),
                    new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(ns + "IdleSettings",
                        new XElement(ns + "StopOnIdleEnd", "false"),
                        new XElement(ns + "RestartOnIdle", "false")),
                    new XElement(ns + "AllowStartOnDemand", "false"),
                    new XElement(ns + "Enabled", "true"),
                    new XElement(ns + "Hidden", "false"),
                    new XElement(ns + "RunOnlyIfIdle", "false"),
                    new XElement(ns + "WakeToRun", "false"),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                    new XElement(ns + "Priority", "4")),
                new XElement(ns + "Actions",
                    new XAttribute("Context", "Author"),
                    new XElement(ns + "Exec",
                        new XElement(ns + "Command", exePath),
                        new XElement(ns + "Arguments", TaskArguments)))));

        using var sw = new StringWriter();
        doc.Save(sw, SaveOptions.DisableFormatting);
        return sw.ToString();
    }

    public static bool TryParseTaskExec(string? xml, out string command, out string arguments)
    {
        command = "";
        arguments = "";
        if (string.IsNullOrWhiteSpace(xml)) return false;

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var sr = new StringReader(xml);
            using var xr = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(xr);
            XNamespace ns = TaskNamespace;
            var exec = doc.Root?
                .Element(ns + "Actions")?
                .Element(ns + "Exec");
            if (exec == null) return false;

            command = exec.Element(ns + "Command")?.Value?.Trim() ?? "";
            arguments = exec.Element(ns + "Arguments")?.Value?.Trim() ?? "";
            return !string.IsNullOrEmpty(command);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Zero-dependency Windows Task Scheduler 2.0 COM store (Schedule.Service).
/// </summary>
public sealed class ComElevatedTaskStore : IElevatedTaskStore
{
    private const int HResultFileNotFound = unchecked((int)0x80070002);
    private const int HResultPathNotFound = unchecked((int)0x80070003);
    private const int HResultAccessDenied = unchecked((int)0x80070005);

    public ElevatedTaskInfo Query(string userSid)
    {
        if (!ElevatedAutoStartTaskXmlBuilder.IsValidSid(userSid))
            return new ElevatedTaskInfo(false, false, null, null, null, 0);

        ITaskService? service = null;
        ITaskFolder? folder = null;
        IRegisteredTask? task = null;
        try
        {
            service = TaskSchedulerConstants.CreateTaskService();
            service.Connect(Type.Missing, Type.Missing, Type.Missing, Type.Missing);
            folder = service.GetFolder(ElevatedAutoStartTaskXmlBuilder.FolderPath);
            task = folder.GetTask(ElevatedAutoStartTaskXmlBuilder.GetTaskName(userSid));

            bool enabled = task.Enabled;
            int state = task.State;
            string xml = task.Xml ?? "";
            string? sddl = null;
            try
            {
                sddl = task.GetSecurityDescriptor(TaskSchedulerConstants.DACL_SECURITY_INFORMATION);
            }
            catch
            {
            }

            ElevatedAutoStartTaskXmlBuilder.TryParseTaskExec(xml, out string cmd, out string args);
            return new ElevatedTaskInfo(true, enabled, cmd, args, sddl, state);
        }
        catch (FileNotFoundException)
        {
            return new ElevatedTaskInfo(false, false, null, null, null, 0);
        }
        catch (DirectoryNotFoundException)
        {
            return new ElevatedTaskInfo(false, false, null, null, null, 0);
        }
        catch (COMException cex) when (cex.HResult == HResultFileNotFound || cex.HResult == HResultPathNotFound)
        {
            return new ElevatedTaskInfo(false, false, null, null, null, 0);
        }
        catch
        {
            return new ElevatedTaskInfo(false, false, null, null, null, 0);
        }
        finally
        {
            ReleaseCom(task);
            ReleaseCom(folder);
            ReleaseCom(service);
        }
    }

    public ControlActionResult Install(string userSid, string exePath)
    {
        if (!ElevatedAutoStartTaskXmlBuilder.IsValidSid(userSid))
            return ControlActionResult.Fail("INVALID_SID", 0, "无法识别当前系统账户。");

        string xml;
        string taskSddl;
        try
        {
            xml = ElevatedAutoStartTaskXmlBuilder.BuildTaskXml(exePath, userSid);
            taskSddl = ElevatedAutoStartTaskXmlBuilder.BuildTaskSddl(userSid);
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("INVALID_EXE_PATH", 0, ex.Message);
        }

        ITaskService? service = null;
        ITaskFolder? rootFolder = null;
        ITaskFolder? lixingFolder = null;
        IRegisteredTask? registered = null;
        try
        {
            service = TaskSchedulerConstants.CreateTaskService();
            service.Connect(Type.Missing, Type.Missing, Type.Missing, Type.Missing);
            rootFolder = service.GetFolder(@"\");

            try
            {
                lixingFolder = rootFolder.GetFolder(ElevatedAutoStartTaskXmlBuilder.FolderName);
            }
            catch (Exception ex) when (IsNotFoundException(ex))
            {
                lixingFolder = rootFolder.CreateFolder(
                    ElevatedAutoStartTaskXmlBuilder.FolderName,
                    ElevatedAutoStartTaskXmlBuilder.FolderSddl);
            }

            // Mandatory anti-pre-creation-poisoning hardening: ALWAYS enforce folder SDDL whether created or pre-existing.
            lixingFolder.SetSecurityDescriptor(ElevatedAutoStartTaskXmlBuilder.FolderSddl, 0);

            int flags = TaskSchedulerConstants.TASK_CREATE_OR_UPDATE | TaskSchedulerConstants.TASK_DONT_ADD_PRINCIPAL_ACE;
            registered = lixingFolder.RegisterTask(
                ElevatedAutoStartTaskXmlBuilder.GetTaskName(userSid),
                xml,
                flags,
                userSid.Trim(),
                null,
                TaskSchedulerConstants.TASK_LOGON_INTERACTIVE_TOKEN,
                taskSddl);

            bool readbackEnabled = registered.Enabled;
            string readbackXml = registered.Xml ?? "";
            if (!readbackEnabled ||
                !ElevatedAutoStartTaskXmlBuilder.TryParseTaskExec(readbackXml, out string readbackCmd, out _) ||
                !string.Equals(readbackCmd, exePath, StringComparison.OrdinalIgnoreCase))
            {
                return ControlActionResult.Fail("READBACK_MISMATCH", 0, "写入管理员开机自启任务后回读校验未通过。");
            }

            return ControlActionResult.Success("已开启管理员权限开机自动启动（下次登录自动生效）。");
        }
        catch (UnauthorizedAccessException)
        {
            return ControlActionResult.Fail("ACCESS_DENIED", 5, "需要管理员权限才能设置免确认管理员开机自启。");
        }
        catch (COMException cex)
        {
            if (cex.HResult == HResultAccessDenied)
                return ControlActionResult.Fail("ACCESS_DENIED", 5, "需要管理员权限才能设置免确认管理员开机自启。");
            int win32 = (cex.HResult & 0xFFFF0000) == unchecked((int)0x80070000) ? (cex.HResult & 0xFFFF) : cex.HResult;
            return ControlActionResult.Fail("TASK_SCHEDULER_ERROR", win32, "系统计划任务服务未能完成自启配置。");
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("TASK_SCHEDULER_ERROR", 0, $"设置管理员权限开机自启失败：{ex.Message}");
        }
        finally
        {
            ReleaseCom(registered);
            ReleaseCom(lixingFolder);
            ReleaseCom(rootFolder);
            ReleaseCom(service);
        }
    }

    public ControlActionResult Remove(string userSid)
    {
        if (!ElevatedAutoStartTaskXmlBuilder.IsValidSid(userSid))
            return ControlActionResult.Fail("INVALID_SID", 0, "无法识别当前系统账户。");

        ITaskService? service = null;
        ITaskFolder? lixingFolder = null;
        try
        {
            service = TaskSchedulerConstants.CreateTaskService();
            service.Connect(Type.Missing, Type.Missing, Type.Missing, Type.Missing);
            try
            {
                lixingFolder = service.GetFolder(ElevatedAutoStartTaskXmlBuilder.FolderPath);
            }
            catch (Exception ex) when (IsNotFoundException(ex))
            {
                return ControlActionResult.Success("已清除管理员权限开机自启。");
            }

            try
            {
                lixingFolder.DeleteTask(ElevatedAutoStartTaskXmlBuilder.GetTaskName(userSid), 0);
            }
            catch (Exception ex) when (IsNotFoundException(ex))
            {
            }

            ReleaseCom(lixingFolder);
            lixingFolder = null;
            ReleaseCom(service);
            service = null;

            var verify = Query(userSid);
            if (verify.Exists)
                return ControlActionResult.Fail("READBACK_STILL_EXISTS", 0, "关闭管理员开机自启后计划任务仍然存在。");

            return ControlActionResult.Success("已关闭管理员权限开机自启。");
        }
        catch (UnauthorizedAccessException)
        {
            return ControlActionResult.Fail("ACCESS_DENIED", 5, "关闭管理员权限开机自启需要管理员确认。");
        }
        catch (COMException cex)
        {
            if (cex.HResult == HResultAccessDenied)
                return ControlActionResult.Fail("ACCESS_DENIED", 5, "关闭管理员权限开机自启需要管理员确认。");
            int win32 = (cex.HResult & 0xFFFF0000) == unchecked((int)0x80070000) ? (cex.HResult & 0xFFFF) : cex.HResult;
            return ControlActionResult.Fail("TASK_SCHEDULER_ERROR", win32, "移除管理员开机自启任务时发生系统错误。");
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("TASK_SCHEDULER_ERROR", 0, $"移除管理员权限开机自启失败：{ex.Message}");
        }
        finally
        {
            ReleaseCom(lixingFolder);
            ReleaseCom(service);
        }
    }

    private static bool IsNotFoundException(Exception ex) =>
        ex is FileNotFoundException or DirectoryNotFoundException ||
        (ex is COMException cex && (cex.HResult == HResultFileNotFound || cex.HResult == HResultPathNotFound));

    private static void ReleaseCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            try { Marshal.FinalReleaseComObject(obj); } catch { }
        }
    }
}

public sealed record TaskOpResultPayload(bool Ok, string ErrorCode, int Win32Error, string Message);

/// <summary>
/// Strict silent elevated subprocess handler for --task-op.
/// Enforces frozen exit codes (0=OK, 21=CROSS_ACCOUNT_UAC_UNSUPPORTED, 22=INVALID_ARGS, 23=OP_FAILED),
/// rejects --exe-path, blocks cross-account writes before touching disk, and checks reparse points.
/// </summary>
public static class TaskOpHandler
{
    public const int ExitOk = 0;
    public const int ExitCrossAccountUacUnsupported = 21;
    public const int ExitInvalidArgs = 22;
    public const int ExitOpFailed = 23;

    private static readonly Regex ResultFileNameRegex = new(@"^taskop-[0-9a-f]{32}\.json$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static bool HasTaskOpFlag(string[]? args) =>
        args != null && args.Any(a => a != null &&
            (a.Equals("--task-op", StringComparison.OrdinalIgnoreCase) ||
             a.StartsWith("--task-op=", StringComparison.OrdinalIgnoreCase)));

    public static bool IsValidResultFilePath(string? resultFile, string? localAppDirOverride = null)
    {
        if (string.IsNullOrWhiteSpace(resultFile) || resultFile.Any(char.IsControl))
            return false;

        try
        {
            if (!Path.IsPathFullyQualified(resultFile))
                return false;

            string fullTarget = Path.GetFullPath(resultFile);
            string fileName = Path.GetFileName(fullTarget);
            if (!ResultFileNameRegex.IsMatch(fileName))
                return false;

            string? parentDir = Path.GetDirectoryName(fullTarget);
            if (string.IsNullOrEmpty(parentDir))
                return false;

            string expectedDir = Path.GetFullPath(localAppDirOverride ?? CoreSpecPaths.LocalAppDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string actualDir = parentDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            if (!string.Equals(actualDir, expectedDir, StringComparison.OrdinalIgnoreCase))
                return false;

            if (HandoffStateStore.HasReparsePointInPath(fullTarget))
                return false;

            if (File.Exists(fullTarget))
                return false;

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static int Execute(
        string[] args,
        string? selfExePath,
        IElevatedTaskStore store,
        string? currentSidOverride = null,
        string? localAppDirOverride = null)
    {
        string? op = null;
        string? expectedSid = null;
        string? resultFile = null;

        foreach (string raw in args)
        {
            string a = raw ?? "";
            if (a.Equals("--exe-path", StringComparison.OrdinalIgnoreCase) ||
                a.StartsWith("--exe-path=", StringComparison.OrdinalIgnoreCase))
            {
                return ExitInvalidArgs;
            }
            if (a.StartsWith("--task-op=", StringComparison.OrdinalIgnoreCase))
                op = a["--task-op=".Length..].Trim();
            else if (a.StartsWith("--expected-sid=", StringComparison.OrdinalIgnoreCase))
                expectedSid = a["--expected-sid=".Length..].Trim();
            else if (a.StartsWith("--result-file=", StringComparison.OrdinalIgnoreCase))
                resultFile = a["--result-file=".Length..].Trim().Trim('"');
        }

        if (op is not ("install-elevated-autostart" or "remove-elevated-autostart") ||
            !ElevatedAutoStartTaskXmlBuilder.IsValidSid(expectedSid) ||
            string.IsNullOrWhiteSpace(resultFile))
        {
            return ExitInvalidArgs;
        }

        // First-line cross-account fuse: ZERO disk writes when UAC switched to a different account
        string currentSid = (currentSidOverride ?? TokenPrivilegeHelper.GetCurrentUserSid()).Trim();
        if (string.IsNullOrEmpty(currentSid) ||
            !string.Equals(currentSid, expectedSid, StringComparison.OrdinalIgnoreCase))
        {
            return ExitCrossAccountUacUnsupported;
        }

        string localDir = localAppDirOverride ?? CoreSpecPaths.LocalAppDir;
        Directory.CreateDirectory(localDir);

        if (!IsValidResultFilePath(resultFile, localDir))
        {
            return ExitInvalidArgs;
        }

        ControlActionResult res;
        if (op == "install-elevated-autostart")
        {
            if (string.IsNullOrWhiteSpace(selfExePath))
            {
                res = ControlActionResult.Fail("INVALID_EXE_PATH", 0, "无法解析当前程序路径。");
            }
            else
            {
                res = store.Install(currentSid, selfExePath);
            }
        }
        else
        {
            res = store.Remove(currentSid);
        }

        try
        {
            string fullTarget = Path.GetFullPath(resultFile);
            var payload = new TaskOpResultPayload(res.Ok, res.ErrorCode, res.Win32Error, res.Message);
            string json = JsonSerializer.Serialize(payload, JsonOpts);
            using var fs = new FileStream(fullTarget, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var sw = new StreamWriter(fs, new UTF8Encoding(false));
            sw.Write(json);
        }
        catch
        {
            return ExitOpFailed;
        }

        return res.Ok ? ExitOk : ExitOpFailed;
    }
}
