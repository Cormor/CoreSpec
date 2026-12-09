using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class TelemetryEngineTests
{
    [Fact]
    public unsafe void NativeStructSizes_MatchWindowsX64Abi()
    {
        Assert.Equal(48, sizeof(SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION));
        Assert.Equal(24, sizeof(PDH_FMT_COUNTERVALUE_ITEM_DOUBLE));
        Assert.Equal(56, sizeof(ENUM_SERVICE_STATUS_PROCESS));
        Assert.Equal(1352, sizeof(MIB_IF_ROW2));
        Assert.Equal(80, sizeof(PROCESS_MEMORY_COUNTERS_EX));
        Assert.Equal(24, sizeof(MIB_TCPROW_OWNER_PID));
        Assert.Equal(56, sizeof(MIB_TCP6ROW_OWNER_PID));
        Assert.Equal(12, sizeof(MIB_UDPROW_OWNER_PID));
        Assert.Equal(28, sizeof(MIB_UDP6ROW_OWNER_PID));
    }

    [Fact]
    public void NtProcessSnapshot_OwnProcessOffsets_MatchDotNetProcess()
    {
        using var reader = new NtSystemSnapshotReader();
        var list = new List<RawProcessRecord>(1024);
        int count = reader.ReadAllProcesses(list);
        Assert.True(count > 20, $"Expected >20 OS processes, got {count}");

        uint myPid = (uint)Environment.ProcessId;
        var selfRec = list.FirstOrDefault(r => r.Pid == myPid);
        Assert.Equal(myPid, selfRec.Pid);
        Assert.True(selfRec.CreateTime > 0);
        Assert.True(selfRec.ThreadCount > 0);
        Assert.False(selfRec.IsSuspended);

        using var proc = Process.GetCurrentProcess();
        long expectedPrivate = proc.PrivateMemorySize64;
        long expectedWs = proc.WorkingSet64;

        // PrivateCommitBytes MUST already be in bytes (never multiplied by 4096).
        double commitRatio = selfRec.PrivateCommitBytes / (double)Math.Max(1, expectedPrivate);
        Assert.InRange(commitRatio, 0.5, 2.0);

        double wsRatio = selfRec.WorkingSetBytes / (double)Math.Max(1, expectedWs);
        Assert.InRange(wsRatio, 0.5, 2.0);

        // Zero-thread kernel pseudo-processes must NEVER be reported as suspended.
        foreach (var p in list.Where(r => r.ThreadCount == 0 || r.Pid == 0 || r.Pid == 4))
        {
            Assert.False(p.IsSuspended, $"Process {p.Name} (PID {p.Pid}, threads={p.ThreadCount}) falsely marked suspended");
        }
    }

    [Fact]
    public void CpuTopology_And_PerCoreFormula_InvariantsHold()
    {
        var topo = CpuTopologyDetector.Detect();
        // True machine logical core count >= process-affinity-scoped Environment.ProcessorCount
        Assert.True(topo.LogicalCoreCount >= Environment.ProcessorCount,
            $"LogicalCoreCount ({topo.LogicalCoreCount}) < Environment.ProcessorCount ({Environment.ProcessorCount})");
        Assert.Equal(topo.LogicalCoreCount, topo.Cores.Count);
        Assert.All(topo.Cores, c => Assert.True(c.NominalMaxMhz > 0, $"Core {c.Label} missing NominalMaxMhz"));
        Assert.True(topo.BaseClockGhz >= 0.5 && topo.BaseClockGhz <= 10.0);

        using var engine = new SystemTelemetryEngine();
        // Verify Tier-0 low-overhead sample skips full process scan
        var tier0Frame = engine.SampleOnce(forceProcessScan: false);
        Assert.Empty(tier0Frame.AllProcesses);
        Assert.True(tier0Frame.TotalProcessCount > 20);

        // Verify Tier-1 full process scan collects real processes & enforces L3
        engine.SampleOnce(forceProcessScan: true);
        Thread.Sleep(250);
        var frame = engine.SampleOnce(forceProcessScan: true);

        Assert.Equal(topo.LogicalCoreCount, frame.Cpu.Cores.Count);
        Assert.InRange(frame.Cpu.TimePct, 0.0, 100.0);
        Assert.InRange(frame.Cpu.EquivCores, 0.0, topo.LogicalCoreCount + 0.01);

        foreach (var c in frame.Cpu.Cores)
        {
            Assert.InRange(c.TotalPct, 0.0, 100.0);
            Assert.True(c.UserPct >= 0 && c.KernelPurePct >= 0 && c.DpcPct >= 0 && c.IsrPct >= 0);
            double parts = c.UserPct + c.KernelPurePct + c.DpcPct + c.IsrPct;
            Assert.True(parts <= 100.2, $"Core {c.Label} breakdown exceeded 100%: {parts}");
            Assert.Null(c.TempC); // Honest N/A without Ring0 driver
        }

        // Memory ledger sanity (pages * PageSize)
        Assert.True(frame.Memory.PhysicalTotalGb >= 4.0, $"Unexpected PhysicalTotalGb={frame.Memory.PhysicalTotalGb}");
        Assert.True(frame.Memory.CommitLimitGb >= frame.Memory.PhysicalTotalGb * 0.95);
        Assert.InRange(frame.Memory.PhysicalUsedPct, 0.0, 100.0);

        // DWM & System must be L3 locked
        var dwm = frame.AllProcesses.FirstOrDefault(p => p.Name.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase));
        if (dwm != null) Assert.Equal("L3", dwm.RiskLevel);
        var sys = frame.AllProcesses.FirstOrDefault(p => p.Pid == 4);
        Assert.NotNull(sys);
        Assert.Equal("L3", sys!.RiskLevel);
    }

    [Fact]
    public void Network_DualStackClassification_And_IfTable2_Work()
    {
        Assert.Equal(80, NetworkTelemetryCollector.Ntohs(0x5000));
        Assert.Equal(443, NetworkTelemetryCollector.Ntohs(0xBB01));
        Assert.Equal(8080, NetworkTelemetryCollector.Ntohs(0x901F));

        Assert.Equal("LOOPBACK", NetworkTelemetryCollector.ClassifyIp(IPAddress.Parse("::ffff:127.0.0.1")));
        Assert.Equal("LAN", NetworkTelemetryCollector.ClassifyIp(IPAddress.Parse("::ffff:192.168.1.42")));
        Assert.Equal("LAN", NetworkTelemetryCollector.ClassifyIp(IPAddress.Parse("::ffff:10.0.0.5")));
        Assert.Equal("WAN", NetworkTelemetryCollector.ClassifyIp(IPAddress.Parse("::ffff:8.8.8.8")));
        Assert.Equal("LOOPBACK", NetworkTelemetryCollector.ClassifyIp(IPAddress.IPv6Loopback));
        Assert.Equal("LAN", NetworkTelemetryCollector.ClassifyIp(IPAddress.Parse("fe80::1")));

        using var net = new NetworkTelemetryCollector();
        var t1 = net.CollectAdapters(1.0);
        Assert.NotEmpty(t1.Adapters);
        Assert.Contains(t1.Adapters, a => a.IsLoopback);

        net.RefreshConnections(new Dictionary<uint, string>());
        Assert.True(net.CurrentConnections.Count > 0, "Expected active TCP/UDP endpoints on Windows host");
    }

    [Fact]
    public void ServiceMap_And_ReplaySnapshot_Work()
    {
        var svcMap = ProcessMetadataCache.ReadActiveServicesByPid();
        Assert.NotEmpty(svcMap);

        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true); // Automatically captures initial Tier-1 frame #1

        // Single-frame boundary regression check: must NOT throw ArgumentException when _ringCount == 1
        var singleFrameReplay = engine.BuildSnapshot(new TelemetryViewFilter { MaxRows = 40 }, replayOffsetSec: 1);
        Assert.False(singleFrameReplay.IsReplay);

        Thread.Sleep(200);
        engine.SampleOnce();

        var live = engine.BuildSnapshot(new TelemetryViewFilter { MaxRows = 40 });
        Assert.False(live.IsReplay);
        Assert.True(live.Processes.Count > 0);
        Assert.True(live.Timeline.Count >= 2);
        Assert.True(live.Self.HostPrivateWsMb > 0);

        var replay = engine.BuildSnapshot(new TelemetryViewFilter { MaxRows = 40 }, replayOffsetSec: 1);
        Assert.True(replay.IsReplay);
        Assert.Equal(1, replay.ReplayOffsetSec);
        Assert.True(replay.Processes.Count > 0);
    }
}
