using System.Diagnostics;
using System.Drawing;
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

/// <summary>
/// Secure L2 Main Console host backed by WebView2 with zero listening ports (https://corespec.localhost/),
/// default --disable-gpu --disable-gpu-compositing (0 VRAM / 0 GPU interference),
/// strict URI/CSP/navigation lockdown, and explicit BrowserProcessExited lifecycle state machine.
/// </summary>
public sealed class MainConsoleHost
{
    public const string VirtualHost = "corespec.localhost";
    public const string VirtualOrigin = "https://corespec.localhost";
    private const string StrictCsp =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'none'; frame-ancestors 'none'";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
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
    private readonly SynchronizationContext _uiSync;

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private L2LifecycleState _state = L2LifecycleState.Unloaded;

    private ConsoleWindowForm? _form;
    private WebView2? _webView;
    private CoreWebView2Environment? _env;
    private uint _browserPid;
    private TaskCompletionSource<bool>? _browserExitTcs;
    private TaskCompletionSource<bool>? _uiReadyTcs;
    private System.Windows.Forms.Timer? _idleDisposeTimer;

    private readonly TelemetryViewFilter _viewFilter = new();
    private string _activeView = "overview";
    private int _replayOffsetSec;
    private bool _pushInFlight;
    private bool _forceClosing;
    private bool _offscreenNoActivate;
    private Point? _offscreenOrigin;

    private uint? _pendingFocusPid;
    private long _pendingFocusCreateTime;

    public L2LifecycleState State => _state;
    public uint CurrentBrowserPid => _browserPid;
    public Form? WindowForm => _form;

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
        Action onRequestExit)
    {
        _engine = engine;
        _processCtrl = processCtrl;
        _startupMgr = startupMgr;
        _serviceMgr = serviceMgr;
        _autoStartMgr = autoStartMgr;
        _settingsStore = settingsStore;
        _assets = assets;
        _logger = logger;
        _onSettingsChanged = onSettingsChanged;
        _onRequestExit = onRequestExit;
        _uiSync = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
    }

    public void ConfigureOffscreenVerification(Point offscreenOrigin)
    {
        _offscreenNoActivate = true;
        _offscreenOrigin = offscreenOrigin;
    }

    public async Task ShowOrActivateAsync(uint? focusPid = null, long focusCreateTime = 0)
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            CancelIdleTimer();

            if (focusPid.HasValue)
            {
                _pendingFocusPid = focusPid;
                _pendingFocusCreateTime = focusCreateTime;
            }

            if (_state == L2LifecycleState.Active && _form != null && !_form.IsDisposed)
            {
                ShowFormRespectingMode();
                PushPendingFocusIfReady();
                return;
            }

            if (_state == L2LifecycleState.Suspended && _form != null && !_form.IsDisposed && _webView?.CoreWebView2 != null)
            {
                ShowFormRespectingMode();
                _webView.Visible = true;
                _state = L2LifecycleState.Active;
                _engine.SetTier1Active(true);
                _engine.SetHardwareViewActive(_activeView == "hardware");
                PostJsonToUi(new { type = "lifecycle", state = "active" });
                PushCurrentSnapshotImmediate();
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

    public void PushLiveFrame(FullCapturedFrame _)
    {
        if (_state != L2LifecycleState.Active || _webView?.CoreWebView2 == null || _replayOffsetSec > 0)
            return;
        if (_pushInFlight) return;
        _pushInFlight = true;
        try
        {
            var snap = _engine.BuildSnapshot(_viewFilter, null);
            PostJsonToUi(new { type = "telemetry", data = snap });
        }
        catch
        {
        }
        finally
        {
            _pushInFlight = false;
        }
    }

    public async Task SuspendToTrayAsync()
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            if (_state != L2LifecycleState.Active) return;

            PostJsonToUi(new { type = "lifecycle", state = "paused" });
            _engine.SetTier1Active(false);
            _engine.SetHardwareViewActive(false);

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
            else if (settings.L2IdleDisposeSec > 0)
            {
                StartIdleTimer(settings.L2IdleDisposeSec);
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
        CancelIdleTimer();
        _engine.SetTier1Active(false);
        _engine.SetHardwareViewActive(false);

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

    private async Task InitializeFreshWebViewLockedAsync()
    {
        _state = L2LifecycleState.Initializing;
        _uiReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            var settings = _settingsStore.Load();
            string browserArgs = settings.HardwareGpuAccel
                ? "--disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection"
                : "--disable-gpu --disable-gpu-compositing --disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection";

            Directory.CreateDirectory(CoreSpecPaths.WebView2UserDataDir);
            var envOpts = new CoreWebView2EnvironmentOptions(browserArgs);
            _env = await CoreWebView2Environment.CreateAsync(null, CoreSpecPaths.WebView2UserDataDir, envOpts);

            _browserExitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _env.BrowserProcessExited += OnBrowserProcessExited;

            double dpiScale = Math.Max(1.0, User32Api.GetDpiForSystem() / 96.0);
            int targetW = (int)Math.Round(1440 * dpiScale);
            int targetH = (int)Math.Round(900 * dpiScale);
            if (!_offscreenNoActivate)
            {
                var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
                targetW = Math.Min(targetW, (int)(wa.Width * 0.94));
                targetH = Math.Min(targetH, (int)(wa.Height * 0.94));
            }
            else
            {
                targetW = Math.Clamp(targetW, 1440, 2880);
                targetH = Math.Clamp(targetH, 900, 1840);
            }

            _form = new ConsoleWindowForm(_offscreenNoActivate)
            {
                Text = "核鉴 · CoreSpec 系统资源与进程控制台",
                Width = targetW,
                Height = targetH,
                MinimumSize = new Size((int)Math.Round(960 * Math.Min(1.5, dpiScale)), (int)Math.Round(640 * Math.Min(1.5, dpiScale))),
                StartPosition = _offscreenOrigin.HasValue ? FormStartPosition.Manual : FormStartPosition.CenterScreen,
                BackColor = Color.FromArgb(15, 24, 26)
            };

            try
            {
                var exeIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "");
                if (exeIcon != null) _form.Icon = exeIcon;
            }
            catch
            {
            }

            if (_offscreenOrigin.HasValue)
            {
                _form.Location = _offscreenOrigin.Value;
            }

            _form.FormClosing += OnFormClosing;

            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = Color.FromArgb(15, 24, 26)
            };
            _form.Controls.Add(_webView);

            ShowFormRespectingMode();

            await _webView.EnsureCoreWebView2Async(_env);
            var core = _webView.CoreWebView2;

            _browserPid = core.BrowserProcessId;
            _engine.SetOwnedWebViewBrowserPid(_browserPid);
            _logger.Info("WebView2", $"Initialized browserPid={_browserPid} gpuAccel={settings.HardwareGpuAccel}");

            // Strict security hardening
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;

            core.AddWebResourceRequestedFilter(VirtualOrigin + "/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;
            core.NavigationStarting += OnNavigationStarting;
            core.NewWindowRequested += (_, e) => { e.Handled = true; };
            core.WebMessageReceived += OnWebMessageReceived;
            core.ProcessFailed += (_, e) =>
            {
                _logger.Error("WebView2", $"ProcessFailed kind={e.ProcessFailedKind}");
            };

            _state = L2LifecycleState.Active;
            _engine.SetTier1Active(true);
            _engine.SetHardwareViewActive(_activeView == "hardware");

            core.Navigate(VirtualOrigin + "/index.html");
        }
        catch (Exception ex)
        {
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
            return;

        var settings = _settingsStore.Load();
        if (settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            _ = SuspendToTrayAsync();
        }
        else
        {
            e.Cancel = true;
            _onRequestExit();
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

        if (_assets.TryReadBytes(rel, out byte[] bytes, out string contentType))
        {
            // Fresh non-disposed MemoryStream handed cleanly to WebView2 (avoids ObjectDisposedException on async read)
            var stream = new MemoryStream(bytes, writable: false);
            string headers = $"Content-Type: {contentType}\r\nContent-Security-Policy: {StrictCsp}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store";
            e.Response = _env.CreateWebResourceResponse(stream, 200, "OK", headers);
        }
        else
        {
            var notFound = new MemoryStream(Encoding.UTF8.GetBytes("Not Found"), writable: false);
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

    private async Task HandleCommandAsync(string reqId, string cmd, JsonElement payload)
    {
        try
        {
            switch (cmd)
            {
                case "ui.ready":
                {
                    _uiReadyTcs?.TrySetResult(true);
                    var settings = _settingsStore.Load();
                    var autoStart = _autoStartMgr.GetStatus();
                    var ledger = await Task.Run(() => _processCtrl.GetAliveSuspendedLedger());
                    var snap = _engine.BuildSnapshot(_viewFilter, null);
                    PostReply(reqId, true, "OK", 0, "ready", new
                    {
                        settings,
                        autoStart,
                        suspendedLedger = ledger,
                        topology = _engine.Topology,
                        snapshot = snap
                    });
                    PushPendingFocusIfReady();
                    break;
                }

                case "view.state":
                {
                    if (payload.ValueKind == JsonValueKind.Object)
                    {
                        if (payload.TryGetProperty("activeView", out var av) && av.ValueKind == JsonValueKind.String)
                        {
                            _activeView = av.GetString() ?? "overview";
                            _engine.SetHardwareViewActive(_activeView == "hardware");
                            if (_activeView == "network") _engine.RequestImmediateConnectionRefresh();
                        }
                        if (payload.TryGetProperty("sortBy", out var sb) && sb.ValueKind == JsonValueKind.String)
                            _viewFilter.SortBy = sb.GetString() ?? "cpu";
                        if (payload.TryGetProperty("sortDesc", out var sd) && (sd.ValueKind == JsonValueKind.True || sd.ValueKind == JsonValueKind.False))
                            _viewFilter.SortDesc = sd.GetBoolean();
                        if (payload.TryGetProperty("search", out var sr) && sr.ValueKind == JsonValueKind.String)
                            _viewFilter.Search = sr.GetString() ?? "";
                        if (payload.TryGetProperty("category", out var cat) && cat.ValueKind == JsonValueKind.String)
                            _viewFilter.Category = cat.GetString() ?? "all";
                        if (payload.TryGetProperty("selectedKey", out var sk))
                            _viewFilter.SelectedKey = sk.ValueKind == JsonValueKind.String ? sk.GetString() : null;
                        if (payload.TryGetProperty("clusterFilter", out var cf))
                            _viewFilter.ClusterFilter = cf.ValueKind == JsonValueKind.String ? cf.GetString() : null;
                        if (payload.TryGetProperty("coreFilterIndex", out var cfi))
                            _viewFilter.CoreFilterIndex = cfi.ValueKind == JsonValueKind.Number ? cfi.GetInt32() : null;
                        if (payload.TryGetProperty("replayOffsetSec", out var ro) && ro.ValueKind == JsonValueKind.Number)
                            _replayOffsetSec = Math.Clamp(ro.GetInt32(), 0, 59);
                    }
                    var snap = _engine.BuildSnapshot(_viewFilter, _replayOffsetSec > 0 ? _replayOffsetSec : null);
                    PostReply(reqId, true, "OK", 0, "updated", snap);
                    break;
                }

                case "telemetry.pause":
                {
                    bool paused = payload.TryGetProperty("paused", out var pv) && pv.GetBoolean();
                    _engine.SetPaused(paused);
                    PostReply(reqId, true, "OK", 0, paused ? "已冻结采样" : "已恢复实时采样", new { paused });
                    break;
                }

                case "process.inspect":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    var detail = await Task.Run(() => _engine.InspectProcess(pid, ct));
                    PostReply(reqId, detail != null, detail != null ? "OK" : "NOT_FOUND", 0, detail != null ? "ok" : "未找到进程", detail);
                    break;
                }

                case "process.suspend":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _processCtrl.SuspendProcess(pid, ct, name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "process.resume":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _processCtrl.ResumeProcess(pid, ct, name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "process.resumeAllLedger":
                {
                    var res = await Task.Run(() => _processCtrl.ResumeAllFromLedger());
                    PostControlResult(reqId, res);
                    break;
                }

                case "process.terminate":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _processCtrl.TerminateProcess(pid, ct, name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "process.terminateTree":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _processCtrl.TerminateProcessTree(pid, ct, name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "process.restartExplorer":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    var res = await Task.Run(() => _processCtrl.RestartExplorer(pid, ct));
                    PostControlResult(reqId, res);
                    break;
                }

                case "process.setAffinity":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    ulong mask = GetULong(payload, "mask");
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _processCtrl.SetAffinity(pid, ct, mask, name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "process.setEcoMode":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    bool enable = payload.TryGetProperty("enable", out var ev) && ev.GetBoolean();
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _processCtrl.SetEcoMode(pid, ct, enable, name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "process.setPriority":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string level = GetString(payload, "level");
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _processCtrl.SetPriority(pid, ct, level, name));
                    PostControlResult(reqId, res);
                    break;
                }

                case "process.openLocation":
                {
                    string exePath = GetString(payload, "exePath");
                    var res = await Task.Run(() => _processCtrl.OpenFileLocation(exePath));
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

                case "settings.save":
                {
                    var current = _settingsStore.Load();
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
                    }
                    var saved = _settingsStore.Save(current);
                    _uiSync.Post(_ => _onSettingsChanged(saved), null);
                    PostReply(reqId, true, "OK", 0, "设置已保存", saved);
                    break;
                }

                case "autostart.set":
                {
                    bool enable = payload.TryGetProperty("enable", out var ev) && ev.GetBoolean();
                    var res = await Task.Run(() => _autoStartMgr.SetEnabled(enable));
                    PostControlResult(reqId, res);
                    break;
                }

                case "cache.clear":
                {
                    // Must close WebView2 and wait for BrowserProcessExited before deleting UserDataFolder
                    PostReply(reqId, true, "OK", 0, "正在安全卸载主控台并清理 WebView2 缓存，请稍候从托盘重新打开。");
                    _uiSync.Post(async _ =>
                    {
                        await DisposeWebViewAsync();
                        TryDeleteDirectoryWithRetries(CoreSpecPaths.WebView2UserDataDir);
                        _logger.Info("Cache", "Cleared WebView2 UserDataDir after BrowserProcessExited.");
                    }, null);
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

    private void PushCurrentSnapshotImmediate()
    {
        var snap = _engine.BuildSnapshot(_viewFilter, _replayOffsetSec > 0 ? _replayOffsetSec : null);
        PostJsonToUi(new { type = "telemetry", data = snap });
    }

    private void PushPendingFocusIfReady()
    {
        if (!_pendingFocusPid.HasValue) return;
        uint pid = _pendingFocusPid.Value;
        long ct = _pendingFocusCreateTime;
        _pendingFocusPid = null;
        _pendingFocusCreateTime = 0;
        PostJsonToUi(new { type = "focusProcess", pid, createTime = ct });
    }

    private void PostControlResult(string reqId, ControlActionResult res)
    {
        PostReply(reqId, res.Ok, res.ErrorCode, res.Win32Error, res.Message, res.Data);
    }

    private void PostReply(string reqId, bool ok, string errorCode, int win32Error, string message, object? data = null)
    {
        PostJsonToUi(new { type = "reply", reqId, ok, errorCode, win32Error, message, data });
    }

    private void PostJsonToUi(object payload)
    {
        string json = JsonSerializer.Serialize(payload, JsonOpts);
        _uiSync.Post(_ =>
        {
            try
            {
                if (_webView != null && !_webView.IsDisposed && _webView.CoreWebView2 != null)
                {
                    _webView.CoreWebView2.PostWebMessageAsJson(json);
                }
            }
            catch
            {
            }
        }, null);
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
        _browserExitTcs?.TrySetResult(true);
    }

    private async Task DisposeWebViewLockedAsync()
    {
        CancelIdleTimer();
        if (_state == L2LifecycleState.Unloaded) return;

        _state = L2LifecycleState.Disposing;
        _engine.SetTier1Active(false);
        _engine.SetHardwareViewActive(false);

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
            if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out long s)) return s;
        }
        return 0;
    }

    private static ulong GetULong(JsonElement obj, string prop)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el))
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetUInt64(out ulong v)) return v;
            if (el.ValueKind == JsonValueKind.String && ulong.TryParse(el.GetString(), out ulong s)) return s;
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
