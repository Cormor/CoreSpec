using System.IO.Pipes;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

[Collection("Native control")]
public class ProcessControlTests
{
    internal sealed class IsolatedTargetHarness : IDisposable
    {
        private const uint CreateSuspended = 4, CreateNoWindow = 0x08000000;
        private static readonly object LaunchGate = new();
        private readonly AnonymousPipeServerStream? _input;
        private IntPtr _jobHandle;
        public Process RootProcess { get; }
        public uint RootPid => (uint)RootProcess.Id;
        public long RootCreateTime { get; }
        public IReadOnlyList<uint> ChildPids { get; }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr thread);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool member);

        private static void Check(bool ok, string operation)
        {
            if (!ok) Assert.Fail($"{operation}: Win32 {Marshal.GetLastWin32Error()}");
        }

        public IsolatedTargetHarness(int children = 0)
        {
            PROCESS_INFORMATION pi = default;
            AnonymousPipeServerStream? output = null;
            try
            {
                string exe = Path.Combine(AppContext.BaseDirectory, "CoreSpec.TestTarget.exe");
                Assert.True(File.Exists(exe), exe);
                _jobHandle = Kernel32Api.CreateJobObjectW(IntPtr.Zero, null);
                Check(_jobHandle != IntPtr.Zero, "CreateJobObjectW");
                var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                limits.BasicLimitInformation.LimitFlags = 0x2000; // KILL_ON_JOB_CLOSE
                Check(Kernel32Api.SetInformationJobObject(_jobHandle, 9, ref limits,
                    (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()), "SetInformationJobObject");

                // TestTarget spawns its children before READY. Bind before any managed code runs.
                lock (LaunchGate)
                {
                    _input = new(PipeDirection.Out, HandleInheritability.Inheritable);
                    output = new(PipeDirection.In, HandleInheritability.Inheritable);
                    var startup = new STARTUPINFOW
                    {
                        cb = (uint)Marshal.SizeOf<STARTUPINFOW>(), dwFlags = 0x100,
                        hStdInput = _input.ClientSafePipeHandle.DangerousGetHandle(),
                        hStdOutput = output.ClientSafePipeHandle.DangerousGetHandle(),
                        hStdError = output.ClientSafePipeHandle.DangerousGetHandle()
                    };
                    var args = new System.Text.StringBuilder($"\"{exe}\" --children {children} --seconds 30");
                    Check(Kernel32Api.CreateProcessW(exe, args, IntPtr.Zero, IntPtr.Zero, true,
                        CreateSuspended | CreateNoWindow, IntPtr.Zero, null, ref startup, out pi), "CreateProcessW");
                    _input.DisposeLocalCopyOfClientHandle();
                    output.DisposeLocalCopyOfClientHandle();
                }
                Check(Kernel32Api.AssignProcessToJobObject(_jobHandle, pi.hProcess), "AssignProcessToJobObject");
                VerifyMember(pi.hProcess);
                RootProcess = Process.GetProcessById((int)pi.dwProcessId);
                VerifyMember(RootProcess.Handle);
                Assert.True(Kernel32Api.GetProcessTimes(pi.hProcess, out var start, out _, out _, out _));
                RootCreateTime = start.ToInt64();
                Check(ResumeThread(pi.hThread) == 1, "ResumeThread");
                using var reader = new StreamReader(output);
                string? line = reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                string prefix = $"READY {RootPid} ";
                Assert.StartsWith(prefix, line);
                ChildPids = line![prefix.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => uint.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                Assert.Equal(children, ChildPids.Count);
                foreach (uint pid in ChildPids)
                {
                    using var child = Process.GetProcessById((int)pid);
                    VerifyMember(child.Handle);
                }
            }
            catch
            {
                try
                {
                    // Includes assignment failure, when closing the Job alone cannot kill the suspended root.
                    if (pi.hProcess != IntPtr.Zero && Kernel32Api.WaitForSingleObject(pi.hProcess, 0) != 0)
                    {
                        Kernel32Api.TerminateProcess(pi.hProcess, 1);
                        Assert.Equal(0u, Kernel32Api.WaitForSingleObject(pi.hProcess, 3000));
                    }
                }
                finally { Dispose(); }
                throw;
            }
            finally
            {
                output?.Dispose();
                if (pi.hThread != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hProcess);
            }
        }

        private void VerifyMember(IntPtr handle)
        {
            Check(IsProcessInJob(handle, _jobHandle, out bool member), "IsProcessInJob");
            Assert.True(member);
        }

        public void Dispose()
        {
            var job = Interlocked.Exchange(ref _jobHandle, IntPtr.Zero);
            try
            {
                if (job != IntPtr.Zero)
                {
                    Check(Kernel32Api.CloseHandle(job), "CloseHandle(job)");
                    if (RootProcess != null) Assert.True(RootProcess.WaitForExit(3000));
                }
            }
            finally
            {
                _input?.Dispose();
                RootProcess?.Dispose();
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

            // 3. Never pass a real desktop process to a destructive API, even for a negative test.
            Assert.True(ProcessClassifier.IsStaticL3(uint.MaxValue, "dwm.exe"));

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

            // Mark only this Job's root as owned. Rejection must leave the
            // ordinary children untouched; a stale lifetime must do the same.
            var protectedRoot = new ProcessController(ledger, logger,
                () => new HashSet<uint> { target.RootPid });
            Assert.Equal("BLOCKED_SELF",
                protectedRoot.TerminateProcessTree(target.RootPid, target.RootCreateTime).ErrorCode);
            Assert.Equal("PID_REUSED",
                ctrl.TerminateProcessTree(target.RootPid, target.RootCreateTime + 1).ErrorCode);
            Assert.False(target.RootProcess.HasExited);
            foreach (uint cpid in target.ChildPids)
            {
                using var child = Process.GetProcessById((int)cpid);
                Assert.False(child.HasExited);
            }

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

    private sealed class NoopElevatedStoreAndRunner : IElevatedTaskStore, IElevatedTaskOpRunner
    {
        public ElevatedTaskInfo Query(string userSid) => new(false, false, null, null, null, 0);
        public ControlActionResult Install(string userSid, string exePath) => ControlActionResult.Success("mock");
        public ControlActionResult Remove(string userSid) => ControlActionResult.Success("mock");
    }

    [Fact]
    public void AutoStart_StartupApproved_And_ServiceGuard_Work()
    {
        // 1. AutoStart isolated registry test key + mock elevated task store/runner (never touches real \Lixing\CoreSpec_ElevatedAutoStart_* or triggers UAC)
        string testId = $"CoreSpec_UnitTest_{Guid.NewGuid():N}";
        var regStore = new RegistryStandardAutoStartStore(testId);
        Assert.False(regStore.Read().Exists);
        var mockElev = new NoopElevatedStoreAndRunner();
        var auto = new AutoStartManager(
            regStore,
            mockElev,
            mockElev,
            () => ElevationCapability.CanElevateSameUser,
            () => "S-1-5-21-1234567890-2345678901-3456789012-1001",
            _ => true);
        string fakeExe = Path.Combine(Path.GetTempPath(), testId, "CoreSpec.exe");
        Assert.False(File.Exists(fakeExe));
        try
        {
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
            Assert.True(regStore.Delete().Ok);
            Assert.False(regStore.Read().Exists);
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

    [Fact]
    public void P0_Int64StringJsonConverter_Non16Multiple_RoundTripsWithZeroLoss()
    {
        // Explicitly non-multiple of 16: IEEE-754 double binary64 (ULP=16 around 1.34e17) corrupts it!
        const long non16Ct = 134468123456789013L;
        Assert.NotEqual(non16Ct, (long)(double)non16Ct);

        const ulong largeAffinity = (1UL << 63) | (1UL << 12) | 1UL;
        var opts = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        // 1. ProcessEntry, HistoryTopProcess, ProcessDetailInfo, SuspendedLedgerEntry
        var proc = new ProcessEntry(
            Key: $"1234:{non16Ct}", Pid: 1234, ParentPid: 4, CreateTime: non16Ct,
            Name: "test.exe", FamilyKey: "test", Category: "app", RiskLevel: "L0",
            IsCritical: false, IsSelfOrOwned: false, IsSuspended: false, IsEcoMode: false,
            CpuPct: 1, CpuUtilityPct: 1, EquivCores: 0.1, PrivateWsMb: 10, WorkingSetMb: 12,
            CommitMb: 15, CommitRatio: 1.5, IsCommitInversion: false, IoReadMbSec: 0, IoWriteMbSec: 0,
            Threads: 2, Handles: 10, BasePriority: 8, ActiveConnections: 0, PrimaryNetDomain: "-",
            PortsSummary: "-", Publisher: "", Description: "", ExePath: "", ServicesSummary: "",
            CpuHist: Array.Empty<double>(), AffinityMask: largeAffinity);

        string procJson = JsonSerializer.Serialize(proc, opts);
        Assert.Contains($"\"createTime\":\"{non16Ct}\"", procJson);
        Assert.Contains($"\"affinityMask\":\"{largeAffinity}\"", procJson);
        var procBack = JsonSerializer.Deserialize<ProcessEntry>(procJson, opts)!;
        Assert.Equal(non16Ct, procBack.CreateTime);
        Assert.Equal(largeAffinity, procBack.AffinityMask);

        var histTop = new HistoryTopProcess(1234, non16Ct, "test.exe", 1, 0.1, 10, 15, 0, 0, 0);
        string histJson = JsonSerializer.Serialize(histTop, opts);
        Assert.Contains($"\"createTime\":\"{non16Ct}\"", histJson);
        Assert.Equal(non16Ct, JsonSerializer.Deserialize<HistoryTopProcess>(histJson, opts)!.CreateTime);

        var detail = new ProcessDetailInfo(
            1234, non16Ct, "test.exe", "", "", false, "", "",
            largeAffinity, ulong.MaxValue, "Normal", false, false, false, "L0",
            Array.Empty<string>(), Array.Empty<NetworkConnectionEntry>());
        string detailJson = JsonSerializer.Serialize(detail, opts);
        Assert.Contains($"\"createTime\":\"{non16Ct}\"", detailJson);
        Assert.Contains($"\"affinityMask\":\"{largeAffinity}\"", detailJson);
        Assert.Contains($"\"systemAffinityMask\":\"{ulong.MaxValue}\"", detailJson);
        var detailBack = JsonSerializer.Deserialize<ProcessDetailInfo>(detailJson, opts)!;
        Assert.Equal(non16Ct, detailBack.CreateTime);
        Assert.Equal(largeAffinity, detailBack.AffinityMask);
        Assert.Equal(ulong.MaxValue, detailBack.SystemAffinityMask);

        // Legacy Number input compatibility on SuspendedLedgerEntry + String output
        string legacyLedgerJson = $"[{{\"pid\":1234,\"createTime\":{non16Ct},\"name\":\"legacy.exe\",\"suspendedAtIso\":\"2026-01-01T00:00:00Z\"}}]";
        var parsedLegacy = JsonSerializer.Deserialize<List<SuspendedLedgerEntry>>(legacyLedgerJson, opts)!;
        Assert.Single(parsedLegacy);
        Assert.Equal(non16Ct, parsedLegacy[0].CreateTime);
        string serializedLedger = JsonSerializer.Serialize(parsedLegacy, opts);
        Assert.Contains($"\"createTime\":\"{non16Ct}\"", serializedLedger);

        // ElevatedHandoffSnapshot.ToUiHandoffContextDto(): 0 -> "", non-zero -> exact decimal string
        var dtoZero = JsonSerializer.Serialize(new ElevatedHandoffSnapshot(SelectedCreateTime: 0).ToUiHandoffContextDto(), opts);
        Assert.Contains("\"selectedCreateTime\":\"\"", dtoZero);
        var dtoNon16 = JsonSerializer.Serialize(new ElevatedHandoffSnapshot(SelectedPid: 1234, SelectedCreateTime: non16Ct).ToUiHandoffContextDto(), opts);
        Assert.Contains($"\"selectedCreateTime\":\"{non16Ct}\"", dtoNon16);
    }

    [Fact]
    public void P0_JsonStringRoundtrip_AgainstLiveTargetProcess_ZeroPidReused()
    {
        using var target = new IsolatedTargetHarness(children: 0);
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecP0Roundtrip_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var ledger = new SuspendedLedgerStore(Path.Combine(tmpDir, "ledger.json"));
            var logger = new BoundedLogger(Path.Combine(tmpDir, "logs"));
            var ctrl = new ProcessController(ledger, logger);
            var opts = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

            // Simulate exact Host -> JS -> Host JSON string roundtrip of ProcessEntry.CreateTime
            string procJson = JsonSerializer.Serialize(new
            {
                pid = target.RootPid,
                createTime = target.RootCreateTime.ToString(CultureInfo.InvariantCulture)
            }, opts);
            using var doc = JsonDocument.Parse(procJson);
            Assert.Equal(JsonValueKind.String, doc.RootElement.GetProperty("createTime").ValueKind);
            long ctRoundtrip = long.Parse(doc.RootElement.GetProperty("createTime").GetString()!, NumberStyles.Integer, CultureInfo.InvariantCulture);
            Assert.Equal(target.RootCreateTime, ctRoundtrip);

            var pri = ctrl.SetPriority(target.RootPid, ctRoundtrip, "below_normal", "CoreSpec.TestTarget.exe");
            Assert.True(pri.Ok, pri.Message);
            Assert.NotEqual("PID_REUSED", pri.ErrorCode);

            var aff = ctrl.SetAffinity(target.RootPid, ctRoundtrip, 1UL, "CoreSpec.TestTarget.exe");
            Assert.True(aff.Ok, aff.Message);
            string affJson = JsonSerializer.Serialize(aff.Data, opts);
            using (var affDoc = JsonDocument.Parse(affJson))
            {
                Assert.Equal(JsonValueKind.String, affDoc.RootElement.GetProperty("affinityMask").ValueKind);
                Assert.Equal(JsonValueKind.String, affDoc.RootElement.GetProperty("systemAffinityMask").ValueKind);
            }

            var ecoOn = ctrl.SetEcoMode(target.RootPid, ctRoundtrip, true, "CoreSpec.TestTarget.exe");
            Assert.True(ecoOn.Ok, ecoOn.Message);
            var ecoOff = ctrl.SetEcoMode(target.RootPid, ctRoundtrip, false, "CoreSpec.TestTarget.exe");
            Assert.True(ecoOff.Ok, ecoOff.Message);

            var susp = ctrl.SuspendProcess(target.RootPid, ctRoundtrip, "CoreSpec.TestTarget.exe");
            Assert.True(susp.Ok, susp.Message);
            using (var suspDoc = JsonDocument.Parse(JsonSerializer.Serialize(susp.Data, opts)))
            {
                Assert.Equal(JsonValueKind.String, suspDoc.RootElement.GetProperty("createTime").ValueKind);
            }

            var res = ctrl.ResumeProcess(target.RootPid, ctRoundtrip, "CoreSpec.TestTarget.exe");
            Assert.True(res.Ok, res.Message);

            var term = ctrl.TerminateProcess(target.RootPid, ctRoundtrip, "CoreSpec.TestTarget.exe");
            Assert.True(term.Ok, term.Message);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void SuspendedLedgerStore_NonEmptyLedger_EmptyProcessArray_FallsBackToNtAndPreservesSuspended()
    {
        using var target = new IsolatedTargetHarness(children: 0);
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecLedgerEmptyFallback_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var ledger = new SuspendedLedgerStore(Path.Combine(tmpDir, "suspended-ledger.json"));
            var logger = new BoundedLogger(Path.Combine(tmpDir, "logs"));
            var ctrl = new ProcessController(ledger, logger);

            var susp = ctrl.SuspendProcess(target.RootPid, target.RootCreateTime, "CoreSpec.TestTarget.exe");
            Assert.True(susp.Ok, susp.Message);
            Assert.Equal(1, ledger.GetCachedCount());

            var afterReconcileEmpty = ledger.ReconcileAlive(Array.Empty<ProcessEntry>());
            var preserved1 = Assert.Single(afterReconcileEmpty);
            Assert.Equal(target.RootPid, preserved1.Pid);
            Assert.Equal(target.RootCreateTime, preserved1.CreateTime);
            Assert.Equal(1, ledger.GetCachedCount());

            var afterGetAliveEmpty = ledger.GetAliveSuspendedEntries(Array.Empty<ProcessEntry>());
            var preserved2 = Assert.Single(afterGetAliveEmpty);
            Assert.Equal(target.RootPid, preserved2.Pid);

            var res = ctrl.ResumeProcess(target.RootPid, target.RootCreateTime, "CoreSpec.TestTarget.exe");
            Assert.True(res.Ok, res.Message);
            Assert.Empty(ledger.ReconcileAlive(Array.Empty<ProcessEntry>()));
            Assert.Equal(0, ledger.GetCachedCount());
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

    [Fact]
    public void ProcessClassifier_IsGpuPriorityProtected_And_RuleAffinityHexRoundtrip()
    {
        Assert.True(ProcessClassifier.IsGpuPriorityProtected(0, "System Idle Process"));
        Assert.True(ProcessClassifier.IsGpuPriorityProtected(4, "System"));
        Assert.True(ProcessClassifier.IsGpuPriorityProtected(9999, "audiodg.exe"));
        Assert.True(ProcessClassifier.IsGpuPriorityProtected(9999, "dwm.exe"));
        Assert.False(ProcessClassifier.IsGpuPriorityProtected(9999, "CoreSpec.TestTarget.exe"));

        var rule = new ProcessRule { Id = "r63", Pattern = "demo.exe", AffinityMask = 0x8000000000000001UL, AffinityGroup = 1 };
        string json = JsonSerializer.Serialize(rule);
        Assert.Contains("\"0x8000000000000001\"", json);
        Assert.Equal(0x8000000000000001UL, JsonSerializer.Deserialize<ProcessRule>(json)!.AffinityMask);
        string decJson = json.Replace("\"0x8000000000000001\"", "\"9223372036854775809\"");
        Assert.Equal(0x8000000000000001UL, JsonSerializer.Deserialize<ProcessRule>(decJson)!.AffinityMask);
    }
}
