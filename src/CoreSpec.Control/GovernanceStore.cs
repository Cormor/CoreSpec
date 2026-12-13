using System.IO.Enumeration;
using System.Text.Json;
using CoreSpec.Telemetry;

namespace CoreSpec.Control;

// Shared by configuration and recovery. Never truncate an existing temporary file:
// the parent directory may be writable by a lower-integrity process.
internal static class GovernanceFile
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };
    private const int MaxBytes = 8 * 1024 * 1024;

    internal static void Guard(string path)
    {
        if (HandoffStateStore.HasReparsePointInPath(path) || new FileInfo(path).LinkTarget != null)
            throw new UnauthorizedAccessException("治理数据路径含重解析点。");
    }

    internal static T Read<T>(string path) where T : class, new()
    {
        Guard(path);
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > MaxBytes) throw new InvalidDataException("治理数据超出大小限制。");
            return JsonSerializer.Deserialize<T>(file, Json) ?? throw new InvalidDataException("治理数据为空。");
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    internal static void Commit<T>(string path, T value)
    {
        Guard(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Guard(temp);
        bool created = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(file, value, Json);
                if (file.Length > MaxBytes) throw new InvalidDataException("治理数据超出大小限制。");
                file.Flush(flushToDisk: true);
            }
            Guard(temp);
            Guard(path);
            File.Move(temp, path, overwrite: true);
            created = false;
        }
        finally
        {
            if (created && !HandoffStateStore.HasReparsePointInPath(temp)) File.Delete(temp);
        }
    }
}

public sealed class GovernanceStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private long _revision;
    public long Revision => Interlocked.Read(ref _revision);
    public string? LastLoadError { get; private set; }

    public GovernanceStore(string? path = null) =>
        _path = Path.GetFullPath(path ?? Path.Combine(CoreSpecPaths.UserConfigDir, "governance.json"));

    public GovernanceConfig Load()
    {
        lock (_gate)
        {
            GovernanceConfig config;
            try
            {
                config = NormalizeAndValidate(GovernanceFile.Read<GovernanceConfig>(_path));
                LastLoadError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidDataException or ArgumentException or NotSupportedException)
            {
                // Invalid input never enables automation or overwrites the original file.
                LastLoadError = ex.GetType().Name;
                config = new();
            }
            Interlocked.Increment(ref _revision);
            return config;
        }
    }

    public GovernanceConfig Save(GovernanceConfig config)
    {
        lock (_gate)
        {
            var normalized = NormalizeAndValidate(config);
            GovernanceFile.Commit(_path, normalized);
            LastLoadError = null;
            Interlocked.Increment(ref _revision);
            return normalized;
        }
    }

    public static bool IsProtectedName(string name)
    {
        var file = Path.GetFileName(name).TrimEnd(' ', '.');
        return ProcessClassifier.IsStaticL3(uint.MaxValue, file) ||
            ProcessClassifier.IsRestartableShellL1(file) ||
            file.Equals("CoreSpec.exe", StringComparison.OrdinalIgnoreCase) ||
            file.Equals(Path.GetFileName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase);
    }

    internal static string FullExePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.Length < 4 || path[1] != ':' || path.AsSpan(2).Contains(':') ||
            path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.Contains('*') || path.Contains('?') ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请指定完整的本地 .exe 路径。");
        return Path.GetFullPath(path);
    }

    private static string Choice(string? value, params string[] valid)
    {
        var key = value?.Trim().ToLowerInvariant();
        return key != null && valid.Contains(key) ? key : throw new ArgumentException("不支持的治理规则选项。");
    }

    private static double Limit(double value, double min, double max) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : throw new ArgumentException("阈值必须为有限数。");

    private static int Duration(int seconds) => Math.Clamp(seconds, 1, 86_400);
    private static int Cooldown(int seconds) => Math.Clamp(seconds, 0, 86_400);

    public static GovernanceConfig NormalizeAndValidate(GovernanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Version != 1) throw new InvalidDataException("不支持的治理配置版本。");
        var pb = config.ProBalance ?? new();
        var trim = config.SmartTrim ?? new();
        var mode = config.PerformanceMode ?? new();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = config with
        {
            ProBalance = pb with
            {
                CpuTotalThresholdPct = Limit(pb.CpuTotalThresholdPct, 1, 100),
                ProcessCpuThresholdPct = Limit(pb.ProcessCpuThresholdPct, 0.01, 100),
                RestoreTotalThresholdPct = Limit(pb.RestoreTotalThresholdPct, 0, Limit(pb.CpuTotalThresholdPct, 1, 100)),
                TriggerHoldSec = Duration(pb.TriggerHoldSec),
                RestoreHoldSec = Duration(pb.RestoreHoldSec),
                CooldownSec = Cooldown(pb.CooldownSec),
                Action = Choice(pb.Action, "below_normal", "idle", "ecore", "both")
            },
            SmartTrim = trim with
            {
                RamThresholdPct = Limit(trim.RamThresholdPct, 1, 100),
                MinWorkingSetMb = Math.Clamp(trim.MinWorkingSetMb, 1, 16_777_216),
                CooldownMin = Math.Clamp(trim.CooldownMin, 1, 1440)
            },
            PerformanceMode = mode with
            {
                TargetPlanGuid = string.IsNullOrWhiteSpace(mode.TargetPlanGuid) ? null :
                    Guid.TryParse(mode.TargetPlanGuid, out var guid) && guid != Guid.Empty
                    ? guid.ToString("D") : throw new ArgumentException("电源方案标识无效。")
            },
            Rules = new(),
            CpuLimiterRules = new(),
            WatchdogRules = new()
        };

        bool NormalizeTarget(GovernanceRule rule)
        {
            rule.Id = rule.Id?.Trim() ?? "";
            if (rule.Id.Length is 0 or > 128 || rule.Id.Any(char.IsControl) || !ids.Add(rule.Id))
                throw new ArgumentException("规则标识为空、过长或重复。");
            rule.MatchMode = Choice(rule.MatchMode, "name", "wildcard", "path");
            rule.Pattern = rule.Pattern?.Trim() ?? "";
            if (rule.MatchMode == "path") rule.Pattern = FullExePath(rule.Pattern);
            else if (rule.Pattern.Length is 0 or > 260 || rule.Pattern.Any(char.IsControl) ||
                     rule.Pattern.IndexOfAny(new[] { '\\', '/', ':', '"' }) >= 0 ||
                     (rule.MatchMode == "name" && rule.Pattern.IndexOfAny(new[] { '*', '?' }) >= 0))
                throw new ArgumentException("进程匹配条件无效。");
            // An actual wildcard can match both protected and valid targets. The engine
            // must re-check the real target before each action.
            return IsProtectedName(rule.Pattern);
        }

        foreach (var original in config.Rules ?? new())
        {
            if (original == null) throw new ArgumentException("进程规则为空。");
            var rule = original with { };
            if (rule.KeepRunning && rule.Disallowed)
                throw new ArgumentException("同一规则不能同时禁止运行和保活。");
            if (NormalizeTarget(rule))
            {
                result.Rules.Add(new ProcessRule { Id = rule.Id, MatchMode = rule.MatchMode,
                    Pattern = rule.Pattern, Enabled = false, ExcludeFromProBalance = true });
                continue;
            }
            if (rule.KeepRunning)
            {
                var path = FullExePath(rule.KeepRunningPath);
                var file = Path.GetFileName(path);
                bool matches = rule.MatchMode switch
                {
                    "path" => path.Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase),
                    "wildcard" => FileSystemName.MatchesSimpleExpression(rule.Pattern, file, ignoreCase: true),
                    _ => file.Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase)
                };
                if (!matches || IsProtectedName(file) || HandoffStateStore.HasReparsePointInPath(path))
                    throw new ArgumentException("保活路径与目标不符、受保护或包含重解析点。");
                rule.KeepRunningPath = path;
            }
            if (rule.CpuPriority != null)
            {
                rule.CpuPriority = rule.CpuPriority.Trim().ToLowerInvariant() switch
                {
                    "belownormal" => "below_normal",
                    "abovenormal" => "above_normal",
                    "low" => "idle",
                    var level => Choice(level, "idle", "below_normal", "normal", "above_normal", "high")
                };
            }
            if (rule.IoPriority is int io) rule.IoPriority = Math.Clamp(io, 0, 3);
            if (rule.MemoryPriority is int mem) rule.MemoryPriority = Math.Clamp(mem, 1, 5);
            if (rule.GpuPriority is int gp)
            {
                if (gp is < 0 or > 3) throw new ArgumentException("永久规则 GPU 优先级仅允许 0 至 3。");
                string targetFile = Path.GetFileName(rule.Pattern).TrimEnd(' ', '.');
                if (ProcessClassifier.IsGpuPriorityProtected(uint.MaxValue, targetFile))
                    throw new ArgumentException("受保护系统进程禁止设置永久 GPU 优先级规则。");
            }
            if (rule.MaxInstances is int max) rule.MaxInstances = max <= 0 ? null : Math.Min(max, 65535);
            if (rule.AffinityMask == 0) rule.AffinityMask = null;
            if (rule.AffinityMask == null) rule.AffinityGroup = null;
            rule.CpuSetMode = Choice(rule.CpuSetMode, "none", "p_cores", "e_cores", "custom");
            rule.CpuSetIds = (rule.CpuSetIds ?? new()).Where(id => id != 0).Distinct().Take(4096).ToList();
            rule.CpuSetIndices = (rule.CpuSetIndices ?? new()).Where(i => i is >= 0 and < 4096).Distinct().ToList();
            if (rule.CpuSetMode == "custom" && rule.CpuSetIds.Count == 0 && rule.CpuSetIndices.Count == 0)
                throw new ArgumentException("自定义 CPU Sets 不能为空。");
            result.Rules.Add(rule);
        }

        foreach (var original in config.CpuLimiterRules ?? new())
        {
            if (original == null) throw new ArgumentException("限流规则为空。");
            var rule = original with
            {
                CpuThresholdPct = Limit(original.CpuThresholdPct, 0.01, 100),
                TriggerSeconds = Duration(original.TriggerSeconds),
                RestrictSeconds = Duration(original.RestrictSeconds),
                CooldownSeconds = Cooldown(original.CooldownSeconds),
                TargetMode = Choice(original.TargetMode, "ecore", "reduce_cores"),
                ReduceCoresBy = Math.Clamp(original.ReduceCoresBy, 1, 63)
            };
            if (NormalizeTarget(rule)) rule.Enabled = false;
            result.CpuLimiterRules.Add(rule);
        }

        foreach (var original in config.WatchdogRules ?? new())
        {
            if (original == null) throw new ArgumentException("看门狗规则为空。");
            var rule = original with
            {
                Metric = Choice(original.Metric, "cpu_pct", "private_ws_mb", "commit_mb", "io_mb_sec", "instance_count"),
                Action = Choice(original.Action, "log", "trim_ws", "lower_priority", "lower_io",
                    "ecore_cpusets", "suspend", "terminate", "restart"),
                TargetIoPriority = original.TargetIoPriority is 0 or 1 ? original.TargetIoPriority
                    : throw new ArgumentException("看门狗 I/O 降档目标仅允许 0（极低）或 1（低）。"),
                DurationSeconds = Duration(original.DurationSeconds),
                CooldownSeconds = Cooldown(original.CooldownSeconds),
                MaxTriggersPerHour = Math.Clamp(original.MaxTriggersPerHour, 1, 3600)
            };
            rule.Threshold = rule.Metric switch
            {
                "cpu_pct" => Limit(rule.Threshold, 0.01, 100),
                "instance_count" => Math.Ceiling(Limit(rule.Threshold, 1, 65535)),
                _ => Limit(rule.Threshold, 0.01, 16_777_216)
            };
            if (NormalizeTarget(rule)) rule.Action = "log";
            result.WatchdogRules.Add(rule);
        }
        return result;
    }
}
