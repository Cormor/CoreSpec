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
}

public sealed record SmartTrimConfig
{
    public bool Enabled { get; set; }
    public double RamThresholdPct { get; set; } = 85;
    public int MinWorkingSetMb { get; set; } = 512;
    public int CooldownMin { get; set; } = 10;
    public bool ExcludeForeground { get; set; } = true;
}

public sealed record PerformanceModeConfig
{
    public bool Enabled { get; set; }
    public string? TargetPlanGuid { get; set; }
}

public abstract record GovernanceRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public bool Enabled { get; set; } = true;
    public string Pattern { get; set; } = "";
    public string MatchMode { get; set; } = "name";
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
