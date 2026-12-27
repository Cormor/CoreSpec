using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreSpec.Control;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

public sealed partial class MainConsoleHost
{
    private readonly object _obsLock = new();
    private ulong? _lastObservationDigest;
    private long _obsSampleSeq;
    private long _lastPushedObsConfigRev = -1;
    private long _lastPushedObsSeq;
    private int _obsThrottleScheduled;
    private long _lastObsPushTickMs;
    private long _lastObsBuildTickMs;
    private const int ObsThrottleMs = 1000;

    private object GovernanceState(GovernanceSession g)
    {
        IReadOnlyList<PowerPlanInfo> plans;
        try { plans = g.Power.ListPowerPlans(); }
        catch (Exception ex)
        {
            _logger.Warn("Governance", ex.Message);
            plans = Array.Empty<PowerPlanInfo>();
        }
        int backupCount;
        try { backupCount = g.GetBackupCount(); }
        catch { backupCount = 0; }
        return new
        {
            config = g.Config,
            summary = g.Engine.GetSummary() with { ActionLogCount = g.Log.Count },
            activeRestraints = g.Engine.GetActiveRestraints(),
            powerPlans = plans,
            actionLog = g.Log.Query(),
            loadIssues = g.LoadIssues,
            readOnlyReason = g.ReadOnlyReason,
            backupCount
        };
    }

    internal void PushGovernanceState()
    {
        if (!AcceptsSettingsEvents)
        {
            _generation.GovernanceDirty = true;
            return;
        }
        if (Governance is { } g)
            PostJsonToUi(new { type = "governance.changed", data = GovernanceState(g) });
    }

    internal void ResetGovernanceObservationCache()
    {
        lock (_obsLock) _lastObservationDigest = null;
    }

    internal void NotifyGovernanceObservationSampled()
    {
        if (!IsGovernanceObservationActive || Governance == null) return;
        long now = Environment.TickCount64;
        long elapsed = now - Volatile.Read(ref _lastObsBuildTickMs);
        if (elapsed >= ObsThrottleMs)
        {
            _ = Task.Run(() => PushGovernanceObservationFromFrame(null, force: false));
            return;
        }
        if (Interlocked.CompareExchange(ref _obsThrottleScheduled, 1, 0) != 0) return;
        int delay = (int)Math.Clamp(ObsThrottleMs - elapsed, 50, ObsThrottleMs);
        _ = Task.Delay(delay).ContinueWith(_ =>
        {
            Interlocked.Exchange(ref _obsThrottleScheduled, 0);
            if (IsGovernanceObservationActive)
                PushGovernanceObservationFromFrame(null, force: false);
        }, TaskScheduler.Default);
    }

    internal void NotifyGovernanceObservationChanged(bool force)
    {
        if (Governance == null || !AcceptsSettingsEvents || !IsGovernanceViewVisibleEvenIfNotLive) return;
        if (OutboundMessageObserverForTest != null)
        {
            PushGovernanceObservationFromFrame(null, force);
            return;
        }
        _ = Task.Run(() => PushGovernanceObservationFromFrame(null, force));
    }

    private void PushGovernanceObservationFromFrame(FullCapturedFrame? explicitFrame, bool force)
    {
        if (!AcceptsSettingsEvents || !IsGovernanceViewVisibleEvenIfNotLive) return;
        if (Governance is not { } g) return;
        try
        {
            if (!force)
            {
                long tick = Environment.TickCount64;
                if (tick - Volatile.Read(ref _lastObsBuildTickMs) < ObsThrottleMs)
                    return;
            }
            Volatile.Write(ref _lastObsBuildTickMs, Environment.TickCount64);
            var obs = BuildCurrentObservation(g, explicitFrame);
            ulong digest = ProcessGovernanceEngine.ComputeObservationDigest(obs);
            lock (_obsLock)
            {
                // R09-A: Strictly drop out-of-order frames inside _obsLock so a slower worker thread
                // can never overwrite _lastObservationDigest or deliver a stale snapshot after a newer one.
                if (obs.ConfigRevision < _lastPushedObsConfigRev ||
                    (obs.ConfigRevision == _lastPushedObsConfigRev && obs.SampleSeq <= _lastPushedObsSeq))
                    return;

                if (!force && _lastObservationDigest.HasValue && _lastObservationDigest.Value == digest)
                {
                    _lastPushedObsConfigRev = obs.ConfigRevision;
                    _lastPushedObsSeq = obs.SampleSeq;
                    return;
                }

                _lastPushedObsConfigRev = obs.ConfigRevision;
                _lastPushedObsSeq = obs.SampleSeq;
                _lastObservationDigest = digest;
                Volatile.Write(ref _lastObsPushTickMs, Environment.TickCount64);
                string activeViewSnap;
                lock (_filterLock) activeViewSnap = _activeView;
                var payloadObs = SlimObservationForView(obs, activeViewSnap);
                PostJsonToUi(new { type = "governance.observationChanged", data = payloadObs });
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Governance", $"Observation push failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Strips per-rule matched instance lists outside the governance view so Overview does not
    /// serialize/parse hundreds of duplicate rule entries on the .NET LOH and V8 heap every second.
    /// Counts, statuses, warnings, shadow sources, summary counts, and ByProcess remain intact.
    /// </summary>
    internal static GovernanceObservationSnapshot SlimObservationForView(
        GovernanceObservationSnapshot obs,
        string activeView)
    {
        if (string.Equals(activeView, "governance", StringComparison.OrdinalIgnoreCase) ||
            obs.ByRule.Count == 0)
        {
            return obs;
        }

        Dictionary<string, RuleObservation>? slimRules = null;
        foreach (var kv in obs.ByRule)
        {
            var r = kv.Value;
            if (r.Instances.Length == 0) continue;
            slimRules ??= new Dictionary<string, RuleObservation>(obs.ByRule, StringComparer.OrdinalIgnoreCase);
            slimRules[kv.Key] = r with
            {
                Instances = Array.Empty<MatchedInstanceItem>(),
                TruncatedCount = r.TotalMatchedCount
            };
        }
        return slimRules == null ? obs : obs with { ByRule = slimRules };
    }

    internal void TryPublishObservationForTest(GovernanceObservationSnapshot obs, bool force = false)
    {
        ulong digest = ProcessGovernanceEngine.ComputeObservationDigest(obs);
        lock (_obsLock)
        {
            if (obs.ConfigRevision < _lastPushedObsConfigRev ||
                (obs.ConfigRevision == _lastPushedObsConfigRev && obs.SampleSeq <= _lastPushedObsSeq))
                return;
            if (!force && _lastObservationDigest.HasValue && _lastObservationDigest.Value == digest)
            {
                _lastPushedObsConfigRev = obs.ConfigRevision;
                _lastPushedObsSeq = obs.SampleSeq;
                return;
            }
            _lastPushedObsConfigRev = obs.ConfigRevision;
            _lastPushedObsSeq = obs.SampleSeq;
            _lastObservationDigest = digest;
            Volatile.Write(ref _lastObsPushTickMs, Environment.TickCount64);
            PostJsonToUi(new { type = "governance.observationChanged", data = obs });
        }
    }

    private GovernanceObservationSnapshot BuildCurrentObservation(GovernanceSession g, FullCapturedFrame? explicitFrame = null)
    {
        long seq = Interlocked.Increment(ref _obsSampleSeq);
        if (IsReplayActive)
            return g.Engine.BuildObservationSnapshot(null, seq, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), false, "REPLAY");
        if (_engine.IsPaused)
            return g.Engine.BuildObservationSnapshot(null, seq, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), false, "PAUSED");

        var frame = explicitFrame ?? _engine.GetLatestRawFrame();
        if (frame == null || frame.AllProcesses.Count == 0)
            return g.Engine.BuildObservationSnapshot(null, seq, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), false, "NO_SAMPLE");

        bool includeAll;
        string? onlyKey;
        lock (_filterLock)
        {
            includeAll = string.Equals(_activeView, "overview", StringComparison.OrdinalIgnoreCase) &&
                _visibleProcessCols.Contains("ruleBadge");
            onlyKey = _viewFilter.SelectedKey;
        }
        var obs = g.Engine.BuildObservationSnapshot(frame.AllProcesses, seq, frame.TimestampMs, true, "", includeAll, onlyKey);
        if (obs.ByRule.Count == 0) return obs;

        Dictionary<string, RuleObservation>? enrichedRules = null;
        foreach (var kv in obs.ByRule)
        {
            var r = kv.Value;
            if (r.Instances.Length == 0) continue;
            MatchedInstanceItem[]? patched = null;
            for (int i = 0; i < r.Instances.Length; i++)
            {
                var inst = r.Instances[i];
                if (inst.IconKey != null || string.IsNullOrEmpty(inst.ExePath)) continue;
                string? ik = RegisterIconKey(inst.ExePath);
                if (ik != null)
                {
                    patched ??= (MatchedInstanceItem[])r.Instances.Clone();
                    patched[i] = inst with { IconKey = ik };
                }
            }
            if (patched != null)
            {
                enrichedRules ??= new Dictionary<string, RuleObservation>(obs.ByRule, StringComparer.OrdinalIgnoreCase);
                enrichedRules[kv.Key] = r with { Instances = patched };
            }
        }
        return enrichedRules == null ? obs : obs with { ByRule = enrichedRules };
    }

    /// <summary>按前端给出的完整 id 序列重排规则；必须与当前规则集合恰好一致，否则视为规则已变化。</summary>
    private static List<T> ReorderRules<T>(List<T> current, JsonElement payload) where T : GovernanceRule
    {
        if (!payload.TryGetProperty("ids", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("缺少规则顺序。");
        var ids = arr.EnumerateArray().Select(e => e.GetString()?.Trim() ?? "").ToList();
        if (ids.Count != current.Count || ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Count)
            throw new ArgumentException("规则已变化，请刷新后重新排序。");
        var byId = current.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<T>(ids.Count);
        foreach (var id in ids)
        {
            if (!byId.TryGetValue(id, out var rule)) throw new ArgumentException("规则已变化，请刷新后重新排序。");
            result.Add(rule);
        }
        return result;
    }

    internal static List<T> EditRules<T>(List<T> current, JsonElement payload, string key, bool delete)
        where T : GovernanceRule =>
        EditRules(current, payload, key, delete, out _);

    internal static List<T> EditRules<T>(List<T> current, JsonElement payload, string key, bool delete, out string affectedRuleId)
        where T : GovernanceRule
    {
        affectedRuleId = "";
        var list = new List<T>(current);
        if (delete)
        {
            string id = GetString(payload, "id").Trim();
            affectedRuleId = id;
            if (list.RemoveAll(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) != 1)
                throw new ArgumentException("未找到唯一匹配的规则。");
        }
        else
        {
            if (payload.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("规则载荷必须是 JSON 对象。");
            var body = payload.TryGetProperty(key, out var nested) || payload.TryGetProperty("rule", out nested)
                ? nested : payload;
            var rule = body.Deserialize<T>(JsonOpts) ?? throw new ArgumentException("缺少规则。");
            affectedRuleId = rule.Id;
            int index = list.FindIndex(r => string.Equals(r.Id, rule.Id, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                string? insertBeforeId = typeof(T) == typeof(ProcessRule)
                    ? GetOptionalString(payload, "insertBeforeRuleId")?.Trim()
                    : null;
                if (!string.IsNullOrEmpty(insertBeforeId))
                {
                    int beforeIdx = list.FindIndex(r => string.Equals(r.Id, insertBeforeId, StringComparison.OrdinalIgnoreCase));
                    if (beforeIdx >= 0)
                    {
                        list.Insert(beforeIdx, rule);
                        return list;
                    }
                }

                // Insert new non-catch-all permanent rules ahead of trailing catch-all rules (*, *.*, **, .*).
                if (typeof(T) == typeof(ProcessRule) && !GovernanceRuleMatcher.IsCatchAllRule(rule))
                {
                    int insertAt = list.Count;
                    while (insertAt > 0 && GovernanceRuleMatcher.IsCatchAllRule(list[insertAt - 1])) insertAt--;
                    list.Insert(insertAt, rule);
                }
                else list.Add(rule);
            }
            else
            {
                // Preserve unknown extension fields from the existing rule when not explicitly overwritten.
                var prevExt = list[index].ExtensionData;
                if (prevExt is { Count: > 0 })
                {
                    var mergedExt = new Dictionary<string, JsonElement>(prevExt);
                    if (rule.ExtensionData != null)
                        foreach (var kv in rule.ExtensionData) mergedExt[kv.Key] = kv.Value;
                    rule = rule with { ExtensionData = mergedExt };
                }
                list[index] = rule;
            }
        }
        return list;
    }

    // Called under the governance write gate. A new Section() for missing
    // members would undo a tray toggle made after the user began editing.
    private static T MergeEngineFields<T>(T current, JsonElement patch) where T : class
    {
        var next = JsonSerializer.SerializeToNode(current, JsonOpts)!.AsObject();
        bool any = false;
        foreach (var field in patch.EnumerateObject())
        {
            if (!next.ContainsKey(field.Name)) continue;
            next[field.Name] = JsonNode.Parse(field.Value.GetRawText());
            any = true;
        }
        if (!any) throw new ArgumentException("未指定有效的引擎设置。");
        return next.Deserialize<T>(JsonOpts) ?? throw new ArgumentException("无法读取引擎设置。");
    }

    internal static GovernanceConfig MergeGovernanceConfig(GovernanceConfig current, JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) throw new ArgumentException("配置载荷必须是 JSON 对象。");
        var body = payload.TryGetProperty("config", out var nested) ? nested : payload;
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            throw new ArgumentException("配置载荷不能为空。");
        if (payload.TryGetProperty("config", out _) && GetOptionalBool(body, "masterEnabled") != null &&
            (body.TryGetProperty("version", out _) || body.TryGetProperty("rules", out _) || body.TryGetProperty("proBalance", out _)))
        {
            var full = body.Deserialize<GovernanceConfig>(JsonOpts) ?? throw new ArgumentException("缺少配置。");
            // Preserve top-level unknown extension fields if caller omitted them.
            if (current.ExtensionData is { Count: > 0 })
            {
                var mergedExt = new Dictionary<string, JsonElement>(current.ExtensionData);
                if (full.ExtensionData != null)
                    foreach (var kv in full.ExtensionData) mergedExt[kv.Key] = kv.Value;
                full = full with { ExtensionData = mergedExt };
            }
            return full;
        }

        var next = current with { };
        bool touched = false;
        if (GetOptionalBool(body, "masterEnabled") is bool m) { next = next with { MasterEnabled = m }; touched = true; }
        if (GetOptionalBool(body, "recalibrateAffinity") is bool rc) { next = next with { RecalibrateAffinity = rc }; touched = true; }
        if (body.TryGetProperty("proBalance", out var pb) && pb.ValueKind == JsonValueKind.Object)
        {
            next = next with { ProBalance = MergeEngineFields(current.ProBalance, pb) };
            touched = true;
        }
        if (body.TryGetProperty("smartTrim", out var st) && st.ValueKind == JsonValueKind.Object)
        {
            next = next with { SmartTrim = MergeEngineFields(current.SmartTrim, st) };
            touched = true;
        }
        if (body.TryGetProperty("performanceMode", out var pm) && pm.ValueKind == JsonValueKind.Object)
        {
            next = next with { PerformanceMode = MergeEngineFields(current.PerformanceMode, pm) };
            touched = true;
        }
        if (body.TryGetProperty("rules", out var rl) && rl.ValueKind == JsonValueKind.Array) { next = next with { Rules = rl.Deserialize<List<ProcessRule>>(JsonOpts) ?? next.Rules }; touched = true; }
        if (body.TryGetProperty("cpuLimiterRules", out var cl) && cl.ValueKind == JsonValueKind.Array) { next = next with { CpuLimiterRules = cl.Deserialize<List<CpuLimiterRule>>(JsonOpts) ?? next.CpuLimiterRules }; touched = true; }
        if (body.TryGetProperty("watchdogRules", out var wl) && wl.ValueKind == JsonValueKind.Array) { next = next with { WatchdogRules = wl.Deserialize<List<WatchdogRule>>(JsonOpts) ?? next.WatchdogRules }; touched = true; }
        return touched ? next : throw new ArgumentException("未包含有效的治理配置项。");
    }

    private TestPatternResponse ExecuteTestPattern(JsonElement payload)
    {
        var sw = Stopwatch.StartNew();
        const double budgetMs = 100.0;

        string rawMode = GetString(payload, "matchMode");
        string rawPattern = GetString(payload, "pattern");
        bool forGpu = GetOptionalBool(payload, "forGpu") ?? false;
        bool includeLive = GetOptionalBool(payload, "includeLive") ?? true;

        var samplePaths = new List<string>();
        if (payload.ValueKind == JsonValueKind.Object &&
            payload.TryGetProperty("samplePaths", out var sp) &&
            sp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in sp.EnumerateArray())
            {
                if (samplePaths.Count >= 20) break;
                if (item.ValueKind != JsonValueKind.String) continue;
                string line = item.GetString() ?? "";
                if (line.Length > 512) line = line[..512];
                if (!string.IsNullOrWhiteSpace(line)) samplePaths.Add(line.Trim());
            }
        }

        if (!GovernanceRuleMatcher.ValidatePattern(
            rawMode, rawPattern,
            out string normMode, out string normPat,
            out string? err, out var warnings, out string? normHint, out var compiledRegex))
        {
            return new TestPatternResponse(
                Valid: false, Error: err ?? "匹配条件无效。", Warnings: warnings,
                NormalizedPatternHint: normHint, ElapsedMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                TimedOut: false, LiveUnavailableReason: "", LiveTotalMatched: 0,
                LiveMatches: Array.Empty<TestPatternLiveMatch>(),
                SampleResults: Array.Empty<TestPatternSampleResult>());
        }

        var conditions = new List<(string Mode, string Pattern, System.Text.RegularExpressions.Regex? Regex)>
        {
            (normMode, normPat, compiledRegex)
        };
        var allWarnings = new List<string>(warnings);

        if (payload.ValueKind == JsonValueKind.Object &&
            payload.TryGetProperty("extraMatches", out var emEl) &&
            emEl.ValueKind == JsonValueKind.Array)
        {
            int emCount = 0;
            foreach (var item in emEl.EnumerateArray())
            {
                if (++emCount > GovernanceRuleMatcher.MaxExtraMatches)
                {
                    return new TestPatternResponse(
                        Valid: false,
                        Error: $"单条规则最多支持 {GovernanceRuleMatcher.MaxExtraMatches} 个附加匹配条件（合计 {GovernanceRuleMatcher.MaxExtraMatches + 1} 条）。",
                        Warnings: allWarnings.ToArray(),
                        NormalizedPatternHint: normHint, ElapsedMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                        TimedOut: false, LiveUnavailableReason: "", LiveTotalMatched: 0,
                        LiveMatches: Array.Empty<TestPatternLiveMatch>(),
                        SampleResults: Array.Empty<TestPatternSampleResult>());
                }
                if (item.ValueKind != JsonValueKind.Object)
                {
                    return new TestPatternResponse(
                        Valid: false, Error: "附加匹配条件必须是对象。",
                        Warnings: allWarnings.ToArray(),
                        NormalizedPatternHint: normHint, ElapsedMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                        TimedOut: false, LiveUnavailableReason: "", LiveTotalMatched: 0,
                        LiveMatches: Array.Empty<TestPatternLiveMatch>(),
                        SampleResults: Array.Empty<TestPatternSampleResult>());
                }
                string exMode = GetOptionalString(item, "matchMode") ?? "name";
                string exPattern = GetOptionalString(item, "pattern") ?? "";
                if (!GovernanceRuleMatcher.ValidatePattern(
                    exMode, exPattern,
                    out string exNormMode, out string exNormPat,
                    out string? exErr, out var exWarnings, out _, out var exRegex))
                {
                    allWarnings.AddRange(exWarnings);
                    return new TestPatternResponse(
                        Valid: false, Error: exErr ?? "附加匹配条件无效。",
                        Warnings: allWarnings.ToArray(),
                        NormalizedPatternHint: normHint, ElapsedMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                        TimedOut: false, LiveUnavailableReason: "", LiveTotalMatched: 0,
                        LiveMatches: Array.Empty<TestPatternLiveMatch>(),
                        SampleResults: Array.Empty<TestPatternSampleResult>());
                }
                allWarnings.AddRange(exWarnings);
                conditions.Add((exNormMode, exNormPat, exRegex));
            }
        }
        warnings = allWarnings.ToArray();

        bool MatchAnyCondition(string procName, string rawExe, string normExe, out int[]? span, out bool anyTo)
        {
            span = null;
            anyTo = false;
            for (int ci = 0; ci < conditions.Count; ci++)
            {
                var c = conditions[ci];
                if (GovernanceRuleMatcher.MatchDirect(c.Mode, c.Pattern, c.Regex, procName, rawExe, normExe, out var s, out bool cTo))
                {
                    span = s;
                    return true;
                }
                if (cTo) anyTo = true;
            }
            return false;
        }

        bool timedOut = false;
        string liveReason = "";
        int liveTotal = 0;
        var liveGroups = new List<TestPatternLiveMatch>();

        if (includeLive)
        {
            if (IsReplayActive) liveReason = "REPLAY";
            else if (_engine.IsPaused) liveReason = "PAUSED";
            else
            {
                var frame = _engine.GetLatestRawFrame();
                if (frame == null || frame.AllProcesses.Count == 0)
                    liveReason = "NO_SAMPLE";
                else
                {
                    var grouped = new Dictionary<(string Name, string NormPath), (string RawPath, List<uint> Pids, List<string> CreateTimes, int[]? Span, string Status, string Reason)>();
                    foreach (var p in frame.AllProcesses)
                    {
                        if (sw.Elapsed.TotalMilliseconds > budgetMs) { timedOut = true; break; }
                        string rawExe = p.ExePath ?? "";
                        string normExe = GovernanceRuleMatcher.NormalizePathForMatch(rawExe);
                        bool matched = MatchAnyCondition(p.Name, rawExe, normExe, out var span, out bool to);
                        if (to) { timedOut = true; continue; }
                        if (!matched) continue;

                        liveTotal++;
                        var gKey = (p.Name.ToLowerInvariant(), normExe.ToLowerInvariant());
                        if (!grouped.TryGetValue(gKey, out var entry))
                        {
                            string st;
                            string reason;
                            if (p.IsSelfOrOwned || p.Pid == (uint)Environment.ProcessId)
                            {
                                st = "protected";
                                reason = ProcessGovernanceEngine.ScopeReason(ProcessGovernanceEngine.ScopeSelf);
                            }
                            else if (p.IsCritical)
                            {
                                st = "protected";
                                reason = ProcessGovernanceEngine.ScopeReason(ProcessGovernanceEngine.ScopeCritical);
                            }
                            else if (p.RiskLevel == "L3" || ProcessGovernanceEngine.Protected(p.Pid, p.Name))
                            {
                                st = "protected";
                                reason = ProcessGovernanceEngine.BuildHardProtectedDetail(p);
                            }
                            else if (forGpu && ProcessClassifier.IsGpuPriorityProtected(p.Pid, p.Name))
                            {
                                st = "gpuOnly";
                                reason = "此进程跳过 GPU 优先级，其余规则属性可执行";
                            }
                            else
                            {
                                st = "actionable";
                                reason = "可执行目标";
                            }
                            entry = (rawExe, new List<uint>(), new List<string>(), span, st, reason);
                            grouped[gKey] = entry;
                        }
                        entry.Pids.Add(p.Pid);
                        entry.CreateTimes.Add(p.CreateTime.ToString(CultureInfo.InvariantCulture));
                    }

                    foreach (var kv in grouped.OrderBy(k => k.Value.Status == "actionable" ? 0 : (k.Value.Status == "gpuOnly" ? 1 : 2))
                                              .ThenBy(k => k.Key.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        string displayName = Path.GetFileName(kv.Value.RawPath);
                        if (string.IsNullOrEmpty(displayName))
                        {
                            // Recover original casing from frame
                            var sampleProc = frame.AllProcesses.FirstOrDefault(x => x.Pid == kv.Value.Pids[0]);
                            displayName = sampleProc?.Name ?? kv.Key.Name;
                        }
                        string normPath = GovernanceRuleMatcher.NormalizePathForMatch(kv.Value.RawPath);
                        liveGroups.Add(new TestPatternLiveMatch(
                            Name: displayName,
                            Path: kv.Value.RawPath,
                            NormalizedPath: normPath,
                            Count: kv.Value.Pids.Count,
                            Pids: kv.Value.Pids.ToArray(),
                            CreateTimes: kv.Value.CreateTimes.ToArray(),
                            MatchSpan: kv.Value.Span,
                            Status: kv.Value.Status,
                            Reason: kv.Value.Reason));
                    }
                }
            }
        }

        var sampleResults = new List<TestPatternSampleResult>(samplePaths.Count);
        foreach (var rawInput in samplePaths)
        {
            if (sw.Elapsed.TotalMilliseconds > budgetMs)
            {
                timedOut = true;
                sampleResults.Add(new TestPatternSampleResult(rawInput, GovernanceRuleMatcher.NormalizePathForMatch(rawInput), false, null, true, null));
                continue;
            }
            string normInput = GovernanceRuleMatcher.NormalizePathForMatch(rawInput);
            string fileName = normInput.Contains('/')
                ? normInput[(normInput.LastIndexOf('/') + 1)..]
                : rawInput;
            bool matched = MatchAnyCondition(fileName, rawInput, normInput, out var span, out bool to);
            if (to) timedOut = true;
            string? protectedReason = null;
            if (!string.IsNullOrEmpty(fileName))
            {
                if (GovernanceStore.IsProtectedName(fileName))
                    protectedReason = "系统受保护进程，自动治理将跳过";
                else if (forGpu && ProcessClassifier.IsGpuPriorityProtected(uint.MaxValue, fileName))
                    protectedReason = "受保护进程跳过 GPU 优先级";
            }
            sampleResults.Add(new TestPatternSampleResult(rawInput, normInput, matched, span, to, protectedReason));
        }

        sw.Stop();
        return new TestPatternResponse(
            Valid: true,
            Error: null,
            Warnings: warnings,
            NormalizedPatternHint: normHint,
            ElapsedMs: Math.Round(sw.Elapsed.TotalMilliseconds, 2),
            TimedOut: timedOut,
            LiveUnavailableReason: liveReason,
            LiveTotalMatched: liveTotal,
            LiveMatches: liveGroups.ToArray(),
            SampleResults: sampleResults.ToArray());
    }

    private DryRunResponse ExecuteDryRun(GovernanceSession g, JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object)
            return new DryRunResponse(false, "演练请求载荷必须是 JSON 对象。", false, "", 0, 0, 0,
                Array.Empty<DryRunAddedInstance>(), Array.Empty<DryRunRemovedInstance>(), Array.Empty<DryRunWinnerChange>(), Array.Empty<string>());

        string kind = GetString(payload, "kind").Trim();
        if (!payload.TryGetProperty("rule", out var ruleEl) || ruleEl.ValueKind != JsonValueKind.Object)
            return new DryRunResponse(false, "缺少候选规则对象。", false, "", 0, 0, 0,
                Array.Empty<DryRunAddedInstance>(), Array.Empty<DryRunRemovedInstance>(), Array.Empty<DryRunWinnerChange>(), Array.Empty<string>());

        var currentCfg = g.Config;
        GovernanceConfig candidateCfg;
        string targetRuleId;
        try
        {
            // R06-A: Deserialize the candidate rule ONCE via EditRules(..., out targetRuleId) so newly created
            // rules without an explicit id reuse the exact generated Guid instead of generating two different ones.
            if (string.Equals(kind, "Rule", StringComparison.OrdinalIgnoreCase))
            {
                var nextRules = EditRules(currentCfg.Rules, payload, "rule", delete: false, out targetRuleId);
                candidateCfg = currentCfg with { Rules = nextRules };
            }
            else if (string.Equals(kind, "Limiter", StringComparison.OrdinalIgnoreCase))
            {
                var nextLimiters = EditRules(currentCfg.CpuLimiterRules, payload, "rule", delete: false, out targetRuleId);
                candidateCfg = currentCfg with { CpuLimiterRules = nextLimiters };
            }
            else if (string.Equals(kind, "Watchdog", StringComparison.OrdinalIgnoreCase))
            {
                var nextWatches = EditRules(currentCfg.WatchdogRules, payload, "rule", delete: false, out targetRuleId);
                candidateCfg = currentCfg with { WatchdogRules = nextWatches };
            }
            else
            {
                return new DryRunResponse(false, $"不支持的演练规则类型：{kind}。", false, "", 0, 0, 0,
                    Array.Empty<DryRunAddedInstance>(), Array.Empty<DryRunRemovedInstance>(), Array.Empty<DryRunWinnerChange>(), Array.Empty<string>());
            }

            // R06-B: Preserve untouched quarantined rules in-place via NormalizeWithQuarantinedSnapshot
            // so 1-based rule ranks (toRank / fromRank) never shift left by -1.
            var quarantined = GovernanceStore.BuildQuarantinedSnapshot(currentCfg);
            var filteredQuarantined = quarantined
                .Where(kv => !string.Equals(kv.Key, targetRuleId, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
            candidateCfg = filteredQuarantined.Count == 0
                ? GovernanceStore.NormalizeAndValidate(candidateCfg)
                : GovernanceStore.NormalizeWithQuarantinedSnapshot(candidateCfg, filteredQuarantined);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or JsonException)
        {
            return new DryRunResponse(false, ex.Message, false, "", 0, 0, 0,
                Array.Empty<DryRunAddedInstance>(), Array.Empty<DryRunRemovedInstance>(), Array.Empty<DryRunWinnerChange>(), Array.Empty<string>());
        }

        if (IsReplayActive)
            return new DryRunResponse(true, null, false, "REPLAY", 0, 0, 0,
                Array.Empty<DryRunAddedInstance>(), Array.Empty<DryRunRemovedInstance>(), Array.Empty<DryRunWinnerChange>(), Array.Empty<string>());
        if (_engine.IsPaused)
            return new DryRunResponse(true, null, false, "PAUSED", 0, 0, 0,
                Array.Empty<DryRunAddedInstance>(), Array.Empty<DryRunRemovedInstance>(), Array.Empty<DryRunWinnerChange>(), Array.Empty<string>());

        var frame = _engine.GetLatestRawFrame();
        if (frame == null || frame.AllProcesses.Count == 0)
            return new DryRunResponse(true, null, false, "NO_SAMPLE", 0, 0, 0,
                Array.Empty<DryRunAddedInstance>(), Array.Empty<DryRunRemovedInstance>(), Array.Empty<DryRunWinnerChange>(), Array.Empty<string>());

        var curCompiled = GovernanceRuleMatcher.Compile(currentCfg);
        var candCompiled = GovernanceRuleMatcher.Compile(candidateCfg);
        // R19-B: Enforce read-only 50ms regex frame budget during dry-run (never mutates/trips rules).
        var curBudget = curCompiled.HasEnabledRegexRules ? new FrameRegexBudget() : null;
        var candBudget = candCompiled.HasEnabledRegexRules ? new FrameRegexBudget() : null;

        var added = new List<DryRunAddedInstance>();
        var removed = new List<DryRunRemovedInstance>();
        var winnerChanges = new List<DryRunWinnerChange>();
        int addedActionableCount = 0;
        bool triggersConflictSuppression = false;

        bool MatchesRule(ProcessArbitrationResult arb, string ruleId, string k)
        {
            if (string.Equals(k, "Rule", StringComparison.OrdinalIgnoreCase))
                return arb.EffectivePermanentHits.Any(h => string.Equals(h.Compiled.Rule.Id, ruleId, StringComparison.OrdinalIgnoreCase)) ||
                       arb.ShadowedPermanentHits.Any(h => string.Equals(h.Compiled.Rule.Id, ruleId, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(k, "Limiter", StringComparison.OrdinalIgnoreCase))
                return arb.MatchedLimiters.Any(h => string.Equals(h.Compiled.Rule.Id, ruleId, StringComparison.OrdinalIgnoreCase));
            return arb.MatchedWatchdogs.Any(h => string.Equals(h.Compiled.Rule.Id, ruleId, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var p in frame.AllProcesses)
        {
            if (p.Pid == 0) continue;
            string ctStr = p.CreateTime.ToString(CultureInfo.InvariantCulture);
            string exePath = p.ExePath ?? "";
            string normPath = GovernanceRuleMatcher.NormalizePathForMatch(exePath);
            bool isProtected = p.CreateTime <= 0 || p.IsSelfOrOwned || p.IsCritical ||
                p.RiskLevel == "L3" || ProcessGovernanceEngine.Protected(p.Pid, p.Name);

            var curArb = GovernanceRuleArbiter.Evaluate(curCompiled, p.Name, exePath, normPath,
                regexBudget: curBudget, onRegexTimeoutTripped: null, tripOnBudgetExceeded: false);
            var candArb = GovernanceRuleArbiter.Evaluate(candCompiled, p.Name, exePath, normPath,
                regexBudget: candBudget, onRegexTimeoutTripped: null, tripOnBudgetExceeded: false);

            bool wasHit = MatchesRule(curArb, targetRuleId, kind);
            bool nowHit = MatchesRule(candArb, targetRuleId, kind);

            if (!wasHit && nowHit)
            {
                string st = !candidateCfg.MasterEnabled ? "standby"
                    : (isProtected ? "skipped_scope"
                    : (candArb.ShadowedPermanentHits.Any(s => string.Equals(s.Compiled.Rule.Id, targetRuleId, StringComparison.OrdinalIgnoreCase)) ? "shadowed" : "applied"));
                added.Add(new DryRunAddedInstance(p.Pid, ctStr, p.Name, exePath, st));
                if (!isProtected) addedActionableCount++;
                if (candArb.HasConflict && !isProtected) triggersConflictSuppression = true;
            }
            else if (wasHit && !nowHit)
            {
                removed.Add(new DryRunRemovedInstance(p.Pid, ctStr, p.Name, exePath));
            }

            if (string.Equals(kind, "Rule", StringComparison.OrdinalIgnoreCase) && !isProtected)
            {
                var fromW = curArb.PrimaryWinner?.Compiled;
                var toW = candArb.PrimaryWinner?.Compiled;
                if (!string.Equals(fromW?.Rule.Id, toW?.Rule.Id, StringComparison.OrdinalIgnoreCase))
                {
                    winnerChanges.Add(new DryRunWinnerChange(
                        p.Pid, ctStr, p.Name, exePath,
                        fromW?.Rule.Id, fromW?.Rank, fromW != null ? GovernanceRuleMatcher.FormatPatternLabel(fromW.Rule) : null,
                        toW?.Rule.Id, toW?.Rank, toW != null ? GovernanceRuleMatcher.FormatPatternLabel(toW.Rule) : null,
                        FromNote: fromW != null && !string.IsNullOrWhiteSpace(fromW.Rule.Note) ? fromW.Rule.Note.Trim() : null,
                        ToNote: toW != null && !string.IsNullOrWhiteSpace(toW.Rule.Note) ? toW.Rule.Note.Trim() : null));
                }
            }
        }

        var warnings = new List<string>();
        if (string.Equals(kind, "Rule", StringComparison.OrdinalIgnoreCase) &&
            candidateCfg.Rules.FirstOrDefault(r => string.Equals(r.Id, targetRuleId, StringComparison.OrdinalIgnoreCase)) is { ForceScope: true })
            warnings.Add("已开启强制启用：此规则将尝试治理其他用户、SYSTEM 及其他会话进程（含终止/挂起等动作）；关键进程、静态 L3 与核鉴自身仍受保护。");
        if (addedActionableCount >= 10)
            warnings.Add($"高范围影响预警：该规则将新增命中 {addedActionableCount} 个可执行进程实例，请确认匹配范围。");
        if (triggersConflictSuppression)
            warnings.Add("检测到与终止/实例上限规则交集，将触发终止执行或抑制同目标保活/重启。");
        if (curBudget?.Exhausted == true || candBudget?.Exhausted == true)
            warnings.Add("部分正则规则在演练中超出单帧 50ms 预算已跳过，建议简化正则表达式。");
        var hollow = GovernanceRuleArbiter.ComputeStaticHollowWarnings(candCompiled);
        if (hollow.TryGetValue(targetRuleId, out var hw))
            warnings.Add(hw);

        return new DryRunResponse(
            Valid: true,
            Error: null,
            LiveAvailable: true,
            UnavailableReason: "",
            AddedCount: added.Count,
            RemovedCount: removed.Count,
            WinnerChangeCount: winnerChanges.Count,
            AddedInstances: added.Take(200).ToArray(),
            RemovedInstances: removed.Take(200).ToArray(),
            WinnerChanges: winnerChanges.Take(200).ToArray(),
            RiskWarnings: warnings.ToArray());
    }

    private async Task HandleGovernanceAsync(BrowserRequest request, string cmd, JsonElement p)
    {
        if (Governance is not { } g)
        {
            PostReply(request, false, "NOT_INITIALIZED", 0, "治理引擎尚未初始化。");
            return;
        }
        void Reply(object data) => PostReply(request, true, "OK", 0, "ok", data);

        // Lightweight read-only commands stay fast; heavy I/O, regex, dry-run, and config mutations run off UI thread.
        switch (cmd)
        {
            case "governance.getState":
                Reply(GovernanceState(g));
                return;

            case "governance.getObservation":
            {
                var obs = await Task.Run(() => BuildCurrentObservation(g));
                Reply(obs);
                return;
            }

            case "governance.testPattern":
            {
                var payloadClone = p.Clone();
                var res = await Task.Run(() => ExecuteTestPattern(payloadClone));
                Reply(res);
                return;
            }

            case "governance.dryRun":
            {
                var payloadClone = p.Clone();
                var res = await Task.Run(() => ExecuteDryRun(g, payloadClone));
                Reply(res);
                return;
            }

            case "governance.listBackups":
            {
                var backups = await Task.Run(g.ListBackups);
                Reply(backups);
                return;
            }

            case "governance.rollbackBackup":
            {
                if (_offscreenNoActivate)
                {
                    PostReply(request, false, "VERIFICATION_DENIED", 0, "离屏验收禁止回滚配置。");
                    return;
                }
                string backupId = GetString(p, "backupId");
                var state = await Task.Run(() =>
                {
                    g.RollbackBackup(backupId);
                    return GovernanceState(g);
                });
                Reply(state);
                return;
            }

            case "governance.getActionLog":
                Reply(g.Log.Query(GetOptionalString(p, "category"), GetOptionalString(p, "search"),
                    GetOptionalInt(p, "limit") ?? 500));
                return;

            case "governance.clearActionLog":
                g.Log.Clear();
                Reply(GovernanceState(g));
                PushGovernanceState();
                return;

            case "governance.exportActionLog":
                Reply(g.Log.ExportText());
                return;

            case "governance.listPowerPlans":
                Reply(g.Power.ListPowerPlans());
                return;

            case "governance.setPowerPlan":
            {
                if (_offscreenNoActivate || g.Power is GovernanceSession.ReadOnlyPlans || !Guid.TryParse(GetString(p, "guid"), out var id) || id == Guid.Empty)
                {
                    PostReply(request, false, "INVALID_POWER_PLAN", 0, "无效或不允许切换的电源方案。");
                    return;
                }
                var (ok, error, state) = await Task.Run(() =>
                {
                    bool switched = g.Power.SetActivePowerPlan(id, out uint errCode);
                    g.Log.Record("Manual", "", 0, "", cmd, switched ? "OK" : "FAILED", id.ToString());
                    return (switched, errCode, GovernanceState(g));
                });
                PostReply(request, ok, ok ? "OK" : "POWER_PLAN_FAILED", (int)error,
                    ok ? "电源方案已切换。" : "电源方案切换失败。", state);
                PushGovernanceState();
                return;
            }

            case "governance.triggerSmartTrimNow":
            {
                if (_offscreenNoActivate) throw new InvalidOperationException("离屏验证禁止批量修剪。");
                int count = await Task.Run(() =>
                {
                    var procs = _engine.GetLatestRawFrame()?.AllProcesses;
                    return procs == null ? 0 : g.Engine.TriggerSmartTrimNow(procs);
                });
                Reply(new { count });
                PushGovernanceState();
                return;
            }

            case "governance.restoreProBalanceNow":
            {
                if (string.Equals(GetOptionalString(p, "owner"), "Watchdog", StringComparison.OrdinalIgnoreCase))
                {
                    uint wPid = GetUInt(p, "pid");
                    long wCt = GetLong(p, "createTime");
                    if (wPid == 0 || wCt <= 0)
                    {
                        PostReply(request, false, "INVALID_IDENTITY", 0, "恢复 Watchdog 临时抑制必须提供完整的进程号与创建时间。", GovernanceState(g));
                        return;
                    }
                    var (restored, state) = await Task.Run(() =>
                    {
                        bool r = g.Engine.RestoreWatchdog(wPid, wCt);
                        return (r, GovernanceState(g));
                    });
                    PostReply(request, restored, restored ? "OK" : "NOT_FOUND", 0,
                        restored ? "已恢复该进程的 I/O 优先级。" : "未找到对应的活跃 Watchdog 抑制或恢复未确认。", state);
                    PushGovernanceState();
                    NotifyGovernanceObservationChanged(force: true);
                    return;
                }
                var pbState = await Task.Run(() =>
                {
                    g.Engine.RestoreProBalanceNow();
                    return GovernanceState(g);
                });
                Reply(pbState);
                PushGovernanceState();
                NotifyGovernanceObservationChanged(force: true);
                return;
            }
        }

        // Configuration mutations: execute off UI thread and serialize inside GovernanceSession._saveGate.
        bool delete = cmd.StartsWith("governance.delete", StringComparison.Ordinal);
        var mutationPayload = p.Clone();
        Func<GovernanceConfig, GovernanceConfig> mutate;
        switch (cmd)
        {
            case "governance.saveConfig":
                mutate = cur => MergeGovernanceConfig(cur, mutationPayload);
                break;
            case "governance.upsertRule":
            case "governance.deleteRule":
                mutate = cur => cur with { Rules = EditRules(cur.Rules, mutationPayload, "rule", delete) };
                break;
            case "governance.reorderRules":
                mutate = cur => cur with { Rules = ReorderRules(cur.Rules, mutationPayload) };
                break;
            case "governance.upsertLimiter":
            case "governance.deleteLimiter":
                mutate = cur => cur with { CpuLimiterRules = EditRules(cur.CpuLimiterRules, mutationPayload, "limiter", delete) };
                break;
            case "governance.upsertWatchdog":
            case "governance.deleteWatchdog":
                mutate = cur => cur with { WatchdogRules = EditRules(cur.WatchdogRules, mutationPayload, "watchdog", delete) };
                break;
            default:
                PostReply(request, false, "UNKNOWN_COMMAND", 0, "未知治理指令。");
                return;
        }

        var nextState = await Task.Run(() =>
        {
            g.UpdateConfig(cur =>
            {
                var next = mutate(cur);
                if (_offscreenNoActivate && next.MasterEnabled)
                    throw new InvalidOperationException("离屏验证禁止启用自动治理。");
                return next;
            });
            return GovernanceState(g);
        });
        Reply(nextState);
    }
}
