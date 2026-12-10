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

    [Fact]
    public async Task Tier0_RunLoop_RemainsLockedAt1000ms_EvenWhenSampleIntervalIs100ms()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSampleIntervalMs(100);
        Assert.Equal(100, engine.SampleIntervalMs);

        int count = 0;
        engine.FrameCaptured += _ => Interlocked.Increment(ref count);

        engine.Start();
        await Task.Delay(2200);
        int observed = Volatile.Read(ref count);

        Assert.InRange(observed, 1, 3);
    }

    [Fact]
    public async Task Tier1_HighFrequency100ms_FrameSeqMonotonic_And_Layer2UsesIndependentProcScanDt()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetSampleIntervalMs(100);
        engine.SetTier1Active(true);

        var fastSeqs = new List<long>();
        var fullSeqs = new List<long>();
        var scanDts = new List<double>();
        var sync = new object();

        engine.FastFrameCaptured += fast =>
        {
            lock (sync) fastSeqs.Add(fast.FrameSeq);
        };
        engine.FrameCaptured += frame =>
        {
            lock (sync)
            {
                fullSeqs.Add(frame.FrameSeq);
                scanDts.Add(engine.LastProcessScanDtSec);
            }
        };

        engine.Start();
        await Task.Delay(1500);
        engine.SetTier1Active(false);

        long[] fastArr;
        long[] fullArr;
        double[] dtArr;
        lock (sync)
        {
            fastArr = fastSeqs.ToArray();
            fullArr = fullSeqs.ToArray();
            dtArr = scanDts.ToArray();
        }

        Assert.True(fastArr.Length >= 6, $"Expected >=6 fast frames at 100ms, got {fastArr.Length}");
        for (int i = 1; i < fastArr.Length; i++)
            Assert.True(fastArr[i] > fastArr[i - 1], $"Fast FrameSeq not strictly monotonic at {i}: {fastArr[i - 1]} -> {fastArr[i]}");

        Assert.True(fullArr.Length >= 3, $"Expected >=3 full Layer 2 frames, got {fullArr.Length}");
        for (int i = 1; i < fullArr.Length; i++)
            Assert.True(fullArr[i] > fullArr[i - 1], $"Full FrameSeq not strictly monotonic at {i}: {fullArr[i - 1]} -> {fullArr[i]}");

        // Layer 2 T_proc >= 200ms: scans after the initial warmup scan must reflect >= 160ms independent step, NOT Layer 1's 50ms tick
        for (int i = 1; i < dtArr.Length; i++)
            Assert.True(dtArr[i] >= 0.16, $"Layer 2 procDtSec[{i}] = {dtArr[i]:F3}s must use independent _prevProcScanTicks (>=0.16s)");

        await Task.Delay(150);
        var finalFull = engine.SampleOnce(forceProcessScan: true);
        Assert.True(finalFull.FrameSeq > fastArr[^1] && finalFull.FrameSeq > fullArr[^1]);
        Assert.All(finalFull.AllProcesses, p => Assert.InRange(p.CpuPct, 0.0, 100.0));
    }

    [Fact]
    public async Task FastFrameSubscriberThrows_DoesNotDeadlockLayer2OrStopRefresh()
    {
        using var engine = new SystemTelemetryEngine();
        int fastThrows = 0;
        var fullSeqs = new List<long>();
        var sync = new object();

        engine.FastFrameCaptured += _ =>
        {
            Interlocked.Increment(ref fastThrows);
            throw new InvalidOperationException("Simulated cross-thread WebView2 COM exception");
        };
        engine.FrameCaptured += frame =>
        {
            lock (sync) fullSeqs.Add(frame.FrameSeq);
        };

        engine.SetSampleIntervalMs(100);
        engine.SetTier1Active(true);
        engine.Start();

        await Task.Delay(1200);

        int countAfter100ms;
        long lastSeqAfter100ms;
        lock (sync)
        {
            countAfter100ms = fullSeqs.Count;
            lastSeqAfter100ms = fullSeqs.Count > 0 ? fullSeqs[^1] : 0;
        }

        Assert.True(Volatile.Read(ref fastThrows) >= 2,
            $"Expected throwing FastFrameCaptured subscriber >=2 times at 100ms, got {Volatile.Read(ref fastThrows)}");
        Assert.True(countAfter100ms >= 2,
            $"Expected >=2 full Layer 2 FrameCaptured frames despite FastFrameCaptured throwing, got {countAfter100ms}");

        engine.SetSampleIntervalMs(500);
        await Task.Delay(1300);

        int countAfter500ms;
        long[] allSeqs;
        lock (sync)
        {
            allSeqs = fullSeqs.ToArray();
            countAfter500ms = allSeqs.Length - countAfter100ms;
        }

        Assert.True(countAfter500ms >= 1,
            $"Expected >=1 additional FrameCaptured frame after switching to 500ms, got {countAfter500ms}");
        Assert.True(allSeqs[^1] > lastSeqAfter100ms);
        for (int i = 1; i < allSeqs.Length; i++)
        {
            Assert.True(allSeqs[i] > allSeqs[i - 1],
                $"FrameSeq not monotonic at {i}: {allSeqs[i - 1]} -> {allSeqs[i]}");
        }
    }
}
