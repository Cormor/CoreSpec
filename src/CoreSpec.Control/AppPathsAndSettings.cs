using System.Text;
using System.Text.Json;

namespace CoreSpec.Control;

public static class CoreSpecPaths
{
    public static string UserConfigDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".lixing", "corespec");

    public static string SettingsFilePath => Path.Combine(UserConfigDir, "settings.json");
    public static string SuspendedLedgerFilePath => Path.Combine(UserConfigDir, "suspended-ledger.json");

    public static string LocalAppDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lixing", "CoreSpec");

    public static string LogsDir => Path.Combine(LocalAppDir, "logs");
    public static string WebView2UserDataDir => Path.Combine(LocalAppDir, "WebView2");
    public static string WebView2ElevatedUserDataDir => Path.Combine(LocalAppDir, "WebView2-Elevated");
    public static string AutostartTakeoverFilePath => Path.Combine(LocalAppDir, "autostart-takeover.json");

    public static string HandoffFilePath(string token) => Path.Combine(LocalAppDir, $"handoff-{token}.json");
    public static string TaskOpResultFilePath(string token) => Path.Combine(LocalAppDir, $"taskop-{token}.json");

    public static string GetWebView2UserDataDir(bool isElevated) =>
        isElevated ? WebView2ElevatedUserDataDir : WebView2UserDataDir;

    public static IReadOnlyList<string> GetAllWebView2UserDataDirs() =>
        new[] { WebView2UserDataDir, WebView2ElevatedUserDataDir };
}

public static class AppPaths
{
    public static string GetWebView2UserDataDir(bool isElevated) =>
        CoreSpecPaths.GetWebView2UserDataDir(isElevated);

    public static IReadOnlyList<string> GetAllWebView2UserDataDirs() =>
        CoreSpecPaths.GetAllWebView2UserDataDirs();
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly HashSet<string> PrimaryIdColumnIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "name", "proc", "core", "drive", "col0", "label", "processName", "time"
    };

    private readonly string _path;
    private readonly object _lock = new();

    public SettingsStore(string? path = null)
    {
        _path = path ?? CoreSpecPaths.SettingsFilePath;
    }

    public AppSettings Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_path))
                {
                    string json = File.ReadAllText(_path, Encoding.UTF8);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                    if (loaded != null)
                    {
                        bool needsGoldLightMigration =
                            string.Equals(loaded.Palette, "gold", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(loaded.Theme, "light", StringComparison.OrdinalIgnoreCase);

                        var normalized = Normalize(loaded);

                        if (needsGoldLightMigration)
                        {
                            try
                            {
                                WriteLocked(normalized);
                            }
                            catch
                            {
                            }
                        }

                        return normalized;
                    }
                }
            }
            catch
            {
            }
            return Normalize(new AppSettings());
        }
    }

    public AppSettings Save(AppSettings settings)
    {
        lock (_lock)
        {
            var normalized = Normalize(settings);
            WriteLocked(normalized);
            return normalized;
        }
    }

    private void WriteLocked(AppSettings normalized)
    {
        string? dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tmp = _path + ".tmp";
        string json = JsonSerializer.Serialize(normalized, JsonOpts);
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, _path, overwrite: true);
    }

    public static AppSettings Normalize(AppSettings s)
    {
        // Legacy gold + light automatic lossless migration to telemetry + light (§2.1.4)
        if (string.Equals(s.Palette, "gold", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(s.Theme, "light", StringComparison.OrdinalIgnoreCase))
        {
            s.Palette = "telemetry";
            s.Theme = "light";
        }

        s.Palette = string.Equals(s.Palette, "gold", StringComparison.OrdinalIgnoreCase) ? "gold" : "telemetry";
        s.Theme = string.Equals(s.Theme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
        if (s.Palette == "gold" && s.Theme == "light")
        {
            s.Palette = "telemetry";
        }

        s.A11y = string.Equals(s.A11y, "color-vision", StringComparison.OrdinalIgnoreCase) ? "color-vision" : "standard";
        if (s.TrayStyle is not ("bars" or "rings" or "matrix" or "digits")) s.TrayStyle = "bars";
        if (s.L2IdleDisposeSec != -1) s.L2IdleDisposeSec = Math.Clamp(s.L2IdleDisposeSec, 0, 600);

        s.TablePrefsVersion = s.TablePrefsVersion < 1 ? 1 : s.TablePrefsVersion;
        s.TablePrefs = NormalizeTablePrefs(s.TablePrefs);
        s.NetTraceMode = NormalizeNetTraceMode(s.NetTraceMode);
        s.NetRateUnit = NormalizeNetRateUnit(s.NetRateUnit);
        s.SampleIntervalMs = NormalizeSampleIntervalMs(s.SampleIntervalMs);
        s.OverviewHeaderMode = NormalizeOverviewHeaderMode(s.OverviewHeaderMode);
        s.OverviewHeaderHeightPx = NormalizeOverviewHeaderHeightPx(s.OverviewHeaderHeightPx);
        s.ThemeFollowMode = NormalizeThemeFollowMode(s.ThemeFollowMode);
        return s;
    }

    public static int NormalizeSampleIntervalMs(int intervalMs) => intervalMs switch
    {
        <= 1500 => 1000,
        <= 3500 => 2000,
        _ => 5000
    };

    public static string NormalizeOverviewHeaderMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode)) return "auto";
        string m = mode.Trim().ToLowerInvariant();
        return m is "auto" or "standard" or "compact" or "collapsed" ? m : "auto";
    }

    public static int NormalizeOverviewHeaderHeightPx(int heightPx) =>
        Math.Clamp(heightPx, 148, 360);

    public static string NormalizeNetTraceMode(string? mode) =>
        string.Equals(mode?.Trim(), "always_on", StringComparison.OrdinalIgnoreCase) ? "always_on" : "tier1_only";

    public static string NormalizeNetRateUnit(string? unit) =>
        string.Equals(unit?.Trim(), "bits", StringComparison.OrdinalIgnoreCase) ? "bits" : "bytes";

    public static string NormalizeThemeFollowMode(string? mode) =>
        string.Equals(mode?.Trim(), "system", StringComparison.OrdinalIgnoreCase) ? "system" : "manual";

    public static bool IsPrimaryIdColumn(string? colId) =>
        !string.IsNullOrWhiteSpace(colId) && PrimaryIdColumnIds.Contains(colId.Trim());

    public static TablePref NormalizeTablePref(TablePref? pref)
    {
        var result = new TablePref
        {
            SortBy = pref?.SortBy?.Trim() ?? "",
            SortDesc = pref?.SortDesc ?? true,
            Columns = new List<ColumnPref>()
        };

        if (pref?.Columns == null || pref.Columns.Count == 0)
            return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var col in pref.Columns)
        {
            if (col == null || string.IsNullOrWhiteSpace(col.Id)) continue;
            string id = col.Id.Trim();
            if (!seen.Add(id)) continue;

            bool visible = IsPrimaryIdColumn(id) ? true : col.Visible;
            int width = Math.Clamp(col.WidthPx, 48, 600);
            int order = Math.Max(0, col.Order);

            result.Columns.Add(new ColumnPref
            {
                Id = id,
                Visible = visible,
                WidthPx = width,
                Order = order
            });
        }

        return result;
    }

    public static Dictionary<string, TablePref> NormalizeTablePrefs(Dictionary<string, TablePref>? prefs)
    {
        var normalized = new Dictionary<string, TablePref>(StringComparer.Ordinal);
        if (prefs == null) return normalized;

        foreach (var kv in prefs)
        {
            if (string.IsNullOrWhiteSpace(kv.Key)) continue;
            normalized[kv.Key.Trim()] = NormalizeTablePref(kv.Value);
        }
        return normalized;
    }

    public static void MergeTablePrefs(AppSettings target, IReadOnlyDictionary<string, TablePref>? incoming)
    {
        if (target == null || incoming == null || incoming.Count == 0) return;
        target.TablePrefs ??= new Dictionary<string, TablePref>(StringComparer.Ordinal);
        foreach (var kv in incoming)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
            target.TablePrefs[kv.Key.Trim()] = NormalizeTablePref(kv.Value);
        }
    }
}

/// <summary>
/// Thread-safe bounded diagnostic logger (2 MB x 2 rotating files).
/// </summary>
public sealed class BoundedLogger
{
    private const long MaxFileBytes = 2 * 1024 * 1024;
    private readonly string _logPath;
    private readonly string _backupPath;
    private readonly object _lock = new();

    public BoundedLogger(string? logsDir = null)
    {
        string dir = logsDir ?? CoreSpecPaths.LogsDir;
        _logPath = Path.Combine(dir, "corespec.log");
        _backupPath = Path.Combine(dir, "corespec.log.1");
    }

    public string LogFilePath => _logPath;

    public void Info(string category, string message) => Write("INFO", category, message);
    public void Warn(string category, string message) => Write("WARN", category, message);
    public void Error(string category, string message) => Write("ERROR", category, message);

    private void Write(string level, string category, string message)
    {
        lock (_lock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                if (File.Exists(_logPath))
                {
                    var fi = new FileInfo(_logPath);
                    if (fi.Length >= MaxFileBytes)
                    {
                        if (File.Exists(_backupPath)) File.Delete(_backupPath);
                        File.Move(_logPath, _backupPath);
                    }
                }

                string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [{category}] {message}{Environment.NewLine}";
                File.AppendAllText(_logPath, line, new UTF8Encoding(false));
            }
            catch
            {
                // Logging must never crash host app
            }
        }
    }
}
