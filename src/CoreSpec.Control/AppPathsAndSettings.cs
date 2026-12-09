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
}

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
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
                        return Normalize(loaded);
                }
            }
            catch
            {
            }
            return new AppSettings();
        }
    }

    public AppSettings Save(AppSettings settings)
    {
        lock (_lock)
        {
            var normalized = Normalize(settings);
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tmp = _path + ".tmp";
            string json = JsonSerializer.Serialize(normalized, JsonOpts);
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _path, overwrite: true);
            return normalized;
        }
    }

    private static AppSettings Normalize(AppSettings s)
    {
        if (s.Palette != "telemetry" && s.Palette != "gold") s.Palette = "telemetry";
        if (s.Theme != "dark" && s.Theme != "light") s.Theme = "dark";
        if (s.A11y != "standard" && s.A11y != "color-vision") s.A11y = "standard";
        if (s.TrayStyle is not ("bars" or "rings" or "matrix" or "digits")) s.TrayStyle = "bars";
        if (s.L2IdleDisposeSec != -1) s.L2IdleDisposeSec = Math.Clamp(s.L2IdleDisposeSec, 0, 600);
        return s;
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
