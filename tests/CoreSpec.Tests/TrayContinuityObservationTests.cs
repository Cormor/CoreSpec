using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;
using System.Windows.Forms;
using CoreSpec.Control;
using CoreSpec.Host;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Microsoft.Web.WebView2.WinForms;
using Xunit;

namespace CoreSpec.Tests;

// Run alone on an isolated Windows desktop, without elevation. The destination
// must not exist. Only trace.json and the cropped PNGs are evidence; runtime/
// contains the disposable, private WebView profile and isolated host state.
[Collection("WinForms UI")]
public sealed class TrayContinuityObservationTests
{
    private const string Output = "CORESPEC_TRAY_TRACE";

    public sealed class ObservationAttribute : FactAttribute
    {
        public ObservationAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Output)))
                Skip = "Opt-in tray to WebView observation: set " + Output;
        }
    }

    [Observation]
    public async Task ObserveTrayFlyoutAndColdWarmReview()
    {
        using var identity = WindowsIdentity.GetCurrent();
        Assert.False(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
        string dir = Environment.GetEnvironmentVariable(Output)!;
        Assert.True(Path.IsPathFullyQualified(dir) && !Directory.Exists(dir) && !File.Exists(dir));
        Directory.CreateDirectory(dir);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var context = new ApplicationContext();
                using var ui = new WindowsFormsSynchronizationContext();
                SynchronizationContext.SetSynchronizationContext(ui);
                Exception? failure = null;
                ui.Post(async _ =>
                {
                    try { await ObserveAsync(dir); }
                    catch (Exception ex) { failure = ex; }
                    finally { context.ExitThread(); }
                }, null);
                Application.Run(context);
                if (failure != null) done.TrySetException(failure);
                else done.TrySetResult(true);
            }
            catch (Exception ex) { done.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromMinutes(3));
    }

    // Never serialize an entire tick: spikes and follow-ups can identify a process.
    private static object Tick(HistoryTickSummary t) => new
    {
        t.TimestampMs, t.BreakBefore, t.DiskTimestampMs, t.NetTimestampMs,
        t.DiskReadMbSec, t.DiskWriteMbSec, t.NetDownMbps, t.NetUpMbps, t.NetLoopbackMbps,
        t.PriorRateSamples, t.RateSamples,
        t.CpuTimePct, t.PhysicalUsedPct, t.CommitPct, t.DiskTotalMbSec, t.NetPhysicalMbps
    };

    private static async Task ObserveAsync(string dir)
    {
        string runtime = Directory.CreateDirectory(Path.Combine(dir, "runtime")).FullName;
        var settings = new SettingsStore(Path.Combine(runtime, "settings.json"));
        var prefs = new AppSettings
        {
            SampleIntervalMs = 800, TrayFollowUp = false, OverviewHeaderMode = "standard",
            L2IdleDisposeSec = -1, HardwareGpuAccel = false
        };
        settings.Save(prefs);
        using var engine = new SystemTelemetryEngine();
        Assert.False(engine.IsElevated); // ManageEtwLifecycle returns before starting a trace.
        TelemetryPreferences.Apply(engine, prefs);
        var screen = SystemInformation.VirtualScreen;
        var origin = new Point(screen.Right + 320, screen.Top + 120);
        var foreground = User32Api.GetForegroundWindow();
        var clock = Stopwatch.StartNew();
        var phases = new List<object>();
        var frames = new ConcurrentQueue<object>();
        long? focusChangedMs = null;
        void CheckFocus()
        {
            if (User32Api.GetForegroundWindow() != foreground) focusChangedMs ??= clock.ElapsedMilliseconds;
        }
        using var monitor = new System.Windows.Forms.Timer { Interval = 200 };
        monitor.Tick += (_, _) => CheckFocus();
        monitor.Start();
        void Record(string lane, long time, DiskTelemetry disk, NetworkTelemetry net) => frames.Enqueue(new
        {
            elapsedMs = clock.ElapsedMilliseconds, lane, timestampMs = time,
            disk = new { disk.RateTimestampMs, disk.TotalReadMbSec, disk.TotalWriteMbSec },
            network = new { net.RateTimestampMs, net.PhysicalDownMbps, net.PhysicalUpMbps, net.LoopbackDownMbps, net.LoopbackUpMbps }
        });
        engine.FrameCaptured += f => Record("full", f.TimestampMs, f.Disk, f.Network);
        engine.FastFrameCaptured += f => Record("fast", f.TimestampMs, f.Disk, f.Network);
        void Mark(string stage, object? evidence = null)
        {
            CheckFocus();
            var (version, ticks) = engine.ReadFlyoutHistory(-1);
            phases.Add(new
            {
                stage, elapsedMs = clock.ElapsedMilliseconds, engine.IsTier1OrFlyoutActive, version,
                timeline = ticks?.Select(Tick).ToArray(), evidence
            });
        }

        string? error = null;
        try
        {
            engine.Start();
            await Task.Delay(65000); // No L1, host, forced sample or polling of history during cold residency.
            Mark("tray");
            Assert.False(engine.IsTier1OrFlyoutActive);
            var assets = new EmbeddedAssetStore();
            var palette = DesignTokenPaletteLoader.Load(assets, prefs.Palette, prefs.Theme, prefs.A11y);
            using (var flyout = new FlyoutHudForm(palette, false, engine.GetLatestRawFrame, engine.ReadFlyoutHistory))
            {
                engine.SetFlyoutVisible(true);
                void RefreshTiles() => flyout.UpdateTelemetry(engine.GetLatestRawFrame()
                    ?? throw new InvalidOperationException("Missing tray frame"), Array.Empty<ProcessEntry>());
                RefreshTiles();
                flyout.ShowAtOffscreenForVerification(origin);
                await Task.Delay(150);
                RefreshTiles();
                using var image = flyout.CaptureToBitmap();
                var layout = flyout.CurrentLayout;
                int top = (int)Math.Ceiling(layout.TileRow1Y * layout.RenderScale);
                int end = (int)Math.Floor((layout.TileRow2Y + layout.TileH) * layout.RenderScale);
                Assert.True(top >= 0 && end > top && end <= layout.ListHeaderY * layout.RenderScale);
                using var cards = image.Clone(new Rectangle(0, top, image.Width, end - top), image.PixelFormat);
                using var file = File.Open(Path.Combine(dir, "flyout.png"), FileMode.CreateNew);
                cards.Save(file, ImageFormat.Png);
                Mark("flyout");
                flyout.HideHud();
                engine.SetFlyoutVisible(false);
            }

            var logger = new BoundedLogger(Path.Combine(runtime, "logs"));
            var control = new ProcessController(new SuspendedLedgerStore(Path.Combine(runtime, "ledger.json")), logger);
            var host = new MainConsoleHost(engine, control, new StartupManager(), new ServiceManager(),
                new AutoStartManager("CoreSpec_Test_" + Guid.NewGuid().ToString("N")), settings, assets, logger, _ => { }, () => { });
            host.ConfigureOffscreenVerification(origin, Path.Combine(runtime, "webview"));
            engine.FrameCaptured += host.PushLiveFrame;
            engine.FastFrameCaptured += host.PushFastFrame;
            try
            {
                async Task Open(string phase)
                {
                    Mark(phase + "-before");
                    await host.ShowOrActivateAsync();
                    Assert.True(await host.WaitUiReadyAsync(15000));
                    Assert.NotEqual(0u, host.CurrentBrowserPid);
                    host.ResizeForVerification(1440, 900);
                    Assert.Equal("true", await host.EvaluateScriptAsync(
                        "['__installCoreSpecChecks','__coreSpecTest','__corespecVerify','__coreSpecLiveStats'].every(k => !(k in window))"));
                    Mark(phase + "-ready");
                    await Task.Delay(1200);
                    Mark(phase + "-overview", await CaptureOverviewAsync(host, dir, phase));
                    var review = await CaptureReviewAsync(host);
                    Mark(phase + "-review", review);
                    Assert.Equal(60, review.GetProperty("ticks").GetArrayLength());
                    foreach (var path in review.GetProperty("paths").EnumerateArray())
                        Assert.Contains("L", path.GetString());
                    // The engine can publish between the user's click and our DOM
                    // readback. Follow the last committed sample across the next
                    // ordinary UI refresh, without requesting another sample.
                    var last = ReviewTime(review.GetProperty("ticks")[59]);
                    var target = engine.ReadFlyoutHistory(-1).Ticks!.Last().TimestampMs;
                    await Task.Delay(prefs.SampleIntervalMs * 2 + 250);
                    var follow = (await CaptureReviewAsync(host)).GetProperty("ticks");
                    Assert.Equal(60, follow.GetArrayLength());
                    var displayed = follow.EnumerateArray().Select(ReviewTime).ToArray();
                    Assert.Contains(target, displayed);
                    Assert.True(displayed[^1] > last);
                    Mark(phase + "-follow", new { last, target, latest = displayed[^1], seen = true });
                }
                await Open("cold");
                uint browser = host.CurrentBrowserPid;
                host.WindowForm!.Close();
                long deadline = clock.ElapsedMilliseconds + 5000;
                while (host.State != L2LifecycleState.Suspended && clock.ElapsedMilliseconds < deadline)
                    await Task.Delay(25);
                Assert.Equal(L2LifecycleState.Suspended, host.State);
                // Query native suspension only: script evaluation would wake the page.
                void Suspended(string phase)
                {
                    var page = host.SuspendedPage;
                    bool suspended = host.WindowForm!.Controls.OfType<WebView2>().Single().CoreWebView2.IsSuspended;
                    Mark(phase, new { pageHidden = page?.PageHidden, suspendAccepted = page?.SuspendAccepted, suspended });
                    Assert.True(suspended && page?.PageHidden == true && page.SuspendAccepted == true);
                    Assert.False(engine.IsTier1OrFlyoutActive);
                }
                Suspended("suspended");
                await Task.Delay(30000);
                Suspended("retained");
                await Open("warm");
                Assert.Equal(browser, host.CurrentBrowserPid);
                Mark("focus-network", await ObserveNetworkRestore(host, engine));
            }
            finally
            {
                engine.FrameCaptured -= host.PushLiveFrame;
                engine.FastFrameCaptured -= host.PushFastFrame;
                await host.DisposeWebViewAsync();
            }
            CheckFocus();
            Assert.Null(focusChangedMs);
        }
        catch (Exception ex) { error = ex.GetType().Name; throw; }
        finally
        {
            monitor.Stop();
            using var file = File.Open(Path.Combine(dir, "trace.json"), FileMode.CreateNew);
            JsonSerializer.Serialize(file, new
            {
                ok = error == null, error, prefs.SampleIntervalMs, foregroundPresent = foreground != IntPtr.Zero,
                focusChangedMs, phases, frames = frames.ToArray()
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
    }

    // A live, unelevated connection in this test process makes a stale
    // zero, a filtered table and a valid projection observably different.
    // No endpoint, PID, process name or full browser screenshot is recorded.
    private sealed class OwnConnection : IDisposable
    {
        private readonly Socket _client = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        private readonly Socket _server;
        public int Port { get; }

        public OwnConnection()
        {
            using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            listener.Listen(1);
            Port = ((IPEndPoint)listener.LocalEndPoint!).Port;
            try
            {
                _client.Connect(IPAddress.Loopback, Port);
                _server = listener.Accept();
            }
            catch { _client.Dispose(); throw; }
        }

        public void Dispose()
        {
            _client.Dispose();
            _server.Dispose();
        }
    }

    private static async Task<object> ObserveNetworkRestore(MainConsoleHost host, SystemTelemetryEngine engine)
    {
        async Task<int> Until(string condition, string step)
        {
            var timer = Stopwatch.StartNew();
            do
            {
                if (await host.EvaluateScriptAsync(condition) == "true") return (int)timer.ElapsedMilliseconds;
                await Task.Delay(45);
            } while (timer.ElapsedMilliseconds < 7500);
            throw new TimeoutException(step);
        }
        static string HasEndpoint(int port) =>
            $"[...document.querySelectorAll('#dNetConnBody .conn-route span')].some(el => el.textContent === '127.0.0.1:{port}')";
        var owner = Assert.Single(engine.GetLatestRawFrame()!.AllProcesses, row => row.Pid == Environment.ProcessId);
        Assert.True(owner.CreateTime > 0);
        var browser = host.CurrentBrowserPid;
        using var first = new OwnConnection();
        await host.ShowOrActivateAsync(owner.Pid, owner.CreateTime);
        await Until("!!document.getElementById('dtabNet')?.getClientRects().length", "own drawer");
        await host.EvaluateScriptAsync("document.getElementById('dtabNet').click()");
        var enterMs = await Until(HasEndpoint(first.Port), "first connection");
        var initialEpoch = engine.NetworkFocusEpoch;
        Assert.True(initialEpoch > 0);
        Assert.Equal(owner.Pid, engine.NetworkDemandForTest.Pid);

        // Invoke the same host transition used by the window's minimize event,
        // without moving an actual OS window or changing desktop focus.
        host.SetWindowMinimizedForTest(true);
        Assert.Null(engine.NetworkDemandForTest.Pid);
        var resetMs = await Until("document.getElementById('dNetConnBody')?.textContent.includes('正在读取') === true && " +
            "!document.querySelector('#dNetConnBody .conn-route')", "minimize cleared");
        host.SetWindowMinimizedForTest(false);
        var restoredMs = await Until(HasEndpoint(first.Port), "restored connection");
        long restoredEpoch = engine.NetworkFocusEpoch;
        Assert.True(restoredEpoch > initialEpoch);

        host.WindowForm!.Close();
        var clock = Stopwatch.StartNew();
        while (host.State != L2LifecycleState.Suspended && clock.ElapsedMilliseconds < 5000) await Task.Delay(25);
        Assert.Equal(L2LifecycleState.Suspended, host.State);
        Assert.Null(engine.NetworkDemandForTest.Pid);
        Assert.True(host.SuspendedPage?.SuspendAccepted);
        // Leave the old port allocated until the second port has been chosen.
        using var second = new OwnConnection();
        Assert.NotEqual(first.Port, second.Port);
        first.Dispose();
        await Task.Delay(22500);
        Assert.True(host.WindowForm!.Controls.OfType<WebView2>().Single().CoreWebView2.IsSuspended);
        Assert.False(engine.IsTier1OrFlyoutActive);
        bool trimmed = engine.GetLatestRawFrame()?.AllProcesses.Count == 0;
        int hiddenMs = (int)clock.ElapsedMilliseconds;
        await host.ShowOrActivateAsync();
        Assert.Equal(browser, host.CurrentBrowserPid);
        int rejoinMs = await Until(HasEndpoint(second.Port) + " && !" + HasEndpoint(first.Port), "changed connection");
        Assert.Equal(owner.Pid, engine.NetworkDemandForTest.Pid);
        Assert.True(engine.NetworkFocusEpoch > restoredEpoch);
        await host.EvaluateScriptAsync("document.getElementById('btnCloseDrawer').click()");
        while (engine.NetworkDemandForTest.Pid != null && clock.ElapsedMilliseconds - hiddenMs < 12000)
            await Task.Delay(25);
        Assert.Null(engine.NetworkDemandForTest.Pid);
        return new { enterMs, resetMs, restoredMs, hiddenMs, trimmed, rejoinMs,
            minimizedViaHost = true, sameBrowser = true, matchedNewOnly = true, unsubscribed = true };
    }

    private static async Task<JsonElement> CaptureOverviewAsync(MainConsoleHost host, string dir, string phase)
    {
        foreach (string id in new[] { "canvasDiskScope", "canvasNetSpec" })
        {
            string raw = await host.EvaluateScriptAsync($"document.getElementById('{id}').toDataURL('image/png')");
            const string prefix = "data:image/png;base64,";
            string data = JsonSerializer.Deserialize<string>(raw) ?? "";
            Assert.StartsWith(prefix, data, StringComparison.Ordinal);
            using var file = File.Open(Path.Combine(dir, phase + "-" + id + ".png"), FileMode.CreateNew);
            file.Write(Convert.FromBase64String(data[prefix.Length..]));
        }
        return JsonSerializer.Deserialize<JsonElement>(await host.EvaluateScriptAsync(@"({
            hidden:document.hidden, width:innerWidth, height:innerHeight,
            disk:document.getElementById('kpiDiskMini').textContent,
            network:document.getElementById('kpiNetMini').textContent
        })"));
    }

    // WebView2 serializes an integral JavaScript Number with or without ".0".
    private static long ReviewTime(JsonElement point)
    {
        double ms = point.GetProperty("timestampMs").GetDouble();
        Assert.True(ms > 0 && ms == Math.Truncate(ms) && ms < 9_007_199_254_740_992d);
        return (long)ms;
    }

    // Use only the visible review controls. Never export leader columns,
    // application HTML, clipboard contents or the entire WebView image.
    private static async Task<JsonElement> CaptureReviewAsync(MainConsoleHost host) =>
        JsonSerializer.Deserialize<JsonElement>(await host.EvaluateScriptAsync(@"(() => {
            const get = id => document.getElementById(id);
            get('btnReview').click();
            const dialog = get('reviewDialog'), slider = get('reviewCursor');
            const rows = [...dialog.querySelectorAll('.review-track')];
            const ticks = [];
            if (dialog.open && rows.length === 5) {
                for (let i = 0; i <= Number(slider.max); i++) {
                    slider.value = String(i);
                    slider.dispatchEvent(new Event('input'));
                    ticks.push({timestampMs:Number(get('reviewClock').dataset.timestampMs),
                        disk:rows[3].children[2].textContent, physicalNetwork:rows[4].children[2].textContent});
                }
            }
            const paths = rows.slice(3).map(r => r.querySelector('.review-graph path').getAttribute('d'));
            const period = get('reviewPeriod').textContent;
            if (dialog.open) dialog.querySelector('[data-dialog-close]').click();
            return {period, paths, ticks};
        })()"));
}
