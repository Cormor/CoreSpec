using System.Drawing;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CoreSpec.Host;

/// <summary>
/// Reads exact LixingComponents color tokens directly from embedded vendor/lixing-design/tokens.json
/// and vendor/lixing-components/tokens.css so native GDI+ L0/L1 UI stays 100% token-synced with L2.
/// </summary>
public sealed record NativeThemePalette(
    Color Canvas,
    Color Surface,
    Color SurfaceRaised,
    Color Text,
    Color TextMuted,
    Color Border,
    Color Accent,
    Color OnAccent,
    Color AccentFill,
    Color OnAccentFill,
    Color Success,
    Color Warning,
    Color Danger,
    Color Info,
    Color DataTrack,
    Color Chart1,
    Color Chart2,
    Color Chart3,
    Color Chart4,
    bool IsLight,
    bool IsColorVision);

public static class DesignTokenPaletteLoader
{
    public static NativeThemePalette Load(EmbeddedAssetStore assets, string palette, string theme, string a11y)
    {
        bool isLight = string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);
        bool isTelemetry = string.Equals(palette, "telemetry", StringComparison.OrdinalIgnoreCase);
        bool isCv = string.Equals(a11y, "color-vision", StringComparison.OrdinalIgnoreCase);

        // Start from locked tokens.json (dark or light base)
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? json = assets.ReadUtf8("vendor/lixing-design/tokens.json");
        if (!string.IsNullOrEmpty(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                string branch = isLight ? "light" : "dark";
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

        // Overlay telemetry palette CSS variables from locked tokens.css when dark + telemetry
        if (isTelemetry && !isLight)
        {
            string? css = assets.ReadUtf8("vendor/lixing-components/tokens.css");
            if (!string.IsNullOrEmpty(css))
            {
                var blockMatch = Regex.Match(
                    css,
                    @":where\(\[data-palette=""telemetry""\]:not\(\[data-theme=""light""\]\)\)\s*\{([^}]+)\}",
                    RegexOptions.Singleline);
                if (blockMatch.Success)
                {
                    foreach (Match m in Regex.Matches(blockMatch.Groups[1].Value, @"--([a-z0-9-]+)\s*:\s*(#[0-9a-fA-F]{6,8})"))
                    {
                        map[m.Groups[1].Value] = m.Groups[2].Value;
                    }
                }
            }
        }

        // Color-vision accessible overrides (blue/amber/magenta safe contrast)
        Color success = ParseHex(map, "success", isLight ? "#176B42" : "#72D6A4");
        Color warning = ParseHex(map, "warning", isLight ? "#705000" : "#FFD27A");
        Color danger = ParseHex(map, "danger", isLight ? "#A32E25" : "#FF8F86");
        if (isCv)
        {
            success = isLight ? Color.FromArgb(0x0D, 0x5E, 0x9C) : Color.FromArgb(0x6B, 0xC5, 0xFF);
            warning = isLight ? Color.FromArgb(0x9A, 0x5B, 0x00) : Color.FromArgb(0xFF, 0xC9, 0x5C);
            danger = isLight ? Color.FromArgb(0xA6, 0x1E, 0x69) : Color.FromArgb(0xFF, 0x77, 0xC8);
        }

        return new NativeThemePalette(
            Canvas: ParseHex(map, "canvas", isLight ? "#F5F7FA" : "#0F181A"),
            Surface: ParseHex(map, "surface", isLight ? "#FFFFFF" : "#172225"),
            SurfaceRaised: ParseHex(map, "surface-raised", isLight ? "#EDF2F7" : "#202E32"),
            Text: ParseHex(map, "text", isLight ? "#1F2937" : "#E7F6F5"),
            TextMuted: ParseHex(map, "text-muted", isLight ? "#526176" : "#AFC8C8"),
            Border: ParseHex(map, "border", isLight ? "#7C8A9D" : "#3E575C"),
            Accent: ParseHex(map, "accent", isLight ? "#876400" : "#64D6C9"),
            OnAccent: ParseHex(map, "on-accent", isLight ? "#FFFFFF" : "#062721"),
            AccentFill: ParseHex(map, "accent-fill", isLight ? "#F4D06F" : "#6EDACE"),
            OnAccentFill: ParseHex(map, "on-accent-fill", isLight ? "#252A32" : "#082824"),
            Success: success,
            Warning: warning,
            Danger: danger,
            Info: ParseHex(map, "info", isLight ? "#145C86" : "#8CCBFF"),
            DataTrack: ParseHex(map, "data-track", isLight ? "#EDF2F7" : "#202E32"),
            Chart1: ParseHex(map, "chart-category-1", isLight ? "#215A99" : "#75D9CB"),
            Chart2: ParseHex(map, "chart-category-2", isLight ? "#9B4C18" : "#91B9FF"),
            Chart3: ParseHex(map, "chart-category-3", isLight ? "#85437D" : "#F6B479"),
            Chart4: ParseHex(map, "chart-category-4", isLight ? "#146B55" : "#E2A4E5"),
            IsLight: isLight,
            IsColorVision: isCv);
    }

    private static string ToKebab(string camel)
    {
        return Regex.Replace(camel, "([a-z0-9])([A-Z])", "$1-$2").ToLowerInvariant();
    }

    private static Color ParseHex(Dictionary<string, string> map, string key, string fallback)
    {
        string raw = map.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
        raw = raw.Trim().TrimStart('#');
        try
        {
            if (raw.Length == 6)
            {
                return Color.FromArgb(
                    255,
                    Convert.ToInt32(raw[0..2], 16),
                    Convert.ToInt32(raw[2..4], 16),
                    Convert.ToInt32(raw[4..6], 16));
            }
            if (raw.Length == 8)
            {
                return Color.FromArgb(
                    Convert.ToInt32(raw[6..8], 16),
                    Convert.ToInt32(raw[0..2], 16),
                    Convert.ToInt32(raw[2..4], 16),
                    Convert.ToInt32(raw[4..6], 16));
            }
        }
        catch
        {
        }
        return Color.FromArgb(0x17, 0x22, 0x25);
    }
}
