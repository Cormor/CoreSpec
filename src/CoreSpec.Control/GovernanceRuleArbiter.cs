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

public sealed record ConflictSourceInfo(string RuleId, int Rank, string Pattern, string Kind, string Note = "");

public sealed class ProcessArbitrationResult
{
    public RuleMatchHit? PrimaryWinner { get; init; }
    /// <summary>Matched enabled permanent rules (at most 1 winner under First-Match Wins).</summary>
    public List<RuleMatchHit> EffectivePermanentHits { get; init; } = new();
    /// <summary>Matched permanent rules (enabled) shadowed by PrimaryWinner under First-Match Wins.</summary>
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
/// conflict attribution, and static rule-coverage analysis under pure First-Match Wins.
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

    public static bool IsWhitelistRule(ProcessRule r) =>
        r.Enabled && !r.IsQuarantined && !HasSchedulingActions(r) && !HasOverlayPolicies(r);

    public static bool IsHollowSchedulingRule(ProcessRule r) => false;

    public static ProcessArbitrationResult Evaluate(
        CompiledGovernanceRuleSet compiled,
        string processName,
        string? rawExePath,
        string? normalizedPath = null,
        bool includeDisabledPreview = false,
        FrameRegexBudget? regexBudget = null,
        Action<CompiledRule>? onRegexTimeoutTripped = null,
        bool tripOnBudgetExceeded = true,
        bool pathFromForce = false)
    {
        string norm = normalizedPath ?? GovernanceRuleMatcher.NormalizePathForMatch(rawExePath);

        RuleMatchHit? primary = null;
        var effective = new List<RuleMatchHit>(1);
        var shadowed = new List<ShadowedRuleHit>();
        var disabledPerm = new List<RuleMatchHit>();

        foreach (var cr in compiled.Rules)
        {
            if (cr.IsQuarantined) continue;
            bool enabled = cr.Rule.Enabled;
            if (!enabled && !includeDisabledPreview) continue;

            // Keep high-priority path-based whitelist rules able to stop lower ForceScope name/wildcard rules,
            // while never allowing ordinary non-ForceScope action rules to hitchhike on PathFromForce.
            bool allowRulePath = !pathFromForce || (cr.Rule is ProcessRule prCheck && (prCheck.ForceScope || IsWhitelistRule(prCheck)));
            if (!MatchWithBudget(cr, processName, rawExePath, norm, allowDisabled: !enabled,
                    regexBudget, onRegexTimeoutTripped, out var span, tripOnBudgetExceeded, allowPath: allowRulePath))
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
                continue;
            }

            // Pure First-Match Wins: once the first enabled permanent rule matches, every subsequent
            // matching permanent rule (scheduling or policy) is shadowed and never executes.
            shadowed.Add(new ShadowedRuleHit(
                cr, span, primary.Compiled,
                PassThroughCut: false,
                HollowShadow: false,
                HasOverlay: false));
        }

        var limiters = new List<RuleMatchHit>();
        var disabledLimiters = new List<RuleMatchHit>();
        foreach (var cr in compiled.Limiters)
        {
            if (cr.IsQuarantined) continue;
            bool enabled = cr.Rule.Enabled;
            if (!enabled && !includeDisabledPreview) continue;
            if (!MatchWithBudget(cr, processName, rawExePath, norm, allowDisabled: !enabled,
                    regexBudget, onRegexTimeoutTripped, out var span, tripOnBudgetExceeded, allowPath: !pathFromForce))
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
                    regexBudget, onRegexTimeoutTripped, out var span, tripOnBudgetExceeded, allowPath: !pathFromForce))
                continue;
            var hit = new RuleMatchHit(cr, span);
            if (enabled) watchdogs.Add(hit);
            else disabledWatchdogs.Add(hit);
        }

        // Conflict attribution: inspects the single effective winner (if any) and independent watchdogs.
        ConflictSourceInfo? conflict = null;
        foreach (var hit in effective)
        {
            var pr = (ProcessRule)hit.Compiled.Rule;
            if (pr.Disallowed || pr.MaxInstances > 0)
            {
                conflict = new ConflictSourceInfo(pr.Id, hit.Compiled.Rank, GovernanceRuleMatcher.FormatPatternLabel(pr), "Rule", pr.Note ?? "");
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
                    conflict = new ConflictSourceInfo(wd.Id, hit.Compiled.Rank, GovernanceRuleMatcher.FormatPatternLabel(wd), "Watchdog", wd.Note ?? "");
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
        bool tripOnBudgetExceeded = true,
        bool allowPath = true)
    {
        matchSpan = null;
        if (!cr.HasRegexCondition || !allowPath || budget == null)
        {
            bool ok = cr.Match(processName, rawExePath, normPath, out matchSpan, out bool timedOut, allowDisabled, allowPath);
            if (timedOut && cr.RegexTimeoutTripped) onTripped?.Invoke(cr);
            return ok;
        }

        if (cr.RegexTimeoutTripped) return false;
        // Budget already exhausted by an earlier culprit rule: skip remaining regexes for this frame ONLY
        // without falsely tripping innocent rules.
        if (budget.Exhausted)
            return false;

        long t0 = Stopwatch.GetTimestamp();
        bool matched = cr.Match(processName, rawExePath, normPath, out matchSpan, out bool to, allowDisabled, allowPath);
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
    /// Under pure First-Match Wins with retired PassThrough, an empty permanent rule is a valid whitelist;
    /// returns an empty map (kept for API compatibility with dry-run callers).
    /// </summary>
    public static Dictionary<string, string> ComputeStaticHollowWarnings(CompiledGovernanceRuleSet compiled) =>
        new(StringComparer.OrdinalIgnoreCase);

    public static bool StaticallyCovers(CompiledRule upper, CompiledRule lower)
    {
        if (!upper.IsActive || !lower.IsActive) return false;
        if (upper.IsCatchAll) return true;

        for (int i = 0; i < upper.Conditions.Length; i++)
        {
            var uc = upper.Conditions[i];
            if (uc.IsCatchAll) return true;
            for (int j = 0; j < lower.Conditions.Length; j++)
            {
                if (ConditionCovers(uc, lower.Conditions[j]))
                    return true;
            }
        }
        return false;
    }

    private static bool ConditionCovers(CompiledCondition upper, CompiledCondition lower)
    {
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
            string fileName = lower.PathFileName ?? Path.GetFileName(lower.RawPattern);
            return upper.Match(fileName, lower.RawPattern, lower.NormalizedPattern, out _, out _);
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
