using System.Runtime.InteropServices;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;
using static CoreSpec.Native.NativeConstants;

namespace CoreSpec.Tests;

// Start-event fast path, CoreSpec's own WebView2 exclusion and optional recalibration.
public sealed partial class GovernanceEngineTests
{
    private static long JustStarted() => DateTime.UtcNow.ToFileTimeUtc();

    private ProcessEntry Started(uint pid, long ct, string name = Name, uint parent = 0) =>
        Row(pid, ct) with { Name = name, ParentPid = parent };

    [Fact]
    public void StartEventAppliesThePermanentRuleImmediately()
    {
        _config.Rules.Add(Rule() with { AffinityMask = 2, AffinityGroup = 0 });
        Frame(rows: Array.Empty<ProcessEntry>());
        long ct = JustStarted();
        _os.NewProcess = (ct, Exe);
        Engine.OnProcessStarted(205, 9);
        var call = Assert.Single(_os.Calls);
        Assert.Equal((205u, ct, "affinity"), (call.Pid, call.Ct, call.Cmd.Action));
        // An older snapshot without the process must not drop the target, and the next one
        // listing it must not apply the rule again.
        Frame(1000, rows: Array.Empty<ProcessEntry>());
        Frame(1000, rows: new[] { Row(205, ct) });
        Assert.Single(_os.Calls);
    }

    [Fact]
    public void StartEventRetriesQuicklyWhileTheProcessIsYoung()
    {
        _config.Rules.Add(Rule() with { CpuPriority = "idle" });
        Frame(rows: Array.Empty<ProcessEntry>());
        _os.NewProcess = (JustStarted(), Exe);
        _os.Codes[205] = "READBACK_FAILED";
        Engine.OnProcessStarted(205, 9);
        Assert.Single(_os.Calls);
        _os.Codes.Clear();
        SpinWait.SpinUntil(() => _os.Calls.Count >= 2, 3000);
        Assert.Equal(2, _os.Calls.Count);
        Thread.Sleep(600);
        Assert.Equal(2, _os.Calls.Count);
    }

    [Fact]
    public void StartEventIgnoresOldProcessesAndCoreSpecWebView()
    {
        _config.Rules.Add(Rule() with { MatchMode = "wildcard", Pattern = "*", CpuPriority = "idle" });
        Frame(rows: Array.Empty<ProcessEntry>());
        _os.NewProcess = (DateTime.UtcNow.AddSeconds(-30).ToFileTimeUtc(), Exe);
        Engine.OnProcessStarted(205, 9);
        Assert.Empty(_os.Calls);

        string webView = Path.Combine(Path.GetDirectoryName(Exe)!, "msedgewebview2.exe");
        long browser = JustStarted();
        _os.NewProcess = (browser, webView);
        Engine.OnProcessStarted(301, (uint)Environment.ProcessId);
        _os.NewProcess = (browser + 1, webView);
        Engine.OnProcessStarted(302, 301);
        Assert.Empty(_os.Calls);
        // The frame path keeps them excluded before telemetry marks them as owned.
        Frame(1000, rows: new[] { Started(301, browser, "msedgewebview2.exe", (uint)Environment.ProcessId),
            Started(302, browser + 1, "msedgewebview2.exe", 301) });
        Assert.Empty(_os.Calls);
    }

    [Fact]
    public void WebViewNotStartedByCoreSpecIsStillGoverned()
    {
        _config.Rules.Add(Rule() with { MatchMode = "wildcard", Pattern = "*", CpuPriority = "idle" });
        Frame(rows: new[] { Started(401, 42, "msedgewebview2.exe", 77) });
        Assert.Single(_os.Calls);
    }

    [Fact]
    public void RecalibrationIsOffByDefault()
    {
        _config.Rules.Add(Rule() with { AffinityMask = 2, AffinityGroup = 0 });
        Frame();
        _os.States[(101, 42)] = _os.States[(101, 42)] with { AffinityMask = 3 };
        for (int i = 0; i < 4; i++) Frame(60000);
        Assert.Single(_os.Calls);
    }

    [Fact]
    public void RecalibrationReappliesRevertedAffinityAndStopsWhenLocked()
    {
        _config.RecalibrateAffinity = true;
        _config.Rules.Add(Rule() with { AffinityMask = 2, AffinityGroup = 0 });
        Frame();
        Frame(60000);
        Assert.Single(_os.Calls); // unchanged: nothing to fix
        _os.States[(101, 42)] = _os.States[(101, 42)] with { AffinityMask = 3 };
        Frame(60000);
        Assert.Equal(2, _os.Calls.Count);
        Assert.Equal(2UL, _os.States[(101, 42)].AffinityMask);

        _os.States[(101, 42)] = _os.States[(101, 42)] with { AffinityMask = 3 };
        _os.DeniedActions.Add("affinity");
        Frame(60000);
        Assert.Equal(3, _os.Calls.Count);
        Assert.Contains(_log.Query("Always"), e => e.Outcome == "SKIPPED" && e.Detail.Contains("停止校准"));
        for (int i = 0; i < 3; i++) Frame(60000);
        Assert.Equal(3, _os.Calls.Count);
    }

    [Fact]
    public void RecalibrationDoesNotUndoWatchdogCpuSets()
    {
        _config.RecalibrateAffinity = true;
        _os.States[(101, 42)] = new(NORMAL_PRIORITY_CLASS, 3, Array.Empty<uint>(), 2, 3, 5, false, false);
        _config.Rules.Add(Rule() with { CpuSetMode = "p_cores" });
        _config.WatchdogRules.Add(Watch("ecore_cpusets"));
        Frame();
        Frame(2000);
        int watchdog = _os.Calls.FindLastIndex(c => c.Cmd.Action == "sets" && c.Cmd.Sets!.SequenceEqual(new uint[] { 22 }));
        Assert.True(watchdog > 0);
        for (int i = 0; i < 3; i++) Frame(60000);
        Assert.DoesNotContain(_os.Calls.Skip(watchdog + 1), c => c.Cmd.Action == "sets" && c.Cmd.Sets!.SequenceEqual(new uint[] { 11 }));
    }

    [Fact]
    public void PerRuleRecalibrationOverridesGlobalDefault()
    {
        // Global off + per-rule on => recalibrates.
        _config.RecalibrateAffinity = false;
        _config.Rules.Add(Rule("per-on") with { AffinityMask = 2, AffinityGroup = 0, RecalibrateAffinity = true });
        Frame();
        _os.States[(101, 42)] = _os.States[(101, 42)] with { AffinityMask = 3 };
        Frame(60000);
        Frame(60000);
        Assert.Equal(2UL, _os.States[(101, 42)].AffinityMask);
        Assert.Equal(2, _os.Calls.Count);

        // Global on + per-rule off => does not recalibrate.
        _config.RecalibrateAffinity = true;
        _config.Rules[0] = _config.Rules[0] with { RecalibrateAffinity = false };
        Engine.ReloadConfig(_config);
        _os.States[(101, 42)] = _os.States[(101, 42)] with { AffinityMask = 3 };
        Frame(1000);
        int before = _os.Calls.Count;
        _os.States[(101, 42)] = _os.States[(101, 42)] with { AffinityMask = 3 };
        for (int i = 0; i < 3; i++) Frame(60000);
        Assert.Equal(before, _os.Calls.Count);
    }

    [Fact]
    public void NoOpFoldingSkipsRedundantWritesTracksCalibrationAndHandlesEcoPriorityCoupling()
    {
        // 1. Inherited affinity matches target => zero writes, zero action logs, but recalibration & hard->soft restore still work.
        _config.RecalibrateAffinity = true;
        _os.States[(101, 42)] = new(NORMAL_PRIORITY_CLASS, 2, Array.Empty<uint>(), 2, 3, 5, false, false);
        _config.Rules.Add(Rule("inh") with { AffinityMask = 2, AffinityGroup = 0 });
        Frame();
        Assert.Empty(_os.Calls);
        Assert.Empty(_log.Query("Always"));
        // External revert triggers recalibration because AppliedHardAffinityMask was recorded on no-op.
        _os.States[(101, 42)] = _os.States[(101, 42)] with { AffinityMask = 3 };
        Frame(60000);
        Frame(60000);
        Assert.Single(_os.Calls);
        Assert.Equal(2UL, _os.States[(101, 42)].AffinityMask);
        // Hard -> soft switch restores SystemAffinityMask because AppliedRuleId was recorded on no-op.
        var softCfg = _config with { Rules = new() { Rule("inh") with { AffinityMask = null, AffinityGroup = null, CpuSetMode = "p_cores" } } };
        Engine.ReloadConfig(softCfg);
        Assert.Equal(3UL, _os.States[(101, 42)].AffinityMask);

        // 2. EcoMode + CpuPriority coupling: process is already below_normal with Eco=false;
        //    writing EcoMode=true forces IDLE, so CpuPriority=below_normal MUST NOT be folded as no-op!
        _os.Calls.Clear();
        _os.States[(102, 77)] = new(BELOW_NORMAL_PRIORITY_CLASS, 3, Array.Empty<uint>(), 2, 3, 5, false, false);
        var ecoCfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = { Rule("eco") with { EcoMode = true, CpuPriority = "below_normal" } }
        };
        Engine.ReloadConfig(ecoCfg);
        Frame(1000, rows: new[] { Row(102, 77) });
        Assert.Equal(new[] { "eco", "priority" }, _os.Calls.Select(c => c.Cmd.Action).ToArray());
        Assert.Equal(BELOW_NORMAL_PRIORITY_CLASS, _os.States[(102, 77)].PriorityClass);
        Assert.True(_os.States[(102, 77)].EcoMode);
        // Log detail must remain readable and never redacted by GovernanceActionLog.Field.
        var logs = _log.Query("Always");
        Assert.NotEmpty(logs);
        Assert.All(logs, e => Assert.DoesNotContain("[已省略]", e.Detail));
        Assert.Contains(logs, e => e.Detail.Contains("→"));
    }

    [Fact]
    public void DirMatchRespectsDirectoryBoundaryAndPassThroughStopsLowerRules()
    {
        string dir = Path.GetDirectoryName(Exe)!;
        string siblingDir = dir + "2";
        Assert.True(GovernanceStore.IsPathUnderDir(Exe, dir));
        Assert.False(GovernanceStore.IsPathUnderDir(Path.Combine(siblingDir, Name), dir));
        Assert.True(GovernanceStore.IsPathUnderDir(@"D:\Games\a.exe", @"D:\"));
        Assert.False(GovernanceStore.IsPathUnderDir(@"C:\Games\a.exe", @"D:\"));

        // Rule 1: empty whitelist dir rule blocks rule 2 wildcard "*".
        _config.Rules.Add(Rule("allow-dir") with { MatchMode = "dir", Pattern = dir, Note = "允许目录" });
        _config.Rules.Add(Rule("catchall") with { MatchMode = "wildcard", Pattern = "*", AffinityMask = 2, AffinityGroup = 0 });
        Frame(rows: new[] { Row() with { ExePath = Exe } });
        Assert.Empty(_os.Calls);

        // Rule with dir match + action applies normally and logs readable tag without redaction.
        var dirCfg = new GovernanceConfig
        {
            MasterEnabled = true,
            Rules = { Rule("dir-p") with { MatchMode = "dir", Pattern = dir, AffinityMask = 2, AffinityGroup = 0 } }
        };
        Engine.ReloadConfig(dirCfg);
        Frame(1000, rows: new[] { Row() with { ExePath = Exe } });
        Assert.Single(_os.Calls);
        var entry = Assert.Single(_log.Query("Always"));
        Assert.DoesNotContain("[已省略]", entry.Detail);
        Assert.Contains("0x2", entry.Detail);

        // Legacy passThrough JSON field is silently ignored on load and omitted on save/new config.
        string cfgPath = Path.Combine(Path.GetTempPath(), $"corespec-legacy-pt-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(cfgPath, "{\"version\":1,\"masterEnabled\":false,\"rules\":[{\"id\":\"r-old\",\"enabled\":true,\"matchMode\":\"dir\",\"pattern\":\"C:\\\\Windows\",\"passThrough\":true,\"note\":\"系统排除\"}]}");
            var store = new GovernanceStore(cfgPath);
            var loaded = store.Load();
            Assert.Empty(store.LoadIssues);
            Assert.True(GovernanceRuleArbiter.IsWhitelistRule(loaded.Rules[0]));
            store.Save(loaded);
            string savedJson = File.ReadAllText(cfgPath);
            Assert.DoesNotContain("passThrough", savedJson, StringComparison.OrdinalIgnoreCase);

            // Newly created config also omits passThrough entirely.
            string newPath = cfgPath + ".new.json";
            var newStore = new GovernanceStore(newPath);
            newStore.Save(new GovernanceConfig { Rules = { Rule("fresh") } });
            Assert.DoesNotContain("passThrough", File.ReadAllText(newPath), StringComparison.OrdinalIgnoreCase);
            if (File.Exists(newPath)) File.Delete(newPath);
        }
        finally
        {
            if (File.Exists(cfgPath)) File.Delete(cfgPath);
        }
    }

    [Fact]
    public unsafe void LaunchTokenSelectionStaysExactlyMedium()
    {
        Assert.True(Advapi32Api.OpenProcessToken(Kernel32Api.GetCurrentProcess(), TOKEN_QUERY, out var token));
        try
        {
            bool elevated = TokenPrivilegeHelper.IsCurrentProcessElevated();
            Assert.True(ProcessController.VerifyToken(token, exactMedium: false));
            Assert.Equal(!elevated, ProcessController.VerifyToken(token, exactMedium: true));
        }
        finally { Kernel32Api.CloseHandle(token); }
    }
}
