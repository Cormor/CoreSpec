using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class HistoryContinuityTests
{
    private static readonly HistoryTopProcess Row = new(17, 1001, "first.exe", 10, 1, 44, 91, 1, 2, 0);
    private static readonly SpikeEvent Spike = new(990, "11:59:59", "NET", "NET", Row.Name, 17, 80, 1001);
    private static readonly Dictionary<uint, PidNetRate> Rates = new() { [17] = new(100, 30, 1) };

    [Fact]
    public void FirstMeasuredSliceRefreshesCandidateNotEarlierReplay()
    {
        var history = new HistoryAccumulator();
        var alive = new HashSet<(uint, long)> { (17, 1001) };
        history.Publish(10, 42, new() { Row with { RatesPending = true } }, alive);
        var cold = history.Take(20, true, Rates);
        Assert.Equal(-1, history.LastSliceEpoch);
        history.Publish(30, 42, new() { Row }, alive);
        Assert.Equal(42, history.LastSliceEpoch);
        Assert.False(Assert.Single(history.Take(40, true, Rates).Rows).RatesPending);
        Assert.True(Assert.Single(cold.Rows).RatesPending);
    }

    [Fact]
    public void ForcedPointHasNoImaginaryZeroSuccessor()
    {
        var ring = new ProcHistoryRing(8);
        ring.AccumulateSample(5, 100, forceCommit: true);
        ring.AccumulateSample(7, 101, forceCommit: false);
        Assert.Equal(new[] { 5d }, ring.CopyCpu());
        ring.AccumulateSample(9, 102, forceCommit: false);
        Assert.Equal(new[] { 5d, 7d }, ring.CopyCpu());
    }

    [Fact]
    public void PauseResumeDropsBothPendingDataAndLatePrePauseScans()
    {
        var history = new HistoryAccumulator();
        var alive = new HashSet<(uint, long)> { (17, 1001) };
        history.Publish(50, 1, new() { Row }, alive);
        history.Merge(50, Spike);
        history.Reset(100);
        history.Reset(200);
        history.Merge(75, Spike);
        history.Publish(75, 2, new() { Row }, alive);
        var first = history.Take(201, true, Rates);
        Assert.Null(first.Spike);
        Assert.Empty(first.Rows);
        Assert.Equal(-1, history.LastSliceEpoch);

        history.Merge(210, Spike);
        history.Publish(210, 3, new() { Row }, alive);
        // A previous interval's late commit cannot consume the new pending spike.
        Assert.Null(history.Take(99, true, Rates).Spike);
        var second = history.Take(230, true, Rates);
        Assert.Equal(Spike, second.Spike);
        Assert.Equal(100, Assert.Single(second.Rows).NetDownBytesSec);
        var repeated = history.Take(300, true, Rates);
        Assert.Null(repeated.Spike);
        Assert.Single(repeated.Rows);
        history.Take(400, false, Rates);
        Assert.Empty(history.Take(500, true, Rates).Rows);
    }

    [Fact]
    public void LowFrequencySliceDropsReusedPidWithoutChangingAlreadyRecordedFrame()
    {
        var history = new HistoryAccumulator();
        history.Publish(1, 1, new() { Row }, new() { (17, 1001) });
        var recorded = history.Take(2, true, Rates);
        history.Publish(3, 1, null, new() { (17, 1002) });
        Assert.Empty(history.Take(4, true, Rates).Rows);
        Assert.Equal(1001, Assert.Single(recorded.Rows).CreateTime);
    }

    private static EtwPidDeltaBatch Batch(long bytes) => new(new Dictionary<uint, PidDeltaBytes>
    {
        [17] = new(bytes, 2 * bytes, 3 * bytes),
        [18] = new(1, 2, 3)
    }, 2, 0);

    [Fact]
    public void ReuseInvalidatesCacheAndMixedBatchesWithoutMutatingPublishedRates()
    {
        var window = new EtwRollingByteWindow();
        window.Push(Batch(700), 1000, 1000);
        var old = window.GetSmoothedRates(1000, out _);
        var after = window.SuppressPid(17, 1001);
        Assert.Equal(700, old[17].PhysDownBytesSec);
        Assert.False(after.ContainsKey(17));
        Assert.Equal(old[18], after[18]);
        Assert.False(window.GetSmoothedRates(1000, out _).ContainsKey(17));

        foreach (long tick in new long[] { 1100, 1500, 2000, 2100 })
        {
            window.Push(Batch(100), tick);
            var rates = window.GetSmoothedRates(tick, out _);
            Assert.False(rates.ContainsKey(17));
            Assert.True(rates[18].PhysDownBytesSec > 0);
        }
        window.Push(Batch(5), 2200);
        var fresh = window.GetSmoothedRates(2200, out _);
        Assert.Equal(new PidNetRate(5, 10, 15), fresh[17]);
        Assert.Same(fresh, window.GetSmoothedRates(2200, out _));
        window.Push(Batch(6), 3200);
        Assert.Equal(6, window.GetSmoothedRates(3200, out _)[17].PhysDownBytesSec);
    }

    [Fact]
    public void ExitedPidsRemainFencedForDelayedConnectionHarvestOnly()
    {
        var window = new EtwRollingByteWindow();
        window.Push(Batch(10), 1000);
        var original = window.GetSmoothedRates(1000, out _);
        var filtered = window.SuppressExited(new() { (17, 123), (21, 555) }, 1000);
        Assert.False(filtered.ContainsKey(17));
        Assert.Equal(original[18], filtered[18]);
        window.Push(Batch(100), 2000);
        window.Push(Batch(1), 3000);
        var resumed = window.GetSmoothedRates(3000, out _, lastConnectionTickMs: 800);
        Assert.Equal(1, resumed[17].PhysDownBytesSec);
        var blocked = window.GetBlockedConnections(800);
        Assert.NotNull(blocked);
        Assert.Contains(17u, blocked);
        Assert.Contains(21u, blocked);
        Assert.DoesNotContain(18u, blocked);
        window.GetSmoothedRates(3000, out _, lastConnectionTickMs: 3000);
        Assert.Null(window.GetBlockedConnections(800));
    }

    [Fact]
    public void MultipleReusesRestartTheFenceAndClearReleasesIt()
    {
        var window = new EtwRollingByteWindow();
        window.Push(Batch(10), 1000);
        window.SuppressPid(17, 1000);
        window.SuppressPid(17, 1900);
        window.Push(Batch(10), 2100);
        window.Push(Batch(10), 2400);
        Assert.False(window.GetSmoothedRates(2400, out _).ContainsKey(17));
        window.Clear();
        window.Push(Batch(12), 2500);
        Assert.Equal(12, window.GetSmoothedRates(2500, out _)[17].PhysDownBytesSec);
    }
}
