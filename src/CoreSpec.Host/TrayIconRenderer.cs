using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

/// <summary>
/// High-DPI system tray micro-icon renderer (v1.2):
/// - Pixel-exact 16/20/24/28/32px (plus >32px fallback) via GetSystemMetricsForDpi(SM_CXSMICON, dpi)
/// - Decoupled high-contrast dark & light taskbar palettes (WCAG >= 3.0:1 / >= 4.5:1)
/// - Non-occluding 4x FillRectangle border + top health strip (y=0..1 on 16/20, y=0..2 on 24+)
/// - 4x supersampled inner rings with WrapMode.TileFlipXY + crisp 1x border
/// - Pure Bitmap.LockBits BGRA pixel matrix font for digits (0 Graphics / 0 Font)
/// - Immutable TrayVisualKey dedupe, scratch Bitmap reuse, and apply-before-DestroyIcon ordering
/// </summary>
public sealed class TrayIconRenderer : IDisposable
{
    public readonly record struct TrayVisualKey(
        int Size,
        string Style,
        bool TaskbarLight,
        bool IsColorVision,
        string HealthLevel,
        int CpuBucket,
        int MemBucket,
        int DiskBucket,
        int NetBucket,
        uint MatrixTierMask,
        bool CpuHot = false,
        bool MemHot = false);

    private readonly record struct TaskbarPalette(
        Color TaskbarRef,
        Color Bg,
        Color Border,
        Color Track,
        Color Text,
        Color Cpu,
        Color Mem,
        Color Disk,
        Color Net,
        Color Warn,
        Color Crit);

    private IntPtr _currentHicon;
    private Icon? _currentIcon;
    private Bitmap? _scratchBmp;
    private int _scratchSize;
    private TrayVisualKey _lastKey;
    private bool _hasLastKey;
    private bool _disposed;

    public static int GetPreferredTrayIconSize()
    {
        uint dpi = 96;
        try { dpi = Math.Max(96, User32Api.GetDpiForSystem()); } catch { }

        int rawPx = 0;
        try
        {
            rawPx = User32Api.GetSystemMetricsForDpi(NativeConstants.SM_CXSMICON, dpi);
        }
        catch
        {
            try { rawPx = User32Api.GetSystemMetrics(NativeConstants.SM_CXSMICON); } catch { }
        }

        if (rawPx <= 0)
        {
            rawPx = (int)Math.Round(16.0 * dpi / 96.0);
        }

        return rawPx switch
        {
            <= 17 => 16,
            <= 22 => 20,
            <= 26 => 24,
            <= 30 => 28,
            <= 34 => 32,
            _ => Math.Clamp(rawPx, 16, 64)
        };
    }

    public Icon Render(FullCapturedFrame? frame, string style, NativeThemePalette palette, bool taskbarLight = false)
    {
        Icon? created = null;
        RenderAndApply(frame, style, palette, taskbarLight, force: true, icon => created = icon);
        return created!;
    }

    public bool RenderAndApply(
        FullCapturedFrame? frame,
        string style,
        NativeThemePalette palette,
        bool taskbarLight,
        bool force,
        Action<Icon> apply)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(TrayIconRenderer));

        int size = GetPreferredTrayIconSize();
        string normStyle = NormalizeStyle(style);
        var key = ComputeVisualKey(frame, normStyle, size, taskbarLight, palette.IsColorVision);

        if (!force && _hasLastKey && key.Equals(_lastKey) && _currentIcon != null)
        {
            return false;
        }

        EnsureScratchBitmap(size);
        RenderIntoBitmap(_scratchBmp!, frame, normStyle, size, taskbarLight, palette.IsColorVision);

        IntPtr newHicon = _scratchBmp!.GetHicon();
        Icon? newIcon = null;
        try
        {
            newIcon = Icon.FromHandle(newHicon);
            // NotifyIcon must see the replacement before the previous handle is released.
            apply(newIcon);
        }
        catch
        {
            newIcon?.Dispose();
            User32Api.DestroyIcon(newHicon);
            throw;
        }

        IntPtr prevHicon = _currentHicon;
        Icon? prevIcon = _currentIcon;

        _currentHicon = newHicon;
        _currentIcon = newIcon;
        _lastKey = key;
        _hasLastKey = true;

        prevIcon?.Dispose();
        if (prevHicon != IntPtr.Zero)
        {
            User32Api.DestroyIcon(prevHicon);
        }

        return true;
    }

    // Real bar loads are in [0,100]. Reserve a separate visual bucket for missing samples,
    // including the interval before the first sample. Never use the compatibility zero.
    private const int MissingLoad = -1;
    private static double CpuReading(FullCapturedFrame? frame) =>
        frame?.Cpu is { TimeAvailable: true } cpu ? cpu.TimePct : MissingLoad;

    public static TrayVisualKey ComputeVisualKey(
        FullCapturedFrame? frame,
        string style,
        int size,
        bool taskbarLight,
        bool isColorVision)
    {
        string normStyle = NormalizeStyle(style);
        string health = frame?.HealthLevel ?? "healthy";
        double cpu = CpuReading(frame);
        if (normStyle == "matrix" && cpu != MissingLoad)
        {
            uint mask = ComputeMatrixTierMask(frame, size <= 22 ? 4 : 16);
            return new TrayVisualKey(size, normStyle, taskbarLight, isColorVision, health, 0, 0, 0, 0, mask);
        }

        double mem = MemoryReading(frame);
        int cpuBucket, memBucket, diskBucket = 0, netBucket = 0;
        if (normStyle == "bars")
        {
            int height = BarHeight(size);
            cpuBucket = BarBucket(height, cpu);
            memBucket = BarBucket(height, mem);
            if (size > 17)
            {
                int activityHeight = size <= 22 ? 7 : height;
                diskBucket = BarBucket(activityHeight, DiskLoad(frame));
                netBucket = BarBucket(activityHeight, NetworkLoad(frame));
            }
        }
        else if (cpu == MissingLoad)
        {
            // All non-bar styles share the dash + memory strip fallback.
            cpuBucket = MissingLoad;
            memBucket = BarBucket(DigitMemoryWidth(size), mem);
        }
        else
        {
            int cpuInt = (int)Math.Clamp(Math.Round(cpu), 0, 100);
            cpuBucket = normStyle == "digits" ? cpuInt : cpuInt / 2;
            memBucket = mem == MissingLoad ? MissingLoad : (int)Math.Clamp(Math.Round(mem), 0, 100) / 2;
        }

        return new TrayVisualKey(size, normStyle, taskbarLight, isColorVision, health,
            cpuBucket, memBucket, diskBucket, netBucket, 0, cpu >= 85, mem >= 85);
    }

    private static double MemoryReading(FullCapturedFrame? frame) =>
        frame?.Memory is { PhysicalTotalGb: > 0 } memory ? memory.PhysicalUsedPct : MissingLoad;

    private static double DiskLoad(FullCapturedFrame? frame) =>
        (frame?.Disk.TotalReadMbSec + frame?.Disk.TotalWriteMbSec) is double total
            ? Math.Min(100.0, total / 5.0) : MissingLoad;

    private static double NetworkLoad(FullCapturedFrame? frame) =>
        (frame?.Network.PhysicalDownMbps + frame?.Network.PhysicalUpMbps) is double total
            ? Math.Min(100.0, total / 2.0) : MissingLoad;

    private static int BarBucket(int span, double pct) =>
        pct == MissingLoad ? MissingLoad : FilledPixels(span, pct);

    private static int BarHeight(int size) =>
        size <= 17 ? 12 : size <= 22 ? 16 : size - 2 * Math.Max(3, size / 10);

    private static int FilledPixels(int span, double pct) =>
        Math.Clamp((int)Math.Round(span * Math.Clamp(pct, 0, 100) / 100.0), 1, span);

    public static Bitmap RenderBitmapForTest(
        FullCapturedFrame? frame,
        string style,
        int size,
        bool taskbarLight,
        bool isColorVision = false)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        RenderIntoBitmap(bmp, frame, NormalizeStyle(style), size, taskbarLight, isColorVision);
        return bmp;
    }

    public static void GenerateTrayPreviewGrid(string outputPath)
    {
        string[] styles = { "bars", "rings", "matrix", "digits" };
        int[] sizes = { 16, 20, 24, 28, 32 };
        bool[] lightModes = { false, true };
        string[] loadLabels = { "healthy", "warn", "crit" };

        var frames = new FullCapturedFrame[3];
        for (int i = 0; i < 3; i++)
        {
            double cpuVal = i == 0 ? 12.0 : (i == 1 ? 68.0 : 99.6);
            double memVal = i == 0 ? 34.0 : (i == 1 ? 76.0 : 96.0);
            double diskMb = i == 0 ? 18.0 : (i == 1 ? 190.0 : 480.0);
            double netMbps = i == 0 ? 6.0 : (i == 1 ? 85.0 : 195.0);
            string h = loadLabels[i];

            var cores = new List<CoreSample>(16);
            for (int c = 0; c < 16; c++)
            {
                double cl = Math.Clamp(cpuVal * (0.55 + ((c * 37) % 100) / 110.0), 2.0, 100.0);
                cores.Add(new CoreSample(c, $"C{c}", c < 8 ? "P" : "E", cl, cl * 0.75, cl * 0.25, 0.5, 0.1, 4.2, null));
            }

            frames[i] = new FullCapturedFrame(
                TimestampMs: 1_700_000_000_000 + i * 1000,
                TimeLabel: "12:00:00",
                TotalProcessCount: 180,
                TotalThreadCount: 2200,
                TotalHandleCount: 72000,
                HealthLevel: h,
                HealthReason: h,
                Cpu: new CpuTelemetry("CoreSpec Bench CPU", 16, 8, true, 8, 8, 3.6, 4.4, cpuVal, cpuVal, 8.0, cpuVal * 0.7, cpuVal * 0.25, 1.0, 0.5, null, cores),
                Memory: new MemoryTelemetry(32, 32 * memVal / 100.0, 32 * (1 - memVal / 100.0), memVal, 38 * memVal / 100.0, 40, 39, memVal, 8, 12, 0.5, 8, 4, 0.8, 0.9, 0.3, 4.0, true, 0, 1.0, null),
                Disk: new DiskTelemetry(diskMb * 0.6, diskMb * 0.4, 240, i == 2 ? 120 : 2, i == 2 ? 6 : 0.4, Array.Empty<DiskDriveTelemetry>()),
                Network: new NetworkTelemetry(netMbps * 0.85, netMbps * 0.15, 0.5, 0.2, 24, 6, 4, 8, 12, Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>()),
                Gpu: new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>()),
                Self: new SelfOverheadTelemetry(1, 0.02, 22, 0, 0, 0.4, 0.8, 12, 8, 220),
                AllProcesses: Array.Empty<ProcessEntry>());
        }

        // Measure text bounds in DPI-independent pixels so labels never clip or collide on HiDPI systems
        using var headerFont = new Font("Segoe UI", 13.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var subHeaderFont = new Font("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var labelFont = new Font("Segoe UI", 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var textFmt = new StringFormat(StringFormat.GenericDefault)
        {
            Trimming = StringTrimming.None,
            FormatFlags = StringFormatFlags.NoClip | StringFormatFlags.NoWrap
        };

        float maxRowLabelW = 0f;
        float rowTitleH = 0f;
        float rowSubH = 0f;
        float maxColLineW = 0f;
        float colLine1H = 0f;
        float colLine2H = 0f;

        using (var probeBmp = new Bitmap(1, 1, PixelFormat.Format32bppArgb))
        {
            probeBmp.SetResolution(96f, 96f);
            using var pg = Graphics.FromImage(probeBmp);
            pg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            foreach (string st in styles)
            {
                foreach (int sz in sizes)
                {
                    var s1 = pg.MeasureString($"{st} · {sz}px", headerFont, PointF.Empty, textFmt);
                    maxRowLabelW = Math.Max(maxRowLabelW, s1.Width);
                    rowTitleH = Math.Max(rowTitleH, s1.Height);
                }
            }
            var s2 = pg.MeasureString("1:1 + 4x NN", labelFont, PointF.Empty, textFmt);
            maxRowLabelW = Math.Max(maxRowLabelW, s2.Width);
            rowSubH = s2.Height;

            foreach (bool lm in lightModes)
            {
                string tbName = lm ? "Light Taskbar" : "Dark Taskbar";
                var c1 = pg.MeasureString(tbName, headerFont, PointF.Empty, textFmt);
                maxColLineW = Math.Max(maxColLineW, c1.Width);
                colLine1H = Math.Max(colLine1H, c1.Height);
            }
            foreach (string ld in loadLabels)
            {
                var c2 = pg.MeasureString(ld, subHeaderFont, PointF.Empty, textFmt);
                maxColLineW = Math.Max(maxColLineW, c2.Width);
                colLine2H = Math.Max(colLine2H, c2.Height);
            }
        }

        // Grid: rows = styles(4) * sizes(5) = 20 rows; cols = lightModes(2) * loads(3) = 6 cols
        int leftTextPad = 14;
        int leftW = Math.Max(144, leftTextPad + (int)Math.Ceiling(maxRowLabelW) + 22);
        int cellW = Math.Max(200, (int)Math.Ceiling(maxColLineW) + 28);
        int cellH = 152;
        int margin = 16;
        int headerH = Math.Max(58, 10 + (int)Math.Ceiling(colLine1H + colLine2H) + 14);
        int totalW = leftW + 6 * cellW + margin;
        int totalH = headerH + (styles.Length * sizes.Length) * cellH + margin;

        using var canvas = new Bitmap(totalW, totalH, PixelFormat.Format32bppArgb);
        canvas.SetResolution(96f, 96f);
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.FromArgb(20, 24, 30));
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var titleBrush = new SolidBrush(Color.WhiteSmoke);
            using var mutedBrush = new SolidBrush(Color.FromArgb(180, 195, 210));
            using var healthyBrush = new SolidBrush(Color.FromArgb(52, 211, 153));
            using var warnBrush = new SolidBrush(Color.FromArgb(255, 202, 40));
            using var critBrush = new SolidBrush(Color.FromArgb(255, 94, 115));

            for (int lm = 0; lm < lightModes.Length; lm++)
            {
                string tbTitle = lightModes[lm] ? "Light Taskbar" : "Dark Taskbar";
                for (int ld = 0; ld < loadLabels.Length; ld++)
                {
                    int col = lm * 3 + ld;
                    int xCol = leftW + col * cellW;
                    var loadBrush = loadLabels[ld] switch
                    {
                        "warn" => warnBrush,
                        "crit" => critBrush,
                        _ => healthyBrush
                    };
                    g.DrawString(tbTitle, headerFont, titleBrush,
                        new RectangleF(xCol + 10, 10, cellW - 18, colLine1H + 4), textFmt);
                    g.DrawString(loadLabels[ld], subHeaderFont, loadBrush,
                        new RectangleF(xCol + 10, 10 + colLine1H + 2, cellW - 18, colLine2H + 4), textFmt);
                }
            }

            int row = 0;
            foreach (string st in styles)
            {
                foreach (int sz in sizes)
                {
                    int y0 = headerH + row * cellH;
                    g.InterpolationMode = InterpolationMode.Default;
                    g.PixelOffsetMode = PixelOffsetMode.Default;
                    g.DrawString($"{st} · {sz}px", headerFont, titleBrush,
                        new RectangleF(leftTextPad, y0 + 14, leftW - leftTextPad - 8, rowTitleH + 4), textFmt);
                    g.DrawString("1:1 + 4x NN", labelFont, mutedBrush,
                        new RectangleF(leftTextPad, y0 + 14 + rowTitleH + 4, leftW - leftTextPad - 8, rowSubH + 4), textFmt);

                    for (int lm = 0; lm < lightModes.Length; lm++)
                    {
                        bool isLightTb = lightModes[lm];
                        Color tbBg = isLightTb ? Color.FromArgb(0xF3, 0xF3, 0xF3) : Color.FromArgb(0x1C, 0x1C, 0x1C);
                        using var tbBrush = new SolidBrush(tbBg);

                        for (int ld = 0; ld < loadLabels.Length; ld++)
                        {
                            int col = lm * 3 + ld;
                            int x0 = leftW + col * cellW;
                            g.FillRectangle(tbBrush, x0 + 4, y0 + 4, cellW - 8, cellH - 8);

                            using var iconBmp = RenderBitmapForTest(frames[ld], st, sz, isLightTb, isColorVision: false);

                            // 1:1 exact
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.PixelOffsetMode = PixelOffsetMode.None;
                            g.DrawImage(iconBmp, x0 + 12, y0 + 14, sz, sz);

                            // 4x nearest-neighbor zoom
                            int zoom = sz * 4;
                            g.PixelOffsetMode = PixelOffsetMode.Half;
                            g.DrawImage(iconBmp, new Rectangle(x0 + 52, y0 + 8, zoom, zoom));
                        }
                    }

                    row++;
                }
            }
        }

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        canvas.Save(outputPath, ImageFormat.Png);
    }

    public static string BuildSafeTooltip(FullCapturedFrame? frame, bool isElevated = false,
        string netRateUnit = "bytes", bool isPaused = false, GovernanceSummarySnapshot? governance = null)
    {
        string title = isElevated ? "核鉴 CoreSpec（管理员）" : "核鉴 CoreSpec";
        if (isPaused) title += " · 已暂停";
        if (frame == null)
        {
            string init = isPaused ? title : $"{title} · 正在初始化采样…";
            return init.Length <= 127 ? init : init[..127];
        }

        if (frame.HealthLevel != "healthy" &&
            LoadPressure.Evaluate(frame.Cpu, frame.Memory, frame.Disk) is { } pressure)
            title += " · " + pressure.ShortLabel();
        string cpu = frame.Cpu.TimeAvailable
            ? $"CPU {frame.Cpu.TimePct:0}% ({frame.Cpu.EquivCores:0.0}核)" : "CPU 未读到";
        string disk = (frame.Disk.TotalReadMbSec + frame.Disk.TotalWriteMbSec) is double total
            ? FlyoutHudForm.FormatDiskRate(total, compact: true) : "—";
        string physical = frame.Memory.PhysicalTotalGb > 0 ? $"{frame.Memory.PhysicalUsedPct:0}%" : "—";
        string commit = frame.Memory is { CommitChargeGb: double used, CommitLimitGb: > 0 }
            ? $"{used:0.0}/{frame.Memory.CommitLimitGb:0.0} GiB" : "—";
        string s = $"{title}\n" +
                   $"{cpu} | 物理 {physical}\n" +
                   $"提交 {commit} | 盘 {disk}\n" +
                   $"↓{FlyoutHudForm.FormatNetMbps(frame.Network.PhysicalDownMbps, netRateUnit)}  ↑{FlyoutHudForm.FormatNetMbps(frame.Network.PhysicalUpMbps, netRateUnit)}";

        if (governance is { MasterEnabled: true } g &&
            (g.EnabledRuleCount > 0 || g.EnabledLimiterCount > 0 || g.EnabledWatchdogCount > 0 || g.ActiveRestrainedCount > 0))
        {
            string govLine = g.ActiveRestrainedCount > 0
                ? $"\n治理：{g.AppliedInstanceCount}生效 / {g.ActiveRestrainedCount}抑制"
                : (g.SkippedInstanceCount > 0
                    ? $"\n治理：{g.AppliedInstanceCount}生效 / {g.SkippedInstanceCount}跳过"
                    : $"\n治理：{g.AppliedInstanceCount}生效");
            s += govLine;
        }

        return s.Length <= 127 ? s : s[..127];
    }

    private void EnsureScratchBitmap(int size)
    {
        if (_scratchBmp != null && _scratchSize == size)
            return;

        _scratchBmp?.Dispose();
        _scratchBmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        _scratchSize = size;
    }

    private static string NormalizeStyle(string? style) => (style ?? "bars").Trim().ToLowerInvariant() switch
    {
        "rings" => "rings",
        "matrix" => "matrix",
        "digits" => "digits",
        _ => "bars"
    };

    private static TaskbarPalette GetTaskbarPalette(bool taskbarLight, bool isColorVision)
    {
        if (taskbarLight)
        {
            return isColorVision
                ? new TaskbarPalette(
                    TaskbarRef: Color.FromArgb(0xF3, 0xF3, 0xF3),
                    Bg: Color.FromArgb(0xFF, 0xFF, 0xFF),
                    Border: Color.FromArgb(0x2B, 0x42, 0x57),
                    Track: Color.FromArgb(0xD4, 0xE1, 0xEB),
                    Text: Color.FromArgb(0x0B, 0x19, 0x26),
                    Cpu: Color.FromArgb(0x00, 0x72, 0xB2),
                    Mem: Color.FromArgb(0x23, 0x51, 0x99),
                    Disk: Color.FromArgb(0x00, 0x72, 0xB2),
                    Net: Color.FromArgb(0x9E, 0x10, 0x5E),
                    Warn: Color.FromArgb(0xB5, 0x62, 0x00),
                    Crit: Color.FromArgb(0x9E, 0x10, 0x5E))
                : new TaskbarPalette(
                    TaskbarRef: Color.FromArgb(0xF3, 0xF3, 0xF3),
                    Bg: Color.FromArgb(0xFF, 0xFF, 0xFF),
                    Border: Color.FromArgb(0x2B, 0x42, 0x57),
                    Track: Color.FromArgb(0xD4, 0xE1, 0xEB),
                    Text: Color.FromArgb(0x0B, 0x19, 0x26),
                    Cpu: Color.FromArgb(0x00, 0x7A, 0x96),
                    Mem: Color.FromArgb(0x1D, 0x62, 0xD4),
                    Disk: Color.FromArgb(0x05, 0x7D, 0x53),
                    Net: Color.FromArgb(0xA8, 0x1E, 0xA8),
                    Warn: Color.FromArgb(0xB8, 0x5A, 0x00),
                    Crit: Color.FromArgb(0xC9, 0x1A, 0x3A));
        }

        return isColorVision
            ? new TaskbarPalette(
                TaskbarRef: Color.FromArgb(0x1C, 0x1C, 0x1C),
                Bg: Color.FromArgb(0x0C, 0x14, 0x1C),
                Border: Color.FromArgb(0x4E, 0x6A, 0x82),
                Track: Color.FromArgb(0x22, 0x33, 0x44),
                Text: Color.FromArgb(0xFF, 0xFF, 0xFF),
                Cpu: Color.FromArgb(0x56, 0xB4, 0xE9),
                Mem: Color.FromArgb(0x99, 0xC8, 0xFF),
                Disk: Color.FromArgb(0x56, 0xB4, 0xE9),
                Net: Color.FromArgb(0xFF, 0x68, 0xB8),
                Warn: Color.FromArgb(0xF5, 0xCA, 0x2E),
                Crit: Color.FromArgb(0xFF, 0x68, 0xB8))
            : new TaskbarPalette(
                TaskbarRef: Color.FromArgb(0x1C, 0x1C, 0x1C),
                Bg: Color.FromArgb(0x0C, 0x14, 0x1C),
                Border: Color.FromArgb(0x4E, 0x6A, 0x82),
                Track: Color.FromArgb(0x22, 0x33, 0x44),
                Text: Color.FromArgb(0xFF, 0xFF, 0xFF),
                Cpu: Color.FromArgb(0x38, 0xE6, 0xFA),
                Mem: Color.FromArgb(0x6E, 0xB2, 0xFF),
                Disk: Color.FromArgb(0x34, 0xD3, 0x99),
                Net: Color.FromArgb(0xE8, 0x79, 0xF9),
                Warn: Color.FromArgb(0xFF, 0xCA, 0x28),
                Crit: Color.FromArgb(0xFF, 0x5E, 0x73));
    }

    private static void RenderIntoBitmap(
        Bitmap bmp,
        FullCapturedFrame? frame,
        string style,
        int size,
        bool taskbarLight,
        bool isColorVision)
    {
        double cpu = CpuReading(frame);
        double mem = MemoryReading(frame);
        string health = frame?.HealthLevel ?? "healthy";
        var tb = GetTaskbarPalette(taskbarLight, isColorVision);

        if (style == "digits" || (cpu == MissingLoad && style != "bars"))
        {
            // Pure LockBits direct BGRA pixel-buffer path (0 Graphics / 0 Font)
            RenderDigitsLockBits(bmp, size, cpu, mem == MissingLoad ? null : mem, health, tb);
            return;
        }

        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;
        g.CompositingMode = CompositingMode.SourceCopy;
        g.Clear(tb.Bg);
        g.CompositingMode = CompositingMode.SourceOver;

        switch (style)
        {
            case "rings":
                DrawRingsSupersampled(g, size, cpu, mem, tb);
                break;
            case "matrix":
                DrawMatrix(g, size, frame, tb);
                break;
            default:
                DrawBars(g, size, cpu, mem, DiskLoad(frame), NetworkLoad(frame), tb);
                break;
        }

        // Crisp 4x FillRectangle outer border & non-occluding top health strip
        DrawCrispFrameAndAlert(g, size, health, forceCritBorder: false, tb);
    }

    private static void DrawCrispFrameAndAlert(Graphics g, int size, string health, bool forceCritBorder, TaskbarPalette tb)
    {
        bool isCrit = forceCritBorder || health == "crit";
        bool isWarn = !isCrit && health == "warn";
        Color borderCol = isCrit ? tb.Crit : (isWarn ? tb.Warn : tb.Border);

        using var b = new SolidBrush(borderCol);
        g.FillRectangle(b, 0, 0, size, 1);          // Top
        g.FillRectangle(b, 0, size - 1, size, 1);   // Bottom
        g.FillRectangle(b, 0, 0, 1, size);          // Left
        g.FillRectangle(b, size - 1, 0, 1, size);   // Right

        if (isWarn)
        {
            g.FillRectangle(b, 1, 0, size - 2, 2);  // y=0..1 amber strip
        }
        else if (isCrit)
        {
            int stripH = size <= 20 ? 2 : 3;        // 16/20px => y=0..1 (leaves y=2 clear!); 24+px => y=0..2
            g.FillRectangle(b, 1, 0, size - 2, stripH);
        }
    }

    private static void DrawBars(Graphics g, int size, double cpu, double mem, double disk, double net, TaskbarPalette tb)
    {
        using var trackBrush = new SolidBrush(tb.Track);
        int innerH = BarHeight(size);

        if (size <= 17)
        {
            // 16px: 2 wide bars (5px + 2px + 5px), y=2..13
            DrawSingleBar(g, 2, 2, 5, innerH, cpu, cpu >= 85 ? tb.Crit : tb.Cpu, trackBrush);
            DrawSingleBar(g, 9, 2, 5, innerH, mem, mem >= 85 ? tb.Warn : tb.Mem, trackBrush);
            return;
        }

        if (size <= 22)
        {
            // 20px: 2 wide bars (6px) + right 2px disk/net activity strip, y=2..17
            DrawSingleBar(g, 2, 2, 6, innerH, cpu, cpu >= 85 ? tb.Crit : tb.Cpu, trackBrush);
            DrawSingleBar(g, 9, 2, 6, innerH, mem, mem >= 85 ? tb.Warn : tb.Mem, trackBrush);
            DrawSingleBar(g, 16, 2, 2, 7, disk, tb.Disk, trackBrush);
            DrawSingleBar(g, 16, 11, 2, 7, net, tb.Net, trackBrush);
            return;
        }

        int y0 = 3;
        int x0, barW, gap;
        if (size <= 26)
        {
            // 24px: 4 bars (4px + 1px) -> x=3,8,13,18
            x0 = 3; barW = 4; gap = 1;
        }
        else if (size <= 30)
        {
            // 28px: 4 bars (5px + 1px) -> x=3,9,15,21
            x0 = 3; barW = 5; gap = 1;
        }
        else if (size <= 34)
        {
            // 32px: 4 bars (6px + 1px) -> x=3,10,17,24
            x0 = 3; barW = 6; gap = 1;
        }
        else
        {
            int pad = Math.Max(3, size / 10);
            gap = Math.Max(1, size / 24);
            barW = Math.Max(4, (size - pad * 2 - gap * 3) / 4);
            x0 = (size - (barW * 4 + gap * 3)) / 2;
            y0 = Math.Max(3, size / 10);
        }

        double[] vals = { cpu, mem, disk, net };
        Color[] cols = { cpu >= 85 ? tb.Crit : tb.Cpu, mem >= 85 ? tb.Warn : tb.Mem, tb.Disk, tb.Net };
        for (int i = 0; i < 4; i++)
        {
            DrawSingleBar(g, x0 + i * (barW + gap), y0, barW, innerH, vals[i], cols[i], trackBrush);
        }
    }

    private static void DrawSingleBar(Graphics g, int x, int y, int w, int maxH, double pct, Color fillCol, Brush trackBrush)
    {
        g.FillRectangle(trackBrush, x, y, w, maxH);
        using var b = new SolidBrush(fillCol);
        if (pct == MissingLoad)
        {
            int dashH = Math.Max(2, maxH / 9);
            g.FillRectangle(b, x, y + (maxH - dashH) / 2, w, dashH);
            return;
        }
        int fillH = FilledPixels(maxH, pct);
        g.FillRectangle(b, x, y + maxH - fillH, w, fillH);
    }

    private static void DrawRingsSupersampled(Graphics g, int size, double cpu, double mem, TaskbarPalette tb)
    {
        int padTop = size <= 22 ? 2 : 3;
        int padSide = size <= 22 ? 2 : 3;
        int innerW = size - padSide * 2;
        int innerH = size - padTop * 2;

        if (size <= 22)
        {
            // 16/20px: single 270° CPU arc in upper region + crisp 2px MEM bar at bottom
            int memBarH = 2;
            int arcH = innerH - memBarH - 1;
            int ss = 4;
            using var hi = new Bitmap(innerW * ss, arcH * ss, PixelFormat.Format32bppArgb);
            using (var hg = Graphics.FromImage(hi))
            {
                hg.SmoothingMode = SmoothingMode.AntiAlias;
                hg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                hg.Clear(Color.Transparent);

                float penW = size <= 17 ? 2.4f * ss : 2.8f * ss;
                float margin = penW * 0.6f;
                float d = Math.Min(innerW * ss, arcH * ss) - margin * 2f;
                var rect = new RectangleF((innerW * ss - d) / 2f, (arcH * ss - d) / 2f, d, d);

                using var trkPen = new Pen(tb.Track, penW) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                using var cpuPen = new Pen(cpu >= 85 ? tb.Crit : tb.Cpu, penW) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                hg.DrawArc(trkPen, rect, 135f, 270f);
                hg.DrawArc(cpuPen, rect, 135f, (float)Math.Clamp(cpu * 2.7, 16.0, 270.0));
            }

            DrawDownsampledSupersample(g, hi, padSide, padTop, innerW, arcH);

            using var memTrack = new SolidBrush(tb.Track);
            int barY = size - padTop - memBarH;
            g.FillRectangle(memTrack, padSide, barY, innerW, memBarH);
            if (mem == MissingLoad) return;
            int fillW = FilledPixels(innerW, mem);
            using var memBrush = new SolidBrush(mem >= 85 ? tb.Warn : tb.Mem);
            g.FillRectangle(memBrush, padSide, barY, fillW, memBarH);
            return;
        }

        // 24/28/32/32+px: concentric outer CPU ring & inner MEM ring with 2-3px physical gap
        int ss4 = 4;
        using var hiDual = new Bitmap(innerW * ss4, innerH * ss4, PixelFormat.Format32bppArgb);
        using (var hg = Graphics.FromImage(hiDual))
        {
            hg.SmoothingMode = SmoothingMode.AntiAlias;
            hg.PixelOffsetMode = PixelOffsetMode.HighQuality;
            hg.Clear(Color.Transparent);

            float outerPenW = (size >= 32 ? 3.2f : (size >= 28 ? 2.8f : 2.4f)) * ss4;
            float innerPenW = (size >= 32 ? 2.8f : (size >= 28 ? 2.4f : 2.0f)) * ss4;
            float gapPx = (size >= 32 ? 2.8f : 2.2f) * ss4;

            float outerPad = outerPenW * 0.55f;
            var outerRect = new RectangleF(outerPad, outerPad, innerW * ss4 - outerPad * 2f, innerH * ss4 - outerPad * 2f);
            float inset = outerPenW * 0.5f + gapPx + innerPenW * 0.5f;
            var innerRect = new RectangleF(outerRect.X + inset, outerRect.Y + inset,
                Math.Max(4f, outerRect.Width - inset * 2f), Math.Max(4f, outerRect.Height - inset * 2f));

            using var trkOuter = new Pen(tb.Track, outerPenW);
            using var trkInner = new Pen(tb.Track, innerPenW);
            using var cpuPen = new Pen(cpu >= 85 ? tb.Crit : tb.Cpu, outerPenW) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var memPen = new Pen(mem >= 85 ? tb.Warn : tb.Mem, innerPenW) { StartCap = LineCap.Round, EndCap = LineCap.Round };

            hg.DrawArc(trkOuter, outerRect, 0f, 360f);
            hg.DrawArc(cpuPen, outerRect, -90f, (float)Math.Clamp(cpu * 3.6, 16.0, 360.0));
            hg.DrawArc(trkInner, innerRect, 0f, 360f);
            if (mem != MissingLoad)
                hg.DrawArc(memPen, innerRect, -90f, (float)Math.Clamp(mem * 3.6, 16.0, 360.0));
        }

        DrawDownsampledSupersample(g, hiDual, padSide, padTop, innerW, innerH);
    }

    private static void DrawDownsampledSupersample(Graphics g, Bitmap hi, int dx, int dy, int dw, int dh)
    {
        var prevInterp = g.InterpolationMode;
        var prevOffset = g.PixelOffsetMode;
        var prevSmooth = g.SmoothingMode;

        using var ia = new ImageAttributes();
        ia.SetWrapMode(WrapMode.TileFlipXY);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.DrawImage(hi, new Rectangle(dx, dy, dw, dh), 0, 0, hi.Width, hi.Height, GraphicsUnit.Pixel, ia);

        g.InterpolationMode = prevInterp;
        g.PixelOffsetMode = prevOffset;
        g.SmoothingMode = prevSmooth;
    }

    private static void DrawMatrix(Graphics g, int size, FullCapturedFrame? frame, TaskbarPalette tb)
    {
        var cores = frame?.Cpu.Cores;

        if (size <= 22)
        {
            // 16px => 2x2 (5x5 + 2px gap, y=2..13); 20px => 2x2 (7x7 + 2px gap, y=2..17)
            int cell = size <= 17 ? 5 : 7;
            int gap = 2;
            int x0 = 2;
            int y0 = 2;
            for (int r = 0; r < 2; r++)
            {
                for (int c = 0; c < 2; c++)
                {
                    int idx = r * 2 + c;
                    double load = SampleClusterLoad(cores, idx, 4);
                    using var b = new SolidBrush(PickMatrixColor(load, tb));
                    g.FillRectangle(b, x0 + c * (cell + gap), y0 + r * (cell + gap), cell, cell);
                }
            }
            return;
        }

        int cellSize, matGap, mx0, my0;
        if (size <= 26)
        {
            // 24px: 4x4 (4x4 + 1px gap), y=3..21 (clear of y=0..2 crit strip)
            cellSize = 4; matGap = 1; mx0 = 3; my0 = 3;
        }
        else if (size <= 30)
        {
            // 28px: 4x4 (5x5 + 1px gap), y=3..25
            cellSize = 5; matGap = 1; mx0 = 2; my0 = 3;
        }
        else if (size <= 34)
        {
            // 32px: 4x4 (6x6 + 1px gap), y=3..29
            cellSize = 6; matGap = 1; mx0 = 2; my0 = 3;
        }
        else
        {
            matGap = Math.Max(1, size / 24);
            int pad = Math.Max(3, size / 10);
            cellSize = Math.Max(4, (size - pad * 2 - matGap * 3) / 4);
            int span = cellSize * 4 + matGap * 3;
            mx0 = (size - span) / 2;
            my0 = Math.Max(3, (size - span) / 2);
        }

        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                int idx = r * 4 + c;
                double load = SampleClusterLoad(cores, idx, 16);
                using var b = new SolidBrush(PickMatrixColor(load, tb));
                g.FillRectangle(b, mx0 + c * (cellSize + matGap), my0 + r * (cellSize + matGap), cellSize, cellSize);
            }
        }
    }

    private static double SampleClusterLoad(IReadOnlyList<CoreSample>? cores, int bucketIndex, int totalBuckets)
    {
        if (cores == null || cores.Count == 0) return 0;
        int start = (int)Math.Floor(bucketIndex * (cores.Count / (double)totalBuckets));
        int end = (int)Math.Floor((bucketIndex + 1) * (cores.Count / (double)totalBuckets));
        if (end <= start) end = start + 1;
        double maxLoad = 0;
        for (int i = start; i < end && i < cores.Count; i++)
        {
            if (cores[i].TotalPct > maxLoad) maxLoad = cores[i].TotalPct;
        }
        return maxLoad;
    }

    private static uint ComputeMatrixTierMask(FullCapturedFrame? frame, int buckets)
    {
        var cores = frame?.Cpu.Cores;
        uint mask = 0;
        for (int i = 0; i < buckets; i++)
        {
            uint tier = MatrixTier(SampleClusterLoad(cores, i, buckets));
            mask |= tier << (i * 2);
        }
        return mask;
    }

    private static uint MatrixTier(double load) =>
        load >= 80 ? 3u : load >= 45 ? 2u : load >= 12 ? 1u : 0u;

    private static Color PickMatrixColor(double load, TaskbarPalette tb) => MatrixTier(load) switch
    {
        3 => tb.Crit,
        2 => tb.Warn,
        1 => tb.Cpu,
        _ => tb.Track
    };

    // ==================== Pure Bitmap.LockBits Digits Renderer (0 Graphics / 0 Font) ====================

    private static int DigitMemoryWidth(int size) => size - 2 * Math.Max(2, size / 12);

    private static void RenderDigitsLockBits(Bitmap bmp, int size, double cpu, double? mem, string health, TaskbarPalette tb)
    {
        var rect = new Rectangle(0, 0, size, size);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            byte[] buf = new byte[stride * size];

            void PutPixel(int x, int y, Color c)
            {
                if ((uint)x >= (uint)size || (uint)y >= (uint)size) return;
                int offset = y * stride + x * 4;
                buf[offset] = c.B;
                buf[offset + 1] = c.G;
                buf[offset + 2] = c.R;
                buf[offset + 3] = 255;
            }

            void FillRect(int rx, int ry, int rw, int rh, Color c)
            {
                int x1 = Math.Max(0, rx);
                int y1 = Math.Max(0, ry);
                int x2 = Math.Min(size, rx + rw);
                int y2 = Math.Min(size, ry + rh);
                for (int y = y1; y < y2; y++)
                {
                    int rowBase = y * stride;
                    for (int x = x1; x < x2; x++)
                    {
                        int off = rowBase + x * 4;
                        buf[off] = c.B;
                        buf[off + 1] = c.G;
                        buf[off + 2] = c.R;
                        buf[off + 3] = 255;
                    }
                }
            }

            // 1. Background plate
            FillRect(0, 0, size, size, tb.Bg);

            // 2. Digit geometry & bottom memory bar
            int roundedCpu = (int)Math.Clamp(Math.Round(cpu), 0, 100);
            bool saturated100 = roundedCpu >= 100;
            int displayVal = Math.Clamp(roundedCpu, 0, 99);
            int d1 = displayVal / 10;
            int d0 = displayVal % 10;

            Color digitCol = saturated100 || cpu >= 85 ? tb.Crit : tb.Text;

            int dw, dh, gap, dy, memH, memY;
            int memW = DigitMemoryWidth(size);
            int memPad = (size - memW) / 2;
            if (size <= 17)
            {
                dw = 4; dh = 7; gap = 2; dy = 3; memH = 2; memY = 12;
            }
            else if (size <= 22)
            {
                dw = 5; dh = 9; gap = 2; dy = 3; memH = 2; memY = 15;
            }
            else if (size <= 26)
            {
                dw = 6; dh = 11; gap = 2; dy = 4; memH = 3; memY = 18;
            }
            else if (size <= 30)
            {
                dw = 7; dh = 13; gap = 2; dy = 4; memH = 3; memY = 21;
            }
            else if (size <= 34)
            {
                dw = 8; dh = 15; gap = 2; dy = 4; memH = 4; memY = 24;
            }
            else
            {
                dw = Math.Max(4, size / 4);
                dh = Math.Max(7, (int)Math.Round(size * 0.47));
                gap = Math.Max(2, size / 16);
                dy = Math.Max(4, size / 8);
                memH = Math.Max(2, size / 8);
                memY = size - memPad - memH - 1;
            }

            int totalDigitsW = dw * 2 + gap;
            int dx1 = (size - totalDigitsW) / 2;
            int dx0 = dx1 + dw + gap;

            if (cpu == MissingLoad)
            {
                int dashH = Math.Max(2, dh / 5);
                FillRect((size - dw * 2) / 2, dy + (dh - dashH) / 2, dw * 2, dashH, tb.Text);
            }
            else
            {
                DrawBitmapDigit(PutPixel, FillRect, dx1, dy, dw, dh, d1, digitCol);
                DrawBitmapDigit(PutPixel, FillRect, dx0, dy, dw, dh, d0, digitCol);
            }

            // Bottom memory bar
            FillRect(memPad, memY, memW, memH, tb.Track);
            if (mem is double used)
                FillRect(memPad, memY, FilledPixels(memW, used), memH, used >= 85 ? tb.Warn : tb.Mem);

            // 3. Outer 1px border + non-occluding top health strip
            bool isCrit = saturated100 || health == "crit";
            bool isWarn = !isCrit && health == "warn";
            Color borderCol = isCrit ? tb.Crit : (isWarn ? tb.Warn : tb.Border);

            FillRect(0, 0, size, 1, borderCol);
            FillRect(0, size - 1, size, 1, borderCol);
            FillRect(0, 0, 1, size, borderCol);
            FillRect(size - 1, 0, 1, size, borderCol);
            if (isWarn)
                FillRect(1, 0, size - 2, 2, borderCol);
            else if (isCrit)
                FillRect(1, 0, size - 2, size <= 20 ? 2 : 3, borderCol);

            Marshal.Copy(buf, 0, data.Scan0, buf.Length);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    // 7-segment bitmask order: bit0=top(a), bit1=topRight(b), bit2=botRight(c), bit3=bot(d), bit4=botLeft(e), bit5=topLeft(f), bit6=mid(g)
    private static readonly byte[] DigitSegMasks =
    {
        0b0111111, // 0
        0b0000110, // 1
        0b1011011, // 2
        0b1001111, // 3
        0b1100110, // 4
        0b1101101, // 5
        0b1111101, // 6
        0b0000111, // 7
        0b1111111, // 8
        0b1101111  // 9
    };

    private static void DrawBitmapDigit(
        Action<int, int, Color> putPixel,
        Action<int, int, int, int, Color> fillRect,
        int x,
        int y,
        int w,
        int h,
        int digit,
        Color col)
    {
        int mask = DigitSegMasks[Math.Clamp(digit, 0, 9)];
        int t = w >= 6 ? 2 : 1; // Segment stroke thickness (1px for 4x7/5x9, 2px for 6x11/7x13/8x15)
        int midY = (h - t) / 2;
        int upperH = midY + t;
        int lowerH = h - midY;

        if ((mask & 0b0000001) != 0) fillRect(x, y, w, t, col);                       // Top a
        if ((mask & 0b0000010) != 0) fillRect(x + w - t, y, t, upperH, col);          // Top-Right b
        if ((mask & 0b0000100) != 0) fillRect(x + w - t, y + midY, t, lowerH, col);   // Bot-Right c
        if ((mask & 0b0001000) != 0) fillRect(x, y + h - t, w, t, col);               // Bottom d
        if ((mask & 0b0010000) != 0) fillRect(x, y + midY, t, lowerH, col);           // Bot-Left e
        if ((mask & 0b0100000) != 0) fillRect(x, y, t, upperH, col);                  // Top-Left f
        if ((mask & 0b1000000) != 0) fillRect(x, y + midY, w, t, col);                // Middle g

        // Subtle pixel corner nudge on '1' or rounded feel is skipped for razor-sharp pixel alignment,
        // except ensuring segment intersections remain opaque without overdraw artifacts.
        _ = putPixel;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _currentIcon?.Dispose();
        _currentIcon = null;

        if (_currentHicon != IntPtr.Zero)
        {
            User32Api.DestroyIcon(_currentHicon);
            _currentHicon = IntPtr.Zero;
        }

        _scratchBmp?.Dispose();
        _scratchBmp = null;
    }
}
