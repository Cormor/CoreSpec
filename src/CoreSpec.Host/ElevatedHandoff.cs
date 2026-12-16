using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using CoreSpec.Control;
using CoreSpec.Native;

namespace CoreSpec.Host;

public sealed record ElevatedHandoffOptions(
    bool IsElevatedHandoff,
    uint HandoffPid,
    string View,
    string SortBy,
    bool SortDesc,
    long HandoffCreateTime = 0,
    string HandoffCallerSid = "",
    string HandoffToken = "");

public sealed class ElevationCoordinator
{
    private int _elevationInFlight;

    public async Task<ControlActionResult> RelaunchElevatedAsync(ElevatedHandoffSnapshot snapshot, BoundedLogger logger)
    {
        if (Interlocked.CompareExchange(ref _elevationInFlight, 1, 0) != 0)
        {
            return ControlActionResult.Fail("ELEVATION_IN_FLIGHT", 0, "正在等待管理员权限确认，请先完成当前系统确认弹窗。");
        }

        string? token = null;
        try
        {
            var cap = TokenPrivilegeHelper.GetElevationCapability();
            if (cap == ElevationCapability.AlreadyElevated)
            {
                return ControlActionResult.Success("当前已处于管理员权限运行。", new { ok = true });
            }
            if (cap == ElevationCapability.StandardUserCannotAutoElevate)
            {
                return ControlActionResult.Fail(
                    "STANDARD_USER_NOT_SUPPORTED",
                    0,
                    "当前登录账户为标准账户，无法直接切换为管理员。请先退出核鉴，再使用管理员账户右键打开。",
                    new { ok = false, code = "STANDARD_USER_NOT_SUPPORTED" });
            }

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return ControlActionResult.Fail("NO_EXE_PATH", 0, "无法定位当前程序路径。", new { ok = false, code = "NO_EXE_PATH" });
            }

            token = HandoffStateStore.WriteHandoff(snapshot);
            long selfCt = GetSelfCreationTime();
            string callerSid = TokenPrivilegeHelper.GetCurrentUserSid();
            string launchArgs = ElevatedHandoffArgs.BuildArguments(
                Environment.ProcessId,
                selfCt,
                callerSid,
                token,
                snapshot.ActiveView,
                snapshot.SortBy,
                snapshot.SortDesc);

            await Task.Run(() =>
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = launchArgs,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
            });

            logger.Info("Elevation", $"Spawned elevated handoff instance surface={snapshot.Surface}; awaiting QUIT_HANDOFF.");
            return ControlActionResult.Success("正在切换为管理员权限...", new { ok = true });
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            if (token != null) HandoffStateStore.DeleteHandoff(token);
            logger.Info("Elevation", "User cancelled UAC elevation prompt (1223).");
            return ControlActionResult.Fail("UAC_CANCELLED", 1223, "已取消管理员授权，继续以当前权限运行。", new { ok = false, code = "UAC_CANCELLED" });
        }
        catch (Exception ex)
        {
            if (token != null) HandoffStateStore.DeleteHandoff(token);
            logger.Error("Elevation", $"Failed to launch elevated instance: {ex.Message}");
            return ControlActionResult.Fail("ELEVATION_FAILED", 0, $"切换管理员运行失败：{ex.Message}", new { ok = false, code = "ELEVATION_FAILED" });
        }
        finally
        {
            Interlocked.Exchange(ref _elevationInFlight, 0);
        }
    }

    private static long GetSelfCreationTime()
    {
        try
        {
            if (Kernel32Api.GetProcessTimes(Kernel32Api.GetCurrentProcess(), out var ct, out _, out _, out _))
                return ct.ToInt64();
        }
        catch
        {
        }
        return 0;
    }
}

public static class ElevatedHandoffArgs
{
    private static readonly Dictionary<string, string> AllowedViews = new(StringComparer.OrdinalIgnoreCase)
    {
        ["overview"] = "overview",
        ["hardware"] = "hardware",
        ["network"] = "network",
        ["startup"] = "startup",
        ["governance"] = "governance",
        ["settings"] = "settings",
        ["about"] = "about"
    };

    private static readonly Dictionary<string, string> AllowedSortColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = "name",
        ["pid"] = "pid",
        ["ppid"] = "ppid",
        ["cpu"] = "cpu",
        ["cpuUtil"] = "cpuUtil",
        ["spark"] = "spark",
        ["mem"] = "mem",
        ["workingSet"] = "workingSet",
        ["commit"] = "commit",
        ["commitRatio"] = "commitRatio",
        ["disk"] = "disk",
        ["ioRead"] = "ioRead",
        ["ioWrite"] = "ioWrite",
        ["netTotal"] = "netTotal",
        ["net"] = "netTotal",
        ["netDown"] = "netDown",
        ["netUp"] = "netUp",
        ["netLoopback"] = "netLoopback",
        ["netConns"] = "netConns",
        ["ruleBadge"] = "ruleBadge",
        ["threads"] = "threads",
        ["handles"] = "handles",
        ["status"] = "status",
        ["risk"] = "risk",
        ["priority"] = "priority",
        ["startTime"] = "startTime",
        ["publisher"] = "publisher",
        ["services"] = "services",
        ["exePath"] = "exePath"
    };

    public static bool IsAllowedView(string? view) =>
        !string.IsNullOrWhiteSpace(view) && AllowedViews.ContainsKey(view.Trim());

    public static string NormalizeView(string? view, string fallback = "overview")
    {
        if (!string.IsNullOrWhiteSpace(view) && AllowedViews.TryGetValue(view.Trim(), out string? canonical))
            return canonical;
        if (!string.IsNullOrWhiteSpace(fallback) && AllowedViews.TryGetValue(fallback.Trim(), out string? fb))
            return fb;
        return "overview";
    }

    public static bool IsAllowedSortBy(string? sortBy) =>
        !string.IsNullOrWhiteSpace(sortBy) && AllowedSortColumns.ContainsKey(sortBy.Trim());

    public static string NormalizeSortBy(string? sortBy, string fallback = "cpu")
    {
        if (!string.IsNullOrWhiteSpace(sortBy) && AllowedSortColumns.TryGetValue(sortBy.Trim(), out string? canonical))
            return canonical;
        if (!string.IsNullOrWhiteSpace(fallback) && AllowedSortColumns.TryGetValue(fallback.Trim(), out string? fb))
            return fb;
        return "cpu";
    }

    public static string BuildArguments(int currentPid, string? activeView, string? sortBy, bool sortDesc)
    {
        string view = NormalizeView(activeView);
        string sort = NormalizeSortBy(sortBy);
        int desc = sortDesc ? 1 : 0;
        return $"--elevated-handoff --handoff-pid={currentPid} --handoff-view={view} --handoff-sort={sort} --handoff-desc={desc}";
    }

    public static string BuildArguments(
        int currentPid,
        long createTime,
        string? callerSid,
        string? token,
        string? activeView,
        string? sortBy,
        bool sortDesc)
    {
        string view = NormalizeView(activeView);
        string sort = NormalizeSortBy(sortBy);
        int desc = sortDesc ? 1 : 0;
        var sb = new StringBuilder();
        sb.Append($"--elevated-handoff --handoff-pid={currentPid}");
        if (createTime > 0) sb.Append($" --handoff-ct={createTime}");
        if (!string.IsNullOrWhiteSpace(callerSid)) sb.Append($" --handoff-caller-sid={callerSid.Trim()}");
        if (HandoffStateStore.IsValidToken(token)) sb.Append($" --handoff-token={token}");
        sb.Append($" --handoff-view={view} --handoff-sort={sort} --handoff-desc={desc}");
        return sb.ToString();
    }

    public static ElevatedHandoffOptions Parse(string[]? args)
    {
        bool isHandoff = false;
        uint pid = 0;
        long ct = 0;
        string callerSid = "";
        string token = "";
        string view = "overview";
        string sortBy = "cpu";
        bool sortDesc = true;

        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                if (a.Equals("--elevated-handoff", StringComparison.OrdinalIgnoreCase))
                    isHandoff = true;
                else if (a.StartsWith("--handoff-pid=", StringComparison.OrdinalIgnoreCase) &&
                         uint.TryParse(a["--handoff-pid=".Length..], out uint hp))
                    pid = hp;
                else if (a.StartsWith("--handoff-ct=", StringComparison.OrdinalIgnoreCase) &&
                         long.TryParse(a["--handoff-ct=".Length..], out long hct))
                    ct = hct;
                else if (a.StartsWith("--handoff-caller-sid=", StringComparison.OrdinalIgnoreCase))
                    callerSid = a["--handoff-caller-sid=".Length..].Trim();
                else if (a.StartsWith("--handoff-token=", StringComparison.OrdinalIgnoreCase))
                {
                    string rawTok = a["--handoff-token=".Length..].Trim();
                    if (HandoffStateStore.IsValidToken(rawTok)) token = rawTok;
                }
                else if (a.StartsWith("--handoff-view=", StringComparison.OrdinalIgnoreCase))
                    view = NormalizeView(a["--handoff-view=".Length..]);
                else if (a.StartsWith("--handoff-sort=", StringComparison.OrdinalIgnoreCase))
                    sortBy = NormalizeSortBy(a["--handoff-sort=".Length..]);
                else if (a.StartsWith("--handoff-desc=", StringComparison.OrdinalIgnoreCase))
                {
                    string raw = a["--handoff-desc=".Length..].Trim();
                    if (raw == "0" || raw.Equals("false", StringComparison.OrdinalIgnoreCase))
                        sortDesc = false;
                    else if (raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase))
                        sortDesc = true;
                }
            }
        }

        return new ElevatedHandoffOptions(isHandoff, pid, view, sortBy, sortDesc, ct, callerSid, token);
    }
}
