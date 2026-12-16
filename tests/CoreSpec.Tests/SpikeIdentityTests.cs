using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class SpikeIdentityTests
{
    private static readonly CpuTelemetry Cpu = new("Synthetic", 4, 4, false, 0, 0, 3, 3,
        12, 12, 0.48, 10, 2, 0, 0, null, Array.Empty<CoreSample>());
    private static readonly MemoryTelemetry Memory = new(32, 16, 16, 50, 20, 40, 22,
        50, 8, 12, 1, 10, 6, 1, 1, 0.5, 2, true, 0, 0, null);
    private static readonly DiskTelemetry Disk = new(0, 0, 0, 0, 0, Array.Empty<DiskDriveTelemetry>());
    private static readonly NetworkTelemetry Net = new(0, 0, 0, 0, 0, 0, 0, 0, 0,
        Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>());
    private static readonly ProcessEntry Row = new("17:321", 17, 4, 321, "peer.exe", "peer", "app", "L0",
        false, false, false, false, 15, 15, 0.6, 100, 110, 150, 1.5, false,
        2, 4, 1, 2, 8, 2, "WAN", ":80", "", "", "", "", Array.Empty<double>(), NetTotalBytesSec: 100);
    private static readonly SpikeEvent Peak = new(900, "12:00:00", "CPU", "CPU 91%", "整机系统", 0, 91);
    private static readonly SpikeEvent WithPeer = SystemTelemetryEngine.WithConcurrentProcess(Peak, new[] { Row });
    private static readonly Dictionary<uint, PidNetRate> NoRates = new();

    private static HistoryFrame Frame(SpikeEvent spike) => new(
        new HistoryTickSummary(1000, "12:00:01", 44, 44, 1.76, 50, 50, 0, 0, true, spike.Summary,
            SpikeType: spike.Kind, SpikeTimestampMs: spike.TimestampMs, SpikeValue: spike.Value),
        Array.Empty<double>(), Array.Empty<HistoryTopProcess>()) { RecordedSpike = spike };

    [Fact]
    public void SlowNetworkSamplesUseOnlyTheLastTenSecondsWithoutPaddingGaps()
    {
        var baseline = new NetSpikeBaseline();
        baseline.Add(0, 2);
        baseline.Add(5000, 6);
        Assert.Equal(4, baseline.Average(10_000));
        Assert.True(SystemTelemetryEngine.IsNetSpikeCondition(16, baseline.Average(10_000)));
        Assert.Equal(6, baseline.Average(10_001));
        Assert.False(SystemTelemetryEngine.IsNetSpikeCondition(16, baseline.Average(10_001)));
        Assert.Equal(0, baseline.Average(3_600_000));
        Assert.False(SystemTelemetryEngine.IsNetSpikeCondition(16, baseline.Average(3_600_000)));
        Assert.True(SystemTelemetryEngine.IsNetSpikeCondition(50, baseline.Average(3_600_000)));
        for (int i = 0; i < 11; i++) baseline.Add(3_600_000 + i * 100, i);
        Assert.Equal(5.5, baseline.Average(3_601_100));
    }

    [Fact]
    public void FirstTrayEventIsEligibleAndSubsequentEventsRespectCooldown()
    {
        Assert.True(SystemTelemetryEngine.Tier0SpikeDue(null, 1));
        Assert.False(SystemTelemetryEngine.Tier0SpikeDue(1, 15_000));
        Assert.True(SystemTelemetryEngine.Tier0SpikeDue(1, 15_001));
    }

    [Fact]
    public void HistoryDoesNotAttachPidTrafficToAnUnknownInstance()
    {
        var history = new HistoryAccumulator();
        var rates = new Dictionary<uint, PidNetRate> { [17] = new(80, 30, 20) };
        var row = new HistoryTopProcess(17, 0, "unknown", 1, 1, 5, 5, 0, 0, 0, NetDownBytesSec: 99);
        history.Publish(1, 0, new() { row }, new() { (17, 0) });
        var unknown = Assert.Single(history.Take(2, true, rates).Rows);
        Assert.Equal(0, unknown.CreateTime);
        Assert.Equal(0, unknown.NetDownBytesSec + unknown.NetUpBytesSec + unknown.NetLoopbackBytesSec);
        history.Publish(3, 1, new() { row with { CreateTime = 321 } }, new() { (17, 321) });
        var known = Assert.Single(history.Take(4, true, rates).Rows);
        Assert.Equal(80, known.NetDownBytesSec);
        Assert.Equal(30, known.NetUpBytesSec);
    }

    [Fact]
    public void LateCompletionUpdatesOriginalFrameWithoutRepeatingThePeak()
    {
        var history = new HistoryAccumulator();
        history.Merge(10, Peak);
        Assert.Same(Peak, history.Take(20, true, NoRates).Spike);
        var cached = Frame(Peak);
        var sameValues = Peak with { };
        var newer = Frame(sameValues);
        var ring = new HistoryFrame?[] { newer, null, cached };
        var events = new List<SpikeEvent> { sameValues, Peak };
        history.Merge(21, sameValues);
        Assert.True(history.EnrichSpike(10, Peak, WithPeer, ring, events));
        Assert.Same(newer, ring[0]);
        Assert.Same(sameValues, events[0]);
        Assert.Same(WithPeer, events[1]);
        Assert.Equal(WithPeer.Summary, ring[2]!.Summary.SpikeLabel);
        Assert.Equal(Peak.Summary, cached.Summary.SpikeLabel);
        Assert.Equal(900, ring[2]!.Summary.SpikeTimestampMs);
        Assert.Equal(1000, ring[2]!.Summary.TimestampMs);
        Assert.False(history.EnrichSpike(10, Peak, WithPeer, ring, events));
        Assert.Same(sameValues, history.Take(30, true, NoRates).Spike);
        Assert.Null(history.Take(40, true, NoRates).Spike);
    }

    [Fact]
    public void PendingLeaderStaysWithItsOwnEventOrIsDiscardedWhenOutranked()
    {
        var history = new HistoryAccumulator();
        var ring = Array.Empty<HistoryFrame?>();
        var events = new List<SpikeEvent>();
        history.Merge(10, Peak);
        Assert.False(history.EnrichSpike(10, Peak, WithPeer, ring, events));
        Assert.Same(WithPeer, history.Take(20, true, NoRates).Spike);
        foreach (string kind in new[] { "CPU", "COMMIT" })
        {
            var winner = Peak with { Kind = kind, Value = 94 };
            history.Merge(30, Peak);
            history.Merge(31, winner);
            history.Merge(32, Peak with { Kind = "DISK", Value = 900 });
            Assert.False(history.EnrichSpike(30, Peak, WithPeer, ring, events));
            Assert.Same(winner, history.Take(40, true, NoRates).Spike);
        }
    }

    [Fact]
    public void PauseRingExpiryAndEventListEvictionNeverResurrectOldSamples()
    {
        var history = new HistoryAccumulator();
        var original = Frame(Peak);
        var ring = new HistoryFrame?[] { original };
        var events = new List<SpikeEvent> { Peak };
        history.Reset(100);
        history.Reset(200);
        Assert.False(history.EnrichSpike(99, Peak, WithPeer, ring, events));
        Assert.False(history.EnrichSpike(201, Peak, WithPeer, new HistoryFrame?[60], events));
        Assert.Same(Peak, Assert.Single(events));
        events.Clear();
        Assert.False(history.EnrichSpike(201, Peak, WithPeer, ring, events));
        Assert.Same(original, ring[0]);
        Assert.Empty(events);
        Assert.Null(history.Take(210, true, NoRates).Spike);
    }

    [Theory]
    [InlineData("CPU")]
    [InlineData("DISK")]
    [InlineData("COMMIT")]
    [InlineData("NET")]
    public void ZeroOrUnverifiedLeaderDoesNotNameAnotherProcess(string kind)
    {
        var system = Peak with { Kind = kind };
        var zero = Row with { CpuPct = 0, CommitMb = 0, IoReadMbSec = 0, IoWriteMbSec = 0, NetTotalBytesSec = 0 };
        Assert.Same(system, SystemTelemetryEngine.WithConcurrentProcess(system, new[] { zero }));
        var unknown = Row with { Pid = 21, Key = "21:0", CreateTime = 0 };
        Assert.Same(system, SystemTelemetryEngine.WithConcurrentProcess(system, new[] { unknown, zero }));
    }

    [Fact]
    public void ForegroundCommitLineIs85AndTrayStaysAt88WithoutRoundedFalsePositives()
    {
        var elevated = Memory with { CommitPct = 85 };
        Assert.Null(SystemTelemetryEngine.DetectTier0SystemSpike(1, "", Cpu, elevated, Disk, Net, 0));
        Assert.Equal("COMMIT", SystemTelemetryEngine.DetectSpike(1, "", Cpu, elevated, Disk, Net, 0, new[] { Row })?.Kind);
        Assert.Equal("COMMIT", SystemTelemetryEngine.DetectTier0SystemSpike(1, "", Cpu,
            elevated with { CommitPct = 88 }, Disk, Net, 0)?.Kind);
        Assert.Null(SystemTelemetryEngine.DetectSpike(1, "", Cpu, Memory, Disk with { TotalReadMbSec = 399.99 },
            Net with { PhysicalDownMbps = 49.99 }, 0, new[] { Row }));
    }
}
