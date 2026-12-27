using System.Globalization;
using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;

namespace CoreSpec.Control;

/// <summary>
/// Single authoritative matcher for all governance rules (Permanent / Limiter / Watchdog).
/// Implements canonical forward-slash path normalization, linear-time path_glob matching,
/// and .NET 6 four-layer ReDoS defense for regex rules.
/// </summary>
public static class GovernanceRuleMatcher
{
    public const int MaxExtraMatches = 31;
    public const int MaxGlobPatternLength = 260;
    public const int MaxRegexPatternLength = 256;
    public const int MaxExplicitRepeat = 200;
    public const int RegexTimeoutMs = 20;
    public const int ConsecutiveTimeoutTripThreshold = 3;
    public const double FrameRegexBudgetMs = 50.0;
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(RegexTimeoutMs);

    public static readonly string[] SupportedMatchModes =
        { "name", "wildcard", "path", "dir", "path_glob", "regex" };

    /// <summary>
    /// Normalizes a Windows/NT executable path into the single canonical forward-slash form:
    /// trims whitespace, strips \\?\ or \??\ prefix, converts \ to /, collapses consecutive /.
    /// </summary>
    public static string NormalizePathForMatch(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return "";
        ReadOnlySpan<char> span = rawPath.AsSpan().Trim();
        if (span.StartsWith(@"\\?\".AsSpan(), StringComparison.Ordinal) ||
            span.StartsWith(@"\??\".AsSpan(), StringComparison.Ordinal))
        {
            span = span[4..];
            if (span.StartsWith("UNC\\".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                span = span[3..]; // keep leading separator
            }
        }

        var sb = new StringBuilder(span.Length);
        bool prevSlash = false;
        for (int i = 0; i < span.Length; i++)
        {
            char ch = span[i] == '\\' ? '/' : span[i];
            if (ch == '/')
            {
                if (prevSlash) continue;
                prevSlash = true;
            }
            else
            {
                prevSlash = false;
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    public static bool RequiresPath(string? matchMode) =>
        matchMode != null && (
            matchMode.Equals("path", StringComparison.OrdinalIgnoreCase) ||
            matchMode.Equals("dir", StringComparison.OrdinalIgnoreCase) ||
            matchMode.Equals("path_glob", StringComparison.OrdinalIgnoreCase) ||
            matchMode.Equals("regex", StringComparison.OrdinalIgnoreCase));

    public static bool IsCatchAllRule(GovernanceRule rule)
    {
        if (rule == null) return false;
        foreach (var (mode, pattern) in rule.GetAllMatches())
        {
            if (IsCatchAll(mode, pattern)) return true;
        }
        return false;
    }

    public static string FormatPatternLabel(GovernanceRule rule)
    {
        if (rule == null) return "";
        int extraCount = rule.ExtraMatches?.Count(e => e != null && !string.IsNullOrWhiteSpace(e.Pattern)) ?? 0;
        return extraCount > 0 ? $"{rule.Pattern} (+{extraCount})" : (rule.Pattern ?? "");
    }

    public static string FormatRuleDisplayName(GovernanceRule rule)
    {
        if (rule == null) return "";
        string note = (rule.Note ?? "").Trim();
        return note.Length > 0 ? note : FormatPatternLabel(rule);
    }

    public static bool IsCatchAll(string? matchMode, string? pattern)
    {
        if (string.IsNullOrWhiteSpace(matchMode) || string.IsNullOrWhiteSpace(pattern)) return false;
        string mode = matchMode.Trim().ToLowerInvariant();
        string p = pattern.Trim();
        switch (mode)
        {
            case "wildcard":
            {
                // Matches "*", "**", "*.*", "**.*", etc. (aligned with frontend /^[*]+(?:\.[*]+)?$/).
                string[] parts = p.Split('.');
                return parts.Length is 1 or 2 && parts.All(seg => seg.Length > 0 && seg.All(ch => ch == '*'));
            }
            case "path_glob":
            {
                string norm = NormalizeGlobPattern(p);
                if (norm.Length == 0) return false;
                if (norm.All(ch => ch == '*')) return true;
                // Catch common wildcard-all forms such as "*.*", "*/*", "**/*".
                return norm is "*.*" or "*/*" or "**/*" ||
                    norm.Split('/', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } segs &&
                    segs.All(seg => seg is "*" or "**" or "*.*" || seg.All(ch => ch == '*'));
            }
            case "regex":
            {
                // Strip optional leading inline option flags like (?i) or (?-i)
                string core = p;
                while (core.StartsWith("(?") && core.IndexOf(')') is int close and > 2)
                {
                    bool allFlag = true;
                    for (int i = 2; i < close; i++)
                    {
                        char c = core[i];
                        if ("imnsx-".IndexOf(c) < 0) { allFlag = false; break; }
                    }
                    if (!allFlag) break;
                    core = core[(close + 1)..].Trim();
                }
                return core is ".*" or "^.*$" or ".+" or "^.+$" or "^.*" or ".*$" or "^.+" or ".+$";
            }
            default:
                return false;
        }
    }

    public static string NormalizeGlobPattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return "";
        ReadOnlySpan<char> span = pattern.AsSpan().Trim();
        var sb = new StringBuilder(span.Length);
        bool prevSlash = false;
        for (int i = 0; i < span.Length; i++)
        {
            char ch = span[i] == '\\' ? '/' : span[i];
            if (ch == '/')
            {
                if (prevSlash) continue;
                prevSlash = true;
            }
            else
            {
                prevSlash = false;
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    public static bool IsDriveAnchoredPath(string normalized) =>
        normalized.Length >= 3 && char.IsLetter(normalized[0]) && normalized[1] == ':' && normalized[2] == '/';

    public static string BuildEffectiveGlobPattern(string normalizedGlob)
    {
        if (string.IsNullOrEmpty(normalizedGlob)) return "";
        if (!normalizedGlob.Contains('*') && !normalizedGlob.Contains('?'))
            return normalizedGlob;
        if (IsDriveAnchoredPath(normalizedGlob) || normalizedGlob[0] == '*')
            return normalizedGlob;
        return "*" + normalizedGlob;
    }

    /// <summary>
    /// Validates a matchMode + pattern pair (including L1 static ReDoS pre-check for regex).
    /// Returns normalized pattern for storage when valid, plus non-blocking warnings and hints.
    /// </summary>
    public static bool ValidatePattern(
        string? rawMatchMode,
        string? rawPattern,
        out string normalizedMode,
        out string normalizedPattern,
        out string? error,
        out string[] warnings,
        out string? normalizedPatternHint,
        out Regex? compiledRegex)
    {
        normalizedMode = rawMatchMode?.Trim().ToLowerInvariant() ?? "";
        normalizedPattern = rawPattern?.Trim() ?? "";
        error = null;
        warnings = Array.Empty<string>();
        normalizedPatternHint = null;
        compiledRegex = null;

        if (!SupportedMatchModes.Contains(normalizedMode))
        {
            error = "不支持的治理规则匹配方式。";
            return false;
        }

        switch (normalizedMode)
        {
            case "path":
                try
                {
                    normalizedPattern = GovernanceStore.FullExePath(normalizedPattern);
                    return true;
                }
                catch (ArgumentException ex)
                {
                    error = ex.Message;
                    return false;
                }

            case "dir":
                try
                {
                    normalizedPattern = GovernanceStore.FullDirPath(normalizedPattern);
                    return true;
                }
                catch (ArgumentException ex)
                {
                    error = ex.Message;
                    return false;
                }

            case "name":
            case "wildcard":
                if (normalizedPattern.Length is 0 or > MaxGlobPatternLength ||
                    normalizedPattern.Any(char.IsControl) ||
                    normalizedPattern.IndexOfAny(new[] { '\\', '/', ':', '"' }) >= 0 ||
                    (normalizedMode == "name" && normalizedPattern.IndexOfAny(new[] { '*', '?' }) >= 0))
                {
                    error = "进程匹配条件无效。";
                    return false;
                }
                return true;

            case "path_glob":
            {
                if (normalizedPattern.Length is 0 or > MaxGlobPatternLength ||
                    normalizedPattern.Any(char.IsControl) ||
                    normalizedPattern.Contains('"'))
                {
                    error = "部分路径/通配模式无效（须非空、不超过 260 字符且不含控制字符或引号）。";
                    return false;
                }
                string norm = NormalizeGlobPattern(normalizedPattern);
                if (norm.Length == 0)
                {
                    error = "部分路径/通配模式不能为空。";
                    return false;
                }
                if (!string.Equals(norm, normalizedPattern, StringComparison.Ordinal))
                    normalizedPatternHint = norm;
                return true;
            }

            case "regex":
            {
                if (normalizedPattern.Length == 0)
                {
                    error = "正则表达式不能为空。";
                    return false;
                }
                if (normalizedPattern.Length > MaxRegexPatternLength)
                {
                    error = $"正则表达式长度不能超过 {MaxRegexPatternLength} 个字符。";
                    return false;
                }
                if (normalizedPattern.Any(char.IsControl))
                {
                    error = "正则表达式不能包含控制字符。";
                    return false;
                }
                if (CheckReDoSRisk(normalizedPattern, out string? riskReason))
                {
                    error = riskReason;
                    return false;
                }
                var warnList = new List<string>();
                if (DetectPathBackslashHint(normalizedPattern, out string? slashHint))
                {
                    warnList.Add("路径正则匹配目标已统一为正斜杠路径（如 C:/Games/app.exe），检测到反斜杠，建议转为 /。");
                    normalizedPatternHint = slashHint;
                }
                warnings = warnList.ToArray();
                try
                {
                    compiledRegex = new Regex(
                        normalizedPattern,
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
                        RegexTimeout);
                    return true;
                }
                catch (ArgumentException ex)
                {
                    error = $"正则表达式语法无效：{ex.Message}";
                    return false;
                }
            }

            default:
                error = "不支持的治理规则匹配方式。";
                return false;
        }
    }

    /// <summary>
    /// L1 static ReDoS pre-check: rejects nested quantifier groups, overlapping repetition branches,
    /// and huge explicit repeat counts (> 200).
    /// </summary>
    public static bool CheckReDoSRisk(string pattern, out string? reason)
    {
        reason = null;
        var groupStack = new Stack<GroupState>();
        bool inCharClass = false;

        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '\\')
            {
                i++; // skip escaped char
                continue;
            }
            if (inCharClass)
            {
                if (c == ']') inCharClass = false;
                continue;
            }
            if (c == '[')
            {
                inCharClass = true;
                // Leading ']' right after '[' or '[^' is a literal character inside the class.
                if (i + 1 < pattern.Length && pattern[i + 1] == '^') i++;
                if (i + 1 < pattern.Length && pattern[i + 1] == ']') i++;
                continue;
            }
            if (c == '(')
            {
                int contentStart = i + 1;
                if (contentStart < pattern.Length && pattern[contentStart] == '?')
                {
                    if (contentStart + 1 < pattern.Length)
                    {
                        char next = pattern[contentStart + 1];
                        if (next == ':' || next == '=' || next == '!' || next == '>')
                        {
                            contentStart += 2;
                        }
                        else if (next == '<' && contentStart + 2 < pattern.Length)
                        {
                            char afterLt = pattern[contentStart + 2];
                            if (afterLt == '=' || afterLt == '!')
                            {
                                contentStart += 3;
                            }
                            else
                            {
                                // Named capturing group (?<name>...)
                                int gt = pattern.IndexOf('>', contentStart + 2);
                                if (gt > contentStart + 2) contentStart = gt + 1;
                            }
                        }
                        else
                        {
                            // Inline-option non-capturing group like (?i:...) or (?-imn:...)
                            int k = contentStart + 1;
                            while (k < pattern.Length && "imnsx-".IndexOf(pattern[k]) >= 0) k++;
                            if (k < pattern.Length && pattern[k] == ':')
                                contentStart = k + 1;
                        }
                    }
                }
                groupStack.Push(new GroupState(i, contentStart));
                if (contentStart > i + 1) i = contentStart - 1;
                continue;
            }
            if (c == '|')
            {
                if (groupStack.Count > 0)
                {
                    var top = groupStack.Peek();
                    top.RecordBranchEnd(pattern, i);
                    top.HasAlternation = true;
                }
                continue;
            }
            if (c == ')')
            {
                if (groupStack.Count == 0) continue; // syntax error will be caught by Regex ctor
                var closed = groupStack.Pop();
                closed.RecordBranchEnd(pattern, i);

                bool outerRepeats = TryParseQuantifierAfter(pattern, i + 1, out int quantEnd, out bool isUnboundedOrMulti, out bool hugeRepeat);
                if (hugeRepeat)
                {
                    reason = $"正则表达式包含过大的显式重复次数（上限 {MaxExplicitRepeat}），存在回溯风险。";
                    return true;
                }
                if (outerRepeats && isUnboundedOrMulti)
                {
                    if (closed.HasMultiQuantifier)
                    {
                        reason = "正则表达式包含嵌套重复量词分组（如 (.+)+ 或 (\\w*)*），存在灾难性回溯风险。";
                        return true;
                    }
                    if (closed.HasAlternation && HasOverlappingAlternation(closed.Branches))
                    {
                        reason = "正则表达式包含重叠交替分支的重复分组（如 (a|aa)+），存在指数级回溯风险。";
                        return true;
                    }
                }

                if (groupStack.Count > 0)
                {
                    var parent = groupStack.Peek();
                    if (closed.HasMultiQuantifier || (outerRepeats && isUnboundedOrMulti))
                        parent.HasMultiQuantifier = true;
                }

                if (outerRepeats) i = quantEnd;
                continue;
            }
            if (c is '*' or '+')
            {
                if (groupStack.Count > 0) groupStack.Peek().HasMultiQuantifier = true;
                // skip optional lazy '?'
                if (i + 1 < pattern.Length && pattern[i + 1] == '?') i++;
                continue;
            }
            if (c == '{')
            {
                if (TryParseBraceQuantifier(pattern, i, out int endIdx, out bool isMulti, out bool huge))
                {
                    if (huge)
                    {
                        reason = $"正则表达式包含过大的显式重复次数（上限 {MaxExplicitRepeat}），存在回溯风险。";
                        return true;
                    }
                    if (isMulti && groupStack.Count > 0) groupStack.Peek().HasMultiQuantifier = true;
                    i = endIdx;
                }
            }
        }
        return false;
    }

    private sealed class GroupState
    {
        public int OpenIndex;
        public int BranchStart;
        public bool HasMultiQuantifier;
        public bool HasAlternation;
        public List<string> Branches = new();

        public GroupState(int openIndex, int contentStart)
        {
            OpenIndex = openIndex;
            BranchStart = contentStart;
        }

        public void RecordBranchEnd(string pattern, int endIdx)
        {
            if (endIdx >= BranchStart && BranchStart <= pattern.Length)
                Branches.Add(pattern[BranchStart..endIdx]);
            BranchStart = endIdx + 1;
        }
    }

    private static bool TryParseQuantifierAfter(string pattern, int idx, out int endIdx, out bool isUnboundedOrMulti, out bool hugeRepeat)
    {
        endIdx = idx - 1;
        isUnboundedOrMulti = false;
        hugeRepeat = false;
        if (idx >= pattern.Length) return false;
        char c = pattern[idx];
        if (c is '*' or '+')
        {
            isUnboundedOrMulti = true;
            endIdx = idx;
            if (endIdx + 1 < pattern.Length && pattern[endIdx + 1] == '?') endIdx++;
            return true;
        }
        if (c == '?')
        {
            endIdx = idx;
            if (endIdx + 1 < pattern.Length && pattern[endIdx + 1] == '?') endIdx++;
            return true;
        }
        if (c == '{')
            return TryParseBraceQuantifier(pattern, idx, out endIdx, out isUnboundedOrMulti, out hugeRepeat);
        return false;
    }

    private static bool TryParseBraceQuantifier(string pattern, int start, out int endIdx, out bool isMulti, out bool huge)
    {
        endIdx = start;
        isMulti = false;
        huge = false;
        int close = pattern.IndexOf('}', start + 1);
        if (close < 0 || close - start > 24) return false;
        string inside = pattern[(start + 1)..close];
        if (inside.Length == 0) return false;
        int comma = inside.IndexOf(',');
        if (comma < 0)
        {
            if (!int.TryParse(inside, NumberStyles.None, CultureInfo.InvariantCulture, out int exact)) return false;
            if (exact > MaxExplicitRepeat) huge = true;
            isMulti = exact > 1;
        }
        else
        {
            string left = inside[..comma];
            string right = inside[(comma + 1)..];
            int min = 0;
            if (left.Length > 0)
            {
                if (!int.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out min)) return false;
                if (min > MaxExplicitRepeat) huge = true;
            }
            if (right.Length == 0)
            {
                isMulti = true; // {m,} is unbounded
            }
            else
            {
                if (!int.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out int max)) return false;
                if (max > MaxExplicitRepeat) huge = true;
                isMulti = max > 1;
            }
        }
        endIdx = close;
        if (endIdx + 1 < pattern.Length && pattern[endIdx + 1] == '?') endIdx++;
        return true;
    }

    private static bool HasOverlappingAlternation(List<string> branches)
    {
        if (branches.Count < 2) return false;
        for (int i = 0; i < branches.Count; i++)
        {
            string a = branches[i].Trim();
            if (a.Length == 0) return true; // empty branch in repeated alternation e.g. (a|)+
            for (int j = i + 1; j < branches.Count; j++)
            {
                string b = branches[j].Trim();
                if (b.Length == 0) return true;
                if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
                // Simple prefix/substring overlap like (a|aa)+ or (ab|a)+
                if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) ||
                    b.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                    return true;
                // Wildcard/broad class overlap like (.|a)+ or (\w|[a-z])+
                if (a.Contains('.') || b.Contains('.') ||
                    (a.Contains(@"\w") && (b.Contains('[') || b.Contains(@"\w") || b.Any(char.IsLetterOrDigit))) ||
                    (b.Contains(@"\w") && (a.Contains('[') || a.Contains(@"\w") || a.Any(char.IsLetterOrDigit))))
                    return true;
            }
        }
        return false;
    }

    private static bool IsLikelyPathBackslash(string pattern, int slashIdx)
    {
        if (slashIdx + 1 >= pattern.Length) return false;
        char next = pattern[slashIdx + 1];
        // Escaped backslash (\\) or drive-letter backslash (C:\...) is always path-like in path regexes
        if (next == '\\') return true;
        if (slashIdx > 0 && pattern[slashIdx - 1] == ':') return true;
        // Standard regex punctuation escapes (\., \*, \+, \?, \^, \$, \(, \), \[, \], \{, \}, \|, \/) are never path separators
        if (".*+?^$()[]{}|/".IndexOf(next) >= 0) return false;
        // Backreferences \0-\9 are regex escapes
        if (next >= '0' && next <= '9') return false;
        // \p{...} / \P{...} / \k<...> are regex only when followed by their delimiter; \Program, \path, \kernel are path segments
        if (next is 'p' or 'P')
            return !(slashIdx + 2 < pattern.Length && pattern[slashIdx + 2] == '{');
        if (next == 'k')
            return !(slashIdx + 2 < pattern.Length && pattern[slashIdx + 2] is '<' or '\'');
        // \uXXXX / \xXX are regex only when followed by valid hex digits
        if (next == 'u')
            return !(slashIdx + 5 < pattern.Length && IsHex(pattern[slashIdx + 2]) && IsHex(pattern[slashIdx + 3]) &&
                     IsHex(pattern[slashIdx + 4]) && IsHex(pattern[slashIdx + 5]));
        if (next == 'x')
            return !(slashIdx + 3 < pattern.Length && IsHex(pattern[slashIdx + 2]) && IsHex(pattern[slashIdx + 3]));

        bool followedByAsciiLetter = slashIdx + 2 < pattern.Length && IsAsciiLetter(pattern[slashIdx + 2]);
        bool followedByAlphaNum = slashIdx + 2 < pattern.Length && (IsAsciiLetter(pattern[slashIdx + 2]) || char.IsDigit(pattern[slashIdx + 2]));
        // Word boundary \b: treat as path segment (\bin\..., \build/...) when followed by a word and another separator, not paired \bword\b
        if (next == 'b')
        {
            if (!followedByAlphaNum) return false;
            int k = slashIdx + 2;
            while (k < pattern.Length && (IsAsciiLetter(pattern[k]) || char.IsDigit(pattern[k]) || pattern[k] is '_' or '-' or ' '))
                k++;
            if (k + 1 < pattern.Length && pattern[k] == '\\' && pattern[k + 1] == 'b' &&
                !(k + 2 < pattern.Length && IsAsciiLetter(pattern[k + 2])))
                return false; // paired \bword\b
            return true;
        }
        // Character classes \d/\w/\s followed by ASCII letters (e.g. \data, \windows, \steam) are Windows path segments;
        // \D/\W/\S/\B/\A/\Z/\z/\G/\n/\r/\t/\f/\a/\e/\v/\c followed by letter or digit (e.g. \Steam, \tools, \v1, \appdata) are path segments.
        if (next is 'd' or 'w' or 's')
            return followedByAsciiLetter;
        if ("DWSBAZzGnrtfaevc".IndexOf(next) >= 0)
            return followedByAlphaNum;

        // Anything else after \ (e.g. \Games, \Users, \MyApp, non-ASCII \游戏) is not a valid .NET escape -> path separator
        return true;
    }

    private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
    private static bool IsHex(char c) => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static bool DetectPathBackslashHint(string pattern, out string? hint)
    {
        hint = null;
        if (!pattern.Contains('\\')) return false;

        var sb = new StringBuilder(pattern.Length);
        bool inCharClass = false;
        bool anyConverted = false;

        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (inCharClass)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < pattern.Length) { sb.Append(pattern[++i]); }
                else if (c == ']') inCharClass = false;
                continue;
            }
            if (c == '[')
            {
                inCharClass = true;
                sb.Append(c);
                continue;
            }
            if (c == '\\' && i + 1 < pattern.Length)
            {
                char next = pattern[i + 1];
                if (IsLikelyPathBackslash(pattern, i))
                {
                    anyConverted = true;
                    sb.Append('/');
                    if (next == '\\') i++; // collapse \\ into /
                    continue;
                }
                sb.Append(c);
                sb.Append(next);
                i++;
                continue;
            }
            sb.Append(c);
        }

        if (!anyConverted) return false;
        hint = sb.ToString();
        return true;
    }

    /// <summary>
    /// Linear-time O(N + M) case-insensitive path_glob matching following the frozen spec semantics.
    /// </summary>
    public static bool MatchPathGlob(string normalizedPath, string normalizedGlobPattern, out int[]? matchSpan)
    {
        matchSpan = null;
        if (string.IsNullOrEmpty(normalizedPath) || string.IsNullOrEmpty(normalizedGlobPattern))
            return false;

        if (!normalizedGlobPattern.Contains('*') && !normalizedGlobPattern.Contains('?'))
        {
            int idx = normalizedPath.IndexOf(normalizedGlobPattern, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            matchSpan = new[] { idx, normalizedGlobPattern.Length };
            return true;
        }

        string eff = BuildEffectiveGlobPattern(normalizedGlobPattern);
        return MatchWildcardLinear(normalizedPath, eff, out matchSpan);
    }

    private static bool MatchWildcardLinear(string text, string pattern, out int[]? matchSpan)
    {
        matchSpan = null;
        int t = 0, p = 0;
        int starIdx = -1, matchIdx = 0;
        int firstNonStarPos = -1, lastNonStarEnd = -1;
        bool leadingStar = pattern.Length > 0 && pattern[0] == '*';

        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' ||
                char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t])))
            {
                if (firstNonStarPos < 0) firstNonStarPos = t;
                lastNonStarEnd = t + 1;
                t++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                starIdx = p++;
                matchIdx = t;
            }
            else if (starIdx != -1)
            {
                p = starIdx + 1;
                matchIdx++;
                t = matchIdx;
                if (leadingStar && starIdx == 0)
                {
                    firstNonStarPos = -1;
                    lastNonStarEnd = -1;
                }
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*') p++;
        if (p != pattern.Length) return false;

        if (firstNonStarPos >= 0 && lastNonStarEnd > firstNonStarPos)
            matchSpan = new[] { firstNonStarPos, lastNonStarEnd - firstNonStarPos };
        else
            matchSpan = new[] { 0, text.Length };
        return true;
    }

    public static CompiledGovernanceRuleSet Compile(GovernanceConfig config) =>
        new(config);

    public static bool MatchDirect(
        string matchMode,
        string pattern,
        Regex? compiledRegex,
        string processName,
        string? rawExePath,
        string? normalizedPath,
        out int[]? matchSpan,
        out bool timedOut)
    {
        matchSpan = null;
        timedOut = false;
        if (string.IsNullOrEmpty(pattern)) return false;

        switch (matchMode.ToLowerInvariant())
        {
            case "name":
                return string.Equals(pattern, processName, StringComparison.OrdinalIgnoreCase);

            case "wildcard":
                return FileSystemName.MatchesSimpleExpression(pattern, processName, ignoreCase: true);

            case "path":
            {
                string normTarget = normalizedPath ?? NormalizePathForMatch(rawExePath);
                if (normTarget.Length == 0) return false;
                string normPat = NormalizePathForMatch(pattern);
                if (!string.Equals(normPat, normTarget, StringComparison.OrdinalIgnoreCase)) return false;
                matchSpan = new[] { 0, normTarget.Length };
                return true;
            }

            case "dir":
            {
                string normTarget = normalizedPath ?? NormalizePathForMatch(rawExePath);
                if (normTarget.Length == 0) return false;
                string normDir = NormalizePathForMatch(pattern);
                if (normDir.Length == 0) return false;
                string prefix = normDir.EndsWith('/') ? normDir : normDir + "/";
                if (!normTarget.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
                matchSpan = new[] { 0, prefix.Length };
                return true;
            }

            case "path_glob":
            {
                string normTarget = normalizedPath ?? NormalizePathForMatch(rawExePath);
                if (normTarget.Length == 0) return false;
                string normPat = NormalizeGlobPattern(pattern);
                return MatchPathGlob(normTarget, normPat, out matchSpan);
            }

            case "regex":
            {
                string normTarget = normalizedPath ?? NormalizePathForMatch(rawExePath);
                if (normTarget.Length == 0 || compiledRegex == null) return false;
                try
                {
                    var m = compiledRegex.Match(normTarget);
                    if (!m.Success) return false;
                    matchSpan = new[] { m.Index, m.Length };
                    return true;
                }
                catch (RegexMatchTimeoutException)
                {
                    timedOut = true;
                    return false;
                }
            }

            default:
                return false;
        }
    }
}

public sealed class CompiledCondition
{
    public string MatchMode { get; }
    public string RawPattern { get; }
    public string NormalizedPattern { get; }
    public string DirPrefix { get; }
    public string EffectiveGlobPattern { get; }
    public string? PathFileName { get; }
    public Regex? CompiledRegex { get; private set; }
    internal void OverrideRegexForTest(Regex rx) => CompiledRegex = rx;
    public bool IsPathBased { get; }
    public bool IsCatchAll { get; }

    private int _consecutiveTimeouts;
    private volatile bool _regexTimeoutTripped;

    public bool RegexTimeoutTripped => _regexTimeoutTripped;

    public CompiledCondition(string? matchMode, string? rawPattern, bool isQuarantined)
    {
        MatchMode = (matchMode ?? "name").Trim().ToLowerInvariant();
        RawPattern = rawPattern ?? "";
        IsPathBased = GovernanceRuleMatcher.RequiresPath(MatchMode);
        IsCatchAll = GovernanceRuleMatcher.IsCatchAll(MatchMode, RawPattern);
        NormalizedPattern = "";
        DirPrefix = "";
        EffectiveGlobPattern = "";

        if (isQuarantined) return;

        switch (MatchMode)
        {
            case "path":
                NormalizedPattern = GovernanceRuleMatcher.NormalizePathForMatch(RawPattern);
                PathFileName = Path.GetFileName(RawPattern);
                break;
            case "dir":
                NormalizedPattern = GovernanceRuleMatcher.NormalizePathForMatch(RawPattern);
                DirPrefix = NormalizedPattern.Length == 0
                    ? ""
                    : (NormalizedPattern.EndsWith('/') ? NormalizedPattern : NormalizedPattern + "/");
                break;
            case "path_glob":
                NormalizedPattern = GovernanceRuleMatcher.NormalizeGlobPattern(RawPattern);
                EffectiveGlobPattern = GovernanceRuleMatcher.BuildEffectiveGlobPattern(NormalizedPattern);
                break;
            case "regex":
                NormalizedPattern = RawPattern;
                if (GovernanceRuleMatcher.ValidatePattern("regex", RawPattern, out _, out _, out _, out _, out _, out var rx))
                    CompiledRegex = rx;
                break;
            default:
                NormalizedPattern = RawPattern;
                break;
        }
    }

    public bool Match(string processName, string? rawExePath, string? normalizedPath,
        out int[]? matchSpan, out bool timedOut)
    {
        matchSpan = null;
        timedOut = false;
        if (MatchMode == "regex" && _regexTimeoutTripped) return false;

        switch (MatchMode)
        {
            case "name":
                return string.Equals(NormalizedPattern, processName, StringComparison.OrdinalIgnoreCase);

            case "wildcard":
                return FileSystemName.MatchesSimpleExpression(NormalizedPattern, processName, ignoreCase: true);

            case "path":
            {
                string normTarget = normalizedPath ?? GovernanceRuleMatcher.NormalizePathForMatch(rawExePath);
                if (normTarget.Length == 0 || NormalizedPattern.Length == 0) return false;
                if (!string.Equals(NormalizedPattern, normTarget, StringComparison.OrdinalIgnoreCase)) return false;
                matchSpan = new[] { 0, normTarget.Length };
                return true;
            }

            case "dir":
            {
                string normTarget = normalizedPath ?? GovernanceRuleMatcher.NormalizePathForMatch(rawExePath);
                if (normTarget.Length == 0 || DirPrefix.Length == 0) return false;
                if (!normTarget.StartsWith(DirPrefix, StringComparison.OrdinalIgnoreCase)) return false;
                matchSpan = new[] { 0, DirPrefix.Length };
                return true;
            }

            case "path_glob":
            {
                string normTarget = normalizedPath ?? GovernanceRuleMatcher.NormalizePathForMatch(rawExePath);
                if (normTarget.Length == 0) return false;
                return GovernanceRuleMatcher.MatchPathGlob(normTarget, NormalizedPattern, out matchSpan);
            }

            case "regex":
            {
                string normTarget = normalizedPath ?? GovernanceRuleMatcher.NormalizePathForMatch(rawExePath);
                if (normTarget.Length == 0 || CompiledRegex == null) return false;
                try
                {
                    var m = CompiledRegex.Match(normTarget);
                    Interlocked.Exchange(ref _consecutiveTimeouts, 0);
                    if (!m.Success) return false;
                    matchSpan = new[] { m.Index, m.Length };
                    return true;
                }
                catch (RegexMatchTimeoutException)
                {
                    timedOut = true;
                    if (Interlocked.Increment(ref _consecutiveTimeouts) >= GovernanceRuleMatcher.ConsecutiveTimeoutTripThreshold)
                        _regexTimeoutTripped = true;
                    return false;
                }
            }

            default:
                return false;
        }
    }

    public void TripRegexTimeout() => _regexTimeoutTripped = true;
}

public sealed class CompiledRule
{
    public GovernanceRule Rule { get; }
    public string Kind { get; }
    /// <summary>True 1-based slot index inside its configuration list.</summary>
    public int Rank { get; }
    public CompiledCondition[] Conditions { get; }
    public string MatchMode => Conditions[0].MatchMode;
    public string NormalizedPattern => Conditions[0].NormalizedPattern;
    public string DirPrefix => Conditions[0].DirPrefix;
    public string EffectiveGlobPattern => Conditions[0].EffectiveGlobPattern;
    public string? PathFileName => Conditions[0].PathFileName;
    public Regex? CompiledRegex => Conditions[0].CompiledRegex;
    internal void OverrideRegexForTest(Regex rx) => Conditions[0].OverrideRegexForTest(rx);
    public bool IsQuarantined => Rule.IsQuarantined;
    public bool IsActive => Rule.Enabled && !Rule.IsQuarantined;
    public bool HasPathCondition { get; }
    public bool HasNonPathCondition { get; }
    public bool HasRegexCondition { get; }
    public bool IsPathBased => HasPathCondition;
    public bool IsCatchAll { get; }

    private volatile bool _regexTimeoutTripped;
    private int _tripLogged;

    public bool RegexTimeoutTripped => _regexTimeoutTripped || Conditions.Any(c => c.RegexTimeoutTripped);

    public CompiledRule(GovernanceRule rule, string kind, int rank)
    {
        Rule = rule;
        Kind = kind;
        Rank = rank;

        var list = new List<CompiledCondition>(1 + (rule.ExtraMatches?.Count ?? 0));
        foreach (var (mode, pat) in rule.GetAllMatches())
            list.Add(new CompiledCondition(mode, pat, rule.IsQuarantined));
        Conditions = list.ToArray();

        HasPathCondition = Conditions.Any(c => c.IsPathBased);
        HasNonPathCondition = Conditions.Any(c => !c.IsPathBased);
        HasRegexCondition = Conditions.Any(c => c.MatchMode == "regex");
        IsCatchAll = Conditions.Any(c => c.IsCatchAll);
    }

    public bool Match(string processName, string? rawExePath, string? normalizedPath,
        out int[]? matchSpan, out bool timedOut, bool allowDisabled = false, bool allowPath = true)
    {
        matchSpan = null;
        timedOut = false;
        if (IsQuarantined || (!allowDisabled && !Rule.Enabled) || RegexTimeoutTripped) return false;

        for (int i = 0; i < Conditions.Length; i++)
        {
            var cond = Conditions[i];
            if (!allowPath && cond.IsPathBased) continue;
            if (cond.Match(processName, rawExePath, normalizedPath, out var span, out bool condTo))
            {
                matchSpan = span;
                return true;
            }
            if (condTo) timedOut = true;
        }
        return false;
    }

    public void TripRegexTimeout() => _regexTimeoutTripped = true;

    public bool TryClaimTripLog() => Interlocked.CompareExchange(ref _tripLogged, 1, 0) == 0;
}

public sealed class CompiledGovernanceRuleSet
{
    public GovernanceConfig Config { get; }
    public CompiledRule[] Rules { get; }
    public CompiledRule[] Limiters { get; }
    public CompiledRule[] Watchdogs { get; }
    public CompiledRule[] AllActiveRules { get; }
    public HashSet<string> ActiveExactPathNames { get; }
    public HashSet<string> ActiveKeepRunningPathFileNames { get; }
    public string[] ActiveDirPrefixes { get; }
    public CompiledRule[] ActiveGlobOrRegexRules { get; }
    public bool HasEnabledPathRules { get; }
    public bool HasEnabledRegexRules { get; }
    public bool HasAggregateOrInstanceCountRules { get; }
    public bool HasEnabledForceScopeRules { get; }
    public bool HasEnabledForceScopePathRules { get; }
    public HashSet<string> ForceExactPathNames { get; }
    public string[] ForceDirPrefixes { get; }
    public CompiledRule[] ForceGlobOrRegexRules { get; }

    public CompiledGovernanceRuleSet(GovernanceConfig config)
    {
        Config = config;
        Rules = config.Rules.Select((r, i) => new CompiledRule(r, "Rule", i + 1)).ToArray();
        Limiters = config.CpuLimiterRules.Select((r, i) => new CompiledRule(r, "Limiter", i + 1)).ToArray();
        Watchdogs = config.WatchdogRules.Select((r, i) => new CompiledRule(r, "Watchdog", i + 1)).ToArray();
        AllActiveRules = Rules.Concat(Limiters).Concat(Watchdogs).Where(r => r.IsActive).ToArray();

        ActiveExactPathNames = AllActiveRules
            .SelectMany(r => r.Conditions)
            .Where(c => c.MatchMode == "path" && !string.IsNullOrEmpty(c.PathFileName))
            .Select(c => c.PathFileName!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // R18-A: Include KeepRunningPath file names for path-based KeepRunning rules so another process
        // with the same image name in a different directory always gets its verified path queried instead of
        // leaving row.Path == null and causing KeepRunning to falsely treat the target as alive.
        ActiveKeepRunningPathFileNames = Rules
            .Where(r => r.IsActive && r.HasPathCondition && r.Rule is ProcessRule { KeepRunning: true } pr && !string.IsNullOrEmpty(pr.KeepRunningPath))
            .Select(r => Path.GetFileName(((ProcessRule)r.Rule).KeepRunningPath))
            .Where(name => !string.IsNullOrEmpty(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        ActiveDirPrefixes = AllActiveRules
            .SelectMany(r => r.Conditions)
            .Where(c => c.MatchMode == "dir" && !string.IsNullOrEmpty(c.DirPrefix))
            .Select(c => c.DirPrefix)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        ActiveGlobOrRegexRules = AllActiveRules
            .Where(r => r.Conditions.Any(c => c.MatchMode is "path_glob" or "regex"))
            .ToArray();

        var activeForceRules = Rules
            .Where(r => r.IsActive && r.Rule is ProcessRule { ForceScope: true })
            .ToArray();
        HasEnabledForceScopeRules = activeForceRules.Length > 0;
        HasEnabledForceScopePathRules = activeForceRules.Any(r => r.HasPathCondition);
        ForceExactPathNames = activeForceRules
            .SelectMany(r => r.Conditions)
            .Where(c => c.MatchMode == "path" && !string.IsNullOrEmpty(c.PathFileName))
            .Select(c => c.PathFileName!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        ForceDirPrefixes = activeForceRules
            .SelectMany(r => r.Conditions)
            .Where(c => c.MatchMode == "dir" && !string.IsNullOrEmpty(c.DirPrefix))
            .Select(c => c.DirPrefix)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        ForceGlobOrRegexRules = activeForceRules
            .Where(r => r.Conditions.Any(c => c.MatchMode is "path_glob" or "regex"))
            .ToArray();

        HasEnabledPathRules = AllActiveRules.Any(r => r.HasPathCondition);
        HasEnabledRegexRules = AllActiveRules.Any(r => r.HasRegexCondition);
        HasAggregateOrInstanceCountRules =
            Rules.Any(cr => cr.IsActive && cr.Rule is ProcessRule pr &&
                (pr.MaxInstances > 0 || pr.InstanceBalance || pr.PerformanceMode) &&
                cr.HasNonPathCondition) ||
            Watchdogs.Any(cr => cr.IsActive && cr.Rule is WatchdogRule wr &&
                wr.Metric == "instance_count" && cr.HasNonPathCondition);
    }

    public bool CoarseNeedsForceVerifiedPath(
        string processName,
        string? cachedExePath,
        FrameRegexBudget? regexBudget = null,
        Action<CompiledRule>? onRegexTimeoutTripped = null)
    {
        if (ForceExactPathNames.Contains(processName)) return true;
        if (ForceDirPrefixes.Length == 0 && ForceGlobOrRegexRules.Length == 0) return false;
        if (string.IsNullOrEmpty(cachedExePath)) return true;

        string norm = GovernanceRuleMatcher.NormalizePathForMatch(cachedExePath);
        if (norm.Length == 0) return true;

        for (int i = 0; i < ForceDirPrefixes.Length; i++)
        {
            if (norm.StartsWith(ForceDirPrefixes[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        for (int i = 0; i < ForceGlobOrRegexRules.Length; i++)
        {
            var cr = ForceGlobOrRegexRules[i];
            if (GovernanceRuleArbiter.MatchWithBudget(cr, processName, cachedExePath, norm,
                    allowDisabled: false, regexBudget, onRegexTimeoutTripped, out _))
                return true;
        }
        return false;
    }

    public bool CoarseNeedsVerifiedPath(
        string processName,
        string? cachedExePath,
        FrameRegexBudget? regexBudget = null,
        Action<CompiledRule>? onRegexTimeoutTripped = null)
    {
        if (ActiveExactPathNames.Contains(processName) || ActiveKeepRunningPathFileNames.Contains(processName)) return true;
        if (ActiveDirPrefixes.Length == 0 && ActiveGlobOrRegexRules.Length == 0) return false;
        if (string.IsNullOrEmpty(cachedExePath)) return true;

        string norm = GovernanceRuleMatcher.NormalizePathForMatch(cachedExePath);
        if (norm.Length == 0) return true;

        for (int i = 0; i < ActiveDirPrefixes.Length; i++)
        {
            if (norm.StartsWith(ActiveDirPrefixes[i], StringComparison.OrdinalIgnoreCase))
                return true;
        }
        for (int i = 0; i < ActiveGlobOrRegexRules.Length; i++)
        {
            var cr = ActiveGlobOrRegexRules[i];
            if (GovernanceRuleArbiter.MatchWithBudget(cr, processName, cachedExePath, norm,
                    allowDisabled: false, regexBudget, onRegexTimeoutTripped, out _))
                return true;
        }
        return false;
    }
}
