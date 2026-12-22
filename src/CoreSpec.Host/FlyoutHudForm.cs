using System.ComponentModel;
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

    // Fits both compact and standard footers. The primary action keeps its original bounds.
    public RectangleF ReviewButtonRect() => new(12f, FooterDividerY + 19f, LogicalWidth - 24f - 128f - 8f, 24f);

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
        // Prefer the usual minimum scale over outer margins, but never crop the footer on a
        // short high-DPI work area: drawn coordinates and the actual window must use one scale.
        double fullBleedLimit = Math.Min(Math.Max(1, workArea.Width) / (logicalW * dpiScale),
                                         Math.Max(1, workArea.Height) / (logicalH * dpiScale));
        fitScale = Math.Max(fitScale, Math.Min(0.35, fullBleedLimit));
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
    private readonly Func<FullCapturedFrame?>? _readLatestFrame;
    private readonly Func<long, (long Version, IReadOnlyList<HistoryTickSummary>? Ticks)>? _readHistory;
    private long _historyVersion = -1;
    private bool _historyPending;
    private IReadOnlyList<HistoryTickSummary> _history = Array.Empty<HistoryTickSummary>();
    private FullCapturedFrame? _frame;
    private IReadOnlyList<ProcessEntry> _top5 = Array.Empty<ProcessEntry>();
    // UpdateTelemetry can run between invalidation and paint. Freeze what was drawn, not the new sample.
    private IReadOnlyList<ProcessEntry> _paintedRows = Array.Empty<ProcessEntry>();
    private bool _paintedEtwActive;
    private bool _holdingRanks;
    private bool _unavailableRank;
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
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<long> TickProvider { get; set; } = () => Environment.TickCount64;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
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
    private HistoryTickSummary? _latestReview;
    private HistoryTickSummary? _paintedReview;
    internal RectangleF ReviewBounds { get; private set; }
    private RectangleF _headerElevateRect;
    private RectangleF _netUnlockRect;
    private string? _hoverKey;

    private bool _reducedMotion;
    private bool _systemMotion;
    private readonly FlyoutMotion _motion = new();
    private System.Windows.Forms.Timer? _motionTimer;
    private Bitmap? _motionScene;
    private bool _motionSceneDirty;
    internal bool MotionRunning => _motionTimer?.Enabled == true;
    internal bool HasMotionScene => _motionScene != null;
    internal int MotionPaintCount { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<bool>? OffscreenMotionPreference { get; set; }

    // Dismiss hooks (only installed while visible and NOT pinned)
    private IntPtr _winEventHook;
    private IntPtr _mouseHook;
    private User32Api.WinEventDelegate? _winEventDelegate;
    private User32Api.LowLevelMouseProc? _mouseProcDelegate;
    private RECT _cachedScreenRect;
    private IntPtr _cachedHwnd;
    private bool _offscreenVerifyMode;

    public event Action? OpenMainConsoleRequested;
    public event Action<long>? ReviewLoadRequested;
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

    public FlyoutHudForm(NativeThemePalette palette, bool isElevated = false,
        Func<FullCapturedFrame?>? readLatestFrame = null,
        Func<long, (long Version, IReadOnlyList<HistoryTickSummary>? Ticks)>? readHistory = null)
    {
        _readLatestFrame = readLatestFrame;
        _readHistory = readHistory;
        _palette = palette;
        _isElevated = isElevated;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        // CreateParams supplies WS_EX_TOPMOST. Form.TopMost would call
        // SetWindowPos without SWP_NOACTIVATE during the first CreateHandle.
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
            Cursor = Cursors.Default;
            bool held = _holdingRanks;
            ReleaseRanks();
            UpdateHover(null, held);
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
        if (m.Msg == NativeConstants.WM_SETTINGCHANGE && Visible)
            RefreshSystemMotion();
        if (m.Msg == NativeConstants.WM_DPICHANGED)
        {
            StopMotion();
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
        StopMotion();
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
        if (paused) StopMotion();
        if (Visible) RequestImmediateRepaint();
    }

    public void SetPinned(bool pinned)
    {
        if (_pinned == pinned) return;
        _pinned = pinned;
        AnimateCue("pinned", pinned);
        if (_pinned) UninstallDismissHooks();
        else if (Visible && !_offscreenVerifyMode) InstallDismissHooks();
        if (Visible) RequestImmediateRepaint();
    }

    public void SetSortBy(string? sortBy)
    {
        string norm = (sortBy ?? "cpu").Trim().ToLowerInvariant();
        if (norm is not ("cpu" or "mem" or "commit" or "disk" or "net")) norm = "cpu";
        if (_sortBy == norm) return;
        StopMotion();
        ClearRanking();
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
        _historyPending |= !ReferenceEquals(_frame, frame);
        _frame = frame;
        // A fresh baseline replaces even a hovered ranking. Retire its hit targets now,
        // not on the next throttled paint (which might run after another mouse event).
        if (top5.Count == 0 && _top5.Count != 0) ClearRanking();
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
            _motionSceneDirty = true;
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
        StopMotion();
        _offscreenVerifyMode = false;
        RefreshSystemMotion();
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
        StopMotion();
        _offscreenVerifyMode = true;
        RefreshSystemMotion();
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
            DrawInteractionCues(g);
        }
        return bmp;
    }

    public void HideHud()
    {
        StopMotion();
        CancelDragState();
        StopTrailingRepaintTimer();
        UninstallDismissHooks();
        _lastHiddenTick = TickProvider();
        _hoverKey = null;
        ClearRanking();
        _frame = null;
        _historyVersion = -1;
        _historyPending = false;
        _history = Array.Empty<HistoryTickSummary>();
        _latestReview = _paintedReview = null;
        ReviewBounds = RectangleF.Empty;
        if (Visible)
        {
            Hide();
            VisibilityStateChanged?.Invoke(false);
        }
    }

    public void RepositionOnDisplayChange()
    {
        if (!Visible || _offscreenVerifyMode || _isDragging) return;
        StopMotion();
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
        if (MotionRunning)
        {
            StopMotion();
            RequestImmediateRepaint();
        }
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

        UpdateHover(hit, UpdateRankHold(e.Location));
    }

    internal void UpdateHover(string? hit, bool rankChanged)
    {
        if (hit == _hoverKey && !rankChanged) return;
        if (hit != _hoverKey)
        {
            _unavailableRank = false;
            // A departing rank must not highlight a different process after the list unlocks.
            if (_hoverKey != null && (_holdingRanks || !_hoverKey.StartsWith("locate:", StringComparison.Ordinal)))
                AnimateCue(_hoverKey, false);
            if (hit != null) AnimateCue(hit, true);
            _hoverKey = hit;
        }
        RequestImmediateRepaint();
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
        if (e.Clicks == 1 && TryReviewAt(e.Location)) return;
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
                SelectRanking(kv.Key);
                return;
            }
        }
        if (TryLocateRow(e.Location)) return;
        if (e.Clicks == 1)
        {
            BeginDrag(Cursor.Position);
        }
    }

    internal static HistoryTickSummary? LatestReview(IReadOnlyList<HistoryTickSummary> history)
    {
        if (history.Count < 2) return null;
        for (int i = history.Count - 1; i >= 0; i--)
        {
            var tick = history[i];
            if (tick.TimestampMs > 0 && (tick.Pressure != null || tick.HasSpike)) return tick;
        }
        return null;
    }

    internal static string ReviewReason(HistoryTickSummary tick) =>
        tick.Pressure?.ShortLabel() ?? (tick.SpikeType switch
        {
            "CPU" => "CPU 尖峰",
            "COMMIT" => "提交量尖峰",
            "DISK" => "磁盘吞吐尖峰",
            "NET" => "网络流量尖峰",
            _ => "负载尖峰"
        });

    internal bool TryReviewAt(Point point)
    {
        // Do not resolve against a newer history version between painting and the click.
        if (_paintedReview is not { } tick || !ReviewBounds.Contains(point)) return false;
        if (!_pinned) HideHud();
        ReviewLoadRequested?.Invoke(tick.TimestampMs);
        return true;
    }

    internal void SelectRanking(string sortBy)
    {
        if (_sortBy == sortBy) return;
        AnimateCue(_sortBy, false);
        AnimateCue(sortBy, true);
        ClearRanking();
        _sortBy = sortBy;
        SortChanged?.Invoke(sortBy);
        RequestImmediateRepaint();
    }

    private void ClearRanking()
    {
        ReleaseRanks();
        _paintedRows = _top5 = Array.Empty<ProcessEntry>();
        _locateRects.Clear();
        _netUnlockRect = RectangleF.Empty;
        if (_hoverKey?.StartsWith("locate:", StringComparison.Ordinal) == true)
        {
            _hoverKey = null;
            if (Visible) Cursor = Cursors.Default;
        }
    }

    private void ReleaseRanks()
    {
        _holdingRanks = false;
        _unavailableRank = false;
    }

    internal bool UpdateRankHold(Point point)
    {
        // Include the narrow gaps so crossing rows cannot reorder the list under the cursor.
        bool hold = _locateRects.Count > 0 &&
            RectangleF.Union(_locateRects[0].Rect, _locateRects[^1].Rect).Contains(point);
        if (hold == _holdingRanks) return false;
        if (hold) _holdingRanks = true;
        else ReleaseRanks();
        return true;
    }

    internal bool TryLocateRow(Point point)
    {
        foreach (var item in _locateRects)
        {
            if (!item.Rect.Contains(point)) continue;
            var latest = _readLatestFrame == null ? _frame : _readLatestFrame();
            if (item.Pid == 0 || item.CreateTime <= 0 || latest == null ||
                !latest.AllProcesses.Any(p => p.Pid == item.Pid && p.CreateTime == item.CreateTime &&
                    (!p.RatesPending || _sortBy is not ("cpu" or "disk"))))
            {
                _holdingRanks = true;
                _unavailableRank = true;
                RequestImmediateRepaint();
                return true;
            }
            ReleaseRanks();
            if (!_pinned) HideHud();
            else RequestImmediateRepaint();
            LocateProcessRequested?.Invoke(item.Pid, item.CreateTime);
            return true;
        }
        return false;
    }

    private string? HitTest(Point pt)
    {
        if (_closeRect.Contains(pt)) return "close";
        if (_pinRect.Contains(pt)) return "pin";
        if (!_isElevated && _headerElevateRect.Contains(pt)) return "elevate_header";
        if (!_isElevated && _netUnlockRect.Contains(pt)) return "elevate_net";
        if (ReviewBounds.Contains(pt)) return "review_load";
        if (_openConsoleRect.Contains(pt)) return "open_console";
        foreach (var kv in _tileRects)
            if (kv.Value.Contains(pt)) return "tile:" + kv.Key;
        for (int i = 0; i < _locateRects.Count; i++)
            if (_locateRects[i].Rect.Contains(pt) && _locateRects[i].CreateTime > 0 && _locateRects[i].Pid != 0)
                return "locate:" + i;
        return null;
    }

    public void SetReducedMotion(bool reduced)
    {
        if (_reducedMotion == reduced) return;
        _reducedMotion = reduced;
        if (reduced && MotionRunning)
        {
            StopMotion();
            RequestImmediateRepaint();
        }
    }

    internal void RefreshSystemMotion()
    {
        _systemMotion = _offscreenVerifyMode && OffscreenMotionPreference != null
            ? OffscreenMotionPreference() : FlyoutMotion.SystemAllowsMotion();
        if (!_systemMotion && MotionRunning)
        {
            StopMotion();
            RequestImmediateRepaint();
        }
    }

    private void AnimateCue(string key, bool entering)
    {
        if (!Visible || _isPaused || _isDragging || _reducedMotion || !_systemMotion) return;
        _motion.Target(key, entering, TickProvider());
        if (_motionTimer == null)
        {
            _motionTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _motionTimer.Tick += OnMotionTick;
        }
        if (!_motionTimer.Enabled) _motionTimer.Start();
    }

    private void StopMotion()
    {
        _motionTimer?.Stop();
        _motion.Tracks.Clear();
        _motionScene?.Dispose();
        _motionScene = null;
        _motionSceneDirty = false;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible) StopMotion();
        base.OnVisibleChanged(e);
    }

    private void OnMotionTick(object? sender, EventArgs e)
    {
        if (!MotionRunning) return;
        if (!Visible || _isPaused || _isDragging || IsDisposed)
        {
            StopMotion();
            return;
        }
        // Invalidate only the affected controls. Do not cancel a scheduled telemetry paint,
        // reset its 250 ms deadline, or let a decorative frame change the click targets.
        foreach (var key in _motion.Tracks.Keys)
        {
            var rect = CueBounds(key);
            if (!rect.IsEmpty) Invalidate(Rectangle.Ceiling(RectangleF.Inflate(rect, 2, 2)));
        }
        if (!_motion.Complete(TickProvider())) return;

        // Present the endpoint from the existing scene, then release it even if occluded.
        try { Update(); }
        finally { StopMotion(); }
    }

    private RectangleF CueBounds(string key)
    {
        key = key switch
        {
            "tile:cpu" => "cpu",
            "tile:mem" => "mem",
            "tile:disk" => "disk",
            "tile:net" => "net",
            _ => key
        };
        if (_tileRects.TryGetValue(key, out var tile)) return tile;
        if (key.StartsWith("locate:", StringComparison.Ordinal) &&
            int.TryParse(key.AsSpan(7), out int row) && (uint)row < (uint)_locateRects.Count)
            return _locateRects[row].Rect;
        return key switch
        {
            "pin" or "pinned" => _pinRect,
            "close" => _closeRect,
            "elevate_header" => _headerElevateRect,
            "elevate_net" => _netUnlockRect,
            "review_load" => ReviewBounds,
            "open_console" => _openConsoleRect,
            _ => RectangleF.Empty
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!MotionRunning || Width <= 0 || Height <= 0)
        {
            DrawHud(e.Graphics, Width, Height);
        }
        else
        {
            // Build the static layer from this paint's state, never from the prior controls.
            // Only an ordinary repaint may consume history or refresh the painted rows.
            if (_motionScene == null || _motionScene.Size != ClientSize)
            {
                _motionScene?.Dispose();
                _motionScene = new Bitmap(ClientSize.Width, ClientSize.Height,
                    System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                _motionSceneDirty = true;
            }
            if (_motionSceneDirty)
            {
                using var scene = Graphics.FromImage(_motionScene);
                DrawHud(scene, Width, Height);
                _motionSceneDirty = false;
            }
            else MotionPaintCount++;
            var clip = e.ClipRectangle;
            e.Graphics.DrawImage(_motionScene, clip, clip, GraphicsUnit.Pixel);
        }
        DrawInteractionCues(e.Graphics);
    }

    private void DrawInteractionCues(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        long now = MotionRunning ? TickProvider() : 0;
        void DrawCue(string key, float strength)
        {
            if (strength <= 0) return;
            if (!_holdingRanks && key.StartsWith("locate:", StringComparison.Ordinal)) return;
            var rect = CueBounds(key);
            if (rect.IsEmpty || !g.IsVisible(rect)) return;
            if (key == "pinned" || _tileRects.ContainsKey(key))
            {
                // A small, symmetric cap grows on selection. No movement of labels or values.
                bool pin = key == "pinned";
                var color = key switch
                {
                    "cpu" => _palette.VizCpuP,
                    "mem" => _palette.VizMemPhys,
                    "disk" => _palette.VizDiskRead,
                    "net" => _palette.VizNetDown,
                    _ => _pinned ? _palette.OnAccentFill : _palette.Accent
                };
                float x = rect.Left + rect.Width / 2;
                float y = pin ? rect.Bottom - S(3f) : rect.Top + S(1.4f);
                float radius = S(pin ? 9 : 16) * strength;
                using var pen = new Pen(Color.FromArgb((int)(230 * strength), color), S(1.8f))
                    { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, x - radius, y, x + radius, y);
                return;
            }

            // The inner rim animates independently of the immediate state and hit area.
            bool primary = key == "open_console" || (key == "pin" && _pinned);
            Color tone = primary ? _palette.OnAccentFill : key == "close" ? _palette.Danger : _palette.Accent;
            float radiusPx = key == "elevate_header" ? S(11f) :
                key.StartsWith("tile:", StringComparison.Ordinal) ? S(8f) : S(6f);
            float inset = S(1.2f);
            rect.Inflate(-inset, -inset);
            if (rect.Width <= 0 || rect.Height <= 0) return;
            StrokeRoundRect(g, rect, radiusPx - inset, Color.FromArgb((int)(145 * strength), tone), S(1.2f));
        }

        void DrawCurrent(string key) => DrawCue(key,
            _motion.Tracks.TryGetValue(key, out var track) ? track.Intensity(now) : 1f);
        DrawCurrent(_sortBy);
        if (_pinned) DrawCurrent("pinned");
        if (_hoverKey != null) DrawCurrent(_hoverKey);
        foreach (var pair in _motion.Tracks)
            if (!pair.Value.Entering) DrawCue(pair.Key, pair.Value.Intensity(now));
    }

    /// <summary>
    /// Returns the 5 discrete precision meter bar colors for P-core or E-core loads
    /// (Tier 0: &lt;20% DataTrack, Tier 1: 20-44% baseHue 35%, Tier 2: 45-69% baseHue 65%, Tier 3: 70-84% Warning 85%, Tier 4: &gt;=85% Danger 100%).
    /// Pure palette hues only (zero alpha mixing) to guarantee &gt;= 3.0:1 graphic contrast on all 5 themes.
    /// </summary>
    public static Color[] GetCoreHeatTierColors(NativeThemePalette pal, bool isPCore)
    {
        return new[]
        {
            GetCoreCellBarSpec(pal, 0, isPCore).BarColor,
            GetCoreCellBarSpec(pal, 20, isPCore).BarColor,
            GetCoreCellBarSpec(pal, 45, isPCore).BarColor,
            GetCoreCellBarSpec(pal, 70, isPCore).BarColor,
            GetCoreCellBarSpec(pal, 85, isPCore).BarColor
        };
    }

    public static (int Tier, Color BarColor, float WidthRatio) GetCoreCellBarSpec(NativeThemePalette pal, double totalPct, bool isPCore)
    {
        if (totalPct >= 85.0) return (4, pal.Danger, 1.00f);
        if (totalPct >= 70.0) return (3, pal.Warning, 0.85f);
        Color baseHue = isPCore ? pal.VizCpuP : pal.VizCpuE;
        if (totalPct >= 45.0) return (2, baseHue, 0.65f);
        if (totalPct >= 20.0) return (1, baseHue, 0.35f);
        return (0, pal.DataTrack, 0.0f);
    }

    internal static int CoreGroupSize(int count) => Math.Max(1, (int)Math.Ceiling(count / 32.0));

    internal static CoreSample PeakCore(IReadOnlyList<CoreSample> cores, int first, int width)
    {
        var peak = cores[first];
        int end = Math.Min(cores.Count, first + width);
        for (int index = first + 1; index < end; index++)
            if (cores[index].TotalPct > peak.TotalPct) peak = cores[index];
        return peak;
    }

    internal static string RankingLabel(string sortBy, bool etwActive) => sortBy switch
    {
        "mem" => "专用工作集",
        "commit" => "提交量",
        "disk" => "进程 I/O",
        "net" => etwActive ? "实时网速" : "网络连接数",
        _ => "处理器占用"
    };

    internal (string Title, string Hint)? EmptyRankingNotice
    {
        get
        {
            if (_top5.Count != 0) return null;
            // The engine filters pending rows before ranking. A nonempty source and empty
            // rate ranking therefore require no second scan through the full process list.
            if ((_sortBy is "cpu" or "disk") && _frame?.AllProcesses.Count > 0)
                return _isPaused
                    ? ("已暂停 · 进程速率待测", "恢复采样后自动更新，也可先查看内存排行")
                    : ("正在采集进程速率", "同一进程需要两次采样，可先查看内存排行");
            return _isPaused
                ? ("已暂停 · 暂无进程数据", "恢复采样后自动更新")
                : ("正在采集进程数据", "采样完成后自动显示排行");
        }
    }

    internal static bool HasNameCollision(IReadOnlyList<ProcessEntry> rows, int index, int visibleCount)
    {
        // Bounded by five visible entries; no dictionary or name grouping on redraw.
        int limit = Math.Min(rows.Count, visibleCount);
        for (int i = 0; i < limit; i++)
            if (i != index && string.Equals(rows[index].Name, rows[i].Name, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    internal static string SelfReadout(SelfOverheadTelemetry self)
    {
        string label = self.WebViewProcessCount > 0 ? "自身含界面" : "自身";
        double memory = self.HostPrivateWsMb + self.WebViewPrivateWsMb;
        return self.CpuPending ? $"{label} CPU — · {memory:0} MiB"
            : $"{label} {self.SelfCpuPct:0.0}% · {memory:0} MiB";
    }

    internal static (string Primary, string Detail) CpuReadout(CpuTelemetry? cpu, bool paused = false)
    {
        if (cpu == null) return ("—", paused ? "暂无数据" : "采样中…");
        if (!cpu.TimeAvailable)
            return ("—", cpu.UtilityPct is double utility ? $"效用 {utility:0}%" : "CPU 时间缺测");

        string detail = cpu.UtilityPct is double pct
            ? $"{cpu.EquivCores:F2}/{cpu.LogicalCores} 核 · 效用 {pct:0}%"
            : $"{cpu.EquivCores:F2}/{cpu.LogicalCores} 核 · 效用 —";
        return ($"{cpu.TimePct:F1}%", detail);
    }

    internal static string CoreTitle(CpuTelemetry? cpu, int groupSize)
    {
        if (cpu == null) return "核心负载";
        if (cpu.TimeAvailable && groupSize > 1)
            return $"{cpu.Cores.Count} 逻辑核 · 每 {groupSize} 核取峰值";
        if (!cpu.IsHeterogeneous)
            return cpu.LogicalCores > 0 ? $"核心负载 ({cpu.LogicalCores} 核)" : "核心负载";
        return cpu.CurrentFreqGhz is > 0
            ? $"核心负载 ({cpu.PCoreCount}P + {cpu.ECoreCount}E · {cpu.CurrentFreqGhz:0.00} GHz)"
            : $"核心负载 ({cpu.PCoreCount}P + {cpu.ECoreCount}E)";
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
        var pressure = _frame == null ? null : LoadPressure.Evaluate(_frame.Cpu, _frame.Memory, _frame.Disk);
        string health = pressure?.Level ?? _frame?.HealthLevel ?? "healthy";
        bool partial = health == "unknown" || (_frame?.Cpu.TimeAvailable == false && health == "healthy");
        Color healthColor = _frame == null || partial ? pal.TextMuted : health == "crit" ? pal.Danger
            : health == "warn" ? pal.Warning : pal.Success;
        string healthLabel = pressure is { } reading
            ? (health == "crit" ? "● " : "▲ ") + reading.ShortLabel()
            : _frame == null ? (_isPaused ? "暂无数据" : "等待采样") : health == "crit" ? "● 负载偏高" : health == "warn" ? "▲ 负载较高"
            : partial ? "部分缺测" : _isPaused ? "◆ 采样平稳" : "◆ 运行平稳";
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

        // Read on paint rather than on telemetry delivery. Hover/drag repaints reuse the same history.
        if (_historyPending && _readHistory != null)
        {
            var (version, ticks) = _readHistory(_historyVersion);
            if (ticks != null)
            {
                _history = ticks;
                _latestReview = LatestReview(ticks);
            }
            _historyVersion = version;
            _historyPending = false;
        }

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

        string awaitingData = _isPaused ? "暂无数据" : "采样中…";
        var cpuReadout = CpuReadout(cpu, _isPaused);
        DrawMetricTile(g, "cpu", new RectangleF(pad, r1Y, tileW, tileH),
            "处理器", cpuReadout.Primary, cpuReadout.Detail,
            pal.VizCpuP, fSmall, fKpi, pal, cpu?.TimeAvailable == true);

        bool havePhysical = mem is { PhysicalTotalGb: > 0 };
        DrawMetricTile(g, "mem", new RectangleF(pad + tileW + gap, r1Y, tileW, tileH),
            mem != null && mem.InversionCount > 0 ? $"内存 · {mem.InversionCount} 项高提交" : "内存",
            havePhysical ? $"{mem!.PhysicalUsedPct:0.0}%" : "—",
            mem != null ? MemoryDetail(mem) : awaitingData,
            mem != null && mem.InversionCount > 0 ? pal.Warning : pal.VizMemPhys, fSmall, fKpi, pal, havePhysical);

        var diskReadout = DiskReadout(disk);
        DrawMetricTile(g, "disk", new RectangleF(pad, r2Y, tileW, tileH),
            diskReadout.Title, diskReadout.Primary, disk == null ? awaitingData : diskReadout.Detail,
            pal.VizDiskRead, fSmall, fKpi, pal, diskReadout.HasTotal);

        double? physical = net?.PhysicalDownMbps + net?.PhysicalUpMbps;
        DrawMetricTile(g, "net", new RectangleF(pad + tileW + gap, r2Y, tileW, tileH),
            "网络", FormatNetMbps(physical, _netRateUnit),
            net != null ? FormatNetCardSubline(net, _netRateUnit) : awaitingData,
            pal.VizNetDown, fSmall, fKpi, pal, physical.HasValue);

        // 3. All-Core Micro Thermal Matrix (5 discrete tiers + WCAG PickReadableText)
        float coreBoxY = S(lay.CoreBoxY);
        float coreBoxH = S(lay.CoreBoxH);
        var coreBox = new RectangleF(pad, coreBoxY, w - pad * 2f, coreBoxH);
        FillRoundRect(g, coreBox, S(8f), pal.Surface, pal.Border, S(1f));

        int coreCount = cpu is { TimeAvailable: true } ? cpu.Cores.Count : 0;
        int groupSize = CoreGroupSize(coreCount);
        float coreTitleMaxW = cpu is { TimeAvailable: true } ? coreBox.Width * 0.48f - S(9f) : coreBox.Width - S(18f);
        DrawTextEllipsis(g, CoreTitle(cpu, groupSize), fSmall, bMuted,
            new RectangleF(coreBox.Left + S(9f), coreBox.Top + S(4f), coreTitleMaxW, S(16f)));
        if (cpu is { TimeAvailable: false })
        {
            DrawCenteredText(g, "未读到 CPU 时间，暂不显示核心负载", fSmall, pal.TextMuted,
                new RectangleF(coreBox.Left + S(9f), coreBox.Top + S(21f), coreBox.Width - S(18f), coreBoxH - S(26f)));
        }
        else if (cpu != null)
        {
            string dpcLabel = $"用户 {cpu.UserPct:F1}% · 内核 {cpu.KernelPurePct:F1}% · DPC {cpu.DpcPct:F1}%";
            DrawTextEllipsis(g, dpcLabel, fSmall, bMuted,
                new RectangleF(coreBox.Left + coreBox.Width * 0.48f, coreBox.Top + S(4f), coreBox.Width * 0.52f - S(9f), S(16f)),
                align: StringAlignment.Far);
        }

        if (cpu != null && coreCount > 0)
        {
            int n = (coreCount + groupSize - 1) / groupSize;
            int rows = n > 12 ? 2 : 1;
            int cols = (int)Math.Ceiling(n / (double)rows);
            float gx = coreBox.Left + S(9f);
            float gy = coreBox.Top + S(23f);
            float gw = coreBox.Width - S(18f);
            float gh = coreBoxH - S(29f);
            float cg = S(3f);
            float cw = (gw - cg * (cols - 1)) / cols;
            float ch = (gh - cg * (rows - 1)) / rows;
            float barH = Math.Min(ch / 4f, Math.Max(2f, S(3f)));
            float cellRadius = S(3f);

            for (int i = 0; i < n; i++)
            {
                var c = PeakCore(cpu.Cores, i * groupSize, groupSize);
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

                var textRect = new RectangleF(cell.X + S(1f), cell.Y, Math.Max(S(4f), cell.Width - S(2f)), Math.Max(S(4f), cell.Height - barH));
                DrawCenteredText(g, groupSize == 1 ? c.Label : (i + 1).ToString(), fMonoBold, pal.Text, textRect);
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
                havePhysical ? $"物理内存 {mem.PhysicalUsedGb:F1} / {mem.PhysicalTotalGb:F1} GiB ({mem.PhysicalUsedPct:F1}%)" : "物理内存 —",
                havePhysical ? mem.PhysicalUsedPct / 100.0 : null, mem.PhysicalUsedPct >= 85 ? pal.Danger : pal.VizMemPhys, fSmall, pal);

            bool haveCommit = mem is { CommitChargeGb: not null, CommitLimitGb: > 0, CommitPct: not null };
            DrawProgressTrack(g, memBox.Left + S(9f), memBox.Top + S(5f) + trackSpacing, memBox.Width - S(18f),
                haveCommit ? $"虚拟提交 {mem.CommitChargeGb:F1} / {mem.CommitLimitGb:F1} GiB ({mem.CommitPct:F1}%)" : "虚拟提交 —",
                haveCommit ? mem.CommitPct / 100.0 : null, mem.CommitPct >= 80 ? pal.Warning : pal.VizMemCommit, fSmall, pal);
        }

        // 5. Top-N Culprits (Top 5 standard / Top 3 compact)
        if (!_holdingRanks)
        {
            _paintedRows = _top5;
            _paintedEtwActive = string.Equals(net?.PerProcessNetStatus, "active", StringComparison.OrdinalIgnoreCase);
        }
        bool etwActive = _paintedEtwActive;
        string sortLabel = RankingLabel(_sortBy, etwActive);
        float listHeaderY = S(lay.ListHeaderY);
        string rankTitle = _unavailableRank ? "进程不可用 · 移开刷新"
            : _holdingRanks && _hoverKey?.StartsWith("locate:", StringComparison.Ordinal) == true
              && int.TryParse(_hoverKey.AsSpan(7), out int heldIndex) && (uint)heldIndex < (uint)_paintedRows.Count
                ? $"PID {_paintedRows[heldIndex].Pid} · 移开刷新"
            : _holdingRanks ? $"{sortLabel}排行已定格 · 移开刷新"
            : _paintedRows.Count == 0 ? $"{sortLabel}排行"
            : $"{sortLabel} · 前 {Math.Min(_paintedRows.Count, lay.TopCount)}";
        DrawTextEllipsis(g, rankTitle, fSmall, _unavailableRank ? bWarning : bAccent,
            new RectangleF(pad, listHeaderY - S(1f), w * 0.52f, S(18f)));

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
            DrawTextEllipsis(g, _holdingRanks ? "点击整行定位进程" : "点击卡片切换排行", fSmall, bMuted,
                new RectangleF(w * 0.52f, listHeaderY - S(1f), w * 0.48f - pad, S(18f)),
                align: StringAlignment.Far);
        }

        _locateRects.Clear();
        float listStartY = S(lay.ListStartY);
        float rowH = S(lay.RowH);
        float rowGap = S(lay.RowGap);
        float rowRadius = S(6f);
        float rowTrackH = Math.Min(rowH / 6f, Math.Max(2f, S(2.5f)));
        float textShiftUp = S(1.5f);

        if (EmptyRankingNotice is { } notice)
        {
            var panel = new RectangleF(pad, listStartY, w - 2 * pad, S(lay.LastRowBottomY) - listStartY);
            FillRoundRect(g, panel, rowRadius, pal.Surface, pal.Border, S(1f));
            float centerY = panel.Top + panel.Height / 2;
            DrawCenteredText(g, notice.Title, fTitle, _isPaused ? pal.Text : pal.Accent,
                new RectangleF(panel.Left, centerY - S(21f), panel.Width, S(21f)));
            DrawCenteredText(g, notice.Hint, fSmall, pal.TextMuted,
                new RectangleF(panel.Left, centerY + S(3f), panel.Width, S(17f)));
        }

        int rowCount = Math.Min(lay.TopCount, _paintedRows.Count);
        for (int i = 0; i < rowCount; i++)
        {
            var rowRect = new RectangleF(pad, listStartY + i * (rowH + rowGap), w - pad * 2f, rowH);
            bool hovered = _hoverKey == "locate:" + i;
            FillRoundRect(g, rowRect, rowRadius, hovered ? pal.ControlHover : pal.Surface, Color.Transparent, 0f);

            var p = _paintedRows[i];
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
                "mem" => $"专用 {FormatMemoryMb(p.PrivateWsMb)} · 提交 {FormatMemoryMb(p.CommitMb)}",
                "commit" => p.CommitRatio is double ratio
                    ? $"提交 {FormatMemoryMb(p.CommitMb)} ({FormatCommitRatio(ratio)})" : $"提交 {FormatMemoryMb(p.CommitMb)} · —",
                "disk" => FormatDiskRate(p.IoReadMbSec + p.IoWriteMbSec),
                "net" => etwActive
                    ? p.CreateTime > 0 ? FormatNetRowRate(p.NetDownBytesSec, p.NetUpBytesSec, _netRateUnit) : "—"
                    : $"{p.ActiveConnections} 连接",
                _ => $"{p.EquivCores:F2} 核 · {p.CpuPct:F1}%"
            };

            var btnRect = new RectangleF(rowRect.Right - S(52f), rowRect.Top + S(3.5f), S(46f), rowH - S(7.5f));
            _locateRects.Add((rowRect, p.Pid, p.CreateTime));
            bool known = p.Pid != 0 && p.CreateTime > 0;
            if (known)
                FillRoundRect(g, btnRect, S(5f), hovered ? pal.AccentFill : pal.SurfaceRaised, hovered ? pal.Accent : pal.Border, S(1f));
            DrawCenteredText(g, known ? "定位 →" : "未确认", fSmall,
                !known ? pal.TextMuted : hovered ? pal.OnAccentFill : pal.Text, btnRect);

            // Reserve per metric, not per value, to keep labels stable during live updates.
            float metricReserveW = S(_sortBy switch
            {
                "mem" => 162f,
                "commit" => 142f,
                "net" when etwActive => 124f,
                _ => 100f
            });
            var metricRect = new RectangleF(
                btnRect.Left - S(6f) - metricReserveW,
                rowRect.Top + S(1f) - textShiftUp,
                metricReserveW,
                rowH - rowTrackH);
            DrawTextEllipsis(g, metricText, fSmall, p.IsCommitInversion ? bWarning : bMuted, metricRect, align: StringAlignment.Far);

            float nameX = rowRect.Left + S(21f);
            float nameRight = metricRect.Left - S(6f);
            if (HasNameCollision(_paintedRows, i, lay.TopCount))
            {
                float pidWidth = S(p.Pid > 999_999 ? 88f : 65f);
                var pidRect = new RectangleF(nameRight - pidWidth, metricRect.Y, pidWidth, metricRect.Height);
                DrawTextEllipsis(g, $"PID {p.Pid}", fMono, bMuted, pidRect, align: StringAlignment.Far);
                nameRight = pidRect.Left - S(3f);
            }
            float nameW = Math.Max(S(28f), nameRight - nameX);
            var nameRect = new RectangleF(nameX, rowRect.Top + S(1f) - textShiftUp, nameW, rowH - rowTrackH);
            DrawTextEllipsis(g, p.Name, fBody, bText, nameRect);
        }

        // 6. Footer (Bottom-up anchored: footerDividerY = H - 47)
        float footerDividerY = S(lay.FooterDividerY);
        using (var div = new Pen(pal.Border, S(1f)))
            g.DrawLine(div, pad, footerDividerY, w - pad, footerDividerY);

        float footerBtnY = S(lay.FooterButtonY);
        float footerBtnH = S(lay.FooterButtonH);

        _openConsoleRect = new RectangleF(w - pad - S(128f), footerBtnY, S(128f), footerBtnH);
        string selfText = _frame == null ? awaitingData : SelfReadout(_frame.Self);
        // Hold the visible target under the pointer, without freezing the live cards or ranking.
        bool reviewHover = _hoverKey == "review_load";
        if (!reviewHover || _paintedReview == null || _latestReview == null)
            _paintedReview = _latestReview;
        ReviewBounds = RectangleF.Empty;
        float leftWidth = _openConsoleRect.Left - pad - S(8f);
        if (_paintedReview is { } review)
        {
            DrawTextEllipsis(g, selfText, fSmall, bMuted, new RectangleF(pad, footerDividerY + S(2f), leftWidth, S(16f)));
            var logical = lay.ReviewButtonRect();
            var action = new RectangleF(S(logical.X), S(logical.Y), S(logical.Width), S(logical.Height));
            FillRoundRect(g, action, S(6f), reviewHover ? pal.ControlHover : pal.Surface,
                reviewHover ? pal.Accent : pal.Border, S(1f));
            DrawTextEllipsis(g, review.TimeLabel, fMono, bMuted,
                new RectangleF(action.Left + S(6f), action.Top, S(55f), action.Height));
            DrawTextEllipsis(g, ReviewReason(review), fSmall, bText,
                new RectangleF(action.Left + S(65f), action.Top, action.Width - S(123f), action.Height));
            DrawTextEllipsis(g, "回看 →", fSmall, bAccent,
                new RectangleF(action.Right - S(54f), action.Top, S(47f), action.Height), StringAlignment.Far);
            ReviewBounds = action;
        }
        else
        {
            DrawTextEllipsis(g, selfText, fSmall, bMuted, new RectangleF(pad, footerBtnY, leftWidth, footerBtnH));
        }

        bool ctaHover = _hoverKey == "open_console";
        FillRoundRect(g, _openConsoleRect, S(6f), ctaHover ? pal.PrimaryHover : pal.AccentFill, pal.Accent, S(1f));
        DrawCenteredText(g, "打开主控台 →", fBody, pal.OnAccentFill, _openConsoleRect);
    }

    internal static string FormatMemoryMb(double mb)
    {
        if (!double.IsFinite(mb) || mb < 0) return "—";
        if (mb >= 1023.95)
            return $"{Math.Round(mb / 1024.0, 2, MidpointRounding.AwayFromZero).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)} GiB";
        if (mb > 0 && mb < 0.05) return "<0.1 MiB";
        if (mb >= 100.0)
            return $"{Math.Round(mb, 0, MidpointRounding.AwayFromZero).ToString("F0", System.Globalization.CultureInfo.InvariantCulture)} MiB";
        return $"{Math.Round(mb, 1, MidpointRounding.AwayFromZero).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)} MiB";
    }

    internal static string FormatCommitRatio(double ratio)
    {
        if (!double.IsFinite(ratio) || ratio < 0) return "—";
        if (ratio > 0 && ratio < 0.005) return "<0.01×";
        if (ratio >= 1000.0)
            return $"{Math.Round(ratio, 0, MidpointRounding.AwayFromZero).ToString("F0", System.Globalization.CultureInfo.InvariantCulture)}×";
        return $"{Math.Round(ratio, 2, MidpointRounding.AwayFromZero).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}×";
    }

    internal static string FormatDiskRate(double rate, bool compact = false)
    {
        if (!double.IsFinite(rate) || rate < 0) return "—";
        if (rate == 0 || rate * 1024 >= 1023.95)
        {
            double mib = compact
                ? Math.Round(rate, 0, MidpointRounding.AwayFromZero)
                : Math.Round(rate, 1, MidpointRounding.AwayFromZero);
            return mib.ToString(compact ? "F0" : "F1", System.Globalization.CultureInfo.InvariantCulture) + " MiB/s";
        }
        double bytes = rate * 1048576;
        if (bytes < .5) return "<1 B/s";
        if (bytes < 1023.5)
            return Math.Round(bytes, 0, MidpointRounding.AwayFromZero).ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " B/s";
        return Math.Round(rate * 1024, 1, MidpointRounding.AwayFromZero).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " KiB/s";
    }

    internal static (string Title, string Primary, string Detail, bool HasTotal) DiskReadout(DiskTelemetry? disk)
    {
        if (disk == null) return ("磁盘", "—", "", false);
        string title = disk.MaxLatencyMs is double latency ? $"磁盘 · {latency:F1} ms" : "磁盘 · 延迟 —";
        string read = disk.TotalReadMbSec is double r ? FormatDiskRate(r) : "—";
        string write = disk.TotalWriteMbSec is double w ? FormatDiskRate(w) : "—";
        int cut = read.IndexOf(' ');
        if (cut > 0 && write.EndsWith(read[cut..], StringComparison.Ordinal)) read = read[..cut];
        double? total = disk.TotalReadMbSec + disk.TotalWriteMbSec;
        return (title, total.HasValue ? FormatDiskRate(total.Value) : "—", $"读 {read} · 写 {write}", total.HasValue);
    }

    // Input is decimal Mbps from GetIfTable2 or bytes/s from ETW. Match CoreSpecViz's SI promotion
    // before rounding, including boundaries such as 999,950 B/s -> 1.0 MB/s.
    private readonly record struct NetScale(double Step, int Precision, string Label)
    {
        public static NetScale Choose(double rate, bool bits) => rate switch
        {
            < 999.5 => new NetScale(1, 1, bits ? "bps" : "B/s"),
            < 999_950 => new NetScale(100, 10, bits ? "Kbps" : "KB/s"),
            < 999_950_000 => new NetScale(100_000, 10, bits ? "Mbps" : "MB/s"),
            _ => new NetScale(10_000_000, 100, bits ? "Gbps" : "GB/s")
        };

        public string Number(double rate, bool compact)
        {
            if (!double.IsFinite(rate) || rate < 0) return "—";
            double rounded = Math.Round(rate / Step, MidpointRounding.AwayFromZero) / Precision;
            if (rounded == 0 && rate > 0)
                return Precision == 1 ? "<1" : Precision == 10 ? "<0.1" : "<0.01";
            string format = compact ? "0.##" : Precision == 1 ? "F0" : Precision == 10 ? "F1" : "F2";
            return rounded.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private static bool UseBits(string unit) => string.Equals(unit, "bits", StringComparison.OrdinalIgnoreCase);

    public static string FormatNetMbps(double? mbps, string netRateUnit = "bytes") =>
        FormatMbps(mbps, UseBits(netRateUnit), compact: false);

    private static string FormatMbps(double? mbps, bool bits, bool compact)
    {
        if (mbps is not double value) return "—";
        double rate = value * (bits ? 1_000_000 : 125_000);
        if (!double.IsFinite(rate) || rate < 0) return "—";
        var scale = NetScale.Choose(rate, bits);
        return $"{scale.Number(rate, compact)} {scale.Label}";
    }

    public static string FormatNetCardSubline(NetworkTelemetry net, string netRateUnit = "bytes")
    {
        bool bits = UseBits(netRateUnit);
        string physical = net.PhysicalDownMbps is double down && net.PhysicalUpMbps is double up
            ? FormatNetRowRate(down * 125_000, up * 125_000, netRateUnit)
            : $"↓{FormatMbps(net.PhysicalDownMbps, bits, true)} ↑{FormatMbps(net.PhysicalUpMbps, bits, true)}";
        string local = FormatMbps(net.LoopbackDownMbps + net.LoopbackUpMbps, bits, compact: true);
        return $"{physical} · 环回 {local}";
    }

    public static string FormatNetRowRate(double downBytesSec, double upBytesSec, string netRateUnit = "bytes")
    {
        bool bits = UseBits(netRateUnit);
        double down = downBytesSec * (bits ? 8 : 1);
        double up = upBytesSec * (bits ? 8 : 1);
        double max = Math.Max(double.IsFinite(down) ? down : -1, double.IsFinite(up) ? up : -1);
        if (max < 0) return "—";
        var scale = NetScale.Choose(max, bits);
        return $"↓{scale.Number(down, true)} ↑{scale.Number(up, true)} {scale.Label}";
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
        NativeThemePalette pal,
        bool hasReading = true)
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
        float tw = Math.Max(S(20f), rect.Width - S(16f));
        DrawTextEllipsis(g, title, fSmall, bMuted, new RectangleF(tx, rect.Top + S(4f), tw, S(15f)));
        DrawTextEllipsis(g, primary, fVal, bText, new RectangleF(rect.Left + S(9f), rect.Top + S(18f), tw, S(24f)));
        DrawTextEllipsis(g, sub, fSmall, bMuted, new RectangleF(rect.Left + S(9f), rect.Bottom - S(17f), tw, S(15f)));

        // The current frame can lose its baseline before the 1 Hz history catches up.
        if (!hasReading || _history.Count < 2 || _frame == null) return;
        float textWidth = Math.Max(g.MeasureString(title, fSmall).Width, g.MeasureString(primary, fVal).Width);
        var plot = FlyoutTrend.Bounds(rect, _layout.RenderScale, textWidth);
        if (plot.IsEmpty) return;
        var points = FlyoutTrend.Points(_history, _frame.TimestampMs, id, _netRateUnit, plot);
        if (points.Length < 2) return;
        using var stroke = new Pen(accent, Math.Max(1f, S(1.35f))) { LineJoin = LineJoin.Round };
        g.DrawLines(stroke, points);
    }

    internal static string MemoryDetail(MemoryTelemetry mem)
    {
        string physical = mem.PhysicalTotalGb > 0 ? $"{mem.PhysicalUsedGb:F1} GiB" : "—";
        string commit = mem.CommitChargeGb is double used ? $"{used:F1} GiB" : "—";
        return $"物理 {physical} · 提交 {commit}";
    }

    private void DrawProgressTrack(Graphics g, float x, float y, float w, string label, double? ratio, Color fill, Font f, NativeThemePalette pal)
    {
        using var bMuted = new SolidBrush(pal.TextMuted);
        DrawTextEllipsis(g, label, f, bMuted, new RectangleF(x, y - S(1f), w, S(14f)));
        var track = new RectangleF(x, y + S(12f), w, S(5f));
        FillRoundRect(g, track, S(2.5f), pal.DataTrack, Color.Transparent, 0);
        if (!(ratio > 0)) return;
        float fw = (float)(w * Math.Min(ratio.Value, 1.0));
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
                double ratio = totalDisk > 0 ? Math.Clamp(Math.Log10(1.0 + totalDisk) / 2.8, 0.0, 1.0) : 0.0;
                Color col = totalDisk >= 400.0 ? pal.Danger
                    : totalDisk >= 100.0 ? pal.Warning
                    : (p.IoWriteMbSec > p.IoReadMbSec ? pal.VizDiskWrite : pal.VizDiskRead);
                return (ratio, col);
            }
            case "net":
            {
                if (etwActive)
                {
                    double bytesSec = Math.Max(0.0, p.NetTotalBytesSec);
                    double mbSec = bytesSec / 1_000_000.0;
                    double ratio = bytesSec > 0 ? Math.Clamp(Math.Log10(1.0 + bytesSec / 1000.0) / 5.2, 0.0, 1.0) : 0.0;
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
            StopMotion();
            _motionTimer?.Dispose();
            _motionTimer = null;
            StopDragTrackTimer();
            _dragTrackTimer?.Dispose();
            _dragTrackTimer = null;
            StopTrailingRepaintTimer();
            _trailingRepaintTimer?.Dispose();
            _trailingRepaintTimer = null;
            UninstallDismissHooks();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Small continuous time series; geometry is in device pixels and values are not interpolated.</summary>
internal static class FlyoutTrend
{
    private const long WindowMs = 30_000;
    private const long MaxGapMs = 1_500;

    internal static RectangleF Bounds(RectangleF tile, float scale, float textWidth)
    {
        // Reserve both text lines and the entire subtitle. Insets include the end marker's radius.
        float right = tile.Right - 12 * scale;
        float left = Math.Max(tile.Left + 18 * scale + textWidth, right - 76 * scale);
        float height = tile.Height - 32 * scale;
        return right - left < 38 * scale || height <= 0
            ? RectangleF.Empty : new RectangleF(left, tile.Top + 10 * scale, right - left, height);
    }

    internal static PointF[] Points(IReadOnlyList<HistoryTickSummary> ticks, long frameMs, string id,
        string netRateUnit, RectangleF plot)
    {
        int last = ticks.Count - 1;
        while (last >= 0 && ticks[last].TimestampMs > frameMs) last--;
        if (last < 0 || frameMs - ticks[last].TimestampMs > MaxGapMs) return Array.Empty<PointF>();

        // The HUD needs only the newest unbroken run. Walk it backwards:
        // a source can have multiple measurements per tick, or be reused
        // across two ticks. A missing reading breaks only its own series.
        bool percentage = id is "cpu" or "mem";
        bool disk = id == "disk";
        double ceiling = percentage ? 100 : 0;
        long end = 0, previous = 0;
        var samples = new List<PointF>(percentage ? 32 : 64);

        bool Append(long time, double? raw)
        {
            if (time > frameMs) return true;
            if (raw is not double value || !double.IsFinite(value) || value < 0 || (percentage && value > 100)) return false;
            if (samples.Count == 0)
            {
                if (frameMs - time > MaxGapMs) return false;
                end = time;
            }
            else
            {
                if (previous == time) return !percentage;
                if (previous - time is < 0 or > MaxGapMs || end - time > WindowMs) return false;
            }
            previous = time;
            if (!percentage) ceiling = Math.Max(ceiling, value);
            samples.Add(new PointF(end - time, (float)value));
            return true;
        }

        for (int i = last; i >= 0; i--)
        {
            var tick = ticks[i];
            if (i < last && (ticks[i + 1].TimestampMs - tick.TimestampMs is <= 0 or > MaxGapMs)) break;
            long? stamp = percentage ? null : disk ? tick.DiskTimestampMs : tick.NetTimestampMs;
            if (!Append(stamp ?? tick.TimestampMs, Value(tick, id, netRateUnit))) break;

            if (!percentage && tick.RateSamples is { } rates)
            {
                for (int j = rates.Count - 1; j >= 0; j--)
                {
                    var extra = rates[j];
                    if (disk ? !extra.DiskSampled : !extra.NetSampled) continue;
                    double? rate = disk ? extra.DiskReadMbSec + extra.DiskWriteMbSec :
                        (extra.NetDownMbps + extra.NetUpMbps) / (netRateUnit == "bits" ? 1 : 8);
                    if (!Append(extra.TimestampMs, rate)) return Project();
                }
            }
            if (tick.BreakBefore) break;
        }
        return Project();

        PointF[] Project()
        {
            if (samples.Count < 2) return Array.Empty<PointF>();
            var points = new PointF[samples.Count];
            for (int i = 0; i < samples.Count; i++)
            {
                PointF sample = samples[i];
                points[^(i + 1)] = new PointF(plot.Right - sample.X * plot.Width / WindowMs,
                    plot.Bottom - (float)(ceiling > 0 ? sample.Y / ceiling : 0) * plot.Height);
            }
            return points;
        }
    }

    private static double Value(HistoryTickSummary tick, string id, string netRateUnit) => id switch
    {
        "cpu" => tick.CpuTimePct ?? double.NaN,
        "mem" => tick.PhysicalUsedPct ?? double.NaN,
        "disk" => tick.DiskTotalMbSec ?? double.NaN,
        "net" => (tick.NetPhysicalMbps ?? double.NaN) / (netRateUnit == "bits" ? 1 : 8),
        _ => double.NaN
    };
}
