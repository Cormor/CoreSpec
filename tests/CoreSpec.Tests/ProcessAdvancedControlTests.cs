using System.Diagnostics;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

[CollectionDefinition("Native control", DisableParallelization = true)]
public sealed class NativeControlCollection { }

[Collection("Native control")]
public sealed class ProcessAdvancedControlTests
{
    [Fact]
    public void CompleteNativeSnapshotContainsCaller()
    {
        using var reader = new NtSystemSnapshotReader();
        var rows = new List<RawProcessRecord>();
        int count = reader.ReadAllProcesses(rows, out bool complete);
        Assert.True(complete);
        Assert.Equal(rows.Count, count);
        Assert.Contains(rows, r => r.Pid == Environment.ProcessId && r.CreateTime > 0);
    }

    [Fact]
    public void CpuSetsHaveUniqueNativeIdsWhenAvailable()
    {
        var cores = CpuTopologyDetector.Detect().Cores;
        Assert.NotEmpty(cores);
        Kernel32Api.GetSystemCpuSetInformation(IntPtr.Zero, 0, out uint bytes, IntPtr.Zero, 0);
        if (bytes == 0)
        {
            Assert.All(cores, core => Assert.Equal(0u, core.CpuSetId));
            return;
        }
        Assert.All(cores, core => Assert.NotEqual(0u, core.CpuSetId));
        Assert.Equal(cores.Count, cores.Select(c => c.CpuSetId).Distinct().Count());
    }

    [Fact]
    public async Task ProbeSamplesRealMessagesAndResetsBetweenRuns()
    {
        using var probe = new SystemResponsivenessProbe();
        probe.Stop();
        probe.Start();
        probe.Start();
        Assert.Null(probe.GetSnapshot().ResponsivenessPct);
        // No sample notification API: allow three one-second samples plus scheduling slack.
        var elapsed = Stopwatch.StartNew();
        while (probe.GetSnapshot().ResponsivenessPct == null && elapsed.Elapsed < TimeSpan.FromSeconds(12))
            await Task.Delay(250);
        var (pct, latency) = probe.GetSnapshot();
        Assert.InRange(Assert.IsType<double>(pct), 0, 100);
        Assert.InRange(Assert.IsType<double>(latency), 0, 10000);
        probe.Stop();
        probe.Stop();
        Assert.Null(probe.GetSnapshot().ResponsivenessPct);
        probe.Start();
        Assert.Null(probe.GetSnapshot().P95LatencyMs);
        probe.Dispose();
        probe.Dispose();
        Assert.Null(probe.GetSnapshot().ResponsivenessPct);
        Assert.Throws<ObjectDisposedException>(probe.Start);
    }

    [Fact]
    public void PowerPlanEnumerationIsReadOnlyAndHandleCountStaysBounded()
    {
        var power = new PowerPlanManager();
        using var self = Process.GetCurrentProcess();
        Assert.NotEmpty(power.ListPowerPlans());
        int before = self.HandleCount;
        for (int i = 0; i < 64; i++)
        {
            var active = Assert.IsType<Guid>(power.GetActivePowerPlanGuid());
            var plans = power.ListPowerPlans();
            Assert.Equal(active, Guid.Parse(Assert.Single(plans, p => p.IsActive).Guid));
            Assert.All(plans, p => Assert.NotEqual(Guid.Empty, Guid.Parse(p.Guid)));
        }
        self.Refresh();
        Assert.True(self.HandleCount < before + 16, $"Handles: {before} -> {self.HandleCount}");
    }

    private static JsonElement Verified(ControlActionResult result)
    {
        Assert.True(result.Ok, result.ToString());
        var data = JsonSerializer.SerializeToElement(result.Data);
        Assert.True(data.GetProperty("readbackVerified").GetBoolean(), result.ToString());
        return data;
    }

    private static void Rejected(ControlActionResult result, string code)
    {
        Assert.False(result.Ok);
        Assert.Equal(code, result.ErrorCode);
    }

    [Theory]
    [InlineData("sets")]
    [InlineData("memory")]
    [InlineData("boost")]
    [InlineData("io")]
    [InlineData("trim")]
    [InlineData("affinity")]
    [InlineData("identity")]
    public void VerifiedControlOnJobMember(string operation)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"CoreSpec-advanced-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var target = new ProcessControlTests.IsolatedTargetHarness();
            var controller = new ProcessController(new SuspendedLedgerStore(Path.Combine(dir, "ledger.json")),
                new BoundedLogger(dir));
            uint pid = target.RootPid;
            long ct = target.RootCreateTime;
            IntPtr h = target.RootProcess.Handle;
            switch (operation)
            {
                case "sets":
                    uint id = CpuTopologyDetector.Detect().Cores.First(c => c.CpuSetId != 0).CpuSetId;
                    var ids = new[] { id };
                    Assert.False(Verified(controller.SetCpuSets(pid, ct, ids, failClosed: true)).GetProperty("cleared").GetBoolean());
                    Assert.Equal(ids, ProcessMetadataCache.QueryDefaultCpuSets(h));
                    Assert.True(Verified(controller.SetCpuSets(pid, ct, null, failClosed: true)).GetProperty("cleared").GetBoolean());
                    Assert.Empty(ProcessMetadataCache.QueryDefaultCpuSets(h)!);
                    break;
                case "memory":
                    Verified(controller.SetMemoryPriority(pid, ct, 3, failClosed: true));
                    foreach (uint bad in new uint[] { 0, 6 })
                        Rejected(controller.SetMemoryPriority(pid, ct, bad), "INVALID_MEMORY_PRIORITY");
                    Assert.Equal(3, ProcessMetadataCache.QueryMemoryPriority(h));
                    break;
                case "boost":
                    foreach (bool disabled in new[] { true, false })
                    {
                        Verified(controller.SetPriorityBoost(pid, ct, disabled, failClosed: true));
                        Assert.Equal(disabled, ProcessMetadataCache.QueryPriorityBoostDisabled(h));
                    }
                    break;
                case "io":
                    Rejected(controller.SetIoPriority(pid, ct, 4), "INVALID_IO_PRIORITY");
                    Verified(controller.SetIoPriority(pid, ct, 1, failClosed: true));
                    Assert.Equal(1, ProcessMetadataCache.QueryIoPriority(h));
                    break;
                case "trim":
                    var trim = controller.TrimWorkingSet(pid, ct, failClosed: true);
                    Assert.True(trim.Ok, trim.ToString());
                    break;
                case "affinity":
                    Assert.True(Kernel32Api.GetProcessAffinityMask(h, out var mask, out _));
                    ulong bit = (ulong)mask & (0UL - (ulong)mask);
                    var data = Verified(controller.SetAffinity(pid, ct, bit, failClosed: true));
                    Assert.Equal(bit.ToString(), data.GetProperty("affinityMask").GetString());
                    Assert.True(Kernel32Api.GetProcessAffinityMask(h, out var actual, out _));
                    Assert.Equal(bit, (ulong)actual);
                    break;
                case "identity":
                    var initial = ProcessMetadataCache.QueryMemoryPriority(h);
                    Assert.NotNull(initial);
                    Rejected(controller.SetMemoryPriority(pid, ct + 1, 2, failClosed: true,
                        requireSameUserMediumIl: true), "PID_REUSED");
                    Assert.Equal(initial, ProcessMetadataCache.QueryMemoryPriority(h));
                    var result = controller.SetMemoryPriority(pid, ct, 2, failClosed: true, requireSameUserMediumIl: true);
                    if (TokenPrivilegeHelper.IsCurrentProcessElevated())
                    {
                        Rejected(result, "BLOCKED_CROSS_IL_BOUNDARY");
                        Assert.Equal(initial, ProcessMetadataCache.QueryMemoryPriority(h));
                    }
                    else
                    {
                        Verified(result);
                        Assert.Equal(2, ProcessMetadataCache.QueryMemoryPriority(h));
                    }
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void HasExited_UsesKernelSignalInsteadOfUndefinedExitTime()
    {
        string dir = Path.Combine(Path.GetTempPath(), "CoreSpecHasExited_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var ctrl = new ProcessController(
                new SuspendedLedgerStore(Path.Combine(dir, "ledger.json")),
                new BoundedLogger(Path.Combine(dir, "logs")));
            var adapter = new GovernanceControlAdapter(ctrl);
            uint exitedPid;
            long exitedCt;
            using (var target = new ProcessControlTests.IsolatedTargetHarness())
            {
                exitedPid = target.RootPid;
                exitedCt = target.RootCreateTime;
                Assert.False(adapter.HasExited(target.RootPid, target.RootCreateTime));
                Assert.True(adapter.HasExited(target.RootPid, target.RootCreateTime + 1));
            }
            Assert.True(adapter.HasExited(exitedPid, exitedCt));
        }
        finally { Directory.Delete(dir, true); }
    }

    private static byte[] SnapshotPrimaryTokenPrivileges()
    {
        Assert.True(Advapi32Api.OpenProcessToken(Kernel32Api.GetCurrentProcess(), NativeConstants.TOKEN_QUERY, out IntPtr hTok));
        try
        {
            Advapi32Api.GetTokenInformation(hTok, 3 /* TokenPrivileges */, IntPtr.Zero, 0, out uint need);
            Assert.True(need > 0);
            IntPtr buf = System.Runtime.InteropServices.Marshal.AllocHGlobal((int)need);
            try
            {
                Assert.True(Advapi32Api.GetTokenInformation(hTok, 3, buf, need, out uint written));
                var bytes = new byte[written];
                System.Runtime.InteropServices.Marshal.Copy(buf, bytes, 0, (int)written);
                return bytes;
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buf); }
        }
        finally { Kernel32Api.CloseHandle(hTok); }
    }

    [Fact]
    public void GpuPriority_BlockedTargets_ZeroNativeWrites_And_ThreadPrivilegeIsolatesPrimaryToken()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"CoreSpec-gpu-guard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            int nativeWrites = 0;
            uint selfPid = (uint)Environment.ProcessId;
            var ctrl = new ProcessController(
                new SuspendedLedgerStore(Path.Combine(dir, "ledger.json")), new BoundedLogger(dir),
                () => new HashSet<uint> { selfPid, 88888u },
                (IntPtr _, out D3DKMT_SCHEDULINGPRIORITYCLASS p) => { p = D3DKMT_SCHEDULINGPRIORITYCLASS.Normal; return 0; },
                (IntPtr _, D3DKMT_SCHEDULINGPRIORITYCLASS _) => { Interlocked.Increment(ref nativeWrites); return 0; });

            Rejected(ctrl.SetGpuPriority(0, 1, 2), "BLOCKED_L3");
            Rejected(ctrl.SetGpuPriority(4, 1, 2), "BLOCKED_L3");
            Rejected(ctrl.SetGpuPriority(selfPid, 1, 2, displayName: "notepad.exe"), "BLOCKED_SELF"); // Fake displayName cannot bypass self/owned guard
            Rejected(ctrl.SetGpuPriority(88888u, 1, 2, displayName: "notepad.exe"), "BLOCKED_SELF");
            // Never trusts caller displayName: invalid PID fails before native write, real protected names are read-only verified
            Rejected(ctrl.SetGpuPriority(99999u, 1, 2, displayName: "audiodg.exe"), "PROCESS_NOT_FOUND");
            Rejected(ctrl.SetGpuPriority(99999u, 1, 2, displayName: "dwm.exe"), "PROCESS_NOT_FOUND");
            Rejected(ctrl.SetGpuPriority(99999u, 1, 5, confirmedRealtime: false, displayName: "demo.exe"), "CONFIRMATION_REQUIRED");
            Rejected(ctrl.SetGpuPriority(99999u, 1, 6, displayName: "demo.exe"), "INVALID_GPU_PRIORITY");
            Assert.False(ctrl.InspectGpuPriorityCapability(0, 0).Supported);
            Assert.False(ctrl.InspectGpuPriorityCapability(4, 0).Supported);
            Assert.False(ctrl.InspectGpuPriorityCapability(selfPid, 0).Supported);
            Assert.Equal(0, nativeWrites);

            Assert.Throws<InvalidOperationException>(() =>
            {
                _ = TokenPrivilegeHelper.RunWithThreadPrivilege(TokenPrivilegeHelper.SeIncreaseBasePriorityPrivilege, _ => Task.CompletedTask);
            });
            Assert.Throws<InvalidOperationException>(() =>
            {
                _ = TokenPrivilegeHelper.RunWithThreadPrivilege(TokenPrivilegeHelper.SeIncreaseBasePriorityPrivilege, _ => ValueTask.CompletedTask);
            });

            byte[] before = SnapshotPrimaryTokenPrivileges();
            byte[] during = Array.Empty<byte>();
            _ = TokenPrivilegeHelper.RunWithThreadPrivilege(TokenPrivilegeHelper.SeIncreaseBasePriorityPrivilege, _ =>
            {
                during = SnapshotPrimaryTokenPrivileges();
                return true;
            });
            byte[] after = SnapshotPrimaryTokenPrivileges();
            Assert.Equal(before, during);
            Assert.Equal(before, after);
            Assert.False(Advapi32Api.OpenThreadToken(Kernel32Api.GetCurrentThread(), NativeConstants.TOKEN_QUERY, true, out IntPtr leaked));
            Assert.Equal(IntPtr.Zero, leaked);
            Assert.Equal(NativeConstants.ERROR_NO_TOKEN, System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void GpuPriority_IsolatedJobTarget_InspectsAndSetsSafeLevelWithReadback()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"CoreSpec-gpu-job-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var target = new ProcessControlTests.IsolatedTargetHarness();
            var ctrl = new ProcessController(new SuspendedLedgerStore(Path.Combine(dir, "ledger.json")), new BoundedLogger(dir));
            var cap = ctrl.InspectGpuPriorityCapability(target.RootPid, target.RootCreateTime, allowLegacyGet: true);
            Assert.NotEqual("protected", cap.Reason);
            Rejected(ctrl.SetGpuPriority(target.RootPid, target.RootCreateTime, 5, confirmedRealtime: false), "CONFIRMATION_REQUIRED");
            if (cap.Supported)
            {
                int orig = cap.GpuPriority ?? 2;
                int targetLvl = orig == 1 ? 2 : 1;
                var data = Verified(ctrl.SetGpuPriority(target.RootPid, target.RootCreateTime, targetLvl, displayName: "CoreSpec.TestTarget.exe"));
                Assert.Equal(targetLvl, data.GetProperty("priority").GetInt32());
                Verified(ctrl.SetGpuPriority(target.RootPid, target.RootCreateTime, orig, displayName: "CoreSpec.TestTarget.exe"));
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}
