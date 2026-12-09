using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

/// <summary>
/// Hidden message-only window that listens for Shell "TaskbarCreated" (explorer.exe restart recovery)
/// and WM_DISPLAYCHANGE / WM_SETTINGCHANGE so L0 tray and L1 flyout self-heal automatically.
/// </summary>
internal sealed class ShellEventListenerWindow : NativeWindow, IDisposable
{
    private readonly uint _wmTaskbarCreated;
    private readonly Action _onTaskbarCreated;
    private readonly Action _onDisplayChanged;

    public ShellEventListenerWindow(Action onTaskbarCreated, Action onDisplayChanged)
    {
        _onTaskbarCreated = onTaskbarCreated;
        _onDisplayChanged = onDisplayChanged;
        _wmTaskbarCreated = User32Api.RegisterWindowMessageW("TaskbarCreated");

        CreateHandle(new CreateParams { Caption = "CoreSpec_ShellListener" });
    }

    protected override void WndProc(ref Message m)
    {
        if (_wmTaskbarCreated != 0 && m.Msg == (int)_wmTaskbarCreated)
        {
            _onTaskbarCreated();
        }
        else if (m.Msg == NativeConstants.WM_DISPLAYCHANGE || m.Msg == NativeConstants.WM_SETTINGCHANGE)
        {
            _onDisplayChanged();
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero) DestroyHandle();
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

    private AppSettings _settings;
    private NativeThemePalette _palette;

    private readonly TrayIconRenderer _trayRenderer;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _trayMenu;
    private readonly ToolStripMenuItem _miPause;
    private readonly ToolStripMenuItem _miAutoStart;
    private readonly Dictionary<string, ToolStripMenuItem> _miStyles = new(StringComparer.Ordinal);

    private readonly FlyoutHudForm _flyout;
    private readonly ShellEventListenerWindow _shellListener;
    private MainConsoleHost? _mainConsole;
    private bool _exiting;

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
        bool startMinimized)
    {
        _engine = engine;
        _processCtrl = processCtrl;
        _startupMgr = startupMgr;
        _serviceMgr = serviceMgr;
        _autoStartMgr = autoStartMgr;
        _settingsStore = settingsStore;
        _assets = assets;
        _logger = logger;
        _singleInstance = singleInstance;
        _uiSync = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _settings = _settingsStore.Load();
        _palette = DesignTokenPaletteLoader.Load(_assets, _settings.Palette, _settings.Theme, _settings.A11y);
        _trayRenderer = new TrayIconRenderer();
        _flyout = new FlyoutHudForm(_palette);

        _flyout.OpenMainConsoleRequested += () => OpenMainConsole(null, 0);
        _flyout.LocateProcessRequested += (pid, ct) => OpenMainConsole(pid, ct);
        _flyout.VisibilityStateChanged += visible => _engine.SetFlyoutVisible(visible);
        _flyout.SortChanged += sort =>
        {
            var raw = _engine.GetLatestRawFrame();
            if (raw != null)
                _flyout.UpdateTelemetry(raw, _engine.GetTopProcessesForFlyout(sort, 5));
        };

        // Native Unicode Tray Context Menu
        _trayMenu = new ContextMenuStrip();
        var miOpen = new ToolStripMenuItem("打开核鉴主控台", null, (_, _) => OpenMainConsole(null, 0));
        miOpen.Font = new Font(miOpen.Font, FontStyle.Bold);
        var miFlyout = new ToolStripMenuItem("显示 / 隐藏托盘快览", null, (_, _) => ToggleFlyout());

        var miStyleParent = new ToolStripMenuItem("托盘图标样式");
        AddStyleItem(miStyleParent, "bars", "四维微柱阵");
        AddStyleItem(miStyleParent, "rings", "CPU / 内存双环");
        AddStyleItem(miStyleParent, "matrix", "全核热力微阵");
        AddStyleItem(miStyleParent, "digits", "紧凑读数");
        SyncStyleMenuChecks();

        _miPause = new ToolStripMenuItem("冻结采样", null, (_, _) => TogglePause());
        _miAutoStart = new ToolStripMenuItem("开机登录时启动（托盘静默）", null, (_, _) => ToggleAutoStart());
        var miExit = new ToolStripMenuItem("退出核鉴", null, (_, _) => ExitCleanly());

        _trayMenu.Items.Add(miOpen);
        _trayMenu.Items.Add(miFlyout);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(miStyleParent);
        _trayMenu.Items.Add(_miPause);
        _trayMenu.Items.Add(_miAutoStart);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(miExit);
        _trayMenu.Opening += (_, _) =>
        {
            _miPause.Checked = _engine.IsPaused;
            _miAutoStart.Checked = _autoStartMgr.GetStatus().Enabled;
            SyncStyleMenuChecks();
        };

        _notifyIcon = new NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = _trayMenu,
            Text = TrayIconRenderer.BuildSafeTooltip(_engine.GetLatestRawFrame()),
            Icon = _trayRenderer.Render(_engine.GetLatestRawFrame(), _settings.TrayStyle, _palette)
        };
        _notifyIcon.MouseClick += OnTrayMouseClick;
        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OpenMainConsole(null, 0);
        };

        _shellListener = new ShellEventListenerWindow(
            onTaskbarCreated: () => _uiSync.Post(_ => RebuildTrayIconAfterExplorerRestart(), null),
            onDisplayChanged: () => _uiSync.Post(_ => _flyout.RepositionOnDisplayChange(), null));

        _engine.FrameCaptured += OnTelemetryFrameCaptured;

        _singleInstance.StartListening(cmd =>
        {
            if (cmd == "SHOW_L2")
                _uiSync.Post(_ => OpenMainConsole(null, 0), null);
            else if (cmd == "QUIT")
                _uiSync.Post(_ => ExitCleanly(), null);
        });

        // Show initial L2 console only when NOT launched with --minimized
        if (!startMinimized)
        {
            _uiSync.Post(_ => OpenMainConsole(null, 0), null);
        }
    }

    private void AddStyleItem(ToolStripMenuItem parent, string styleKey, string title)
    {
        var item = new ToolStripMenuItem(title, null, (_, _) =>
        {
            _settings.TrayStyle = styleKey;
            _settings = _settingsStore.Save(_settings);
            SyncStyleMenuChecks();
            RefreshTrayIcon(_engine.GetLatestRawFrame());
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
            _flyout.HideHud();
            return;
        }
        // 250ms debounce prevents instant re-open when clicking tray icon dismissed the HUD via WH_MOUSE_LL
        if (Environment.TickCount64 - _flyout.LastHiddenTick < TrayToggleDebounceMs)
            return;

        // Ensure fresh full-process Top-5 snapshot before displaying L1 flyout
        _engine.SetFlyoutVisible(true);
        var raw = _engine.GetLatestRawFrame();
        if (raw != null)
            _flyout.UpdateTelemetry(raw, _engine.GetTopProcessesForFlyout(_flyout.ActiveSort, 5));

        _flyout.ShowNearTray(Cursor.Position);
    }

    private void TogglePause()
    {
        bool next = !_engine.IsPaused;
        _engine.SetPaused(next);
        _miPause.Checked = next;
    }

    private void ToggleAutoStart()
    {
        bool current = _autoStartMgr.GetStatus().Enabled;
        var res = _autoStartMgr.SetEnabled(!current);
        _miAutoStart.Checked = _autoStartMgr.GetStatus().Enabled;
        _logger.Info("AutoStart", $"Tray toggle target={!current} ok={res.Ok} msg={res.Message}");
    }

    private void OnTelemetryFrameCaptured(FullCapturedFrame frame)
    {
        if (_exiting) return;
        _uiSync.Post(_ =>
        {
            if (_exiting) return;
            RefreshTrayIcon(frame);
            if (_flyout.Visible)
            {
                _flyout.UpdateTelemetry(frame, _engine.GetTopProcessesForFlyout(_flyout.ActiveSort, 5));
            }
            _mainConsole?.PushLiveFrame(frame);
        }, null);
    }

    private void RefreshTrayIcon(FullCapturedFrame? frame)
    {
        try
        {
            _notifyIcon.Icon = _trayRenderer.Render(frame, _settings.TrayStyle, _palette);
            _notifyIcon.Text = TrayIconRenderer.BuildSafeTooltip(frame);
        }
        catch
        {
        }
    }

    private void RebuildTrayIconAfterExplorerRestart()
    {
        _flyout.HideHud();
        _notifyIcon.Visible = false;
        RefreshTrayIcon(_engine.GetLatestRawFrame());
        _notifyIcon.Visible = true;
        _logger.Info("Shell", "Rebuilt tray icon after TaskbarCreated.");
    }

    public void ApplySettingsUpdate(AppSettings updated)
    {
        _settings = _settingsStore.Save(updated);
        _palette = DesignTokenPaletteLoader.Load(_assets, _settings.Palette, _settings.Theme, _settings.A11y);
        _flyout.UpdateTheme(_palette);
        SyncStyleMenuChecks();
        RefreshTrayIcon(_engine.GetLatestRawFrame());
    }

    private void OpenMainConsole(uint? focusPid, long focusCreateTime)
    {
        if (_exiting) return;
        _mainConsole ??= new MainConsoleHost(
            _engine, _processCtrl, _startupMgr, _serviceMgr, _autoStartMgr,
            _settingsStore, _assets, _logger,
            onSettingsChanged: ApplySettingsUpdate,
            onRequestExit: ExitCleanly);

        _ = _mainConsole.ShowOrActivateAsync(focusPid, focusCreateTime);
    }

    private void ExitCleanly()
    {
        if (_exiting) return;
        _exiting = true;
        _logger.Info("Lifecycle", "Clean exit initiated.");

        // Automatically resume any alive processes suspended by CoreSpec before exiting
        try
        {
            var aliveSusp = _processCtrl.GetAliveSuspendedLedger();
            if (aliveSusp.Count > 0)
            {
                var r = _processCtrl.ResumeAllFromLedger();
                _logger.Info("Lifecycle", $"Clean exit resumed suspended ledger: {r.Message}");
            }
        }
        catch
        {
        }

        _engine.FrameCaptured -= OnTelemetryFrameCaptured;
        _flyout.HideHud();
        _notifyIcon.Visible = false;

        try
        {
            _mainConsole?.DisposeSyncWithBrowserWait();
        }
        catch
        {
        }

        _flyout.Dispose();
        _shellListener.Dispose();
        _notifyIcon.Dispose();
        _trayMenu.Dispose();
        _trayRenderer.Dispose();
        _engine.Dispose();
        _singleInstance.Dispose();

        ExitThread();
    }
}
