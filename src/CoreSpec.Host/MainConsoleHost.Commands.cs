using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

public sealed partial class MainConsoleHost
{
    internal Func<string?>? PickFolderHookForTest { get; set; }

    // IDs belong to a particular page. An operation can finish after its
    // sender has closed, but cannot enqueue a reply for the next controller.
    private readonly record struct BrowserRequest(string Id, BrowserGeneration Page);

    private async Task HandleCommandAsync(string id, string cmd, JsonElement payload)
    {
        var request = new BrowserRequest(id, _generation);
        try
        {
            if (_offscreenNoActivate && !OffscreenVerification.Allows(cmd, _verificationTarget,
                    GetUInt(payload, "pid"), GetLong(payload, "createTime")))
            {
                PostReply(request, false, "VERIFICATION_DENIED", 0, "离屏验收禁止此操作。");
                return;
            }
            if (cmd.StartsWith("governance.", StringComparison.Ordinal))
            {
                await HandleGovernanceAsync(request, cmd, payload);
                return;
            }
            switch (cmd)
            {
                case "ui.ready":
                    await InitializePageAsync(request);
                    break;

                case "ui.firstPaint":
                    if (request.Page.CanDeliverTo(_generation))
                    {
                        _uiSync.Post(_ => DismissLoadingOverlay(), null);
                    }
                    PostReply(request, true, "OK", 0, "ok");
                    break;

                case "ui.closeDecision":
                {
                    bool accepted = AcceptCloseDecision(request.Page, GetOptionalString(payload, "id"),
                        GetOptionalString(payload, "choice"));
                    PostReply(request, accepted, accepted ? "OK" : "STALE_CLOSE", 0,
                        accepted ? "ok" : "本次关闭请求已失效。");
                    break;
                }

                case "ui.suspending":
                    _suspension?.Acknowledge(GetOptionalString(payload, "id"),
                        GetOptionalBool(payload, "hasEdits"), GetOptionalBool(payload, "hidden"));
                    PostReply(request, true, "OK", 0, "ok");
                    break;

                case "view.state":
                case "process.setQuery":
                case "query.update":
                    await SetViewStateAsync(request, payload);
                    break;

                case "view.setActive":
                    await SetActiveViewAsync(request, payload);
                    break;

                case "history.leaders":
                    await QueryHistoryLeadersAsync(request, payload);
                    break;

                case "history.releaseReviewPin":
                    _engine.ReleaseReviewPin();
                    PostReply(request, true, "OK", 0, "ok");
                    break;

                case "process.ruleTargets":
                    QueryRuleTargets(request);
                    break;

                case "process.search":
                    SearchProcesses(request, payload);
                    break;

                case "process.select":
                    await SelectProcessAsync(request, payload);
                    break;

                case "process.suspendedLedger":
                    await ReadSuspendedLedgerAsync(request);
                    break;

                case "telemetry.pause":
                {
                    bool paused = payload.TryGetProperty("paused", out var pv) && pv.GetBoolean();
                    _engine.SetPaused(paused);
                    _onPauseChanged?.Invoke(paused);
                    PostReply(request, true, "OK", 0, paused ? "已暂停采样" : "已恢复实时采样", new { paused });
                    NotifyGovernanceObservationChanged(force: true);
                    break;
                }

                case "process.inspect":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    if (pid > 4 && ct <= 0)
                    {
                        PostReply(request, false, "INVALID_IDENTITY", 0, "未核实进程启动时间，请刷新后重试。");
                        break;
                    }
                    var detail = await Task.Run(() =>
                    {
                        var d = _engine.InspectProcess(pid, ct);
                        if (d == null || d.ReadReason == "exited") return d;
                        bool allowLegacyGet = d.CanTryLegacyGpuRead &&
                            (!_offscreenNoActivate || _verificationTarget?.Owns(pid, d.CreateTime) == true);
                        var gpuCap = d.ReadReason == "ok" || pid == (uint)Environment.ProcessId
                            ? _processCtrl.InspectGpuPriorityCapability(pid, d.CreateTime, allowLegacyGet)
                            : new GpuPriorityCapability(null, false, d.ReadReason);
                        var wdIo = Governance?.Engine.TryGetActiveWatchdogIo(pid, d.CreateTime);
                        string? iconKey = RegisterIconKey(d.ExePath);
                        return d with
                        {
                            DefaultCpuSetLogicalIndices = ProcessMetadataCache.MapCpuSetIdsToLogicalIndices(d.DefaultCpuSetIds, _engine.Topology),
                            GpuPriority = gpuCap.GpuPriority,
                            GpuPrioritySupported = gpuCap.Supported,
                            GpuPriorityReason = gpuCap.Reason,
                            ReadReason = gpuCap.Reason == "exited" ? "exited" : d.ReadReason,
                            GpuPriorityReadOnly = gpuCap.ReadOnly || d.ReadReason != "ok" || d.IsCritical != false ||
                                d.IsSelfOrOwned != false || d.IsWindowsProtected == true || d.RiskLevel is null or "L3",
                            ActiveWatchdogIo = wdIo,
                            IconKey = iconKey
                        };
                    });
                    PostReply(request, detail != null, detail != null ? "OK" : "NOT_FOUND", 0, detail != null ? "ok" : "未找到进程", detail);
                    break;
                }

                case "process.setGpuPriority":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    int? prio = GetOptionalInt(payload, "priority") ?? GetOptionalInt(payload, "level");
                    if (!prio.HasValue) { PostControlResult(request, ControlActionResult.Fail("INVALID_GPU_PRIORITY", 0, "缺少 GPU 优先级档位。")); break; }
                    bool confirmedRealtime = GetOptionalBool(payload, "confirmedRealtime") ?? false;
                    string displayName = GetString(payload, "name");
                    var log = Governance?.Log ?? _manualLog;
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () =>
                    {
                        var r = _processCtrl.SetGpuPriority(pid, ct, prio.Value, confirmedRealtime, displayName);
                        log.Record("Manual", displayName, pid, "", cmd, r.Ok ? "OK" : r.ErrorCode, r.Message);
                        return r;
                    });
                    PostControlResult(request, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "dialog.pickExecutable":
                {
                    void ReplyPicked(string? p)
                    {
                        bool okExe = !string.IsNullOrWhiteSpace(p) && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p);
                        PostReply(request, true, "OK", 0, okExe ? "ok" : "canceled", new { canceled = !okExe, path = okExe ? Path.GetFullPath(p!) : null });
                    }
                    if (_offscreenNoActivate) { ReplyPicked(null); break; }
                    if (Interlocked.CompareExchange(ref _pickDialogInFlight, 1, 0) != 0)
                    { PostReply(request, false, "DIALOG_BUSY", 0, "文件选择框已打开。", new { canceled = true, path = (string?)null }); break; }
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
                            catch (Exception ex) { PostReply(request, false, "DIALOG_FAILED", 0, ex.Message, new { canceled = true, path = (string?)null }); }
                            finally { Interlocked.Exchange(ref _pickDialogInFlight, 0); }
                        }));
                    }
                    catch { Interlocked.Exchange(ref _pickDialogInFlight, 0); ReplyPicked(null); }
                    break;
                }

                case "dialog.pickFolder":
                {
                    void ReplyFolder(string? p)
                    {
                        bool okDir = false;
                        string? normalized = null;
                        if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
                        {
                            try { normalized = GovernanceStore.FullDirPath(p); okDir = true; }
                            catch { okDir = false; }
                        }
                        PostReply(request, true, "OK", 0, okDir ? "ok" : "canceled", new { canceled = !okDir, path = okDir ? normalized : null });
                    }
                    if (_offscreenNoActivate) { ReplyFolder(null); break; }
                    if (Interlocked.CompareExchange(ref _pickDialogInFlight, 1, 0) != 0)
                    { PostReply(request, false, "DIALOG_BUSY", 0, "文件选择框已打开。", new { canceled = true, path = (string?)null }); break; }
                    var ownerForm = _form;
                    if (PickFolderHookForTest != null && (ownerForm == null || !ownerForm.IsHandleCreated))
                    {
                        try { ReplyFolder(PickFolderHookForTest()); } finally { Interlocked.Exchange(ref _pickDialogInFlight, 0); }
                        break;
                    }
                    if (ownerForm == null || ownerForm.IsDisposed || !ownerForm.IsHandleCreated)
                    { Interlocked.Exchange(ref _pickDialogInFlight, 0); ReplyFolder(null); break; }
                    try
                    {
                        ownerForm.BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                if (ownerForm.IsDisposed || !ownerForm.Visible || _state != L2LifecycleState.Active || !_webViewReady)
                                { ReplyFolder(null); return; }
                                string? picked = PickFolderHookForTest != null ? PickFolderHookForTest() : null;
                                if (PickFolderHookForTest == null)
                                {
                                    using var dlg = new FolderBrowserDialog
                                    {
                                        Description = "选择要匹配的目标目录",
                                        UseDescriptionForTitle = true,
                                        ShowNewFolderButton = false
                                    };
                                    if (dlg.ShowDialog(ownerForm) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
                                        picked = dlg.SelectedPath;
                                }
                                if (!ownerForm.IsDisposed && _state == L2LifecycleState.Active) ReplyFolder(picked);
                            }
                            catch (Exception ex) { PostReply(request, false, "DIALOG_FAILED", 0, ex.Message, new { canceled = true, path = (string?)null }); }
                            finally { Interlocked.Exchange(ref _pickDialogInFlight, 0); }
                        }));
                    }
                    catch { Interlocked.Exchange(ref _pickDialogInFlight, 0); ReplyFolder(null); }
                    break;
                }

                case "process.suspend":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () => _processCtrl.SuspendProcess(pid, ct, name));
                    PostControlResult(request, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.resume":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    string name = GetString(payload, "name");
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () => _processCtrl.ResumeProcess(pid, ct, name));
                    PostControlResult(request, res);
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
                    PostControlResult(request, res);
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
                    PostControlResult(request, res);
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
                    PostControlResult(request, res);
                    PushSnapshotAfterControlIfActive();
                    break;
                }

                case "process.restartExplorer":
                {
                    uint pid = GetUInt(payload, "pid");
                    long ct = GetLong(payload, "createTime");
                    var res = await ExecuteProcessControlAndRefreshAsync(pid, ct, () => _processCtrl.RestartExplorer(pid, ct));
                    PostControlResult(request, res);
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
                    PostControlResult(request, res);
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
                    PostControlResult(request, res);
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
                    PostControlResult(request, res);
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
                    PostControlResult(request, res);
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
                    PostControlResult(request, res);
                    break;
                }

                case "startup.list":
                {
                    var items = await Task.Run(() =>
                    {
                        var list = _startupMgr.ListAll();
                        var enriched = new List<StartupItemEntry>(list.Count);
                        foreach (var item in list)
                        {
                            string? ik = RegisterIconKey(item.ExecutablePath);
                            enriched.Add(ik != null ? item with { IconKey = ik } : item);
                        }
                        return enriched;
                    });
                    PostReply(request, true, "OK", 0, "ok", items);
                    break;
                }

                case "startup.toggle":
                {
                    string scope = GetString(payload, "scope");
                    string name = GetString(payload, "name");
                    bool enable = payload.TryGetProperty("enable", out var ev) && ev.GetBoolean();
                    var res = await Task.Run(() => _startupMgr.SetItemEnabled(scope, name, enable));
                    PostControlResult(request, res);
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
                    PostControlResult(request, res);
                    break;
                }

                case "service.list":
                {
                    var items = await Task.Run(() =>
                    {
                        var list = _serviceMgr.ListAll(_engine.GetLatestRawFrame()?.AllProcesses);
                        var enriched = new List<WindowsServiceEntry>(list.Count);
                        foreach (var svc in list)
                        {
                            string? ik = null;
                            if (!string.IsNullOrWhiteSpace(svc.ImagePath) &&
                                StartupManager.TryExtractExecutablePath(svc.ImagePath, out string? hostExe) &&
                                !string.IsNullOrWhiteSpace(hostExe) &&
                                !string.Equals(Path.GetFileName(hostExe), "svchost.exe", StringComparison.OrdinalIgnoreCase))
                            {
                                ik = RegisterIconKey(hostExe);
                            }
                            enriched.Add(ik != null ? svc with { IconKey = ik } : svc);
                        }
                        return enriched;
                    });
                    PostReply(request, true, "OK", 0, "ok", items);
                    break;
                }

                case "service.start":
                {
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _serviceMgr.StartService(name));
                    PostControlResult(request, res);
                    break;
                }

                case "service.stop":
                {
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _serviceMgr.StopService(name));
                    PostControlResult(request, res);
                    break;
                }

                case "service.restart":
                {
                    string name = GetString(payload, "name");
                    var res = await Task.Run(() => _serviceMgr.RestartService(name));
                    PostControlResult(request, res);
                    break;
                }

                case "app.openLogDir":
                {
                    var res = await Task.Run(OpenLogDirectorySafe);
                    PostControlResult(request, res);
                    break;
                }

                case "workspace.save":
                    SaveWorkspace(request, payload);
                    break;

                case "settings.get":
                {
                    var current = _settingsStore.Load();
                    PostReply(request, true, "OK", 0, "ok", current);
                    break;
                }

                case "settings.save":
                case "settings.set":
                    SaveSettings(request, payload);
                    break;

                case "app.relaunchElevated":
                {
                    CaptureFormGeometry(debouncePersist: false);
                    FlushPendingWorkspaceState();
                    var snapshot = BuildConsoleHandoffSnapshot(payload);
                    var res = await _elevationCoord.RelaunchElevatedAsync(snapshot, _logger);
                    PostControlResult(request, res);
                    break;
                }

                case "autostart.status":
                {
                    var dto = await Task.Run(ReadAutoStartStatus);
                    PostReply(request, true, "OK", 0, "ok", dto);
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

                    var result = await _autoStartMgr.SetModeAsync(mode, repairPath);
                    CompleteAutoStartWrite(request, result);
                    break;
                }

                case "cache.clear":
                {
                    // Must close WebView2 and wait for BrowserProcessExited before deleting UserDataFolder(s)
                    PostReply(request, true, "OK", 0, "将暂时关闭主窗口以释放缓存，您的设置与列配置不受影响。");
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
                    await CheckUpdateAsync(request);
                    break;

                case "update.download":
                    await DownloadUpdateAsync(request);
                    break;

                case "update.cancelDownload":
                    CancelDownload(request, GetLong(payload, "transfer"));
                    break;

                case "update.apply":
                    await ApplyUpdateAsync(request);
                    break;

                case "update.openReleaseUrl":
                    await OpenReleaseAsync(request, payload);
                    break;

                default:
                    PostReply(request, false, "UNKNOWN_COMMAND", 0, $"未知指令：{cmd}");
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Bridge", $"Command {cmd} threw: {ex.Message}");
            PostReply(request, false, "INTERNAL_ERROR", 0, $"执行 {cmd} 时发生异常：{ex.Message}");
        }
    }

    private AutoStartStatusDto ReadAutoStartStatus() => _offscreenNoActivate
        ? OffscreenVerification.AutoStartDisabled
        : _autoStartMgr.GetStatus().ToClientDto();

    private void CompleteAutoStartWrite(BrowserRequest request, ControlActionResult result)
    {
        // The system change outlives its caller; the request id does not.
        // A rejected concurrent writer has no readback to publish.
        var status = (result.Data as AutoStartStatus)?.ToClientDto();
        if (!request.Page.CanDeliverTo(_generation))
        {
            if (status != null) NotifyAutoStartChanged(status);
            return;
        }

        var reply = result with { Data = status };
        if (_state == L2LifecycleState.Suspended || (_state == L2LifecycleState.Active && !_webViewReady))
        {
            request.Page.PendingAutoStartReply = (request.Id, reply);
            if (status != null) request.Page.PendingAutoStart = status;
            return;
        }
        PostControlResult(request, reply);
    }

    private void ResumeAutoStartUpdates()
    {
        var page = _generation;
        if (page.PendingAutoStartReply is { } pending)
        {
            page.PendingAutoStartReply = null;
            PostControlResult(new BrowserRequest(pending.Id, page), pending.Reply);
        }
        // A later tray edit may supersede the original result while hidden.
        if (page.PendingAutoStart is { } latest)
        {
            page.PendingAutoStart = null;
            NotifyAutoStartChanged(latest);
        }
    }

    private void PostControlResult(BrowserRequest request, ControlActionResult res)
    {
        PostReply(request, res.Ok, res.ErrorCode, res.Win32Error, res.Message, res.Data);
    }

    private void PostReply(BrowserRequest request, bool ok, string errorCode, int win32Error, string message, object? data = null)
    {
        PostJsonToUi(new { type = "reply", reqId = request.Id, ok, errorCode, code = errorCode, win32Error, message, data }, request.Page);
    }
}
