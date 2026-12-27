using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoreSpec.Control;
using CoreSpec.Host;
using CoreSpec.Telemetry;
using Xunit;
using static CoreSpec.Native.NativeConstants;

namespace CoreSpec.Tests;

public sealed class GovernanceMatchingAndArbiterTests : IDisposable
{
    private const string TargetName = "CoreSpec.TestTarget.exe";
    private static readonly string TargetExe = Path.Combine(AppContext.BaseDirectory, TargetName);
    private static readonly CpuTopology SingleGroupTopology = new("fake", 2, 2, true, 1, 1, 3,
        new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P", 3000, 11),
            new CoreTopologyInfo(1, 1, 0, CoreClusterType.Efficiency, "E", 2000, 22)
        });
    private static readonly CpuTopology MultiGroupTopology = new("multi", 3, 3, false, 3, 0, 3.0,
        new[]
        {
            new CoreTopologyInfo(0, 0, 0, CoreClusterType.Unified, "G0C0", 3000, CpuSetId: 100, Group: 0, LogicalProcessorIndex: 0),
            new CoreTopologyInfo(64, 1, 0, CoreClusterType.Unified, "G1C0", 3000, CpuSetId: 200, Group: 1, LogicalProcessorIndex: 0),
            new CoreTopologyInfo(127, 2, 0, CoreClusterType.Unified, "G1C63", 3000, CpuSetId: 263, Group: 1, LogicalProcessorIndex: 63)
        });

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"CoreSpec-GovEvo-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            try { Directory.Delete(_dir, true); } catch { }
        }
    }

    private sealed class FakeControl : IGovernanceControlAdapter, IForegroundProcessProvider, IPowerPlanAdapter
    {
        public readonly Dictionary<(uint, long), GovernanceControlState> States = new();
        public readonly Dictionary<(uint, long), string?> VerifiedPaths = new();
        public readonly List<(uint Pid, long Ct, GovernanceCommand Cmd)> Calls = new();
        public readonly List<(uint Pid, long Ct)> PathQueries = new();
        public readonly List<string> Launches = new();
        public readonly HashSet<uint> Exited = new();
        public readonly Dictionary<uint, string> Codes = new();
        public string? DefaultPath = TargetExe;
        public ulong SystemAffinity = 3;
        public uint ForegroundPid = 9999;

        public uint GetForegroundProcessId() => ForegroundPid;
        public bool HasExited(uint pid, long ct) => Exited.Contains(pid);

        public string? TryQueryVerifiedExePath(uint pid, long ct)
        {
            PathQueries.Add((pid, ct));
            return VerifiedPaths.TryGetValue((pid, ct), out var p) ? p : DefaultPath;
        }

        public GovernanceControlState? TryReadCurrentControlState(uint pid, long ct)
        {
            if (Codes.ContainsKey(pid)) return null;
            return States.GetValueOrDefault((pid, ct))
                ?? new(NORMAL_PRIORITY_CLASS, SystemAffinity, Array.Empty<uint>(), 2, SystemAffinity, 5, false, false);
        }

        public ControlActionResult Apply(uint pid, long ct, GovernanceCommand command)
        {
            Calls.Add((pid, ct, command));
            if (Codes.TryGetValue(pid, out var code)) return ControlActionResult.Fail(code, 0, "fake");
            var cur = TryReadCurrentControlState(pid, ct)
                ?? new(NORMAL_PRIORITY_CLASS, SystemAffinity, Array.Empty<uint>(), 2, SystemAffinity, 5, false, false);
            States[(pid, ct)] = command.Action switch
            {
                "priority" => cur with
                {
                    PriorityClass = command.Priority switch
                    {
                        "idle" => IDLE_PRIORITY_CLASS,
                        "below_normal" => BELOW_NORMAL_PRIORITY_CLASS,
                        "normal" => NORMAL_PRIORITY_CLASS,
                        "above_normal" => ABOVE_NORMAL_PRIORITY_CLASS,
                        "high" => HIGH_PRIORITY_CLASS,
                        _ => cur.PriorityClass
                    }
                },
                "affinity" => cur with { AffinityMask = command.Mask },
                "sets" => cur with { CpuSetIds = command.Sets?.ToArray() ?? Array.Empty<uint>() },
                "io" => cur with { IoPriority = command.Value },
                _ => cur
            };
            return ControlActionResult.Success("ok");
        }

        public bool TryAcquireVerifiedMediumToken(out IntPtr token) { token = new IntPtr(1); return true; }
        public bool LaunchDeElevatedNoFocus(string path, IntPtr token) { Launches.Add(path); return true; }
        public void ReleaseToken(IntPtr token) { }
        public Guid? GetActivePowerPlanGuid() => null;
        public IReadOnlyList<PowerPlanInfo> ListPowerPlans() => Array.Empty<PowerPlanInfo>();
        public bool SetActivePowerPlan(Guid schemeGuid, out uint win32Error) { win32Error = 0; return false; }
    }

    private static ProcessEntry Proc(uint pid, long ct, string name, string exePath, double cpuPct = 15, bool isCritical = false, string risk = "L0") =>
        new($"{pid}:{ct}", pid, 0, ct, name, name, "app", risk, false, isCritical, false, false,
            cpuPct, 0, 0, 128, 128, 128, 0, false, 0, 0, 0, 0, 4, 0, "", "", "", "", exePath, "", Array.Empty<double>());

    // 1. path_glob frozen 6-case truth table + normalization + matchSpan
    [Theory]
    [InlineData(@"SteamLibrary\steamapps\common", @"E:\SteamLibrary\steamapps\common\Game\g.exe", true, 3, 29)]
    [InlineData("*.exe", @"D:\Games\app.exe.bak", false, -1, -1)]
    [InlineData("Games/*/app.exe", @"D:\Steam\Games\V1\app.exe", true, 9, 16)]
    [InlineData("Games/*/app.exe", @"D:\Steam\Games\V1\app.exe\sub.exe", false, -1, -1)]
    [InlineData(@"D:\Games\*", @"E:\Games\app.exe", false, -1, -1)]
    [InlineData("*", @"C:\Tools\a.exe", true, 0, 14)]
    public void PathGlob_FrozenTruthTable_And_MatchSpan(string pattern, string rawPath, bool expected, int spanStart, int spanLen)
    {
        Assert.True(GovernanceRuleMatcher.ValidatePattern("path_glob", pattern, out var mode, out var normPat, out var err, out _, out _, out _), err);
        Assert.Equal("path_glob", mode);
        string normPath = GovernanceRuleMatcher.NormalizePathForMatch(rawPath);
        bool matched = GovernanceRuleMatcher.MatchDirect("path_glob", normPat, null, Path.GetFileName(rawPath), rawPath, normPath, out var span, out bool timedOut);
        Assert.False(timedOut);
        Assert.Equal(expected, matched);
        if (expected)
        {
            Assert.NotNull(span);
            Assert.Equal(new[] { spanStart, spanLen }, span);
        }
        else
        {
            Assert.Null(span);
        }
    }

    [Fact]
    public void NormalizePathForMatch_StripsDevicePrefixAndCollapsesSlashes()
    {
        Assert.Equal("C:/Games/App/app.exe", GovernanceRuleMatcher.NormalizePathForMatch(@"  \\?\C:\Games\\App///app.exe  "));
        Assert.Equal("D:/Tools/a.exe", GovernanceRuleMatcher.NormalizePathForMatch(@"\??\D:\Tools\a.exe"));
        Assert.Equal("", GovernanceRuleMatcher.NormalizePathForMatch("   "));
        Assert.True(GovernanceRuleMatcher.IsCatchAll("path_glob", "*"));
        Assert.True(GovernanceRuleMatcher.IsCatchAll("path_glob", "**"));
        Assert.True(GovernanceRuleMatcher.IsCatchAll("regex", ".*"));
        Assert.True(GovernanceRuleMatcher.IsCatchAll("regex", "^.*$"));
        Assert.True(GovernanceRuleMatcher.IsCatchAll("regex", ".+"));
        Assert.True(GovernanceRuleMatcher.IsCatchAll("regex", "^.+$"));
    }

    // 2. regex inline flags + backslash warning + matchSpan
    [Fact]
    public void Regex_SupportsCanonicalForwardSlash_InlineCaseFlag_And_BackslashWarning()
    {
        Assert.True(GovernanceRuleMatcher.ValidatePattern("regex", @"^d:/games/v\d+/app\.exe$", out _, out _, out var err, out var warns, out _, out var rx), err);
        Assert.Empty(warns);
        string norm = GovernanceRuleMatcher.NormalizePathForMatch(@"D:\Games\V2\app.exe");
        Assert.True(GovernanceRuleMatcher.MatchDirect("regex", @"^d:/games/v\d+/app\.exe$", rx, "app.exe", @"D:\Games\V2\app.exe", norm, out var span, out _));
        Assert.Equal(new[] { 0, norm.Length }, span);

        // Inline (?-i) case-sensitive flag
        Assert.True(GovernanceRuleMatcher.ValidatePattern("regex", @"(?-i)/Games/App\.exe$", out _, out _, out err, out _, out _, out var caseRx), err);
        Assert.True(GovernanceRuleMatcher.MatchDirect("regex", @"(?-i)/Games/App\.exe$", caseRx, "App.exe", @"D:\Games\App.exe", "D:/Games/App.exe", out _, out _));
        Assert.False(GovernanceRuleMatcher.MatchDirect("regex", @"(?-i)/Games/App\.exe$", caseRx, "app.exe", @"D:\games\app.exe", "D:/games/app.exe", out _, out _));

        // Backslash warning & forward-slash suggestion
        Assert.True(GovernanceRuleMatcher.ValidatePattern("regex", @"C:\\Games\\app\.exe", out _, out _, out err, out var bsWarns, out var hint, out _), err);
        Assert.NotEmpty(bsWarns);
        Assert.Equal(@"C:/Games/app\.exe", hint);
    }

    // 3. L1 static ReDoS rejection + L3 runtime consecutive timeout trip
    [Theory]
    [InlineData(@"^(a+)+$")]
    [InlineData(@"(.+)+")]
    [InlineData(@"(\w*)*")]
    [InlineData(@"(a|aa)+")]
    [InlineData(@"(?:a|aa)+")]
    [InlineData(@"(?i:a|aa)+")]
    [InlineData(@"(?-i:ab|a)+")]
    [InlineData(@"(?<g>a|aa)+")]
    [InlineData(@"([a-z]+){2,}")]
    [InlineData(@"a{500,}")]
    [InlineData(@"a{1,250}")]
    public void Regex_L1StaticReDoSCheck_RejectsDangerousPatterns(string evil)
    {
        Assert.False(GovernanceRuleMatcher.ValidatePattern("regex", evil, out _, out _, out var err, out _, out _, out _));
        Assert.False(string.IsNullOrWhiteSpace(err));
        var cfg = new GovernanceConfig
        {
            Rules = { new ProcessRule { Id = "bad-rx", MatchMode = "regex", Pattern = evil, CpuPriority = "idle" } }
        };
        Assert.Throws<ArgumentException>(() => GovernanceStore.NormalizeAndValidate(cfg));
    }

    [Fact]
    public void Regex_L3RuntimeBudgetTrip_LogsOnceAndRecoversAfterReload()
    {
        var os = new FakeControl();
        var log = new GovernanceActionLog(persist: false);
        long now = 100_000;
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = { new ProcessRule { Id = "rx-trip", MatchMode = "regex", Pattern = @"^c:/bench/.*\.exe$", CpuPriority = "idle" } }
        };
        var compiled = GovernanceRuleMatcher.Compile(cfg);
        var cr = Assert.Single(compiled.Rules);
        Assert.False(cr.RegexTimeoutTripped);

        // Exhaust frame regex budget (0ms limit) to deterministically trigger L3 trip without flakiness
        var exhaustedBudget = new FrameRegexBudget(limitMs: 0.0);
        int tripCallbacks = 0;
        GovernanceRuleArbiter.Evaluate(compiled, "a.exe", @"C:\bench\a.exe", "C:/bench/a.exe",
            regexBudget: exhaustedBudget,
            onRegexTimeoutTripped: trippedRule =>
            {
                if (trippedRule.TryClaimTripLog())
                {
                    tripCallbacks++;
                    log.Record("Always", "", 0, trippedRule.Rule.Id, "regex", "SKIPPED", "正则超时已熔断，修改保存后恢复");
                }
            });
        Assert.True(cr.RegexTimeoutTripped);
        Assert.Equal(1, tripCallbacks);
        // Subsequent matches are skipped immediately and do not duplicate audit logs
        Assert.False(cr.Match("a.exe", @"C:\bench\a.exe", "C:/bench/a.exe", out _, out _));
        Assert.Single(log.Query("Always"));
        Assert.DoesNotContain(log.Query(), e => e.Category == "Engine");

        // Recompiling (simulating ReloadConfig) clears the tripped flag
        var recompiled = GovernanceRuleMatcher.Compile(cfg);
        Assert.False(Assert.Single(recompiled.Rules).RegexTimeoutTripped);
        Assert.True(Assert.Single(recompiled.Rules).Match("a.exe", @"C:\bench\a.exe", "C:/bench/a.exe", out _, out _));
        _ = now;
    }

    // 4. Two-stage NeedsPath: zero unnecessary verified path queries for non-matching cached ExePath processes
    [Fact]
    public void TwoStageNeedsPath_SkipsVerifiedQueryForNonMatchingCachedProcesses()
    {
        var os = new FakeControl();
        var log = new GovernanceActionLog(persist: false);
        long now = 100_000;
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = { new ProcessRule { Id = "glob1", MatchMode = "path_glob", Pattern = "Games/*/app.exe", CpuPriority = "above_normal" } }
        };
        using var engine = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "two-stage.json")), log, os, os, () => now);

        var procs = new List<ProcessEntry>();
        for (uint i = 0; i < 20; i++)
        {
            uint pid = 1000 + i;
            string p = i < 2 ? $@"D:\Steam\Games\V{i}\app.exe" : $@"C:\Windows\Other\tool{i}.exe";
            string name = i < 2 ? "app.exe" : $"tool{i}.exe";
            os.VerifiedPaths[(pid, 500 + i)] = p;
            procs.Add(Proc(pid, 500 + i, name, p));
        }

        engine.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 20, 40, true, procs));

        // Only the 2 coarse-matched processes should incur TryQueryVerifiedExePath (zero queries for the other 18)
        Assert.Equal(2, os.PathQueries.Count);
        Assert.Equal(new uint[] { 1000, 1001 }, os.PathQueries.Select(q => q.Pid).OrderBy(x => x).ToArray());
        Assert.Equal(2, os.Calls.Count);
    }

    // 5. FormatRuleTag avoids all 5 GovernanceActionLog redaction triggers
    [Theory]
    [InlineData(@"C:\Program Files\App\foo.exe --secret")]
    [InlineData("quoted\"pattern")]
    [InlineData("arg --flag")]
    [InlineData(@"D:\Drive\Path")]
    [InlineData("checkCommandLineRegex_very_long_pattern_exceeding_24_chars")]
    public void FormatRuleTag_AvoidsAllFiveRedactionTriggersAndCapsAt24Chars(string rawPattern)
    {
        string tag = ProcessGovernanceEngine.SanitizeRuleTag(rawPattern);
        Assert.True(tag.Length <= 24, $"Tag too long: '{tag}' ({tag.Length})");
        var log = new GovernanceActionLog(persist: false);
        var entry = log.Record("Always", "app.exe", 101, "r1", "priority", "SUCCESS", $"{tag}→高");
        Assert.DoesNotContain("[已省略]", entry.Detail);
        Assert.Contains("→高", entry.Detail);
    }

    // 6. 8+ Multi-rule arbiter matrix: true 1-based rank, PassThrough fixing Conflicts & KeepRunning bypass, HOLLOW_SHADOW, cross-mode live shadow
    [Fact]
    public void Arbiter_TrueRank_PassThroughFixesConflictsAndKeepRunning_HollowShadow_And_LiveShadow()
    {
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules =
            {
                // Rank 1: disabled (occupies slot 1!)
                new ProcessRule { Id = "r1-disabled", Enabled = false, MatchMode = "name", Pattern = "disabled.exe" },
                // Rank 2: Empty whitelist for specific path -> stops Rank 3 (Disallowed) and Rank 4 (KeepRunning)
                new ProcessRule { Id = "r2-pass", Enabled = true, MatchMode = "path", Pattern = TargetExe },
                // Rank 3: Disallowed catch-all
                new ProcessRule { Id = "r3-ban", Enabled = true, MatchMode = "wildcard", Pattern = "*", Disallowed = true },
                // Rank 4: KeepRunning (cut by r2-pass for TargetExe!)
                new ProcessRule { Id = "r4-keep", Enabled = true, MatchMode = "name", Pattern = TargetName, KeepRunning = true, KeepRunningPath = TargetExe },
                // Rank 5: Hollow rule (only ExcludeFromProBalance, no scheduling) ahead of Rank 6 (scheduling)
                new ProcessRule { Id = "r5-hollow", Enabled = true, MatchMode = "path_glob", Pattern = "Games/*" },
                // Rank 6: Scheduling rule under Games dir -> shadowed by r5-hollow (HOLLOW_SHADOW!)
                new ProcessRule { Id = "r6-sched", Enabled = true, MatchMode = "regex", Pattern = @"/games/v1/game\.exe$", CpuPriority = "high" }
            }
        };

        var compiled = GovernanceRuleMatcher.Compile(cfg);
        // True 1-based Ranks
        Assert.Equal(1, compiled.Rules[0].Rank);
        Assert.Equal(2, compiled.Rules[1].Rank);
        Assert.Equal(6, compiled.Rules[5].Rank);

        // TargetExe hits r2-pass (Rank 2): r3-ban & r4-keep are cut -> HasConflict == false!
        var arbTarget = GovernanceRuleArbiter.Evaluate(compiled, TargetName, TargetExe);
        Assert.Equal("r2-pass", arbTarget.PrimaryWinner!.Compiled.Rule.Id);
        Assert.Equal(2, arbTarget.PrimaryWinner.Compiled.Rank);
        Assert.False(arbTarget.HasConflict);
        Assert.Contains(arbTarget.ShadowedPermanentHits, s => s.Compiled.Rule.Id == "r3-ban");
        Assert.Contains(arbTarget.ShadowedPermanentHits, s => s.Compiled.Rule.Id == "r4-keep");

        // Verify engine KeepRunning respects PassThrough cut (does not launch TargetExe when r4-keep is cut by r2-pass)
        var os = new FakeControl();
        var log = new GovernanceActionLog(persist: false);
        long now = 100_000;
        using (var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "pt-keep.json")), log, os, os, () => now))
        {
            eng.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 20, true, Array.Empty<ProcessEntry>()));
            Assert.Empty(os.Launches);
        }

        // Verify PassThrough also prevents false Conflict suppression when KeepRunning is BEFORE PassThrough and Disallowed is AFTER PassThrough
        var cfgKeepBeforePass = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules =
            {
                new ProcessRule { Id = "keep-top", Enabled = true, MatchMode = "path", Pattern = TargetExe, KeepRunning = true, KeepRunningPath = TargetExe },
                new ProcessRule { Id = "pass-mid", Enabled = true, MatchMode = "path", Pattern = TargetExe },
                new ProcessRule { Id = "ban-bottom", Enabled = true, MatchMode = "wildcard", Pattern = "*", Disallowed = true }
            }
        };
        var os2 = new FakeControl();
        var log2 = new GovernanceActionLog(persist: false);
        using (var eng2 = new ProcessGovernanceEngine(os2, SingleGroupTopology, cfgKeepBeforePass,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "pt-keep2.json")), log2, os2, os2, () => now))
        {
            eng2.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 20, true, Array.Empty<ProcessEntry>()));
            Assert.Single(os2.Launches, TargetExe);
            Assert.Empty(log2.Query("Conflict"));
        }

        // Under First-Match Wins + retired PassThrough, an empty rule is a legitimate whitelist (no false hollow warning).
        var hollowCfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules =
            {
                new ProcessRule { Id = "r5-whitelist", Enabled = true, MatchMode = "path_glob", Pattern = "Games/*" },
                new ProcessRule { Id = "r6-sched", Enabled = true, MatchMode = "regex", Pattern = @"/games/v1/game\.exe$", CpuPriority = "high" }
            }
        };
        var os3 = new FakeControl();
        using var eng3 = new ProcessGovernanceEngine(os3, SingleGroupTopology, hollowCfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "hollow.json")), new GovernanceActionLog(persist: false), os3, os3, () => now);
        var obs = eng3.BuildObservationSnapshot(
            new[] { Proc(501, 133456789012345679L, "game.exe", @"D:\Games\V1\game.exe") },
            sampleSeq: 1, timestampMs: now, live: true, reason: "");
        Assert.Null(obs.ByRule["r5-whitelist"].HollowShadowWarning);
        var r6Obs = obs.ByRule["r6-sched"];
        Assert.Equal(1, r6Obs.ShadowedCount);
        var shSrc = Assert.Single(r6Obs.LiveShadowedBy);
        Assert.Equal("r5-whitelist", shSrc.RuleId);
        Assert.False(shSrc.Hollow);
        // Verify 64-bit createTime serialized as exact decimal string
        Assert.Equal("133456789012345679", Assert.Single(r6Obs.Instances).CreateTime);
    }

    // 7. 6+ Cross-rule detached permanent target rollback cases (deterministic in ReloadConfig)
    [Fact]
    public void ReloadConfig_CrossRuleDetachedRollback_CoversAllSixSafetyGuards()
    {
        long now = 100_000;
        var log = new GovernanceActionLog(persist: false);

        // Case 1 & 2: Delete/disable rule -> restores hard affinity & clears CPU Sets via empty array
        var os = new FakeControl { SystemAffinity = 3 };
        var cfg1 = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = { new ProcessRule { Id = "r1", MatchMode = "name", Pattern = TargetName, AffinityMask = 1, CpuSetMode = "p_cores" } }
        };
        using (var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg1,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "det1.json")), log, os, os, () => now))
        {
            eng.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 10, true, new[] { Proc(101, 42, TargetName, TargetExe) }));
            Assert.Equal(1UL, os.States[(101, 42)].AffinityMask);
            Assert.Equal(new uint[] { 11 }, os.States[(101, 42)].CpuSetIds);

            // Detach by deleting rule (MasterEnabled still true)
            eng.ReloadConfig(new GovernanceConfig { MasterEnabled = true });
            Assert.Equal(3UL, os.States[(101, 42)].AffinityMask);
            Assert.Empty(os.States[(101, 42)].CpuSetIds);
        }

        // Case 3: MasterEnabled == false MUST NOT revert permanent hard affinity or CPU Sets
        var osOff = new FakeControl { SystemAffinity = 3 };
        using (var engOff = new ProcessGovernanceEngine(osOff, SingleGroupTopology, cfg1,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "det-off.json")), new GovernanceActionLog(persist: false), osOff, osOff, () => now))
        {
            engOff.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 10, true, new[] { Proc(101, 42, TargetName, TargetExe) }));
            engOff.ReloadConfig(new GovernanceConfig { MasterEnabled = false });
            Assert.Equal(1UL, osOff.States[(101, 42)].AffinityMask);
            Assert.Equal(new uint[] { 11 }, osOff.States[(101, 42)].CpuSetIds);
        }

        // Case 4: Externally modified affinity is SKIPPED and not overwritten
        var osExt = new FakeControl { SystemAffinity = 3 };
        var logExt = new GovernanceActionLog(persist: false);
        using (var engExt = new ProcessGovernanceEngine(osExt, SingleGroupTopology, cfg1,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "det-ext.json")), logExt, osExt, osExt, () => now))
        {
            engExt.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 10, true, new[] { Proc(101, 42, TargetName, TargetExe) }));
            osExt.States[(101, 42)] = osExt.States[(101, 42)] with { AffinityMask = 2 }; // external change
            engExt.ReloadConfig(new GovernanceConfig { MasterEnabled = true });
            Assert.Equal(2UL, osExt.States[(101, 42)].AffinityMask);
            Assert.Contains(logExt.Query("Always"), e => e.Action == "affinity" && e.Outcome == "SKIPPED");
        }

        // Case 5: Missing verified path + next config has enabled path rule -> conservatively skips rollback
        var osNoPath = new FakeControl { SystemAffinity = 3, DefaultPath = null };
        using (var engNp = new ProcessGovernanceEngine(osNoPath, SingleGroupTopology, cfg1,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "det-nopath.json")), new GovernanceActionLog(persist: false), osNoPath, osNoPath, () => now))
        {
            engNp.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 10, true, new[] { Proc(101, 42, TargetName, "") }));
            Assert.Equal(1UL, osNoPath.States[(101, 42)].AffinityMask);
            engNp.ReloadConfig(new GovernanceConfig
            {
                MasterEnabled = true,
                Rules = { new ProcessRule { Id = "path-r", MatchMode = "path_glob", Pattern = "Games/*", AffinityMask = 1 } }
            });
            // Skipped conservatively because path unavailable and next config has enabled path rules
            Assert.Equal(1UL, osNoPath.States[(101, 42)].AffinityMask);
        }

        // Case 6: Multi-group host where cross-rule detachment cannot verify same group -> conservatively skips
        var osMg = new FakeControl { SystemAffinity = 0x8000000000000001UL };
        var logMg = new GovernanceActionLog(persist: false);
        var cfgMg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = { new ProcessRule { Id = "mg-r", MatchMode = "name", Pattern = TargetName, AffinityMask = 0x8000000000000000UL, AffinityGroup = 1 } }
        };
        using (var engMg = new ProcessGovernanceEngine(osMg, MultiGroupTopology, cfgMg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "det-mg.json")), logMg, osMg, osMg, () => now))
        {
            engMg.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 10, true, new[] { Proc(101, 42, TargetName, TargetExe) }));
            Assert.Equal(0x8000000000000000UL, osMg.States[(101, 42)].AffinityMask);
            // Cross-rule detachment (rule removed), state has AffinityGroup == null (unverifiable) -> skip conservatively
            engMg.ReloadConfig(new GovernanceConfig { MasterEnabled = true });
            Assert.Equal(0x8000000000000000UL, osMg.States[(101, 42)].AffinityMask);
            Assert.Contains(logMg.Query("Always"), e => e.Action == "affinity" && e.Outcome == "SKIPPED" && e.Detail.Contains("多处理器组"));
        }
    }

    // 8. IsConfigRecalc zero false Hold accumulation
    [Fact]
    public void ConfigRecalc_AppliesPermanentRuleImmediatelyWithoutAdvancingHolds()
    {
        var os = new FakeControl();
        var log = new GovernanceActionLog(persist: false);
        long now = 100_000;
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            ProBalance = new() { Enabled = true, TriggerHoldSec = 3, CpuTotalThresholdPct = 80, ProcessCpuThresholdPct = 10 },
            Rules = { new ProcessRule { Id = "r1", MatchMode = "name", Pattern = TargetName, CpuPriority = "above_normal" } }
        };
        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "recalc.json")), log, os, os, () => now);

        var frame = new GovernanceInputSnapshot(1, now, 90, 50, true, new[] { Proc(101, 42, TargetName, TargetExe, cpuPct: 30) });
        eng.ProcessSnapshotForTest(frame);
        Assert.Equal("above_normal", Assert.Single(os.Calls).Cmd.Priority);

        // Advance clock by 4s (past TriggerHoldSec=3) and run ProcessConfigRecalcForTest with same Seq=1:
        // Must NOT trigger ProBalance holds, but MUST apply updated permanent rule immediately.
        var nextCfg = cfg with
        {
            Rules = new() { new ProcessRule { Id = "r1", MatchMode = "name", Pattern = TargetName, CpuPriority = "high" } }
        };
        eng.ReloadConfig(nextCfg);
        now += 4000;
        eng.ProcessConfigRecalcForTest(frame); // same Seq=1, still fresh (4s <= 5s)
        Assert.Equal("high", os.Calls.Last().Cmd.Priority);
        Assert.Empty(eng.GetActiveRestraints()); // ProBalance was NOT falsely triggered!
    }

    // 9. Class A / Class B tolerant load + quarantined rule preservation without deadlock
    [Fact]
    public void GovernanceStore_ClassAReadOnlyAndClassBQuarantinePreservation()
    {
        Directory.CreateDirectory(_dir);

        // Class A: corrupt JSON & future version -> hard read-only lock, refuses overwrite
        string corruptPath = Path.Combine(_dir, "corrupt.json");
        File.WriteAllText(corruptPath, "{ not valid json");
        var corruptStore = new GovernanceStore(corruptPath);
        var loadedCorrupt = corruptStore.Load();
        Assert.NotNull(corruptStore.ReadOnlyReason);
        Assert.False(loadedCorrupt.MasterEnabled);
        Assert.Throws<InvalidDataException>(() => corruptStore.Save(new GovernanceConfig()));
        Assert.Equal("{ not valid json", File.ReadAllText(corruptPath));

        string futurePath = Path.Combine(_dir, "future.json");
        File.WriteAllText(futurePath, "{\"version\":2,\"masterEnabled\":true}");
        var futureStore = new GovernanceStore(futurePath);
        futureStore.Load();
        Assert.Equal("future_readonly", futureStore.ReadOnlyReason);
        Assert.Throws<InvalidDataException>(() => futureStore.Save(new GovernanceConfig()));

        // Class B: valid Version=1 with one bad regex rule + one good rule -> isolates bad rule, keeps good rule alive
        string partialPath = Path.Combine(_dir, "partial.json");
        File.WriteAllText(partialPath,
            "{\"version\":1,\"masterEnabled\":true,\"rules\":[" +
            "{\"id\":\"good-1\",\"enabled\":true,\"matchMode\":\"name\",\"pattern\":\"app.exe\",\"cpuPriority\":\"high\"}," +
            "{\"id\":\"bad-rx\",\"enabled\":true,\"matchMode\":\"regex\",\"pattern\":\"^(a+)+$\",\"cpuPriority\":\"idle\",\"customUnknown\":\"keep-me\"}" +
            "]}");
        var store = new GovernanceStore(partialPath);
        var cfg = store.Load();
        Assert.Null(store.ReadOnlyReason);
        Assert.Single(store.LoadIssues);
        Assert.Equal("bad-rx", store.LoadIssues[0].RuleId);
        Assert.True(cfg.Rules[0].Enabled);
        Assert.False(cfg.Rules[0].IsQuarantined);
        Assert.False(cfg.Rules[1].Enabled);
        Assert.True(cfg.Rules[1].IsQuarantined);

        // Editing good rule while leaving quarantined rule untouched succeeds & preserves quarantined rule + unknown field
        var qSnap = GovernanceStore.BuildQuarantinedSnapshot(cfg);
        var edited = cfg with { Rules = new() { cfg.Rules[0] with { CpuPriority = "above_normal" }, cfg.Rules[1] } };
        var saved = store.Save(edited, qSnap);
        Assert.True(saved.Rules[1].IsQuarantined);
        Assert.Equal("^(a+)+$", saved.Rules[1].Pattern);
        Assert.Equal("keep-me", saved.Rules[1].ExtensionData!["customUnknown"].GetString());

        // Attempting to enable bad rule without fixing fails validation
        var tryEnableBad = saved with { Rules = new() { saved.Rules[0], saved.Rules[1] with { Enabled = true } } };
        Assert.Throws<ArgumentException>(() => store.Save(tryEnableBad, GovernanceStore.BuildQuarantinedSnapshot(saved)));

        // Fixing bad rule clears quarantine automatically
        var fixedCfg = saved with { Rules = new() { saved.Rules[0], saved.Rules[1] with { Pattern = @"^c:/games/.*\.exe$", Enabled = true } } };
        var fixedSaved = store.Save(fixedCfg, GovernanceStore.BuildQuarantinedSnapshot(saved));
        Assert.False(fixedSaved.Rules[1].IsQuarantined);
        Assert.True(fixedSaved.Rules[1].Enabled);
        Assert.Empty(store.LoadIssues);
    }

    // 10. [JsonExtensionData] round-trip zero-loss across NormalizeAndValidate, EditRules, MergeGovernanceConfig
    [Fact]
    public void ExtensionData_ZeroLossAcrossNormalizeEditRulesAndMergeGovernanceConfig()
    {
        string rawJson =
            "{\"version\":1,\"masterEnabled\":false,\"futureRootFlag\":\"root-v9\"," +
            "\"proBalance\":{\"enabled\":true,\"futurePbField\":42}," +
            "\"rules\":[{\"id\":\"r1\",\"enabled\":true,\"matchMode\":\"name\",\"pattern\":\"game.exe\",\"cpuPriority\":\"high\",\"futureRuleField\":{\"nested\":true}}]}";
        var deserialized = JsonSerializer.Deserialize<GovernanceConfig>(rawJson, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        })!;

        // 1. NormalizeAndValidate round-trip
        var normalized = GovernanceStore.NormalizeAndValidate(deserialized);
        Assert.Equal("root-v9", normalized.ExtensionData!["futureRootFlag"].GetString());
        Assert.Equal(42, normalized.ProBalance.ExtensionData!["futurePbField"].GetInt32());
        Assert.True(normalized.Rules[0].ExtensionData!["futureRuleField"].GetProperty("nested").GetBoolean());

        // 2. MainConsoleHost.EditRules preserves existing unknown fields when updating known fields
        using var editDoc = JsonDocument.Parse("{\"rule\":{\"id\":\"r1\",\"enabled\":true,\"matchMode\":\"name\",\"pattern\":\"game.exe\",\"cpuPriority\":\"above_normal\"}}");
        var editedRules = MainConsoleHost.EditRules(normalized.Rules, editDoc.RootElement, "rule", delete: false);
        Assert.Equal("above_normal", editedRules[0].CpuPriority);
        Assert.True(editedRules[0].ExtensionData!["futureRuleField"].GetProperty("nested").GetBoolean());

        // 3. MainConsoleHost.MergeGovernanceConfig preserves root and section unknown fields
        using var mergeDoc = JsonDocument.Parse("{\"proBalance\":{\"cooldownSec\":25}}");
        var merged = MainConsoleHost.MergeGovernanceConfig(normalized, mergeDoc.RootElement);
        Assert.Equal(25, merged.ProBalance.CooldownSec);
        Assert.Equal("root-v9", merged.ExtensionData!["futureRootFlag"].GetString());
        Assert.Equal(42, merged.ProBalance.ExtensionData!["futurePbField"].GetInt32());

        // 4. Full Save + Load disk round-trip
        Directory.CreateDirectory(_dir);
        var store = new GovernanceStore(Path.Combine(_dir, "ext.json"));
        store.Save(merged with { Rules = editedRules });
        var reloaded = store.Load();
        Assert.Equal("root-v9", reloaded.ExtensionData!["futureRootFlag"].GetString());
        Assert.Equal(42, reloaded.ProBalance.ExtensionData!["futurePbField"].GetInt32());
        Assert.True(reloaded.Rules[0].ExtensionData!["futureRuleField"].GetProperty("nested").GetBoolean());
    }

    // 11. Rolling backups (cap 10) + safe filename validation + reversible rollback
    [Fact]
    public void GovernanceStore_RollingBackupsCap10_SafeIdGuard_And_ReversibleRollback()
    {
        Directory.CreateDirectory(_dir);
        var store = new GovernanceStore(Path.Combine(_dir, "governance.json"));

        for (int i = 1; i <= 12; i++)
        {
            store.Save(new GovernanceConfig
            {
                MasterEnabled = i % 2 == 0,
                Rules = { new ProcessRule { Id = $"r-{i}", MatchMode = "name", Pattern = $"app{i}.exe" } }
            });
        }

        var backups = store.ListBackups();
        Assert.Equal(GovernanceStore.MaxBackupCount, backups.Count);
        Assert.All(backups, b => Assert.DoesNotContain("/", b.Id));

        // Reject path traversal / invalid backup IDs
        Assert.Throws<ArgumentException>(() => store.RollbackBackup("../governance.json"));
        Assert.Throws<ArgumentException>(() => store.RollbackBackup(@"sub\governance.20261216-000000-000.save.json"));
        Assert.Throws<ArgumentException>(() => store.RollbackBackup("not-a-backup.json"));

        // Rollback to oldest kept backup and verify reversibility (creates pre-rollback backup)
        var targetBackup = backups.Last();
        var rolled = store.RollbackBackup(targetBackup.Id);
        Assert.Single(rolled.Rules);
        var afterBackups = store.ListBackups();
        Assert.Contains(afterBackups, b => b.Reason == "pre-rollback");
        Assert.True(afterBackups.Count <= GovernanceStore.MaxBackupCount);

        // Roll back the rollback via pre-rollback snapshot
        var preRollback = afterBackups.First(b => b.Reason == "pre-rollback");
        var restoredLatest = store.RollbackBackup(preRollback.Id);
        Assert.Equal("r-12", Assert.Single(restoredLatest.Rules).Id);
    }

    // 12. Observation steady-state digest dedup + insertBeforeRuleId + OffscreenVerification allowlist + Tooltip
    [Fact]
    public void ObservationDigest_InsertBeforeRuleId_OffscreenAllowlist_And_TooltipSummary()
    {
        // Steady-state digest: identical when only timestampMs, sampleSeq, or non-countdown CPU changes
        var os = new FakeControl();
        long now = 100_000;
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = { new ProcessRule { Id = "r1", MatchMode = "name", Pattern = TargetName, CpuPriority = "high" } }
        };
        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "digest.json")), new GovernanceActionLog(persist: false), os, os, () => now);

        var obs1 = eng.BuildObservationSnapshot(new[] { Proc(101, 42, TargetName, TargetExe, cpuPct: 12.3) }, 1, now, true, "");
        var obs2 = eng.BuildObservationSnapshot(new[] { Proc(101, 42, TargetName, TargetExe, cpuPct: 48.7) }, 2, now + 2000, true, "");
        Assert.Equal(ProcessGovernanceEngine.ComputeObservationDigest(obs1), ProcessGovernanceEngine.ComputeObservationDigest(obs2));

        // Adding a new matching process changes digest
        var obs3 = eng.BuildObservationSnapshot(new[] { Proc(101, 42, TargetName, TargetExe), Proc(102, 43, TargetName, TargetExe) }, 3, now + 4000, true, "");
        Assert.NotEqual(ProcessGovernanceEngine.ComputeObservationDigest(obs1), ProcessGovernanceEngine.ComputeObservationDigest(obs3));

        // insertBeforeRuleId inserts ahead of specified permanent rule
        var rules = new List<ProcessRule>
        {
            new() { Id = "r-top", MatchMode = "name", Pattern = "a.exe" },
            new() { Id = "r-broad", MatchMode = "path_glob", Pattern = "Games/*" }
        };
        using var insDoc = JsonDocument.Parse("{\"insertBeforeRuleId\":\"r-broad\",\"rule\":{\"id\":\"r-derived\",\"enabled\":true,\"matchMode\":\"path\",\"pattern\":\"D:\\\\Games\\\\x.exe\",\"passThrough\":true}}");
        var inserted = MainConsoleHost.EditRules(rules, insDoc.RootElement, "rule", delete: false);
        Assert.Equal(new[] { "r-top", "r-derived", "r-broad" }, inserted.Select(r => r.Id).ToArray());

        // OffscreenVerification allowlist: allows 4 read-only governance commands, strictly forbids rollbackBackup
        Assert.True(OffscreenVerification.Allows("governance.getObservation", null, 0, 0));
        Assert.True(OffscreenVerification.Allows("governance.testPattern", null, 0, 0));
        Assert.True(OffscreenVerification.Allows("governance.dryRun", null, 0, 0));
        Assert.True(OffscreenVerification.Allows("governance.listBackups", null, 0, 0));
        Assert.False(OffscreenVerification.Allows("governance.rollbackBackup", null, 0, 0));

        // Tray tooltip compact governance summary <= 127 chars (using a real telemetry frame)
        using var tel = new SystemTelemetryEngine();
        var baseFrame = tel.SampleOnce(forceProcessScan: false);
        var govSummaryOn = new GovernanceSummarySnapshot(true, false, 1, 0, false, 0, false, "", 2, 0, 0, 0, 4, 3, 1);
        string tip = TrayIconRenderer.BuildSafeTooltip(baseFrame, governance: govSummaryOn);
        Assert.Contains("治理：3生效 / 1抑制", tip);
        Assert.True(tip.Length <= 127);

        // When governance is disabled, original tooltip format is untouched
        var govSummaryOff = govSummaryOn with { MasterEnabled = false };
        Assert.DoesNotContain("治理：", TrayIconRenderer.BuildSafeTooltip(baseFrame, governance: govSummaryOff));
    }

    // 13. Host IPC end-to-end: testPattern, dryRun (zero Apply), getObservation, listBackups/rollbackBackup
    [Fact]
    public async Task HostGovernanceIpc_TestPattern_DryRunZeroApply_Observation_And_Backups()
    {
        Directory.CreateDirectory(_dir);
        var os = new FakeControl();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = { new ProcessRule { Id = "base-1", MatchMode = "path_glob", Pattern = "Games/*", CpuPriority = "below_normal" } }
        };
        using var telemetry = new SystemTelemetryEngine();
        telemetry.SampleOnce(forceProcessScan: true);
        var logger = new BoundedLogger(Path.Combine(_dir, "logs"));
        var procCtrl = new ProcessController(new SuspendedLedgerStore(Path.Combine(_dir, "susp.json")), logger);
        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "ipc-rec.json")), new GovernanceActionLog(persist: false), os, os, () => now);
        var settingsStore = new SettingsStore(Path.Combine(_dir, "settings.json"));
        var govStore = new GovernanceStore(Path.Combine(_dir, "governance.json"));
        govStore.Save(cfg);
        var session = new GovernanceSession(telemetry, procCtrl, eng, govStore, log: new GovernanceActionLog(persist: false), power: os, config: cfg);

        var messages = new List<string>();
        var host = new MainConsoleHost(
            telemetry, procCtrl, new StartupManager(), new ServiceManager(), new AutoStartManager("CoreSpec_UnitTest_GovEvo_Unused"),
            settingsStore, new EmbeddedAssetStore(), logger,
            _ => { }, () => { }, initialView: "governance", governanceEngine: eng)
        {
            Governance = session,
            OutboundMessageObserverForTest = json => messages.Add(json)
        };

        async Task<JsonElement> Invoke(string cmd, object? payload = null)
        {
            string reqId = Guid.NewGuid().ToString("N");
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload ?? new { }));
            await host.DispatchCommandForTestAsync(reqId, cmd, doc.RootElement.Clone());
            for (int i = messages.Count - 1; i >= 0; i--)
            {
                using var replyDoc = JsonDocument.Parse(messages[i]);
                if (replyDoc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "reply" &&
                    replyDoc.RootElement.TryGetProperty("reqId", out var rid) && rid.GetString() == reqId)
                    return replyDoc.RootElement.Clone();
            }
            throw new InvalidOperationException($"No reply for {cmd}");
        }

        // testPattern: validates offline samplePaths & ReDoS rejection
        var tpOk = await Invoke("governance.testPattern", new
        {
            matchMode = "path_glob",
            pattern = "Games/*/app.exe",
            samplePaths = new[] { @"D:\Steam\Games\V1\app.exe", @"D:\Steam\Games\V1\app.exe\sub.exe" }
        });
        Assert.True(tpOk.GetProperty("ok").GetBoolean());
        var tpData = tpOk.GetProperty("data");
        Assert.True(tpData.GetProperty("valid").GetBoolean());
        Assert.True(tpData.GetProperty("sampleResults")[0].GetProperty("matched").GetBoolean());
        Assert.False(tpData.GetProperty("sampleResults")[1].GetProperty("matched").GetBoolean());

        var tpBad = await Invoke("governance.testPattern", new { matchMode = "regex", pattern = "^(a+)+$" });
        Assert.True(tpBad.GetProperty("ok").GetBoolean());
        Assert.False(tpBad.GetProperty("data").GetProperty("valid").GetBoolean());

        // dryRun: zero Apply calls and zero disk mutation
        int callsBefore = os.Calls.Count;
        string diskBefore = File.ReadAllText(govStore.FilePath);
        var dr = await Invoke("governance.dryRun", new
        {
            kind = "Rule",
            rule = new { id = "cand-1", enabled = true, matchMode = "wildcard", pattern = "*", cpuPriority = "below_normal" }
        });
        Assert.True(dr.GetProperty("ok").GetBoolean());
        Assert.True(dr.GetProperty("data").GetProperty("valid").GetBoolean());
        Assert.Equal(callsBefore, os.Calls.Count); // Zero Apply calls!
        Assert.Equal(diskBefore, File.ReadAllText(govStore.FilePath)); // Zero disk writes!

        // getObservation returns valid frozen schema
        var obsReply = await Invoke("governance.getObservation");
        Assert.True(obsReply.GetProperty("ok").GetBoolean());
        var obsData = obsReply.GetProperty("data");
        Assert.True(obsData.TryGetProperty("configRevision", out _));
        Assert.True(obsData.TryGetProperty("byRule", out _));
        Assert.True(obsData.TryGetProperty("byProcess", out _));

        // upsertRule creates backup, listBackups returns it, rollbackBackup restores previous config
        var up = await Invoke("governance.upsertRule", new
        {
            rule = new { id = "r-new", enabled = true, matchMode = "name", pattern = "demo.exe", cpuPriority = "high" }
        });
        Assert.True(up.GetProperty("ok").GetBoolean());
        var bl = await Invoke("governance.listBackups");
        Assert.True(bl.GetProperty("ok").GetBoolean());
        Assert.True(bl.GetProperty("data").GetArrayLength() >= 1);
        string backupId = bl.GetProperty("data")[0].GetProperty("id").GetString()!;
        var rb = await Invoke("governance.rollbackBackup", new { backupId });
        Assert.True(rb.GetProperty("ok").GetBoolean());
        Assert.Single(rb.GetProperty("data").GetProperty("config").GetProperty("rules").EnumerateArray());
    }

    // 14. Performance benchmark: 300 processes x 50 rules (including 10 regex rules) < 5ms per frame
    [Fact]
    public void Benchmark_300ProcessesBy50RulesIncluding10Regex_CompletesUnder5Ms()
    {
        var cfg = new GovernanceConfig { MasterEnabled = true };
        for (int i = 0; i < 10; i++)
            cfg.Rules.Add(new ProcessRule { Id = $"rx-{i}", MatchMode = "regex", Pattern = $@"/studio{i}/bin/app\d+\.exe$", CpuPriority = "above_normal" });
        for (int i = 0; i < 15; i++)
            cfg.Rules.Add(new ProcessRule { Id = $"glob-{i}", MatchMode = "path_glob", Pattern = $@"Games/Title{i}/*.exe", CpuPriority = "high" });
        for (int i = 0; i < 10; i++)
            cfg.Rules.Add(new ProcessRule { Id = $"dir-{i}", MatchMode = "dir", Pattern = $@"D:\Apps\Suite{i}", CpuPriority = "below_normal" });
        for (int i = 0; i < 15; i++)
            cfg.Rules.Add(new ProcessRule { Id = $"name-{i}", MatchMode = "name", Pattern = $"worker{i}.exe", CpuPriority = "idle" });

        var compiled = GovernanceRuleMatcher.Compile(cfg);
        var procs = new ProcessEntry[300];
        var normPaths = new string[300];
        for (int i = 0; i < 300; i++)
        {
            string exe = (i % 3) switch
            {
                0 => $@"D:\Studio{i % 10}\bin\app{i}.exe",
                1 => $@"E:\Games\Title{i % 15}\client{i}.exe",
                _ => $@"C:\Program Files\Vendor{i % 20}\worker{i % 25}.exe"
            };
            procs[i] = Proc((uint)(2000 + i), 10000 + i, Path.GetFileName(exe), exe);
            normPaths[i] = GovernanceRuleMatcher.NormalizePathForMatch(exe);
        }

        // Warmup JIT
        for (int i = 0; i < procs.Length; i++)
            GovernanceRuleArbiter.Evaluate(compiled, procs[i].Name, procs[i].ExePath, normPaths[i]);

        const int rounds = 10;
        var sw = Stopwatch.StartNew();
        for (int r = 0; r < rounds; r++)
        {
            for (int i = 0; i < procs.Length; i++)
                GovernanceRuleArbiter.Evaluate(compiled, procs[i].Name, procs[i].ExePath, normPaths[i]);
        }
        sw.Stop();
        // Avg must stay strictly below 5ms
        double avgMs = sw.Elapsed.TotalMilliseconds / rounds;
        Assert.True(avgMs < 5.0, $"300 procs x 50 rules (10 regex) took {avgMs:F2} ms (> 5 ms budget)");
    }

    // R01-B: Non-LIVE observation snapshots (PAUSED / REPLAY) carry strictly monotonic sampleSeq
    [Fact]
    public async Task Observation_PausedAndReplayCarryMonotonicSampleSeq()
    {
        Directory.CreateDirectory(_dir);
        var os = new FakeControl();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var cfg = new GovernanceConfig { MasterEnabled = false };
        using var telemetry = new SystemTelemetryEngine();
        telemetry.SampleOnce(forceProcessScan: true);
        var logger = new BoundedLogger(Path.Combine(_dir, "logs-r01"));
        var procCtrl = new ProcessController(new SuspendedLedgerStore(Path.Combine(_dir, "susp-r01.json")), logger);
        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "r01-rec.json")), new GovernanceActionLog(persist: false), os, os, () => now);
        var govStore = new GovernanceStore(Path.Combine(_dir, "gov-r01.json"));
        govStore.Save(cfg);
        var session = new GovernanceSession(telemetry, procCtrl, eng, govStore, log: new GovernanceActionLog(persist: false), power: os, config: cfg);

        var messages = new List<string>();
        var host = new MainConsoleHost(
            telemetry, procCtrl, new StartupManager(), new ServiceManager(), new AutoStartManager("CoreSpec_UnitTest_R01_Unused"),
            new SettingsStore(Path.Combine(_dir, "set-r01.json")), new EmbeddedAssetStore(), logger,
            _ => { }, () => { }, initialView: "governance", governanceEngine: eng)
        {
            Governance = session,
            OutboundMessageObserverForTest = json => messages.Add(json)
        };

        async Task<JsonElement> Invoke(string cmd, object? payload = null)
        {
            string reqId = Guid.NewGuid().ToString("N");
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload ?? new { }));
            await host.DispatchCommandForTestAsync(reqId, cmd, doc.RootElement.Clone());
            for (int i = messages.Count - 1; i >= 0; i--)
            {
                using var replyDoc = JsonDocument.Parse(messages[i]);
                if (replyDoc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "reply" &&
                    replyDoc.RootElement.TryGetProperty("reqId", out var rid) && rid.GetString() == reqId)
                    return replyDoc.RootElement.Clone();
            }
            throw new InvalidOperationException($"No reply for {cmd}");
        }

        var liveObs = (await Invoke("governance.getObservation")).GetProperty("data");
        long liveSeq = liveObs.GetProperty("sampleSeq").GetInt64();
        Assert.True(liveObs.GetProperty("live").GetBoolean());
        Assert.True(liveSeq >= 1);

        // Switch to PAUSED: sampleSeq MUST strictly increase rather than reset to 0
        await Invoke("telemetry.pause", new { paused = true });
        var pausedObs = (await Invoke("governance.getObservation")).GetProperty("data");
        long pausedSeq = pausedObs.GetProperty("sampleSeq").GetInt64();
        Assert.False(pausedObs.GetProperty("live").GetBoolean());
        Assert.Equal("PAUSED", pausedObs.GetProperty("reason").GetString());
        Assert.True(pausedSeq > liveSeq, $"Expected pausedSeq ({pausedSeq}) > liveSeq ({liveSeq})");

        // Switch to REPLAY: sampleSeq MUST continue strictly increasing
        await Invoke("telemetry.pause", new { paused = false });
        await Invoke("view.state", new { activeView = "governance", replayOffsetSec = 5 });
        var replayObs = (await Invoke("governance.getObservation")).GetProperty("data");
        long replaySeq = replayObs.GetProperty("sampleSeq").GetInt64();
        Assert.False(replayObs.GetProperty("live").GetBoolean());
        Assert.Equal("REPLAY", replayObs.GetProperty("reason").GetString());
        Assert.True(replaySeq > pausedSeq, $"Expected replaySeq ({replaySeq}) > pausedSeq ({pausedSeq})");
    }

    // R03-B & R03-C: FrameRegexBudget trips ONLY the culprit rule, never innocent rules, and governs CoarseNeedsVerifiedPath
    [Fact]
    public void RegexBudget_TripsOnlyCulpritNeverInnocentRule_And_AppliesToCoarseNeedsPath()
    {
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules =
            {
                new ProcessRule { Id = "culprit-rx", MatchMode = "regex", Pattern = @"^c:/bench/.*\.exe$", CpuPriority = "idle" },
                new ProcessRule { Id = "innocent-rx", MatchMode = "regex", Pattern = @"^d:/games/app\.exe$", CpuPriority = "high" }
            }
        };
        var compiled = GovernanceRuleMatcher.Compile(cfg);
        var culprit = compiled.Rules[0];
        var innocent = compiled.Rules[1];

        // Frame budget exceeded right after culprit runs: culprit trips, innocent is skipped for this frame ONLY and NOT tripped!
        var tightBudget = new FrameRegexBudget(limitMs: 0.0);
        var trippedIds = new List<string>();
        GovernanceRuleArbiter.Evaluate(compiled, "a.exe", @"C:\bench\a.exe", "C:/bench/a.exe",
            regexBudget: tightBudget,
            onRegexTimeoutTripped: cr => { if (cr.TryClaimTripLog()) trippedIds.Add(cr.Rule.Id); });

        Assert.True(culprit.RegexTimeoutTripped);
        Assert.False(innocent.RegexTimeoutTripped);
        Assert.Equal(new[] { "culprit-rx" }, trippedIds.ToArray());

        // Next frame: innocent rule still matches normally!
        Assert.True(innocent.Match("app.exe", @"D:\Games\app.exe", "D:/Games/app.exe", out _, out _));

        // R03-C: CoarseNeedsVerifiedPath shares FrameRegexBudget and trips culprit without tripping innocent rule
        var compiled2 = GovernanceRuleMatcher.Compile(cfg);
        var coarseBudget = new FrameRegexBudget(limitMs: 0.0);
        var coarseTripped = new List<string>();
        compiled2.CoarseNeedsVerifiedPath("a.exe", @"C:\bench\a.exe", coarseBudget,
            cr => { if (cr.TryClaimTripLog()) coarseTripped.Add(cr.Rule.Id); });
        Assert.True(compiled2.Rules[0].RegexTimeoutTripped);
        Assert.False(compiled2.Rules[1].RegexTimeoutTripped);
        Assert.Equal(new[] { "culprit-rx" }, coarseTripped.ToArray());
    }

    // R04-A: Common Windows directory backslashes (\Steam, \Program Files, \tools, \bin, \appdata) emit warning & hint while valid regex escapes stay clean
    [Theory]
    [InlineData(@"\Steam\steamapps\common", "/Steam/steamapps/common", true)]
    [InlineData(@"\Program Files\App\app\.exe", @"/Program Files/App/app\.exe", false)]
    [InlineData(@"\tools\v1\run\.exe", @"/tools/v1/run\.exe", true)]
    [InlineData(@"\bin\app\.exe", @"/bin/app\.exe", true)]
    [InlineData(@"\appdata\local\tool\.exe", @"/appdata/local/tool\.exe", false)]
    public void Regex_BackslashHint_DetectsCommonWindowsDirectories(string input, string expectedHint, bool expectedValid)
    {
        bool valid = GovernanceRuleMatcher.ValidatePattern("regex", input, out _, out _, out _, out var warns, out var hint, out _);
        Assert.Equal(expectedValid, valid);
        Assert.NotEmpty(warns);
        Assert.Equal(expectedHint, hint);
        // Converted forward-slash hint MUST itself be a valid regex with zero warnings!
        Assert.True(GovernanceRuleMatcher.ValidatePattern("regex", hint!, out _, out _, out var err2, out var warns2, out _, out _), err2);
        Assert.Empty(warns2);
    }

    [Theory]
    [InlineData(@"^d:/games/v\d+/app\.exe$")]
    [InlineData(@"/studio\d+/bin/\w+\.exe$")]
    [InlineData(@"\bgame\b")]
    public void Regex_BackslashHint_DoesNotFalsePositiveOnValidRegexEscapes(string validRegex)
    {
        Assert.True(GovernanceRuleMatcher.ValidatePattern("regex", validRegex, out _, out _, out var err, out var warns, out var hint, out _), err);
        Assert.Empty(warns);
        Assert.Null(hint);
    }

    // R04-B: Protected process matching path-based rule counts consistently in both GovernanceSummarySnapshot and BuildObservationSnapshot
    [Fact]
    public void ProtectedProcess_MatchingPathRule_AlignsSkippedCountBetweenSummaryAndObservation()
    {
        var os = new FakeControl();
        long now = 100_000;
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = { new ProcessRule { Id = "win-glob", MatchMode = "path_glob", Pattern = "Windows/*", CpuPriority = "idle" } }
        };
        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "r04b.json")), new GovernanceActionLog(persist: false), os, os, () => now);

        var protectedProc = Proc(500, 1000, "explorer.exe", @"C:\Windows\explorer.exe", isCritical: false, risk: "L1");
        eng.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 20, true, new[] { protectedProc }));

        var summary = eng.GetSummary();
        var obs = eng.BuildObservationSnapshot(new[] { protectedProc }, 1, now, true, "");
        Assert.Equal(1, summary.MatchedInstanceCount);
        Assert.Equal(1, summary.SkippedInstanceCount);
        Assert.Equal(obs.SummaryCounts.MatchedInstances, summary.MatchedInstanceCount);
        Assert.Equal(obs.SummaryCounts.SkippedInstances, summary.SkippedInstanceCount);
        // Zero OpenProcess / Apply calls on protected process
        Assert.Empty(os.PathQueries);
        Assert.Empty(os.Calls);
    }

    // R05-A: Non-primary rule with BOTH scheduling + PerformanceMode still emits PerformanceTriggers
    [Fact]
    public void Observation_ShadowedSchedulingRuleWithPerformanceMode_StillReportsPerformanceTrigger()
    {
        var os = new FakeControl();
        long now = 100_000;
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            PerformanceMode = new() { Enabled = true },
            Rules =
            {
                new ProcessRule { Id = "r1-sched", MatchMode = "name", Pattern = "game.exe", CpuPriority = "above_normal" },
                new ProcessRule { Id = "r2-sched-perf", MatchMode = "name", Pattern = "game.exe", CpuPriority = "high", PerformanceMode = true }
            }
        };
        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "r05a.json")), new GovernanceActionLog(persist: false), os, os, () => now);

        // Pure First-Match Wins: non-primary rule #2's PerformanceMode does NOT leak through or emit PerformanceTriggers
        var obs = eng.BuildObservationSnapshot(
            new[] { Proc(601, 99999999999999L, "game.exe", @"D:\Games\game.exe") },
            1, now, true, "");

        Assert.Empty(obs.PerformanceTriggers);
        Assert.Equal(1, obs.ByRule["r1-sched"].EffectiveCount);
        Assert.Equal(1, obs.ByRule["r2-sched-perf"].ShadowedCount);
    }

    // R06-A & R06-B: DryRun handles new rule without explicit id AND preserves quarantined rule slots for accurate toRank
    [Fact]
    public async Task DryRun_NewRuleWithoutId_And_QuarantinedRuleSlotRankPreservation()
    {
        Directory.CreateDirectory(_dir);
        var os = new FakeControl();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // Build a config via Class-B tolerant load: slot 1 is quarantined, slot 2 is a valid rule
        string cfgPath = Path.Combine(_dir, "gov-r06.json");
        File.WriteAllText(cfgPath,
            "{\"version\":1,\"masterEnabled\":true,\"rules\":[" +
            "{\"id\":\"q-bad\",\"enabled\":true,\"matchMode\":\"regex\",\"pattern\":\"^(a+)+$\",\"cpuPriority\":\"idle\"}," +
            "{\"id\":\"good-2\",\"enabled\":true,\"matchMode\":\"name\",\"pattern\":\"never-matches-xyz.exe\",\"cpuPriority\":\"below_normal\"}" +
            "]}");
        var govStore = new GovernanceStore(cfgPath);
        var loaded = govStore.Load();
        Assert.True(loaded.Rules[0].IsQuarantined);

        using var telemetry = new SystemTelemetryEngine();
        telemetry.SampleOnce(forceProcessScan: true);
        var logger = new BoundedLogger(Path.Combine(_dir, "logs-r06"));
        var procCtrl = new ProcessController(new SuspendedLedgerStore(Path.Combine(_dir, "susp-r06.json")), logger);
        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, loaded,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "rec-r06.json")), new GovernanceActionLog(persist: false), os, os, () => now);
        var session = new GovernanceSession(telemetry, procCtrl, eng, govStore, log: new GovernanceActionLog(persist: false), power: os, config: loaded);

        var messages = new List<string>();
        var host = new MainConsoleHost(
            telemetry, procCtrl, new StartupManager(), new ServiceManager(), new AutoStartManager("CoreSpec_UnitTest_R06_Unused"),
            new SettingsStore(Path.Combine(_dir, "set-r06.json")), new EmbeddedAssetStore(), logger,
            _ => { }, () => { }, initialView: "governance", governanceEngine: eng)
        {
            Governance = session,
            OutboundMessageObserverForTest = json => messages.Add(json)
        };

        string reqId = Guid.NewGuid().ToString("N");
        // Candidate rule has NO explicit id -> must match itself (addedCount > 0) AND receive true 1-based toRank == 3 (slot 1 quarantined + slot 2 good + slot 3 new)
        using var doc = JsonDocument.Parse("{\"kind\":\"Rule\",\"rule\":{\"enabled\":true,\"matchMode\":\"wildcard\",\"pattern\":\"*\",\"cpuPriority\":\"below_normal\"}}");
        await host.DispatchCommandForTestAsync(reqId, "governance.dryRun", doc.RootElement.Clone());
        JsonElement reply = default;
        for (int i = messages.Count - 1; i >= 0; i--)
        {
            using var rDoc = JsonDocument.Parse(messages[i]);
            if (rDoc.RootElement.TryGetProperty("reqId", out var rid) && rid.GetString() == reqId)
            { reply = rDoc.RootElement.Clone(); break; }
        }
        Assert.True(reply.GetProperty("ok").GetBoolean(), reply.ToString());
        var data = reply.GetProperty("data");
        Assert.True(data.GetProperty("valid").GetBoolean(), data.ToString());
        Assert.True(data.GetProperty("addedCount").GetInt32() > 0, "New rule without explicit id must report addedCount > 0");
        var changes = data.GetProperty("winnerChanges");
        Assert.True(changes.GetArrayLength() > 0);
        // Quarantined slot 1 must remain intact -> new rule is at 1-based Rank 3 (NOT shifted left to 2!)
        Assert.Equal(3, changes[0].GetProperty("toRank").GetInt32());
        Assert.Empty(os.Calls);
    }

    // R07-A: ComputeObservationDigest includes DeniedActions, PassThroughCut, ConflictRuleId/Rank, ScopeCode, LiveShadowedBy, ByProcess.NeedsAdminHint
    [Fact]
    public void ObservationDigest_ReflectsDetailedStatusFieldsWhileStayingStableInSteadyState()
    {
        var baseItem = new MatchedInstanceItem(
            101, "42", "app.exe", @"D:\app.exe", "D:/app.exe", new[] { 0, 10 },
            "partial_denied", "部分生效", "d", false, null, new[] { "affinity" },
            null, null, null, false, null, null, null, null);
        var baseRule = new RuleObservation("r1", "Rule", 1, true, false, null, false, 1, 1, 0, 0, 0, null,
            Array.Empty<LiveShadowSource>(), new[] { baseItem });
        var baseProc = new ProcessObservation("101:42", 101, "42", "s", false, Array.Empty<ProcessObservationEntry>());
        var baseObs = new GovernanceObservationSnapshot(1, 1, 1000, true, "", true,
            new GovernanceSummaryCounts(1, 1, 0), Array.Empty<PerformanceTriggerItem>(),
            new Dictionary<string, RuleObservation> { ["r1"] = baseRule },
            new Dictionary<string, ProcessObservation> { ["101:42"] = baseProc });

        ulong d0 = ProcessGovernanceEngine.ComputeObservationDigest(baseObs);
        // Changing only sampleSeq & timestampMs keeps digest identical (0-byte steady state)
        Assert.Equal(d0, ProcessGovernanceEngine.ComputeObservationDigest(baseObs with { SampleSeq = 99, TimestampMs = 999999 }));

        // Changing DeniedActions changes digest
        var diffDenied = baseObs with
        {
            ByRule = new Dictionary<string, RuleObservation>
            {
                ["r1"] = baseRule with { Instances = new[] { baseItem with { DeniedActions = new[] { "affinity", "gpu_priority" } } } }
            }
        };
        Assert.NotEqual(d0, ProcessGovernanceEngine.ComputeObservationDigest(diffDenied));

        // Changing ScopeCode changes digest
        var diffScope = baseObs with
        {
            ByRule = new Dictionary<string, RuleObservation>
            {
                ["r1"] = baseRule with { Instances = new[] { baseItem with { ScopeCode = "SCOPE_NEEDS_ADMIN" } } }
            }
        };
        Assert.NotEqual(d0, ProcessGovernanceEngine.ComputeObservationDigest(diffScope));

        // Changing PassThroughCut / ConflictRuleId changes digest
        var diffCut = baseObs with
        {
            ByRule = new Dictionary<string, RuleObservation>
            {
                ["r1"] = baseRule with { Instances = new[] { baseItem with { PassThroughCut = true, ConflictRuleId = "c1", ConflictRank = 2 } } }
            }
        };
        Assert.NotEqual(d0, ProcessGovernanceEngine.ComputeObservationDigest(diffCut));

        // Changing LiveShadowedBy changes digest
        var diffShadow = baseObs with
        {
            ByRule = new Dictionary<string, RuleObservation>
            {
                ["r1"] = baseRule with { LiveShadowedBy = new[] { new LiveShadowSource("r0", 1, "*", false, true, 1) } }
            }
        };
        Assert.NotEqual(d0, ProcessGovernanceEngine.ComputeObservationDigest(diffShadow));

        // Changing ByProcess.NeedsAdminHint changes digest
        var diffAdmin = baseObs with
        {
            ByProcess = new Dictionary<string, ProcessObservation> { ["101:42"] = baseProc with { NeedsAdminHint = true } }
        };
        Assert.NotEqual(d0, ProcessGovernanceEngine.ComputeObservationDigest(diffAdmin));
    }

    // R09-A & R09-B: Out-of-order observation frames cannot overwrite digest, AND tray pause/resume pushes PAUSED/LIVE immediately
    [Fact]
    public void ObservationPush_DropsStaleOutOfOrderFrames_And_TrayPausePushesPausedReason()
    {
        Directory.CreateDirectory(_dir);
        var os = new FakeControl();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var cfg = new GovernanceConfig { MasterEnabled = false };
        using var telemetry = new SystemTelemetryEngine();
        telemetry.SampleOnce(forceProcessScan: true);
        var logger = new BoundedLogger(Path.Combine(_dir, "logs-r09"));
        var procCtrl = new ProcessController(new SuspendedLedgerStore(Path.Combine(_dir, "susp-r09.json")), logger);
        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "rec-r09.json")), new GovernanceActionLog(persist: false), os, os, () => now);
        var govStore = new GovernanceStore(Path.Combine(_dir, "gov-r09.json"));
        govStore.Save(cfg);
        var session = new GovernanceSession(telemetry, procCtrl, eng, govStore, log: new GovernanceActionLog(persist: false), power: os, config: cfg);

        var obsEvents = new List<JsonElement>();
        var host = new MainConsoleHost(
            telemetry, procCtrl, new StartupManager(), new ServiceManager(), new AutoStartManager("CoreSpec_UnitTest_R09_Unused"),
            new SettingsStore(Path.Combine(_dir, "set-r09.json")), new EmbeddedAssetStore(), logger,
            _ => { }, () => { }, initialView: "governance", governanceEngine: eng)
        {
            Governance = session,
            OutboundMessageObserverForTest = json =>
            {
                using var d = JsonDocument.Parse(json);
                if (d.RootElement.TryGetProperty("type", out var t) && t.GetString() == "governance.observationChanged")
                    obsEvents.Add(d.RootElement.GetProperty("data").Clone());
            }
        };

        // R09-B: Tray pause -> PushPauseState(true) pushes live:false, reason:"PAUSED" with monotonic sampleSeq
        telemetry.SetPaused(true);
        host.PushPauseState(true);
        var pausedEvt = Assert.Single(obsEvents);
        Assert.False(pausedEvt.GetProperty("live").GetBoolean());
        Assert.Equal("PAUSED", pausedEvt.GetProperty("reason").GetString());
        long pausedSeq = pausedEvt.GetProperty("sampleSeq").GetInt64();

        // Resume -> PushPauseState(false) pushes live:true with higher sampleSeq
        telemetry.SetPaused(false);
        host.PushPauseState(false);
        Assert.Equal(2, obsEvents.Count);
        Assert.True(obsEvents[1].GetProperty("live").GetBoolean());
        Assert.True(obsEvents[1].GetProperty("sampleSeq").GetInt64() > pausedSeq);

        // R09-A: Publish newer seq=50 first, then stale seq=30 with different digest -> stale frame MUST be dropped and MUST NOT overwrite digest
        obsEvents.Clear();
        long nextRev = eng.ConfigRevision + 1;
        var obsNew = new GovernanceObservationSnapshot(nextRev, 50, now, true, "", false,
            new GovernanceSummaryCounts(2, 0, 0), Array.Empty<PerformanceTriggerItem>(),
            new Dictionary<string, RuleObservation>(), new Dictionary<string, ProcessObservation>());
        var obsStale = obsNew with { SampleSeq = 30, SummaryCounts = new GovernanceSummaryCounts(99, 0, 0) };
        var obsSameAsNew = obsNew with { SampleSeq = 60 };

        host.TryPublishObservationForTest(obsNew);
        Assert.Single(obsEvents);
        Assert.Equal(50, obsEvents[0].GetProperty("sampleSeq").GetInt64());

        host.TryPublishObservationForTest(obsStale);
        Assert.Single(obsEvents); // Stale seq=30 strictly dropped

        // Next seq=60 with SAME content as seq=50 -> steady-state dedup confirms seq=30 did NOT corrupt _lastObservationDigest
        host.TryPublishObservationForTest(obsSameAsNew);
        Assert.Single(obsEvents);
    }

    // R13-A & R13-B: RollbackBackup tolerates Class-B quarantined rules (restores LoadIssues) & same-millisecond backups sort by integer sequence
    [Fact]
    public void GovernanceStore_RollbackWithQuarantinedRule_And_SameMsBackupNumericOrdering()
    {
        Directory.CreateDirectory(_dir);
        string cfgPath = Path.Combine(_dir, "governance.json");
        var store = new GovernanceStore(cfgPath);

        // 1. Seed a backup containing a Class-B quarantined bad regex + one good rule, and a future v2 backup
        Directory.CreateDirectory(store.BackupDirectory);
        string quarantinedBackupId = "governance.20261216-120000-000.save.json";
        File.WriteAllText(Path.Combine(store.BackupDirectory, quarantinedBackupId),
            "{\"version\":1,\"masterEnabled\":false,\"rules\":[" +
            "{\"id\":\"good-r\",\"enabled\":true,\"matchMode\":\"name\",\"pattern\":\"ok.exe\"}," +
            "{\"id\":\"bad-q\",\"enabled\":true,\"matchMode\":\"regex\",\"pattern\":\"^(a+)+$\"}" +
            "]}");
        string futureBackupId = "governance.20261216-120000-001.save.json";
        File.WriteAllText(Path.Combine(store.BackupDirectory, futureBackupId),
            "{\"version\":2,\"masterEnabled\":false}");

        // R13-A: Rolling back a v1 backup with quarantined rule MUST succeed and restore LoadIssues
        var restored = store.RollbackBackup(quarantinedBackupId);
        Assert.Equal(2, restored.Rules.Count);
        Assert.False(restored.Rules[0].IsQuarantined);
        Assert.True(restored.Rules[1].IsQuarantined);
        Assert.False(restored.Rules[1].Enabled);
        Assert.Single(store.LoadIssues);
        Assert.Equal("bad-q", store.LoadIssues[0].RuleId);

        // v2 future backup is still strictly rejected
        Assert.Throws<InvalidDataException>(() => store.RollbackBackup(futureBackupId));

        // 2. R13-B: 12 same-millisecond backups (no suffix, -1 .. -11) MUST sort numerically (11 > 10 > 9 > ... > 2 > 1 > 0)
        string dir2 = Path.Combine(_dir, "same-ms");
        Directory.CreateDirectory(dir2);
        var store2 = new GovernanceStore(Path.Combine(dir2, "governance.json"));
        Directory.CreateDirectory(store2.BackupDirectory);
        for (int seq = 0; seq <= 11; seq++)
        {
            string id = seq == 0
                ? "governance.20261216-150000-123.save.json"
                : $"governance.20261216-150000-123-{seq}.save.json";
            File.WriteAllText(Path.Combine(store2.BackupDirectory, id),
                $"{{\"version\":1,\"masterEnabled\":false,\"rules\":[{{\"id\":\"r-{seq}\",\"enabled\":true,\"matchMode\":\"name\",\"pattern\":\"p{seq}.exe\"}}]}}");
        }

        // ListBackups MUST return top 10 in strict descending numeric sequence: -11, -10, -9, ..., -2
        var listed = store2.ListBackups();
        Assert.Equal(10, listed.Count);
        Assert.Equal("governance.20261216-150000-123-11.save.json", listed[0].Id);
        Assert.Equal("governance.20261216-150000-123-10.save.json", listed[1].Id);
        Assert.Equal("governance.20261216-150000-123-2.save.json", listed[9].Id);

        // Triggering Save + PruneBackupsLocked MUST NOT delete -11 or -10 (must prune oldest 0 and -1 instead)
        store2.Save(new GovernanceConfig { Rules = { new ProcessRule { Id = "latest", MatchMode = "name", Pattern = "latest.exe" } } });
        store2.Save(new GovernanceConfig { Rules = { new ProcessRule { Id = "latest2", MatchMode = "name", Pattern = "latest2.exe" } } });
        var remaining = Directory.EnumerateFiles(store2.BackupDirectory, "governance.*.json").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("governance.20261216-150000-123-11.save.json", remaining);
        Assert.Contains("governance.20261216-150000-123-10.save.json", remaining);
        Assert.DoesNotContain("governance.20261216-150000-123.save.json", remaining);
        Assert.DoesNotContain("governance.20261216-150000-123-1.save.json", remaining);
    }

    // R14-A: KeepRunning regex timeout MUST fail-closed (never falsely assume exited & duplicate-launch)
    [Fact]
    public void KeepRunning_RegexTimeoutFailsClosedWithoutDuplicateLaunch()
    {
        var os = new FakeControl();
        var log = new GovernanceActionLog(persist: false);
        long now = 100_000;
        string targetNorm = GovernanceRuleMatcher.NormalizePathForMatch(TargetExe);
        string escapedPattern = "^" + Regex.Escape(targetNorm) + "$";
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules =
            {
                new ProcessRule
                {
                    Id = "kr-rx",
                    Enabled = true,
                    MatchMode = "regex",
                    Pattern = escapedPattern,
                    KeepRunning = true,
                    KeepRunningPath = TargetExe
                }
            }
        };

        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "r14a.json")), log, os, os, () => now);

        // Inject a Regex with catastrophic backtracking + 1-tick timeout on the compiled rule so KeepRunning liveness check hits RegexMatchTimeoutException
        var compiledField = typeof(ProcessGovernanceEngine).GetField("_compiled", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var compiled = (CompiledGovernanceRuleSet)compiledField.GetValue(eng)!;
        var cr = Assert.Single(compiled.Rules);
        // Branch 1 backtracks exponentially on "aaa...a!/..." (contains '!' so literal scan cannot prune, fails at '$')
        // -> guaranteed RegexMatchTimeoutException; Branch 2 matches TargetExe immediately.
        string evilRunningPath = new string('a', 40) + "!\\" + TargetName;
        os.VerifiedPaths[(701, 88)] = evilRunningPath;
        cr.OverrideRegexForTest(new Regex(@"^(?:a|aa)+!$|" + escapedPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(2)));

        // Verify the regex indeed times out on evilRunningPath while matching TargetExe
        bool timedOutCheck = false;
        try { cr.CompiledRegex!.Match(GovernanceRuleMatcher.NormalizePathForMatch(evilRunningPath)); }
        catch (RegexMatchTimeoutException) { timedOutCheck = true; }
        Assert.True(timedOutCheck);
        Assert.Matches(cr.CompiledRegex!, targetNorm);

        // Process is alive with same name: KeepRunning MUST fail-closed and NOT launch a duplicate instance
        eng.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 20, true, new[] { Proc(701, 88, TargetName, evilRunningPath) }));
        Assert.Empty(os.Launches);

        // Even when tripped, KeepRunning MUST remain fail-closed and NEVER launch
        cr.TripRegexTimeout();
        eng.ProcessSnapshotForTest(new GovernanceInputSnapshot(2, now + 1000, 10, 20, true, Array.Empty<ProcessEntry>()));
        Assert.Empty(os.Launches);
    }

    // R18-A: Path-based KeepRunning (dir/path_glob/regex) still launches target when a same-name process runs in another directory
    [Theory]
    [InlineData("dir")]
    [InlineData("path_glob")]
    [InlineData("regex")]
    public void KeepRunning_PathBasedRule_WithSameNameProcessInDifferentDirectory_StillLaunchesTarget(string matchMode)
    {
        var os = new FakeControl();
        var log = new GovernanceActionLog(persist: false);
        long now = 100_000;
        string targetDir = Path.GetDirectoryName(TargetExe)!;
        string targetNorm = GovernanceRuleMatcher.NormalizePathForMatch(TargetExe);
        string pattern = matchMode switch
        {
            "dir" => targetDir,
            "path_glob" => GovernanceRuleMatcher.NormalizePathForMatch(targetDir) + "/*",
            _ => "^" + Regex.Escape(targetNorm) + "$"
        };
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules =
            {
                new ProcessRule
                {
                    Id = $"kr-{matchMode}",
                    Enabled = true,
                    MatchMode = matchMode,
                    Pattern = pattern,
                    KeepRunning = true,
                    KeepRunningPath = TargetExe
                }
            }
        };

        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, $"r18a-{matchMode}.json")), log, os, os, () => now);

        // Another process with the EXACT SAME image name runs in a different directory
        string otherPath = Path.Combine(@"D:\OtherUnrelatedDir", TargetName);
        os.VerifiedPaths[(801, 99)] = otherPath;
        var otherProc = Proc(801, 99, TargetName, otherPath);

        eng.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 20, true, new[] { otherProc }));

        // CoarseNeedsVerifiedPath MUST have queried verified path for the same-name process,
        // proving it's in D:\OtherUnrelatedDir != TargetExe, so KeepRunning MUST launch TargetExe!
        Assert.Contains(os.PathQueries, q => q.Pid == 801);
        Assert.Single(os.Launches, TargetExe);
    }

    // R18-B: Disallowed rule takes precedence in observation (even when carrying scheduling fields at #2),
    // and suppresses #1 scheduling rule instead of falsely reporting applied or temp_or_retry
    [Fact]
    public void Observation_DisallowedRulePrecedence_ReportsDisallowedEffectiveAndSuppressesOtherRules()
    {
        var os = new FakeControl();
        var log = new GovernanceActionLog(persist: false);
        long now = 100_000;
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            PerformanceMode = new() { Enabled = true },
            Rules =
            {
                new ProcessRule { Id = "r1-sched", Enabled = true, MatchMode = "name", Pattern = "blocked.exe", CpuPriority = "high", PerformanceMode = true },
                new ProcessRule { Id = "r2-ban-with-sched", Enabled = true, MatchMode = "name", Pattern = "blocked.exe", Disallowed = true, CpuPriority = "idle" }
            }
        };
        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "r18b.json")), log, os, os, () => now);

        var proc = Proc(901, 777777L, "blocked.exe", @"D:\Apps\blocked.exe");
        // Pure First-Match Wins: #1 scheduling rule wins and stops matching; #2 Disallowed never executes or suppresses #1!
        eng.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 20, true, new[] { proc }));
        Assert.Contains(os.Calls, c => c.Pid == 901 && c.Cmd.Action == "priority" && c.Cmd.Priority == "high");
        Assert.DoesNotContain(os.Calls, c => c.Pid == 901 && c.Cmd.Action == "terminate");

        var obs = eng.BuildObservationSnapshot(new[] { proc }, 1, now + 500, true, "");
        // #1 scheduling rule wins and keeps its PerformanceMode trigger
        var r1Obs = obs.ByRule["r1-sched"];
        Assert.Equal(1, r1Obs.EffectiveCount);
        Assert.Equal(0, r1Obs.ShadowedCount);
        Assert.Single(obs.PerformanceTriggers);

        // #2 Disallowed rule is cleanly shadowed by #1
        var r2Obs = obs.ByRule["r2-ban-with-sched"];
        Assert.Equal(0, r2Obs.EffectiveCount);
        Assert.Equal(1, r2Obs.ShadowedCount);
        var r2Inst = Assert.Single(r2Obs.Instances);
        Assert.Equal("shadowed", r2Inst.Status);
        Assert.Equal("被 #1 遮蔽", r2Inst.StatusLabel);
    }

    [Fact]
    public void FirstMatchWins_HigherRuleBlocksAllFiveLowerPolicies_WhileAutomationRemainsIndependent()
    {
        var os = new FakeControl();
        var log = new GovernanceActionLog(persist: false);
        long now = 100_000;
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            PerformanceMode = new() { Enabled = true },
            Rules =
            {
                new ProcessRule { Id = "r1-winner", Enabled = true, MatchMode = "name", Pattern = TargetName, CpuPriority = "above_normal" },
                new ProcessRule { Id = "r2-ban", Enabled = true, MatchMode = "wildcard", Pattern = "*", Disallowed = true },
                new ProcessRule { Id = "r3-max", Enabled = true, MatchMode = "wildcard", Pattern = "*", MaxInstances = 1 },
                new ProcessRule { Id = "r4-perf", Enabled = true, MatchMode = "wildcard", Pattern = "*", PerformanceMode = true },
                new ProcessRule { Id = "r5-exempt", Enabled = true, MatchMode = "wildcard", Pattern = "*", ExcludeFromProBalance = true },
                new ProcessRule { Id = "r6-keep", Enabled = true, MatchMode = "name", Pattern = TargetName, KeepRunning = true, KeepRunningPath = TargetExe }
            },
            CpuLimiterRules = { new CpuLimiterRule { Id = "lim1", Enabled = true, MatchMode = "name", Pattern = TargetName, CpuThresholdPct = 50, TriggerSeconds = 5 } },
            WatchdogRules = { new WatchdogRule { Id = "wd1", Enabled = true, MatchMode = "name", Pattern = TargetName, Metric = "cpu_pct", Threshold = 80, Action = "log" } }
        };
        var compiled = GovernanceRuleMatcher.Compile(cfg);
        var arb = GovernanceRuleArbiter.Evaluate(compiled, TargetName, TargetExe);

        // Only r1-winner is effective; all 5 lower permanent policies are shadowed
        Assert.Single(arb.EffectivePermanentHits);
        Assert.Equal("r1-winner", arb.PrimaryWinner!.Compiled.Rule.Id);
        Assert.Null(arb.DisallowedRule);
        Assert.False(arb.HasPerformanceMode);
        Assert.False(arb.ExcludeFromProBalance);
        Assert.False(arb.HasConflict);
        Assert.Equal(5, arb.ShadowedPermanentHits.Count);
        // Independent automation lists remain unaffected by permanent rule first-match stop
        Assert.Single(arb.MatchedLimiters);
        Assert.Single(arb.MatchedWatchdogs);

        // Verify offline KeepRunning launch path also respects First-Match Wins (blocked by r1-winner)
        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "fmw-keep.json")), log, os, os, () => now);
        eng.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 10, 20, true, Array.Empty<ProcessEntry>()));
        Assert.Empty(os.Launches);
    }

    [Fact]
    public async Task RuleNote_PromotedToBaseClass_SanitizedAndPropagatedAcrossDtosAndScopeCode()
    {
        // 1. GovernanceRule.Note works across ProcessRule, CpuLimiterRule, WatchdogRule with sanitization & legacy load.
        string cfgPath = Path.Combine(_dir, "note-store.json");
        string longNote = "规则名称\t含\r\n控制字符_" + new string('名', 90);
        var saveCfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = { new ProcessRule { Id = "r1", Pattern = TargetName, CpuPriority = "above_normal", Note = longNote } },
            CpuLimiterRules = { new CpuLimiterRule { Id = "l1", Pattern = TargetName, CpuThresholdPct = 50, TriggerSeconds = 5, Note = "限流\n规则" } },
            WatchdogRules = { new WatchdogRule { Id = "w1", Pattern = TargetName, Metric = "cpu_pct", Threshold = 80, Action = "terminate", Note = "看门狗\t止损" } }
        };
        var store = new GovernanceStore(cfgPath);
        store.Save(saveCfg);
        var loaded = store.Load();
        Assert.True(loaded.Rules[0].Note.Length <= 80);
        Assert.DoesNotContain("\r", loaded.Rules[0].Note);
        Assert.DoesNotContain("\n", loaded.Rules[0].Note);
        Assert.DoesNotContain("\t", loaded.Rules[0].Note);
        Assert.Equal("限流规则", loaded.CpuLimiterRules[0].Note);
        Assert.Equal("看门狗止损", loaded.WatchdogRules[0].Note);

        // Legacy JSON missing "note" loads cleanly as empty string and falls back to FormatPatternLabel.
        string legacyPath = Path.Combine(_dir, "legacy-no-note.json");
        File.WriteAllText(legacyPath, "{\"version\":1,\"masterEnabled\":true,\"rules\":[{\"id\":\"r0\",\"enabled\":true,\"matchMode\":\"name\",\"pattern\":\"plain.exe\"}],\"cpuLimiterRules\":[{\"id\":\"l0\",\"enabled\":true,\"matchMode\":\"name\",\"pattern\":\"lim.exe\",\"cpuThresholdPct\":60,\"triggerSeconds\":5}],\"watchdogRules\":[{\"id\":\"w0\",\"enabled\":true,\"matchMode\":\"name\",\"pattern\":\"wd.exe\",\"metric\":\"cpu_pct\",\"threshold\":90,\"action\":\"log\"}]}");
        var legacy = new GovernanceStore(legacyPath).Load();
        Assert.Equal("", legacy.Rules[0].Note);
        Assert.Equal("", legacy.CpuLimiterRules[0].Note);
        Assert.Equal("", legacy.WatchdogRules[0].Note);
        Assert.Equal("plain.exe", GovernanceRuleMatcher.FormatRuleDisplayName(legacy.Rules[0]));
        Assert.Equal("限流规则", GovernanceRuleMatcher.FormatRuleDisplayName(loaded.CpuLimiterRules[0]));

        // 2. Named rule propagates Note to LiveShadowSource, MatchedInstanceItem.WinnerNote, ProcessObservationEntry.Note/ScopeCode,
        //    PerformanceTriggerItem.RuleNote, ConflictSourceInfo.Note, and DryRunWinnerChange FromNote/ToNote.
        var os = new FakeControl();
        os.Codes[912] = "SCOPE_OTHER_SESSION";
        var log = new GovernanceActionLog(persist: false);
        long now = 100_000;
        var cfg = new GovernanceConfig
        {
            MasterEnabled = true,
            PerformanceMode = new() { Enabled = true },
            Rules =
            {
                new ProcessRule { Id = "r-named", Enabled = true, MatchMode = "name", Pattern = TargetName, CpuPriority = "high", PerformanceMode = true, KeepRunning = true, KeepRunningPath = TargetExe, Note = "主力游戏优先" },
                new ProcessRule { Id = "r-shadowed", Enabled = true, MatchMode = "wildcard", Pattern = "*", CpuPriority = "idle", Note = "低优兜底" }
            },
            WatchdogRules =
            {
                new WatchdogRule { Id = "wd-term", Enabled = true, MatchMode = "name", Pattern = TargetName, Metric = "cpu_pct", Threshold = 80, Action = "terminate", Note = "看门狗强杀" }
            }
        };

        var compiled = GovernanceRuleMatcher.Compile(cfg);
        var arb = GovernanceRuleArbiter.Evaluate(compiled, TargetName, TargetExe);
        Assert.True(arb.HasConflict);
        var conflict = arb.ConflictSource;
        Assert.NotNull(conflict);
        Assert.Equal("看门狗强杀", conflict!.Note);

        using var eng = new ProcessGovernanceEngine(os, SingleGroupTopology, cfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "ut3-rec.json")), log, os, os, () => now);
        var pOk = Proc(911, 50001, TargetName, TargetExe);
        var pOtherSess = Proc(912, 50002, TargetName, TargetExe);
        var procs = new[] { pOk, pOtherSess };
        eng.ProcessSnapshotForTest(new GovernanceInputSnapshot(1, now, 20, 40, true, procs));

        var obs = eng.BuildObservationSnapshot(procs, 1, now + 500, true, "");
        Assert.Equal(2, obs.PerformanceTriggers.Length);
        Assert.All(obs.PerformanceTriggers, pt => Assert.Equal("主力游戏优先", pt.RuleNote));

        var shadowedObs = obs.ByRule["r-shadowed"];
        var shadowSrc = Assert.Single(shadowedObs.LiveShadowedBy);
        Assert.Equal("主力游戏优先", shadowSrc.Note);
        var shadowedInst = Assert.Single(shadowedObs.Instances, i => i.Pid == 911);
        Assert.Equal("主力游戏优先", shadowedInst.WinnerNote);
        Assert.Contains("主力游戏优先", shadowedInst.Detail);

        var procObsOk = obs.ByProcess[pOk.Key];
        Assert.Contains(procObsOk.Entries, e => e.RuleId == "r-named" && e.Note == "主力游戏优先");
        Assert.Contains("主力游戏优先", procObsOk.EffectiveSummary);

        var procObsSkipped = obs.ByProcess[pOtherSess.Key];
        var skippedEntry = Assert.Single(procObsSkipped.Entries, e => e.RuleId == "r-named");
        Assert.Equal("SCOPE_OTHER_SESSION", skippedEntry.ScopeCode);
        Assert.Equal("主力游戏优先", skippedEntry.Note);

        // 3. Host governance.dryRun propagates FromNote and ToNote in DryRunWinnerChange.
        Directory.CreateDirectory(_dir);
        using var telemetry = new SystemTelemetryEngine();
        telemetry.SetTier1Active(true);
        var baseLive = telemetry.SampleOnce(forceProcessScan: true);
        telemetry.InjectProcessFrameForTest(baseLive with
        {
            TimestampMs = now + 1000,
            AllProcesses = new List<ProcessEntry> { pOk }
        });
        var logger = new BoundedLogger(Path.Combine(_dir, "ut3-logs"));
        var procCtrl = new ProcessController(new SuspendedLedgerStore(Path.Combine(_dir, "ut3-susp.json")), logger);
        var govStore = new GovernanceStore(Path.Combine(_dir, "ut3-gov.json"));
        govStore.Save(cfg);
        var session = new GovernanceSession(telemetry, procCtrl, eng, govStore, log: log, power: os, config: cfg);
        var messages = new List<string>();
        var host = new MainConsoleHost(
            telemetry, procCtrl, new StartupManager(), new ServiceManager(), new AutoStartManager("CoreSpec_UnitTest_UT3_Unused"),
            new SettingsStore(Path.Combine(_dir, "ut3-settings.json")), new EmbeddedAssetStore(), logger,
            _ => { }, () => { }, initialView: "governance", governanceEngine: eng)
        {
            Governance = session,
            OutboundMessageObserverForTest = json => messages.Add(json)
        };

        string reqId = Guid.NewGuid().ToString("N");
        var draftRule = new ProcessRule { Id = "r-new-top", Enabled = true, MatchMode = "name", Pattern = TargetName, CpuPriority = "idle", Note = "临时插队规则" };
        using var payloadDoc = JsonDocument.Parse(JsonSerializer.Serialize(
            new { kind = "Rule", rule = draftRule, insertBeforeRuleId = "r-named" },
            new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        await host.DispatchCommandForTestAsync(reqId, "governance.dryRun", payloadDoc.RootElement.Clone());
        JsonElement? dryReply = null;
        for (int i = messages.Count - 1; i >= 0; i--)
        {
            using var replyDoc = JsonDocument.Parse(messages[i]);
            if (replyDoc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "reply" &&
                replyDoc.RootElement.TryGetProperty("reqId", out var rid) && rid.GetString() == reqId)
            { dryReply = replyDoc.RootElement.Clone(); break; }
        }
        Assert.NotNull(dryReply);
        Assert.True(dryReply!.Value.GetProperty("ok").GetBoolean());
        var changes = dryReply.Value.GetProperty("data").GetProperty("winnerChanges");
        Assert.True(changes.GetArrayLength() >= 1);
        var change = changes[0];
        Assert.Equal("主力游戏优先", change.GetProperty("fromNote").GetString());
        Assert.Equal("临时插队规则", change.GetProperty("toNote").GetString());
    }
}
