using System.Text.Json;
using System.Text.RegularExpressions;
using CoreSpec.Control;
using CoreSpec.Telemetry;
using Xunit;
using static CoreSpec.Native.NativeConstants;

namespace CoreSpec.Tests;

public sealed class GovernanceMultiMatchTests : IDisposable
{
    private readonly string _dir;

    public GovernanceMultiMatchTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "corespec-multimatch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class FakeOs : IGovernanceControlAdapter
    {
        public readonly HashSet<(uint Pid, long Ct)> CrossScopeTargets = new();
        public readonly Dictionary<(uint Pid, long Ct), string> Paths = new();
        public readonly Dictionary<(uint Pid, long Ct), GovernanceControlState> States = new();
        public readonly List<(uint Pid, string Action, bool AllowCrossScope)> ApplyCalls = new();

        public GovernanceControlState? TryReadCurrentControlState(uint pid, long ct) =>
            TryReadCurrentControlState(pid, ct, false);

        public GovernanceControlState? TryReadCurrentControlState(uint pid, long ct, bool allowCrossScope)
        {
            if (CrossScopeTargets.Contains((pid, ct)) && !allowCrossScope) return null;
            return States.TryGetValue((pid, ct), out var st) ? st : null;
        }

        public string? TryQueryVerifiedExePath(uint pid, long ct) =>
            TryQueryVerifiedExePath(pid, ct, false);

        public string? TryQueryVerifiedExePath(uint pid, long ct, bool allowCrossScope)
        {
            if (CrossScopeTargets.Contains((pid, ct)) && !allowCrossScope) return null;
            return Paths.TryGetValue((pid, ct), out var p) ? p : null;
        }

        public ControlActionResult Apply(uint pid, long ct, GovernanceCommand command) =>
            Apply(pid, ct, command, false);

        public ControlActionResult Apply(uint pid, long ct, GovernanceCommand command, bool allowCrossScope)
        {
            ApplyCalls.Add((pid, command.Action, allowCrossScope));
            if (CrossScopeTargets.Contains((pid, ct)) && !allowCrossScope)
                return ControlActionResult.Fail("SCOPE_OTHER_USER", 0, ProcessGovernanceEngine.ScopeReason("SCOPE_OTHER_USER"));
            if (!States.TryGetValue((pid, ct), out var cur))
                cur = new GovernanceControlState(NORMAL_PRIORITY_CLASS, 0xF, Array.Empty<uint>(), 2, 0xF);
            States[(pid, ct)] = command.Action switch
            {
                "priority" => cur with
                {
                    PriorityClass = command.Priority switch
                    {
                        "idle" => IDLE_PRIORITY_CLASS,
                        "below_normal" => BELOW_NORMAL_PRIORITY_CLASS,
                        "above_normal" => ABOVE_NORMAL_PRIORITY_CLASS,
                        "high" => HIGH_PRIORITY_CLASS,
                        _ => NORMAL_PRIORITY_CLASS
                    }
                },
                "affinity" => cur with { AffinityMask = command.Mask },
                "sets" => cur with { CpuSetIds = command.Sets ?? Array.Empty<uint>() },
                _ => cur
            };
            return ControlActionResult.Success("OK", "ok");
        }

        public bool TryAcquireVerifiedMediumToken(out IntPtr token) { token = new IntPtr(1); return true; }
        public bool LaunchDeElevatedNoFocus(string path, IntPtr token) => true;
        public void ReleaseToken(IntPtr token) { }
    }

    private static CpuTopology FakeTopology() =>
        new("fake", 4, 4, true, 2, 2, 3, new[]
        {
            new CoreTopologyInfo(0, 0, 0, CoreClusterType.Performance, "P", 3000, 100),
            new CoreTopologyInfo(1, 0, 1, CoreClusterType.Performance, "P", 3000, 101),
            new CoreTopologyInfo(2, 1, 2, CoreClusterType.Efficiency, "E", 2000, 102),
            new CoreTopologyInfo(3, 1, 3, CoreClusterType.Efficiency, "E", 2000, 103)
        });

    private static ProcessEntry Proc(uint pid, long ct, string name, string exePath = "") =>
        new($"{pid}:{ct}", pid, 1, ct, name, name, "app", "L0", false, false, false, false,
            0, null, 0, 0, 0, 0, null, false, 0, 0, 0, 0, 0, 0, "", "", "", "", exePath, "", Array.Empty<double>());

    [Fact]
    public void MultiMatch_OrMatchesAcrossMixedModes_AndBuildsCoarseFilterSets()
    {
        var cfg = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "games",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "eldenring.exe",
                    ExtraMatches = new()
                    {
                        new("path_glob", "Steam/steamapps/common/Cyberpunk*/bin/*.exe"),
                        new("regex", @"^D:/EpicGames/AlanWake\d+/.*\.exe$"),
                        new("path", @"E:\Exact\Game.exe"),
                        new("dir", @"F:\Riot Games")
                    },
                    CpuPriority = "high"
                },
                new ProcessRule
                {
                    Id = "force-multi",
                    Enabled = true,
                    ForceScope = true,
                    MatchMode = "name",
                    Pattern = "launcher.exe",
                    ExtraMatches = new()
                    {
                        new("path", @"C:\Force\Exact.exe"),
                        new("dir", @"C:\ForceDir"),
                        new("path_glob", "*/ForceGlob/*.exe")
                    },
                    CpuPriority = "above_normal"
                }
            }
        };

        var compiled = GovernanceRuleMatcher.Compile(cfg);
        var cr = compiled.Rules[0];

        Assert.Equal(5, cr.Conditions.Length);
        Assert.True(cr.HasPathCondition);
        Assert.True(cr.HasNonPathCondition);
        Assert.True(cr.HasRegexCondition);
        Assert.True(compiled.HasEnabledPathRules);
        Assert.True(compiled.HasEnabledRegexRules);
        Assert.Contains("Game.exe", compiled.ActiveExactPathNames);
        Assert.Contains("F:/Riot Games/", compiled.ActiveDirPrefixes);
        Assert.Contains(cr, compiled.ActiveGlobOrRegexRules);
        Assert.Contains("Exact.exe", compiled.ForceExactPathNames);
        Assert.Contains("C:/ForceDir/", compiled.ForceDirPrefixes);
        Assert.Contains(compiled.Rules[1], compiled.ForceGlobOrRegexRules);

        Assert.True(cr.Match("eldenring.exe", null, null, out _, out _));
        Assert.True(cr.Match("Cyberpunk2077.exe", @"C:\Steam\steamapps\common\Cyberpunk 2077\bin\Cyberpunk2077.exe", null, out var globSpan, out _));
        Assert.NotNull(globSpan);
        Assert.True(cr.Match("AlanWake2.exe", @"D:\EpicGames\AlanWake2\AlanWake2.exe", null, out var rxSpan, out _));
        Assert.NotNull(rxSpan);
        Assert.True(cr.Match("Game.exe", @"E:\Exact\Game.exe", null, out _, out _));
        Assert.True(cr.Match("VALORANT.exe", @"F:\Riot Games\VALORANT.exe", null, out _, out _));
        Assert.False(cr.Match("notepad.exe", @"C:\Windows\System32\notepad.exe", null, out _, out _));
        Assert.Equal("eldenring.exe (+4)", GovernanceRuleMatcher.FormatPatternLabel(cr.Rule));
    }

    [Fact]
    public void MultiMatch_ExtraRegex_HitsFrameRegexBudgetAndTripsOnlyCulprit()
    {
        var cfg = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "extra-rx-culprit",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "no-match-name.exe",
                    ExtraMatches = new() { new("regex", "culprit_extra") },
                    CpuPriority = "high"
                },
                new ProcessRule
                {
                    Id = "innocent-rx",
                    Enabled = true,
                    MatchMode = "regex",
                    Pattern = "innocent_target",
                    CpuPriority = "above_normal"
                }
            }
        };

        var compiled = GovernanceRuleMatcher.Compile(cfg);
        var culprit = compiled.Rules[0];
        var innocent = compiled.Rules[1];
        Assert.True(culprit.HasRegexCondition);

        var budget = new FrameRegexBudget(limitMs: 0.0);
        var tripped = new List<string>();
        GovernanceRuleArbiter.Evaluate(
            compiled, "a.exe", @"C:\bench\a.exe", "C:/bench/a.exe",
            regexBudget: budget,
            onRegexTimeoutTripped: cr => { if (cr.TryClaimTripLog()) tripped.Add(cr.Rule.Id); });

        Assert.True(culprit.RegexTimeoutTripped);
        Assert.False(innocent.RegexTimeoutTripped);
        Assert.Equal(new[] { "extra-rx-culprit" }, tripped);
    }

    [Fact]
    public void MultiMatch_StaticShadowWarning_DetectsPrimaryAndExtraCoverage()
    {
        var cfg = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "upper-hollow",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "unrelated.exe",
                    ExtraMatches = new() { new("dir", @"D:\Games") }
                },
                new ProcessRule
                {
                    Id = "lower-sched",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "other.exe",
                    ExtraMatches = new() { new("path", @"D:\Games\MyGame\game.exe") },
                    CpuPriority = "high"
                }
            }
        };

        var compiled = GovernanceRuleMatcher.Compile(cfg);
        Assert.True(GovernanceRuleArbiter.StaticallyCovers(compiled.Rules[0], compiled.Rules[1]));

        var warnings = GovernanceRuleArbiter.ComputeStaticHollowWarnings(compiled);
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("wildcard", "*")]
    [InlineData("wildcard", "*.*")]
    [InlineData("path_glob", "**")]
    [InlineData("path_glob", "**/*")]
    [InlineData("regex", ".*")]
    [InlineData("regex", "^.+$")]
    public void Store_RejectsForceScopeWhenExtraMatcherIsCatchAll(string extraMode, string extraPattern)
    {
        var cfg = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "r1",
                    Enabled = true,
                    ForceScope = true,
                    MatchMode = "name",
                    Pattern = "game.exe",
                    ExtraMatches = new() { new(extraMode, extraPattern) },
                    CpuPriority = "high"
                }
            }
        };

        Assert.True(GovernanceRuleMatcher.IsCatchAllRule(cfg.Rules[0]));
        Assert.Throws<ArgumentException>(() => GovernanceStore.NormalizeAndValidate(cfg));
    }

    [Fact]
    public void Store_BlocksProtectedNameAndAudiodgGpuPriorityInExtraMatches()
    {
        var cfgProtected = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "prot",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "game.exe",
                    ExtraMatches = new() { new("name", "dwm.exe") },
                    CpuPriority = "high"
                }
            }
        };

        var normalized = GovernanceStore.NormalizeAndValidate(cfgProtected);
        var downgraded = Assert.Single(normalized.Rules);
        Assert.False(downgraded.Enabled);
        Assert.True(downgraded.ExcludeFromProBalance);
        Assert.Single(downgraded.ExtraMatches);
        Assert.Equal("dwm.exe", downgraded.ExtraMatches[0].Pattern);
        // Ensure shallow copy independence
        cfgProtected.Rules[0].ExtraMatches.Clear();
        Assert.Single(downgraded.ExtraMatches);

        var cfgAudio = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "audio-gpu",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "game.exe",
                    ExtraMatches = new() { new("name", "audiodg.exe") },
                    GpuPriority = 3
                }
            }
        };

        Assert.Throws<ArgumentException>(() => GovernanceStore.NormalizeAndValidate(cfgAudio));
    }

    [Fact]
    public void PathFromForce_ZeroPiggyback_NonForceMatchesOnlyNonPathWhilePassThroughStillIntercepts()
    {
        var cfg = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "non-force-path-only",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "other-name.exe",
                    ExtraMatches = new() { new("path", @"C:\Svc\target.exe") },
                    CpuPriority = "idle"
                },
                new ProcessRule
                {
                    Id = "non-force-name-hit",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "target.exe",
                    ExtraMatches = new() { new("path", @"C:\NeverMatches\x.exe") },
                    CpuPriority = "below_normal"
                },
                new ProcessRule
                {
                    Id = "pt-path",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "never.exe",
                    ExtraMatches = new() { new("path", @"C:\Svc\guarded.exe") }
                },
                new ProcessRule
                {
                    Id = "force-rule",
                    Enabled = true,
                    ForceScope = true,
                    MatchMode = "dir",
                    Pattern = @"C:\Svc",
                    CpuPriority = "high"
                }
            },
            CpuLimiterRules = new()
            {
                new CpuLimiterRule
                {
                    Id = "lim-path-only",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "nope.exe",
                    ExtraMatches = new() { new("path", @"C:\Svc\target.exe") }
                },
                new CpuLimiterRule
                {
                    Id = "lim-name-ok",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "target.exe",
                    ExtraMatches = new() { new("path", @"C:\Other\nope.exe") }
                }
            },
            WatchdogRules = new()
            {
                new WatchdogRule
                {
                    Id = "wd-path-only",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "nope.exe",
                    ExtraMatches = new() { new("path", @"C:\Svc\target.exe") }
                },
                new WatchdogRule
                {
                    Id = "wd-name-ok",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "target.exe",
                    ExtraMatches = new() { new("path", @"C:\Other\nope.exe") }
                }
            }
        };

        var compiled = GovernanceRuleMatcher.Compile(cfg);

        // target.exe with pathFromForce = true:
        // - non-force-path-only must NOT match via extra path
        // - non-force-name-hit MUST still match via primary name
        // - lim-path-only / wd-path-only must NOT match via extra path
        // - lim-name-ok / wd-name-ok MUST match via primary name
        var arbTarget = GovernanceRuleArbiter.Evaluate(
            compiled, "target.exe", @"C:\Svc\target.exe", pathFromForce: true);
        Assert.Equal("non-force-name-hit", arbTarget.PrimaryWinner?.Compiled.Rule.Id);
        Assert.DoesNotContain(arbTarget.EffectivePermanentHits, h => h.Compiled.Rule.Id == "non-force-path-only");
        Assert.Equal(new[] { "lim-name-ok" }, arbTarget.MatchedLimiters.Select(x => x.Compiled.Rule.Id).ToArray());
        Assert.Equal(new[] { "wd-name-ok" }, arbTarget.MatchedWatchdogs.Select(x => x.Compiled.Rule.Id).ToArray());

        // guarded.exe with pathFromForce = true:
        // - higher-priority path whitelist in ExtraMatches MUST still intercept lower-priority force rule
        var arbGuarded = GovernanceRuleArbiter.Evaluate(
            compiled, "guarded.exe", @"C:\Svc\guarded.exe", pathFromForce: true);
        Assert.Equal("pt-path", arbGuarded.PrimaryWinner?.Compiled.Rule.Id);
        Assert.Contains(arbGuarded.ShadowedPermanentHits, s => s.Compiled.Rule.Id == "force-rule");
    }

    [Fact]
    public void Store_AreQuarantinedFieldsUnchanged_DetectsExtraMatchesTampering()
    {
        var origQuarantined = new ProcessRule
        {
            Id = "q1",
            Enabled = false,
            IsQuarantined = true,
            InvalidReason = "bad",
            MatchMode = "name",
            Pattern = "game.exe",
            ExtraMatches = new() { new("name", "dlc.exe") }
        };
        var snapshot = new Dictionary<string, GovernanceRule>(StringComparer.OrdinalIgnoreCase)
        {
            ["q1"] = origQuarantined
        };

        // Unchanged -> preserved as quarantined
        var unchangedCfg = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "q1",
                    Enabled = false,
                    MatchMode = "name",
                    Pattern = "game.exe",
                    ExtraMatches = new() { new("name", "dlc.exe") }
                }
            }
        };
        var kept = GovernanceStore.NormalizeWithQuarantinedSnapshot(unchangedCfg, snapshot);
        Assert.True(kept.Rules[0].IsQuarantined);

        // Tampered extraMatches -> rejected by strict validation (no longer treated as unchanged)
        var tamperedCfg = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "q1",
                    Enabled = false,
                    MatchMode = "name",
                    Pattern = "game.exe",
                    ExtraMatches = new() { new("regex", "^(a+)+$") }
                }
            }
        };
        Assert.Throws<ArgumentException>(() => GovernanceStore.NormalizeWithQuarantinedSnapshot(tamperedCfg, snapshot));

        // Reordered / extra removed -> treated as changed
        var removedExtraCfg = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "q1",
                    Enabled = false,
                    MatchMode = "name",
                    Pattern = "game.exe",
                    ExtraMatches = new()
                }
            }
        };
        var revalidated = GovernanceStore.NormalizeWithQuarantinedSnapshot(removedExtraCfg, snapshot);
        Assert.False(revalidated.Rules[0].IsQuarantined);
    }

    [Fact]
    public void Store_KeepRunningPath_MatchesViaExtraMatcher_AndEnforcesMaxExtraMatches()
    {
        string fakeExe = Path.Combine(_dir, "helper-alt.exe");
        File.WriteAllText(fakeExe, "stub");

        var cfgOk = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "kr-extra",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "main-app.exe",
                    ExtraMatches = new() { new("path", fakeExe) },
                    KeepRunning = true,
                    KeepRunningPath = fakeExe
                }
            }
        };
        var normalized = GovernanceStore.NormalizeAndValidate(cfgOk);
        Assert.Equal(Path.GetFullPath(fakeExe), normalized.Rules[0].KeepRunningPath);

        // MaxExtraMatches: 31 allowed, 32 rejected
        var atLimit = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "max31",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "p0.exe",
                    ExtraMatches = Enumerable.Range(1, GovernanceRuleMatcher.MaxExtraMatches)
                        .Select(i => new RuleMatchCondition("name", $"p{i}.exe"))
                        .ToList(),
                    CpuPriority = "high"
                }
            }
        };
        Assert.Equal(31, GovernanceStore.NormalizeAndValidate(atLimit).Rules[0].ExtraMatches.Count);

        var overLimit = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "max32",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "p0.exe",
                    ExtraMatches = Enumerable.Range(1, GovernanceRuleMatcher.MaxExtraMatches + 1)
                        .Select(i => new RuleMatchCondition("name", $"p{i}.exe"))
                        .ToList(),
                    CpuPriority = "high"
                }
            }
        };
        Assert.Throws<ArgumentException>(() => GovernanceStore.NormalizeAndValidate(overLimit));
    }

    [Fact]
    public void LegacyJsonWithoutExtraMatches_LoadsWithEmptyList_AndObservationIncludesPlusN()
    {
        string path = Path.Combine(_dir, "governance.json");
        const string legacyJson = @"{
          ""version"": 1,
          ""masterEnabled"": false,
          ""rules"": [
            {
              ""id"": ""legacy-1"",
              ""enabled"": true,
              ""matchMode"": ""name"",
              ""pattern"": ""legacy.exe"",
              ""cpuPriority"": ""high""
            }
          ]
        }";
        File.WriteAllText(path, legacyJson);

        var store = new GovernanceStore(path);
        var loaded = store.Load();
        Assert.Null(store.ReadOnlyReason);
        Assert.Empty(store.LoadIssues);
        var rule = Assert.Single(loaded.Rules);
        Assert.NotNull(rule.ExtraMatches);
        Assert.Empty(rule.ExtraMatches);

        // Verify observation entry pattern & label display (+N) when ExtraMatches is present
        var os = new FakeOs();
        var multiCfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = new()
            {
                new ProcessRule
                {
                    Id = "cluster-1",
                    Enabled = true,
                    MatchMode = "name",
                    Pattern = "alpha.exe",
                    ExtraMatches = new() { new("name", "beta.exe"), new("name", "gamma.exe") },
                    CpuPriority = "high"
                }
            }
        };
        using var engine = new ProcessGovernanceEngine(
            os, FakeTopology(), multiCfg,
            new GovernanceRecoveryLedger(Path.Combine(_dir, "rec.json")),
            new GovernanceActionLog(Path.Combine(_dir, "act.jsonl")),
            clockMs: () => 1_700_000_000_000);
        var obs = engine.BuildObservationSnapshot(
            new[] { Proc(100, 1000, "beta.exe", @"C:\Games\beta.exe") },
            1, 1_700_000_000_000, true, "");
        var procObs = obs.ByProcess["100:1000"];
        var entry = Assert.Single(procObs.Entries);
        Assert.Equal("alpha.exe (+2)", entry.Pattern);
        Assert.Contains("(+2)", entry.Label);
    }
}
