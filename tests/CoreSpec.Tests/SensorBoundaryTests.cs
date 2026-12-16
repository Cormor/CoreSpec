using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class SensorBoundaryTests
{
    private static readonly PdhLogicalDiskSample HotDisk = new("C:", 500 * 1024 * 1024, 0, 20, 0, 0, 1, 100);
    private static readonly PdhSampleResult HotFast = new(99, new Dictionary<int, double>(), null, null, null, new[] { HotDisk });

    [Fact]
    public void RateQueryUsesFirstSuccessAsBaselineEvenAfterFailedPrimer()
    {
        var baseline = new PdhTelemetryCollector.RateBaseline();
        Assert.False(baseline.Accept(false));
        Assert.False(baseline.Accept(true));
        Assert.True(baseline.Accept(true));
        baseline = default;
        Assert.False(baseline.Accept(true));
        Assert.False(baseline.Accept(false));
        Assert.True(baseline.Accept(true));
    }

    [Fact]
    public void RebasedFastSampleCannotCarryOverAnOlderDiskQuery()
    {
        var cold = new SystemTelemetryEngine.SensorInterval();
        Assert.False(cold.Waiting(0));
        Assert.Same(HotFast.Disks, cold.CurrentDisks(HotFast));
        var resumed = new SystemTelemetryEngine.SensorInterval(true, 100);
        Assert.Empty(resumed.CurrentDisks(HotFast));
        resumed.Disks = new[] { HotDisk with { ReadBytesSec = 0 } };
        Assert.Equal(0, Assert.Single(resumed.CurrentDisks(HotFast)).ReadBytesSec);
    }

    [Fact]
    public void RapidTransitionsIsolateDelayedWorkerResultsAndBoundWarmup()
    {
        var first = new SystemTelemetryEngine.SensorInterval(true, 100);
        var second = new SystemTelemetryEngine.SensorInterval(true, 101);
        first.Fast = HotFast;
        first.Network = new(new NetworkTelemetry(200, 0, 0, 0, 0, 0, 0, 0, 0,
            Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>()), true);
        first.Disks = HotFast.Disks;
        first.PrimeFast = first.PrimeAdapters = false;
        Assert.Null(second.Fast);
        Assert.Null(second.Network);
        Assert.Null(second.Disks);
        Assert.True(second.Waiting(250));
        second.PrimeFast = false;
        Assert.True(second.Waiting(1100));
        Assert.False(second.Waiting(1101));
        second.PrimeAdapters = false;
        Assert.False(second.Waiting(300));
    }

    [Fact]
    public void AdapterRatesOnlySpanAdjacentReadsButTotalsIncludePausedBytes()
    {
        var counters = new NetworkTelemetryCollector.AdapterCounters();
        counters.BeginScan(false);
        Assert.False(counters.Read(1, 0, 0, 1).Valid);
        counters.BeginScan(false);
        Assert.Equal(80, counters.Read(1, 10_000_000, 0, 1).Down, 5);
        counters.BeginScan(true);
        var first = counters.Read(1, 104_857_600, 0, 0.15);
        Assert.False(first.Valid);
        Assert.Equal(0, first.Down);
        Assert.Equal(100, first.TotalDown);
        counters.BeginScan(false);
        Assert.Equal(8, counters.Read(1, 105_007_600, 0, 0.15).Down, 5);
        counters.BeginScan(false); // missing or failed scan
        counters.BeginScan(false);
        Assert.False(counters.Read(1, 205_007_600, 0, 1).Valid);
        counters.BeginScan(false);
        Assert.False(counters.Read(1, 0, 0, 1).Valid);
        counters.BeginScan(false);
        Assert.True(counters.Read(1, 0, 0, 1).Valid);
    }

    [Fact]
    public void MissingRatesAndMeasuredZeroContributeDifferently()
    {
        var previous = new SystemTelemetryEngine.SensorInterval();
        previous.RecordNetwork(10, 900, true);
        var resumed = new SystemTelemetryEngine.SensorInterval(true, 15);
        resumed.RecordNetwork(200, 10, true);
        resumed.RecordNetwork(300, 0, false);
        Assert.Equal(10, resumed.Baseline.Average(300));
        resumed.RecordNetwork(400, 0, true);
        Assert.Equal(5, resumed.Baseline.Average(400));
    }

    [Fact]
    public void PausingWhileGovernanceRunsKeepsItsCpuCountersNotItsDisplayCaches()
    {
        var paused = new SystemTelemetryEngine.SensorInterval(true, 50, continuingGovernance: true);
        Assert.False(paused.ResetCpu);
        Assert.False(paused.TakeProcessPrimer(complete: true));
        Assert.True(paused.PrimeAdapters);
        Assert.True(paused.PrimeFast);
        Assert.Null(paused.Fast);
        Assert.Null(paused.Network);
    }

    [Fact]
    public void ResumeSkipsOnlyFirstCompleteProcessScanForGovernance()
    {
        var cold = new SystemTelemetryEngine.SensorInterval();
        Assert.False(cold.TakeProcessPrimer(complete: true));
        var resumed = new SystemTelemetryEngine.SensorInterval(true, 200);
        Assert.True(resumed.ResetCpu);
        Assert.False(resumed.TakeProcessPrimer(complete: false));
        Assert.True(resumed.TakeProcessPrimer(complete: true));
        Assert.False(resumed.TakeProcessPrimer(complete: true));
    }

    [Fact]
    public void ProcessChartRetainsCommittedPointsButDropsUnfinishedPeak()
    {
        var ring = new ProcHistoryRing(10);
        ring.AccumulateSample(5, 1, true);
        ring.AccumulateSample(99, 1, false);
        ring.DiscardPending();
        ring.AccumulateSample(7, 2, false);
        ring.AccumulateSample(8, 3, false);
        Assert.Equal(new double[] { 5, 7 }, ring.CopyCpu());
        Assert.Equal(8, ring.PeakCpu());
    }
}
