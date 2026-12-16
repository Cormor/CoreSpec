using System.Drawing;
using CoreSpec.Host;
using CoreSpec.Telemetry;
using Xunit;
using static CoreSpec.Tests.FlyoutTestFrames;

namespace CoreSpec.Tests;

internal static class FlyoutTestFrames
{
    internal static ProcessEntry Entry(uint pid, bool pending) => new(
        $"{pid}:12345", pid, 0, 12345, "Studio.exe", "Studio", "app", "L0", false, false, false, false,
        0, 0, 0, pending ? 900 : 50, 950, 1024, 1.1, false, 0, 0, 8, 12, 8, 3,
        "WAN", "", "", "", "", "", Array.Empty<double>(), RatesPending: pending);

    internal static FullCapturedFrame Frame(params ProcessEntry[] processes) =>
        new(1000, "18:30:01", processes.Length, 8, 32, "healthy", "",
            new CpuTelemetry("CPU", 8, 4, false, 4, 0, 3, 4, 30, 35, 2, 10, 20, 0, 0, null, Array.Empty<CoreSample>()),
            new MemoryTelemetry(32, 16, 16, 50, 24, 40, 25, 60, 8, 12, 0.5, 6, 4, 0.5, 0.5, 0.2, 2, true, 0, 1, null),
            new DiskTelemetry(20, 10, 100, 2, 0.2, Array.Empty<DiskDriveTelemetry>()),
            new NetworkTelemetry(16, 8, 0, 0, 10, 2, 1, 2, 7, Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>()),
            GpuTelemetry.Disabled, new SelfOverheadTelemetry(1, 0.02, 20, 0, 0, 0.3, 0.5, 10, 5, 200),
            processes);

    internal static void Deliver(FlyoutHudForm hud, FullCapturedFrame frame) =>
        hud.UpdateTelemetry(frame, SystemTelemetryEngine.GetTopProcessesForFlyout(frame, hud.ActiveSort));

    internal static Point Row(FlyoutHudForm hud, int index = 0)
    {
        var l = hud.CurrentLayout;
        return Point.Round(new PointF(65 * l.RenderScale,
            (l.ListStartY + index * (l.RowH + l.RowGap) + l.RowH / 2) * l.RenderScale));
    }

}

[CollectionDefinition("WinForms UI", DisableParallelization = true)]
public sealed class WinFormsUiCollection { }

[Collection("WinForms UI")]
public sealed class FlyoutRateAvailabilityTests
{
    private static FlyoutHudForm CreateHud()
    {
        var palette = DesignTokenPaletteLoader.Load(new EmbeddedAssetStore(), "telemetry", "dark", "standard");
        var hud = new FlyoutHudForm(palette);
        hud.SetPinned(true);
        return hud;
    }

    [Fact]
    public void PendingSelfTimeKeepsTheMemoryAndScopeButNeverShowsAPlaceholderRate()
    {
        var host = Frame().Self with { CpuPending = true, SelfCpuPct = 0 };
        Assert.Equal("自身 CPU — · 20 MiB", FlyoutHudForm.SelfReadout(host));
        var all = host with { WebViewProcessCount = 3, WebViewPrivateWsMb = 58, SelfCpuPct = 99 };
        Assert.Equal("自身含界面 CPU — · 78 MiB", FlyoutHudForm.SelfReadout(all));
        Assert.Equal($"自身 {0:0.0}% · 20 MiB", FlyoutHudForm.SelfReadout(host with { CpuPending = false }));
    }

    [Fact]
    public void UnknownHealthUsesTheMissingDataBadgeNotTheHealthyBadge()
    {
        using var hud = CreateHud();
        int[] Badge(FullCapturedFrame frame)
        {
            Deliver(hud, frame);
            using var image = hud.CaptureToBitmap();
            var layout = hud.CurrentLayout;
            var badge = layout.HeaderHealthBadgeRect();
            float scale = layout.RenderScale;
            var pixels = new List<int>();
            for (int y = (int)(badge.Top * scale); y < badge.Bottom * scale; y++)
                for (int x = (int)(badge.Left * scale); x < badge.Right * scale; x++)
                    pixels.Add(image.GetPixel(x, y).ToArgb());
            return pixels.ToArray();
        }

        var normal = Frame();
        var missing = normal with { Cpu = normal.Cpu with { TimeAvailable = false, TimePct = 0 } };
        var unknown = Badge(missing with { HealthLevel = "unknown" });
        Assert.Equal(Badge(missing), unknown);
        Assert.NotEqual(Badge(normal), unknown);
    }

    [Theory]
    [InlineData("cpu")]
    [InlineData("disk")]
    public void ColdStartPauseAndResumeNeverExposeUnmeasuredRows(string sort)
    {
        using var hud = CreateHud();
        hud.SetSortBy(sort);
        var first = Row(hud);
        var hits = new List<uint>();
        hud.LocateProcessRequested += (pid, _) => hits.Add(pid);

        Deliver(hud, Frame());
        Assert.Equal("正在采集进程数据", hud.EmptyRankingNotice?.Title);
        hud.SetPaused(true);
        Assert.Equal("已暂停 · 暂无进程数据", hud.EmptyRankingNotice?.Title);
        hud.SetPaused(false);

        var pending = Entry(100, true);
        Deliver(hud, Frame(pending));
        using var initial = hud.CaptureToBitmap();
        Assert.Equal("正在采集进程速率", hud.EmptyRankingNotice?.Title);
        Assert.False(hud.UpdateRankHold(first));
        Assert.False(hud.TryLocateRow(first));

        // Same counters on both reads: zero is a real measurement and must be clickable.
        var idle = pending with { RatesPending = false };
        Deliver(hud, Frame(idle));
        using var ready = hud.CaptureToBitmap();
        Assert.Null(hud.EmptyRankingNotice);
        Assert.True(hud.TryLocateRow(first));
        Assert.True(hud.UpdateRankHold(first));
        hud.SetPaused(true);
        using var paused = hud.CaptureToBitmap();
        Assert.Null(hud.EmptyRankingNotice);

        hud.SetPaused(false);
        Deliver(hud, Frame(pending));
        // There is a throttle window before paint. Even the previously held row is gone now.
        Assert.False(hud.TryLocateRow(first));
        Assert.False(hud.UpdateRankHold(first));
        hud.SetPaused(true);
        using var pausedPending = hud.CaptureToBitmap();
        Assert.Equal("已暂停 · 进程速率待测", hud.EmptyRankingNotice?.Title);
        Assert.StartsWith("恢复采样", hud.EmptyRankingNotice?.Hint ?? "");
        Assert.False(hud.TryLocateRow(first));
        hud.SetPaused(false);
        Assert.Equal("正在采集进程速率", hud.EmptyRankingNotice?.Title);

        // An unmeasured, larger process must not displace the measured zero.
        Deliver(hud, Frame(Entry(200, true), idle));
        using var mixed = hud.CaptureToBitmap();
        Assert.True(hud.TryLocateRow(first));
        Assert.False(hud.TryLocateRow(Row(hud, 1)));
        Assert.Equal(new uint[] { 100, 100 }, hits);
        Assert.False(hud.Visible);
    }

    [Theory]
    [InlineData("mem")]
    [InlineData("commit")]
    [InlineData("net")]
    public void IndependentRankingsStayUsableAndCannotLeakHitsAcrossSorts(string sort)
    {
        using var hud = CreateHud();
        var frame = Frame(Entry(201, true));
        var point = Row(hud);
        var hits = new List<uint>();
        hud.LocateProcessRequested += (pid, _) => hits.Add(pid);
        hud.SortChanged += _ => Deliver(hud, frame);
        Deliver(hud, frame);
        hud.SetPaused(true);
        hud.SelectRanking(sort);
        using var ranked = hud.CaptureToBitmap();
        Assert.Null(hud.EmptyRankingNotice);
        Assert.True(hud.TryLocateRow(point));
        Assert.True(hud.UpdateRankHold(point));

        hud.SelectRanking("disk");
        Assert.False(hud.TryLocateRow(point));
        using var empty = hud.CaptureToBitmap();
        Assert.NotNull(hud.EmptyRankingNotice);
        Assert.False(hud.UpdateRankHold(point));
        Assert.False(hud.TryLocateRow(point));
        Assert.Equal(201u, Assert.Single(hits));
    }
}
