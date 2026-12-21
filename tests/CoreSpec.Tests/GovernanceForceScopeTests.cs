using CoreSpec.Control;
using CoreSpec.Telemetry;
using Xunit;
using static CoreSpec.Native.NativeConstants;

namespace CoreSpec.Tests;

public sealed class GovernanceForceScopeTests : IDisposable
{
    private sealed class ForceAwareFakeOs : IGovernanceControlAdapter
    {
        public readonly HashSet<(uint Pid, long Ct)> CrossScopeTargets = new();
        public readonly HashSet<(uint Pid, long Ct)> CriticalTargets = new();
        public readonly Dictionary<(uint Pid, long Ct), string> Paths = new();
        public readonly Dictionary<(uint Pid, long Ct), GovernanceControlState> States = new();
        public readonly Dictionary<(uint Pid, long Ct), string> DeniedCodes = new();
        public readonly List<(uint Pid, string Action, bool AllowCrossScope)> ApplyCalls = new();
        public readonly List<(uint Pid, bool AllowCrossScope)> ReadCalls = new();
        public readonly List<(uint Pid, bool AllowCrossScope)> PathCalls = new();
        public readonly List<(uint Pid, bool AllowCrossScope)> IdentifyCalls = new();
        public bool ReturnAccessDeniedOnApply;

        public GovernanceControlState? TryReadCurrentControlState(uint pid, long ct) =>
            TryReadCurrentControlState(pid, ct, false);

        public GovernanceControlState? TryReadCurrentControlState(uint pid, long ct, bool allowCrossScope)
        {
            ReadCalls.Add((pid, allowCrossScope));
            if (CriticalTargets.Contains((pid, ct))) return null;
            if (CrossScopeTargets.Contains((pid, ct)) && !allowCrossScope) return null;
            return States.TryGetValue((pid, ct), out var st) ? st : null;
        }

        public string? TryQueryVerifiedExePath(uint pid, long ct) =>
            TryQueryVerifiedExePath(pid, ct, false);

        public string? TryQueryVerifiedExePath(uint pid, long ct, bool allowCrossScope)
        {
            PathCalls.Add((pid, allowCrossScope));
            if (CriticalTargets.Contains((pid, ct))) return null;
            if (CrossScopeTargets.Contains((pid, ct)) && !allowCrossScope) return null;
            return Paths.TryGetValue((pid, ct), out var p) ? p : null;
        }

        public (long CreateTime, string Path)? TryIdentifyNewProcess(uint pid) =>
            TryIdentifyNewProcess(pid, false);

        public (long CreateTime, string Path)? TryIdentifyNewProcess(uint pid, bool allowCrossScope)
        {
            IdentifyCalls.Add((pid, allowCrossScope));
            var kv = Paths.FirstOrDefault(x => x.Key.Pid == pid);
            if (kv.Key.Pid == 0) return null;
            if (CriticalTargets.Contains(kv.Key)) return null;
            if (CrossScopeTargets.Contains(kv.Key) && !allowCrossScope) return null;
            return (kv.Key.Ct, kv.Value);
        }

        public ControlActionResult Apply(uint pid, long ct, GovernanceCommand command) =>
            Apply(pid, ct, command, false);

        public ControlActionResult Apply(uint pid, long ct, GovernanceCommand command, bool allowCrossScope)
        {
            ApplyCalls.Add((pid, command.Action, allowCrossScope));
            if (CriticalTargets.Contains((pid, ct)))
                return ControlActionResult.Fail("SCOPE_CRITICAL", 0, ProcessGovernanceEngine.ScopeReason("SCOPE_CRITICAL"));
            if (CrossScopeTargets.Contains((pid, ct)) && !allowCrossScope)
                return ControlActionResult.Fail("SCOPE_OTHER_USER", 0, ProcessGovernanceEngine.ScopeReason("SCOPE_OTHER_USER"));
            if (ReturnAccessDeniedOnApply)
                return ControlActionResult.Fail("ACCESS_DENIED", 5, "拒绝访问");
            if (DeniedCodes.TryGetValue((pid, ct), out var dc))
                return ControlActionResult.Fail(dc, 0, dc);
            if (command.Action == "restart" && allowCrossScope)
                return ControlActionResult.Fail("RESTART_ELEVATED", 0, "强制启用目标不支持自动重启，未结束进程");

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

    private readonly string _dir;
    private readonly ForceAwareFakeOs _os = new();
    private readonly GovernanceRecoveryLedger _ledger;
    private readonly GovernanceActionLog _log;
    private readonly GovernanceConfig _config = new() { MasterEnabled = true };
    private readonly ProcessGovernanceEngine _engine;
    private long _now = 1_700_000_000_000;
    private long _seq;

    public GovernanceForceScopeTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "corespec-forcescope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _ledger = new GovernanceRecoveryLedger(Path.Combine(_dir, "recovery.json"));
        _log = new GovernanceActionLog(Path.Combine(_dir, "actions.jsonl"));
        var cores = new[]
        {
            new CoreTopologyInfo(0, 0, 0, CoreClusterType.Performance, "P", 3000, 100),
            new CoreTopologyInfo(1, 0, 1, CoreClusterType.Performance, "P", 3000, 101),
            new CoreTopologyInfo(2, 1, 2, CoreClusterType.Efficiency, "E", 2000, 102),
            new CoreTopologyInfo(3, 1, 3, CoreClusterType.Efficiency, "E", 2000, 103)
        };
        _engine = new ProcessGovernanceEngine(_os, new CpuTopology("fake", 4, 4, true, 2, 2, 3, cores), _config, _ledger, _log, clockMs: () => _now);
    }

    public void Dispose()
    {
        _engine.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static ProcessEntry Proc(uint pid, long ct, string name, string exePath = "") =>
        new($"{pid}:{ct}", pid, 1, ct, name, name, "app", "L0", false, false, false, false,
            0, null, 0, 0, 0, 0, null, false, 0, 0, 0, 0, 0, 0, "", "", "", "", exePath, "", Array.Empty<double>());

    private void SendFrame(params ProcessEntry[] procs)
    {
        _now += 2000;
        _engine.ProcessSnapshotForTest(new GovernanceInputSnapshot(++_seq, _now, 50, 50, true, procs));
    }

    [Theory]
    [InlineData("wildcard", "*")]
    [InlineData("wildcard", "*.*")]
    [InlineData("wildcard", "**")]
    [InlineData("wildcard", "**.*")]
    [InlineData("path_glob", "*")]
    [InlineData("path_glob", "**")]
    [InlineData("path_glob", "*.*")]
    [InlineData("path_glob", "*/*")]
    [InlineData("path_glob", "**/*")]
    [InlineData("regex", ".*")]
    [InlineData("regex", "^.+$")]
    public void StoreRejectsForceScopeOnCatchAllRules(string mode, string pattern)
    {
        var cfg = new GovernanceConfig
        {
            Rules = new()
            {
                new ProcessRule { MatchMode = mode, Pattern = pattern, ForceScope = true, CpuPriority = "idle" }
            }
        };
        Assert.Throws<ArgumentException>(() => GovernanceStore.NormalizeAndValidate(cfg));
    }

    [Fact]
    public void QuarantineTracksForceScopeChange()
    {
        string file = Path.Combine(_dir, "gov.json");
        File.WriteAllText(file, @"{
  ""version"": 1,
  ""masterEnabled"": false,
  ""rules"": [
    { ""id"": ""r1"", ""enabled"": true, ""matchMode"": ""wildcard"", ""pattern"": ""**"", ""forceScope"": true, ""cpuPriority"": ""idle"" }
  ]
}");
        var store = new GovernanceStore(file);
        var loaded = store.Load();
        Assert.Single(store.LoadIssues);
        Assert.True(loaded.Rules[0].IsQuarantined);

        // Clearing ForceScope must be detected as a change and clear quarantine cleanly.
        var fixedCfg = loaded with
        {
            Rules = new() { loaded.Rules[0] with { ForceScope = false, Enabled = false } }
        };
        var saved = store.Save(fixedCfg, GovernanceStore.BuildQuarantinedSnapshot(loaded));
        Assert.Empty(store.LoadIssues);
        Assert.False(saved.Rules[0].IsQuarantined);
        Assert.False(saved.Rules[0].ForceScope);
    }

    [Fact]
    public void ForceScopeAppliesAndReadsBackCrossScope_WhileDefaultRuleSkips()
    {
        const string path = @"C:\AntiCheat\SGuard64.exe";
        _os.CrossScopeTargets.Add((500, 100));
        _os.Paths[(500, 100)] = path;
        _os.States[(500, 100)] = new GovernanceControlState(NORMAL_PRIORITY_CLASS, 0xF, Array.Empty<uint>(), 2, 0xF);

        _config.Rules.Add(new ProcessRule { Id = "normal", MatchMode = "path", Pattern = path, CpuPriority = "idle", AffinityMask = 0xC, AffinityGroup = 0 });
        _engine.ReloadConfig(_config);
        SendFrame(Proc(500, 100, "SGuard64.exe", path));
        Assert.Empty(_os.ApplyCalls); // path query blocked under standard scope

        // Enable ForceScope on the same rule.
        _config.Rules[0] = _config.Rules[0] with { ForceScope = true };
        _engine.ReloadConfig(_config);
        SendFrame(Proc(500, 100, "SGuard64.exe", path));

        Assert.Contains(_os.ApplyCalls, c => c.Pid == 500 && c.Action == "priority" && c.AllowCrossScope);
        Assert.Contains(_os.ApplyCalls, c => c.Pid == 500 && c.Action == "affinity" && c.AllowCrossScope);
        Assert.Equal(IDLE_PRIORITY_CLASS, _os.States[(500, 100)].PriorityClass);
        Assert.Equal(0xCUL, _os.States[(500, 100)].AffinityMask);

        // Turning ForceScope back off triggers detached rollback using allowCrossScope: true (B2).
        _os.ApplyCalls.Clear();
        _config.Rules[0] = _config.Rules[0] with { ForceScope = false };
        _engine.ReloadConfig(_config);
        Assert.Contains(_os.ApplyCalls, c => c.Pid == 500 && c.Action == "affinity" && c.AllowCrossScope);
        Assert.Equal(0xFUL, _os.States[(500, 100)].AffinityMask);
    }

    [Fact]
    public void B1_NoPiggybackingByNormalRules_AndPassThroughWhitelistCutsLowerForceNameRule()
    {
        const string safePath = @"C:\Safe\Worker.exe";
        const string targetPath = @"C:\Other\Worker.exe";
        _os.CrossScopeTargets.Add((601, 10));
        _os.CrossScopeTargets.Add((602, 20));
        _os.Paths[(601, 10)] = safePath;
        _os.Paths[(602, 20)] = targetPath;
        _os.States[(601, 10)] = new GovernanceControlState(NORMAL_PRIORITY_CLASS, 0xF, Array.Empty<uint>(), 2, 0xF);
        _os.States[(602, 20)] = new GovernanceControlState(NORMAL_PRIORITY_CLASS, 0xF, Array.Empty<uint>(), 2, 0xF);

        // #1 path whitelist (empty non-force rule); #2 name Disallowed ForceScope; #3 path Watchdog log (non-force)
        _config.Rules.Add(new ProcessRule { Id = "allow-safe", MatchMode = "path", Pattern = safePath });
        _config.Rules.Add(new ProcessRule { Id = "ban-worker", MatchMode = "name", Pattern = "Worker.exe", Disallowed = true, ForceScope = true });
        _config.WatchdogRules.Add(new WatchdogRule { Id = "wd-log", MatchMode = "path", Pattern = targetPath, Metric = "cpu_pct", Threshold = 1, DurationSeconds = 1, Action = "log" });
        _engine.ReloadConfig(_config);

        SendFrame(Proc(601, 10, "Worker.exe", safePath), Proc(602, 20, "Worker.exe", targetPath));

        // #1 PassThrough MUST have prevented ban-worker from terminating safe Worker.exe (601)!
        Assert.DoesNotContain(_os.ApplyCalls, c => c.Pid == 601 && c.Action == "terminate");
        // #2 ban-worker MUST terminate non-whitelisted Worker.exe (602) with allowCrossScope: true!
        Assert.Contains(_os.ApplyCalls, c => c.Pid == 602 && c.Action == "terminate" && c.AllowCrossScope);
        // #3 non-force path watchdog MUST NOT piggyback on forcePath!
        Assert.Empty(_log.Query("Watchdog"));
    }

    [Fact]
    public void B3_ForceBanAccessDeniedTransitionsToScopeDeniedTenMinuteReprobe()
    {
        const string path = @"C:\AntiCheat\Protected.exe";
        _os.CrossScopeTargets.Add((700, 30));
        _os.Paths[(700, 30)] = path;
        _os.ReturnAccessDeniedOnApply = true;
        _config.Rules.Add(new ProcessRule { Id = "ban-ac", MatchMode = "path", Pattern = path, Disallowed = true, ForceScope = true });
        _engine.ReloadConfig(_config);

        SendFrame(Proc(700, 30, "Protected.exe", path));
        Assert.Single(_os.ApplyCalls);

        // Next 9 minutes: silently skipped (no 60s spam loop!).
        for (int i = 0; i < 9; i++) { _now += 58000; SendFrame(Proc(700, 30, "Protected.exe", path)); }
        Assert.Single(_os.ApplyCalls);

        var obs = _engine.BuildObservationSnapshot(new[] { Proc(700, 30, "Protected.exe", path) }, 1, _now, true, "");
        var inst = Assert.Single(obs.ByRule["ban-ac"].Instances);
        Assert.Equal("skipped_scope", inst.Status);
        Assert.Equal("SCOPE_DENIED", inst.ScopeCode);
        Assert.Contains("内核保护", inst.Detail);
    }

    [Fact]
    public void ForceScopeNeverOverridesCriticalTargets()
    {
        const string path = @"C:\System\Critical.exe";
        _os.CriticalTargets.Add((800, 40));
        _os.Paths[(800, 40)] = path;
        _config.Rules.Add(new ProcessRule { Id = "force-crit", MatchMode = "name", Pattern = "Critical.exe", Disallowed = true, ForceScope = true });
        _engine.ReloadConfig(_config);

        SendFrame(Proc(800, 40, "Critical.exe", path));
        Assert.Contains(_os.ApplyCalls, c => c.Pid == 800 && c.Action == "terminate");
        var obs = _engine.BuildObservationSnapshot(new[] { Proc(800, 40, "Critical.exe", path) }, 1, _now, true, "");
        Assert.Equal("SCOPE_CRITICAL", Assert.Single(obs.ByRule["force-crit"].Instances).ScopeCode);
    }

    [Fact]
    public void B2_DeletingNameForceRuleRollsBackWithoutCachedVerifiedPath()
    {
        const string path = @"C:\Service\BgSvc.exe";
        _os.CrossScopeTargets.Add((900, 50));
        _os.Paths[(900, 50)] = path;
        _os.States[(900, 50)] = new GovernanceControlState(NORMAL_PRIORITY_CLASS, 0xF, Array.Empty<uint>(), 2, 0xF);

        _config.Rules.Add(new ProcessRule { Id = "name-force", MatchMode = "name", Pattern = "BgSvc.exe", AffinityMask = 0x3, AffinityGroup = 0, ForceScope = true });
        _engine.ReloadConfig(_config);
        SendFrame(Proc(900, 50, "BgSvc.exe"));
        Assert.Equal(0x3UL, _os.States[(900, 50)].AffinityMask);

        _os.ApplyCalls.Clear();
        _config.Rules.Clear();
        _config.Rules.Add(new ProcessRule { Id = "unrelated-path", MatchMode = "path", Pattern = @"C:\Other\x.exe", CpuPriority = "idle" });
        _engine.ReloadConfig(_config);
        Assert.Contains(_os.ApplyCalls, c => c.Pid == 900 && c.Action == "affinity" && c.AllowCrossScope);
        Assert.Equal(0xFUL, _os.States[(900, 50)].AffinityMask);
    }

    [Fact]
    public void StartFastDoesNotLetNormalRuleRideForceProbe()
    {
        const string path = @"C:\Other\NormalApp.exe";
        long recentCt = DateTime.UtcNow.ToFileTimeUtc();
        _os.CrossScopeTargets.Add((950, recentCt));
        _os.Paths[(950, recentCt)] = path;
        _os.States[(950, recentCt)] = new GovernanceControlState(NORMAL_PRIORITY_CLASS, 0xF, Array.Empty<uint>(), 2, 0xF);

        _config.Rules.Add(new ProcessRule { Id = "normal-path", MatchMode = "path", Pattern = path, CpuPriority = "idle" });
        _config.Rules.Add(new ProcessRule { Id = "force-other", MatchMode = "path", Pattern = @"C:\AntiCheat\SGuard64.exe", CpuPriority = "idle", ForceScope = true });
        _engine.ReloadConfig(_config);
        SendFrame(); // ensure _lastTime is fresh

        _engine.OnProcessStarted(950, 1);
        Assert.DoesNotContain(_os.ApplyCalls, c => c.Pid == 950);
    }

    [Fact]
    public void B1_NameForceMaxInstancesAndPerformanceModeDoNotLeakToNormalRules()
    {
        const string pathA = @"C:\Svc\Worker.exe";
        const string pathB = @"C:\Svc\Other.exe";
        _os.CrossScopeTargets.Add((1001, 1));
        _os.CrossScopeTargets.Add((1002, 2));
        _os.Paths[(1001, 1)] = pathA;
        _os.Paths[(1002, 2)] = pathB;
        _os.States[(1001, 1)] = new GovernanceControlState(NORMAL_PRIORITY_CLASS, 0xF, Array.Empty<uint>(), 2, 0xF);
        _os.States[(1002, 2)] = new GovernanceControlState(NORMAL_PRIORITY_CLASS, 0xF, Array.Empty<uint>(), 2, 0xF);

        _config.Rules.Add(new ProcessRule { Id = "normal-max", MatchMode = "name", Pattern = "Other.exe", MaxInstances = 1 });
        _config.Rules.Add(new ProcessRule { Id = "force-max", MatchMode = "name", Pattern = "Worker.exe", MaxInstances = 1, ForceScope = true });
        _config.Rules.Add(new ProcessRule { Id = "force-path-unrelated", MatchMode = "path", Pattern = pathB, CpuPriority = "idle", ForceScope = true });
        _engine.ReloadConfig(_config);

        SendFrame(Proc(1001, 1, "Worker.exe", pathA), Proc(1001, 2, "Worker.exe", pathA), Proc(1002, 2, "Other.exe", pathB));
        Assert.DoesNotContain(_os.ApplyCalls, c => c.Pid == 1002 && c.Action == "terminate");
    }

    [Fact]
    public void BuildObservationSnapshot_TrimsByProcessAndIncludesFlagInDigest()
    {
        const string pathA = @"C:\A\AppA.exe";
        const string pathB = @"C:\B\AppB.exe";
        _config.Rules.Add(new ProcessRule { Id = "ra", MatchMode = "name", Pattern = "AppA.exe", CpuPriority = "idle" });
        _config.Rules.Add(new ProcessRule { Id = "rb", MatchMode = "name", Pattern = "AppB.exe", CpuPriority = "idle" });
        _engine.ReloadConfig(_config);

        var procs = new[] { Proc(1101, 10, "AppA.exe", pathA), Proc(1102, 20, "AppB.exe", pathB) };
        var full = _engine.BuildObservationSnapshot(procs, 1, _now, true, "", includeAllProcessEntries: true);
        var trimmed = _engine.BuildObservationSnapshot(procs, 2, _now, true, "", includeAllProcessEntries: false, onlyProcessKey: "1101:10");

        Assert.True(full.ByProcessComplete);
        Assert.Equal(2, full.ByProcess.Count);
        Assert.False(trimmed.ByProcessComplete);
        Assert.Single(trimmed.ByProcess);
        Assert.True(trimmed.ByProcess.ContainsKey("1101:10"));
        Assert.NotEqual(
            ProcessGovernanceEngine.ComputeObservationDigest(full),
            ProcessGovernanceEngine.ComputeObservationDigest(trimmed));
    }

    [Fact]
    public void ReloadConfig_PreservesFixedScopeUntilRuleGainsForceScope()
    {
        const string path = @"C:\Svc\SystemSvc.exe";
        _os.CrossScopeTargets.Add((1201, 100));
        _os.Paths[(1201, 100)] = path;
        _os.States[(1201, 100)] = new GovernanceControlState(NORMAL_PRIORITY_CLASS, 0xF, Array.Empty<uint>(), 2, 0xF);

        _config.Rules.Add(new ProcessRule { Id = "catch", MatchMode = "wildcard", Pattern = "*", AffinityMask = 0xC, AffinityGroup = 0 });
        _engine.ReloadConfig(_config);
        SendFrame(Proc(1201, 100, "SystemSvc.exe", path));
        Assert.Single(_log.Query("Always")); // 1 SKIPPED log

        // Unrelated non-force reload must NOT re-log the fixed-scope skip.
        _config.Rules.Insert(0, new ProcessRule { Id = "other", MatchMode = "name", Pattern = "Unrelated.exe", CpuPriority = "idle" });
        _engine.ReloadConfig(_config);
        SendFrame(Proc(1201, 100, "SystemSvc.exe", path));
        Assert.Single(_log.Query("Always"));

        // Adding a matching ForceScope rule above catch-all MUST re-probe and succeed.
        _config.Rules.Insert(0, new ProcessRule { Id = "force-svc", MatchMode = "name", Pattern = "SystemSvc.exe", CpuPriority = "idle", ForceScope = true });
        _engine.ReloadConfig(_config);
        SendFrame(Proc(1201, 100, "SystemSvc.exe", path));
        Assert.Contains(_os.ApplyCalls, c => c.Pid == 1201 && c.Action == "priority" && c.AllowCrossScope);
    }

    [Fact]
    public void GovernanceStore_GetBackupCountTracksSavesAndRollbacks()
    {
        string file = Path.Combine(_dir, "bk-count.json");
        var store = new GovernanceStore(file);
        Assert.Equal(0, store.GetBackupCount());
        var cfg = new GovernanceConfig { Version = 1 };
        store.Save(cfg); // creates file, no prior file to backup
        Assert.Equal(0, store.GetBackupCount());
        store.Save(cfg with { MasterEnabled = true }); // backs up v1
        Assert.Equal(1, store.GetBackupCount());
        store.Save(cfg with { RecalibrateAffinity = true }); // backs up v2
        Assert.Equal(2, store.GetBackupCount());
        Assert.Equal(2, store.ListBackups().Count);
        var bk = store.ListBackups()[0];
        store.RollbackBackup(bk.Id); // backs up current state before rollback
        Assert.Equal(3, store.GetBackupCount());
    }
}
