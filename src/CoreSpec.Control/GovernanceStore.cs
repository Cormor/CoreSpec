using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    internal const int MaxBytes = 8 * 1024 * 1024;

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

    internal static void CopyAtomic(string sourcePath, string destPath)
    {
        Guard(sourcePath);
        Guard(destPath);
        byte[] bytes;
        using (var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (src.Length > MaxBytes) throw new InvalidDataException("治理数据超出大小限制。");
            bytes = new byte[src.Length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = src.Read(bytes, offset, bytes.Length - offset);
                if (read == 0) break;
                offset += read;
            }
            if (offset != bytes.Length) Array.Resize(ref bytes, offset);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        var temp = destPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Guard(temp);
        bool created = false;
        try
        {
            using (var dst = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                dst.Write(bytes, 0, bytes.Length);
                dst.Flush(flushToDisk: true);
            }
            Guard(temp);
            Guard(destPath);
            File.Move(temp, destPath, overwrite: true);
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
    public const int MaxBackupCount = 10;
    private static readonly Regex SafeBackupFileNameRegex = new(
        @"^governance\.(?<ts>\d{8}-\d{6}-\d{3})(?:-(?<seq>\d{1,4}))?\.(?<reason>[a-z0-9_-]{1,24})\.json$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly object _gate = new();
    private int _cachedBackupCount = -1;
    private readonly string _path;
    private readonly string _backupDir;
    private long _revision;

    public long Revision => Interlocked.Read(ref _revision);
    public string? ReadOnlyReason { get; private set; }
    /// <summary>Backward-compatible alias for ReadOnlyReason (Class A hard read-only lock).</summary>
    public string? LastLoadError => ReadOnlyReason;
    public IReadOnlyList<GovernanceLoadIssue> LoadIssues { get; private set; } = Array.Empty<GovernanceLoadIssue>();
    public string FilePath => _path;
    public string BackupDirectory => _backupDir;

    public GovernanceStore(string? path = null)
    {
        _path = Path.GetFullPath(path ?? Path.Combine(CoreSpecPaths.UserConfigDir, "governance.json"));
        _backupDir = Path.Combine(Path.GetDirectoryName(_path)!, "backups");
    }

    public GovernanceConfig Load()
    {
        lock (_gate)
        {
            GovernanceConfig config;
            try
            {
                var raw = GovernanceFile.Read<GovernanceConfig>(_path);
                if (raw.Version > 1)
                {
                    ReadOnlyReason = "future_readonly";
                    LoadIssues = Array.Empty<GovernanceLoadIssue>();
                    Interlocked.Increment(ref _revision);
                    return new();
                }
                if (raw.Version != 1)
                {
                    ReadOnlyReason = "unsupported_version";
                    LoadIssues = Array.Empty<GovernanceLoadIssue>();
                    Interlocked.Increment(ref _revision);
                    return new();
                }

                config = NormalizeAndValidateTolerant(raw, out var issues);
                ReadOnlyReason = null;
                LoadIssues = issues;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidDataException or ArgumentException or NotSupportedException)
            {
                // Class A: Invalid JSON / oversized / reparse point / unsupported version.
                // Never enables automation or overwrites the original file.
                ReadOnlyReason = ex.GetType().Name;
                LoadIssues = Array.Empty<GovernanceLoadIssue>();
                config = new();
            }
            Interlocked.Increment(ref _revision);
            return config;
        }
    }

    public GovernanceConfig Save(GovernanceConfig config) =>
        Save(config, quarantinedSnapshot: null, backupReason: "save");

    public GovernanceConfig Save(
        GovernanceConfig config,
        IReadOnlyDictionary<string, GovernanceRule>? quarantinedSnapshot,
        string backupReason = "save")
    {
        lock (_gate)
        {
            if (ReadOnlyReason != null)
                throw new InvalidDataException($"治理配置处于只读保护态（{ReadOnlyReason}），未覆盖原文件。");

            var normalized = NormalizeAndValidateInternal(config, tolerant: false, quarantinedSnapshot, out var issues);
            TryCreateBackupLocked(backupReason);
            GovernanceFile.Commit(_path, normalized);
            ReadOnlyReason = null;
            LoadIssues = issues;
            Interlocked.Increment(ref _revision);
            return normalized;
        }
    }

    public IReadOnlyList<GovernanceBackupInfo> ListBackups()
    {
        lock (_gate)
        {
            if (!Directory.Exists(_backupDir) || HandoffStateStore.HasReparsePointInPath(_backupDir))
                return Array.Empty<GovernanceBackupInfo>();

            var items = new List<(DateTime SortTime, int Seq, string Name, GovernanceBackupInfo Info)>();
            foreach (var file in Directory.EnumerateFiles(_backupDir, "governance.*.json", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(file);
                var m = SafeBackupFileNameRegex.Match(name);
                if (!m.Success) continue;
                try
                {
                    GovernanceFile.Guard(file);
                    var fi = new FileInfo(file);
                    if (!fi.Exists || fi.Length > GovernanceFile.MaxBytes) continue;
                    var parsed = GovernanceFile.Read<GovernanceConfig>(file);
                    DateTime createdUtc = ParseBackupTimestamp(m.Groups["ts"].Value, fi.LastWriteTimeUtc);
                    int seq = ParseBackupSequence(m);
                    string reason = m.Groups["reason"].Value.ToLowerInvariant();
                    var info = new GovernanceBackupInfo(
                        Id: name,
                        CreatedUtcIso: createdUtc.ToString("O", CultureInfo.InvariantCulture),
                        Reason: reason,
                        RuleCount: parsed.Rules?.Count ?? 0,
                        LimiterCount: parsed.CpuLimiterRules?.Count ?? 0,
                        WatchdogCount: parsed.WatchdogRules?.Count ?? 0,
                        SizeBytes: fi.Length);
                    items.Add((createdUtc, seq, name, info));
                }
                catch
                {
                    // Ignore corrupted or inaccessible backup snapshots during listing.
                }
            }

            var resultList = items
                .OrderByDescending(x => x.SortTime)
                .ThenByDescending(x => x.Seq)
                .ThenByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Take(MaxBackupCount)
                .Select(x => x.Info)
                .ToArray();
            _cachedBackupCount = resultList.Length;
            return resultList;
        }
    }

    public int GetBackupCount()
    {
        lock (_gate)
        {
            if (_cachedBackupCount >= 0) return _cachedBackupCount;
            _cachedBackupCount = CountBackupFilesLocked();
            return _cachedBackupCount;
        }
    }

    private int CountBackupFilesLocked()
    {
        if (!Directory.Exists(_backupDir) || HandoffStateStore.HasReparsePointInPath(_backupDir))
            return 0;
        int count = 0;
        foreach (var file in Directory.EnumerateFiles(_backupDir, "governance.*.json", SearchOption.TopDirectoryOnly))
        {
            if (SafeBackupFileNameRegex.IsMatch(Path.GetFileName(file)))
                count++;
        }
        return Math.Min(count, MaxBackupCount);
    }

    public GovernanceConfig RollbackBackup(string backupId)
    {
        lock (_gate)
        {
            string safeId = ValidateBackupId(backupId);
            if (HandoffStateStore.HasReparsePointInPath(_backupDir))
                throw new UnauthorizedAccessException("治理备份目录含重解析点。");

            string fullBackupPath = Path.GetFullPath(Path.Combine(_backupDir, safeId));
            string expectedDir = Path.GetFullPath(_backupDir);
            if (!string.Equals(Path.GetDirectoryName(fullBackupPath), expectedDir, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("备份标识非法。");
            if (!File.Exists(fullBackupPath))
                throw new FileNotFoundException("未找到指定的历史配置快照。", safeId);

            GovernanceFile.Guard(fullBackupPath);
            var raw = GovernanceFile.Read<GovernanceConfig>(fullBackupPath);
            if (raw.Version != 1)
                throw new InvalidDataException("不支持回滚不兼容版本的治理配置快照。");
            // R13-A: Use Class-B tolerant validation so historical backups containing quarantined rules
            // can still be rolled back cleanly while restoring LoadIssues.
            var normalized = NormalizeAndValidateTolerant(raw, out var restoredIssues);

            // Archive current config before overwriting so rollback itself is reversible.
            TryCreateBackupLocked("pre-rollback");
            GovernanceFile.Commit(_path, normalized);
            ReadOnlyReason = null;
            LoadIssues = restoredIssues;
            Interlocked.Increment(ref _revision);
            return normalized;
        }
    }

    public static string ValidateBackupId(string? backupId)
    {
        if (string.IsNullOrWhiteSpace(backupId))
            throw new ArgumentException("缺少备份标识。");
        string trimmed = backupId.Trim();
        if (trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains("..") ||
            !SafeBackupFileNameRegex.IsMatch(trimmed))
            throw new ArgumentException("备份标识包含非法字符或不符合快照命名规范。");
        return trimmed;
    }

    private void TryCreateBackupLocked(string rawReason)
    {
        if (!File.Exists(_path) || HandoffStateStore.HasReparsePointInPath(_path) || new FileInfo(_path).LinkTarget != null)
            return;
        if (Directory.Exists(_backupDir) && HandoffStateStore.HasReparsePointInPath(_backupDir))
            return;

        string safeReason = SanitizeBackupReason(rawReason);
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        string target = Path.Combine(_backupDir, $"governance.{stamp}.{safeReason}.json");
        for (int i = 1; File.Exists(target) && i <= 999; i++)
            target = Path.Combine(_backupDir, $"governance.{stamp}-{i}.{safeReason}.json");

        GovernanceFile.CopyAtomic(_path, target);
        PruneBackupsLocked();
        _cachedBackupCount = CountBackupFilesLocked();
    }

    private void PruneBackupsLocked()
    {
        if (!Directory.Exists(_backupDir) || HandoffStateStore.HasReparsePointInPath(_backupDir)) return;
        var files = Directory.EnumerateFiles(_backupDir, "governance.*.json", SearchOption.TopDirectoryOnly)
            .Select(f => (Path: f, Name: Path.GetFileName(f), Match: SafeBackupFileNameRegex.Match(Path.GetFileName(f))))
            .Where(x => x.Match.Success)
            .Select(x =>
            {
                DateTime ts = ParseBackupTimestamp(x.Match.Groups["ts"].Value, File.GetLastWriteTimeUtc(x.Path));
                int seq = ParseBackupSequence(x.Match);
                return (x.Path, x.Name, Ts: ts, Seq: seq);
            })
            .OrderByDescending(x => x.Ts)
            .ThenByDescending(x => x.Seq)
            .ThenByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Skip(MaxBackupCount)
            .ToArray();

        foreach (var old in files)
        {
            try
            {
                if (!HandoffStateStore.HasReparsePointInPath(old.Path) && new FileInfo(old.Path).LinkTarget == null)
                    File.Delete(old.Path);
            }
            catch
            {
                // Best-effort cleanup of expired backups.
            }
        }
    }

    private static string SanitizeBackupReason(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "save";
        var cleaned = new string(raw.Trim().ToLowerInvariant()
            .Where(ch => (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_')
            .Take(24)
            .ToArray());
        return cleaned.Length > 0 ? cleaned : "save";
    }

    private static int ParseBackupSequence(Match m) =>
        m.Groups["seq"].Success && int.TryParse(m.Groups["seq"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int seq)
            ? seq
            : 0;

    private static DateTime ParseBackupTimestamp(string stamp, DateTime fallback) =>
        DateTime.TryParseExact(stamp, "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt)
            ? dt
            : fallback;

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

    public static string FullDirPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            path.Length < 3 || path[1] != ':' || path.AsSpan(2).Contains(':') ||
            path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.Contains('*') || path.Contains('?') ||
            path.StartsWith(@"\\"))
            throw new ArgumentException("请指定完整的本地目录路径。");
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            ? full
            : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string EnsureDirBoundary(string dir)
    {
        var trimmed = dir.Trim();
        if (trimmed.Length == 0) return "";
        return trimmed.EndsWith(Path.DirectorySeparatorChar) || trimmed.EndsWith(Path.AltDirectorySeparatorChar)
            ? trimmed
            : trimmed + Path.DirectorySeparatorChar;
    }

    public static bool IsPathUnderDir(string? exePath, string dirPattern)
    {
        if (string.IsNullOrWhiteSpace(exePath) || string.IsNullOrWhiteSpace(dirPattern)) return false;
        var normExe = GovernanceRuleMatcher.NormalizePathForMatch(exePath);
        var normDir = GovernanceRuleMatcher.NormalizePathForMatch(dirPattern);
        if (normExe.Length == 0 || normDir.Length == 0) return false;
        var prefix = normDir.EndsWith('/') ? normDir : normDir + "/";
        return normExe.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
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
    private static string SanitizeNote(string? raw) =>
        new string((raw ?? "").Trim().Where(ch => !char.IsControl(ch)).Take(80).ToArray());

    private static Dictionary<string, JsonElement>? CloneExt(Dictionary<string, JsonElement>? src)
    {
        if (src == null || src.Count == 0) return null;
        Dictionary<string, JsonElement>? result = null;
        foreach (var kv in src)
        {
            // Silently drop retired legacy keys (e.g. passThrough) on load, edit, quarantine, and save.
            if (string.Equals(kv.Key, "passThrough", StringComparison.OrdinalIgnoreCase)) continue;
            result ??= new Dictionary<string, JsonElement>(src.Count, StringComparer.Ordinal);
            result[kv.Key] = kv.Value;
        }
        return result;
    }

    private static List<RuleMatchCondition> CloneExtraMatches(List<RuleMatchCondition>? src) =>
        src == null || src.Count == 0
            ? new List<RuleMatchCondition>()
            : src.Where(x => x != null)
                 .Select(x => new RuleMatchCondition(x.MatchMode ?? "name", x.Pattern ?? ""))
                 .ToList();

    public static GovernanceConfig NormalizeAndValidate(GovernanceConfig config) =>
        NormalizeAndValidateInternal(config, tolerant: false, quarantinedSnapshot: null, out _);

    public static GovernanceConfig NormalizeWithQuarantinedSnapshot(
        GovernanceConfig config,
        IReadOnlyDictionary<string, GovernanceRule>? quarantinedSnapshot) =>
        NormalizeAndValidateInternal(config, tolerant: false, quarantinedSnapshot, out _);

    internal static GovernanceConfig NormalizePreservingQuarantined(GovernanceConfig config)
    {
        var qSnap = BuildQuarantinedSnapshot(config);
        return qSnap.Count == 0
            ? NormalizeAndValidateInternal(config, tolerant: false, quarantinedSnapshot: null, out _)
            : NormalizeAndValidateInternal(config, tolerant: false, quarantinedSnapshot: qSnap, out _);
    }

    public static GovernanceConfig NormalizeAndValidateTolerant(
        GovernanceConfig config, out IReadOnlyList<GovernanceLoadIssue> issues) =>
        NormalizeAndValidateInternal(config, tolerant: true, quarantinedSnapshot: null, out issues);

    private static GovernanceConfig NormalizeAndValidateInternal(
        GovernanceConfig config,
        bool tolerant,
        IReadOnlyDictionary<string, GovernanceRule>? quarantinedSnapshot,
        out IReadOnlyList<GovernanceLoadIssue> loadIssues)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Version != 1) throw new InvalidDataException("不支持的治理配置版本。");

        var issues = new List<GovernanceLoadIssue>();
        var pb = config.ProBalance ?? new();
        var trim = config.SmartTrim ?? new();
        var mode = config.PerformanceMode ?? new();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ProBalanceConfig normPb;
        try
        {
            normPb = pb with
            {
                CpuTotalThresholdPct = Limit(pb.CpuTotalThresholdPct, 1, 100),
                ProcessCpuThresholdPct = Limit(pb.ProcessCpuThresholdPct, 0.01, 100),
                RestoreTotalThresholdPct = Limit(pb.RestoreTotalThresholdPct, 0, Limit(pb.CpuTotalThresholdPct, 1, 100)),
                TriggerHoldSec = Duration(pb.TriggerHoldSec),
                RestoreHoldSec = Duration(pb.RestoreHoldSec),
                CooldownSec = Cooldown(pb.CooldownSec),
                Action = Choice(pb.Action, "below_normal", "idle", "ecore", "both"),
                ExtensionData = CloneExt(pb.ExtensionData)
            };
        }
        catch (ArgumentException ex) when (tolerant)
        {
            issues.Add(new GovernanceLoadIssue("proBalance", "Config", "", "", $"ProBalance 配置无效已回退默认：{ex.Message}"));
            normPb = new ProBalanceConfig { ExtensionData = CloneExt(pb.ExtensionData) };
        }

        SmartTrimConfig normTrim;
        try
        {
            normTrim = trim with
            {
                RamThresholdPct = Limit(trim.RamThresholdPct, 1, 100),
                MinWorkingSetMb = Math.Clamp(trim.MinWorkingSetMb, 1, 16_777_216),
                CooldownMin = Math.Clamp(trim.CooldownMin, 1, 1440),
                ExtensionData = CloneExt(trim.ExtensionData)
            };
        }
        catch (ArgumentException ex) when (tolerant)
        {
            issues.Add(new GovernanceLoadIssue("smartTrim", "Config", "", "", $"SmartTrim 配置无效已回退默认：{ex.Message}"));
            normTrim = new SmartTrimConfig { ExtensionData = CloneExt(trim.ExtensionData) };
        }

        PerformanceModeConfig normMode;
        try
        {
            normMode = mode with
            {
                TargetPlanGuid = string.IsNullOrWhiteSpace(mode.TargetPlanGuid) ? null :
                    Guid.TryParse(mode.TargetPlanGuid, out var guid) && guid != Guid.Empty
                    ? guid.ToString("D") : throw new ArgumentException("电源方案标识无效。"),
                ExtensionData = CloneExt(mode.ExtensionData)
            };
        }
        catch (ArgumentException ex) when (tolerant)
        {
            issues.Add(new GovernanceLoadIssue("performanceMode", "Config", "", "", $"性能模式电源方案标识无效已清空：{ex.Message}"));
            normMode = new PerformanceModeConfig { Enabled = false, TargetPlanGuid = null, ExtensionData = CloneExt(mode.ExtensionData) };
        }

        var result = config with
        {
            ProBalance = normPb,
            SmartTrim = normTrim,
            PerformanceMode = normMode,
            Rules = new(),
            CpuLimiterRules = new(),
            WatchdogRules = new(),
            ExtensionData = CloneExt(config.ExtensionData)
        };

        bool NormalizeTarget(GovernanceRule rule, out List<Regex?> compiledRegexes)
        {
            compiledRegexes = new List<Regex?>();
            rule.Id = rule.Id?.Trim() ?? "";
            if (rule.Id.Length is 0 or > 128 || rule.Id.Any(char.IsControl) || ids.Contains(rule.Id))
                throw new ArgumentException("规则标识为空、过长或重复。");

            if ((rule.ExtraMatches?.Count ?? 0) > GovernanceRuleMatcher.MaxExtraMatches)
                throw new ArgumentException($"单条规则最多支持 {GovernanceRuleMatcher.MaxExtraMatches} 个附加匹配条件（合计 {GovernanceRuleMatcher.MaxExtraMatches + 1} 条）。");

            if (!GovernanceRuleMatcher.ValidatePattern(
                rule.MatchMode, rule.Pattern,
                out string normModeStr, out string normPat,
                out string? err, out _, out _, out var primaryRegex))
            {
                throw new ArgumentException(err ?? "进程匹配条件无效。");
            }

            rule.MatchMode = normModeStr;
            rule.Pattern = normPat;
            compiledRegexes.Add(primaryRegex);

            // Only literal name / path / wildcard can be statically classified as a protected image name.
            // dir / path_glob / regex can match both protected and valid targets; the engine checks real targets at runtime.
            bool isProtected = normModeStr is not ("dir" or "path_glob" or "regex") && IsProtectedName(normPat);

            var normalizedExtras = new List<RuleMatchCondition>();
            if (rule.ExtraMatches is { Count: > 0 } extras)
            {
                foreach (var extra in extras)
                {
                    if (extra == null)
                        throw new ArgumentException("附加匹配条件不能为空。");
                    if (!GovernanceRuleMatcher.ValidatePattern(
                        extra.MatchMode, extra.Pattern,
                        out string emMode, out string emPat,
                        out string? emErr, out _, out _, out var emRegex))
                    {
                        throw new ArgumentException(emErr ?? "附加匹配条件无效。");
                    }
                    normalizedExtras.Add(new RuleMatchCondition(emMode, emPat));
                    compiledRegexes.Add(emRegex);
                    if (emMode is not ("dir" or "path_glob" or "regex") && IsProtectedName(emPat))
                        isProtected = true;
                }
            }
            rule.ExtraMatches = normalizedExtras;
            rule.IsQuarantined = false;
            rule.InvalidReason = null;

            return isProtected;
        }

        string EnsureUniqueQuarantinedId(string? rawId)
        {
            string candidate = rawId?.Trim() ?? "";
            if (candidate.Length is > 0 and <= 128 && !candidate.Any(char.IsControl) && ids.Add(candidate))
                return candidate;
            string fallback;
            do { fallback = "quarantined-" + Guid.NewGuid().ToString("N")[..8]; }
            while (!ids.Add(fallback));
            return fallback;
        }

        bool TryKeepUnchangedQuarantined<T>(T candidate, string kind, out T preserved) where T : GovernanceRule
        {
            preserved = candidate;
            if (quarantinedSnapshot == null || string.IsNullOrWhiteSpace(candidate.Id)) return false;
            if (!quarantinedSnapshot.TryGetValue(candidate.Id.Trim(), out var orig) || orig is not T origTyped)
                return false;
            if (candidate.Enabled) return false;
            if (!AreQuarantinedFieldsUnchanged(candidate, origTyped)) return false;

            string id = candidate.Id.Trim();
            if (id.Length is 0 or > 128 || id.Any(char.IsControl) || !ids.Add(id))
                return false;

            preserved = candidate with
            {
                Id = id,
                Enabled = false,
                ExtraMatches = CloneExtraMatches(candidate.ExtraMatches),
                IsQuarantined = true,
                InvalidReason = orig.InvalidReason,
                ExtensionData = CloneExt(candidate.ExtensionData ?? orig.ExtensionData)
            };
            issues.Add(new GovernanceLoadIssue(
                preserved.Id, kind, preserved.Pattern ?? "", preserved.MatchMode ?? "",
                preserved.InvalidReason ?? "规则配置无效，已隔离停用。"));
            return true;
        }

        foreach (var original in config.Rules ?? new())
        {
            if (original == null)
            {
                if (tolerant)
                {
                    issues.Add(new GovernanceLoadIssue("", "Rule", "", "", "进程规则为空，已忽略。"));
                    continue;
                }
                throw new ArgumentException("进程规则为空。");
            }
            if (TryKeepUnchangedQuarantined(original, "Rule", out var keptRule))
            {
                result.Rules.Add(keptRule);
                continue;
            }
            try
            {
                var rule = original with
                {
                    ExtraMatches = CloneExtraMatches(original.ExtraMatches),
                    ExtensionData = CloneExt(original.ExtensionData)
                };
                if (rule.KeepRunning && rule.Disallowed)
                    throw new ArgumentException("同一规则不能同时禁止运行和保活。");
                if (rule.ForceScope && GovernanceRuleMatcher.IsCatchAllRule(rule))
                    throw new ArgumentException("全量兜底规则（如 *、*.*、**、.*）禁止开启强制启用。");
                rule.Note = SanitizeNote(rule.Note);
                if (NormalizeTarget(rule, out var allRegexes))
                {
                    ids.Add(rule.Id);
                    result.Rules.Add(new ProcessRule
                    {
                        Id = rule.Id,
                        MatchMode = rule.MatchMode ?? "name",
                        Pattern = rule.Pattern ?? "",
                        ExtraMatches = CloneExtraMatches(rule.ExtraMatches),
                        Note = rule.Note,
                        Enabled = false,
                        ExcludeFromProBalance = true,
                        ExtensionData = CloneExt(rule.ExtensionData)
                    });
                    continue;
                }
                if (rule.ForceScope && GovernanceRuleMatcher.IsCatchAllRule(rule))
                    throw new ArgumentException("全量兜底规则（如 *、*.*、**、.*）禁止开启强制启用。");
                if (rule.KeepRunning)
                {
                    var path = FullExePath(rule.KeepRunningPath);
                    var file = Path.GetFileName(path);
                    var normPath = GovernanceRuleMatcher.NormalizePathForMatch(path);
                    var allConds = rule.GetAllMatches().ToArray();
                    bool matches = false;
                    bool anyTimedOut = false;
                    for (int ci = 0; ci < allConds.Length; ci++)
                    {
                        var rx = ci < allRegexes.Count ? allRegexes[ci] : null;
                        bool hit = GovernanceRuleMatcher.MatchDirect(
                            allConds[ci].MatchMode, allConds[ci].Pattern, rx, file, path, normPath, out _, out bool timedOut);
                        if (timedOut) { anyTimedOut = true; continue; }
                        if (hit) { matches = true; break; }
                    }
                    if (anyTimedOut || !matches || IsProtectedName(file) || HandoffStateStore.HasReparsePointInPath(path))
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
                    foreach (var (mMode, mPat) in rule.GetAllMatches())
                    {
                        if (mMode is "dir" or "path_glob" or "regex") continue;
                        string targetFile = Path.GetFileName(mPat ?? "").TrimEnd(' ', '.');
                        if (ProcessClassifier.IsGpuPriorityProtected(uint.MaxValue, targetFile))
                            throw new ArgumentException("受保护系统进程禁止设置永久 GPU 优先级规则。");
                    }
                }
                if (rule.MaxInstances is int max) rule.MaxInstances = max <= 0 ? null : Math.Min(max, 65535);
                if (rule.AffinityMask == 0) rule.AffinityMask = null;
                if (rule.AffinityMask == null) rule.AffinityGroup = null;
                rule.CpuSetMode = Choice(rule.CpuSetMode, "none", "p_cores", "e_cores", "custom");
                rule.CpuSetIds = (rule.CpuSetIds ?? new()).Where(id => id != 0).Distinct().Take(4096).ToList();
                rule.CpuSetIndices = (rule.CpuSetIndices ?? new()).Where(i => i is >= 0 and < 4096).Distinct().ToList();
                if (rule.CpuSetMode == "custom" && rule.CpuSetIds.Count == 0 && rule.CpuSetIndices.Count == 0)
                    throw new ArgumentException("自定义 CPU Sets 不能为空。");
                ids.Add(rule.Id);
                result.Rules.Add(rule);
            }
            catch (Exception ex) when (tolerant && ex is ArgumentException or InvalidDataException)
            {
                string qId = EnsureUniqueQuarantinedId(original.Id);
                var quarantined = original with
                {
                    Id = qId,
                    Enabled = false,
                    ExtraMatches = CloneExtraMatches(original.ExtraMatches),
                    IsQuarantined = true,
                    InvalidReason = ex.Message,
                    ExtensionData = CloneExt(original.ExtensionData)
                };
                result.Rules.Add(quarantined);
                issues.Add(new GovernanceLoadIssue(qId, "Rule", original.Pattern ?? "", original.MatchMode ?? "", ex.Message));
            }
        }

        foreach (var original in config.CpuLimiterRules ?? new())
        {
            if (original == null)
            {
                if (tolerant)
                {
                    issues.Add(new GovernanceLoadIssue("", "Limiter", "", "", "限流规则为空，已忽略。"));
                    continue;
                }
                throw new ArgumentException("限流规则为空。");
            }
            if (TryKeepUnchangedQuarantined(original, "Limiter", out var keptLimiter))
            {
                result.CpuLimiterRules.Add(keptLimiter);
                continue;
            }
            try
            {
                var rule = original with
                {
                    CpuThresholdPct = Limit(original.CpuThresholdPct, 0.01, 100),
                    TriggerSeconds = Duration(original.TriggerSeconds),
                    RestrictSeconds = Duration(original.RestrictSeconds),
                    CooldownSeconds = Cooldown(original.CooldownSeconds),
                    TargetMode = Choice(original.TargetMode, "ecore", "reduce_cores"),
                    ReduceCoresBy = Math.Clamp(original.ReduceCoresBy, 1, 63),
                    Note = SanitizeNote(original.Note),
                    ExtraMatches = CloneExtraMatches(original.ExtraMatches),
                    ExtensionData = CloneExt(original.ExtensionData)
                };
                if (NormalizeTarget(rule, out _)) rule.Enabled = false;
                ids.Add(rule.Id);
                result.CpuLimiterRules.Add(rule);
            }
            catch (Exception ex) when (tolerant && ex is ArgumentException or InvalidDataException)
            {
                string qId = EnsureUniqueQuarantinedId(original.Id);
                var quarantined = original with
                {
                    Id = qId,
                    Enabled = false,
                    ExtraMatches = CloneExtraMatches(original.ExtraMatches),
                    IsQuarantined = true,
                    InvalidReason = ex.Message,
                    ExtensionData = CloneExt(original.ExtensionData)
                };
                result.CpuLimiterRules.Add(quarantined);
                issues.Add(new GovernanceLoadIssue(qId, "Limiter", original.Pattern ?? "", original.MatchMode ?? "", ex.Message));
            }
        }

        foreach (var original in config.WatchdogRules ?? new())
        {
            if (original == null)
            {
                if (tolerant)
                {
                    issues.Add(new GovernanceLoadIssue("", "Watchdog", "", "", "看门狗规则为空，已忽略。"));
                    continue;
                }
                throw new ArgumentException("看门狗规则为空。");
            }
            if (TryKeepUnchangedQuarantined(original, "Watchdog", out var keptWatch))
            {
                result.WatchdogRules.Add(keptWatch);
                continue;
            }
            try
            {
                var rule = original with
                {
                    Metric = Choice(original.Metric, "cpu_pct", "private_ws_mb", "commit_mb", "io_mb_sec", "instance_count"),
                    Action = Choice(original.Action, "log", "trim_ws", "lower_priority", "lower_io",
                        "ecore_cpusets", "suspend", "terminate", "restart"),
                    TargetIoPriority = original.TargetIoPriority is 0 or 1 ? original.TargetIoPriority
                        : throw new ArgumentException("看门狗 I/O 降档目标仅允许 0（极低）或 1（低）。"),
                    DurationSeconds = Duration(original.DurationSeconds),
                    CooldownSeconds = Cooldown(original.CooldownSeconds),
                    MaxTriggersPerHour = Math.Clamp(original.MaxTriggersPerHour, 1, 3600),
                    Note = SanitizeNote(original.Note),
                    ExtraMatches = CloneExtraMatches(original.ExtraMatches),
                    ExtensionData = CloneExt(original.ExtensionData)
                };
                rule.Threshold = rule.Metric switch
                {
                    "cpu_pct" => Limit(rule.Threshold, 0.01, 100),
                    "instance_count" => Math.Ceiling(Limit(rule.Threshold, 1, 65535)),
                    _ => Limit(rule.Threshold, 0.01, 16_777_216)
                };
                if (NormalizeTarget(rule, out _)) rule.Action = "log";
                ids.Add(rule.Id);
                result.WatchdogRules.Add(rule);
            }
            catch (Exception ex) when (tolerant && ex is ArgumentException or InvalidDataException)
            {
                string qId = EnsureUniqueQuarantinedId(original.Id);
                var quarantined = original with
                {
                    Id = qId,
                    Enabled = false,
                    ExtraMatches = CloneExtraMatches(original.ExtraMatches),
                    IsQuarantined = true,
                    InvalidReason = ex.Message,
                    ExtensionData = CloneExt(original.ExtensionData)
                };
                result.WatchdogRules.Add(quarantined);
                issues.Add(new GovernanceLoadIssue(qId, "Watchdog", original.Pattern ?? "", original.MatchMode ?? "", ex.Message));
            }
        }

        loadIssues = issues.ToArray();
        return result;
    }

    private static bool AreQuarantinedFieldsUnchanged<T>(T candidate, T orig) where T : GovernanceRule
    {
        if (!string.Equals(candidate.MatchMode?.Trim(), orig.MatchMode?.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(candidate.Pattern?.Trim(), orig.Pattern?.Trim(), StringComparison.Ordinal) ||
            !string.Equals(candidate.Note ?? "", orig.Note ?? "", StringComparison.Ordinal))
            return false;

        var cExtras = candidate.ExtraMatches;
        var oExtras = orig.ExtraMatches;
        int cCount = cExtras?.Count ?? 0;
        int oCount = oExtras?.Count ?? 0;
        if (cCount != oCount) return false;
        for (int i = 0; i < cCount; i++)
        {
            var ca = cExtras![i];
            var oa = oExtras![i];
            if (ca == null || oa == null)
            {
                if (ca != oa) return false;
                continue;
            }
            if (!string.Equals(ca.MatchMode?.Trim(), oa.MatchMode?.Trim(), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(ca.Pattern?.Trim(), oa.Pattern?.Trim(), StringComparison.Ordinal))
                return false;
        }

        if (candidate is ProcessRule pc && orig is ProcessRule po)
        {
            return string.Equals(pc.CpuPriority, po.CpuPriority, StringComparison.OrdinalIgnoreCase) &&
                pc.IoPriority == po.IoPriority &&
                pc.MemoryPriority == po.MemoryPriority &&
                pc.GpuPriority == po.GpuPriority &&
                pc.PriorityBoostDisabled == po.PriorityBoostDisabled &&
                pc.EcoMode == po.EcoMode &&
                pc.AffinityMask == po.AffinityMask &&
                pc.AffinityGroup == po.AffinityGroup &&
                string.Equals(pc.CpuSetMode, po.CpuSetMode, StringComparison.OrdinalIgnoreCase) &&
                (pc.CpuSetIds ?? new()).SequenceEqual(po.CpuSetIds ?? new()) &&
                (pc.CpuSetIndices ?? new()).SequenceEqual(po.CpuSetIndices ?? new()) &&
                pc.ExcludeFromProBalance == po.ExcludeFromProBalance &&
                pc.PerformanceMode == po.PerformanceMode &&
                pc.Disallowed == po.Disallowed &&
                pc.KeepRunning == po.KeepRunning &&
                string.Equals(pc.KeepRunningPath, po.KeepRunningPath, StringComparison.Ordinal) &&
                pc.MaxInstances == po.MaxInstances &&
                pc.InstanceBalance == po.InstanceBalance &&
                pc.RecalibrateAffinity == po.RecalibrateAffinity &&
                pc.ForceScope == po.ForceScope;
        }
        if (candidate is CpuLimiterRule lc && orig is CpuLimiterRule lo)
        {
            return lc.CpuThresholdPct.Equals(lo.CpuThresholdPct) &&
                lc.TriggerSeconds == lo.TriggerSeconds &&
                lc.RestrictSeconds == lo.RestrictSeconds &&
                string.Equals(lc.TargetMode, lo.TargetMode, StringComparison.OrdinalIgnoreCase) &&
                lc.ReduceCoresBy == lo.ReduceCoresBy &&
                lc.CooldownSeconds == lo.CooldownSeconds;
        }
        if (candidate is WatchdogRule wc && orig is WatchdogRule wo)
        {
            return string.Equals(wc.Metric, wo.Metric, StringComparison.OrdinalIgnoreCase) &&
                wc.Threshold.Equals(wo.Threshold) &&
                wc.DurationSeconds == wo.DurationSeconds &&
                string.Equals(wc.Action, wo.Action, StringComparison.OrdinalIgnoreCase) &&
                wc.TargetIoPriority == wo.TargetIoPriority &&
                wc.CooldownSeconds == wo.CooldownSeconds &&
                wc.MaxTriggersPerHour == wo.MaxTriggersPerHour;
        }
        return true;
    }

    public static IReadOnlyDictionary<string, GovernanceRule> BuildQuarantinedSnapshot(GovernanceConfig config)
    {
        var map = new Dictionary<string, GovernanceRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in config.Rules)
            if (r.IsQuarantined) map[r.Id] = r;
        foreach (var r in config.CpuLimiterRules)
            if (r.IsQuarantined) map[r.Id] = r;
        foreach (var r in config.WatchdogRules)
            if (r.IsQuarantined) map[r.Id] = r;
        return map;
    }
}
