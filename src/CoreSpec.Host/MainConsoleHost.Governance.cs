using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CoreSpec.Control;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

public sealed partial class MainConsoleHost
{
    private object GovernanceState(GovernanceSession g)
    {
        IReadOnlyList<PowerPlanInfo> plans;
        try { plans = g.Power.ListPowerPlans(); }
        catch (Exception ex)
        {
            _logger.Warn("Governance", ex.Message);
            plans = Array.Empty<PowerPlanInfo>();
        }
        return new
        {
            config = g.Config, summary = g.Engine.GetSummary() with { ActionLogCount = g.Log.Count },
            activeRestraints = g.Engine.GetActiveRestraints(), powerPlans = plans, actionLog = g.Log.Query()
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

    private static List<T> EditRules<T>(List<T> current, JsonElement payload, string key, bool delete)
        where T : GovernanceRule
    {
        var list = new List<T>(current);
        if (delete)
        {
            string id = GetString(payload, "id").Trim();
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
            int index = list.FindIndex(r => string.Equals(r.Id, rule.Id, StringComparison.OrdinalIgnoreCase));
            if (index < 0) list.Add(rule); else list[index] = rule;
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

    private static GovernanceConfig MergeGovernanceConfig(GovernanceConfig current, JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) throw new ArgumentException("配置载荷必须是 JSON 对象。");
        var body = payload.TryGetProperty("config", out var nested) ? nested : payload;
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            throw new ArgumentException("配置载荷不能为空。");
        if (payload.TryGetProperty("config", out _) && GetOptionalBool(body, "masterEnabled") != null &&
            (body.TryGetProperty("version", out _) || body.TryGetProperty("rules", out _) || body.TryGetProperty("proBalance", out _)))
            return body.Deserialize<GovernanceConfig>(JsonOpts) ?? throw new ArgumentException("缺少配置。");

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

    private void HandleGovernance(BrowserRequest request, string cmd, JsonElement p)
    {
        if (Governance is not { } g)
        {
            PostReply(request, false, "NOT_INITIALIZED", 0, "治理引擎尚未初始化。");
            return;
        }
        void Reply(object data) => PostReply(request, true, "OK", 0, "ok", data);
        bool delete = cmd.StartsWith("governance.delete", StringComparison.Ordinal);
        Func<GovernanceConfig, GovernanceConfig> mutate;
        switch (cmd)
        {
            case "governance.getState": Reply(GovernanceState(g)); return;
            case "governance.saveConfig":
                mutate = cur => MergeGovernanceConfig(cur, p);
                break;
            case "governance.upsertRule":
            case "governance.deleteRule":
                mutate = cur => cur with { Rules = EditRules(cur.Rules, p, "rule", delete) }; break;
            case "governance.reorderRules":
                mutate = cur => cur with { Rules = ReorderRules(cur.Rules, p) }; break;
            case "governance.upsertLimiter":
            case "governance.deleteLimiter":
                mutate = cur => cur with { CpuLimiterRules = EditRules(cur.CpuLimiterRules, p, "limiter", delete) }; break;
            case "governance.upsertWatchdog":
            case "governance.deleteWatchdog":
                mutate = cur => cur with { WatchdogRules = EditRules(cur.WatchdogRules, p, "watchdog", delete) }; break;
            case "governance.getActionLog":
                Reply(g.Log.Query(GetOptionalString(p, "category"), GetOptionalString(p, "search"),
                    GetOptionalInt(p, "limit") ?? 500)); return;
            case "governance.clearActionLog":
                g.Log.Clear(); Reply(GovernanceState(g)); PushGovernanceState(); return;
            case "governance.exportActionLog": Reply(g.Log.ExportText()); return;
            case "governance.listPowerPlans": Reply(g.Power.ListPowerPlans()); return;
            case "governance.setPowerPlan":
                if (_offscreenNoActivate || g.Power is GovernanceSession.ReadOnlyPlans || !Guid.TryParse(GetString(p, "guid"), out var id) || id == Guid.Empty)
                {
                    PostReply(request, false, "INVALID_POWER_PLAN", 0, "无效或不允许切换的电源方案。"); return;
                }
                bool ok = g.Power.SetActivePowerPlan(id, out uint error);
                g.Log.Record("Manual", "", 0, "", cmd, ok ? "OK" : "FAILED", id.ToString());
                PostReply(request, ok, ok ? "OK" : "POWER_PLAN_FAILED", (int)error,
                    ok ? "电源方案已切换。" : "电源方案切换失败。", GovernanceState(g));
                PushGovernanceState(); return;
            case "governance.triggerSmartTrimNow":
                if (_offscreenNoActivate) throw new InvalidOperationException("离屏验证禁止批量修剪。");
                var procs = _engine.GetLatestRawFrame()?.AllProcesses;
                Reply(new { count = procs == null ? 0 : g.Engine.TriggerSmartTrimNow(procs) });
                PushGovernanceState(); return;
            case "governance.restoreProBalanceNow":
                if (string.Equals(GetOptionalString(p, "owner"), "Watchdog", StringComparison.OrdinalIgnoreCase))
                {
                    uint wPid = GetUInt(p, "pid");
                    long wCt = GetLong(p, "createTime");
                    if (wPid == 0 || wCt <= 0) { PostReply(request, false, "INVALID_IDENTITY", 0, "恢复 Watchdog 临时抑制必须提供完整的进程号与创建时间。", GovernanceState(g)); return; }
                    bool restored = g.Engine.RestoreWatchdog(wPid, wCt);
                    PostReply(request, restored, restored ? "OK" : "NOT_FOUND", 0,
                        restored ? "已恢复该进程的 I/O 优先级。" : "未找到对应的活跃 Watchdog 抑制或恢复未确认。", GovernanceState(g));
                    PushGovernanceState(); return;
                }
                g.Engine.RestoreProBalanceNow(); Reply(GovernanceState(g)); PushGovernanceState(); return;
            default: PostReply(request, false, "UNKNOWN_COMMAND", 0, "未知治理指令。"); return;
        }
        g.UpdateConfig(cur =>
        {
            var next = mutate(cur);
            if (_offscreenNoActivate && next.MasterEnabled)
                throw new InvalidOperationException("离屏验证禁止启用自动治理。");
            return next;
        });
        Reply(GovernanceState(g));
    }
}
