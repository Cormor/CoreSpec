using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

internal static class ProcessSearchProjection
{
    internal const int MaxNameLength = 255;
    private const int EntryLimit = 12;
    private const int InstanceLimit = 512;

    private sealed record SearchGroupHit(
        string Name,
        int Count,
        double? CpuPct,
        double PrivateWsMb,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconKey = null);

    private sealed record SearchInstanceHit(
        string Name,
        uint Pid,
        string CreateTime,
        double? CpuPct,
        double PrivateWsMb,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IconKey = null);

    internal static object[] Search(IReadOnlyList<ProcessEntry> rows, string query, bool exactName, Func<string?, string?>? resolveIconKey = null)
    {
        var eligible = rows.Where(row => row.Pid > 0 && row.CreateTime > 0);
        if (exactName)
        {
            var instances = eligible.Where(row => string.Equals(row.Name, query, StringComparison.OrdinalIgnoreCase));
            return ByLoad(instances).Take(InstanceLimit).Select(r => Instance(r, resolveIconKey)).ToArray();
        }

        var hits = new List<object>(EntryLimit);
        uint.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out uint exactPid);
        if (exactPid != 0 && eligible.FirstOrDefault(row => row.Pid == exactPid) is { } direct)
            hits.Add(Instance(direct, resolveIconKey));

        var groups = eligible.Where(row => row.Pid != exactPid && row.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .GroupBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key.Equals(query, StringComparison.OrdinalIgnoreCase) ? 0 :
                group.Key.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Take(EntryLimit - hits.Count);
        foreach (var group in groups)
        {
            int count = group.Count();
            if (count == 1) hits.Add(Instance(group.First(), resolveIconKey));
            else if (group.Key.Length > MaxNameLength) hits.Add(Instance(ByLoad(group).First(), resolveIconKey));
            else
            {
                // A missing interval makes the CPU total unknown, not the memory snapshot.
                double? cpuPct = 0;
                double privateWsMb = 0;
                string? groupIconKey = null;
                foreach (var row in group)
                {
                    cpuPct += CpuReading(row);
                    privateWsMb += row.PrivateWsMb;
                    if (groupIconKey == null)
                        groupIconKey = row.IconKey ?? (resolveIconKey != null && row.ExePath.Length > 0 ? resolveIconKey(row.ExePath) : null);
                }
                hits.Add(new SearchGroupHit(group.Key, count, cpuPct, privateWsMb, groupIconKey));
            }
        }
        return hits.ToArray();
    }

    private static double? CpuReading(ProcessEntry row) => row.RatesPending ? null : row.CpuPct;

    private static IOrderedEnumerable<ProcessEntry> ByLoad(IEnumerable<ProcessEntry> rows) =>
        rows.OrderByDescending(CpuReading).ThenByDescending(row => row.PrivateWsMb).ThenBy(row => row.Pid);

    private static object Instance(ProcessEntry row, Func<string?, string?>? resolveIconKey) =>
        new SearchInstanceHit(
            row.Name,
            row.Pid,
            row.CreateTime.ToString(CultureInfo.InvariantCulture),
            CpuReading(row),
            row.PrivateWsMb,
            row.IconKey ?? (resolveIconKey != null && row.ExePath.Length > 0 ? resolveIconKey(row.ExePath) : null));
}

public sealed partial class MainConsoleHost
{
    private async Task InitializePageAsync(BrowserRequest request)
    {
        var generation = request.Page;
        var settings = _settingsStore.Load();
        ApplyResolvedSettings(settings);
        var initCols = BuildVisibleProcessCols(settings.TablePrefs.TryGetValue("process", out var readyProcPref) ? readyProcPref : null);
        lock (_filterLock)
        {
            _filterRevision++;
            _visibleProcessCols = initCols;
        }
        Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
        string elevationCap = TokenPrivilegeHelper.GetElevationCapabilityString();
        var handoffSnap = _pendingHandoffSnapshot;
        _pendingHandoffSnapshot = null;
        bool autoElevateDeclined = _autoElevateDeclined;
        _autoElevateDeclined = false;

        var filterSnap = CloneFilterSnapshot(clearResetFlag: false);
        long hwEpoch = ApplyLiveViewDemand(filterSnap.ActiveView);
        var (ledger, snap, rawAllProcs) = await Task.Run(() =>
        {
            var (rawProcs, scanTicks) = GetFreshLedgerSnapshot();
            var l = _processCtrl.GetAliveSuspendedLedger(rawProcs, scanTicks);
            var s = EnrichSnapshotIcons(_engine.BuildSnapshot(filterSnap, 0, l.Count), rawProcs);
            return (l, s, rawProcs);
        });

        if (!generation.CanDeliverTo(_generation)) return;
        object? sessionRestore = null;
        // A cold tray click is a new request, not also an instruction
        // to restore the same drawer from the previous session.
        if (!_pendingFocusPid.HasValue && _pendingReviewTimestampMs == 0 &&
            _sessionSelectedPid > 0 && _sessionSelectedCreateTime > 0)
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

        // A tray edit may have completed during the first snapshot.
        // Supply its value in the first reply instead of rewinding
        // the page after a notification delivered during startup.
        settings = generation.InitialSettingsUpdate ?? settings;
        generation.InitialSettingsUpdate = null;
        var autoStartDto = generation.PendingAutoStart ?? ReadAutoStartStatus();
        generation.PendingAutoStart = null;
        generation.GovernanceDirty = false;
        string effectiveTheme = SystemThemeHelper.ResolveEffectiveTheme(settings);
        _reportedSessionOnly = _settingsStore.IsSessionOnly;
        PostReply(request, true, "OK", 0, "ready", new
        {
            appVersion = AppVersion,
            browserHardwareAccel = _browserHardwareAccel,
            settingsSessionOnly = _reportedSessionOnly,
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
            selfSessionId = _engine.SelfSessionId,
            perProcessNetStatus = _engine.PerProcessNetStatus,
            perProcessNetError = _engine.PerProcessNetError,
            effectiveTheme,
            initialView = filterSnap.ActiveView,
            initialSortBy = filterSnap.SortBy,
            initialSortDesc = filterSnap.SortDesc,
            topology = _engine.Topology,
            readyIconKeys = _iconCache.GetReadyKeysSnapshot(),
            snapshot = snap
        });
        PushUpdateSession(generation);
        _uiReadyTcs?.TrySetResult(true);
        PushPendingFocusIfReady();
        if (hwEpoch != 0) PrimeHardwareSensorsAndPushAsync(hwEpoch);
        NotifyGovernanceObservationChanged(force: true);
    }

    private Task<TelemetrySnapshot> BuildViewSnapshotAsync(TelemetryViewFilterSnapshot filter,
        int offset, long timestamp) => Task.Run(() =>
    {
        var (rawProcs, scanTicks) = GetFreshLedgerSnapshot();
        int suspended = _processCtrl.GetAliveSuspendedLedger(rawProcs, scanTicks).Count;
        var snap = _engine.BuildSnapshot(filter, offset, suspended, timestamp);
        return offset == 0 && timestamp == 0 ? EnrichSnapshotIcons(snap, rawProcs) : snap;
    });

    private async Task SetViewStateAsync(BrowserRequest request, JsonElement payload)
    {
        string prevActiveView;
        string nextActiveView;
        int prevReplayOffset;
        long prevReplayTimestampMs;
        int nextReplayOffset;
        long replayTimestampMs;
        bool explicitExitReplay = false;
        bool revealedSlimCol = false;
        bool revealedRuleBadge = false;
        uint? syncSelPid = null;
        long? syncSelCt = null;
        bool shouldSyncSelectedProcess = false;

        var generation = request.Page;
        long revision;
        lock (_filterLock)
        {
            revision = ++_filterRevision;
            prevActiveView = _activeView;
            prevReplayOffset = _replayOffsetSec;
            prevReplayTimestampMs = _replayTimestampMs;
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
                    if (!string.Equals(prevActiveView, _activeView, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(_activeView, "overview", StringComparison.OrdinalIgnoreCase))
                    {
                        _viewFilter.LocateKey = null;
                    }
                }
                if (payload.TryGetProperty("sortBy", out var sb) && sb.ValueKind == JsonValueKind.String)
                    _viewFilter.SortBy = ElevatedHandoffArgs.NormalizeSortBy(sb.GetString());
                if (payload.TryGetProperty("sortDesc", out var sd) && (sd.ValueKind == JsonValueKind.True || sd.ValueKind == JsonValueKind.False))
                    _viewFilter.SortDesc = sd.GetBoolean();
                if (payload.TryGetProperty("search", out var sr) && sr.ValueKind == JsonValueKind.String)
                    _viewFilter.Search = sr.GetString() ?? "";
                if (payload.TryGetProperty("category", out var cat) && cat.ValueKind == JsonValueKind.String)
                    _viewFilter.Category = cat.GetString() ?? "all";
                if (payload.TryGetProperty("locateKey", out var lk))
                {
                    string? rawLk = lk.ValueKind == JsonValueKind.String ? lk.GetString()?.Trim() : null;
                    _viewFilter.LocateKey = rawLk is { Length: > 0 and <= 48 } &&
                        TryParseProcessKey(rawLk, out uint lkPid, out long lkCt) && lkPid > 0 && lkCt > 0
                        ? $"{lkPid}:{lkCt}"
                        : null;
                }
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
                bool hasReplayOffset = payload.TryGetProperty("replayOffsetSec", out var ro) && ro.ValueKind == JsonValueKind.Number;
                bool hasReplayTs = payload.TryGetProperty("replayTimestampMs", out _);
                if (hasReplayOffset || hasReplayTs)
                {
                    int nextRo = hasReplayOffset ? Math.Clamp(ro.GetInt32(), 0, 59) : _replayOffsetSec;
                    long reqTs = hasReplayTs ? GetLong(payload, "replayTimestampMs") : 0;
                    if (hasReplayOffset && !hasReplayTs && nextRo == 0)
                        reqTs = 0;
                    _replayOffsetSec = nextRo;
                    long nextTs = (_replayOffsetSec > 0 || reqTs > 0) ? reqTs : 0;
                    Volatile.Write(ref _replayTimestampMs, nextTs);
                    if (_replayOffsetSec == 0 && nextTs == 0)
                        explicitExitReplay = true;
                }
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
                    revealedRuleBadge = !_visibleProcessCols.Contains("ruleBadge") && nextCols.Contains("ruleBadge");
                    _visibleProcessCols = nextCols;
                }
                if (payload.TryGetProperty("pinnedKeys", out var pk) && pk.ValueKind == JsonValueKind.Array)
                {
                    _viewFilter.PinnedKeys.Clear();
                    // The rendered set includes transient rows beyond the top ranks.
                    // Preserve the full lock; the stabilizer only projects known keys.
                    foreach (var item in pk.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String)
                        {
                            string? key = item.GetString();
                            if (key is { Length: > 0 and <= 31 } && TryParseProcessKey(key, out _, out _))
                                _viewFilter.PinnedKeys.Add(key);
                        }
                    }
                }
                if (payload.TryGetProperty("resetStabilizer", out var rs) && (rs.ValueKind == JsonValueKind.True || rs.ValueKind == JsonValueKind.False))
                    _viewFilter.ResetStabilizer = rs.GetBoolean();
            }
            nextActiveView = _activeView;
            nextReplayOffset = _replayOffsetSec;
            replayTimestampMs = _replayTimestampMs;
        }

        if (explicitExitReplay)
        {
            _engine.ClearReplayPin();
        }

        bool nextInReplay = nextReplayOffset > 0 || replayTimestampMs > 0;
        bool replayChanged = prevReplayOffset != nextReplayOffset || prevReplayTimestampMs != replayTimestampMs;
        if (shouldSyncSelectedProcess)
        {
            _engine.SetSelectedProcess(nextInReplay ? null : syncSelPid, nextInReplay ? null : syncSelCt);
        }

        if (!string.Equals(prevActiveView, nextActiveView, StringComparison.OrdinalIgnoreCase) ||
            replayChanged ||
            revealedSlimCol)
        {
            Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
        }

        long hwEpoch = ApplyLiveViewDemand(nextActiveView);
        ApplyOptionalNetworkFocus(payload);

        var filterSnap = CloneFilterSnapshot(clearResetFlag: true);
        var snap = await BuildViewSnapshotAsync(filterSnap, nextReplayOffset, replayTimestampMs);
        PostReply(request, true, "OK", 0, "updated", snap);
        if (hwEpoch != 0) PrimeHardwareSensorsAndPushAsync(hwEpoch);
        if (revealedSlimCol && !nextInReplay)
        {
            PushSnapshotObjectIfActive(snap, filterSnap.ActiveView, generation, revision);
        }
        if (IsGovernanceViewVisibleEvenIfNotLive)
            NotifyGovernanceObservationChanged(force: revealedSlimCol || revealedRuleBadge || shouldSyncSelectedProcess || !string.Equals(prevActiveView, nextActiveView, StringComparison.OrdinalIgnoreCase) || replayChanged);
        else
            ResetGovernanceObservationCache();
    }

    private async Task SetActiveViewAsync(BrowserRequest request, JsonElement payload)
    {
        string? rawView = GetOptionalString(payload, "view") ?? GetOptionalString(payload, "activeView");
        string nextActiveView;
        int nextReplayOffset;
        long replayTimestampMs;
        lock (_filterLock)
        {
            ++_filterRevision;
            _activeView = ElevatedHandoffArgs.NormalizeView(rawView, _activeView);
            _viewFilter.ActiveView = _activeView;
            if (!string.Equals(_activeView, "overview", StringComparison.OrdinalIgnoreCase))
                _viewFilter.LocateKey = null;
            nextActiveView = _activeView;
            nextReplayOffset = _replayOffsetSec;
            replayTimestampMs = _replayTimestampMs;
        }

        Interlocked.Exchange(ref _lastPushedTimelineVersion, -1);
        long hwEpoch = ApplyLiveViewDemand(nextActiveView);
        ApplyOptionalNetworkFocus(payload);
        var filterSnap = CloneFilterSnapshot(clearResetFlag: true);
        var snap = await BuildViewSnapshotAsync(filterSnap, nextReplayOffset, replayTimestampMs);
        PostReply(request, true, "OK", 0, "updated", snap);
        if (hwEpoch != 0) PrimeHardwareSensorsAndPushAsync(hwEpoch);
        if (IsGovernanceViewVisibleEvenIfNotLive)
            NotifyGovernanceObservationChanged(force: true);
        else
            ResetGovernanceObservationCache();
    }

    private async Task QueryHistoryLeadersAsync(BrowserRequest request, JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("timestamps", out var ticks) ||
            ticks.ValueKind != JsonValueKind.Array || ticks.GetArrayLength() is < 1 or > 60)
        {
            PostReply(request, false, "INVALID_ARGUMENT", 0, "请选择 1 至 60 个历史刻度。");
            return;
        }
        var timestamps = new long[ticks.GetArrayLength()];
        int index = 0;
        foreach (var tick in ticks.EnumerateArray())
        {
            if (tick.ValueKind != JsonValueKind.Number || !tick.TryGetInt64(out long ms) ||
                ms is <= 0 or > 9_007_199_254_740_991)
            {
                PostReply(request, false, "INVALID_ARGUMENT", 0, "历史刻度必须是有效的毫秒时间戳。");
                return;
            }
            timestamps[index++] = ms;
        }
        var generation = request.Page;
        var leaders = await Task.Run(() => _engine.ReadHistoryLeaders(timestamps));
        if (generation.CanDeliverTo(_generation)) PostReply(request, true, "OK", 0, "ok", leaders);
    }

    private void QueryRuleTargets(BrowserRequest request)
    {
        // Candidate matching must include every instance, not the visible
        // rows of a sorted/filtered overview or an unrelated page.
        var rows = _engine.GetLatestRawFrame()?.AllProcesses;
        if (rows == null || rows.Count == 0 || IsReplayActive)
        {
            PostReply(request, false, "NO_SAMPLE", 0, "暂无可用的实时进程采样", null);
            return;
        }
        var targets = rows.Select(row => new
        {
            row.Pid, createTime = row.CreateTime.ToString(CultureInfo.InvariantCulture),
            row.Name, row.ExePath, row.IsSelfOrOwned, row.IsCritical, row.RiskLevel
        }).ToArray();
        PostReply(request, true, "OK", 0, "ok", targets);
    }

    private void SearchProcesses(BrowserRequest request, JsonElement payload)
    {
        // Search only the last immutable capture, not the capped, filtered table.
        bool exactName = GetOptionalBool(payload, "exactName") == true;
        var query = GetOptionalString(payload, "query");
        if (!exactName) query = query?.Trim();
        int limit = exactName ? ProcessSearchProjection.MaxNameLength : 128;
        if (string.IsNullOrWhiteSpace(query) || query.Length > limit)
        {
            PostReply(request, false, "INVALID_QUERY", 0, $"请输入 1 至 {limit} 个字符", null);
            return;
        }
        var rows = _engine.GetLatestRawFrame()?.AllProcesses;
        if (rows == null || rows.Count == 0 || IsReplayActive)
        {
            PostReply(request, false, "NO_SAMPLE", 0, "暂无可检索的实时进程采样", null);
            return;
        }
        var hits = ProcessSearchProjection.Search(rows, query, exactName, RegisterIconKey);
        PostReply(request, true, "OK", 0, "ok", hits);
    }

    private async Task SelectProcessAsync(BrowserRequest request, JsonElement payload)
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
                _filterRevision++;
                _viewFilter.SelectedKey = effKey;
                if (hasIncludeHist)
                    _viewFilter.IncludeCpuHist = ichEl.GetBoolean();
                if (!string.IsNullOrWhiteSpace(drawerTab))
                    _sessionDrawerTab = drawerTab.Trim();
            }
            UpdateSessionRestoreKey(effKey);
            bool inReplay = IsReplayActive;
            _engine.SetSelectedProcess(!inReplay ? pid : null, !inReplay && ct > 0 ? ct : null);
            ApplyOptionalNetworkFocus(payload);

            var filterSnap = CloneFilterSnapshot(clearResetFlag: false);
            int offset;
            long replayTimestampMs;
            lock (_filterLock) { offset = _replayOffsetSec; replayTimestampMs = _replayTimestampMs; }
            var snap = await BuildViewSnapshotAsync(filterSnap, offset, replayTimestampMs);
            PostReply(request, true, "OK", 0, "selected", snap);
            if (IsGovernanceViewVisibleEvenIfNotLive)
                NotifyGovernanceObservationChanged(force: true);
        }
        else
        {
            lock (_filterLock)
            {
                _filterRevision++;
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
            {
                _generation.RequestedNetworkFocus = null;
                _engine.SetNetworkFocus(null, 0);
            }
            PostReply(request, true, "OK", 0, "cleared", new { selectedKey = (string?)null });
            if (!IsGovernanceViewVisibleEvenIfNotLive)
                ResetGovernanceObservationCache();
        }
    }

    private async Task ReadSuspendedLedgerAsync(BrowserRequest request)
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
            reqId = request.Id,
            ok = true,
            errorCode = "OK",
            code = "OK",
            win32Error = 0,
            message = "ok",
            data = items,
            items
        }, request.Page);
    }

    private void SubscribeNetworkFocus((uint Pid, long Created)? requested)
    {
        var generation = _generation;
        _engine.SetNetworkFocus(requested?.Pid, requested?.Created ?? 0, subscriptionId =>
            DispatchToUi(() =>
            {
                if (generation.CanDeliverTo(_generation) && LiveViewVisible && !_engine.IsPaused &&
                    generation.RequestedNetworkFocus == requested)
                    PushCurrentSnapshotImmediate(subscriptionId);
            }));
    }

    private void ApplyOptionalNetworkFocus(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("networkFocus", out var nf)) return;
        var pid = nf.ValueKind == JsonValueKind.Object ? GetUInt(nf, "pid") : 0;
        var created = nf.ValueKind == JsonValueKind.Object ? GetLong(nf, "createTime") : 0;
        _generation.RequestedNetworkFocus = pid > 0 && created > 0 ? (pid, created) : null;
        if (LiveViewVisible && _generation.RequestedNetworkFocus is { } requested)
            SubscribeNetworkFocus(requested);
        else
            _engine.SetNetworkFocus(null, 0);
    }

    private void RestoreNetworkDemand()
    {
        if (!LiveViewVisible) return;
        var focus = _generation.RequestedNetworkFocus;
        bool portSearch;
        lock (_filterLock)
        {
            if (_pendingFocusPid.HasValue || _pendingReviewTimestampMs != 0 || _sessionDrawerTab != "net" ||
                focus?.Pid != _sessionSelectedPid || focus?.Created != _sessionSelectedCreateTime)
                focus = null;
            portSearch = WantsPortSearch(_activeView, _viewFilter.Search);
        }
        SubscribeNetworkFocus(focus);
        _engine.SetPortSearchActive(portSearch);
    }

    private static bool WantsPortSearch(string view, string? search) =>
        view == "overview" && search?.TrimStart().StartsWith(':') == true;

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
        if (TryParseProcessKey(selectedKey, out uint pid, out long ct) && ct > 0)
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

    private static bool TryParseProcessKey(string? key, out uint pid, out long ct)
    {
        pid = 0;
        ct = 0;
        if (string.IsNullOrWhiteSpace(key)) return false;

        var trimmed = key.AsSpan().Trim();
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
}
