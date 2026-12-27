using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class HistoryReplayTests
{
    [Fact]
    public void ReplaySnapshot_UsesTrueHistoricalDiskAndNetwork_NotLiveValues()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true);
        // Capture initial live baseline
        engine.SampleOnce(forceProcessScan: true);

        var histDisk = new DiskTelemetry(
            TotalReadMbSec: 123.45,
            TotalWriteMbSec: 67.89,
            TotalIops: 4200,
            MaxLatencyMs: 12.3,
            TotalQueueDepth: 3.5,
            Drives: new[]
            {
                new DiskDriveTelemetry("C:", "OS", 123.45, 67.89, 2500, 1700, 12.3, 3.5, 80.0, 1000, 400, null)
            });

        var histNet = new NetworkTelemetry(
            PhysicalDownMbps: 88.5,
            PhysicalUpMbps: 22.25,
            LoopbackDownMbps: 6.4,
            LoopbackUpMbps: 3.1,
            ActiveTcpCount: 40,
            ActiveUdpCount: 12,
            LoopbackConnCount: 5,
            LanConnCount: 15,
            WanConnCount: 20,
            Adapters: Array.Empty<NetworkAdapterTelemetry>(),
            Connections: Array.Empty<NetworkConnectionEntry>(),
            IsElevated: true,
            PerProcessNetStatus: "active",
            PerProcessNetError: "",
            EtwEventsLost: 0,
            EtwEventsPerSec: 1200);

        var histTick = new HistoryTickSummary(
            TimestampMs: 1_700_000_000_000,
            TimeLabel: "12:00:01",
            CpuTimePct: 44.5,
            CpuUtilityPct: 52.0,
            EquivCores: 8.9,
            PhysicalUsedPct: 61.2,
            CommitPct: 70.4,
            DiskTotalMbSec: 191.3,
            NetPhysicalMbps: 110.75,
            HasSpike: true,
            SpikeLabel: "网络流量尖峰 110.8 Mbps (download.exe)",
            DiskReadMbSec: 123.45,
            DiskWriteMbSec: 67.89,
            NetDownMbps: 88.5,
            NetUpMbps: 22.25,
            NetLoopbackMbps: 9.5,
            PerProcessNetRecorded: true);

        var histProcs = new[]
        {
            new HistoryTopProcess(
                Pid: 7777,
                CreateTime: 999999,
                Name: "download.exe",
                CpuPct: 12.5,
                EquivCores: 2.5,
                PrivateWsMb: 320,
                CommitMb: 400,
                DeltaCpuPct: 4.0,
                DeltaCommitMb: 10,
                IoMbSec: 80.0,
                NetDownBytesSec: 10_000_000,
                NetUpBytesSec: 1_500_000,
                NetLoopbackBytesSec: 0,
                ActiveConnections: 8,
                IoReadMbSec: 5.0,
                IoWriteMbSec: 75.0)
        };

        var spike = new SpikeEvent(histTick.TimestampMs, histTick.TimeLabel, "NET", histTick.SpikeLabel!, "download.exe", 7777, 110.8);
        engine.InjectHistoryFrameForTest(new HistoryFrame(histTick, new[] { 44.5 }, histProcs, histDisk, histNet), spike);

        // Capture a newer LIVE frame so offset=1 points to the injected historical frame
        engine.SampleOnce(forceProcessScan: true);

        var filter = new TelemetryViewFilterSnapshot("all", "", "netTotal", true, "", -1, 40, "overview", Array.Empty<string>(), false);
        var replay = engine.BuildSnapshot(filter, replayOffsetSec: 1, suspendedLedgerCount: 2);

        Assert.True(replay.IsReplay);
        Assert.Equal(1, replay.ReplayOffsetSec);
        Assert.Equal(2, replay.SuspendedLedgerCount);

        // Must reflect historical Disk & Network, NOT live!
        Assert.Equal(123.45, replay.Disk.TotalReadMbSec);
        Assert.Equal(67.89, replay.Disk.TotalWriteMbSec);
        Assert.Equal(88.5, replay.Network.PhysicalDownMbps);
        Assert.Equal(22.25, replay.Network.PhysicalUpMbps);
        Assert.Equal(6.4, replay.Network.LoopbackDownMbps);

        var proc = Assert.Single(replay.Processes);
        Assert.Equal("download.exe", proc.Name);
        Assert.Equal("", proc.Publisher);
        Assert.Contains("回放 ΔCPU", proc.Description);
        Assert.Equal(10_000_000, proc.NetDownBytesSec);
        Assert.Equal(1_500_000, proc.NetUpBytesSec);
        Assert.Equal(11_500_000, proc.NetTotalBytesSec);
        Assert.Equal(5.0, proc.IoReadMbSec);
        Assert.Equal(75.0, proc.IoWriteMbSec);

        // Timeline must expose all v1.1 multi-dimensional fields
        Assert.Contains(replay.Timeline, t =>
            t.DiskReadMbSec == 123.45 &&
            t.DiskWriteMbSec == 67.89 &&
            t.NetDownMbps == 88.5 &&
            t.NetUpMbps == 22.25 &&
            t.NetLoopbackMbps == 9.5 &&
            t.PerProcessNetRecorded);

        Assert.Contains(replay.Spikes, s => s.Kind == "NET" && s.CulpritName == "download.exe");
    }

    [Fact]
    public void ReplaySnapshot_PublisherIsEmpty_AndSortingByPublisherFallsBackToCpuThenPid()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true);
        engine.SampleOnce(forceProcessScan: true);

        var histTick = new HistoryTickSummary(
            TimestampMs: 1_700_000_001_000,
            TimeLabel: "12:00:02",
            CpuTimePct: 30.0,
            CpuUtilityPct: 35.0,
            EquivCores: 4.0,
            PhysicalUsedPct: 50.0,
            CommitPct: 55.0,
            DiskTotalMbSec: 10.0,
            NetPhysicalMbps: 5.0,
            HasSpike: false,
            SpikeLabel: null);

        var histProcs = new[]
        {
            new HistoryTopProcess(300, 1000, "low.exe", 5.0, 0.5, 100, 120, 1.0, 2, 0.0),
            new HistoryTopProcess(200, 1000, "tie-higher-pid.exe", 20.0, 2.0, 150, 180, 2.0, 4, 0.0),
            new HistoryTopProcess(100, 1000, "tie-lower-pid.exe", 20.0, 2.0, 140, 160, 0.5, -1, 0.0),
            new HistoryTopProcess(400, 1000, "top.exe", 45.0, 4.5, 300, 350, 10.0, 20, 1.0)
        };

        engine.InjectHistoryFrameForTest(new HistoryFrame(histTick, new[] { 30.0 }, histProcs));
        engine.SampleOnce(forceProcessScan: true);

        // Even with sortBy="publisher" and sortDesc=false, REPLAY must fallback deterministically to CpuPct desc + Pid asc
        var filter = new TelemetryViewFilterSnapshot("all", "", "publisher", false, "", -1, 40, "processes", Array.Empty<string>(), false);
        var replay = engine.BuildSnapshot(filter, replayOffsetSec: 1);

        Assert.True(replay.IsReplay);
        Assert.Equal(4, replay.Processes.Count);
        Assert.All(replay.Processes, p =>
        {
            Assert.Equal("", p.Publisher);
            Assert.Contains("回放 ΔCPU", p.Description);
        });

        Assert.Equal(new uint[] { 400, 100, 200, 300 }, replay.Processes.Select(p => p.Pid).ToArray());
    }

    [Fact]
    public void NetSpikeDetection_ThresholdAnd3xMovingAverageRules()
    {
        // >= 50 Mbps always triggers NET spike
        Assert.True(SystemTelemetryEngine.IsNetSpikeCondition(50.0, 40.0));
        Assert.True(SystemTelemetryEngine.IsNetSpikeCondition(120.0, 0.0));

        // >= 16 Mbps AND >= 3x recent 10s average triggers NET spike
        Assert.True(SystemTelemetryEngine.IsNetSpikeCondition(18.0, 5.0));

        // < 16 Mbps never triggers even if > 3x
        Assert.False(SystemTelemetryEngine.IsNetSpikeCondition(12.0, 1.0));

        // >= 16 Mbps but < 3x recent average and < 50 Mbps does NOT trigger
        Assert.False(SystemTelemetryEngine.IsNetSpikeCondition(25.0, 10.0));

        // Verify DetectSpike produces Kind == "NET" with highest network culprit
        var cpu = new CpuTelemetry("CPU", 8, 4, false, 4, 0, 3.5, 3.5, 10, 10, 0.8, 8, 2, 0, 0, null, Array.Empty<CoreSample>());
        var mem = new MemoryTelemetry(32, 16, 16, 50, 20, 40, 22, 50, 8, 12, 1, 10, 6, 1, 1, 0.5, 2, true, 0, 0, null);
        var disk = new DiskTelemetry(1, 1, 10, 1, 0.1, Array.Empty<DiskDriveTelemetry>());
        var net = new NetworkTelemetry(60.0, 15.0, 0, 0, 10, 2, 0, 2, 8, Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>());
        var procs = new[]
        {
            new ProcessEntry("1:1", 1, 0, 1, "idle.exe", "idle", "app", "L0", false, false, false, false, 1, 1, 0.1, 50, 50, 50, 1, false, 0, 0, 1, 10, 8, 1, "WAN", ":80", "", "", "", "", Array.Empty<double>(), NetDownBytesSec: 100, NetUpBytesSec: 100, NetTotalBytesSec: 200),
            new ProcessEntry("2:2", 2, 0, 2, "steam.exe", "steam", "app", "L0", false, false, false, false, 5, 5, 0.4, 200, 200, 250, 1.25, false, 0, 0, 4, 80, 8, 5, "WAN", ":443", "", "", "", "", Array.Empty<double>(), NetDownBytesSec: 7_500_000, NetUpBytesSec: 500_000, NetTotalBytesSec: 8_000_000)
        };

        var ev = SystemTelemetryEngine.DetectSpike(123456, "12:00:00", cpu, mem, disk, net, 2.0, procs);
        Assert.NotNull(ev);
        Assert.Equal("NET", ev!.Kind);
        Assert.Equal("steam.exe", ev.CulpritName);
        Assert.Equal(2u, ev.CulpritPid);
    }

    [Fact]
    public void ReplayPin_Survives120Frames_VerifiesLeaderCreateTime_AndSelectedLiveAliveTriState()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true);
        var baseLive = engine.SampleOnce(forceProcessScan: true);

        const long histTs = 1_700_005_000_000;
        var histTick = new HistoryTickSummary(
            TimestampMs: histTs,
            TimeLabel: "12:10:00",
            CpuTimePct: 55.0,
            CpuUtilityPct: 60.0,
            EquivCores: 4.0,
            PhysicalUsedPct: 62.0,
            CommitPct: 68.0,
            DiskTotalMbSec: 40.0,
            NetPhysicalMbps: 25.0,
            HasSpike: true,
            SpikeLabel: "CPU 峰值",
            PerProcessNetRecorded: true);

        const long ctAlive = 133456789012345701L;
        const long ctReusedOld = 133456789012345702L;
        const long ctReusedNew = 133456789012349999L;
        const long ctExited = 133456789012345703L;

        var histProcs = new[]
        {
            new HistoryTopProcess(7001, ctAlive, "alive.exe", 42.0, 2.0, 200, 220, 5.0, 10, 10.0, 1_000, 500, 0, 1),
            new HistoryTopProcess(7002, ctReusedOld, "reused.exe", 20.0, 1.0, 500, 400, 2.0, 5, 5.0, 500, 100, 0, 1),
            new HistoryTopProcess(7003, ctExited, "exited.exe", 15.0, 0.8, 120, 600, 1.0, 2, 35.0, 9_000_000, 1_000_000, 0, 4)
        };
        engine.InjectHistoryFrameForTest(new HistoryFrame(histTick, new[] { 55.0 }, histProcs));

        // 1. ReadHistoryLeaders returns 64-bit CreateTime for all 5 leaders and pins _reviewWindowFrames.
        var leaders = Assert.Single(engine.ReadHistoryLeaders(new[] { histTs }));
        Assert.Equal(ctAlive, leaders.Cpu!.Value.CreateTime);
        Assert.Equal(ctReusedOld, leaders.Mem!.Value.CreateTime);
        Assert.Equal(ctExited, leaders.Commit!.Value.CreateTime);
        Assert.Equal(ctExited, leaders.Disk!.Value.CreateTime);
        Assert.Equal(ctExited, leaders.Net!.Value.CreateTime);

        // 2. Write 120 new frames (2 full ring wraps) while review dialog is open -> histTs still hits _reviewWindowFrames.
        for (int i = 1; i <= 120; i++)
        {
            var t = histTick with { TimestampMs = histTs + i * 1000L, HasSpike = false, SpikeLabel = null };
            engine.InjectHistoryFrameForTest(new HistoryFrame(t, new[] { 10.0 }, Array.Empty<HistoryTopProcess>()));
        }

        var filter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 40, "overview", Array.Empty<string>(), false);
        var replay = engine.BuildSnapshot(filter, replayOffsetSec: 1, replayTimestampMs: histTs);
        Assert.True(replay.IsReplay);
        Assert.Equal(histTs, replay.TimestampMs);

        // 3. While pinned in replay, write 120 more frames and query repeatedly with varied filters -> never kicked back to live.
        for (int i = 121; i <= 240; i++)
        {
            var t = histTick with { TimestampMs = histTs + i * 1000L, HasSpike = false, SpikeLabel = null };
            engine.InjectHistoryFrameForTest(new HistoryFrame(t, new[] { 12.0 }, Array.Empty<HistoryTopProcess>()));
        }

        foreach (var sortBy in new[] { "cpu", "mem", "commit", "io" })
        {
            var r = engine.BuildSnapshot(filter with { SortBy = sortBy }, replayOffsetSec: 1, replayTimestampMs: histTs);
            Assert.True(r.IsReplay);
            Assert.Equal(histTs, r.TimestampMs);
        }

        // 4. Inject a live frame to verify SelectedLiveAlive tri-state (alive / exited / PID-reused) + live null.
        static ProcessEntry LiveRow(uint pid, long ct, string name) =>
            new($"{pid}:{ct}", pid, 0, ct, name, name, "app", "L0", false, false, false, false,
                5, 5, 0.2, 100, 100, 120, 1.2, false, 0, 0, 2, 20, 8, 0, "", "", "", "", "", "", Array.Empty<double>());

        var liveFrame = baseLive with
        {
            TimestampMs = histTs + 241_000L,
            AllProcesses = new List<ProcessEntry>
            {
                LiveRow(7001, ctAlive, "alive.exe"),
                LiveRow(7002, ctReusedNew, "new-owner.exe")
            }
        };
        engine.InjectProcessFrameForTest(liveFrame);

        var selAlive = engine.BuildSnapshot(filter with { SelectedKey = $"7001:{ctAlive}" }, replayOffsetSec: 1, replayTimestampMs: histTs);
        Assert.True(selAlive.IsReplay);
        Assert.True(selAlive.SelectedLiveAlive);

        var selExited = engine.BuildSnapshot(filter with { SelectedKey = $"7003:{ctExited}" }, replayOffsetSec: 1, replayTimestampMs: histTs);
        Assert.True(selExited.IsReplay);
        Assert.False(selExited.SelectedLiveAlive);

        var selPidReused = engine.BuildSnapshot(filter with { SelectedKey = $"7002:{ctReusedOld}" }, replayOffsetSec: 1, replayTimestampMs: histTs);
        Assert.True(selPidReused.IsReplay);
        Assert.False(selPidReused.SelectedLiveAlive);

        // Live frame (not replay) keeps SelectedLiveAlive == null and releases replay pin.
        var backToLive = engine.BuildSnapshot(filter with { SelectedKey = $"7001:{ctAlive}" }, replayOffsetSec: 0, replayTimestampMs: 0);
        Assert.False(backToLive.IsReplay);
        Assert.Null(backToLive.SelectedLiveAlive);
        // Verify ring actually kept advancing while pinned (newest timeline timestamp is at +240s).
        Assert.Equal(histTs + 240_000L, backToLive.Timeline[^1].TimestampMs);

        // 5. After ClearReplayPin (or returning to live), old evicted timestamp & invalid timestamp both return IsReplay == false.
        engine.ClearReplayPin();
        Assert.False(engine.BuildSnapshot(filter, replayOffsetSec: 1, replayTimestampMs: histTs).IsReplay);
        Assert.False(engine.BuildSnapshot(filter, replayOffsetSec: 1, replayTimestampMs: 1).IsReplay);
    }
}
