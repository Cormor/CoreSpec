using System.Text.Json;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class RateSamplingClockTests
{
    [Theory]
    [InlineData(100, 250)]
    [InlineData(250, 250)]
    [InlineData(500, 500)]
    [InlineData(750, 500)]
    [InlineData(800, 500)]
    [InlineData(900, 500)]
    [InlineData(1000, 500)]
    [InlineData(1100, 1000)]
    [InlineData(5000, 1000)]
    public void SourceAndHistoryDeadlinesAreIndependentOfForegroundCadence(int setting, int period)
    {
        Assert.Equal(period, SamplingClock.AdapterPeriod(setting));
        var disk = new RateClock();
        var network = new RateClock();
        const long start = 5000;
        long now = start, history = start + 1000, ui = start + setting;
        disk.Start(now, 1000, true);
        network.Start(now, period, true);
        var ticks = new List<long>();
        int disks = 0, tables = 0;
        var random = new Random(setting);
        while (now < start + 60_000)
        {
            // Hide for the middle twenty seconds. Inject both early wakes
            // and jitter; a wakeup is not permission to reset a deadline.
            bool tray = now - start is >= 20_000 and < 40_000;
            int wait = SamplingClock.Delay(now, history, tray ? long.MaxValue : ui,
                network.Due(period), disk.Due(1000));
            now += Math.Min(wait, random.Next(20, 700)) + random.Next(16);
            if (!tray && now >= ui) ui = now + setting;
            if (now >= history)
            {
                ticks.Add(now);
                history = SamplingClock.Next(history, now, 1000);
            }
            if (now >= disk.Due(1000))
            {
                disks++;
                disk.Start(now, 1000, false);
            }
            if (now >= network.Due(period))
            {
                tables++;
                network.Start(now, period, false);
            }
        }
        Assert.Equal(60, disks);
        Assert.Equal(60_000 / period, tables);
        Assert.Equal(60, ticks.Count);
        for (int i = 0; i < ticks.Count; i++)
            Assert.InRange(ticks[i] - start - (i + 1) * 1000, 0L, 15L);
    }

    [Fact]
    public void SwitchingToFasterSettingsPullsInTheFirstDeadlineButNeverPostponesOne()
    {
        var clock = new RateClock();
        clock.Start(5000, 1000, false);
        Assert.Equal(5250, clock.Due(250));
        clock.Start(5250, 250, false);
        Assert.Equal(5500, clock.Due(1000));
        clock.Start(5500, 1000, false);
        Assert.Equal(6500, clock.Due(1000));
    }

    [Fact]
    public void LongStallDoesNotBurstOrReuseExpiredData()
    {
        Assert.Equal(51_000, SamplingClock.Next(6000, 50_000, 1000));
        Assert.False(SamplingClock.Fresh(null, 1000));
        Assert.True(SamplingClock.Fresh(1000, 2500));
        Assert.False(SamplingClock.Fresh(1000, 2501));
        Assert.Equal(35, SamplingClock.Delay(5000, 5600, long.MaxValue, 5035, long.MaxValue));
    }

    private static HistoryRateSample Net(long time, double? down) =>
        new(time, null, null, down, 1, 0, false, true);

    private static HistoryRateSample Disk(long time, double? read) =>
        new(time, read, 4, null, null, null, true, false);

    [Fact]
    public void BetweenTicksOnlyAdditionalMeasuredBatchesSurviveIncludingRealGaps()
    {
        var log = new RateHistory();
        Assert.Null(log.Take(1000, null, null));
        log.Add(Net(1100, 0));
        log.Add(Net(1350, null));
        log.Add(Disk(1350, 15));
        log.Add(Net(1600, 2));
        log.Add(Net(1850, 3));
        log.Add(Disk(2100, 16)); // finished while the previous tick was being assembled
        var points = log.Take(2000, 1350, 1850)!;
        Assert.Equal(new long[] { 1100, 1350, 1600 }, points.Select(p => p.TimestampMs));
        Assert.All(points, p => { Assert.True(p.NetSampled); Assert.False(p.DiskSampled); });
        Assert.Equal(0, points[0].NetDownMbps);
        Assert.Null(points[1].NetDownMbps);
        Assert.Null(points[1].DiskReadMbSec);
        Assert.Equal(2, points[2].NetDownMbps);
        log.Add(Disk(2900, 17));
        var earlier = Assert.Single(log.Take(3000, 2900, 1850)!);
        Assert.True(earlier.DiskSampled);
        Assert.False(earlier.NetSampled);
        Assert.Equal(16, earlier.DiskReadMbSec);
        Assert.Null(log.Take(4000, 2900, null));
    }

    [Fact]
    public void SameMillisecondPublicationAfterCaptureBelongsToNextTickWithoutDuplicatingTheOtherSource()
    {
        var log = new RateHistory();
        log.Add(Disk(2000, 4));
        log.Add(Net(2000, 5));
        Assert.Null(log.Take(2000, 2000, 1750));
        log.Add(Net(2250, 6));
        var point = Assert.Single(log.Take(3000, 2000, 2250)!);
        Assert.True(point.NetSampled);
        Assert.False(point.DiskSampled);
        Assert.Equal(5, point.NetDownMbps);
        Assert.Equal(2000, point.TimestampMs);
        log.Add(Net(3000, 7));
        log.Add(Net(3250, 8));
        Assert.Equal(7, Assert.Single(log.Take(4000, 2000, 3250)!).NetDownMbps);
    }

    [Fact]
    public void FirstFrameKeepsEarlyBatchesFromTheSameNewInterval()
    {
        var log = new RateHistory();
        log.Add(Net(1200, 10));
        log.Add(Net(1450, 20));
        Assert.Equal(1200, Assert.Single(log.Take(1500, null, 1450)!).TimestampMs);
    }

    [Fact]
    public void PendingBatchesStayBoundedAndDoNotCrossClockReversalOrPause()
    {
        var before = new SystemTelemetryEngine.SensorInterval();
        before.Rates.Take(5000, null, null);
        for (int i = 1; i <= 30; i++) before.Rates.Add(Net(5000 + i * 250, i));
        var points = before.Rates.Take(13_000, null, 12_500)!;
        Assert.Equal(8, points.Length);
        Assert.Equal(29, points[^1].NetDownMbps);
        before.Rates.Add(Net(13500, 50));
        before.Rates.Add(Net(4900, 49));
        Assert.Null(before.Rates.Take(5100, null, 4900));
        var after = new SystemTelemetryEngine.SensorInterval(true, 6000);
        Assert.True(after.BreakBefore);
        Assert.Null(after.Rates.Take(6100, null, null));
    }

    [Fact]
    public void SmallActualDeltasDoNotBecomeZeroInDirectionTotalsOrWireSamples()
    {
        var counters = new NetworkTelemetryCollector.AdapterCounters();
        counters.BeginScan(false);
        counters.Read(7, 500, 10, 1);
        counters.CompleteTable();
        counters.BeginScan(false);
        var sample = counters.Read(7, 1000, 10, 1);
        var total = new NetworkTelemetryCollector.RateSum();
        total.Add(sample.Valid, sample.Down, sample.Up);
        var network = total.Read(counters.CompleteTable());
        Assert.Equal(.004, network.Down.GetValueOrDefault(), 12);
        Assert.Equal(0, network.Up);
        var disk = new DiskRateProjection().Read(new[]
        {
            new PdhLogicalDiskSample("C:", 4096, 0, null, null, null, null, null)
        });
        Assert.Equal(0.00390625, disk.TotalReadMbSec);
        Assert.Equal(0, disk.TotalWriteMbSec);
        Assert.Equal(disk.TotalReadMbSec, Assert.Single(disk.Drives).ReadMbSec);
        var log = new RateHistory();
        log.Add(Disk(1100, disk.TotalReadMbSec));
        log.Add(Net(1100, network.Down));
        var extra = Assert.Single(log.Take(2000, 1950, 1850)!);
        Assert.Equal(network.Down, extra.NetDownMbps);
        Assert.Equal(disk.TotalReadMbSec, extra.DiskReadMbSec);
    }

    [Fact]
    public async Task ActualCounterReadingsKeepTheirPrecisionThroughTheDeviceProjection()
    {
        using var adapters = new NetworkTelemetryCollector();
        using var pdh = new PdhTelemetryCollector();
        adapters.CollectAdapters(1);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(1000);
        var net = adapters.CollectAdapters(watch.Elapsed.TotalSeconds);
        var physical = net.Adapters.Where(a => NetworkTelemetryCollector.ShouldCountAsPhysicalAdapter(
            a.IsLoopback, a.IsUp, a.IsVirtual, false)).ToArray();
        if (net.PhysicalDownMbps is double down)
            Assert.Equal(down, physical.Sum(a => a.DownMbps!.Value), 7);
        if (net.PhysicalUpMbps is double up)
            Assert.Equal(up, physical.Sum(a => a.UpMbps!.Value), 7);
        var rows = pdh.RefreshDiskSamples();
        var disk = new DiskRateProjection().Read(rows);
        Assert.Equal(rows.Count, disk.Drives.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            Assert.Equal(rows[i].ReadBytesSec / 1048576, disk.Drives[i].ReadMbSec);
            Assert.Equal(rows[i].WriteBytesSec / 1048576, disk.Drives[i].WriteMbSec);
        }
        if (rows.Count == 0) Assert.Null(disk.TotalReadMbSec);
    }

    [Fact]
    public void PausePreservesOnlyRealUncommittedReadingsAndSplitsRepeatedShortIntervals()
    {
        var old = new RateHistory();
        old.Add(Net(900, 7));
        Assert.Null(old.Take(1000, null, 900));
        old.Add(Net(1150, 1));
        old.Add(Net(1400, 2));
        old.Add(Net(1650, 3));
        var paused = new RateHistory();
        paused.CarryTail(old, false, 1800);
        old.Add(Net(1850, 99)); // retired worker cannot amend the transferred tail
        var resumed = new RateHistory();
        resumed.CarryTail(paused, true, 1900);
        resumed.Add(Disk(2050, 4));
        var second = new RateHistory();
        second.CarryTail(resumed, true, 2100);
        var prior = second.TakePrior(2300)!;
        Assert.Equal(new long[] { 1150, 1400, 1650, 2050 }, prior.Select(p => p.TimestampMs));
        Assert.False(prior[0].BreakBefore);
        Assert.True(prior[3].BreakBefore);
        Assert.Null(second.TakePrior(2400));
    }

    [Fact]
    public void PauseTailDiscardsFutureReadingsAfterClockReversal()
    {
        var old = new RateHistory();
        old.Add(Net(1500, 1));
        old.Add(Net(1700, 2));
        var next = new RateHistory();
        next.CarryTail(old, false, 1800);
        Assert.Equal(1500, Assert.Single(next.TakePrior(1700)!).TimestampMs);
    }

    [Fact]
    public void DiskCooldownNeedsThreeIndependentReadingsNotThreeHistoryRows()
    {
        var gate = new TrayObservationSampler();
        var hot = new HistoryTickSummary(0, "", 5, null, null, 25, 30, 500, 0, true, "disk",
            SpikeType: "DISK", SpikeTimestampMs: 0) { DiskTimestampMs = 0 };
        var low = hot with { HasSpike = false, DiskTotalMbSec = 0, DiskTimestampMs = 900 };
        Assert.Equal("disk", gate.Choose(hot, 0, false));
        Assert.Null(gate.Choose(low, 1000, false));
        Assert.Null(gate.Choose(low with { DiskTimestampMs = 1900 }, 2000, false));
        Assert.Null(gate.Choose(low with { DiskTimestampMs = 1900 }, 3000, false));
        Assert.Null(gate.Choose(hot with { DiskTimestampMs = 14900 }, 15000, false));
        Assert.Null(gate.Choose(low with { DiskTimestampMs = 15900 }, 16000, false));
        Assert.Null(gate.Choose(low with
        {
            RateSamples = new[] { Disk(16900, 0), Net(17200, null) }, DiskTimestampMs = 17800
        }, 18000, false));
        Assert.Equal("disk", gate.Choose(hot with { DiskTimestampMs = 18900 }, 19000, false));
    }

    [Fact]
    public void SourceGapAndResumeInterruptTheLowReadingsEvenWhenAllSummaryValuesAreLow()
    {
        foreach (bool pause in new[] { false, true })
        {
            var gate = new TrayObservationSampler();
            var hot = new HistoryTickSummary(0, "", 5, null, null, 25, 30, 500, 0, true, "disk",
                SpikeType: "DISK") { DiskTimestampMs = 0 };
            var low = hot with { HasSpike = false, DiskTotalMbSec = 0 };
            Assert.Equal("disk", gate.Choose(hot, 0, false));
            gate.Choose(low with { DiskTimestampMs = 900 }, 1000, false);
            gate.Choose(low with { DiskTimestampMs = 1900 }, 2000, false);
            gate.Choose(low with { DiskTimestampMs = pause ? 2900 : 3600, BreakBefore = pause }, 4000, false);
            Assert.Null(gate.Choose(hot with { DiskTimestampMs = 14900 }, 15000, false));
        }
    }

    [Fact]
    public void RepeatedPhysicalBatchDoesNotWeightTheNetworkBaselineTwice()
    {
        var interval = new SystemTelemetryEngine.SensorInterval();
        interval.RecordNetwork(1000, 10, true, 900);
        interval.RecordNetwork(2000, 10, true, 900);
        interval.RecordNetwork(3000, 0, true, 2900);
        Assert.Equal(5, interval.Baseline.Average(3000));
    }

    [Fact]
    public void HistoryWireShapeOmitsEmptyBatchesAndDistinguishesMissingFromUnsampled()
    {
        var tick = new HistoryTickSummary(2000, "00:00:02", null, null, null, 10, 10, null, 4, false, null);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        Assert.DoesNotContain("rateSamples", JsonSerializer.Serialize(tick, options));
        var json = JsonSerializer.SerializeToElement(tick with
        {
            NetTimestampMs = 1900, RateSamples = new[] { Net(1500, null) }, BreakBefore = true
        }, options);
        Assert.Equal(1900, json.GetProperty("netTimestampMs").GetInt64());
        Assert.True(json.GetProperty("breakBefore").GetBoolean());
        var item = json.GetProperty("rateSamples")[0];
        Assert.True(item.GetProperty("netSampled").GetBoolean());
        Assert.False(item.GetProperty("diskSampled").GetBoolean());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("netDownMbps").ValueKind);
    }
}
