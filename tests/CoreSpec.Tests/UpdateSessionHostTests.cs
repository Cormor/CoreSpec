using System.Net;
using System.Reflection;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Host;
using Xunit;

namespace CoreSpec.Tests;

public sealed partial class HostV13ContractTests
{
    private static void SetController(MainConsoleHost host, bool replace = false)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        if (replace) typeof(MainConsoleHost).GetField("_generation", flags)!.SetValue(host, new BrowserGeneration());
        typeof(MainConsoleHost).GetField("_state", flags)!.SetValue(host, L2LifecycleState.Active);
        typeof(MainConsoleHost).GetField("_webViewReady", flags)!.SetValue(host, true);
    }

    private static void HideController(MainConsoleHost host) =>
        typeof(MainConsoleHost).GetMethod("StopBrowserDelivery", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(host, null);

    // Use OfflineRelease's signed payload. The transport has written the first
    // byte and reported progress by the time the second read starts.
    private sealed class SlowPackage : MemoryStream
    {
        private readonly TaskCompletionSource<bool> _proceed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<CancellationToken> Blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SlowPackage(ReleaseUpdateServiceTests.OfflineRelease release)
            : base(System.Text.Encoding.UTF8.GetBytes("signed portable payload"))
        {
            release.Override = url => url.EndsWith("/assets/103", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(this) }
                : null;
        }

        public void Complete() => _proceed.TrySetResult(true);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Position == 0) return base.Read(buffer.Span[..1]);
            Blocked.TrySetResult(cancellationToken);
            await _proceed.Task.WaitAsync(TimeSpan.FromSeconds(12), cancellationToken).ConfigureAwait(false);
            return base.Read(buffer.Span);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    [Fact]
    public async Task OnlyCurrentTransferCanBeCancelled_EvenFromRebuiltPage_AndRetryIsExplicit()
    {
        using var release = new ReleaseUpdateServiceTests.OfflineRelease();
        using var fx = new TempHostFixture();
        var host = fx.Host;
        SetController(host);
        host.ReleaseUpdateServiceOverrideForTest = release.Service();
        await fx.InvokeAsync("update.check");
        var stage = Path.Combine(Path.GetDirectoryName(release.TrustDir)!, "stage");
        JsonElement Latest() => fx.GetEventsByType("update.session").Last();
        async Task Reject(object payload)
        {
            var rejected = await fx.InvokeAsync("update.cancelDownload", payload);
            Assert.Equal("STALE_DOWNLOAD", rejected.GetProperty("errorCode").GetString());
        }

        long previous = 0;
        foreach (bool replacePage in new[] { false, true })
        {
            using var stream = new SlowPackage(release);
            string request = replacePage ? "old-page" : "same-page";
            var download = host.DispatchCommandForTestAsync(request, "update.download", default);
            long transfer;
            string partial, sibling;
            try
            {
                var token = await stream.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(8));
                var start = Latest();
                Assert.Equal("downloading", start.GetProperty("phase").GetString());
                transfer = start.GetProperty("transfer").GetInt64();
                Assert.Equal(start.GetProperty("revision").GetInt64(), transfer);
                Assert.True(transfer > previous);
                partial = Directory.GetFiles(stage, "*.exe", SearchOption.AllDirectories).Single();
                sibling = Path.Combine(Path.GetDirectoryName(partial)!, "other.bak");
                File.WriteAllText(sibling, "keep");
                if (replacePage)
                {
                    HideController(host);
                    await host.DispatchCommandForTestAsync("closed", "update.cancelDownload",
                        JsonSerializer.SerializeToElement(new { transfer }));
                    Assert.False(token.IsCancellationRequested);
                    SetController(host, replace: true);
                    await fx.InvokeAsync("ui.ready");
                    var replay = Latest();
                    Assert.Equal(transfer, replay.GetProperty("transfer").GetInt64());
                    Assert.Equal(1L, replay.GetProperty("received").GetInt64());
                }
                await Reject(new { });
                await Reject(new { transfer = previous });
                Assert.False(token.IsCancellationRequested);
                var cancel = await fx.InvokeAsync("update.cancelDownload", new { transfer });
                Assert.True(cancel.GetProperty("ok").GetBoolean());
                await download.WaitAsync(TimeSpan.FromSeconds(8));
                Assert.True(token.IsCancellationRequested);
            }
            finally
            {
                stream.Complete();
                await download.WaitAsync(TimeSpan.FromSeconds(8));
            }
            var stopping = fx.GetEventsByType("update.session").Last(s => s.GetProperty("phase").GetString() == "cancelling");
            Assert.Equal(transfer, stopping.GetProperty("transfer").GetInt64());
            Assert.Equal(1L, stopping.GetProperty("received").GetInt64());
            var cancelled = Latest();
            Assert.Equal("cancelled", cancelled.GetProperty("phase").GetString());
            Assert.True(cancelled.GetProperty("latest").GetProperty("canDownload").GetBoolean());
            Assert.True(!cancelled.TryGetProperty("error", out var error) || error.ValueKind == JsonValueKind.Null);
            var replies = fx.GetEventsByType("reply").Where(r => r.GetProperty("reqId").GetString() == request);
            if (replacePage) Assert.Empty(replies);
            else Assert.Equal("UPDATE_CANCELLED", Assert.Single(replies).GetProperty("errorCode").GetString());
            Assert.False(File.Exists(partial));
            Assert.Equal("keep", File.ReadAllText(sibling));
            previous = transfer;
        }

        release.Override = _ => null;
        Assert.True((await fx.InvokeAsync("update.download")).GetProperty("ok").GetBoolean());
        await Reject(new { transfer = previous });
        Assert.Equal("staged", Latest().GetProperty("phase").GetString());
        Assert.Equal(3, release.Calls.Count(url => url.EndsWith("/assets/103", StringComparison.Ordinal)));
    }

    // Hold just the first UI continuation after the service task settles.
    // A synchronous exit must not wait for that continuation to run.
    private sealed class PausedUpdateUi : SynchronizationContext
    {
        public readonly TaskCompletionSource<Action> Posted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Post(SendOrPostCallback callback, object? state)
        {
            if (!Posted.TrySetResult(() => callback(state))) base.Post(callback, state);
        }

        public Task Start(MainConsoleHost host)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { return host.DispatchCommandForTestAsync("held", "update.download", default); }
            finally { SetSynchronizationContext(previous); }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownDrainsOnlyTransport_AndLateCancelCannotDiscardCommittedPackage(bool committed)
    {
        using var release = new ReleaseUpdateServiceTests.OfflineRelease();
        using var fx = new TempHostFixture();
        var host = fx.Host;
        SetController(host);
        host.ReleaseUpdateServiceOverrideForTest = release.Service();
        await fx.InvokeAsync("update.check");
        using var stream = new SlowPackage(release);
        var ui = new PausedUpdateUi();
        var download = ui.Start(host);
        var stage = Path.Combine(Path.GetDirectoryName(release.TrustDir)!, "stage");
        try
        {
            var token = await stream.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var transfer = fx.GetEventsByType("update.session").Last().GetProperty("transfer").GetInt64();
            var package = Directory.GetFiles(stage, "*.exe", SearchOption.AllDirectories).Single();
            // Faulting transport callbacks must not escape into the tray exit path.
            using var throwing = committed ? default : token.Register(() => throw new IOException("transport cancellation"));
            if (committed)
            {
                stream.Complete();
                await ui.Posted.Task.WaitAsync(TimeSpan.FromSeconds(8));
                // Service committed, UI hasn't consumed its completion yet.
                var late = await fx.InvokeAsync("update.cancelDownload", new { transfer });
                Assert.Equal("STALE_DOWNLOAD", late.GetProperty("errorCode").GetString());
            }
            await Task.Run(() =>
            {
                host.BeginDownloadShutdown();
                host.FinishDownloadShutdown();
            }).WaitAsync(TimeSpan.FromSeconds(5));
            if (!committed)
            {
                Assert.True(token.IsCancellationRequested);
                // Disk cleanup may outlast the bounded shutdown grace period.
                await ui.Posted.Task.WaitAsync(TimeSpan.FromSeconds(8));
                Assert.Empty(Directory.GetFileSystemEntries(stage));
            }
            else Assert.True(File.Exists(package));
            Assert.False(download.IsCompleted);
            Assert.Equal("UPDATE_EXITING", (await fx.InvokeAsync("update.check")).GetProperty("errorCode").GetString());
        }
        finally
        {
            stream.Complete();
            var resume = await ui.Posted.Task.WaitAsync(TimeSpan.FromSeconds(8));
            resume();
            await download.WaitAsync(TimeSpan.FromSeconds(8));
        }
        if (committed)
            Assert.Equal("staged", fx.GetEventsByType("update.session").Last().GetProperty("phase").GetString());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReleasedPageDoesNotLoseDownloadOrReplayPreviousRequest(bool returnDuringTransfer, bool fail)
    {
        using var release = new ReleaseUpdateServiceTests.OfflineRelease();
        using var fx = new TempHostFixture();
        var host = fx.Host;
        SetController(host);
        host.ReleaseUpdateServiceOverrideForTest = release.Service();
        int launches = 0;
        host.LaunchUpdateApplierForTest = _ =>
        {
            launches++;
            return ControlActionResult.Success("stub");
        };
        await fx.InvokeAsync("ui.ready");
        Assert.Empty(fx.GetEventsByType("update.session"));
        Assert.Empty(release.Calls);
        var check = await fx.InvokeAsync("update.check");
        Assert.True(check.GetProperty("data").GetProperty("canDownload").GetBoolean());
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finish = new ManualResetEventSlim(false);
        release.Override = url =>
        {
            if (!url.EndsWith("/assets/103", StringComparison.Ordinal)) return null;
            started.TrySetResult(true);
            if (!finish.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            return fail ? new HttpResponseMessage(HttpStatusCode.NotFound) : null;
        };

        var transfer = Task.Run(() => host.DispatchCommandForTestAsync("retired", "update.download", default));
        var observer = host.OutboundMessageObserverForTest;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var busy = await fx.InvokeAsync("update.check");
            Assert.Equal("UPDATE_BUSY", busy.GetProperty("errorCode").GetString());
            HideController(host);
            host.OutboundMessageObserverForTest = null;
            if (returnDuringTransfer)
            {
                SetController(host, replace: true);
                host.OutboundMessageObserverForTest = observer;
                await fx.InvokeAsync("ui.ready");
                Assert.Equal("downloading", fx.GetEventsByType("update.session").Last().GetProperty("phase").GetString());
            }
        }
        finally
        {
            finish.Set();
            await transfer.WaitAsync(TimeSpan.FromSeconds(10));
        }

        if (!returnDuringTransfer)
        {
            SetController(host, replace: true);
            host.OutboundMessageObserverForTest = observer;
            await fx.InvokeAsync("ui.ready");
        }
        var sessions = fx.GetEventsByType("update.session");
        var final = sessions.Last();
        Assert.Equal(fail ? "checked" : "staged", final.GetProperty("phase").GetString());
        Assert.Equal(fail, final.GetProperty("latest").GetProperty("canDownload").GetBoolean());
        if (fail) Assert.NotEmpty(final.GetProperty("error").GetString()!);
        if (returnDuringTransfer && !fail)
            Assert.Contains(sessions, s => s.GetProperty("phase").GetString() == "downloading" &&
                s.GetProperty("received").GetInt64() > 0);
        Assert.All(sessions, s =>
        {
            Assert.False(s.TryGetProperty("reqId", out _));
            Assert.DoesNotContain("stagedPath", s.GetRawText());
            Assert.DoesNotContain("api.github.com", s.GetRawText());
        });
        Assert.Empty(fx.GetEventsByType("update.progress"));
        Assert.DoesNotContain(fx.GetEventsByType("reply"), s => s.GetProperty("reqId").GetString() == "retired");
        Assert.Equal(0, launches);
        if (!fail)
        {
            var renewed = await fx.InvokeAsync("update.check");
            Assert.True(renewed.GetProperty("data").GetProperty("canApply").GetBoolean());
            Assert.Equal("staged", fx.GetEventsByType("update.session").Last().GetProperty("phase").GetString());
            Assert.False((await fx.InvokeAsync("update.download")).GetProperty("ok").GetBoolean());
            Assert.Single(release.Calls.Where(url => url.EndsWith("/assets/103", StringComparison.Ordinal)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FinalVerificationFailureRetiresInstallButton(bool removed)
    {
        using var release = new ReleaseUpdateServiceTests.OfflineRelease();
        using var fx = new TempHostFixture();
        var host = fx.Host;
        SetController(host);
        var svc = host.ReleaseUpdateServiceOverrideForTest = release.Service();
        await fx.InvokeAsync("update.check");
        await fx.InvokeAsync("update.download");
        string target = Path.Combine(fx.TempDir, "fake-target.exe");
        File.WriteAllText(target, "original");
        int launches = 0;
        host.LaunchUpdateApplierForTest = _ =>
        {
            launches++;
            return ControlActionResult.Success("stub");
        };
        host.PrepareUpdateForTest = () =>
        {
            var plan = svc.PrepareApplyUpdate(target, path => path == target ? "2.0.0" : "2.1.0");
            if (removed) File.Delete(plan.StagedExePath);
            else File.WriteAllText(plan.StagedExePath, "changed");
            return plan;
        };
        Assert.False((await fx.InvokeAsync("update.apply")).GetProperty("ok").GetBoolean());
        var state = fx.GetEventsByType("update.session").Last();
        Assert.Equal("checked", state.GetProperty("phase").GetString());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("latest").ValueKind);
        Assert.Contains("重新检查", state.GetProperty("error").GetString());
        Assert.Equal(0, launches);
        Assert.Equal("original", File.ReadAllText(target));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ClosingOrExitingDuringPreparationRevokesInstall(bool replace, bool exit)
    {
        using var release = new ReleaseUpdateServiceTests.OfflineRelease();
        using var fx = new TempHostFixture();
        var host = fx.Host;
        SetController(host);
        var svc = host.ReleaseUpdateServiceOverrideForTest = release.Service();
        Assert.True((await fx.InvokeAsync("update.check")).GetProperty("ok").GetBoolean());
        Assert.True((await fx.InvokeAsync("update.download")).GetProperty("ok").GetBoolean());
        string target = Path.Combine(fx.TempDir, "fake-target.exe");
        File.WriteAllText(target, "old file, never launched");
        int launches = 0, prepares = 0;
        host.LaunchUpdateApplierForTest = _ =>
        {
            launches++;
            return ControlActionResult.Success("stub");
        };
        host.PrepareUpdateForTest = () =>
        {
            var plan = svc.PrepareApplyUpdate(target, path => path == target ? "2.0.0" : "2.1.0");
            if (exit) host.BeginDownloadShutdown();
            else if (++prepares == 1)
            {
                HideController(host);
                SetController(host, replace);
            }
            return plan;
        };
        await host.DispatchCommandForTestAsync("before-close", "update.apply", default);
        Assert.Equal(0, launches);
        var paused = fx.GetEventsByType("update.session").Last();
        Assert.Equal("staged", paused.GetProperty("phase").GetString());
        Assert.Contains("尚未安装", paused.GetProperty("error").GetString());
        if (exit)
        {
            Assert.Equal("UPDATE_EXITING", (await fx.InvokeAsync("update.apply")).GetProperty("errorCode").GetString());
            Assert.Equal(0, launches);
            return;
        }
        if (replace) Assert.DoesNotContain(fx.GetEventsByType("reply"), r => r.GetProperty("reqId").GetString() == "before-close");
        await fx.InvokeAsync("ui.ready");
        Assert.Equal(0, launches);
        Assert.True((await fx.InvokeAsync("update.apply")).GetProperty("ok").GetBoolean());
        Assert.Equal(1, launches);
        Assert.Equal("started", fx.GetEventsByType("update.session").Last().GetProperty("phase").GetString());
        Assert.False((await fx.InvokeAsync("update.apply")).GetProperty("ok").GetBoolean());
        Assert.Equal(1, launches);
        Assert.Equal("old file, never launched", File.ReadAllText(target));
    }
}
