using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;

namespace CoreSpec.Host;

public sealed partial class MainConsoleHost
{
    // The browser can be released several times during a single download. Keep
    // only UI facts, never request ids, transfer URLs, paths or an apply intent.
    // Check/download/apply are single-flight. Cancellation may race the last
    // progress callback on an IO thread; publish one immutable snapshot at a time.
    private sealed record UpdateCard(string CurrentVersion, string? LatestVersion,
        bool Available, bool Verified, bool CanDownload, string ReleaseUrl,
        IReadOnlyList<ReleaseNoteEntry> VersionHistory, string? TrustError,
        string? AssetName, long AssetSize);

    private sealed record UpdateSession(long Revision, string Phase, UpdateCard? Latest,
        long Received = 0, long Total = 0, string? Error = null, long Transfer = 0)
    {
        public string Type => "update.session";
    }

    private volatile UpdateSession? _updateSession;
    private long _updateRevision;
    private readonly object _updateGate = new();
    private CancellationTokenSource? _downloadStop;
    private Task? _downloadWork;
    private volatile bool _updateShuttingDown;
    private int _consoleLifetime;

    private static string? UpdateReason(string? message)
    {
        // System errors may contain a local file name or a temporary URL.
        if (string.IsNullOrWhiteSpace(message)) return null;
        return message.Contains('\\') || message.Contains('/') || message.Contains('?') || message.Length > 256
            ? "更新未完成，请重新检查或查看核鉴日志。"
            : message;
    }

    private void PushUpdateSession(BrowserGeneration page)
    {
        if (_updateSession is { } session) PostJsonToUi(session, page);
    }

    private void SetUpdatePhase(string phase, UpdateCard? latest, string? error = null,
        CancellationTokenSource? stop = null)
    {
        lock (_updateGate)
        {
            _downloadStop = stop;
            long revision = ++_updateRevision;
            _updateSession = new UpdateSession(revision, phase, latest, Error: UpdateReason(error),
                Transfer: stop == null ? 0 : revision);
        }
        // Commands live on past the page. Never keep rendering in the tray.
        if (_webViewReady || OutboundMessageObserverForTest != null)
            PushUpdateSession(_generation);
    }

    private void ReportDownloadProgress(BrowserRequest owner, long received, long? total)
    {
        var page = _generation;
        UpdateSession frame;
        lock (_updateGate)
        {
            if (_updateSession is not { Phase: "downloading" } current) return;
            frame = current with { Revision = ++_updateRevision, Received = received, Total = total ?? 0 };
            _updateSession = frame;
        }
        if (!_webViewReady && OutboundMessageObserverForTest == null) return;
        if (page == owner.Page)
            PostJsonToUi(new { type = "update.progress", reqId = owner.Id, frame.Revision, received, total }, owner.Page);
        else
            // The new page has its own snapshot. Do not resend the entire
            // release history (or the former owner's request) for each chunk.
            PostJsonToUi(new { frame.Type, frame.Revision, frame.Phase, received, total }, page);
    }

    private void CancelDownload(BrowserRequest request, long transfer)
    {
        if (transfer <= 0 || !request.Page.CanDeliverTo(_generation) || !_webViewReady ||
            _state != L2LifecycleState.Active || !TryCancelDownload(transfer))
        {
            PushUpdateSession(request.Page);
            PostReply(request, false, "STALE_DOWNLOAD", 0, "本次下载已结束或发生变化。");
            return;
        }
        PostReply(request, true, "OK", 0, "正在取消下载…");
    }

    private bool TryCancelDownload(long? transfer)
    {
        CancellationTokenSource stop;
        lock (_updateGate)
        {
            if (_downloadStop == null || _downloadWork is { IsCompleted: true } ||
                _updateSession is not { Phase: "downloading" } current ||
                transfer.HasValue && current.Transfer != transfer.Value) return false;
            stop = _downloadStop;
            _updateSession = current with { Revision = ++_updateRevision, Phase = "cancelling" };
        }
        if (transfer.HasValue) PushUpdateSession(_generation);

        // Cancellation runs arbitrary transport callbacks synchronously on .NET 6.
        // Neither the STA nor the snapshot lock should be held up by those.
        _ = Task.Run(() =>
        {
            try { stop.Cancel(); }
            catch (ObjectDisposedException) { /* The download already settled. */ }
            catch (AggregateException ex) { _logger.Warn("Update", $"取消下载时传输回调异常：{ex.GetBaseException().Message}"); }
        });
        return true;
    }

    // Only the tray owner calls these, on confirmed exit or handoff. Closing
    // the browser must not affect the transfer. Let existing shutdown work
    // overlap the cleanup, then wait briefly for the service, never its UI await.
    internal void BeginDownloadShutdown()
    {
        _updateShuttingDown = true;
        TryCancelDownload(null);
    }

    internal void FinishDownloadShutdown()
    {
        if (_downloadWork is not { IsCompleted: false } task) return;
        try
        {
            if (!task.Wait(250))
                _logger.Warn("Update", "下载尚未完成清理，继续退出。");
        }
        catch (AggregateException ex) when (ex.InnerException is OperationCanceledException) { }
        catch (AggregateException ex) { _logger.Warn("Update", $"退出时下载已结束：{ex.GetBaseException().Message}"); }
    }

    private bool BeginUpdate(BrowserRequest request)
    {
        if (_updateShuttingDown)
        {
            PostReply(request, false, "UPDATE_EXITING", 0, "核鉴正在退出。");
            return false;
        }
        if (Interlocked.CompareExchange(ref _updateOpInFlight, 1, 0) == 0) return true;
        PushUpdateSession(request.Page);
        PostReply(request, false, "UPDATE_BUSY", 0, "正在执行更新操作，请稍候。");
        return false;
    }

    private async Task CheckUpdateAsync(BrowserRequest request)
    {
        if (!BeginUpdate(request)) return;
        try
        {
            SetUpdatePhase("checking", null);
            var res = await GetOrCreateUpdateService().CheckForUpdatesAsync();
            var card = new UpdateCard(res.CurrentVersion, res.LatestVersion, res.Available, res.Verified,
                res.CanDownload, res.ReleaseUrl, res.VersionHistory, UpdateReason(res.TrustError), res.AssetName, res.AssetSize);
            SetUpdatePhase(res.CanApply ? "staged" : "checked", card);
            _logger.Info("Update", $"Check complete latest={res.LatestVersion ?? "-"} available={res.Available} verified={res.Verified} err={card.TrustError ?? "none"}");
            string message = !res.Verified ? card.TrustError ?? "更新校验未通过"
                : res.CanApply ? $"v{res.LatestVersion} 更新包已重新校验，无需再次下载"
                : res.Available ? $"发现已验证的新版本 v{res.LatestVersion}"
                : res.CurrentVersion == res.LatestVersion ? "当前已是最新版本"
                : $"本机版本较新，公开版为 v{res.LatestVersion}，无需更新";
            PostReply(request, true, "OK", 0, message, res);
        }
        catch (Exception ex)
        {
            string error = ex is OperationCanceledException ? "检查更新超时，请稍后重试。" : $"检查更新失败：{UpdateReason(ex.Message)}";
            _logger.Warn("Update", error);
            SetUpdatePhase("checked", null, error);
            PostReply(request, false, "UPDATE_CHECK_FAILED", 0, error);
        }
        finally
        {
            Interlocked.Exchange(ref _updateOpInFlight, 0);
        }
    }

    private async Task DownloadUpdateAsync(BrowserRequest request)
    {
        if (!BeginUpdate(request)) return;
        using var stop = new CancellationTokenSource();
        var latest = _updateSession?.Latest;
        try
        {
            if (latest is not { Verified: true, CanDownload: true } ||
                _updateSession?.Phase is not ("checked" or "cancelled"))
            {
                PostReply(request, false, "UPDATE_NOT_READY", 0, "请先检查更新。");
                return;
            }
            SetUpdatePhase("downloading", latest, stop: stop);
            var work = GetOrCreateUpdateService().DownloadUpdateAsync(
                (received, total) => ReportDownloadProgress(request, received, total), stop.Token);
            _downloadWork = work;
            var dl = await work;
            // The service may have committed before it observed cancellation.
            _logger.Info("Update", $"Downloaded & verified v{dl.Version} size={dl.Size}");
            SetUpdatePhase("staged", latest with { CanDownload = false });
            PostReply(request, true, "OK", 0, $"v{dl.Version} 更新包下载并校验通过。",
                new { dl.Version, dl.AssetName, dl.Size, dl.Sha256 });
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            SetUpdatePhase("cancelled", latest);
            PostReply(request, false, "UPDATE_CANCELLED", 0, "已取消下载。");
        }
        catch (Exception ex)
        {
            string error = ex is OperationCanceledException ? "下载超时，可重新下载。" : $"下载更新失败：{UpdateReason(ex.Message)}";
            _logger.Warn("Update", error);
            SetUpdatePhase("checked", latest, error);
            PostReply(request, false, "UPDATE_DOWNLOAD_FAILED", 0, error);
        }
        finally
        {
            _downloadWork = null;
            Interlocked.Exchange(ref _updateOpInFlight, 0);
        }
    }

    private static ControlActionResult UpdatePageClosed() =>
        ControlActionResult.Fail("UPDATE_PAGE_CLOSED", 0, "主控台已关闭，尚未安装。请重新选择「安装并重启」。");

    private async Task ApplyUpdateAsync(BrowserRequest request)
    {
        if (!BeginUpdate(request)) return;
        var latest = _updateSession?.Latest;
        try
        {
            int lifetime = Volatile.Read(ref _consoleLifetime);
            bool IsRequestActive() => !_updateShuttingDown && request.Page.CanDeliverTo(_generation) && _webViewReady &&
                _state == L2LifecycleState.Active && lifetime == Volatile.Read(ref _consoleLifetime);
            if (_updateSession?.Phase != "staged" || latest is not { Verified: true, Available: true })
            {
                PostReply(request, false, "UPDATE_NOT_READY", 0, "请先检查并下载更新。");
                return;
            }
            if (!IsRequestActive())
            {
                PostControlResult(request, UpdatePageClosed());
                return;
            }
            SetUpdatePhase("applying", latest);
            var svc = GetOrCreateUpdateService();
            ApplyUpdatePlan plan = await Task.Run(() => PrepareUpdateForTest?.Invoke() ?? svc.PrepareApplyUpdate(Environment.ProcessPath));
            ControlActionResult launchRes;
            if (!IsRequestActive()) launchRes = UpdatePageClosed();
            else
            {
                CaptureFormGeometry(debouncePersist: false);
                FlushPendingWorkspaceState();
                launchRes = await Task.Run(() => LaunchUpdateApplierSafe(plan, IsRequestActive));
            }
            if (!launchRes.Ok)
            {
                SetUpdatePhase("staged", latest, launchRes.Message);
                PostControlResult(request, launchRes);
                return;
            }
            _logger.Info("Update", $"Updater launched for v{plan.TargetVersion}; requesting clean exit.");
            SetUpdatePhase("started", latest);
            PostReply(request, true, "OK", 0, $"正在应用 v{plan.TargetVersion} 更新并重启...", new { applying = true, version = plan.TargetVersion });
            _uiSync.Post(_ => _onRequestExit(), null);
        }
        catch (UnauthorizedAccessException uex)
        {
            _logger.Warn("Update", $"Apply blocked (permission): {uex.Message}");
            SetUpdatePhase("staged", latest, "没有写入权限，请检查核鉴所在目录的权限。");
            PostReply(request, false, "UPDATE_WRITE_DENIED", 5, uex.Message);
        }
        catch (Exception ex)
        {
            _logger.Warn("Update", $"Apply failed: {ex.Message}");
            string error = $"安装未开始：{UpdateReason(ex.Message)}";
            bool missing = ex is InvalidDataException or FileNotFoundException or DirectoryNotFoundException;
            SetUpdatePhase(missing ? "checked" : "staged", missing ? null : latest,
                missing ? "更新文件已变化或不存在，请重新检查更新。" : error);
            PostReply(request, false, "UPDATE_APPLY_FAILED", 0, error);
        }
        finally
        {
            Interlocked.Exchange(ref _updateOpInFlight, 0);
        }
    }

    private async Task OpenReleaseAsync(BrowserRequest request, JsonElement payload)
    {
        string rawUrl = GetString(payload, "url");
        var res = await Task.Run(() => OpenReleaseUrlSafe(rawUrl));
        PostControlResult(request, res);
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
            if (!validUrl.Any(c => char.IsWhiteSpace(c) || c == '"' || char.IsControl(c)))
            {
                string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (File.Exists(explorerExe))
                {
                    var si = new STARTUPINFOW { cb = (uint)Marshal.SizeOf<STARTUPINFOW>() };
                    var cmdLine = new StringBuilder($"\"{explorerExe}\" \"{validUrl}\"");
                    if (Kernel32Api.CreateProcessW(
                            explorerExe,
                            cmdLine,
                            IntPtr.Zero,
                            IntPtr.Zero,
                            false,
                            NativeConstants.CREATE_SUSPENDED,
                            IntPtr.Zero,
                            Path.GetDirectoryName(explorerExe),
                            ref si,
                            out var pi))
                    {
                        bool resumed = false;
                        try
                        {
                            ProcessController.ResetProcessAffinityToSystemMask(pi.hProcess);
                            if (Kernel32Api.ResumeThread(pi.hThread) != uint.MaxValue)
                            {
                                resumed = true;
                            }
                            else
                            {
                                Kernel32Api.TerminateProcess(pi.hProcess, 1);
                            }
                        }
                        finally
                        {
                            if (pi.hThread != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hThread);
                            if (pi.hProcess != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hProcess);
                        }
                        if (resumed)
                            return ControlActionResult.Success("已在浏览器中打开官方发布页面。", new { url = validUrl });
                    }
                }
            }
            Process.Start(new ProcessStartInfo(validUrl) { UseShellExecute = true });
            return ControlActionResult.Success("已在浏览器中打开官方发布页面。", new { url = validUrl });
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("OPEN_RELEASE_URL_FAILED", 0, $"打开浏览器失败：{ex.Message}");
        }
    }

    private ControlActionResult LaunchUpdateApplierSafe(ApplyUpdatePlan plan, Func<bool> isRequestActive)
    {
        // Failures here invalidate the file just like the first verification;
        // only an actual launch failure should leave a retryable package.
        using var verified = ReleaseUpdateService.OpenVerifiedUpdater(plan);
        try
        {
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
            psi.ArgumentList.Add($"--target-sha256={plan.TargetSha256}");
            psi.ArgumentList.Add("--relaunch");

            // The last digest can take time. Closing and reopening the same
            // controller before this commit point invalidates the click too.
            if (!isRequestActive()) return UpdatePageClosed();
            if (LaunchUpdateApplierForTest != null) return LaunchUpdateApplierForTest(plan);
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
}
