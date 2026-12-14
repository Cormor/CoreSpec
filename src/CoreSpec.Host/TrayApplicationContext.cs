using System.Runtime.InteropServices;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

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
            string? area = m.LParam != IntPtr.Zero ? Marshal.PtrToStringUni(m.LParam) : null;
            if (string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase))
            {
                _onSystemThemeChanged();
            }
            else
            {
                _onDisplayChanged();
            }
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
    private readonly ElevationCoordinator _elevationCoord = new();

    private AppSettings _settings;
    private string _effectiveTheme;
    private NativeThemePalette _palette;
    private bool _taskbarLight;
    private long _lastTrayRenderTickMs;
    private volatile string _lastTrayHealth = "";
    private volatile bool _flyoutVisible;

    private readonly TrayIconRenderer _trayRenderer;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _trayMenu;
    private readonly ToolStripMenuItem _miPause;
    private readonly ToolStripMenuItem _miAutoOff;
    private readonly ToolStripMenuItem _miAutoStandard;
    private readonly ToolStripMenuItem _miAutoElevated;
    private readonly Dictionary<string, ToolStripMenuItem> _miStyles = new(StringComparer.Ordinal);

    private readonly FlyoutHudForm _flyout;
    private readonly ShellEventListenerWindow _shellListener;
    private readonly string? _initialView;
    private readonly string? _initialSortBy;
    private readonly bool? _initialSortDesc;
    private ElevatedHandoffSnapshot? _pendingHandoffSnapshot;
    private AutostartTakeoverSnapshot? _pendingTakeoverSnapshot;
    private bool _autoElevateDeclined;
    private MainConsoleHost? _mainConsole;
    private bool _exiting;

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
        ProcessGovernanceEngine? governanceEngine = null)
    {
        _engine = engine;
        _processCtrl = processCtrl;
        _governance = governanceEngine == null ? new GovernanceSession(engine, processCtrl)
            : GovernanceSession.ForInjectedEngine(engine, processCtrl, governanceEngine, settingsStore);
        _governance.Attach();
        _startupMgr = startupMgr;
        _serviceMgr = serviceMgr;
        _autoStartMgr = autoStartMgr;
        _settingsStore = settingsStore;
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

        _settings = _settingsStore.Load();
        _engine.SetSampleIntervalMs(_settings.SampleIntervalMs);
        _engine.SetNetTraceMode(_settings.NetTraceMode);
        if (handoffSnapshot?.WasPaused == true)
        {
            _engine.SetPaused(true);
        }

        _effectiveTheme = SystemThemeHelper.ResolveEffectiveTheme(_settings);
        _palette = DesignTokenPaletteLoader.Load(_assets, _settings.Palette, _effectiveTheme, _settings.A11y);
        _taskbarLight = SystemThemeHelper.GetTaskbarLightTheme();
        _trayRenderer = new TrayIconRenderer();
        _flyout = new FlyoutHudForm(_palette, _engine.IsElevated);
        _flyout.SetNetRateUnit(_settings.NetRateUnit);
        _flyout.SetSortBy(_settings.Workspace.FlyoutSortBy);
        _flyout.SetPinned(_settings.Workspace.FlyoutPinned);
        _flyout.SetSavedLocation(_settings.Workspace.FlyoutX, _settings.Workspace.FlyoutY);
        _flyout.SetPaused(_engine.IsPaused);

        _flyout.OpenMainConsoleRequested += () => OpenMainConsole(null, 0);
        _flyout.LocateProcessRequested += (pid, ct) => OpenMainConsole(pid, ct);
        _flyout.VisibilityStateChanged += visible =>
        {
            _flyoutVisible = visible;
            _engine.SetFlyoutVisible(visible);
        };
        _flyout.SortChanged += sort =>
        {
            _settings = _settingsStore.Update(s => s.Workspace.FlyoutSortBy = sort);
            var raw = _engine.GetLatestRawFrame();
            if (raw != null)
                _flyout.UpdateTelemetry(raw, _engine.GetTopProcessesForFlyout(sort, 5));
        };
        _flyout.PinnedChanged += pinned =>
        {
            _settings = _settingsStore.Update(s => s.Workspace.FlyoutPinned = pinned);
        };
        _flyout.PositionChanged += pos =>
        {
            _settings = _settingsStore.Update(s =>
            {
                s.Workspace.FlyoutX = pos?.X;
                s.Workspace.FlyoutY = pos?.Y;
            });
        };
        _flyout.ElevateFromFlyoutRequested += (anchorPt, pinned, sortOverride) =>
            TriggerElevationFromSurface("flyout", anchorPt, pinned, sortOverride);

        // Native Unicode Tray Context Menu
        _trayMenu = new ContextMenuStrip();
        var miOpen = new ToolStripMenuItem("打开核鉴主控台", null, (_, _) => OpenMainConsole(null, 0));
        miOpen.Font = new Font(miOpen.Font, FontStyle.Bold);
        var miFlyout = new ToolStripMenuItem("显示 / 隐藏托盘快览", null, (_, _) => ToggleFlyout());

        ToolStripMenuItem miElevateSlot;
        if (_engine.IsElevated)
        {
            miElevateSlot = new ToolStripMenuItem("✓ 当前为管理员权限运行") { Enabled = false };
        }
        else
        {
            miElevateSlot = new ToolStripMenuItem("切换为管理员运行", null, (_, _) => TriggerTrayElevation());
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

        var miExit = new ToolStripMenuItem("退出核鉴", null, (_, _) => ExitCleanly(isHandoff: false));

        _trayMenu.Items.Add(miOpen);
        _trayMenu.Items.Add(miFlyout);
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
            SyncGovernanceMenu();
            _mainConsole?.PushGovernanceState();
        };
        SyncGovernanceMenu();
        _trayMenu.Items.Add(_governanceMenu);
        _trayMenu.Items.Add(_miPause);
        _trayMenu.Items.Add(miAutoStartParent);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(miExit);
        _trayMenu.Opening += (_, _) =>
        {
            _miPause.Checked = _engine.IsPaused;
            SyncAutoStartMenuChecks();
            SyncStyleMenuChecks();
        };

        _notifyIcon = new NotifyIcon
        {
            Visible = true,
            ContextMenuStrip = _trayMenu,
            Text = TrayIconRenderer.BuildSafeTooltip(_engine.GetLatestRawFrame(), _engine.IsElevated)
        };
        RefreshTrayIcon(_engine.GetLatestRawFrame(), force: true);
        _notifyIcon.MouseClick += OnTrayMouseClick;
        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OpenMainConsole(null, 0);
        };

        _shellListener = new ShellEventListenerWindow(
            onTaskbarCreated: () => _uiSync.Post(_ => RebuildTrayIconAfterExplorerRestart(), null),
            onDisplayChanged: () => _uiSync.Post(_ =>
            {
                _flyout.RepositionOnDisplayChange();
                RefreshTrayIcon(_engine.GetLatestRawFrame(), force: true);
            }, null),
            onSystemThemeChanged: () => _uiSync.Post(_ => HandleSystemThemeChanged(), null));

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
            _flyout.UpdateTelemetry(raw, _engine.GetTopProcessesForFlyout(_flyout.ActiveSort, 5));

        _flyout.ShowNearTray(Cursor.Position);
    }

    private void TogglePause()
    {
        bool next = !_engine.IsPaused;
        _engine.SetPaused(next);
        _miPause.Checked = next;
        _flyout.SetPaused(next);
        _mainConsole?.PushPauseState(next);
    }

    internal void ApplyExternalSettingsFromTray(Action<AppSettings> mutator)
    {
        var updated = _settingsStore.Update(mutator);
        ApplySettingsUpdate(updated);
        _mainConsole?.NotifyExternalSettingsChanged(_settings, _engine.IsPaused);
    }

    private void SyncPauseStateFromConsole(bool paused)
    {
        _uiSync.Post(_ =>
        {
            if (_exiting) return;
            _miPause.Checked = paused;
            _flyout.SetPaused(paused);
        }, null);
    }

    private void SyncAutoStartMenuChecks()
    {
        var st = _autoStartMgr.GetStatus();
        _miAutoOff.Checked = st.Mode == "off";
        _miAutoStandard.Checked = st.Mode == "standard";
        _miAutoElevated.Checked = st.Mode == "elevated";
        _miAutoElevated.Enabled = st.ElevatedSupported;
    }

    private void TriggerAutoStartMode(string mode)
    {
        _ = Task.Run(() =>
        {
            var res = _autoStartMgr.SetMode(mode, repairPath: true);
            var dto = (res.Data as AutoStartStatus)?.ToClientDto() ?? _autoStartMgr.GetStatus().ToClientDto();
            _logger.Info("AutoStart", $"Tray mode={mode} ok={res.Ok} code={res.ErrorCode} msg={res.Message}");
            _uiSync.Post(_ =>
            {
                if (_exiting) return;
                SyncAutoStartMenuChecks();
                _mainConsole?.NotifyAutoStartChanged(dto);
                if (!res.Ok && res.ErrorCode != "UAC_CANCELLED")
                {
                    MessageBox.Show(res.Message, "核鉴 · 开机自动启动", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }, null);
        });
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
        _flyout.UpdateTelemetry(frame, _engine.GetTopProcessesForFlyout(_flyout.ActiveSort, 5));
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
        long lastTrayTick = Volatile.Read(ref _lastTrayRenderTickMs);
        string health = frame.HealthLevel ?? "healthy";
        bool healthJumped = !string.Equals(health, _lastTrayHealth, StringComparison.Ordinal);
        bool needTrayRefresh = healthJumped || lastTrayTick == 0 || (now - lastTrayTick) >= 1000;

        if (_flyoutVisible || needTrayRefresh)
        {
            _uiSync.Post(_ =>
            {
                if (_exiting) return;
                RefreshTrayIcon(frame, force: false);
                if (_flyoutVisible && _flyout.Visible)
                {
                    _flyout.UpdateTelemetry(frame, _engine.GetTopProcessesForFlyout(_flyout.ActiveSort, 5));
                }
            }, null);
        }
    }

    private void RefreshTrayIcon(FullCapturedFrame? frame, bool force = false)
    {
        try
        {
            long now = Environment.TickCount64;
            string health = frame?.HealthLevel ?? "healthy";
            bool healthJumped = !string.Equals(health, _lastTrayHealth, StringComparison.Ordinal);

            if (!force && !healthJumped && Volatile.Read(ref _lastTrayRenderTickMs) > 0 && (now - Volatile.Read(ref _lastTrayRenderTickMs)) < 1000)
                return;

            Volatile.Write(ref _lastTrayRenderTickMs, now);
            _lastTrayHealth = health;

            _trayRenderer.RenderAndApply(
                frame,
                _settings.TrayStyle,
                _palette,
                _taskbarLight,
                force || healthJumped,
                icon => _notifyIcon.Icon = icon);
            _notifyIcon.Text = TrayIconRenderer.BuildSafeTooltip(frame, _engine.IsElevated);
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

    private void HandleSystemThemeChanged()
    {
        if (_exiting) return;

        _taskbarLight = SystemThemeHelper.GetTaskbarLightTheme();

        if (string.Equals(_settings.ThemeFollowMode, "system", StringComparison.OrdinalIgnoreCase))
        {
            string nextTheme = SystemThemeHelper.ResolveEffectiveTheme(_settings);
            if (!string.Equals(nextTheme, _effectiveTheme, StringComparison.OrdinalIgnoreCase))
            {
                _effectiveTheme = nextTheme;
                _palette = DesignTokenPaletteLoader.Load(_assets, _settings.Palette, _effectiveTheme, _settings.A11y);
                _flyout.UpdateTheme(_palette);
                _mainConsole?.ApplyThemePalette(_palette, _effectiveTheme);
                _logger.Info("Theme", $"Synchronized system theme change -> {_effectiveTheme}");
            }
        }

        // Always refresh tray icon on ImmersiveColorSet regardless of ThemeFollowMode (manual or system)
        RefreshTrayIcon(_engine.GetLatestRawFrame(), force: true);
    }

    public void ApplySettingsUpdate(AppSettings updated)
    {
        var prev = _settings;
        _settings = updated;
        if (prev.SampleIntervalMs != _settings.SampleIntervalMs || _engine.SampleIntervalMs != _settings.SampleIntervalMs)
        {
            _engine.SetSampleIntervalMs(_settings.SampleIntervalMs);
        }
        if (!string.Equals(prev.NetTraceMode, _settings.NetTraceMode, StringComparison.OrdinalIgnoreCase))
        {
            _engine.SetNetTraceMode(_settings.NetTraceMode);
        }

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
        _mainConsole?.ApplyThemePalette(_palette, _effectiveTheme);
        SyncStyleMenuChecks();
        RefreshTrayIcon(_engine.GetLatestRawFrame(), force: true);
    }

    private void OpenMainConsole(uint? focusPid, long focusCreateTime)
    {
        if (_exiting) return;
        if (_mainConsole == null)
        {
            var handoffSnap = _pendingHandoffSnapshot;
            _pendingHandoffSnapshot = null;
            var takeoverSnap = _pendingTakeoverSnapshot;
            _pendingTakeoverSnapshot = null;
            bool declined = _autoElevateDeclined;
            _autoElevateDeclined = false;

            _mainConsole = new MainConsoleHost(
                _engine, _processCtrl, _startupMgr, _serviceMgr, _autoStartMgr,
                _settingsStore, _assets, _logger,
                onSettingsChanged: ApplySettingsUpdate,
                onRequestExit: () => ExitCleanly(isHandoff: false),
                initialView: _initialView,
                initialSortBy: _initialSortBy,
                initialSortDesc: _initialSortDesc,
                handoffSnapshot: handoffSnap,
                takeoverSnapshot: takeoverSnap,
                autoElevateDeclined: declined,
                elevationCoordinator: _elevationCoord,
                onPauseChanged: SyncPauseStateFromConsole,
                governanceEngine: _governance.Engine) { Governance = _governance };
        }

        _ = _mainConsole.ShowOrActivateAsync(focusPid, focusCreateTime);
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
                    var r = _processCtrl.ResumeAllFromLedger(failClosed: true, requireSameUserMediumIl: true);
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
    public GovernanceConfig Config { get; private set; }
    public GovernanceActionLog Log { get; }
    public IPowerPlanAdapter Power { get; }
    public ProcessGovernanceEngine Engine { get; }
    public event Action? Changed;

    public GovernanceSession(SystemTelemetryEngine telemetry, ProcessController controller,
        ProcessGovernanceEngine? engine = null, GovernanceStore? store = null,
        GovernanceRecoveryLedger? ledger = null, GovernanceActionLog? log = null,
        IPowerPlanAdapter? power = null, GovernanceConfig? config = null)
    {
        _telemetry = telemetry;
        _store = store ?? new();
        Config = config ?? _store.Load();
        Log = log ?? new();
        Power = power ?? new PowerPlanManager();
        // The S1 constructor recovers orphaned states before starting its single reader.
        Engine = engine ?? new ProcessGovernanceEngine(controller, telemetry.Topology, Config, ledger, Log, Power);
        if (engine != null && config == null)
        {
            var summary = engine.GetSummary();
            Config.MasterEnabled = summary.MasterEnabled;
            Config.ProBalance.Enabled = summary.ProBalanceEnabled;
        }
    }

    public void Attach()
    {
        _telemetry.GovernanceSnapshotCaptured += Engine.OnSnapshotCaptured;
        _telemetry.SetGovernanceSummaryProvider(Engine.GetSummary);
        _telemetry.SetGovernanceActive(Config.MasterEnabled);
    }

    public void UpdateConfig(Func<GovernanceConfig, GovernanceConfig> mutate)
    {
        lock (_saveGate) Save(mutate(Config));
    }

    public void Save(GovernanceConfig next)
    {
        lock (_saveGate)
        {
            if (Power is ReadOnlyPlans && next.MasterEnabled && next.PerformanceMode?.Enabled == true)
                throw new InvalidOperationException("隔离会话禁止自动切换电源方案。");
            if (_store.LastLoadError != null)
                throw new InvalidDataException($"治理配置读取失败，未覆盖原文件：{_store.LastLoadError}");
            var saved = _store.Save(next);
            try { Engine.ReloadConfig(saved); }
            catch
            {
                _store.Save(Config);
                throw;
            }
            Config = saved;
            _telemetry.SetGovernanceActive(saved.MasterEnabled);
            Changed?.Invoke();
        }
    }

    public async Task ShutdownAsync()
    {
        _telemetry.SetGovernanceActive(false);
        _telemetry.GovernanceSnapshotCaptured -= Engine.OnSnapshotCaptured;
        _telemetry.SetGovernanceSummaryProvider(null);
        await Engine.RestoreAllTemporaryStatesAsync().ConfigureAwait(false);
        await Engine.DisposeAsync().ConfigureAwait(false);
    }
}
