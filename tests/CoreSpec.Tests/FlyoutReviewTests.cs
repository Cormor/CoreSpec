using System.Drawing;
using CoreSpec.Host;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

[Collection("WinForms UI")]
public sealed class FlyoutReviewTests
{
    private static HistoryTickSummary Tick(long timestamp, string spike = "") =>
        new(timestamp, "14:03:12", 30, 35, 2, 50, 40, 1, 1, spike.Length != 0, null,
            SpikeType: spike, SpikeTimestampMs: timestamp - 250);

    [Fact]
    public void TrendsKeepSourceTimingAndStopAtTheLastRealBreak()
    {
        var plot = new RectangleF(0, 0, 300, 100);
        var interleaved = new HistoryRateSample(1450, null, null, 1, 3, 0, false, true);
        var ticks = new[] {
            Tick(1000) with { DiskTimestampMs = 925, NetTimestampMs = 950 },
            Tick(2000) with { DiskTimestampMs = 925, NetTimestampMs = 1950, RateSamples = new[] { interleaved } },
            Tick(3000) with { DiskTimestampMs = 2000, NetTimestampMs = 2950 }
        };
        PointF[] Trend(string id) => FlyoutTrend.Points(ticks, 3000, id, "bits", plot);
        Assert.Equal(2, Trend("disk").Length);
        var net = Trend("net");
        Assert.Equal(4, net.Length);
        Assert.Equal(285f, net[1].X);
        Assert.Equal(0f, net[1].Y);
        ticks[1] = ticks[1] with { RateSamples = new[] { interleaved with { NetUpMbps = null } } };
        Assert.Equal(2, Trend("net").Length);
        Assert.Equal(2, Trend("disk").Length);
        Assert.Equal(3, Trend("cpu").Length);
        ticks[2] = ticks[2] with { BreakBefore = true };
        foreach (var id in new[] { "cpu", "mem", "disk", "net" }) Assert.Empty(Trend(id));
    }

    private static FullCapturedFrame Sample(long timestamp) =>
        new(timestamp, "14:03:12", 2, 8, 32, "healthy", "",
            new CpuTelemetry("CPU", 8, 4, false, 4, 0, 3, 4, 30, 35, 2, 10, 20, 0, 0, null, Array.Empty<CoreSample>()),
            new MemoryTelemetry(32, 16, 16, 50, 24, 40, 25, 60, 8, 12, 0.5, 6, 4, 0.5, 0.5, 0.2, 2, true, 0, 1, null),
            new DiskTelemetry(20, 10, 100, 2, 0.2, Array.Empty<DiskDriveTelemetry>()),
            new NetworkTelemetry(16, 8, 0, 0, 10, 2, 1, 2, 7, Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>()),
            new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>()),
            new SelfOverheadTelemetry(1, 0.02, 20, 120, 5, 0.3, 0.5, 10, 5, 200),
            Array.Empty<ProcessEntry>());

    private static NativeThemePalette Palette() =>
        DesignTokenPaletteLoader.Load(new EmbeddedAssetStore(), "telemetry", "dark", "standard");

    [Fact]
    public void RequiresHistoryAndChoosesNewestEventWithPressureWinningATie()
    {
        var pressure = new LoadPressure("mem", 83, 82, "warn");
        var older = Tick(1000, "CPU");
        var both = Tick(2000, "NET") with { Pressure = pressure };
        var newer = Tick(3000, "DISK");
        Assert.Null(FlyoutHudForm.LatestReview(Array.Empty<HistoryTickSummary>()));
        Assert.Null(FlyoutHudForm.LatestReview(new[] { both }));
        Assert.Null(FlyoutHudForm.LatestReview(new[] { Tick(1000), Tick(2000) }));
        Assert.Same(both, FlyoutHudForm.LatestReview(new[] { older, both, Tick(3000) }));
        Assert.Equal(pressure.ShortLabel(), FlyoutHudForm.ReviewReason(both));
        Assert.Same(newer, FlyoutHudForm.LatestReview(new[] { older, both, newer }));
        Assert.Equal("磁盘吞吐尖峰", FlyoutHudForm.ReviewReason(newer));
        Assert.Equal("网络流量尖峰", FlyoutHudForm.ReviewReason(older with { SpikeType = "NET" }));
    }

    [Theory]
    [InlineData(96, 1920, 1080)]
    [InlineData(120, 420, 640)]
    [InlineData(144, 360, 540)]
    [InlineData(168, 1920, 1020)]
    [InlineData(192, 420, 240)]
    [InlineData(240, 320, 460)]
    public void ReviewActionFitsBesideConsoleAndBelowSelfAtEveryScale(int dpi, int width, int height)
    {
        var work = new Rectangle(-width, 0, width, height);
        var layout = FlyoutLayoutSpec.Compute(dpi, work, work, new Point(-12, height - 2));
        var review = layout.ReviewButtonRect();
        Assert.True(work.Contains(layout.Bounds));
        Assert.True(layout.LastRowBottomY < layout.FooterDividerY);
        Assert.True(review.Top >= layout.FooterDividerY + 18);
        Assert.True(review.Right <= layout.LogicalWidth - 12 - 128 - 8);
        Assert.True(review.Height >= 24);
        Assert.True(review.Bottom * layout.RenderScale <= layout.Bounds.Height);
        Assert.True((layout.FooterButtonY + layout.FooterButtonH) * layout.RenderScale <= layout.Bounds.Height);
        Assert.True((layout.LogicalWidth - 12) * layout.RenderScale <= layout.Bounds.Width);
    }

    [Fact]
    public void ClickUsesPaintedTickNotSpikeTimeOrUnpaintedReplacement()
    {
        var history = new[] { Tick(1000), Tick(2000, "NET") };
        using var hud = new FlyoutHudForm(Palette(), readHistory: _ => (history[^1].TimestampMs, history));
        var requests = new List<long>();
        hud.ReviewLoadRequested += requests.Add;
        hud.SetPinned(true);
        hud.UpdateTelemetry(Sample(2000), Array.Empty<ProcessEntry>());
        Assert.True(hud.ReviewBounds.IsEmpty);
        using var before = hud.CaptureToBitmap();
        var rect = hud.ReviewBounds;
        Assert.False(rect.IsEmpty);
        var point = Point.Round(new PointF(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2));
        Assert.False(hud.TryReviewAt(Point.Empty));
        history = new[] { Tick(2000), Tick(3000) with { Pressure = new LoadPressure("cpu", 99, 90, "crit") } };
        hud.UpdateTelemetry(Sample(3000), Array.Empty<ProcessEntry>());
        Assert.True(hud.TryReviewAt(point));
        Assert.Equal(2000L, Assert.Single(requests));
        using var after = hud.CaptureToBitmap();
        Assert.Equal(rect, hud.ReviewBounds);
        Assert.True(hud.TryReviewAt(point));
        Assert.Equal(new long[] { 2000, 3000 }, requests);
        history = new[] { Tick(3000), Tick(4000) };
        hud.UpdateTelemetry(Sample(4000), Array.Empty<ProcessEntry>());
        using var empty = hud.CaptureToBitmap();
        Assert.True(hud.ReviewBounds.IsEmpty);
        Assert.False(hud.TryReviewAt(point));
        Assert.Equal(before.Size, empty.Size);
    }

    [Fact]
    public void NonPinnedReviewClearsHitTargetAndKeepsMainActionSeparate()
    {
        var history = new[] { Tick(1000, "CPU"), Tick(2000) };
        using var hud = new FlyoutHudForm(Palette(), readHistory: _ => (1, history));
        int main = 0;
        long timestamp = 0;
        hud.OpenMainConsoleRequested += () => main++;
        hud.ReviewLoadRequested += ms => timestamp = ms;
        hud.UpdateTelemetry(Sample(2000), Array.Empty<ProcessEntry>());
        using var image = hud.CaptureToBitmap();
        var rect = hud.ReviewBounds;
        var point = Point.Round(new PointF(rect.Right - 10, rect.Top + rect.Height / 2));
        Assert.True(hud.TryReviewAt(point));
        Assert.Equal(1000L, timestamp);
        Assert.True(hud.ReviewBounds.IsEmpty);
        Assert.False(hud.TryReviewAt(point));
        Assert.Equal(0, main);
    }

    [Fact]
    public void MissingCpuSuppressesTimeButNotIndependentUtilityOrOtherMetrics()
    {
        var f = Sample(2100);
        var cpu = f.Cpu with
        {
            TimeAvailable = false, TimePct = 0, EquivCores = 0, UserPct = 0, KernelPurePct = 0,
            IsHeterogeneous = true, PCoreCount = 4, ECoreCount = 4, CurrentFreqGhz = null
        };
        var missing = f with { Cpu = cpu };
        var tile = FlyoutHudForm.CpuReadout(cpu);
        Assert.Equal("—", tile.Primary);
        Assert.Equal("效用 35%", tile.Detail);
        Assert.Equal("CPU 时间缺测", FlyoutHudForm.CpuReadout(cpu with { UtilityPct = null }).Detail);
        Assert.Equal("核心负载 (4P + 4E)", FlyoutHudForm.CoreTitle(cpu, 1));
        var idle = cpu with { TimeAvailable = true, UtilityPct = null };
        Assert.Equal($"{0:0.0}%", FlyoutHudForm.CpuReadout(idle).Primary);
        Assert.EndsWith("效用 —", FlyoutHudForm.CpuReadout(idle).Detail);

        var tip = TrayIconRenderer.BuildSafeTooltip(missing);
        Assert.Contains("CPU 未读到 | 物理 50%", tip);
        Assert.DoesNotContain("0核", tip);
        Assert.Contains("30 MiB/s", tip);
        Assert.Contains("CPU 0%", TrayIconRenderer.BuildSafeTooltip(f with { Cpu = idle }));
        var stale = new[] { Tick(1000), Tick(2000) with { CpuTimePct = 95 } };
        using var hud = new FlyoutHudForm(Palette(), readHistory: version => (version + 1, stale));
        hud.UpdateTelemetry(missing, Array.Empty<ProcessEntry>());
        using var image = hud.CaptureToBitmap();
        Assert.False(hud.Visible);
        var layout = hud.CurrentLayout;
        Assert.Equal(layout.Bounds.Size, image.Size);

        // The newest frame can lose CPU time before the 1 Hz history catches up. Replacing
        // its stale peak with a known gap must not change a single pixel on the CPU card.
        stale[1] = stale[1] with { CpuTimePct = null, EquivCores = null };
        hud.UpdateTelemetry(missing with { TimestampMs = 2200 }, Array.Empty<ProcessEntry>());
        using var afterGap = hud.CaptureToBitmap();
        int top = (int)(layout.TileRow1Y * layout.RenderScale);
        int bottom = (int)((layout.TileRow1Y + layout.TileH) * layout.RenderScale);
        for (int y = top; y < bottom; y++)
            for (int x = 0; x < image.Width / 2; x++)
                if (image.GetPixel(x, y) != afterGap.GetPixel(x, y))
                    Assert.Fail($"Unexpected stale CPU trend at ({x}, {y})");
    }

    [Fact]
    public void MissingCpuBreaksOnlyTheTimeCurveEvenWhenUtilityIsAvailable()
    {
        var plot = new RectangleF(0, 0, 180, 30);
        var ticks = new[] {
            Tick(1000), Tick(2000) with { CpuTimePct = 95 },
            Tick(3000) with { CpuTimePct = null, EquivCores = null },
            Tick(4000) with { CpuTimePct = 0, CpuUtilityPct = null }, Tick(5000)
        };
        PointF[] Trend(long now, string id) => FlyoutTrend.Points(ticks, now, id, "bytes", plot);
        Assert.Empty(Trend(3000, "cpu"));
        Assert.Empty(Trend(4000, "cpu"));
        var resumed = Trend(5000, "cpu");
        Assert.Equal(2, resumed.Length);
        Assert.Equal(plot.Bottom, resumed[0].Y);
        Assert.Equal(5, Trend(5000, "mem").Length);
    }

    [Theory]
    [InlineData("matrix")]
    [InlineData("bars")]
    [InlineData("digits")]
    [InlineData("rings")]
    public void MissingCpuIconsAreDistinctStableAndStillReflectMemory(string style)
    {
        var f = Sample(1000);
        var idle = f with { Cpu = f.Cpu with { TimePct = 0, EquivCores = 0 } };
        var missing = idle with { Cpu = idle.Cpu with { TimeAvailable = false } };
        var stale = missing with { Cpu = missing.Cpu with { TimePct = 97,
            Cores = new[] { new CoreSample(0, "P0", "P", 97, 90, 7, 0, 0, null, null) } } };
        var busy = missing with { Memory = missing.Memory with { PhysicalUsedPct = 93 } };
        foreach (int size in new[] { 16, 20, 24, 28, 32, 48 })
        {
            TrayIconRenderer.TrayVisualKey Key(FullCapturedFrame frame) =>
                TrayIconRenderer.ComputeVisualKey(frame, style, size, false, false);
            int[] Pixels(FullCapturedFrame frame)
            {
                using var image = TrayIconRenderer.RenderBitmapForTest(frame, style, size, false);
                return Enumerable.Range(0, size * size).Select(i => image.GetPixel(i % size, i / size).ToArgb()).ToArray();
            }
            Assert.NotEqual(Key(idle), Key(missing));
            Assert.NotEqual(Key(busy), Key(missing));
            Assert.Equal(Key(stale), Key(missing));
            var dash = Pixels(missing);
            Assert.NotEqual(Pixels(idle), dash);
            Assert.NotEqual(Pixels(busy), dash);
            Assert.Equal(Pixels(stale), dash);
        }
    }

    // README fixture: this never starts a sampler, walks processes, shows a window or captures a desktop.
    // The only host-dependent layout input is the unshown form's normal monitor geometry and DPI.
    [Fact]
    public void SyntheticStudioPreviewRendersThirtySecondsAndReviewTarget()
    {
        var start = new DateTimeOffset(2026, 6, 18, 14, 3, 0, TimeSpan.FromHours(8));
        int[] loads = { 84, 71, 61, 66, 88, 54, 76, 41, 37, 22, 49, 28, 13, 24, 43, 31, 18, 27, 56, 39 };
        var cores = loads.Select((load, i) => new CoreSample(
            i, i < 8 ? $"P{i}" : $"E{i - 8}", i < 8 ? "P" : "E", load,
            load - 5, 4.6, 0.3, 0.1, i < 8 ? 4.8 : 3.6, null)).ToArray();
        var cpu = new CpuTelemetry("Studio CPU", 20, 20, true, 8, 12, 3.2, 4.08,
            loads.Average(), 52, loads.Sum() / 100.0, loads.Average() - 5, 4.6, 0.3, 0.1, null, cores);
        var memory = new MemoryTelemetry(32, 19, 13, 59.375, 24, 48, 27, 50,
            16, 18.5, 0.5, 9, 4, 0.3, 0.6, 0.4, 2, true, 0, 1, null);
        var disk = new DiskTelemetry(68.4, 24.2, 728, 1.8, 0.72, Array.Empty<DiskDriveTelemetry>());
        var net = new NetworkTelemetry(10.4, 2.4, 0.4, 0.4, 42, 6, 8, 10, 30,
            Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>());

        static ProcessEntry App(uint pid, string name, double pct, double ws, int connections)
        {
            long created = 134_260_000_000_000_000L + pid;
            return new ProcessEntry($"{pid}:{created}", pid, 0, created, name, Path.GetFileNameWithoutExtension(name),
                name == "AtlasBrowser.exe" ? "browser" : "app", "L0", false, false, false, false,
                pct, pct * 1.1, pct / 5, ws, ws + 80, ws * 1.2, 1.2, false, 0, 0, 14, 300, 8, connections,
                connections > 0 ? "WAN" : "", "", "", "", "", "", Array.Empty<double>());
        }
        var apps = new[]
        {
            App(4820, "RenderStudio.exe", 25.3, 4250, 0),
            App(7164, "AtlasBrowser.exe", 8.4, 1260, 14),
            App(9328, "AtlasBrowser.exe", 5.9, 860, 7),
            App(6532, "FrameEncoder.exe", 2.8, 750, 0),
            App(5740, "StudioSync.exe", 1.2, 170, 4)
        };

        // Thirty seconds inclusive of the current tick. The render burst is over; the review link
        // must still identify its peak rather than the healthy sample on screen.
        double[] busy = { 22, 20, 31, 29, 34, 27, 23, 34, 39, 32, 35, 47, 55, 54, 58, 62,
            78, 93, 56, 48, 35, 38, 29, 36, 30, 41, 47, 42, 55, 49, cpu.TimePct };
        double?[] io = { 22, 21, 18, 45, 68, 32, 19, 16, 24, 58, 48, 51, 32, 46, 79, 68,
            102, 151, 109, 81, 24, 13, 25, 42, 26, 30, 74, 58, 93, 64, disk.TotalReadMbSec + disk.TotalWriteMbSec };
        double?[] traffic = { 4, 3, 5, 8, 7, 4, 12, 9, 6, 2, 2, 3, 8, 5, 6, 8,
            6, 9, 4, 2, 7, 8, 14, 10, 5, 5, 3, 7, 11, 9, net.PhysicalDownMbps + net.PhysicalUpMbps };
        var history = busy.Select((value, i) =>
        {
            var time = start.AddSeconds(i);
            bool spike = value >= 85;
            return new HistoryTickSummary(time.ToUnixTimeMilliseconds(), time.ToString("HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture), value, value * cpu.UtilityPct / cpu.TimePct,
                value / 5, i < 12 ? 47 + i * 0.35 : i < 18 ? 51 + (i - 12) * 2 : i < 22 ? 63 : memory.PhysicalUsedPct,
                50, io[i], traffic[i], spike, spike ? "处理器占用尖峰" : null,
                SpikeType: spike ? "CPU" : "", SpikeTimestampMs: spike ? time.ToUnixTimeMilliseconds() : 0,
                Pressure: LoadPressure.Evaluate(cpu with { TimePct = value }, memory, disk));
        }).ToArray();

        var frame = new FullCapturedFrame(history[^1].TimestampMs, history[^1].TimeLabel,
            156, 2192, 68800, "healthy", "", cpu, memory, disk, net, GpuTelemetry.Disabled,
            new SelfOverheadTelemetry(3832, 0.16, 38, 0, 0, 1.4, 2.1, 61, 33, 318), apps);
        var ranking = SystemTelemetryEngine.GetTopProcessesForFlyout(frame, "cpu");
        Assert.Null(LoadPressure.Evaluate(cpu, memory, disk));
        Assert.Equal(30_000L, history[^1].TimestampMs - history[0].TimestampMs);
        Assert.Same(history[17], FlyoutHudForm.LatestReview(history));
        Assert.Equal(5, ranking.Count);
        Assert.True(FlyoutHudForm.HasNameCollision(ranking, 1, 3));
        Assert.NotEqual(ranking[1].Pid, ranking[2].Pid);

        using var hud = new FlyoutHudForm(Palette(), readHistory: _ => (1, history));
        hud.UpdateTelemetry(frame, ranking);
        using var image = hud.CaptureToBitmap();
        Assert.Equal(hud.CurrentLayout.Bounds.Size, image.Size);
        Assert.False(hud.Visible);
        Assert.False(hud.ReviewBounds.IsEmpty);

        string? directory = Environment.GetEnvironmentVariable("CORESPEC_HUD_PREVIEW_DIR");
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        using var file = new FileStream(Path.Combine(directory, "tray-preview-22.png"),
            FileMode.CreateNew, FileAccess.Write, FileShare.None);
        image.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }
}
