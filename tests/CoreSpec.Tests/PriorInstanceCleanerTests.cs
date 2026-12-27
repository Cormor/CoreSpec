using CoreSpec.Control;
using CoreSpec.Host;
using Xunit;

namespace CoreSpec.Tests;

public class PriorInstanceCleanerTests
{
    [Fact]
    public void AutoElevateEvaluator_ExemptsReplaceFlag()
    {
        Assert.True(AutoElevateEvaluator.HasExemptArgument(new[] { "--replace" }));
        Assert.True(AutoElevateEvaluator.HasExemptArgument(new[] { "--REPLACE", "--minimized" }));
        Assert.False(AutoElevateEvaluator.ShouldAutoElevate(
            autoElevateOnManualLaunch: true,
            capability: ElevationCapability.CanElevateSameUser,
            isUserInteractive: true,
            args: new[] { "--replace" }));
    }

    [Fact]
    public void SingleInstanceManager_AllowsPing_AndSecondaryDoesNotPinMutexAfterPrimaryExits()
    {
        Assert.True(SingleInstanceManager.IsAllowedCommand(SingleInstanceManager.CmdPing));
        Assert.True(SingleInstanceManager.IsAllowedCommand("PING"));

        var scope = Guid.NewGuid();
        var primary = SingleInstanceManager.CreateIsolatedForTest(scope);
        Assert.True(primary.IsPrimary);

        // Keep secondary alive without disposing yet; it MUST NOT hold an open mutex handle.
        using var secondary = SingleInstanceManager.CreateIsolatedForTest(scope);
        Assert.False(secondary.IsPrimary);

        primary.Dispose();

        // A new candidate must immediately become primary even while `secondary` is still alive.
        using var replacement = SingleInstanceManager.CreateIsolatedForTest(scope);
        Assert.True(replacement.IsPrimary);
    }

    [Fact]
    public void ExcludedAndWorkerCommandLines_AreClassifiedAccurately()
    {
        Assert.True(PriorInstanceCleaner.IsExcludedCommandLine("\"C:\\CoreSpec.exe\" --verify-offscreen=E:\\out"));
        Assert.True(PriorInstanceCleaner.IsExcludedCommandLine("CoreSpec.exe --self-bench=35 --warm-exit"));
        Assert.True(PriorInstanceCleaner.IsExcludedCommandLine("CoreSpec.exe --verify-dummy-target --seconds=10"));
        Assert.True(PriorInstanceCleaner.IsExcludedCommandLine("CoreSpec.exe --apply-update --target=C:\\CoreSpec.exe"));
        Assert.True(PriorInstanceCleaner.IsExcludedCommandLine("CoreSpec.exe --task-op=install-elevated-autostart"));
        Assert.True(PriorInstanceCleaner.IsExcludedCommandLine("CoreSpec.exe --uninstall --no-uac"));

        Assert.False(PriorInstanceCleaner.IsExcludedCommandLine("\"C:\\CoreSpec.exe\" --minimized"));
        Assert.False(PriorInstanceCleaner.IsExcludedCommandLine("\"C:\\CoreSpec.exe\" --replace"));
        Assert.False(PriorInstanceCleaner.IsExcludedCommandLine("\"C:\\CoreSpec.exe\""));

        Assert.True(PriorInstanceCleaner.IsNvmlWorkerCommandLine("\"C:\\CoreSpec.exe\" --nvml-worker"));
        Assert.False(PriorInstanceCleaner.IsNvmlWorkerCommandLine("\"C:\\CoreSpec.exe\" --minimized"));
    }

    [Fact]
    public void WebView2UserDataDirMatching_CoversEbWebViewSubdirAndRejectsForeignDirs()
    {
        var allowed = new[]
        {
            @"C:\Users\alice\AppData\Local\Lixing\CoreSpec\WebView2",
            @"C:\Users\alice\AppData\Local\Lixing\CoreSpec\WebView2-Elevated\"
        };

        // Quoted EBWebView subdir
        Assert.True(PriorInstanceCleaner.IsCoreSpecWebViewCommandLine(
            "\"C:\\Program Files (x86)\\Microsoft\\EdgeWebView\\msedgewebview2.exe\" --embedded-browser-webview=1 --user-data-dir=\"C:\\Users\\alice\\AppData\\Local\\Lixing\\CoreSpec\\WebView2\\EBWebView\" --type=browser",
            allowed));

        // Elevated exact dir with trailing slash and different casing
        Assert.True(PriorInstanceCleaner.IsCoreSpecWebViewCommandLine(
            "msedgewebview2.exe --user-data-dir=c:\\users\\alice\\appdata\\local\\lixing\\corespec\\webview2-elevated\\EBWebView\\",
            allowed));

        // Sibling prefix directory MUST be rejected
        Assert.False(PriorInstanceCleaner.IsCoreSpecWebViewCommandLine(
            "msedgewebview2.exe --user-data-dir=\"C:\\Users\\alice\\AppData\\Local\\Lixing\\CoreSpec\\WebView2Other\\EBWebView\"",
            allowed));

        // Offscreen verification isolated dir MUST be rejected
        Assert.False(PriorInstanceCleaner.IsCoreSpecWebViewCommandLine(
            "msedgewebview2.exe --user-data-dir=\"E:\\AI\\offscreen\\webview2\\EBWebView\"",
            allowed));

        // Regular Edge browser profile MUST be rejected
        Assert.False(PriorInstanceCleaner.IsCoreSpecWebViewCommandLine(
            "msedge.exe --user-data-dir=\"C:\\Users\\alice\\AppData\\Local\\Microsoft\\Edge\\User Data\"",
            allowed));
    }

    [Fact]
    public void BuildCleanupPlan_BindsFullMultiLevelDescendantTree_RespectsCreateTimeAndColdStartAndIl()
    {
        long now = DateTime.UtcNow.ToFileTimeUtc();
        long oldPrimaryCt = now - TimeSpan.FromMinutes(10).Ticks;
        long browserRootCt = oldPrimaryCt + 1000;
        long rendererCt = browserRootCt + 1000;
        long nvmlCt = oldPrimaryCt + 2000;
        long olderReusedChildCt = oldPrimaryCt - 5000; // Predates parent -> PID reuse guard!
        long orphanBrowserCt = now - TimeSpan.FromMinutes(5).Ticks;
        long orphanRendererCt = orphanBrowserCt + 500;

        var rows = new List<PriorProcessSnapshotRow>
        {
            new(100, 10, oldPrimaryCt, 1, "CoreSpec.exe"),
            new(101, 100, browserRootCt, 1, "msedgewebview2.exe"),
            new(102, 101, rendererCt, 1, "msedgewebview2.exe"),       // No --user-data-dir, grandchild!
            new(103, 100, nvmlCt, 1, "CoreSpec.exe"),                 // --nvml-worker child
            new(104, 100, olderReusedChildCt, 1, "msedgewebview2.exe"), // Older than parent -> MUST NOT kill
            new(200, 9999, orphanBrowserCt, 1, "msedgewebview2.exe"), // Dead parent 9999, CoreSpec UDF
            new(201, 200, orphanRendererCt, 1, "msedgewebview2.exe"), // Grandchild of orphan UDF browser
            new(300, 10, oldPrimaryCt, 1, "CoreSpec.exe"),            // High-IL AccessDenied CoreSpec
            new(400, 10, oldPrimaryCt, 1, "CoreSpec.exe"),            // Excluded --verify-offscreen
        };

        var classified = new Dictionary<uint, PriorCandidateInfo>
        {
            [100] = new(rows[0], PriorCandidateRole.OldPrimary, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false),
            [101] = new(rows[1], PriorCandidateRole.WebView2, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: true, IsExcludedUtility: false),
            [102] = new(rows[2], PriorCandidateRole.WebView2, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false),
            [103] = new(rows[3], PriorCandidateRole.NvmlWorker, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false),
            [104] = new(rows[4], PriorCandidateRole.WebView2, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false),
            [200] = new(rows[5], PriorCandidateRole.WebView2, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: true, IsExcludedUtility: false),
            [201] = new(rows[6], PriorCandidateRole.WebView2, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false),
            [300] = new(rows[7], PriorCandidateRole.AccessDeniedCoreSpec, SameUser: false, IsHighIlOrAbove: true, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false),
            [400] = new(rows[8], PriorCandidateRole.Ignore, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: true),
        };

        // FullReplace with complete snapshot
        var plan = PriorInstanceCleaner.BuildCleanupPlan(
            rows, snapshotComplete: true, classified,
            new PriorCleanOptions(PriorCleanMode.FullReplace),
            selfPid: 500, nowFileTimeUtc: now);

        Assert.False(plan.ColdStartInProgress);
        Assert.Equal(new uint[] { 100 }, plan.Primaries.Select(r => r.Pid).ToArray());
        Assert.Equal(new uint[] { 300 }, plan.AccessDeniedPids.ToArray());

        var childPids = plan.Children.Select(r => r.Pid).OrderBy(x => x).ToArray();
        Assert.Equal(new uint[] { 101, 102, 103, 200, 201 }, childPids);
        Assert.DoesNotContain(104u, childPids); // PID reuse protected
        Assert.DoesNotContain(400u, childPids); // Excluded utility protected

        // Incomplete snapshot MUST NOT classify orphans (200/201 skipped), still binds 100's direct tree
        var incompletePlan = PriorInstanceCleaner.BuildCleanupPlan(
            rows, snapshotComplete: false, classified,
            new PriorCleanOptions(PriorCleanMode.FullReplace),
            selfPid: 500, nowFileTimeUtc: now);
        var incompleteChildPids = incompletePlan.Children.Select(r => r.Pid).OrderBy(x => x).ToArray();
        Assert.Equal(new uint[] { 101, 102, 103 }, incompleteChildPids);

        // Cold-start grace (<5s): must NOT kill
        var coldRows = new List<PriorProcessSnapshotRow>
        {
            new(100, 10, now - TimeSpan.FromSeconds(2).Ticks, 1, "CoreSpec.exe")
        };
        var coldClassified = new Dictionary<uint, PriorCandidateInfo>
        {
            [100] = new(coldRows[0], PriorCandidateRole.OldPrimary, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false)
        };
        var coldPlan = PriorInstanceCleaner.BuildCleanupPlan(
            coldRows, snapshotComplete: true, coldClassified,
            new PriorCleanOptions(PriorCleanMode.FullReplace, RespectColdStartGrace: true),
            selfPid: 500, nowFileTimeUtc: now);
        Assert.True(coldPlan.ColdStartInProgress);
        Assert.Empty(coldPlan.Primaries);

        // OnlyMediumIl skips High-IL primary
        var highIlClassified = new Dictionary<uint, PriorCandidateInfo>
        {
            [100] = new(rows[0], PriorCandidateRole.OldPrimary, SameUser: true, IsHighIlOrAbove: true, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false)
        };
        var highIlPlan = PriorInstanceCleaner.BuildCleanupPlan(
            rows, snapshotComplete: true, highIlClassified,
            new PriorCleanOptions(PriorCleanMode.FullReplace, OnlyMediumIl: true),
            selfPid: 500, nowFileTimeUtc: now);
        Assert.Empty(highIlPlan.Primaries);
    }

    [Fact]
    public void TerminateVerified_RejectsWrongCreateTimeAndSelf_AndTerminatesIsolatedDummyTarget()
    {
        // Self PID must always be rejected
        Assert.Equal(
            PriorInstanceCleaner.TerminateOutcome.MismatchOrFailed,
            PriorInstanceCleaner.TerminateVerified((uint)Environment.ProcessId, 12345, 500));

        // Non-CoreSpec executable MUST fail PE identity check
        string testTargetExe = Path.Combine(AppContext.BaseDirectory, "CoreSpec.TestTarget.exe");
        string coreSpecExe = Path.Combine(AppContext.BaseDirectory, "CoreSpec.exe");
        Assert.True(File.Exists(testTargetExe), $"Missing {testTargetExe}");
        Assert.False(PriorInstanceCleaner.IsCoreSpecExecutableImage(testTargetExe));
        if (File.Exists(coreSpecExe))
        {
            Assert.True(PriorInstanceCleaner.IsCoreSpecExecutableImage(coreSpecExe));
        }

        // Launch isolated harmless dummy target bound to a KILL_ON_JOB_CLOSE Job Object
        IntPtr job = CoreSpec.Native.Kernel32Api.CreateJobObjectW(IntPtr.Zero, null);
        Assert.NotEqual(IntPtr.Zero, job);
        try
        {
            var info = new CoreSpec.Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new CoreSpec.Native.JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = CoreSpec.Native.NativeConstants.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                }
            };
            int len = System.Runtime.InteropServices.Marshal.SizeOf<CoreSpec.Native.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            Assert.True(CoreSpec.Native.Kernel32Api.SetInformationJobObject(
                job, CoreSpec.Native.NativeConstants.JobObjectExtendedLimitInformation, ref info, (uint)len));

            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(testTargetExe)
            {
                Arguments = "--seconds 30",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            Assert.NotNull(proc);
            Assert.True(CoreSpec.Native.Kernel32Api.AssignProcessToJobObject(job, proc!.Handle));

            Assert.True(CoreSpec.Native.Kernel32Api.GetProcessTimes(proc.Handle, out var ftCreate, out _, out _, out _));
            long realCt = ftCreate.ToInt64();
            Assert.True(realCt > 0);

            // Wrong CreateTime MUST NOT kill the process
            var wrongOutcome = PriorInstanceCleaner.TerminateVerified((uint)proc.Id, realCt + 1, 500);
            Assert.Equal(PriorInstanceCleaner.TerminateOutcome.MismatchOrFailed, wrongOutcome);
            Assert.False(proc.HasExited);

            // Exact (PID, CreateTime) MUST terminate cleanly
            var okOutcome = PriorInstanceCleaner.TerminateVerified((uint)proc.Id, realCt, 3000);
            Assert.Equal(PriorInstanceCleaner.TerminateOutcome.Terminated, okOutcome);
            Assert.True(proc.WaitForExit(2000));
        }
        finally
        {
            CoreSpec.Native.Kernel32Api.CloseHandle(job);
        }
    }

    [Fact]
    public void PlanFollowUpSweep_ProtectsHealthyPeerNonOrphanWebView2_AndRespectsOnlyMediumIl()
    {
        var healthyPeer = new PriorProcessSnapshotRow(2000, 100, 5000, 1, "CoreSpec.exe");
        var healthyPeerWv = new PriorProcessSnapshotRow(2001, 2000, 5100, 1, "msedgewebview2.exe");
        var healthyPeerWvRenderer = new PriorProcessSnapshotRow(2002, 2001, 5200, 1, "msedgewebview2.exe");
        var orphanHighIlWv = new PriorProcessSnapshotRow(3001, 9999, 5100, 1, "msedgewebview2.exe");
        var orphanMedIlWv = new PriorProcessSnapshotRow(3002, 9999, 5100, 1, "msedgewebview2.exe");
        var raceSpawnedChild = new PriorProcessSnapshotRow(4001, 1500, 2500, 1, "msedgewebview2.exe");

        var s2 = new[] { healthyPeer, healthyPeerWv, healthyPeerWvRenderer, orphanHighIlWv, orphanMedIlWv, raceSpawnedChild };
        var s2Classified = new Dictionary<uint, PriorCandidateInfo>
        {
            [healthyPeer.Pid] = new(healthyPeer, PriorCandidateRole.OldPrimary, SameUser: true, IsHighIlOrAbove: true, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false),
            [healthyPeerWv.Pid] = new(healthyPeerWv, PriorCandidateRole.WebView2, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: true, IsExcludedUtility: false),
            [healthyPeerWvRenderer.Pid] = new(healthyPeerWvRenderer, PriorCandidateRole.WebView2, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false),
            [orphanHighIlWv.Pid] = new(orphanHighIlWv, PriorCandidateRole.WebView2, SameUser: true, IsHighIlOrAbove: true, MatchesCoreSpecWebViewUdf: true, IsExcludedUtility: false),
            [orphanMedIlWv.Pid] = new(orphanMedIlWv, PriorCandidateRole.WebView2, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: true, IsExcludedUtility: false),
            [raceSpawnedChild.Pid] = new(raceSpawnedChild, PriorCandidateRole.WebView2, SameUser: true, IsHighIlOrAbove: false, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false)
        };
        var killedParents = new Dictionary<uint, long> { [1500] = 2000 };

        var opts = new PriorCleanOptions(PriorCleanMode.FullReplace, OnlyMediumIl: true);
        var sweep = PriorInstanceCleaner.PlanFollowUpSweep(s2, s2Complete: true, s2Classified, killedParents, selfPid: 8888, opts);
        var pids = sweep.Select(r => r.Pid).ToHashSet();

        // Healthy peer's non-orphan WebView2 tree MUST NEVER be killed
        Assert.DoesNotContain(healthyPeerWv.Pid, pids);
        Assert.DoesNotContain(healthyPeerWvRenderer.Pid, pids);
        // High-IL orphan WebView2 MUST be skipped when OnlyMediumIl=true
        Assert.DoesNotContain(orphanHighIlWv.Pid, pids);
        // True Medium-IL orphan & race-spawned child of killed parent MUST be swept
        Assert.Contains(orphanMedIlWv.Pid, pids);
        Assert.Contains(raceSpawnedChild.Pid, pids);
    }
}
