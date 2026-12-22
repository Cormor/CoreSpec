using System.Drawing;
using CoreSpec.Control;
using CoreSpec.Host;
using Xunit;

namespace CoreSpec.Tests;

[Collection("WinForms UI")]
public sealed class ConsoleLoadingOverlayTests
{
    private static NativeThemePalette SamplePalette() => new(
        Canvas: Color.FromArgb(0x07, 0x0B, 0x11),
        Surface: Color.FromArgb(0x0D, 0x13, 0x1D),
        SurfaceRaised: Color.FromArgb(0x15, 0x1F, 0x2E),
        Text: Color.FromArgb(0xED, 0xF4, 0xFA),
        TextMuted: Color.FromArgb(0x9C, 0xB3, 0xCA),
        Border: Color.FromArgb(0x24, 0x31, 0x42),
        BorderControl: Color.FromArgb(0x66, 0x88, 0xAA),
        Accent: Color.FromArgb(0x38, 0xE1, 0xF5),
        OnAccent: Color.FromArgb(0x04, 0x15, 0x1D),
        AccentFill: Color.FromArgb(0x2D, 0xD4, 0xE8),
        OnAccentFill: Color.FromArgb(0x04, 0x15, 0x1D),
        Selection: Color.FromArgb(0x13, 0x3C, 0x4D),
        OnSelection: Color.FromArgb(0xBD, 0xF5, 0xFF),
        ControlHover: Color.FromArgb(0x1C, 0x29, 0x3B),
        PrimaryHover: Color.FromArgb(0x52, 0xE8, 0xF9),
        Success: Color.FromArgb(0x34, 0xD3, 0x99),
        OnSuccess: Color.FromArgb(0x05, 0x22, 0x16),
        Warning: Color.FromArgb(0xFB, 0xBF, 0x24),
        OnWarning: Color.FromArgb(0x26, 0x18, 0x00),
        Danger: Color.FromArgb(0xFF, 0x7D, 0x8C),
        OnDanger: Color.FromArgb(0x2C, 0x07, 0x0B),
        Info: Color.FromArgb(0x6C, 0xB6, 0xFF),
        OnInfo: Color.FromArgb(0x07, 0x1D, 0x33),
        DataTrack: Color.FromArgb(0x1C, 0x2A, 0x3B),
        Chart1: Color.FromArgb(0x38, 0xE1, 0xF5),
        Chart2: Color.FromArgb(0x6B, 0xA8, 0xFF),
        Chart3: Color.FromArgb(0xF5, 0x9E, 0x0B),
        Chart4: Color.FromArgb(0x34, 0xD3, 0x99),
        VizCpuP: Color.FromArgb(0x38, 0xE1, 0xF5),
        VizCpuE: Color.FromArgb(0x6B, 0xA8, 0xFF),
        VizCpuKernel: Color.FromArgb(0xF5, 0x9E, 0x0B),
        VizMemPhys: Color.FromArgb(0x5E, 0xA8, 0xFF),
        VizMemCommit: Color.FromArgb(0xC0, 0x84, 0xFC),
        VizDiskRead: Color.FromArgb(0x34, 0xD3, 0x99),
        VizDiskWrite: Color.FromArgb(0xFB, 0xBF, 0x24),
        VizNetDown: Color.FromArgb(0x2D, 0xD4, 0xE8),
        VizNetUp: Color.FromArgb(0xE8, 0x79, 0xF9),
        VizNetLoopback: Color.FromArgb(0x8C, 0xA6, 0xC2),
        IsLight: false,
        IsColorVision: false,
        VizDanger: Color.FromArgb(0xFF, 0x7D, 0x8C),
        Heat1Bg: Color.FromArgb(0x0F, 0x24, 0x33),
        Heat1BgSelected: Color.FromArgb(0x15, 0x36, 0x4A),
        Heat1Bar: Color.FromArgb(0x38, 0xE1, 0xF5),
        Heat1Ink: Color.FromArgb(0x7C, 0xEE, 0xFF),
        Heat2Bg: Color.FromArgb(0x2B, 0x20, 0x0B),
        Heat2BgSelected: Color.FromArgb(0x32, 0x2B, 0x16),
        Heat2Bar: Color.FromArgb(0xFB, 0xBF, 0x24),
        Heat2Ink: Color.FromArgb(0xFF, 0xD2, 0x5C),
        Heat3Bg: Color.FromArgb(0x34, 0x12, 0x1B),
        Heat3BgSelected: Color.FromArgb(0x3A, 0x1C, 0x28),
        Heat3Bar: Color.FromArgb(0xFF, 0x7D, 0x8C),
        Heat3Ink: Color.FromArgb(0xFF, 0x9A, 0xA6));

    [Theory]
    [InlineData("telemetry", "dark", "standard", false, "telemetry", "dark", "standard", false, "#070B11")]
    [InlineData("gold", "dark", "standard", false, "gold", "dark", "standard", false, "#0B0C0E")]
    [InlineData("gold", "light", "standard", false, "telemetry", "light", "standard", false, "#EEF3F7")]
    [InlineData("telemetry", "light", "color-vision", true, "telemetry", "light", "color-vision", true, "#EEF3F7")]
    [InlineData("evil\"><script>", "bogus", "other", false, "telemetry", "dark", "standard", false, "#070B11")]
    public void PatchInitialHtmlTheme_WhitelistsAttributesAndCanvas(
        string palette, string theme, string a11y, bool reduced,
        string expPalette, string expTheme, string expA11y, bool expReduced, string hex)
    {
        const string input = "<!DOCTYPE html>\n<html lang=\"zh-CN\" data-palette=\"telemetry\" data-theme=\"dark\" data-a11y=\"standard\">\n<body></body></html>";
        var settings = new AppSettings { Palette = palette, Theme = theme, A11y = a11y, ReducedMotion = reduced };
        var color = ColorTranslator.FromHtml(hex);
        string patched = MainConsoleHost.PatchInitialHtmlTheme(input, settings, theme, color);

        Assert.Contains($"data-palette=\"{expPalette}\"", patched);
        Assert.Contains($"data-theme=\"{expTheme}\"", patched);
        Assert.Contains($"data-a11y=\"{expA11y}\"", patched);
        Assert.Contains("data-lx-custom-cursors=\"off\"", patched);
        Assert.Contains($"style=\"background:{hex}\"", patched);
        Assert.Equal(expReduced, patched.Contains("data-lx-reduced-motion=\"1\""));
        Assert.DoesNotContain("<script>", patched);
    }

    [Fact]
    public void ConsoleLoadingOverlayForm_UpdatesStatusPaletteAndDisposesWithoutTimerWhenReducedMotion()
    {
        var pal = SamplePalette();
        using var overlay = new MainConsoleHost.ConsoleLoadingOverlayForm(pal, allowMotion: false);
        Assert.False(overlay.IsAnimationTimerActive);
        Assert.False(overlay.ShowInTaskbar);

        overlay.UpdateStatus("正在加载监控面板与实时遥测…");
        Assert.Equal("正在加载监控面板与实时遥测…", overlay.StatusText);

        var lightPal = pal with { Canvas = Color.FromArgb(0xEE, 0xF3, 0xF7), IsLight = true };
        overlay.ApplyPalette(lightPal);
        Assert.Equal(lightPal.Canvas, overlay.BackColor);
    }

    [Fact]
    public void OffscreenVerification_AllowsFirstPaintCommand()
    {
        Assert.True(OffscreenVerification.Allows("ui.firstPaint", target: null, pid: 0, createTime: 0));
    }
}
