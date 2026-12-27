using System.Text.Json.Serialization;

namespace CoreSpec.Telemetry;

public enum CoreClusterType
{
    Unified = 0,
    Performance = 1,
    Efficiency = 2
}

public sealed record CoreTopologyInfo(
    int LogicalIndex,
    int CoreIndex,
    byte EfficiencyClass,
    CoreClusterType Cluster,
    string Label,
    uint NominalMaxMhz,
    uint CpuSetId = 0,
    ushort Group = 0,
    int LogicalProcessorIndex = 0,
    byte LastLevelCacheIndex = 0);

public sealed record CpuTopology(
    string CpuBrand,
    int LogicalCoreCount,
    int PhysicalCoreCount,
    bool IsHeterogeneous,
    int PCoreCount,
    int ECoreCount,
    double BaseClockGhz,
    IReadOnlyList<CoreTopologyInfo> Cores)
{
    internal CoreAffinityMap AffinityMap { get; } = CoreAffinityMap.Build(LogicalCoreCount, IsHeterogeneous, Cores);
    public bool AffinityFilterSupported => AffinityMap.All != 0;
    public bool ClusterFilterSupported => AffinityMap.Performance != 0 && AffinityMap.Efficiency != 0;
}

// GetProcessAffinityMask has no group identity. Only interpret its bits when
// the machine topology supplies an unambiguous single-group mapping.
internal readonly record struct CoreAffinityMap(ulong All, ulong Performance, ulong Efficiency)
{
    internal static CoreAffinityMap Build(int count, bool heterogeneous, IReadOnlyList<CoreTopologyInfo> cores)
    {
        if (count is < 1 or > 64 || cores.Count != count) return default;
        ulong all = 0, performance = 0, efficiency = 0;
        var ids = new HashSet<uint>();
        foreach (var core in cores)
        {
            if (core.Group != 0 || core.CpuSetId == 0 || !ids.Add(core.CpuSetId) ||
                core.LogicalIndex != core.LogicalProcessorIndex || (uint)core.LogicalIndex >= 64)
                return default;
            ulong bit = 1UL << core.LogicalProcessorIndex;
            if ((all & bit) != 0) return default;
            all |= bit;
            if (core.Cluster == CoreClusterType.Performance) performance |= bit;
            if (core.Cluster == CoreClusterType.Efficiency) efficiency |= bit;
        }
        return heterogeneous && performance != 0 && efficiency != 0 && (performance | efficiency) == all
            ? new(all, performance, efficiency) : new(all, 0, 0);
    }

    // Zero means no process filter, including a stale workspace from another machine.
    internal ulong Resolve(string cluster, int index)
    {
        if (cluster.Equals("P", StringComparison.OrdinalIgnoreCase)) return Performance;
        if (cluster.Equals("E", StringComparison.OrdinalIgnoreCase)) return Efficiency;
        return (uint)index < 64 ? All & (1UL << index) : 0;
    }
}

public sealed record CoreSample(
    int Index,
    string Label,
    string Cluster, // "P", "E", "U"
    double TotalPct,
    double UserPct,
    double KernelPurePct,
    double DpcPct,
    double IsrPct,
    double? FreqGhz,
    double? TempC);

public sealed record CpuTelemetry(
    string Brand,
    int LogicalCores,
    int PhysicalCores,
    bool IsHeterogeneous,
    int PCoreCount,
    int ECoreCount,
    double BaseClockGhz,
    double? CurrentFreqGhz,
    double TimePct,
    double? UtilityPct,
    double EquivCores,
    double UserPct,
    double KernelPurePct,
    double DpcPct,
    double IsrPct,
    double? PackageTempC,
    IReadOnlyList<CoreSample> Cores,
    string TempSource = "unavailable")
{
    // Time fields have meaning only for a complete delta across all groups.
    // The independent PDH utility reading can survive a gap.
    public bool TimeAvailable { get; init; } = true;
}

public sealed record MemoryTelemetry(
    double PhysicalTotalGb,
    double PhysicalUsedGb,
    double PhysicalAvailableGb,
    double PhysicalUsedPct,
    double? CommitChargeGb,
    double? CommitLimitGb,
    double? CommitPeakGb,
    double? CommitPct,
    double? PagefileLimitGb,
    double WorkingActiveGb,
    double? ModifiedGb,
    double? StandbyGb,
    double? FreeGb,
    double? CompressedGb,
    double? KernelPagedGb,
    double? KernelNonPagedGb,
    double? SystemCacheGb,
    bool HasDetailedStandbySplit,
    int? InversionCount,
    double TopInversionRatio,
    string? TopInversionName);

public sealed record DiskDriveTelemetry(
    string Name,
    string Label,
    double? ReadMbSec,
    double? WriteMbSec,
    double? ReadIops,
    double? WriteIops,
    double? AvgLatencyMs,
    double? QueueDepth,
    double? ActivePct,
    double TotalGb,
    double FreeGb,
    double? TempC,
    string TempStatus = "unsupported",
    double? TempWarningC = null,
    double? TempCriticalC = null,
    int? PhysicalDiskIndex = null,
    string PhysicalDiskName = "");

public sealed record PhysicalDiskTelemetry(
    int DiskIndex,
    string InstanceName,
    string Model,
    IReadOnlyList<string> DriveLetters,
    double? ReadMbSec,
    double? WriteMbSec,
    double? ReadIops,
    double? WriteIops,
    double? AvgLatencyMs,
    double? QueueDepth,
    double? ActivePct,
    double TotalGb,
    double FreeGb,
    double? TempC,
    string TempStatus = "unsupported",
    double? TempWarningC = null,
    double? TempCriticalC = null);

public sealed record DiskTelemetry(
    double? TotalReadMbSec,
    double? TotalWriteMbSec,
    double? TotalIops,
    double? MaxLatencyMs,
    double? TotalQueueDepth,
    IReadOnlyList<DiskDriveTelemetry> Drives)
{
    public IReadOnlyList<PhysicalDiskTelemetry>? PhysicalDisks { get; init; }
    public long? RateTimestampMs { get; init; }

    // Only the hardware projection may substitute the independent volume
    // inventory when no disk counter instance was returned.
    internal bool CapacityOnly { get; init; }
}

public sealed record NetworkAdapterTelemetry(
    string Name,
    string Description,
    bool IsLoopback,
    bool IsUp,
    double LinkSpeedMbps,
    double? DownMbps,
    double? UpMbps,
    double TotalDownMb,
    double TotalUpMb,
    bool IsVirtual = false);

public sealed record NetworkConnectionEntry(
    uint Pid,
    string ProcessName,
    string Protocol,    // "TCP", "TCP6", "UDP", "UDP6"
    string State,
    string LocalAddress,
    int LocalPort,
    string RemoteAddress,
    int RemotePort,
    string Domain,      // "LOOPBACK", "LAN", "WAN", "LISTEN"
    double DownBytesSec = 0,
    double UpBytesSec = 0,
    [property: JsonConverter(typeof(Int64StringJsonConverter))] long CreateTime = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconKey = null);

public sealed record NetworkRatePoint(long T, double? DownBytesSec, double? UpBytesSec, bool BreakBefore = false);

public sealed record NetworkFocusTelemetry(
    uint Pid,
    [property: JsonConverter(typeof(Int64StringJsonConverter))] long CreateTime,
    bool EtwAvailable,
    double? DownBytesSec,
    double? UpBytesSec,
    IReadOnlyList<NetworkRatePoint>? History = null,
    long? RateTimestampMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ConnectionCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<NetworkConnectionEntry>? Connections = null,
    double? LoopbackBytesSec = null,
    bool ConnectionsPending = false,
    long SubscriptionId = 0,
    long ProjectionId = 0,
    long? ObservedAtMs = null);

public sealed record NetworkTelemetry(
    double? PhysicalDownMbps,
    double? PhysicalUpMbps,
    double? LoopbackDownMbps,
    double? LoopbackUpMbps,
    int ActiveTcpCount,
    int ActiveUdpCount,
    int LoopbackConnCount,
    int LanConnCount,
    int WanConnCount,
    IReadOnlyList<NetworkAdapterTelemetry> Adapters,
    IReadOnlyList<NetworkConnectionEntry> Connections,
    bool IsElevated = false,
    string PerProcessNetStatus = "elevation_required", // "active" | "elevation_required" | "paused_tier0" | "error"
    string PerProcessNetError = "",
    long EtwEventsLost = 0,
    double EtwEventsPerSec = 0,
    int TotalConnectionCount = 0,
    int FilteredConnectionCount = 0,
    long SampledAtMs = 0,
    NetworkFocusTelemetry? Focus = null)
{
    public long FocusEpoch { get; init; }
    public long? RateTimestampMs { get; init; }
}

public sealed record GpuEngineTelemetry(string Type, double? UtilPct);

public sealed record GpuSensorsTelemetry(
    string Source,
    bool PciBound,
    double? TempC,
    double? HotspotTempC,
    double? PowerW,
    double? PowerLimitW,
    uint? CoreClockMhz,
    uint? MemClockMhz,
    uint? FanPct,
    string? DriverVersion = null,
    string? PcieLink = null)
{
    public static readonly GpuSensorsTelemetry Unavailable = new("unavailable", false, null, null, null, null, null, null, null);
}

public sealed record GpuDeviceTelemetry(
    string Id,
    string Luid,
    IReadOnlyList<string> AliasLuids,
    string Name,
    uint VendorId,
    uint DeviceId,
    string? PciLocation,
    bool IsIntegrated,
    double? UtilizationPct,
    string? BusiestEngine,
    double? DedicatedUsedMb,
    double? DedicatedTotalMb,
    double? SharedUsedMb,
    double? SharedLimitMb,
    IReadOnlyList<GpuEngineTelemetry> Engines,
    GpuSensorsTelemetry Sensors);

public sealed record GpuProcessEntry(
    uint Pid,
    [property: JsonConverter(typeof(Int64StringJsonConverter))] long CreateTime,
    string Name,
    string DeviceId,
    string PrimaryEngine,
    double? UtilPct,
    double? DedicatedMb,
    double? SharedMb,
    string? RiskLevel = null,
    bool? IsCritical = null,
    bool? IsSelfOrOwned = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconKey = null);

public sealed record GpuTelemetry(
    bool Enabled,
    IReadOnlyList<GpuDeviceTelemetry> Devices,
    long SampledAtMs = 0,
    bool Available = false,
    IReadOnlyList<GpuProcessEntry>? Processes = null)
{
    public static readonly GpuTelemetry Disabled = new(false, Array.Empty<GpuDeviceTelemetry>(), 0, false, Array.Empty<GpuProcessEntry>());
    public IReadOnlyList<GpuProcessEntry> Processes { get; init; } = Processes ?? Array.Empty<GpuProcessEntry>();
}

public sealed record ProcessEntry(
    string Key,             // "{pid}:{createTime}"
    uint Pid,
    uint ParentPid,
    [property: JsonConverter(typeof(Int64StringJsonConverter))] long CreateTime,
    string Name,
    string FamilyKey,
    string Category,        // "app", "browser", "dev", "system", "gpu", "service"
    string RiskLevel,       // "L0", "L1", "L2", "L3"
    bool IsCritical,
    bool IsSelfOrOwned,
    bool IsSuspended,
    bool IsEcoMode,
    double CpuPct,
    double? CpuUtilityPct,
    double EquivCores,
    double PrivateWsMb,
    double WorkingSetMb,
    double CommitMb,
    double? CommitRatio,
    bool IsCommitInversion,
    double IoReadMbSec,
    double IoWriteMbSec,
    uint Threads,
    uint Handles,
    int BasePriority,
    int ActiveConnections,
    string PrimaryNetDomain,
    string PortsSummary,
    string Publisher,
    string Description,
    string ExePath,
    string ServicesSummary,
    double[] CpuHist,
    double NetDownBytesSec = 0,
    double NetUpBytesSec = 0,
    double NetTotalBytesSec = 0,
    double NetLoopbackBytesSec = 0,
    string RowState = "normal", // "normal" | "grace_leaving" | "grace_exited" | "pinned_hold"
    [property: JsonConverter(typeof(UInt64StringJsonConverter))] ulong AffinityMask = 0,
    double SparkPeak = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool RatesPending = false,
    uint SessionId = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconKey = null);

public sealed record TailSummary(
    int ProcessCount,
    double CpuPct,
    double EquivCores,
    double PrivateWsMb,
    double CommitMb,
    double IoReadMbSec,
    double IoWriteMbSec,
    int FilteredMatchedCount = 0,
    double NetDownBytesSec = 0,
    double NetUpBytesSec = 0,
    double NetLoopbackBytesSec = 0,
    double WorkingSetMb = 0,
    int Threads = 0,
    int Handles = 0,
    int ActiveConnections = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool RatesPending = false);

public sealed record SpikeEvent(
    long TimestampMs,
    string TimeLabel,
    string Kind,            // "CPU", "MEMORY", "DISK", "COMMIT", "NET"
    string Summary,
    string CulpritName,
    uint CulpritPid,
    double Value,
    [property: JsonConverter(typeof(Int64StringJsonConverter))] long CulpritCreateTime = 0);

public readonly record struct HistoryRateSample(
    long TimestampMs,
    double? DiskReadMbSec, double? DiskWriteMbSec,
    double? NetDownMbps, double? NetUpMbps, double? NetLoopbackMbps,
    bool DiskSampled, bool NetSampled,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool BreakBefore = false);

public sealed record HistoryTickSummary(
    long TimestampMs,
    string TimeLabel,
    double? CpuTimePct,
    double? CpuUtilityPct,
    double? EquivCores,
    double? PhysicalUsedPct,
    double? CommitPct,
    double? DiskTotalMbSec,
    double? NetPhysicalMbps,
    bool HasSpike,
    string? SpikeLabel,
    double? DiskReadMbSec = null,
    double? DiskWriteMbSec = null,
    double? NetDownMbps = null,
    double? NetUpMbps = null,
    double? NetLoopbackMbps = null,
    bool PerProcessNetRecorded = false,
    string SpikeType = "",
    double? ResponsivenessPct = null,
    long SpikeTimestampMs = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LoadPressure? Pressure = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? SpikeValue = null)
{
    // Read after the trigger. Never part of TopProcesses or a selectable process.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrayObservation? FollowUp { get; init; }

    public long? DiskTimestampMs { get; init; }
    public long? NetTimestampMs { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BreakBefore { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<HistoryRateSample>? RateSamples { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<HistoryRateSample>? PriorRateSamples { get; init; }
}

public sealed record TrayObservation(string Metric, int DelayMs, int WindowMs, HistoryLeader? Leader);

public sealed record HistoryTopProcess(
    uint Pid,
    [property: JsonConverter(typeof(Int64StringJsonConverter))] long CreateTime,
    string Name,
    double CpuPct,
    double EquivCores,
    double PrivateWsMb,
    double CommitMb,
    double? DeltaCpuPct,
    double? DeltaCommitMb,
    double IoMbSec,
    double NetDownBytesSec = 0,
    double NetUpBytesSec = 0,
    double NetLoopbackBytesSec = 0,
    int ActiveConnections = 0,
    double IoReadMbSec = 0,
    double IoWriteMbSec = 0,
    double? CpuUtilityPct = null,
    double WorkingSetMb = 0,
    bool IsEcoMode = false,
    bool IsSuspended = false,
    bool IsCritical = false,
    bool IsSelfOrOwned = false,
    string? RiskLevel = null,
    string? Category = null,
    uint ParentPid = 0,
    uint Threads = 0,
    uint Handles = 0,
    int BasePriority = 0,
    double? CommitRatio = null,
    bool IsCommitInversion = false,
    double SparkPeak = 0,
    [property: JsonConverter(typeof(UInt64StringJsonConverter))] ulong AffinityMask = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool RatesPending = false);

public sealed record HistoryFrame(
    HistoryTickSummary Summary,
    double[] CoreLoads,
    IReadOnlyList<HistoryTopProcess> TopProcesses,
    DiskTelemetry? DiskSummary = null,
    NetworkTelemetry? NetworkSummary = null)
{
    internal HistoryReadings? Readings { get; init; }
    // The exact event instance is the join key for a late process sample;
    // wall-clock timestamps alone can repeat.
    internal SpikeEvent? RecordedSpike { get; init; }
}

// No FullCapturedFrame reference: its full process graph is not part of the 60s ring.
internal sealed record HistoryReadings(
    CpuTelemetry Cpu, MemoryTelemetry Memory, GpuTelemetry Gpu, SelfOverheadTelemetry Self,
    int Processes, int Threads, uint Handles, double? P95, GovernanceSummarySnapshot? Governance)
{
    internal static GpuTelemetry DeviceReadingsOnly(GpuTelemetry gpu) =>
        !gpu.Available || gpu.Devices.Count == 0 ? GpuTelemetry.Disabled :
        gpu.Processes.Count == 0 ? gpu : gpu with { Processes = Array.Empty<GpuProcessEntry>() };
}

public sealed record SelfOverheadTelemetry(
    uint HostPid,
    double SelfCpuPct,
    double HostPrivateWsMb,
    double WebViewPrivateWsMb,
    int WebViewProcessCount,
    double SampleDurationMs,
    double SampleP95Ms,
    uint GdiObjects,
    uint UserObjects,
    uint HandleCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CpuPending = false);

public sealed record SelectionEnd(string Key, string Reason);

public sealed record TelemetrySnapshot(
    long TimestampMs,
    string TimeLabel,
    bool IsReplay,
    int ReplayOffsetSec,
    int TotalProcessCount,
    int TotalThreadCount,
    uint TotalHandleCount,
    string HealthLevel,     // "healthy", "warn", "crit"
    string HealthReason,
    CpuTelemetry Cpu,
    MemoryTelemetry Memory,
    DiskTelemetry Disk,
    NetworkTelemetry Network,
    GpuTelemetry Gpu,
    SelfOverheadTelemetry Self,
    IReadOnlyList<ProcessEntry> Processes,
    TailSummary Tail,
    IReadOnlyList<HistoryTickSummary> Timeline,
    IReadOnlyList<SpikeEvent> Spikes,
    int SuspendedLedgerCount = 0,
    long FrameSeq = 0,
    ProcessEntry? SelectedProcess = null,
    long TimelineVersion = 0,
    double? ResponsivenessPct = null,
    double? ResponsivenessP95Ms = null,
    GovernanceSummarySnapshot? Governance = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DetailsOmitted = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SelectionEnd? SelectionEnd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? SelectedLiveAlive = null,
    uint SelfSessionId = 0);

public sealed record FastTelemetrySnapshot(
    long FrameSeq,
    long TimestampMs,
    string TimeLabel,
    string HealthLevel,
    string HealthReason,
    CpuTelemetry Cpu,
    MemoryTelemetry Memory,
    DiskTelemetry Disk,
    NetworkTelemetry Network,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, double[]>? PidNetRates = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, string>? PidNetCreateTimes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DetailsOmitted = false);

public sealed record ActiveWatchdogIoInfo(string RuleId, int OriginalIoPriority, int AppliedIoPriority);

public sealed record ProcessDetailInfo(
    uint Pid,
    [property: JsonConverter(typeof(Int64StringJsonConverter))] long CreateTime,
    string Name,
    string ExePath,
    string CommandLine,
    bool CommandLineAccessDenied,
    string Publisher,
    string Description,
    [property: JsonConverter(typeof(UInt64StringJsonConverter))] ulong AffinityMask,
    [property: JsonConverter(typeof(UInt64StringJsonConverter))] ulong SystemAffinityMask,
    string PriorityName,
    bool? IsCritical,
    bool IsSuspended,
    bool? IsEcoMode,
    string? RiskLevel,
    IReadOnlyList<string> Services,
    IReadOnlyList<NetworkConnectionEntry> Connections,
    string CommandLineDenyReason = "none",
    int? IoPriority = null,
    int? MemoryPriority = null,
    bool? PriorityBoostDisabled = null,
    IReadOnlyList<uint>? DefaultCpuSetIds = null,
    IReadOnlyList<int>? DefaultCpuSetLogicalIndices = null,
    int? GpuPriority = null,
    bool GpuPrioritySupported = false,
    string GpuPriorityReason = "unknown",
    ActiveWatchdogIoInfo? ActiveWatchdogIo = null,
    bool GpuPriorityReadOnly = true,
    string ReadReason = "unverified",
    IReadOnlyDictionary<string, string>? ReadFailures = null,
    bool? IsSelfOrOwned = null, bool? IsWindowsProtected = null,
    uint? SessionId = null, bool? IsCrossScopeCandidate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconKey = null)
{
    // No match in the process snapshot means unknown ownership, not an L0
    // application. This gate never grants the right to change a GPU class.
    [JsonIgnore]
    public bool CanTryLegacyGpuRead => Pid > 4 && CreateTime > 0 && ReadReason == "ok" && IsSelfOrOwned == false &&
        RiskLevel == "L0" && IsCritical == false && IsWindowsProtected != true;
}

public sealed record TelemetryViewFilterSnapshot(
    string Category,
    string Search,
    string SortBy,
    bool SortDesc,
    string ClusterFilter,
    int CoreFilterIndex,
    int MaxRows,
    string ActiveView,
    IReadOnlyList<string> PinnedKeys,
    bool ResetStabilizer,
    string? SelectedKey = null,
    string NetDomain = "ALL",
    string NetSearch = "",
    string NetSortBy = "downBytesSec",
    bool NetSortDesc = true,
    bool IncludeCpuHist = false,
    string? LocateKey = null);

public sealed class TelemetryViewFilter
{
    public string SortBy { get; set; } = "cpu";
    public bool SortDesc { get; set; } = true;
    public string Search { get; set; } = "";
    public string Category { get; set; } = "all";
    public int? CoreFilterIndex { get; set; }
    public string? ClusterFilter { get; set; }
    public HashSet<string> PinnedKeys { get; } = new(StringComparer.Ordinal);
    public string? SelectedKey { get; set; }
    public int MaxRows { get; set; } = 80;
    public string ActiveView { get; set; } = "overview";
    public bool ResetStabilizer { get; set; }
    public string NetDomain { get; set; } = "ALL";
    public string NetSearch { get; set; } = "";
    public string NetSortBy { get; set; } = "downBytesSec";
    public bool NetSortDesc { get; set; } = true;
    public bool IncludeCpuHist { get; set; }
    public string? LocateKey { get; set; }

    public TelemetryViewFilterSnapshot ToSnapshot() => new(
        Category: Category ?? "all",
        Search: Search ?? "",
        SortBy: SortBy ?? "cpu",
        SortDesc: SortDesc,
        ClusterFilter: ClusterFilter ?? "",
        CoreFilterIndex: CoreFilterIndex ?? -1,
        MaxRows: MaxRows,
        ActiveView: ActiveView ?? "overview",
        PinnedKeys: PinnedKeys.Count == 0 ? Array.Empty<string>() : PinnedKeys.ToArray(),
        ResetStabilizer: ResetStabilizer,
        SelectedKey: SelectedKey,
        NetDomain: NetDomain ?? "ALL",
        NetSearch: NetSearch ?? "",
        NetSortBy: NetSortBy ?? "downBytesSec",
        NetSortDesc: NetSortDesc,
        IncludeCpuHist: IncludeCpuHist,
        LocateKey: LocateKey);
}

public sealed record GovernanceInputSnapshot(
    long Seq, long TimestampMs, double? CpuTotalPct, double PhysicalMemUsedPct,
    bool IsCompleteProcessScan, IReadOnlyList<ProcessEntry> Processes);

public sealed record GovernanceSummarySnapshot(
    bool MasterEnabled, bool ProBalanceEnabled, int ActiveRestrainedCount,
    long TotalProBalanceEvents, bool SmartTrimEnabled, long TotalSmartTrimEvents,
    bool PerformanceModeActive, string ActivePowerPlanName, int EnabledRuleCount,
    int EnabledLimiterCount, int EnabledWatchdogCount, int ActionLogCount,
    int MatchedInstanceCount = 0, int AppliedInstanceCount = 0, int SkippedInstanceCount = 0);
