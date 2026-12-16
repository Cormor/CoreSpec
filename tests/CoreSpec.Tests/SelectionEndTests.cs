using System.Text.Json;
using CoreSpec.Host;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class SelectionEndTests
{
    private const uint Pid = 431;
    private const long Created = 133456789012345679;
    private const string Key = "431:133456789012345679";
    private static readonly TelemetryViewFilterSnapshot Filter =
        new TelemetryViewFilter { SelectedKey = Key, Search = "not-in-this-scan" }.ToSnapshot();
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static ProcessEntry Owner(long created) =>
        FlyoutTestFrames.Entry(Pid, false) with { Key = $"{Pid}:{created}", CreateTime = created };

    private static void Scan(SystemTelemetryEngine engine, long start, params ProcessEntry[] rows) =>
        engine.InjectProcessFrameForTest(FlyoutTestFrames.Frame(rows) with { ProcessScanStartTicks = start });

    [Fact]
    public void RawOwnerWinsOverSearchAndPageProjection_AndOnlyOldKeyIsReported()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSelectedProcess(Pid, Created);
        long tick = engine.SelectionStartTicksForTest;
        Scan(engine, ++tick, Owner(Created));
        var hidden = engine.BuildSnapshot(Filter);
        Assert.Empty(hidden.Processes);
        Assert.Equal(Key, hidden.SelectedProcess?.Key);
        Assert.False(JsonSerializer.SerializeToElement(hidden, Wire).TryGetProperty("selectionEnd", out _));

        // The system clock can go backwards. Both neighbours also round to
        // the same value as Created if an implementation uses a double.
        foreach (long other in new[] { Created - 1, Created + 1 })
        {
            Scan(engine, ++tick, Owner(other));
            var snapshot = engine.BuildSnapshot(Filter);
            Assert.Empty(snapshot.Processes);
            Assert.Null(snapshot.SelectedProcess);
            Assert.Equal(new SelectionEnd(Key, "PID_REUSED"), snapshot.SelectionEnd);
            var slim = MainConsoleHost.SlimLiveSnapshot(snapshot, Filter, new HashSet<string>(), timelineUnchanged: true);
            var end = JsonSerializer.SerializeToElement(slim, Wire).GetProperty("selectionEnd");
            Assert.Equal(2, end.EnumerateObject().Count());
            Assert.Equal(Key, end.GetProperty("key").GetString());
            Assert.Equal("PID_REUSED", end.GetProperty("reason").GetString());
            Assert.Equal(snapshot.SelectionEnd, engine.BuildSnapshot(Filter with { ActiveView = "about" }).SelectionEnd);
        }
    }

    [Fact]
    public void FallingBelowTopNIsNotExit_AndPinnedRowsCannotMaskReuse()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSelectedProcess(Pid, Created);
        long tick = engine.SelectionStartTicksForTest;
        var top = Filter with { Search = "", MaxRows = 20 };
        var leaders = Enumerable.Range(1000, 20)
            .Select(id => FlyoutTestFrames.Entry((uint)id, false) with { CpuPct = 1 }).ToArray();
        Scan(engine, ++tick, leaders.Append(Owner(Created)).ToArray());
        // AUTO deliberately appends the selection. A pinned window already
        // full of other rows does not, even though the owner is still alive.
        var below = engine.BuildSnapshot(top with { PinnedKeys = leaders.Select(p => p.Key).ToArray() });
        Assert.Equal(20, below.Processes.Count);
        Assert.DoesNotContain(below.Processes, p => p.Key == Key);
        Assert.Equal(Key, below.SelectedProcess?.Key);
        Assert.Null(below.SelectionEnd);

        Scan(engine, ++tick, Owner(Created));
        Assert.Contains(engine.BuildSnapshot(top).Processes, p => p.Key == Key);
        Scan(engine, ++tick, Owner(Created + 1));
        var pinned = engine.BuildSnapshot(top with { PinnedKeys = new[] { Key } });
        Assert.Contains(pinned.Processes, p => p.Key == Key && p.RowState == "grace_exited");
        Assert.Null(pinned.SelectedProcess);
        Assert.Equal(new SelectionEnd(Key, "PID_REUSED"), pinned.SelectionEnd);
    }

    [Fact]
    public void OnlyNonemptyScansStartedStrictlyAfterThisSelectionCanProveAbsence()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSelectedProcess(Pid, Created);
        long start = engine.SelectionStartTicksForTest;
        Assert.True(start > 0);
        var unrelated = FlyoutTestFrames.Entry(432, false);
        // Failed/incomplete query, cached scan, and a scan overlapping selection.
        foreach (long tick in new[] { 0L, start - 1, start })
        {
            Scan(engine, tick, unrelated);
            Assert.Null(engine.BuildSnapshot(Filter).SelectionEnd);
        }
        Scan(engine, start + 1); // Idle trim can clear a previously valid list.
        Assert.Null(engine.BuildSnapshot(Filter).SelectionEnd);
        Scan(engine, start + 2, unrelated);
        engine.SetSelectedProcess(Pid, Created);
        Assert.Equal(start, engine.SelectionStartTicksForTest);
        Assert.Equal(new SelectionEnd(Key, "PROCESS_NOT_FOUND"), engine.BuildSnapshot(Filter).SelectionEnd);
        engine.SetSelectedProcess(Pid, Created + 1);
        Assert.Null(engine.BuildSnapshot(Filter).SelectionEnd);
        engine.SetSelectedProcess(null);
        Assert.Null(engine.BuildSnapshot(Filter).SelectionEnd);
    }

    [Fact]
    public void UnknownIdentitiesAndLegacyPidQueriesCannotRetireAnInstance()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSelectedProcess(Pid, Created);
        long tick = engine.SelectionStartTicksForTest;
        Scan(engine, ++tick, Owner(0));
        Assert.Null(engine.BuildSnapshot(Filter).SelectionEnd);
        Scan(engine, ++tick, Owner(Created + 1));
        foreach (string? key in new string?[] { null, "431", "431:0", "431:bad", "431:123" })
            Assert.Null(engine.BuildSnapshot(Filter with { SelectedKey = key }).SelectionEnd);
        Assert.Equal(Created + 1, engine.BuildSnapshot(Filter with { SelectedKey = "431:0" }).SelectedProcess?.CreateTime);
        engine.SetSelectedProcess(Pid, 0);
        Assert.Null(engine.BuildSnapshot(Filter).SelectionEnd);
    }

    [Fact]
    public void ReplayDoesNotBorrowLiveVerdictOrInterpretMissingHistoricalRows()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSelectedProcess(Pid, Created);
        Scan(engine, engine.SelectionStartTicksForTest + 1, Owner(Created + 1));
        foreach (long ms in new[] { 1000L, 2000L })
            engine.InjectHistoryFrameForTest(new HistoryFrame(
                new HistoryTickSummary(ms, "12:00:00", 10, 12, 1, 50, 50, 0, 0, false, null),
                new[] { 10.0 }, Array.Empty<HistoryTopProcess>()));
        var replay = engine.BuildSnapshot(Filter, replayOffsetSec: 1);
        Assert.True(replay.IsReplay);
        Assert.Null(replay.SelectionEnd);
        Assert.Null(engine.BuildSnapshot(Filter, replayOffsetSec: 1, replayTimestampMs: 500).SelectionEnd);
        Assert.Equal(new SelectionEnd(Key, "PID_REUSED"), engine.BuildSnapshot(Filter).SelectionEnd);
    }
}
