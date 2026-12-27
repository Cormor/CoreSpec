using CoreSpec.Telemetry;
using System.Text.Json;
using Xunit;

namespace CoreSpec.Tests;

public class HistoryIntegrityTests
{
    private const long Created = 133_456_789_012_345_679;
    private static readonly CoreSample Core = new(0, "P0", "P", 95, 11, 68, 9, 7, 4.21, 69);
    private static readonly CpuTelemetry Cpu = new("CPU", 1, 1, false, 1, 0, 3.2, 4.21,
        95, 112, 0.95, 11, 68, 9, 7, 73, new[] { Core }, "hwinfo");
    private static readonly MemoryTelemetry Memory = new(32, 18, 14, 56.25, 20, 40, 22,
        50, 8, 12, 1, 10, 6, 1, 1, 0.5, 2, true, 1, 4, "test.exe");
    private static readonly DiskTelemetry Disk = new(2, 3, 11, 2.5, 0.3, Array.Empty<DiskDriveTelemetry>());
    private static readonly NetworkTelemetry Net = new(5, 1, 0, 0, 10, 2, 0, 2, 8,
        Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>());
    private static readonly ProcessEntry Proc = new($"41:{Created}", 41, 12, Created, "test.exe",
        "test", "app", "L0", false, false, false, true, 11, 13, 0.11, 130, 150, 520, 4, true,
        1, 2, 32, 334, 10, 2, "WAN", ":80", "not saved", "", "", "", Array.Empty<double>(),
        NetDownBytesSec: 124, NetTotalBytesSec: 124, AffinityMask: 0x8000000000000001UL);

    [Fact]
    public void PartialRatesNeverGenerateAggregateSpikesOrInvalidateIndependentPressure()
    {
        var disk = Disk with { TotalReadMbSec = 500, TotalWriteMbSec = null, MaxLatencyMs = null, TotalQueueDepth = null };
        var net = Net with { PhysicalDownMbps = 85, PhysicalUpMbps = null };
        var cpu = Cpu with { TimeAvailable = false };
        Assert.Null(LoadPressure.Evaluate(cpu, Memory, disk));
        Assert.Null(SystemTelemetryEngine.DetectSpike(1, "", cpu, Memory, disk, net, 0, new[] { Proc }));
        Assert.Equal("queue", LoadPressure.Evaluate(cpu, Memory, disk with { TotalQueueDepth = 5 })?.Metric);
        Assert.Equal("DISK", SystemTelemetryEngine.DetectSpike(2, "", cpu, Memory,
            disk with { TotalWriteMbSec = 0 }, net, 0, new[] { Proc })?.Kind);
        Assert.Equal("NET", SystemTelemetryEngine.DetectSpike(3, "", cpu, Memory,
            disk, net with { PhysicalUpMbps = 0 }, 0, new[] { Proc })?.Kind);
    }

    [Fact]
    public void ReplayPreservesRateGapsWithoutFillingFromLaterReadings()
    {
        using var engine = new SystemTelemetryEngine();
        var tick = new HistoryTickSummary(1000, "12:00:00", null, null, null, 56, 50, null, null, false, null,
            DiskReadMbSec: 0, NetLoopbackMbps: 3);
        var frame = new HistoryFrame(tick, Array.Empty<double>(), Array.Empty<HistoryTopProcess>());
        engine.InjectHistoryFrameForTest(frame);
        engine.InjectHistoryFrameForTest(frame with { Summary = tick with { TimestampMs = 2000 }, DiskSummary = Disk, NetworkSummary = Net });
        var snap = engine.BuildSnapshot(replayOffsetSec: 1);
        Assert.True(snap.IsReplay);
        Assert.Equal(0d, snap.Disk.TotalReadMbSec);
        Assert.Null(snap.Disk.TotalWriteMbSec);
        Assert.Null(snap.Disk.MaxLatencyMs);
        Assert.Null(snap.Network.PhysicalDownMbps);
        Assert.Equal(3d, snap.Network.LoopbackDownMbps + snap.Network.LoopbackUpMbps);
        Assert.Null(snap.Timeline[0].NetPhysicalMbps);
        Assert.Null(snap.Timeline[0].DiskTotalMbSec);
    }

    [Fact]
    public void CpuGapDoesNotSignalOrHideOtherPressure()
    {
        var cpu = Cpu with { TimeAvailable = false };
        Assert.Null(LoadPressure.Evaluate(cpu, Memory, Disk));
        Assert.Null(SystemTelemetryEngine.DetectTier0SystemSpike(1, "", cpu, Memory, Disk, Net, 10));
        Assert.Equal("latency", LoadPressure.Evaluate(cpu, Memory, Disk with { MaxLatencyMs = 110 })?.Metric);
        Assert.Equal("COMMIT", SystemTelemetryEngine.DetectTier0SystemSpike(1, "", cpu,
            Memory with { CommitPct = 99 }, Disk, Net, 10)?.Kind);
    }

    [Fact]
    public void ReplayingInjectedFramesDoesNotRequireOrSampleALiveFrame()
    {
        using var engine = new SystemTelemetryEngine();
        var gpu = new GpuTelemetry(true, new[]
        {
            new GpuDeviceTelemetry("card", "1", new[] { "1" }, "GPU", 1, 2, null, false,
                41, "3D", 1024, 8192, 32, 1024, Array.Empty<GpuEngineTelemetry>(), GpuSensorsTelemetry.Unavailable)
        }, 77, true, new[] { new GpuProcessEntry(41, Created, "test.exe", "card", "3D", 40, 512, 32) });
        var self = new SelfOverheadTelemetry(62, 0.2, 19, 32, 3, 0.4, 1, 6, 9, 800);
        var readings = new HistoryReadings(Cpu, Memory, HistoryReadings.DeviceReadingsOnly(gpu),
            self, 72, 454, 41000, 5.2, null);
        var tick = new HistoryTickSummary(1000, "12:00:00", 95, 112, 0.95, 56.25, 50, 5, 6, false, null);
        var slice = engine.BuildHistoryProcessSliceForTest(new List<ProcessEntry> { Proc });
        tick = tick with { Pressure = LoadPressure.Evaluate(Cpu, Memory, Disk) };
        var historical = new HistoryFrame(tick, new[] { 95.0 }, slice, Disk, Net) { Readings = readings };
        engine.InjectHistoryFrameForTest(historical);
        var next = historical with
        {
            Summary = tick with { TimestampMs = 2000 },
            Readings = readings with { Gpu = GpuTelemetry.Disabled }
        };
        engine.InjectHistoryFrameForTest(next);
        engine.InjectHistoryFrameForTest(next with { Summary = tick with { TimestampMs = 3000 } });

        var replay = engine.BuildSnapshot(replayOffsetSec: 30);
        Assert.True(replay.IsReplay);
        Assert.Equal(2, replay.ReplayOffsetSec);
        Assert.Equal("crit", replay.HealthLevel);
        Assert.Contains("CPU 95%", replay.HealthReason);
        Assert.Equal(tick.Pressure, replay.Timeline[0].Pressure);
        Assert.Equal(Cpu, replay.Cpu);
        Assert.Equal(Core, Assert.Single(replay.Cpu.Cores));
        Assert.Equal(Memory, replay.Memory);
        Assert.Equal(Disk, replay.Disk);
        Assert.Equal(self, replay.Self);
        Assert.Equal(72, replay.TotalProcessCount);
        Assert.Equal(454, replay.TotalThreadCount);
        Assert.Equal(41000u, replay.TotalHandleCount);
        Assert.Equal(5.2, replay.ResponsivenessP95Ms);
        Assert.Equal(41, Assert.Single(replay.Gpu.Devices).UtilizationPct);
        Assert.Empty(replay.Gpu.Processes);
        Assert.Single(gpu.Processes);
        Assert.False(engine.BuildSnapshot(replayOffsetSec: 1).Gpu.Available);
        var row = Assert.Single(replay.Processes);
        Assert.Equal(Proc.Threads, row.Threads);
        Assert.Equal(Proc.Handles, row.Handles);
        Assert.Equal(Proc.ParentPid, row.ParentPid);
        Assert.Equal(Proc.BasePriority, row.BasePriority);
        Assert.Equal(Proc.CreateTime, row.CreateTime);
        Assert.Equal(Proc.CpuUtilityPct, row.CpuUtilityPct);
        Assert.Equal(Proc.WorkingSetMb, row.WorkingSetMb);
        Assert.Equal(Proc.AffinityMask, row.AffinityMask);
        Assert.True(row.IsEcoMode);
        Assert.True(row.IsCommitInversion);
        Assert.Empty(row.Publisher);

        var hidden = new TelemetryViewFilter { Search = "not-in-frame", SelectedKey = Proc.Key }.ToSnapshot();
        var selected = engine.BuildSnapshot(hidden, 2);
        Assert.Empty(selected.Processes);
        Assert.Equal(Proc.Key, selected.SelectedProcess?.Key);
        Assert.Contains("回放 ΔCPU", selected.SelectedProcess!.Description);
        Assert.Null(engine.BuildSnapshot(hidden with { SelectedKey = "41" }, 2).SelectedProcess);
        Assert.Null(engine.BuildSnapshot(hidden with { SelectedKey = $"41:{Created + 1}" }, 2).SelectedProcess);
        Assert.Null(engine.GetLatestRawFrame());
    }

    [Fact]
    public void ExactTimestampSurvivesRingAdvanceAndExpiresWithoutChangingTarget()
    {
        using var engine = new SystemTelemetryEngine();
        var filter = new TelemetryViewFilter().ToSnapshot();
        var live = engine.SampleOnce();
        var tick = new HistoryTickSummary(1000, "12:00:00", 95, 112, 0.95, 56.25, 50, 5, 6, false, null);
        var history = new HistoryFrame(tick, new[] { 95.0 }, Array.Empty<HistoryTopProcess>());
        var spike = new SpikeEvent(852, "11:59:59", "CPU", "CPU", Proc.Name, Proc.Pid, 95, Created);
        engine.InjectHistoryFrameForTest(history, spike);

        var newest = engine.BuildSnapshot(filter, 1, replayTimestampMs: tick.TimestampMs);
        Assert.True(newest.IsReplay);
        Assert.Equal(0, newest.ReplayOffsetSec);
        Assert.Equal(tick.TimestampMs, newest.TimestampMs);
        Assert.False(engine.BuildSnapshot(filter, 0).IsReplay);

        // First verify the actual Tier-0 producer retained the complete sensor sample.
        var first = engine.BuildSnapshot(filter, 1);
        Assert.Equal(live.Cpu, first.Cpu);
        Assert.Equal(live.Memory, first.Memory);
        Assert.Null(first.Memory.CompressedGb);
        Assert.Null(first.Memory.InversionCount);
        Assert.Equal(live.Self, first.Self);
        Assert.Equal(live.Disk, first.Disk);
        Assert.False(first.Gpu.Available);
        engine.ClearReplayPin();

        for (int i = 2; i <= 60; i++)
            engine.InjectHistoryFrameForTest(history with { Summary = tick with { TimestampMs = i * 1000 } });
        var oldest = engine.BuildSnapshot(filter, 1, replayTimestampMs: tick.TimestampMs);
        Assert.True(oldest.IsReplay);
        Assert.Equal(59, oldest.ReplayOffsetSec);
        Assert.Equal(tick.TimestampMs, oldest.TimestampMs);
        Assert.Equal(spike.TimestampMs, oldest.Timeline[0].SpikeTimestampMs);
        Assert.Equal(spike.CulpritCreateTime, Assert.Single(oldest.Spikes.Where(s => s.TimestampMs == 852)).CulpritCreateTime);

        // Persistent replay pin keeps the selected historical frame pinned even after ring wraps.
        engine.InjectHistoryFrameForTest(history with { Summary = tick with { TimestampMs = 61000 } });
        var stillPinned = engine.BuildSnapshot(filter, 1, replayTimestampMs: tick.TimestampMs);
        Assert.True(stillPinned.IsReplay);
        Assert.Equal(tick.TimestampMs, stillPinned.TimestampMs);

        // Explicit ClearReplayPin releases the pin; requesting an evicted timestamp then falls back to live.
        engine.ClearReplayPin();
        var expired = engine.BuildSnapshot(filter, 1, replayTimestampMs: tick.TimestampMs);
        Assert.False(expired.IsReplay);
        Assert.Equal(0, expired.ReplayOffsetSec);
        Assert.Equal(live.TimestampMs, expired.TimestampMs);
    }

    [Theory]
    [InlineData("CPU")]
    [InlineData("COMMIT")]
    [InlineData("DISK")]
    [InlineData("NET")]
    public void SpikeCarriesExactInstanceIdentity(string kind)
    {
        var spike = SystemTelemetryEngine.DetectSpike(1000, "12:00:00",
            Cpu with { TimePct = kind == "CPU" ? 95 : 10 },
            Memory with { CommitPct = kind == "COMMIT" ? 92 : 50 },
            Disk with { TotalReadMbSec = kind == "DISK" ? 700 : 0 },
            Net with { PhysicalDownMbps = 80 }, 0, new[] { Proc });
        Assert.NotNull(spike);
        Assert.Equal(kind, spike.Kind);
        Assert.Equal(Proc.Pid, spike.CulpritPid);
        Assert.Equal(Created, spike.CulpritCreateTime);
        var json = JsonSerializer.SerializeToElement(spike, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("133456789012345679", json.GetProperty("culpritCreateTime").GetString());
    }

    [Fact]
    public void FirstSightPreservesIdentityAndMemoryButNotInventedRatesOrDeltas()
    {
        using var engine = new SystemTelemetryEngine();
        var unknown = Proc with { RatesPending = true };
        var slice = engine.BuildHistoryProcessSliceForTest(new List<ProcessEntry> { unknown });
        var saved = Assert.Single(slice);
        Assert.True(saved.RatesPending);
        Assert.Null(saved.DeltaCpuPct);
        Assert.Null(saved.DeltaCommitMb);
        Assert.Equal("回放 ΔCPU — / Δ提交 —", SystemTelemetryEngine.HistoryChangeText(saved));

        var tick = new HistoryTickSummary(1000, "12:00:00", 95, 112, 0.95, 56.25, 50, 5, 6, false, null);
        var frame = new HistoryFrame(tick, Array.Empty<double>(), slice, Disk, Net);
        var leaders = HistoryLeaders.Project(1000, frame);
        Assert.Null(leaders.Cpu);
        Assert.Null(leaders.Disk);
        Assert.Equal(Proc.PrivateWsMb, leaders.Mem?.Value);
        Assert.Equal(Proc.CommitMb, leaders.Commit?.Value);
        engine.InjectHistoryFrameForTest(frame);
        engine.InjectHistoryFrameForTest(frame with { Summary = tick with { TimestampMs = 2000 } });
        var replay = engine.BuildSnapshot(new TelemetryViewFilter { SelectedKey = Proc.Key }.ToSnapshot(), 1);
        var row = Assert.Single(replay.Processes);
        Assert.True(row.RatesPending);
        Assert.True(replay.SelectedProcess?.RatesPending);
        Assert.Null(row.CpuUtilityPct);
        Assert.Equal(Proc.CommitMb, row.CommitMb);

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.True(JsonSerializer.SerializeToElement(row, json).GetProperty("ratesPending").GetBoolean());
        Assert.False(JsonSerializer.SerializeToElement(Proc, json).TryGetProperty("ratesPending", out _));
    }

    [Theory]
    [InlineData("CPU")]
    [InlineData("DISK")]
    public void AWaitingRowCannotExplainARatePeak(string kind)
    {
        var cold = Proc with { RatesPending = true };
        var quiet = Proc with { Pid = 14, CpuPct = 0, IoReadMbSec = 0, IoWriteMbSec = 0 };
        var spike = new SpikeEvent(1000, "12:00:00", kind, "负载升高", "整机系统", 0, 90);
        Assert.Same(spike, SystemTelemetryEngine.WithConcurrentProcess(spike, new[] { cold, quiet }));
        var measured = quiet with { CpuPct = 0.01, IoReadMbSec = 0.1 };
        Assert.Equal(measured.Pid, SystemTelemetryEngine.WithConcurrentProcess(spike, new[] { cold, measured }).CulpritPid);
    }

    [Fact]
    public void NetworkSpikeWithConnectionsButNoPhysicalRateDoesNotBlameAProcess()
    {
        var spike = SystemTelemetryEngine.DetectSpike(1000, "12:00:00", Cpu with { TimePct = 10 },
            Memory, Disk, Net with { PhysicalDownMbps = 80 }, 0,
            new[] { Proc with { NetTotalBytesSec = 0, NetDownBytesSec = 0 } });
        Assert.NotNull(spike);
        Assert.Equal(0u, spike.CulpritPid);
        Assert.Equal(0, spike.CulpritCreateTime);
    }
}
