using CoreSpec.Control;
using Xunit;
using static CoreSpec.Native.NativeConstants;

namespace CoreSpec.Tests;

// Instances the scope gate definitively excludes are skipped instead of retried every minute.
public sealed partial class GovernanceEngineTests
{
    private ProcessRule EcoAffinityRule() =>
        Rule() with { EcoMode = true, CpuPriority = "idle", AffinityMask = 2, AffinityGroup = 0 };

    [Theory]
    [InlineData("SCOPE_SELF", -1L)]
    [InlineData("SCOPE_ELEVATED", -1L)]
    [InlineData("SCOPE_OTHER_USER", -1L)]
    [InlineData("SCOPE_OTHER_SESSION", -1L)]
    [InlineData("SCOPE_PROTECTED", -1L)]
    [InlineData("SCOPE_NEEDS_ADMIN", -1L)]
    [InlineData("SCOPE_DENIED", 600000L)]
    [InlineData("SCOPE_CRITICAL", 600000L)]
    public void ScopeCodesMapToFixedOrLongReprobe(string code, long delay)
    {
        Assert.True(ProcessGovernanceEngine.IsScope(code));
        Assert.Equal(delay, ProcessGovernanceEngine.ScopeReprobeMs(code));
        Assert.NotEqual(code, ProcessGovernanceEngine.ScopeReason(code));
    }

    [Theory]
    [InlineData("UNVERIFIED")]
    [InlineData("BLOCKED_CROSS_IL_BOUNDARY")]
    [InlineData("ACCESS_DENIED")]
    [InlineData(null)]
    public void TransientOrControllerCodesAreNotScope(string? code) =>
        Assert.False(ProcessGovernanceEngine.IsScope(code));

    [Fact]
    public void FixedScopeShortCircuitsLogsOnceAndNeverRetriesTheInstance()
    {
        _config.Rules.Add(EcoAffinityRule());
        _os.Codes[101] = _os.Codes[102] = "SCOPE_ELEVATED";
        Frame();
        Assert.Single(_os.Calls); // eco only; priority and affinity are not attempted
        for (int i = 0; i < 20; i++) Frame(60000);
        Assert.Single(_os.Calls);
        var logs = _log.Query("Always");
        var skip = Assert.Single(logs);
        Assert.Equal("SKIPPED", skip.Outcome);
        Assert.Contains("不再重试", skip.Detail);
        Assert.DoesNotContain(logs, e => e.Outcome == "FAILED");

        // A new instance is probed on its own; a non-force config reload preserves fixed-scope skips
        // so unrelated rule edits do not re-log hundreds of skipped system processes.
        Frame(1000, rows: new[] { Row(), Row(102, 7) });
        Assert.Equal(2, _os.Calls.Count);
        Engine.ReloadConfig(_config);
        Frame(1000, rows: new[] { Row(), Row(102, 7) });
        Assert.Equal(2, _os.Calls.Count);
    }

    [Fact]
    public void DeniedScopeReprobesAfterTenMinutesSilentlyAndAppliesWhenAllowed()
    {
        _config.Rules.Add(Rule() with { CpuPriority = "idle" });
        _os.Codes[101] = "SCOPE_DENIED";
        Frame();
        Frame(599999);
        Assert.Single(_os.Calls);
        Frame(1);
        Assert.Equal(2, _os.Calls.Count);
        Assert.Single(_log.Query("Always")); // the failed re-probe does not add records
        _os.Codes.Clear();
        Frame(600000);
        Assert.Equal(3, _os.Calls.Count);
        Assert.Equal(IDLE_PRIORITY_CLASS, _os.States[(101, 42)].PriorityClass);
        Frame(600000);
        Assert.Equal(3, _os.Calls.Count);
    }

    [Fact]
    public void RepeatedUnverifiedFallsBackToTenMinuteReprobe()
    {
        _config.Rules.Add(Rule() with { CpuPriority = "idle" });
        _os.Codes[101] = "UNVERIFIED";
        Frame();
        for (int i = 0; i < 4; i++) Frame(60000);
        Assert.Equal(5, _os.Calls.Count);
        var skip = Assert.Single(_log.Query("Always"), e => e.Outcome == "SKIPPED");
        Assert.Contains("10 分钟", skip.Detail);
        for (int i = 0; i < 9; i++) Frame(60000);
        Assert.Equal(5, _os.Calls.Count);
        Frame(60000);
        Assert.Equal(6, _os.Calls.Count);
        Assert.Single(_log.Query("Always"), e => e.Outcome == "SKIPPED");
        _os.Codes.Clear();
        Frame(600000);
        Assert.Equal(7, _os.Calls.Count);
        Assert.Equal(IDLE_PRIORITY_CLASS, _os.States[(101, 42)].PriorityClass);
    }

    [Fact]
    public void ControllerBoundaryCodeKeepsTheMinuteBackOff()
    {
        _config.Rules.Add(Rule() with { CpuPriority = "idle" });
        _os.Codes[101] = "BLOCKED_CROSS_IL_BOUNDARY";
        Frame();
        Frame(60000);
        Frame(60000);
        Assert.Equal(3, _os.Calls.Count);
        Assert.All(_log.Query("Always"), e => Assert.Equal("FAILED", e.Outcome));
    }

    [Fact]
    public void AccessDeniedSkipsOnlyThatActionAndSettlesTheRule()
    {
        _config.Rules.Add(Rule() with { CpuPriority = "idle", AffinityMask = 2, AffinityGroup = 0 });
        _os.DeniedActions.Add("affinity");
        Frame();
        Assert.Equal(new[] { "priority", "affinity" }, _os.Trace);
        for (int i = 0; i < 5; i++) Frame(60000);
        Assert.Equal(2, _os.Calls.Count);
        Assert.Contains(_log.Query("Always"), e => e.Action == "affinity" && e.Outcome == "SKIPPED");
        Assert.Equal(IDLE_PRIORITY_CLASS, _os.States[(101, 42)].PriorityClass);
    }

    [Fact]
    public void GpuAccessDeniedKeepsTheMinuteBackOff()
    {
        _config.Rules.Add(Rule() with { GpuPriority = 1 });
        _os.DeniedActions.Add("gpu_priority");
        Frame();
        Frame(60000);
        Assert.Equal(2, _os.Calls.Count);
    }

    [Fact]
    public void ScopeSkipDoesNotSilenceWatchdogLog()
    {
        _config.Rules.Add(Rule() with { CpuPriority = "idle" });
        _config.WatchdogRules.Add(Watch("log"));
        _os.Codes[101] = "SCOPE_OTHER_SESSION";
        Frame();
        Frame(2000);
        Assert.Single(_log.Query("Watchdog"));
        Assert.Single(_os.Calls);
    }

    [Fact]
    public void DisallowedTerminateHonoursScopeSkip()
    {
        _config.Rules.Add(Rule() with { Disallowed = true });
        _os.Codes[101] = "SCOPE_ELEVATED";
        Frame();
        for (int i = 0; i < 5; i++) Frame(60000);
        Assert.Single(_os.Calls);
        Assert.Equal("SKIPPED", Assert.Single(_log.Query("Always")).Outcome);
    }

    [Fact]
    public void SelfProtectionSplit_ScopeSelfAndProtectedCounts_ForceScopeCannotOverride()
    {
        const string wvName = "msedgewebview2.exe";
        _config.Rules.Add(Rule("wv-force") with { Pattern = wvName, CpuPriority = "idle", ForceScope = true });
        _config.Rules.Add(Rule("catch-all") with { MatchMode = "wildcard", Pattern = "*", CpuPriority = "below_normal" });

        var selfWv = Row(301, 1001) with { Name = wvName, ExePath = @"C:\Program Files\WebView\msedgewebview2.exe", IsSelfOrOwned = true };
        var extWv = Row(302, 1002) with { Name = wvName, ExePath = @"C:\Program Files\WebView\msedgewebview2.exe", IsSelfOrOwned = false };
        var critProc = Row(303, 1003) with { Name = "csrss.exe", ExePath = @"C:\Windows\System32\csrss.exe", IsCritical = true, RiskLevel = "L3" };
        var shellProc = Row(304, 1004) with { Name = "explorer.exe", ExePath = @"C:\Windows\explorer.exe", RiskLevel = "L1" };
        var l3Proc = Row(305, 1005) with { Name = "dwm.exe", ExePath = @"C:\Windows\System32\dwm.exe", RiskLevel = "L3" };
        var rows = new[] { selfWv, extWv, critProc, shellProc, l3Proc };

        Frame(rows: rows);

        // External WebView2 is governed; self/owned WebView2 must never receive Apply even with ForceScope=true.
        Assert.Contains(_os.Calls, c => c.Pid == 302);
        Assert.DoesNotContain(_os.Calls, c => c.Pid is 301 or 303 or 304 or 305);

        var obs = Engine.BuildObservationSnapshot(rows, _seq, _now, true, "");
        var wvObs = obs.ByRule["wv-force"];
        Assert.Equal(1, wvObs.EffectiveCount);
        Assert.Equal(1, wvObs.SkippedCount);
        Assert.Equal(1, wvObs.ProtectedSkippedCount);
        Assert.Equal(1, wvObs.SelfSkippedCount);

        var selfInst = Assert.Single(wvObs.Instances, i => i.Pid == 301);
        Assert.Equal(ProcessGovernanceEngine.ScopeSelf, selfInst.ScopeCode);
        Assert.Equal("自身保护", selfInst.StatusLabel);
        Assert.True(selfInst.IsProtected);
        Assert.Contains("核鉴自身", selfInst.Detail);

        var allObs = obs.ByRule["catch-all"];
        // catch-all matches all 4 hard-protected processes (selfWv + csrss + explorer + dwm).
        Assert.Equal(4, allObs.ProtectedSkippedCount);
        Assert.Equal(1, allObs.SelfSkippedCount);

        var critInst = Assert.Single(allObs.Instances, i => i.Pid == 303);
        Assert.Equal(ProcessGovernanceEngine.ScopeCritical, critInst.ScopeCode);
        Assert.Equal("系统关键", critInst.StatusLabel);
        Assert.Contains("系统关键进程", critInst.Detail);

        var shellInst = Assert.Single(allObs.Instances, i => i.Pid == 304);
        Assert.Equal(ProcessGovernanceEngine.ScopeProtected, shellInst.ScopeCode);
        Assert.Equal("系统硬锁", shellInst.StatusLabel);
        Assert.Contains("桌面外壳进程", shellInst.Detail);

        var l3Inst = Assert.Single(allObs.Instances, i => i.Pid == 305);
        Assert.Equal(ProcessGovernanceEngine.ScopeProtected, l3Inst.ScopeCode);
        Assert.Equal("系统硬锁", l3Inst.StatusLabel);
        Assert.Contains("系统核心保护进程", l3Inst.Detail);
    }
}
