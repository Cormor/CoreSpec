using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class ProcessSortAndStabilizerTests
{
    private static ProcessEntry MakeProc(
        uint pid,
        string name,
        double cpu = 1.0,
        double mem = 100.0,
        double commit = 120.0,
        double ioRead = 0,
        double ioWrite = 0,
        double netDown = 0,
        double netUp = 0,
        double netLoop = 0,
        int conns = 0,
        uint threads = 4,
        uint handles = 100,
        int priority = 8,
        long createTime = 1000,
        uint ppid = 4,
        string risk = "L0",
        bool suspended = false,
        bool eco = false,
        string publisher = "Pub",
        string services = "",
        string exePath = @"C:\app.exe",
        double[]? cpuHist = null,
        ulong affinityMask = 0,
        string category = "app")
    {
        return new ProcessEntry(
            Key: $"{pid}:{createTime}",
            Pid: pid,
            ParentPid: ppid,
            CreateTime: createTime,
            Name: name,
            FamilyKey: name.ToLowerInvariant(),
            Category: category,
            RiskLevel: risk,
            IsCritical: risk == "L3",
            IsSelfOrOwned: false,
            IsSuspended: suspended,
            IsEcoMode: eco,
            CpuPct: cpu,
            CpuUtilityPct: cpu * 1.1,
            EquivCores: cpu / 10.0,
            PrivateWsMb: mem,
            WorkingSetMb: mem + 20,
            CommitMb: commit,
            CommitRatio: mem >= 1 ? Math.Round(commit / mem, 2) : 1.0,
            IsCommitInversion: commit >= 500 && mem >= 1 && commit / mem >= 3.0,
            IoReadMbSec: ioRead,
            IoWriteMbSec: ioWrite,
            Threads: threads,
            Handles: handles,
            BasePriority: priority,
            ActiveConnections: conns,
            PrimaryNetDomain: conns > 0 ? "WAN" : "-",
            PortsSummary: conns > 0 ? ":443" : "-",
            Publisher: publisher,
            Description: name,
            ExePath: exePath,
            ServicesSummary: services,
            CpuHist: cpuHist ?? new[] { cpu },
            NetDownBytesSec: netDown,
            NetUpBytesSec: netUp,
            NetTotalBytesSec: netDown + netUp,
            NetLoopbackBytesSec: netLoop,
            RowState: "normal",
            AffinityMask: affinityMask,
            SparkPeak: (cpuHist != null && cpuHist.Length > 0) ? Math.Max(cpu, cpuHist.Max()) : cpu);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("pid")]
    [InlineData("ppid")]
    [InlineData("cpu")]
    [InlineData("cpuUtil")]
    [InlineData("spark")]
    [InlineData("mem")]
    [InlineData("workingSet")]
    [InlineData("commit")]
    [InlineData("commitRatio")]
    [InlineData("disk")]
    [InlineData("ioRead")]
    [InlineData("ioWrite")]
    [InlineData("netTotal")]
    [InlineData("net")]
    [InlineData("netDown")]
    [InlineData("netUp")]
    [InlineData("netLoopback")]
    [InlineData("netConns")]
    [InlineData("threads")]
    [InlineData("handles")]
    [InlineData("status")]
    [InlineData("risk")]
    [InlineData("priority")]
    [InlineData("startTime")]
    [InlineData("publisher")]
    [InlineData("services")]
    [InlineData("exePath")]
    public void All27Columns_SortAscendingAndDescendingCorrectly(string sortBy)
    {
        var low = MakeProc(
            pid: 100, name: "alpha.exe", cpu: 5.0, mem: 50, commit: 60,
            ioRead: 1.0, ioWrite: 2.0, netDown: 1000, netUp: 500, netLoop: 100,
            conns: 1, threads: 2, handles: 50, priority: 4, createTime: 1000, ppid: 10,
            risk: "L0", suspended: false, eco: false,
            publisher: "Acme", services: "Asvc", exePath: @"C:\a\alpha.exe",
            cpuHist: new[] { 2.0, 5.0 });

        var high = MakeProc(
            pid: 200, name: "zeta.exe", cpu: 25.0, mem: 500, commit: 2000,
            ioRead: 20.0, ioWrite: 30.0, netDown: 90000, netUp: 45000, netLoop: 8000,
            conns: 12, threads: 32, handles: 900, priority: 13, createTime: 5000, ppid: 50,
            risk: "L3", suspended: true, eco: false,
            publisher: "ZetaCorp", services: "Zsvc", exePath: @"Z:\z\zeta.exe",
            cpuHist: new[] { 5.0, 88.0 });

        var list = new[] { low, high };

        var desc = ProcessProjectionStabilizer.SortProcesses(list, sortBy, sortDesc: true).ToList();
        Assert.Equal(high.Pid, desc[0].Pid);
        Assert.Equal(low.Pid, desc[1].Pid);

        var asc = ProcessProjectionStabilizer.SortProcesses(list, sortBy, sortDesc: false).ToList();
        Assert.Equal(low.Pid, asc[0].Pid);
        Assert.Equal(high.Pid, asc[1].Pid);
    }

    [Fact]
    public void SortProcesses_UsesDeterministicTieBreakers_CpuThenPidThenCreateTime()
    {
        var p1 = MakeProc(pid: 300, name: "same.exe", cpu: 10.0, createTime: 2000);
        var p2 = MakeProc(pid: 100, name: "same.exe", cpu: 10.0, createTime: 3000);
        var p3 = MakeProc(pid: 100, name: "same.exe", cpu: 10.0, createTime: 1000);
        var p4 = MakeProc(pid: 400, name: "same.exe", cpu: 20.0, createTime: 5000);

        var ordered = ProcessProjectionStabilizer.SortProcesses(new[] { p1, p2, p3, p4 }, "name", sortDesc: false).ToList();
        Assert.Equal(new[] { p4.Key, p3.Key, p2.Key, p1.Key }, ordered.Select(x => x.Key).ToArray());
    }

    [Fact]
    public void AutoNumericHysteresis_WallClock1800msAndSignificantLead()
    {
        long now = 10_000;
        var stabilizer = new ProcessProjectionStabilizer(() => now);
        var filter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 40, "overview", Array.Empty<string>(), false);

        // Initial frame: A (10.0%) ahead of B (9.9%)
        var (r1, _) = stabilizer.Project(new[] { MakeProc(1, "A", cpu: 10.0), MakeProc(2, "B", cpu: 9.9) }, filter);
        Assert.Equal(new uint[] { 1, 2 }, r1.Select(p => p.Pid).ToArray());

        // Frame 2 (+500ms): B edges ahead by 0.1% (< max(3%, 0.15%)) -> held back!
        now += 500;
        var (r2, _) = stabilizer.Project(new[] { MakeProc(1, "A", cpu: 10.0), MakeProc(2, "B", cpu: 10.1) }, filter);
        Assert.Equal(new uint[] { 1, 2 }, r2.Select(p => p.Pid).ToArray());

        // Frame 3 (+1900ms sustained lead): B finally takes #1!
        now += 1900;
        var (r3, _) = stabilizer.Project(new[] { MakeProc(1, "A", cpu: 10.0), MakeProc(2, "B", cpu: 10.1) }, filter);
        Assert.Equal(new uint[] { 2, 1 }, r3.Select(p => p.Pid).ToArray());

        // Frame 4 (+100ms): A jumps to 20.0% (>> 3% lead) -> immediate swap!
        now += 100;
        var (r4, _) = stabilizer.Project(new[] { MakeProc(1, "A", cpu: 20.0), MakeProc(2, "B", cpu: 10.1) }, filter);
        Assert.Equal(new uint[] { 1, 2 }, r4.Select(p => p.Pid).ToArray());
    }

    [Fact]
    public void CoreFilter_WallClock3000msHysteresis_And_AffinityMaskGuard()
    {
        long now = 20_000;
        var stabilizer = new ProcessProjectionStabilizer(() => now);
        var filter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", CoreFilterIndex: 0, 40, "overview", Array.Empty<string>(), false);

        // PID 1: affinity core 0 (0b01), active
        // PID 2: affinity core 1 only (0b10), active -> MUST be excluded
        // PID 3: affinity 0 (access denied), active -> MUST NOT be excluded
        var frame1 = new[]
        {
            MakeProc(1, "core0.exe", cpu: 5.0, affinityMask: 0b01UL),
            MakeProc(2, "core1.exe", cpu: 5.0, affinityMask: 0b10UL),
            MakeProc(3, "denied.exe", cpu: 5.0, affinityMask: 0UL)
        };
        var (r1, _) = stabilizer.Project(frame1, filter);
        Assert.Contains(r1, p => p.Pid == 1);
        Assert.DoesNotContain(r1, p => p.Pid == 2);
        Assert.Contains(r1, p => p.Pid == 3);

        // +2000ms: PID 1 drops to 0% CPU -> still retained by 3000ms core-filter hysteresis
        now += 2000;
        var frame2 = new[]
        {
            MakeProc(1, "core0.exe", cpu: 0.0, affinityMask: 0b01UL),
            MakeProc(3, "denied.exe", cpu: 5.0, affinityMask: 0UL)
        };
        var (r2, _) = stabilizer.Project(frame2, filter);
        Assert.Contains(r2, p => p.Pid == 1 && p.RowState == "normal");

        // +1500ms (total 3500ms > 3000ms): leaves core filter, enters grace_leaving (2500ms)
        now += 1500;
        var (r3, _) = stabilizer.Project(frame2, filter);
        Assert.Contains(r3, p => p.Pid == 1 && p.RowState == "grace_leaving");

        // +2600ms (> 2500ms grace_leaving): finally disappears
        now += 2600;
        var (r4, _) = stabilizer.Project(frame2, filter);
        Assert.DoesNotContain(r4, p => p.Pid == 1);
    }

    [Fact]
    public void GraceExited_OnlyInHoverLocked_And_ActiveTerminationSkipsGrace()
    {
        long now = 50_000;
        var stabilizer = new ProcessProjectionStabilizer(() => now);
        var p1 = MakeProc(10, "worker.exe", cpu: 15.0);
        var p2 = MakeProc(20, "victim.exe", cpu: 12.0);
        var p3 = MakeProc(30, "other.exe", cpu: 5.0);

        var autoFilter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 40, "overview", Array.Empty<string>(), false);
        stabilizer.Project(new[] { p1, p2, p3 }, autoFilter);

        // In AUTO mode, exited process p1 is NEVER retained as grace_exited
        now += 500;
        var (autoAfterExit, _) = stabilizer.Project(new[] { p2, p3 }, autoFilter);
        Assert.DoesNotContain(autoAfterExit, p => p.Pid == 10);

        // In HOVER_LOCKED mode, pinned exited process p2 IS retained as grace_exited
        var lockedFilter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 40, "overview", new[] { p2.Key, p3.Key }, false);
        stabilizer.Project(new[] { p2, p3 }, lockedFilter);

        now += 500;
        var (lockedAfterExit, _) = stabilizer.Project(new[] { p3 }, lockedFilter);
        var exitedRow = lockedAfterExit.FirstOrDefault(p => p.Pid == 20);
        Assert.NotNull(exitedRow);
        Assert.Equal("grace_exited", exitedRow!.RowState);
        Assert.Equal(0, exitedRow.CpuPct);

        // Active termination via NotifyProcessTerminated immediately skips Grace!
        stabilizer.NotifyProcessTerminated(p2.Pid, p2.CreateTime);
        now += 100;
        var (afterTerminate, _) = stabilizer.Project(new[] { p3 }, lockedFilter);
        Assert.DoesNotContain(afterTerminate, p => p.Pid == 20);
    }

    [Fact]
    public void TailSummary_CountsOnlyOmittedFilteredMatches()
    {
        var stabilizer = new ProcessProjectionStabilizer(() => 1000);
        var all = new List<ProcessEntry>();
        // 25 browser processes + 50 system processes
        for (uint i = 1; i <= 25; i++)
        {
            all.Add(MakeProc(i, $"edge_{i}.exe", cpu: 30 - i, mem: 100, commit: 150, netDown: 1000, netUp: 500, conns: 2, threads: 10, handles: 50, category: "browser"));
        }
        for (uint i = 100; i < 150; i++)
        {
            all.Add(MakeProc(i, $"sys_{i}.exe", cpu: 1, mem: 50, commit: 50, category: "system"));
        }

        // Filter category = "browser", MaxRows = 20 -> 25 matched, 20 shown, 5 omitted (NOT 55!)
        var filter = new TelemetryViewFilterSnapshot("browser", "", "cpu", true, "", -1, MaxRows: 20, "overview", Array.Empty<string>(), false);
        var (selected, tail) = stabilizer.Project(all, filter);

        Assert.Equal(20, selected.Count);
        Assert.Equal(25, tail.FilteredMatchedCount);
        Assert.Equal(5, tail.ProcessCount);
        Assert.Equal(5000, tail.NetDownBytesSec);
        Assert.Equal(2500, tail.NetUpBytesSec);
        Assert.Equal(50, tail.Threads);
        Assert.Equal(250, tail.Handles);
        Assert.Equal(10, tail.ActiveConnections);
    }

    [Fact]
    public void ClusterFilter_All_CaseInsensitive_MatchesAllClusters_And_SparkSortsBySparkPeak()
    {
        var stabilizer = new ProcessProjectionStabilizer(() => 1000);
        var p1 = MakeProc(1, "low-now-high-peak.exe", cpu: 2.0, cpuHist: Array.Empty<double>()) with { SparkPeak = 88.5 };
        var p2 = MakeProc(2, "high-now-low-peak.exe", cpu: 20.0, cpuHist: Array.Empty<double>()) with { SparkPeak = 20.0 };

        foreach (string clusterAll in new[] { "all", "ALL", "" })
        {
            var filter = new TelemetryViewFilterSnapshot("all", "", "spark", true, clusterAll, -1, 40, "overview", Array.Empty<string>(), false);
            var (selected, _) = stabilizer.Project(new[] { p1, p2 }, filter);
            Assert.Equal(2, selected.Count);
            Assert.Equal(1u, selected[0].Pid);
        }
    }

    [Fact]
    public void ExactPortSearch_Port80DoesNotMatchPort8080_InProcessesAndConnections()
    {
        var stabilizer = new ProcessProjectionStabilizer(() => 1000);
        var p80 = MakeProc(10, "nginx.exe", conns: 1) with { PortsSummary = ":80, :443" };
        var p8080 = MakeProc(20, "tomcat.exe", conns: 1) with { PortsSummary = ":8080, :8443" };
        var pMixed = MakeProc(30, "proxy.exe", conns: 1) with { PortsSummary = ":8080, :80 +2" };

        var filter80 = new TelemetryViewFilterSnapshot("all", ":80", "cpu", true, "", -1, 40, "overview", Array.Empty<string>(), false);
        var (res80, _) = stabilizer.Project(new[] { p80, p8080, pMixed }, filter80);
        Assert.Equal(new uint[] { 10, 30 }, res80.Select(x => x.Pid).OrderBy(x => x).ToArray());

        var filter8080 = new TelemetryViewFilterSnapshot("all", ":8080", "cpu", true, "", -1, 40, "overview", Array.Empty<string>(), false);
        var (res8080, _) = stabilizer.Project(new[] { p80, p8080, pMixed }, filter8080);
        Assert.Equal(new uint[] { 20, 30 }, res8080.Select(x => x.Pid).OrderBy(x => x).ToArray());

        // Also check Network connection exact :port search & IPv6 "::1" preservation
        var conns = new[]
        {
            new NetworkConnectionEntry(1, "web.exe", "TCP", "ESTAB", "192.168.1.5", 50000, "93.184.216.34", 80, "WAN"),
            new NetworkConnectionEntry(2, "dev.exe", "TCP", "ESTAB", "192.168.1.5", 50001, "192.168.1.9", 8080, "LAN"),
            new NetworkConnectionEntry(3, "api.exe", "TCP", "LISTEN", "0.0.0.0", 18000, "*", 0, "LISTEN"),
            new NetworkConnectionEntry(4, "loop.exe", "TCP6", "ESTAB", "::1", 9000, "::1", 9001, "LOOPBACK")
        };

        var connFilter80 = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 40, "network", Array.Empty<string>(), false, null, "ALL", ":80");
        var (c80, _, c80Count) = SystemTelemetryEngine.FilterSortConnections(conns, connFilter80);
        Assert.Equal(1, c80Count);
        Assert.Equal(1u, c80[0].Pid);

        var connFilterIpv6 = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 40, "network", Array.Empty<string>(), false, null, "ALL", "::1");
        var (cIpv6, _, cIpv6Count) = SystemTelemetryEngine.FilterSortConnections(conns, connFilterIpv6);
        Assert.Equal(1, cIpv6Count);
        Assert.Equal(4u, cIpv6[0].Pid);
    }
}
