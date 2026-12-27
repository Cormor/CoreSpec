using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoreSpec.Telemetry;

namespace CoreSpec.Control;

/// <summary>Serializes nullable 64-bit masks as canonical "0x..." hex; accepts hex, decimal strings, and exact JSON integers.</summary>
public sealed class NullableHexUInt64JsonConverter : JsonConverter<ulong?>
{
    public override ulong? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.Null => null,
        JsonTokenType.String => ParseString(reader.GetString()),
        JsonTokenType.Number => reader.TryGetUInt64(out ulong n) ? n : throw new JsonException("AffinityMask must be an exact 64-bit unsigned integer."),
        _ => throw new JsonException($"Unexpected token {reader.TokenType} for AffinityMask.")
    };

    private static ulong? ParseString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return UInt64StringJsonConverter.TryParseStrict(raw, out ulong v) ? v : throw new JsonException($"Invalid AffinityMask '{raw}'.");
    }

    public override void Write(Utf8JsonWriter writer, ulong? value, JsonSerializerOptions options)
    {
        if (value.HasValue) writer.WriteStringValue($"0x{value.Value.ToString("x", CultureInfo.InvariantCulture)}");
        else writer.WriteNullValue();
    }
}

public sealed record GovernanceConfig
{
    public int Version { get; set; } = 1;
    public bool MasterEnabled { get; set; }
    /// <summary>Re-check hard affinity / CPU Sets applied by permanent rules every 60 s and re-apply when reverted.</summary>
    public bool RecalibrateAffinity { get; set; }
    public ProBalanceConfig ProBalance { get; set; } = new();
    public SmartTrimConfig SmartTrim { get; set; } = new();
    public PerformanceModeConfig PerformanceMode { get; set; } = new();
    public List<ProcessRule> Rules { get; set; } = new();
    public List<CpuLimiterRule> CpuLimiterRules { get; set; } = new();
    public List<WatchdogRule> WatchdogRules { get; set; } = new();
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record ProBalanceConfig
{
    public bool Enabled { get; set; }
    public double CpuTotalThresholdPct { get; set; } = 80;
    public double ProcessCpuThresholdPct { get; set; } = 10;
    public int TriggerHoldSec { get; set; } = 3;
    public double RestoreTotalThresholdPct { get; set; } = 60;
    public int RestoreHoldSec { get; set; } = 5;
    public int CooldownSec { get; set; } = 15;
    public bool ExcludeServices { get; set; } = true;
    public bool ExcludeForeground { get; set; } = true;
    public string Action { get; set; } = "below_normal";
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record SmartTrimConfig
{
    public bool Enabled { get; set; }
    public double RamThresholdPct { get; set; } = 85;
    public int MinWorkingSetMb { get; set; } = 512;
    public int CooldownMin { get; set; } = 10;
    public bool ExcludeForeground { get; set; } = true;
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record PerformanceModeConfig
{
    public bool Enabled { get; set; }
    public string? TargetPlanGuid { get; set; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record RuleMatchCondition(string MatchMode = "name", string Pattern = "");

public abstract record GovernanceRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public bool Enabled { get; set; } = true;
    public string Pattern { get; set; } = "";
    public string MatchMode { get; set; } = "name";
    public List<RuleMatchCondition> ExtraMatches { get; set; } = new();
    public string Note { get; set; } = "";
    [JsonIgnore]
    public bool IsQuarantined { get; set; }
    [JsonIgnore]
    public string? InvalidReason { get; set; }
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public IEnumerable<(string MatchMode, string Pattern)> GetAllMatches()
    {
        yield return (MatchMode ?? "name", Pattern ?? "");
        if (ExtraMatches == null) yield break;
        foreach (var extra in ExtraMatches)
        {
            if (extra == null || string.IsNullOrWhiteSpace(extra.Pattern)) continue;
            yield return (extra.MatchMode ?? "name", extra.Pattern);
        }
    }
}

public sealed record ProcessRule : GovernanceRule
{
    public string? CpuPriority { get; set; }
    public int? IoPriority { get; set; }
    public int? MemoryPriority { get; set; }
    public int? GpuPriority { get; set; }
    public bool? PriorityBoostDisabled { get; set; }
    public bool? EcoMode { get; set; }
    [JsonConverter(typeof(NullableHexUInt64JsonConverter))]
    public ulong? AffinityMask { get; set; }
    public ushort? AffinityGroup { get; set; }
    public string CpuSetMode { get; set; } = "none";
    public List<uint> CpuSetIds { get; set; } = new();
    public List<int> CpuSetIndices { get; set; } = new();
    public bool ExcludeFromProBalance { get; set; }
    public bool PerformanceMode { get; set; }
    public bool Disallowed { get; set; }
    public bool KeepRunning { get; set; }
    public string KeepRunningPath { get; set; } = "";
    public int? MaxInstances { get; set; }
    public bool InstanceBalance { get; set; }
    /// <summary>Per-rule override for runtime affinity recalibration: null = follow global setting.</summary>
    public bool? RecalibrateAffinity { get; set; }
    /// <summary>
    /// Opt-in cross-scope governance for this permanent rule only (other users, other sessions, SYSTEM+).
    /// Forbidden on catch-all rules; hard L3/critical/self protections remain permanently locked.
    /// </summary>
    public bool ForceScope { get; set; }
}

public sealed record CpuLimiterRule : GovernanceRule
{
    public double CpuThresholdPct { get; set; } = 50;
    public int TriggerSeconds { get; set; } = 5;
    public int RestrictSeconds { get; set; } = 15;
    public string TargetMode { get; set; } = "ecore";
    public int ReduceCoresBy { get; set; } = 1;
    public int CooldownSeconds { get; set; } = 30;
}

public sealed record WatchdogRule : GovernanceRule
{
    public string Metric { get; set; } = "cpu_pct";
    public double Threshold { get; set; } = 80;
    public int DurationSeconds { get; set; } = 5;
    public string Action { get; set; } = "log";
    public int TargetIoPriority { get; set; } = 1;
    public int CooldownSeconds { get; set; } = 60;
    public int MaxTriggersPerHour { get; set; } = 10;
}

public sealed record GovernanceActionEntry(
    string Id, long TimestampMs, string TimeLabel, string Category, string ProcessName,
    uint Pid, string RuleId, string Action, string Outcome, string Detail);

public sealed record GovernanceRestraintRecord
{
    public uint Pid { get; init; }
    // Reject floating-point or rounded creation times from a user-writable ledger.
    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public long CreateTime { get; init; }
    public string ProcessName { get; init; } = "";
    public string Owner { get; init; } = "";
    public uint? OriginalPriorityClass { get; init; }
    public uint? AppliedPriorityClass { get; init; }
    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public ulong? OriginalAffinityMask { get; init; }
    [JsonNumberHandling(JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString)]
    public ulong? AppliedAffinityMask { get; init; }
    public uint[]? OriginalCpuSetIds { get; init; }
    public uint[]? AppliedCpuSetIds { get; init; }
    public int? OriginalIoPriority { get; init; }
    public int? AppliedIoPriority { get; init; }
    public long AppliedUtcMs { get; init; }
    // A manual override permanently releases that attribute, even across a crash.
    public bool PriorityReleased { get; init; }
    public bool AffinityReleased { get; init; }
    public bool CpuSetsReleased { get; init; }
    public bool IoPriorityReleased { get; init; }
}

public sealed record GovernanceRecoveryState
{
    public List<GovernanceRestraintRecord> Restraints { get; init; } = new();
    public string? OriginalPowerPlanGuid { get; init; }
    public string? ActiveTargetPowerPlanGuid { get; init; }
}

public sealed record GovernanceLoadIssue(
    string RuleId, string Kind, string Pattern, string MatchMode, string Reason);

public sealed record GovernanceBackupInfo(
    string Id, string CreatedUtcIso, string Reason, int RuleCount, int LimiterCount, int WatchdogCount, long SizeBytes);

public sealed record GovernanceSummaryCounts(
    int MatchedInstances, int AppliedInstances, int SkippedInstances);

public sealed record PerformanceTriggerItem(
    uint Pid, string CreateTime, string Name, string ExePath, string RuleId, int RuleRank,
    string RuleNote = "");

public sealed record LiveShadowSource(
    string RuleId, int Rank, string Pattern, bool PassThrough, bool Hollow, int Count,
    string Note = "");

public sealed record MatchedInstanceItem(
    uint Pid,
    string CreateTime,
    string Name,
    string ExePath,
    string NormalizedPath,
    int[]? MatchSpan,
    string Status,
    string StatusLabel,
    string Detail,
    bool IsProtected,
    string? ScopeCode,
    string[] DeniedActions,
    string? WinnerRuleId,
    int? WinnerRank,
    string? WinnerPattern,
    bool PassThroughCut,
    string? ConflictRuleId,
    int? ConflictRank,
    string? MetricText,
    int? ActiveProgressBucket,
    string? WinnerNote = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconKey = null);

public sealed record RuleObservation(
    string RuleId,
    string Kind,
    int Rank,
    bool Enabled,
    bool Quarantined,
    string? InvalidReason,
    bool RegexTimeoutTripped,
    int TotalMatchedCount,
    int EffectiveCount,
    int SkippedCount,
    int ShadowedCount,
    int TruncatedCount,
    string? HollowShadowWarning,
    LiveShadowSource[] LiveShadowedBy,
    MatchedInstanceItem[] Instances,
    int ProtectedSkippedCount = 0,
    int SelfSkippedCount = 0);

public sealed record ProcessObservationEntry(
    string RuleId,
    string Kind,
    int Rank,
    string Pattern,
    string Label,
    string Role,
    string Status,
    string StatusLabel,
    string Detail,
    string Note = "",
    string? ScopeCode = null);

public sealed record ProcessObservation(
    string Key,
    uint Pid,
    string CreateTime,
    string EffectiveSummary,
    bool NeedsAdminHint,
    ProcessObservationEntry[] Entries);

public sealed record GovernanceObservationSnapshot(
    long ConfigRevision,
    long SampleSeq,
    long TimestampMs,
    bool Live,
    string Reason,
    bool MasterEnabled,
    GovernanceSummaryCounts SummaryCounts,
    PerformanceTriggerItem[] PerformanceTriggers,
    Dictionary<string, RuleObservation> ByRule,
    Dictionary<string, ProcessObservation> ByProcess,
    bool ByProcessComplete = true);

public sealed record TestPatternLiveMatch(
    string Name,
    string Path,
    string NormalizedPath,
    int Count,
    uint[] Pids,
    string[] CreateTimes,
    int[]? MatchSpan,
    string Status,
    string Reason);

public sealed record TestPatternSampleResult(
    string Input,
    string Normalized,
    bool Matched,
    int[]? MatchSpan,
    bool TimedOut,
    string? ProtectedReason);

public sealed record TestPatternResponse(
    bool Valid,
    string? Error,
    string[] Warnings,
    string? NormalizedPatternHint,
    double ElapsedMs,
    bool TimedOut,
    string LiveUnavailableReason,
    int LiveTotalMatched,
    TestPatternLiveMatch[] LiveMatches,
    TestPatternSampleResult[] SampleResults);

public sealed record DryRunAddedInstance(
    uint Pid, string CreateTime, string Name, string ExePath, string Status);

public sealed record DryRunRemovedInstance(
    uint Pid, string CreateTime, string Name, string ExePath);

public sealed record DryRunWinnerChange(
    uint Pid,
    string CreateTime,
    string Name,
    string ExePath,
    string? FromRuleId,
    int? FromRank,
    string? FromPattern,
    string? ToRuleId,
    int? ToRank,
    string? ToPattern,
    string? FromNote = null,
    string? ToNote = null);

public sealed record DryRunResponse(
    bool Valid,
    string? Error,
    bool LiveAvailable,
    string UnavailableReason,
    int AddedCount,
    int RemovedCount,
    int WinnerChangeCount,
    DryRunAddedInstance[] AddedInstances,
    DryRunRemovedInstance[] RemovedInstances,
    DryRunWinnerChange[] WinnerChanges,
    string[] RiskWarnings);
