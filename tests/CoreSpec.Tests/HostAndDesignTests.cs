using System.Drawing;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Host;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class HostAndDesignTests
{
    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    // ==================== 1. Embedded CSS Cascade & WCAG AA Sync ====================

    [Theory]
    [InlineData("telemetry", "dark", "standard",
        "#070B11", "#0D131D", "#151F2E", "#38E1F5", "#FF7D8C", "#FBBF24", "#34D399",
        "#243142", "#6688AA", "#38E1F5", "#F59E0B", "#52E8F9", "#1C293B")]
    [InlineData("gold", "dark", "standard",
        "#0B0C0E", "#141619", "#1E2126", "#F0CA67", "#FF808C", "#FBBF24", "#34D399",
        "#33302A", "#8F8674", "#38D4E6", "#F59E0B", "#F5D47A", "#262930")]
    [InlineData("telemetry", "light", "standard",
        "#EEF3F7", "#FFFFFF", "#E3ECF2", "#005A6A", "#AD1832", "#824400", "#0A5F39",
        "#C2D1DC", "#566A7E", "#005E70", "#9A4300", "#004956", "#DCE6EE")]
    [InlineData("gold", "light", "standard",
        "#EEF3F7", "#FFFFFF", "#E3ECF2", "#005A6A", "#AD1832", "#824400", "#0A5F39",
        "#C2D1DC", "#566A7E", "#005E70", "#9A4300", "#004956", "#DCE6EE")]
    [InlineData("telemetry", "dark", "color-vision",
        "#070B11", "#0D131D", "#151F2E", "#56B4E9", "#FF7AC2", "#F0C419", "#56B4E9",
        "#243142", "#6688AA", "#56B4E9", "#FF9A5C", "#74C5F2", "#1C293B")]
    [InlineData("gold", "dark", "color-vision",
        "#0B0C0E", "#141619", "#1E2126", "#56B4E9", "#FF7AC2", "#F0C419", "#56B4E9",
        "#33302A", "#8F8674", "#56B4E9", "#FF9A5C", "#74C5F2", "#262930")]
    [InlineData("telemetry", "light", "color-vision",
        "#EEF3F7", "#FFFFFF", "#E3ECF2", "#005587", "#A31257", "#824400", "#005587",
        "#C2D1DC", "#566A7E", "#005587", "#A31257", "#00446E", "#DCE6EE")]
    public void DesignTokenPaletteLoader_MatchesSpecHexAndPassesWcagAcrossAllThemes(
        string palette, string theme, string a11y,
        string expCanvas, string expSurface, string expSurfaceRaised,
        string expAccent, string expDanger, string expWarning, string expSuccess,
        string expBorder, string expBorderControl,
        string expVizCpuP, string expVizCpuKernel,
        string expPrimaryHover, string expControlHover)
    {
        var assets = new EmbeddedAssetStore();
        var p = DesignTokenPaletteLoader.Load(assets, palette, theme, a11y);

        // Exact Hex parity with v11-final-spec.md §2.2 & embedded corespec-theme-overrides.css
        Assert.Equal(expCanvas, Hex(p.Canvas));
        Assert.Equal(expSurface, Hex(p.Surface));
        Assert.Equal(expSurfaceRaised, Hex(p.SurfaceRaised));
        Assert.Equal(expAccent, Hex(p.Accent));
        Assert.Equal(expDanger, Hex(p.Danger));
        Assert.Equal(expWarning, Hex(p.Warning));
        Assert.Equal(expSuccess, Hex(p.Success));
        Assert.Equal(expBorder, Hex(p.Border));
        Assert.Equal(expBorderControl, Hex(p.BorderControl));
        Assert.Equal(expVizCpuP, Hex(p.VizCpuP));
        Assert.Equal(expVizCpuKernel, Hex(p.VizCpuKernel));
        Assert.Equal(expPrimaryHover, Hex(p.PrimaryHover));
        Assert.Equal(expControlHover, Hex(p.ControlHover));

        // WCAG AA Text Contrast (>= 4.5:1)
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.Text, p.Canvas) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.Text, p.Surface) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.Text, p.SurfaceRaised) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.TextMuted, p.Canvas) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.TextMuted, p.Surface) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.TextMuted, p.SurfaceRaised) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.Accent, p.Canvas) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.Accent, p.Surface) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.OnAccentFill, p.AccentFill) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.OnAccentFill, p.PrimaryHover) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.OnSelection, p.Selection) >= 4.5);

        // Opaque Health Pill & Status Contrast (>= 4.5:1 on both Surface and pill background)
        Color pillBg = p.IsLight ? p.Surface : p.SurfaceRaised;
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.Success, pillBg) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.Warning, pillBg) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.Danger, pillBg) >= 4.5);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.Info, pillBg) >= 4.5);

        // Non-text UI Control Border Contrast (>= 3.0:1)
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.BorderControl, p.Canvas) >= 3.0);
        Assert.True(DesignTokenPaletteLoader.ContrastRatio(p.BorderControl, p.Surface) >= 3.0);

        // Core heatmap 5 discrete tiers + PickReadableText >= 4.58:1
        foreach (bool isP in new[] { true, false })
        {
            foreach (Color cellBg in FlyoutHudForm.GetCoreHeatTierColors(p, isP))
            {
                Color fg = DesignTokenPaletteLoader.PickReadableText(cellBg);
                double cr = DesignTokenPaletteLoader.ContrastRatio(fg, cellBg);
                Assert.True(cr >= 4.58, $"PickReadableText contrast {cr:F2} < 4.58 for bg={Hex(cellBg)}");
            }
        }
    }

    // ==================== 2. FlyoutLayoutSpec Multi-Monitor High-DPI & 4-Edge Taskbar ====================

    [Theory]
    [InlineData(96, 1920, 1080, 1920, 1040, false, 5, 550)]   // 1080p@100%
    [InlineData(144, 1920, 1080, 1920, 1020, false, 5, 550)]  // 1080p@150%
    [InlineData(168, 1920, 1080, 1920, 996, false, 5, 550)]   // Win11 1080p@175% -> MUST hold Top 5!
    [InlineData(120, 1366, 768, 1366, 708, false, 5, 550)]    // 768p@125% (Win11 60px taskbar) -> holds Top 5
    [InlineData(120, 1280, 720, 1280, 660, true, 3, 456)]     // 720p@125% -> Compact Top 3
    [InlineData(192, 1920, 1080, 1920, 984, true, 3, 456)]    // 1080p@200% -> Compact Top 3
    [InlineData(192, 3840, 2160, 3840, 2064, false, 5, 550)]  // 4K@200% -> Standard Top 5
    public void FlyoutLayoutSpec_DpiAndResolutionMatrix_ZeroOverlapAndInsideWorkArea(
        int dpi, int monW, int monH, int workW, int workH,
        bool expectCompact, int expectTopCount, int expectLogicalH)
    {
        var mon = new Rectangle(0, 0, monW, monH);
        var work = new Rectangle(0, 0, workW, workH);
        var anchor = new Point(workW - 100, workH);

        var spec = FlyoutLayoutSpec.Compute(dpi, work, mon, anchor);

        Assert.Equal(expectCompact, spec.IsCompact);
        Assert.Equal(expectTopCount, spec.TopCount);
        Assert.Equal(expectLogicalH, spec.LogicalHeight);
        Assert.Equal(TaskbarEdge.Bottom, spec.DetectedTaskbarEdge);

        float minClearance = expectCompact ? 12f : 14f;
        Assert.True(spec.LastRowBottomY <= spec.FooterDividerY - minClearance,
            $"Clearance violated: lastRowBottom={spec.LastRowBottomY}, footerDividerY={spec.FooterDividerY}");

        Assert.True(work.Contains(spec.Bounds),
            $"Flyout bounds {spec.Bounds} escaped workArea {work}");
    }

    [Fact]
    public void FlyoutLayoutSpec_UltraShortScreen_ScalesDownInsideWorkArea()
    {
        var mon = new Rectangle(0, 0, 1280, 600);
        var work = new Rectangle(0, 0, 1280, 540);
        var spec = FlyoutLayoutSpec.Compute(144, work, mon, new Point(1200, 540));

        Assert.True(spec.IsCompact);
        Assert.True(spec.FitScale < 1.0);
        Assert.True(work.Contains(spec.Bounds));
    }

    [Fact]
    public void FlyoutLayoutSpec_FourTaskbarEdgesAndAutoHide_SecondaryMonitorSafe()
    {
        // Secondary monitor on left (-1920..0)
        var mon = new Rectangle(-1920, 0, 1920, 1080);

        // Top taskbar
        var workTop = new Rectangle(-1920, 48, 1920, 1032);
        var specTop = FlyoutLayoutSpec.Compute(96, workTop, mon, new Point(-100, 10));
        Assert.Equal(TaskbarEdge.Top, specTop.DetectedTaskbarEdge);
        Assert.True(workTop.Contains(specTop.Bounds));
        Assert.Equal(workTop.Top + specTop.MarginPx, specTop.Bounds.Top);

        // Left taskbar
        var workLeft = new Rectangle(-1856, 0, 1856, 1080);
        var specLeft = FlyoutLayoutSpec.Compute(96, workLeft, mon, new Point(-1880, 540));
        Assert.Equal(TaskbarEdge.Left, specLeft.DetectedTaskbarEdge);
        Assert.True(workLeft.Contains(specLeft.Bounds));
        Assert.Equal(workLeft.Left + specLeft.MarginPx, specLeft.Bounds.Left);

        // Right taskbar
        var workRight = new Rectangle(-1920, 0, 1856, 1080);
        var specRight = FlyoutLayoutSpec.Compute(96, workRight, mon, new Point(-20, 540));
        Assert.Equal(TaskbarEdge.Right, specRight.DetectedTaskbarEdge);
        Assert.True(workRight.Contains(specRight.Bounds));
        Assert.Equal(workRight.Right - specRight.MarginPx, specRight.Bounds.Right);

        // Auto-hide taskbar (workArea == monitorBounds) anchored near top-right
        var specAutoTop = FlyoutLayoutSpec.Compute(96, mon, mon, new Point(-400, 4));
        Assert.Equal(TaskbarEdge.Top, specAutoTop.DetectedTaskbarEdge);
        Assert.True(mon.Contains(specAutoTop.Bounds));
    }

    // ==================== 3. AppSettings Migration, Partial Merge & Dual WebView2 Paths ====================

    [Fact]
    public void SettingsStore_LegacyGoldLight_MigratesToTelemetryLightAndRewritesFile()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpec_Test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            string path = Path.Combine(tmpDir, "settings.json");
            File.WriteAllText(path, "{\"palette\":\"gold\",\"theme\":\"light\",\"a11y\":\"standard\",\"trayStyle\":\"bars\"}", Encoding.UTF8);

            var store = new SettingsStore(path);
            var loaded = store.Load();

            Assert.Equal("telemetry", loaded.Palette);
            Assert.Equal("light", loaded.Theme);
            Assert.Equal(1, loaded.TablePrefsVersion);
            Assert.Equal("tier1_only", loaded.NetTraceMode);
            Assert.Equal("bytes", loaded.NetRateUnit);
            Assert.Equal(1000, loaded.SampleIntervalMs);
            Assert.Equal("auto", loaded.OverviewHeaderMode);
            Assert.Equal(248, loaded.OverviewHeaderHeightPx);
            Assert.Equal("manual", loaded.ThemeFollowMode);

            // Verify file was rewritten on disk
            string rewritten = File.ReadAllText(path, Encoding.UTF8);
            Assert.Contains("\"palette\": \"telemetry\"", rewritten);
            Assert.Contains("\"theme\": \"light\"", rewritten);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SettingsStore_TablePrefsPartialMerge_ClampsWidthsAndLocksPrimaryIdColumns()
    {
        var settings = new AppSettings();
        settings.TablePrefs["startup"] = new TablePref
        {
            SortBy = "name",
            SortDesc = false,
            Columns = new List<ColumnPref>
            {
                new() { Id = "name", Visible = true, WidthPx = 200, Order = 0 }
            }
        };

        var incoming = new Dictionary<string, TablePref>
        {
            ["process"] = new TablePref
            {
                SortBy = "cpu",
                SortDesc = true,
                Columns = new List<ColumnPref>
                {
                    new() { Id = "name", Visible = false, WidthPx = 12, Order = 0 },   // must force Visible=true & clamp to 48
                    new() { Id = "cpu", Visible = true, WidthPx = 9999, Order = 1 },   // must clamp to 600
                    new() { Id = "core", Visible = false, WidthPx = 80, Order = 2 },   // primary ID -> Visible=true
                    new() { Id = "drive", Visible = false, WidthPx = 80, Order = 3 },  // primary ID -> Visible=true
                    new() { Id = "proc", Visible = false, WidthPx = 80, Order = 4 },   // primary ID -> Visible=true
                    new() { Id = "col0", Visible = false, WidthPx = 80, Order = 5 }    // primary ID -> Visible=true
                }
            },
            ["hwCores"] = new TablePref
            {
                SortBy = "label",
                SortDesc = false,
                Columns = new List<ColumnPref>
                {
                    new() { Id = "label", Visible = false, WidthPx = 76, Order = 0 },
                    new() { Id = "totalPct", Visible = false, WidthPx = 78, Order = 1 }
                }
            },
            ["networkConn"] = new TablePref
            {
                SortBy = "processName",
                SortDesc = false,
                Columns = new List<ColumnPref>
                {
                    new() { Id = "processName", Visible = false, WidthPx = 168, Order = 0 },
                    new() { Id = "downBytesSec", Visible = false, WidthPx = 94, Order = 1 }
                }
            },
            ["spikes"] = new TablePref
            {
                SortBy = "time",
                SortDesc = true,
                Columns = new List<ColumnPref>
                {
                    new() { Id = "time", Visible = false, WidthPx = 92, Order = 0 },
                    new() { Id = "type", Visible = false, WidthPx = 74, Order = 1 }
                }
            }
        };

        SettingsStore.MergeTablePrefs(settings, incoming);

        // Untouched table preserved
        Assert.True(settings.TablePrefs.ContainsKey("startup"));
        Assert.Equal("name", settings.TablePrefs["startup"].SortBy);

        // Merged table clamped & primary IDs forced visible
        var procPref = settings.TablePrefs["process"];
        Assert.Equal(6, procPref.Columns.Count);
        Assert.True(procPref.Columns[0].Visible);
        Assert.Equal(48, procPref.Columns[0].WidthPx);
        Assert.Equal(600, procPref.Columns[1].WidthPx);
        Assert.All(procPref.Columns.Skip(2), c => Assert.True(c.Visible));

        // All 7 tables' primary ID columns ("label", "processName", "time") locked Visible = true
        Assert.True(SettingsStore.IsPrimaryIdColumn("label"));
        Assert.True(SettingsStore.IsPrimaryIdColumn("processName"));
        Assert.True(SettingsStore.IsPrimaryIdColumn("time"));
        Assert.True(settings.TablePrefs["hwCores"].Columns[0].Visible);
        Assert.False(settings.TablePrefs["hwCores"].Columns[1].Visible);
        Assert.True(settings.TablePrefs["networkConn"].Columns[0].Visible);
        Assert.False(settings.TablePrefs["networkConn"].Columns[1].Visible);
        Assert.True(settings.TablePrefs["spikes"].Columns[0].Visible);
        Assert.False(settings.TablePrefs["spikes"].Columns[1].Visible);
    }

    [Fact]
    public void SettingsStore_NormalizesRangeFieldsAndDualWebView2Dirs()
    {
        var s = SettingsStore.Normalize(new AppSettings
        {
            SampleIntervalMs = 99999,
            OverviewHeaderMode = "bogus",
            OverviewHeaderHeightPx = 999,
            NetTraceMode = "invalid",
            NetRateUnit = "BITS",
            ThemeFollowMode = "SYSTEM"
        });

        Assert.Equal(5000, s.SampleIntervalMs);
        Assert.Equal("auto", s.OverviewHeaderMode);
        Assert.Equal(360, s.OverviewHeaderHeightPx);
        Assert.Equal("tier1_only", s.NetTraceMode);
        Assert.Equal("bits", s.NetRateUnit);
        Assert.Equal("system", s.ThemeFollowMode);

        string stdDir = AppPaths.GetWebView2UserDataDir(isElevated: false);
        string elevDir = AppPaths.GetWebView2UserDataDir(isElevated: true);
        Assert.NotEqual(stdDir, elevDir);
        Assert.EndsWith("WebView2", stdDir);
        Assert.EndsWith("WebView2-Elevated", elevDir);

        var allDirs = AppPaths.GetAllWebView2UserDataDirs();
        Assert.Contains(stdDir, allDirs);
        Assert.Contains(elevDir, allDirs);

        // Pipe command whitelist check
        Assert.True(SingleInstanceManager.IsAllowedCommand("SHOW_L2"));
        Assert.True(SingleInstanceManager.IsAllowedCommand("QUIT"));
        Assert.True(SingleInstanceManager.IsAllowedCommand("QUIT_HANDOFF"));
        Assert.True(SingleInstanceManager.IsAllowedCommand("QUIT_HANDOFF_AUTOSTART"));
        Assert.False(SingleInstanceManager.IsAllowedCommand("EXEC_ARBITRARY"));
    }

    // ==================== 4. Elevated Handoff Args, Pipe TakeOwnership & Startup Copy ====================

    [Fact]
    public void ElevatedHandoffArgs_ParsesAndValidatesWhitelistWithoutMutatingHost()
    {
        // Valid handoff args roundtrip
        var parsed = ElevatedHandoffArgs.Parse(new[]
        {
            "--elevated-handoff",
            "--handoff-pid=4321",
            "--handoff-view=network",
            "--handoff-sort=netTotal",
            "--handoff-desc=0"
        });
        Assert.True(parsed.IsElevatedHandoff);
        Assert.Equal(4321u, parsed.HandoffPid);
        Assert.Equal("network", parsed.View);
        Assert.Equal("netTotal", parsed.SortBy);
        Assert.False(parsed.SortDesc);

        // Case-insensitive normalization + legacy "net" alias
        var normalized = ElevatedHandoffArgs.Parse(new[]
        {
            "--elevated-handoff",
            "--handoff-view=HARDWARE",
            "--handoff-sort=net",
            "--handoff-desc=1"
        });
        Assert.Equal("hardware", normalized.View);
        Assert.Equal("netTotal", normalized.SortBy);
        Assert.True(normalized.SortDesc);

        // Invalid / injection inputs rejected to safe defaults
        var sanitized = ElevatedHandoffArgs.Parse(new[]
        {
            "--elevated-handoff",
            "--handoff-pid=bad",
            "--handoff-view=../../evil",
            "--handoff-sort=cpu;calc.exe",
            "--handoff-desc=invalid"
        });
        Assert.True(sanitized.IsElevatedHandoff);
        Assert.Equal(0u, sanitized.HandoffPid);
        Assert.Equal("overview", sanitized.View);
        Assert.Equal("cpu", sanitized.SortBy);
        Assert.True(sanitized.SortDesc);

        // Exhaustive view & 27-col whitelist check
        foreach (string v in new[] { "overview", "hardware", "network", "startup", "settings", "about" })
            Assert.True(ElevatedHandoffArgs.IsAllowedView(v));
        Assert.False(ElevatedHandoffArgs.IsAllowedView("malicious"));

        foreach (string col in new[]
        {
            "name", "pid", "ppid", "cpu", "cpuUtil", "spark", "mem", "workingSet", "commit", "commitRatio",
            "disk", "ioRead", "ioWrite", "netTotal", "netDown", "netUp", "netLoopback", "netConns",
            "threads", "handles", "status", "risk", "priority", "startTime", "publisher", "services", "exePath"
        })
        {
            Assert.True(ElevatedHandoffArgs.IsAllowedSortBy(col));
        }
        Assert.False(ElevatedHandoffArgs.IsAllowedSortBy("drop table"));

        // Verify MainConsoleHost initializes from handoff options and BuildElevatedHandoffArguments does NOT pollute host state
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpec_HostTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var logger = new BoundedLogger(Path.Combine(tmpDir, "logs"));
            var settingsStore = new SettingsStore(Path.Combine(tmpDir, "settings.json"));
            var ledger = new SuspendedLedgerStore(Path.Combine(tmpDir, "ledger.json"));
            using var engine = new SystemTelemetryEngine();
            var processCtrl = new ProcessController(ledger, logger);

            var host = new MainConsoleHost(
                engine,
                processCtrl,
                new StartupManager(),
                new ServiceManager(),
                new AutoStartManager("CoreSpec_Test_Unused"),
                settingsStore,
                new EmbeddedAssetStore(),
                logger,
                _ => { },
                () => { },
                initialView: "network",
                initialSortBy: "netTotal",
                initialSortDesc: false);

            Assert.Equal("network", host.ActiveView);
            Assert.Equal("netTotal", host.SortBy);
            Assert.False(host.SortDesc);

            // Payload with valid overrides produces expected CLI args without mutating original host state
            using (var validDoc = JsonDocument.Parse("{\"activeView\":\"startup\",\"sortBy\":\"startTime\",\"sortDesc\":true}"))
            {
                string argsStr = host.BuildElevatedHandoffArguments(validDoc.RootElement);
                Assert.Contains($"--elevated-handoff --handoff-pid={Environment.ProcessId}", argsStr);
                Assert.Contains("--handoff-view=startup", argsStr);
                Assert.Contains("--handoff-sort=startTime", argsStr);
                Assert.Contains("--handoff-desc=1", argsStr);
            }
            Assert.Equal("network", host.ActiveView);
            Assert.Equal("netTotal", host.SortBy);
            Assert.False(host.SortDesc);

            // Payload with malicious values falls back safely and still does NOT mutate original host state
            using (var evilDoc = JsonDocument.Parse("{\"activeView\":\"evil&&calc\",\"sortBy\":\"bad col\",\"sortDesc\":true}"))
            {
                string argsStr = host.BuildElevatedHandoffArguments(evilDoc.RootElement);
                Assert.Contains("--handoff-view=overview", argsStr);
                Assert.Contains("--handoff-sort=cpu", argsStr);
                Assert.Contains("--handoff-desc=1", argsStr);
            }
            Assert.Equal("network", host.ActiveView);
            Assert.Equal("netTotal", host.SortBy);
            Assert.False(host.SortDesc);

            // Empty payload preserves host's current view & sort in CLI args
            string fallbackArgs = host.BuildElevatedHandoffArguments(default);
            Assert.Contains("--handoff-view=network", fallbackArgs);
            Assert.Contains("--handoff-sort=netTotal", fallbackArgs);
            Assert.Contains("--handoff-desc=0", fallbackArgs);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SingleInstancePipe_WithTakeOwnership_AppliesMediumIntegrityLabelCleanly()
    {
        string pipeName = $"CoreSpec_TestPipe_{Guid.NewGuid():N}";
        using var server = SingleInstanceManager.CreateUserOnlyServerStream(pipeName, out uint labelWin32Error);
        Assert.Equal(0u, labelWin32Error);
    }

    [Fact]
    public void StartupManager_ScopeLabelsUseNaturalChineseWithoutRegistryAcronyms()
    {
        var mgr = new StartupManager();
        var items = mgr.ListAll();
        foreach (var item in items)
        {
            Assert.DoesNotContain("HKCU", item.ScopeLabel, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HKLM", item.ScopeLabel, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("WOW64", item.ScopeLabel, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ==================== 5. v1.1.1 Flyout Header/Net Pill Geometry, Tooltip & Units ====================

    [Theory]
    [InlineData(96, 1920, 1080, 1920, 1040)]
    [InlineData(120, 1366, 768, 1366, 708)]
    [InlineData(144, 1920, 1080, 1920, 1020)]
    [InlineData(168, 1920, 1080, 1920, 996)]
    [InlineData(192, 1920, 1080, 1920, 984)]
    [InlineData(144, 1280, 600, 1280, 540)] // FitScale < 1.0 ultra-short screen
    public void FlyoutLayoutSpec_ElevationPillAndNetUnlockPill_ZeroOverlapAcrossAllDpis(
        int dpi, int monW, int monH, int workW, int workH)
    {
        var mon = new Rectangle(0, 0, monW, monH);
        var work = new Rectangle(0, 0, workW, workH);
        var spec = FlyoutLayoutSpec.Compute(dpi, work, mon, new Point(workW - 80, workH));

        var badge = spec.HeaderHealthBadgeRect();
        var pin = spec.HeaderPinButtonRect();
        var close = spec.HeaderCloseButtonRect();
        var netPill = spec.ListNetUnlockPillRect();
        var firstRow = spec.FirstListRowRect();

        foreach (bool elevated in new[] { false, true })
        {
            var elevPill = spec.HeaderElevationPillRect(elevated);
            Assert.False(badge.IntersectsWith(elevPill), $"Badge overlapped elevation pill ({elevated}) at DPI={dpi}");
            Assert.False(elevPill.IntersectsWith(pin), $"Elevation pill overlapped pin ({elevated}) at DPI={dpi}");
            Assert.False(pin.IntersectsWith(close), $"Pin overlapped close at DPI={dpi}");
            Assert.True(pin.Left - elevPill.Right >= 90f,
                $"Expected >=90px breathing room between elev pill right ({elevPill.Right}) and pin left ({pin.Left}) at DPI={dpi}");
            Assert.True(elevPill.Right <= pin.Left);
        }

        Assert.False(netPill.IntersectsWith(firstRow), $"Net unlock pill overlapped first list row at DPI={dpi}");
        Assert.True(netPill.Right <= spec.LogicalWidth - 12f);
        Assert.True(netPill.Bottom <= spec.ListStartY);
    }

    [Fact]
    public void TrayTooltip_ElevationPrefixAnd127CharGuard_Hold()
    {
        string initElevated = TrayIconRenderer.BuildSafeTooltip(null, isElevated: true);
        Assert.StartsWith("核鉴 CoreSpec（管理员）", initElevated);
        Assert.True(initElevated.Length <= 127);

        string initStandard = TrayIconRenderer.BuildSafeTooltip(null, isElevated: false);
        Assert.StartsWith("核鉴 CoreSpec", initStandard);
        Assert.DoesNotContain("管理员", initStandard);
        Assert.True(initStandard.Length <= 127);

        var hugeFrame = new FullCapturedFrame(
            TimestampMs: 1,
            TimeLabel: "12:00:00",
            TotalProcessCount: 999,
            TotalThreadCount: 9999,
            TotalHandleCount: 99999,
            HealthLevel: "crit",
            HealthReason: "test",
            Cpu: new CpuTelemetry("Long Brand", 32, 16, true, 8, 8, 3.5, 5.1, 99.9, 99.9, 31.9, 70.0, 29.9, 5.0, 2.0, 88.0, Array.Empty<CoreSample>()),
            Memory: new MemoryTelemetry(128, 127.9, 0.1, 99.9, 9999.9, 9999.9, 9999.9, 99.9, 100, 100, 10, 10, 1, 5, 2, 2, 10, false, 1, 2.0, "huge"),
            Disk: new DiskTelemetry(9999, 9999, 99999, 100, 10, Array.Empty<DiskDriveTelemetry>()),
            Network: new NetworkTelemetry(9999.9, 9999.9, 100, 100, 10, 10, 1, 2, 3, Array.Empty<NetworkAdapterTelemetry>(), Array.Empty<NetworkConnectionEntry>(), true, "active"),
            Gpu: new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>()),
            Self: new SelfOverheadTelemetry(1, 0.01, 10, 0, 0, 1, 1, 10, 10, 100),
            AllProcesses: Array.Empty<ProcessEntry>());

        string fullElev = TrayIconRenderer.BuildSafeTooltip(hugeFrame, isElevated: true);
        Assert.StartsWith("核鉴 CoreSpec（管理员）", fullElev);
        Assert.True(fullElev.Length <= 127);
    }

    [Fact]
    public void FlyoutNetFormatting_BytesAndBitsModes_NeverEmitNakedMUnit()
    {
        var net = new NetworkTelemetry(
            PhysicalDownMbps: 12.8,
            PhysicalUpMbps: 3.2,
            LoopbackDownMbps: 0.4,
            LoopbackUpMbps: 0.4,
            ActiveTcpCount: 4,
            ActiveUdpCount: 2,
            LoopbackConnCount: 1,
            LanConnCount: 2,
            WanConnCount: 3,
            Adapters: Array.Empty<NetworkAdapterTelemetry>(),
            Connections: Array.Empty<NetworkConnectionEntry>());

        string cardBytes = FlyoutHudForm.FormatNetCardSubline(net, "bytes");
        Assert.Contains("MB/s", cardBytes);
        Assert.Contains("KB/s", cardBytes); // loopback 0.8 Mbps = 100 KB/s
        Assert.DoesNotContain("Mbps", cardBytes);

        string cardBits = FlyoutHudForm.FormatNetCardSubline(net, "bits");
        Assert.Contains("Mbps", cardBits);
        Assert.Contains("Kbps", cardBits);
        Assert.DoesNotContain("MB/s", cardBits);

        string singleBytes = FlyoutHudForm.FormatNetMbps(80.0, "bytes");
        Assert.Equal("10.0 MB/s", singleBytes);
        string singleBits = FlyoutHudForm.FormatNetMbps(80.0, "bits");
        Assert.Equal("80.0 Mbps", singleBits);

        string rowBytes = FlyoutHudForm.FormatNetRowRate(2_097_152, 524_288, "bytes");
        Assert.EndsWith("MB/s", rowBytes);
        string rowBits = FlyoutHudForm.FormatNetRowRate(2_000_000, 500_000, "bits");
        Assert.EndsWith("Mbps", rowBits);
    }
}
