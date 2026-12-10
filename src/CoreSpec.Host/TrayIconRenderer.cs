using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

/// <summary>
/// High-DPI GDI+ system tray micro-icon renderer supporting 4 live styles (bars, rings, matrix, digits),
/// color-vision shape badges, strict DestroyIcon(prevHicon) lifecycle, and <=127-char safe tooltips.
/// </summary>
public sealed class TrayIconRenderer : IDisposable
{
    private IntPtr _currentHicon;
    private Icon? _currentIcon;
    private bool _disposed;

    public Icon Render(FullCapturedFrame? frame, string style, NativeThemePalette palette)
    {
        uint dpi = 96;
        try { dpi = Math.Max(96, User32Api.GetDpiForSystem()); } catch { }
        int size = dpi >= 168 ? 32 : (dpi >= 120 ? 24 : 16);

        using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            double cpu = frame?.Cpu.TimePct ?? 0;
            double mem = frame?.Memory.PhysicalUsedPct ?? 0;
            double disk = frame != null ? Math.Min(100.0, (frame.Disk.TotalReadMbSec + frame.Disk.TotalWriteMbSec) / 5.0) : 0;
            double net = frame != null ? Math.Min(100.0, (frame.Network.PhysicalDownMbps + frame.Network.PhysicalUpMbps) / 2.0) : 0;
            string health = frame?.HealthLevel ?? "healthy";

            // Subtle dark instrument pill plate so icon reads clearly on both light and dark taskbars
            using (var bgBrush = new SolidBrush(Color.FromArgb(235, 14, 23, 26)))
            using (var borderPen = new Pen(Color.FromArgb(190, palette.Accent), Math.Max(1f, size / 16f)))
            using (var path = CreateRoundedRect(new RectangleF(0.5f, 0.5f, size - 1.5f, size - 1.5f), size * 0.22f))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
            }

            switch (style)
            {
                case "rings":
                    DrawRings(g, size, cpu, mem, palette);
                    break;
                case "matrix":
                    DrawMatrix(g, size, frame, palette);
                    break;
                case "digits":
                    DrawDigits(g, size, cpu, mem, palette);
                    break;
                default:
                    DrawBars(g, size, cpu, mem, disk, net, palette);
                    break;
            }

            // Color-vision shape badge at top-right: healthy=none, warn=triangle, crit=dot
            DrawHealthShapeBadge(g, size, health, palette);
        }

        IntPtr newHicon = bmp.GetHicon();
        Icon newIcon = Icon.FromHandle(newHicon);

        // Swap and immediately destroy previous native HICON to guarantee 0 GDI handle leak
        IntPtr prevHicon = _currentHicon;
        Icon? prevIcon = _currentIcon;
        _currentHicon = newHicon;
        _currentIcon = newIcon;

        prevIcon?.Dispose();
        if (prevHicon != IntPtr.Zero)
        {
            User32Api.DestroyIcon(prevHicon);
        }

        return newIcon;
    }

    public static string BuildSafeTooltip(FullCapturedFrame? frame, bool isElevated = false)
    {
        string title = isElevated ? "核鉴 CoreSpec（管理员）" : "核鉴 CoreSpec";
        if (frame == null)
        {
            string init = $"{title} · 正在初始化采样...";
            return init.Length <= 127 ? init : init[..127];
        }

        string s = $"{title}\n" +
                   $"CPU {frame.Cpu.TimePct:0}% ({frame.Cpu.EquivCores:0.0}核) | 物理 {frame.Memory.PhysicalUsedPct:0}%\n" +
                   $"提交 {frame.Memory.CommitChargeGb:0.0}/{frame.Memory.CommitLimitGb:0.0}G | 盘 {frame.Disk.TotalReadMbSec + frame.Disk.TotalWriteMbSec:0}M/s\n" +
                   $"网 {frame.Network.PhysicalDownMbps + frame.Network.PhysicalUpMbps:0.0}Mbps";

        // Strict <= 127-char guard required by WinForms NotifyIcon.Text
        return s.Length <= 127 ? s : s[..127];
    }

    private static void DrawBars(Graphics g, int size, double cpu, double mem, double disk, double net, NativeThemePalette pal)
    {
        float pad = size * 0.16f;
        float innerW = size - pad * 2;
        float innerH = size - pad * 2;
        float gap = Math.Max(1f, size * 0.06f);
        float barW = (innerW - gap * 3) / 4f;
        double[] vals = { cpu, mem, disk, net };
        Color[] cols = { pal.Chart1, pal.Chart2, pal.Chart3, pal.Chart4 };

        using var trackBrush = new SolidBrush(Color.FromArgb(65, 255, 255, 255));
        for (int i = 0; i < 4; i++)
        {
            float x = pad + i * (barW + gap);
            g.FillRectangle(trackBrush, x, pad, barW, innerH);
            float h = Math.Max(size >= 24 ? 2f : 1.2f, (float)(innerH * Math.Clamp(vals[i] / 100.0, 0.08, 1.0)));
            using var b = new SolidBrush(vals[i] >= 85 ? pal.Danger : cols[i]);
            g.FillRectangle(b, x, pad + innerH - h, barW, h);
        }
    }

    private static void DrawRings(Graphics g, int size, double cpu, double mem, NativeThemePalette pal)
    {
        float penW = Math.Max(1.6f, size * 0.12f);
        var outer = new RectangleF(size * 0.16f, size * 0.16f, size * 0.68f, size * 0.68f);
        var inner = new RectangleF(size * 0.33f, size * 0.33f, size * 0.34f, size * 0.34f);

        using var trackPen = new Pen(Color.FromArgb(60, 255, 255, 255), penW);
        using var cpuPen = new Pen(cpu >= 85 ? pal.Danger : pal.Chart1, penW) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var memPen = new Pen(mem >= 85 ? pal.Warning : pal.Chart2, Math.Max(1.4f, penW * 0.85f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };

        g.DrawArc(trackPen, outer, 0, 360);
        g.DrawArc(cpuPen, outer, -90, (float)Math.Clamp(cpu * 3.6, 12, 360));
        g.DrawArc(trackPen, inner, 0, 360);
        g.DrawArc(memPen, inner, -90, (float)Math.Clamp(mem * 3.6, 12, 360));
    }

    private static void DrawMatrix(Graphics g, int size, FullCapturedFrame? frame, NativeThemePalette pal)
    {
        int cols = 4;
        int rows = 4;
        float pad = size * 0.16f;
        float gap = Math.Max(0.8f, size * 0.05f);
        float cellW = (size - pad * 2 - gap * (cols - 1)) / cols;
        float cellH = (size - pad * 2 - gap * (rows - 1)) / rows;
        var cores = frame?.Cpu.Cores;

        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                int idx = r * cols + c;
                double load = 0;
                if (cores != null && cores.Count > 0)
                {
                    int mapped = (int)Math.Floor(idx * (cores.Count / 16.0));
                    load = cores[Math.Clamp(mapped, 0, cores.Count - 1)].TotalPct;
                }
                Color col = load >= 80 ? pal.Danger
                    : load >= 45 ? pal.Warning
                    : load >= 12 ? pal.Chart1
                    : Color.FromArgb(65, 160, 200, 200);
                using var b = new SolidBrush(col);
                g.FillRectangle(b, pad + c * (cellW + gap), pad + r * (cellH + gap), cellW, cellH);
            }
        }
    }

    private static void DrawDigits(Graphics g, int size, double cpu, double mem, NativeThemePalette pal)
    {
        int pct = (int)Math.Clamp(Math.Round(cpu), 0, 99);
        string text = pct.ToString("00");
        float fontSize = size >= 32 ? 12.5f : (size >= 24 ? 9.2f : 6.4f);
        using var font = new Font("Consolas", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(cpu >= 85 ? pal.Danger : Color.FromArgb(242, 248, 248));
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, new RectangleF(0, 0, size, size * 0.80f), fmt);

        // Bottom thin memory bar
        float pad = size * 0.16f;
        float barH = Math.Max(1.8f, size * 0.11f);
        float y = size - pad - barH;
        float w = size - pad * 2;
        using var track = new SolidBrush(Color.FromArgb(65, 255, 255, 255));
        using var fill = new SolidBrush(mem >= 85 ? pal.Warning : pal.Chart2);
        g.FillRectangle(track, pad, y, w, barH);
        g.FillRectangle(fill, pad, y, (float)(w * Math.Clamp(mem / 100.0, 0.05, 1.0)), barH);
    }

    private static void DrawHealthShapeBadge(Graphics g, int size, string health, NativeThemePalette pal)
    {
        if (health == "healthy") return;
        float r = Math.Max(3.2f, size * 0.22f);
        float x = size - r - 1.2f;
        float y = 1.2f;

        if (health == "warn")
        {
            // High-contrast warning triangle
            var pts = new[]
            {
                new PointF(x + r * 0.5f, y),
                new PointF(x + r, y + r),
                new PointF(x, y + r)
            };
            using var b = new SolidBrush(pal.Warning);
            using var p = new Pen(Color.FromArgb(220, 14, 20, 22), 1f);
            g.FillPolygon(b, pts);
            g.DrawPolygon(p, pts);
        }
        else if (health == "crit")
        {
            // High-contrast critical circle dot
            using var b = new SolidBrush(pal.Danger);
            using var p = new Pen(Color.FromArgb(230, 14, 20, 22), 1f);
            g.FillEllipse(b, x, y, r, r);
            g.DrawEllipse(p, x, y, r, r);
        }
    }

    private static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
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
    }
}
