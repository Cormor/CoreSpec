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
}
