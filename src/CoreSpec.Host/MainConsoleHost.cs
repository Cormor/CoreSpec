using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CoreSpec.Host;

/// <summary>
/// Secure L2 Main Console host backed by WebView2 with zero listening ports (https://corespec.localhost/),
/// default software rendering (--disable-gpu --disable-gpu-compositing),
/// strict URI/CSP/navigation lockdown, and explicit BrowserProcessExited lifecycle state machine.
/// </summary>
public sealed partial class MainConsoleHost
{
    public const string VirtualHost = "corespec.localhost";
    public const string VirtualOrigin = "https://corespec.localhost";
    public const string AppVersion = "2.8.0";
    private const string StrictCsp =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'none'; frame-ancestors 'none'";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly byte[] NotFoundBytes = Encoding.UTF8.GetBytes("Not Found");

    private static readonly string[] DefaultVisibleProcessColumns =
    {
        "name", "pid", "cpu", "mem", "commit", "disk", "netTotal", "netConns"
    };

    private static readonly string[] SlimmedProcessColumns =
    {
        "exePath", "publisher", "description"
    };

    private readonly SystemTelemetryEngine _engine;
    private readonly ProcessController _processCtrl;
    private readonly StartupManager _startupMgr;
    private readonly ServiceManager _serviceMgr;
    private readonly AutoStartManager _autoStartMgr;
    private readonly SettingsStore _settingsStore;
    private bool _reportedSessionOnly;
    private readonly EmbeddedAssetStore _assets;
    private readonly BoundedLogger _logger;
    private readonly Action<AppSettings> _onSettingsChanged;
    private readonly Action _onRequestExit;
    private readonly Action<bool>? _onPauseChanged;
    private readonly SynchronizationContext _uiSync;
    private readonly ElevationCoordinator _elevationCoord;

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly BrowserAutoRecoveryPolicy _autoRecovery = new();
    private volatile L2LifecycleState _state = L2LifecycleState.Unloaded;
    private volatile bool _webViewReady;
    private volatile BrowserGeneration _generation = new();

    private ConsoleWindowForm? _form;
    private Icon? _formIcon;
    private WebView2? _webView;
    private ConsoleLoadingOverlayForm? _loadingOverlay;
    private Form? _loadingOverlayHost;
    private EventHandler? _loadingOverlaySyncHandler;
    private System.Windows.Forms.Timer? _loadingOverlayFallbackTimer;
    private CoreWebView2Environment? _env;
    private uint _browserPid;
    private bool _browserHardwareAccel;
    private TaskCompletionSource<bool>? _browserExitTcs;
    private TaskCompletionSource<bool>? _uiReadyTcs;
    private System.Windows.Forms.Timer? _idleDisposeTimer;

    private readonly object _filterLock = new();
    private readonly AppIconCacheService _iconCache = new();
    private long _filterRevision; // guarded by _filterLock, including final STA delivery
    private readonly TelemetryViewFilter _viewFilter = new();
    private HashSet<string> _visibleProcessCols = new(DefaultVisibleProcessColumns, StringComparer.OrdinalIgnoreCase);
    private string _activeView = "overview";
    private volatile int _replayOffsetSec;
    private long _replayTimestampMs;
    internal bool IsReplayActive => _replayOffsetSec > 0 || Volatile.Read(ref _replayTimestampMs) > 0;
    private ProcessGovernanceEngine? ActiveGovernanceEngine => _session?.Engine ?? _governanceEngine;
    private long _lastPushedTimelineVersion = -1;
    private volatile bool _windowMinimized;
    private bool _forceClosing;
    private ConsoleSuspension? _suspension;
    internal ConsoleSuspension? SuspendedPage =>
        !_forceClosing && _state == L2LifecycleState.Suspended ? _suspension : null;
    private bool _offscreenNoActivate;
    private OffscreenTargetProcess? _verificationTarget;
    private Point? _offscreenOrigin;
    private string? _offscreenWebViewUserDataDir;

    private int _heapCompactInFlight;
    private long _lastHeapCompactTickMs;
    private const long HeapCompactCooldownMs = 120_000;
    private const long HeapCompactCommittedFloorBytes = 48L * 1024 * 1024;
    private const long HeapCompactFragThresholdBytes = 12L * 1024 * 1024;
    private const long HeapCompactSizeThresholdBytes = 48L * 1024 * 1024;

    private readonly object _workspaceLock = new();
    private PendingWorkspacePatch? _pendingWorkspacePatch;
    private System.Windows.Forms.Timer? _workspaceDebounceTimer;
    private Rectangle _lastValidNormalBounds;
    private bool _lastWindowMaximized;
    private Color? _lastWebViewBackColor;
    private Color? _pendingWebViewBackColor;

    // Strictly in-memory session drawer restore for same-process L2 unload -> reopen (never saved to disk)
    private uint _sessionSelectedPid;
    private long _sessionSelectedCreateTime;
    private string _sessionDrawerTab = "overview";
    private string _serviceSearch = "";
    private bool _hardwareDemandActive;
    private long _hwViewEpoch;

    internal Action<string>? OutboundMessageObserverForTest { get; set; }
    internal Func<string, ControlActionResult>? OpenLogDirLauncherForTest { get; set; }
    internal Func<string, ControlActionResult>? OpenReleaseUrlLauncherForTest { get; set; }
    internal Func<ApplyUpdatePlan, ControlActionResult>? LaunchUpdateApplierForTest { get; set; }
    internal Func<ApplyUpdatePlan>? PrepareUpdateForTest { get; set; }
    internal ReleaseUpdateService? ReleaseUpdateServiceOverrideForTest { get; set; }
    private ReleaseUpdateService? _releaseUpdateService;
    private int _updateOpInFlight;
    internal Func<string?, string?, string?, ControlActionResult>? StartupOpenLocationHookForTest { get; set; }
    internal Func<string?, ControlActionResult>? ProcessOpenLocationHookForTest { get; set; }
    internal bool WindowMinimizedForTest => _windowMinimized;
    internal void SetWindowMinimizedForTest(bool minimized) => SetWindowMinimized(minimized);
    internal long LastPushedTimelineVersionForTest => Interlocked.Read(ref _lastPushedTimelineVersion);
    internal IReadOnlyCollection<string> VisibleProcessColumnsForTest { get { lock (_filterLock) return _visibleProcessCols.ToArray(); } }

    private ElevatedHandoffSnapshot? _pendingHandoffSnapshot;
    private AutostartTakeoverSnapshot? _pendingTakeoverSnapshot;
    private bool _autoElevateDeclined;

    private uint? _pendingFocusPid;
    private long _pendingFocusCreateTime;
    private long _pendingReviewTimestampMs;

    public L2LifecycleState State => _state;
    public uint CurrentBrowserPid => _browserPid;
    public Form? WindowForm => _form;
    public string ActiveView { get { lock (_filterLock) return _activeView; } }
    public string SortBy { get { lock (_filterLock) return _viewFilter.SortBy; } }
    public bool SortDesc { get { lock (_filterLock) return _viewFilter.SortDesc; } }

    public MainConsoleHost(
        SystemTelemetryEngine engine,
        ProcessController processCtrl,
        StartupManager startupMgr,
        ServiceManager serviceMgr,
        AutoStartManager autoStartMgr,
        SettingsStore settingsStore,
        EmbeddedAssetStore assets,
        BoundedLogger logger,
        Action<AppSettings> onSettingsChanged,
        Action onRequestExit,
        string? initialView = null,
        string? initialSortBy = null,
        bool? initialSortDesc = null,
        ElevatedHandoffSnapshot? handoffSnapshot = null,
        AutostartTakeoverSnapshot? takeoverSnapshot = null,
        bool autoElevateDeclined = false,
        ElevationCoordinator? elevationCoordinator = null,
        Action<bool>? onPauseChanged = null,
        ProcessGovernanceEngine? governanceEngine = null)
    {
        _engine = engine;
        _governanceEngine = governanceEngine;
        _processCtrl = processCtrl;
        _startupMgr = startupMgr;
        _serviceMgr = serviceMgr;
        _autoStartMgr = autoStartMgr;
        _settingsStore = settingsStore;
        _assets = assets;
        _logger = logger;
        _onSettingsChanged = onSettingsChanged;
        _onRequestExit = onRequestExit;
        _onPauseChanged = onPauseChanged;
        var curSync = SynchronizationContext.Current;
        if (curSync == null || curSync.GetType() == typeof(SynchronizationContext))
        {
            var wfSync = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(wfSync);
            _uiSync = wfSync;
        }
        else
        {
            _uiSync = curSync;
        }
        _elevationCoord = elevationCoordinator ?? new ElevationCoordinator();
        _iconCache.IconsReady += OnIconsReady;

        _pendingHandoffSnapshot = handoffSnapshot;
        _pendingTakeoverSnapshot = takeoverSnapshot;
        _autoElevateDeclined = autoElevateDeclined;

        var settings = _settingsStore.Load();
        var ws = settings.Workspace;
        if (ws.WindowWidth is > 0 && ws.WindowHeight is > 0 && ws.WindowX.HasValue && ws.WindowY.HasValue)
        {
            _lastValidNormalBounds = new Rectangle(ws.WindowX.Value, ws.WindowY.Value, ws.WindowWidth.Value, ws.WindowHeight.Value);
            _lastWindowMaximized = string.Equals(ws.WindowState, "maximized", StringComparison.OrdinalIgnoreCase);
        }

        if (handoffSnapshot != null)
        {
            _activeView = ElevatedHandoffArgs.NormalizeView(handoffSnapshot.ActiveView);
            _viewFilter.ActiveView = _activeView;
            _viewFilter.SortBy = ElevatedHandoffArgs.NormalizeSortBy(handoffSnapshot.SortBy);
            _viewFilter.SortDesc = handoffSnapshot.SortDesc;
            _viewFilter.Search = handoffSnapshot.Search ?? "";
            _viewFilter.Category = string.IsNullOrWhiteSpace(handoffSnapshot.Category) ? "all" : handoffSnapshot.Category;
            _viewFilter.ClusterFilter = string.IsNullOrWhiteSpace(handoffSnapshot.ClusterFilter) ? "all" : handoffSnapshot.ClusterFilter;
            _viewFilter.CoreFilterIndex = handoffSnapshot.CoreFilterIndex;
            _viewFilter.NetDomain = string.IsNullOrWhiteSpace(handoffSnapshot.NetDomain) ? "ALL" : handoffSnapshot.NetDomain.Trim().ToUpperInvariant();
            _viewFilter.NetSearch = handoffSnapshot.NetSearch ?? "";
            _serviceSearch = handoffSnapshot.ServiceSearch ?? "";
            _sessionDrawerTab = string.IsNullOrWhiteSpace(handoffSnapshot.DrawerTab) ? "overview" : handoffSnapshot.DrawerTab;
            if (handoffSnapshot.SelectedPid > 0)
            {
                _sessionSelectedPid = handoffSnapshot.SelectedPid;
                _sessionSelectedCreateTime = handoffSnapshot.SelectedCreateTime;
                _viewFilter.SelectedKey = handoffSnapshot.SelectedCreateTime > 0
                    ? $"{handoffSnapshot.SelectedPid}:{handoffSnapshot.SelectedCreateTime}"
                    : $"{handoffSnapshot.SelectedPid}";
                _engine.SetSelectedProcess(
                    handoffSnapshot.SelectedPid,
                    handoffSnapshot.SelectedCreateTime > 0 ? handoffSnapshot.SelectedCreateTime : null);
            }
            if (settings.TablePrefs.TryGetValue("process", out var handoffProcPref))
            {
                _viewFilter.IncludeCpuHist = handoffProcPref.Columns.Any(c =>
                    string.Equals(c.Id, "spark", StringComparison.OrdinalIgnoreCase) && c.Visible);
                _visibleProcessCols = BuildVisibleProcessCols(handoffProcPref);
            }
        }
        else
        {
            _activeView = ElevatedHandoffArgs.NormalizeView(initialView ?? ws.ActiveView);
            _viewFilter.ActiveView = _activeView;

            string? savedProcSort = null;
            bool? savedProcDesc = null;
            if (settings.TablePrefs.TryGetValue("process", out var procPref))
            {
                if (!string.IsNullOrWhiteSpace(procPref.SortBy))
                    savedProcSort = procPref.SortBy;
                savedProcDesc = procPref.SortDesc;
                _viewFilter.IncludeCpuHist = procPref.Columns.Any(c =>
                    string.Equals(c.Id, "spark", StringComparison.OrdinalIgnoreCase) && c.Visible);
                _visibleProcessCols = BuildVisibleProcessCols(procPref);
            }

            _viewFilter.SortBy = ElevatedHandoffArgs.NormalizeSortBy(initialSortBy ?? savedProcSort);
            _viewFilter.SortDesc = initialSortDesc ?? savedProcDesc ?? true;
            _viewFilter.Search = ws.ProcessSearch ?? "";
            _viewFilter.Category = string.IsNullOrWhiteSpace(ws.ProcessCategory) ? "all" : ws.ProcessCategory;
            _viewFilter.ClusterFilter = string.IsNullOrWhiteSpace(ws.ClusterFilter) ? "all" : ws.ClusterFilter;
            _viewFilter.CoreFilterIndex = ws.CoreFilterIndex;
            _viewFilter.NetDomain = string.IsNullOrWhiteSpace(ws.NetDomain) ? "ALL" : ws.NetDomain.Trim().ToUpperInvariant();
            _viewFilter.NetSearch = ws.NetSearch ?? "";
            _serviceSearch = ws.ServiceSearch ?? "";
            _sessionDrawerTab = string.IsNullOrWhiteSpace(ws.DrawerTab) ? "overview" : ws.DrawerTab;
        }

        if (settings.TablePrefs.TryGetValue("networkConn", out var netPref) &&
            !string.IsNullOrWhiteSpace(netPref.SortBy))
        {
            _viewFilter.NetSortBy = NormalizeNetSortBy(netPref.SortBy);
            _viewFilter.NetSortDesc = netPref.SortDesc;
        }
    }

    public void ConfigureOffscreenVerification(Point offscreenOrigin, string? webViewUserDataDir = null)
    {
        _offscreenNoActivate = true;
        _verificationTarget = null;
        _offscreenOrigin = offscreenOrigin;
        _offscreenWebViewUserDataDir = string.IsNullOrWhiteSpace(webViewUserDataDir)
            ? null
            : Path.GetFullPath(webViewUserDataDir.Trim());
    }

    internal void ConfigureControlVerification(Point origin, string userDataDir, OffscreenTargetProcess target)
    {
        ConfigureOffscreenVerification(origin, userDataDir);
        _verificationTarget = target;
    }

    private double GetTargetDpiScale(Point? probePoint = null)
    {
        if (_form != null && !_form.IsDisposed && _form.IsHandleCreated)
        {
            try
            {
                uint winDpi = User32Api.GetDpiForWindow(_form.Handle);
                if (winDpi >= 96) return winDpi / 96.0;
            }
            catch
            {
            }
            try
            {
                var pt = new POINT
                {
                    X = _form.Left + Math.Max(1, _form.Width) / 2,
                    Y = _form.Top + Math.Max(1, _form.Height) / 2
                };
                IntPtr hMon = User32Api.MonitorFromPoint(pt, NativeConstants.MONITOR_DEFAULTTONEAREST);
                if (hMon != IntPtr.Zero &&
                    ShcoreApi.GetDpiForMonitor(hMon, NativeConstants.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 &&
                    dpiX >= 96)
                {
                    return dpiX / 96.0;
                }
            }
            catch
            {
            }
            if (_form.DeviceDpi >= 96) return _form.DeviceDpi / 96.0;
        }

        if (probePoint.HasValue)
        {
            try
            {
                var pt = new POINT { X = probePoint.Value.X, Y = probePoint.Value.Y };
                IntPtr hMon = User32Api.MonitorFromPoint(pt, NativeConstants.MONITOR_DEFAULTTONEAREST);
                if (hMon != IntPtr.Zero &&
                    ShcoreApi.GetDpiForMonitor(hMon, NativeConstants.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 &&
                    dpiX >= 96)
                {
                    return dpiX / 96.0;
                }
            }
            catch
            {
            }
        }

        return Math.Max(1.0, User32Api.GetDpiForSystem() / 96.0);
    }

    public void ResizeForVerification(int logicalWidth, int logicalHeight)
    {
        if (_form == null || _form.IsDisposed) return;
        double dpiScale = GetTargetDpiScale(_offscreenOrigin);
        int clientW = (int)Math.Round(logicalWidth * dpiScale);
        int clientH = (int)Math.Round(logicalHeight * dpiScale);
        _form.MinimumSize = new Size(Math.Min(_form.MinimumSize.Width, clientW), Math.Min(_form.MinimumSize.Height, clientH));
        _form.ClientSize = new Size(clientW, clientH);
    }

    public void ApplyThemePalette(NativeThemePalette pal, string effectiveTheme, bool followSystem = false)
    {
        _uiSync.Post(_ =>
        {
            bool canvasChanged = false;
            try
            {
                if (_form != null && !_form.IsDisposed && _form.BackColor != pal.Canvas)
                    _form.BackColor = pal.Canvas;
                if (_state == L2LifecycleState.Active && !_windowMinimized && _webView != null && !_webView.IsDisposed)
                {
                    if (_lastWebViewBackColor != pal.Canvas)
                    {
                        _webView.DefaultBackgroundColor = pal.Canvas;
                        _lastWebViewBackColor = pal.Canvas;
                        canvasChanged = true;
                    }
                    _pendingWebViewBackColor = null;
                }
                else
                {
                    _pendingWebViewBackColor = pal.Canvas;
                }
                _loadingOverlay?.ApplyPalette(pal);
            }
            catch
            {
            }
            _logger.Info("Theme",
                $"ApplyThemePalette effective={effectiveTheme} followSystem={followSystem} canvasChanged={canvasChanged} state={_state} minimized={_windowMinimized}");
            if (followSystem && _state == L2LifecycleState.Active && _webViewReady)
            {
                PostJsonToUi(new { type = "systemThemeChanged", effectiveTheme });
            }
        }, null);
    }

    private void FlushPendingWebViewBackColor()
    {
        if (!_pendingWebViewBackColor.HasValue) return;
        Color pending = _pendingWebViewBackColor.Value;
        if (_state != L2LifecycleState.Active || _windowMinimized || _webView == null || _webView.IsDisposed) return;
        try
        {
            if (_lastWebViewBackColor != pending)
            {
                _webView.DefaultBackgroundColor = pending;
                _lastWebViewBackColor = pending;
            }
            _pendingWebViewBackColor = null;
        }
        catch
        {
        }
    }

    internal ConsoleOpenFeedback? OpenFeedback { get; init; }

    public Task ShowOrActivateAsync(uint? focusPid = null, long focusCreateTime = 0) =>
        OpenConsoleAsync(focusPid, focusCreateTime, null);

    internal Task ShowLoadReviewAsync(long timestampMs) =>
        OpenConsoleAsync(null, 0, null, timestampMs);

    private async Task OpenConsoleAsync(uint? focusPid, long focusCreateTime, BrowserGeneration? retry,
        long reviewTimestampMs = 0, bool activateOnOpen = true)
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            if (_forceClosing || (retry != null && !retry.CanOfferRetry(_generation, _state, _forceClosing)))
                return;
            CancelCloseCheck();
            var dormantPage = _suspension;
            _suspension = null;
            CancelIdleTimer();

            if (reviewTimestampMs > 0)
            {
                _pendingFocusPid = null;
                _pendingFocusCreateTime = 0;
                _pendingReviewTimestampMs = reviewTimestampMs;
            }
            else if (focusPid.HasValue)
            {
                _pendingReviewTimestampMs = 0;
                _pendingFocusPid = focusPid;
                _pendingFocusCreateTime = focusCreateTime;
                if (focusPid.Value > 0)
                {
                    string fKey = focusCreateTime > 0
                        ? $"{focusPid.Value}:{focusCreateTime}"
                        : $"{focusPid.Value}";
                    lock (_filterLock)
                    {
                        _filterRevision++;
                        _viewFilter.SelectedKey = fKey;
                    }
                    if (focusCreateTime > 0)
                    {
                        _sessionSelectedPid = focusPid.Value;
                        _sessionSelectedCreateTime = focusCreateTime;
                    }
                    _engine.SetSelectedProcess(focusPid.Value, focusCreateTime > 0 ? focusCreateTime : null);
                }
            }

            // A failed browser can leave both the form and controller allocated. Do not
            // inspect a disconnected COM object, or use readiness as a liveness check.
            if (_generation.NeedsReplacement(_state,
                    _form is { IsDisposed: false } && _webView is { IsDisposed: false }))
                await DisposeWebViewLockedAsync();

            if (_state == L2LifecycleState.Active && _form != null && !_form.IsDisposed)
            {
                ShowFormRespectingMode(activateOnOpen);
                if (focusPid is > 0) PushCurrentSnapshotImmediate();
                PushPendingFocusIfReady();
                return;
            }

            var resumeSettings = _state == L2LifecycleState.Suspended ? _settingsStore.Load() : null;
            if (resumeSettings != null && dormantPage != null &&
                dormantPage.CanReuse(resumeSettings.HardwareGpuAccel == _browserHardwareAccel) &&
                _webView != null && TryResumeBrowser(_webView, dormantPage.ShouldResume))
            {
                ShowFormRespectingMode(activateOnOpen);
                _windowMinimized = false;
                _state = L2LifecycleState.Active;
                FlushPendingWebViewBackColor();
                if (_webView != null) _webViewReady = true;
                Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
                string activeViewSnap;
                lock (_filterLock) activeViewSnap = _activeView;
                ApplyResolvedSettings(resumeSettings);
                _engine.SetTier1Active(true);
                long epoch = ApplyLiveViewDemand(activeViewSnap);
                RestoreNetworkDemand();
                PostJsonToUi(new { type = "lifecycle", state = "active", isPaused = _engine.IsPaused });
                PushReadyIconsSnapshot();
                PushUpdateSession(_generation);
                NotifyExternalSettingsChanged(resumeSettings, _engine.IsPaused);
                ResumeAutoStartUpdates();
                if (_generation.GovernanceDirty)
                {
                    _generation.GovernanceDirty = false;
                    PushGovernanceState();
                }
                NotifyGovernanceObservationChanged(force: true);
                if (resumeSettings.ThemeFollowMode == "system")
                    PostJsonToUi(new { type = "systemThemeChanged", effectiveTheme = SystemThemeHelper.ResolveEffectiveTheme(resumeSettings) });
                if (epoch != 0)
                {
                    PrimeHardwareSensorsAndPushAsync(epoch);
                }
                else
                {
                    PushCurrentSnapshotImmediate();
                }
                PushPendingFocusIfReady();
                return;
            }

            if (_state is L2LifecycleState.Disposing or L2LifecycleState.WaitingBrowserExit)
            {
                await WaitForBrowserExitLockedAsync();
            }

            // A disconnected controller may reject Resume before ProcessFailed arrives.
            if (_state == L2LifecycleState.Suspended) await DisposeWebViewLockedAsync();
            if (!_forceClosing) await InitializeFreshWebViewLockedAsync(activateOnOpen);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private bool TryResumeBrowser(WebView2 view, bool rendererSuspended)
    {
        try
        {
            var core = view.CoreWebView2;
            if (core == null) return false;
            // A successful Resume also restores the memory target. Otherwise
            // undo any Low hint left by an earlier taskbar minimization.
            if (rendererSuspended) core.Resume();
            else SetMemoryTarget(view, CoreWebView2MemoryUsageTargetLevel.Normal);
            view.Visible = true;
            return !_generation.Failed;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            _logger.Warn("WebView2", $"Resume failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> WaitUiReadyAsync(int timeoutMs = 15000)
    {
        var generation = _generation;
        var tcs = _uiReadyTcs;
        if (tcs == null) return false;
        var winner = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        return winner == tcs.Task && tcs.Task.Result && generation.CanDeliverTo(_generation)
            && _state == L2LifecycleState.Active;
    }

    public async Task<string> EvaluateScriptAsync(string js)
    {
        if (_webView?.CoreWebView2 == null) return "";
        return await _webView.CoreWebView2.ExecuteScriptAsync(js);
    }

    public async Task<byte[]> CaptureScreenshotPngAsync()
    {
        if (_webView?.CoreWebView2 == null)
            throw new InvalidOperationException("WebView2 is not active.");
        string json = await _webView.CoreWebView2.CallDevToolsProtocolMethodAsync(
            "Page.captureScreenshot", "{\"format\":\"png\"}");
        using var doc = JsonDocument.Parse(json);
        string b64 = doc.RootElement.GetProperty("data").GetString() ?? "";
        return Convert.FromBase64String(b64);
    }

    public void PushFastFrame(FastTelemetrySnapshot fast)
    {
        var generation = _generation;
        var slot = generation.Fast;
        bool canPush = (_state == L2LifecycleState.Active && _webViewReady) || OutboundMessageObserverForTest != null;
        if (!canPush || _windowMinimized || IsReplayActive || _engine.IsPaused)
            return;
        string activeView;
        long revision;
        bool hasInspector;
        lock (_filterLock)
        {
            revision = _filterRevision;
            activeView = _activeView;
            hasInspector = !string.IsNullOrEmpty(_viewFilter.SelectedKey);
        }
        // Only the overview and hardware pages render fast charts. An open
        // inspector consumes PID rates independently of the active page.
        if (!hasInspector && activeView is not ("overview" or "hardware"))
            return;
        if (!slot.TryBuild())
            return;

        try
        {
            if (activeView == "overview")
            {
                var (disk, network) = OverviewDevices(fast.Disk, fast.Network);
                fast = fast with { Disk = disk, Network = network, DetailsOmitted = true };
            }
            else if (!hasInspector && activeView == "hardware" && fast.PidNetRates != null)
                fast = fast with { PidNetRates = null, PidNetCreateTimes = null };
            string json = JsonSerializer.Serialize(new { type = "telemetry.fast", activeView, data = fast }, JsonOpts);
            PostRawJsonToUi(json, generation, revision, live: slot);
        }
        catch
        {
        }
        finally
        {
            slot.EndBuild();
        }
    }

    public void PushPauseState(bool isPaused)
    {
        if ((_state == L2LifecycleState.Active && _webViewReady) || OutboundMessageObserverForTest != null)
        {
            PostJsonToUi(new { type = "telemetry.paused", isPaused });
            NotifyGovernanceObservationChanged(force: true);
        }
    }

    public void PushLiveFrame(FullCapturedFrame frame)
    {
        _ = PushLiveFrameInternalAsync(frame);
    }

    internal Task PushLiveFrameForTestAsync(FullCapturedFrame frame) =>
        PushLiveFrameInternalAsync(frame) ?? Task.CompletedTask;

    private Task? PushLiveFrameInternalAsync(FullCapturedFrame frame)
    {
        var generation = _generation;
        var slot = generation.Full;
        bool canPush = (_state == L2LifecycleState.Active && _webViewReady) || OutboundMessageObserverForTest != null;
        if (!canPush || _windowMinimized || IsReplayActive || _engine.IsPaused)
            return null;
        if (!slot.TryBuild())
            return null;

        long revision;
        TelemetryViewFilterSnapshot filterSnap;
        HashSet<string>? visibleCols;
        lock (_filterLock)
        {
            revision = _filterRevision;
            filterSnap = CloneFilterSnapshot(clearResetFlag: true);
            visibleCols = filterSnap.ActiveView == "overview" ? CloneVisibleProcessCols() : null;
        }

        return Task.Run(() =>
        {
            try
            {
                bool stillCanPush = (_state == L2LifecycleState.Active && _webViewReady) || OutboundMessageObserverForTest != null;
                if (!stillCanPush || _windowMinimized || IsReplayActive || _engine.IsPaused)
                    return;
                int suspendedCount = _processCtrl.GetCachedSuspendedCount() > 0
                    ? _processCtrl.GetAliveSuspendedLedger(frame.AllProcesses, frame.ProcessScanStartTicks).Count
                    : 0;
                var snap = _engine.BuildSnapshot(filterSnap, 0, suspendedCount);
                snap = EnrichSnapshotIcons(snap, frame.AllProcesses);
                long lastTlVer = Interlocked.Read(ref _lastPushedTimelineVersion);
                bool timelineUnchanged = lastTlVer >= 0 && snap.TimelineVersion == lastTlVer;
                var slimSnap = SlimLiveSnapshot(snap, filterSnap, visibleCols, timelineUnchanged);
                string activeView = filterSnap.ActiveView;
                string json = timelineUnchanged
                    ? JsonSerializer.Serialize(new { type = "telemetry", activeView, data = slimSnap, timelineUnchanged = true }, JsonOpts)
                    : JsonSerializer.Serialize(new { type = "telemetry", activeView, data = slimSnap }, JsonOpts);
                if (!generation.CanDeliverTo(_generation) || _windowMinimized || _engine.IsPaused || IsReplayActive || ActiveView != activeView)
                    return;
                PostRawJsonToUi(json, generation, revision, timelineUnchanged ? null : snap.TimelineVersion, live: slot);
                if (IsGovernanceObservationActive)
                    PushGovernanceObservationFromFrame(frame, force: false);
                ScheduleHeapCompaction(force: false);
            }
            catch
            {
            }
            finally
            {
                slot.EndBuild();
            }
        });
    }

    // Both push lanes omit only device rows. Keep aggregates, connection
    // details and inspector focus intact, without mutating the captured frame.
    private static (DiskTelemetry, NetworkTelemetry) OverviewDevices(DiskTelemetry disk, NetworkTelemetry network) =>
        (disk.Drives.Count == 0 && disk.PhysicalDisks == null
            ? disk
            : disk with { Drives = Array.Empty<DiskDriveTelemetry>(), PhysicalDisks = null },
         network.Adapters.Count == 0 ? network : network with { Adapters = Array.Empty<NetworkAdapterTelemetry>() });

    internal static TelemetrySnapshot SlimLiveSnapshot(
        TelemetrySnapshot snap,
        TelemetryViewFilterSnapshot filterSnap,
        IReadOnlySet<string>? visibleCols,
        bool timelineUnchanged)
    {
        var timelineOut = timelineUnchanged ? Array.Empty<HistoryTickSummary>() : snap.Timeline;
        bool isOverview = string.Equals(filterSnap.ActiveView, "overview", StringComparison.OrdinalIgnoreCase);

        // Non-overview snapshots are already projected directly from the full
        // capture by the engine; never filter an overview result a second time.
        if (!isOverview || snap.IsReplay)
            return timelineUnchanged ? snap with { Timeline = timelineOut } : snap;

        ArgumentNullException.ThrowIfNull(visibleCols);
        var (diskOut, netOut) = OverviewDevices(snap.Disk, snap.Network);
        if (netOut.Connections.Count > 0 &&
            ((string.IsNullOrEmpty(filterSnap.SelectedKey) && netOut.Focus == null) ||
             netOut.Focus is { Connections: not null }))
        {
            netOut = netOut with { Connections = Array.Empty<NetworkConnectionEntry>() };
        }

        bool keepExePath = visibleCols.Contains("exePath");
        bool keepPublisher = visibleCols.Contains("publisher");
        bool keepDescription = visibleCols.Contains("description");

        IReadOnlyList<ProcessEntry> procsOut = snap.Processes;
        if (!(keepExePath && keepPublisher && keepDescription) && snap.Processes.Count > 0)
        {
            var slimList = new List<ProcessEntry>(snap.Processes.Count);
            string? selectedKey = snap.SelectedProcess?.Key ?? filterSnap.SelectedKey;
            for (int i = 0; i < snap.Processes.Count; i++)
            {
                var p = snap.Processes[i];
                if (!string.IsNullOrEmpty(selectedKey) && string.Equals(p.Key, selectedKey, StringComparison.Ordinal))
                {
                    slimList.Add(p);
                    continue;
                }

                bool stripExe = !keepExePath && p.ExePath.Length > 0;
                bool stripPub = !keepPublisher && p.Publisher.Length > 0;
                bool stripDesc = !keepDescription && p.Description.Length > 0;
                if (stripExe || stripPub || stripDesc)
                {
                    slimList.Add(p with
                    {
                        ExePath = keepExePath ? p.ExePath : "",
                        Publisher = keepPublisher ? p.Publisher : "",
                        Description = keepDescription ? p.Description : ""
                    });
                }
                else
                {
                    slimList.Add(p);
                }
            }
            procsOut = slimList;
        }

        return snap with
        {
            Disk = diskOut,
            Network = netOut,
            DetailsOmitted = true,
            Processes = procsOut,
            Timeline = timelineOut
        };
    }

    private HashSet<string> CloneVisibleProcessCols()
    {
        lock (_filterLock)
        {
            return new HashSet<string>(_visibleProcessCols, StringComparer.OrdinalIgnoreCase);
        }
    }

    private static HashSet<string> BuildVisibleProcessCols(TablePref? pref)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (pref != null && pref.Columns.Count > 0)
        {
            foreach (var c in pref.Columns)
            {
                if (c != null && c.Visible && !string.IsNullOrWhiteSpace(c.Id))
                    set.Add(c.Id.Trim());
            }
        }
        if (set.Count == 0)
        {
            foreach (string col in DefaultVisibleProcessColumns)
                set.Add(col);
        }
        return set;
    }

    private static bool IsAnySlimmedColumnRevealed(IReadOnlySet<string> prevCols, IReadOnlySet<string> nextCols)
    {
        foreach (string col in SlimmedProcessColumns)
        {
            if (!prevCols.Contains(col) && nextCols.Contains(col))
                return true;
        }
        return false;
    }

    private TelemetryViewFilterSnapshot CloneFilterSnapshot(bool clearResetFlag)
    {
        lock (_filterLock)
        {
            var snap = new TelemetryViewFilterSnapshot(
                Category: _viewFilter.Category ?? "all",
                Search: _viewFilter.Search ?? "",
                SortBy: _viewFilter.SortBy ?? "cpu",
                SortDesc: _viewFilter.SortDesc,
                ClusterFilter: _viewFilter.ClusterFilter ?? "all",
                CoreFilterIndex: _viewFilter.CoreFilterIndex ?? -1,
                MaxRows: _viewFilter.MaxRows,
                ActiveView: _activeView ?? "overview",
                PinnedKeys: _viewFilter.PinnedKeys.Count == 0
                    ? Array.Empty<string>()
                    : _viewFilter.PinnedKeys.ToArray(),
                ResetStabilizer: _viewFilter.ResetStabilizer,
                SelectedKey: _viewFilter.SelectedKey,
                NetDomain: _viewFilter.NetDomain ?? "ALL",
                NetSearch: _viewFilter.NetSearch ?? "",
                NetSortBy: _viewFilter.NetSortBy ?? "downBytesSec",
                NetSortDesc: _viewFilter.NetSortDesc,
                IncludeCpuHist: _viewFilter.IncludeCpuHist,
                LocateKey: _viewFilter.LocateKey);
            if (clearResetFlag)
                _viewFilter.ResetStabilizer = false;
            return snap;
        }
    }

    public Task SuspendToTrayAsync() =>
        SuspendToTrayAsync(ClosePlan.ForWindow(_settingsStore.Load(), _browserHardwareAccel));

    private async Task SuspendToTrayAsync(ClosePlan plan)
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            if (_state != L2LifecycleState.Active) return;

            StopBrowserDelivery();
            DismissLoadingOverlay();
            _windowMinimized = false;
            CaptureFormGeometry(debouncePersist: false);
            // WinForms inherits visibility from the parent. Hiding the form
            // first can suppress the child's visibility notification while
            // WebView2 still considers the page visible and refuses to sleep.
            try
            {
                if (_webView is { IsDisposed: false }) _webView.Visible = false;
            }
            catch (Exception ex) when (IsVisibilityError(ex))
            {
                _logger.Warn("WebView2", $"Unable to hide controller (0x{ex.HResult:X8}).");
            }
            if (_form is { IsDisposed: false }) _form.Hide();
            var page = _suspension = new ConsoleSuspension();
            _engine.SetTier1Active(false);
            _engine.SetNetworkFocus(null, 0);
            PostJsonToUi(new { type = "lifecycle", state = "paused", suspensionId = page.Id,
                focusEpoch = _engine.NetworkFocusEpoch });
            _engine.SetPortSearchActive(false);
            SetHardwareViewState(false);

            // Wait for the page to flush pending writes AND see the visibility
            // change. Neither a missing page nor an old engine may stall closing.
            await Task.WhenAny(page.Acknowledged, Task.Delay(250));
            // Synchronous shutdown pumps the STA without taking _lifecycleGate.
            if (_forceClosing || !ReferenceEquals(_suspension, page)) return;
            FlushPendingWorkspaceState();

            // The edit check covered this close plan, not a preference write
            // that might have arrived while waiting for the hidden receipt.
            bool retain = plan.Reason is "retain" or "timed";
            if (retain && !_generation.Failed && _webView is { IsDisposed: false })
            {
                SetMemoryTarget(_webView, CoreWebView2MemoryUsageTargetLevel.Low);
                try
                {
                    if (_webView.CoreWebView2 is { } core)
                    {
                        page.SuspendAccepted = await _generation.RequestSuspendAsync(
                            core.TrySuspendAsync, WakeAfterLateSuspend, LogLateSuspendFailure);
                        page.AwaitingRuntime = page.SuspendAccepted == null;
                    }
                }
                catch (Exception ex) when (IsVisibilityError(ex))
                {
                    // Unsupported or temporarily unavailable: keep the draft
                    // and the chosen release policy even if scripts can't sleep.
                    _logger.Warn("WebView2", $"Unable to suspend renderer (0x{ex.HResult:X8}).");
                }
                if (_forceClosing || !ReferenceEquals(_suspension, page)) return;
            }

            _state = L2LifecycleState.Suspended;
            if (_generation.Failed || !retain)
            {
                await DisposeWebViewLockedAsync();
            }
            else
            {
                ScheduleHeapCompaction(force: true);
                if (plan.Seconds > 0)
                {
                    StartIdleTimer(plan.Seconds);
                }
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private void WakeAfterLateSuspend(BrowserGeneration owner)
    {
        if (!owner.ShouldWakeLate(_generation, _state, _suspension, _forceClosing)) return;
        if (_webView is { IsDisposed: false, CoreWebView2: { } core } && core.IsSuspended)
        {
            core.Resume();
            if (_windowMinimized) SetMemoryTarget(_webView, CoreWebView2MemoryUsageTargetLevel.Low);
        }
    }

    private void LogLateSuspendFailure(Exception ex) =>
        _logger.Warn("WebView2", $"Renderer sleep completed late (0x{ex.HResult:X8}).");

    internal async Task<bool> ReleaseFromTrayAsync(ConsoleSuspension requested, bool discardEdits)
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            if (!requested.CanRelease(SuspendedPage, discardEdits)) return false;
            await DisposeWebViewLockedAsync();
            return true;
        }
        finally { _lifecycleGate.Release(); }
    }

    public async Task DisposeWebViewAsync()
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            await DisposeWebViewLockedAsync();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public void DisposeSyncWithBrowserWait()
    {
        // Executed on WinForms STA UI thread during app exit.
        // Never call Task.GetAwaiter().GetResult() on a captured UI SynchronizationContext (causes STA deadlock).
        _forceClosing = true;
        _suspension = null;
        StopBrowserDelivery();
        DismissLoadingOverlay();
        _windowMinimized = false;
        CancelIdleTimer();
        CaptureFormGeometry(debouncePersist: false);
        FlushPendingWorkspaceState();
        CancelWorkspaceDebounceTimer();
        _engine.SetTier1Active(false);
        _engine.SetNetworkFocus(null, 0);
        SetHardwareViewState(false);

        if (_state == L2LifecycleState.Unloaded && _webView == null && _form == null)
        {
            _iconCache.IconsReady -= OnIconsReady;
            _iconCache.Dispose();
            return;
        }

        _state = L2LifecycleState.Disposing;
        _lastWebViewBackColor = null;
        _pendingWebViewBackColor = null;
        uint pidToWait = _browserPid;
        var exitTcs = _browserExitTcs;

        if (_webView != null)
        {
            try { _webView.Dispose(); } catch { }
            _webView = null;
        }

        if (_form != null)
        {
            _form.FormClosing -= OnFormClosing;
            try
            {
                if (!_form.IsDisposed)
                {
                    _form.Hide();
                    _form.Dispose();
                }
            }
            catch { }
            _form = null;
        }
        DisposeFormIcon();

        _state = L2LifecycleState.WaitingBrowserExit;

        // Pump STA messages briefly while waiting for BrowserProcessExited COM event or PID exit (zero deadlock)
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 3500)
        {
            bool eventDone = exitTcs == null || exitTcs.Task.IsCompleted;
            bool pidAlive = IsPidAlive(pidToWait);
            if (eventDone && !pidAlive) break;
            Application.DoEvents();
            Thread.Sleep(40);
        }

        if (_env != null)
        {
            _env.BrowserProcessExited -= OnBrowserProcessExited;
            _env = null;
        }

        _browserPid = 0;
        _engine.ClearReplayPin();
        _engine.SetOwnedWebViewBrowserPid(0);
        ActiveGovernanceEngine?.RegisterOwnedWebViewTree(0, Array.Empty<(uint, long)>());
        _state = L2LifecycleState.Unloaded;
        _iconCache.IconsReady -= OnIconsReady;
        _iconCache.Dispose();
        _logger.Info("WebView2", $"Sync shutdown released controller for browserPid={pidToWait}.");
    }

    private void PushReadyIconsSnapshot()
    {
        if ((_state != L2LifecycleState.Active || !_webViewReady || _windowMinimized) && OutboundMessageObserverForTest == null)
            return;
        var readyKeys = _iconCache.GetReadyKeysSnapshot();
        if (readyKeys.Count == 0) return;
        try
        {
            PostJsonToUi(new { type = "icons.ready", keys = readyKeys }, _generation);
        }
        catch
        {
        }
    }

    private void OnIconsReady(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0) return;
        if ((_state != L2LifecycleState.Active || !_webViewReady || _windowMinimized) && OutboundMessageObserverForTest == null)
            return;
        try
        {
            PostJsonToUi(new { type = "icons.ready", keys }, _generation);
        }
        catch
        {
        }
    }

    internal string? RegisterIconKey(string? exePath) =>
        _iconCache.RegisterAndQuery(exePath, out _);

    private void HandleAppIconResourceRequest(CoreWebView2WebResourceRequestedEventArgs e, Uri uri)
    {
        if (_env == null) return;
        const string noStoreHeaders = "Content-Type: text/plain; charset=utf-8\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store";

        if (!string.Equals(e.Request.Method, "GET", StringComparison.OrdinalIgnoreCase))
        {
            e.Response = _env.CreateWebResourceResponse(new MemoryStream(Array.Empty<byte>(), false), 405, "Method Not Allowed", noStoreHeaders);
            return;
        }

        string query = uri.Query;
        if (query.Length != 19 || !query.StartsWith("?k=", StringComparison.Ordinal) ||
            !AppIconCacheService.IsValidIconKey(query.AsSpan(3).ToString()))
        {
            e.Response = _env.CreateWebResourceResponse(new MemoryStream(Array.Empty<byte>(), false), 400, "Bad Request", noStoreHeaders);
            return;
        }

        string key = query[3..];
        if (_iconCache.TryGetCachedPng(key, out byte[]? png) && png is { Length: > 0 })
        {
            const string okHeaders = "Content-Type: image/png\r\nX-Content-Type-Options: nosniff\r\nCache-Control: private, max-age=3600";
            e.Response = _env.CreateWebResourceResponse(new MemoryStream(png, writable: false), 200, "OK", okHeaders);
        }
        else
        {
            e.Response = _env.CreateWebResourceResponse(new MemoryStream(Array.Empty<byte>(), false), 204, "No Content", noStoreHeaders);
        }
    }

    internal TelemetrySnapshot EnrichSnapshotIcons(TelemetrySnapshot snap, IReadOnlyList<ProcessEntry>? allProcesses)
    {
        if (snap.IsReplay) return snap;

        var sourceProcs = allProcesses is { Count: > 0 } ? allProcesses : _engine.GetLatestRawFrame()?.AllProcesses;
        Dictionary<(uint Pid, long CreateTime), string>? pathByIdentity = null;

        string? LookupPathByIdentity(uint pid, long ct)
        {
            if (pid == 0 || ct <= 0 || sourceProcs == null || sourceProcs.Count == 0) return null;
            if (pathByIdentity == null)
            {
                pathByIdentity = new Dictionary<(uint, long), string>(sourceProcs.Count);
                for (int i = 0; i < sourceProcs.Count; i++)
                {
                    var p = sourceProcs[i];
                    if (p.Pid > 0 && p.CreateTime > 0 && p.ExePath.Length > 0)
                        pathByIdentity[(p.Pid, p.CreateTime)] = p.ExePath;
                }
            }
            return pathByIdentity.TryGetValue((pid, ct), out string? ep) ? ep : null;
        }

        IReadOnlyList<ProcessEntry> procsOut = snap.Processes;
        if (snap.Processes.Count > 0)
        {
            List<ProcessEntry>? patched = null;
            for (int i = 0; i < snap.Processes.Count; i++)
            {
                var p = snap.Processes[i];
                string? ik = p.IconKey ?? RegisterIconKey(p.ExePath);
                if (ik != p.IconKey)
                {
                    patched ??= new List<ProcessEntry>(snap.Processes);
                    patched[i] = p with { IconKey = ik };
                }
            }
            if (patched != null) procsOut = patched;
        }

        ProcessEntry? selectedOut = snap.SelectedProcess;
        if (selectedOut != null && selectedOut.IconKey == null)
        {
            string? ep = selectedOut.ExePath.Length > 0
                ? selectedOut.ExePath
                : LookupPathByIdentity(selectedOut.Pid, selectedOut.CreateTime);
            string? ik = RegisterIconKey(ep);
            if (ik != null) selectedOut = selectedOut with { IconKey = ik };
        }

        NetworkTelemetry netOut = snap.Network;
        if (netOut.Connections.Count > 0)
        {
            List<NetworkConnectionEntry>? patchedConns = null;
            for (int i = 0; i < netOut.Connections.Count; i++)
            {
                var c = netOut.Connections[i];
                if (c.IconKey != null) continue;
                string? ik = RegisterIconKey(LookupPathByIdentity(c.Pid, c.CreateTime));
                if (ik != null)
                {
                    patchedConns ??= new List<NetworkConnectionEntry>(netOut.Connections);
                    patchedConns[i] = c with { IconKey = ik };
                }
            }
            if (patchedConns != null) netOut = netOut with { Connections = patchedConns };
        }

        if (netOut.Focus is { Connections: { Count: > 0 } focusConns })
        {
            List<NetworkConnectionEntry>? patchedFocusConns = null;
            for (int i = 0; i < focusConns.Count; i++)
            {
                var c = focusConns[i];
                if (c.IconKey != null) continue;
                string? ik = RegisterIconKey(LookupPathByIdentity(c.Pid, c.CreateTime));
                if (ik != null)
                {
                    patchedFocusConns ??= new List<NetworkConnectionEntry>(focusConns);
                    patchedFocusConns[i] = c with { IconKey = ik };
                }
            }
            if (patchedFocusConns != null)
                netOut = netOut with { Focus = netOut.Focus with { Connections = patchedFocusConns } };
        }

        GpuTelemetry gpuOut = snap.Gpu;
        if (gpuOut.Processes.Count > 0)
        {
            List<GpuProcessEntry>? patchedGpu = null;
            for (int i = 0; i < gpuOut.Processes.Count; i++)
            {
                var g = gpuOut.Processes[i];
                if (g.IconKey != null) continue;
                string? ik = RegisterIconKey(LookupPathByIdentity(g.Pid, g.CreateTime));
                if (ik != null)
                {
                    patchedGpu ??= new List<GpuProcessEntry>(gpuOut.Processes);
                    patchedGpu[i] = g with { IconKey = ik };
                }
            }
            if (patchedGpu != null) gpuOut = gpuOut with { Processes = patchedGpu };
        }

        if (ReferenceEquals(procsOut, snap.Processes) &&
            ReferenceEquals(selectedOut, snap.SelectedProcess) &&
            ReferenceEquals(netOut, snap.Network) &&
            ReferenceEquals(gpuOut, snap.Gpu))
        {
            return snap;
        }

        return snap with
        {
            Processes = procsOut,
            SelectedProcess = selectedOut,
            Network = netOut,
            Gpu = gpuOut
        };
    }

    private static bool IsPidAlive(uint pid)
    {
        if (pid == 0) return false;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    internal static string BuildWebViewBrowserArguments(bool hardwareGpuAccel)
    {
        const string commonArgs =
            "--disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection,BackForwardCache,Translate,OptimizationHints,MediaRouter,AutofillServerCommunication,HeavyAdIntervention,InterestFeedContentSuggestions,PaintHolding " +
            "--disable-extensions --disable-background-networking --disable-component-update --disable-sync --disable-default-apps " +
            "--disable-domain-reliability --metrics-recording-only --no-first-run --disk-cache-size=1 --media-cache-size=1 " +
            "--js-flags=\"--optimize-for-size --max-old-space-size=128\"";

        return hardwareGpuAccel
            ? commonArgs + " --disable-gpu-shader-disk-cache"
            : "--disable-gpu --disable-gpu-compositing " + commonArgs;
    }

    private async Task InitializeFreshWebViewLockedAsync(bool activateOnOpen = true)
    {
        var generation = _generation = new BrowserGeneration();
        _webViewReady = false;
        _windowMinimized = false;
        _lastWebViewBackColor = null;
        _pendingWebViewBackColor = null;
        // A new renderer starts live. Only resume of the same DOM keeps its cursor.
        lock (_filterLock)
        {
            Volatile.Write(ref _replayTimestampMs, 0);
            _replayOffsetSec = 0;
            _viewFilter.LocateKey = null;
        }
        _engine.ClearReplayPin();
        Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
        _state = L2LifecycleState.Initializing;
        _uiReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            var settings = _settingsStore.Load();
            string effectiveTheme = SystemThemeHelper.ResolveEffectiveTheme(settings);
            var pal = DesignTokenPaletteLoader.Load(_assets, settings.Palette, effectiveTheme, settings.A11y);

            var initialPoint = _offscreenOrigin ?? Cursor.Position;
            double dpiScale = GetTargetDpiScale(initialPoint);
            var wa = Screen.FromPoint(initialPoint).WorkingArea;
            int targetClientW = (int)Math.Round(1440 * dpiScale);
            int targetClientH = (int)Math.Round(900 * dpiScale);
            if (!_offscreenNoActivate)
            {
                targetClientW = Math.Min(targetClientW, (int)(wa.Width * 0.94));
                targetClientH = Math.Min(targetClientH, (int)(wa.Height * 0.94));
            }
            else
            {
                targetClientW = Math.Clamp(targetClientW, 1440, 2880);
                targetClientH = Math.Clamp(targetClientH, 900, 1840);
            }

            var minimum = ConsoleWindowForm.MinimumForScreen(dpiScale, wa);

            _form = new ConsoleWindowForm(_offscreenNoActivate)
            {
                Text = "核鉴 · CoreSpec 系统资源与进程控制台",
                StartPosition = _offscreenOrigin.HasValue ? FormStartPosition.Manual : FormStartPosition.CenterScreen,
                BackColor = pal.Canvas
            };

            if (_offscreenOrigin.HasValue)
            {
                _form.Location = _offscreenOrigin.Value;
                _form.ClientSize = new Size(targetClientW, targetClientH);
                _form.MinimumSize = minimum;
            }
            else if (TryGetRestoredWindowBounds(settings, out var restoredBounds, out bool restoredMax))
            {
                var targetCenter = new Point(
                    restoredBounds.X + restoredBounds.Width / 2,
                    restoredBounds.Y + restoredBounds.Height / 2);
                double targetDpiScale = GetTargetDpiScale(targetCenter);
                var targetWa = Screen.FromPoint(targetCenter).WorkingArea;
                var targetMinimum = ConsoleWindowForm.MinimumForScreen(targetDpiScale, targetWa);
                restoredBounds.Width = Math.Max(restoredBounds.Width, targetMinimum.Width);
                restoredBounds.Height = Math.Max(restoredBounds.Height, targetMinimum.Height);
                restoredBounds.X = Math.Min(restoredBounds.X, targetWa.Right - restoredBounds.Width);
                restoredBounds.Y = Math.Min(restoredBounds.Y, targetWa.Bottom - restoredBounds.Height);

                _form.StartPosition = FormStartPosition.Manual;
                _form.MinimumSize = targetMinimum;
                _form.Bounds = restoredBounds;
                _lastValidNormalBounds = restoredBounds;
                _lastWindowMaximized = restoredMax;
                if (restoredMax)
                    _form.WindowState = FormWindowState.Maximized;
            }
            else
            {
                _form.ClientSize = new Size(targetClientW, targetClientH);
                _form.MinimumSize = minimum;
            }

            try
            {
                DisposeFormIcon();
                _formIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "");
                if (_formIcon != null) _form.Icon = _formIcon;
            }
            catch
            {
            }

            _form.FormClosing += OnFormClosing;
            _form.Move += (_, _) => CaptureFormGeometry(debouncePersist: true);
            _form.Resize += (_, _) =>
            {
                CaptureFormGeometry(debouncePersist: true);
                HandleFormResizeState();
            };

            ShowFormRespectingMode(activateOnOpen);
            if (!_offscreenNoActivate)
            {
                AttachLoadingOverlay(_form, pal, settings.ReducedMotion);
                UpdateLoadingOverlayStatus("正在初始化界面运行环境…");
            }

            _browserHardwareAccel = settings.HardwareGpuAccel;
            string browserArgs = BuildWebViewBrowserArguments(_browserHardwareAccel);

            string userDataDir = _offscreenWebViewUserDataDir ?? AppPaths.GetWebView2UserDataDir(_engine.IsElevated);
            Directory.CreateDirectory(userDataDir);
            var envOpts = new CoreWebView2EnvironmentOptions(browserArgs)
            {
                EnableTrackingPrevention = false,
                AreBrowserExtensionsEnabled = false
            };

            CoreWebView2 core;
            var govEngine = ActiveGovernanceEngine;
            govEngine?.BeginOwnedWebViewInit();
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null, userDataDir, envOpts);
                if (_forceClosing || _form == null || _form.IsDisposed) return;
                _env = environment;

                _browserExitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _env.BrowserProcessExited += OnBrowserProcessExited;

                UpdateLoadingOverlayStatus("正在启动主控台引擎…");
                _webView = new WebView2
                {
                    Dock = DockStyle.Fill,
                    DefaultBackgroundColor = pal.Canvas
                };
                _lastWebViewBackColor = pal.Canvas;
                _form.Controls.Add(_webView);
                _loadingOverlay?.SyncToHost(_form);

                await _webView.EnsureCoreWebView2Async(_env);
                if (_forceClosing) return;
                if (_browserExitTcs.Task.IsCompleted)
                    throw new InvalidOperationException("主控台浏览器在初始化完成前已退出。");
                core = _webView.CoreWebView2;

                _browserPid = core.BrowserProcessId;
                var ownedTree = _engine.SetOwnedWebViewBrowserPidAndSnapshotTree(_browserPid);
                govEngine?.RegisterOwnedWebViewTree(_browserPid, ownedTree);
            }
            finally
            {
                govEngine?.EndOwnedWebViewInit();
            }
            _logger.Info("WebView2", $"Initialized browserPid={_browserPid} gpuAccel={settings.HardwareGpuAccel}");

            // Strict security hardening & low-overhead WebView2 settings
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsReputationCheckingRequired = false;
            core.Settings.IsPinchZoomEnabled = false;
            core.Settings.IsSwipeNavigationEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.IsBuiltInErrorPageEnabled = false;

            if (_verificationTarget != null)
            {
                await core.AddScriptToExecuteOnDocumentCreatedAsync(OffscreenVerification.ReadScript());
                if (_forceClosing || !ReferenceEquals(generation, _generation)) return;
                if (_browserExitTcs.Task.IsCompleted)
                    throw new InvalidOperationException("主控台浏览器在离屏验收初始化期间退出。");
            }

            UpdateLoadingOverlayStatus("正在加载监控面板与实时遥测…");
            core.AddWebResourceRequestedFilter(VirtualOrigin + "/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += (_, _) =>
            {
                if (!ReferenceEquals(generation, _generation)) return;
                StartLoadingOverlayFallbackTimer();
            };
            core.NewWindowRequested += (_, e) => { e.Handled = true; };
            core.WebMessageReceived += (sender, e) =>
            {
                if (generation.CanDeliverTo(_generation) &&
                    _state is L2LifecycleState.Active or L2LifecycleState.Suspended)
                    OnWebMessageReceived(sender, e);
            };
            core.ProcessFailed += (_, e) =>
            {
                if (!ReferenceEquals(generation, _generation)) return;
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    MarkBrowserFailed(generation);
                _logger.Error("WebView2", $"ProcessFailed kind={e.ProcessFailedKind}");
            };

            _state = L2LifecycleState.Active;
            FlushPendingWebViewBackColor();
            _webViewReady = _webView != null && !_webView.IsDisposed && _webView.CoreWebView2 != null;
            string activeViewSnap;
            lock (_filterLock) activeViewSnap = _activeView;
            _engine.SetTier1Active(true);
            // ui.ready owns the one initial sensor preview; the page may fail to load.
            SetSamplingView(activeViewSnap);

            core.Navigate(VirtualOrigin + "/index.html");
        }
        catch (Exception ex)
        {
            StopBrowserDelivery();
            DismissLoadingOverlay();
            _engine.SetTier1Active(false);
            _engine.SetNetworkFocus(null, 0);
            SetHardwareViewState(false);
            _logger.Error("WebView2", $"Initialization failed, rolling back to Unloaded: {ex.Message}");
            _uiReadyTcs?.TrySetResult(false);
            if (_webView != null)
            {
                try { _webView.Dispose(); } catch { }
                _webView = null;
            }
            if (_form != null)
            {
                _form.FormClosing -= OnFormClosing;
                try { if (!_form.IsDisposed) _form.Dispose(); } catch { }
                _form = null;
            }
            DisposeFormIcon();
            if (_env != null)
            {
                _env.BrowserProcessExited -= OnBrowserProcessExited;
                _env = null;
            }
            _browserPid = 0;
            _lastWebViewBackColor = null;
            _pendingWebViewBackColor = null;
            _engine.ClearReplayPin();
            _engine.SetOwnedWebViewBrowserPid(0);
            ActiveGovernanceEngine?.RegisterOwnedWebViewTree(0, Array.Empty<(uint, long)>());
            _state = L2LifecycleState.Unloaded;
            throw;
        }
    }

    private void ShowFormRespectingMode(bool activate = true)
    {
        if (_form == null || _form.IsDisposed) return;
        if (_offscreenNoActivate)
        {
            if (_offscreenOrigin.HasValue) _form.Location = _offscreenOrigin.Value;
            if (!_form.IsHandleCreated) _ = _form.Handle;
            User32Api.ShowWindow(_form.Handle, NativeConstants.SW_SHOWNOACTIVATE);
        }
        else if (!activate)
        {
            if (!_form.IsHandleCreated) _ = _form.Handle;
            User32Api.ShowWindow(_form.Handle, NativeConstants.SW_SHOWNOACTIVATE);
        }
        else
        {
            if (!_form.Visible) _form.Show();
            if (_form.WindowState == FormWindowState.Minimized)
                _form.WindowState = FormWindowState.Normal;
            _form.Activate();
        }
    }

    private async void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_forceClosing || e.CloseReason == CloseReason.WindowsShutDown)
        {
            CancelCloseCheck();
            CaptureFormGeometry(debouncePersist: false);
            FlushPendingWorkspaceState();
            return;
        }

        e.Cancel = true;
        try
        {
            await CloseFromWindowAsync();
        }
        catch (Exception ex)
        {
            _logger.Warn("WebView2", $"Window close failed: {ex.GetType().Name} (0x{ex.HResult:X8})");
            CloseNotice?.Invoke("主控台关闭未完成，请稍后重试。");
        }
    }

    internal static bool IsEmbeddedOrigin(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Host.Equals(VirtualHost, StringComparison.OrdinalIgnoreCase);

    internal static bool IsConsolePage(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && IsEmbeddedOrigin(uri) &&
        uri.AbsolutePath is "/" or "/index.html";

    internal static string PatchInitialHtmlTheme(string html, AppSettings? settings, string? effectiveTheme, Color canvasColor)
    {
        if (string.IsNullOrEmpty(html)) return html;
        string palette = string.Equals(settings?.Palette?.Trim(), "gold", StringComparison.OrdinalIgnoreCase)
            ? "gold" : "telemetry";
        string theme = string.Equals(effectiveTheme?.Trim(), "light", StringComparison.OrdinalIgnoreCase)
            ? "light" : "dark";
        if (palette == "gold" && theme == "light") palette = "telemetry";
        string a11y = string.Equals(settings?.A11y?.Trim(), "color-vision", StringComparison.OrdinalIgnoreCase)
            ? "color-vision" : "standard";
        string rmAttr = settings?.ReducedMotion == true ? " data-lx-reduced-motion=\"1\"" : "";
        string bgHex = $"#{canvasColor.R:X2}{canvasColor.G:X2}{canvasColor.B:X2}";
        string replacement = $"<html lang=\"zh-CN\" data-palette=\"{palette}\" data-theme=\"{theme}\" data-a11y=\"{a11y}\" data-lx-custom-cursors=\"off\"{rmAttr} style=\"background:{bgHex}\">";
        int start = html.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return html;
        int end = html.IndexOf('>', start);
        if (end < 0) return html;
        return string.Concat(html.AsSpan(0, start), replacement, html.AsSpan(end + 1));
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_env == null) return;
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) || !IsEmbeddedOrigin(uri))
        {
            return;
        }

        string rel = uri.AbsolutePath.TrimStart('/');
        if (string.IsNullOrEmpty(rel)) rel = "index.html";

        if (string.Equals(rel, "api/app-icon", StringComparison.OrdinalIgnoreCase))
        {
            HandleAppIconResourceRequest(e, uri);
            return;
        }

        if (_assets.TryOpenStream(rel, out Stream? stream, out string contentType) && stream != null)
        {
            Stream responseStream = stream;
            if (string.Equals(rel, "index.html", StringComparison.OrdinalIgnoreCase))
            {
                using (stream)
                using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                {
                    var settings = _settingsStore.Load();
                    string effTheme = SystemThemeHelper.ResolveEffectiveTheme(settings);
                    var pal = DesignTokenPaletteLoader.Load(_assets, settings.Palette, effTheme, settings.A11y);
                    string patched = PatchInitialHtmlTheme(reader.ReadToEnd(), settings, effTheme, pal.Canvas);
                    responseStream = new MemoryStream(Encoding.UTF8.GetBytes(patched), writable: false);
                }
            }
            string headers = $"Content-Type: {contentType}\r\nContent-Security-Policy: {StrictCsp}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store";
            e.Response = _env.CreateWebResourceResponse(responseStream, 200, "OK", headers);
        }
        else
        {
            var notFound = new MemoryStream(NotFoundBytes, writable: false);
            e.Response = _env.CreateWebResourceResponse(notFound, 404, "Not Found", "Content-Type: text/plain; charset=utf-8");
        }
    }

    private static void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!IsConsolePage(e.Uri))
        {
            e.Cancel = true;
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsConsolePage(e.Source))
        {
            _logger.Warn("Security", $"Rejected WebMessage from untrusted origin: {e.Source}");
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string reqId = root.TryGetProperty("reqId", out var rEl) ? (rEl.GetString() ?? "") : "";
            string cmd = root.TryGetProperty("cmd", out var cEl) ? (cEl.GetString() ?? "") : "";
            JsonElement payload = root.TryGetProperty("payload", out var pEl) ? pEl.Clone() : default;

            _ = HandleCommandAsync(reqId, cmd, payload);
        }
        catch (Exception ex)
        {
            _logger.Warn("Bridge", $"Malformed WebMessage JSON: {ex.Message}");
        }
    }

    // S1 only uses this hint for cadence and network collection. Preserve the real view in all UI/filter DTOs.
    private void SetSamplingView(string view) =>
        _engine.SetActiveView(view == "governance" ? "settings" : view);

    private readonly ProcessGovernanceEngine? _governanceEngine;
    private readonly GovernanceActionLog _manualLog = new(persist: false);
    private int _pickDialogInFlight;
    internal Func<string?>? PickExecutableHookForTest { get; set; }
    private GovernanceSession? _session;
    internal GovernanceSession? Governance
    {
        get
        {
            if (_session == null && _governanceEngine != null)
            {
                _session = GovernanceSession.ForInjectedEngine(_engine, _processCtrl, _governanceEngine, _settingsStore);
                _session.Changed += () =>
                {
                    PushGovernanceState();
                    NotifyGovernanceObservationChanged(force: true);
                };
                _session.ObservationInvalidated += NotifyGovernanceObservationSampled;
            }
            return _session;
        }
        init => _session = value;
    }

    private ControlActionResult AdvancedControl(string cmd, JsonElement p, uint pid, long ct, string name)
    {
        if (pid <= 4 || ct <= 0) return ControlActionResult.Fail("INVALID_TARGET", 0, "缺少有效的进程身份。");
        int? level = GetOptionalInt(p, "level");
        switch (cmd)
        {
            case "process.setIoPriority" when level is >= 0 and <= 3:
                return _processCtrl.SetIoPriority(pid, ct, level.Value, name);
            case "process.setMemoryPriority" when level is >= 1 and <= 5:
                return _processCtrl.SetMemoryPriority(pid, ct, (uint)level.Value, name);
            case "process.setPriorityBoost" when GetOptionalBool(p, "disableBoost") is bool disable:
                return _processCtrl.SetPriorityBoost(pid, ct, disable, name);
            case "process.trimWorkingSet":
                return _processCtrl.TrimWorkingSet(pid, ct, name);
            case "process.setCpuSets":
                bool direct = p.TryGetProperty("cpuSetIds", out var ids);
                if (direct == p.TryGetProperty("logicalIndices", out var indices)) break;
                var values = direct ? ids : indices;
                if (values.ValueKind != JsonValueKind.Array) break;
                var mapped = new HashSet<uint>();
                foreach (var value in values.EnumerateArray())
                {
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetUInt32(out uint number))
                        return ControlActionResult.Fail("INVALID_CPU_SET", 0, "CPU 编号无效。");
                    var cores = _engine.Topology.Cores.Where(c =>
                        direct ? c.CpuSetId == number : c.LogicalIndex == number).ToArray();
                    if (cores.Length != 1 || cores[0].CpuSetId == 0 ||
                        (!direct && _engine.Topology.Cores.Count(c => c.CpuSetId == cores[0].CpuSetId) != 1))
                        return ControlActionResult.Fail("INVALID_CPU_SET", 0, "CPU 集不存在或映射不唯一。");
                    mapped.Add(cores[0].CpuSetId);
                }
                return _processCtrl.SetCpuSets(pid, ct, mapped.ToArray(), name);
        }
        return ControlActionResult.Fail("INVALID_ARGUMENT", 0, "高级控制参数缺失或超出范围。");
    }

    public string BuildElevatedHandoffArguments(JsonElement payload)
    {
        string fallbackView;
        string fallbackSortBy;
        bool fallbackSortDesc;
        lock (_filterLock)
        {
            fallbackView = _activeView;
            fallbackSortBy = _viewFilter.SortBy;
            fallbackSortDesc = _viewFilter.SortDesc;
        }

        string safeView = ElevatedHandoffArgs.NormalizeView(
            payload.ValueKind == JsonValueKind.Object &&
            payload.TryGetProperty("activeView", out var av) &&
            av.ValueKind == JsonValueKind.String
                ? av.GetString()
                : fallbackView);

        string safeSort = ElevatedHandoffArgs.NormalizeSortBy(
            payload.ValueKind == JsonValueKind.Object &&
            payload.TryGetProperty("sortBy", out var sb) &&
            sb.ValueKind == JsonValueKind.String
                ? sb.GetString()
                : fallbackSortBy);

        bool safeDesc = payload.ValueKind == JsonValueKind.Object &&
                        payload.TryGetProperty("sortDesc", out var sd) &&
                        (sd.ValueKind == JsonValueKind.True || sd.ValueKind == JsonValueKind.False)
            ? sd.GetBoolean()
            : fallbackSortDesc;

        return ElevatedHandoffArgs.BuildArguments(Environment.ProcessId, safeView, safeSort, safeDesc);
    }

    public ElevatedHandoffSnapshot BuildCurrentHandoffSnapshot()
    {
        CaptureFormGeometry(debouncePersist: false);
        FlushPendingWorkspaceState();
        return BuildConsoleHandoffSnapshot(default);
    }

    public void NotifyExternalSettingsChanged(AppSettings settings, bool isPaused)
    {
        if (_uiReadyTcs is { Task.IsCompleted: false }) _generation.InitialSettingsUpdate = settings;
        if ((_state != L2LifecycleState.Active || !_webViewReady) && OutboundMessageObserverForTest == null)
            return;

        _reportedSessionOnly = _settingsStore.IsSessionOnly;
        PostJsonToUi(new
        {
            type = "settings.externalChanged",
            settings,
            settingsSessionOnly = _reportedSessionOnly,
            isPaused,
            paused = isPaused
        });
    }

    private bool AcceptsSettingsEvents => OutboundMessageObserverForTest != null ||
        (_state == L2LifecycleState.Active && _webViewReady && _uiReadyTcs?.Task is { IsCompletedSuccessfully: true, Result: true });

    public void NotifyAutoStartChanged(AutoStartStatusDto autoStart)
    {
        if (!AcceptsSettingsEvents)
        {
            _generation.PendingAutoStart = autoStart;
            return;
        }

        PostJsonToUi(new
        {
            type = "autostart.changed",
            autoStart,
            autoStartStatus = autoStart,
            enabled = autoStart.Enabled,
            mode = autoStart.Mode
        });
    }

    internal Task DispatchCommandForTestAsync(string reqId, string cmd, JsonElement payload) =>
        HandleCommandAsync(reqId, cmd, payload);

    private ElevatedHandoffSnapshot BuildConsoleHandoffSnapshot(JsonElement payload)
    {
        string fallbackView;
        string fallbackSortBy;
        bool fallbackSortDesc;
        string fallbackSearch;
        string fallbackCategory;
        string fallbackCluster;
        int? fallbackCore;
        string fallbackNetDomain;
        string fallbackNetSearch;
        string fallbackServiceSearch;
        uint fallbackSelectedPid;
        long fallbackSelectedCt;
        string fallbackDrawerTab;

        lock (_filterLock)
        {
            fallbackView = _activeView;
            fallbackSortBy = _viewFilter.SortBy;
            fallbackSortDesc = _viewFilter.SortDesc;
            fallbackSearch = _viewFilter.Search ?? "";
            fallbackCategory = _viewFilter.Category ?? "all";
            fallbackCluster = _viewFilter.ClusterFilter ?? "";
            fallbackCore = _viewFilter.CoreFilterIndex;
            fallbackNetDomain = string.IsNullOrWhiteSpace(_viewFilter.NetDomain) ? "ALL" : _viewFilter.NetDomain;
            fallbackNetSearch = _viewFilter.NetSearch ?? "";
            fallbackServiceSearch = _serviceSearch ?? "";
            fallbackSelectedPid = _sessionSelectedPid;
            fallbackSelectedCt = _sessionSelectedCreateTime;
            if (fallbackSelectedPid == 0 && TryParseProcessKey(_viewFilter.SelectedKey, out uint keyPid, out long keyCt))
            {
                fallbackSelectedPid = keyPid;
                fallbackSelectedCt = keyCt;
            }
            fallbackDrawerTab = string.IsNullOrWhiteSpace(_sessionDrawerTab) ? "overview" : _sessionDrawerTab;
        }

        string safeView = ElevatedHandoffArgs.NormalizeView(GetOptionalString(payload, "activeView") ?? fallbackView);
        string safeSort = ElevatedHandoffArgs.NormalizeSortBy(GetOptionalString(payload, "sortBy") ?? fallbackSortBy);
        bool safeDesc = GetOptionalBool(payload, "sortDesc") ?? fallbackSortDesc;
        string search = GetOptionalString(payload, "search") ?? fallbackSearch;
        string category = GetOptionalString(payload, "category") ?? fallbackCategory;
        string cluster = GetOptionalString(payload, "clusterFilter") ?? fallbackCluster;
        int? coreIdx = GetOptionalInt(payload, "coreFilterIndex") ?? fallbackCore;
        string netDomain = GetOptionalString(payload, "netDomain") ?? fallbackNetDomain;
        string netSearch = GetOptionalString(payload, "netSearch") ?? fallbackNetSearch;
        string serviceSearch = GetOptionalString(payload, "serviceSearch") ?? fallbackServiceSearch;
        uint payloadPid = GetUInt(payload, "selectedPid");
        long payloadCt = GetLong(payload, "selectedCreateTime");
        uint selectedPid = payloadPid > 0 ? payloadPid : fallbackSelectedPid;
        long selectedCt = payloadPid > 0 ? payloadCt : fallbackSelectedCt;
        string drawerTab = GetOptionalString(payload, "drawerTab") ?? fallbackDrawerTab;
        string rawHwSubTab = GetOptionalString(payload, "hardwareSubTab") ?? _settingsStore.Load().Workspace.HardwareSubTab;
        string hwSubTab = (rawHwSubTab ?? "").Trim().ToLowerInvariant() is "all" or "cpu" or "memory" or "gpu" or "disk"
            ? rawHwSubTab!.Trim().ToLowerInvariant()
            : "all";
        bool wasReplayReset = GetOptionalBool(payload, "wasReplayReset") ?? IsReplayActive;
        bool wasPaused = GetOptionalBool(payload, "wasPaused") ?? _engine.IsPaused;

        HandoffHighlightTarget? highlight = null;
        if (payload.ValueKind == JsonValueKind.Object &&
            payload.TryGetProperty("highlightTarget", out var ht) &&
            ht.ValueKind == JsonValueKind.Object)
        {
            string kind = GetString(ht, "kind");
            string id = GetString(ht, "id");
            string label = GetString(ht, "label");
            if (!string.IsNullOrWhiteSpace(kind) || !string.IsNullOrWhiteSpace(id))
            {
                highlight = new HandoffHighlightTarget(kind, id, label);
            }
        }

        string winState = "normal";
        int wx = 0, wy = 0, ww = 0, wh = 0;
        if (_form != null && !_form.IsDisposed)
        {
            if (_form.WindowState == FormWindowState.Minimized)
            {
                var rb = _form.RestoreBounds;
                bool useRb = rb.Width > 0 && rb.Height > 0 && rb.X > -30_000 && rb.Y > -30_000;
                var valid = useRb ? rb : _lastValidNormalBounds;
                winState = _lastWindowMaximized ? "maximized" : "normal";
                wx = valid.X;
                wy = valid.Y;
                ww = valid.Width;
                wh = valid.Height;
            }
            else
            {
                bool isMax = _form.WindowState == FormWindowState.Maximized;
                winState = isMax ? "maximized" : "normal";
                var bounds = isMax ? _form.RestoreBounds : _form.Bounds;
                wx = bounds.X;
                wy = bounds.Y;
                ww = bounds.Width;
                wh = bounds.Height;
            }
        }

        return new ElevatedHandoffSnapshot(
            Surface: "console",
            WindowState: winState,
            WindowX: wx,
            WindowY: wy,
            WindowW: ww,
            WindowH: wh,
            ActiveView: safeView,
            SortBy: safeSort,
            SortDesc: safeDesc,
            Search: search,
            Category: category,
            ClusterFilter: cluster,
            CoreFilterIndex: coreIdx,
            NetDomain: netDomain,
            NetSearch: netSearch,
            ServiceSearch: serviceSearch,
            SelectedPid: selectedPid,
            SelectedCreateTime: selectedCt,
            DrawerTab: drawerTab,
            WasReplayReset: wasReplayReset,
            HighlightTarget: highlight,
            WasPaused: wasPaused,
            HardwareSubTab: hwSubTab,
            GovernanceSubTab: SettingsStore.NormalizeGovernanceSubTab(
                GetOptionalString(payload, "governanceSubTab") ?? _settingsStore.Load().Workspace.GovernanceSubTab));
    }

    private bool TryGetRestoredWindowBounds(AppSettings settings, out Rectangle bounds, out bool isMaximized)
    {
        bounds = Rectangle.Empty;
        isMaximized = false;

        int x = 0, y = 0, w = 0, h = 0;
        string state = "normal";

        if (_pendingHandoffSnapshot != null &&
            _pendingHandoffSnapshot.Surface == "console" &&
            _pendingHandoffSnapshot.WindowW > 0 &&
            _pendingHandoffSnapshot.WindowH > 0)
        {
            x = _pendingHandoffSnapshot.WindowX;
            y = _pendingHandoffSnapshot.WindowY;
            w = _pendingHandoffSnapshot.WindowW;
            h = _pendingHandoffSnapshot.WindowH;
            state = _pendingHandoffSnapshot.WindowState;
        }
        else if (_pendingTakeoverSnapshot != null &&
                 _pendingTakeoverSnapshot.WindowW > 0 &&
                 _pendingTakeoverSnapshot.WindowH > 0)
        {
            x = _pendingTakeoverSnapshot.WindowX;
            y = _pendingTakeoverSnapshot.WindowY;
            w = _pendingTakeoverSnapshot.WindowW;
            h = _pendingTakeoverSnapshot.WindowH;
            state = _pendingTakeoverSnapshot.WindowState;
            _pendingTakeoverSnapshot = null;
        }
        else if (settings.Workspace.WindowWidth is > 0 &&
                 settings.Workspace.WindowHeight is > 0 &&
                 settings.Workspace.WindowX.HasValue &&
                 settings.Workspace.WindowY.HasValue &&
                 settings.Workspace.WindowX.Value > -30_000 &&
                 settings.Workspace.WindowY.Value > -30_000)
        {
            x = settings.Workspace.WindowX.Value;
            y = settings.Workspace.WindowY.Value;
            w = settings.Workspace.WindowWidth.Value;
            h = settings.Workspace.WindowHeight.Value;
            state = settings.Workspace.WindowState;
        }
        else
        {
            return false;
        }

        var workingAreas = Screen.AllScreens
            .Select(s => new ScreenWorkRect(s.WorkingArea.Left, s.WorkingArea.Top, s.WorkingArea.Width, s.WorkingArea.Height))
            .ToArray();
        var (cx, cy, cw, ch) = HandoffStateStore.ClampWindowBoundsToScreens(x, y, w, h, workingAreas);
        bounds = new Rectangle(cx, cy, cw, ch);
        isMaximized = string.Equals(state, "maximized", StringComparison.OrdinalIgnoreCase);
        return true;
    }

    private static string? GetOptionalString(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString();
        return null;
    }

    private static bool? GetOptionalBool(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) &&
            (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False))
            return el.GetBoolean();
        return null;
    }

    private static int? GetOptionalInt(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) &&
            el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v))
            return v;
        return null;
    }

    private bool LiveViewVisible => !IsReplayActive && !_windowMinimized &&
        ((_state == L2LifecycleState.Active && _webViewReady && !_generation.Failed) || OutboundMessageObserverForTest != null);

    internal bool IsGovernanceObservationActive
    {
        get
        {
            if (!LiveViewVisible || _engine.IsPaused) return false;
            lock (_filterLock)
            {
                if (string.Equals(_activeView, "governance", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(_activeView, "overview", StringComparison.OrdinalIgnoreCase) &&
                    (_visibleProcessCols.Contains("ruleBadge") || !string.IsNullOrEmpty(_viewFilter.SelectedKey)))
                    return true;
                return false;
            }
        }
    }

    private bool IsGovernanceViewVisibleEvenIfNotLive
    {
        get
        {
            bool visible = !_windowMinimized &&
                ((_state == L2LifecycleState.Active && _webViewReady && !_generation.Failed) || OutboundMessageObserverForTest != null);
            if (!visible) return false;
            lock (_filterLock)
            {
                return string.Equals(_activeView, "governance", StringComparison.OrdinalIgnoreCase) ||
                    (string.Equals(_activeView, "overview", StringComparison.OrdinalIgnoreCase) &&
                     (_visibleProcessCols.Contains("ruleBadge") || !string.IsNullOrEmpty(_viewFilter.SelectedKey)));
            }
        }
    }

    // Called on the UI thread. An unchanged view (including a paused filter
    // edit) must not obtain another preview lease or invalidate the first one.
    private long ApplyLiveViewDemand(string view)
    {
        bool live = LiveViewVisible;
        SetSamplingView(live ? view : "settings");
        string? search;
        lock (_filterLock) search = _viewFilter.Search;
        _engine.SetPortSearchActive(live && WantsPortSearch(view, search));
        if (!live) _engine.SetNetworkFocus(null, 0);
        return SetHardwareViewState(live && view == "hardware");
    }

    private long SetHardwareViewState(bool active)
    {
        if (_hardwareDemandActive == active) return 0;
        _hardwareDemandActive = active;
        long epoch = Interlocked.Increment(ref _hwViewEpoch);
        _engine.SetHardwareViewActive(active);
        return active ? epoch : 0;
    }

    private (IReadOnlyList<ProcessEntry>? Procs, long? SnapshotTicks) GetFreshLedgerSnapshot()
    {
        if (_engine.IsPaused) return (null, null);
        var frame = _engine.GetLatestRawFrame();
        if (frame == null || frame.AllProcesses.Count == 0 || frame.ProcessScanStartTicks <= 0)
            return (null, null);
        return (frame.AllProcesses, frame.ProcessScanStartTicks);
    }

    private void TryPrimeHardwareSensors(long expectedEpoch)
    {
        if (Interlocked.Read(ref _hwViewEpoch) != expectedEpoch) return;
        try
        {
            _engine.EnsureHardwareSensorsSampledNow();
        }
        catch (Exception ex)
        {
            _logger.Warn("Hardware", $"EnsureHardwareSensorsSampledNow failed: {ex.Message}");
        }
    }

    private void PrimeHardwareSensorsAndPushAsync(long expectedEpoch)
    {
        _ = Task.Run(() =>
        {
            TryPrimeHardwareSensors(expectedEpoch);
            if (Interlocked.Read(ref _hwViewEpoch) == expectedEpoch)
            {
                PushCurrentSnapshotImmediate();
            }
        });
    }

    private async Task<ControlActionResult> ExecuteProcessControlAndRefreshAsync(
        uint pid,
        long createTime,
        Func<ControlActionResult> action,
        bool notifyTerminated = false)
    {
        return await Task.Run(() =>
        {
            var res = action();
            if (notifyTerminated && res.Ok)
            {
                _engine.NotifyProcessTerminated(pid, createTime);
            }
            if (pid > 4 && (res.Ok || res.ErrorCode is "PROCESS_NOT_FOUND" or "PID_REUSED" or "ACCESS_DENIED"))
            {
                try
                {
                    _engine.RefreshProcessControlState(pid, createTime);
                }
                catch
                {
                }
            }
            return res;
        });
    }

    private ControlActionResult OpenLogDirectorySafe()
    {
        try
        {
            string logsDir = CoreSpecPaths.LogsDir;
            Directory.CreateDirectory(logsDir);
            if (OpenLogDirLauncherForTest != null)
            {
                return OpenLogDirLauncherForTest(logsDir);
            }

            if (!ProcessController.StartExplorerWithFullAffinity(logsDir, selectFile: false, out int err))
                return ControlActionResult.Fail("OPEN_LOG_DIR_FAILED", err, $"打开日志目录失败（Win32 {err}）。");
            return ControlActionResult.Success("已在资源管理器中打开运行日志目录。", new { path = logsDir });
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("OPEN_LOG_DIR_FAILED", 0, $"打开日志目录失败：{ex.Message}");
        }
    }

    private void PushSnapshotAfterControlIfActive()
    {
        if (IsReplayActive) return;
        PushCurrentSnapshotImmediate();
    }

    private void PushSnapshotObjectIfActive(TelemetrySnapshot snap, string activeView, BrowserGeneration generation, long revision)
    {
        if (activeView != ActiveView || IsReplayActive) return;
        if ((_state != L2LifecycleState.Active || !_webViewReady || _windowMinimized) && OutboundMessageObserverForTest == null)
            return;
        Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
        string json = JsonSerializer.Serialize(new { type = "telemetry", activeView, data = snap, forceRefresh = true }, JsonOpts);
        PostRawJsonToUi(json, generation, revision, snap.IsReplay ? null : snap.TimelineVersion);
    }

    private readonly record struct FocusDelivery(long SubscriptionId, long Epoch, bool MayReproject);

    private void PushCurrentSnapshotImmediate(long? focusSubscriptionId = null, bool mayReproject = true)
    {
        var generation = _generation;
        if ((_state != L2LifecycleState.Active || !_webViewReady || _windowMinimized) && OutboundMessageObserverForTest == null)
            return;

        if (!focusSubscriptionId.HasValue) Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
        TelemetryViewFilterSnapshot filterSnap;
        int offset;
        long replayTimestampMs, revision;
        lock (_filterLock)
        {
            revision = _filterRevision;
            filterSnap = CloneFilterSnapshot(clearResetFlag: !focusSubscriptionId.HasValue);
            offset = _replayOffsetSec;
            replayTimestampMs = _replayTimestampMs;
        }
        _ = Task.Run(() =>
        {
            try
            {
                if ((_state != L2LifecycleState.Active || !_webViewReady || _windowMinimized) && OutboundMessageObserverForTest == null)
                    return;
                var latestFrame = _engine.GetLatestRawFrame();
                bool isReplayReq = offset > 0 || replayTimestampMs > 0;
                // First connection delivery is projection-only. It must never
                // force a scan or turn into a paused/replay refresh.
                if (focusSubscriptionId.HasValue && (_engine.IsPaused || isReplayReq ||
                    latestFrame?.AllProcesses is not { Count: > 0 })) return;
                var rawProcs = latestFrame?.AllProcesses;
                long scanTicks = latestFrame?.ProcessScanStartTicks ?? 0;
                if (!_engine.IsPaused && !isReplayReq && (rawProcs == null || rawProcs.Count == 0))
                {
                    var sampled = _engine.SampleOnce(forceProcessScan: true);
                    rawProcs = sampled.AllProcesses;
                    scanTicks = sampled.ProcessScanStartTicks;
                }
                int suspendedCount = _processCtrl.GetAliveSuspendedLedger(
                    _engine.IsPaused ? null : (rawProcs is { Count: > 0 } ? rawProcs : null),
                    _engine.IsPaused ? null : (scanTicks > 0 ? scanTicks : null)).Count;
                var snap = _engine.BuildSnapshot(filterSnap, offset, suspendedCount, replayTimestampMs);
                if (!isReplayReq && !snap.IsReplay)
                    snap = EnrichSnapshotIcons(snap, rawProcs);
                FocusDelivery? focus = null;
                if (focusSubscriptionId is long id)
                {
                    if (snap.Network.Focus is not { ConnectionsPending: false } ready || ready.SubscriptionId != id) return;
                    focus = new FocusDelivery(id, snap.Network.FocusEpoch, mayReproject);
                }
                string activeView = filterSnap.ActiveView;
                if (!generation.CanDeliverTo(_generation) || activeView != ActiveView ||
                    offset != _replayOffsetSec || replayTimestampMs != Volatile.Read(ref _replayTimestampMs)) return;
                string json = JsonSerializer.Serialize(new { type = "telemetry", activeView, data = snap, forceRefresh = true }, JsonOpts);
                PostRawJsonToUi(json, generation, revision, !isReplayReq && !snap.IsReplay ? snap.TimelineVersion : null,
                    focus: focus);
            }
            catch
            {
            }
        });
    }

    private void StopBrowserDelivery()
    {
        Interlocked.Increment(ref _consoleLifetime);
        CancelCloseCheck();
        _webViewReady = false;
        _generation.ResetLiveFrames();
        ResetGovernanceObservationCache();
    }

    private void SetWindowMinimized(bool minimized)
    {
        _windowMinimized = minimized;
        if (minimized)
        {
            _generation.ResetLiveFrames();
            ResetGovernanceObservationCache();
            _engine.SetNetworkFocus(null, 0);
            _engine.SetPortSearchActive(false);
            // Minimizing an open window doesn't send the tray lifecycle message.
            if (_generation.RequestedNetworkFocus.HasValue)
                PostJsonToUi(new { type = "network.retired", focusEpoch = _engine.NetworkFocusEpoch });
        }
        else
        {
            RestoreNetworkDemand();
            NotifyGovernanceObservationChanged(force: true);
        }
    }

    private static bool IsVisibilityError(Exception ex) => ex is
        InvalidOperationException or NotImplementedException or NotSupportedException or COMException or Win32Exception;

    private static void SetMemoryTarget(WebView2? view, CoreWebView2MemoryUsageTargetLevel level)
    {
        try
        {
            if (view is { IsDisposed: false } && view.CoreWebView2 is { } core)
                core.MemoryUsageTargetLevel = level;
        }
        catch (Exception ex) when (IsVisibilityError(ex))
        {
            // This hint isn't available on all WebView2 runtimes.
        }
    }

    private void HandleFormResizeState()
    {
        if (_offscreenNoActivate || _form == null || _form.IsDisposed || _generation.Failed)
            return;

        bool isMin = _form.WindowState == FormWindowState.Minimized;
        if (isMin)
        {
            if (!_windowMinimized)
            {
                SetWindowMinimized(true);
                SetHardwareViewState(false);
                _engine.SetTier1Active(false);
                if (_state == L2LifecycleState.Active)
                    SetMemoryTarget(_webView, CoreWebView2MemoryUsageTargetLevel.Low);
            }
        }
        else if (_windowMinimized)
        {
            SetWindowMinimized(false);
            if (_state == L2LifecycleState.Active)
            {
                FlushPendingWebViewBackColor();
                SetMemoryTarget(_webView, CoreWebView2MemoryUsageTargetLevel.Normal);
                string activeViewSnap;
                lock (_filterLock) activeViewSnap = _activeView;
                _engine.SetTier1Active(true);
                long epoch = ApplyLiveViewDemand(activeViewSnap);
                Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
                PushReadyIconsSnapshot();
                if (epoch != 0)
                {
                    PrimeHardwareSensorsAndPushAsync(epoch);
                }
                else
                {
                    PushCurrentSnapshotImmediate();
                }
            }
        }
    }

    private void PushPendingFocusIfReady()
    {
        if (!_webViewReady || _state != L2LifecycleState.Active ||
            _uiReadyTcs?.Task is not { IsCompletedSuccessfully: true, Result: true }) return;
        if (_pendingReviewTimestampMs > 0)
        {
            long timestampMs = _pendingReviewTimestampMs;
            _pendingReviewTimestampMs = 0;
            PostJsonToUi(new { type = "focusLoad", timestampMs });
            return;
        }
        if (!_pendingFocusPid.HasValue) return;
        uint pid = _pendingFocusPid.Value;
        long ct = _pendingFocusCreateTime;
        _pendingFocusPid = null;
        _pendingFocusCreateTime = 0;
        PostJsonToUi(new
        {
            type = "focusProcess",
            pid,
            createTime = ct > 0 ? ct.ToString(CultureInfo.InvariantCulture) : ""
        });
    }

    private void PostJsonToUi(object payload, BrowserGeneration? source = null)
    {
        if (source != null && !source.CanDeliverTo(_generation)) return;
        string json = JsonSerializer.Serialize(payload, JsonOpts);
        PostRawJsonToUi(json, source);
    }

    private void PostRawJsonToUi(string json, BrowserGeneration? source = null,
        long? revision = null, long? timelineVersion = null, LiveFrameSlot? live = null, FocusDelivery? focus = null)
    {
        var generation = source ?? _generation;
        if (!generation.CanDeliverTo(_generation)) return;
        if (revision == null) OutboundMessageObserverForTest?.Invoke(json);

        void Deliver()
        {
            if (!generation.CanDeliverTo(_generation)) return;
            try
            {
                if (revision == null)
                {
                    if (_webView is { IsDisposed: false }) _webView.CoreWebView2?.PostWebMessageAsJson(json);
                    return;
                }
                // The worker may have finished before a filter change, but its
                // BeginInvoke can still be queued behind that change on the STA.
                long reproject;
                lock (_filterLock)
                {
                    if (revision != _filterRevision || _windowMinimized ||
                        ((live != null || focus.HasValue) && (_engine.IsPaused || IsReplayActive))) return;
                    if (focus is { } queued && queued.Epoch != _engine.NetworkFocusEpoch)
                    {
                        if (!queued.MayReproject || !LiveViewVisible) return;
                        reproject = queued.SubscriptionId;
                    }
                    else
                    {
                        if (OutboundMessageObserverForTest is { } observe) observe(json);
                        else
                        {
                            if (_state != L2LifecycleState.Active || !_webViewReady ||
                                _webView is not { IsDisposed: false, CoreWebView2: { } browser }) return;
                            browser.PostWebMessageAsJson(json);
                        }
                        if (timelineVersion.HasValue && revision == _filterRevision && generation.CanDeliverTo(_generation))
                            Interlocked.Exchange(ref _lastPushedTimelineVersion, timelineVersion.Value);
                        return;
                    }
                }
                // Never relabel queued rates with a new epoch. Rebuild once,
                // off the STA; the same subscription must still own the table.
                PushCurrentSnapshotImmediate(reproject, mayReproject: false);
            }
            catch (Exception ex)
            {
                _logger.Warn("Bridge", $"PostWebMessageAsJson failed: {ex.Message}");
            }
        }

        if (live != null) live.Publish(revision!.Value, Deliver, DispatchToUi);
        else DispatchToUi(Deliver);
    }

    private void DispatchToUi(Action deliver)
    {
        // Prefer dispatching via the WebView2-owning Form's STA handle when available so messages
        // can never be stranded on a stale/non-UI SynchronizationContext.
        var form = _form;
        if (form != null && !form.IsDisposed && form.IsHandleCreated)
        {
            try
            {
                if (!form.InvokeRequired)
                {
                    deliver();
                    return;
                }
                form.BeginInvoke(deliver);
                return;
            }
            catch
            {
            }
        }

        _uiSync.Post(static state => ((Action)state!).Invoke(), deliver);
    }

    private void StartIdleTimer(int seconds)
    {
        CancelIdleTimer();
        var timer = new System.Windows.Forms.Timer { Interval = Math.Max(1000, seconds * 1000) };
        _idleDisposeTimer = timer;
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            await _lifecycleGate.WaitAsync();
            try
            {
                // A show request may have already resumed the browser while this tick waited.
                if (CanReleaseIdleBrowser(timer, _idleDisposeTimer, _state))
                    await DisposeWebViewLockedAsync();
            }
            finally
            {
                _lifecycleGate.Release();
            }
        };
        timer.Start();
    }

    internal static bool CanReleaseIdleBrowser(System.Windows.Forms.Timer fired,
        System.Windows.Forms.Timer? current, L2LifecycleState state) =>
        ReferenceEquals(fired, current) && state == L2LifecycleState.Suspended;

    private void CancelIdleTimer()
    {
        if (_idleDisposeTimer != null)
        {
            _idleDisposeTimer.Stop();
            _idleDisposeTimer.Dispose();
            _idleDisposeTimer = null;
        }
    }

    private void OnBrowserProcessExited(object? sender, CoreWebView2BrowserProcessExitedEventArgs e)
    {
        if (_env == null || !ReferenceEquals(sender, _env) ||
            (_browserPid != 0 && e.BrowserProcessId != _browserPid)) return;
        _browserExitTcs?.TrySetResult(true);
        MarkBrowserFailed(_generation);
    }

    private void MarkBrowserFailed(BrowserGeneration generation)
    {
        if (!generation.TryFail(_generation, _state)) return;
        StopBrowserDelivery();
        _uiReadyTcs?.TrySetResult(false);
        // WebView2 event handlers must return before disposing the controller.
        _uiSync.Post(async _ =>
        {
            await _lifecycleGate.WaitAsync();
            try
            {
                if (_forceClosing || !ReferenceEquals(generation, _generation)) return;
                if (_state == L2LifecycleState.Suspended)
                {
                    await DisposeWebViewLockedAsync();
                    return;
                }
                if (!generation.CanOfferRetry(_generation, _state, _forceClosing)) return;
                _engine.SetTier1Active(false);
                _engine.SetNetworkFocus(null, 0);
                SetHardwareViewState(false);
                if (_form is not { IsDisposed: false, Visible: true } form) return;
                DismissLoadingOverlay();
                if (_webView != null)
                {
                    try { _webView.Dispose(); } catch { }
                    _webView = null;
                }
                _lastWebViewBackColor = null;
                _pendingWebViewBackColor = null;
                Task Reopen(bool activateOnOpen) => OpenConsoleAsync(null, 0, generation, activateOnOpen: activateOnOpen);
                bool canAutoRecover = !_windowMinimized && form.WindowState != FormWindowState.Minimized;
                if (canAutoRecover && _autoRecovery.TryAcquire(Environment.TickCount64, out int attempt, out int delayMs))
                {
                    _logger.Warn("WebView2",
                        $"Auto-recovering console after WebView2 failure (attempt {attempt}/{BrowserAutoRecoveryPolicy.MaxAttempts}, delayMs={delayMs}).");
                    var retryBtn = AttachRetryButton(form, () => OpenFeedback?.ObserveAsync(() => Reopen(true)) ?? Reopen(true),
                        ex => _logger.Warn("WebView2", $"Reopen failed: {ex.Message}"),
                        "主控台连接已中断，正在自动恢复… (立即重开 &R)");
                    ScheduleAutoRecovery(generation, form, retryBtn, delayMs, Reopen);
                }
                else
                {
                    string buttonText = canAutoRecover
                        ? "主控台连续异常退出，已暂停自动恢复。重新打开主控台 (&R)"
                        : "主控台连接已中断，重新打开主控台 (&R)";
                    if (canAutoRecover)
                        _logger.Warn("WebView2",
                            $"Auto-recovery paused after {BrowserAutoRecoveryPolicy.MaxAttempts} failures within {BrowserAutoRecoveryPolicy.WindowMs / 1000}s; awaiting manual reopen.");
                    AttachRetryButton(form, () => OpenFeedback?.ObserveAsync(() => Reopen(true)) ?? Reopen(true),
                        ex => _logger.Warn("WebView2", $"Reopen failed: {ex.Message}"),
                        buttonText);
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("WebView2", $"Could not prepare recovery: {ex.Message}");
            }
            finally
            {
                _lifecycleGate.Release();
            }
        }, null);
    }

    private void ScheduleAutoRecovery(BrowserGeneration generation, Form failedForm, Button retryBtn,
        int delayMs, Func<bool, Task> reopen)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(delayMs).ConfigureAwait(false);
            _uiSync.Post(async _ =>
            {
                if (_forceClosing || _windowMinimized ||
                    !generation.CanOfferRetry(_generation, _state, _forceClosing) ||
                    !ReferenceEquals(_form, failedForm) ||
                    failedForm is not { IsDisposed: false, Visible: true, WindowState: not FormWindowState.Minimized })
                    return;

                bool wasForeground = User32Api.GetForegroundWindow() == failedForm.Handle;
                Exception? failure = null;
                async Task RunAttempt()
                {
                    try { await reopen(wasForeground); }
                    catch (Exception ex) { failure = ex; throw; }
                }
                await (OpenFeedback?.ObserveAsync(RunAttempt) ?? RunAttempt());
                if (failure != null)
                {
                    _logger.Warn("WebView2", $"Auto-recovery failed: {failure.Message}");
                    if (!retryBtn.IsDisposed && generation.CanOfferRetry(_generation, _state, _forceClosing))
                    {
                        retryBtn.Text = "主控台自动恢复失败，重新打开主控台 (&R)";
                        retryBtn.Enabled = true;
                    }
                }
            }, null);
        });
    }

    internal static Button AttachRetryButton(Form form, Func<Task> reopen, Action<Exception> logFailure,
        string? buttonText = null)
    {
        // An in-place WinForms control works even without a functioning browser.
        // Never call Show, Activate, Focus or restore a minimized form here.
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1,
            BackColor = form.BackColor
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var retry = new Button
        {
            Anchor = AnchorStyles.None, AutoSize = true, Padding = new Padding(14, 8, 14, 8),
            Text = buttonText ?? "主控台连接已中断，重新打开主控台 (&R)",
            AccessibleName = "重新打开主控台",
            AccessibleDescription = "主控台连接已中断。按 Enter 重新打开。",
            UseVisualStyleBackColor = true
        };
        retry.Click += async (_, _) =>
        {
            if (!retry.Enabled || retry.IsDisposed) return;
            retry.Enabled = false;
            try { await reopen(); }
            catch (Exception ex) { logFailure(ex); }
        };
        panel.Controls.Add(retry, 0, 0);
        form.Controls.Add(panel);
        form.Controls.SetChildIndex(panel, 0);
        form.AcceptButton = retry;
        return retry;
    }

    private async Task DisposeWebViewLockedAsync()
    {
        _suspension = null;
        StopBrowserDelivery();
        DismissLoadingOverlay();
        _windowMinimized = false;
        CancelIdleTimer();
        CaptureFormGeometry(debouncePersist: false);
        FlushPendingWorkspaceState();
        CancelWorkspaceDebounceTimer();
        if (_state == L2LifecycleState.Unloaded) return;

        _state = L2LifecycleState.Disposing;
        _lastWebViewBackColor = null;
        _pendingWebViewBackColor = null;
        _engine.SetTier1Active(false);
        _engine.SetNetworkFocus(null, 0);
        SetHardwareViewState(false);

        uint pidToWait = _browserPid;

        if (_webView != null)
        {
            try { _webView.Dispose(); } catch { }
            _webView = null;
        }

        if (_form != null)
        {
            _form.FormClosing -= OnFormClosing;
            try
            {
                if (!_form.IsDisposed)
                {
                    _form.Hide();
                    _form.Dispose();
                }
            }
            catch { }
            _form = null;
        }
        DisposeFormIcon();

        _state = L2LifecycleState.WaitingBrowserExit;
        await WaitForBrowserExitLockedAsync(pidToWait);

        if (_env != null)
        {
            _env.BrowserProcessExited -= OnBrowserProcessExited;
            _env = null;
        }

        _browserPid = 0;
        _engine.ClearReplayPin();
        _engine.SetOwnedWebViewBrowserPid(0);
        ActiveGovernanceEngine?.RegisterOwnedWebViewTree(0, Array.Empty<(uint, long)>());
        _state = L2LifecycleState.Unloaded;
        // Compact LOH once after tearing down WebView2/large JSON message strings so pages return to the OS.
        ScheduleHeapCompaction(force: true);
        _logger.Info("WebView2", $"Released controller for browserPid={pidToWait}; host state=Unloaded.");
    }

    private void DisposeFormIcon()
    {
        if (_formIcon == null) return;
        try { _formIcon.Dispose(); } catch { }
        _formIcon = null;
    }

    private void ScheduleHeapCompaction(bool force)
    {
        if (_forceClosing) return;
        if (!force && _state == L2LifecycleState.Active) return;
        long now = Environment.TickCount64;
        long last = Volatile.Read(ref _lastHeapCompactTickMs);
        long minInterval = force ? 15_000 : HeapCompactCooldownMs;
        if (last != 0 && now - last < minInterval) return;

        var info = GC.GetGCMemoryInfo();
        bool shouldCompact = force
            ? info.TotalCommittedBytes >= HeapCompactCommittedFloorBytes || info.FragmentedBytes >= 8L * 1024 * 1024
            : info.TotalCommittedBytes >= HeapCompactCommittedFloorBytes &&
              (info.FragmentedBytes >= HeapCompactFragThresholdBytes || info.HeapSizeBytes >= HeapCompactSizeThresholdBytes);
        if (!shouldCompact) return;
        if (Interlocked.CompareExchange(ref _heapCompactInFlight, 1, 0) != 0) return;
        Volatile.Write(ref _lastHeapCompactTickMs, now);

        var mode = force ? GCCollectionMode.Forced : GCCollectionMode.Optimized;
        _ = Task.Run(() =>
        {
            try
            {
                // Keep blocking: false so managed threads (including STA hosting WH_MOUSE_LL) never hit a forced STW pause.
                // Do not latch LargeObjectHeapCompactionMode.CompactOnce before a non-blocking collect.
                GC.Collect(2, mode, blocking: false, compacting: true);
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _heapCompactInFlight, 0);
            }
        });
    }

    private async Task WaitForBrowserExitLockedAsync(uint pidOverride = 0)
    {
        uint pid = pidOverride != 0 ? pidOverride : _browserPid;
        var tcs = _browserExitTcs;
        if (tcs != null && !tcs.Task.IsCompleted)
        {
            await Task.WhenAny(tcs.Task, Task.Delay(3500));
        }

        // Bounded grace for UDF locks. A host state transition alone does
        // not certify exit of all descendants. Diagnostics verify separately.
        if (pid != 0)
        {
            var sw = Stopwatch.StartNew();
            while (IsPidAlive(pid) && sw.ElapsedMilliseconds < 2500)
                await Task.Delay(80);
            if (sw.ElapsedMilliseconds >= 2500)
                _logger.Warn("WebView2", $"Browser exit not confirmed in time: pid={pid}.");
        }
    }

    public static bool TryDeleteDirectoryWithRetries(string dirPath)
    {
        if (!Directory.Exists(dirPath)) return true;
        for (int i = 0; i < 6; i++)
        {
            try
            {
                Directory.Delete(dirPath, recursive: true);
                return true;
            }
            catch
            {
                Thread.Sleep(200);
            }
        }
        return !Directory.Exists(dirPath);
    }

    private static uint GetUInt(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetUInt32(out uint v)) return v;
            if (el.ValueKind == JsonValueKind.String && uint.TryParse(el.GetString(), out uint s)) return s;
        }
        return 0;
    }

    private static long GetLong(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v)) return v;
            if (el.ValueKind == JsonValueKind.String &&
                long.TryParse(el.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long s))
                return s;
        }
        return 0;
    }

    private static ulong GetULong(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetUInt64(out ulong v)) return v;
            if (el.ValueKind == JsonValueKind.String && UInt64StringJsonConverter.TryParseStrict(el.GetString(), out ulong s))
                return s;
        }
        return 0;
    }

    private static string GetString(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? "";
        return "";
    }

    internal void AttachLoadingOverlay(Form form, NativeThemePalette pal, bool reducedMotion)
    {
        DismissLoadingOverlay();
        if (form.IsDisposed) return;
        bool allowMotion = !reducedMotion && FlyoutMotion.SystemAllowsMotion();
        var overlay = new ConsoleLoadingOverlayForm(pal, allowMotion);
        EventHandler sync = (_, _) => overlay.SyncToHost(form);
        _loadingOverlay = overlay;
        _loadingOverlayHost = form;
        _loadingOverlaySyncHandler = sync;
        form.Move += sync;
        form.Resize += sync;
        form.SizeChanged += sync;
        form.VisibleChanged += sync;
        overlay.SyncToHost(form);
    }

    internal void UpdateLoadingOverlayStatus(string text) => _loadingOverlay?.UpdateStatus(text);

    private void StartLoadingOverlayFallbackTimer()
    {
        if (_loadingOverlay == null) return;
        try
        {
            _loadingOverlayFallbackTimer?.Stop();
            _loadingOverlayFallbackTimer?.Dispose();
        }
        catch { }
        var timer = new System.Windows.Forms.Timer { Interval = 1200 };
        timer.Tick += (_, _) => DismissLoadingOverlay();
        _loadingOverlayFallbackTimer = timer;
        timer.Start();
    }

    internal void DismissLoadingOverlay()
    {
        if (_loadingOverlayFallbackTimer != null)
        {
            try
            {
                _loadingOverlayFallbackTimer.Stop();
                _loadingOverlayFallbackTimer.Dispose();
            }
            catch { }
            _loadingOverlayFallbackTimer = null;
        }
        if (_loadingOverlayHost != null && _loadingOverlaySyncHandler != null)
        {
            try
            {
                _loadingOverlayHost.Move -= _loadingOverlaySyncHandler;
                _loadingOverlayHost.Resize -= _loadingOverlaySyncHandler;
                _loadingOverlayHost.SizeChanged -= _loadingOverlaySyncHandler;
                _loadingOverlayHost.VisibleChanged -= _loadingOverlaySyncHandler;
            }
            catch { }
        }
        _loadingOverlayHost = null;
        _loadingOverlaySyncHandler = null;

        if (_loadingOverlay != null)
        {
            var overlay = _loadingOverlay;
            _loadingOverlay = null;
            try
            {
                if (!overlay.IsDisposed)
                {
                    overlay.Hide();
                    overlay.Dispose();
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// Borderless, non-activating owned window positioned above WebView2/Chrome_WidgetWin_0
    /// (zero DirectComposition airspace bleed-through, zero focus theft).
    /// </summary>
    internal sealed class ConsoleLoadingOverlayForm : Form
    {
        private NativeThemePalette _palette;
        private string _statusText = "正在初始化界面运行环境…";
        private readonly bool _allowMotion;
        private readonly System.Windows.Forms.Timer? _animTimer;
        private float _phase;
        internal bool IsAnimationTimerActive => _animTimer?.Enabled == true;
        internal string StatusText => _statusText;

        public ConsoleLoadingOverlayForm(NativeThemePalette palette, bool allowMotion)
        {
            _palette = palette;
            _allowMotion = allowMotion;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = palette.Canvas;
            Text = "CoreSpecLoading";

            if (allowMotion)
            {
                _animTimer = new System.Windows.Forms.Timer { Interval = 33 };
                _animTimer.Tick += (_, _) =>
                {
                    _phase = (_phase + 0.032f) % 1f;
                    if (Visible && !IsDisposed) Invalidate();
                };
            }
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= NativeConstants.WS_EX_NOACTIVATE | NativeConstants.WS_EX_TOOLWINDOW;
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
            base.WndProc(ref m);
        }

        public void ApplyPalette(NativeThemePalette palette)
        {
            _palette = palette;
            if (!IsDisposed)
            {
                BackColor = palette.Canvas;
                Invalidate();
            }
        }

        public void UpdateStatus(string text)
        {
            string next = string.IsNullOrWhiteSpace(text) ? "" : text;
            if (_statusText == next) return;
            _statusText = next;
            if (!IsDisposed && Visible) Invalidate();
        }

        public void SyncToHost(Form host)
        {
            if (IsDisposed) return;
            if (host.IsDisposed || !host.Visible || host.WindowState == FormWindowState.Minimized)
            {
                if (Visible) Hide();
                _animTimer?.Stop();
                return;
            }
            var client = host.ClientSize;
            if (client.Width <= 0 || client.Height <= 0)
            {
                if (Visible) Hide();
                _animTimer?.Stop();
                return;
            }
            var origin = host.PointToScreen(Point.Empty);
            var target = new Rectangle(origin, client);
            if (Bounds != target) Bounds = target;
            if (!Visible)
            {
                Show(host);
                Invalidate();
            }
            if (_allowMotion && _animTimer != null && !_animTimer.Enabled)
                _animTimer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            float scale = Math.Max(1f, DeviceDpi / 96f);
            float w = ClientSize.Width;
            float h = ClientSize.Height;
            var pal = _palette;

            using var bg = new SolidBrush(pal.Canvas);
            g.FillRectangle(bg, 0, 0, w, h);

            float cardW = Math.Min(w - 32f * scale, 320f * scale);
            float cardH = 148f * scale;
            float cx = w * 0.5f;
            float cy = h * 0.5f;
            var card = new RectangleF(cx - cardW * 0.5f, cy - cardH * 0.5f, cardW, cardH);

            using (var cardPath = CreateRoundRect(card, 12f * scale))
            using (var cardBg = new SolidBrush(pal.Surface))
            using (var cardPen = new Pen(pal.Border, Math.Max(1f, scale)))
            {
                g.FillPath(cardBg, cardPath);
                g.DrawPath(cardPen, cardPath);
            }

            // Minimal CoreSpec hexagon emblem
            float hexR = 16f * scale;
            float hexY = card.Top + 34f * scale;
            var pts = new PointF[6];
            for (int i = 0; i < 6; i++)
            {
                double a = (Math.PI / 3.0) * i - Math.PI / 2.0;
                pts[i] = new PointF(cx + (float)(Math.Cos(a) * hexR), hexY + (float)(Math.Sin(a) * hexR));
            }
            using (var hexPen = new Pen(pal.Accent, 2f * scale))
            using (var dotBrush = new SolidBrush(pal.Accent))
            {
                g.DrawPolygon(hexPen, pts);
                float dotR = 3.5f * scale;
                g.FillEllipse(dotBrush, cx - dotR, hexY - dotR, dotR * 2f, dotR * 2f);
            }

            using var titleFont = new Font("Microsoft YaHei UI", 14f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            using var subFont = new Font("Microsoft YaHei UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            using var titleBrush = new SolidBrush(pal.Text);
            using var subBrush = new SolidBrush(pal.TextMuted);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };

            g.DrawString("核鉴 · CoreSpec", titleFont, titleBrush,
                new RectangleF(card.Left + 16f * scale, card.Top + 58f * scale, card.Width - 32f * scale, 22f * scale), sf);
            g.DrawString(_statusText, subFont, subBrush,
                new RectangleF(card.Left + 16f * scale, card.Top + 84f * scale, card.Width - 32f * scale, 20f * scale), sf);

            // Indeterminate horizontal bar (static centered segment when reduced motion)
            float barW = Math.Min(card.Width - 56f * scale, 220f * scale);
            float barH = Math.Max(3f, 3.5f * scale);
            var track = new RectangleF(cx - barW * 0.5f, card.Top + 118f * scale, barW, barH);
            using (var trackPath = CreateRoundRect(track, barH * 0.5f))
            using (var trackBrush = new SolidBrush(pal.DataTrack))
            {
                g.FillPath(trackBrush, trackPath);
                float segW = barW * 0.34f;
                float segX = _allowMotion
                    ? track.Left + (barW - segW) * (0.5f - 0.5f * (float)Math.Cos(_phase * Math.PI * 2f))
                    : track.Left + (barW - segW) * 0.5f;
                var seg = new RectangleF(segX, track.Top, segW, barH);
                using var segPath = CreateRoundRect(seg, barH * 0.5f);
                using var segBrush = new SolidBrush(pal.Accent);
                g.FillPath(segBrush, segPath);
            }
        }

        private static System.Drawing.Drawing2D.GraphicsPath CreateRoundRect(RectangleF r, float radius)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            if (d <= 0.1f)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _animTimer != null)
            {
                _animTimer.Stop();
                _animTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    private sealed class ConsoleWindowForm : Form
    {
        private readonly bool _noActivate;

        public ConsoleWindowForm(bool noActivate)
        {
            _noActivate = noActivate;
        }

        // The desktop snap region includes the non-client frame; use outer logical size.
        internal static Size MinimumForScreen(double scale, Rectangle workArea) =>
            new(Math.Min((int)Math.Round(760 * scale), workArea.Width),
                Math.Min((int)Math.Round(560 * scale), workArea.Height));

        protected override void WndProc(ref Message m)
        {
            const int WM_DPICHANGED = 0x02E0;
            base.WndProc(ref m);
            // Run after WinForms rescales the old minimum, including when moving
            // back from a display where the available area capped the minimum.
            if (m.Msg == WM_DPICHANGED && !_noActivate && !IsDisposed)
                MinimumSize = MinimumForScreen(DeviceDpi / 96.0, Screen.FromControl(this).WorkingArea);
        }

        protected override bool ShowWithoutActivation => _noActivate;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                if (_noActivate)
                {
                    cp.ExStyle |= NativeConstants.WS_EX_NOACTIVATE | NativeConstants.WS_EX_TOOLWINDOW;
                }
                return cp;
            }
        }
    }
}
