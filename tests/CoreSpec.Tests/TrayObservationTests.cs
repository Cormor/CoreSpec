using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class TrayObservationTests
{
    private static readonly HistoryTickSummary Hot = new(9000, "12:00:09", 96, 98, 8, 50, 40, 2, 1, true, null,
        SpikeType: "CPU", SpikeTimestampMs: 9000, Pressure: new LoadPressure("cpu", 96, 90, "crit"));
    private static readonly HistoryTickSummary Calm = Hot with { CpuTimePct = 4, HasSpike = false, Pressure = null };
    private static readonly RawProcessRecord First = new(7, 0, "Studio.exe", 777, 123, 10, 0, 0, 0, 0, 100, 200, 1, 1, 8, false);
    private static readonly RawProcessRecord Second = First with
    {
        UserTime = 123 + 4_000_000, KernelTime = 10 + 4_000_000,
        ReadTransferBytes = 100 + 12 * 1048576, WriteTransferBytes = 200 + 24 * 1048576
    };

    [Fact]
    public void MissingDiskDataCannotStartOrRearmAnObservation()
    {
        var gate = new TrayObservationSampler();
        var busy = Hot with { SpikeType = "DISK", DiskTotalMbSec = 500, CpuTimePct = 4, Pressure = null };
        var gap = busy with { DiskTotalMbSec = null };
        Assert.Null(gate.Choose(gap, 0, false));
        Assert.Equal("disk", gate.Choose(busy, 1, false));
        for (int i = 1; i <= 3; i++) Assert.Null(gate.Choose(gap, i * 1000L, false));
        Assert.Null(gate.Choose(busy, 15001, false));
        var zero = Calm with { DiskTotalMbSec = 0 };
        foreach (int i in new[] { 16, 17, 18 }) Assert.Null(gate.Choose(zero, i * 1000L, false));
        Assert.Equal("disk", gate.Choose(busy, 19001, false));
    }

    [Theory]
    [InlineData("CPU")]
    [InlineData("DISK")]
    public void TwoQuietTicksThenAGapAndOneQuietTickIsNotRecovery(string kind)
    {
        var gate = new TrayObservationSampler();
        var hot = Hot with { SpikeType = kind, DiskTotalMbSec = 500 };
        Assert.Equal(kind.ToLowerInvariant(), gate.Choose(hot, 0, false));
        Assert.Null(gate.Choose(Calm, 1000, false));
        Assert.Null(gate.Choose(Calm, 2000, false));
        Assert.Null(gate.Choose(Calm with { CpuTimePct = null, DiskTotalMbSec = null }, 3000, false));
        Assert.Null(gate.Choose(Calm, 4000, false));
        Assert.Null(gate.Choose(hot, 15000, false));
    }

    [Fact]
    public void UnknownTimeDoesNotStartOrRearmCpuObservation()
    {
        var gate = new TrayObservationSampler();
        var gap = Hot with { CpuTimePct = null, EquivCores = null };
        Assert.Null(gate.Choose(gap, 0, false));
        Assert.Equal("cpu", gate.Choose(Hot, 1, false));
        for (int i = 1; i <= 14; i++) Assert.Null(gate.Choose(gap, i * 1000L, false));
        Assert.Null(gate.Choose(Hot, 15001, false));
    }

    [Fact]
    public void SuppressesContinuousLoadAndResetsOnlyAfterThreeQuietTicks()
    {
        var gate = new TrayObservationSampler();
        Assert.Null(gate.Choose(Hot, 0, true));
        Assert.Equal("cpu", gate.Choose(Hot, 1, false));
        for (long i = 1; i < 60; i++) Assert.Null(gate.Choose(Hot, i * 1000 + 1, false));
        Assert.Equal("cpu", gate.Choose(Hot, 60001, false));
        Assert.Null(gate.Choose(Calm, 61001, false));
        Assert.Null(gate.Choose(Calm, 62001, false));
        Assert.Null(gate.Choose(Hot, 75001, false));
        for (int i = 0; i < 3; i++) Assert.Null(gate.Choose(Calm, 76000 + i * 1000, false));
        Assert.Equal("cpu", gate.Choose(Hot, 79000, false));
    }

    [Fact]
    public void UsesRecordedSignalNotTheHealthBadgeAndSharesOneCooldown()
    {
        var gate = new TrayObservationSampler();
        var mem = Calm with { PhysicalUsedPct = 97, Pressure = new LoadPressure("mem", 97, 95, "crit") };
        Assert.Null(gate.Choose(Hot with { SpikeTimestampMs = 8999 }, 0, false));
        Assert.Null(gate.Choose(Hot with { SpikeType = "NET" }, 0, false));
        Assert.Null(gate.Choose(Calm with { Pressure = new LoadPressure("queue", 9, 4, "warn") }, 0, false));
        Assert.Equal("mem", gate.Choose(mem, 0, false));
        Assert.Null(gate.Choose(Hot, 14999, false));
        Assert.Equal("commit", gate.Choose(Hot with { SpikeType = "COMMIT", CommitPct = 89,
            Pressure = new LoadPressure("mem", 83, 82, "warn") }, 15000, false));
        Assert.Equal("disk", gate.Choose(Hot with { SpikeType = "DISK", DiskTotalMbSec = 460 }, 30000, false));
    }

    [Theory]
    [InlineData("cpu", 20)]
    [InlineData("disk", 72)]
    public void RatesRequireCompleteComparableSnapshots(string metric, double expected)
    {
        TrayObservation? Compare(RawProcessRecord row, double duration = 500, double delay = 15) =>
            TrayObservationSampler.Summarize(metric, delay, duration, 8, 32, new() { First }, new() { row });
        var reading = Compare(Second)!;
        Assert.Equal(expected, reading.Leader!.Value.Value, 4);
        Assert.Equal(500, reading.WindowMs);
        Assert.Equal(15, reading.DelayMs);
        Assert.Null(Compare(Second with { CreateTime = 778 })!.Leader);
        Assert.Null(Compare(Second with { CreateTime = 0 })!.Leader);
        Assert.Null(Compare(Second with { UserTime = 122, WriteTransferBytes = 199 })!.Leader);
        Assert.Null(Compare(First)!.Leader);
        Assert.Null(Compare(Second, 349));
        Assert.Null(Compare(Second, 1501));
        Assert.Null(Compare(Second, 500, 501));
        Assert.Null(TrayObservationSampler.Summarize(metric, 2, 500, 4, 32, new() { First }, null));
        Assert.Null(TrayObservationSampler.Summarize(metric, 2, 500, 4, 32, new() { First }, new()));
        Assert.Null(TrayObservationSampler.Summarize(metric, 2, 500, 4, 32, new(), new() { Second }));
    }

    [Theory]
    [InlineData("mem", 2048)]
    [InlineData("commit", 4096)]
    public void MemoryIsAnInstantAndNeedsBothAbsoluteAndRelativeSignificance(string metric, double expected)
    {
        var row = First with { WorkingSetPrivateBytes = 2L << 30, PrivateCommitBytes = 4UL << 30 };
        TrayObservation? Read(double capacity, RawProcessRecord value) =>
            TrayObservationSampler.Summarize(metric, 19, 0, 4, capacity, new() { value }, null);
        Assert.Equal(expected, Read(32, row)!.Leader!.Value.Value);
        Assert.Null(Read(128, row)!.Leader);
        Assert.Null(Read(2, row with { WorkingSetPrivateBytes = 128 << 20, PrivateCommitBytes = 128 << 20 })!.Leader);
        Assert.Null(Read(32, row with { CreateTime = 0 })!.Leader);
        Assert.Null(Read(0, row));
    }

    private static readonly TrayObservation Later = new("cpu", 26, 710, new("Later.exe", 5, 11));
    private static HistoryFrame Frame(HistoryTickSummary tick) => new(tick, Array.Empty<double>(), Array.Empty<HistoryTopProcess>());

    [Fact]
    public void AddsOnlyTheLaterObservationToTheExactImmutableTick()
    {
        using var engine = new SystemTelemetryEngine();
        engine.InjectHistoryFrameForTest(Frame(Hot));
        var before = engine.ReadFlyoutHistory(-1);
        Assert.True(engine.TryPublishObservation(Hot, engine.FollowUpEpoch, Later));
        Assert.Null(Assert.Single(before.Ticks!).FollowUp);
        Assert.Equal(Later, Assert.Single(engine.ReadFlyoutHistory(before.Version).Ticks!).FollowUp);
        Assert.False(engine.TryPublishObservation(Hot, engine.FollowUpEpoch, Later));
        Assert.Null(Assert.Single(engine.ReadHistoryLeaders(new[] { Hot.TimestampMs })).Cpu);
    }

    [Fact]
    public void StaleCompletionsCannotResurrectAfterPauseViewChangeDisableOrEviction()
    {
        using var engine = new SystemTelemetryEngine();
        engine.InjectHistoryFrameForTest(Frame(Hot));
        void Check(Action<bool> transition)
        {
            int epoch = engine.FollowUpEpoch;
            transition(true);
            transition(false);
            Assert.False(engine.TryPublishObservation(Hot, epoch, Later));
        }
        Check(engine.SetPaused);
        Check(engine.SetTier1Active);
        Check(engine.SetFlyoutVisible);
        Check(v => engine.SetTrayFollowUp(!v));
        engine.InjectHistoryFrameForTest(Frame(Hot with { }));
        Assert.False(engine.TryPublishObservation(Hot, engine.FollowUpEpoch, Later));
        for (int i = 0; i < 60; i++) engine.InjectHistoryFrameForTest(Frame(Calm with { TimestampMs = 10000 + i }));
        Assert.False(engine.TryPublishObservation(Hot, engine.FollowUpEpoch, Later));
    }
}
