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
    uint NominalMaxMhz);

public sealed record CpuTopology(
    string CpuBrand,
    int LogicalCoreCount,
    int PhysicalCoreCount,
    bool IsHeterogeneous,
    int PCoreCount,
    int ECoreCount,
    double BaseClockGhz,
    IReadOnlyList<CoreTopologyInfo> Cores);

public sealed record CoreSample(
    int Index,
    string Label,
    string Cluster, // "P", "E", "U"
    double TotalPct,
    double UserPct,
    double KernelPurePct,
    double DpcPct,
    double IsrPct,
    double FreqGhz,
    double? TempC);

public sealed record CpuTelemetry(
    string Brand,
    int LogicalCores,
    int PhysicalCores,
    bool IsHeterogeneous,
    int PCoreCount,
    int ECoreCount,
    double BaseClockGhz,
    double CurrentFreqGhz,
    double TimePct,
    double UtilityPct,
    double EquivCores,
    double UserPct,
    double KernelPurePct,
    double DpcPct,
    double IsrPct,
    double? PackageTempC,
    IReadOnlyList<CoreSample> Cores);

public sealed record MemoryTelemetry(
    double PhysicalTotalGb,
    double PhysicalUsedGb,
    double PhysicalAvailableGb,
    double PhysicalUsedPct,
    double CommitChargeGb,
    double CommitLimitGb,
    double CommitPeakGb,
    double CommitPct,
    double PagefileLimitGb,
    double WorkingActiveGb,
    double ModifiedGb,
    double StandbyGb,
    double FreeGb,
    double CompressedGb,
    double KernelPagedGb,
    double KernelNonPagedGb,
    double SystemCacheGb,
    bool HasDetailedStandbySplit,
    int InversionCount,
    double TopInversionRatio,
    string? TopInversionName);

public sealed record DiskDriveTelemetry(
    string Name,
    string Label,
    double ReadMbSec,
    double WriteMbSec,
    double ReadIops,
    double WriteIops,
    double AvgLatencyMs,
    double QueueDepth,
    double ActivePct,
    double TotalGb,
    double FreeGb,
    double? TempC);

public sealed record DiskTelemetry(
    double TotalReadMbSec,
    double TotalWriteMbSec,
    double TotalIops,
    double MaxLatencyMs,
    double TotalQueueDepth,
    IReadOnlyList<DiskDriveTelemetry> Drives);

public sealed record NetworkAdapterTelemetry(
    string Name,
    string Description,
    bool IsLoopback,
    bool IsUp,
    double LinkSpeedMbps,
    double DownMbps,
    double UpMbps,
    double TotalDownMb,
    double TotalUpMb);

public sealed record NetworkConnectionEntry(
    uint Pid,
    string ProcessName,
    string Protocol,    // "TCP", "TCP6", "UDP", "UDP6"
    string State,
    string LocalAddress,
    int LocalPort,
    string RemoteAddress,
    int RemotePort,
    string Domain);     // "LOOPBACK", "LAN", "WAN", "LISTEN"

public sealed record NetworkTelemetry(
    double PhysicalDownMbps,
    double PhysicalUpMbps,
    double LoopbackDownMbps,
    double LoopbackUpMbps,
    int ActiveTcpCount,
    int ActiveUdpCount,
    int LoopbackConnCount,
    int LanConnCount,
    int WanConnCount,
    IReadOnlyList<NetworkAdapterTelemetry> Adapters,
    IReadOnlyList<NetworkConnectionEntry> Connections);

public sealed record GpuDeviceTelemetry(
    int Index,
    string Name,
    string Source,      // "NVML", "PDH", "UNAVAILABLE"
    double? GpuUtilPct,
    double? MemCtrlUtilPct,
    double? VramUsedGb,
    double? VramTotalGb,
    double? TempC,
    double? PowerWatts);

public sealed record GpuTelemetry(
    bool Enabled,
    IReadOnlyList<GpuDeviceTelemetry> Devices);

public sealed record ProcessEntry(
    string Key,             // "{pid}:{createTime}"
    uint Pid,
    uint ParentPid,
    long CreateTime,
    string Name,
    string FamilyKey,
    string Category,        // "app", "browser", "dev", "system", "gpu", "service"
    string RiskLevel,       // "L0", "L1", "L2", "L3"
    bool IsCritical,
    bool IsSelfOrOwned,
    bool IsSuspended,
    bool IsEcoMode,
    double CpuPct,
    double CpuUtilityPct,
    double EquivCores,
    double PrivateWsMb,
    double WorkingSetMb,
    double CommitMb,
    double CommitRatio,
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
    double[] MemHist);

public sealed record TailSummary(
    int ProcessCount,
    double CpuPct,
    double EquivCores,
    double PrivateWsMb,
    double CommitMb,
    double IoReadMbSec,
    double IoWriteMbSec);

public sealed record SpikeEvent(
    long TimestampMs,
    string TimeLabel,
    string Kind,            // "CPU", "MEMORY", "DISK", "COMMIT"
    string Summary,
    string CulpritName,
    uint CulpritPid,
    double Value);

public sealed record HistoryTickSummary(
    long TimestampMs,
    string TimeLabel,
    double CpuTimePct,
    double CpuUtilityPct,
    double EquivCores,
    double PhysicalUsedPct,
    double CommitPct,
    double DiskTotalMbSec,
    double NetPhysicalMbps,
    bool HasSpike,
    string? SpikeLabel);

public sealed record HistoryTopProcess(
    uint Pid,
    long CreateTime,
    string Name,
    double CpuPct,
    double EquivCores,
    double PrivateWsMb,
    double CommitMb,
    double DeltaCpuPct,
    double DeltaCommitMb,
    double IoMbSec);

public sealed record HistoryFrame(
    HistoryTickSummary Summary,
    double[] CoreLoads,
    IReadOnlyList<HistoryTopProcess> TopProcesses);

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
    uint HandleCount);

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
    IReadOnlyList<SpikeEvent> Spikes);

public sealed record ProcessDetailInfo(
    uint Pid,
    long CreateTime,
    string Name,
    string ExePath,
    string CommandLine,
    bool CommandLineAccessDenied,
    string Publisher,
    string Description,
    ulong AffinityMask,
    ulong SystemAffinityMask,
    string PriorityName,
    bool IsCritical,
    bool IsSuspended,
    bool IsEcoMode,
    string RiskLevel,
    IReadOnlyList<string> Services,
    IReadOnlyList<NetworkConnectionEntry> Connections);

public sealed class TelemetryViewFilter
{
    public string SortBy { get; set; } = "cpu";      // cpu, mem, commit, disk, net, pid, name
    public bool SortDesc { get; set; } = true;
    public string Search { get; set; } = "";
    public string Category { get; set; } = "all";    // all, app, browser, dev, system, gpu, service, inversion, suspended
    public int? CoreFilterIndex { get; set; }        // filter by cluster or core index
    public string? ClusterFilter { get; set; }       // "P" or "E"
    public HashSet<string> PinnedKeys { get; } = new(StringComparer.Ordinal);
    public string? SelectedKey { get; set; }
    public int MaxRows { get; set; } = 80;
}
