using System.Diagnostics;
using System.Runtime.InteropServices;
using CoreSpec.Control;
using CoreSpec.Native;
using Xunit;

namespace CoreSpec.Tests;

public class ProcessControlTests
{
    private sealed class IsolatedTargetHarness : IDisposable
    {
        private IntPtr _jobHandle;
        public Process RootProcess { get; }
        public uint RootPid => (uint)RootProcess.Id;
        public long RootCreateTime { get; }
        public IReadOnlyList<uint> ChildPids { get; }

        public IsolatedTargetHarness(int children = 0)
        {
            string targetExe = Path.Combine(AppContext.BaseDirectory, "CoreSpec.TestTarget.exe");
            Assert.True(File.Exists(targetExe), $"TestTarget executable missing at {targetExe}");

            // Create KILL_ON_JOB_CLOSE Job Object so dummy target can never leak even on crash
            _jobHandle = Kernel32Api.CreateJobObjectW(IntPtr.Zero, null);
            Assert.NotEqual(IntPtr.Zero, _jobHandle);

            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            bool setOk = Kernel32Api.SetInformationJobObject(
                _jobHandle,
                9, // JobObjectExtendedLimitInformation
                ref limits,
                (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>());
            Assert.True(setOk);

            var psi = new ProcessStartInfo(targetExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true
            };
            psi.ArgumentList.Add("--children");
            psi.ArgumentList.Add(children.ToString());
            psi.ArgumentList.Add("--seconds");
            psi.ArgumentList.Add("30");

            RootProcess = Process.Start(psi)!;
            Assert.NotNull(RootProcess);
            Kernel32Api.AssignProcessToJobObject(_jobHandle, RootProcess.Handle);

            string? readyLine = RootProcess.StandardOutput.ReadLine();
            Assert.NotNull(readyLine);
            Assert.StartsWith("READY ", readyLine);

            var parts = readyLine!.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var childList = new List<uint>();
            if (parts.Length >= 3)
            {
                foreach (var s in parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (uint.TryParse(s, out uint cpid)) childList.Add(cpid);
                }
            }
            ChildPids = childList;

            // Read exact NT CreateTime for TOCTOU-safe control
            using var reader = new NtSystemSnapshotReader();
            var snap = new List<RawProcessRecord>(1024);
            reader.ReadAllProcesses(snap);
            var rec = snap.First(r => r.Pid == RootPid);
            RootCreateTime = rec.CreateTime;
        }

        public void Dispose()
        {
            try
            {
                if (!RootProcess.HasExited)
                {
                    RootProcess.StandardInput.WriteLine("EXIT");
                    RootProcess.StandardInput.Flush();
                    if (!RootProcess.WaitForExit(1000)) RootProcess.Kill(true);
                }
            }
            catch
            {
            }
            RootProcess.Dispose();
            if (_jobHandle != IntPtr.Zero)
            {
                Kernel32Api.CloseHandle(_jobHandle);
                _jobHandle = IntPtr.Zero;
            }
        }
    }

    [Fact]
    public void ProcessController_EnforcesSelfL3AndPidReuseGuardrails()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var ledger = new SuspendedLedgerStore(Path.Combine(tmpDir, "ledger.json"));
            var logger = new BoundedLogger(Path.Combine(tmpDir, "logs"));
            var ctrl = new ProcessController(ledger, logger);

            // 1. Self blocked
            var selfRes = ctrl.TerminateProcess((uint)Environment.ProcessId, 123456, "dotnet.exe");
            Assert.False(selfRes.Ok);
            Assert.Equal("BLOCKED_SELF", selfRes.ErrorCode);

            // 2. PID 4 System blocked
            var sysRes = ctrl.SuspendProcess(4, 123456, "System");
            Assert.False(sysRes.Ok);
            Assert.Equal("BLOCKED_L3", sysRes.ErrorCode);

            // 3. dwm.exe blocked even with spoofed hintName
            using (var reader = new NtSystemSnapshotReader())
            {
                var snap = new List<RawProcessRecord>(1024);
                reader.ReadAllProcesses(snap);
                var dwm = snap.FirstOrDefault(r => r.Name.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase));
                if (dwm.Pid > 0)
                {
                    var dwmRes = ctrl.TerminateProcess(dwm.Pid, dwm.CreateTime, "spoofed_app.exe");
                    Assert.False(dwmRes.Ok);
                    Assert.True(dwmRes.ErrorCode is "BLOCKED_L3" or "ACCESS_DENIED",
                        $"Expected BLOCKED_L3 or ACCESS_DENIED for dwm.exe, got {dwmRes.ErrorCode}");
                }
            }

            // 4. Wrong CreateTime (PID reuse / TOCTOU) rejected on isolated dummy target
            using var target = new IsolatedTargetHarness(children: 0);
            var reuseRes = ctrl.SuspendProcess(target.RootPid, target.RootCreateTime + 999999, "CoreSpec.TestTarget.exe");
            Assert.False(reuseRes.Ok);
            Assert.Equal("PID_REUSED", reuseRes.ErrorCode);

            // 5. Missing CreateTime (0) rejected
            var zeroCtRes = ctrl.TerminateProcess(target.RootPid, 0, "CoreSpec.TestTarget.exe");
            Assert.False(zeroCtRes.Ok);
            Assert.Equal("INVALID_IDENTITY", zeroCtRes.ErrorCode);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void ProcessController_FullLifecycle_OnIsolatedDummyTarget()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var ledger = new SuspendedLedgerStore(Path.Combine(tmpDir, "ledger.json"));
            var logger = new BoundedLogger(Path.Combine(tmpDir, "logs"));
            var ctrl = new ProcessController(ledger, logger);

            using var target = new IsolatedTargetHarness(children: 2);
            Assert.Equal(2, target.ChildPids.Count);

            // 1. Suspend + verify real kernel thread WaitReason + atomic ledger record
            var suspRes = ctrl.SuspendProcess(target.RootPid, target.RootCreateTime, "CoreSpec.TestTarget.exe");
            Assert.True(suspRes.Ok, suspRes.Message);
            Thread.Sleep(50);
            Assert.Single(ledger.GetAliveSuspendedEntries());

            using (var reader = new NtSystemSnapshotReader())
            {
                var snap = new List<RawProcessRecord>(1024);
                reader.ReadAllProcesses(snap);
                var rec = snap.First(r => r.Pid == target.RootPid);
                Assert.True(rec.IsSuspended, "Expected TestTarget to report IsSuspended=true after NtSuspendProcess");
            }

            // 2. Resume + verify ledger cleaned
            var resRes = ctrl.ResumeProcess(target.RootPid, target.RootCreateTime, "CoreSpec.TestTarget.exe");
            Assert.True(resRes.Ok, resRes.Message);
            Assert.Empty(ledger.GetAliveSuspendedEntries());

            // 3. Affinity mask to core 0 (bit 0) + readback check
            var affRes = ctrl.SetAffinity(target.RootPid, target.RootCreateTime, 1UL, "CoreSpec.TestTarget.exe");
            Assert.True(affRes.Ok, affRes.Message);

            // 4. Reject 0 affinity mask
            var badAff = ctrl.SetAffinity(target.RootPid, target.RootCreateTime, 0UL, "CoreSpec.TestTarget.exe");
            Assert.False(badAff.Ok);
            Assert.Equal("INVALID_MASK", badAff.ErrorCode);

            // 5. EcoQoS enable & disable
            var ecoOn = ctrl.SetEcoMode(target.RootPid, target.RootCreateTime, true, "CoreSpec.TestTarget.exe");
            Assert.True(ecoOn.Ok, ecoOn.Message);
            var ecoOff = ctrl.SetEcoMode(target.RootPid, target.RootCreateTime, false, "CoreSpec.TestTarget.exe");
            Assert.True(ecoOff.Ok, ecoOff.Message);

            // 6. Priority adjustment + readback
            var priRes = ctrl.SetPriority(target.RootPid, target.RootCreateTime, "below_normal", "CoreSpec.TestTarget.exe");
            Assert.True(priRes.Ok, priRes.Message);

            // 7. Process tree termination (kills both children + root in leaf->root order)
            var treeRes = ctrl.TerminateProcessTree(target.RootPid, target.RootCreateTime, "CoreSpec.TestTarget.exe");
            Assert.True(treeRes.Ok, treeRes.Message);
            Assert.True(target.RootProcess.WaitForExit(3000), "Root TestTarget did not exit after TerminateProcessTree");

            foreach (uint cpid in target.ChildPids)
            {
                bool stillAlive = false;
                try
                {
                    using var cp = Process.GetProcessById((int)cpid);
                    stillAlive = !cp.WaitForExit(1500);
                }
                catch (ArgumentException)
                {
                    stillAlive = false;
                }
                Assert.False(stillAlive, $"Child PID {cpid} survived TerminateProcessTree");
            }
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void AutoStart_StartupApproved_And_ServiceGuard_Work()
    {
        // 1. AutoStart isolated registry test key (never touches real CoreSpec key)
        var auto = new AutoStartManager("CoreSpec_UnitTest_Temp_Key");
        string fakeExe = @"C:\Temp\CoreSpec.exe";
        try
        {
            var offInit = auto.SetEnabled(false, fakeExe);
            Assert.True(offInit.Ok);

            var onRes = auto.SetEnabled(true, fakeExe);
            Assert.True(onRes.Ok, onRes.Message);
            var st = auto.GetStatus(fakeExe);
            Assert.True(st.Enabled);
            Assert.True(st.PathMatches);
            Assert.Equal($"\"{fakeExe}\" --minimized", st.RegisteredCommand);

            var offRes = auto.SetEnabled(false, fakeExe);
            Assert.True(offRes.Ok, offRes.Message);
            Assert.False(auto.GetStatus(fakeExe).Enabled);
        }
        finally
        {
            auto.SetEnabled(false, fakeExe);
        }

        // 2. StartupApproved 12-byte encoding roundtrip
        byte[] enBytes = StartupManager.BuildStartupApprovedBytes(true);
        Assert.Equal(12, enBytes.Length);
        Assert.Equal(0x02, enBytes[0]);
        Assert.True(StartupManager.ParseStartupApprovedEnabled(enBytes));

        byte[] disBytes = StartupManager.BuildStartupApprovedBytes(false);
        Assert.Equal(12, disBytes.Length);
        Assert.Equal(0x03, disBytes[0]);
        Assert.False(StartupManager.ParseStartupApprovedEnabled(disBytes));

        var sm = new StartupManager();
        _ = sm.ListAll();

        // 3. ServiceManager enumerates and blocks critical services
        var svc = new ServiceManager();
        var services = svc.ListAll();
        Assert.NotEmpty(services);
        var blockRes = svc.StopService("RpcSs");
        Assert.False(blockRes.Ok);
        Assert.Equal("BLOCKED_CRITICAL_SERVICE", blockRes.ErrorCode);
        AssertSanitizedMessage(blockRes.Message);
    }

    [Fact]
    public void ProcessController_ErrorMessagesAndOpenFileLocation_AreSanitizedAndGuarded()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecSanitizeTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var ledger = new SuspendedLedgerStore(Path.Combine(tmpDir, "ledger.json"));
            var logger = new BoundedLogger(Path.Combine(tmpDir, "logs"));
            var ctrl = new ProcessController(ledger, logger);

            var selfRes = ctrl.TerminateProcess((uint)Environment.ProcessId, 1, "dotnet.exe");
            Assert.False(selfRes.Ok);
            AssertSanitizedMessage(selfRes.Message);

            var sysRes = ctrl.SuspendProcess(4, 1, "System");
            Assert.False(sysRes.Ok);
            AssertSanitizedMessage(sysRes.Message);

            var priInvalid = ctrl.SetPriority((uint)Environment.ProcessId, 1, "invalid_tier", "dotnet.exe");
            Assert.False(priInvalid.Ok);
            AssertSanitizedMessage(priInvalid.Message);

            var openMissing = ctrl.OpenFileLocation(Path.Combine(tmpDir, "missing,file.exe"));
            Assert.False(openMissing.Ok);
            AssertSanitizedMessage(openMissing.Message);

            var openEmpty = ctrl.OpenFileLocation("");
            Assert.False(openEmpty.Ok);
            AssertSanitizedMessage(openEmpty.Message);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    private static void AssertSanitizedMessage(string msg)
    {
        Assert.False(string.IsNullOrWhiteSpace(msg));
        Assert.DoesNotContain("NTSTATUS", msg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Win32 错误", msg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PPL", msg, StringComparison.Ordinal);
        Assert.DoesNotContain("EcoQoS", msg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("HKLM_RUN", msg, StringComparison.Ordinal);
        Assert.DoesNotContain("HKCU_RUN", msg, StringComparison.Ordinal);
    }
}
