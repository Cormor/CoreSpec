using System.Drawing;
using CoreSpec.Host;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

[Collection("WinForms UI")]
public sealed class TrayResidencyTests
{
    [Fact]
    public void TrayDeadlinesTolerateUiDispatchJitterWithoutDriftOrCatchup()
    {
        long due = 0;
        foreach (long now in new long[] { 1015, 2000, 3012, 4002, 5000, 6015 })
        {
            Assert.True(TrayApplicationContext.TrayRenderDue(due, now));
            due = TrayApplicationContext.NextTrayRender(due, now);
            Assert.False(TrayApplicationContext.TrayRenderDue(due, now + 400));
        }
        Assert.Equal(7015, due);
        Assert.Equal(22_000, TrayApplicationContext.NextTrayRender(due, 21_000));
        Assert.Equal(7200, TrayApplicationContext.NextTrayRender(due, 6200)); // forced palette change
    }

    private static FullCapturedFrame Sample(int count = 16)
    {
        var cores = Enumerable.Range(0, count)
            .Select(i => new CoreSample(i, $"C{i}", "P", 25, 10, 15, 0, 0, 4, null))
            .ToArray();
        return new FullCapturedFrame(1, "12:00:00", 2, 8, 32, "healthy", "",
            new CpuTelemetry("CPU", count, count, false, count, 0, 3, 4, 25, 25, 4, 10, 15, 0, 0, null, cores),
            new MemoryTelemetry(32, 16, 16, 50, 24, 40, 25, 60, 8, 12, 0.5, 6, 4, 0.5, 0.5, 0.2, 2, true, 0, 1, null),
            new DiskTelemetry(20, 10, 100, 2, 0.2, Array.Empty<DiskDriveTelemetry>()),
            new NetworkTelemetry(16, 8, 0, 0, 10, 2, 1, 2, 7, Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>()),
            new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>()),
            new SelfOverheadTelemetry(1, 0.02, 20, 0, 0, 0.3, 0.5, 10, 5, 200),
            Array.Empty<ProcessEntry>());
    }

    private static ProcessEntry Entry(uint pid, long ct) => new(
        $"{pid}:{ct}", pid, 0, ct, "test.exe", "test", "app", "L0", false, false, false, false,
        1, 1, 0.1, 50, 50, 50, 1, false, 0, 0, 1, 10, 8, 1, "WAN", ":80", "", "", "", "", Array.Empty<double>());

    private static NativeThemePalette Palette() =>
        DesignTokenPaletteLoader.Load(new EmbeddedAssetStore(), "telemetry", "dark", "standard");

    private static TrayIconRenderer.TrayVisualKey Key(FullCapturedFrame f, string style, int size) =>
        TrayIconRenderer.ComputeVisualKey(f, style, size, false, false);

    [Theory]
    [InlineData("bars")]
    [InlineData("digits")]
    [InlineData("rings")]
    public void AlarmColorInvalidatesEvenWithinOneRoundedBucket(string style)
    {
        var f = Sample();
        var low = f with { Cpu = f.Cpu with { TimePct = 84.9 }, Memory = f.Memory with { PhysicalUsedPct = 84.9 } };
        Assert.NotEqual(Key(low, style, 16), Key(low with { Cpu = low.Cpu with { TimePct = 85 } }, style, 16));
        Assert.NotEqual(Key(low, style, 16), Key(low with { Memory = low.Memory with { PhysicalUsedPct = 85 } }, style, 16));
    }

    [Fact]
    public void CacheKeyTracksOnlyVisibleActivityAndActualMatrixGroups()
    {
        var f = Sample();
        var busy = f with { Disk = f.Disk with { TotalReadMbSec = 500 }, Network = f.Network with { PhysicalUpMbps = 350 } };
        foreach (string style in new[] { "matrix", "digits", "rings" })
            Assert.Equal(Key(f, style, 24), Key(busy, style, 24));
        Assert.Equal(Key(f, "bars", 16), Key(busy, "bars", 16));
        Assert.NotEqual(Key(f, "bars", 20), Key(busy, "bars", 20));
        Assert.Equal(Key(f, "bars", 16), Key(f with { Cpu = f.Cpu with { TimePct = 28 } }, "bars", 16));

        var cores = f.Cpu.Cores.ToArray();
        cores[1] = cores[1] with { TotalPct = 0 };
        var changed = f with { Cpu = f.Cpu with { Cores = cores } };
        Assert.Equal(Key(f, "matrix", 20), Key(changed, "matrix", 20));
        Assert.NotEqual(Key(f, "matrix", 24), Key(changed, "matrix", 24));
    }

    [Fact]
    public void FailedIconApplyDoesNotPoisonCacheOrDropPreviousHandle()
    {
        using var renderer = new TrayIconRenderer();
        var pal = Palette();
        var f = Sample();
        var old = renderer.Render(f, "bars", pal);
        Assert.Throws<InvalidOperationException>(() =>
            renderer.RenderAndApply(f, "digits", pal, false, false, _ => throw new InvalidOperationException()));
        using var bitmap = old.ToBitmap();
        Assert.False(renderer.RenderAndApply(f, "bars", pal, false, false, _ => Assert.Fail("old icon invalidated")));
        Assert.True(renderer.RenderAndApply(f, "digits", pal, false, false, _ => { }));
    }

    [Fact]
    public void HealthThresholds_MatchTrayAndHistoryWithoutAssumingIoVolumeIsPressure()
    {
        var f = Sample();
        var disk = f.Disk with { TotalReadMbSec = 1500 };
        Assert.Null(LoadPressure.Evaluate(f.Cpu, f.Memory, disk));
        Assert.Null(LoadPressure.Evaluate(f.Cpu with { TimePct = 64.99, DpcPct = 7.99 },
            f.Memory with { PhysicalUsedPct = 81.99, CommitPct = 74.99 },
            disk with { TotalQueueDepth = 3.99, MaxLatencyMs = 99.99 }));
        void Check(string key, double value, double limit, string level,
            CpuTelemetry? cpu = null, MemoryTelemetry? mem = null, DiskTelemetry? drive = null)
        {
            var frame = f with { Cpu = cpu ?? f.Cpu, Memory = mem ?? f.Memory, Disk = drive ?? disk, HealthLevel = level };
            var expected = new LoadPressure(key, value, limit, level);
            Assert.Equal(expected, LoadPressure.Evaluate(frame.Cpu, frame.Memory, frame.Disk));
            Assert.Contains(expected.ShortLabel(), TrayIconRenderer.BuildSafeTooltip(frame));
        }
        Check("queue", 4, 4, "warn", drive:disk with { TotalQueueDepth = 4 });
        Check("cpu", 65, 65, "warn", f.Cpu with { TimePct = 65 });
        Check("dpc", 8, 8, "warn", f.Cpu with { TimePct = 80, DpcPct = 8 });
        Check("commit", 75, 75, "warn", mem:f.Memory with { CommitPct = 75 });
        Check("mem", 82, 82, "warn", f.Cpu with { TimePct = 89 }, f.Memory with { PhysicalUsedPct = 82 });
        Check("latency", 100, 100, "crit", mem:f.Memory with { PhysicalUsedPct = 87 },
            drive:disk with { MaxLatencyMs = 100 });
        Check("cpu", 90, 90, "crit", f.Cpu with { TimePct = 90 }, drive:disk with { MaxLatencyMs = 120 });
        Check("commit", 92, 92, "crit", f.Cpu with { TimePct = 96 }, f.Memory with { CommitPct = 92 });
        Check("mem", 95, 95, "crit", mem:f.Memory with { PhysicalUsedPct = 95, CommitPct = 97 });
    }

    [Fact]
    public void TooltipFollowsUnitAndPauseStateWithoutASecondFrame()
    {
        var f = Sample();
        string text = TrayIconRenderer.BuildSafeTooltip(f, true, "bytes", true);
        Assert.StartsWith("核鉴 CoreSpec（管理员） · 已暂停", text);
        Assert.Contains("↓" + FlyoutHudForm.FormatNetMbps(16, "bytes"), text);
        Assert.Contains("↑" + FlyoutHudForm.FormatNetMbps(8, "bytes"), text);
        Assert.InRange(text.Length, 1, 127);
        Assert.Equal("恢复采样", TrayApplicationContext.PauseAction(true));
        Assert.Equal("暂停采样", TrayApplicationContext.PauseAction(false));
        Assert.DoesNotContain("已暂停", TrayIconRenderer.BuildSafeTooltip(f, false, "bits"));
        Assert.Contains("Mbps", TrayIconRenderer.BuildSafeTooltip(f, false, "bits"));
        Assert.DoesNotContain("初始化", TrayIconRenderer.BuildSafeTooltip(null, false, "bits", true));
    }

    [Theory]
    [InlineData(32, 1)]
    [InlineData(33, 2)]
    [InlineData(64, 2)]
    [InlineData(128, 4)]
    [InlineData(257, 9)]
    public void HeatGridBoundsWorkAndKeepsTailHotspot(int count, int width)
    {
        var frame = Sample(count);
        var cores = frame.Cpu.Cores.ToArray();
        cores[^1] = cores[^1] with { TotalPct = 99, Cluster = "E" };
        Assert.Equal(width, FlyoutHudForm.CoreGroupSize(count));
        Assert.InRange((count + width - 1) / width, 1, 32);
        Assert.Equal(cores[^1], FlyoutHudForm.PeakCore(cores, (count - 1) / width * width, width));
        using var hud = new FlyoutHudForm(Palette());
        hud.UpdateTelemetry(frame with { Cpu = frame.Cpu with { Cores = cores } }, Array.Empty<ProcessEntry>());
        using var image = hud.CaptureToBitmap();
        Assert.Equal(hud.CurrentLayout.Bounds.Size, image.Size);
    }

    [Fact]
    public void HoverLocksPaintedRowsNotQueuedFrameAndRejectsReusedPid()
    {
        using var hud = new FlyoutHudForm(Palette());
        hud.SetPinned(true);
        var a = Entry(101, 1000);
        var b = Entry(102, 2000);
        var frame = Sample() with { AllProcesses = new[] { a, b } };
        var located = new List<(uint, long)>();
        hud.LocateProcessRequested += (pid, ct) => located.Add((pid, ct));
        var layout = hud.CurrentLayout;
        var point = new Point((int)(55 * layout.RenderScale), (int)((layout.ListStartY + 12) * layout.RenderScale));

        hud.UpdateTelemetry(frame, new[] { a, b });
        using var first = hud.CaptureToBitmap();
        hud.UpdateTelemetry(frame, new[] { b, a });
        Assert.True(hud.UpdateRankHold(point));
        using var held = hud.CaptureToBitmap();
        Assert.True(hud.TryLocateRow(point));
        Assert.Equal((a.Pid, a.CreateTime), Assert.Single(located));

        using var resumed = hud.CaptureToBitmap();
        Assert.True(hud.UpdateRankHold(point));
        var replacement = Entry(b.Pid, 3000);
        hud.UpdateTelemetry(frame with { AllProcesses = new[] { replacement } }, new[] { replacement });
        using var stale = hud.CaptureToBitmap();
        Assert.True(hud.TryLocateRow(point));
        Assert.Single(located);
        Assert.True(hud.UpdateRankHold(Point.Empty));
        using var fresh = hud.CaptureToBitmap();
        Assert.True(hud.TryLocateRow(point));
        Assert.Equal((replacement.Pid, replacement.CreateTime), located.Last());
        hud.HideHud();
        Assert.False(hud.TryLocateRow(point));
    }

    [Fact]
    public void OnlyCurrentSuspensionCanReleaseBrowser()
    {
        using var old = new System.Windows.Forms.Timer();
        using var current = new System.Windows.Forms.Timer();
        Assert.False(MainConsoleHost.CanReleaseIdleBrowser(old, null, L2LifecycleState.Suspended));
        Assert.False(MainConsoleHost.CanReleaseIdleBrowser(old, current, L2LifecycleState.Suspended));
        Assert.False(MainConsoleHost.CanReleaseIdleBrowser(current, current, L2LifecycleState.Active));
        Assert.True(MainConsoleHost.CanReleaseIdleBrowser(current, current, L2LifecycleState.Suspended));
    }

    private sealed class PausedSta : SynchronizationContext
    {
        public readonly Queue<SendOrPostCallback> Queue = new();
        public bool Reject { get; set; }
        public override void Post(SendOrPostCallback d, object? state)
        {
            if (Reject) throw new InvalidOperationException("closed");
            Assert.Null(state);
            Queue.Enqueue(d);
        }
    }

    [Fact]
    public void SlowStaCoalescesSignalsRetriesAndDoesNotLoseArrivalDuringRefresh()
    {
        var sta = new PausedSta { Reject = true };
        int latest = 0;
        var seen = new List<int>();
        TrayRefreshQueue? queue = null;
        queue = new TrayRefreshQueue(sta, () =>
        {
            seen.Add(latest);
            if (seen.Count == 1)
            {
                latest++;
                queue!.Request();
            }
        });
        Assert.Throws<InvalidOperationException>(queue.Request);
        sta.Reject = false;
        for (int i = 0; i < 100; ++i)
        {
            latest++;
            queue.Request();
        }
        Assert.Single(sta.Queue);
        sta.Queue.Dequeue()(null);
        Assert.Single(sta.Queue);
        sta.Queue.Dequeue()(null);
        Assert.Empty(sta.Queue);
        Assert.Equal(new[] { 100, 101 }, seen);
    }

    [Fact]
    public void NetworkRankingUsesRenderedFrameStatus()
    {
        var traffic = Entry(100, 1) with { NetTotalBytesSec = 8000 };
        var connections = Entry(101, 2) with { ActiveConnections = 12 };
        var f = Sample() with { AllProcesses = new[] { traffic, connections } };
        Assert.Equal(connections, SystemTelemetryEngine.GetTopProcessesForFlyout(f, "net")[0]);
        var live = f with { Network = f.Network with { PerProcessNetStatus = "active" } };
        Assert.Equal(traffic, SystemTelemetryEngine.GetTopProcessesForFlyout(live, "net")[0]);

        var pending = Entry(102, 3) with { CpuPct = 99, RatesPending = true };
        var zero = Entry(103, 4) with { CpuPct = 0 };
        foreach (var source in new[] { f, live })
        {
            var tied = source with { AllProcesses = new[] { pending, zero } };
            Assert.Equal(zero, SystemTelemetryEngine.GetTopProcessesForFlyout(tied, "net")[0]);
            var leader = pending with { ActiveConnections = 20, NetTotalBytesSec = 1000 };
            var ranked = source with { AllProcesses = new[] { zero, leader } };
            Assert.Equal(leader, SystemTelemetryEngine.GetTopProcessesForFlyout(ranked, "net")[0]);
        }
    }

    [Fact]
    public void ClickChecksNewerSampleEvenBeforeQueuedUiRefresh()
    {
        var old = Entry(99, 1234);
        var frame = Sample() with { AllProcesses = new[] { old } };
        using var hud = new FlyoutHudForm(Palette(), readLatestFrame: () => frame);
        hud.LocateProcessRequested += (_, _) => Assert.Fail("PID was reused");
        hud.UpdateTelemetry(frame, new[] { old });
        using var image = hud.CaptureToBitmap();
        var layout = hud.CurrentLayout;
        frame = frame with { AllProcesses = new[] { Entry(99, 3456) } };
        Assert.True(hud.TryLocateRow(new Point((int)(55 * layout.RenderScale), (int)((layout.ListStartY + 12) * layout.RenderScale))));
    }

    private static HistoryTickSummary Tick(long time, double value = 10) =>
        new(time, "", value, 0, 0, 2 * value, 0, value, 100 - value, false, null);

    [Fact]
    public void HistoryReaderUsesVersionedImmutableSummariesAndPreservesRingOrder()
    {
        using var engine = new SystemTelemetryEngine();
        var initial = engine.ReadFlyoutHistory(-1);
        Assert.Empty(initial.Ticks!);
        for (int i = 1; i <= 65; i++)
            engine.InjectHistoryFrameForTest(new HistoryFrame(Tick(i * 1000), Array.Empty<double>(), Array.Empty<HistoryTopProcess>()));
        var recent = engine.ReadFlyoutHistory(initial.Version);
        Assert.Equal(60, recent.Ticks!.Count);
        Assert.Equal(6000, recent.Ticks[0].TimestampMs);
        Assert.Equal(65000, recent.Ticks[^1].TimestampMs);
        Assert.Null(engine.ReadFlyoutHistory(recent.Version).Ticks);
        Assert.Empty(initial.Ticks!);
    }

    [Fact]
    public void TrendsKeepThirtySecondsAndDoNotInventMissingOrFutureSamples()
    {
        var plot = new RectangleF(0, 0, 60, 20);
        PointF[] Line(long now, params HistoryTickSummary[] ticks) => FlyoutTrend.Points(ticks, now, "cpu", "bits", plot);
        Assert.Empty(Line(5000));
        Assert.Empty(Line(5000, Tick(5000)));
        Assert.Empty(Line(5000, Tick(1000), Tick(2000)));
        Assert.Empty(Line(5000, Tick(1000), Tick(5000)));
        Assert.Empty(Line(5000, Tick(5000), Tick(4500)));
        Assert.Empty(Line(5000, Tick(4000), Tick(5000, double.NaN)));
        Assert.Empty(Line(5000, Tick(5000), Tick(6000)));
        var segment = Line(5000, Tick(1000), Tick(4000), Tick(5000), Tick(6000));
        Assert.Equal(2, segment.Length);
        Assert.Equal(58f, segment[0].X);
        Assert.Equal(60f, segment[1].X);
        var full = Line(60000, Enumerable.Range(1, 60).Select(i => Tick(i * 1000)).ToArray());
        Assert.Equal(31, full.Length);
        Assert.Equal(0f, full[0].X);
    }

    [Fact]
    public void PercentagesStayAbsoluteAndRatesScaleIndependently()
    {
        var ticks = new[] { Tick(1000, 20), Tick(2000, 40) };
        PointF[] Line(string metric, string unit = "bytes") =>
            FlyoutTrend.Points(ticks, 2000, metric, unit, new RectangleF(0, 0, 60, 100));
        Assert.Equal(60f, Line("cpu")[^1].Y);
        Assert.Equal(20f, Line("mem")[^1].Y);
        Assert.Equal(50f, Line("disk")[0].Y);
        Assert.Equal(0f, Line("disk")[^1].Y);
        Assert.Equal(0f, Line("net")[0].Y);
        Assert.Equal(25f, Line("net")[^1].Y);
        Assert.Equal(Line("net", "bytes"), Line("net", "bits"));
    }

    [Theory]
    [InlineData(0.75f)]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void NarrowTilesGiveLongLabelsPriorityAcrossDpi(float scale)
    {
        var tile = new RectangleF(40, 50, 197 * scale, 54 * scale);
        var plot = FlyoutTrend.Bounds(tile, scale, 122 * scale);
        Assert.False(plot.IsEmpty);
        Assert.True(plot.Left >= tile.Left + (10 + 122 + 6) * scale);
        Assert.True(plot.Bottom <= tile.Bottom - 20 * scale);
        Assert.True(FlyoutTrend.Bounds(tile, scale, 160 * scale).IsEmpty);
    }

    [Fact]
    public void OnlyActualPaintingReadsHistoryAndChangesAreLocalToAllFourTiles()
    {
        int reads = 0;
        var ticks = Enumerable.Range(1, 30).Select(i => Tick(i * 1000, i)).ToArray();
        var frame = Sample() with { TimestampMs = 30000 };
        using var hud = new FlyoutHudForm(Palette(), readHistory: version =>
        {
            reads++;
            return (1, version == 1 ? null : ticks);
        });
        using var baseline = new FlyoutHudForm(Palette());
        baseline.UpdateTelemetry(frame, frame.AllProcesses);
        hud.UpdateTelemetry(frame, frame.AllProcesses);
        Assert.Equal(0, reads);
        using var noLines = baseline.CaptureToBitmap();
        using var withLines = hud.CaptureToBitmap();
        using var repaint = hud.CaptureToBitmap();
        Assert.Equal(1, reads);
        Assert.Equal(noLines.Size, withLines.Size);
        var layout = hud.CurrentLayout;
        var counts = new int[4];
        for (int y = 0; y < withLines.Height; y++)
        for (int x = 0; x < withLines.Width; x++)
        {
            if (withLines.GetPixel(x, y) == noLines.GetPixel(x, y)) continue;
            int col = x >= withLines.Width / 2 ? 1 : 0;
            int row = y >= layout.TileRow2Y * layout.RenderScale ? 1 : 0;
            float top = row == 0 ? layout.TileRow1Y : layout.TileRow2Y;
            Assert.InRange(y / layout.RenderScale, top + 4, top + layout.TileH - 17);
            Assert.InRange((x - col * withLines.Width / 2f) / layout.RenderScale, 110, 204);
            counts[2 * row + col]++;
        }
        Assert.All(counts, count => Assert.True(count > 0));
        hud.HideHud();
        using var hidden = hud.CaptureToBitmap();
        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData(0, "bytes", "0 B/s")]
    [InlineData(0.000002, "bytes", "<1 B/s")]
    [InlineData(0.008, "bytes", "1.0 KB/s")]
    [InlineData(0.8, "bytes", "100.0 KB/s")]
    [InlineData(7.9996, "bytes", "1.0 MB/s")]
    [InlineData(8, "bytes", "1.0 MB/s")]
    [InlineData(8000, "bytes", "1.00 GB/s")]
    [InlineData(0.000008, "bits", "8 bps")]
    [InlineData(0.8, "bits", "800.0 Kbps")]
    [InlineData(1000, "bits", "1.00 Gbps")]
    [InlineData(double.NaN, "bits", "—")]
    [InlineData(-1, "bytes", "—")]
    public void NetworkTooltipPromotesDecimalRates(double value, string unit, string expected)
    {
        Assert.Equal(expected, FlyoutHudForm.FormatNetMbps(value, unit));
    }

    [Fact]
    public void NetworkEtwAndAdapterReadoutsAgreeAndKeepTinyOpposingRate()
    {
        var net = Sample().Network with
        {
            PhysicalDownMbps = 8, PhysicalUpMbps = 0.008, LoopbackDownMbps = 0.4, LoopbackUpMbps = 0.4
        };
        Assert.Equal("↓1 ↑<0.1 MB/s", FlyoutHudForm.FormatNetRowRate(1_000_000, 1_000));
        Assert.Equal("↓1 ↑<0.1 MB/s · 环回 100 KB/s", FlyoutHudForm.FormatNetCardSubline(net));
        Assert.Equal("↓8 ↑<0.1 Mbps · 环回 800 Kbps", FlyoutHudForm.FormatNetCardSubline(net, "bits"));
        Assert.Equal("↓1 ↑0 KB/s", FlyoutHudForm.FormatNetRowRate(1_000, 0));
        Assert.Equal("↓1 ↑0.5 Gbps", FlyoutHudForm.FormatNetRowRate(125_000_000, 62_500_000, "bits"));
    }

    [Fact]
    public void OnlyNamesThatCollideInVisibleRowsNeedPidLabels()
    {
        var rows = new[]
        {
            Entry(1, 1) with { Name = "browser.exe" },
            Entry(2, 2) with { Name = "other.exe" },
            Entry(3, 3) with { Name = "OTHER.exe" },
            Entry(4, 4) with { Name = "Browser.exe" },
            Entry(5, 5) with { Name = "single.exe" }
        };
        Assert.False(FlyoutHudForm.HasNameCollision(rows, 0, 3));
        Assert.True(FlyoutHudForm.HasNameCollision(rows, 0, 5));
        Assert.True(FlyoutHudForm.HasNameCollision(rows, 1, 3));
        Assert.True(FlyoutHudForm.HasNameCollision(rows, 2, 3));
        Assert.False(FlyoutHudForm.HasNameCollision(rows, 4, 5));
    }

    [Fact]
    public void RankingTitlesDescribeTheActualMetricAndIgnoreRepeatedSelection()
    {
        Assert.Equal("实时网速", FlyoutHudForm.RankingLabel("net", true));
        Assert.Equal("网络连接数", FlyoutHudForm.RankingLabel("net", false));
        Assert.Equal("专用工作集", FlyoutHudForm.RankingLabel("mem", false));
        Assert.Equal("进程 I/O", FlyoutHudForm.RankingLabel("disk", false));
        using var hud = new FlyoutHudForm(Palette());
        var changes = new List<string>();
        hud.SortChanged += changes.Add;
        hud.SelectRanking("cpu");
        hud.SelectRanking("mem");
        hud.SelectRanking("mem");
        hud.SelectRanking("disk");
        Assert.Equal(new[] { "mem", "disk" }, changes);
    }

    [Fact]
    public void FooterUsesCombinedCpuAndAddsWebViewToHostExactlyOnce()
    {
        var host = Sample().Self with { SelfCpuPct = 12.5, HostPrivateWsMb = 31 };
        string reading = FlyoutHudForm.SelfReadout(host);
        Assert.StartsWith("自身 ", reading);
        Assert.EndsWith("31 MiB", reading);
        var all = host with { WebViewPrivateWsMb = 84, WebViewProcessCount = 3 };
        Assert.Equal($"自身含界面 {12.5:0.0}% · 115 MiB", FlyoutHudForm.SelfReadout(all));
    }

    [Fact]
    public void DuplicateNamePidColumnRepaintsWhenOnlyPidChanges()
    {
        using var hud = new FlyoutHudForm(Palette());
        var a = Entry(11111, 1);
        var b = Entry(22222, 2);
        var f = Sample();
        hud.UpdateTelemetry(f, new[] { a, b });
        using var first = hud.CaptureToBitmap();
        hud.UpdateTelemetry(f, new[] { Entry(88888, 8), b });
        using var next = hud.CaptureToBitmap();
        var layout = hud.CurrentLayout;
        var roi = layout.FirstListRowRect();
        int changed = 0;
        for (int y = (int)(roi.Top * layout.RenderScale); y < roi.Bottom * layout.RenderScale; y++)
        for (int x = (int)(roi.Left * layout.RenderScale); x < roi.Right * layout.RenderScale; x++)
        {
            if (first.GetPixel(x, y) == next.GetPixel(x, y)) continue;
            Assert.InRange(x / layout.RenderScale, 185f, 250f);
            changed++;
        }
        Assert.True(changed > 0);
    }
}
