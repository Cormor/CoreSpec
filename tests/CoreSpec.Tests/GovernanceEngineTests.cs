using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Telemetry;
using Xunit;
using static CoreSpec.Native.NativeConstants;

namespace CoreSpec.Tests;

public sealed partial class GovernanceEngineTests : IDisposable
{
    private const string Name = "CoreSpec.TestTarget.exe";
    // SafeExe requires an existing local file. Only the fake receives the launch request.
    private static readonly string Exe = Path.Combine(AppContext.BaseDirectory, Name);
    private static readonly Guid Original = new("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Performance = new("20000000-0000-0000-0000-000000000002");
    private static readonly Guid Third = new("30000000-0000-0000-0000-000000000003");
    private static readonly CpuTopology Topology = new("fake", 2, 2, true, 1, 1, 3,
        new[] { new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P", 3000, 11),
                new CoreTopologyInfo(1, 1, 0, CoreClusterType.Efficiency, "E", 2000, 22) });

    private sealed class Machine : IGovernanceControlAdapter, IForegroundProcessProvider, IPowerPlanAdapter
    {
        public readonly Dictionary<(uint, long), GovernanceControlState> States = new();
        public readonly List<(uint Pid, long Ct, GovernanceCommand Cmd)> Calls = new();
        public readonly List<string> Trace = new();
        public readonly HashSet<uint> Failed = new(), Exited = new();
        public readonly List<Guid> Switches = new();
        public Guid Plan = Original;
        public bool TokenAvailable = true;
        public string Path = Exe;
        public uint ForegroundPid = 91;
        public bool UnreadableIo, FailIo;
        public ulong SystemAffinity = 3;
        public Action? BeforeWrite;
        public readonly Dictionary<uint, string> Codes = new();
        public readonly HashSet<string> DeniedActions = new();
        public readonly Dictionary<(uint Pid, long Ct), (uint ParentPid, long CreateTime)> Parents = new();
        public (long CreateTime, string Path)? NewProcess;
        public (long CreateTime, string Path)? TryIdentifyNewProcess(uint pid) => NewProcess;
        public (uint ParentPid, long CreateTime)? TryGetParentProcess(uint pid, long expectedCreateTime) =>
            Parents.TryGetValue((pid, expectedCreateTime), out var parent) ? parent : null;
        public uint GetForegroundProcessId() => ForegroundPid;
        public bool HasExited(uint pid, long ct) => Exited.Contains(pid);
        public string TryQueryVerifiedExePath(uint pid, long ct) => Path;
        public GovernanceControlState? TryReadCurrentControlState(uint pid, long ct)
        {
            if (Codes.ContainsKey(pid) || Failed.Contains(pid)) return null;
            var s = States.GetValueOrDefault((pid, ct)) ?? new(NORMAL_PRIORITY_CLASS, SystemAffinity, new uint[] { 11 }, 2, SystemAffinity, 5, false, false);
            return UnreadableIo ? s with { IoPriority = null } : s;
        }

        public ControlActionResult Apply(uint pid, long ct, GovernanceCommand command)
        {
            BeforeWrite?.Invoke();
            Calls.Add((pid, ct, command));
            Trace.Add(command.Action);
            if (Codes.TryGetValue(pid, out var code)) return ControlActionResult.Fail(code, 0, "fake");
            if (DeniedActions.Contains(command.Action)) return ControlActionResult.Fail("ACCESS_DENIED", 5, "fake");
            if (Failed.Contains(pid) || (FailIo && command.Action == "io")) return ControlActionResult.Fail("DENIED", 5, "fake");
            var old = TryReadCurrentControlState(pid, ct) ?? new(NORMAL_PRIORITY_CLASS, SystemAffinity, new uint[] { 11 }, 2, SystemAffinity, 5, false, false);
            States[(pid, ct)] = command.Action switch
            {
                "priority" => old with { PriorityClass = command.Priority switch
                {
                    "normal" => NORMAL_PRIORITY_CLASS, "below_normal" => BELOW_NORMAL_PRIORITY_CLASS,
                    "idle" => IDLE_PRIORITY_CLASS, "above_normal" => ABOVE_NORMAL_PRIORITY_CLASS,
                    "high" => HIGH_PRIORITY_CLASS,
                    _ => throw new InvalidOperationException()
                }},
                "sets" => old with { CpuSetIds = command.Sets!.ToArray() },
                "affinity" => old with { AffinityMask = command.Mask },
                "io" => old with { IoPriority = command.Value },
                "memory" => old with { MemoryPriority = command.Value },
                "boost" => old with { PriorityBoostDisabled = command.Value != 0 },
                "eco" => old with { EcoMode = command.Value != 0, PriorityClass = command.Value != 0 ? IDLE_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS },
                _ => old
            };
            return ControlActionResult.Success("fake");
        }

        public bool TryAcquireVerifiedMediumToken(out IntPtr token)
        {
            Trace.Add("token");
            token = TokenAvailable ? new IntPtr(17) : IntPtr.Zero;
            return TokenAvailable;
        }
        public bool LaunchDeElevatedNoFocus(string path, IntPtr token)
        {
            Trace.Add($"launch:{token}:{path}");
            return true;
        }
        public void ReleaseToken(IntPtr token) => Trace.Add($"release:{token}");
        public Guid? GetActivePowerPlanGuid() => Plan;
        public IReadOnlyList<PowerPlanInfo> ListPowerPlans() => new[] { Original, Performance, Third }
            .Select(id => new PowerPlanInfo(id.ToString(), id.ToString(), id == Plan)).ToArray();
        public bool SetActivePowerPlan(Guid schemeGuid, out uint win32Error)
        {
            BeforeWrite?.Invoke();
            Switches.Add(schemeGuid);
            Plan = schemeGuid;
            win32Error = 0;
            return true;
        }
    }

    // The sealed ledger has no memory backend. Always inject a private file, including on startup.
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"CoreSpec-S4-{Guid.NewGuid():N}");
    private string FileName => Path.Combine(_dir, "recovery.json");
    private GovernanceRecoveryState Disk => new GovernanceRecoveryLedger(FileName).GetSnapshot();
    private readonly Machine _os = new();
    private readonly GovernanceConfig _config = new() { MasterEnabled = true };
    private readonly GovernanceActionLog _log = new(persist: false);
    private ProcessGovernanceEngine? _engine;
    private long _now = 100000, _seq;
    private CpuTopology _topology = Topology;
    private ProcessGovernanceEngine Engine => _engine ??= new(_os, _topology, _config,
        new GovernanceRecoveryLedger(FileName), _log, _os, _os, () => _now);

    public void Dispose()
    {
        try { _engine?.Dispose(); }
        finally { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
    }

    private static ProcessEntry Row(uint pid = 101, long ct = 42) =>
        new($"{pid}:{ct}", pid, 0, ct, Name, Name, "app", "L0", false, false, false, false,
            10, 0, 0, 512, 512, 512, 0, false, 0, 0, 1, 1, 8, 0, "", "", "", "", Exe, "", Array.Empty<double>());

    private void Frame(long delta = 0, double? cpu = 80, double ram = 0, ProcessEntry[]? rows = null,
        bool complete = true, long age = 0)
    {
        _now += delta;
        Engine.ProcessSnapshotForTest(new(++_seq, _now - age, cpu, ram, complete, rows ?? new[] { Row() }));
        Assert.DoesNotContain(_log.Query(), e => e.Category == "Engine");
    }

    private static ProcessRule Rule(string id = "rule") => new() { Id = id, Pattern = Name };
    private static WatchdogRule Watch(string action, string metric = "cpu_pct") => new()
    {
        Id = action, Pattern = Name, Action = action, Metric = metric, DurationSeconds = 2,
        Threshold = metric switch { "instance_count" => 2, "private_ws_mb" => 512, _ => 10 },
        CooldownSeconds = 0
    };

    [Theory]
    [InlineData("full,exact,wild", "above_normal")]
    [InlineData("wild,exact,full", "idle")]
    [InlineData("exact,wild,full", "below_normal")]
    [InlineData("other,full,wild", "above_normal")]
    public void FirstListedMatchWinsOncePerIdentityAndRevision(string order, string priority)
    {
        var rules = new Dictionary<string, ProcessRule>
        {
            ["wild"] = Rule("wild") with { MatchMode = "wildcard", Pattern = "Core*.exe", CpuPriority = "idle" },
            ["exact"] = Rule("exact") with { CpuPriority = "below_normal" },
            ["full"] = Rule("full") with { MatchMode = "path", Pattern = Exe, CpuPriority = "above_normal" },
            ["other"] = Rule("other") with { Pattern = "other.exe", CpuPriority = "high" }
        };
        foreach (var key in order.Split(',')) _config.Rules.Add(rules[key]);
        Frame();
        Frame(1000);
        Assert.Equal(priority, Assert.Single(_os.Calls).Cmd.Priority);
        Frame(1000, rows: new[] { Row(ct: 43) });
        Assert.Equal(new long[] { 42, 43 }, _os.Calls.Select(x => x.Ct));
        // If current priority already matches after ReloadConfig, no-op folding skips redundant writes;
        // once state reverts externally, ReloadConfig re-applies.
        Engine.ReloadConfig(_config);
        Frame(1000, rows: new[] { Row(ct: 43) });
        Assert.Equal(2, _os.Calls.Count);
        _os.States[(101, 43)] = _os.States[(101, 43)] with { PriorityClass = NORMAL_PRIORITY_CLASS };
        Engine.ReloadConfig(_config);
        Frame(1000, rows: new[] { Row(ct: 43) });
        Assert.Equal(3, _os.Calls.Count);
        Assert.All(_os.Calls, x => Assert.Equal(priority, x.Cmd.Priority));
    }

    [Fact]
    public void FailedWritesBackOffForEachFullMinute()
    {
        _config.Rules.Add(Rule() with { CpuPriority = "idle" });
        _os.Failed.Add(101);
        Frame();
        Frame(59999);
        Assert.Single(_os.Calls);
        Frame(1);
        _os.Failed.Clear();
        Frame(59999);
        Assert.Equal(2, _os.Calls.Count);
        Frame(1);
        Frame(60000);
        Assert.Equal(3, _os.Calls.Count);
        Assert.Equal(IDLE_PRIORITY_CLASS, _os.States[(101, 42)].PriorityClass);
    }

    [Fact]
    public void MissingTotalBreaksBalanceHoldsButNotWatchdogOrProcessScans()
    {
        _config.ProBalance.Enabled = true;
        _config.WatchdogRules.Add(Watch("log"));
        Frame();
        Frame(2000, null);
        Assert.Single(_log.Query("Watchdog"));
        Frame(1000);
        Frame(2999);
        Assert.Empty(_os.Calls);
        Frame(1);
        Assert.Equal("below_normal", Assert.Single(_os.Calls).Cmd.Priority);

        Frame(1, 0);
        Frame(4000, null);
        Frame(1000, null);
        Frame(1, 0);
        Frame(4999, 0);
        Assert.Single(Disk.Restraints);
        Frame(1, 0);
        Assert.Empty(Disk.Restraints);
        Assert.Equal("normal", _os.Calls.Last().Cmd.Priority);
    }

    [Fact]
    public void ProcessRecoveryHasItsOwnClockDuringMissingTotal()
    {
        _config.ProBalance.Enabled = true;
        Frame();
        Frame(3000);
        Frame(1, 20);
        Frame(4000, 20);
        var quiet = new[] { Row() with { CpuPct = 1 } };
        Frame(1000, null, rows: quiet);
        Frame(4999, null, rows: quiet);
        Assert.Single(Disk.Restraints);
        Frame(1, null, rows: quiet);
        Assert.Empty(Disk.Restraints);
        Assert.Equal("normal", _os.Calls.Last().Cmd.Priority);
    }

    [Fact]
    public void MissingTotalDoesNotBlockForegroundExemption()
    {
        _config.ProBalance.Enabled = true;
        Frame();
        Frame(3000);
        Assert.Single(Disk.Restraints);
        _os.ForegroundPid = 101;
        Frame(1, null);
        Assert.Empty(Disk.Restraints);
        Assert.Equal("normal", _os.Calls.Last().Cmd.Priority);
    }

    [Theory]
    [InlineData("physical")]
    [InlineData("absent")]
    [InlineData("partial")]
    [InlineData("duplicate")]
    public void InstanceBalanceRequiresCompletePhysicalCoreAndNeverInventsHardAffinity(string fault)
    {
        int core = fault == "physical" ? -1 : 0;
        _topology = Topology with { Cores = new[] {
            Topology.Cores[0] with { CoreIndex = core, CpuSetId = fault == "absent" ? 0u : 11u },
            Topology.Cores[1] with { CoreIndex = core, LogicalProcessorIndex = 1,
                CpuSetId = fault == "duplicate" ? 11u : fault == "physical" ? 22u : 0u }
        }};
        _config.Rules.Add(Rule() with { InstanceBalance = true, CpuPriority = "above_normal" });
        Frame(cpu: null);
        Frame(60001);
        Assert.Equal("above_normal", Assert.Single(_os.Calls).Cmd.Priority);
        var skipped = Assert.Single(_log.Query("Always"), e => e.Outcome == "SKIPPED");
        Assert.Equal("sets", skipped.Action);
        Assert.Contains(fault == "physical" ? "物理核分组" : "CPU Set ID", skipped.Detail);
    }

    [Fact]
    public void InstanceBalanceKeepsPhysicalSlotsAcrossGroupsWithoutTruncatingSiblings()
    {
        _topology = Topology with { LogicalCoreCount = 4, Cores = new[] {
            Topology.Cores[0],
            Topology.Cores[0] with { LogicalIndex = 1, LogicalProcessorIndex = 1, CpuSetId = 0 },
            Topology.Cores[0] with { LogicalIndex = 64, Group = 1, CpuSetId = 33 },
            Topology.Cores[0] with { LogicalIndex = 65, Group = 1, LogicalProcessorIndex = 1, CpuSetId = 44 }
        }};
        _config.Rules.Add(Rule() with { InstanceBalance = true });
        Frame(rows: new[] { Row(102), Row() });
        var call = Assert.Single(_os.Calls);
        Assert.Equal(102u, call.Pid);
        Assert.Equal(new uint[] { 33, 44 }, call.Cmd.Sets);
        Assert.Contains(_log.Query("Always"), e => e.Pid == 101 && e.Outcome == "SKIPPED");
    }

    [Theory]
    [InlineData("id")]
    [InlineData("index")]
    [InlineData("cluster")]
    public void MissingRuleSetMemberCannotSilentlyShrinkOrFallBack(string fault)
    {
        var rule = Rule() with { CpuSetMode = "custom", CpuPriority = "above_normal" };
        if (fault == "id")
        {
            rule.CpuSetIds.AddRange(new uint[] { 11, 999 });
            rule.CpuSetIndices.Add(1);
        }
        else if (fault == "index") rule.CpuSetIndices.AddRange(new[] { 0, 99 });
        else
        {
            rule.CpuSetMode = "e_cores";
            _topology = Topology with { Cores = new[] {
                Topology.Cores[0] with { Cluster = CoreClusterType.Efficiency, CpuSetId = 0 }, Topology.Cores[1]
            }};
        }
        _config.Rules.Add(rule);
        Frame();
        Assert.Equal("above_normal", Assert.Single(_os.Calls).Cmd.Priority);
        Assert.Contains(_log.Query("Always"), e => e.Action == "sets" && e.Outcome == "SKIPPED");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BalanceWriteAheadRestoreAndCooldownRespectUserChanges(bool manual)
    {
        _config.ProBalance.Enabled = true;
        GovernanceRecoveryState? before = null;
        _os.BeforeWrite = () => before = Disk;
        Frame();
        Frame(2999);
        Assert.Empty(_os.Calls);
        Frame(1);
        var record = Assert.Single(before!.Restraints);
        Assert.Equal(NORMAL_PRIORITY_CLASS, record.OriginalPriorityClass);
        Assert.Equal(BELOW_NORMAL_PRIORITY_CLASS, record.AppliedPriorityClass);
        Assert.Equal("below_normal", Assert.Single(_os.Calls).Cmd.Priority);
        if (manual) _os.States[(101, 42)] = _os.States[(101, 42)] with { PriorityClass = ABOVE_NORMAL_PRIORITY_CLASS };
        Frame(1, 59);
        Frame(4999, 59);
        Assert.Single(Engine.GetActiveRestraints());
        Frame(1, 59);
        Assert.Empty(Engine.GetActiveRestraints());
        if (manual)
        {
            Assert.Single(_os.Calls);
            Assert.True(Assert.Single(Disk.Restraints).PriorityReleased);
            Assert.Equal(ABOVE_NORMAL_PRIORITY_CLASS, _os.States[(101, 42)].PriorityClass);
            return;
        }
        Assert.Empty(Disk.Restraints);
        Assert.Equal("normal", _os.Calls.Last().Cmd.Priority);
        Frame(1000);
        Frame(4000);
        Frame(5000);
        Frame(5000);
        Frame(2999);
        Assert.Equal(2, _os.Calls.Count);
        Frame(1);
        Assert.Equal(3, _os.Calls.Count);
    }

    [Theory]
    [InlineData("foreground")]
    [InlineData("L3")]
    [InlineData("self")]
    [InlineData("exempt")]
    [InlineData("performance")]
    [InlineData("cpu")]
    [InlineData("total")]
    public void BalanceExclusions(string reason)
    {
        _config.ProBalance.Enabled = true;
        _config.Rules.Add(Rule() with { ExcludeFromProBalance = reason == "exempt", PerformanceMode = reason == "performance" });
        var rows = new[] { Row(reason == "foreground" ? 91u : 101u) with
        {
            RiskLevel = reason == "L3" ? "L3" : "L0", IsSelfOrOwned = reason == "self",
            CpuPct = reason == "cpu" ? 9.99 : 10
        }};
        double total = reason == "total" ? 79.99 : 80;
        Frame(cpu: total, rows: rows);
        Frame(3000, total, rows: rows);
        Assert.Empty(_os.Calls);
        Assert.Empty(Engine.GetActiveRestraints());
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void LimiterExclusivelyOwnsSetsAndRestoresOriginal(int trigger, bool manual)
    {
        _config.ProBalance = new() { Enabled = true, Action = "ecore" };
        _config.CpuLimiterRules.Add(new() { Id = "limit", Pattern = Name, CpuThresholdPct = 10,
            TriggerSeconds = trigger, RestrictSeconds = 4 });
        Frame();
        Frame(3000);
        if (trigger == 4)
        {
            Assert.Equal("ProBalance", Assert.Single(Disk.Restraints).Owner);
            Frame(1000);
        }
        var r = Assert.Single(Disk.Restraints);
        Assert.Equal("CpuLimiter", r.Owner);
        Assert.Equal(new uint[] { 11 }, r.OriginalCpuSetIds);
        Assert.Equal(new uint[] { 22 }, _os.States[(101, 42)].CpuSetIds);
        if (manual) _os.States[(101, 42)] = _os.States[(101, 42)] with { CpuSetIds = Array.Empty<uint>() };
        int calls = _os.Calls.Count;
        Frame(3999, 0);
        Assert.Equal(calls, _os.Calls.Count);
        Frame(1, 0);
        Assert.Empty(Engine.GetActiveRestraints());
        Assert.Equal(calls + (manual ? 0 : 1), _os.Calls.Count);
        Assert.Equal(manual ? Array.Empty<uint>() : new uint[] { 11 }, _os.States[(101, 42)].CpuSetIds);
    }

    [Theory]
    [InlineData("cpu_pct", "log", "log")]
    [InlineData("private_ws_mb", "trim_ws", "trim_ws")]
    [InlineData("instance_count", "lower_priority", "priority")]
    [InlineData("cpu_pct", "lower_io", "io")]
    [InlineData("cpu_pct", "ecore_cpusets", "sets")]
    [InlineData("cpu_pct", "suspend", "suspend")]
    [InlineData("cpu_pct", "terminate", "terminate")]
    [InlineData("cpu_pct", "restart", "restart")]
    public void WatchdogRequiresContinuousBreach(string metric, string action, string expected)
    {
        _config.WatchdogRules.Add(Watch(action, metric) with { MaxTriggersPerHour = 1 });
        var rows = metric == "instance_count" ? new[] { Row(), Row(102) } : new[] { Row() };
        Frame(rows: rows);
        Frame(1500, rows: new[] { Row() with { PrivateWsMb = 511, CpuPct = 9 } });
        Frame(500, rows: rows);
        Frame(1999, rows: rows);
        Assert.Empty(_log.Query());
        Assert.Empty(_os.Trace);
        Frame(1, rows: rows);
        var entry = Assert.Single(_log.Query("Watchdog"));
        Assert.Equal("SUCCESS", entry.Outcome);
        Assert.Equal(action, entry.RuleId);
        Assert.Equal(expected, entry.Action);
        if (action == "log")
        {
            Assert.Empty(_os.Calls);
            return;
        }
        var call = Assert.Single(_os.Calls);
        Assert.Equal(101u, call.Pid);
        Assert.Equal(expected, call.Cmd.Action);
        if (expected == "priority") Assert.Equal("below_normal", call.Cmd.Priority);
        if (expected == "io") Assert.Equal(1, call.Cmd.Value);
        if (expected == "sets") Assert.Equal(new uint[] { 22 }, call.Cmd.Sets);
        if (expected == "restart")
        {
            Assert.Equal(Exe, call.Cmd.Priority);
            Assert.Equal(new[] { "token", "restart", $"launch:17:{Exe}", "release:17" }, _os.Trace);
        }
    }

    [Fact]
    public void RestartWithoutVerifiedTokenNeverTerminatesOrLaunches()
    {
        _os.TokenAvailable = false;
        _config.WatchdogRules.Add(Watch("restart"));
        Frame();
        Frame(2000);
        Assert.Equal(new[] { "token" }, _os.Trace);
        Assert.Empty(_os.Calls);
        Assert.Equal("FAILED", Assert.Single(_log.Query("Watchdog")).Outcome);
    }

    [Fact]
    public void HourlyBudgetSurvivesPidChurnButIsIndependentPerRule()
    {
        _config.WatchdogRules.Add(Watch("trim_ws") with { MaxTriggersPerHour = 2 });
        _config.WatchdogRules.Add(Watch("log") with { MaxTriggersPerHour = 3 });
        void Trigger(uint pid, long wait)
        {
            var rows = new[] { Row(pid) };
            Frame(wait, rows: rows);
            Frame(2000, rows: rows);
        }
        Trigger(101, 0);
        Trigger(102, 1000);
        Trigger(103, 1000);
        Assert.Equal(new uint[] { 101, 102 }, _os.Calls.Select(x => x.Pid));
        Assert.Equal(3, _log.Query().Count(e => e.RuleId == "log"));
        Trigger(104, 3592000);
        Assert.Equal(new uint[] { 101, 102, 104 }, _os.Calls.Select(x => x.Pid));
    }

    [Theory]
    [InlineData("ban")]
    [InlineData("max")]
    [InlineData("terminate")]
    public void CrossRuleConflictSuppressesBothRestartAndKeepRunning(string conflict)
    {
        _config.Rules.Add(Rule("keep") with { KeepRunning = true, KeepRunningPath = Exe });
        _config.WatchdogRules.Add(Watch("restart"));
        if (conflict == "terminate") _config.WatchdogRules.Add(Watch("terminate"));
        else _config.Rules.Insert(0, Rule("other") with { MatchMode = "wildcard", Pattern = "Core*.exe",
            Disallowed = conflict == "ban", MaxInstances = conflict == "max" ? 1 : null });
        var rows = new[] { Row(), Row(102, 43) };
        Frame(rows: rows);
        Frame(2000, rows: rows);
        Frame(1, rows: Array.Empty<ProcessEntry>());
        Assert.NotEmpty(_os.Trace);
        Assert.All(_os.Trace, action => Assert.Equal("terminate", action));
        if (conflict == "terminate")
        {
            Assert.Equal(new[] { "keep", "restart" }, _log.Query("Conflict")
                .Where(e => e.Outcome == "CONFLICT_SUPPRESSED").Select(e => e.RuleId).OrderBy(x => x));
        }
        else
        {
            // Under First-Match Wins, higher-priority ban/max wins and prevents lower KeepRunning from launching
            Assert.DoesNotContain(_os.Trace, action => action.StartsWith("launch:", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void SmartTrimRequiresPressureSizeBackgroundAndFullCooldown()
    {
        _config.SmartTrim.Enabled = true;
        var rows = new[] { Row(), Row(91), Row(102) with { RiskLevel = "L3" },
            Row(103) with { PrivateWsMb = 511, WorkingSetMb = 511 } };
        Frame(ram: 84.99, rows: rows);
        Assert.Empty(_os.Calls);
        Frame(1, ram: 85, rows: rows);
        Assert.Equal("trim_ws", Assert.Single(_os.Calls).Cmd.Action);
        Frame(599999, ram: 85, rows: rows);
        Assert.Single(_os.Calls);
        Frame(1, ram: 85, rows: rows);
        Assert.Equal(new uint[] { 101, 101 }, _os.Calls.Select(x => x.Pid));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PerformanceSessionRestoresOnlyManagedPlanAfterLastExit(bool manual)
    {
        _config.PerformanceMode = new() { Enabled = true, TargetPlanGuid = Performance.ToString() };
        _config.Rules.Add(Rule() with { PerformanceMode = true });
        GovernanceRecoveryState? before = null;
        _os.BeforeWrite = () => before = Disk;
        Frame(rows: new[] { Row(), Row(102) });
        Assert.Equal(Original.ToString(), before!.OriginalPowerPlanGuid);
        Assert.Equal(Performance.ToString(), before.ActiveTargetPowerPlanGuid);
        Assert.Equal(Performance, _os.Plan);
        if (manual) _os.Plan = Third;
        Frame(1000);
        Assert.Single(_os.Switches);
        Frame(1000, rows: Array.Empty<ProcessEntry>());
        Assert.Equal(manual ? Third : Original, _os.Plan);
        Assert.Equal(manual ? new[] { Performance } : new[] { Performance, Original }, _os.Switches);
        Assert.Null(Disk.OriginalPowerPlanGuid);
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("expired")]
    [InlineData("gap")]
    public void DiscontinuityRequiresFreshHoldAndCannotLaunchOnMissingData(string kind)
    {
        _config.Rules.Add(Rule() with { KeepRunning = true, KeepRunningPath = Exe });
        _config.ProBalance.Enabled = true;
        Frame();
        Frame(2000);
        if (kind == "partial") Frame(500, rows: Array.Empty<ProcessEntry>(), complete: false);
        if (kind == "expired") Frame(6001, rows: Array.Empty<ProcessEntry>(), age: 5001);
        Frame(kind == "gap" ? 5001 : 1000);
        Frame(2999);
        Assert.Empty(_os.Trace);
        Frame(1);
        Assert.Equal("priority", Assert.Single(_os.Trace));
        Frame(1, rows: Array.Empty<ProcessEntry>());
        Assert.Equal($"launch:0:{Exe}", _os.Trace.Last());
    }

    [Theory]
    [InlineData(5000, true)]
    [InlineData(5001, false)]
    public void FrameAgeControlsWhetherMissingPidCanRetireRestraint(int age, bool accepted)
    {
        _config.ProBalance.Enabled = true;
        Frame();
        Frame(3000);
        Assert.Single(Disk.Restraints);
        // Only 1 s between sample timestamps. Age, not the inter-frame gap, decides acceptance.
        Frame(age + 1000, age: age, rows: Array.Empty<ProcessEntry>());
        Assert.Equal(accepted, Disk.Restraints.Count == 0);
        Assert.Equal(accepted, Engine.GetActiveRestraints().Count == 0);
    }

    [Fact]
    public async Task DrainProcessesLastQueuedFrameBeforeRestoring()
    {
        _config.ProBalance.Enabled = true;
        Frame();
        _now += 3000;
        Engine.OnSnapshotCaptured(new(++_seq, _now, 80, 0, true, new[] { Row() }));
        await Engine.RestoreAllTemporaryStatesAsync();
        Assert.Equal(new[] { "below_normal", "normal" }, _os.Calls.Select(x => x.Cmd.Priority));
        Assert.Empty(Disk.Restraints);
        Assert.Empty(Engine.GetActiveRestraints());
    }

    [Fact]
    public void RecoveryNeverSwitchesToUnknownButWellFormedPlan()
    {
        var ledger = new GovernanceRecoveryLedger(FileName);
        var unknown = new Guid("40000000-0000-0000-0000-000000000004");
        ledger.SetPowerPlanState(unknown, Performance);
        _os.Plan = Performance;
        Assert.Empty(Engine.GetActiveRestraints());
        Assert.Empty(_os.Switches);
        Assert.Equal(Performance, _os.Plan);
        Assert.Equal(unknown.ToString(), Disk.OriginalPowerPlanGuid);
        Assert.Equal("RETAINED", Assert.Single(_log.Query("PerformanceMode")).Outcome);
    }

    private static GovernanceRestraintRecord Saved(uint pid) => new()
    {
        Owner = "ProBalance", ProcessName = Name, Pid = pid, CreateTime = 42,
        OriginalPriorityClass = NORMAL_PRIORITY_CLASS, AppliedPriorityClass = BELOW_NORMAL_PRIORITY_CLASS
    };

    [Fact]
    public void LoadDropsInvalidPriorityAndPlanPairsWithoutLosingValidRecords()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FileName, JsonSerializer.Serialize(new GovernanceRecoveryState
        {
            OriginalPowerPlanGuid = "invalid", ActiveTargetPowerPlanGuid = Performance.ToString(),
            Restraints = new() { Saved(101), Saved(102) with { OriginalPriorityClass = HIGH_PRIORITY_CLASS },
                Saved(103) with { AppliedPriorityClass = NORMAL_PRIORITY_CLASS } }
        }));
        var state = Disk;
        Assert.Equal(101u, Assert.Single(state.Restraints).Pid);
        Assert.Null(state.OriginalPowerPlanGuid);
        Assert.Null(state.ActiveTargetPowerPlanGuid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StartupRecoveryUsesReadbackAndPreservesOverrides(bool manual)
    {
        var ledger = new GovernanceRecoveryLedger(FileName);
        ledger.UpsertRestraint(Saved(101));
        ledger.SetPowerPlanState(Original, Performance);
        _os.Plan = manual ? Third : Performance;
        _os.States[(101, 42)] = new(manual ? ABOVE_NORMAL_PRIORITY_CLASS : BELOW_NORMAL_PRIORITY_CLASS,
            3, Array.Empty<uint>());
        // Construction calls RecoverOrphanedStateFromLedger before opening the input queue.
        Assert.Empty(Engine.GetActiveRestraints());
        Assert.Equal(manual ? Third : Original, _os.Plan);
        Assert.Null(Disk.OriginalPowerPlanGuid);
        Assert.Equal(manual ? ABOVE_NORMAL_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS, _os.States[(101, 42)].PriorityClass);
        if (manual)
        {
            Assert.Empty(_os.Calls);
            Assert.Empty(_os.Switches);
            Assert.True(Assert.Single(Disk.Restraints).PriorityReleased);
        }
        else
        {
            Assert.Empty(Disk.Restraints);
            Assert.Equal("normal", Assert.Single(_os.Calls).Cmd.Priority);
            Assert.Equal(Original, Assert.Single(_os.Switches));
        }
    }

    [Fact]
    public async Task DrainRemovesOnlyConfirmedRestoresAndExitedTargets()
    {
        _config.ProBalance.Enabled = true;
        var rows = new[] { Row(), Row(102), Row(103) };
        Frame(rows: rows);
        Frame(3000, rows: rows);
        Assert.Equal(3, Disk.Restraints.Count);
        _os.Exited.Add(102);
        _os.Failed.Add(103);
        _os.Calls.Clear();
        await Engine.RestoreAllTemporaryStatesAsync();
        Assert.Equal(103u, Assert.Single(Disk.Restraints).Pid);
        Assert.Equal(NORMAL_PRIORITY_CLASS, _os.States[(101, 42)].PriorityClass);
        Assert.Equal(BELOW_NORMAL_PRIORITY_CLASS, _os.States[(103, 42)].PriorityClass);
        Assert.DoesNotContain(_os.Calls, c => c.Pid == 102);
        _os.Failed.Clear();
        Engine.RecoverOrphanedStateFromLedger();
        Assert.Empty(Disk.Restraints);
        Assert.Equal(NORMAL_PRIORITY_CLASS, _os.States[(103, 42)].PriorityClass);
    }

    [Fact]
    public void InvalidContradictionRejectedEvenWithValidKeepPath()
    {
        _config.Rules.Add(Rule() with { Disallowed = true, KeepRunning = true, KeepRunningPath = Exe });
        Assert.Throws<ArgumentException>(() => GovernanceStore.NormalizeAndValidate(_config));
    }

    [Theory]
    [InlineData("dwm.exe")]
    [InlineData("explorer.exe")]
    public void ProtectedRulesLoseDestructiveActions(string name)
    {
        _config.Rules.Add(Rule() with { Pattern = name, Disallowed = true, MaxInstances = 1 });
        _config.WatchdogRules.Add(Watch("terminate") with { Pattern = name });
        var safe = GovernanceStore.NormalizeAndValidate(_config);
        var r = Assert.Single(safe.Rules);
        Assert.False(r.Enabled);
        Assert.False(r.Disallowed);
        Assert.Null(r.MaxInstances);
        Assert.Equal("log", Assert.Single(safe.WatchdogRules).Action);
    }

    [Fact]
    public void AuditRetainsNewest500FiltersAndExportsChronologically()
    {
        for (uint i = 1; i <= 501; i++)
            _log.Record(i % 2 == 0 ? "Always" : "Watchdog", Name, i, $"rule-{i}", "log", "SUCCESS",
                i == 501 ? @"C:\private\app.exe --secret" : "");
        Assert.Equal(500, _log.Count);
        Assert.Equal(501u, Assert.Single(_log.Query("watchDOG", "RULE-501")).Pid);
        Assert.Empty(_log.Query("Always", "rule-501"));
        Assert.Equal(new uint[] { 501, 500 }, _log.Query(limit: 2).Select(x => x.Pid));
        string text = _log.ExportText();
        Assert.DoesNotContain("secret", text);
        var lines = text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(500, lines.Length);
        Assert.Contains("\trule-2\t", lines.First());
        Assert.Contains("\trule-501\t", lines.Last());
    }

    [Fact]
    public void WatchdogIo_LowerOnly_UnreadableRetention_5sAutoRestore_EdgeSuppress_And_AlwaysAvoidance()
    {
        var wd = Watch("lower_io") with { Id = "wd-io", TargetIoPriority = 1, Threshold = 20, DurationSeconds = 2 };
        _config.WatchdogRules.Add(wd);
        var high = Row() with { CpuPct = 50 };
        var low = Row() with { CpuPct = 5 };

        // 1. Lower-only: orig=0 or orig=1 or unreadable -> skip without writing/ledger
        _os.States[(101, 42)] = new(NORMAL_PRIORITY_CLASS, 3, new uint[] { 11 }, IoPriority: 0, SystemAffinityMask: 3);
        Frame(rows: new[] { high }); Frame(2000, rows: new[] { high });
        Assert.Empty(Disk.Restraints);
        _os.States[(101, 42)] = new(NORMAL_PRIORITY_CLASS, 3, new uint[] { 11 }, IoPriority: 1, SystemAffinityMask: 3);
        Frame(1000, rows: new[] { high }); Frame(2000, rows: new[] { high });
        Assert.Empty(Disk.Restraints);
        _os.States[(101, 42)] = new(NORMAL_PRIORITY_CLASS, 3, new uint[] { 11 }, IoPriority: 2, SystemAffinityMask: 3);
        _os.UnreadableIo = true;
        Frame(1000, rows: new[] { high }); Frame(2000, rows: new[] { high });
        Assert.Empty(Disk.Restraints);
        _os.UnreadableIo = false;

        // 2. Write-ahead fails on apply -> cleaned immediately without dangling ledger
        _os.FailIo = true;
        Frame(1000, rows: new[] { high }); Frame(2000, rows: new[] { high });
        Assert.Empty(Disk.Restraints);
        _os.FailIo = false;

        // 3. Real lower_io triggers -> Always avoids IO even after revision bump -> incomplete scan resets 5s hold -> unreadable during restore retains record
        _config.Rules.Add(Rule("always-io") with { IoPriority = 2 });
        Engine.ReloadConfig(_config);
        Frame(1000, rows: new[] { high }); Frame(2000, rows: new[] { high });
        Assert.Equal(1, _os.States[(101, 42)].IoPriority);
        Assert.Equal("wd-io", Engine.TryGetActiveWatchdogIo(101, 42)?.RuleId);
        _os.FailIo = true; Engine.ReloadConfig(_config); _os.FailIo = false; // Keep Watchdog active while bumping revision so Always re-evaluates
        int ioCalls = _os.Calls.Count(c => c.Cmd.Action == "io");
        Frame(1000, rows: new[] { low });
        Assert.Equal(ioCalls, _os.Calls.Count(c => c.Cmd.Action == "io")); // Always strictly avoided active Watchdog IO
        Assert.Equal(1, _os.States[(101, 42)].IoPriority);
        Frame(3000, rows: new[] { low }, complete: false); // Incomplete scan resets 5s hold
        Frame(2000, rows: new[] { low }); // Only 0s elapsed since hold reset
        Assert.Equal(1, _os.States[(101, 42)].IoPriority);
        _os.UnreadableIo = true;
        Frame(5000, rows: new[] { low }); // 5s met, but IoPriority unreadable -> MUST retain (not mark released!)
        var retained = Assert.Single(Disk.Restraints);
        Assert.False(retained.IoPriorityReleased);
        _os.UnreadableIo = false;
        Frame(1000, rows: new[] { low }); // Now readable -> restores to 2
        Assert.Equal(2, _os.States[(101, 42)].IoPriority);
        Assert.Empty(Disk.Restraints);

        // 4. Manual single-target RestoreWatchdog + same-burst edge suppression until load drops
        Frame(1000, rows: new[] { high }); Frame(2000, rows: new[] { high });
        Assert.Equal(1, _os.States[(101, 42)].IoPriority);
        Assert.True(Engine.RestoreWatchdog(101, 42));
        Assert.Equal(2, _os.States[(101, 42)].IoPriority);
        Frame(1000, rows: new[] { high }); Frame(2500, rows: new[] { high }); // Suppressed in same high burst
        Assert.Equal(2, _os.States[(101, 42)].IoPriority);
        Frame(1000, rows: new[] { low }); // Burst ended -> clears suppression
        Frame(1000, rows: new[] { high }); Frame(2000, rows: new[] { high });
        Assert.Equal(1, _os.States[(101, 42)].IoPriority);

        // 5. Rule deleted while restore fails -> next frame Watch() auto-retries orphan restore; external override respected
        _os.FailIo = true;
        _config.WatchdogRules.Clear();
        Engine.ReloadConfig(_config);
        Assert.Single(Disk.Restraints);
        _os.FailIo = false;
        Frame(1000, rows: new[] { high }); // Blocker #2 fix: retries orphan even with 0 active watch rules
        Assert.Equal(2, _os.States[(101, 42)].IoPriority);
        Assert.Empty(Disk.Restraints);
    }

    [Fact]
    public void Ledger_ThreeOwnersCoexistByAttribute_And_RejectsWatchdogCpuSets()
    {
        var ledger = new GovernanceRecoveryLedger(FileName);
        ledger.UpsertRestraint(new() { Pid = 101, CreateTime = 42, ProcessName = Name, Owner = "ProBalance", OriginalPriorityClass = NORMAL_PRIORITY_CLASS, AppliedPriorityClass = BELOW_NORMAL_PRIORITY_CLASS });
        ledger.UpsertRestraint(new() { Pid = 101, CreateTime = 42, ProcessName = Name, Owner = "CpuLimiter", OriginalAffinityMask = 3, AppliedAffinityMask = 1 });
        ledger.UpsertRestraint(new() { Pid = 101, CreateTime = 42, ProcessName = Name, Owner = "Watchdog", OriginalIoPriority = 2, AppliedIoPriority = 1 });
        Assert.Equal(3, new GovernanceRecoveryLedger(FileName).Load().Restraints.Count);

        Assert.Throws<ArgumentException>(() => ledger.UpsertRestraint(
            new() { Pid = 102, CreateTime = 43, ProcessName = Name, Owner = "Watchdog", OriginalCpuSetIds = new uint[] { 11 }, AppliedCpuSetIds = new uint[] { 22 } }));
    }

    [Fact]
    public void ExcludeForeground_GpuRuleGuard_And_MultiGroupHardToSoftReload_WorkStrictly()
    {
        // 1. Store guards: GPU 0..3 hard lock & protected name blocked even with wildcard MatchMode
        var badGpu = new GovernanceConfig { Rules = { Rule() with { GpuPriority = 4 } } };
        Assert.Throws<ArgumentException>(() => GovernanceStore.NormalizeAndValidate(badGpu));
        var badWild = new GovernanceConfig { Rules = { Rule() with { MatchMode = "wildcard", Pattern = "audiodg.exe", GpuPriority = 1 } } };
        Assert.Throws<ArgumentException>(() => GovernanceStore.NormalizeAndValidate(badWild));

        // 2. Real ExcludeForeground switch for ProBalance & SmartTrim on foreground PID 91
        _os.ForegroundPid = 101;
        _config.ProBalance.Enabled = true;
        _config.ProBalance.ExcludeForeground = true;
        _config.SmartTrim.Enabled = true;
        _config.SmartTrim.ExcludeForeground = true;
        Frame(ram: 95); Frame(3000, ram: 95);
        Assert.Empty(_os.Calls);
        _config.ProBalance.ExcludeForeground = false;
        _config.SmartTrim.ExcludeForeground = false;
        Engine.ReloadConfig(_config);
        Frame(1000, ram: 95); Frame(3000, ram: 95);
        Assert.Contains(_os.Calls, c => c.Cmd.Action == "priority");
        Assert.Contains(_os.Calls, c => c.Cmd.Action == "trim_ws");

        // 3. Multi-group topology + bit 63 + ReloadConfig hard-affinity -> CPU Sets restores SystemAffinityMask
        var multiTopo = new CpuTopology("multi", 3, 3, false, 3, 0, 3.0, new[]
        {
            new CoreTopologyInfo(0, 0, 0, CoreClusterType.Unified, "G0C0", 3000, CpuSetId: 100, Group: 0, LogicalProcessorIndex: 0),
            new CoreTopologyInfo(64, 1, 0, CoreClusterType.Unified, "G1C0", 3000, CpuSetId: 200, Group: 1, LogicalProcessorIndex: 0),
            new CoreTopologyInfo(127, 2, 0, CoreClusterType.Unified, "G1C63", 3000, CpuSetId: 263, Group: 1, LogicalProcessorIndex: 63)
        });
        var os2 = new Machine { SystemAffinity = 0x8000000000000001UL };
        var cfg2 = new GovernanceConfig { MasterEnabled = true, Rules = { Rule("mg") with { AffinityMask = 0x8000000000000000UL, AffinityGroup = 1 } } };
        using var eng2 = new ProcessGovernanceEngine(os2, multiTopo, cfg2, new GovernanceRecoveryLedger(Path.Combine(_dir, "mg.json")), _log, os2, os2, () => _now);
        eng2.ProcessSnapshotForTest(new(1, _now, 10, 10, true, new[] { Row() }));
        Assert.Contains(os2.Calls, c => c.Cmd.Action == "affinity" && c.Cmd.Mask == 0x8000000000000000UL && c.Cmd.Group == 1);
        var cfgSoft = new GovernanceConfig { MasterEnabled = true, Rules = { Rule("mg") with { AffinityMask = null, AffinityGroup = null, CpuSetMode = "custom", CpuSetIds = new() { 200u, 263u } } } };
        eng2.ReloadConfig(cfgSoft);
        Assert.Equal(0x8000000000000001UL, os2.States[(101, 42)].AffinityMask); // Restored to real SystemAffinityMask
    }

    [Fact]
    public void ProcessAffinityUpdated_SyncsAlwaysFoldRecalibrateLimiterAndDetachedRollback_AndRemovesFromP0Filter()
    {
        var updates = new List<(uint Pid, long Ct, ulong Mask)>();
        Engine.ProcessAffinityUpdated += (pid, ct, mask) => updates.Add((pid, ct, mask));

        // 1. Always hard-affinity apply: 0x3 (P0+E0) -> 0x2 (E0 only)
        _os.States[(101, 42)] = new(NORMAL_PRIORITY_CLASS, 0x3UL, Array.Empty<uint>(), IoPriority: 2, SystemAffinityMask: 0x3UL);
        _config.RecalibrateAffinity = true;
        _config.Rules.Add(Rule("e-lock") with { AffinityMask = 0x2UL });
        Engine.ReloadConfig(_config);
        Frame(1000, rows: new[] { Row() with { AffinityMask = 0x3UL, CpuPct = 5.0 } });
        Assert.Contains((101u, 42L, 0x2UL), updates);

        // Verify ProcessProjectionStabilizer P0 filter immediately excludes the process once updated mask 0x2 is applied
        var filterTopo = new CpuTopology("fake-pe", 2, 2, true, 1, 1, 3, new[]
        {
            new CoreTopologyInfo(0, 0, 1, CoreClusterType.Performance, "P0", 3000, 11, Group: 0, LogicalProcessorIndex: 0),
            new CoreTopologyInfo(1, 1, 0, CoreClusterType.Efficiency, "E0", 2000, 22, Group: 0, LogicalProcessorIndex: 1)
        });
        Assert.True(filterTopo.AffinityFilterSupported);
        var stabilizer = new ProcessProjectionStabilizer(() => _now, filterTopo);
        var p0Filter = new TelemetryViewFilter { ActiveView = "overview", CoreFilterIndex = 0, MaxRows = 50 }.ToSnapshot();
        var (beforeSync, _) = stabilizer.Project(new[] { Row() with { AffinityMask = 0x3UL, CpuPct = 5.0 } }, p0Filter);
        Assert.Single(beforeSync);
        var (afterSync, _) = stabilizer.Project(new[] { Row() with { AffinityMask = 0x2UL, CpuPct = 5.0 } }, p0Filter);
        Assert.Empty(afterSync);
        var e0Filter = new TelemetryViewFilter { ActiveView = "overview", CoreFilterIndex = 1, MaxRows = 50 }.ToSnapshot();
        var (onE0, _) = stabilizer.Project(new[] { Row() with { AffinityMask = 0x2UL, CpuPct = 5.0 } }, e0Filter);
        Assert.Single(onE0);

        // 2. Recalibrate detects external drift back to 0x3 and re-pins to 0x2 -> emits update
        updates.Clear();
        Frame(1000); // Arm CalibrateAfter = _now + 60000
        _os.States[(101, 42)] = _os.States[(101, 42)] with { AffinityMask = 0x3UL };
        Frame(61000);
        Assert.Equal(0x2UL, _os.States[(101, 42)].AffinityMask);
        Assert.Contains((101u, 42L, 0x2UL), updates);

        // 3. ReloadConfig no-op fold (process already at 0x2) still emits verified mask so stale cache heals
        updates.Clear();
        Engine.ReloadConfig(_config);
        Frame(1000);
        Assert.Contains((101u, 42L, 0x2UL), updates);

        // 4. Detached permanent rule rollback restores SystemAffinityMask (0x3) and emits update
        updates.Clear();
        _config.Rules.Clear();
        Engine.ReloadConfig(_config);
        Assert.Equal(0x3UL, _os.States[(101, 42)].AffinityMask);
        Assert.Contains((101u, 42L, 0x3UL), updates);

        // 5. CpuLimiter temporary affinity reduce & restore both emit updated masks
        updates.Clear();
        _config.CpuLimiterRules.Add(new CpuLimiterRule
        {
            Id = "lim-aff",
            Pattern = Name,
            MatchMode = "name",
            Enabled = true,
            CpuThresholdPct = 10,
            TriggerSeconds = 1,
            TargetMode = "reduce_cores",
            ReduceCoresBy = 1,
            RestrictSeconds = 2,
            CooldownSeconds = 5
        });
        Engine.ReloadConfig(_config);
        Frame(1000, rows: new[] { Row() with { CpuPct = 40 } });
        Frame(1500, rows: new[] { Row() with { CpuPct = 40 } });
        Assert.Equal(0x2UL, _os.States[(101, 42)].AffinityMask);
        Assert.Contains((101u, 42L, 0x2UL), updates);

        updates.Clear();
        Frame(2500, rows: new[] { Row() with { CpuPct = 5 } });
        Assert.Equal(0x3UL, _os.States[(101, 42)].AffinityMask);
        Assert.Contains((101u, 42L, 0x3UL), updates);
    }
}
