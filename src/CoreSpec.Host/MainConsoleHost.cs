using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Runtime;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace CoreSpec.Host;

public enum L2LifecycleState
{
    Unloaded,
    Initializing,
    Active,
    Suspended,
    Disposing,
    WaitingBrowserExit
}

public sealed record ElevatedHandoffOptions(
    bool IsElevatedHandoff,
    uint HandoffPid,
    string View,
    string SortBy,
    bool SortDesc,
    long HandoffCreateTime = 0,
    string HandoffCallerSid = "",
    string HandoffToken = "");

public sealed class ElevationCoordinator
{
    private int _elevationInFlight;

    public async Task<ControlActionResult> RelaunchElevatedAsync(ElevatedHandoffSnapshot snapshot, BoundedLogger logger)
    {
        if (Interlocked.CompareExchange(ref _elevationInFlight, 1, 0) != 0)
        {
            return ControlActionResult.Fail("ELEVATION_IN_FLIGHT", 0, "正在等待管理员权限确认，请先完成当前系统确认弹窗。");
        }

        string? token = null;
        try
        {
            var cap = TokenPrivilegeHelper.GetElevationCapability();
            if (cap == ElevationCapability.AlreadyElevated)
            {
                return ControlActionResult.Success("当前已处于管理员权限运行。", new { ok = true });
            }
            if (cap == ElevationCapability.StandardUserCannotAutoElevate)
            {
                return ControlActionResult.Fail(
                    "STANDARD_USER_NOT_SUPPORTED",
                    0,
                    "当前登录账户为标准账户，无法直接切换为管理员。请先退出核鉴，再使用管理员账户右键打开。",
                    new { ok = false, code = "STANDARD_USER_NOT_SUPPORTED" });
            }

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return ControlActionResult.Fail("NO_EXE_PATH", 0, "无法定位当前程序路径。", new { ok = false, code = "NO_EXE_PATH" });
            }

            token = HandoffStateStore.WriteHandoff(snapshot);
            long selfCt = GetSelfCreationTime();
            string callerSid = TokenPrivilegeHelper.GetCurrentUserSid();
            string launchArgs = ElevatedHandoffArgs.BuildArguments(
                Environment.ProcessId,
                selfCt,
                callerSid,
                token,
                snapshot.ActiveView,
                snapshot.SortBy,
                snapshot.SortDesc);

            await Task.Run(() =>
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = launchArgs,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
            });

            logger.Info("Elevation", $"Spawned elevated handoff instance surface={snapshot.Surface} token={token}; awaiting QUIT_HANDOFF.");
            return ControlActionResult.Success("正在切换为管理员权限...", new { ok = true });
        }
        catch (Win32Exception wex) when (wex.NativeErrorCode == 1223)
        {
            if (token != null) HandoffStateStore.DeleteHandoff(token);
            logger.Info("Elevation", "User cancelled UAC elevation prompt (1223).");
            return ControlActionResult.Fail("UAC_CANCELLED", 1223, "已取消管理员授权，继续以当前权限运行。", new { ok = false, code = "UAC_CANCELLED" });
        }
        catch (Exception ex)
        {
            if (token != null) HandoffStateStore.DeleteHandoff(token);
            logger.Error("Elevation", $"Failed to launch elevated instance: {ex.Message}");
            return ControlActionResult.Fail("ELEVATION_FAILED", 0, $"切换管理员运行失败：{ex.Message}", new { ok = false, code = "ELEVATION_FAILED" });
        }
        finally
        {
            Interlocked.Exchange(ref _elevationInFlight, 0);
        }
    }

    private static long GetSelfCreationTime()
    {
        try
        {
            if (Kernel32Api.GetProcessTimes(Kernel32Api.GetCurrentProcess(), out var ct, out _, out _, out _))
                return ct.ToInt64();
        }
        catch
        {
        }
        return 0;
    }
}

public static class ElevatedHandoffArgs
{
    private static readonly Dictionary<string, string> AllowedViews = new(StringComparer.OrdinalIgnoreCase)
    {
        ["overview"] = "overview",
        ["hardware"] = "hardware",
        ["network"] = "network",
        ["startup"] = "startup",
        ["governance"] = "governance",
        ["settings"] = "settings",
        ["about"] = "about"
    };

    private static readonly Dictionary<string, string> AllowedSortColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = "name",
        ["pid"] = "pid",
        ["ppid"] = "ppid",
        ["cpu"] = "cpu",
        ["cpuUtil"] = "cpuUtil",
        ["spark"] = "spark",
        ["mem"] = "mem",
        ["workingSet"] = "workingSet",
        ["commit"] = "commit",
        ["commitRatio"] = "commitRatio",
        ["disk"] = "disk",
        ["ioRead"] = "ioRead",
        ["ioWrite"] = "ioWrite",
        ["netTotal"] = "netTotal",
        ["net"] = "netTotal",
        ["netDown"] = "netDown",
        ["netUp"] = "netUp",
        ["netLoopback"] = "netLoopback",
        ["netConns"] = "netConns",
        ["ruleBadge"] = "ruleBadge",
        ["threads"] = "threads",
        ["handles"] = "handles",
        ["status"] = "status",
        ["risk"] = "risk",
        ["priority"] = "priority",
        ["startTime"] = "startTime",
        ["publisher"] = "publisher",
        ["services"] = "services",
        ["exePath"] = "exePath"
    };

    public static bool IsAllowedView(string? view) =>
        !string.IsNullOrWhiteSpace(view) && AllowedViews.ContainsKey(view.Trim());

    public static string NormalizeView(string? view, string fallback = "overview")
    {
        if (!string.IsNullOrWhiteSpace(view) && AllowedViews.TryGetValue(view.Trim(), out string? canonical))
            return canonical;
        if (!string.IsNullOrWhiteSpace(fallback) && AllowedViews.TryGetValue(fallback.Trim(), out string? fb))
            return fb;
        return "overview";
    }

    public static bool IsAllowedSortBy(string? sortBy) =>
        !string.IsNullOrWhiteSpace(sortBy) && AllowedSortColumns.ContainsKey(sortBy.Trim());

    public static string NormalizeSortBy(string? sortBy, string fallback = "cpu")
    {
        if (!string.IsNullOrWhiteSpace(sortBy) && AllowedSortColumns.TryGetValue(sortBy.Trim(), out string? canonical))
            return canonical;
        if (!string.IsNullOrWhiteSpace(fallback) && AllowedSortColumns.TryGetValue(fallback.Trim(), out string? fb))
            return fb;
        return "cpu";
    }

    public static string BuildArguments(int currentPid, string? activeView, string? sortBy, bool sortDesc)
    {
        string view = NormalizeView(activeView);
        string sort = NormalizeSortBy(sortBy);
        int desc = sortDesc ? 1 : 0;
        return $"--elevated-handoff --handoff-pid={currentPid} --handoff-view={view} --handoff-sort={sort} --handoff-desc={desc}";
    }

    public static string BuildArguments(
        int currentPid,
        long createTime,
        string? callerSid,
        string? token,
        string? activeView,
        string? sortBy,
        bool sortDesc)
    {
        string view = NormalizeView(activeView);
        string sort = NormalizeSortBy(sortBy);
        int desc = sortDesc ? 1 : 0;
        var sb = new StringBuilder();
        sb.Append($"--elevated-handoff --handoff-pid={currentPid}");
        if (createTime > 0) sb.Append($" --handoff-ct={createTime}");
        if (!string.IsNullOrWhiteSpace(callerSid)) sb.Append($" --handoff-caller-sid={callerSid.Trim()}");
        if (HandoffStateStore.IsValidToken(token)) sb.Append($" --handoff-token={token}");
        sb.Append($" --handoff-view={view} --handoff-sort={sort} --handoff-desc={desc}");
        return sb.ToString();
    }

    public static ElevatedHandoffOptions Parse(string[]? args)
    {
        bool isHandoff = false;
        uint pid = 0;
        long ct = 0;
        string callerSid = "";
        string token = "";
        string view = "overview";
        string sortBy = "cpu";
        bool sortDesc = true;

        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                if (a.Equals("--elevated-handoff", StringComparison.OrdinalIgnoreCase))
                    isHandoff = true;
                else if (a.StartsWith("--handoff-pid=", StringComparison.OrdinalIgnoreCase) &&
                         uint.TryParse(a["--handoff-pid=".Length..], out uint hp))
                    pid = hp;
                else if (a.StartsWith("--handoff-ct=", StringComparison.OrdinalIgnoreCase) &&
                         long.TryParse(a["--handoff-ct=".Length..], out long hct))
                    ct = hct;
                else if (a.StartsWith("--handoff-caller-sid=", StringComparison.OrdinalIgnoreCase))
                    callerSid = a["--handoff-caller-sid=".Length..].Trim();
                else if (a.StartsWith("--handoff-token=", StringComparison.OrdinalIgnoreCase))
                {
                    string rawTok = a["--handoff-token=".Length..].Trim();
                    if (HandoffStateStore.IsValidToken(rawTok)) token = rawTok;
                }
                else if (a.StartsWith("--handoff-view=", StringComparison.OrdinalIgnoreCase))
                    view = NormalizeView(a["--handoff-view=".Length..]);
                else if (a.StartsWith("--handoff-sort=", StringComparison.OrdinalIgnoreCase))
                    sortBy = NormalizeSortBy(a["--handoff-sort=".Length..]);
                else if (a.StartsWith("--handoff-desc=", StringComparison.OrdinalIgnoreCase))
                {
                    string raw = a["--handoff-desc=".Length..].Trim();
                    if (raw == "0" || raw.Equals("false", StringComparison.OrdinalIgnoreCase))
                        sortDesc = false;
                    else if (raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase))
                        sortDesc = true;
                }
            }
        }

        return new ElevatedHandoffOptions(isHandoff, pid, view, sortBy, sortDesc, ct, callerSid, token);
    }
}

/// <summary>
/// Secure L2 Main Console host backed by WebView2 with zero listening ports (https://corespec.localhost/),
/// default --disable-gpu --disable-gpu-compositing (0 VRAM / 0 GPU interference),
/// strict URI/CSP/navigation lockdown, and explicit BrowserProcessExited lifecycle state machine.
/// </summary>
public sealed class MainConsoleHost
{
    public const string VirtualHost = "corespec.localhost";
    public const string VirtualOrigin = "https://corespec.localhost";
    public const string AppVersion = "2.0.1";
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
    private readonly EmbeddedAssetStore _assets;
    private readonly BoundedLogger _logger;
    private readonly Action<AppSettings> _onSettingsChanged;
    private readonly Action _onRequestExit;
    private readonly Action<bool>? _onPauseChanged;
    private readonly SynchronizationContext _uiSync;
    private readonly ElevationCoordinator _elevationCoord;

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private volatile L2LifecycleState _state = L2LifecycleState.Unloaded;
    private volatile bool _webViewReady;

    private ConsoleWindowForm? _form;
    private WebView2? _webView;
    private CoreWebView2Environment? _env;
    private uint _browserPid;
    private TaskCompletionSource<bool>? _browserExitTcs;
    private TaskCompletionSource<bool>? _uiReadyTcs;
    private System.Windows.Forms.Timer? _idleDisposeTimer;

    private readonly object _filterLock = new();
    private readonly TelemetryViewFilter _viewFilter = new();
    private HashSet<string> _visibleProcessCols = new(DefaultVisibleProcessColumns, StringComparer.OrdinalIgnoreCase);
    private string _activeView = "overview";
    private volatile int _replayOffsetSec;
    private long _lastPushedTimelineVersion = -1;
    private int _pushInFlightFlag;
    private int _fastPushInFlightFlag;
    private volatile bool _windowMinimized;
    private long _inactiveTrimEpoch;
    private bool _forceClosing;
    private bool _offscreenNoActivate;
    private Point? _offscreenOrigin;
    private string? _offscreenWebViewUserDataDir;

    private readonly object _workspaceLock = new();
    private PendingWorkspacePatch? _pendingWorkspacePatch;
    private System.Windows.Forms.Timer? _workspaceDebounceTimer;
    private Rectangle _lastValidNormalBounds;
    private bool _lastWindowMaximized;

    // Strictly in-memory session drawer restore for same-process L2 unload -> reopen (never saved to disk)
    private uint _sessionSelectedPid;
    private long _sessionSelectedCreateTime;
    private string _sessionDrawerTab = "overview";
    private string _serviceSearch = "";
    private volatile bool _hardwareSensorsPrimed;
    private long _hwViewEpoch;

    internal Action<string>? OutboundMessageObserverForTest { get; set; }
    internal Func<string, ControlActionResult>? OpenLogDirLauncherForTest { get; set; }
    internal Func<string, ControlActionResult>? OpenReleaseUrlLauncherForTest { get; set; }
    internal Func<ApplyUpdatePlan, ControlActionResult>? LaunchUpdateApplierForTest { get; set; }
    internal ReleaseUpdateService? ReleaseUpdateServiceOverrideForTest { get; set; }
    private ReleaseUpdateService? _releaseUpdateService;
    private int _updateOpInFlight;
    internal Func<string?, string?, string?, ControlActionResult>? StartupOpenLocationHookForTest { get; set; }
    internal Func<string?, ControlActionResult>? ProcessOpenLocationHookForTest { get; set; }
    internal bool WindowMinimizedForTest => _windowMinimized;
    internal void SetWindowMinimizedForTest(bool minimized) => _windowMinimized = minimized;
    internal long LastPushedTimelineVersionForTest => Interlocked.Read(ref _lastPushedTimelineVersion);
    internal IReadOnlyCollection<string> VisibleProcessColumnsForTest { get { lock (_filterLock) return _visibleProcessCols.ToArray(); } }

    private ElevatedHandoffSnapshot? _pendingHandoffSnapshot;
    private AutostartTakeoverSnapshot? _pendingTakeoverSnapshot;
    private bool _autoElevateDeclined;

    private uint? _pendingFocusPid;
    private long _pendingFocusCreateTime;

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
        _offscreenOrigin = offscreenOrigin;
        _offscreenWebViewUserDataDir = string.IsNullOrWhiteSpace(webViewUserDataDir)
            ? null
            : Path.GetFullPath(webViewUserDataDir.Trim());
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

    public void ApplyThemePalette(NativeThemePalette pal, string effectiveTheme)
    {
        _uiSync.Post(_ =>
        {
            try
            {
                if (_form != null && !_form.IsDisposed)
                    _form.BackColor = pal.Canvas;
                if (_webView != null && !_webView.IsDisposed)
                    _webView.DefaultBackgroundColor = pal.Canvas;
            }
            catch
            {
            }
            if (_state == L2LifecycleState.Active && _webView?.CoreWebView2 != null)
            {
                PostJsonToUi(new { type = "systemThemeChanged", effectiveTheme });
            }
        }, null);
    }

    public async Task ShowOrActivateAsync(uint? focusPid = null, long focusCreateTime = 0)
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            CancelIdleTimer();
            Interlocked.Increment(ref _inactiveTrimEpoch);

            if (focusPid.HasValue)
            {
                _pendingFocusPid = focusPid;
                _pendingFocusCreateTime = focusCreateTime;
                if (focusPid.Value > 0)
                {
                    string fKey = focusCreateTime > 0
                        ? $"{focusPid.Value}:{focusCreateTime}"
                        : $"{focusPid.Value}";
                    lock (_filterLock)
                    {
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

            if (_state == L2LifecycleState.Active && _form != null && !_form.IsDisposed)
            {
                ShowFormRespectingMode();
                if (focusPid is > 0) PushCurrentSnapshotImmediate();
                PushPendingFocusIfReady();
                return;
            }

            if (_state == L2LifecycleState.Suspended && _form != null && !_form.IsDisposed && _webView?.CoreWebView2 != null)
            {
                ShowFormRespectingMode();
                _webView.Visible = true;
                try { _webView.CoreWebView2.Resume(); } catch { }
                _windowMinimized = false;
                try
                {
                    _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                }
                catch
                {
                }
                _state = L2LifecycleState.Active;
                if (_webView != null) _webViewReady = true;
                Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
                string activeViewSnap;
                lock (_filterLock) activeViewSnap = _activeView;
                _engine.SetTier1Active(true);
                SetSamplingView(activeViewSnap);
                bool isHw = activeViewSnap == "hardware";
                SetHardwareViewState(isHw);
                if (activeViewSnap == "network") _engine.RequestImmediateConnectionRefresh();
                PostJsonToUi(new { type = "lifecycle", state = "active", isPaused = _engine.IsPaused });
                if (isHw)
                {
                    long epoch = Interlocked.Increment(ref _hwViewEpoch);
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

            await InitializeFreshWebViewLockedAsync();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<bool> WaitUiReadyAsync(int timeoutMs = 15000)
    {
        var tcs = _uiReadyTcs;
        if (tcs == null) return false;
        var winner = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        return winner == tcs.Task && tcs.Task.Result;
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
        bool canPush = (_state == L2LifecycleState.Active && _webViewReady) || OutboundMessageObserverForTest != null;
        if (!canPush || _windowMinimized || _replayOffsetSec > 0 || _engine.IsPaused)
            return;
        if (Interlocked.CompareExchange(ref _fastPushInFlightFlag, 1, 0) != 0)
            return;

        try
        {
            string json = JsonSerializer.Serialize(new { type = "telemetry.fast", data = fast }, JsonOpts);
            PostRawJsonToUi(json);
        }
        catch
        {
        }
        finally
        {
            Interlocked.Exchange(ref _fastPushInFlightFlag, 0);
        }
    }

    public void PushPauseState(bool isPaused)
    {
        if ((_state == L2LifecycleState.Active && _webViewReady) || OutboundMessageObserverForTest != null)
        {
            PostJsonToUi(new { type = "telemetry.paused", isPaused });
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
        bool canPush = (_state == L2LifecycleState.Active && _webViewReady) || OutboundMessageObserverForTest != null;
        if (!canPush || _windowMinimized || _replayOffsetSec > 0 || _engine.IsPaused)
            return null;
        if (Interlocked.CompareExchange(ref _pushInFlightFlag, 1, 0) != 0)
            return null;

        TelemetryViewFilterSnapshot filterSnap = CloneFilterSnapshot(clearResetFlag: true);
        HashSet<string> visibleCols = CloneVisibleProcessCols();

        return Task.Run(() =>
        {
            try
            {
                bool stillCanPush = (_state == L2LifecycleState.Active && _webViewReady) || OutboundMessageObserverForTest != null;
                if (!stillCanPush || _windowMinimized || _replayOffsetSec > 0 || _engine.IsPaused)
                    return;
                int suspendedCount = _processCtrl.GetCachedSuspendedCount() > 0
                    ? _processCtrl.GetAliveSuspendedLedger(frame.AllProcesses, frame.ProcessScanStartTicks).Count
                    : 0;
                var snap = _engine.BuildSnapshot(ProjectionFilter(filterSnap), 0, suspendedCount);
                long lastTlVer = Interlocked.Read(ref _lastPushedTimelineVersion);
                bool timelineUnchanged = lastTlVer >= 0 && snap.TimelineVersion == lastTlVer;
                var slimSnap = SlimLiveSnapshot(snap, filterSnap, visibleCols, timelineUnchanged);
                string json = timelineUnchanged
                    ? JsonSerializer.Serialize(new { type = "telemetry", data = slimSnap, timelineUnchanged = true }, JsonOpts)
                    : JsonSerializer.Serialize(new { type = "telemetry", data = slimSnap }, JsonOpts);
                PostRawJsonToUi(json);
                if (!timelineUnchanged)
                {
                    Interlocked.CompareExchange(ref _lastPushedTimelineVersion, snap.TimelineVersion, lastTlVer);
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _pushInFlightFlag, 0);
            }
        });
    }

    internal static TelemetrySnapshot SlimLiveSnapshot(
        TelemetrySnapshot snap,
        TelemetryViewFilterSnapshot filterSnap,
        IReadOnlySet<string> visibleCols,
        bool timelineUnchanged)
    {
        var timelineOut = timelineUnchanged ? Array.Empty<HistoryTickSummary>() : snap.Timeline;
        bool isOverview = string.Equals(filterSnap.ActiveView, "overview", StringComparison.OrdinalIgnoreCase);

        if (!isOverview)
        {
            return timelineUnchanged ? snap with { Timeline = timelineOut } : snap;
        }

        var diskOut = snap.Disk.Drives.Count > 0
            ? snap.Disk with { Drives = Array.Empty<DiskDriveTelemetry>() }
            : snap.Disk;
        var netOut = snap.Network.Adapters.Count > 0
            ? snap.Network with { Adapters = Array.Empty<NetworkAdapterTelemetry>() }
            : snap.Network;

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

    // ruleBadge is computed locally. Use stable PID rank instead of the unknown-column
    // CPU fallback, which would reorder rows every tick and invalidate local sorting.
    private static TelemetryViewFilterSnapshot ProjectionFilter(TelemetryViewFilterSnapshot filter) =>
        filter.SortBy == "ruleBadge" ? filter with { SortBy = "pid", SortDesc = false } : filter;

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
                IncludeCpuHist: _viewFilter.IncludeCpuHist);
            if (clearResetFlag)
                _viewFilter.ResetStabilizer = false;
            return snap;
        }
    }

    public async Task SuspendToTrayAsync()
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            if (_state != L2LifecycleState.Active) return;

            _webViewReady = false;
            _windowMinimized = false;
            CaptureFormGeometry(debouncePersist: false);
            PostJsonToUi(new { type = "lifecycle", state = "paused" });
            _engine.SetTier1Active(false);
            _engine.SetNetworkFocus(null, 0);
            SetHardwareViewState(false);

            // Allow renderer's synchronous lifecycle:paused handler to emit queued workspace.save IPC before freezing
            await Task.Delay(60);
            FlushPendingWorkspaceState();

            if (_form != null && !_form.IsDisposed)
                _form.Hide();

            if (_webView?.CoreWebView2 != null)
            {
                _webView.Visible = false;
                try
                {
                    await _webView.CoreWebView2.TrySuspendAsync();
                }
                catch
                {
                }
            }

            _state = L2LifecycleState.Suspended;

            var settings = _settingsStore.Load();
            if (settings.L2IdleDisposeSec == 0)
            {
                await DisposeWebViewLockedAsync();
            }
            else
            {
                if (settings.L2IdleDisposeSec > 0)
                {
                    StartIdleTimer(settings.L2IdleDisposeSec);
                }
                ScheduleInactiveMemoryTrim(Interlocked.Increment(ref _inactiveTrimEpoch));
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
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
        _webViewReady = false;
        _windowMinimized = false;
        Interlocked.Increment(ref _inactiveTrimEpoch);
        CancelIdleTimer();
        CaptureFormGeometry(debouncePersist: false);
        FlushPendingWorkspaceState();
        CancelWorkspaceDebounceTimer();
        _engine.SetTier1Active(false);
        _engine.SetNetworkFocus(null, 0);
        SetHardwareViewState(false);

        if (_state == L2LifecycleState.Unloaded && _webView == null && _form == null)
            return;

        _state = L2LifecycleState.Disposing;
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
        _engine.SetOwnedWebViewBrowserPid(0);
        _state = L2LifecycleState.Unloaded;
        _logger.Info("WebView2", $"Sync shutdown unloaded browserPid={pidToWait}.");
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

    private async Task InitializeFreshWebViewLockedAsync()
    {
        _webViewReady = false;
        _windowMinimized = false;
        Interlocked.Increment(ref _inactiveTrimEpoch);
        Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
        _state = L2LifecycleState.Initializing;
        _uiReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            var settings = _settingsStore.Load();
            string effectiveTheme = SystemThemeHelper.ResolveEffectiveTheme(settings);
            var pal = DesignTokenPaletteLoader.Load(_assets, settings.Palette, effectiveTheme, settings.A11y);

            string browserArgs = BuildWebViewBrowserArguments(settings.HardwareGpuAccel);

            string userDataDir = _offscreenWebViewUserDataDir ?? AppPaths.GetWebView2UserDataDir(_engine.IsElevated);
            Directory.CreateDirectory(userDataDir);
            var envOpts = new CoreWebView2EnvironmentOptions(browserArgs)
            {
                EnableTrackingPrevention = false,
                AreBrowserExtensionsEnabled = false
            };
            _env = await CoreWebView2Environment.CreateAsync(null, userDataDir, envOpts);

            _browserExitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _env.BrowserProcessExited += OnBrowserProcessExited;

            double dpiScale = GetTargetDpiScale(_offscreenOrigin ?? Cursor.Position);
            var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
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

            int minW = Math.Min((int)Math.Round(960 * dpiScale), wa.Width);
            int minH = Math.Min((int)Math.Round(640 * dpiScale), wa.Height);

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
                _form.MinimumSize = new Size(Math.Min(minW, _form.Width), Math.Min(minH, _form.Height));
            }
            else if (TryGetRestoredWindowBounds(settings, out var restoredBounds, out bool restoredMax))
            {
                var targetCenter = new Point(
                    restoredBounds.X + restoredBounds.Width / 2,
                    restoredBounds.Y + restoredBounds.Height / 2);
                double targetDpiScale = GetTargetDpiScale(targetCenter);
                var targetWa = Screen.FromPoint(targetCenter).WorkingArea;
                int targetMinW = Math.Min((int)Math.Round(960 * targetDpiScale), targetWa.Width);
                int targetMinH = Math.Min((int)Math.Round(640 * targetDpiScale), targetWa.Height);

                _form.StartPosition = FormStartPosition.Manual;
                _form.MinimumSize = new Size(Math.Min(targetMinW, restoredBounds.Width), Math.Min(targetMinH, restoredBounds.Height));
                _form.Bounds = restoredBounds;
                _lastValidNormalBounds = restoredBounds;
                _lastWindowMaximized = restoredMax;
                if (restoredMax)
                    _form.WindowState = FormWindowState.Maximized;
            }
            else
            {
                _form.ClientSize = new Size(targetClientW, targetClientH);
                _form.MinimumSize = new Size(Math.Min(minW, _form.Width), Math.Min(minH, _form.Height));
            }

            try
            {
                var exeIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "");
                if (exeIcon != null) _form.Icon = exeIcon;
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

            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = pal.Canvas
            };
            _form.Controls.Add(_webView);

            ShowFormRespectingMode();

            await _webView.EnsureCoreWebView2Async(_env);
            var core = _webView.CoreWebView2;

            _browserPid = core.BrowserProcessId;
            _engine.SetOwnedWebViewBrowserPid(_browserPid);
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

            core.AddWebResourceRequestedFilter(VirtualOrigin + "/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;
            core.NavigationStarting += OnNavigationStarting;
            core.NewWindowRequested += (_, e) => { e.Handled = true; };
            core.WebMessageReceived += OnWebMessageReceived;
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                    _webViewReady = false;
                _logger.Error("WebView2", $"ProcessFailed kind={e.ProcessFailedKind}");
            };

            _state = L2LifecycleState.Active;
            _webViewReady = _webView != null && !_webView.IsDisposed && _webView.CoreWebView2 != null;
            string activeViewSnap;
            lock (_filterLock) activeViewSnap = _activeView;
            _engine.SetTier1Active(true);
            SetSamplingView(activeViewSnap);
            SetHardwareViewState(activeViewSnap == "hardware");
            if (activeViewSnap == "network") _engine.RequestImmediateConnectionRefresh();

            core.Navigate(VirtualOrigin + "/index.html");
        }
        catch (Exception ex)
        {
            _webViewReady = false;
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
            if (_env != null)
            {
                _env.BrowserProcessExited -= OnBrowserProcessExited;
                _env = null;
            }
            _browserPid = 0;
            _engine.SetOwnedWebViewBrowserPid(0);
            _state = L2LifecycleState.Unloaded;
            throw;
        }
    }

    private void ShowFormRespectingMode()
    {
        if (_form == null || _form.IsDisposed) return;
        if (_offscreenNoActivate)
        {
            if (_offscreenOrigin.HasValue) _form.Location = _offscreenOrigin.Value;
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

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_forceClosing || e.CloseReason == CloseReason.WindowsShutDown)
        {
            CaptureFormGeometry(debouncePersist: false);
            FlushPendingWorkspaceState();
            return;
        }

        CaptureFormGeometry(debouncePersist: false);
        FlushPendingWorkspaceState();

        var settings = _settingsStore.Load();
        if (settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            _ = SuspendToTrayAsync();
        }
        else
        {
            e.Cancel = true;
            _uiSync.Post(_ => _onRequestExit(), null);
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_env == null) return;
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals(VirtualHost, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string rel = uri.AbsolutePath.TrimStart('/');
        if (string.IsNullOrEmpty(rel)) rel = "index.html";

        if (_assets.TryOpenStream(rel, out Stream? stream, out string contentType) && stream != null)
        {
            string headers = $"Content-Type: {contentType}\r\nContent-Security-Policy: {StrictCsp}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store";
            e.Response = _env.CreateWebResourceResponse(stream, 200, "OK", headers);
        }
        else
        {
            var notFound = new MemoryStream(NotFoundBytes, writable: false);
            e.Response = _env.CreateWebResourceResponse(notFound, 404, "Not Found", "Content-Type: text/plain; charset=utf-8");
        }
    }

    private static void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
            !uri.Host.Equals(VirtualHost, StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Strict origin check via Uri.TryCreate
        if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var srcUri) ||
            !srcUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
            !srcUri.Host.Equals(VirtualHost, StringComparison.OrdinalIgnoreCase))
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
                _session.Changed += PushGovernanceState;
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
                    if (cores.Length != 1 || cores[0].CpuSetId == 0)
                        return ControlActionResult.Fail("INVALID_CPU_SET", 0, "CPU 集不存在或映射不唯一。");
                    mapped.Add(cores[0].CpuSetId);
                }
                return _processCtrl.SetCpuSets(pid, ct, mapped.ToArray(), name);
        }
        return ControlActionResult.Fail("INVALID_ARGUMENT", 0, "高级控制参数缺失或超出范围。");
    }

    private object GovernanceState(GovernanceSession g)
    {
        IReadOnlyList<PowerPlanInfo> plans;
        try { plans = g.Power.ListPowerPlans(); }
        catch (Exception ex)
        {
            _logger.Warn("Governance", ex.Message);
            plans = Array.Empty<PowerPlanInfo>();
        }
        return new
        {
            config = g.Config, summary = g.Engine.GetSummary() with { ActionLogCount = g.Log.Count },
            activeRestraints = g.Engine.GetActiveRestraints(), powerPlans = plans, actionLog = g.Log.Query()
        };
    }

    internal void PushGovernanceState()
    {
        if (((_state == L2LifecycleState.Active && _webViewReady) || OutboundMessageObserverForTest != null) &&
            Governance is { } g)
            PostJsonToUi(new { type = "governance.changed", data = GovernanceState(g) });
    }

    private static List<T> EditRules<T>(List<T> current, JsonElement payload, string key, bool delete)
        where T : GovernanceRule
    {
        var list = new List<T>(current);
        if (delete)
        {
            string id = GetString(payload, "id").Trim();
            if (list.RemoveAll(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) != 1)
                throw new ArgumentException("未找到唯一匹配的规则。");
        }
        else
        {
            if (payload.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("规则载荷必须是 JSON 对象。");
            var body = payload.TryGetProperty(key, out var nested) || payload.TryGetProperty("rule", out nested)
                ? nested : payload;
            var rule = body.Deserialize<T>(JsonOpts) ?? throw new ArgumentException("缺少规则。");
            int index = list.FindIndex(r => string.Equals(r.Id, rule.Id, StringComparison.OrdinalIgnoreCase));
            if (index < 0) list.Add(rule); else list[index] = rule;
        }
        return list;
    }

    private static GovernanceConfig MergeGovernanceConfig(GovernanceConfig current, JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) throw new ArgumentException("配置载荷必须是 JSON 对象。");
        var body = payload.TryGetProperty("config", out var nested) ? nested : payload;
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            throw new ArgumentException("配置载荷不能为空。");
        if (payload.TryGetProperty("config", out _) && GetOptionalBool(body, "masterEnabled") != null &&
            (body.TryGetProperty("version", out _) || body.TryGetProperty("rules", out _) || body.TryGetProperty("proBalance", out _)))
            return body.Deserialize<GovernanceConfig>(JsonOpts) ?? throw new ArgumentException("缺少配置。");

        var next = current with { };
        bool touched = false;
        if (GetOptionalBool(body, "masterEnabled") is bool m) { next = next with { MasterEnabled = m }; touched = true; }
        if (body.TryGetProperty("proBalance", out var pb) && pb.ValueKind == JsonValueKind.Object) { next = next with { ProBalance = pb.Deserialize<ProBalanceConfig>(JsonOpts) ?? next.ProBalance }; touched = true; }
        if (body.TryGetProperty("smartTrim", out var st) && st.ValueKind == JsonValueKind.Object) { next = next with { SmartTrim = st.Deserialize<SmartTrimConfig>(JsonOpts) ?? next.SmartTrim }; touched = true; }
        if (body.TryGetProperty("performanceMode", out var pm) && pm.ValueKind == JsonValueKind.Object) { next = next with { PerformanceMode = pm.Deserialize<PerformanceModeConfig>(JsonOpts) ?? next.PerformanceMode }; touched = true; }
        if (body.TryGetProperty("rules", out var rl) && rl.ValueKind == JsonValueKind.Array) { next = next with { Rules = rl.Deserialize<List<ProcessRule>>(JsonOpts) ?? next.Rules }; touched = true; }
        if (body.TryGetProperty("cpuLimiterRules", out var cl) && cl.ValueKind == JsonValueKind.Array) { next = next with { CpuLimiterRules = cl.Deserialize<List<CpuLimiterRule>>(JsonOpts) ?? next.CpuLimiterRules }; touched = true; }
        if (body.TryGetProperty("watchdogRules", out var wl) && wl.ValueKind == JsonValueKind.Array) { next = next with { WatchdogRules = wl.Deserialize<List<WatchdogRule>>(JsonOpts) ?? next.WatchdogRules }; touched = true; }
        return touched ? next : throw new ArgumentException("未包含有效的治理配置项。");
    }

    private void ApplyOptionalNetworkFocus(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("networkFocus", out var nf)) return;
        if (nf.ValueKind == JsonValueKind.Null) _engine.SetNetworkFocus(null, 0);
        else if (nf.ValueKind == JsonValueKind.Object)
        { uint fp = GetUInt(nf, "pid"); _engine.SetNetworkFocus(fp > 0 ? fp : null, GetLong(nf, "createTime")); }
    }

    private void HandleGovernance(string reqId, string cmd, JsonElement p)
    {
        if (Governance is not { } g)
        {
            PostReply(reqId, false, "NOT_INITIALIZED", 0, "治理引擎尚未初始化。");
            return;
        }
        void Reply(object data) => PostReply(reqId, true, "OK", 0, "ok", data);
        bool delete = cmd.StartsWith("governance.delete", StringComparison.Ordinal);
        Func<GovernanceConfig, GovernanceConfig> mutate;
        switch (cmd)
        {
            case "governance.getState": Reply(GovernanceState(g)); return;
            case "governance.saveConfig":
                mutate = cur => MergeGovernanceConfig(cur, p);
                break;
            case "governance.upsertRule":
            case "governance.deleteRule":
                mutate = cur => cur with { Rules = EditRules(cur.Rules, p, "rule", delete) }; break;
            case "governance.upsertLimiter":
            case "governance.deleteLimiter":
                mutate = cur => cur with { CpuLimiterRules = EditRules(cur.CpuLimiterRules, p, "limiter", delete) }; break;
            case "governance.upsertWatchdog":
            case "governance.deleteWatchdog":
                mutate = cur => cur with { WatchdogRules = EditRules(cur.WatchdogRules, p, "watchdog", delete) }; break;
            case "governance.getActionLog":
                Reply(g.Log.Query(GetOptionalString(p, "category"), GetOptionalString(p, "search"),
                    GetOptionalInt(p, "limit") ?? 500)); return;
            case "governance.clearActionLog":
                g.Log.Clear(); Reply(GovernanceState(g)); PushGovernanceState(); return;
            case "governance.exportActionLog": Reply(g.Log.ExportText()); return;
            case "governance.listPowerPlans": Reply(g.Power.ListPowerPlans()); return;
            case "governance.setPowerPlan":
                if (_offscreenNoActivate || g.Power is GovernanceSession.ReadOnlyPlans || !Guid.TryParse(GetString(p, "guid"), out var id) || id == Guid.Empty)
                {
                    PostReply(reqId, false, "INVALID_POWER_PLAN", 0, "无效或不允许切换的电源方案。"); return;
                }
                bool ok = g.Power.SetActivePowerPlan(id, out uint error);
                g.Log.Record("Manual", "", 0, "", cmd, ok ? "OK" : "FAILED", id.ToString());
                PostReply(reqId, ok, ok ? "OK" : "POWER_PLAN_FAILED", (int)error,
                    ok ? "电源方案已切换。" : "电源方案切换失败。", GovernanceState(g));
                PushGovernanceState(); return;
            case "governance.triggerSmartTrimNow":
                if (_offscreenNoActivate) throw new InvalidOperationException("离屏验证禁止批量修剪。");
                var procs = _engine.GetLatestRawFrame()?.AllProcesses;
                Reply(new { count = procs == null ? 0 : g.Engine.TriggerSmartTrimNow(procs) });
                PushGovernanceState(); return;
            case "governance.restoreProBalanceNow":
                if (string.Equals(GetOptionalString(p, "owner"), "Watchdog", StringComparison.OrdinalIgnoreCase))
                {
                    uint wPid = GetUInt(p, "pid");
                    long wCt = GetLong(p, "createTime");
                    if (wPid == 0 || wCt <= 0) { PostReply(reqId, false, "INVALID_IDENTITY", 0, "恢复 Watchdog 临时抑制必须提供完整的进程号与创建时间。", GovernanceState(g)); return; }
                    bool restored = g.Engine.RestoreWatchdog(wPid, wCt);
                    PostReply(reqId, restored, restored ? "OK" : "NOT_FOUND", 0,
                        restored ? "已恢复该进程的 I/O 优先级。" : "未找到对应的活跃 Watchdog 抑制或恢复未确认。", GovernanceState(g));
                    PushGovernanceState(); return;
                }
                g.Engine.RestoreProBalanceNow(); Reply(GovernanceState(g)); PushGovernanceState(); return;
            default: PostReply(reqId, false, "UNKNOWN_COMMAND", 0, "未知治理指令。"); return;
        }
        g.UpdateConfig(cur =>
        {
            var next = mutate(cur);
            if (_offscreenNoActivate && next.MasterEnabled)
                throw new InvalidOperationException("离屏验证禁止启用自动治理。");
            return next;
        });
        Reply(GovernanceState(g));
    }

    private async Task HandleCommandAsync(string reqId, string cmd, JsonElement payload)
    {
        try
        {
            if (cmd.StartsWith("governance.", StringComparison.Ordinal))
            {
                HandleGovernance(reqId, cmd, payload);
                return;
            }
            switch (cmd)
            {
                case "ui.ready":
                {
                    _uiReadyTcs?.TrySetResult(true);
                    var settings = _settingsStore.Load();
                    var initCols = BuildVisibleProcessCols(settings.TablePrefs.TryGetValue("process", out var readyProcPref) ? readyProcPref : null);
                    lock (_filterLock)
                    {
                        _visibleProcessCols = initCols;
                    }
                    Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
                    string effectiveTheme = SystemThemeHelper.ResolveEffectiveTheme(settings);
                    var autoStartDto = _autoStartMgr.GetStatus().ToClientDto();
                    string elevationCap = TokenPrivilegeHelper.GetElevationCapabilityString();
                    var handoffSnap = _pendingHandoffSnapshot;
                    _pendingHandoffSnapshot = null;
                    bool autoElevateDeclined = _autoElevateDeclined;
                    _autoElevateDeclined = false;

                    var filterSnap = CloneFilterSnapshot(clearResetFlag: false);
                    SetSamplingView(filterSnap.ActiveView);
                    bool initHardware = string.Equals(filterSnap.ActiveView, "hardware", StringComparison.OrdinalIgnoreCase);
                    SetHardwareViewState(initHardware);
                    if (filterSnap.ActiveView == "network") _engine.RequestImmediateConnectionRefresh();
                    long hwEpoch = initHardware ? Interlocked.Increment(ref _hwViewEpoch) : 0;
                    var (ledger, snap, rawAllProcs) = await Task.Run(() =>
                    {
                        if (initHardware)
                        {
                            TryPrimeHardwareSensors(hwEpoch);
                        }
                        var (rawProcs, scanTicks) = GetFreshLedgerSnapshot();
                        var l = _processCtrl.GetAliveSuspendedLedger(rawProcs, scanTicks);
                        var s = _engine.BuildSnapshot(ProjectionFilter(filterSnap), 0, l.Count);
                        return (l, s, rawProcs);
                    });

                    object? sessionRestore = null;
                    if (_sessionSelectedPid > 0 && _sessionSelectedCreateTime > 0)
                    {
                        var checkList = rawAllProcs is { Count: > 0 } ? rawAllProcs : snap.Processes;
                        bool stillAlive = checkList.Any(p =>
                            p.Pid == _sessionSelectedPid && p.CreateTime == _sessionSelectedCreateTime);
                        if (stillAlive)
                        {
                            sessionRestore = new
                            {
                                selectedPid = _sessionSelectedPid,
                                selectedCreateTime = _sessionSelectedCreateTime.ToString(CultureInfo.InvariantCulture),
                                drawerTab = _sessionDrawerTab
                            };
                        }
                        else
                        {
                            _sessionSelectedPid = 0;
                            _sessionSelectedCreateTime = 0;
                        }
                    }

                    PostReply(reqId, true, "OK", 0, "ready", new
                    {
                        appVersion = AppVersion,
                        updateCertificateFingerprint = ReleaseUpdateService.EmbeddedCertificateSha256,
                        governance = Governance == null ? null : GovernanceState(Governance),
                        settings,
                        workspace = settings.Workspace,
                        isPaused = _engine.IsPaused,
                        sessionRestore,
                        autoStart = autoStartDto,
                        autoStartStatus = autoStartDto,
                        elevationCapability = elevationCap,
                        autoElevateDeclined,
                        handoffContext = handoffSnap?.ToUiHandoffContextDto(),
                        suspendedLedger = ledger,
                        suspendedLedgerCount = ledger.Count,
                        isElevated = _engine.IsElevated,
                        perProcessNetStatus = _engine.PerProcessNetStatus,
                        perProcessNetError = _engine.PerProcessNetError,
                        effectiveTheme,
                        initialView = filterSnap.ActiveView,
                        initialSortBy = filterSnap.SortBy,
                        initialSortDesc = filterSnap.SortDesc,
                        topology = _engine.Topology,
                        snapshot = snap
                    });
                    PushPendingFocusIfReady();
                    break;
                }

                case "view.state":
                case "process.setQuery":
                case "query.update":
                {
                    string prevActiveView;
                    string nextActiveView;
                    int prevReplayOffset;
                    int nextReplayOffset;
                    bool revealedSlimCol = false;
                    uint? syncSelPid = null;
                    long? syncSelCt = null;
                    bool shouldSyncSelectedProcess = false;

                    lock (_filterLock)
                    {
                        prevActiveView = _activeView;
                        prevReplayOffset = _replayOffsetSec;
                        if (payload.ValueKind == JsonValueKind.Object)
                        {
                            string? rawView = null;
                            if (payload.TryGetProperty("activeView", out var av) && av.ValueKind == JsonValueKind.String)
                                rawView = av.GetString();
                            else if (payload.TryGetProperty("view", out var vw) && vw.ValueKind == JsonValueKind.String)
                                rawView = vw.GetString();
                            if (rawView != null)
                            {
                                _activeView = ElevatedHandoffArgs.NormalizeView(rawView, _activeView);
                                _viewFilter.ActiveView = _activeView;
                            }
                            if (payload.TryGetProperty("sortBy", out var sb) && sb.ValueKind == JsonValueKind.String)
                                _viewFilter.SortBy = ElevatedHandoffArgs.NormalizeSortBy(sb.GetString());
                            if (payload.TryGetProperty("sortDesc", out var sd) && (sd.ValueKind == JsonValueKind.True || sd.ValueKind == JsonValueKind.False))
                                _viewFilter.SortDesc = sd.GetBoolean();
                            if (payload.TryGetProperty("search", out var sr) && sr.ValueKind == JsonValueKind.String)
                                _viewFilter.Search = sr.GetString() ?? "";
                            if (payload.TryGetProperty("category", out var cat) && cat.ValueKind == JsonValueKind.String)
                                _viewFilter.Category = cat.GetString() ?? "all";
                            if (payload.TryGetProperty("selectedKey", out var sk))
                            {
                                string? keyStr = sk.ValueKind == JsonValueKind.String ? sk.GetString() : null;
                                _viewFilter.SelectedKey = keyStr;
                                UpdateSessionRestoreKey(keyStr);
                                shouldSyncSelectedProcess = true;
                                if (TryParseProcessKey(keyStr, out uint parsedPid, out long parsedCt))
                                {
                                    syncSelPid = parsedPid;
                                    syncSelCt = parsedCt > 0 ? parsedCt : null;
                                }
                            }
                            if (payload.TryGetProperty("drawerTab", out var dt) && dt.ValueKind == JsonValueKind.String)
                            {
                                string? tab = dt.GetString()?.Trim();
                                if (!string.IsNullOrEmpty(tab)) _sessionDrawerTab = tab;
                            }
                            if (payload.TryGetProperty("clusterFilter", out var cf))
                                _viewFilter.ClusterFilter = cf.ValueKind == JsonValueKind.String ? (cf.GetString() ?? "all") : "all";
                            if (payload.TryGetProperty("coreFilterIndex", out var cfi))
                                _viewFilter.CoreFilterIndex = cfi.ValueKind == JsonValueKind.Number && cfi.TryGetInt32(out int cfIdx) ? cfIdx : null;
                            if (payload.TryGetProperty("replayOffsetSec", out var ro) && ro.ValueKind == JsonValueKind.Number)
                                _replayOffsetSec = Math.Clamp(ro.GetInt32(), 0, 59);
                            if (payload.TryGetProperty("netDomain", out var nd))
                                _viewFilter.NetDomain = nd.ValueKind == JsonValueKind.String ? (nd.GetString() ?? "ALL") : "ALL";
                            if (payload.TryGetProperty("netSearch", out var ns))
                                _viewFilter.NetSearch = ns.ValueKind == JsonValueKind.String ? (ns.GetString() ?? "") : "";
                            if (payload.TryGetProperty("serviceSearch", out var ss) && ss.ValueKind == JsonValueKind.String)
                                _serviceSearch = ss.GetString() ?? "";
                            if (payload.TryGetProperty("netSortBy", out var nsb) && nsb.ValueKind == JsonValueKind.String)
                                _viewFilter.NetSortBy = NormalizeNetSortBy(nsb.GetString());
                            if (payload.TryGetProperty("netSortDesc", out var nsd) && (nsd.ValueKind == JsonValueKind.True || nsd.ValueKind == JsonValueKind.False))
                                _viewFilter.NetSortDesc = nsd.GetBoolean();
                            if (payload.TryGetProperty("includeCpuHist", out var ich) && (ich.ValueKind == JsonValueKind.True || ich.ValueKind == JsonValueKind.False))
                                _viewFilter.IncludeCpuHist = ich.GetBoolean();
                            if (payload.TryGetProperty("visibleColumns", out var vc) && vc.ValueKind == JsonValueKind.Array)
                            {
                                var nextCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                foreach (var item in vc.EnumerateArray())
                                {
                                    if (item.ValueKind == JsonValueKind.String)
                                    {
                                        string? colId = item.GetString()?.Trim();
                                        if (!string.IsNullOrEmpty(colId))
                                            nextCols.Add(colId);
                                    }
                                }
                                revealedSlimCol = IsAnySlimmedColumnRevealed(_visibleProcessCols, nextCols);
                                _visibleProcessCols = nextCols;
                            }
                            if (payload.TryGetProperty("pinnedKeys", out var pk) && pk.ValueKind == JsonValueKind.Array)
                            {
                                _viewFilter.PinnedKeys.Clear();
                                int count = 0;
                                foreach (var item in pk.EnumerateArray())
                                {
                                    if (count >= 100) break;
                                    if (item.ValueKind == JsonValueKind.String)
                                    {
                                        string? key = item.GetString();
                                        if (!string.IsNullOrWhiteSpace(key))
                                        {
                                            _viewFilter.PinnedKeys.Add(key);
                                            count++;
                                        }
                                    }
                                }
                            }
                            if (payload.TryGetProperty("resetStabilizer", out var rs) && (rs.ValueKind == JsonValueKind.True || rs.ValueKind == JsonValueKind.False))
                                _viewFilter.ResetStabilizer = rs.GetBoolean();
                        }
                        nextActiveView = _activeView;
                        nextReplayOffset = _replayOffsetSec;
                    }

                    if (shouldSyncSelectedProcess)
                    {
                        _engine.SetSelectedProcess(syncSelPid, syncSelCt);
                    }

                    bool wasHardware = string.Equals(prevActiveView, "hardware", StringComparison.OrdinalIgnoreCase);
                    bool isHardware = string.Equals(nextActiveView, "hardware", StringComparison.OrdinalIgnoreCase);

                    if (!string.Equals(prevActiveView, nextActiveView, StringComparison.OrdinalIgnoreCase) ||
                        prevReplayOffset != nextReplayOffset ||
                        revealedSlimCol)
                    {
                        Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
                    }

                    SetSamplingView(nextActiveView);
                    ApplyOptionalNetworkFocus(payload);
                    SetHardwareViewState(isHardware);
                    if (nextActiveView == "network") _engine.RequestImmediateConnectionRefresh();

                    bool shouldPrimeHardware = isHardware && (!wasHardware || !_hardwareSensorsPrimed || _engine.IsPaused);
                    long hwEpoch = shouldPrimeHardware ? Interlocked.Increment(ref _hwViewEpoch) : 0;

                    var filterSnap = CloneFilterSnapshot(clearResetFlag: true);
                    _engine.SetPortSearchActive(
                        nextReplayOffset == 0 &&
                        !string.IsNullOrEmpty(filterSnap.Search) &&
                        filterSnap.Search.TrimStart().StartsWith(':'));
                    var snap = await Task.Run(() =>
                    {
                        if (shouldPrimeHardware)
                        {
                            TryPrimeHardwareSensors(hwEpoch);
                        }
                        var (rawProcs, scanTicks) = GetFreshLedgerSnapshot();
                        int suspendedCount = _processCtrl.GetAliveSuspendedLedger(rawProcs, scanTicks).Count;
                        return _engine.BuildSnapshot(ProjectionFilter(filterSnap), nextReplayOffset, suspendedCount);
                    });
                    PostReply(reqId, true, "OK", 0, "updated", snap);
                    if (revealedSlimCol && nextReplayOffset == 0)
                    {
                        PushSnapshotObjectIfActive(snap);
                    }
                    break;
                }

                case "view.setActive":
                {
                    string? rawView = GetOptionalString(payload, "view") ?? GetOptionalString(payload, "activeView");
                    string nextActiveView;
                    int nextReplayOffset;
                    lock (_filterLock)
                    {
                        _activeView = ElevatedHandoffArgs.NormalizeView(rawView, _activeView);
                        _viewFilter.ActiveView = _activeView;
                        nextActiveView = _activeView;
                        nextReplayOffset = _replayOffsetSec;
                    }

                    Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
                    bool isHardware = string.Equals(nextActiveView, "hardware", StringComparison.OrdinalIgnoreCase);
                    SetSamplingView(nextActiveView);
                    ApplyOptionalNetworkFocus(payload);
                    SetHardwareViewState(isHardware);
                    if (nextActiveView == "network") _engine.RequestImmediateConnectionRefresh();

                    long hwEpoch = isHardware ? Interlocked.Increment(ref _hwViewEpoch) : 0;
                    var filterSnap = CloneFilterSnapshot(clearResetFlag: true);
                    var snap = await Task.Run(() =>
                    {
                        if (isHardware)
                        {
                            TryPrimeHardwareSensors(hwEpoch);
                        }
                        var (rawProcs, scanTicks) = GetFreshLedgerSnapshot();
                        int suspendedCount = _processCtrl.GetAliveSuspendedLedger(rawProcs, scanTicks).Count;
                        return _engine.BuildSnapshot(ProjectionFilter(filterSnap), nextReplayOffset, suspendedCount);
                    });
                    PostReply(reqId, true, "OK", 0, "updated", snap);
                    if (isHardware && nextReplayOffset == 0 && Interlocked.Read(ref _hwViewEpoch) == hwEpoch)
                    {
                        PushSnapshotObjectIfActive(snap);
                    }
                    break;
                }

                case "process.select":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string? rawKey = GetOptionalString(payload, "key") ?? GetOptionalString(payload, "selectedKey");
                    string? drawerTab = GetOptionalString(payload, "drawerTab");

                    if (pid == 0 && !string.IsNullOrWhiteSpace(rawKey) &&
                        TryParseProcessKey(rawKey, out uint keyPid, out long keyCt))
                    {
                        pid = keyPid;
                        if (ct <= 0 && keyCt > 0) ct = keyCt;
                    }

                    JsonElement ichEl = default;
                    bool hasIncludeHist = payload.ValueKind == JsonValueKind.Object &&
                                          payload.TryGetProperty("includeCpuHist", out ichEl) &&
                                          (ichEl.ValueKind == JsonValueKind.True || ichEl.ValueKind == JsonValueKind.False);

                    if (pid > 0)
                    {
                        string effKey = !string.IsNullOrWhiteSpace(rawKey)
                            ? rawKey.Trim()
                            : (ct > 0 ? $"{pid}:{ct}" : $"{pid}");
                        lock (_filterLock)
                        {
                            _viewFilter.SelectedKey = effKey;
                            if (hasIncludeHist)
                                _viewFilter.IncludeCpuHist = ichEl.GetBoolean();
                            if (!string.IsNullOrWhiteSpace(drawerTab))
                                _sessionDrawerTab = drawerTab.Trim();
                        }
                        UpdateSessionRestoreKey(effKey);
                        _engine.SetSelectedProcess(pid, ct > 0 ? ct : null);
                        ApplyOptionalNetworkFocus(payload);

                        var filterSnap = CloneFilterSnapshot(clearResetFlag: false);
                        int offset = _replayOffsetSec;
                        var snap = await Task.Run(() =>
                        {
                            var (rawProcs, scanTicks) = GetFreshLedgerSnapshot();
                            int suspendedCount = _processCtrl.GetAliveSuspendedLedger(rawProcs, scanTicks).Count;
                            return _engine.BuildSnapshot(ProjectionFilter(filterSnap), offset, suspendedCount);
                        });
                        PostReply(reqId, true, "OK", 0, "selected", snap);
                    }
                    else
                    {
                        lock (_filterLock)
                        {
                            _viewFilter.SelectedKey = null;
                            if (hasIncludeHist)
                                _viewFilter.IncludeCpuHist = ichEl.GetBoolean();
                        }
                        _sessionSelectedPid = 0;
                        _sessionSelectedCreateTime = 0;
                        _engine.SetSelectedProcess(null, null);
                        if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("networkFocus", out _))
                            ApplyOptionalNetworkFocus(payload);
                        else
                            _engine.SetNetworkFocus(null, 0);
                        PostReply(reqId, true, "OK", 0, "cleared", new { selectedKey = (string?)null });
                    }
                    break;
                }

                case "process.suspendedLedger":
                {
                    var items = await Task.Run(() =>
                    {
                        var (rawProcs, scanTicks) = GetFreshLedgerSnapshot();
                        var ledger = _processCtrl.GetAliveSuspendedLedger(rawProcs, scanTicks);
                        return ledger.Select(e => new
                        {
                            pid = e.Pid,
                            createTime = e.CreateTime.ToString(CultureInfo.InvariantCulture),
                            name = e.Name,
                            suspendedAtIso = e.SuspendedAtIso,
                            suspendedAtUtc = e.SuspendedAtIso,
                            alive = true
                        }).ToArray();
                    });
                    PostJsonToUi(new
                    {
                        type = "reply",
                        reqId,
                        ok = true,
                        errorCode = "OK",
                        code = "OK",
                        win32Error = 0,
                        message = "ok",
                        data = items,
                        items
                    });
                    break;
                }

                case "telemetry.pause":
                {
                    bool paused = payload.TryGetProperty("paused", out var pv) && pv.GetBoolean();
                    _engine.SetPaused(paused);
                    _onPauseChanged?.Invoke(paused);
                    PostReply(reqId, true, "OK", 0, paused ? "已暂停采样" : "已恢复实时采样", new { paused });
                    break;
                }

                case "process.inspect":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    var detail = await Task.Run(() =>
                    {
                        var d = _engine.InspectProcess(pid, ct);
                        if (d == null) return null;
                        var gpuCap = _processCtrl.InspectGpuPriorityCapability(pid, d.CreateTime);
                        var wdIo = Governance?.Engine.TryGetActiveWatchdogIo(pid, d.CreateTime);
                        return d with
                        {
                            DefaultCpuSetLogicalIndices = ProcessMetadataCache.MapCpuSetIdsToLogicalIndices(d.DefaultCpuSetIds, _engine.Topology),
                            GpuPriority = gpuCap.GpuPriority,
                            GpuPrioritySupported = gpuCap.Supported,
                            GpuPriorityReason = gpuCap.Reason,
                            ActiveWatchdogIo = wdIo
                        };
                    });
                    PostReply(reqId, detail != null, detail != null ? "OK" : "NOT_FOUND", 0, detail != null ? "ok" : "未找到进程", detail);
                    break;
                }

                case "process.setGpuPriority":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    int? prio = GetOptionalInt(payload, "priority") ?? GetOptionalInt(payload, "level");
                    if (!prio.HasValue) { PostControlResult(reqId, ControlActionResult.Fail("INVALID_GPU_PRIORITY", 0, "缺少 GPU 优先级档位。")); break; }
                    bool confirmedRealtime = GetOptionalBool(payload, "confirmedRealtime") ?? false;
                    string displayName = GetString(payload, "name");
                    var log = Governance?.Log ?? _manualLog;
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () =>
                    {
                        var r = _processCtrl.SetGpuPriority(pid, ct, prio.Value, confirmedRealtime, displayName);
                        log.Record("Manual", displayName, pid, "", cmd, r.Ok ? "OK" : r.ErrorCode, r.Message);
                        return r;
                    });
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "dialog.pickExecutable":
                {
                    void ReplyPicked(string? p)
                    {
                        bool okExe = !string.IsNullOrWhiteSpace(p) && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p);
                        PostReply(reqId, true, "OK", 0, okExe ? "ok" : "canceled", new { canceled = !okExe, path = okExe ? Path.GetFullPath(p!) : null });
                    }
                    if (_offscreenNoActivate) { ReplyPicked(null); break; }
                    if (Interlocked.CompareExchange(ref _pickDialogInFlight, 1, 0) != 0)
                    { PostReply(reqId, false, "DIALOG_BUSY", 0, "文件选择框已打开。", new { canceled = true, path = (string?)null }); break; }
                    var ownerForm = _form;
                    if (PickExecutableHookForTest != null && (ownerForm == null || !ownerForm.IsHandleCreated))
                    {
                        try { ReplyPicked(PickExecutableHookForTest()); } finally { Interlocked.Exchange(ref _pickDialogInFlight, 0); }
                        break;
                    }
                    if (ownerForm == null || ownerForm.IsDisposed || !ownerForm.IsHandleCreated)
                    { Interlocked.Exchange(ref _pickDialogInFlight, 0); ReplyPicked(null); break; }
                    try
                    {
                        ownerForm.BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                if (ownerForm.IsDisposed || !ownerForm.Visible || _state != L2LifecycleState.Active || !_webViewReady)
                                { ReplyPicked(null); return; }
                                string? picked = PickExecutableHookForTest != null ? PickExecutableHookForTest() : null;
                                if (PickExecutableHookForTest == null)
                                {
                                    using var dlg = new OpenFileDialog
                                    {
                                        Title = "选择可执行文件 (.exe)", Filter = "应用程序 (*.exe)|*.exe",
                                        CheckFileExists = true, CheckPathExists = true, DereferenceLinks = true, Multiselect = false, RestoreDirectory = true
                                    };
                                    if (dlg.ShowDialog(ownerForm) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.FileName)) picked = dlg.FileName;
                                }
                                if (!ownerForm.IsDisposed && _state == L2LifecycleState.Active) ReplyPicked(picked);
                            }
                            catch (Exception ex) { PostReply(reqId, false, "DIALOG_FAILED", 0, ex.Message, new { canceled = true, path = (string?)null }); }
                            finally { Interlocked.Exchange(ref _pickDialogInFlight, 0); }
                        }));
                    }
                    catch { Interlocked.Exchange(ref _pickDialogInFlight, 0); ReplyPicked(null); }
                    break;
                }

                case "process.suspend":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () => _processCtrl.SuspendProcess(pid, ct, name));
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.resume":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () => _processCtrl.ResumeProcess(pid, ct, name));
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.resumeAllLedger":
                {
                    var res = await Task.Run(() =>
                    {
                        var (rawProcs, scanTicks) = GetFreshLedgerSnapshot();
                        var before = _processCtrl.GetAliveSuspendedLedger(rawProcs, scanTicks);
                        var r = _processCtrl.ResumeAllFromLedger();
                        foreach (var entry in before)
                        {
                            try { _engine.RefreshProcessControlState(entry.Pid, entry.CreateTime); } catch { }
                        }
                        return r;
                    });
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.terminate":
                case "proc.terminate":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var res = await ExecuteProcessControlAndRefreshAsync(
                        pid, ct, () => _processCtrl.TerminateProcess(pid, ct, name), notifyTerminated: true);
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.terminateTree":
                case "proc.terminateTree":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var res = await ExecuteProcessControlAndRefreshAsync(
                        pid, ct, () => _processCtrl.TerminateProcessTree(pid, ct, name), notifyTerminated: true);
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.restartExplorer":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () => _processCtrl.RestartExplorer(pid, ct));
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.setAffinity":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    ulong mask = GetULong(payload, "mask");
                    ushort? group = GetOptionalInt(payload, "affinityGroup") is int ag and >= 0 and <= ushort.MaxValue ? (ushort)ag : null;
                    string name = GetString(payload, "name");
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () => _processCtrl.SetAffinity(pid, ct, mask, name, expectedGroup: group));
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.setEcoMode":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    bool enable = payload.TryGetProperty("enable", out var ev) && ev.GetBoolean();
                    string name = GetString(payload, "name");
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () => _processCtrl.SetEcoMode(pid, ct, enable, name));
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.setPriority":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string level = GetString(payload, "level");
                    string name = GetString(payload, "name");
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () => _processCtrl.SetPriority(pid, ct, level, name));
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.setCpuSets":
                case "process.setIoPriority":
                case "process.setMemoryPriority":
                case "process.setPriorityBoost":
                case "process.trimWorkingSet":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var log = Governance?.Log ?? _manualLog;
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () =>
                    {
                        var result = AdvancedControl(cmd, payload, pid, ct, name);
                        log.Record("Manual", name, pid, "", cmd, result.Ok ? "OK" : result.ErrorCode, result.Message);
                        return result;
                    });
                    PostControlResult(reqId, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }
                case "process.openLocation":
                {
                    string exePath = GetString(payload, "exePath");
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    var res = await Task.Run(() =>
                    {
                        if (string.IsNullOrWhiteSpace(exePath) && pid > 4)
                        {
                            var allProcs = _engine.GetLatestRawFrame()?.AllProcesses;
                            if (allProcs != null)
                            {
                                for (int i = 0; i < allProcs.Count; i++)
                                {
                                    var p = allProcs[i];
                                    if (p.Pid == pid && (ct <= 0 || p.CreateTime == ct))
                                    {
                                        if (!string.IsNullOrWhiteSpace(p.ExePath))
                                            exePath = p.ExePath;
                                        break;
                                    }
                                }
                            }
                            if (string.IsNullOrWhiteSpace(exePath))
                            {
                                exePath = _engine.TryResolveExePath(pid, ct) ?? _processCtrl.TryResolveExePath(pid, ct) ?? "";
                            }
                        }

                        return ProcessOpenLocationHookForTest != null
                            ? ProcessOpenLocationHookForTest(exePath)
                            : _processCtrl.OpenFileLocation(exePath);
                    });
                    PostControlResult(reqId, res);
                    break;
                }

                case "startup.list":
                {
                    var items = await Task.Run(() => _startupMgr.ListAll());
                    PostReply(reqId, true, "OK", 0, "ok", items);
                    break;
                }

                case "startup.toggle":
                {
                    string scope = GetString(payload, "scope");
                    string name = GetString(payload, "name");
                    bool enable = payload.TryGetProperty("enable", out var ev) && ev.GetBoolean();
                    var res = await Task.Run(() => _startupMgr.SetItemEnabled(scope, name, enable));
                    PostControlResult(reqId, res);
                    break;
                }

                case "startup.openLocation":
                {
                    string command = GetString(payload, "command");
                    string location = GetString(payload, "location");
                    string scope = GetString(payload, "scope");
                    string name = GetString(payload, "name");
                    string effectiveCmd = !string.IsNullOrWhiteSpace(command) ? command : location;
                    var res = await Task.Run(() =>
                        StartupOpenLocationHookForTest != null
                            ? StartupOpenLocationHookForTest(effectiveCmd, scope, name)
                            : _startupMgr.OpenLocation(effectiveCmd, scope, name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "service.list":
                {
                    var items = await Task.Run(() => _serviceMgr.ListAll());
                    PostReply(reqId, true, "OK", 0, "ok", items);
                    break;
                }

                case "service.start":
                {
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _serviceMgr.StartService(name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "service.stop":
                {
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _serviceMgr.StopService(name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "service.restart":
                {
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _serviceMgr.RestartService(name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "app.openLogDir":
                {
                    var res = await Task.Run(OpenLogDirectorySafe);
                    PostControlResult(reqId, res);
                    break;
                }

                case "workspace.save":
                {
                    bool immediate = payload.ValueKind == JsonValueKind.Object &&
                                     payload.TryGetProperty("immediate", out var im) &&
                                     im.ValueKind == JsonValueKind.True;

                    if (payload.ValueKind == JsonValueKind.Object)
                    {
                        var patch = ParseWorkspacePatch(payload);
                        if (patch.HasDrawerTab && !string.IsNullOrWhiteSpace(patch.DrawerTab))
                            _sessionDrawerTab = patch.DrawerTab!;
                        if (patch.HasServiceSearch)
                        {
                            lock (_filterLock) _serviceSearch = patch.ServiceSearch ?? "";
                        }
                        QueueWorkspacePatch(patch);
                    }

                    if (immediate)
                    {
                        var savedWs = FlushPendingWorkspaceStateAndReturn();
                        PostReply(reqId, true, "OK", 0, "工作区状态已保存", savedWs);
                    }
                    else
                    {
                        ScheduleWorkspaceDebounceSave();
                        PostReply(reqId, true, "OK", 0, "工作区状态已缓存", new { queued = true });
                    }
                    break;
                }

                case "settings.get":
                {
                    var current = _settingsStore.Load();
                    PostReply(reqId, true, "OK", 0, "ok", current);
                    break;
                }

                case "settings.save":
                case "settings.set":
                {
                    var saved = _settingsStore.Update(current =>
                    {
                        if (payload.ValueKind == JsonValueKind.Object)
                        {
                            if (payload.TryGetProperty("palette", out var p) && p.ValueKind == JsonValueKind.String)
                                current.Palette = p.GetString() ?? current.Palette;
                            if (payload.TryGetProperty("theme", out var t) && t.ValueKind == JsonValueKind.String)
                                current.Theme = t.GetString() ?? current.Theme;
                            if (payload.TryGetProperty("a11y", out var a) && a.ValueKind == JsonValueKind.String)
                                current.A11y = a.GetString() ?? current.A11y;
                            if (payload.TryGetProperty("reducedMotion", out var rm) && (rm.ValueKind == JsonValueKind.True || rm.ValueKind == JsonValueKind.False))
                                current.ReducedMotion = rm.GetBoolean();
                            if (payload.TryGetProperty("trayStyle", out var ts) && ts.ValueKind == JsonValueKind.String)
                                current.TrayStyle = ts.GetString() ?? current.TrayStyle;
                            if (payload.TryGetProperty("l2IdleDisposeSec", out var id) && id.ValueKind == JsonValueKind.Number)
                                current.L2IdleDisposeSec = id.GetInt32();
                            if (payload.TryGetProperty("hardwareGpuAccel", out var ga) && (ga.ValueKind == JsonValueKind.True || ga.ValueKind == JsonValueKind.False))
                                current.HardwareGpuAccel = ga.GetBoolean();
                            if (payload.TryGetProperty("minimizeToTrayOnClose", out var mt) && (mt.ValueKind == JsonValueKind.True || mt.ValueKind == JsonValueKind.False))
                                current.MinimizeToTrayOnClose = mt.GetBoolean();
                            if (payload.TryGetProperty("netTraceMode", out var ntm) && ntm.ValueKind == JsonValueKind.String)
                                current.NetTraceMode = ntm.GetString() ?? current.NetTraceMode;
                            if (payload.TryGetProperty("netRateUnit", out var nru) && nru.ValueKind == JsonValueKind.String)
                                current.NetRateUnit = nru.GetString() ?? current.NetRateUnit;
                            if (payload.TryGetProperty("sampleIntervalMs", out var si) && si.ValueKind == JsonValueKind.Number)
                                current.SampleIntervalMs = si.GetInt32();
                            if (payload.TryGetProperty("overviewHeaderMode", out var ohm) && ohm.ValueKind == JsonValueKind.String)
                                current.OverviewHeaderMode = ohm.GetString() ?? current.OverviewHeaderMode;
                            if (payload.TryGetProperty("overviewHeaderHeightPx", out var ohh) && ohh.ValueKind == JsonValueKind.Number)
                                current.OverviewHeaderHeightPx = ohh.GetInt32();
                            if (payload.TryGetProperty("themeFollowMode", out var tfm) && tfm.ValueKind == JsonValueKind.String)
                                current.ThemeFollowMode = tfm.GetString() ?? current.ThemeFollowMode;
                            if (payload.TryGetProperty("autoElevateOnManualLaunch", out var aeml) && (aeml.ValueKind == JsonValueKind.True || aeml.ValueKind == JsonValueKind.False))
                                current.AutoElevateOnManualLaunch = aeml.GetBoolean();
                            if (payload.TryGetProperty("tablePrefsVersion", out var tpv) && tpv.ValueKind == JsonValueKind.Number)
                                current.TablePrefsVersion = tpv.GetInt32();
                            if (payload.TryGetProperty("tablePrefs", out var tp) && tp.ValueKind == JsonValueKind.Object)
                            {
                                var incoming = JsonSerializer.Deserialize<Dictionary<string, TablePref>>(tp.GetRawText(), JsonOpts);
                                SettingsStore.MergeTablePrefs(current, incoming);
                            }
                            if (payload.TryGetProperty("workspace", out var wsEl) && wsEl.ValueKind == JsonValueKind.Object)
                            {
                                ApplyWorkspacePatch(current.Workspace, ParseWorkspacePatch(wsEl));
                            }
                        }
                    });

                    _engine.SetSampleIntervalMs(saved.SampleIntervalMs);
                    _engine.SetNetTraceMode(saved.NetTraceMode);
                    bool revealedSlimCol = false;
                    if (saved.TablePrefs.TryGetValue("process", out var savedProcPref) &&
                        savedProcPref.Columns.Count > 0)
                    {
                        bool sparkVisible = savedProcPref.Columns.Any(c =>
                            string.Equals(c.Id, "spark", StringComparison.OrdinalIgnoreCase) && c.Visible);
                        var nextCols = BuildVisibleProcessCols(savedProcPref);
                        lock (_filterLock)
                        {
                            _viewFilter.IncludeCpuHist = sparkVisible;
                            revealedSlimCol = IsAnySlimmedColumnRevealed(_visibleProcessCols, nextCols);
                            _visibleProcessCols = nextCols;
                        }
                    }
                    _uiSync.Post(_ => _onSettingsChanged(saved), null);
                    PostReply(reqId, true, "OK", 0, "设置已保存", saved);
                    if (revealedSlimCol)
                    {
                        Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
                        PushCurrentSnapshotImmediate();
                    }
                    break;
                }

                case "app.relaunchElevated":
                {
                    CaptureFormGeometry(debouncePersist: false);
                    FlushPendingWorkspaceState();
                    var snapshot = BuildConsoleHandoffSnapshot(payload);
                    var res = await _elevationCoord.RelaunchElevatedAsync(snapshot, _logger);
                    PostControlResult(reqId, res);
                    break;
                }

                case "autostart.status":
                {
                    var dto = await Task.Run(() => _autoStartMgr.GetStatus().ToClientDto());
                    PostReply(reqId, true, "OK", 0, "ok", dto);
                    break;
                }

                case "autostart.set":
                {
                    string mode = GetString(payload, "mode");
                    if (string.IsNullOrWhiteSpace(mode))
                    {
                        bool enable = payload.ValueKind == JsonValueKind.Object &&
                                      payload.TryGetProperty("enable", out var ev) &&
                                      ev.ValueKind == JsonValueKind.True;
                        mode = enable ? "standard" : "off";
                    }
                    bool repairPath = payload.ValueKind == JsonValueKind.Object &&
                                      payload.TryGetProperty("repairPath", out var rp) &&
                                      rp.ValueKind == JsonValueKind.True;

                    var res = await Task.Run(() => _autoStartMgr.SetMode(mode, repairPath));
                    var dto = (res.Data as AutoStartStatus)?.ToClientDto() ?? _autoStartMgr.GetStatus().ToClientDto();
                    PostReply(reqId, res.Ok, res.ErrorCode, res.Win32Error, res.Message, dto);
                    break;
                }

                case "cache.clear":
                {
                    // Must close WebView2 and wait for BrowserProcessExited before deleting UserDataFolder(s)
                    PostReply(reqId, true, "OK", 0, "将暂时关闭主窗口以释放缓存，您的设置与列配置不受影响。");
                    _uiSync.Post(async _ =>
                    {
                        await DisposeWebViewAsync();
                        foreach (string dir in AppPaths.GetAllWebView2UserDataDirs())
                        {
                            TryDeleteDirectoryWithRetries(dir);
                        }
                        _logger.Info("Cache", "Cleared both standard and elevated WebView2 UserDataDirs after BrowserProcessExited.");
                    }, null);
                    break;
                }

                case "update.check":
                {
                    if (Interlocked.CompareExchange(ref _updateOpInFlight, 1, 0) != 0)
                    {
                        PostReply(reqId, false, "UPDATE_BUSY", 0, "正在执行检查或下载更新，请稍候。");
                        break;
                    }
                    try
                    {
                        var svc = GetOrCreateUpdateService();
                        var res = await svc.CheckForUpdatesAsync();
                        _logger.Info("Update", $"Check complete latest={res.LatestVersion ?? "-"} available={res.Available} verified={res.Verified} err={res.TrustError ?? "none"}");
                        PostReply(reqId, true, "OK", 0, res.Verified ? (res.Available ? $"发现已验证的新版本 v{res.LatestVersion}" : "当前已是最新版本") : (res.TrustError ?? "更新校验未通过"), res);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("Update", $"Check failed: {ex.Message}");
                        PostReply(reqId, false, "UPDATE_CHECK_FAILED", 0, $"检查更新失败：{ex.Message}");
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _updateOpInFlight, 0);
                    }
                    break;
                }

                case "update.download":
                {
                    if (Interlocked.CompareExchange(ref _updateOpInFlight, 1, 0) != 0)
                    {
                        PostReply(reqId, false, "UPDATE_BUSY", 0, "正在执行更新操作，请稍候。");
                        break;
                    }
                    try
                    {
                        var svc = GetOrCreateUpdateService();
                        var dl = await svc.DownloadUpdateAsync((received, total) =>
                        {
                            PostJsonToUi(new { type = "update.progress", received, total });
                        });
                        _logger.Info("Update", $"Downloaded & verified v{dl.Version} size={dl.Size}");
                        PostReply(reqId, true, "OK", 0, $"v{dl.Version} 更新包下载并校验通过。", dl);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("Update", $"Download failed: {ex.Message}");
                        PostReply(reqId, false, "UPDATE_DOWNLOAD_FAILED", 0, $"下载更新失败：{ex.Message}");
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _updateOpInFlight, 0);
                    }
                    break;
                }

                case "update.apply":
                {
                    if (Interlocked.CompareExchange(ref _updateOpInFlight, 1, 0) != 0)
                    {
                        PostReply(reqId, false, "UPDATE_BUSY", 0, "正在执行更新操作，请稍候。");
                        break;
                    }
                    try
                    {
                        var svc = GetOrCreateUpdateService();
                        ApplyUpdatePlan plan = await Task.Run(() => svc.PrepareApplyUpdate(Environment.ProcessPath));
                        CaptureFormGeometry(debouncePersist: false);
                        FlushPendingWorkspaceState();
                        var launchRes = await Task.Run(() => LaunchUpdateApplierSafe(plan));
                        if (!launchRes.Ok)
                        {
                            PostControlResult(reqId, launchRes);
                            break;
                        }
                        _logger.Info("Update", $"Updater launched for v{plan.TargetVersion}; requesting clean exit.");
                        PostReply(reqId, true, "OK", 0, $"正在应用 v{plan.TargetVersion} 更新并重启...", new { applying = true, version = plan.TargetVersion });
                        _uiSync.Post(_ => _onRequestExit(), null);
                    }
                    catch (UnauthorizedAccessException uex)
                    {
                        _logger.Warn("Update", $"Apply blocked (permission): {uex.Message}");
                        PostReply(reqId, false, "UPDATE_WRITE_DENIED", 5, uex.Message);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("Update", $"Apply failed: {ex.Message}");
                        PostReply(reqId, false, "UPDATE_APPLY_FAILED", 0, $"应用更新失败：{ex.Message}");
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _updateOpInFlight, 0);
                    }
                    break;
                }

                case "update.openReleaseUrl":
                {
                    string rawUrl = GetString(payload, "url");
                    var res = await Task.Run(() => OpenReleaseUrlSafe(rawUrl));
                    PostControlResult(reqId, res);
                    break;
                }

                default:
                    PostReply(reqId, false, "UNKNOWN_COMMAND", 0, $"未知指令：{cmd}");
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Bridge", $"Command {cmd} threw: {ex.Message}");
            PostReply(reqId, false, "INTERNAL_ERROR", 0, $"执行 {cmd} 时发生异常：{ex.Message}");
        }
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
        if ((_state != L2LifecycleState.Active || !_webViewReady) && OutboundMessageObserverForTest == null)
            return;

        PostJsonToUi(new
        {
            type = "settings.externalChanged",
            settings,
            isPaused,
            paused = isPaused
        });
    }

    public void NotifyAutoStartChanged(AutoStartStatusDto autoStart)
    {
        if ((_state != L2LifecycleState.Active || !_webViewReady) && OutboundMessageObserverForTest == null)
            return;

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
        bool wasReplayReset = GetOptionalBool(payload, "wasReplayReset") ?? (_replayOffsetSec > 0);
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

    private static string NormalizeNetSortBy(string? sortBy)
    {
        string s = (sortBy ?? "").Trim();
        return s.ToLowerInvariant() switch
        {
            "processname" => "processName",
            "pid" => "pid",
            "protocol" => "protocol",
            "state" => "state",
            "domain" => "domain",
            "downbytessec" => "downBytesSec",
            "upbytessec" => "upBytesSec",
            "localendpoint" => "localEndpoint",
            "remoteendpoint" => "remoteEndpoint",
            _ => "downBytesSec"
        };
    }

    private void UpdateSessionRestoreKey(string? selectedKey)
    {
        if (string.IsNullOrWhiteSpace(selectedKey))
        {
            _sessionSelectedPid = 0;
            _sessionSelectedCreateTime = 0;
            return;
        }

        int colon = selectedKey.IndexOf(':');
        if (colon > 0 &&
            uint.TryParse(selectedKey[..colon].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint pid) &&
            long.TryParse(selectedKey[(colon + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ct) &&
            pid > 0 && ct > 0)
        {
            _sessionSelectedPid = pid;
            _sessionSelectedCreateTime = ct;
        }
        else
        {
            _sessionSelectedPid = 0;
            _sessionSelectedCreateTime = 0;
        }
    }

    private sealed class PendingWorkspacePatch
    {
        public bool HasWindowRect; public int? WindowX; public int? WindowY; public int? WindowWidth; public int? WindowHeight;
        public bool HasWindowState; public string? WindowState;
        public bool HasActiveView; public string? ActiveView;
        public string? GovernanceSubTab;
        public bool HasHardwareSubTab; public string? HardwareSubTab;
        public bool HasRailCollapsed; public bool? RailCollapsed;
        public bool HasClusterFilter; public string? ClusterFilter;
        public bool HasCoreFilterIndex; public int? CoreFilterIndex;
        public bool HasCameraYaw; public double? CameraYaw;
        public bool HasCameraPitch; public double? CameraPitch;
        public bool HasCameraZoom; public double? CameraZoom;
        public bool HasTimelineMetric; public string? TimelineMetric;
        public bool HasProcessCategory; public string? ProcessCategory;
        public bool HasProcessSearch; public string? ProcessSearch;
        public bool HasNetDomain; public string? NetDomain;
        public bool HasNetSearch; public string? NetSearch;
        public bool HasServiceSearch; public string? ServiceSearch;
        public bool HasAboutTechExpanded; public bool AboutTechExpanded;
        public bool HasDrawerTab; public string? DrawerTab;
        public bool HasFlyoutSortBy; public string? FlyoutSortBy;
        public bool HasFlyoutPinned; public bool FlyoutPinned;

        public void MergeFrom(PendingWorkspacePatch src)
        {
            if (src.HasWindowRect) { HasWindowRect = true; WindowX = src.WindowX; WindowY = src.WindowY; WindowWidth = src.WindowWidth; WindowHeight = src.WindowHeight; }
            if (src.HasWindowState) { HasWindowState = true; WindowState = src.WindowState; }
            if (src.HasActiveView) { HasActiveView = true; ActiveView = src.ActiveView; }
            GovernanceSubTab = src.GovernanceSubTab ?? GovernanceSubTab;
            if (src.HasHardwareSubTab) { HasHardwareSubTab = true; HardwareSubTab = src.HardwareSubTab; }
            if (src.HasRailCollapsed) { HasRailCollapsed = true; RailCollapsed = src.RailCollapsed; }
            if (src.HasClusterFilter) { HasClusterFilter = true; ClusterFilter = src.ClusterFilter; }
            if (src.HasCoreFilterIndex) { HasCoreFilterIndex = true; CoreFilterIndex = src.CoreFilterIndex; }
            if (src.HasCameraYaw) { HasCameraYaw = true; CameraYaw = src.CameraYaw; }
            if (src.HasCameraPitch) { HasCameraPitch = true; CameraPitch = src.CameraPitch; }
            if (src.HasCameraZoom) { HasCameraZoom = true; CameraZoom = src.CameraZoom; }
            if (src.HasTimelineMetric) { HasTimelineMetric = true; TimelineMetric = src.TimelineMetric; }
            if (src.HasProcessCategory) { HasProcessCategory = true; ProcessCategory = src.ProcessCategory; }
            if (src.HasProcessSearch) { HasProcessSearch = true; ProcessSearch = src.ProcessSearch; }
            if (src.HasNetDomain) { HasNetDomain = true; NetDomain = src.NetDomain; }
            if (src.HasNetSearch) { HasNetSearch = true; NetSearch = src.NetSearch; }
            if (src.HasServiceSearch) { HasServiceSearch = true; ServiceSearch = src.ServiceSearch; }
            if (src.HasAboutTechExpanded) { HasAboutTechExpanded = true; AboutTechExpanded = src.AboutTechExpanded; }
            if (src.HasDrawerTab) { HasDrawerTab = true; DrawerTab = src.DrawerTab; }
            if (src.HasFlyoutSortBy) { HasFlyoutSortBy = true; FlyoutSortBy = src.FlyoutSortBy; }
            if (src.HasFlyoutPinned) { HasFlyoutPinned = true; FlyoutPinned = src.FlyoutPinned; }
        }
    }

    private static PendingWorkspacePatch ParseWorkspacePatch(JsonElement obj)
    {
        var p = new PendingWorkspacePatch();
        if (obj.ValueKind != JsonValueKind.Object) return p;

        if (obj.TryGetProperty("windowX", out var wx) &&
            obj.TryGetProperty("windowY", out var wy) &&
            obj.TryGetProperty("windowWidth", out var ww) &&
            obj.TryGetProperty("windowHeight", out var wh))
        {
            p.HasWindowRect = true;
            p.WindowX = wx.ValueKind == JsonValueKind.Number && wx.TryGetInt32(out int vx) ? vx : null;
            p.WindowY = wy.ValueKind == JsonValueKind.Number && wy.TryGetInt32(out int vy) ? vy : null;
            p.WindowWidth = ww.ValueKind == JsonValueKind.Number && ww.TryGetInt32(out int vw) ? vw : null;
            p.WindowHeight = wh.ValueKind == JsonValueKind.Number && wh.TryGetInt32(out int vh) ? vh : null;
        }
        if (obj.TryGetProperty("windowState", out var wsEl) && wsEl.ValueKind == JsonValueKind.String)
        {
            string val = wsEl.GetString() ?? "normal";
            if (!string.Equals(val, "minimized", StringComparison.OrdinalIgnoreCase))
            {
                p.HasWindowState = true;
                p.WindowState = val;
            }
        }
        if (obj.TryGetProperty("activeView", out var av) && av.ValueKind == JsonValueKind.String)
        {
            p.HasActiveView = true;
            p.ActiveView = av.GetString();
        }
        if (obj.TryGetProperty("governanceSubTab", out var govTab))
            p.GovernanceSubTab = SettingsStore.NormalizeGovernanceSubTab(govTab.ValueKind == JsonValueKind.String ? govTab.GetString() : null);
        if (obj.TryGetProperty("hardwareSubTab", out var hst) && hst.ValueKind == JsonValueKind.String)
        {
            string val = (hst.GetString() ?? "").Trim().ToLowerInvariant();
            p.HasHardwareSubTab = true;
            p.HardwareSubTab = val is "all" or "cpu" or "memory" or "gpu" or "disk" ? val : "all";
        }
        if (obj.TryGetProperty("railCollapsed", out var rc))
        {
            p.HasRailCollapsed = true;
            p.RailCollapsed = rc.ValueKind == JsonValueKind.True ? true : (rc.ValueKind == JsonValueKind.False ? false : null);
        }
        if (obj.TryGetProperty("clusterFilter", out var cf))
        {
            p.HasClusterFilter = true;
            p.ClusterFilter = cf.ValueKind == JsonValueKind.String ? (cf.GetString() ?? "all") : "all";
        }
        if (obj.TryGetProperty("coreFilterIndex", out var cfi))
        {
            p.HasCoreFilterIndex = true;
            p.CoreFilterIndex = cfi.ValueKind == JsonValueKind.Number && cfi.TryGetInt32(out int idx) ? idx : null;
        }
        if (obj.TryGetProperty("cameraYaw", out var cy))
        {
            p.HasCameraYaw = true;
            p.CameraYaw = cy.ValueKind == JsonValueKind.Number && cy.TryGetDouble(out double d) ? d : null;
        }
        if (obj.TryGetProperty("cameraPitch", out var cp))
        {
            p.HasCameraPitch = true;
            p.CameraPitch = cp.ValueKind == JsonValueKind.Number && cp.TryGetDouble(out double d) ? d : null;
        }
        if (obj.TryGetProperty("cameraZoom", out var cz))
        {
            p.HasCameraZoom = true;
            p.CameraZoom = cz.ValueKind == JsonValueKind.Number && cz.TryGetDouble(out double d) ? d : null;
        }
        if (obj.TryGetProperty("timelineMetric", out var tm) && tm.ValueKind == JsonValueKind.String)
        {
            p.HasTimelineMetric = true;
            p.TimelineMetric = tm.GetString();
        }
        if (obj.TryGetProperty("processCategory", out var pc) && pc.ValueKind == JsonValueKind.String)
        {
            p.HasProcessCategory = true;
            p.ProcessCategory = pc.GetString();
        }
        if (obj.TryGetProperty("processSearch", out var ps))
        {
            p.HasProcessSearch = true;
            p.ProcessSearch = ps.ValueKind == JsonValueKind.String ? (ps.GetString() ?? "") : "";
        }
        if (obj.TryGetProperty("netDomain", out var nd))
        {
            p.HasNetDomain = true;
            p.NetDomain = nd.ValueKind == JsonValueKind.String ? (nd.GetString() ?? "ALL") : "ALL";
        }
        if (obj.TryGetProperty("netSearch", out var ns))
        {
            p.HasNetSearch = true;
            p.NetSearch = ns.ValueKind == JsonValueKind.String ? (ns.GetString() ?? "") : "";
        }
        if (obj.TryGetProperty("serviceSearch", out var ss))
        {
            p.HasServiceSearch = true;
            p.ServiceSearch = ss.ValueKind == JsonValueKind.String ? (ss.GetString() ?? "") : "";
        }
        if (obj.TryGetProperty("aboutTechExpanded", out var ate) && (ate.ValueKind == JsonValueKind.True || ate.ValueKind == JsonValueKind.False))
        {
            p.HasAboutTechExpanded = true;
            p.AboutTechExpanded = ate.GetBoolean();
        }
        if (obj.TryGetProperty("drawerTab", out var dt) && dt.ValueKind == JsonValueKind.String)
        {
            p.HasDrawerTab = true;
            p.DrawerTab = dt.GetString();
        }
        if (obj.TryGetProperty("flyoutSortBy", out var fs) && fs.ValueKind == JsonValueKind.String)
        {
            p.HasFlyoutSortBy = true;
            p.FlyoutSortBy = fs.GetString();
        }
        if (obj.TryGetProperty("flyoutPinned", out var fp) && (fp.ValueKind == JsonValueKind.True || fp.ValueKind == JsonValueKind.False))
        {
            p.HasFlyoutPinned = true;
            p.FlyoutPinned = fp.GetBoolean();
        }
        return p;
    }

    private static void ApplyWorkspacePatch(WorkspaceState target, PendingWorkspacePatch src)
    {
        if (src.HasWindowRect)
        {
            target.WindowX = src.WindowX;
            target.WindowY = src.WindowY;
            target.WindowWidth = src.WindowWidth;
            target.WindowHeight = src.WindowHeight;
        }
        if (src.HasWindowState && src.WindowState != null) target.WindowState = src.WindowState;
        if (src.HasActiveView && src.ActiveView != null) target.ActiveView = src.ActiveView;
        if (src.GovernanceSubTab != null) target.GovernanceSubTab = src.GovernanceSubTab;
        if (src.HasHardwareSubTab && src.HardwareSubTab != null) target.HardwareSubTab = src.HardwareSubTab;
        if (src.HasRailCollapsed) target.RailCollapsed = src.RailCollapsed;
        if (src.HasClusterFilter) target.ClusterFilter = src.ClusterFilter ?? "all";
        if (src.HasCoreFilterIndex) target.CoreFilterIndex = src.CoreFilterIndex;
        if (src.HasCameraYaw) target.CameraYaw = src.CameraYaw;
        if (src.HasCameraPitch) target.CameraPitch = src.CameraPitch;
        if (src.HasCameraZoom) target.CameraZoom = src.CameraZoom;
        if (src.HasTimelineMetric && src.TimelineMetric != null) target.TimelineMetric = src.TimelineMetric;
        if (src.HasProcessCategory && src.ProcessCategory != null) target.ProcessCategory = src.ProcessCategory;
        if (src.HasProcessSearch) target.ProcessSearch = src.ProcessSearch ?? "";
        if (src.HasNetDomain && src.NetDomain != null) target.NetDomain = src.NetDomain;
        if (src.HasNetSearch) target.NetSearch = src.NetSearch ?? "";
        if (src.HasServiceSearch) target.ServiceSearch = src.ServiceSearch ?? "";
        if (src.HasAboutTechExpanded) target.AboutTechExpanded = src.AboutTechExpanded;
        if (src.HasDrawerTab && src.DrawerTab != null) target.DrawerTab = src.DrawerTab;
        if (src.HasFlyoutSortBy && src.FlyoutSortBy != null) target.FlyoutSortBy = src.FlyoutSortBy;
        if (src.HasFlyoutPinned) target.FlyoutPinned = src.FlyoutPinned;
    }

    private void QueueWorkspacePatch(PendingWorkspacePatch patch)
    {
        lock (_workspaceLock)
        {
            _pendingWorkspacePatch ??= new PendingWorkspacePatch();
            _pendingWorkspacePatch.MergeFrom(patch);
        }
    }

    private void CaptureFormGeometry(bool debouncePersist)
    {
        if (_offscreenNoActivate || _form == null || _form.IsDisposed || !_form.IsHandleCreated)
            return;
        if (_form.WindowState == FormWindowState.Minimized)
            return;

        bool isMax = _form.WindowState == FormWindowState.Maximized;
        var rect = isMax ? _form.RestoreBounds : _form.Bounds;
        if (rect.Width <= 0 || rect.Height <= 0 || rect.X <= -30_000 || rect.Y <= -30_000)
            return;

        _lastValidNormalBounds = rect;
        _lastWindowMaximized = isMax;

        QueueWorkspacePatch(new PendingWorkspacePatch
        {
            HasWindowRect = true,
            WindowX = rect.X,
            WindowY = rect.Y,
            WindowWidth = rect.Width,
            WindowHeight = rect.Height,
            HasWindowState = true,
            WindowState = isMax ? "maximized" : "normal"
        });

        if (debouncePersist)
            ScheduleWorkspaceDebounceSave();
    }

    private void ScheduleWorkspaceDebounceSave()
    {
        _uiSync.Post(_ =>
        {
            if (_forceClosing) return;
            if (_workspaceDebounceTimer == null)
            {
                _workspaceDebounceTimer = new System.Windows.Forms.Timer { Interval = 500 };
                _workspaceDebounceTimer.Tick += (_, _) =>
                {
                    _workspaceDebounceTimer?.Stop();
                    FlushPendingWorkspaceState();
                };
            }
            _workspaceDebounceTimer.Stop();
            _workspaceDebounceTimer.Start();
        }, null);
    }

    private void CancelWorkspaceDebounceTimer()
    {
        if (_workspaceDebounceTimer != null)
        {
            _workspaceDebounceTimer.Stop();
            _workspaceDebounceTimer.Dispose();
            _workspaceDebounceTimer = null;
        }
    }

    public void FlushPendingWorkspaceState() => _ = FlushPendingWorkspaceStateAndReturn();

    private WorkspaceState FlushPendingWorkspaceStateAndReturn()
    {
        PendingWorkspacePatch? patch;
        lock (_workspaceLock)
        {
            patch = _pendingWorkspacePatch;
            _pendingWorkspacePatch = null;
        }

        if (patch == null)
            return _settingsStore.Load().Workspace;

        var saved = _settingsStore.Update(s => ApplyWorkspacePatch(s.Workspace, patch));
        if (!_forceClosing)
        {
            _uiSync.Post(_ => _onSettingsChanged(saved), null);
        }
        return saved.Workspace;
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

    private void SetHardwareViewState(bool active)
    {
        if (!active)
        {
            Interlocked.Increment(ref _hwViewEpoch);
            _hardwareSensorsPrimed = false;
            _engine.SetHardwareViewActive(false);
        }
        else
        {
            _engine.SetHardwareViewActive(true);
        }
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
            if (Interlocked.Read(ref _hwViewEpoch) == expectedEpoch &&
                string.Equals(ActiveView, "hardware", StringComparison.OrdinalIgnoreCase))
            {
                _hardwareSensorsPrimed = true;
            }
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

            string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var psi = new ProcessStartInfo(explorerExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(logsDir);
            Process.Start(psi);
            return ControlActionResult.Success("已在资源管理器中打开运行日志目录。", new { path = logsDir });
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("OPEN_LOG_DIR_FAILED", 0, $"打开日志目录失败：{ex.Message}");
        }
    }

    private ReleaseUpdateService GetOrCreateUpdateService()
    {
        if (ReleaseUpdateServiceOverrideForTest != null)
            return ReleaseUpdateServiceOverrideForTest;
        return _releaseUpdateService ??= new ReleaseUpdateService(AppVersion);
    }

    internal ControlActionResult OpenReleaseUrlSafe(string? rawUrl)
    {
        string candidate = string.IsNullOrWhiteSpace(rawUrl)
            ? $"https://github.com/{ReleaseUpdateService.DefaultRepo}/releases"
            : rawUrl;
        if (!ReleaseUpdateService.TryValidateReleaseUrl(candidate, out string validUrl))
        {
            return ControlActionResult.Fail("INVALID_RELEASE_URL", 0, "仅允许打开 CoreSpec 官方 GitHub Release 页面。");
        }
        try
        {
            if (OpenReleaseUrlLauncherForTest != null)
            {
                return OpenReleaseUrlLauncherForTest(validUrl);
            }
            Process.Start(new ProcessStartInfo(validUrl) { UseShellExecute = true });
            return ControlActionResult.Success("已在浏览器中打开官方发布页面。", new { url = validUrl });
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("OPEN_RELEASE_URL_FAILED", 0, $"打开浏览器失败：{ex.Message}");
        }
    }

    private ControlActionResult LaunchUpdateApplierSafe(ApplyUpdatePlan plan)
    {
        try
        {
            if (LaunchUpdateApplierForTest != null)
            {
                return LaunchUpdateApplierForTest(plan);
            }
            if (!Kernel32Api.GetProcessTimes(Kernel32Api.GetCurrentProcess(), out var ct, out _, out _, out _) ||
                ct.ToInt64() <= 0)
            {
                return ControlActionResult.Fail("UPDATE_LAUNCH_FAILED", 0, "无法读取当前进程创建时间，已中止自更新。");
            }
            long selfCt = ct.ToInt64();

            var psi = new ProcessStartInfo(plan.StagedExePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(plan.StagedExePath)!
            };
            psi.ArgumentList.Add("--apply-update");
            psi.ArgumentList.Add($"--target={plan.TargetExePath}");
            psi.ArgumentList.Add($"--parent-pid={Environment.ProcessId}");
            psi.ArgumentList.Add($"--parent-ct={selfCt}");
            psi.ArgumentList.Add($"--expected-sha256={plan.ExpectedSha256}");
            psi.ArgumentList.Add("--relaunch");

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return ControlActionResult.Fail("UPDATE_LAUNCH_FAILED", 0, "无法启动签名更新程序。");
            }
            return ControlActionResult.Success("已启动更新程序。", new { updaterPid = proc.Id });
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("UPDATE_LAUNCH_FAILED", 0, $"启动更新程序失败：{ex.Message}");
        }
    }

    private static bool TryParseProcessKey(string? key, out uint pid, out long ct)
    {
        pid = 0;
        ct = 0;
        if (string.IsNullOrWhiteSpace(key)) return false;

        string trimmed = key.Trim();
        int colon = trimmed.IndexOf(':');
        if (colon > 0)
        {
            if (uint.TryParse(trimmed[..colon].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint p) && p > 0)
            {
                pid = p;
                long.TryParse(trimmed[(colon + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ct);
                return true;
            }
            return false;
        }

        if (uint.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint pidOnly) && pidOnly > 0)
        {
            pid = pidOnly;
            return true;
        }

        return false;
    }

    private void PushSnapshotAfterControlIfActive()
    {
        if (_replayOffsetSec > 0) return;
        PushCurrentSnapshotImmediate();
    }

    private void PushSnapshotObjectIfActive(TelemetrySnapshot snap)
    {
        if ((_state != L2LifecycleState.Active || !_webViewReady || _windowMinimized) && OutboundMessageObserverForTest == null)
            return;
        Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
        string json = JsonSerializer.Serialize(new { type = "telemetry", data = snap, forceRefresh = true }, JsonOpts);
        PostRawJsonToUi(json);
        if (!snap.IsReplay)
        {
            Interlocked.CompareExchange(ref _lastPushedTimelineVersion, snap.TimelineVersion, -1);
        }
    }

    private void PushCurrentSnapshotImmediate()
    {
        if ((_state != L2LifecycleState.Active || !_webViewReady || _windowMinimized) && OutboundMessageObserverForTest == null)
            return;

        Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
        var filterSnap = CloneFilterSnapshot(clearResetFlag: true);
        int offset = _replayOffsetSec;
        _ = Task.Run(() =>
        {
            try
            {
                if ((_state != L2LifecycleState.Active || !_webViewReady || _windowMinimized) && OutboundMessageObserverForTest == null)
                    return;
                var latestFrame = _engine.GetLatestRawFrame();
                var rawProcs = latestFrame?.AllProcesses;
                long scanTicks = latestFrame?.ProcessScanStartTicks ?? 0;
                if (offset == 0 && (rawProcs == null || rawProcs.Count == 0))
                {
                    var sampled = _engine.SampleOnce(forceProcessScan: true);
                    rawProcs = sampled.AllProcesses;
                    scanTicks = sampled.ProcessScanStartTicks;
                }
                int suspendedCount = _processCtrl.GetAliveSuspendedLedger(
                    _engine.IsPaused ? null : (rawProcs is { Count: > 0 } ? rawProcs : null),
                    _engine.IsPaused ? null : (scanTicks > 0 ? scanTicks : null)).Count;
                var snap = _engine.BuildSnapshot(ProjectionFilter(filterSnap), offset, suspendedCount);
                string json = JsonSerializer.Serialize(new { type = "telemetry", data = snap, forceRefresh = true }, JsonOpts);
                PostRawJsonToUi(json);
                if (offset == 0 && !snap.IsReplay)
                {
                    Interlocked.CompareExchange(ref _lastPushedTimelineVersion, snap.TimelineVersion, -1);
                }
            }
            catch
            {
            }
        });
    }

    private void HandleFormResizeState()
    {
        if (_offscreenNoActivate || _form == null || _form.IsDisposed)
            return;

        bool isMin = _form.WindowState == FormWindowState.Minimized;
        if (isMin)
        {
            if (!_windowMinimized)
            {
                _windowMinimized = true;
                SetHardwareViewState(false);
                _engine.SetTier1Active(false);
                if (_state == L2LifecycleState.Active && _webView?.CoreWebView2 != null)
                {
                    try
                    {
                        _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                    }
                    catch
                    {
                    }
                }
            }
        }
        else if (_windowMinimized)
        {
            _windowMinimized = false;
            if (_state == L2LifecycleState.Active)
            {
                if (_webView?.CoreWebView2 != null)
                {
                    try
                    {
                        _webView.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                    }
                    catch
                    {
                    }
                }
                string activeViewSnap;
                lock (_filterLock) activeViewSnap = _activeView;
                _engine.SetTier1Active(true);
                SetSamplingView(activeViewSnap);
                bool isHw = string.Equals(activeViewSnap, "hardware", StringComparison.OrdinalIgnoreCase);
                SetHardwareViewState(isHw);
                if (string.Equals(activeViewSnap, "network", StringComparison.OrdinalIgnoreCase))
                {
                    _engine.RequestImmediateConnectionRefresh();
                }
                Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
                if (isHw)
                {
                    long epoch = Interlocked.Increment(ref _hwViewEpoch);
                    PrimeHardwareSensorsAndPushAsync(epoch);
                }
                else
                {
                    PushCurrentSnapshotImmediate();
                }
            }
        }
    }

    private void ScheduleInactiveMemoryTrim(long epoch)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2000).ConfigureAwait(false);
                if (Interlocked.Read(ref _inactiveTrimEpoch) != epoch) return;
                if (_forceClosing || _state == L2LifecycleState.Active || _engine.IsTier1OrFlyoutActive) return;

                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);

                if (Interlocked.Read(ref _inactiveTrimEpoch) != epoch) return;
                if (_forceClosing || _state == L2LifecycleState.Active || _engine.IsTier1OrFlyoutActive) return;

                if (_state is L2LifecycleState.Unloaded or L2LifecycleState.Suspended)
                {
                    Kernel32Api.SetProcessWorkingSetSizeEx(
                        Kernel32Api.GetCurrentProcess(),
                        unchecked((nuint)(nint)(-1)),
                        unchecked((nuint)(nint)(-1)),
                        0);
                }
            }
            catch
            {
            }
        });
    }

    private void PushPendingFocusIfReady()
    {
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

    private void PostControlResult(string reqId, ControlActionResult res)
    {
        PostReply(reqId, res.Ok, res.ErrorCode, res.Win32Error, res.Message, res.Data);
    }

    private void PostReply(string reqId, bool ok, string errorCode, int win32Error, string message, object? data = null)
    {
        PostJsonToUi(new { type = "reply", reqId, ok, errorCode, code = errorCode, win32Error, message, data });
    }

    private void PostJsonToUi(object payload)
    {
        string json = JsonSerializer.Serialize(payload, JsonOpts);
        PostRawJsonToUi(json);
    }

    private void PostRawJsonToUi(string json)
    {
        OutboundMessageObserverForTest?.Invoke(json);
        void Deliver()
        {
            try
            {
                if (_webView != null && !_webView.IsDisposed && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.PostWebMessageAsJson(json);
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("Bridge", $"PostWebMessageAsJson failed: {ex.Message}");
            }
        }

        // Prefer dispatching via the WebView2-owning Form's STA handle when available so messages
        // can never be stranded on a stale/non-UI SynchronizationContext.
        var form = _form;
        if (form != null && !form.IsDisposed && form.IsHandleCreated)
        {
            try
            {
                if (!form.InvokeRequired)
                {
                    Deliver();
                    return;
                }
                form.BeginInvoke((Action)Deliver);
                return;
            }
            catch
            {
            }
        }

        _uiSync.Post(_ => Deliver(), null);
    }

    private void StartIdleTimer(int seconds)
    {
        CancelIdleTimer();
        _idleDisposeTimer = new System.Windows.Forms.Timer { Interval = Math.Max(1000, seconds * 1000) };
        _idleDisposeTimer.Tick += async (_, _) =>
        {
            CancelIdleTimer();
            await DisposeWebViewAsync();
        };
        _idleDisposeTimer.Start();
    }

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
        if (ReferenceEquals(sender, _env))
            _webViewReady = false;
        _browserExitTcs?.TrySetResult(true);
    }

    private async Task DisposeWebViewLockedAsync()
    {
        _webViewReady = false;
        _windowMinimized = false;
        CancelIdleTimer();
        CaptureFormGeometry(debouncePersist: false);
        FlushPendingWorkspaceState();
        CancelWorkspaceDebounceTimer();
        if (_state == L2LifecycleState.Unloaded) return;

        _state = L2LifecycleState.Disposing;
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

        _state = L2LifecycleState.WaitingBrowserExit;
        await WaitForBrowserExitLockedAsync(pidToWait);

        if (_env != null)
        {
            _env.BrowserProcessExited -= OnBrowserProcessExited;
            _env = null;
        }

        _browserPid = 0;
        _engine.SetOwnedWebViewBrowserPid(0);
        _state = L2LifecycleState.Unloaded;
        _logger.Info("WebView2", $"Fully unloaded browserPid={pidToWait} and returned to Unloaded state.");
        if (!_forceClosing)
        {
            ScheduleInactiveMemoryTrim(Interlocked.Increment(ref _inactiveTrimEpoch));
        }
    }

    private async Task WaitForBrowserExitLockedAsync(uint pidOverride = 0)
    {
        uint pid = pidOverride != 0 ? pidOverride : _browserPid;
        var tcs = _browserExitTcs;
        if (tcs != null && !tcs.Task.IsCompleted)
        {
            await Task.WhenAny(tcs.Task, Task.Delay(3500));
        }

        // PID exit polling fallback guarantees file locks in UserDataFolder are fully released
        if (pid != 0)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 2500)
            {
                bool alive = false;
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    alive = !p.HasExited;
                }
                catch
                {
                    alive = false;
                }
                if (!alive) break;
                await Task.Delay(80);
            }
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

    private sealed class ConsoleWindowForm : Form
    {
        private readonly bool _noActivate;

        public ConsoleWindowForm(bool noActivate)
        {
            _noActivate = noActivate;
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
