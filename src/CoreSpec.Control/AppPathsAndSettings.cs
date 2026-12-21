using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CoreSpec.Control;

public static class CoreSpecPaths
{
    public static string UserConfigDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".lixing", "corespec");

    public static string SettingsFilePath => Path.Combine(UserConfigDir, "settings.json");
    public static string SuspendedLedgerFilePath => Path.Combine(UserConfigDir, "suspended-ledger.json");
    public static string UpdateTrustDir => Path.Combine(UserConfigDir, "update-trust", "win32-x64-stable");

    public static string LocalAppDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lixing", "CoreSpec");

    public static string LogsDir => Path.Combine(LocalAppDir, "logs");
    public static string UpdatesStageDir => Path.Combine(LocalAppDir, "updates");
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
    public static string LogDirectory => CoreSpecPaths.LogsDir;

    public static string GetWebView2UserDataDir(bool isElevated) =>
        CoreSpecPaths.GetWebView2UserDataDir(isElevated);

    public static IReadOnlyList<string> GetAllWebView2UserDataDirs() =>
        CoreSpecPaths.GetAllWebView2UserDataDirs();
}

public enum SettingsWriteStatus { Saved, SessionOnly, Rejected }

public readonly record struct SettingsWriteResult(AppSettings Settings, SettingsWriteStatus Status);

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

    public string ConfigurationDirectory => Path.GetDirectoryName(Path.GetFullPath(_path))!;

    public SettingsStore(string? path = null)
    {
        _path = path ?? CoreSpecPaths.SettingsFilePath;
    }

    private const int SupportedTableVersion = 2;
    // Recognize a UTF-8 BOM without switching StreamReader to a replacement-character decoder.
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(true, true);
    // Keep serialized snapshots rather than sharing mutable objects with callers.
    private string? _lastGood;
    private string? _session;

    public bool IsSessionOnly
    {
        get { lock (_lock) return _session != null; }
    }

    public AppSettings Load()
    {
        lock (_lock)
        {
            var current = ReadLocked(out var original, out bool migrate);
            if (migrate)
            {
                try { WriteLocked(current, original); }
                catch (Exception ex) when (IsStorageFailure(ex)) { } // A later read retries the migration.
            }
            return current;
        }
    }

    public AppSettings Save(AppSettings settings)
    {
        lock (_lock)
        {
            ReadLocked(out var original, out _);
            var normalized = Normalize(settings);
            if (_session != null)
                _session = JsonSerializer.Serialize(normalized, JsonOpts);
            else
                WriteLocked(normalized, original);
            return normalized;
        }
    }

    public AppSettings Update(Action<AppSettings> mutator) => Update(mutator, out _);

    public AppSettings Update(Action<AppSettings> mutator, out bool persisted)
    {
        var result = UpdateWithResult(mutator);
        persisted = result.Status == SettingsWriteStatus.Saved;
        return result.Settings;
    }

    // The outcome must belong to this edit. A later read can switch modes,
    // including the recovery read after a rejected atomic replacement.
    public SettingsWriteResult UpdateWithResult(Action<AppSettings> mutator)
    {
        lock (_lock)
        {
            var current = ReadLocked(out var original, out _);
            mutator(current);
            var normalized = Normalize(current);
            if (_session != null)
            {
                _session = JsonSerializer.Serialize(normalized, JsonOpts);
                return new(normalized, SettingsWriteStatus.SessionOnly);
            }
            try
            {
                WriteLocked(normalized, original);
                return new(normalized, SettingsWriteStatus.Saved);
            }
            catch (Exception ex) when (IsStorageFailure(ex))
            {
                // A readable file that could not be written is not a session-only configuration.
                // Re-read in case another writer won; never report the rejected edit as current.
                return new(ReadLocked(out _, out _), SettingsWriteStatus.Rejected);
            }
        }
    }

    private static bool IsStorageFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or JsonException or ArgumentException or NotSupportedException;

    private static AppSettings Decode(string json) =>
        JsonSerializer.Deserialize<AppSettings>(json, JsonOpts) ?? throw new JsonException("配置根值不能为空");

    private AppSettings ReadLocked(out string? original, out bool migrate)
    {
        original = null;
        migrate = false;
        try
        {
            // File.Exists also returns false on access errors; do not infer absence from it.
            string json = File.ReadAllText(_path, StrictUtf8);
            var loaded = Decode(json);
            if (loaded.TablePrefsVersion > SupportedTableVersion)
            {
                _session ??= json;
                return Normalize(Decode(_session));
            }

            original = json;
            _lastGood = json;
            _session = null;
            migrate = (string.Equals(loaded.Palette, "gold", StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(loaded.Theme, "light", StringComparison.OrdinalIgnoreCase)) ||
                      loaded.TablePrefsVersion < SupportedTableVersion;
            return Normalize(loaded);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            _session = _lastGood = null;
            return Normalize(new AppSettings());
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            _session ??= _lastGood ?? "{}";
            return Normalize(Decode(_session));
        }
    }

    private void WriteLocked(AppSettings normalized, string? original)
    {
        string json = SerializePreservingExtensions(normalized, original);
        if (json == original) return;
        string directory = ConfigurationDirectory;
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, $".corespec-settings-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(StrictUtf8.GetBytes(json));
            }
            if (original != null && File.ReadAllText(_path, StrictUtf8) != original)
                throw new IOException("配置已由其他程序修改");
            File.Move(temp, _path, overwrite: original != null);
            created = false;
            _lastGood = json;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temp); } catch (Exception ex) when (IsStorageFailure(ex)) { }
            }
        }
    }

    // Extension data belongs on disk only: AppSettings is also serialized directly into WebView2.
    private static string SerializePreservingExtensions(AppSettings settings, string? original)
    {
        if (original == null) return JsonSerializer.Serialize(settings, JsonOpts);
        var old = JsonNode.Parse(original)!.AsObject();
        var next = JsonSerializer.SerializeToNode(settings, JsonOpts)!.AsObject();
        CopyExtensions(old, next);
        CopyExtensions(old["workspace"] as JsonObject, next["workspace"]!.AsObject());
        if (old["tablePrefs"] is JsonObject tables)
        {
            foreach (var table in tables)
            {
                if (table.Value is not JsonObject prior || next["tablePrefs"]![table.Key] is not JsonObject updated)
                    continue;
                CopyExtensions(prior, updated);
                if (prior["columns"] is not JsonArray columns) continue;
                var byId = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in updated["columns"]!.AsArray())
                    if (item is JsonObject column)
                        byId[column["id"]!.GetValue<string>()] = column;
                foreach (var item in columns)
                    if (item is JsonObject column && column["id"]?.GetValue<string>() is string id &&
                        byId.TryGetValue(id.Trim(), out var match))
                        CopyExtensions(column, match);
            }
        }
        return next.ToJsonString(JsonOpts);
    }

    private static void CopyExtensions(JsonObject? original, JsonObject updated)
    {
        if (original == null) return;
        foreach (var entry in original)
        {
            if (!updated.ContainsKey(entry.Key))
                updated[entry.Key] = entry.Value == null ? null : JsonNode.Parse(entry.Value.ToJsonString());
        }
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

        int incomingVersion = s.TablePrefsVersion;
        s.TablePrefs = NormalizeTablePrefs(s.TablePrefs);
        if (incomingVersion < SupportedTableVersion)
        {
            MigrateLegacyTablePrefsV1ToV2(s.TablePrefs);
        }
        s.TablePrefsVersion = SupportedTableVersion;

        s.NetTraceMode = NormalizeNetTraceMode(s.NetTraceMode);
        s.NetRateUnit = NormalizeNetRateUnit(s.NetRateUnit);
        s.SampleIntervalMs = NormalizeSampleIntervalMs(s.SampleIntervalMs);
        s.OverviewHeaderMode = NormalizeOverviewHeaderMode(s.OverviewHeaderMode);
        s.OverviewHeaderHeightPx = NormalizeOverviewHeaderHeightPx(s.OverviewHeaderHeightPx);
        s.ThemeFollowMode = NormalizeThemeFollowMode(s.ThemeFollowMode);
        s.Workspace = NormalizeWorkspaceState(s.Workspace);
        return s;
    }

    public static int NormalizeSampleIntervalMs(int intervalMs) =>
        intervalMs <= 0 ? 1000 : Math.Clamp(intervalMs, 100, 5000);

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

    public static string NormalizeGovernanceSubTab(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "rules" => "rules", "automation" => "automation", "logs" => "logs", _ => "overview"
        };

    public static WorkspaceState NormalizeWorkspaceState(WorkspaceState? ws)
    {
        var w = ws ?? new WorkspaceState();
        var res = new WorkspaceState();

        bool validRect =
            w.WindowWidth.HasValue && w.WindowHeight.HasValue &&
            w.WindowWidth.Value > 0 && w.WindowHeight.Value > 0 &&
            (!w.WindowX.HasValue || w.WindowX.Value > -30_000) &&
            (!w.WindowY.HasValue || w.WindowY.Value > -30_000);

        if (validRect)
        {
            res.WindowX = w.WindowX;
            res.WindowY = w.WindowY;
            res.WindowWidth = Math.Clamp(w.WindowWidth!.Value, 480, 16384);
            res.WindowHeight = Math.Clamp(w.WindowHeight!.Value, 320, 16384);
        }

        res.WindowState = string.Equals(w.WindowState?.Trim(), "maximized", StringComparison.OrdinalIgnoreCase)
            ? "maximized"
            : "normal";

        string av = (w.ActiveView ?? "").Trim().ToLowerInvariant();
        res.ActiveView = av is "overview" or "hardware" or "network" or "startup" or "governance" or "settings" or "about"
            ? av
            : "overview";

        res.GovernanceSubTab = NormalizeGovernanceSubTab(w.GovernanceSubTab);
        string hst = (w.HardwareSubTab ?? "").Trim().ToLowerInvariant();
        res.HardwareSubTab = hst is "all" or "cpu" or "memory" or "gpu" or "disk"
            ? hst
            : "all";

        string dvm = (w.DiskViewMode ?? "").Trim().ToLowerInvariant();
        res.DiskViewMode = dvm == "logical" ? "logical" : "physical";

        res.RailCollapsed = w.RailCollapsed;

        string cf = (w.ClusterFilter ?? "").Trim().ToUpperInvariant();
        res.ClusterFilter = cf switch
        {
            "P" => "P",
            "E" => "E",
            _ => "all"
        };

        res.CoreFilterIndex = w.CoreFilterIndex.HasValue && w.CoreFilterIndex.Value >= 0
            ? w.CoreFilterIndex.Value
            : null;

        res.CameraYaw = w.CameraYaw.HasValue && double.IsFinite(w.CameraYaw.Value) ? w.CameraYaw.Value : null;
        res.CameraPitch = w.CameraPitch.HasValue && double.IsFinite(w.CameraPitch.Value)
            ? Math.Clamp(w.CameraPitch.Value, -1.5, 1.5)
            : null;
        res.CameraZoom = w.CameraZoom.HasValue && double.IsFinite(w.CameraZoom.Value)
            ? Math.Clamp(w.CameraZoom.Value, 0.4, 3.5)
            : null;

        string tm = (w.TimelineMetric ?? "").Trim().ToLowerInvariant();
        res.TimelineMetric = tm is "cpu" or "mem" or "disk" or "net" ? tm : "cpu";

        string pc = (w.ProcessCategory ?? "").Trim().ToLowerInvariant();
        res.ProcessCategory = string.IsNullOrEmpty(pc) ? "all" : pc;

        res.ProcessSearch = NormalizeBoundedText(w.ProcessSearch, 256);

        string nd = (w.NetDomain ?? "").Trim().ToUpperInvariant();
        res.NetDomain = nd is "ALL" or "LOOPBACK" or "LAN" or "WAN" or "LISTEN" ? nd : "ALL";

        res.NetSearch = NormalizeBoundedText(w.NetSearch, 256);
        res.ServiceSearch = NormalizeBoundedText(w.ServiceSearch, 256);
        res.AboutTechExpanded = w.AboutTechExpanded;

        string dt = (w.DrawerTab ?? "").Trim();
        res.DrawerTab = string.IsNullOrEmpty(dt) ? "overview" : dt;

        string fs = (w.FlyoutSortBy ?? "").Trim().ToLowerInvariant();
        res.FlyoutSortBy = fs is "cpu" or "mem" or "commit" or "disk" or "net" ? fs : "cpu";
        res.FlyoutPinned = w.FlyoutPinned;

        if (w.FlyoutX.HasValue && w.FlyoutY.HasValue &&
            w.FlyoutX.Value > -30_000 && w.FlyoutX.Value < 30_000 &&
            w.FlyoutY.Value > -30_000 && w.FlyoutY.Value < 30_000)
        {
            res.FlyoutX = w.FlyoutX.Value;
            res.FlyoutY = w.FlyoutY.Value;
        }
        return res;
    }

    private static string NormalizeBoundedText(string? s, int maxLen)
    {
        if (string.IsNullOrEmpty(s)) return "";
        string trimmed = s.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen];
    }

    private static readonly Dictionary<string, Dictionary<string, int>> V11DefaultTableWidths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["process"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = 192, ["pid"] = 74, ["cpu"] = 112, ["mem"] = 84, ["commit"] = 140,
            ["disk"] = 88, ["netTotal"] = 114, ["netConns"] = 152, ["ruleBadge"] = 120,
            ["spark"] = 72, ["cpuUtil"] = 86, ["workingSet"] = 92, ["commitRatio"] = 84,
            ["ioRead"] = 92, ["ioWrite"] = 92, ["netDown"] = 96, ["netUp"] = 96,
            ["netLoopback"] = 96, ["threads"] = 72, ["handles"] = 78, ["status"] = 78,
            ["risk"] = 88, ["priority"] = 82, ["startTime"] = 112, ["ppid"] = 68,
            ["publisher"] = 148, ["services"] = 156, ["exePath"] = 220
        },
        ["networkConn"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["processName"] = 168, ["pid"] = 68, ["protocol"] = 68, ["state"] = 102, ["domain"] = 86,
            ["downBytesSec"] = 94, ["upBytesSec"] = 94, ["localEndpoint"] = 176, ["remoteEndpoint"] = 186
        },
        ["hwCores"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["label"] = 92, ["cluster"] = 78, ["totalPct"] = 76, ["userPct"] = 68, ["kernelPurePct"] = 68,
            ["dpcPct"] = 64, ["isrPct"] = 64, ["freqMhz"] = 94, ["tempC"] = 70
        },
        ["hwDisks"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["drive"] = 110, ["readMbSec"] = 96, ["writeMbSec"] = 96, ["iops"] = 72,
            ["latencyMs"] = 84, ["queueDepth"] = 68, ["capacity"] = 140
        },
        ["startup"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = 240, ["scope"] = 96, ["status"] = 76, ["actions"] = 88
        },
        ["services"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = 240, ["pid"] = 72, ["status"] = 84, ["actions"] = 96
        },
        ["spikes"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["time"] = 92, ["type"] = 74, ["summary"] = 210, ["process"] = 140
        }
    };

    private static readonly Dictionary<string, int> V12ProcessDefaultWidths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = 220, ["pid"] = 68, ["cpu"] = 112, ["mem"] = 88, ["commit"] = 94,
        ["disk"] = 96, ["netTotal"] = 104, ["netConns"] = 148
    };

    private static void MigrateLegacyTablePrefsV1ToV2(Dictionary<string, TablePref> prefs)
    {
        foreach (var kv in prefs)
        {
            var pref = kv.Value;
            if (pref == null || pref.Columns.Count == 0 || pref.WidthsCustomized) continue;
            if (!V11DefaultTableWidths.TryGetValue(kv.Key, out var v11Map)) continue;

            bool allMatchV11Defaults = true;
            foreach (var col in pref.Columns)
            {
                if (v11Map.TryGetValue(col.Id, out int expectedV11) && col.WidthPx != expectedV11)
                {
                    allMatchV11Defaults = false;
                    break;
                }
            }

            if (allMatchV11Defaults)
            {
                if (kv.Key.Equals("process", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var col in pref.Columns)
                    {
                        if (V12ProcessDefaultWidths.TryGetValue(col.Id, out int v12Width))
                            col.WidthPx = v12Width;
                    }
                }
                pref.WidthsCustomized = false;
            }
            else
            {
                pref.WidthsCustomized = true;
            }
        }
    }

    public static TablePref NormalizeTablePref(TablePref? pref)
    {
        var result = new TablePref
        {
            SortBy = pref?.SortBy?.Trim() ?? "",
            SortDesc = pref?.SortDesc ?? true,
            WidthsCustomized = pref?.WidthsCustomized ?? false,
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
            int width = Math.Clamp(col.WidthPx, 44, 800);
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
