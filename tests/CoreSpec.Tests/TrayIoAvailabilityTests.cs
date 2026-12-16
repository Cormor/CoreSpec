using System.Drawing;
using CoreSpec.Host;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

[Collection("WinForms UI")]
public sealed class TrayIoAvailabilityTests
{
    [Fact]
    public void MissingMemoryCountersDoNotFabricateZeroOrHideTheOtherReading()
    {
        var frame = Idle();
        var unknown = frame.Memory with { CommitChargeGb = null, CommitLimitGb = null, CommitPct = null };
        Assert.Equal($"物理 {16:F1} GiB · 提交 —", FlyoutHudForm.MemoryDetail(unknown));
        Assert.Contains("物理 50%\n提交 — | 盘", TrayIconRenderer.BuildSafeTooltip(frame with { Memory = unknown }));
        var noRam = frame.Memory with { PhysicalTotalGb = 0, PhysicalUsedPct = 0, CommitChargeGb = 0, CommitPct = 0 };
        Assert.Equal($"物理 — · 提交 {0:F1} GiB", FlyoutHudForm.MemoryDetail(noRam));
        Assert.Contains($"物理 —\n提交 {0:F1}/{40:F1} GiB", TrayIconRenderer.BuildSafeTooltip(frame with { Memory = noRam }));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(48)]
    public void IconKeyAndPixelsDistinguishAnEmptyMemoryTrackFromAMeasuredZero(int size)
    {
        var sample = Idle();
        var zero = sample with { Memory = sample.Memory with { PhysicalUsedGb = 0, PhysicalUsedPct = 0 } };
        var unavailable = zero with { Memory = zero.Memory with { PhysicalTotalGb = 0 } };
        foreach (string style in new[] { "digits", "bars", "rings", "matrix" })
        {
            bool showsMemory = style != "matrix";
            Assert.Equal(showsMemory,
                TrayIconRenderer.ComputeVisualKey(zero, style, size, false, false) !=
                TrayIconRenderer.ComputeVisualKey(unavailable, style, size, false, false));
            using var actual = TrayIconRenderer.RenderBitmapForTest(zero, style, size, false);
            using var empty = TrayIconRenderer.RenderBitmapForTest(unavailable, style, size, false);
            Assert.Equal(showsMemory, Enumerable.Range(0, size * size)
                .Any(i => actual.GetPixel(i % size, i / size) != empty.GetPixel(i % size, i / size)));
        }
    }

    [Fact]
    public void SmallPositiveDiskRatesNeverBecomeAnIdleReading()
    {
        Assert.Equal($"{4:F1} KiB/s", FlyoutHudForm.FormatDiskRate(4096.0 / 1048576));
        Assert.Equal("500 B/s", FlyoutHudForm.FormatDiskRate(500.0 / 1048576, compact: true));
        Assert.Equal("<1 B/s", FlyoutHudForm.FormatDiskRate(.25 / 1048576));
    }

    private static FullCapturedFrame Idle() =>
        new(2100, "14:03:12", 0, 8, 32, "healthy", "",
            new CpuTelemetry("CPU", 8, 4, false, 4, 0, 3, 4, 30, 35, 2, 10, 20, 0, 0, null, Array.Empty<CoreSample>()),
            new MemoryTelemetry(32, 16, 16, 50, 24, 40, 25, 60, 8, 12, 0.5, 6, 4, 0.5, 0.5, 0.2, 2, true, 0, 1, null),
            new DiskTelemetry(0, 0, 0, 0, 0, Array.Empty<DiskDriveTelemetry>()),
            new NetworkTelemetry(0, 0, 0, 0, 10, 2, 1, 2, 7, Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>()),
            GpuTelemetry.Disabled, new SelfOverheadTelemetry(1, 0.02, 20, 0, 0, 0.3, 0.5, 10, 5, 200),
            Array.Empty<ProcessEntry>());

    [Fact]
    public void DiskTotalsRequireBothDirectionsButLatencyAndIndividualRatesSurvive()
    {
        var idle = Idle().Disk;
        var measured = FlyoutHudForm.DiskReadout(idle);
        Assert.True(measured.HasTotal);
        Assert.Equal($"{0:F1} MiB/s", measured.Primary);
        Assert.Equal($"磁盘 · {0:F1} ms", measured.Title);

        var partial = FlyoutHudForm.DiskReadout(idle with { TotalReadMbSec = 12, TotalWriteMbSec = null });
        Assert.False(partial.HasTotal);
        Assert.Equal("—", partial.Primary);
        Assert.Equal($"读 {12:F1} MiB/s · 写 —", partial.Detail);
        Assert.Equal(measured.Title, partial.Title);
        var missing = idle with { TotalReadMbSec = null, MaxLatencyMs = null };
        Assert.Equal($"读 — · 写 {0:F1} MiB/s", FlyoutHudForm.DiskReadout(missing).Detail);
        Assert.Equal("读 — · 写 —", FlyoutHudForm.DiskReadout(missing with { TotalWriteMbSec = null }).Detail);
        Assert.Equal("磁盘 · 延迟 —", FlyoutHudForm.DiskReadout(missing).Title);
        Assert.True(FlyoutHudForm.DiskReadout(idle with { MaxLatencyMs = null }).HasTotal);
    }

    [Fact]
    public void LocalTrafficNeverSubstitutesForMissingPhysicalTrafficOrViceVersa()
    {
        var net = Idle().Network;
        Assert.Equal("↓0 ↑0 B/s · 环回 0 B/s", FlyoutHudForm.FormatNetCardSubline(net));
        var local = net with { PhysicalDownMbps = null, PhysicalUpMbps = null, LoopbackDownMbps = 8 };
        Assert.Equal("—", FlyoutHudForm.FormatNetMbps(local.PhysicalDownMbps + local.PhysicalUpMbps));
        Assert.Equal("↓— ↑— · 环回 1 MB/s", FlyoutHudForm.FormatNetCardSubline(local));
        Assert.Equal("↓— ↑— · 环回 8 Mbps", FlyoutHudForm.FormatNetCardSubline(local, "bits"));
        var partial = local with { PhysicalUpMbps = 16, LoopbackUpMbps = null };
        Assert.Equal("↓— ↑2 MB/s · 环回 —", FlyoutHudForm.FormatNetCardSubline(partial));
        Assert.Equal("↓— ↑16 Mbps · 环回 —", FlyoutHudForm.FormatNetCardSubline(partial, "bits"));
        Assert.Equal("↓0 ↑2 MB/s · 环回 —", FlyoutHudForm.FormatNetCardSubline(partial with { PhysicalDownMbps = 0 }));
    }

    [Fact]
    public void TooltipKeepsKnownDirectionsAndNeverAttachesUnitsToAMissingTotal()
    {
        var idle = Idle();
        Assert.Contains("盘 0 MiB/s\n↓0 B/s  ↑0 B/s", TrayIconRenderer.BuildSafeTooltip(idle));
        var partial = idle with
        {
            Disk = idle.Disk with { TotalReadMbSec = null, TotalWriteMbSec = 100 },
            Network = idle.Network with { PhysicalDownMbps = 8, PhysicalUpMbps = null }
        };
        Assert.Contains("盘 —\n↓1.0 MB/s  ↑—", TrayIconRenderer.BuildSafeTooltip(partial));
        Assert.Contains("盘 —\n↓8.0 Mbps  ↑—", TrayIconRenderer.BuildSafeTooltip(partial, netRateUnit: "bits"));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(28)]
    [InlineData(32)]
    [InlineData(48)]
    public void BarCacheAndPixelsOnlyChangeForVisibleCompleteTotals(int size)
    {
        TrayIconRenderer.TrayVisualKey Key(FullCapturedFrame f) =>
            TrayIconRenderer.ComputeVisualKey(f, "bars", size, false, false);
        int[] Pixels(FullCapturedFrame frame)
        {
            using var image = TrayIconRenderer.RenderBitmapForTest(frame, "bars", size, false);
            return Enumerable.Range(0, size * size).Select(i => image.GetPixel(i % size, i / size).ToArgb()).ToArray();
        }

        var idle = Idle();
        var disk = idle with { Disk = idle.Disk with { TotalReadMbSec = null } };
        var net = idle with { Network = idle.Network with { PhysicalUpMbps = null } };
        foreach (var f in new[] { disk, net })
        {
            Assert.Equal(size > 17, Key(f) != Key(idle));
            Assert.Equal(size > 17, !Pixels(f).SequenceEqual(Pixels(idle)));
        }
        var changed = net with { Network = net.Network with { PhysicalDownMbps = 800, LoopbackUpMbps = 60 } };
        Assert.Equal(Key(net), Key(changed));
        Assert.Equal(Pixels(net), Pixels(changed));
        Assert.Equal(Key(disk), Key(disk with { Disk = disk.Disk with { TotalWriteMbSec = 300 } }));
        Assert.Equal(Key(idle), Key(idle with { Network = idle.Network with { LoopbackDownMbps = null } }));
    }

    private static HistoryTickSummary Tick(long ms, double? disk, double? net) =>
        new(ms, "14:03:12", 30, 35, 2, 50, 40, disk, net, false, null);

    [Theory]
    [InlineData("disk", "bytes")]
    [InlineData("net", "bytes")]
    [InlineData("net", "bits")]
    public void TrendResumesOnlyAfterTwoCompleteReadingsIncludingMeasuredZero(string id, string units)
    {
        var plot = new RectangleF(0, 0, 180, 30);
        var gap = id == "disk" ? Tick(3000, null, 2) : Tick(3000, 2, null);
        var ticks = new[] { Tick(1000, 2, 2), Tick(2000, 99, 99), gap, Tick(4000, 0, 0), Tick(5000, 5, 5) };
        Assert.Empty(FlyoutTrend.Points(ticks, 3000, id, units, plot));
        Assert.Empty(FlyoutTrend.Points(ticks, 4000, id, units, plot));
        var points = FlyoutTrend.Points(ticks, 5000, id, units, plot);
        Assert.Equal(2, points.Length);
        Assert.Equal(plot.Bottom, points[0].Y);
        Assert.Equal(plot.Top, points[1].Y);
        Assert.Equal(5, FlyoutTrend.Points(ticks, 5000, id == "disk" ? "net" : "disk", units, plot).Length);
    }

    [Fact]
    public void NewlyMissingRatesHideStaleCurvesBeforeTheNextHistoryTick()
    {
        var f = Idle();
        var missing = f with
        {
            Disk = f.Disk with { TotalReadMbSec = null },
            Network = f.Network with { PhysicalDownMbps = null }
        };
        var palette = DesignTokenPaletteLoader.Load(new EmbeddedAssetStore(), "telemetry", "dark", "standard");
        var ticks = new[] { Tick(1000, 1, 1), Tick(2000, 80, 80) };
        using var hud = new FlyoutHudForm(palette, readHistory: version => (version + 1, ticks));
        hud.UpdateTelemetry(missing, Array.Empty<ProcessEntry>());
        using var before = hud.CaptureToBitmap();
        ticks[1] = Tick(2000, null, null);
        hud.UpdateTelemetry(missing with { TimestampMs = 2200 }, Array.Empty<ProcessEntry>());
        using var after = hud.CaptureToBitmap();
        var l = hud.CurrentLayout;
        int top = (int)(l.TileRow2Y * l.RenderScale);
        int bottom = (int)((l.TileRow2Y + l.TileH) * l.RenderScale);
        for (int y = top; y < bottom; y++)
            for (int x = 0; x < before.Width; x++)
                if (before.GetPixel(x, y) != after.GetPixel(x, y))
                    Assert.Fail($"Unexpected stale I/O curve at ({x}, {y})");
        Assert.False(hud.Visible);
    }
}
