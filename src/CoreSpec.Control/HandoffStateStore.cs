using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CoreSpec.Control;

public sealed record HandoffHighlightTarget(string Kind, string Id, string Label);

public sealed record ElevatedHandoffSnapshot(
    string Surface = "console",              // "console" | "flyout" | "tray"
    string WindowState = "normal",           // "normal" | "maximized"
    int WindowX = 0,
    int WindowY = 0,
    int WindowW = 0,
    int WindowH = 0,
    string FlyoutSortBy = "cpu",             // "cpu" | "mem" | "disk" | "net"
    int FlyoutAnchorX = 0,
    int FlyoutAnchorY = 0,
    bool FlyoutPinned = false,
    string ActiveView = "overview",
    string SortBy = "cpu",
    bool SortDesc = true,
    string Search = "",
    string Category = "all",
    string ClusterFilter = "",
    int? CoreFilterIndex = null,
    string NetDomain = "all",
    string NetSearch = "",
    string ServiceSearch = "",
    uint SelectedPid = 0,
    long SelectedCreateTime = 0,
    string DrawerTab = "actions",
    bool WasReplayReset = false,
    HandoffHighlightTarget? HighlightTarget = null,
    long CreatedUtcMs = 0,
    bool WasPaused = false,
    string HardwareSubTab = "all",
    string GovernanceSubTab = "overview")
{
    public object ToUiHandoffContextDto() => new
    {
        fromHandoff = true,
        activeView = ActiveView,
        hardwareSubTab = HardwareSubTab,
        governanceSubTab = GovernanceSubTab,
        sortBy = SortBy,
        sortDesc = SortDesc,
        search = Search,
        category = Category,
        clusterFilter = ClusterFilter,
        coreFilterIndex = CoreFilterIndex,
        netDomain = NetDomain,
        netSearch = NetSearch,
        serviceSearch = ServiceSearch,
        selectedPid = SelectedPid,
        selectedCreateTime = SelectedCreateTime > 0
            ? SelectedCreateTime.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "",
        drawerTab = DrawerTab,
        wasReplayReset = WasReplayReset,
        wasPaused = WasPaused,
        highlightTarget = HighlightTarget == null
            ? null
            : new
            {
                kind = HighlightTarget.Kind,
                id = HighlightTarget.Id,
                label = HighlightTarget.Label
            }
    };
}

public sealed record AutostartTakeoverSnapshot(
    string Surface = "console",
    string WindowState = "normal",
    int WindowX = 0,
    int WindowY = 0,
    int WindowW = 0,
    int WindowH = 0,
    long CreatedUtcMs = 0);

public readonly record struct ScreenWorkRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

/// <summary>
/// Manages one-time burn-after-read handoff snapshots (60s TTL) and autostart takeover markers (15s TTL),
/// strict 32-hex token validation, reparse-point safety checks, stale cleanup (>5 min),
/// and multi-monitor WorkingArea bounds clamping.
/// </summary>
public static class HandoffStateStore
{
    public const long HandoffTtlMs = 60_000;
    public const long TakeoverTtlMs = 15_000;
    public const long StaleCleanupAgeMs = 5 * 60_000;

    private static readonly Regex TokenRegex = new(@"^[0-9a-f]{32}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static bool IsValidToken(string? token) =>
        !string.IsNullOrEmpty(token) && TokenRegex.IsMatch(token);

    public static bool HasReparsePointInPath(string fullPath)
    {
        try
        {
            string normalized = Path.GetFullPath(fullPath);
            if (File.Exists(normalized) || Directory.Exists(normalized))
            {
                var attrs = File.GetAttributes(normalized);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    return true;
            }

            string? cur = Path.GetDirectoryName(normalized);
            while (!string.IsNullOrEmpty(cur))
            {
                if (Directory.Exists(cur))
                {
                    var attrs = File.GetAttributes(cur);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                        return true;
                }
                string? parent = Path.GetDirectoryName(cur);
                if (string.Equals(parent, cur, StringComparison.OrdinalIgnoreCase))
                    break;
                cur = parent;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static ElevatedHandoffSnapshot NormalizeSnapshot(ElevatedHandoffSnapshot snap, long nowUtcMs)
    {
        string surface = snap.Surface?.Trim().ToLowerInvariant() switch
        {
            "flyout" => "flyout",
            "tray" => "tray",
            _ => "console"
        };
        string winState = string.Equals(snap.WindowState?.Trim(), "maximized", StringComparison.OrdinalIgnoreCase)
            ? "maximized"
            : "normal";
        string flyoutSort = snap.FlyoutSortBy?.Trim().ToLowerInvariant() switch
        {
            "mem" => "mem",
            "commit" => "commit",
            "disk" => "disk",
            "net" => "net",
            _ => "cpu"
        };
        string search = snap.Search ?? "";
        if (search.Length > 128) search = search[..128];

        return snap with
        {
            Surface = surface,
            WindowState = winState,
            FlyoutSortBy = flyoutSort,
            Search = search,
            Category = string.IsNullOrWhiteSpace(snap.Category) ? "all" : snap.Category.Trim(),
            ClusterFilter = snap.ClusterFilter ?? "",
            NetDomain = string.IsNullOrWhiteSpace(snap.NetDomain) ? "all" : snap.NetDomain.Trim(),
            NetSearch = (snap.NetSearch ?? "").Length > 128 ? snap.NetSearch![..128] : (snap.NetSearch ?? ""),
            ServiceSearch = (snap.ServiceSearch ?? "").Length > 128 ? snap.ServiceSearch![..128] : (snap.ServiceSearch ?? ""),
            DrawerTab = string.IsNullOrWhiteSpace(snap.DrawerTab) ? "actions" : snap.DrawerTab.Trim(),
            GovernanceSubTab = SettingsStore.NormalizeGovernanceSubTab(snap.GovernanceSubTab),
            HardwareSubTab = (snap.HardwareSubTab ?? "").Trim().ToLowerInvariant() is "all" or "cpu" or "memory" or "gpu" or "disk"
                ? snap.HardwareSubTab!.Trim().ToLowerInvariant()
                : "all",
            CreatedUtcMs = snap.CreatedUtcMs > 0 ? snap.CreatedUtcMs : nowUtcMs
        };
    }

    public static string WriteHandoff(ElevatedHandoffSnapshot snapshot, string? dirOverride = null, long? nowUtcMs = null)
    {
        long now = nowUtcMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string dir = Path.GetFullPath(dirOverride ?? CoreSpecPaths.LocalAppDir);
        Directory.CreateDirectory(dir);
        if (HasReparsePointInPath(dir))
            throw new InvalidOperationException("Refusing to write handoff state through reparse point.");

        string token = Guid.NewGuid().ToString("N");
        string targetPath = Path.Combine(dir, $"handoff-{token}.json");
        var norm = NormalizeSnapshot(snapshot with { CreatedUtcMs = now }, now);
        string json = JsonSerializer.Serialize(norm, JsonOpts);

        using var fs = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var sw = new StreamWriter(fs, new UTF8Encoding(false));
        sw.Write(json);
        return token;
    }

    public static ElevatedHandoffSnapshot? ConsumeHandoff(string? token, string? dirOverride = null, long? nowUtcMs = null)
    {
        if (!IsValidToken(token))
            return null;

        string dir = Path.GetFullPath(dirOverride ?? CoreSpecPaths.LocalAppDir);
        string targetPath = Path.Combine(dir, $"handoff-{token}.json");
        if (!File.Exists(targetPath) || HasReparsePointInPath(targetPath))
            return null;

        ElevatedHandoffSnapshot? parsed = null;
        try
        {
            string json = File.ReadAllText(targetPath, Encoding.UTF8);
            parsed = JsonSerializer.Deserialize<ElevatedHandoffSnapshot>(json, JsonOpts);
        }
        catch
        {
            parsed = null;
        }
        finally
        {
            try { File.Delete(targetPath); } catch { }
        }

        if (parsed == null) return null;
        long now = nowUtcMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long age = now - parsed.CreatedUtcMs;
        if (parsed.CreatedUtcMs <= 0 || age > HandoffTtlMs || age < -5000)
            return null;

        return NormalizeSnapshot(parsed, now);
    }

    public static void DeleteHandoff(string? token, string? dirOverride = null)
    {
        if (!IsValidToken(token)) return;
        try
        {
            string dir = Path.GetFullPath(dirOverride ?? CoreSpecPaths.LocalAppDir);
            string targetPath = Path.Combine(dir, $"handoff-{token}.json");
            if (File.Exists(targetPath) && !HasReparsePointInPath(targetPath))
                File.Delete(targetPath);
        }
        catch
        {
        }
    }

    public static void WriteTakeover(AutostartTakeoverSnapshot snapshot, string? dirOverride = null, long? nowUtcMs = null)
    {
        long now = nowUtcMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string dir = Path.GetFullPath(dirOverride ?? CoreSpecPaths.LocalAppDir);
        Directory.CreateDirectory(dir);
        if (HasReparsePointInPath(dir)) return;

        string targetPath = Path.Combine(dir, "autostart-takeover.json");
        string tmpPath = targetPath + ".tmp";
        var norm = snapshot with
        {
            Surface = "console",
            WindowState = string.Equals(snapshot.WindowState, "maximized", StringComparison.OrdinalIgnoreCase) ? "maximized" : "normal",
            CreatedUtcMs = now
        };
        File.WriteAllText(tmpPath, JsonSerializer.Serialize(norm, JsonOpts), new UTF8Encoding(false));
        File.Move(tmpPath, targetPath, overwrite: true);
    }

    public static AutostartTakeoverSnapshot? ConsumeTakeover(string? dirOverride = null, long? nowUtcMs = null)
    {
        string dir = Path.GetFullPath(dirOverride ?? CoreSpecPaths.LocalAppDir);
        string targetPath = Path.Combine(dir, "autostart-takeover.json");
        if (!File.Exists(targetPath) || HasReparsePointInPath(targetPath))
            return null;

        AutostartTakeoverSnapshot? parsed = null;
        try
        {
            string json = File.ReadAllText(targetPath, Encoding.UTF8);
            parsed = JsonSerializer.Deserialize<AutostartTakeoverSnapshot>(json, JsonOpts);
        }
        catch
        {
            parsed = null;
        }
        finally
        {
            try { File.Delete(targetPath); } catch { }
        }

        if (parsed == null) return null;
        long now = nowUtcMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long age = now - parsed.CreatedUtcMs;
        if (parsed.CreatedUtcMs <= 0 || age > TakeoverTtlMs || age < -5000)
            return null;

        return parsed;
    }

    public static int CleanupExpiredHandoffs(string? dirOverride = null, long? nowUtcMs = null)
    {
        int removed = 0;
        try
        {
            string dir = Path.GetFullPath(dirOverride ?? CoreSpecPaths.LocalAppDir);
            if (!Directory.Exists(dir) || HasReparsePointInPath(dir)) return 0;

            long now = nowUtcMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (string file in Directory.EnumerateFiles(dir, "handoff-*.json"))
            {
                if (TryDeleteIfStale(file, now)) removed++;
            }

            string takeover = Path.Combine(dir, "autostart-takeover.json");
            if (File.Exists(takeover) && TryDeleteIfStale(takeover, now)) removed++;

            foreach (string file in Directory.EnumerateFiles(dir, "taskop-*.json"))
            {
                if (TryDeleteIfStale(file, now)) removed++;
            }
        }
        catch
        {
        }
        return removed;
    }

    private static bool TryDeleteIfStale(string path, long nowUtcMs)
    {
        try
        {
            var lastWriteMs = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero).ToUnixTimeMilliseconds();
            if (nowUtcMs - lastWriteMs > StaleCleanupAgeMs)
            {
                File.Delete(path);
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    public static (int X, int Y, int W, int H) ClampWindowBoundsToScreens(
        int x,
        int y,
        int w,
        int h,
        IReadOnlyList<ScreenWorkRect> workingAreas)
    {
        if (workingAreas == null || workingAreas.Count == 0 || w <= 0 || h <= 0)
            return (x, y, Math.Max(320, w), Math.Max(240, h));

        int cx = x + w / 2;
        int cy = y + h / 2;

        // Pick working area containing center, or nearest by Euclidean distance to center
        ScreenWorkRect target = workingAreas[0];
        long bestDist = long.MaxValue;
        foreach (var wa in workingAreas)
        {
            if (cx >= wa.Left && cx < wa.Right && cy >= wa.Top && cy < wa.Bottom)
            {
                target = wa;
                break;
            }
            int clampedX = Math.Clamp(cx, wa.Left, Math.Max(wa.Left, wa.Right - 1));
            int clampedY = Math.Clamp(cy, wa.Top, Math.Max(wa.Top, wa.Bottom - 1));
            long dx = cx - clampedX;
            long dy = cy - clampedY;
            long dist = dx * dx + dy * dy;
            if (dist < bestDist)
            {
                bestDist = dist;
                target = wa;
            }
        }

        int outW = Math.Clamp(w, Math.Min(640, target.Width), Math.Max(320, target.Width));
        int outH = Math.Clamp(h, Math.Min(480, target.Height), Math.Max(240, target.Height));
        int outX = Math.Clamp(x, target.Left, Math.Max(target.Left, target.Right - outW));
        int outY = Math.Clamp(y, target.Top, Math.Max(target.Top, target.Bottom - outH));
        return (outX, outY, outW, outH);
    }
}
