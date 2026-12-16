using CoreSpec.Host;
using Xunit;

namespace CoreSpec.Tests;

public sealed class OffscreenAccessTests
{
    [Theory]
    [InlineData("--uninstall")]
    [InlineData("--task-op=install-elevated-autostart")]
    [InlineData("--apply-update")]
    [InlineData("--cleanup-update-stage=unused")]
    [InlineData("--self-bench=10")]
    [InlineData("--verify-offscreen=other")]
    [InlineData("--observe-idle=invalid")]
    [InlineData("--observe-default-close")]
    [InlineData("--observe-tray-release")]
    public void DiagnosticMode_RejectsCompetingActionsBeforeDispatch(string extra)
    {
        string[] args = { extra, "--verify-offscreen=example" };
        Assert.True(DiagnosticRun.Requested(args));
        Assert.Null(DiagnosticRun.Parse(args));
    }

    [Fact]
    public void DiagnosticOptions_DoNotFallbackToOrdinaryLaunch()
    {
        Assert.False(DiagnosticRun.Requested(new[] { "--minimized", "--no-uac" }));
        foreach (var item in new[] { "--verify-offscreen=  ", "--verify-offscreen", "--self-bench=bad",
                                     "--observe-idle=30", "--test-target", "--TEST-TARGET=retired" })
        {
            Assert.True(DiagnosticRun.Requested(new[] { item }));
            Assert.Null(DiagnosticRun.Parse(new[] { item }));
        }
        var normal = DiagnosticRun.Parse(new[] { "--verify-offscreen=qa", "--test-target=unused", "--observe-idle=0" });
        Assert.Equal("qa", normal?.Directory);
        var live = DiagnosticRun.Parse(new[] { "--VERIFY-OFFSCREEN=qa", "--residency-cycles=20", "--observe-console=30" });
        Assert.Equal(20, live?.Cycles);
        Assert.Equal(30, live?.ConsoleSeconds);
        Assert.False(live?.ObserveDefaultClose);
        var defaults = DiagnosticRun.Parse(new[] { "--verify-offscreen=qa", "--residency-cycles=1", "--observe-default-close" });
        Assert.True(defaults?.ObserveDefaultClose);
        const string tray = "--observe-tray-release", output = "--verify-offscreen=qa", one = "--residency-cycles=1";
        var kept = DiagnosticRun.Parse(new[] { output, one, tray });
        Assert.True(kept?.ObserveTrayRelease);
        Assert.Equal(500, kept?.IntervalMs);
        Assert.Null(DiagnosticRun.Parse(new[] { output, tray, "--residency-cycles=20" }));
        Assert.Null(DiagnosticRun.Parse(new[] { output, one, tray, "--observe-default-close" }));
        Assert.Null(DiagnosticRun.Parse(new[] { output, one, tray, "--console-interval=250" }));
        Assert.Null(DiagnosticRun.Parse(new[] { output, one, tray, "--task-op=install" }));
        Assert.Null(DiagnosticRun.Parse(new[] { output, one, tray + "=true" }));
        var bench = DiagnosticRun.Parse(new[] { "--self-bench=35", "--warm-exit", "--out=qa.json" });
        Assert.Equal(35, bench?.BenchSeconds);
        Assert.True(bench?.WarmExit);
        Assert.Equal("qa.json", bench?.Output);
    }

    [Fact]
    public void VerificationBundle_IsNotPublishedToBrowser()
    {
        var assets = new EmbeddedAssetStore();
        var main = assets.ReadUtf8("app.js");
        Assert.NotNull(main);
        Assert.DoesNotContain("__coreSpecTest", main);
        Assert.DoesNotContain("__corespecVerify", main);
        Assert.DoesNotContain("__coreSpecLiveStats", main);
        Assert.Null(assets.ReadUtf8("console-verification.js"));
        Assert.Null(assets.ReadUtf8("verification/console-verification.js"));
        Assert.Contains("__coreSpecTest", OffscreenVerification.ReadScript());
    }

    [Theory]
    [InlineData("https://corespec.localhost/", true)]
    [InlineData("https://CORESPEC.localhost:443/index.html", true)]
    [InlineData("https://corespec.localhost:8443/index.html", false)]
    [InlineData("https://name@corespec.localhost/index.html", false)]
    [InlineData("https://corespec.localhost/app.js", false)]
    [InlineData("http://corespec.localhost/", false)]
    [InlineData("https://other.localhost/index.html", false)]
    [InlineData(null, false)]
    public void TrustedPageMatchesOriginAndPath(string? address, bool trusted) =>
        Assert.Equal(trusted, MainConsoleHost.IsConsolePage(address));

    [Fact]
    public void NoTargetMeansNoControlOrExternalChanges()
    {
        foreach (var command in new[]
        {
            "process.setEcoMode", "process.setAffinity", "process.setPriority", "process.suspend",
            "process.resume", "process.resumeAllLedger", "proc.terminateTree", "process.terminate",
            "app.relaunchElevated", "startup.toggle", "autostart.set", "governance.setPowerPlan",
            "governance.restoreProBalanceNow", "service.start", "process.openLocation",
            "update.apply", "dialog.pickExecutable", "dialog.pickFolder", "cache.clear", "new.action"
        })
            Assert.False(OffscreenVerification.Allows(command, null, 123, 123456789012345678));
    }
}
