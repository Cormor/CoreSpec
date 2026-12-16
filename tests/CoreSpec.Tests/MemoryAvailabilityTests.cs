using System.Text.Json;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class MemoryAvailabilityTests
{
    private const ulong GiB = 1UL << 30;
    private static readonly PdhSampleResult NoDetails =
        new(null, new Dictionary<int, double>(), null, null, null, Array.Empty<PdhLogicalDiskSample>());
    private static readonly CpuTelemetry Cpu =
        new("", 1, 1, false, 0, 0, 0, null, 5, null, .05, 5, 0, 0, 0, null, Array.Empty<CoreSample>());
    private static readonly DiskTelemetry Disk =
        new(0, 0, 0, 0, 0, Array.Empty<DiskDriveTelemetry>());
    private static readonly NetworkTelemetry Net =
        new(0, 0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>());

    private static PERFORMANCE_INFORMATION ValidPages => new()
    {
        PageSize = 8192,
        PhysicalTotal = 16 * 131072, PhysicalAvailable = 6 * 131072,
        CommitTotal = 14 * 131072, CommitLimit = 20 * 131072, CommitPeak = 17 * 131072,
        SystemCache = 4 * 131072, KernelPaged = 131072, KernelNonpaged = 65536
    };

    [Fact]
    public void PartialPdhDoesNotRelabelAllAvailableMemoryAsStandbyOrUnknownModifiedAsZero()
    {
        var pdh = NoDetails with { StandbyBytes = 3 * GiB };
        var data = SystemTelemetryEngine.ProjectSystemMemory(pdh,
            new SystemTelemetryEngine.ProcessMemoryReadings(GiB, 0, 0, null), ValidPages, default);
        Assert.Equal(6, data.PhysicalAvailableGb);
        Assert.False(data.HasDetailedStandbySplit);
        Assert.Null(data.StandbyGb);
        Assert.Null(data.FreeGb);
        Assert.Null(data.ModifiedGb);
        Assert.Equal(1, data.CompressedGb);
        Assert.Equal(9, data.WorkingActiveGb);
        Assert.Equal(1, data.KernelPagedGb);
        Assert.Equal(.5, data.KernelNonPagedGb);
        Assert.Equal(4, data.SystemCacheGb);
        Assert.Equal(14, data.CommitChargeGb);
        Assert.Equal(20, data.CommitLimitGb);
        Assert.Equal(17, data.CommitPeakGb);
        Assert.Equal(70, data.CommitPct);
        Assert.Equal(4, data.PagefileLimitGb);
    }

    [Fact]
    public void ValidZeroCountersAreNotMissing()
    {
        var perf = ValidPages;
        perf.KernelPaged = perf.KernelNonpaged = perf.SystemCache = 0;
        var pdh = NoDetails with { StandbyBytes = 6 * GiB, FreeBytes = 0, ModifiedBytes = 0 };
        var data = SystemTelemetryEngine.ProjectSystemMemory(pdh, null, perf, default);
        Assert.True(data.HasDetailedStandbySplit);
        Assert.Equal(6, data.StandbyGb);
        Assert.Equal(0, data.FreeGb);
        Assert.Equal(0, data.ModifiedGb);
        Assert.Equal(0, data.KernelPagedGb);
        Assert.Equal(0, data.KernelNonPagedGb);
        Assert.Equal(0, data.SystemCacheGb);
        Assert.Null(data.CompressedGb);
        Assert.Equal(10, data.WorkingActiveGb);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void ProcessScopedLimitsNeverBecomeSystemCommitOrPeak(int available)
    {
        var status = new MEMORYSTATUSEX
        {
            ullTotalPhys = 16 * GiB, ullAvailPhys = 6 * GiB,
            ullTotalPageFile = 8 * GiB, ullAvailPageFile = (ulong)available * GiB
        };
        var data = SystemTelemetryEngine.ProjectSystemMemory(NoDetails with { ModifiedBytes = GiB },
            null, default, status);
        Assert.Equal(62.5, data.PhysicalUsedPct);
        Assert.Equal(1, data.ModifiedGb);
        Assert.Equal(9, data.WorkingActiveGb);
        Assert.Null(data.CommitChargeGb);
        Assert.Null(data.CommitLimitGb);
        Assert.Null(data.CommitPeakGb);
        Assert.Null(data.CommitPct);
        Assert.Null(data.PagefileLimitGb);
        Assert.Null(data.KernelPagedGb);
        Assert.Null(data.KernelNonPagedGb);
        Assert.Null(data.SystemCacheGb);
        Assert.Null(LoadPressure.Evaluate(Cpu, data, Disk));
        Assert.Null(SystemTelemetryEngine.DetectTier0SystemSpike(1, "", Cpu, data, Disk, Net, 0));
        Assert.Equal("mem", LoadPressure.Evaluate(Cpu, data with { PhysicalUsedPct = 97 }, Disk)?.Metric);
        Assert.Equal("DISK", SystemTelemetryEngine.DetectTier0SystemSpike(1, "", Cpu, data,
            Disk with { TotalReadMbSec = 500 }, Net, 0)?.Kind);
    }

    [Fact]
    public void NoUsablePageSizeOrPhysicalFallbackCannotCreatePressureOrAnAvailableSplit()
    {
        var perf = ValidPages;
        perf.PageSize = 0;
        var data = SystemTelemetryEngine.ProjectSystemMemory(
            NoDetails with { ModifiedBytes = 0, StandbyBytes = 0, FreeBytes = 0 },
            new SystemTelemetryEngine.ProcessMemoryReadings(GiB, 1, 5, "sample"), perf, default);
        Assert.Equal(0, data.PhysicalTotalGb);
        Assert.Null(data.CommitPct);
        Assert.Null(data.ModifiedGb);
        Assert.False(data.HasDetailedStandbySplit);
        Assert.Equal(1, data.CompressedGb);
        Assert.Null(LoadPressure.Evaluate(Cpu, data with { PhysicalUsedPct = 99 }, Disk));
    }

    [Fact]
    public void MissingCommitNeitherStartsNorRearmsTrayObservation()
    {
        var gate = new TrayObservationSampler();
        var high = new HistoryTickSummary(1000, "", 5, null, .05, 50, 98, 0, 0,
            true, "commit", SpikeType: "COMMIT", SpikeTimestampMs: 1000);
        var missing = high with { CommitPct = null };
        Assert.Null(gate.Choose(missing, 0, false));
        Assert.Equal("commit", gate.Choose(high, 1, false));
        for (int i = 1; i <= 3; i++) Assert.Null(gate.Choose(missing, 1000L * i, false));
        Assert.Null(gate.Choose(high, 16000, false));
    }

    [Fact]
    public void LateSlowQueryOrErrorCannotReplaceANewerPublication()
    {
        var cache = new SystemTelemetryEngine.MemoryCache();
        var sample = new SystemTelemetryEngine.CachedSlowPerfSnapshot(1, 2, 3, 4096, 100, 4, true);
        long lateFailure = cache.Begin();
        long lateValue = cache.Begin();
        cache.Complete(cache.Begin(), sample);
        cache.Complete(lateFailure, null);
        cache.Complete(lateValue, sample with { SystemCacheGb = 99 });
        Assert.Same(sample, cache.Current);
        long stale = cache.Begin();
        cache.Complete(cache.Begin(), null);
        cache.Complete(stale, sample);
        Assert.Null(cache.Current!.SystemCacheGb);
        Assert.True(cache.Current.NtSysPerfVerified);
        Assert.Equal(4096, cache.Current.PageBytes);
    }

    [Fact]
    public void RetiredIntervalCannotRepublishOnRestartOrExit()
    {
        var before = new SystemTelemetryEngine.SensorInterval();
        var sample = new SystemTelemetryEngine.CachedSlowPerfSnapshot(1, 2, 3, 4096, 100, 4, true);
        before.Memory.Complete(before.Memory.Begin(), sample);
        long late = before.Memory.Begin();
        before.Memory.Retire();
        var after = new SystemTelemetryEngine.SensorInterval(true, 1000);
        Assert.Null(after.Memory.Current);
        Assert.Equal(0, after.Memory.LastSuccessMs);
        var current = sample with { SystemCacheGb = 0 };
        after.Memory.Complete(after.Memory.Begin(), current);
        before.Memory.Complete(late, sample);
        Assert.Null(before.Memory.Current);
        Assert.Same(current, after.Memory.Current);
        after.Memory.Retire();
        after.Memory.Complete(after.Memory.Begin(), sample);
        Assert.Null(after.Memory.Current);
    }

    [Fact]
    public void ReplayPreservesMissingDetailsAndDoesNotReadTheNewerCounterSample()
    {
        using var engine = new SystemTelemetryEngine();
        var missing = SystemTelemetryEngine.ProjectSystemMemory(NoDetails, null, default, default);
        var measured = SystemTelemetryEngine.ProjectSystemMemory(NoDetails, null, ValidPages, default);
        var tick = new HistoryTickSummary(1000, "", 5, null, .05, null, null, 0, 0, false, null);
        var readings = new HistoryReadings(Cpu, missing, GpuTelemetry.Disabled,
            new SelfOverheadTelemetry(1, 0, 1, 0, 0, 0, 0, 0, 0, 0), 0, 0, 0, null, null);
        var first = new HistoryFrame(tick, new[] { 5d }, Array.Empty<HistoryTopProcess>(), Disk, Net)
            { Readings = readings };
        engine.InjectHistoryFrameForTest(first);
        engine.InjectHistoryFrameForTest(first with
        {
            Summary = tick with { TimestampMs = 2000, PhysicalUsedPct = measured.PhysicalUsedPct, CommitPct = measured.CommitPct },
            Readings = readings with { Memory = measured }
        });
        var replay = engine.BuildSnapshot(replayOffsetSec: 1);
        Assert.True(replay.IsReplay);
        Assert.Equal("unknown", replay.HealthLevel);
        Assert.Equal(missing, replay.Memory);
        Assert.Null(replay.Timeline[0].PhysicalUsedPct);
        Assert.Null(replay.Timeline[0].CommitPct);
        Assert.Equal(70, replay.Timeline[1].CommitPct);
    }

    [Fact]
    public void MissingFieldsRoundTripInTheSameWireShapeAsLiveAndReplay()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var data = SystemTelemetryEngine.ProjectSystemMemory(NoDetails, null, default, default);
        var wire = JsonSerializer.SerializeToElement(data, options);
        foreach (string key in new[] { "commitPct", "commitChargeGb", "commitLimitGb", "commitPeakGb",
            "pagefileLimitGb", "modifiedGb", "standbyGb", "freeGb", "kernelPagedGb", "kernelNonPagedGb", "systemCacheGb" })
            Assert.Equal(JsonValueKind.Null, wire.GetProperty(key).ValueKind);
        var tick = new HistoryTickSummary(1000, "", 5, null, .05, null, null, 0, 0, false, null);
        var timeline = JsonSerializer.SerializeToElement(tick, options);
        Assert.Equal(JsonValueKind.Null, timeline.GetProperty("physicalUsedPct").ValueKind);
        Assert.Equal(JsonValueKind.Null, timeline.GetProperty("commitPct").ValueKind);
        Assert.Equal(tick, timeline.Deserialize<HistoryTickSummary>(options));
    }
}
