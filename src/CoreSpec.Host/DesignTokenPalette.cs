using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreSpec.Control;
using Microsoft.Win32;

namespace CoreSpec.Host;

/// <summary>
/// Reads Windows system light/dark theme preference from HKCU Personalize\AppsUseLightTheme
/// so L0/L1 native UI stays synchronized with L2 when ThemeFollowMode == "system".
/// </summary>
public static class SystemThemeHelper
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static string GetSystemTheme() => ReadPersonalizeLightFlag("AppsUseLightTheme") ? "light" : "dark";

    /// <summary>
    /// Reads Windows taskbar light/dark theme from SystemUsesLightTheme (falling back to AppsUseLightTheme).
    /// Completely decoupled from app/console ThemeFollowMode so L0 tray stays legible against any taskbar.
    /// </summary>
    public static bool GetTaskbarLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            if (key != null)
            {
                if (TryReadBoolValue(key.GetValue("SystemUsesLightTheme"), out bool sysLight))
                    return sysLight;
                if (TryReadBoolValue(key.GetValue("AppsUseLightTheme"), out bool appsLight))
                    return appsLight;
            }
        }
        catch
        {
        }
        return false;
    }

    private static bool ReadPersonalizeLightFlag(string valueName)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            if (key != null && TryReadBoolValue(key.GetValue(valueName), out bool isLight))
                return isLight;
        }
        catch
        {
        }
        return false;
    }

    private static bool TryReadBoolValue(object? val, out bool isLight)
    {
        switch (val)
        {
            case int i:
                isLight = i != 0;
                return true;
            case long l:
                isLight = l != 0;
                return true;
            case not null when int.TryParse(val.ToString(), out int parsed):
                isLight = parsed != 0;
                return true;
            default:
                isLight = false;
                return false;
        }
    }

    public static string ResolveEffectiveTheme(AppSettings settings) =>
        ResolveEffectiveTheme(settings.ThemeFollowMode, settings.Theme);

    public static string ResolveEffectiveTheme(string? themeFollowMode, string? configuredTheme)
    {
        if (string.Equals(themeFollowMode, "system", StringComparison.OrdinalIgnoreCase))
            return GetSystemTheme();
        return string.Equals(configuredTheme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
    }
}

/// <summary>
/// Full native GDI+ theme palette loaded from the 3-tier Single Source of Truth CSS cascade:
/// tokens.json -> tokens.css -> corespec-theme-overrides.css.
/// </summary>
public sealed record NativeThemePalette(
    Color Canvas,
    Color Surface,
    Color SurfaceRaised,
    Color Text,
    Color TextMuted,
    Color Border,
    Color BorderControl,
    Color Accent,
    Color OnAccent,
    Color AccentFill,
    Color OnAccentFill,
    Color Selection,
    Color OnSelection,
    Color ControlHover,
    Color PrimaryHover,
    Color Success,
    Color OnSuccess,
    Color Warning,
    Color OnWarning,
    Color Danger,
    Color OnDanger,
    Color Info,
    Color OnInfo,
    Color DataTrack,
    Color Chart1,
    Color Chart2,
    Color Chart3,
    Color Chart4,
    Color VizCpuP,
    Color VizCpuE,
    Color VizCpuKernel,
    Color VizMemPhys,
    Color VizMemCommit,
    Color VizDiskRead,
    Color VizDiskWrite,
    Color VizNetDown,
    Color VizNetUp,
    Color VizNetLoopback,
    bool IsLight,
    bool IsColorVision,
    Color VizDanger,
    Color Heat1Bg,
    Color Heat1BgSelected,
    Color Heat1Bar,
    Color Heat1Ink,
    Color Heat2Bg,
    Color Heat2BgSelected,
    Color Heat2Bar,
    Color Heat2Ink,
    Color Heat3Bg,
    Color Heat3BgSelected,
    Color Heat3Bar,
    Color Heat3Ink);

public static class DesignTokenPaletteLoader
{
    private static readonly Regex VarDeclRegex = new(
        @"--([a-zA-Z0-9-]+)\s*:\s*([^;]+)",
        RegexOptions.Compiled);

    private static readonly Regex RgbaRegex = new(
        @"^rgba?\(\s*([0-9.]+)\s*,\s*([0-9.]+)\s*,\s*([0-9.]+)(?:\s*,\s*([0-9.]+))?\s*\)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly ConditionalWeakTable<EmbeddedAssetStore, ConcurrentDictionary<string, NativeThemePalette>> PaletteCache = new();

    public static NativeThemePalette Load(EmbeddedAssetStore assets, string palette, string theme, string a11y)
    {
        bool isLight = string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);
        string normTheme = isLight ? "light" : "dark";
        string normPalette = string.Equals(palette, "gold", StringComparison.OrdinalIgnoreCase) ? "gold" : "telemetry";
        // Legacy gold + light lossless normalization -> telemetry + light (§2.1.4)
        if (normPalette == "gold" && isLight)
            normPalette = "telemetry";
        bool isCv = string.Equals(a11y, "color-vision", StringComparison.OrdinalIgnoreCase);
        string normA11y = isCv ? "color-vision" : "standard";

        var storeCache = PaletteCache.GetValue(assets, static _ => new ConcurrentDictionary<string, NativeThemePalette>(StringComparer.Ordinal));
        string cacheKey = $"{normPalette}|{normTheme}|{normA11y}";
        if (storeCache.TryGetValue(cacheKey, out var cached))
            return cached;

        var loaded = LoadUncached(assets, normPalette, normTheme, isLight, normA11y, isCv);
        return storeCache.GetOrAdd(cacheKey, loaded);
    }

    private static NativeThemePalette LoadUncached(
        EmbeddedAssetStore assets,
        string normPalette,
        string normTheme,
        bool isLight,
        string normA11y,
        bool isCv)
    {

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Tier 1: Locked tokens.json (base dark/light)
        string? json = assets.ReadUtf8("vendor/lixing-design/tokens.json");
        if (!string.IsNullOrEmpty(json))
        {
            ApplyTokensJson(map, json, normTheme);
        }

        // Tier 2: Locked vendor/lixing-components/tokens.css
        string? tokensCss = assets.ReadUtf8("vendor/lixing-components/tokens.css");
        if (!string.IsNullOrEmpty(tokensCss))
        {
            ApplyCssCascade(map, tokensCss, normPalette, normTheme, normA11y);
        }

        // Tier 3: CoreSpec v1.1 Single Source of Truth overrides (corespec-theme-overrides.css)
        string? overridesCss = assets.ReadUtf8("corespec-theme-overrides.css");
        if (!string.IsNullOrEmpty(overridesCss))
        {
            ApplyCssCascade(map, overridesCss, normPalette, normTheme, normA11y);
        }

        // Resolve Canvas first so any #RRGGBBAA or rgba() values can pre-blend cleanly against Canvas
        Color canvas = ParseColor(map, "canvas", isLight ? "#EEF3F7" : "#070B11", isLight ? Color.White : Color.Black);

        Color surface = ParseColor(map, "surface", isLight ? "#FFFFFF" : "#0D131D", canvas);
        Color surfaceRaised = ParseColor(map, "surface-raised", isLight ? "#E3ECF2" : "#151F2E", canvas);
        Color text = ParseColor(map, "text", isLight ? "#0F1E2B" : "#EDF4FA", canvas);
        Color textMuted = ParseColor(map, "text-muted", isLight ? "#405669" : "#9CB3CA", canvas);
        Color border = ParseColor(map, "border", isLight ? "#C2D1DC" : "#243142", canvas);
        Color borderControl = ParseColor(map, "border-control", isLight ? "#566A7E" : "#6688AA", canvas);
        Color accent = ParseColor(map, "accent", isLight ? "#00647A" : "#38E1F5", canvas);
        Color onAccent = ParseColor(map, "on-accent", isLight ? "#FFFFFF" : "#04151D", canvas);
        Color accentFill = ParseColor(map, "accent-fill", isLight ? "#00738C" : "#2DD4E8", canvas);
        Color onAccentFill = ParseColor(map, "on-accent-fill", isLight ? "#FFFFFF" : "#04151D", canvas);
        Color selection = ParseColor(map, "selection", isLight ? "#D4EFF5" : "#133C4D", canvas);
        Color onSelection = ParseColor(map, "on-selection", isLight ? "#073842" : "#BDF5FF", canvas);
        Color controlHover = ParseColor(map, "control-hover", isLight ? "#DCE6EE" : "#1C293B", canvas);
        Color primaryHover = ParseColor(map, "primary-hover", isLight ? "#005D73" : "#52E8F9", canvas);

        Color success = ParseColor(map, "success", isLight ? "#046A46" : "#34D399", canvas);
        Color onSuccess = ParseColor(map, "on-success", isLight ? "#FFFFFF" : "#052216", canvas);
        Color warning = ParseColor(map, "warning", isLight ? "#994800" : "#FBBF24", canvas);
        Color onWarning = ParseColor(map, "on-warning", isLight ? "#FFFFFF" : "#261800", canvas);
        Color danger = ParseColor(map, "danger", isLight ? "#BD1737" : "#FF7D8C", canvas);
        Color onDanger = ParseColor(map, "on-danger", isLight ? "#FFFFFF" : "#2C070B", canvas);
        Color info = ParseColor(map, "info", isLight ? "#0E58A8" : "#6CB6FF", canvas);
        Color onInfo = ParseColor(map, "on-info", isLight ? "#FFFFFF" : "#071D33", canvas);
        Color dataTrack = ParseColor(map, "data-track", isLight ? "#D2DFE9" : "#1C2A3B", canvas);

        Color chart1 = ParseColor(map, "chart-category-1", isLight ? "#00839E" : "#38E1F5", canvas);
        Color chart2 = ParseColor(map, "chart-category-2", isLight ? "#2563EB" : "#6BA8FF", canvas);
        Color chart3 = ParseColor(map, "chart-category-3", isLight ? "#C75B00" : "#F59E0B", canvas);
        Color chart4 = ParseColor(map, "chart-category-4", isLight ? "#B824B8" : "#E879F9", canvas);

        Color vizCpuP = ParseColor(map, "viz-cpu-p", isLight ? "#006B83" : "#38E1F5", canvas);
        Color vizCpuE = ParseColor(map, "viz-cpu-e", isLight ? "#2563EB" : "#6BA8FF", canvas);
        Color vizCpuKernel = ParseColor(map, "viz-cpu-kernel", isLight ? "#A54B00" : "#F59E0B", canvas);
        Color vizMemPhys = ParseColor(map, "viz-mem-phys", isLight ? "#1B60C6" : "#5EA8FF", canvas);
        Color vizMemCommit = ParseColor(map, "viz-mem-commit", isLight ? "#7C3AED" : "#C084FC", canvas);
        Color vizDiskRead = ParseColor(map, "viz-disk-read", isLight ? "#006D49" : "#34D399", canvas);
        Color vizDiskWrite = ParseColor(map, "viz-disk-write", isLight ? "#A94A00" : "#FBBF24", canvas);
        Color vizNetDown = ParseColor(map, "viz-net-down", isLight ? "#006B83" : "#2DD4E8", canvas);
        Color vizNetUp = ParseColor(map, "viz-net-up", isLight ? "#A51FA5" : "#E879F9", canvas);
        Color vizDanger = ParseColor(map, "viz-danger", isLight ? "#DC2244" : "#FF7D8C", canvas);
        Color vizNetLoopback = ParseColor(map, "viz-net-loopback", isLight ? "#475569" : "#8CA6C2", canvas);

        Color heat1Bg = ParseColor(map, "heat-1-bg", isLight ? "#DCF1F7" : "#0F2433", canvas);
        Color heat1BgSel = ParseColor(map, "heat-1-bg-selected", isLight ? "#CDEBF4" : "#15364A", canvas);
        Color heat1Bar = ParseColor(map, "heat-1-bar", isLight ? "#00839E" : "#38E1F5", canvas);
        Color heat1Ink = ParseColor(map, "heat-1-ink", isLight ? "#00596E" : "#7CEEFF", canvas);
        Color heat2Bg = ParseColor(map, "heat-2-bg", isLight ? "#FEF0D6" : "#2B200B", canvas);
        Color heat2BgSel = ParseColor(map, "heat-2-bg-selected", isLight ? "#F5E7CC" : "#322B16", canvas);
        Color heat2Bar = ParseColor(map, "heat-2-bar", isLight ? "#C75B00" : "#FBBF24", canvas);
        Color heat2Ink = ParseColor(map, "heat-2-ink", isLight ? "#8E4100" : "#FFD25C", canvas);
        Color heat3Bg = ParseColor(map, "heat-3-bg", isLight ? "#FDE2E7" : "#34121B", canvas);
        Color heat3BgSel = ParseColor(map, "heat-3-bg-selected", isLight ? "#F3D9E2" : "#3A1C28", canvas);
        Color heat3Bar = ParseColor(map, "heat-3-bar", isLight ? "#DC2244" : "#FF7D8C", canvas);
        Color heat3Ink = ParseColor(map, "heat-3-ink", isLight ? "#A6122E" : "#FF9AA6", canvas);

        return new NativeThemePalette(
            Canvas: canvas,
            Surface: surface,
            SurfaceRaised: surfaceRaised,
            Text: text,
            TextMuted: textMuted,
            Border: border,
            BorderControl: borderControl,
            Accent: accent,
            OnAccent: onAccent,
            AccentFill: accentFill,
            OnAccentFill: onAccentFill,
            Selection: selection,
            OnSelection: onSelection,
            ControlHover: controlHover,
            PrimaryHover: primaryHover,
            Success: success,
            OnSuccess: onSuccess,
            Warning: warning,
            OnWarning: onWarning,
            Danger: danger,
            OnDanger: onDanger,
            Info: info,
            OnInfo: onInfo,
            DataTrack: dataTrack,
            Chart1: chart1,
            Chart2: chart2,
            Chart3: chart3,
            Chart4: chart4,
            VizCpuP: vizCpuP,
            VizCpuE: vizCpuE,
            VizCpuKernel: vizCpuKernel,
            VizMemPhys: vizMemPhys,
            VizMemCommit: vizMemCommit,
            VizDiskRead: vizDiskRead,
            VizDiskWrite: vizDiskWrite,
            VizNetDown: vizNetDown,
            VizNetUp: vizNetUp,
            VizNetLoopback: vizNetLoopback,
            IsLight: isLight,
            IsColorVision: isCv,
            VizDanger: vizDanger,
            Heat1Bg: heat1Bg,
            Heat1BgSelected: heat1BgSel,
            Heat1Bar: heat1Bar,
            Heat1Ink: heat1Ink,
            Heat2Bg: heat2Bg,
            Heat2BgSelected: heat2BgSel,
            Heat2Bar: heat2Bar,
            Heat2Ink: heat2Ink,
            Heat3Bg: heat3Bg,
            Heat3BgSelected: heat3BgSel,
            Heat3Bar: heat3Bar,
            Heat3Ink: heat3Ink);
    }

    // ==================== Pure Static WCAG 2.1 Utilities ====================

    public static double RelativeLuminance(Color c)
    {
        static double Linearize(byte ch)
        {
            double s = ch / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(c.R) + 0.7152 * Linearize(c.G) + 0.0722 * Linearize(c.B);
    }

    public static double ContrastRatio(Color a, Color b)
    {
        double l1 = RelativeLuminance(a);
        double l2 = RelativeLuminance(b);
        if (l1 < l2) (l1, l2) = (l2, l1);
        return (l1 + 0.05) / (l2 + 0.05);
    }

    /// <summary>
    /// Selects whichever of #FFFFFF or #000000 maximizes WCAG contrast against <paramref name="bg"/>.
    /// Mathematically guaranteed >= sqrt(21) ≈ 4.58:1 across all RGB colors.
    /// </summary>
    public static Color PickReadableText(Color bg)
    {
        double crWhite = ContrastRatio(Color.White, bg);
        double crBlack = ContrastRatio(Color.Black, bg);
        return crWhite >= crBlack ? Color.White : Color.Black;
    }

    // ==================== Tier 1: tokens.json ====================

    private static void ApplyTokensJson(Dictionary<string, string> map, string json, string branch)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("color", out var colorObj) &&
                colorObj.TryGetProperty(branch, out var branchObj))
            {
                foreach (var prop in branchObj.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        map[ToKebab(prop.Name)] = prop.Value.GetString() ?? "";
                }
            }
        }
        catch
        {
        }
    }

    // ==================== Tier 2 & 3: Nested-Brace CSS Parser ====================

    internal static void ApplyCssCascade(
        Dictionary<string, string> map,
        string css,
        string palette,
        string theme,
        string a11y)
    {
        string clean = StripComments(css);
        ParseCssBlocks(clean, 0, clean.Length, map, palette, theme, a11y);
    }

    private static string StripComments(string css)
    {
        var sb = new StringBuilder(css.Length);
        int i = 0;
        while (i < css.Length)
        {
            if (i + 1 < css.Length && css[i] == '/' && css[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < css.Length && !(css[i] == '*' && css[i + 1] == '/'))
                    i++;
                i = Math.Min(css.Length, i + 2);
                continue;
            }
            sb.Append(css[i]);
            i++;
        }
        return sb.ToString();
    }

    private static void ParseCssBlocks(
        string css,
        int start,
        int end,
        Dictionary<string, string> map,
        string palette,
        string theme,
        string a11y)
    {
        int i = start;
        while (i < end)
        {
            while (i < end && char.IsWhiteSpace(css[i])) i++;
            if (i >= end) break;

            int headerStart = i;
            int braceOpen = -1;
            int semiPos = -1;
            bool inStr = false;
            char strQuote = '\0';

            while (i < end)
            {
                char ch = css[i];
                if (inStr)
                {
                    if (ch == '\\' && i + 1 < end) { i += 2; continue; }
                    if (ch == strQuote) inStr = false;
                    i++;
                    continue;
                }
                if (ch == '"' || ch == '\'')
                {
                    inStr = true;
                    strQuote = ch;
                    i++;
                    continue;
                }
                if (ch == '{')
                {
                    braceOpen = i;
                    break;
                }
                if (ch == ';')
                {
                    semiPos = i;
                    break;
                }
                i++;
            }

            if (semiPos >= 0)
            {
                // Statement at-rule (e.g., @charset / @import) -> skip
                i = semiPos + 1;
                continue;
            }

            if (braceOpen < 0) break;

            string header = css[headerStart..braceOpen].Trim();
            int braceClose = FindMatchingBrace(css, braceOpen, end);
            if (braceClose < 0) break;

            int bodyStart = braceOpen + 1;
            int bodyEnd = braceClose;

            if (header.StartsWith("@", StringComparison.Ordinal))
            {
                // Dual-branch @media semantics (§2.3.6):
                // - Unwrap and recurse into @media (forced-colors: none)
                // - Skip @media (forced-colors: active), prefers-reduced-motion, and other non-target at-rules
                if (IsForcedColorsNoneMedia(header))
                {
                    ParseCssBlocks(css, bodyStart, bodyEnd, map, palette, theme, a11y);
                }
            }
            else if (MatchesSelectorList(header, palette, theme, a11y))
            {
                string body = css[bodyStart..bodyEnd];
                foreach (Match m in VarDeclRegex.Matches(body))
                {
                    string name = m.Groups[1].Value.Trim();
                    string val = m.Groups[2].Value.Trim();
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(val))
                        map[name] = val;
                }
            }

            i = braceClose + 1;
        }
    }

    private static int FindMatchingBrace(string s, int openIdx, int limit)
    {
        int depth = 0;
        bool inStr = false;
        char quote = '\0';
        for (int i = openIdx; i < limit; i++)
        {
            char ch = s[i];
            if (inStr)
            {
                if (ch == '\\' && i + 1 < limit) { i++; continue; }
                if (ch == quote) inStr = false;
                continue;
            }
            if (ch == '"' || ch == '\'')
            {
                inStr = true;
                quote = ch;
                continue;
            }
            if (ch == '{') depth++;
            else if (ch == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static bool IsForcedColorsNoneMedia(string header)
    {
        if (!header.StartsWith("@media", StringComparison.OrdinalIgnoreCase))
            return false;
        string cond = Regex.Replace(header["@media".Length..].Trim().ToLowerInvariant(), @"\s+", " ");
        // Match "(forced-colors: none)" and reject "active" or "prefers-reduced-motion"
        return Regex.IsMatch(cond, @"^\(\s*forced-colors\s*:\s*none\s*\)$");
    }

    // ==================== General CSS Selector Boolean Evaluator ====================

    internal static bool MatchesSelectorList(string selectorList, string palette, string theme, string a11y)
    {
        foreach (string rawSel in SplitTopLevel(selectorList, ','))
        {
            string sel = rawSel.Trim();
            if (sel.Length == 0) continue;
            if (MatchesCompoundSelector(sel, palette, theme, a11y))
                return true;
        }
        return false;
    }

    private static bool MatchesCompoundSelector(string sel, string palette, string theme, string a11y)
    {
        int i = 0;
        int len = sel.Length;
        bool sawPredicate = false;

        while (i < len)
        {
            char ch = sel[i];
            if (char.IsWhiteSpace(ch))
            {
                // Descendant combinator -> not a root-level token selector
                return false;
            }

            if (ch == '[')
            {
                int close = FindMatchingBracket(sel, i, '[', ']');
                if (close < 0) return false;
                string attrExpr = sel[(i + 1)..close].Trim();
                if (!EvaluateAttribute(attrExpr, palette, theme, a11y))
                    return false;
                sawPredicate = true;
                i = close + 1;
                continue;
            }

            if (ch == ':')
            {
                // Parse pseudo-class name
                int start = i + 1;
                if (start < len && sel[start] == ':')
                    return false; // pseudo-element like ::before
                int j = start;
                while (j < len && (char.IsLetterOrDigit(sel[j]) || sel[j] == '-')) j++;
                string pseudo = sel[start..j].ToLowerInvariant();

                if (pseudo == "root")
                {
                    sawPredicate = true;
                    i = j;
                    continue;
                }

                if ((pseudo == "where" || pseudo == "is" || pseudo == "not") && j < len && sel[j] == '(')
                {
                    int close = FindMatchingBracket(sel, j, '(', ')');
                    if (close < 0) return false;
                    string inner = sel[(j + 1)..close].Trim();
                    bool innerMatch = MatchesSelectorList(inner, palette, theme, a11y);
                    if (pseudo == "not")
                    {
                        if (innerMatch) return false;
                    }
                    else
                    {
                        if (!innerMatch) return false;
                    }
                    sawPredicate = true;
                    i = close + 1;
                    continue;
                }

                // Unsupported pseudo-class (e.g., :focus-visible, :hover)
                return false;
            }

            // Class, ID, element name, universal selector, or combinator (e.g. .lx-listbox, html, body, *)
            return false;
        }

        return sawPredicate;
    }

    private static bool EvaluateAttribute(string expr, string palette, string theme, string a11y)
    {
        int eq = expr.IndexOf('=');
        if (eq < 0)
        {
            string attrOnly = expr.Trim().ToLowerInvariant();
            return attrOnly switch
            {
                "data-palette" => !string.IsNullOrEmpty(palette),
                "data-theme" => !string.IsNullOrEmpty(theme),
                "data-a11y" => !string.IsNullOrEmpty(a11y),
                _ => false
            };
        }

        string attr = expr[..eq].Trim().ToLowerInvariant();
        string val = expr[(eq + 1)..].Trim();
        if (val.Length >= 2 && ((val[0] == '"' && val[^1] == '"') || (val[0] == '\'' && val[^1] == '\'')))
            val = val[1..^1];

        return attr switch
        {
            "data-palette" => string.Equals(palette, val, StringComparison.OrdinalIgnoreCase),
            "data-theme" => string.Equals(theme, val, StringComparison.OrdinalIgnoreCase),
            "data-a11y" => string.Equals(a11y, val, StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        int parenDepth = 0;
        int bracketDepth = 0;
        bool inStr = false;
        char quote = '\0';
        int start = 0;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inStr)
            {
                if (ch == '\\' && i + 1 < text.Length) { i++; continue; }
                if (ch == quote) inStr = false;
                continue;
            }
            if (ch == '"' || ch == '\'')
            {
                inStr = true;
                quote = ch;
                continue;
            }
            if (ch == '(') parenDepth++;
            else if (ch == ')') parenDepth = Math.Max(0, parenDepth - 1);
            else if (ch == '[') bracketDepth++;
            else if (ch == ']') bracketDepth = Math.Max(0, bracketDepth - 1);
            else if (ch == separator && parenDepth == 0 && bracketDepth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }
        parts.Add(text[start..]);
        return parts;
    }

    private static int FindMatchingBracket(string text, int openIdx, char openCh, char closeCh)
    {
        int depth = 0;
        bool inStr = false;
        char quote = '\0';
        for (int i = openIdx; i < text.Length; i++)
        {
            char ch = text[i];
            if (inStr)
            {
                if (ch == '\\' && i + 1 < text.Length) { i++; continue; }
                if (ch == quote) inStr = false;
                continue;
            }
            if (ch == '"' || ch == '\'')
            {
                inStr = true;
                quote = ch;
                continue;
            }
            if (ch == openCh) depth++;
            else if (ch == closeCh)
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static string ToKebab(string camel)
    {
        return Regex.Replace(camel, "([a-z0-9])([A-Z])", "$1-$2").ToLowerInvariant();
    }

    // ==================== Color Parsing (#RGB, #RRGGBB, #RRGGBBAA, rgb/rgba) ====================

    internal static Color ParseColor(Dictionary<string, string> map, string key, string fallback, Color backdrop)
    {
        if (map.TryGetValue(key, out var v) && TryParseCssColor(v, backdrop, out var parsed))
            return parsed;
        if (TryParseCssColor(fallback, backdrop, out var fb))
            return fb;
        return Color.FromArgb(0x0D, 0x13, 0x1D);
    }

    internal static bool TryParseCssColor(string? raw, Color backdrop, out Color result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();

        if (s.StartsWith("#", StringComparison.Ordinal))
        {
            string hex = s[1..];
            try
            {
                if (hex.Length == 3)
                {
                    int r = Convert.ToInt32(new string(hex[0], 2), 16);
                    int g = Convert.ToInt32(new string(hex[1], 2), 16);
                    int b = Convert.ToInt32(new string(hex[2], 2), 16);
                    result = Color.FromArgb(255, r, g, b);
                    return true;
                }
                if (hex.Length == 6)
                {
                    int r = Convert.ToInt32(hex[0..2], 16);
                    int g = Convert.ToInt32(hex[2..4], 16);
                    int b = Convert.ToInt32(hex[4..6], 16);
                    result = Color.FromArgb(255, r, g, b);
                    return true;
                }
                if (hex.Length == 8)
                {
                    int r = Convert.ToInt32(hex[0..2], 16);
                    int g = Convert.ToInt32(hex[2..4], 16);
                    int b = Convert.ToInt32(hex[4..6], 16);
                    int a = Convert.ToInt32(hex[6..8], 16);
                    result = PreBlendOver(r, g, b, a / 255.0, backdrop);
                    return true;
                }
            }
            catch
            {
                return false;
            }
            return false;
        }

        var m = RgbaRegex.Match(s);
        if (m.Success)
        {
            if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) &&
                double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double g) &&
                double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double b))
            {
                double a = 1.0;
                if (m.Groups[4].Success)
                {
                    if (!double.TryParse(m.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out a))
                        return false;
                }
                result = PreBlendOver(
                    (int)Math.Clamp(Math.Round(r), 0, 255),
                    (int)Math.Clamp(Math.Round(g), 0, 255),
                    (int)Math.Clamp(Math.Round(b), 0, 255),
                    Math.Clamp(a, 0.0, 1.0),
                    backdrop);
                return true;
            }
        }

        return false;
    }

    private static Color PreBlendOver(int r, int g, int b, double alpha, Color bg)
    {
        if (alpha >= 0.999)
            return Color.FromArgb(255, r, g, b);
        int outR = (int)Math.Clamp(Math.Round(r * alpha + bg.R * (1.0 - alpha)), 0, 255);
        int outG = (int)Math.Clamp(Math.Round(g * alpha + bg.G * (1.0 - alpha)), 0, 255);
        int outB = (int)Math.Clamp(Math.Round(b * alpha + bg.B * (1.0 - alpha)), 0, 255);
        return Color.FromArgb(255, outR, outG, outB);
    }
}
