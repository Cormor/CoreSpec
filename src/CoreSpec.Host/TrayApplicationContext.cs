using System.Runtime.InteropServices;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Microsoft.Web.WebView2.Core;

namespace CoreSpec.Host;

internal static class TelemetryPreferences
{
    // Also used by an independently hosted console. Applying unrelated edits
    // must not reset CPU windows, schedule scans or cancel a pending observation.
    internal static void Apply(SystemTelemetryEngine engine, AppSettings settings)
    {
        if (engine.SampleIntervalMs != settings.SampleIntervalMs)
            engine.SetSampleIntervalMs(settings.SampleIntervalMs);
        engine.SetNetTraceMode(settings.NetTraceMode);
        engine.SetTrayFollowUp(settings.TrayFollowUp);
    }
}

/// <summary>
/// Hidden message-only window that listens for Shell "TaskbarCreated" (explorer.exe restart recovery),
/// WM_DISPLAYCHANGE, and WM_SETTINGCHANGE ("ImmersiveColorSet" for Windows theme changes)
/// so L0 tray, L1 flyout, and L2 console self-heal and theme-sync automatically.
/// </summary>
internal sealed class ShellEventListenerWindow : NativeWindow, IDisposable
{
    private readonly uint _wmTaskbarCreated;
    private readonly Action _onTaskbarCreated;
    private readonly Action _onDisplayChanged;
    private readonly Action _onSystemThemeChanged;

    public ShellEventListenerWindow(
        Action onTaskbarCreated,
        Action onDisplayChanged,
        Action onSystemThemeChanged)
    {
        _onTaskbarCreated = onTaskbarCreated;
        _onDisplayChanged = onDisplayChanged;
        _onSystemThemeChanged = onSystemThemeChanged;
        _wmTaskbarCreated = User32Api.RegisterWindowMessageW("TaskbarCreated");

        CreateHandle(new CreateParams { Caption = "CoreSpec_ShellListener" });
        if (Handle != IntPtr.Zero)
        {
            if (_wmTaskbarCreated != 0)
            {
                User32Api.ChangeWindowMessageFilterEx(Handle, _wmTaskbarCreated, NativeConstants.MSGFLT_ALLOW, IntPtr.Zero);
            }
            User32Api.ChangeWindowMessageFilterEx(Handle, (uint)NativeConstants.WM_SETTINGCHANGE, NativeConstants.MSGFLT_ALLOW, IntPtr.Zero);
            User32Api.ChangeWindowMessageFilterEx(Handle, (uint)NativeConstants.WM_DISPLAYCHANGE, NativeConstants.MSGFLT_ALLOW, IntPtr.Zero);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (_wmTaskbarCreated != 0 && m.Msg == (int)_wmTaskbarCreated)
        {
            _onTaskbarCreated();
        }
        else if (m.Msg == NativeConstants.WM_DISPLAYCHANGE)
        {
            _onDisplayChanged();
        }
        else if (m.Msg == NativeConstants.WM_SETTINGCHANGE)
        {
            string? area = null;
            if (m.LParam != IntPtr.Zero)
            {
                ulong addr = unchecked((ulong)m.LParam.ToInt64());
                if (addr < 65536 || addr >= 0x0000_7FFF_FFFF_0000UL)
                {
                    base.WndProc(ref m);
                    return;
                }
                area = Marshal.PtrToStringUni(m.LParam);
            }

            if (string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase))
            {
                _onSystemThemeChanged();
            }
            else if (IsDisplayRelevantSettingChange(area))
            {
                _onDisplayChanged();
            }
        }
        base.WndProc(ref m);
    }

    internal static bool IsDisplayRelevantSettingChange(string? area) =>
        area == null ||
        string.Equals(area, "TraySettings", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(area, "WindowMetrics", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(area, "WorkArea", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}

// Queue a signal rather than a captured process snapshot. A busy STA needs only the latest reading.
internal sealed class TrayRefreshQueue
{
    private readonly SynchronizationContext _context;
    private readonly SendOrPostCallback _deliver;
    private int _queued;

    public TrayRefreshQueue(SynchronizationContext context, Action refresh)
    {
        _context = context;
        _deliver = _ =>
        {
            // Allow a new signal during refresh, including one racing with the snapshot read.
            Interlocked.Exchange(ref _queued, 0);
            refresh();
        };
    }

    public void Request()
    {
        if (Interlocked.Exchange(ref _queued, 1) != 0) return;
        try { _context.Post(_deliver, null); }
        catch
        {
            Interlocked.Exchange(ref _queued, 0);
            throw;
        }
    }
}

// All launch routes, including the native retry button, share one UI-thread observer.
// Keep individual requests (e.g. different process targets), but only report the latest.
internal sealed class ConsoleOpenFeedback
{
    internal const string OpenLabel = "打开核鉴主控台";
    private readonly Action<string, string?> _present;
    private readonly Action<Exception> _log;
    private long _request;
    private bool _closed;

    internal ConsoleOpenFeedback(Action<string, string?> present, Action<Exception> log)
    {
        _present = present;
        _log = log;
    }

    internal void Close() => _closed = true;

    internal async Task ObserveAsync(Func<Task> open)
    {
        if (_closed) return;
        long request = ++_request;
        Exception? failure = null;
        try { await open(); }
        catch (Exception ex) { failure = ex; }
        if (_closed || request != _request) return;
        try
        {
            if (failure == null)
            {
                _present(OpenLabel, null);
                return;
            }

            _log(failure);
            for (Exception? cause = failure; cause != null; cause = cause.InnerException)
            {
                if (cause is not WebView2RuntimeNotFoundException) continue;
                _present("重试打开主控台（缺少 WebView2）",
                    "未找到 Microsoft Edge WebView2 运行时。请安装或修复后，右键托盘图标重试。");
                return;
            }
            _present("重试打开核鉴主控台",
                "请右键托盘图标重试。如仍无法打开，可查看 %LOCALAPPDATA%\\Lixing\\CoreSpec\\logs 中的日志。");
        }
        catch (Exception ex) { _log(ex); } // Explorer may be restarting.
    }
}

/// <summary>
/// ApplicationContext hosting L0 NotifyIcon, L1 pure-native GDI+ FlyoutHudForm,
/// and orchestrating on-demand L2 MainConsoleForm with strict zero-leak lifecycle.
/// </summary>
public sealed class TrayApplicationContext : ApplicationContext
{
    private const long TrayToggleDebounceMs = 250;

    private readonly SystemTelemetryEngine _engine;
    private readonly ProcessController _processCtrl;
    private readonly StartupManager _startupMgr;
    private readonly ServiceManager _serviceMgr;
    private readonly AutoStartManager _autoStartMgr;
    private readonly SettingsStore _settingsStore;
    private readonly EmbeddedAssetStore _assets;
    private readonly BoundedLogger _logger;
    private readonly SingleInstanceManager _singleInstance;
    private readonly SynchronizationContext _uiSync;
    private readonly ElevationCoordinator _elevationCoord = new();
    private readonly SelfSchedulerPolicy _schedulerPolicy;

    private AppSettings _settings;
    private string _effectiveTheme;
    private NativeThemePalette _palette;
    private bool _taskbarLight;
    private long _nextTrayRenderTickMs;
    private volatile string _lastTrayHealth = "";
    private volatile bool _flyoutVisible;

    private readonly TrayIconRenderer _trayRenderer;
    private readonly NotifyIcon _notifyIcon;
    private readonly ConsoleOpenFeedback _openFeedback;
    private readonly ContextMenuStrip _trayMenu;
    private readonly ToolStripMenuItem _miPause;
    private readonly ToolStripMenuItem _miAutoOff;
    private readonly ToolStripMenuItem _miAutoStandard;
    private readonly ToolStripMenuItem _miAutoElevated;
    private readonly Dictionary<string, ToolStripMenuItem> _miStyles = new(StringComparer.Ordinal);

    private readonly FlyoutHudForm _flyout;
    private readonly ShellEventListenerWindow _shellListener;
    private readonly System.Windows.Forms.Timer _themeChangeDebounceTimer;
    private readonly System.Windows.Forms.Timer _displayChangeDebounceTimer;
    private const int ShellEventDebounceMs = 150;
    private readonly string? _initialView;
    private readonly string? _initialSortBy;
    private readonly bool? _initialSortDesc;
    private ElevatedHandoffSnapshot? _pendingHandoffSnapshot;
    private AutostartTakeoverSnapshot? _pendingTakeoverSnapshot;
    private bool _autoElevateDeclined;
    private MainConsoleHost? _mainConsole;
    private volatile bool _exiting;
    private readonly TrayRefreshQueue _trayRefresh;

    private readonly GovernanceSession _governance;
    private readonly ToolStripMenuItem _governanceMenu;
    private readonly ToolStripMenuItem _masterSwitch;
    private readonly ToolStripMenuItem _balanceSwitch;

    private void SyncGovernanceMenu()
    {
        var cfg = _governance.Config;
        _governanceMenu.Checked = _masterSwitch.Checked = cfg.MasterEnabled;
        _masterSwitch.Text = cfg.MasterEnabled ? "关闭智能治理引擎" : "开启智能治理引擎";
        _balanceSwitch.Checked = cfg.ProBalance.Enabled;
        _balanceSwitch.Text = cfg.ProBalance.Enabled ? "关闭 ProBalance" : "开启 ProBalance";
    }

    private void ToggleGovernance(bool master)
    {
        var cfg = _governance.Config;
        try
        {
            _governance.Save(master ? cfg with { MasterEnabled = !cfg.MasterEnabled }
                : cfg with { ProBalance = cfg.ProBalance with { Enabled = !cfg.ProBalance.Enabled } });
        }
        catch (Exception ex)
        {
            _logger.Warn("Governance", ex.Message);
            _notifyIcon.ShowBalloonTip(3000, "治理配置更新失败", ex.Message, ToolTipIcon.Warning);
        }
    }

    public TrayApplicationContext(
        SystemTelemetryEngine engine,
        ProcessController processCtrl,
        StartupManager startupMgr,
        ServiceManager serviceMgr,
        AutoStartManager autoStartMgr,
        SettingsStore settingsStore,
        EmbeddedAssetStore assets,
        BoundedLogger logger,
        SingleInstanceManager singleInstance,
        bool startMinimized,
        string? initialView = null,
        string? initialSortBy = null,
        bool? initialSortDesc = null,
        ElevatedHandoffSnapshot? handoffSnapshot = null,
        AutostartTakeoverSnapshot? takeoverSnapshot = null,
        bool autoElevateDeclined = false,
        ProcessGovernanceEngine? governanceEngine = null,
        Action<Func<uint[]?>>? registerChildCpuSetsProvider = null)
        : this(
            engine, processCtrl, startupMgr, serviceMgr, autoStartMgr,
            settingsStore, assets, logger, singleInstance, startMinimized,
            initialView, initialSortBy, initialSortDesc,
            handoffSnapshot, takeoverSnapshot, autoElevateDeclined,
            governanceEngine, registerChildCpuSetsProvider,
            registerChildAffinityApplier: null,
            preInitializedSchedulerPolicy: null)
    {
    }

    internal TrayApplicationContext(
        SystemTelemetryEngine engine,
        ProcessController processCtrl,
        StartupManager startupMgr,
        ServiceManager serviceMgr,
        AutoStartManager autoStartMgr,
        SettingsStore settingsStore,
        EmbeddedAssetStore assets,
        BoundedLogger logger,
        SingleInstanceManager singleInstance,
        bool startMinimized,
        string? initialView,
        string? initialSortBy,
        bool? initialSortDesc,
        ElevatedHandoffSnapshot? handoffSnapshot,
        AutostartTakeoverSnapshot? takeoverSnapshot,
        bool autoElevateDeclined,
        ProcessGovernanceEngine? governanceEngine,
        Action<Func<uint[]?>>? registerChildCpuSetsProvider,
        Action<Action<IntPtr>?>? registerChildAffinityApplier,
        SelfSchedulerPolicy? preInitializedSchedulerPolicy)
    {
        _engine = engine;
        _processCtrl = processCtrl;
        _settingsStore = settingsStore;
        _settings = _settingsStore.Load();
        _schedulerPolicy = preInitializedSchedulerPolicy ?? new SelfSchedulerPolicy(engine.Topology, _settings.PreferEfficiencyCores, logger);
        registerChildCpuSetsProvider?.Invoke(_schedulerPolicy.GetActiveChildCpuSetIds);
        registerChildAffinityApplier?.Invoke(_schedulerPolicy.ApplyToNewChildHandle);
        _schedulerPolicy.AttachEngine(engine);
        _governance = governanceEngine == null ? new GovernanceSession(engine, processCtrl)
            : GovernanceSession.ForInjectedEngine(engine, processCtrl, governanceEngine, settingsStore);
        _governance.Attach();
        _startupMgr = startupMgr;
        _serviceMgr = serviceMgr;
        _autoStartMgr = autoStartMgr;
        _assets = assets;
        _logger = logger;
        _singleInstance = singleInstance;
        _initialView = initialView;
        _initialSortBy = initialSortBy;
        _initialSortDesc = initialSortDesc;
        _pendingHandoffSnapshot = handoffSnapshot;
        _pendingTakeoverSnapshot = takeoverSnapshot;
        _autoElevateDeclined = autoElevateDeclined;
        // Ensure _uiSync is a real STA WindowsFormsSynchronizationContext (never base SynchronizationContext
        // which posts to MTA ThreadPool and causes WebView2 RPC_E_CHANGED_MODE + dead PostRawJsonToUi).
        if (SynchronizationContext.Current is WindowsFormsSynchronizationContext existingWfSync)
        {
            _uiSync = existingWfSync;
        }
        else
        {
            var wfSync = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(wfSync);
            _uiSync = wfSync;
        }

        _trayRefresh = new TrayRefreshQueue(_uiSync, RefreshTrayFromLatest);
        TelemetryPreferences.Apply(_engine, _settings);
        if (handoffSnapshot?.WasPaused == true)
        {
            _engine.SetPaused(true);
        }

        _effectiveTheme = SystemThemeHelper.ResolveEffectiveTheme(_settings);
        _palette = DesignTokenPaletteLoader.Load(_assets, _settings.Palette, _effectiveTheme, _settings.A11y);
        _taskbarLight = SystemThemeHelper.GetTaskbarLightTheme();
        _trayRenderer = new TrayIconRenderer();
        _flyout = new FlyoutHudForm(_palette, _engine.IsElevated, _engine.GetLatestRawFrame, _engine.ReadFlyoutHistory);
        _flyout.SetReducedMotion(_settings.ReducedMotion);
        _flyout.SetNetRateUnit(_settings.NetRateUnit);
        _flyout.SetSortBy(_settings.Workspace.FlyoutSortBy);
        _flyout.SetPinned(_settings.Workspace.FlyoutPinned);
        _flyout.SetSavedLocation(_settings.Workspace.FlyoutX, _settings.Workspace.FlyoutY);
        _flyout.SetPaused(_engine.IsPaused);

        _flyout.OpenMainConsoleRequested += () => OpenMainConsole(null, 0);
        _flyout.LocateProcessRequested += (pid, ct) => OpenMainConsole(pid, ct);
        _flyout.ReviewLoadRequested += timestamp => OpenMainConsole(null, 0, timestamp);
        _flyout.VisibilityStateChanged += visible =>
        {
            _flyoutVisible = visible;
            _engine.SetFlyoutVisible(visible);
        };
        _flyout.SortChanged += sort =>
        {
            SaveFlyoutWorkspace(s => s.Workspace.FlyoutSortBy = sort);
            var raw = _engine.GetLatestRawFrame();
            if (raw != null)
                _flyout.UpdateTelemetry(raw, SystemTelemetryEngine.GetTopProcessesForFlyout(raw, sort));
        };
        _flyout.PinnedChanged += pinned =>
        {
            SaveFlyoutWorkspace(s => s.Workspace.FlyoutPinned = pinned);
        };
        _flyout.PositionChanged += pos =>
        {
            SaveFlyoutWorkspace(s =>
            {
                s.Workspace.FlyoutX = pos?.X;
                s.Workspace.FlyoutY = pos?.Y;
            });
        };
        _flyout.ElevateFromFlyoutRequested += (anchorPt, pinned, sortOverride) =>
            RequestDeparture(false, null, () => TriggerElevationFromSurface("flyout", anchorPt, pinned, sortOverride));

        void ExitFromTray(ConsoleSuspension? consent) => RequestDeparture(true, consent, () => ExitCleanly(isHandoff: false));
        void ElevateFromTray(ConsoleSuspension? consent) => RequestDeparture(false, consent, TriggerTrayElevation);

        // Native Unicode Tray Context Menu
        _trayMenu = new ContextMenuStrip();
        var miOpen = new ToolStripMenuItem(ConsoleOpenFeedback.OpenLabel, null, (_, _) => OpenMainConsole(null, 0));
        miOpen.Font = new Font(miOpen.Font, FontStyle.Bold);
        var miFlyout = new ToolStripMenuItem("显示 / 隐藏托盘快览", null, (_, _) => ToggleFlyout());

        ToolStripMenuItem miElevateSlot;
        if (_engine.IsElevated)
        {
            miElevateSlot = new ToolStripMenuItem("✓ 当前为管理员权限运行") { Enabled = false };
        }
        else
        {
            miElevateSlot = ConsoleSuspension.DepartureItem("切换为管理员运行", ElevateFromTray);
        }

        var miStyleParent = new ToolStripMenuItem("托盘图标样式");
        AddStyleItem(miStyleParent, "bars", "四维微柱阵");
        AddStyleItem(miStyleParent, "rings", "CPU / 内存双环");
        AddStyleItem(miStyleParent, "matrix", "全核热力微阵");
        AddStyleItem(miStyleParent, "digits", "紧凑读数");
        SyncStyleMenuChecks();

        _miPause = new ToolStripMenuItem("暂停采样", null, (_, _) => TogglePause());

        var miAutoStartParent = new ToolStripMenuItem("开机自动启动");
        _miAutoOff = new ToolStripMenuItem("关闭", null, (_, _) => TriggerAutoStartMode("off"));
        _miAutoStandard = new ToolStripMenuItem("标准权限（静默驻留）", null, (_, _) => TriggerAutoStartMode("standard"));
        _miAutoElevated = new ToolStripMenuItem("管理员权限（免确认弹窗）", null, (_, _) => TriggerAutoStartMode("elevated"));
        bool elevSupported = TokenPrivilegeHelper.GetElevationCapability() != ElevationCapability.StandardUserCannotAutoElevate;
        _miAutoElevated.Enabled = elevSupported;
        miAutoStartParent.DropDownItems.Add(_miAutoOff);
        miAutoStartParent.DropDownItems.Add(_miAutoStandard);
        miAutoStartParent.DropDownItems.Add(_miAutoElevated);

        var miExit = ConsoleSuspension.DepartureItem("退出核鉴", ExitFromTray);

        _trayMenu.Items.Add(miOpen);
        _trayMenu.Items.Add(miFlyout);
        var sessionNotice = new ToolStripMenuItem("配置受保护 · 设置仅本次有效") { Enabled = false };
        _trayMenu.Items.Add(sessionNotice);
        _trayMenu.Items.Add(miElevateSlot);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(miStyleParent);
        _governanceMenu = new ToolStripMenuItem("智能治理引擎（ProBalance 等）");
        _masterSwitch = new ToolStripMenuItem();
        _balanceSwitch = new ToolStripMenuItem();
        _masterSwitch.Click += (_, _) => ToggleGovernance(true);
        _balanceSwitch.Click += (_, _) => ToggleGovernance(false);
        _governanceMenu.DropDownItems.AddRange(new ToolStripItem[] { _masterSwitch, _balanceSwitch });
        _governance.Changed += () =>
        {
            _uiSync.Post(_ =>
            {
                if (_exiting) return;
                SyncGovernanceMenu();
                _mainConsole?.PushGovernanceState();
                // Config/state mutation must bypass the periodic frame throttle so live observations never stall on stale ConfigRevision.
                _mainConsole?.NotifyGovernanceObservationChanged(force: true);
            }, null);
        };
        _governance.ObservationInvalidated += () => _mainConsole?.NotifyGovernanceObservationSampled();
        SyncGovernanceMenu();
        _trayMenu.Items.Add(_governanceMenu);
        _trayMenu.Items.Add(_miPause);
        _trayMenu.Items.Add(miAutoStartParent);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(miExit);
        ToolStripMenuItem? releaseItem = null;
        _trayMenu.Opening += (_, _) =>
        {
            var hidden = _mainConsole?.SuspendedPage;
            ConsoleSuspension.BindDeparture(miExit, hidden, "舍弃未提交的编辑并退出", ExitFromTray);
            if (!_engine.IsElevated)
                ConsoleSuspension.BindDeparture(miElevateSlot, hidden, "舍弃未提交的编辑并切换管理员", ElevateFromTray);
            if (releaseItem != null)
            {
                releaseItem.Dispose();
                releaseItem = null;
            }
            if (!_exiting && _mainConsole is { SuspendedPage: { } page } owner)
            {
                releaseItem = page.CreateMenuItem(
                    discard => owner.ReleaseFromTrayAsync(page, discard),
                    ex =>
                    {
                        _logger.Warn("WebView2", $"Release from tray: {ex.GetType().Name} (0x{ex.HResult:X8})");
                        if (!_exiting) _notifyIcon?.ShowBalloonTip(3000, "核鉴 · 主控台",
                            "本次释放未完成，重新打开主控台后可再试。", ToolTipIcon.Warning);
                    });
                _trayMenu.Items.Insert(_trayMenu.Items.IndexOf(miFlyout) + 1, releaseItem);
            }
            sessionNotice.Visible = _settingsStore.IsSessionOnly;
            _miPause.Text = PauseAction(_engine.IsPaused);
            SyncAutoStartMenuChecks();
            SyncStyleMenuChecks();
        };

        _notifyIcon = new NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = _trayMenu,
            Text = BuildTooltip(_engine.GetLatestRawFrame())
        };
        _openFeedback = new ConsoleOpenFeedback((label, hint) =>
        {
            // Keep a retry route even when Windows notification banners are suppressed.
            miOpen.Text = label;
            miOpen.ToolTipText = hint ?? "";
            if (hint != null)
                _notifyIcon.ShowBalloonTip(5000, "核鉴主控台未能打开", hint, ToolTipIcon.Warning);
        }, ex => _logger.Warn("WebView2", $"Open: {ex.GetType().Name} (0x{ex.HResult:X8})"));
        RefreshTrayIcon(_engine.GetLatestRawFrame(), force: true);
        _notifyIcon.MouseClick += OnTrayMouseClick;
        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OpenMainConsole(null, 0);
        };

        _themeChangeDebounceTimer = new System.Windows.Forms.Timer { Interval = ShellEventDebounceMs };
        _themeChangeDebounceTimer.Tick += (_, _) =>
        {
            _themeChangeDebounceTimer.Stop();
            HandleSystemThemeChanged();
        };
        _displayChangeDebounceTimer = new System.Windows.Forms.Timer { Interval = ShellEventDebounceMs };
        _displayChangeDebounceTimer.Tick += (_, _) =>
        {
            _displayChangeDebounceTimer.Stop();
            HandleDisplayChanged();
        };

        _shellListener = new ShellEventListenerWindow(
            onTaskbarCreated: () => _uiSync.Post(_ => RebuildTrayIconAfterExplorerRestart(), null),
            onDisplayChanged: () => _uiSync.Post(_ => ScheduleDisplayChange(), null),
            onSystemThemeChanged: () => _uiSync.Post(_ => ScheduleThemeChange(), null));

        _engine.FrameCaptured += OnTelemetryFrameCaptured;
        _engine.FastFrameCaptured += OnTelemetryFastFrameCaptured;
        _engine.ProcessScanCompleted += OnProcessScanCompleted;

        _singleInstance.StartListening(cmd =>
        {
            if (cmd == SingleInstanceManager.CmdShowL2)
                _uiSync.Post(_ => OpenMainConsole(null, 0), null);
            else if (cmd == SingleInstanceManager.CmdQuit)
                _uiSync.Post(_ => ExitCleanly(isHandoff: false), null);
            else if (cmd == SingleInstanceManager.CmdQuitHandoff)
                _uiSync.Post(_ => ExitCleanly(isHandoff: true), null);
            else if (cmd == SingleInstanceManager.CmdQuitHandoffAutostart)
                _uiSync.Post(_ => HandleAutostartTakeoverRequest(), null);
            // CmdPing is intentionally a no-op health probe (no UI wake / no focus steal)
        });

        // Surface restoration after startup / elevated handoff / autostart takeover
        if (handoffSnapshot != null)
        {
            if (handoffSnapshot.Surface == "flyout")
            {
                _uiSync.Post(_ => RestoreFlyoutFromHandoff(handoffSnapshot), null);
            }
            else if (handoffSnapshot.Surface == "console")
            {
                _uiSync.Post(_ => OpenMainConsole(null, 0), null);
            }
            // surface == "tray": silently remain in tray without opening L1 or L2
        }
        else if (takeoverSnapshot != null || !startMinimized)
        {
            _uiSync.Post(_ => OpenMainConsole(null, 0), null);
        }
    }

    private void AddStyleItem(ToolStripMenuItem parent, string styleKey, string title)
    {
        var item = new ToolStripMenuItem(title, null, (_, _) =>
        {
            ApplyExternalSettingsFromTray(s => s.TrayStyle = styleKey);
        });
        _miStyles[styleKey] = item;
        parent.DropDownItems.Add(item);
    }

    private void SyncStyleMenuChecks()
    {
        foreach (var kv in _miStyles)
            kv.Value.Checked = kv.Key == _settings.TrayStyle;
    }

    private void OnTrayMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        ToggleFlyout();
    }

    private void ToggleFlyout()
    {
        if (_flyout.Visible)
        {
            _flyoutVisible = false;
            _flyout.HideHud();
            return;
        }
        // 250ms debounce prevents instant re-open when clicking tray icon dismissed the HUD via WH_MOUSE_LL
        if (Environment.TickCount64 - _flyout.LastHiddenTick < TrayToggleDebounceMs)
            return;

        // Ensure fresh full-process Top-5 snapshot before displaying L1 flyout
        _flyoutVisible = true;
        _engine.SetFlyoutVisible(true);
        _flyout.SetPaused(_engine.IsPaused);
        var raw = _engine.GetLatestRawFrame();
        if (raw != null)
            _flyout.UpdateTelemetry(raw, SystemTelemetryEngine.GetTopProcessesForFlyout(raw, _flyout.ActiveSort));

        TryDismissStartMenuIfForeground();
        _flyout.ShowNearTray(Cursor.Position);
    }

    private static readonly HashSet<string> ShellFlyoutExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost.exe",
        "SearchHost.exe",
        "SearchApp.exe",
        "ShellExperienceHost.exe"
    };

    /// <summary>
    /// Politely dismisses Windows Start Menu / Search / ShellExperienceHost when the user explicitly
    /// clicks the CoreSpec tray icon while one of those high-Z-order overlays is foreground.
    /// Never steals focus from ordinary desktop applications or games.
    /// </summary>
    internal static unsafe void TryDismissStartMenuIfForeground()
    {
        try
        {
            IntPtr fg = User32Api.GetForegroundWindow();
            if (fg == IntPtr.Zero) return;

            _ = User32Api.GetWindowThreadProcessId(fg, out uint pid);
            if (pid <= 4) return;

            IntPtr hProc = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return;

            string? exeName = null;
            try
            {
                const int bufLen = 512;
                char* buf = stackalloc char[bufLen];
                uint size = bufLen;
                if (Kernel32Api.QueryFullProcessImageNameW(hProc, 0, buf, ref size) && size > 0 && size < bufLen)
                {
                    string fullPath = new string(buf, 0, (int)size);
                    exeName = Path.GetFileName(fullPath);
                }
            }
            finally
            {
                Kernel32Api.CloseHandle(hProc);
            }

            if (string.IsNullOrEmpty(exeName) || !ShellFlyoutExecutables.Contains(exeName))
                return;

            IntPtr trayWnd = User32Api.FindWindowW("Shell_TrayWnd", null);
            if (trayWnd != IntPtr.Zero)
            {
                _ = User32Api.SetForegroundWindow(trayWnd);
            }
        }
        catch
        {
            // Best-effort shell courtesy dismissal; never fail tray flyout open
        }
    }

    private void TogglePause()
    {
        bool next = !_engine.IsPaused;
        _engine.SetPaused(next);
        UpdatePauseIndicators();
        _mainConsole?.PushPauseState(next);
    }

    private void SaveFlyoutWorkspace(Action<AppSettings> change)
    {
        bool wasTemporary = _settingsStore.IsSessionOnly;
        ApplySettingsUpdate(_settingsStore.Update(change));
        if (wasTemporary != _settingsStore.IsSessionOnly)
            _mainConsole?.NotifyExternalSettingsChanged(_settings, _engine.IsPaused);
    }

    internal void ApplyExternalSettingsFromTray(Action<AppSettings> mutator)
    {
        var result = _settingsStore.UpdateWithResult(mutator);
        ApplySettingsUpdate(result.Settings);
        _mainConsole?.NotifyExternalSettingsChanged(_settings, _engine.IsPaused);
        if (result.Status == SettingsWriteStatus.Rejected)
            _notifyIcon.ShowBalloonTip(3000, "未能保存托盘样式", "核鉴保留了原来的设置。", ToolTipIcon.Warning);
    }

    internal static string PauseAction(bool isPaused) => isPaused ? "恢复采样" : "暂停采样";

    private string BuildTooltip(FullCapturedFrame? frame) =>
        TrayIconRenderer.BuildSafeTooltip(frame, _engine.IsElevated, _settings.NetRateUnit, _engine.IsPaused, _governance.Engine.GetSummary());

    private void UpdatePauseIndicators()
    {
        // A queued UI notification may be overtaken by another pause toggle.
        bool paused = _engine.IsPaused;
        _miPause.Text = PauseAction(paused);
        _flyout.SetPaused(paused);
        _notifyIcon.Text = BuildTooltip(_engine.GetLatestRawFrame());
    }

    private void SyncPauseStateFromConsole(bool ignored)
    {
        _uiSync.Post(_ =>
        {
            if (_exiting) return;
            UpdatePauseIndicators();
        }, null);
    }

    private void SyncAutoStartMenuChecks(AutoStartStatus? status = null)
    {
        var st = status ?? _autoStartMgr.GetStatus();
        _miAutoOff.Checked = st.Mode == "off";
        _miAutoStandard.Checked = st.Mode == "standard";
        _miAutoElevated.Checked = st.Mode == "elevated";
        _miAutoElevated.Enabled = st.ElevatedSupported;
    }

    private async void TriggerAutoStartMode(string mode)
    {
        ControlActionResult res;
        try
        {
            res = await _autoStartMgr.SetModeAsync(mode, repairPath: true);
        }
        catch (Exception ex)
        {
            res = ControlActionResult.Fail("AUTOSTART_FAILED", 0, $"更改开机自启失败：{ex.Message}");
        }
        if (_exiting) return;
        _logger.Info("AutoStart", $"Tray mode={mode} ok={res.Ok} code={res.ErrorCode} msg={res.Message}");
        if (res.Data is AutoStartStatus actual)
        {
            SyncAutoStartMenuChecks(actual);
            _mainConsole?.NotifyAutoStartChanged(actual.ToClientDto());
        }
        if (!res.Ok && res.ErrorCode != "UAC_CANCELLED")
            _notifyIcon.ShowBalloonTip(3000, "核鉴 · 开机自动启动", res.Message, ToolTipIcon.Warning);
    }

    private void NotifyCloseDecision(string message)
    {
        if (!_exiting) _notifyIcon.ShowBalloonTip(4000, "核鉴 · 主控台", message, ToolTipIcon.Info);
    }

    private async void RequestDeparture(bool exit, ConsoleSuspension? consent, Action proceed)
    {
        if (_exiting) return;
        try
        {
            var owner = _mainConsole;
            if (owner?.SuspendedPage?.NeedsConfirmation == true && consent == null)
            {
                NotifyCloseDecision("请先返回主控台处理未提交的编辑，或右键托盘图标选择是否舍弃。");
                return;
            }
            if (owner != null && !await owner.ConfirmTrayDepartureAsync(exit, consent)) return;
            if (!_exiting && owner == _mainConsole && (consent == null || consent == owner?.SuspendedPage))
                proceed();
        }
        catch (Exception ex)
        {
            _logger.Warn("Tray", $"Departure failed: {ex.GetType().Name} (0x{ex.HResult:X8})");
            NotifyCloseDecision("操作未完成，请回到主控台查看。");
        }
    }

    private void TriggerTrayElevation()
    {
        if (_mainConsole?.State == L2LifecycleState.Active &&
            _mainConsole.WindowForm is { IsDisposed: false, Visible: true })
        {
            var snap = _mainConsole.BuildCurrentHandoffSnapshot();
            TriggerElevationAsync(snap);
            return;
        }

        if (_flyout.Visible)
        {
            TriggerElevationFromSurface("flyout", _flyout.LastAnchorPoint, _flyout.IsPinned, _flyout.ActiveSort);
            return;
        }

        TriggerElevationAsync(new ElevatedHandoffSnapshot(Surface: "tray", WasPaused: _engine.IsPaused));
    }

    private void TriggerElevationFromSurface(string surface, Point anchorPt, bool pinned, string sortBy)
    {
        var snap = new ElevatedHandoffSnapshot(
            Surface: surface,
            FlyoutSortBy: sortBy,
            FlyoutAnchorX: anchorPt.X,
            FlyoutAnchorY: anchorPt.Y,
            FlyoutPinned: pinned,
            ActiveView: _mainConsole?.ActiveView ?? "overview",
            SortBy: _mainConsole?.SortBy ?? "cpu",
            SortDesc: _mainConsole?.SortDesc ?? true,
            WasPaused: _engine.IsPaused);
        TriggerElevationAsync(snap);
    }

    private void TriggerElevationAsync(ElevatedHandoffSnapshot snapshot)
    {
        _ = Task.Run(async () =>
        {
            var res = await _elevationCoord.RelaunchElevatedAsync(snapshot, _logger);
            if (!res.Ok && res.ErrorCode != "UAC_CANCELLED" && res.ErrorCode != "ELEVATION_IN_FLIGHT")
            {
                _uiSync.Post(_ =>
                {
                    if (!_exiting)
                        MessageBox.Show(res.Message, "核鉴 · 切换管理员运行", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }, null);
            }
        });
    }

    private void RestoreFlyoutFromHandoff(ElevatedHandoffSnapshot snap)
    {
        if (_exiting) return;
        _flyout.SetSortBy(snap.FlyoutSortBy);
        // MUST set Pinned BEFORE ShowNearTray so dismiss hooks are not installed if pinned!
        _flyout.SetPinned(snap.FlyoutPinned);
        _flyoutVisible = true;
        _engine.SetFlyoutVisible(true);
        var frame = _engine.SampleOnce(forceProcessScan: true);
        _flyout.UpdateTelemetry(frame, SystemTelemetryEngine.GetTopProcessesForFlyout(frame, _flyout.ActiveSort));
        _flyout.ShowNearTray(new Point(snap.FlyoutAnchorX, snap.FlyoutAnchorY));
    }

    private void HandleAutostartTakeoverRequest()
    {
        if (_exiting) return;
        // High-IL running instance ignores QUIT_HANDOFF_AUTOSTART
        if (_engine.IsElevated)
        {
            _logger.Info("Autostart", "Ignored QUIT_HANDOFF_AUTOSTART because running instance is already elevated.");
            return;
        }

        if (_mainConsole?.State == L2LifecycleState.Active &&
            _mainConsole.WindowForm is { IsDisposed: false, Visible: true } form)
        {
            bool isMax = form.WindowState == FormWindowState.Maximized;
            var rect = isMax ? form.RestoreBounds : form.Bounds;
            HandoffStateStore.WriteTakeover(new AutostartTakeoverSnapshot(
                Surface: "console",
                WindowState: isMax ? "maximized" : "normal",
                WindowX: rect.X,
                WindowY: rect.Y,
                WindowW: rect.Width,
                WindowH: rect.Height));
        }

        ExitCleanly(isHandoff: true);
    }

    private void OnProcessScanCompleted(IReadOnlyList<ProcessEntry> entries, long scanStartTicks)
    {
        if (_exiting) return;
        try
        {
            if (_processCtrl.GetCachedSuspendedCount() > 0)
            {
                _processCtrl.ReconcileSuspendedLedger(entries, scanStartTicks);
            }
        }
        catch
        {
        }
        if (_engine.IsPaused)
            _mainConsole?.NotifyGovernanceObservationChanged(force: false);
        else
            _mainConsole?.NotifyGovernanceObservationSampled();
    }

    private void OnTelemetryFastFrameCaptured(FastTelemetrySnapshot fast)
    {
        if (_exiting) return;
        _mainConsole?.PushFastFrame(fast);
    }

    private void OnTelemetryFrameCaptured(FullCapturedFrame frame)
    {
        if (_exiting) return;
        _mainConsole?.PushLiveFrame(frame);

        long now = Environment.TickCount64;
        long due = Volatile.Read(ref _nextTrayRenderTickMs);
        string health = frame.HealthLevel ?? "healthy";
        bool healthJumped = !string.Equals(health, _lastTrayHealth, StringComparison.Ordinal);
        bool needTrayRefresh = healthJumped || TrayRenderDue(due, now);

        if (_flyoutVisible || needTrayRefresh)
            _trayRefresh.Request();
    }

    // Both sides of the UI dispatch must use the same deadline. When frame N
    // ran slightly late, frame N+1 is not a whole period too early.
    internal static bool TrayRenderDue(long due, long now) => now + 50 >= due;
    internal static long NextTrayRender(long due, long now) =>
        due == 0 || !TrayRenderDue(due, now) || now - due >= 500 ? now + 1000 : due + 1000;

    private void RefreshTrayFromLatest()
    {
        if (_exiting || _engine.GetLatestRawFrame() is not { } frame) return;
        RefreshTrayIcon(frame);
        if (_flyoutVisible && _flyout.Visible)
            _flyout.UpdateTelemetry(frame, SystemTelemetryEngine.GetTopProcessesForFlyout(frame, _flyout.ActiveSort));
    }

    private void RefreshTrayIcon(FullCapturedFrame? frame, bool force = false)
    {
        try
        {
            long now = Environment.TickCount64;
            string health = frame?.HealthLevel ?? "healthy";
            bool healthJumped = !string.Equals(health, _lastTrayHealth, StringComparison.Ordinal);

            long due = Volatile.Read(ref _nextTrayRenderTickMs);
            if (!force && !healthJumped && !TrayRenderDue(due, now)) return;
            Volatile.Write(ref _nextTrayRenderTickMs, NextTrayRender(due, now));
            _lastTrayHealth = health;

            _trayRenderer.RenderAndApply(
                frame,
                _settings.TrayStyle,
                _palette,
                _taskbarLight,
                force || healthJumped,
                icon => _notifyIcon.Icon = icon);
            _notifyIcon.Text = BuildTooltip(frame);
        }
        catch
        {
        }
    }

    private void RebuildTrayIconAfterExplorerRestart()
    {
        _flyoutVisible = false;
        _flyout.HideHud();
        _taskbarLight = SystemThemeHelper.GetTaskbarLightTheme();
        _notifyIcon.Visible = false;
        RefreshTrayIcon(_engine.GetLatestRawFrame(), force: true);
        _notifyIcon.Visible = true;
        _logger.Info("Shell", $"Rebuilt tray icon after TaskbarCreated taskbarLight={_taskbarLight}.");
    }

    private void ScheduleThemeChange()
    {
        if (_exiting) return;
        _themeChangeDebounceTimer.Stop();
        _themeChangeDebounceTimer.Start();
    }

    private void ScheduleDisplayChange()
    {
        if (_exiting) return;
        _displayChangeDebounceTimer.Stop();
        _displayChangeDebounceTimer.Start();
    }

    private void HandleDisplayChanged()
    {
        if (_exiting) return;
        _flyout.RepositionOnDisplayChange();
        RefreshTrayIcon(_engine.GetLatestRawFrame(), force: false);
    }

    private void HandleSystemThemeChanged()
    {
        if (_exiting) return;

        bool prevTaskbarLight = _taskbarLight;
        bool nextTaskbarLight = SystemThemeHelper.GetTaskbarLightTheme();
        bool taskbarChanged = nextTaskbarLight != prevTaskbarLight;
        _taskbarLight = nextTaskbarLight;

        bool themeChanged = false;
        if (string.Equals(_settings.ThemeFollowMode, "system", StringComparison.OrdinalIgnoreCase))
        {
            string nextTheme = SystemThemeHelper.ResolveEffectiveTheme(_settings);
            if (!string.Equals(nextTheme, _effectiveTheme, StringComparison.OrdinalIgnoreCase))
            {
                _effectiveTheme = nextTheme;
                _palette = DesignTokenPaletteLoader.Load(_assets, _settings.Palette, _effectiveTheme, _settings.A11y);
                _flyout.UpdateTheme(_palette);
                _mainConsole?.ApplyThemePalette(_palette, _effectiveTheme, followSystem: true);
                themeChanged = true;
                _logger.Info("Theme", $"Synchronized system theme change -> {_effectiveTheme}");
            }
        }

        if (taskbarChanged || themeChanged)
        {
            RefreshTrayIcon(_engine.GetLatestRawFrame(), force: taskbarChanged);
        }
    }

    public void ApplySettingsUpdate(AppSettings updated)
    {
        TelemetryPreferences.Apply(_engine, updated);
        RefreshSettings(updated);
    }

    private void RefreshSettings(AppSettings updated)
    {
        var prev = _settings;
        _settings = updated;

        _flyout.SetReducedMotion(updated.ReducedMotion);
        if (prev.PreferEfficiencyCores != updated.PreferEfficiencyCores)
            _schedulerPolicy.SetPreferEfficiencyCores(updated.PreferEfficiencyCores);

        bool visualChanged =
            !string.Equals(prev.Palette, _settings.Palette, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(prev.Theme, _settings.Theme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(prev.A11y, _settings.A11y, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(prev.ThemeFollowMode, _settings.ThemeFollowMode, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(prev.TrayStyle, _settings.TrayStyle, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(prev.NetRateUnit, _settings.NetRateUnit, StringComparison.OrdinalIgnoreCase);

        if (!visualChanged) return;

        _effectiveTheme = SystemThemeHelper.ResolveEffectiveTheme(_settings);
        _palette = DesignTokenPaletteLoader.Load(_assets, _settings.Palette, _effectiveTheme, _settings.A11y);
        _flyout.UpdateTheme(_palette);
        _flyout.SetNetRateUnit(_settings.NetRateUnit);
        _mainConsole?.ApplyThemePalette(_palette, _effectiveTheme,
            string.Equals(_settings.ThemeFollowMode, "system", StringComparison.OrdinalIgnoreCase));
        SyncStyleMenuChecks();
        RefreshTrayIcon(_engine.GetLatestRawFrame(), force: true);
    }

    private void OpenMainConsole(uint? focusPid, long focusCreateTime, long reviewTimestampMs = 0)
    {
        if (_exiting) return;
        _ = _openFeedback.ObserveAsync(() => ShowMainConsoleAsync(focusPid, focusCreateTime, reviewTimestampMs));
    }

    private Task ShowMainConsoleAsync(uint? focusPid, long focusCreateTime, long reviewTimestampMs)
    {
        if (_mainConsole == null)
        {
            _mainConsole = new MainConsoleHost(
                _engine, _processCtrl, _startupMgr, _serviceMgr, _autoStartMgr,
                _settingsStore, _assets, _logger,
                onSettingsChanged: RefreshSettings,
                onRequestExit: () => ExitCleanly(isHandoff: false),
                initialView: _initialView,
                initialSortBy: _initialSortBy,
                initialSortDesc: _initialSortDesc,
                handoffSnapshot: _pendingHandoffSnapshot,
                takeoverSnapshot: _pendingTakeoverSnapshot,
                autoElevateDeclined: _autoElevateDeclined,
                elevationCoordinator: _elevationCoord,
                onPauseChanged: SyncPauseStateFromConsole,
                governanceEngine: _governance.Engine)
                { Governance = _governance, OpenFeedback = _openFeedback, CloseNotice = NotifyCloseDecision };
            _pendingHandoffSnapshot = null;
            _pendingTakeoverSnapshot = null;
            _autoElevateDeclined = false;
        }

        return reviewTimestampMs > 0
            ? _mainConsole.ShowLoadReviewAsync(reviewTimestampMs)
            : _mainConsole.ShowOrActivateAsync(focusPid, focusCreateTime);
    }

    /// <summary>
    /// Shuts down the host cleanly. When <paramref name="isHandoff"/> is true (QUIT_HANDOFF from
    /// an elevated replacement instance), explicitly preserves suspended-ledger.json WITHOUT calling
    /// ResumeAllFromLedger() so the elevated instance seamlessly inherits suspended processes.
    /// </summary>
    private void ExitCleanly(bool isHandoff)
    {
        if (_exiting) return;
        _exiting = true;
        _mainConsole?.BeginDownloadShutdown();
        _openFeedback.Close();
        _logger.Info("Lifecycle", isHandoff
            ? "Silent elevated handoff exit initiated (preserving suspended ledger)."
            : "Clean exit initiated.");

        try
        {
            // Drain single-writer governance queue to completion before restoring temporary states,
            // releasing the single-instance mutex, or exiting/handing off.
            Task.Run(_governance.ShutdownAsync).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.Warn("Governance", $"退出恢复异常，未确认条目保留于恢复账本：{ex.Message}");
        }

        if (!isHandoff)
        {
            // Automatically resume any alive processes suspended by CoreSpec on normal exit / --uninstall.
            // Use live NT snapshot (never stale/paused cached frame) and enforce strict cross-IL guardrails
            // because suspended-ledger.json resides in a user-writable directory.
            try
            {
                var aliveSusp = _processCtrl.GetAliveSuspendedLedger(null);
                if (aliveSusp.Count > 0)
                {
                    var r = _processCtrl.ResumeAllFromLedger(failClosed: true, requireAutoGovernanceScope: true);
                    _logger.Info("Lifecycle", $"Clean exit resumed suspended ledger: {r.Message}");
                }
            }
            catch
            {
            }
        }

        _engine.FrameCaptured -= OnTelemetryFrameCaptured;
        _engine.FastFrameCaptured -= OnTelemetryFastFrameCaptured;
        _engine.ProcessScanCompleted -= OnProcessScanCompleted;
        _flyoutVisible = false;
        _flyout.HideHud();
        _notifyIcon.Visible = false;

        try
        {
            _mainConsole?.FlushPendingWorkspaceState();
            _mainConsole?.DisposeSyncWithBrowserWait();
        }
        catch
        {
        }

        _mainConsole?.FinishDownloadShutdown();
        _flyout.Dispose();
        _shellListener.Dispose();
        _themeChangeDebounceTimer.Stop();
        _themeChangeDebounceTimer.Dispose();
        _displayChangeDebounceTimer.Stop();
        _displayChangeDebounceTimer.Dispose();
        _notifyIcon.Dispose();
        _trayMenu.Dispose();
        _trayRenderer.Dispose();
        _schedulerPolicy.Dispose();
        _engine.Dispose();
        _singleInstance.Dispose();

        ExitThread();
    }
}


// UI-thread owned: both menu and IPC commit through the same store and engine generation.
internal sealed class GovernanceSession
{
    internal sealed class ReadOnlyPlans : IPowerPlanAdapter
    {
        private readonly PowerPlanManager _plans = new();
        public IReadOnlyList<PowerPlanInfo> ListPowerPlans() => _plans.ListPowerPlans();
        public Guid? GetActivePowerPlanGuid() => _plans.GetActivePowerPlanGuid();
        public bool SetActivePowerPlan(Guid schemeGuid, out uint win32Error)
        {
            win32Error = 5;
            return false;
        }
    }

    // A bare S1 engine exposes no store, audit sink or power adapter. Never infer permission
    // to switch the machine's plan from an injected engine. Scope files to the caller's settings.
    public static GovernanceSession ForInjectedEngine(SystemTelemetryEngine telemetry, ProcessController controller,
        ProcessGovernanceEngine engine, SettingsStore settings)
    {
        var dir = settings.ConfigurationDirectory;
        return new GovernanceSession(telemetry, controller, engine,
            store: new GovernanceStore(Path.Combine(dir, "governance.json")),
            log: new GovernanceActionLog(Path.Combine(dir, "logs", "governance-actions.jsonl")),
            power: new ReadOnlyPlans());
    }

    private readonly SystemTelemetryEngine _telemetry;
    private readonly GovernanceStore _store;
    private readonly object _saveGate = new();
    // Real-time start events so permanent rules land before late-start locks (elevated only).
    private readonly EtwProcessStartCollector? _procStart;
    private string _procStartError = "";
    private volatile GovernanceConfig _config;
    public GovernanceConfig Config { get => _config; private set => _config = value; }
    public GovernanceActionLog Log { get; }
    public IPowerPlanAdapter Power { get; }
    public ProcessGovernanceEngine Engine { get; }
    public IReadOnlyList<GovernanceLoadIssue> LoadIssues => _store.LoadIssues;
    public string? ReadOnlyReason => _store.ReadOnlyReason;
    public event Action? Changed;
    public event Action? ObservationInvalidated;

    public IReadOnlyList<GovernanceBackupInfo> ListBackups() => _store.ListBackups();
    public int GetBackupCount() => _store.GetBackupCount();

    public GovernanceConfig RollbackBackup(string backupId)
    {
        lock (_saveGate)
        {
            var restored = _store.RollbackBackup(backupId);
            if (Power is ReadOnlyPlans && restored.MasterEnabled && restored.PerformanceMode?.Enabled == true)
                throw new InvalidOperationException("隔离会话禁止自动切换电源方案。");
            try { Engine.ReloadConfig(restored); }
            catch
            {
                _store.Save(Config, GovernanceStore.BuildQuarantinedSnapshot(Config), "rollback-recover");
                throw;
            }
            Config = restored;
            UpdateProcessStartChannel();
            SyncTelemetryGovernanceDemand();
            Log.Record("Config", "", 0, "", "rollback", "SUCCESS", backupId);
            Changed?.Invoke();
            return restored;
        }
    }

    public GovernanceSession(SystemTelemetryEngine telemetry, ProcessController controller,
        ProcessGovernanceEngine? engine = null, GovernanceStore? store = null,
        GovernanceRecoveryLedger? ledger = null, GovernanceActionLog? log = null,
        IPowerPlanAdapter? power = null, GovernanceConfig? config = null)
    {
        _telemetry = telemetry;
        _store = store ?? new();
        _config = config ?? _store.Load();
        Log = log ?? new();
        Power = power ?? new PowerPlanManager();
        // The S1 constructor recovers orphaned states before starting its single reader.
        Engine = engine ?? new ProcessGovernanceEngine(controller, telemetry.Topology, _config, ledger, Log, Power);
        Engine.EngineFrameProcessed += OnEngineFrameProcessed;
        Engine.ProcessAffinityUpdated += _telemetry.UpdateCachedProcessAffinity;
        if (Power is not ReadOnlyPlans && TokenPrivilegeHelper.IsCurrentProcessElevated())
        {
            // Per-user name: taking over a leftover session can then only ever stop our own.
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
            _procStart = new EtwProcessStartCollector($"{EtwProcessStartCollector.DefaultSessionName}_{sid}");
            _procStart.ProcessStarted += Engine.OnProcessStarted;
            _procStart.UnexpectedlyStopped += () =>
            {
                SyncTelemetryGovernanceDemand();
                Log.Record("Engine", "", 0, "", "process_start_channel", "FAILED", "进程启动事件通道意外中断；改用 2 秒轮询，保存规则或重启核鉴后重新开启");
            };
        }
        if (engine != null && config == null)
        {
            var summary = engine.GetSummary();
            _config.MasterEnabled = summary.MasterEnabled;
            _config.ProBalance.Enabled = summary.ProBalanceEnabled;
        }
    }

    internal static int ComputeScanIntervalMs(GovernanceConfig cfg, bool procStartActive)
    {
        if (!cfg.MasterEnabled || !procStartActive) return 2000;
        if (cfg.ProBalance.Enabled || cfg.SmartTrim.Enabled || cfg.PerformanceMode?.Enabled == true) return 2000;
        if (cfg.CpuLimiterRules.Any(r => r.Enabled && !r.IsQuarantined)) return 2000;
        if (cfg.WatchdogRules.Any(r => r.Enabled && !r.IsQuarantined)) return 2000;
        if (cfg.Rules.Any(r => r.Enabled && !r.IsQuarantined &&
                (r.Disallowed || r.MaxInstances > 0 || r.InstanceBalance || r.PerformanceMode || r.KeepRunning)))
            return 2000;
        return 3000;
    }

    private void SyncTelemetryGovernanceDemand()
    {
        var cfg = _config;
        bool needsProbe = cfg.MasterEnabled && cfg.ProBalance.Enabled;
        int intervalMs = ComputeScanIntervalMs(cfg, _procStart?.IsActive == true);
        _telemetry.SetGovernanceActive(cfg.MasterEnabled, needsProbe, intervalMs);
    }

    public void Attach()
    {
        _telemetry.GovernanceSnapshotCaptured += Engine.OnSnapshotCaptured;
        _telemetry.SetGovernanceSummaryProvider(Engine.GetSummary);
        UpdateProcessStartChannel();
        SyncTelemetryGovernanceDemand();
    }

    private void UpdateProcessStartChannel()
    {
        if (_procStart == null) return;
        if (!Config.MasterEnabled || !Config.Rules.Any(r => r.Enabled)) { _procStart.Stop(); return; }
        if (_procStart.Start()) { _procStartError = ""; return; }
        if (_procStart.LastError == _procStartError) return;
        _procStartError = _procStart.LastError;
        Log.Record("Engine", "", 0, "", "process_start_channel", "FAILED", $"{_procStartError}；改用 2 秒轮询");
    }

    public void UpdateConfig(Func<GovernanceConfig, GovernanceConfig> mutate)
    {
        lock (_saveGate) Save(mutate(Config));
    }

    private void OnEngineFrameProcessed() => ObservationInvalidated?.Invoke();

    public void Save(GovernanceConfig next)
    {
        lock (_saveGate)
        {
            if (Power is ReadOnlyPlans && next.MasterEnabled && next.PerformanceMode?.Enabled == true)
                throw new InvalidOperationException("隔离会话禁止自动切换电源方案。");
            if (_store.ReadOnlyReason != null)
                throw new InvalidDataException($"治理配置处于只读保护态，未覆盖原文件：{_store.ReadOnlyReason}");
            var quarantined = GovernanceStore.BuildQuarantinedSnapshot(Config);
            var saved = _store.Save(next, quarantined, "save");
            try { Engine.ReloadConfig(saved); }
            catch
            {
                _store.Save(Config, quarantined, "reload-recover");
                throw;
            }
            Config = saved;
            UpdateProcessStartChannel();
            SyncTelemetryGovernanceDemand();
            Changed?.Invoke();
        }
    }

    public async Task ShutdownAsync()
    {
        Engine.EngineFrameProcessed -= OnEngineFrameProcessed;
        Engine.ProcessAffinityUpdated -= _telemetry.UpdateCachedProcessAffinity;
        _telemetry.SetGovernanceActive(false);
        if (_procStart != null)
        {
            _procStart.ProcessStarted -= Engine.OnProcessStarted;
            _procStart.Dispose();
        }
        _telemetry.GovernanceSnapshotCaptured -= Engine.OnSnapshotCaptured;
        _telemetry.SetGovernanceSummaryProvider(null);
        await Engine.RestoreAllTemporaryStatesAsync().ConfigureAwait(false);
        await Engine.DisposeAsync().ConfigureAwait(false);
    }
}
