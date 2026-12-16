using System.Diagnostics;
using System.Text.Json;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class NetworkFocusHistoryTests
{
    private const uint Pid = 73;
    private const long Created = 134000000000000123;
    private static readonly PidNetRate Active = new(123.4, 35.6, 0);

    [Fact]
    public void SlowFullFrameIncludesEveryHarvestAndFastFrameOnlyTheCurrentOne()
    {
        var track = new NetworkFocusHistory(Pid, Created, 7);
        for (int i = 1; i <= 6; i++)
            track.Observe(i * 1000, new PidNetRate(i, 0, 0));
        var full = track.Project(true, false, 1);
        Assert.Equal(6000L, full.RateTimestampMs);
        Assert.Equal(6000L, full.ObservedAtMs);
        Assert.Equal(Enumerable.Range(1, 6).Select(i => (long)i * 1000), full.History!.Select(p => p.T));
        Assert.True(full.History![0].BreakBefore);
        Assert.All(full.History.Skip(1), p => Assert.False(p.BreakBefore));
        Assert.Same(full.History, track.Project(true, false, 2).History);
        track.Observe(6100, Active with { LoopbackBytesSec = 76.5 });
        var fast = track.Project(true, true, 3);
        Assert.Equal(6100L, Assert.Single(fast.History!).T);
        Assert.Equal(123.4, fast.DownBytesSec);
        Assert.Equal(6, full.History.Count);
        Assert.Equal(6d, full.DownBytesSec);
        var json = JsonSerializer.SerializeToElement(fast, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("134000000000000123", json.GetProperty("createTime").GetString());
        Assert.Equal(6100L, json.GetProperty("rateTimestampMs").GetInt64());
        Assert.Equal(6100L, json.GetProperty("observedAtMs").GetInt64());
        Assert.False(json.GetProperty("history")[0].GetProperty("breakBefore").GetBoolean());
        Assert.Equal(76.5, json.GetProperty("loopbackBytesSec").GetDouble());
        Assert.True(json.GetProperty("connectionsPending").GetBoolean());
        Assert.Equal(7L, json.GetProperty("subscriptionId").GetInt64());
        Assert.Equal(3L, json.GetProperty("projectionId").GetInt64());
        Assert.False(json.TryGetProperty("connectionCount", out _));
        Assert.False(json.TryGetProperty("connections", out _));
    }

    [Fact]
    public void MissingHarvestAndShortPauseBreakTheLineWithoutInventingAZero()
    {
        var track = new NetworkFocusHistory(Pid, Created, 7);
        var initial = track.Project(true, false, 4);
        Assert.Null(initial.RateTimestampMs);
        Assert.Null(initial.ObservedAtMs);
        track.Observe(1000, Active);
        track.Observe(1100, null);
        var missing = track.Project(true, true, 5);
        Assert.Empty(missing.History!);
        Assert.Null(missing.DownBytesSec);
        Assert.Null(missing.LoopbackBytesSec);
        Assert.Null(missing.RateTimestampMs);
        Assert.Equal(1100L, missing.ObservedAtMs);
        Assert.Single(track.Project(true, false, 6).History!);
        track.Observe(1200, default(PidNetRate));
        var zero = track.Project(true, true, 7);
        Assert.True(Assert.Single(zero.History!).BreakBefore);
        Assert.Equal(0d, zero.DownBytesSec);
        Assert.Equal(0d, zero.UpBytesSec);
        track.Interrupt();
        var interrupted = track.Project(false, false, 8);
        Assert.Null(interrupted.DownBytesSec);
        Assert.Equal(1200L, interrupted.ObservedAtMs);
        track.Observe(1300, Active);
        Assert.True(Assert.Single(track.Project(true, true, 9).History!).BreakBefore);
        track.Observe(3300, Active);
        Assert.True(Assert.Single(track.Project(true, true, 10).History!).BreakBefore);
    }

    [Fact]
    public void RollingWindowIsBoundedAndOldCopiesSurviveClockRollbackAndClear()
    {
        var track = new NetworkFocusHistory(Pid, Created, 7);
        for (int i = 1; i <= 700; i++) track.Observe(i * 100, Active);
        track.Observe(70000, Active);
        var before = track.Project(true, false, 11);
        Assert.Equal(601, before.History!.Count);
        Assert.Equal(10000L, before.History[0].T);
        Assert.True(track.Observe(15000, Active));
        Assert.False(track.Observe(15000, Active));
        var reset = Assert.Single(track.Project(true, false, 12).History!);
        Assert.True(reset.BreakBefore);
        Assert.Equal(15000L, reset.T);
        track.Clear();
        var cleared = track.Project(true, false, 13);
        Assert.Empty(cleared.History!);
        Assert.Null(cleared.ObservedAtMs);
        Assert.Equal(70000L, before.ObservedAtMs);
        Assert.Equal(601, before.History.Count);
        for (int i = 1; i <= 3000; i++) track.Observe(i, Active);
        Assert.InRange(track.Project(true, false, 14).History!.Count, 1, 1024);
    }

    [Fact]
    public void OnlyExactPositiveOwnerMatchesAndProjectionDoesNotEraseAnotherInstance()
    {
        var row = FlyoutTestFrames.Entry(Pid, false) with { CreateTime = Created };
        var focus = new NetworkFocusHistory(Pid, Created, 7);
        focus.Observe(1000, Active);
        Assert.True(focus.Matches(new[] { row }));
        Assert.False(focus.Matches(new[] { row with { CreateTime = Created + 1 } }));
        Assert.False(focus.Matches(Array.Empty<ProcessEntry>()));
        Assert.False(new NetworkFocusHistory(Pid, 0, 7).Matches(new[] { row with { CreateTime = 0 } }));
        Assert.Single(focus.Project(true, false, 15).History!);
    }

    [Fact]
    public void FullProjectionCannotTurnAnOldRowIntoANewReading()
    {
        using var engine = new SystemTelemetryEngine();
        var row = FlyoutTestFrames.Entry(Pid, false) with
        {
            Key = $"{Pid}:{Created}", CreateTime = Created, NetDownBytesSec = 789, NetUpBytesSec = 123
        };
        engine.InjectProcessFrameForTest(FlyoutTestFrames.Frame(row));
        var filter = new TelemetryViewFilter { ActiveView = "network", Search = "no-match" }.ToSnapshot();
        engine.SetNetworkFocus(Pid, 0);
        Assert.Null(engine.BuildSnapshot(filter).Network.Focus);
        engine.SetNetworkFocus(Pid, Created);
        var pending = Assert.IsType<NetworkFocusTelemetry>(engine.BuildSnapshot(filter).Network.Focus);
        Assert.True(pending.ConnectionsPending);
        Assert.Null(pending.ConnectionCount);
        Assert.Null(pending.Connections);
        engine.CompleteFocusRefresh(engine.NetworkFocusEpoch, CapturedProcessIdentity.IndexOwners(new[] { row }));
        for (int i = 0; i < 2; i++)
        {
            var focus = Assert.IsType<NetworkFocusTelemetry>(engine.BuildSnapshot(filter).Network.Focus);
            Assert.False(focus.EtwAvailable);
            Assert.Empty(focus.History!);
            Assert.Null(focus.DownBytesSec);
            Assert.Null(focus.UpBytesSec);
            Assert.Null(focus.RateTimestampMs);
            Assert.Empty(focus.Connections!);
            Assert.Equal(0, focus.ConnectionCount);
        }
        engine.InjectProcessFrameForTest(FlyoutTestFrames.Frame(row with
            { Key = $"{Pid}:{Created + 1}", CreateTime = Created + 1 }) with
            { ProcessScanStartTicks = Stopwatch.GetTimestamp() + 1 });
        Assert.Null(engine.BuildSnapshot(filter).Network.Focus);
    }

    [Fact]
    public void SuppressionAndCrossingBucketAreMissingButConfirmedIdleIsZero()
    {
        var window = new EtwRollingByteWindow();
        void Harvest(long ms, long bytes)
        {
            var deltas = new Dictionary<uint, PidDeltaBytes>();
            if (bytes != 0) deltas.Add(Pid, new(bytes, 0, 0));
            window.Push(new EtwPidDeltaBatch(deltas, deltas.Count, 0), ms, 500);
            window.GetSmoothedRates(ms, out _);
        }
        lock (window.SyncRoot)
        {
            Assert.Null(window.FocusRate(Pid));
            Harvest(1000, 10);
            Assert.Equal(10d, window.FocusRate(Pid)?.PhysDownBytesSec);
            window.SuppressPid(Pid, 1100);
            Harvest(2000, 100);
            Assert.Null(window.FocusRate(Pid));
            Harvest(2200, 200);
            Assert.Null(window.FocusRate(Pid));
            Harvest(2700, 0);
            Assert.Equal(0d, window.FocusRate(Pid)?.PhysDownBytesSec);
            Harvest(3000, 50);
            Assert.Equal(50d, window.FocusRate(Pid)?.PhysDownBytesSec);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FocusHasItsOwnTotalAndTop200IndependentOfPageFilters(bool networkPage)
    {
        using var net = new NetworkTelemetryCollector();
        var row = new NetworkConnectionEntry(Pid, "A", "TCP", "ESTABLISHED", "127.0.0.1", 4000,
            "127.0.0.1", 443, "LOOPBACK", CreateTime: Created);
        var rows = Enumerable.Range(0, 205).Select(i => row with { LocalPort = 4000 + i, UpBytesSec = i }).ToList();
        rows.Add(row with { Pid = Pid + 1, DownBytesSec = 123456 });
        net.PublishConnections(rows, rows.Count, 0, rows.Count, 0, 0);
        var subscription = new NetworkFocusHistory(Pid, Created, 7);
        subscription.ConnectionsReady();
        var focus = subscription.Project(false, false, 16);
        var result = SystemTelemetryEngine.ProjectFocusConnections(focus, net.Connections, networkPage, out var top);
        var filter = new TelemetryViewFilter { ActiveView = networkPage ? "network" : "overview",
            NetSearch = "not-a-connection" }.ToSnapshot();
        var projection = SystemTelemetryEngine.ProjectNetworkConnections(FlyoutTestFrames.Frame(),
            filter, net.Connections, 19, focus);
        Assert.Equal(206, projection.TotalConnectionCount);
        Assert.Equal(19L, projection.FocusEpoch);
        Assert.Equal(205, projection.Focus!.ConnectionCount);
        Assert.Equal(networkPage ? 0 : 200, projection.Connections.Count);
        Assert.Equal(205, result.ConnectionCount);
        Assert.Equal(200, top.Count);
        Assert.Equal(4204, top[0].LocalPort);
        Assert.Equal(4005, top[^1].LocalPort);
        if (networkPage) Assert.Same(top, result.Connections);
        else Assert.Null(result.Connections);
        var reused = SystemTelemetryEngine.ProjectFocusConnections(focus with { CreateTime = Created + 1 },
            net.Connections, true, out _);
        Assert.Equal(0, reused.ConnectionCount);
        Assert.Empty(reused.Connections!);
    }

    [Fact]
    public void ReopenRejectsPriorPendingCompletionAndExitRetiresFocusEvenWithReusedPid()
    {
        using var engine = new SystemTelemetryEngine();
        var row = FlyoutTestFrames.Entry(Pid, false) with { Key = $"{Pid}:{Created}", CreateTime = Created };
        engine.InjectProcessFrameForTest(FlyoutTestFrames.Frame(row));
        var owners = CapturedProcessIdentity.IndexOwners(new[] { row });
        var notifications = new List<long>();
        Assert.Equal(0L, engine.BuildSnapshot().Network.FocusEpoch);
        engine.SetNetworkFocus(Pid, Created, notifications.Add);
        long first = engine.NetworkFocusEpoch;
        engine.SetNetworkFocus(null);
        var closed = engine.BuildSnapshot().Network;
        Assert.Null(closed.Focus);
        Assert.True(closed.FocusEpoch > first);
        engine.SetNetworkFocus(Pid, Created, notifications.Add);
        long current = engine.NetworkFocusEpoch;
        Assert.True(current > closed.FocusEpoch);
        engine.SetNetworkFocus(Pid, Created);
        engine.CompleteFocusRefresh(first, owners);
        engine.CompleteFocusRefresh(current, CapturedProcessIdentity.IndexOwners(new[] { row with { CreateTime = Created + 1 } }));
        Assert.Empty(notifications);
        Assert.True(engine.BuildSnapshot().Network.Focus!.ConnectionsPending);
        engine.CompleteFocusRefresh(current, owners);
        engine.CompleteFocusRefresh(current, owners);
        Assert.Equal(current, Assert.Single(notifications));
        Assert.False(engine.BuildSnapshot().Network.Focus!.ConnectionsPending);
        engine.InjectProcessFrameForTest(FlyoutTestFrames.Frame(row with
            { Key = $"{Pid}:{Created + 1}", CreateTime = Created + 1 }) with
            { ProcessScanStartTicks = Stopwatch.GetTimestamp() + 1 });
        var exited = engine.BuildSnapshot().Network;
        Assert.Null(exited.Focus);
        Assert.True(exited.FocusEpoch > current);
        Assert.Equal(exited.FocusEpoch, engine.BuildSnapshot().Network.FocusEpoch);
    }

    [Fact]
    public void ScopeSwitchesAreHandledByCollectorAndFullPageKeepsAllBuckets()
    {
        Assert.False(SystemTelemetryEngine.NeedsBucketReset(-1, Pid, Created, Pid, Created + 1));
        Assert.False(SystemTelemetryEngine.NeedsBucketReset(-1, Pid, Created, null, 0));
        Assert.False(SystemTelemetryEngine.NeedsBucketReset((int)Pid, Pid, Created, Pid + 1, Created));
        Assert.False(SystemTelemetryEngine.NeedsBucketReset((int)Pid, Pid, Created, Pid, Created));
        Assert.True(SystemTelemetryEngine.NeedsBucketReset((int)Pid, Pid, Created, Pid, Created + 1));
    }

    [Fact]
    public void PauseRetiresPendingPublicationWithoutDroppingTheLastCompleteTable()
    {
        using var net = new NetworkTelemetryCollector();
        var row = new NetworkConnectionEntry(Pid, "A", "TCP", "ESTABLISHED", "127.0.0.1", 4000,
            "127.0.0.1", 443, "LOOPBACK", CreateTime: Created);
        Assert.True(net.PublishConnections(new() { row }, 1, 0, 1, 0, 0));
        var prior = net.Connections;
        var inFlight = net.BeginRefresh();
        net.BeginRefresh();
        Assert.False(net.CommitConnections(inFlight, NetworkTelemetryCollector.ConnectionSnapshot.Empty));
        Assert.Same(prior, net.Connections);
        Assert.True(net.CommitConnections(net.BeginRefresh(), NetworkTelemetryCollector.ConnectionSnapshot.Empty));
        Assert.Empty(net.Connections.Rows);
    }

    [Fact]
    public void PostSubscriptionScanRetiresEvenAfterTrimButUnknownOrStaleRowsDoNot()
    {
        using var engine = new SystemTelemetryEngine();
        var other = FlyoutTestFrames.Entry(Pid + 1, false);
        var unknown = FlyoutTestFrames.Entry(Pid, false) with { CreateTime = 0 };
        void Scan(long stamp, params ProcessEntry[] rows) =>
            engine.InjectProcessFrameForTest(FlyoutTestFrames.Frame(rows) with { ProcessScanStartTicks = stamp });
        long stale = Stopwatch.GetTimestamp();
        Scan(stale); // The tray trimmed all cached rows.
        int notified = 0;
        engine.SetNetworkFocus(Pid, Created, _ => notified++);
        long subscribed = engine.NetworkFocusEpoch;
        long later = Stopwatch.GetTimestamp() + 1;
        Scan(stale, other);
        Scan(later, other, unknown);
        Assert.Equal((uint?)Pid, engine.NetworkDemandForTest.Pid);
        Assert.Null(engine.BuildSnapshot().Network.Focus);
        Scan(later + 1);
        Assert.Equal(subscribed, engine.NetworkFocusEpoch);
        Scan(later + 2, other);
        long retired = engine.NetworkFocusEpoch;
        Assert.True(retired > subscribed);
        Assert.Null(engine.NetworkDemandForTest.Pid);
        Assert.Null(engine.BuildSnapshot().Network.Focus);

        // Browser restoration cannot silently resurrect a confirmed exit.
        engine.SetNetworkFocus(null);
        engine.SetNetworkFocus(Pid, Created);
        Assert.Equal(retired, engine.NetworkFocusEpoch);
        Assert.Null(engine.NetworkDemandForTest.Pid);
        engine.CompleteFocusRefresh(subscribed, new Dictionary<uint, CapturedProcessIdentity>
            { [Pid] = new("A", Created) });
        Assert.Equal(0, notified);
        engine.SetNetworkFocus(Pid, Created + 1);
        Assert.Equal(Created + 1, engine.NetworkDemandForTest.Created);
    }

    [Fact]
    public void ProjectionsWithinOneFrameAreOrderedAndResubscriptionHasItsOwnId()
    {
        using var engine = new SystemTelemetryEngine();
        var row = FlyoutTestFrames.Entry(Pid, false) with { Key = $"{Pid}:{Created}", CreateTime = Created };
        engine.InjectProcessFrameForTest(FlyoutTestFrames.Frame(row) with { FrameSeq = 51 });
        engine.SetNetworkFocus(Pid, Created);
        var filter = new TelemetryViewFilter { Search = "not-in-table" };
        var first = engine.BuildSnapshot(filter);
        Assert.Empty(first.Processes);
        var a = Assert.IsType<NetworkFocusTelemetry>(first.Network.Focus);
        Assert.True(a.SubscriptionId > 0 && a.ProjectionId > 0);
        engine.CompleteFocusRefresh(engine.NetworkFocusEpoch, CapturedProcessIdentity.IndexOwners(new[] { row }));
        var second = engine.BuildSnapshot(filter);
        var b = Assert.IsType<NetworkFocusTelemetry>(second.Network.Focus);
        Assert.Equal(first.FrameSeq, second.FrameSeq);
        Assert.True(a.ConnectionsPending);
        Assert.False(b.ConnectionsPending);
        Assert.Equal(a.SubscriptionId, b.SubscriptionId);
        Assert.True(b.ProjectionId > a.ProjectionId);
        Assert.Null(b.RateTimestampMs);
        engine.SetNetworkFocus(null);
        Assert.Null(engine.BuildSnapshot(filter).Network.Focus);
        engine.SetNetworkFocus(Pid, Created);
        var c = Assert.IsType<NetworkFocusTelemetry>(engine.BuildSnapshot(filter).Network.Focus);
        Assert.True(c.SubscriptionId > b.SubscriptionId);
        Assert.Equal(b.ProjectionId + 1, c.ProjectionId);
    }

    [Fact]
    public void UnconfirmedHarvestAgesPriorReadingsWithoutExtendingOrReplayingThem()
    {
        var track = new NetworkFocusHistory(Pid, Created, 5);
        track.Observe(1000, Active);
        track.Observe(2000, Active);
        Assert.False(track.Observe(61001, null));
        var gap = track.Project(true, false, 1);
        Assert.Equal(2000L, Assert.Single(gap.History!).T);
        Assert.Equal(61001L, gap.ObservedAtMs);
        Assert.Null(gap.RateTimestampMs);
        Assert.Null(gap.LoopbackBytesSec);
        Assert.True(track.Observe(900, null));
        Assert.Empty(track.Project(true, false, 2).History!);
        track.Observe(1000, Active);
        var resumed = track.Project(true, true, 3);
        Assert.True(Assert.Single(resumed.History!).BreakBefore);
        Assert.Equal(gap.SubscriptionId, resumed.SubscriptionId);
    }

    [Fact]
    public void FocusWindowFollowsHarvestClockEvenWhenProcessFramePredatesRollback()
    {
        using var engine = new SystemTelemetryEngine();
        var row = FlyoutTestFrames.Entry(Pid, false) with { Key = $"{Pid}:{Created}", CreateTime = Created };
        engine.InjectProcessFrameForTest(FlyoutTestFrames.Frame(row) with { FrameSeq = 51, TimestampMs = 120000 });
        engine.SetNetworkFocus(Pid, Created);
        engine.InjectFocusReadingForTest(120000, Active);
        var old = engine.BuildSnapshot();
        engine.InjectFocusReadingForTest(30000, Active);
        engine.InjectFocusReadingForTest(31000, Active);
        var next = engine.BuildSnapshot();
        Assert.Equal(old.FrameSeq, next.FrameSeq);
        Assert.Equal(120000L, next.TimestampMs);
        Assert.Equal(next.TimestampMs, next.Network.SampledAtMs);
        Assert.True(next.Network.FocusEpoch > old.Network.FocusEpoch);
        var focus = Assert.IsType<NetworkFocusTelemetry>(next.Network.Focus);
        Assert.Equal(old.Network.Focus!.SubscriptionId, focus.SubscriptionId);
        Assert.Equal(31000L, focus.ObservedAtMs);
        Assert.Equal(new long[] { 30000, 31000 }, focus.History!.Select(p => p.T));

        // Both missing harvests are later than the last valid point. The
        // second still starts a new time domain and retires the old line.
        engine.InjectFocusReadingForTest(35000, null);
        var gap = engine.BuildSnapshot().Network;
        Assert.Equal(next.Network.FocusEpoch, gap.FocusEpoch);
        Assert.Equal(35000L, gap.Focus!.ObservedAtMs);
        Assert.Null(gap.Focus.RateTimestampMs);
        engine.InjectFocusReadingForTest(34000, null);
        var reset = engine.BuildSnapshot().Network;
        Assert.True(reset.FocusEpoch > gap.FocusEpoch);
        Assert.Empty(reset.Focus!.History!);
        Assert.Equal(34000L, reset.Focus.ObservedAtMs);
        Assert.Null(reset.Focus.RateTimestampMs);
        engine.SetPaused(true);
        Assert.Equal(34000L, engine.BuildSnapshot().Network.Focus!.ObservedAtMs);
        engine.SetPaused(false);
        Assert.Equal(34000L, engine.BuildSnapshot().Network.Focus!.ObservedAtMs);
    }

    [Fact]
    public void FirstConnectionTicketIsPerSubscriptionNotPerCurveSegment()
    {
        using var engine = new SystemTelemetryEngine();
        var row = FlyoutTestFrames.Entry(Pid, false) with { Key = $"{Pid}:{Created}", CreateTime = Created };
        engine.InjectProcessFrameForTest(FlyoutTestFrames.Frame(row));
        var owners = CapturedProcessIdentity.IndexOwners(new[] { row });
        var notifications = new List<long>();
        engine.SetNetworkFocus(Pid, Created, notifications.Add);
        long original = engine.NetworkFocusEpoch;
        engine.InjectFocusReadingForTest(2000, Active);
        engine.InjectFocusReadingForTest(1000, Active);
        Assert.True(engine.NetworkFocusEpoch > original);
        engine.CompleteFocusRefresh(original, owners);
        Assert.Equal(original, Assert.Single(notifications));
        Assert.False(engine.BuildSnapshot().Network.Focus!.ConnectionsPending);

        engine.SetNetworkFocus(null);
        engine.SetNetworkFocus(Pid, Created, notifications.Add);
        long reopened = engine.NetworkFocusEpoch;
        engine.CompleteFocusRefresh(original, owners);
        Assert.True(engine.BuildSnapshot().Network.Focus!.ConnectionsPending);
        Assert.Single(notifications);
        engine.CompleteFocusRefresh(reopened, owners);
        Assert.Equal(new[] { original, reopened }, notifications);
    }
}
