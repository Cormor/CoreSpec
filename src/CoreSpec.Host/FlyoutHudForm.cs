using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

/// <summary>
/// Pure native WinForms GDI+ L1 tray flyout HUD (0 WebView2, 0 GPU).
/// Enforces WS_EX_NOACTIVATE + SW_SHOWNOACTIVATE + WM_MOUSEACTIVATE => MA_NOACTIVATE
/// so it NEVER steals active desktop focus. Uses SetWinEventHook(EVENT_SYSTEM_FOREGROUND)
/// as primary cross-UIPI dismiss + minimal zero-alloc WH_MOUSE_LL while visible & unpinned.
/// </summary>
public sealed class FlyoutHudForm : Form
{
    private const int WM_APP_DISMISS = NativeConstants.WM_APP + 0x41;

    private NativeThemePalette _palette;
    private FullCapturedFrame? _frame;
    private IReadOnlyList<ProcessEntry> _top5 = Array.Empty<ProcessEntry>();
    private string _sortBy = "cpu";
    private bool _pinned;
    private long _lastHiddenTick;

    // Interactive hitboxes recomputed cleanly during layout/paint
    private readonly Dictionary<string, RectangleF> _tileRects = new(StringComparer.Ordinal);
    private readonly List<(RectangleF Rect, uint Pid, long CreateTime)> _locateRects = new(5);
    private RectangleF _pinRect;
    private RectangleF _closeRect;
    private RectangleF _openConsoleRect;
    private string? _hoverKey;

    // Dismiss hooks (only installed while visible and NOT pinned)
    private IntPtr _winEventHook;
    private IntPtr _mouseHook;
    private User32Api.WinEventDelegate? _winEventDelegate;
    private User32Api.LowLevelMouseProc? _mouseProcDelegate;
    private RECT _cachedScreenRect;
    private IntPtr _cachedHwnd;
    private bool _offscreenVerifyMode;

    public event Action? OpenMainConsoleRequested;
    public event Action<uint, long>? LocateProcessRequested;
    public event Action<string>? SortChanged;
    public event Action<bool>? VisibilityStateChanged;

    public bool IsPinned => _pinned;
    public string ActiveSort => _sortBy;
    public long LastHiddenTick => _lastHiddenTick;

    public FlyoutHudForm(NativeThemePalette palette)
    {
        _palette = palette;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

        ApplyDpiScaledSize();

        MouseMove += OnHudMouseMove;
        MouseLeave += (_, _) => { _hoverKey = null; Invalidate(); };
        MouseDown += OnHudMouseDown;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeConstants.WS_EX_NOACTIVATE | NativeConstants.WS_EX_TOOLWINDOW | NativeConstants.WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeConstants.WM_MOUSEACTIVATE)
        {
            // Never steal focus from user's active window or background graphics app
            m.Result = (IntPtr)NativeConstants.MA_NOACTIVATE;
            return;
        }
        if (m.Msg == WM_APP_DISMISS)
        {
            if (!_pinned && Visible && !_offscreenVerifyMode)
            {
                HideHud();
            }
            return;
        }
        base.WndProc(ref m);
    }

    public void UpdateTheme(NativeThemePalette palette)
    {
        _palette = palette;
        if (Visible) Invalidate();
    }

    public void UpdateTelemetry(FullCapturedFrame frame, IReadOnlyList<ProcessEntry> top5)
    {
        _frame = frame;
        _top5 = top5;
        if (Visible) Invalidate();
    }

    public void ShowNearTray(Point? anchor = null)
    {
        _offscreenVerifyMode = false;
        ApplyDpiScaledSize();

        Point pt = anchor ?? Cursor.Position;
        Rectangle work = Screen.FromPoint(pt).WorkingArea;

        int margin = ScaleInt(10);
        int x = Math.Clamp(pt.X - Width / 2, work.Left + margin, Math.Max(work.Left + margin, work.Right - Width - margin));
        int y;

        // Place near bottom taskbar if cursor in lower half, otherwise near top edge
        if (pt.Y >= work.Top + work.Height / 2)
            y = Math.Max(work.Top + margin, work.Bottom - Height - margin);
        else
            y = Math.Min(work.Bottom - Height - margin, work.Top + margin);

        Location = new Point(x, y);
        EnsureHandleCreated();
        User32Api.ShowWindow(Handle, NativeConstants.SW_SHOWNOACTIVATE);
        UpdateCachedBounds();
        if (!_pinned) InstallDismissHooks();
        VisibilityStateChanged?.Invoke(true);
        Invalidate();
    }

    public void ShowAtOffscreenForVerification(Point offscreenOrigin)
    {
        _offscreenVerifyMode = true;
        UninstallDismissHooks();
        ApplyDpiScaledSize();
        Location = offscreenOrigin;
        EnsureHandleCreated();
        User32Api.ShowWindow(Handle, NativeConstants.SW_SHOWNOACTIVATE);
        Invalidate();
        Update();
    }

    public Bitmap CaptureToBitmap()
    {
        // Pure GDI+ custom-drawn window: render directly via the exact same DrawHud() pipeline as OnPaint.
        // Avoids DWM offscreen black-surface behavior when verifying outside physical monitors.
        var bmp = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            DrawHud(g, Width, Height);
        }
        return bmp;
    }

    public void HideHud()
    {
        UninstallDismissHooks();
        _lastHiddenTick = Environment.TickCount64;
        if (Visible)
        {
            Hide();
            VisibilityStateChanged?.Invoke(false);
        }
    }

    public void RepositionOnDisplayChange()
    {
        if (!Visible || _offscreenVerifyMode) return;
        Rectangle work = Screen.FromControl(this).WorkingArea;
        int margin = ScaleInt(10);
        int x = Math.Clamp(Left, work.Left + margin, Math.Max(work.Left + margin, work.Right - Width - margin));
        int y = Math.Clamp(Top, work.Top + margin, Math.Max(work.Top + margin, work.Bottom - Height - margin));
        Location = new Point(x, y);
        UpdateCachedBounds();
    }

    private void EnsureHandleCreated()
    {
        if (!IsHandleCreated) CreateHandle();
        _cachedHwnd = Handle;
    }

    private void UpdateCachedBounds()
    {
        if (IsHandleCreated && User32Api.GetWindowRect(Handle, out var rect))
        {
            _cachedScreenRect = rect;
        }
        else
        {
            _cachedScreenRect = new RECT { Left = Left, Top = Top, Right = Left + Width, Bottom = Top + Height };
        }
    }

    private void InstallDismissHooks()
    {
        if (_offscreenVerifyMode || _pinned) return;
        EnsureHandleCreated();
        UpdateCachedBounds();

        if (_winEventHook == IntPtr.Zero)
        {
            _winEventDelegate = OnForegroundChanged;
            _winEventHook = User32Api.SetWinEventHook(
                NativeConstants.EVENT_SYSTEM_FOREGROUND,
                NativeConstants.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _winEventDelegate,
                0,
                0,
                NativeConstants.WINEVENT_OUTOFCONTEXT | NativeConstants.WINEVENT_SKIPOWNPROCESS);
        }

        if (_mouseHook == IntPtr.Zero)
        {
            _mouseProcDelegate = OnLowLevelMouse;
            _mouseHook = User32Api.SetWindowsHookExW(NativeConstants.WH_MOUSE_LL, _mouseProcDelegate, IntPtr.Zero, 0);
        }
    }

    private void UninstallDismissHooks()
    {
        if (_winEventHook != IntPtr.Zero)
        {
            User32Api.UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            User32Api.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }

    private void OnForegroundChanged(IntPtr hHook, uint eventType, IntPtr hwnd, int idObj, int idChild, uint tid, uint time)
    {
        if (!_pinned && _cachedHwnd != IntPtr.Zero && hwnd != _cachedHwnd)
        {
            User32Api.PostMessageW(_cachedHwnd, (uint)WM_APP_DISMISS, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private unsafe IntPtr OnLowLevelMouse(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // Zero managed allocations inside WH_MOUSE_LL callback; strictly compare bounds and PostMessage asynchronously
        if (nCode >= 0 && !_pinned && _cachedHwnd != IntPtr.Zero)
        {
            int msg = unchecked((int)wParam.ToInt64());
            if (msg == NativeConstants.WM_LBUTTONDOWN ||
                msg == NativeConstants.WM_RBUTTONDOWN ||
                msg == NativeConstants.WM_MBUTTONDOWN)
            {
                var info = (MSLLHOOKSTRUCT*)lParam;
                int px = info->pt.X;
                int py = info->pt.Y;
                var r = _cachedScreenRect;
                if (px < r.Left || px > r.Right || py < r.Top || py > r.Bottom)
                {
                    User32Api.PostMessageW(_cachedHwnd, (uint)WM_APP_DISMISS, IntPtr.Zero, IntPtr.Zero);
                }
            }
        }
        return User32Api.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void ApplyDpiScaledSize()
    {
        int w = ScaleInt(412);
        int h = ScaleInt(566);
        if (Width != w || Height != h) Size = new Size(w, h);
    }

    private float DpiScale => Math.Max(1.0f, DeviceDpi / 96f);
    private int ScaleInt(int px) => (int)Math.Round(px * DpiScale);
    private float S(float px) => px * DpiScale;

    private void OnHudMouseMove(object? sender, MouseEventArgs e)
    {
        string? hit = HitTest(e.Location);
        if (hit != _hoverKey)
        {
            _hoverKey = hit;
            Cursor = hit != null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    private void OnHudMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        PointF pt = e.Location;

        if (_closeRect.Contains(pt))
        {
            HideHud();
            return;
        }
        if (_pinRect.Contains(pt))
        {
            _pinned = !_pinned;
            if (_pinned) UninstallDismissHooks();
            else if (Visible) InstallDismissHooks();
            Invalidate();
            return;
        }
        if (_openConsoleRect.Contains(pt))
        {
            if (!_pinned) HideHud();
            OpenMainConsoleRequested?.Invoke();
            return;
        }
        foreach (var kv in _tileRects)
        {
            if (kv.Value.Contains(pt))
            {
                _sortBy = kv.Key;
                SortChanged?.Invoke(_sortBy);
                Invalidate();
                return;
            }
        }
        foreach (var item in _locateRects)
        {
            if (item.Rect.Contains(pt))
            {
                if (!_pinned) HideHud();
                LocateProcessRequested?.Invoke(item.Pid, item.CreateTime);
                return;
            }
        }
    }

    private string? HitTest(Point pt)
    {
        if (_closeRect.Contains(pt)) return "close";
        if (_pinRect.Contains(pt)) return "pin";
        if (_openConsoleRect.Contains(pt)) return "open_console";
        foreach (var kv in _tileRects)
            if (kv.Value.Contains(pt)) return "tile:" + kv.Key;
        for (int i = 0; i < _locateRects.Count; i++)
            if (_locateRects[i].Rect.Contains(pt)) return "locate:" + i;
        return null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        DrawHud(e.Graphics, Width, Height);
    }

    private void DrawHud(Graphics g, int w, int h)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        var pal = _palette;
        float pad = S(14);

        // Background canvas + precision border + top optical accent line
        using (var bg = new SolidBrush(pal.Canvas))
            g.FillRectangle(bg, 0, 0, w, h);
        using (var border = new Pen(pal.Border, S(1.2f)))
            g.DrawRectangle(border, S(0.6f), S(0.6f), w - S(1.2f), h - S(1.2f));
        using (var topGlow = new LinearGradientBrush(new RectangleF(0, 0, w, S(3)), pal.Accent, pal.Chart2, 0f))
            g.FillRectangle(topGlow, 0, 0, w, S(2.5f));

        using var fTitle = new Font("Microsoft YaHei UI", S(10.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var fSub = new Font("Microsoft YaHei UI", S(9f), FontStyle.Regular, GraphicsUnit.Pixel);
        using var fSmall = new Font("Microsoft YaHei UI", S(8.5f), FontStyle.Regular, GraphicsUnit.Pixel);
        using var fMonoLg = new Font("Consolas", S(14.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var fMonoSm = new Font("Consolas", S(9.5f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var fMonoXs = new Font("Consolas", S(8.5f), FontStyle.Regular, GraphicsUnit.Pixel);

        using var bText = new SolidBrush(pal.Text);
        using var bMuted = new SolidBrush(pal.TextMuted);
        using var bAccent = new SolidBrush(pal.Accent);
        using var bWarning = new SolidBrush(pal.Warning);
        using var bSurface = new SolidBrush(pal.Surface);
        using var bRaised = new SolidBrush(pal.SurfaceRaised);
        using var pBorder = new Pen(Color.FromArgb(140, pal.Border), S(1f));
        using var pAccent = new Pen(pal.Accent, S(1.5f));

        float y = S(12);

        // 1. Header Bar
        DrawMiniHexLogo(g, pad, y + S(2), S(18), pal);
        g.DrawString("核鉴 · CoreSpec", fTitle, bText, pad + S(24), y + S(3));

        // Health badge pill
        string health = _frame?.HealthLevel ?? "healthy";
        Color healthColor = health == "crit" ? pal.Danger : (health == "warn" ? pal.Warning : pal.Success);
        string healthLabel = health == "crit" ? "● 负载危急" : (health == "warn" ? "▲ 压力偏高" : "◆ 运行平稳");
        var badgeRect = new RectangleF(pad + S(132), y + S(2), S(86), S(20));
        FillRoundRect(g, badgeRect, S(10), Color.FromArgb(40, healthColor), healthColor, S(1));
        DrawCenteredText(g, healthLabel, fSmall, healthColor, badgeRect);

        // Pin & Close buttons
        float btnSz = S(24);
        _closeRect = new RectangleF(w - pad - btnSz, y, btnSz, btnSz);
        _pinRect = new RectangleF(_closeRect.Left - S(6) - S(52), y, S(52), btnSz);

        FillRoundRect(g, _pinRect, S(6),
            _pinned ? pal.AccentFill : (_hoverKey == "pin" ? pal.SurfaceRaised : pal.Surface),
            _pinned ? pal.Accent : pal.Border, S(1));
        DrawCenteredText(g, _pinned ? "已置顶" : "置顶", fSmall, _pinned ? pal.OnAccentFill : pal.TextMuted, _pinRect);

        FillRoundRect(g, _closeRect, S(6), _hoverKey == "close" ? pal.SurfaceRaised : pal.Surface, pal.Border, S(1));
        DrawCenteredText(g, "×", fTitle, pal.TextMuted, _closeRect);

        y += S(34);

        // 2. 2x2 Interactive Metric Tiles (Click to switch Top-5 sort)
        _tileRects.Clear();
        float gap = S(8);
        float tileW = (w - pad * 2 - gap) / 2f;
        float tileH = S(68);

        var cpu = _frame?.Cpu;
        var mem = _frame?.Memory;
        var disk = _frame?.Disk;
        var net = _frame?.Network;

        DrawMetricTile(g, "cpu", new RectangleF(pad, y, tileW, tileH),
            "CPU 算力",
            cpu != null ? $"{cpu.TimePct:0.0}%" : "--",
            cpu != null ? $"{cpu.EquivCores:0.0}/{cpu.LogicalCores}核 · 效用 {cpu.UtilityPct:0}%" : "采样中...",
            pal.Chart1, fSmall, fMonoLg, fMonoXs, pal);

        DrawMetricTile(g, "mem", new RectangleF(pad + tileW + gap, y, tileW, tileH),
            mem != null && mem.InversionCount > 0 ? $"内存 · {mem.InversionCount}倒挂" : "物理 / 提交内存",
            mem != null ? $"{mem.PhysicalUsedPct:0.0}%" : "--",
            mem != null ? $"物 {mem.PhysicalUsedGb:F1}G · 提 {mem.CommitChargeGb:F1}G" : "采样中...",
            mem != null && mem.InversionCount > 0 ? pal.Warning : pal.Chart2, fSmall, fMonoLg, fMonoXs, pal);

        y += tileH + gap;

        DrawMetricTile(g, "disk", new RectangleF(pad, y, tileW, tileH),
            "磁盘吞吐",
            disk != null ? $"{disk.TotalReadMbSec + disk.TotalWriteMbSec:F1} MB/s" : "--",
            disk != null ? $"读 {disk.TotalReadMbSec:F1} · 写 {disk.TotalWriteMbSec:F1} · {disk.MaxLatencyMs:F1}ms" : "采样中...",
            pal.Chart3, fSmall, fMonoLg, fMonoXs, pal);

        DrawMetricTile(g, "net", new RectangleF(pad + tileW + gap, y, tileW, tileH),
            "网络物理 / 环回",
            net != null ? $"{net.PhysicalDownMbps + net.PhysicalUpMbps:F1} Mbps" : "--",
            net != null ? $"↓{net.PhysicalDownMbps:F1} ↑{net.PhysicalUpMbps:F1} · 环回 {net.LoopbackDownMbps + net.LoopbackUpMbps:F1}M" : "采样中...",
            pal.Chart4, fSmall, fMonoLg, fMonoXs, pal);

        y += tileH + S(12);

        // 3. All-Core Micro Thermal Matrix
        float coreBoxH = S(68);
        var coreBox = new RectangleF(pad, y, w - pad * 2, coreBoxH);
        FillRoundRect(g, coreBox, S(8), pal.Surface, Color.FromArgb(120, pal.Border), S(1));

        string coreTitle = cpu != null && cpu.IsHeterogeneous
            ? $"全核微阵 ({cpu.PCoreCount}P + {cpu.ECoreCount}E · {cpu.CurrentFreqGhz:0.00} GHz)"
            : $"全核微阵 ({cpu?.LogicalCores ?? Environment.ProcessorCount} 核)";
        g.DrawString(coreTitle, fSmall, bMuted, coreBox.Left + S(10), coreBox.Top + S(6));
        if (cpu != null)
        {
            string dpcLabel = $"用户 {cpu.UserPct:0}% · 内核 {cpu.KernelPurePct:0}% · DPC {cpu.DpcPct:F1}%";
            var sz = g.MeasureString(dpcLabel, fMonoXs);
            g.DrawString(dpcLabel, fMonoXs, bMuted, coreBox.Right - S(10) - sz.Width, coreBox.Top + S(7));
        }

        if (cpu != null && cpu.Cores.Count > 0)
        {
            int n = cpu.Cores.Count;
            int rows = n > 12 ? 2 : 1;
            int cols = (int)Math.Ceiling(n / (double)rows);
            float gx = coreBox.Left + S(10);
            float gy = coreBox.Top + S(24);
            float gw = coreBox.Width - S(20);
            float gh = coreBoxH - S(32);
            float cg = S(3);
            float cw = (gw - cg * (cols - 1)) / cols;
            float ch = (gh - cg * (rows - 1)) / rows;

            for (int i = 0; i < n; i++)
            {
                var c = cpu.Cores[i];
                int r = i / cols;
                int col = i % cols;
                var cell = new RectangleF(gx + col * (cw + cg), gy + r * (ch + cg), cw, ch);

                Color fillCol = c.TotalPct >= 80 ? pal.Danger
                    : c.TotalPct >= 45 ? pal.Warning
                    : c.Cluster == "P" ? LerpColor(pal.DataTrack, pal.Chart1, (float)Math.Clamp(c.TotalPct / 80.0 + 0.18, 0.18, 1.0))
                    : LerpColor(pal.DataTrack, pal.Chart2, (float)Math.Clamp(c.TotalPct / 80.0 + 0.15, 0.15, 1.0));

                FillRoundRect(g, cell, S(3), fillCol, Color.FromArgb(80, pal.Border), S(0.6f));
                DrawCenteredText(g, c.Label, fMonoXs, c.TotalPct >= 50 ? pal.OnAccent : pal.Text, cell);
            }
        }

        y += coreBoxH + S(10);

        // 4. Physical vs Commit Dual-Track Ledger Bar
        float memBoxH = S(58);
        var memBox = new RectangleF(pad, y, w - pad * 2, memBoxH);
        FillRoundRect(g, memBox, S(8), pal.Surface, Color.FromArgb(120, pal.Border), S(1));

        if (mem != null)
        {
            DrawProgressTrack(g, memBox.Left + S(10), memBox.Top + S(9), memBox.Width - S(20),
                $"物理常驻 {mem.PhysicalUsedGb:F1} / {mem.PhysicalTotalGb:F1} GB ({mem.PhysicalUsedPct:0}%)",
                mem.PhysicalUsedPct / 100.0, mem.PhysicalUsedPct >= 85 ? pal.Danger : pal.Chart2, fMonoXs, pal);

            DrawProgressTrack(g, memBox.Left + S(10), memBox.Top + S(33), memBox.Width - S(20),
                $"虚拟提交 {mem.CommitChargeGb:F1} / {mem.CommitLimitGb:F1} GB ({mem.CommitPct:0}%)",
                mem.CommitPct / 100.0, mem.CommitPct >= 80 ? pal.Warning : pal.Chart1, fMonoXs, pal);
        }

        y += memBoxH + S(10);

        // 5. Top 5 Culprits (Read-only "定位 →" button — no dangerous 1-click suspend in flyout)
        string sortTitle = _sortBy switch
        {
            "mem" => "Top 5 物理内存大户",
            "disk" => "Top 5 磁盘 IO 大户",
            "net" => "Top 5 活跃连接大户",
            _ => "Top 5 CPU 核心占用"
        };
        g.DrawString(sortTitle, fSmall, bAccent, pad, y);
        g.DrawString("点卡片切换排序 · 仅提供安全只读定位", fSmall, bMuted, w - pad - g.MeasureString("点卡片切换排序 · 仅提供安全只读定位", fSmall).Width, y);
        y += S(18);

        _locateRects.Clear();
        float rowH = S(30);
        for (int i = 0; i < 5; i++)
        {
            var rowRect = new RectangleF(pad, y + i * (rowH + S(4)), w - pad * 2, rowH);
            FillRoundRect(g, rowRect, S(6), pal.Surface, Color.FromArgb(90, pal.Border), S(0.8f));

            if (i < _top5.Count)
            {
                var p = _top5[i];
                Color riskDot = p.RiskLevel == "L3" ? pal.Danger : (p.RiskLevel == "L2" ? pal.Warning : pal.Success);
                using (var dotB = new SolidBrush(riskDot))
                    g.FillEllipse(dotB, rowRect.Left + S(9), rowRect.Top + rowH / 2 - S(3.5f), S(7), S(7));

                string nameText = p.Name.Length > 20 ? p.Name[..19] + "…" : p.Name;
                g.DrawString(nameText, fSub, bText, rowRect.Left + S(22), rowRect.Top + S(7));

                string metricText = _sortBy switch
                {
                    "mem" => $"物 {p.PrivateWsMb:0}M · 提 {p.CommitMb:0}M",
                    "disk" => $"{p.IoReadMbSec + p.IoWriteMbSec:F1} MB/s",
                    "net" => $"{p.ActiveConnections} 连接 ({p.PrimaryNetDomain})",
                    _ => $"{p.EquivCores:F2}核 · {p.CpuPct:F1}%"
                };

                var btnRect = new RectangleF(rowRect.Right - S(56), rowRect.Top + S(4), S(50), rowH - S(8));
                _locateRects.Add((btnRect, p.Pid, p.CreateTime));
                bool hovered = _hoverKey == "locate:" + i;
                FillRoundRect(g, btnRect, S(5), hovered ? pal.AccentFill : pal.SurfaceRaised, hovered ? pal.Accent : pal.Border, S(0.9f));
                DrawCenteredText(g, "定位→", fSmall, hovered ? pal.OnAccentFill : pal.Text, btnRect);

                var mSz = g.MeasureString(metricText, fMonoXs);
                g.DrawString(metricText, fMonoXs, p.IsCommitInversion ? bWarning : bMuted,
                    btnRect.Left - S(8) - mSz.Width, rowRect.Top + S(9));
            }
        }

        // 6. Footer: Self-overhead guard + Open Full Console CTA
        float footY = h - S(42);
        using (var div = new Pen(Color.FromArgb(110, pal.Border), S(1)))
            g.DrawLine(div, pad, footY - S(6), w - pad, footY - S(6));

        string selfText = _frame != null
            ? $"自耗 CPU {_frame.Self.SelfCpuPct:0.00}% · 物理 {_frame.Self.HostPrivateWsMb:0.0}MB · WV2:{_frame.Self.WebViewProcessCount}"
            : "自耗监测中...";
        g.DrawString(selfText, fMonoXs, bMuted, pad, footY + S(9));

        _openConsoleRect = new RectangleF(w - pad - S(136), footY + S(2), S(136), S(28));
        bool ctaHover = _hoverKey == "open_console";
        FillRoundRect(g, _openConsoleRect, S(6), ctaHover ? pal.Accent : pal.AccentFill, pal.Accent, S(1));
        DrawCenteredText(g, "展开完整主控台 →", fSub, pal.OnAccentFill, _openConsoleRect);
    }

    private void DrawMetricTile(
        Graphics g,
        string id,
        RectangleF rect,
        string title,
        string primary,
        string sub,
        Color accent,
        Font fSmall,
        Font fVal,
        Font fSub,
        NativeThemePalette pal)
    {
        _tileRects[id] = rect;
        bool active = _sortBy == id;
        bool hovered = _hoverKey == "tile:" + id;

        Color bg = active ? pal.SurfaceRaised : (hovered ? Color.FromArgb(220, pal.SurfaceRaised) : pal.Surface);
        Color bd = active ? accent : Color.FromArgb(120, pal.Border);
        FillRoundRect(g, rect, S(8), bg, bd, active ? S(1.6f) : S(1f));

        // Left vertical accent bar
        using (var bar = new SolidBrush(accent))
            g.FillRectangle(bar, rect.Left + S(1), rect.Top + S(10), S(3), rect.Height - S(20));

        using var bMuted = new SolidBrush(pal.TextMuted);
        using var bText = new SolidBrush(pal.Text);
        g.DrawString(title, fSmall, bMuted, rect.Left + S(11), rect.Top + S(7));
        g.DrawString(primary, fVal, bText, rect.Left + S(10), rect.Top + S(23));
        g.DrawString(sub, fSub, bMuted, rect.Left + S(10), rect.Top + S(46));
    }

    private void DrawProgressTrack(Graphics g, float x, float y, float w, string label, double ratio, Color fill, Font f, NativeThemePalette pal)
    {
        using var bMuted = new SolidBrush(pal.TextMuted);
        g.DrawString(label, f, bMuted, x, y);
        var track = new RectangleF(x, y + S(13), w, S(6));
        FillRoundRect(g, track, S(3), pal.DataTrack, Color.Transparent, 0);
        float fw = (float)(w * Math.Clamp(ratio, 0.02, 1.0));
        FillRoundRect(g, new RectangleF(x, y + S(13), fw, S(6)), S(3), fill, Color.Transparent, 0);
    }

    private static void DrawMiniHexLogo(Graphics g, float x, float y, float size, NativeThemePalette pal)
    {
        float cx = x + size / 2f;
        float cy = y + size / 2f;
        float r = size * 0.48f;
        var pts = new PointF[6];
        for (int i = 0; i < 6; i++)
        {
            double ang = (Math.PI / 3.0) * i - Math.PI / 2.0;
            pts[i] = new PointF(cx + (float)(r * Math.Cos(ang)), cy + (float)(r * Math.Sin(ang)));
        }
        using var b = new SolidBrush(pal.SurfaceRaised);
        using var p = new Pen(pal.Accent, 1.6f);
        g.FillPolygon(b, pts);
        g.DrawPolygon(p, pts);
        using var dot = new SolidBrush(pal.Accent);
        g.FillEllipse(dot, cx - size * 0.14f, cy - size * 0.14f, size * 0.28f, size * 0.28f);
    }

    private static void FillRoundRect(Graphics g, RectangleF r, float radius, Color fill, Color border, float borderW)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        using var path = new GraphicsPath();
        if (d <= 0.5f)
        {
            path.AddRectangle(r);
        }
        else
        {
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
        }
        if (fill.A > 0)
        {
            using var b = new SolidBrush(fill);
            g.FillPath(b, path);
        }
        if (border.A > 0 && borderW > 0)
        {
            using var p = new Pen(border, borderW);
            g.DrawPath(p, path);
        }
    }

    private static void DrawCenteredText(Graphics g, string text, Font font, Color color, RectangleF rect)
    {
        using var b = new SolidBrush(color);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, b, rect, sf);
    }

    private static Color LerpColor(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            255,
            (int)(a.R + (b.R - a.R) * t),
            (int)(a.G + (b.G - a.G) * t),
            (int)(a.B + (b.B - a.B) * t));
    }

    protected override void Dispose(bool disposing)
    {
        UninstallDismissHooks();
        base.Dispose(disposing);
    }
}
