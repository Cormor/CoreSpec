using CoreSpec.Telemetry;
using Xunit;
using Xunit.Abstractions;

namespace CoreSpec.Tests;

public class ProjectionLifetimeTests
{
    private readonly ITestOutputHelper _output;
    public ProjectionLifetimeTests(ITestOutputHelper output) => _output = output;

    private static ProcessEntry Row(uint pid, long created = 1) => new(
        $"{pid}:{created}", pid, 4, created, "live.exe", "live", "app", "L0",
        false, false, false, false, 3, 3, 0.3, 12, 15, 19, 1.58, false,
        0, 0, 1, 2, 8, 1, "WAN", ":8080 :443", "live publisher", "", "", "",
        Array.Empty<double>());

    [Fact]
    public void RuleBadgeIsStableByPidLiveButUsesCpuDescendingInHistory()
    {
        var projection = new ProcessProjectionStabilizer();
        var filter = new TelemetryViewFilter { SortBy = "ruleBadge", SortDesc = false }.ToSnapshot();
        var rows = new[] { Row(31) with { CpuPct = 4 }, Row(51) with { CpuPct = 81 } };
        Assert.Equal(31u, projection.Project(rows, filter).Selected[0].Pid);
        Assert.Equal(51u, projection.Project(rows, filter, isReplay: true).Selected[0].Pid);
        Assert.Equal(31u, projection.Project(rows, filter with { SortDesc = true }).Selected[0].Pid);
    }

    [Fact]
    public void ReplayCannotSeedExitRowsOrOverwriteLiveMetadata()
    {
        var projection = new ProcessProjectionStabilizer();
        var filter = new TelemetryViewFilter().ToSnapshot();
        var live = Row(123);
        var historical = Row(123, 2);
        projection.Project(new[] { live }, filter);
        var replay = projection.Project(new[] { live with { Publisher = "" }, historical }, filter, isReplay: true);
        Assert.Equal(2, replay.Selected.Count);

        var pinned = filter with { PinnedKeys = new[] { live.Key, historical.Key } };
        var exited = Assert.Single(projection.Project(Array.Empty<ProcessEntry>(), pinned).Selected);
        Assert.Equal(live.Key, exited.Key);
        Assert.Equal(live.Publisher, exited.Publisher);
        Assert.Equal("grace_exited", exited.RowState);
        Assert.True(exited.RatesPending);

        projection.TrimBuffers();
        Assert.Empty(projection.Project(Array.Empty<ProcessEntry>(), pinned).Selected);
    }

    [Fact]
    public void ChangingHoverAndCoreFiltersPreservesOnlyLiveIdentity()
    {
        var projection = new ProcessProjectionStabilizer(() => 10, ProcessSortAndStabilizerTests.SingleGroupTopology());
        var filter = new TelemetryViewFilter { CoreFilterIndex = 2 }.ToSnapshot();
        var first = Row(42) with { AffinityMask = 4 };
        var hover = filter with { PinnedKeys = new[] { first.Key } };
        var held = projection.Project(new[] { first }, hover);
        Assert.Equal("pinned_hold", Assert.Single(held.Selected).RowState);
        var left = projection.Project(new[] { first with { AffinityMask = 1 } }, hover);
        Assert.Empty(left.Selected);
        Assert.Empty(projection.Project(new[] { first with { AffinityMask = 0 } }, hover).Selected);

        // Many short-lived processes using the same PID must not inherit another identity's activity.
        for (int i = 2; i <= 300; i++)
            projection.Project(new[] { Row(42, i) with { AffinityMask = 4 } }, filter);
        Assert.Empty(projection.Project(new[] { Row(42, 301) with { CpuPct = 0, AffinityMask = 4 } }, filter).Selected);
        Assert.Empty(projection.Project(Array.Empty<ProcessEntry>(), hover).Selected);
    }

    [Fact]
    public void SearchPortAllocationsStayBoundedAsProcessCountGrows()
    {
        var rows = Enumerable.Range(1, 600).Select(i => Row((uint)i)).ToArray();
        rows[100] = rows[100] with { PortsSummary = ":8080 :80" };
        var projection = new ProcessProjectionStabilizer();
        var filter = new TelemetryViewFilter { Search = ":00080" }.ToSnapshot();

        long BytesPerFrame(int count)
        {
            var subset = rows.Take(count).ToArray();
            for (int i = 0; i < 4; i++) projection.Project(subset, filter);
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++) projection.Project(subset, filter);
            return (GC.GetAllocatedBytesForCurrentThread() - start) / 20;
        }

        Assert.Equal(rows[100].Key, Assert.Single(projection.Project(rows, filter).Selected).Key);
        var small = BytesPerFrame(120);
        var large = BytesPerFrame(600);
        _output.WriteLine($"Exact port projection: 120 rows = {small} B/frame; 600 rows = {large} B/frame");
        Assert.True(large <= small + 1024, $"120 rows: {small} B; 600 rows: {large} B");
    }
}
