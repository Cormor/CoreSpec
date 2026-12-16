using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class ProjectionRateAvailabilityTests
{
    // Deliberately put nonzero placeholders in pending rows. Neither the
    // comparator nor the activity and hysteresis gates may consume those values.
    private static ProcessEntry Row(uint pid, double rate, bool pending = false) => new(
        Key: $"{pid}:123", Pid: pid, ParentPid: 4, CreateTime: 123,
        Name: "app.exe", FamilyKey: "app", Category: "app", RiskLevel: "L0",
        IsCritical: false, IsSelfOrOwned: false, IsSuspended: false, IsEcoMode: false,
        CpuPct: rate, CpuUtilityPct: rate, EquivCores: rate / 10,
        PrivateWsMb: 10, WorkingSetMb: 15, CommitMb: 20, CommitRatio: 2, IsCommitInversion: false,
        IoReadMbSec: rate, IoWriteMbSec: rate, Threads: 2, Handles: 3, BasePriority: 8,
        ActiveConnections: 1, PrimaryNetDomain: "WAN", PortsSummary: ":443",
        Publisher: "", Description: "", ExePath: "", ServicesSummary: "", CpuHist: new[] { rate },
        NetDownBytesSec: 100, NetTotalBytesSec: 100, AffinityMask: 1, RatesPending: pending);

    private static TelemetryViewFilterSnapshot Filter(string key, bool desc = false) =>
        new("all", "", key, desc, "", -1, 20, "overview", Array.Empty<string>(), false);

    [Theory]
    [InlineData("cpu")]
    [InlineData("cpuUtil")]
    [InlineData("spark")]
    [InlineData("disk")]
    [InlineData("ioRead")]
    [InlineData("ioWrite")]
    [InlineData("unknown")]
    public void PendingFollowsTrueZeroAndBusyRowsIncludingReplay(string key)
    {
        var rows = new[] { Row(4, 99, true), Row(3, 1), Row(2, 0), Row(1, 0, true) };
        foreach (bool desc in new[] { false, true })
        {
            var expected = desc ? new uint[] { 3, 2, 1, 4 } : new uint[] { 2, 3, 1, 4 };
            var filter = Filter(key, desc);
            var state = new ProcessProjectionStabilizer();
            Assert.Equal(expected, ProcessProjectionStabilizer.SortProcesses(rows, key, desc).Select(p => p.Pid));
            Assert.Equal(expected, state.Project(rows, filter).Selected.Select(p => p.Pid));
            Assert.Equal(expected, state.Project(rows, filter, isReplay: true).Selected.Select(p => p.Pid));
        }
    }

    [Fact]
    public void IndependentMetricsStillSortAndUseOnlyMeasuredCpuForTies()
    {
        var rows = new[] { Row(1, 99, true), Row(2, 0), Row(3, 1, true) with { PrivateWsMb = 40, NetTotalBytesSec = 400 } };
        foreach (var key in new[] { "mem", "netTotal" })
        {
            var expected = new uint[] { 3, 2, 1 };
            Assert.Equal(expected, ProcessProjectionStabilizer.SortProcesses(rows, key, true).Select(p => p.Pid));
            Assert.Equal(expected, new ProcessProjectionStabilizer().Project(rows, Filter(key, true)).Selected.Select(p => p.Pid));
        }
    }

    [Theory]
    [InlineData("cpu")]
    [InlineData("ioRead")]
    [InlineData("cpuUtil")]
    public void FirstMeasuredOrderIsNotHeldByPendingPositions(string key)
    {
        var state = new ProcessProjectionStabilizer(() => 1000);
        var filter = Filter(key, true);
        Assert.Equal(1u, state.Project(new[] { Row(1, 0, true), Row(2, 0, true) }, filter).Selected[0].Pid);
        Assert.Equal(2u, state.Project(new[] { Row(1, 0), Row(2, 0.04) }, filter).Selected[0].Pid);
        Assert.Equal(2u, state.Project(new[] { Row(1, 0.05), Row(2, 0.04) }, filter).Selected[0].Pid);
    }

    [Theory]
    [InlineData("cpu")]
    [InlineData("ioRead")]
    public void AvailabilityChangeBypassesSmallLeadHold(string key)
    {
        var state = new ProcessProjectionStabilizer(() => 1000);
        var filter = Filter(key, true);
        var peer = Row(2, 0.04);
        Assert.Equal(1u, state.Project(new[] { Row(1, 1), peer }, filter).Selected[0].Pid);
        Assert.Equal(2u, state.Project(new[] { Row(1, 0, true), peer }, filter).Selected[0].Pid);
    }

    [Fact]
    public void OnlyOmittedMatchesAffectTailAndIndependentTotalsRemainComplete()
    {
        var rows = Enumerable.Range(1, 21).Select(i => Row((uint)i, 2)).Append(Row(22, 99, true)).ToArray();
        var filter = Filter("pid");
        var state = new ProcessProjectionStabilizer();
        var tail = state.Project(rows, filter).Tail;
        Assert.True(tail.RatesPending);
        Assert.Equal(2, tail.ProcessCount);
        Assert.Equal(2d, tail.CpuPct);
        Assert.Equal(0.2, tail.EquivCores);
        Assert.Equal(2d, tail.IoReadMbSec);
        Assert.Equal(2d, tail.IoWriteMbSec);
        Assert.Equal(20d, tail.PrivateWsMb);
        Assert.Equal(40d, tail.CommitMb);
        Assert.Equal(200d, tail.NetDownBytesSec);
        Assert.Equal(4, tail.Threads);
        Assert.Equal(6, tail.Handles);
        Assert.Equal(2, tail.ActiveConnections);
        Assert.True(state.Project(rows, filter, isReplay: true).Tail.RatesPending);
        var locked = state.Project(rows, filter with { PinnedKeys = new[] { rows[^1].Key } });
        Assert.Equal("pinned_hold", locked.Selected[0].RowState);
        Assert.True(locked.Selected[0].RatesPending);
        Assert.False(locked.Tail.RatesPending);
        Assert.False(state.Project(rows, filter with { SelectedKey = rows[^1].Key }, isReplay: true).Tail.RatesPending);
    }

    [Fact]
    public void PendingDoesNotRefreshCoreActivityAndKeepsExistingGrace()
    {
        long now = 5000;
        var state = new ProcessProjectionStabilizer(() => now, ProcessSortAndStabilizerTests.SingleGroupTopology());
        var filter = Filter("cpu") with { CoreFilterIndex = 0 };
        var pending = Row(1, 99, true);
        Assert.Empty(state.Project(new[] { pending }, filter).Selected);
        Assert.Single(state.Project(new[] { Row(1, 3) }, filter).Selected);
        now += 2000;
        Assert.True(Assert.Single(state.Project(new[] { pending }, filter).Selected).RatesPending);
        now += 1001;
        Assert.Empty(state.Project(new[] { pending }, filter).Selected);
    }
}
