using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using CoreSpec.Native;
using Microsoft.Win32;

namespace CoreSpec.Control;

public readonly record struct StartupLocationResolution(
    bool FoundFile,
    bool FoundParentDir,
    string? ExecutablePath,
    string? ParentDirectory,
    string ReasonCode,
    string Message);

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

    public static string? ParseStartupApprovedDisabledUtc(byte[]? raw)
    {
        if (raw == null || raw.Length < 12 || (raw[0] & 0x01) == 0) return null;
        long ft = BitConverter.ToInt64(raw, 4);
        if (ft <= 0 || ft > 2_650_467_743_999_999_999L) return null;
        try { return DateTime.FromFileTimeUtc(ft).ToString("O"); } catch { return null; }
    }

    private static readonly string[] ExecutableExtensions =
    {
        ".exe", ".bat", ".cmd", ".lnk", ".com", ".msi", ".vbs", ".ps1", ".msc"
    };

    private static readonly char[] ForbiddenPathChars = { '"', '<', '>', '|', '*', '?' };

    public static bool TryExtractExecutablePath(
        string? command,
        out string? exePath,
        Func<string, bool>? fileExists = null)
    {
        exePath = null;
        if (string.IsNullOrWhiteSpace(command)) return false;

        fileExists ??= File.Exists;
        string trimmed = command.Trim();
        if (trimmed.Any(char.IsControl)) return false;

        // 1. Quoted executable path first: "..."
        if (trimmed.StartsWith('"'))
        {
            int closeIdx = trimmed.IndexOf('"', 1);
            if (closeIdx > 1)
            {
                string rawInner = trimmed[1..closeIdx].Trim();
                if (TryValidateExpandedCandidate(rawInner, out string? normalizedQuoted))
                {
                    if (!Path.IsPathRooted(normalizedQuoted) &&
                        !normalizedQuoted!.Contains('\\') && !normalizedQuoted.Contains('/') &&
                        TryResolveBareExecutable(normalizedQuoted, fileExists, out string? sysResolved))
                    {
                        exePath = sysResolved;
                        return true;
                    }
                    exePath = normalizedQuoted;
                    return true;
                }
                return false;
            }
        }

        // 2. Unquoted command: expand env vars first (e.g., %ProgramFiles%\App\app.exe --arg)
        string expanded;
        try
        {
            expanded = Environment.ExpandEnvironmentVariables(trimmed).Trim();
        }
        catch
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(expanded) || expanded.Any(char.IsControl))
            return false;

        // Pass A: Scan known executable extensions with boundary check (handles spaces inside unquoted paths)
        string? firstStructuredCandidate = null;
        foreach (string ext in ExecutableExtensions)
        {
            int searchStart = 0;
            while (searchStart < expanded.Length)
            {
                int idx = expanded.IndexOf(ext, searchStart, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) break;

                int end = idx + ext.Length;
                bool validBoundary = end == expanded.Length ||
                                     char.IsWhiteSpace(expanded[end]) ||
                                     expanded[end] == ',' ||
                                     expanded[end] == '"';
                if (validBoundary)
                {
                    string rawSub = expanded[..end].Trim();
                    if (TryValidateSinglePathToken(rawSub, out string? candidate))
                    {
                        if (Path.IsPathRooted(candidate))
                        {
                            firstStructuredCandidate ??= candidate;
                            if (fileExists(candidate))
                            {
                                exePath = candidate;
                                return true;
                            }
                        }
                        else if (!candidate.Contains('\\') && !candidate.Contains('/'))
                        {
                            if (TryResolveBareExecutable(candidate, fileExists, out string? sysResolved))
                            {
                                exePath = sysResolved;
                                return true;
                            }
                            firstStructuredCandidate ??= candidate;
                        }
                    }
                }
                searchStart = idx + 1;
            }
        }

        // Pass B: Progressive whitespace split (CreateProcess style) for extensionless rooted paths
        for (int i = 0; i <= expanded.Length; i++)
        {
            if (i < expanded.Length && !char.IsWhiteSpace(expanded[i])) continue;
            string prefix = expanded[..i].Trim();
            if (TryValidateSinglePathToken(prefix, out string? candidate) &&
                Path.IsPathRooted(candidate) &&
                fileExists(candidate))
            {
                exePath = candidate;
                return true;
            }
        }

        if (firstStructuredCandidate != null)
        {
            exePath = firstStructuredCandidate;
            return true;
        }

        // Fallback: first whitespace token if rooted & structurally clean
        int sp = expanded.IndexOfAny(new[] { ' ', '\t' });
        string firstTok = (sp > 0 ? expanded[..sp] : expanded).Trim();
        if (TryValidateSinglePathToken(firstTok, out string? rootedTok) && Path.IsPathRooted(rootedTok))
        {
            exePath = rootedTok;
            return true;
        }

        return false;
    }

    public static StartupLocationResolution ResolveLocation(
        string? command,
        string? scope = null,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? dirExists = null)
    {
        fileExists ??= File.Exists;
        dirExists ??= Directory.Exists;

        if (TryExtractExecutablePath(command, out string? exePath, fileExists) && !string.IsNullOrWhiteSpace(exePath))
        {
            if (Path.IsPathRooted(exePath) && fileExists(exePath))
            {
                string? parent = Path.GetDirectoryName(exePath);
                return new StartupLocationResolution(
                    FoundFile: true,
                    FoundParentDir: !string.IsNullOrEmpty(parent) && dirExists(parent),
                    ExecutablePath: exePath,
                    ParentDirectory: parent,
                    ReasonCode: "OK",
                    Message: "已在资源管理器中定位启动项文件。");
            }

            if (Path.IsPathRooted(exePath))
            {
                string? parent = Path.GetDirectoryName(exePath);
                if (!string.IsNullOrEmpty(parent) && dirExists(parent))
                {
                    return new StartupLocationResolution(
                        FoundFile: false,
                        FoundParentDir: true,
                        ExecutablePath: exePath,
                        ParentDirectory: parent,
                        ReasonCode: "PARENT_DIR_OPENED",
                        Message: $"启动项指向的文件已不存在，已为您打开所在目录：{parent}");
                }
            }
        }

        // Startup folder fallback when applicable
        string? folderDir = scope?.Trim().ToUpperInvariant() switch
        {
            "USER_STARTUP" => Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            "COMMON_STARTUP" => Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            _ => null
        };
        if (!string.IsNullOrWhiteSpace(folderDir) && dirExists(folderDir))
        {
            return new StartupLocationResolution(
                FoundFile: false,
                FoundParentDir: true,
                ExecutablePath: exePath,
                ParentDirectory: folderDir,
                ReasonCode: "STARTUP_FOLDER_OPENED",
                Message: $"启动项目标文件已不存在，已打开对应启动文件夹：{folderDir}");
        }

        string scopeHint = GetNaturalScopeHint(scope);
        return new StartupLocationResolution(
            FoundFile: false,
            FoundParentDir: false,
            ExecutablePath: exePath,
            ParentDirectory: null,
            ReasonCode: "FILE_NOT_FOUND",
            Message: $"未能找到启动项对应的可执行文件，所在目录也已不存在（来源：{scopeHint}）。");
    }

    public ControlActionResult OpenLocation(string? command, string? scope = null, string? name = null) =>
        OpenLocation(command, scope, name, null, null, null);

    internal ControlActionResult OpenLocation(
        string? command,
        string? scope,
        string? name,
        Func<string, bool>? fileExists,
        Func<string, bool>? dirExists,
        Func<string, bool, ControlActionResult>? explorerLauncher)
    {
        string effectiveCmd = command ?? "";
        string? effectiveScope = scope;
        if (string.IsNullOrWhiteSpace(effectiveCmd) && !string.IsNullOrWhiteSpace(name))
        {
            var match = ListAll().FirstOrDefault(x =>
                string.Equals(x.Name, name.Trim(), StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(effectiveScope) || string.Equals(x.Scope, effectiveScope.Trim(), StringComparison.OrdinalIgnoreCase)));
            if (match != null)
            {
                effectiveCmd = match.Command;
                effectiveScope ??= match.Scope;
            }
        }

        var res = ResolveLocation(effectiveCmd, effectiveScope, fileExists, dirExists);
        explorerLauncher ??= LaunchExplorerForTarget;

        if (res.FoundFile && !string.IsNullOrWhiteSpace(res.ExecutablePath))
        {
            return explorerLauncher(res.ExecutablePath, true);
        }

        if (res.FoundParentDir && !string.IsNullOrWhiteSpace(res.ParentDirectory))
        {
            var launchRes = explorerLauncher(res.ParentDirectory, false);
            return launchRes.Ok
                ? ControlActionResult.Success(res.Message, new { path = res.ExecutablePath, parentDir = res.ParentDirectory, fallbackToParent = true })
                : launchRes;
        }

        return ControlActionResult.Fail(res.ReasonCode, 2, res.Message, new
        {
            path = res.ExecutablePath,
            scopeHint = GetNaturalScopeHint(effectiveScope)
        });
    }

    private static ControlActionResult LaunchExplorerForTarget(string targetPath, bool selectFile)
    {
        if (string.IsNullOrWhiteSpace(targetPath) ||
            targetPath.Contains('"') ||
            targetPath.Any(char.IsControl))
        {
            return ControlActionResult.Fail("UNSAFE_PATH", 0, "目标路径包含不支持的字符，无法安全打开位置。");
        }

        string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        if (selectFile)
        {
            bool comSucceeded = false;
            var sta = new Thread(() =>
            {
                int initHr = Ole32Api.CoInitializeEx(IntPtr.Zero, NativeConstants.COINIT_APARTMENTTHREADED);
                bool needUninit = initHr == 0 || initHr == 1;
                IntPtr pidl = IntPtr.Zero;
                try
                {
                    pidl = Shell32Api.ILCreateFromPathW(targetPath);
                    if (pidl != IntPtr.Zero)
                    {
                        comSucceeded = Shell32Api.SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0) >= 0;
                    }
                }
                catch
                {
                    comSucceeded = false;
                }
                finally
                {
                    if (pidl != IntPtr.Zero) Shell32Api.ILFree(pidl);
                    if (needUninit) Ole32Api.CoUninitialize();
                }
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.IsBackground = true;
            sta.Start();
            sta.Join(4000);

            if (comSucceeded)
            {
                return ControlActionResult.Success("已在资源管理器中定位启动项文件。", new { path = targetPath, selected = true });
            }

            try
            {
                var psi = new ProcessStartInfo(explorerExe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    Arguments = $"/select,\"{targetPath}\""
                };
                Process.Start(psi);
                return ControlActionResult.Success("已在资源管理器中定位启动项文件。", new { path = targetPath, selected = true });
            }
            catch (Exception ex)
            {
                return ControlActionResult.Fail("LAUNCH_FAILED", 0, $"打开文件位置失败：{ex.Message}");
            }
        }

        try
        {
            var psi = new ProcessStartInfo(explorerExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(targetPath);
            Process.Start(psi);
            return ControlActionResult.Success("已在资源管理器中打开所在目录。", new { path = targetPath, selected = false });
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("LAUNCH_FAILED", 0, $"打开目录失败：{ex.Message}");
        }
    }

    private static bool TryValidateExpandedCandidate(string raw, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw) || raw.Any(char.IsControl)) return false;
        try
        {
            string exp = Environment.ExpandEnvironmentVariables(raw).Trim();
            return TryValidateSinglePathToken(exp, out normalized);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryValidateSinglePathToken(string raw, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (raw.Any(char.IsControl) || raw.IndexOfAny(ForbiddenPathChars) >= 0) return false;
        try
        {
            normalized = Path.IsPathRooted(raw) ? Path.GetFullPath(raw) : raw;
            return !string.IsNullOrWhiteSpace(normalized);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryResolveBareExecutable(string fileName, Func<string, bool> fileExists, [NotNullWhen(true)] out string? resolved)
    {
        resolved = null;
        string[] probeDirs =
        {
            Environment.SystemDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows)
        };
        foreach (string dir in probeDirs)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            string full = Path.Combine(dir, fileName);
            if (fileExists(full))
            {
                resolved = full;
                return true;
            }
        }
        return false;
    }

    private static string GetNaturalScopeHint(string? scope) => (scope ?? "").Trim().ToUpperInvariant() switch
    {
        "HKCU_RUN" => "当前用户注册表启动项",
        "HKLM_RUN" => "所有用户注册表启动项",
        "HKLM_RUN32" => "32 位兼容注册表启动项",
        "USER_STARTUP" => "当前用户启动文件夹",
        "COMMON_STARTUP" => "公共启动文件夹",
        _ => "系统启动项配置"
    };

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
                output.Add(BuildEntry($"{scope}:{valueName}", valueName, cmd, scope, scopeLabel, approvedRaw, requiresElevation));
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
                output.Add(BuildEntry($"{scope}:{fileName}", fileName, file, scope, scopeLabel, approvedRaw, requiresElevation));
            }
        }
        catch
        {
        }
    }

    private static StartupItemEntry BuildEntry(
        string id, string name, string cmd, string scope, string scopeLabel, byte[]? approvedRaw, bool requiresElevation)
    {
        bool enabled = ParseStartupApprovedEnabled(approvedRaw);
        string? disabledAt = enabled ? null : ParseStartupApprovedDisabledUtc(approvedRaw);
        bool hasPath = TryExtractExecutablePath(cmd, out string? exePath) && !string.IsNullOrWhiteSpace(exePath);
        var meta = hasPath ? BinaryMetaCache.Inspect(exePath) : CachedBinaryMeta.Missing;
        return new StartupItemEntry(
            id, name, cmd, scope, scopeLabel, enabled, requiresElevation,
            ExecutablePath: hasPath ? exePath : null,
            FileDescription: meta.Description,
            Publisher: meta.Publisher,
            FileExists: hasPath ? meta.Exists : null,
            DisabledAtUtc: disabledAt,
            SignatureStatus: meta.SignatureStatus,
            SignatureTarget: "宿主 EXE",
            IsMicrosoftSigned: meta.IsMicrosoftSigned);
    }
}

internal readonly record struct CachedBinaryMeta(bool Exists, string Description, string Publisher, string SignatureStatus, bool IsMicrosoftSigned)
{
    public static readonly CachedBinaryMeta Missing = new(false, "", "", FileTrustReader.ToStatusLabel(FileSignatureStatus.Unverifiable), false);
}

internal static class BinaryMetaCache
{
    private static readonly ConcurrentDictionary<(string Path, long Ticks, long Len), CachedBinaryMeta> Cache = new();

    public static CachedBinaryMeta Inspect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return CachedBinaryMeta.Missing;
        try
        {
            string expanded = Environment.ExpandEnvironmentVariables(path.Trim());
            if (!Path.IsPathRooted(expanded) || !File.Exists(expanded)) return CachedBinaryMeta.Missing;
            string full = Path.GetFullPath(expanded);
            var fi = new FileInfo(full);
            var key = (full.ToUpperInvariant(), fi.LastWriteTimeUtc.Ticks, fi.Length);
            if (Cache.TryGetValue(key, out var cached)) return cached;

            var trust = FileTrustReader.VerifyEmbeddedSignature(full);
            string desc = "", company = "";
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(full);
                desc = FileTrustReader.ResolveIndirectString(fvi.FileDescription);
                company = (fvi.CompanyName ?? "").Trim();
            }
            catch { }

            string publisher = !string.IsNullOrWhiteSpace(trust.SignerName) ? trust.SignerName : company;
            var result = new CachedBinaryMeta(true, desc, publisher, trust.StatusLabel, trust.IsMicrosoftSigned);
            if (Cache.Count >= 1024) Cache.Clear();
            Cache[key] = result;
            return result;
        }
        catch { return CachedBinaryMeta.Missing; }
    }
}
