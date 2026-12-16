using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Xml.Linq;
using CoreSpec.Control;
using CoreSpec.Native;
using Xunit;
using Xunit.Abstractions;

namespace CoreSpec.Tests;

[Collection("WinForms UI")]
public class ElevationAndAutoStartTests
{
    private const string ValidTestSid = "S-1-5-21-1234567890-2345678901-3456789012-1001";
    private const string OtherTestSid = "S-1-5-21-1234567890-2345678901-3456789012-500";
    private readonly ITestOutputHelper _output;

    public ElevationAndAutoStartTests(ITestOutputHelper output)
    {
        _output = output;
    }

    // ==================== 1. Task XML Hard Params, XML Escaping, SDDL Audit ====================

    [Fact]
    public void TaskXmlBuilder_EnforcesHardParameters_And_LogonTriggerXsdOrder()
    {
        string xml = ElevatedAutoStartTaskXmlBuilder.BuildTaskXml(
            @"C:\Program Files\核鉴 CoreSpec\App & Tools\CoreSpec.exe",
            ValidTestSid);

        XNamespace ns = ElevatedAutoStartTaskXmlBuilder.TaskNamespace;
        XDocument doc = XDocument.Parse(xml);
        XElement root = doc.Root!;

        XElement logon = root.Element(ns + "Triggers")!.Element(ns + "LogonTrigger")!;
        var logonChildNames = logon.Elements().Select(e => e.Name.LocalName).ToArray();
        Assert.Equal(new[] { "Enabled", "UserId" }, logonChildNames);
        Assert.Equal("true", logon.Element(ns + "Enabled")!.Value);
        Assert.Equal(ValidTestSid, logon.Element(ns + "UserId")!.Value);

        XElement principal = root.Element(ns + "Principals")!.Element(ns + "Principal")!;
        Assert.Equal("InteractiveToken", principal.Element(ns + "LogonType")!.Value);
        Assert.Equal("HighestAvailable", principal.Element(ns + "RunLevel")!.Value);
        Assert.Equal(ValidTestSid, principal.Element(ns + "UserId")!.Value);

        XElement settings = root.Element(ns + "Settings")!;
        Assert.Equal("IgnoreNew", settings.Element(ns + "MultipleInstancesPolicy")!.Value);
        Assert.Equal("false", settings.Element(ns + "DisallowStartIfOnBatteries")!.Value);
        Assert.Equal("false", settings.Element(ns + "StopIfGoingOnBatteries")!.Value);
        Assert.Equal("false", settings.Element(ns + "AllowHardTerminate")!.Value);
        Assert.Equal("false", settings.Element(ns + "AllowStartOnDemand")!.Value);
        Assert.Equal("PT0S", settings.Element(ns + "ExecutionTimeLimit")!.Value);
        Assert.Equal("4", settings.Element(ns + "Priority")!.Value);

        XElement actions = root.Element(ns + "Actions")!;
        Assert.Equal("Author", actions.Attribute("Context")!.Value);
        Assert.Equal(ElevatedAutoStartTaskXmlBuilder.TaskArguments, actions.Element(ns + "Exec")!.Element(ns + "Arguments")!.Value);
    }

    [Theory]
    [InlineData(@"C:\Apps\A&B\Core'Spec""<v1>\核鉴\CoreSpec.exe")]
    [InlineData(@"D:\中文目录\Test & <One>\CoreSpec.exe")]
    public void TaskXmlBuilder_EscapesXmlMetacharactersAndChinesePaths_RoundTripsCleanly(string rawExePath)
    {
        string xml = ElevatedAutoStartTaskXmlBuilder.BuildTaskXml(rawExePath, ValidTestSid);
        Assert.True(ElevatedAutoStartTaskXmlBuilder.TryParseTaskExec(xml, out string parsedCmd, out string parsedArgs));
        Assert.Equal(rawExePath, parsedCmd);
        Assert.Equal(ElevatedAutoStartTaskXmlBuilder.TaskArguments, parsedArgs);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"relative\CoreSpec.exe")]
    [InlineData(@"C:\Apps\..\Evil\CoreSpec.exe")]
    [InlineData("C:\\Apps\\Bad\nPath\\CoreSpec.exe")]
    [InlineData("C:\\Apps\\Bad\0Path\\CoreSpec.exe")]
    public void TaskXmlBuilder_RejectsUnsafeOrMalformedExecutablePaths(string badPath)
    {
        Assert.Throws<ArgumentException>(() => ElevatedAutoStartTaskXmlBuilder.ValidateExecutablePath(badPath));
        Assert.Throws<ArgumentException>(() => ElevatedAutoStartTaskXmlBuilder.BuildTaskXml(badPath, ValidTestSid));
    }

    [Fact]
    public void TaskSddl_And_FolderSddl_DisallowNonAdminWriteExecuteAndEveryone()
    {
        string taskSddl = ElevatedAutoStartTaskXmlBuilder.BuildTaskSddl(ValidTestSid);
        Assert.Equal($"D:PAI(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;{ValidTestSid})", taskSddl);
        Assert.DoesNotContain($"FX;;;{ValidTestSid}", taskSddl, StringComparison.Ordinal);
        Assert.DoesNotContain($"FW;;;{ValidTestSid}", taskSddl, StringComparison.Ordinal);
        Assert.DoesNotContain(";WD)", taskSddl, StringComparison.Ordinal);
        Assert.DoesNotContain(";BU)", taskSddl, StringComparison.Ordinal);

        string folderSddl = ElevatedAutoStartTaskXmlBuilder.FolderSddl;
        Assert.Equal("D:PAI(A;CI;FA;;;SY)(A;CI;FA;;;BA)(A;CI;FR;;;AU)", folderSddl);
        Assert.DoesNotContain(";WD)", folderSddl, StringComparison.Ordinal);
        Assert.DoesNotContain(";BU)", folderSddl, StringComparison.Ordinal);
        Assert.DoesNotContain("FA;;;AU", folderSddl, StringComparison.Ordinal);
        Assert.DoesNotContain("FW;;;AU", folderSddl, StringComparison.Ordinal);
        Assert.DoesNotContain("FX;;;AU", folderSddl, StringComparison.Ordinal);
    }

    // ==================== 2. AutoStartManager 6-Edge Transitions & Sanitized DTO ====================

    private sealed class FakeStandardStore : IStandardAutoStartStore
    {
        public string? Command { get; set; }
        public bool FailNextDelete { get; set; }

        public (bool Exists, string? Command) Read() =>
            (!string.IsNullOrWhiteSpace(Command), Command);

        public ControlActionResult Write(string command)
        {
            Command = command;
            return ControlActionResult.Success("ok");
        }

        public ControlActionResult Delete()
        {
            if (FailNextDelete)
            {
                FailNextDelete = false;
                return ControlActionResult.Fail("DELETE_FAIL", 5, "清理失败");
            }
            Command = null;
            return ControlActionResult.Success("ok");
        }
    }

    private sealed class FakeElevatedStoreAndRunner : IElevatedTaskStore, IElevatedTaskOpRunner
    {
        public Action? BeforeInstall { get; set; }
        public bool Exists { get; set; }
        public bool Enabled { get; set; } = true;
        public string? Command { get; set; }
        public bool SimulateUacCancelOnInstall { get; set; }
        public bool SimulateUacCancelOnRemove { get; set; }
        public int InstallCalls { get; private set; }
        public int RemoveCalls { get; private set; }

        public ElevatedTaskInfo Query(string userSid) =>
            Exists
                ? new ElevatedTaskInfo(true, Enabled, Command, ElevatedAutoStartTaskXmlBuilder.TaskArguments,
                    ElevatedAutoStartTaskXmlBuilder.BuildTaskSddl(userSid), 3)
                : new ElevatedTaskInfo(false, false, null, null, null, 0);

        public ControlActionResult Install(string userSid, string exePath)
        {
            InstallCalls++;
            BeforeInstall?.Invoke();
            if (SimulateUacCancelOnInstall)
                return ControlActionResult.Fail("UAC_CANCELLED", 1223, "已取消权限确认");
            Exists = true;
            Enabled = true;
            Command = exePath;
            return ControlActionResult.Success("ok");
        }

        public ControlActionResult Remove(string userSid)
        {
            RemoveCalls++;
            if (SimulateUacCancelOnRemove)
                return ControlActionResult.Fail("UAC_CANCELLED", 1223, "已取消权限确认");
            Exists = false;
            Command = null;
            return ControlActionResult.Success("ok");
        }
    }

    // Only fake stores and a controlled barrier: no registry, COM or UAC.
    internal sealed class DelayedAutoStart : IDisposable
    {
        private readonly FakeElevatedStoreAndRunner _runner = new();
        private readonly TaskCompletionSource<bool> _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _resume = new();
        internal AutoStartManager Manager { get; }
        internal int InstallCalls => _runner.InstallCalls;

        internal DelayedAutoStart(bool cancel = false, bool fail = false)
        {
            _runner.SimulateUacCancelOnInstall = cancel;
            _runner.BeforeInstall = () =>
            {
                _entered.TrySetResult(true);
                if (!_resume.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException("fake install blocked");
                if (fail) throw new IOException("fake write failure");
            };
            Manager = new AutoStartManager(new FakeStandardStore(), _runner, _runner,
                () => ElevationCapability.CanElevateSameUser, () => ValidTestSid, _ => true);
        }

        internal Task WaitForWriteAsync() => _entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        internal void Resume() => _resume.Set();
        public void Dispose()
        {
            _resume.Set();
            _resume.Dispose();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AutoStartWriteIsSingleFlightWithoutBlockingReads(bool cancel, bool fail)
    {
        using var gate = new DelayedAutoStart(cancel, fail);
        var manager = gate.Manager;
        var first = manager.SetModeAsync("elevated");
        try
        {
            await gate.WaitForWriteAsync();
            var duplicate = manager.SetModeAsync("elevated");
            Assert.True(duplicate.IsCompletedSuccessfully);
            Assert.Equal("AUTOSTART_BUSY", (await duplicate).ErrorCode);
            var other = manager.SetEnabled(false);
            Assert.Equal("AUTOSTART_BUSY", other.ErrorCode);
            Assert.Null(other.Data);
            Assert.Equal("off", manager.GetStatus().Mode);
            Assert.Equal(1, gate.InstallCalls);
        }
        finally { gate.Resume(); }
        if (fail) await Assert.ThrowsAsync<IOException>(() => first);
        else Assert.Equal(cancel ? "UAC_CANCELLED" : "OK", (await first).ErrorCode);
        Assert.True(manager.SetMode("off").Ok);
        Assert.Equal(1, gate.InstallCalls);
    }

    [Fact]
    public void AutoStartManager_AllSixStateTransitions_EnforceMutualExclusion()
    {
        const string exePath = @"C:\Program Files\CoreSpec\CoreSpec.exe";
        var std = new FakeStandardStore();
        var elev = new FakeElevatedStoreAndRunner();
        var mgr = new AutoStartManager(
            std, elev, elev,
            () => ElevationCapability.CanElevateSameUser,
            () => ValidTestSid,
            _ => true);

        // Initial: off
        Assert.Equal("off", mgr.GetStatus(exePath).Mode);

        // 1. off -> standard
        var r1 = mgr.SetMode("standard", overrideExePath: exePath);
        Assert.True(r1.Ok, r1.Message);
        var s1 = mgr.GetStatus(exePath);
        Assert.Equal("standard", s1.Mode);
        Assert.True(s1.Enabled);
        Assert.False(s1.HasConflict);
        Assert.NotNull(std.Command);
        Assert.False(elev.Exists);

        // 2. standard -> elevated (must clean std after install)
        var r2 = mgr.SetMode("elevated", overrideExePath: exePath);
        Assert.True(r2.Ok, r2.Message);
        var s2 = mgr.GetStatus(exePath);
        Assert.Equal("elevated", s2.Mode);
        Assert.True(s2.Enabled);
        Assert.False(s2.HasConflict);
        Assert.Null(std.Command);
        Assert.True(elev.Exists);

        // 3. elevated -> standard (must remove elevated first, then write std)
        var r3 = mgr.SetMode("standard", overrideExePath: exePath);
        Assert.True(r3.Ok, r3.Message);
        var s3 = mgr.GetStatus(exePath);
        Assert.Equal("standard", s3.Mode);
        Assert.False(s3.HasConflict);
        Assert.NotNull(std.Command);
        Assert.False(elev.Exists);

        // 4. standard -> off
        var r4 = mgr.SetMode("off", overrideExePath: exePath);
        Assert.True(r4.Ok, r4.Message);
        var s4 = mgr.GetStatus(exePath);
        Assert.Equal("off", s4.Mode);
        Assert.False(s4.Enabled);
        Assert.Null(std.Command);
        Assert.False(elev.Exists);

        // 5. off -> elevated
        var r5 = mgr.SetMode("elevated", overrideExePath: exePath);
        Assert.True(r5.Ok, r5.Message);
        Assert.Equal("elevated", mgr.GetStatus(exePath).Mode);

        // 6. elevated -> off
        var r6 = mgr.SetMode("off", overrideExePath: exePath);
        Assert.True(r6.Ok, r6.Message);
        Assert.Equal("off", mgr.GetStatus(exePath).Mode);
        Assert.False(elev.Exists);
    }

    [Fact]
    public void AutoStartManager_UacCancelRollback_HasConflict_PathDrift_And_DtoSanitization()
    {
        const string exeA = @"C:\Apps\CoreSpec\v1\CoreSpec.exe";
        const string exeB = @"C:\Program Files\CoreSpec\CoreSpec.exe";
        var std = new FakeStandardStore { Command = AutoStartManager.BuildCommand(exeA) };
        var elev = new FakeElevatedStoreAndRunner();
        var mgr = new AutoStartManager(
            std, elev, elev,
            () => ElevationCapability.CanElevateSameUser,
            () => ValidTestSid,
            path => string.Equals(path, exeA, StringComparison.OrdinalIgnoreCase));

        // Path drift detection when running from exeB while registered at exeA
        var driftStatus = mgr.GetStatus(exeB);
        Assert.Equal("standard", driftStatus.Mode);
        Assert.False(driftStatus.PathMatches);
        Assert.True(driftStatus.RegisteredFileExists);
        Assert.False(string.IsNullOrWhiteSpace(driftStatus.RegisteredDirHint));

        // UAC cancel on standard -> elevated leaves standard intact (zero dual-start, zero loss)
        elev.SimulateUacCancelOnInstall = true;
        var cancel1 = mgr.SetMode("elevated", overrideExePath: exeB);
        Assert.False(cancel1.Ok);
        Assert.Equal("UAC_CANCELLED", cancel1.ErrorCode);
        Assert.Equal("standard", mgr.GetStatus(exeB).Mode);
        Assert.False(elev.Exists);
        Assert.NotNull(std.Command);

        // UAC cancel on elevated -> standard removes elevated FIRST, so if cancelled HKCU Run stays unwritten
        elev.SimulateUacCancelOnInstall = false;
        elev.Exists = true;
        elev.Command = exeB;
        std.Command = null;
        elev.SimulateUacCancelOnRemove = true;
        var cancel2 = mgr.SetMode("standard", overrideExePath: exeB);
        Assert.False(cancel2.Ok);
        Assert.Equal("UAC_CANCELLED", cancel2.ErrorCode);
        Assert.Null(std.Command);
        Assert.True(elev.Exists);

        // HasConflict=true when both std and elevated exist simultaneously
        std.Command = AutoStartManager.BuildCommand(exeA);
        var conflictStatus = mgr.GetStatus(exeB);
        Assert.True(conflictStatus.HasConflict);
        Assert.Equal("elevated", conflictStatus.Mode);

        // Sanitized ToClientDto() exposes NO raw RegisteredCommand property anywhere
        var driftDto = driftStatus.ToClientDto();
        Assert.False(string.IsNullOrEmpty(driftDto.RegisteredDirHint));

        var dto = conflictStatus.ToClientDto();
        var dtoProps = typeof(AutoStartStatusDto).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        Assert.DoesNotContain(dtoProps, p => p.Name.Contains("RegisteredCommand", StringComparison.OrdinalIgnoreCase));
        Assert.True(dto.HasConflict);

        // User-writable / volatile temp directory detection
        Assert.True(AutoStartManager.IsVolatileTempDirectory(Path.Combine(Path.GetTempPath(), "CoreSpec.exe")));
        Assert.True(AutoStartManager.IsInUserWritableDirectory(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "CoreSpec.exe")));
        Assert.False(AutoStartManager.IsVolatileTempDirectory(@"C:\Program Files\CoreSpec\CoreSpec.exe"));
        Assert.False(AutoStartManager.IsInUserWritableDirectory(@"C:\Program Files\CoreSpec\CoreSpec.exe"));
    }

    // ==================== 3. HandoffStateStore TTL, Token Validation, Burn-After-Read, Bounds ====================

    [Fact]
    public void HandoffStateStore_BurnAfterRead_TtlExpiry_TokenGuard_Takeover_And_BoundsClamp()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecHandoffTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            long t0 = 1_700_000_000_000;
            var snap = new ElevatedHandoffSnapshot(
                Surface: "console",
                WindowState: "normal",
                WindowX: 120,
                WindowY: 140,
                WindowW: 1120,
                WindowH: 760,
                ActiveView: "network",
                SortBy: "netTotal",
                SortDesc: true,
                SelectedPid: 4321,
                SelectedCreateTime: 987654321,
                DrawerTab: "details",
                HighlightTarget: new HandoffHighlightTarget("process", "4321", "node.exe"));

            string token = HandoffStateStore.WriteHandoff(snap, tmpDir, t0);
            Assert.True(HandoffStateStore.IsValidToken(token));

            // First consume succeeds
            var read1 = HandoffStateStore.ConsumeHandoff(token, tmpDir, t0 + 10_000);
            Assert.NotNull(read1);
            Assert.Equal("network", read1!.ActiveView);
            Assert.Equal(4321u, read1.SelectedPid);

            // Second consume (burn-after-read) returns null
            Assert.Null(HandoffStateStore.ConsumeHandoff(token, tmpDir, t0 + 10_001));

            // Expired (> 60s TTL) returns null
            string expiredToken = HandoffStateStore.WriteHandoff(snap, tmpDir, t0);
            Assert.Null(HandoffStateStore.ConsumeHandoff(expiredToken, tmpDir, t0 + HandoffStateStore.HandoffTtlMs + 1));

            // Invalid token strings rejected without filesystem lookup
            Assert.False(HandoffStateStore.IsValidToken("../etc/passwd"));
            Assert.False(HandoffStateStore.IsValidToken("not-32-hex"));
            Assert.Null(HandoffStateStore.ConsumeHandoff("../evil", tmpDir, t0));

            // Autostart takeover 15s TTL & burn-after-read (autostart-takeover.json always normalizes surface to "console")
            HandoffStateStore.WriteTakeover(new AutostartTakeoverSnapshot("flyout", "maximized", 100, 80, 1280, 800), tmpDir, t0);
            var tk = HandoffStateStore.ConsumeTakeover(tmpDir, t0 + 5_000);
            Assert.NotNull(tk);
            Assert.Equal("console", tk!.Surface);
            Assert.Equal("maximized", tk.WindowState);
            Assert.Equal(1280, tk.WindowW);
            Assert.Null(HandoffStateStore.ConsumeTakeover(tmpDir, t0 + 5_001));

            HandoffStateStore.WriteTakeover(new AutostartTakeoverSnapshot("tray"), tmpDir, t0);
            Assert.Null(HandoffStateStore.ConsumeTakeover(tmpDir, t0 + HandoffStateStore.TakeoverTtlMs + 1));

            // Multi-monitor working area bounds clamp (offscreen left monitor removed -> clamped onto primary)
            var screens = new[] { new ScreenWorkRect(0, 0, 1920, 1040) };
            var (cx, cy, cw, ch) = HandoffStateStore.ClampWindowBoundsToScreens(-2500, -200, 1400, 900, screens);
            Assert.InRange(cx, 0, 1920 - cw);
            Assert.InRange(cy, 0, 1040 - ch);
            Assert.True(cw <= 1920 && ch <= 1040);

            // Clamping very large window respects screen work area width/height
            var (_, _, cw2, ch2) = HandoffStateStore.ClampWindowBoundsToScreens(100, 100, 3000, 2000, screens);
            Assert.Equal(1920, cw2);
            Assert.Equal(1040, ch2);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    // ==================== 4. AutoElevateEvaluator Matrix ====================

    [Theory]
    [InlineData(false, ElevationCapability.CanElevateSameUser, true, new string[0], false)]
    [InlineData(true, ElevationCapability.AlreadyElevated, true, new string[0], false)]
    [InlineData(true, ElevationCapability.StandardUserCannotAutoElevate, true, new string[0], false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, false, new string[0], false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new[] { "--minimized" }, false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new[] { "--uninstall" }, false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new[] { "--no-uac" }, false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new[] { "--elevated-handoff" }, false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new[] { "--autostart-elevated" }, false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new[] { "--auto-elevate-attempted" }, false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new[] { "--verify-offscreen=C:\\tmp" }, false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new[] { "--self-bench=35" }, false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new[] { "--task-op=install-elevated-autostart" }, false)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new string[0], true)]
    [InlineData(true, ElevationCapability.CanElevateSameUser, true, new[] { "--show-console" }, true)]
    public void AutoElevateEvaluator_RespectsAllExemptionsAndLoopGuards(
        bool settingEnabled,
        ElevationCapability capability,
        bool isUserInteractive,
        string[] args,
        bool expected)
    {
        Assert.Equal(expected, AutoElevateEvaluator.ShouldAutoElevate(settingEnabled, capability, isUserInteractive, args));
    }

    // ==================== 5. TaskOpHandler Hardening & Cross-Account Fuse ====================

    [Fact]
    public void TaskOpHandler_RejectsEvilArgs_CrossAccountSid_And_EnforcesCreateNew()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecTaskOpTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var fakeStore = new FakeElevatedStoreAndRunner();
            string goodToken = Guid.NewGuid().ToString("N");
            string validResultFile = Path.Combine(tmpDir, $"taskop-{goodToken}.json");

            // 1. Reject --exe-path injection
            int rcExeInject = TaskOpHandler.Execute(
                new[] { "--task-op=install-elevated-autostart", $"--expected-sid={ValidTestSid}", $"--result-file={validResultFile}", "--exe-path=C:\\evil.exe" },
                @"C:\Program Files\CoreSpec\CoreSpec.exe", fakeStore, ValidTestSid, tmpDir);
            Assert.Equal(TaskOpHandler.ExitInvalidArgs, rcExeInject);

            // 2. Reject result-file outside LocalAppDir or bad filename
            Assert.False(TaskOpHandler.IsValidResultFilePath(@"C:\Windows\Temp\taskop-" + goodToken + ".json", tmpDir));
            Assert.False(TaskOpHandler.IsValidResultFilePath(Path.Combine(tmpDir, "..", "other", $"taskop-{goodToken}.json"), tmpDir));
            Assert.False(TaskOpHandler.IsValidResultFilePath(Path.Combine(tmpDir, "taskop-short.json"), tmpDir));
            Assert.True(TaskOpHandler.IsValidResultFilePath(validResultFile, tmpDir));

            // 3. Cross-account UAC fuse returns 21 BEFORE touching store or writing result file
            int rcCrossAccount = TaskOpHandler.Execute(
                new[] { "--task-op=install-elevated-autostart", $"--expected-sid={ValidTestSid}", $"--result-file={validResultFile}" },
                @"C:\Program Files\CoreSpec\CoreSpec.exe", fakeStore, OtherTestSid, tmpDir);
            Assert.Equal(TaskOpHandler.ExitCrossAccountUacUnsupported, rcCrossAccount);
            Assert.Equal(0, fakeStore.InstallCalls);
            Assert.False(File.Exists(validResultFile));

            // 4. Matching SID installs via trusted selfExePath & writes FileMode.CreateNew result
            int rcOk = TaskOpHandler.Execute(
                new[] { "--task-op=install-elevated-autostart", $"--expected-sid={ValidTestSid}", $"--result-file={validResultFile}" },
                @"C:\Program Files\CoreSpec\CoreSpec.exe", fakeStore, ValidTestSid, tmpDir);
            Assert.Equal(TaskOpHandler.ExitOk, rcOk);
            Assert.Equal(1, fakeStore.InstallCalls);
            Assert.True(File.Exists(validResultFile));

            // 5. Reusing already-existing result-file fails IsValidResultFilePath upfront (ExitInvalidArgs=22) without touching store
            int rcPreExisting = TaskOpHandler.Execute(
                new[] { "--task-op=install-elevated-autostart", $"--expected-sid={ValidTestSid}", $"--result-file={validResultFile}" },
                @"C:\Program Files\CoreSpec\CoreSpec.exe", fakeStore, ValidTestSid, tmpDir);
            Assert.Equal(TaskOpHandler.ExitInvalidArgs, rcPreExisting);
            Assert.Equal(1, fakeStore.InstallCalls);

            // 6. TOCTOU race where file is created mid-flight is caught by FileMode.CreateNew (ExitOpFailed=23) without overwriting
            string raceToken = Guid.NewGuid().ToString("N");
            string raceResultFile = Path.Combine(tmpDir, $"taskop-{raceToken}.json");
            var raceStore = new RaceCreatingTaskStore(raceResultFile);
            int rcToctou = TaskOpHandler.Execute(
                new[] { "--task-op=install-elevated-autostart", $"--expected-sid={ValidTestSid}", $"--result-file={raceResultFile}" },
                @"C:\Program Files\CoreSpec\CoreSpec.exe", raceStore, ValidTestSid, tmpDir);
            Assert.Equal(TaskOpHandler.ExitOpFailed, rcToctou);
            Assert.Equal("PRE_CREATED_SENTINEL", File.ReadAllText(raceResultFile));
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    private sealed class RaceCreatingTaskStore : IElevatedTaskStore
    {
        private readonly string _racePath;
        public RaceCreatingTaskStore(string racePath) => _racePath = racePath;
        public ElevatedTaskInfo Query(string userSid) => new(false, false, null, null, null, 0);
        public ControlActionResult Install(string userSid, string exePath)
        {
            File.WriteAllText(_racePath, "PRE_CREATED_SENTINEL");
            return ControlActionResult.Success("ok");
        }
        public ControlActionResult Remove(string userSid) => ControlActionResult.Success("ok");
    }

    // ==================== 6. Real Windows COM & UIPI Native Probing ====================

    [Fact]
    public void ComElevatedTaskStore_RealScheduleService_ReadOnlyQueryNonExistentReturnsFalse()
    {
        // Real COM call into Windows Schedule.Service with a guaranteed non-existent valid SID (read-only)
        var store = new ComElevatedTaskStore();
        var info = store.Query("S-1-5-21-999999999-888888888-777777777-99999");
        Assert.False(info.Exists);
    }

    private sealed class ProbeMessageWindow : NativeWindow, IDisposable
    {
        public ProbeMessageWindow() => CreateHandle(new CreateParams());
        public void Dispose() => DestroyHandle();
    }

    [Fact]
    public void User32_ChangeWindowMessageFilterEx_AllowsShellBroadcastMessages()
    {
        using var win = new ProbeMessageWindow();
        Assert.NotEqual(IntPtr.Zero, win.Handle);

        uint taskbarCreated = User32Api.RegisterWindowMessageW("TaskbarCreated");
        Assert.NotEqual(0u, taskbarCreated);

        Assert.True(User32Api.ChangeWindowMessageFilterEx(win.Handle, taskbarCreated, NativeConstants.MSGFLT_ALLOW, IntPtr.Zero));
        Assert.True(User32Api.ChangeWindowMessageFilterEx(win.Handle, (uint)NativeConstants.WM_SETTINGCHANGE, NativeConstants.MSGFLT_ALLOW, IntPtr.Zero));
        Assert.True(User32Api.ChangeWindowMessageFilterEx(win.Handle, (uint)NativeConstants.WM_DISPLAYCHANGE, NativeConstants.MSGFLT_ALLOW, IntPtr.Zero));
    }

    [Fact]
    public void ComElevatedTaskStore_RealElevatedRoundtrip_WhenExplicitlyOptedIn()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("CORESPEC_RUN_ELEVATED_TESTS"), "1", StringComparison.Ordinal))
        {
            _output.WriteLine("[SKIPPED_GATE] Set CORESPEC_RUN_ELEVATED_TESTS=1 in an elevated runner to run real Task Scheduler write/Run/cleanup test.");
            return;
        }

        Assert.True(TokenPrivilegeHelper.IsCurrentProcessElevated(), "CORESPEC_RUN_ELEVATED_TESTS=1 requires an elevated runner.");

        // Use current SID's suffix with isolated synthetic prefix check via direct COM test on \Lixing folder
        string sid = TokenPrivilegeHelper.GetCurrentUserSid();
        Assert.True(ElevatedAutoStartTaskXmlBuilder.IsValidSid(sid));

        var store = new ComElevatedTaskStore();
        string testExe = Environment.ProcessPath!;
        try
        {
            var installRes = store.Install(sid, testExe);
            Assert.True(installRes.Ok, installRes.Message);

            var readback = store.Query(sid);
            Assert.True(readback.Exists);
            Assert.True(readback.Enabled);
            Assert.Equal(testExe, readback.Command);
            Assert.Equal(ElevatedAutoStartTaskXmlBuilder.TaskArguments, readback.Arguments);

            // Verify Run() rejects on-demand execution because AllowStartOnDemand=false
            ITaskService? svc = null;
            ITaskFolder? folder = null;
            IRegisteredTask? task = null;
            try
            {
                svc = TaskSchedulerConstants.CreateTaskService();
                svc.Connect(Type.Missing, Type.Missing, Type.Missing, Type.Missing);
                folder = svc.GetFolder(ElevatedAutoStartTaskXmlBuilder.FolderPath);
                task = folder.GetTask(ElevatedAutoStartTaskXmlBuilder.GetTaskName(sid));
                Assert.Throws<COMException>(() => task.Run(Type.Missing));
            }
            finally
            {
                if (task != null) Marshal.FinalReleaseComObject(task);
                if (folder != null) Marshal.FinalReleaseComObject(folder);
                if (svc != null) Marshal.FinalReleaseComObject(svc);
            }
        }
        finally
        {
            var cleanup = store.Remove(sid);
            Assert.True(cleanup.Ok, cleanup.Message);
        }
    }
}
