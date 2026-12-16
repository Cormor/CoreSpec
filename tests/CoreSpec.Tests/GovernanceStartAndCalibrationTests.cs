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
