using System.Diagnostics;
using System.IO.Enumeration;

namespace CoreSpec.Control;

public sealed record RuleMatchHit(CompiledRule Compiled, int[]? MatchSpan);

public sealed record ShadowedRuleHit(
    CompiledRule Compiled,
    int[]? MatchSpan,
    CompiledRule Winner,
    bool PassThroughCut,
    bool HollowShadow,
    bool HasOverlay);

public sealed record ConflictSourceInfo(string RuleId, int Rank, string Pattern, string Kind);

public sealed class ProcessArbitrationResult
{
    public RuleMatchHit? PrimaryWinner { get; init; }
    /// <summary>Matched enabled permanent rules up to (and including) any PassThrough cut.</summary>
    public List<RuleMatchHit> EffectivePermanentHits { get; init; } = new();
    /// <summary>Matched permanent rules (enabled) that are shadowed by PrimaryWinner or cut by PassThrough.</summary>
    public List<ShadowedRuleHit> ShadowedPermanentHits { get; init; } = new();
    /// <summary>Disabled (non-quarantined) permanent rules that match this target for standby/observation preview.</summary>
    public List<RuleMatchHit> DisabledPermanentHits { get; init; } = new();
    public List<RuleMatchHit> MatchedLimiters { get; init; } = new();
    public List<RuleMatchHit> DisabledLimiters { get; init; } = new();
    public List<RuleMatchHit> MatchedWatchdogs { get; init; } = new();
    public List<RuleMatchHit> DisabledWatchdogs { get; init; } = new();
    public ConflictSourceInfo? ConflictSource { get; init; }

    public bool HasPerformanceMode =>
        EffectivePermanentHits.Any(h => ((ProcessRule)h.Compiled.Rule).PerformanceMode);

    public bool ExcludeFromProBalance =>
        HasPerformanceMode || EffectivePermanentHits.Any(h => ((ProcessRule)h.Compiled.Rule).ExcludeFromProBalance);

    public bool HasConflict => ConflictSource != null;

    public ProcessRule? DisallowedRule =>
        EffectivePermanentHits.Select(h => (ProcessRule)h.Compiled.Rule).FirstOrDefault(r => r.Disallowed);
}

/// <summary>
/// Single authoritative multi-rule arbiter for permanent rules, limiters, watchdogs,
/// PassThrough cut-off, conflict attribution, and HOLLOW_SHADOW / live-shadow analysis.
/// </summary>
public static class GovernanceRuleArbiter
{
    public static bool HasSchedulingActions(ProcessRule r) =>
        r.CpuPriority != null ||
        r.IoPriority.HasValue ||
        r.MemoryPriority.HasValue ||
        r.GpuPriority.HasValue ||
        r.PriorityBoostDisabled.HasValue ||
        r.EcoMode.HasValue ||
        r.AffinityMask.HasValue ||
        !string.Equals(r.CpuSetMode, "none", StringComparison.OrdinalIgnoreCase) ||
        r.InstanceBalance;

    public static bool HasOverlayPolicies(ProcessRule r) =>
        r.ExcludeFromProBalance ||
        r.PerformanceMode ||
        r.Disallowed ||
        r.KeepRunning ||
        r.MaxInstances > 0;

    public static bool IsHollowSchedulingRule(ProcessRule r) =>
        r.Enabled && !r.IsQuarantined && !r.PassThrough && !r.Disallowed && !HasSchedulingActions(r);

    public static ProcessArbitrationResult Evaluate(
        CompiledGovernanceRuleSet compiled,
        string processName,
        string? rawExePath,
        string? normalizedPath = null,
        bool includeDisabledPreview = false,
        FrameRegexBudget? regexBudget = null,
        Action<CompiledRule>? onRegexTimeoutTripped = null,
        bool tripOnBudgetExceeded = true)
    {
        string norm = normalizedPath ?? GovernanceRuleMatcher.NormalizePathForMatch(rawExePath);

        RuleMatchHit? primary = null;
        CompiledRule? passThroughCutter = null;
        var effective = new List<RuleMatchHit>();
        var shadowed = new List<ShadowedRuleHit>();
        var disabledPerm = new List<RuleMatchHit>();
        bool cutByPassThrough = false;

        foreach (var cr in compiled.Rules)
        {
            if (cr.IsQuarantined) continue;
            bool enabled = cr.Rule.Enabled;
            if (!enabled && !includeDisabledPreview) continue;

            if (!MatchWithBudget(cr, processName, rawExePath, norm, allowDisabled: !enabled,
                    regexBudget, onRegexTimeoutTripped, out var span, tripOnBudgetExceeded))
                continue;

            var hit = new RuleMatchHit(cr, span);
            if (!enabled)
            {
                disabledPerm.Add(hit);
                continue;
            }

            if (primary == null)
            {
                primary = hit;
                effective.Add(hit);
                if (((ProcessRule)cr.Rule).PassThrough)
                {
                    cutByPassThrough = true;
                    passThroughCutter = cr;
                }
                continue;
            }

            var pr = (ProcessRule)cr.Rule;
            var winnerRule = (ProcessRule)primary.Compiled.Rule;

            if (cutByPassThrough)
            {
                shadowed.Add(new ShadowedRuleHit(
                    cr, span, passThroughCutter ?? primary.Compiled,
                    PassThroughCut: true,
                    HollowShadow: false,
                    HasOverlay: false));
                continue;
            }

            // Not cut by PassThrough yet: overlays still accumulate, and a mid-list PassThrough still cuts later rules.
            effective.Add(hit);
            if (pr.PassThrough)
            {
                cutByPassThrough = true;
                passThroughCutter = cr;
                continue;
            }
            bool hasSched = HasSchedulingActions(pr);
            bool hasOverlay = HasOverlayPolicies(pr);
            if (hasSched || !hasOverlay)
            {
                bool hollow = IsHollowSchedulingRule(winnerRule) && hasSched;
                shadowed.Add(new ShadowedRuleHit(
                    cr, span, primary.Compiled,
                    PassThroughCut: false,
                    HollowShadow: hollow,
                    HasOverlay: hasOverlay));
            }
        }

        var limiters = new List<RuleMatchHit>();
        var disabledLimiters = new List<RuleMatchHit>();
        foreach (var cr in compiled.Limiters)
        {
            if (cr.IsQuarantined) continue;
            bool enabled = cr.Rule.Enabled;
            if (!enabled && !includeDisabledPreview) continue;
            if (!MatchWithBudget(cr, processName, rawExePath, norm, allowDisabled: !enabled,
                    regexBudget, onRegexTimeoutTripped, out var span, tripOnBudgetExceeded))
                continue;
            var hit = new RuleMatchHit(cr, span);
            if (enabled) limiters.Add(hit);
            else disabledLimiters.Add(hit);
        }

        var watchdogs = new List<RuleMatchHit>();
        var disabledWatchdogs = new List<RuleMatchHit>();
        foreach (var cr in compiled.Watchdogs)
        {
            if (cr.IsQuarantined) continue;
            bool enabled = cr.Rule.Enabled;
            if (!enabled && !includeDisabledPreview) continue;
            if (!MatchWithBudget(cr, processName, rawExePath, norm, allowDisabled: !enabled,
                    regexBudget, onRegexTimeoutTripped, out var span, tripOnBudgetExceeded))
                continue;
            var hit = new RuleMatchHit(cr, span);
            if (enabled) watchdogs.Add(hit);
            else disabledWatchdogs.Add(hit);
        }

        // Conflict attribution: respects PassThrough cut because effective only contains pre-cut permanent rules.
        ConflictSourceInfo? conflict = null;
        foreach (var hit in effective)
        {
            var pr = (ProcessRule)hit.Compiled.Rule;
            if (pr.Disallowed || pr.MaxInstances > 0)
            {
                conflict = new ConflictSourceInfo(pr.Id, hit.Compiled.Rank, pr.Pattern, "Rule");
                break;
            }
        }
        if (conflict == null)
        {
            foreach (var hit in watchdogs)
            {
                var wd = (WatchdogRule)hit.Compiled.Rule;
                if (string.Equals(wd.Action, "terminate", StringComparison.OrdinalIgnoreCase))
                {
                    conflict = new ConflictSourceInfo(wd.Id, hit.Compiled.Rank, wd.Pattern, "Watchdog");
                    break;
                }
            }
        }

        return new ProcessArbitrationResult
        {
            PrimaryWinner = primary,
            EffectivePermanentHits = effective,
            ShadowedPermanentHits = shadowed,
            DisabledPermanentHits = disabledPerm,
            MatchedLimiters = limiters,
            DisabledLimiters = disabledLimiters,
            MatchedWatchdogs = watchdogs,
            DisabledWatchdogs = disabledWatchdogs,
            ConflictSource = conflict
        };
    }

    internal static bool MatchWithBudget(
        CompiledRule cr,
        string processName,
        string? rawExePath,
        string normPath,
        bool allowDisabled,
        FrameRegexBudget? budget,
        Action<CompiledRule>? onTripped,
        out int[]? matchSpan,
        bool tripOnBudgetExceeded = true)
    {
        matchSpan = null;
        if (cr.MatchMode != "regex" || budget == null)
        {
            bool ok = cr.Match(processName, rawExePath, normPath, out matchSpan, out bool timedOut, allowDisabled);
            if (timedOut && cr.RegexTimeoutTripped) onTripped?.Invoke(cr);
            return ok;
        }

        if (cr.RegexTimeoutTripped) return false;
        // Budget already exhausted by an earlier culprit rule: skip remaining regexes for this frame ONLY
        // without falsely tripping innocent rules.
        if (budget.Exhausted)
            return false;

        long t0 = Stopwatch.GetTimestamp();
        bool matched = cr.Match(processName, rawExePath, normPath, out matchSpan, out bool to, allowDisabled);
        double elapsedMs = Math.Max(0.0001, (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
        if (budget.Add(cr, elapsedMs, out var culprit))
        {
            // Trip ONLY the top culprit rule responsible for exceeding the frame budget (never innocent bystanders).
            if (tripOnBudgetExceeded && culprit != null)
            {
                culprit.TripRegexTimeout();
                onTripped?.Invoke(culprit);
            }
            return false;
        }
        if (to && cr.RegexTimeoutTripped)
            onTripped?.Invoke(cr);
        return matched;
    }

    /// <summary>
    /// Computes static HOLLOW_SHADOW warnings even when no live process matches yet.
    /// </summary>
    public static Dictionary<string, string> ComputeStaticHollowWarnings(CompiledGovernanceRuleSet compiled)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rules = compiled.Rules;
        for (int i = 0; i < rules.Length; i++)
        {
            var upper = rules[i];
            if (!upper.IsActive) continue;
            var upperRule = (ProcessRule)upper.Rule;
            if (!IsHollowSchedulingRule(upperRule)) continue;

            for (int j = i + 1; j < rules.Length; j++)
            {
                var lower = rules[j];
                if (!lower.IsActive) continue;
                var lowerRule = (ProcessRule)lower.Rule;
                if (!HasSchedulingActions(lowerRule)) continue;
                if (StaticallyCovers(upper, lower))
                {
                    result[upperRule.Id] =
                        $"未配置调度项却排在 #{lower.Rank}（{lowerRule.Pattern}）之前，会遮蔽下方规则的调度设置，建议下移或合并。";
                    break;
                }
            }
        }
        return result;
    }

    public static bool StaticallyCovers(CompiledRule upper, CompiledRule lower)
    {
        if (!upper.IsActive || !lower.IsActive) return false;
        if (upper.IsCatchAll) return true;

        if (upper.MatchMode == lower.MatchMode &&
            string.Equals(upper.NormalizedPattern, lower.NormalizedPattern, StringComparison.OrdinalIgnoreCase))
            return true;

        if (upper.MatchMode == "dir" && upper.DirPrefix.Length > 0)
        {
            if (lower.MatchMode == "path" &&
                lower.NormalizedPattern.StartsWith(upper.DirPrefix, StringComparison.OrdinalIgnoreCase))
                return true;
            if (lower.MatchMode == "dir" &&
                lower.DirPrefix.StartsWith(upper.DirPrefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (upper.MatchMode == "name" && lower.MatchMode == "path" && !string.IsNullOrEmpty(lower.PathFileName))
            return string.Equals(upper.NormalizedPattern, lower.PathFileName, StringComparison.OrdinalIgnoreCase);

        if (upper.MatchMode == "wildcard")
        {
            if (lower.MatchMode == "name")
                return FileSystemName.MatchesSimpleExpression(upper.NormalizedPattern, lower.NormalizedPattern, true);
            if (lower.MatchMode == "path" && !string.IsNullOrEmpty(lower.PathFileName))
                return FileSystemName.MatchesSimpleExpression(upper.NormalizedPattern, lower.PathFileName, true);
        }

        if ((upper.MatchMode == "path_glob" || upper.MatchMode == "regex") && lower.MatchMode == "path")
        {
            string fileName = lower.PathFileName ?? Path.GetFileName(lower.Rule.Pattern);
            return upper.Match(fileName, lower.Rule.Pattern, lower.NormalizedPattern, out _, out _);
        }

        return false;
    }
}

public sealed class FrameRegexBudget
{
    private readonly double _limitMs;
    private double _usedMs;
    private readonly Dictionary<string, (CompiledRule Rule, double Ms)> _perRule = new(StringComparer.OrdinalIgnoreCase);
    public bool Exhausted => _usedMs > _limitMs;

    public FrameRegexBudget(double limitMs = GovernanceRuleMatcher.FrameRegexBudgetMs) => _limitMs = limitMs;

    /// <summary>
    /// Charges <paramref name="elapsedMs"/> to <paramref name="rule"/> and returns true when the frame budget is exceeded,
    /// identifying the single highest-cost culprit rule so innocent rules are never tripped.
    /// </summary>
    public bool Add(CompiledRule rule, double elapsedMs, out CompiledRule? culprit)
    {
        _usedMs += elapsedMs;
        if (_perRule.TryGetValue(rule.Rule.Id, out var existing))
            _perRule[rule.Rule.Id] = (rule, existing.Ms + elapsedMs);
        else
            _perRule[rule.Rule.Id] = (rule, elapsedMs);

        if (_usedMs <= _limitMs)
        {
            culprit = null;
            return false;
        }

        CompiledRule? top = rule;
        double maxMs = -1;
        foreach (var entry in _perRule.Values)
        {
            if (entry.Ms > maxMs)
            {
                maxMs = entry.Ms;
                top = entry.Rule;
            }
        }
        culprit = top;
        return true;
    }
}
