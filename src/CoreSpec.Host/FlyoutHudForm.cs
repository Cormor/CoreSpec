using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

public enum TaskbarEdge
{
    Bottom,
    Top,
    Left,
    Right
}

/// <summary>
/// Pure-math declarative layout specification for L1 FlyoutHudForm.
/// Guarantees zero overlap between Top-N rows and the bottom-anchored Footer across all DPI scales,
/// multi-monitor configurations, and taskbar orientations.
/// </summary>
public readonly record struct FlyoutLayoutSpec(
    int EffectiveDpi,
    double DpiScale,
    double FitScale,
    float RenderScale,
    bool IsCompact,
    int TopCount,
    int LogicalWidth,
    int LogicalHeight,
    int MarginPx,
    TaskbarEdge DetectedTaskbarEdge,
    Rectangle Bounds,
    float HeaderY,
    float HeaderH,
    float TileRow1Y,
    float TileRow2Y,
    float TileH,
    float CoreBoxY,
    float CoreBoxH,
    float MemBoxY,
    float MemBoxH,
    float ListHeaderY,
    float ListHeaderH,
    float ListStartY,
    float RowH,
    float RowGap,
    float LastRowBottomY,
    float FooterDividerY,
    float FooterButtonY,
    float FooterButtonH)
{
    public const int StandardLogicalWidth = 424;
    public const int StandardLogicalHeight = 550;
    public const int CompactLogicalHeight = 456;
    public const int LogicalMargin = 8;
    public const int FooterHeightFromBottom = 47;

    public float LogicalClearancePx => FooterDividerY - LastRowBottomY;

    public RectangleF HeaderHealthBadgeRect() => new(12f + 64f, HeaderY + 2f, 88f, 22f);

    public RectangleF HeaderElevationPillRect(bool isElevated) =>
        new(170f, HeaderY + 2f, isElevated ? 66f : 56f, 22f);

    public RectangleF HeaderPausedBadgeRect() =>
        new(242f, HeaderY + 2f, 76f, 22f);

    public RectangleF HeaderPinButtonRect() =>
        new(LogicalWidth - 12f - 24f - 6f - 56f, HeaderY + 1f, 56f, 24f);

    public RectangleF HeaderCloseButtonRect() =>
        new(LogicalWidth - 12f - 24f, HeaderY + 1f, 24f, 24f);

    public RectangleF ListNetUnlockPillRect() =>
        new(306f, ListHeaderY - 1f, 106f, IsCompact ? 17f : 18f);

    public RectangleF FirstListRowRect() =>
        new(12f, ListStartY, LogicalWidth - 24f, RowH);

    public static FlyoutLayoutSpec Compute(
        int monitorDpi,
        Rectangle workArea,
        Rectangle monitorBounds,
        Point anchorScreenPt)
    {
        return ComputeCore(monitorDpi, workArea, monitorBounds, anchorScreenPt, customOrigin: null);
    }

    public static FlyoutLayoutSpec ComputeWithCustomOrigin(
        int monitorDpi,
        Rectangle workArea,
        Rectangle monitorBounds,
        Point customOrigin)
    {
        return ComputeCore(monitorDpi, workArea, monitorBounds, anchorScreenPt: customOrigin, customOrigin: customOrigin);
    }

    private static FlyoutLayoutSpec ComputeCore(
        int monitorDpi,
        Rectangle workArea,
        Rectangle monitorBounds,
        Point anchorScreenPt,
        Point? customOrigin)
    {
        int dpi = Math.Max(96, monitorDpi);
        double dpiScale = dpi / 96.0;
        int marginPx = (int)Math.Round(LogicalMargin * dpiScale);

        double availW = Math.Max(1.0, workArea.Width - 2 * marginPx);
        double availH = Math.Max(1.0, workArea.Height - 2 * marginPx);
        double availLogicalH = availH / dpiScale;

        bool isCompact = availLogicalH < StandardLogicalHeight;
        int topCount = isCompact ? 3 : 5;
        int logicalW = StandardLogicalWidth;
        int logicalH = isCompact ? CompactLogicalHeight : StandardLogicalHeight;

        double fitScale = Math.Min(1.0, Math.Min(availW / (logicalW * dpiScale), availH / (logicalH * dpiScale)));
        fitScale = Math.Clamp(fitScale, 0.35, 1.0);
        float renderScale = (float)(dpiScale * fitScale);

        int physW = Math.Min(workArea.Width, Math.Max(1, (int)Math.Round(logicalW * renderScale)));
        int physH = Math.Min(workArea.Height, Math.Max(1, (int)Math.Round(logicalH * renderScale)));

        TaskbarEdge edge = DetectTaskbarEdge(workArea, monitorBounds, anchorScreenPt);

        int x;
        int y;
        if (customOrigin.HasValue)
        {
            int cMinX = workArea.Left;
            int cMaxX = Math.Max(cMinX, workArea.Right - physW);
            int cMinY = workArea.Top;
            int cMaxY = Math.Max(cMinY, workArea.Bottom - physH);
            x = Math.Clamp(customOrigin.Value.X, cMinX, cMaxX);
            y = Math.Clamp(customOrigin.Value.Y, cMinY, cMaxY);
        }
        else
        {
            int effMarginX = physW + 2 * marginPx <= workArea.Width ? marginPx : Math.Max(0, (workArea.Width - physW) / 2);
            int effMarginY = physH + 2 * marginPx <= workArea.Height ? marginPx : Math.Max(0, (workArea.Height - physH) / 2);

            int minX = workArea.Left + effMarginX;
            int maxX = Math.Max(minX, workArea.Right - physW - effMarginX);
            int minY = workArea.Top + effMarginY;
            int maxY = Math.Max(minY, workArea.Bottom - physH - effMarginY);

            switch (edge)
            {
                case TaskbarEdge.Top:
                    x = Math.Clamp(anchorScreenPt.X - physW / 2, minX, maxX);
                    y = minY;
                    break;
                case TaskbarEdge.Left:
                    x = minX;
                    y = Math.Clamp(anchorScreenPt.Y - physH / 2, minY, maxY);
                    break;
                case TaskbarEdge.Right:
                    x = maxX;
                    y = Math.Clamp(anchorScreenPt.Y - physH / 2, minY, maxY);
                    break;
                default: // Bottom
                    x = Math.Clamp(anchorScreenPt.X - physW / 2, minX, maxX);
                    y = maxY;
                    break;
            }
        }

        // Declarative logical segment table (§4.1)
        float headerY = 10f;
        float headerH = 26f;
        float tileRow1Y;
        float tileRow2Y;
        float tileH;
        float coreBoxY;
        float coreBoxH;
        float memBoxY;
        float memBoxH;
        float listHeaderY;
        float listHeaderH = 17f;
        float listStartY;
        float rowH;
        float rowGap = 3f;

        if (!isCompact)
        {
            // Standard (Top 5, H_0 = 550): lastRowBottom = 489, footerDividerY = 503 (+14px clearance)
            tileH = 58f;
            tileRow1Y = headerY + headerH + 8f;       // 44
            tileRow2Y = tileRow1Y + tileH + 6f;       // 108
            coreBoxY = tileRow2Y + tileH + 8f;        // 174
            coreBoxH = 70f;
            memBoxY = coreBoxY + coreBoxH + 6f;       // 250
            memBoxH = 48f;
            listHeaderY = memBoxY + memBoxH + 8f;     // 306
            listStartY = listHeaderY + listHeaderH + 4f; // 327
            rowH = 30f;
        }
        else
        {
            // Compact (Top 3, H_c = 456): lastRowBottom = 397, footerDividerY = 409 (+12px clearance)
            tileH = 54f;
            tileRow1Y = headerY + headerH + 6f;       // 42
            tileRow2Y = tileRow1Y + tileH + 6f;       // 102
            coreBoxY = tileRow2Y + tileH + 6f;        // 162
            coreBoxH = 66f;
            memBoxY = coreBoxY + coreBoxH + 6f;       // 234
            memBoxH = 44f;
            listHeaderY = memBoxY + memBoxH + 6f;     // 284
            listStartY = listHeaderY + listHeaderH + 3f; // 304
            rowH = 29f;
        }

        float lastRowBottomY = listStartY + topCount * rowH + Math.Max(0, topCount - 1) * rowGap;
        float footerDividerY = logicalH - FooterHeightFromBottom; // 503 (std) / 409 (compact)
        float footerButtonY = footerDividerY + 8f;
        float footerButtonH = 28f;

        return new FlyoutLayoutSpec(
            EffectiveDpi: dpi,
            DpiScale: dpiScale,
            FitScale: fitScale,
            RenderScale: renderScale,
            IsCompact: isCompact,
            TopCount: topCount,
            LogicalWidth: logicalW,
            LogicalHeight: logicalH,
            MarginPx: marginPx,
            DetectedTaskbarEdge: edge,
            Bounds: new Rectangle(x, y, physW, physH),
            HeaderY: headerY,
            HeaderH: headerH,
            TileRow1Y: tileRow1Y,
            TileRow2Y: tileRow2Y,
            TileH: tileH,
            CoreBoxY: coreBoxY,
            CoreBoxH: coreBoxH,
            MemBoxY: memBoxY,
            MemBoxH: memBoxH,
            ListHeaderY: listHeaderY,
            ListHeaderH: listHeaderH,
            ListStartY: listStartY,
            RowH: rowH,
            RowGap: rowGap,
            LastRowBottomY: lastRowBottomY,
            FooterDividerY: footerDividerY,
            FooterButtonY: footerButtonY,
            FooterButtonH: footerButtonH);
    }

    public static TaskbarEdge DetectTaskbarEdge(Rectangle workArea, Rectangle monitorBounds, Point anchorScreenPt)
    {
        int diffBottom = Math.Max(0, monitorBounds.Bottom - workArea.Bottom);
        int diffTop = Math.Max(0, workArea.Top - monitorBounds.Top);
        int diffLeft = Math.Max(0, workArea.Left - monitorBounds.Left);
        int diffRight = Math.Max(0, monitorBounds.Right - workArea.Right);

        int maxDiff = Math.Max(Math.Max(diffBottom, diffTop), Math.Max(diffLeft, diffRight));
        if (maxDiff > 0)
        {
            if (diffBottom == maxDiff) return TaskbarEdge.Bottom;
            if (diffTop == maxDiff) return TaskbarEdge.Top;
            if (diffLeft == maxDiff) return TaskbarEdge.Left;
            return TaskbarEdge.Right;
        }

        // Auto-hide taskbar: choose monitor edge closest to the anchor point
        int distBottom = Math.Abs(monitorBounds.Bottom - anchorScreenPt.Y);
        int distTop = Math.Abs(anchorScreenPt.Y - monitorBounds.Top);
        int distLeft = Math.Abs(anchorScreenPt.X - monitorBounds.Left);
        int distRight = Math.Abs(monitorBounds.Right - anchorScreenPt.X);

        int minDist = Math.Min(Math.Min(distBottom, distTop), Math.Min(distLeft, distRight));
        if (distBottom == minDist) return TaskbarEdge.Bottom;
        if (distTop == minDist) return TaskbarEdge.Top;
        if (distLeft == minDist) return TaskbarEdge.Left;
        return TaskbarEdge.Right;
    }
}

/// <summary>
/// Pure native WinForms GDI+ L1 tray flyout HUD (0 WebView2, 0 GPU).
/// Enforces WS_EX_NOACTIVATE + SW_SHOWNOACTIVATE + WM_MOUSEACTIVATE => MA_NOACTIVATE
/// so it NEVER steals active desktop focus. Uses SetWinEventHook(EVENT_SYSTEM_FOREGROUND)
/// as primary cross-UIPI dismiss + minimal zero-alloc WH_MOUSE_LL while visible & unpinned.
/// </summary>
public sealed class FlyoutHudForm : Form
{
    private const int WM_APP_DISMISS = NativeConstants.WM_APP + 0x41;
    private const long RepaintThrottleMs = 250;
    internal const long ForegroundDismissGraceMs = 400;
    internal const long MouseDismissGraceMs = 80;
    private const int DragThresholdPx = 3;

    private NativeThemePalette _palette;
    private readonly bool _isElevated;
    private FullCapturedFrame? _frame;
    private IReadOnlyList<ProcessEntry> _top5 = Array.Empty<ProcessEntry>();
    private string _sortBy = "cpu";
    private string _netRateUnit = "bytes";
    private bool _pinned;
    private bool _isPaused;
    private long _lastHiddenTick;
    private long _lastShownTick;
    private int _showGeneration;
    private long _lastPaintTickMs;
    private System.Windows.Forms.Timer? _trailingRepaintTimer;
    internal int RepaintRequestCountForTest { get; private set; }
    internal Func<long> TickProvider { get; set; } = () => Environment.TickCount64;
    internal Func<Point, (Rectangle WorkArea, Rectangle MonitorBounds, int Dpi)>? MonitorGeometryProviderForTest { get; set; }
    internal int CurrentShowGenerationForTest => _showGeneration;

    // Single source of truth for per-monitor DPI & layout
    private int _effectiveDpi = 96;
    private Point _lastAnchorPt;
    private Point? _customLocation;
    private FlyoutLayoutSpec _layout;

    // Focus-free client drag state
    private bool _isDragging;
    private bool _dragMoved;
    private Point _dragStartScreenPt;
    private Point _dragStartOrigin;
    private int _dragOffsetX;
    private int _dragOffsetY;
    private double _dragGrabRatioX;
    private double _dragGrabRatioY;
    private System.Windows.Forms.Timer? _dragTrackTimer;

    // Interactive hitboxes recomputed cleanly during layout/paint
    private readonly Dictionary<string, RectangleF> _tileRects = new(StringComparer.Ordinal);
    private readonly List<(RectangleF Rect, uint Pid, long CreateTime)> _locateRects = new(5);
    private RectangleF _pinRect;
    private RectangleF _closeRect;
    private RectangleF _openConsoleRect;
    private RectangleF _headerElevateRect;
    private RectangleF _netUnlockRect;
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
    public event Action<bool>? PinnedChanged;
    public event Action<bool>? VisibilityStateChanged;
    public event Action<Point, bool, string>? ElevateFromFlyoutRequested;
    public event Action<Point?>? PositionChanged;

    public bool IsPinned => _pinned;
    public bool IsPaused => _isPaused;
    public string ActiveSort => _sortBy;
    public long LastHiddenTick => _lastHiddenTick;
    public Point LastAnchorPoint => _lastAnchorPt;
    public Point? SavedCustomLocation => _customLocation;
    public FlyoutLayoutSpec CurrentLayout => _layout;

    public FlyoutHudForm(NativeThemePalette palette, bool isElevated = false)
    {
        _palette = palette;
        _isElevated = isElevated;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

        _effectiveDpi = Math.Max(96, DeviceDpi);
        var primary = Screen.PrimaryScreen;
        var wa = primary?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        var mb = primary?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        _lastAnchorPt = new Point(wa.Right - 80, wa.Bottom);
        _layout = FlyoutLayoutSpec.Compute(_effectiveDpi, wa, mb, _lastAnchorPt);
        Size = _layout.Bounds.Size;

        MouseMove += OnHudMouseMove;
        MouseLeave += (_, _) =>
        {
            if (_isDragging) return;
            _hoverKey = null;
            Cursor = Cursors.Default;
            RequestImmediateRepaint();
        };
        MouseDown += OnHudMouseDown;
        MouseUp += OnHudMouseUp;
        MouseCaptureChanged += OnHudMouseCaptureChanged;
        MouseDoubleClick += OnHudMouseDoubleClick;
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
            m.Result = (IntPtr)NativeConstants.MA_NOACTIVATE;
            return;
        }
        if (m.Msg == NativeConstants.WM_DPICHANGED)
        {
            if (_isDragging)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            int newDpi = (int)(m.WParam.ToInt64() & 0xFFFF);
            if (newDpi >= 96)
            {
                _effectiveDpi = newDpi;
                if (!_offscreenVerifyMode)
                {
                    if (_customLocation.HasValue)
                    {
                        var (wa, mb, _) = QueryMonitorGeometry(_customLocation.Value);
                        _layout = FlyoutLayoutSpec.ComputeWithCustomOrigin(_effectiveDpi, wa, mb, _customLocation.Value);
                    }
                    else
                    {
                        var (wa, mb, _) = QueryMonitorGeometry(_lastAnchorPt);
                        _layout = FlyoutLayoutSpec.Compute(_effectiveDpi, wa, mb, _lastAnchorPt);
                    }
                    ApplyBoundsNoActivate(_layout.Bounds);
                    UpdateCachedBounds();
                    RequestImmediateRepaint();
                }
            }
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_APP_DISMISS)
        {
            if (m.WParam.ToInt64() == _showGeneration && !_isDragging && !_pinned && Visible && !_offscreenVerifyMode)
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
        if (Visible) RequestImmediateRepaint();
    }

    public void SetNetRateUnit(string unit)
    {
        _netRateUnit = string.Equals(unit, "bits", StringComparison.OrdinalIgnoreCase) ? "bits" : "bytes";
        if (Visible) RequestImmediateRepaint();
    }

    public void SetPaused(bool paused)
    {
        if (_isPaused == paused) return;
        _isPaused = paused;
        if (Visible) RequestImmediateRepaint();
    }

    public void SetPinned(bool pinned)
    {
        if (_pinned == pinned) return;
        _pinned = pinned;
        if (_pinned) UninstallDismissHooks();
        else if (Visible && !_offscreenVerifyMode) InstallDismissHooks();
        if (Visible) RequestImmediateRepaint();
    }

    public void SetSortBy(string? sortBy)
    {
        string norm = (sortBy ?? "cpu").Trim().ToLowerInvariant();
        if (norm is not ("cpu" or "mem" or "commit" or "disk" or "net")) norm = "cpu";
        _sortBy = norm;
        if (Visible) RequestImmediateRepaint();
    }

    public void SetSavedLocation(int? x, int? y)
    {
        if (x.HasValue && y.HasValue &&
            x.Value > -30_000 && x.Value < 30_000 &&
            y.Value > -30_000 && y.Value < 30_000)
        {
            _customLocation = new Point(x.Value, y.Value);
        }
        else
        {
            _customLocation = null;
        }
    }

    public void UpdateTelemetry(FullCapturedFrame frame, IReadOnlyList<ProcessEntry> top5)
    {
        _frame = frame;
        _top5 = top5;
        if (!Visible) return;

        long now = Environment.TickCount64;
        long elapsed = now - _lastPaintTickMs;
        if (_lastPaintTickMs == 0 || elapsed >= RepaintThrottleMs)
        {
            RequestImmediateRepaint();
        }
        else
        {
            int delayMs = (int)Math.Clamp(RepaintThrottleMs - elapsed, 16, RepaintThrottleMs);
            ScheduleTrailingRepaint(delayMs);
        }
    }

    private void RequestImmediateRepaint()
    {
        if (IsDisposed) return;
        StopTrailingRepaintTimer();
        _lastPaintTickMs = Environment.TickCount64;
        if (Visible)
        {
            RepaintRequestCountForTest++;
            Invalidate();
        }
    }

    private void ScheduleTrailingRepaint(int delayMs)
    {
        if (IsDisposed || !Visible || InvokeRequired) return;
        if (_trailingRepaintTimer == null)
        {
            _trailingRepaintTimer = new System.Windows.Forms.Timer();
            _trailingRepaintTimer.Tick += (_, _) =>
            {
                _trailingRepaintTimer?.Stop();
                if (!IsDisposed && Visible)
                {
                    RequestImmediateRepaint();
                }
            };
        }
        _trailingRepaintTimer.Stop();
        _trailingRepaintTimer.Interval = Math.Max(16, delayMs);
        _trailingRepaintTimer.Start();
    }

    private void StopTrailingRepaintTimer()
    {
        _trailingRepaintTimer?.Stop();
    }

    public void ShowNearTray(Point? anchor = null)
    {
        _offscreenVerifyMode = false;
        CancelDragState();
        Point pt = anchor ?? Cursor.Position;
        _lastAnchorPt = pt;
        _showGeneration++;
        _lastShownTick = TickProvider();

        if (_customLocation.HasValue)
        {
            var (workArea, monitorBounds, monitorDpi) = QueryMonitorGeometry(_customLocation.Value);
            _effectiveDpi = monitorDpi;
            _layout = FlyoutLayoutSpec.ComputeWithCustomOrigin(_effectiveDpi, workArea, monitorBounds, _customLocation.Value);
        }
        else
        {
            var (workArea, monitorBounds, monitorDpi) = QueryMonitorGeometry(pt);
            _effectiveDpi = monitorDpi;
            _layout = FlyoutLayoutSpec.Compute(_effectiveDpi, workArea, monitorBounds, pt);
        }

        EnsureHandleCreated();
        User32Api.SetWindowPos(
            Handle,
            NativeConstants.HWND_TOPMOST,
            _layout.Bounds.X,
            _layout.Bounds.Y,
            _layout.Bounds.Width,
            _layout.Bounds.Height,
            NativeConstants.SWP_NOACTIVATE);
        User32Api.ShowWindow(Handle, NativeConstants.SW_SHOWNOACTIVATE);
        // Re-assert HWND_TOPMOST after ShowWindow so HUD stays above recently clicked topmost Shell_TrayWnd
        User32Api.SetWindowPos(
            Handle,
            NativeConstants.HWND_TOPMOST,
            0,
            0,
            0,
            0,
            NativeConstants.SWP_NOMOVE | NativeConstants.SWP_NOSIZE | NativeConstants.SWP_NOACTIVATE);
        UpdateCachedBounds();
        if (!_pinned) InstallDismissHooks();
        VisibilityStateChanged?.Invoke(true);
        RequestImmediateRepaint();
    }

    public void ShowAtOffscreenForVerification(Point offscreenOrigin)
    {
        _offscreenVerifyMode = true;
        UninstallDismissHooks();

        var primary = Screen.PrimaryScreen;
        var wa = primary?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        var mb = primary?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        int dpi = Math.Max(96, (int)User32Api.GetDpiForSystem());
        _effectiveDpi = dpi;
        _layout = FlyoutLayoutSpec.Compute(_effectiveDpi, wa, mb, new Point(wa.Right - 40, wa.Bottom));

        EnsureHandleCreated();
        User32Api.SetWindowPos(
            Handle,
            IntPtr.Zero,
            offscreenOrigin.X,
            offscreenOrigin.Y,
            _layout.Bounds.Width,
            _layout.Bounds.Height,
            NativeConstants.SWP_NOACTIVATE | NativeConstants.SWP_NOZORDER);
        User32Api.ShowWindow(Handle, NativeConstants.SW_SHOWNOACTIVATE);
        RequestImmediateRepaint();
        Update();
    }

    public Bitmap CaptureToBitmap()
    {
        int w = Math.Max(1, _layout.Bounds.Width);
        int h = Math.Max(1, _layout.Bounds.Height);
        var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            DrawHud(g, w, h);
        }
        return bmp;
    }

    public void HideHud()
    {
        CancelDragState();
        StopTrailingRepaintTimer();
        UninstallDismissHooks();
        _lastHiddenTick = TickProvider();
        if (Visible)
        {
            Hide();
            VisibilityStateChanged?.Invoke(false);
        }
    }

    public void RepositionOnDisplayChange()
    {
        if (!Visible || _offscreenVerifyMode || _isDragging) return;
        if (_customLocation.HasValue)
        {
            var (wa, mb, dpi) = QueryMonitorGeometry(_customLocation.Value);
            _effectiveDpi = dpi;
            _layout = FlyoutLayoutSpec.ComputeWithCustomOrigin(_effectiveDpi, wa, mb, _customLocation.Value);
            _customLocation = _layout.Bounds.Location;
        }
        else
        {
            var (wa, mb, dpi) = QueryMonitorGeometry(_lastAnchorPt);
            _effectiveDpi = dpi;
            _layout = FlyoutLayoutSpec.Compute(_effectiveDpi, wa, mb, _lastAnchorPt);
        }
        ApplyBoundsNoActivate(_layout.Bounds);
        UpdateCachedBounds();
        RequestImmediateRepaint();
    }

    private void ApplyBoundsNoActivate(Rectangle bounds)
    {
        if (IsHandleCreated)
        {
            User32Api.SetWindowPos(
                Handle,
                NativeConstants.HWND_TOPMOST,
                bounds.X,
                bounds.Y,
                bounds.Width,
                bounds.Height,
                NativeConstants.SWP_NOACTIVATE);
        }
        else
        {
            Bounds = bounds;
        }
    }

    private (Rectangle WorkArea, Rectangle MonitorBounds, int Dpi) QueryMonitorGeometry(Point pt)
    {
        if (MonitorGeometryProviderForTest != null)
        {
            return MonitorGeometryProviderForTest(pt);
        }
        try
        {
            IntPtr hMon = User32Api.MonitorFromPoint(new POINT { X = pt.X, Y = pt.Y }, NativeConstants.MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero)
            {
                var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                if (User32Api.GetMonitorInfoW(hMon, ref mi))
                {
                    var wa = Rectangle.FromLTRB(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
                    var mb = Rectangle.FromLTRB(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
                    int dpi = Math.Max(96, DeviceDpi);
                    if (ShcoreApi.GetDpiForMonitor(hMon, NativeConstants.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX >= 96)
                    {
                        dpi = (int)dpiX;
                    }
                    return (wa, mb, dpi);
                }
            }
        }
        catch
        {
        }

        var scr = Screen.FromPoint(pt);
        return (scr.WorkingArea, scr.Bounds, Math.Max(96, DeviceDpi));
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

    internal bool ShouldDismissOnForegroundEvent(IntPtr hwnd)
    {
        if (_pinned || _isDragging || _cachedHwnd == IntPtr.Zero || hwnd == _cachedHwnd)
            return false;
        if (TickProvider() - _lastShownTick < ForegroundDismissGraceMs)
            return false;
        return true;
    }

    internal bool ShouldDismissOnOutsideMouse(int px, int py)
    {
        if (_pinned || _isDragging || _cachedHwnd == IntPtr.Zero)
            return false;
        if (TickProvider() - _lastShownTick < MouseDismissGraceMs)
            return false;
        var r = _cachedScreenRect;
        return px < r.Left || px > r.Right || py < r.Top || py > r.Bottom;
    }

    private void OnForegroundChanged(IntPtr hHook, uint eventType, IntPtr hwnd, int idObj, int idChild, uint tid, uint time)
    {
        if (ShouldDismissOnForegroundEvent(hwnd))
        {
            User32Api.PostMessageW(_cachedHwnd, (uint)WM_APP_DISMISS, (IntPtr)_showGeneration, IntPtr.Zero);
        }
    }

    private unsafe IntPtr OnLowLevelMouse(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_pinned && !_isDragging && _cachedHwnd != IntPtr.Zero)
        {
            int msg = unchecked((int)wParam.ToInt64());
            if (msg == NativeConstants.WM_LBUTTONDOWN ||
                msg == NativeConstants.WM_RBUTTONDOWN ||
                msg == NativeConstants.WM_MBUTTONDOWN)
            {
                var info = (MSLLHOOKSTRUCT*)lParam;
                if (ShouldDismissOnOutsideMouse(info->pt.X, info->pt.Y))
                {
                    User32Api.PostMessageW(_cachedHwnd, (uint)WM_APP_DISMISS, (IntPtr)_showGeneration, IntPtr.Zero);
                }
            }
        }
        return User32Api.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private float S(float logicalPx) => logicalPx * _layout.RenderScale;

    private bool IsHeaderDragZone(Point clientPt) => clientPt.Y >= 0 && clientPt.Y < S(_layout.TileRow1Y);

    private static bool IsPrimaryMouseButtonDown()
    {
        bool swapped = User32Api.GetSystemMetrics(NativeConstants.SM_SWAPBUTTON) != 0;
        int vKey = swapped ? NativeConstants.VK_RBUTTON : NativeConstants.VK_LBUTTON;
        return (User32Api.GetAsyncKeyState(vKey) & 0x8000) != 0;
    }

    private void StopDragTrackTimer()
    {
        _dragTrackTimer?.Stop();
    }

    private void StartDragTrackTimer()
    {
        if (IsDisposed || InvokeRequired) return;
        if (_dragTrackTimer == null)
        {
            _dragTrackTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _dragTrackTimer.Tick += (_, _) =>
            {
                if (IsDisposed || !_isDragging)
                {
                    StopDragTrackTimer();
                    return;
                }
                if (!IsPrimaryMouseButtonDown())
                {
                    FinishDrag(commitPosition: true);
                    return;
                }
                ContinueDrag(Cursor.Position);
            };
        }
        _dragTrackTimer.Stop();
        _dragTrackTimer.Start();
    }

    private void CancelDragState()
    {
        StopDragTrackTimer();
        _isDragging = false;
        _dragMoved = false;
        if (IsHandleCreated && Capture)
        {
            Capture = false;
        }
    }

    private void BeginDrag(Point screenPt, bool startTimer = true)
    {
        UpdateCachedBounds();
        _dragStartScreenPt = screenPt;
        _dragStartOrigin = new Point(_cachedScreenRect.Left, _cachedScreenRect.Top);
        int curW = Math.Max(1, _cachedScreenRect.Right - _cachedScreenRect.Left);
        int curH = Math.Max(1, _cachedScreenRect.Bottom - _cachedScreenRect.Top);
        _dragOffsetX = screenPt.X - _dragStartOrigin.X;
        _dragOffsetY = screenPt.Y - _dragStartOrigin.Y;
        _dragGrabRatioX = Math.Clamp(_dragOffsetX / (double)curW, 0.0, 1.0);
        _dragGrabRatioY = Math.Clamp(_dragOffsetY / (double)curH, 0.0, 1.0);
        _isDragging = true;
        _dragMoved = false;
        Cursor = Cursors.SizeAll;
        if (IsHandleCreated) Capture = true;
        if (startTimer) StartDragTrackTimer();
    }

    private void ContinueDrag(Point curScreenPt)
    {
        if (!_isDragging) return;
        int dx = curScreenPt.X - _dragStartScreenPt.X;
        int dy = curScreenPt.Y - _dragStartScreenPt.Y;
        if (!_dragMoved && Math.Abs(dx) < DragThresholdPx && Math.Abs(dy) < DragThresholdPx)
            return;
        _dragMoved = true;

        var (wa, mb, monDpi) = QueryMonitorGeometry(curScreenPt);
        bool dpiChanged = monDpi != _layout.EffectiveDpi;
        if (dpiChanged)
        {
            _effectiveDpi = monDpi;
            var resized = FlyoutLayoutSpec.ComputeWithCustomOrigin(_effectiveDpi, wa, mb, new Point(curScreenPt.X - _dragOffsetX, curScreenPt.Y - _dragOffsetY));
            _layout = resized;
            _dragOffsetX = (int)Math.Round(_dragGrabRatioX * resized.Bounds.Width);
            _dragOffsetY = (int)Math.Round(_dragGrabRatioY * resized.Bounds.Height);
        }

        int targetX = curScreenPt.X - _dragOffsetX;
        int targetY = curScreenPt.Y - _dragOffsetY;
        var nextBounds = new Rectangle(targetX, targetY, _layout.Bounds.Width, _layout.Bounds.Height);
        if (!dpiChanged && nextBounds == _layout.Bounds) return;
        _layout = _layout with { Bounds = nextBounds };
        ApplyBoundsNoActivate(nextBounds);
        UpdateCachedBounds();
        RequestImmediateRepaint();
    }

    private void FinishDrag(bool commitPosition)
    {
        if (!_isDragging) return;
        bool moved = _dragMoved;
        CancelDragState();

        if (!commitPosition || !moved)
        {
            Cursor = Cursors.Default;
            return;
        }

        UpdateCachedBounds();
        int curW = Math.Max(1, _cachedScreenRect.Right - _cachedScreenRect.Left);
        int curH = Math.Max(1, _cachedScreenRect.Bottom - _cachedScreenRect.Top);
        var centerPt = new Point(_cachedScreenRect.Left + curW / 2, _cachedScreenRect.Top + curH / 2);
        var (wa, mb, monDpi) = QueryMonitorGeometry(centerPt);
        _effectiveDpi = monDpi;
        _layout = FlyoutLayoutSpec.ComputeWithCustomOrigin(
            _effectiveDpi,
            wa,
            mb,
            new Point(_cachedScreenRect.Left, _cachedScreenRect.Top));
        ApplyBoundsNoActivate(_layout.Bounds);
        UpdateCachedBounds();
        _customLocation = _layout.Bounds.Location;
        PositionChanged?.Invoke(_customLocation);
        Cursor = Cursors.Default;
        RequestImmediateRepaint();
    }

    private void ResetCustomLocationToTray()
    {
        CancelDragState();
        _customLocation = null;
        var (wa, mb, monDpi) = QueryMonitorGeometry(_lastAnchorPt);
        _effectiveDpi = monDpi;
        _layout = FlyoutLayoutSpec.Compute(_effectiveDpi, wa, mb, _lastAnchorPt);
        ApplyBoundsNoActivate(_layout.Bounds);
        UpdateCachedBounds();
        PositionChanged?.Invoke(null);
        RequestImmediateRepaint();
    }

    internal void MarkShownForTest(Point? initialOrigin = null)
    {
        _offscreenVerifyMode = false;
        _showGeneration++;
        _lastShownTick = TickProvider();
        EnsureHandleCreated();
        if (initialOrigin.HasValue)
        {
            var (wa, mb, dpi) = QueryMonitorGeometry(initialOrigin.Value);
            _effectiveDpi = dpi;
            _layout = FlyoutLayoutSpec.ComputeWithCustomOrigin(dpi, wa, mb, initialOrigin.Value);
            ApplyBoundsNoActivate(_layout.Bounds);
        }
        UpdateCachedBounds();
    }

    internal void SimulateDragForTest(Point startScreenPt, Point moveScreenPt, bool commit = true)
    {
        BeginDrag(startScreenPt, startTimer: false);
        ContinueDrag(moveScreenPt);
        FinishDrag(commit);
    }

    internal void ResetCustomLocationForTest() => ResetCustomLocationToTray();

    private void OnHudMouseMove(object? sender, MouseEventArgs e)
    {
        if (_isDragging)
        {
            if (!IsPrimaryMouseButtonDown())
            {
                FinishDrag(commitPosition: true);
                return;
            }
            ContinueDrag(Cursor.Position);
            return;
        }

        string? hit = HitTest(e.Location);
        Cursor = hit != null
            ? Cursors.Hand
            : (IsHeaderDragZone(e.Location) ? Cursors.SizeAll : Cursors.Default);

        if (hit != _hoverKey)
        {
            _hoverKey = hit;
            RequestImmediateRepaint();
        }
    }

    private void OnHudMouseUp(object? sender, MouseEventArgs e)
    {
        if (_isDragging && e.Button == MouseButtons.Left)
        {
            FinishDrag(commitPosition: true);
        }
    }

    private void OnHudMouseCaptureChanged(object? sender, EventArgs e)
    {
        if (_isDragging)
        {
            FinishDrag(commitPosition: true);
        }
    }

    private void OnHudMouseDoubleClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (HitTest(e.Location) == null && IsHeaderDragZone(e.Location))
        {
            ResetCustomLocationToTray();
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
            bool nextPinned = !_pinned;
            SetPinned(nextPinned);
            PinnedChanged?.Invoke(nextPinned);
            return;
        }
        if (!_isElevated && _headerElevateRect.Contains(pt))
        {
            if (!_pinned) HideHud();
            ElevateFromFlyoutRequested?.Invoke(_lastAnchorPt, _pinned, _sortBy);
            return;
        }
        if (!_isElevated && _netUnlockRect.Contains(pt))
        {
            if (!_pinned) HideHud();
            ElevateFromFlyoutRequested?.Invoke(_lastAnchorPt, _pinned, "net");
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
                RequestImmediateRepaint();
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

        if (e.Clicks == 1)
        {
            BeginDrag(Cursor.Position);
        }
    }

    private string? HitTest(Point pt)
    {
        if (_closeRect.Contains(pt)) return "close";
        if (_pinRect.Contains(pt)) return "pin";
        if (!_isElevated && _headerElevateRect.Contains(pt)) return "elevate_header";
        if (!_isElevated && _netUnlockRect.Contains(pt)) return "elevate_net";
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

    /// <summary>
    /// Returns the 5 discrete precision meter bar colors for P-core or E-core loads
    /// (Tier 0: &lt;20% DataTrack, Tier 1: 20-44% baseHue 35%, Tier 2: 45-69% baseHue 65%, Tier 3: 70-84% Warning 85%, Tier 4: &gt;=85% Danger 100%).
    /// Pure palette hues only (zero alpha mixing) to guarantee &gt;= 3.0:1 graphic contrast on all 5 themes.
    /// </summary>
    public static Color[] GetCoreHeatTierColors(NativeThemePalette pal, bool isPCore)
    {
        Color baseHue = isPCore ? pal.VizCpuP : pal.VizCpuE;
        return new[]
        {
            pal.DataTrack,
            baseHue,
            baseHue,
            pal.Warning,
            pal.Danger
        };
    }

    public static (int Tier, Color BarColor, float WidthRatio) GetCoreCellBarSpec(NativeThemePalette pal, double totalPct, bool isPCore)
    {
        var tiers = GetCoreHeatTierColors(pal, isPCore);
        if (totalPct >= 85.0) return (4, tiers[4], 1.00f);
        if (totalPct >= 70.0) return (3, tiers[3], 0.85f);
        if (totalPct >= 45.0) return (2, tiers[2], 0.65f);
        if (totalPct >= 20.0) return (1, tiers[1], 0.35f);
        return (0, tiers[0], 0.0f);
    }

    private void DrawHud(Graphics g, int w, int h)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        var pal = _palette;
        var lay = _layout;
        float pad = S(12f);

        // Background canvas + solid border (strictly pal.Border, never alpha-mutated) + top optical line
        using (var bg = new SolidBrush(pal.Canvas))
            g.FillRectangle(bg, 0, 0, w, h);
        using (var border = new Pen(pal.Border, S(1f)))
            g.DrawRectangle(border, S(0.5f), S(0.5f), w - S(1f), h - S(1f));
        using (var topGlow = new LinearGradientBrush(new RectangleF(0, 0, w, S(3f)), pal.Accent, pal.VizCpuE, 0f))
            g.FillRectangle(topGlow, 0, 0, w, S(2.5f));

        // Clear pixel typography (§4.1: title 13px, body 12px, sub/mono 10.5px, KPI 18px)
        using var fTitle = new Font("Microsoft YaHei UI", S(13f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var fBody = new Font("Microsoft YaHei UI", S(12f), FontStyle.Regular, GraphicsUnit.Pixel);
        using var fSmall = new Font("Microsoft YaHei UI", S(10.5f), FontStyle.Regular, GraphicsUnit.Pixel);
        using var fKpi = new Font("Consolas", S(18f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var fMono = new Font("Consolas", S(10.5f), FontStyle.Regular, GraphicsUnit.Pixel);
        using var fMonoBold = new Font("Consolas", S(10.5f), FontStyle.Bold, GraphicsUnit.Pixel);

        using var bText = new SolidBrush(pal.Text);
        using var bMuted = new SolidBrush(pal.TextMuted);
        using var bAccent = new SolidBrush(pal.Accent);
        using var bWarning = new SolidBrush(pal.Warning);

        // 1. Header Bar
        float headerY = S(lay.HeaderY);
        float headerH = S(lay.HeaderH);
        DrawMiniHexLogo(g, pad, headerY + S(3f), S(20f), pal);
        DrawTextEllipsis(g, "核鉴", fTitle, bText, new RectangleF(pad + S(26f), headerY + S(2f), S(56f), headerH));

        // Opaque high-contrast health pill (§2.3.6)
        string health = _frame?.HealthLevel ?? "healthy";
        Color healthColor = health == "crit" ? pal.Danger : (health == "warn" ? pal.Warning : pal.Success);
        string healthLabel = health == "crit" ? "● 负载偏高" : (health == "warn" ? "▲ 压力上升" : "◆ 运行平稳");
        Color pillFill = pal.IsLight ? pal.Surface : pal.SurfaceRaised;
        var hbLog = lay.HeaderHealthBadgeRect();
        var badgeRect = new RectangleF(S(hbLog.X), S(hbLog.Y), S(hbLog.Width), S(hbLog.Height));
        FillRoundRect(g, badgeRect, S(11f), pillFill, healthColor, S(1f));
        DrawCenteredText(g, healthLabel, fSmall, healthColor, badgeRect);

        // Compact header elevation pill (§5.1.3: x=170, h=22px, "提权" 56px / "管理员" 66px)
        var elevLog = lay.HeaderElevationPillRect(_isElevated);
        var elevRect = new RectangleF(S(elevLog.X), S(elevLog.Y), S(elevLog.Width), S(elevLog.Height));
        if (_isElevated)
        {
            _headerElevateRect = RectangleF.Empty;
            FillRoundRect(g, elevRect, S(11f), pillFill, pal.Accent, S(1f));
            DrawCenteredText(g, "管理员", fSmall, pal.Accent, elevRect);
        }
        else
        {
            _headerElevateRect = elevRect;
            FillRoundRect(g, elevRect, S(11f), _hoverKey == "elevate_header" ? pal.ControlHover : pal.Surface, pal.Accent, S(1f));
            DrawCenteredText(g, "提权", fSmall, pal.Accent, elevRect);
        }

        if (_isPaused)
        {
            var pauseLog = lay.HeaderPausedBadgeRect();
            var pauseRect = new RectangleF(S(pauseLog.X), S(pauseLog.Y), S(pauseLog.Width), S(pauseLog.Height));
            FillRoundRect(g, pauseRect, S(11f), pillFill, pal.Warning, S(1f));
            DrawCenteredText(g, "❚❚ 已暂停", fSmall, pal.Warning, pauseRect);
        }

        // Pin & Close buttons
        var pinLog = lay.HeaderPinButtonRect();
        var closeLog = lay.HeaderCloseButtonRect();
        _closeRect = new RectangleF(S(closeLog.X), S(closeLog.Y), S(closeLog.Width), S(closeLog.Height));
        _pinRect = new RectangleF(S(pinLog.X), S(pinLog.Y), S(pinLog.Width), S(pinLog.Height));

        FillRoundRect(g, _pinRect, S(6f),
            _pinned ? pal.AccentFill : (_hoverKey == "pin" ? pal.ControlHover : pal.Surface),
            _pinned ? pal.Accent : pal.Border, S(1f));
        DrawCenteredText(g, _pinned ? "已置顶" : "置顶", fSmall, _pinned ? pal.OnAccentFill : pal.TextMuted, _pinRect);

        FillRoundRect(g, _closeRect, S(6f), _hoverKey == "close" ? pal.ControlHover : pal.Surface, pal.Border, S(1f));
        DrawCenteredText(g, "×", fTitle, pal.TextMuted, _closeRect);

        // 2. 2x2 Interactive Metric Tiles
        _tileRects.Clear();
        float gap = S(6f);
        float tileW = (w - pad * 2f - gap) / 2f;
        float tileH = S(lay.TileH);
        float r1Y = S(lay.TileRow1Y);
        float r2Y = S(lay.TileRow2Y);

        var cpu = _frame?.Cpu;
        var mem = _frame?.Memory;
        var disk = _frame?.Disk;
        var net = _frame?.Network;

        DrawMetricTile(g, "cpu", new RectangleF(pad, r1Y, tileW, tileH),
            "处理器",
            cpu != null ? $"{cpu.TimePct:0.0}%" : "--",
            cpu != null ? $"{cpu.EquivCores:0.0}/{cpu.LogicalCores} 核 · 效用 {cpu.UtilityPct:0}%" : "采样中...",
            pal.VizCpuP, fSmall, fKpi, fMono, pal);

        DrawMetricTile(g, "mem", new RectangleF(pad + tileW + gap, r1Y, tileW, tileH),
            mem != null && mem.InversionCount > 0 ? $"内存 · {mem.InversionCount}项高提交" : "内存",
            mem != null ? $"{mem.PhysicalUsedPct:0.0}%" : "--",
            mem != null ? $"物理 {mem.PhysicalUsedGb:F1}G · 提交 {mem.CommitChargeGb:F1}G" : "采样中...",
            mem != null && mem.InversionCount > 0 ? pal.Warning : pal.VizMemPhys, fSmall, fKpi, fMono, pal);

        DrawMetricTile(g, "disk", new RectangleF(pad, r2Y, tileW, tileH),
            disk != null ? $"磁盘 · {disk.MaxLatencyMs:F1}ms" : "磁盘",
            disk != null ? $"{disk.TotalReadMbSec + disk.TotalWriteMbSec:F1} MB/s" : "--",
            disk != null ? $"读 {disk.TotalReadMbSec:F1} · 写 {disk.TotalWriteMbSec:F1} MB/s" : "采样中...",
            pal.VizDiskRead, fSmall, fKpi, fMono, pal);

        DrawMetricTile(g, "net", new RectangleF(pad + tileW + gap, r2Y, tileW, tileH),
            "网络",
            net != null ? FormatNetMbps(net.PhysicalDownMbps + net.PhysicalUpMbps, _netRateUnit) : "--",
            net != null ? FormatNetCardSubline(net, _netRateUnit) : "采样中...",
            pal.VizNetDown, fSmall, fKpi, fMono, pal);

        // 3. All-Core Micro Thermal Matrix (5 discrete tiers + WCAG PickReadableText)
        float coreBoxY = S(lay.CoreBoxY);
        float coreBoxH = S(lay.CoreBoxH);
        var coreBox = new RectangleF(pad, coreBoxY, w - pad * 2f, coreBoxH);
        FillRoundRect(g, coreBox, S(8f), pal.Surface, pal.Border, S(1f));

        string coreTitle = cpu != null && cpu.IsHeterogeneous
            ? $"核心负载 ({cpu.PCoreCount}P + {cpu.ECoreCount}E · {cpu.CurrentFreqGhz:0.00} GHz)"
            : $"核心负载 ({cpu?.LogicalCores ?? Environment.ProcessorCount} 核)";
        float coreTitleMaxW = cpu != null ? coreBox.Width * 0.48f : coreBox.Width - S(18f);
        DrawTextEllipsis(g, coreTitle, fSmall, bMuted,
            new RectangleF(coreBox.Left + S(9f), coreBox.Top + S(4f), coreTitleMaxW, S(16f)));
        if (cpu != null)
        {
            string dpcLabel = $"用户 {cpu.UserPct:0}% · 内核 {cpu.KernelPurePct:0}% · DPC {cpu.DpcPct:F1}%";
            DrawTextEllipsis(g, dpcLabel, fMono, bMuted,
                new RectangleF(coreBox.Left + coreBox.Width * 0.48f, coreBox.Top + S(4f), coreBox.Width * 0.52f - S(9f), S(16f)),
                align: StringAlignment.Far);
        }

        if (cpu != null && cpu.Cores.Count > 0)
        {
            int n = cpu.Cores.Count;
            int rows = n > 12 ? 2 : 1;
            int cols = (int)Math.Ceiling(n / (double)rows);
            float gx = coreBox.Left + S(9f);
            float gy = coreBox.Top + S(23f);
            float gw = coreBox.Width - S(18f);
            float gh = coreBoxH - S(29f);
            float cg = S(3f);
            float cw = (gw - cg * (cols - 1)) / cols;
            float ch = (gh - cg * (rows - 1)) / rows;
            float barH = Math.Max(2f, S(3f));
            float cellRadius = S(3f);

            for (int i = 0; i < n; i++)
            {
                var c = cpu.Cores[i];
                int r = i / cols;
                int col = i % cols;
                var cell = new RectangleF(gx + col * (cw + cg), gy + r * (ch + cg), cw, ch);

                var (tier, barCol, widthRatio) = GetCoreCellBarSpec(pal, c.TotalPct, c.Cluster == "P");

                // Clean SurfaceRaised plate + bottom precision meter clipped inside S(3f) rounded path
                FillRoundRect(g, cell, cellRadius, pal.SurfaceRaised, Color.Transparent, 0f);
                var gState = g.Save();
                using (var clipPath = CreateRoundRectPath(cell, cellRadius))
                {
                    g.SetClip(clipPath, CombineMode.Intersect);
                    using (var trackBrush = new SolidBrush(pal.DataTrack))
                        g.FillRectangle(trackBrush, cell.X, cell.Bottom - barH, cell.Width, barH);
                    if (tier > 0 && widthRatio > 0f)
                    {
                        float fillW = Math.Max(2f, cell.Width * widthRatio);
                        using var barBrush = new SolidBrush(barCol);
                        g.FillRectangle(barBrush, cell.X, cell.Bottom - barH, fillW, barH);
                    }
                }
                g.Restore(gState);
                StrokeRoundRect(g, cell, cellRadius, pal.Border, S(0.6f));

                var textRect = new RectangleF(cell.X + S(1f), cell.Y, Math.Max(4f, cell.Width - S(2f)), Math.Max(4f, cell.Height - barH));
                DrawCenteredText(g, c.Label, fMonoBold, pal.Text, textRect);
            }
        }

        // 4. Physical vs Commit Dual-Track Bar
        float memBoxY = S(lay.MemBoxY);
        float memBoxH = S(lay.MemBoxH);
        var memBox = new RectangleF(pad, memBoxY, w - pad * 2f, memBoxH);
        FillRoundRect(g, memBox, S(8f), pal.Surface, pal.Border, S(1f));

        if (mem != null)
        {
            float trackSpacing = lay.IsCompact ? S(20f) : S(22f);
            DrawProgressTrack(g, memBox.Left + S(9f), memBox.Top + S(5f), memBox.Width - S(18f),
                $"物理内存 {mem.PhysicalUsedGb:F1} / {mem.PhysicalTotalGb:F1} GB ({mem.PhysicalUsedPct:0}%)",
                mem.PhysicalUsedPct / 100.0, mem.PhysicalUsedPct >= 85 ? pal.Danger : pal.VizMemPhys, fMono, pal);

            DrawProgressTrack(g, memBox.Left + S(9f), memBox.Top + S(5f) + trackSpacing, memBox.Width - S(18f),
                $"虚拟提交 {mem.CommitChargeGb:F1} / {mem.CommitLimitGb:F1} GB ({mem.CommitPct:0}%)",
                mem.CommitPct / 100.0, mem.CommitPct >= 80 ? pal.Warning : pal.VizMemCommit, fMono, pal);
        }

        // 5. Top-N Culprits (Top 5 standard / Top 3 compact)
        string sortLabel = _sortBy switch
        {
            "mem" => "内存",
            "commit" => "提交",
            "disk" => "磁盘",
            "net" => "网络",
            _ => "处理器"
        };
        float listHeaderY = S(lay.ListHeaderY);
        DrawTextEllipsis(g, $"按 {sortLabel} 排行 Top {lay.TopCount}", fSmall, bAccent,
            new RectangleF(pad, listHeaderY - S(1f), w * 0.52f, S(18f)));

        bool etwActive = string.Equals(net?.PerProcessNetStatus, "active", StringComparison.OrdinalIgnoreCase);
        if (_sortBy == "net" && !etwActive && !_isElevated)
        {
            var actLog = lay.ListNetUnlockPillRect();
            _netUnlockRect = new RectangleF(S(actLog.X), S(actLog.Y), S(actLog.Width), S(actLog.Height));
            FillRoundRect(
                g,
                _netUnlockRect,
                S(5f),
                _hoverKey == "elevate_net" ? pal.ControlHover : pal.SurfaceRaised,
                pal.Accent,
                S(1f));
            DrawCenteredText(g, "开启单进程网速 ↗", fSmall, pal.Accent, _netUnlockRect);
        }
        else
        {
            _netUnlockRect = RectangleF.Empty;
            DrawTextEllipsis(g, "点击卡片切换排行", fSmall, bMuted,
                new RectangleF(w * 0.52f, listHeaderY - S(1f), w * 0.48f - pad, S(18f)),
                align: StringAlignment.Far);
        }

        _locateRects.Clear();
        float listStartY = S(lay.ListStartY);
        float rowH = S(lay.RowH);
        float rowGap = S(lay.RowGap);
        float rowRadius = S(6f);
        float rowTrackH = Math.Max(2f, S(2.5f));
        float textShiftUp = S(1.5f);

        for (int i = 0; i < lay.TopCount; i++)
        {
            var rowRect = new RectangleF(pad, listStartY + i * (rowH + rowGap), w - pad * 2f, rowH);
            FillRoundRect(g, rowRect, rowRadius, pal.Surface, Color.Transparent, 0f);

            if (i < _top5.Count)
            {
                var p = _top5[i];
                var (barRatio, barColor) = ComputeTopRowMeterSpec(_sortBy, p, _frame, etwActive, pal);

                var rowState = g.Save();
                using (var rowClip = CreateRoundRectPath(rowRect, rowRadius))
                {
                    g.SetClip(rowClip, CombineMode.Intersect);
                    using (var trkBrush = new SolidBrush(pal.DataTrack))
                        g.FillRectangle(trkBrush, rowRect.X, rowRect.Bottom - rowTrackH, rowRect.Width, rowTrackH);
                    if (barRatio > 0)
                    {
                        using var fillBrush = new SolidBrush(barColor);
                        g.FillRectangle(fillBrush, rowRect.X, rowRect.Bottom - rowTrackH,
                            Math.Max(2f, rowRect.Width * (float)barRatio), rowTrackH);
                    }
                }
                g.Restore(rowState);
                StrokeRoundRect(g, rowRect, rowRadius, pal.Border, S(1f));

                // 4-state geometric risk dual-encoding (§2.3.5: L0 diamond, L1 square, L2 triangle, L3 circle)
                DrawRiskShape(g, p.RiskLevel, rowRect.Left + S(8f), rowRect.Top + (rowH - S(8f)) / 2f - textShiftUp, S(8f), pal);

                string metricText = _sortBy switch
                {
                    "mem" => $"物理 {p.PrivateWsMb:0}MB · 提交 {p.CommitMb:0}MB",
                    "commit" => $"提交 {p.CommitMb:0}MB ({p.CommitRatio:0.0}x)",
                    "disk" => $"{p.IoReadMbSec + p.IoWriteMbSec:F1} MB/s",
                    "net" => etwActive
                        ? FormatNetRowRate(p.NetDownBytesSec, p.NetUpBytesSec, _netRateUnit)
                        : $"{p.ActiveConnections} 连接",
                    _ => $"{p.EquivCores:F2}核 · {p.CpuPct:F1}%"
                };

                var btnRect = new RectangleF(rowRect.Right - S(52f), rowRect.Top + S(3.5f), S(46f), rowH - S(7.5f));
                _locateRects.Add((btnRect, p.Pid, p.CreateTime));
                bool hovered = _hoverKey == "locate:" + i;
                FillRoundRect(g, btnRect, S(5f), hovered ? pal.AccentFill : pal.SurfaceRaised, hovered ? pal.Accent : pal.Border, S(1f));
                DrawCenteredText(g, "定位→", fSmall, hovered ? pal.OnAccentFill : pal.Text, btnRect);

                float metricReserveW = S(116f);
                var metricRect = new RectangleF(
                    btnRect.Left - S(6f) - metricReserveW,
                    rowRect.Top + S(1f) - textShiftUp,
                    metricReserveW,
                    rowH - rowTrackH);
                DrawTextEllipsis(g, metricText, fMono, p.IsCommitInversion ? bWarning : bMuted, metricRect, align: StringAlignment.Far);

                float nameX = rowRect.Left + S(21f);
                float nameW = Math.Max(28f, metricRect.Left - nameX - S(6f));
                var nameRect = new RectangleF(nameX, rowRect.Top + S(1f) - textShiftUp, nameW, rowH - rowTrackH);
                DrawTextEllipsis(g, p.Name, fBody, bText, nameRect);
            }
            else
            {
                StrokeRoundRect(g, rowRect, rowRadius, pal.Border, S(1f));
            }
        }

        // 6. Footer (Bottom-up anchored: footerDividerY = H - 47)
        float footerDividerY = S(lay.FooterDividerY);
        using (var div = new Pen(pal.Border, S(1f)))
            g.DrawLine(div, pad, footerDividerY, w - pad, footerDividerY);

        float footerBtnY = S(lay.FooterButtonY);
        float footerBtnH = S(lay.FooterButtonH);

        _openConsoleRect = new RectangleF(w - pad - S(128f), footerBtnY, S(128f), footerBtnH);
        string selfText = _frame != null
            ? $"自身 {_frame.Self.SelfCpuPct:0.0}% · {_frame.Self.HostPrivateWsMb:0} MB"
            : "正在采集...";
        DrawTextEllipsis(g, selfText, fMono, bMuted,
            new RectangleF(pad, footerBtnY, Math.Max(40f, _openConsoleRect.Left - pad - S(8f)), footerBtnH));

        bool ctaHover = _hoverKey == "open_console";
        FillRoundRect(g, _openConsoleRect, S(6f), ctaHover ? pal.PrimaryHover : pal.AccentFill, pal.Accent, S(1f));
        DrawCenteredText(g, "打开主控台 →", fBody, pal.OnAccentFill, _openConsoleRect);
    }

    public static string FormatNetMbps(double mbps, string netRateUnit = "bytes")
    {
        double v = Math.Max(0, mbps);
        if (string.Equals(netRateUnit, "bits", StringComparison.OrdinalIgnoreCase))
        {
            if (v >= 1000.0) return $"{v / 1000.0:F2} Gbps";
            if (v >= 1.0) return $"{v:F1} Mbps";
            return $"{Math.Round(v * 1000.0):0} Kbps";
        }

        double mbs = v / 8.0;
        if (mbs >= 1024.0) return $"{mbs / 1024.0:F2} GB/s";
        if (mbs >= 1.0) return $"{mbs:F1} MB/s";
        if (mbs * 1024.0 >= 1.0) return $"{Math.Round(mbs * 1024.0):0} KB/s";
        return $"{Math.Round(mbs * 1024.0 * 1024.0):0} B/s";
    }

    public static string FormatNetCardSubline(NetworkTelemetry net, string netRateUnit = "bytes")
    {
        if (string.Equals(netRateUnit, "bits", StringComparison.OrdinalIgnoreCase))
        {
            double down = Math.Max(0, net.PhysicalDownMbps);
            double up = Math.Max(0, net.PhysicalUpMbps);
            double lb = Math.Max(0, net.LoopbackDownMbps + net.LoopbackUpMbps);

            string physStr = Math.Max(down, up) >= 1.0
                ? $"↓{down:F1} ↑{up:F1} Mbps"
                : $"↓{Math.Round(down * 1000.0):0} ↑{Math.Round(up * 1000.0):0} Kbps";

            string lbStr = lb >= 1.0
                ? $"{lb:F1} Mbps"
                : $"{Math.Round(lb * 1000.0):0} Kbps";

            return $"{physStr} · 环回 {lbStr}";
        }

        double dMbs = Math.Max(0, net.PhysicalDownMbps) / 8.0;
        double uMbs = Math.Max(0, net.PhysicalUpMbps) / 8.0;
        double maxMbs = Math.Max(dMbs, uMbs);

        string physBytesStr;
        if (maxMbs >= 1.0)
            physBytesStr = $"↓{dMbs:F2} ↑{uMbs:F2} MB/s";
        else if (maxMbs * 1024.0 >= 1.0)
            physBytesStr = $"↓{dMbs * 1024.0:F0} ↑{uMbs * 1024.0:F0} KB/s";
        else
            physBytesStr = $"↓{dMbs * 1024.0 * 1024.0:F0} ↑{uMbs * 1024.0 * 1024.0:F0} B/s";

        double lbMbs = Math.Max(0, net.LoopbackDownMbps + net.LoopbackUpMbps) / 8.0;
        string lbBytesStr = lbMbs >= 1.0
            ? $"{lbMbs:F1} MB/s"
            : (lbMbs * 1024.0 >= 1.0 ? $"{lbMbs * 1024.0:F0} KB/s" : $"{lbMbs * 1024.0 * 1024.0:F0} B/s");

        return $"{physBytesStr} · 环回 {lbBytesStr}";
    }

    public static string FormatNetRowRate(double downBytesSec, double upBytesSec, string netRateUnit = "bytes")
    {
        double d = Math.Max(0, downBytesSec);
        double u = Math.Max(0, upBytesSec);
        if (string.Equals(netRateUnit, "bits", StringComparison.OrdinalIgnoreCase))
        {
            double maxKbps = Math.Max(d, u) * 8.0 / 1000.0;
            if (maxKbps >= 1000.0)
                return $"↓{d * 8.0 / 1_000_000.0:F1} ↑{u * 8.0 / 1_000_000.0:F1} Mbps";
            return $"↓{d * 8.0 / 1000.0:F0} ↑{u * 8.0 / 1000.0:F0} Kbps";
        }

        double maxKb = Math.Max(d, u) / 1024.0;
        if (maxKb >= 1024.0)
            return $"↓{d / (1024.0 * 1024.0):F1} ↑{u / (1024.0 * 1024.0):F1} MB/s";
        if (maxKb >= 1.0)
            return $"↓{d / 1024.0:F0} ↑{u / 1024.0:F0} KB/s";
        return $"↓{d:F0} ↑{u:F0} B/s";
    }

    private static void DrawRiskShape(Graphics g, string riskLevel, float x, float y, float size, NativeThemePalette pal)
    {
        switch (riskLevel)
        {
            case "L3":
            {
                // L3 Critical Lock: Solid circle
                using var b = new SolidBrush(pal.Danger);
                g.FillEllipse(b, x, y, size, size);
                break;
            }
            case "L2":
            {
                // L2 Warning: Upward triangle
                using var b = new SolidBrush(pal.Warning);
                var pts = new[]
                {
                    new PointF(x + size / 2f, y),
                    new PointF(x + size, y + size),
                    new PointF(x, y + size)
                };
                g.FillPolygon(b, pts);
                break;
            }
            case "L1":
            {
                // L1 Info / Suspended: Solid square
                using var b = new SolidBrush(pal.Info);
                g.FillRectangle(b, x + size * 0.1f, y + size * 0.1f, size * 0.8f, size * 0.8f);
                break;
            }
            default:
            {
                // L0 Normal: Solid diamond
                using var b = new SolidBrush(pal.Success);
                var pts = new[]
                {
                    new PointF(x + size / 2f, y),
                    new PointF(x + size, y + size / 2f),
                    new PointF(x + size / 2f, y + size),
                    new PointF(x, y + size / 2f)
                };
                g.FillPolygon(b, pts);
                break;
            }
        }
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

        Color bg = active ? pal.SurfaceRaised : (hovered ? pal.ControlHover : pal.Surface);
        Color bd = active ? accent : pal.Border;
        FillRoundRect(g, rect, S(8f), bg, bd, active ? S(1.5f) : S(1f));

        // Left vertical accent bar
        using (var bar = new SolidBrush(accent))
            g.FillRectangle(bar, rect.Left + S(1.5f), rect.Top + S(8f), S(3f), rect.Height - S(16f));

        using var bMuted = new SolidBrush(pal.TextMuted);
        using var bText = new SolidBrush(pal.Text);
        float tx = rect.Left + S(10f);
        float tw = Math.Max(20f, rect.Width - S(16f));
        DrawTextEllipsis(g, title, fSmall, bMuted, new RectangleF(tx, rect.Top + S(4f), tw, S(15f)));
        DrawTextEllipsis(g, primary, fVal, bText, new RectangleF(rect.Left + S(9f), rect.Top + S(18f), tw, S(24f)));
        DrawTextEllipsis(g, sub, fSub, bMuted, new RectangleF(rect.Left + S(9f), rect.Bottom - S(17f), tw, S(15f)));
    }

    private void DrawProgressTrack(Graphics g, float x, float y, float w, string label, double ratio, Color fill, Font f, NativeThemePalette pal)
    {
        using var bMuted = new SolidBrush(pal.TextMuted);
        DrawTextEllipsis(g, label, f, bMuted, new RectangleF(x, y - S(1f), w, S(14f)));
        var track = new RectangleF(x, y + S(12f), w, S(5f));
        FillRoundRect(g, track, S(2.5f), pal.DataTrack, Color.Transparent, 0);
        float fw = (float)(w * Math.Clamp(ratio, 0.02, 1.0));
        FillRoundRect(g, new RectangleF(x, y + S(12f), fw, S(5f)), S(2.5f), fill, Color.Transparent, 0);
    }

    private static (double Ratio, Color FillColor) ComputeTopRowMeterSpec(
        string sortBy,
        ProcessEntry p,
        FullCapturedFrame? frame,
        bool etwActive,
        NativeThemePalette pal)
    {
        switch (sortBy)
        {
            case "mem":
            {
                double refMb = Math.Max(1024.0, (frame?.Memory.PhysicalTotalGb ?? 16.0) * 1024.0 * 0.25);
                return (Math.Clamp(p.PrivateWsMb / refMb, 0.02, 1.0),
                    p.IsCommitInversion ? pal.Warning : pal.VizMemPhys);
            }
            case "commit":
            {
                double refMb = Math.Max(1024.0, (frame?.Memory.CommitLimitGb ?? 16.0) * 1024.0 * 0.25);
                return (Math.Clamp(p.CommitMb / refMb, 0.02, 1.0),
                    p.IsCommitInversion ? pal.Warning : pal.VizMemCommit);
            }
            case "disk":
            {
                double totalDisk = Math.Max(0.0, p.IoReadMbSec + p.IoWriteMbSec);
                double ratio = totalDisk > 0 ? Math.Clamp(Math.Log10(1.0 + totalDisk) / Math.Log10(501.0), 0.02, 1.0) : 0.0;
                Color col = totalDisk >= 400.0 ? pal.Danger
                    : totalDisk >= 100.0 ? pal.Warning
                    : (p.IoWriteMbSec > p.IoReadMbSec ? pal.VizDiskWrite : pal.VizDiskRead);
                return (ratio, col);
            }
            case "net":
            {
                if (etwActive)
                {
                    double mbSec = Math.Max(0.0, p.NetTotalBytesSec / (1024.0 * 1024.0));
                    double ratio = mbSec > 0.0001 ? Math.Clamp(Math.Log10(1.0 + mbSec) / Math.Log10(101.0), 0.02, 1.0) : 0.0;
                    Color col = mbSec >= 50.0 ? pal.Danger
                        : mbSec >= 10.0 ? pal.Warning
                        : (p.NetUpBytesSec > p.NetDownBytesSec ? pal.VizNetUp : pal.VizNetDown);
                    return (ratio, col);
                }
                double connRatio = p.ActiveConnections > 0 ? Math.Clamp(p.ActiveConnections / 64.0, 0.04, 1.0) : 0.0;
                return (connRatio, pal.VizNetDown);
            }
            default:
            {
                double ratio = p.CpuPct > 0.05 ? Math.Clamp(p.CpuPct / 100.0, 0.02, 1.0) : 0.0;
                Color col = p.CpuPct >= 50.0 ? pal.Danger : (p.CpuPct >= 25.0 ? pal.Warning : pal.VizCpuP);
                return (ratio, col);
            }
        }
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

    private static GraphicsPath CreateRoundRectPath(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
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
        return path;
    }

    private static void StrokeRoundRect(Graphics g, RectangleF r, float radius, Color border, float borderW)
    {
        if (border.A <= 0 || borderW <= 0) return;
        using var path = CreateRoundRectPath(r, radius);
        using var p = new Pen(border, borderW);
        g.DrawPath(p, path);
    }

    private static void FillRoundRect(Graphics g, RectangleF r, float radius, Color fill, Color border, float borderW)
    {
        using var path = CreateRoundRectPath(r, radius);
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
        using var sf = new StringFormat(StringFormatFlags.NoWrap)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter
        };
        g.DrawString(text, font, b, rect, sf);
    }

    private static void DrawTextEllipsis(
        Graphics g,
        string text,
        Font font,
        Brush brush,
        RectangleF rect,
        StringAlignment align = StringAlignment.Near,
        StringAlignment lineAlign = StringAlignment.Center)
    {
        using var sf = new StringFormat(StringFormatFlags.NoWrap)
        {
            Alignment = align,
            LineAlignment = lineAlign,
            Trimming = StringTrimming.EllipsisCharacter
        };
        g.DrawString(text, font, brush, rect, sf);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopDragTrackTimer();
            _dragTrackTimer?.Dispose();
            _dragTrackTimer = null;
            StopTrailingRepaintTimer();
            _trailingRepaintTimer?.Dispose();
            _trailingRepaintTimer = null;
        }
        UninstallDismissHooks();
        base.Dispose(disposing);
    }
}
