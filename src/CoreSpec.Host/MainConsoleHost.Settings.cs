using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

public sealed partial class MainConsoleHost
{
    private void SaveWorkspace(BrowserRequest request, JsonElement payload)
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
            if (FlushPendingWorkspaceStateAndReturn() is { } result)
                ReplyToSettingsWrite(request, result, workspace: true);
            else
                PostReply(request, true, "OK", 0, "工作区没有待保存的更改", _settingsStore.Load().Workspace);
        }
        else
        {
            ScheduleWorkspaceDebounceSave();
            PostReply(request, true, "OK", 0, "工作区状态已缓存", new { queued = true });
        }
    }

    private void SaveSettings(BrowserRequest request, JsonElement payload)
    {
        var result = _settingsStore.UpdateWithResult(current =>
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
                if (payload.TryGetProperty("preferEfficiencyCores", out var pec) && (pec.ValueKind == JsonValueKind.True || pec.ValueKind == JsonValueKind.False))
                    current.PreferEfficiencyCores = pec.GetBoolean();
                if (payload.TryGetProperty("minimizeToTrayOnClose", out var mt) && (mt.ValueKind == JsonValueKind.True || mt.ValueKind == JsonValueKind.False))
                    current.MinimizeToTrayOnClose = mt.GetBoolean();
                if (payload.TryGetProperty("netTraceMode", out var ntm) && ntm.ValueKind == JsonValueKind.String)
                    current.NetTraceMode = ntm.GetString() ?? current.NetTraceMode;
                if (payload.TryGetProperty("trayFollowUp", out var followUp) && followUp.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    current.TrayFollowUp = followUp.GetBoolean();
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
        var saved = result.Settings;
        ApplyResolvedSettings(saved);
        if (result.Status == SettingsWriteStatus.Rejected)
        {
            ReplyToSettingsWrite(request, result, workspace: false);
            return;
        }
        bool revealedSlimCol = false;
        bool revealedRuleBadge = false;
        if (saved.TablePrefs.TryGetValue("process", out var savedProcPref) &&
            savedProcPref.Columns.Count > 0)
        {
            bool sparkVisible = savedProcPref.Columns.Any(c =>
                string.Equals(c.Id, "spark", StringComparison.OrdinalIgnoreCase) && c.Visible);
            var nextCols = BuildVisibleProcessCols(savedProcPref);
            lock (_filterLock)
            {
                if (_viewFilter.IncludeCpuHist != sparkVisible || !_visibleProcessCols.SetEquals(nextCols))
                    _filterRevision++;
                _viewFilter.IncludeCpuHist = sparkVisible;
                revealedSlimCol = IsAnySlimmedColumnRevealed(_visibleProcessCols, nextCols);
                revealedRuleBadge = !_visibleProcessCols.Contains("ruleBadge") && nextCols.Contains("ruleBadge");
                _visibleProcessCols = nextCols;
            }
        }
        ReplyToSettingsWrite(request, result, workspace: false);
        if (revealedSlimCol)
        {
            Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
            PushCurrentSnapshotImmediate();
        }
        if ((revealedSlimCol || revealedRuleBadge) && IsGovernanceViewVisibleEvenIfNotLive)
            NotifyGovernanceObservationChanged(force: true);
    }

    private sealed class PendingWorkspacePatch
    {
        public bool HasWindowRect; public int? WindowX; public int? WindowY; public int? WindowWidth; public int? WindowHeight;
        public bool HasWindowState; public string? WindowState;
        public bool HasActiveView; public string? ActiveView;
        public string? GovernanceSubTab;
        public bool HasHardwareSubTab; public string? HardwareSubTab;
        public bool HasDiskViewMode; public string? DiskViewMode;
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
            if (src.HasDiskViewMode) { HasDiskViewMode = true; DiskViewMode = src.DiskViewMode; }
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
        if (obj.TryGetProperty("diskViewMode", out var dvm) && dvm.ValueKind == JsonValueKind.String)
        {
            string val = (dvm.GetString() ?? "").Trim().ToLowerInvariant();
            p.HasDiskViewMode = true;
            p.DiskViewMode = val == "logical" ? "logical" : "physical";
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
        if (src.HasDiskViewMode && src.DiskViewMode != null) target.DiskViewMode = src.DiskViewMode;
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

        if (rect == _lastValidNormalBounds && isMax == _lastWindowMaximized) return;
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

    // WebView commands, resume and the WinForms debounce timer all run on
    // the STA. Don't queue a stale callback behind a later repair or edit.
    private void ApplyResolvedSettings(AppSettings settings)
    {
        if (_uiReadyTcs is { Task.IsCompleted: false }) _generation.InitialSettingsUpdate = settings;
        TelemetryPreferences.Apply(_engine, settings);
        _onSettingsChanged(settings);
    }

    private void ReplyToSettingsWrite(BrowserRequest request, SettingsWriteResult result, bool workspace)
    {
        object value = workspace ? result.Settings.Workspace : result.Settings;
        if (result.Status == SettingsWriteStatus.Rejected)
            PostReply(request, false, "SETTINGS_WRITE_FAILED", 0, "写入设置失败，已保留原配置。", value);
        else if (result.Status == SettingsWriteStatus.SessionOnly)
            PostReply(request, true, "SESSION_ONLY", 0, "原配置暂不可写，设置仅本次有效。", value);
        else
            PostReply(request, true, "OK", 0, workspace ? "工作区状态已保存" : "设置已保存", value);

        // A repaired file can bring back preferences other than the edited key.
        // Send them after the reply; the renderer keeps its current workspace.
        if (_reportedSessionOnly != _settingsStore.IsSessionOnly)
            NotifyExternalSettingsChanged(result.Settings, _engine.IsPaused);
    }

    public void FlushPendingWorkspaceState()
    {
        if (FlushPendingWorkspaceStateAndReturn() is { } result && !_forceClosing &&
            _reportedSessionOnly != _settingsStore.IsSessionOnly)
            NotifyExternalSettingsChanged(result.Settings, _engine.IsPaused);
    }

    private SettingsWriteResult? FlushPendingWorkspaceStateAndReturn()
    {
        PendingWorkspacePatch? patch;
        lock (_workspaceLock)
        {
            patch = _pendingWorkspacePatch;
            _pendingWorkspacePatch = null;
        }

        if (patch == null) return null;

        var result = _settingsStore.UpdateWithResult(s => ApplyWorkspacePatch(s.Workspace, patch));
        if (!_forceClosing)
        {
            ApplyResolvedSettings(result.Settings);
        }
        return result;
    }
}
