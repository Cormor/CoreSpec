using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public class ProcessSortAndStabilizerTests
{
    [Theory]
    [InlineData(600, 0.5, 1200d, true)]
    [InlineData(2, 0.25, 8d, false)]
    [InlineData(600, 0, null, true)]
    [InlineData(0, 0, null, false)]
    [InlineData(0, 4, 0d, false)]
    [InlineData(600, 200, 3d, true)]
    [InlineData(499, 1, 499d, false)]
    public void CommitRatio_DoesNotInventPhysicalMemory(double commit, double resident, double? expected, bool high)
    {
        var value = SystemTelemetryEngine.EvaluateCommit(commit, resident);
        Assert.Equal(expected, value.Ratio);
        Assert.Equal(high, value.High);
    }

    [Theory]
    [InlineData("commitRatio", true)]
    [InlineData("commitRatio", false)]
    [InlineData("cpuUtil", true)]
    [InlineData("cpuUtil", false)]
    public void MissingReading_FollowsNumericValuesInEitherDirection(string key, bool desc)
    {
        var rows = new[]
        {
            MakeProc(1, "Missing") with { CommitRatio = null, CpuUtilityPct = null },
            MakeProc(2, "Zero") with { CommitRatio = 0, CpuUtilityPct = 0 },
            MakeProc(3, "High") with { CommitRatio = 1200, CpuUtilityPct = 28 }
        };
        var filter = new TelemetryViewFilterSnapshot("all", "", key, desc, "", -1, 40,
            "overview", Array.Empty<string>(), false);
        var expected = desc ? new uint[] { 3, 2, 1 } : new uint[] { 2, 3, 1 };
        Assert.Equal(expected, ProcessProjectionStabilizer.SortProcesses(rows, key, desc).Select(p => p.Pid));
        var (visible, _) = new ProcessProjectionStabilizer().Project(rows, filter);
        Assert.Equal(expected, visible.Select(p => p.Pid));
    }

    [Fact]
    public void Termination_BlocksOldCaptureFromTopPinnedAndTail_ButNotNewPidOwnerOrReplay()
    {
        var rows = Enumerable.Range(101, 21).Select(i => MakeProc((uint)i, "job.exe")).ToArray();
        var state = new ProcessProjectionStabilizer();
        var filter = new TelemetryViewFilterSnapshot("all", "", "pid", false, "", -1, 20, "overview", Array.Empty<string>(), false);
        state.Project(rows, filter);
        state.NotifyProcessTerminated(101, rows[0].CreateTime);
        var (locked, tail) = state.Project(rows, filter with { PinnedKeys = new[] { rows[0].Key } });
        Assert.DoesNotContain(locked, p => p.Pid == 101);
        Assert.Equal(20, tail.FilteredMatchedCount);
        Assert.Equal(0, tail.ProcessCount);
        Assert.DoesNotContain(state.Project(rows, filter).Selected, p => p.Pid == 101);
        Assert.Contains(state.Project(rows, filter, isReplay: true).Selected, p => p.Pid == 101);
        rows[0] = MakeProc(101, "reused.exe", createTime: 1300);
        Assert.Contains(state.Project(rows, filter).Selected, p => p.Key == rows[0].Key);
    }

    [Fact]
    public void RotatingTop80_LetsMatchingRowsAgeOut_AndPinsBeyondRow100()
    {
        long now = 20_000;
        var state = new ProcessProjectionStabilizer(() => now);
        var filter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 80, "overview", Array.Empty<string>(), false);
        ProcessEntry[] At(int t) => Enumerable.Range(0, 177).Select(i =>
            MakeProc((uint)(i + 100), "job.exe", cpu: i >= t && i < t + 80 ? 1 : 0)).ToArray();
        for (int t = 0; t < 97; t++, now += 100) state.Project(At(t), filter);
        var last = At(97);
        var (moving, _) = state.Project(last, filter);
        Assert.InRange(moving.Count, 101, 106);
        var keys = moving.Select(p => p.Key).ToArray();
        now += 200;
        var (pinned, _) = state.Project(last, filter with { PinnedKeys = keys });
        Assert.Equal(keys, pinned.Select(p => p.Key));
        now += 2301;
        var (stable, tail) = state.Project(last, filter);
        Assert.Equal(80, stable.Count);
        Assert.Equal(97, tail.ProcessCount);
        Assert.Equal(177, tail.FilteredMatchedCount);
    }

    [Fact]
    public void MatchingButDroppedFromTop_ExpiresOnce_AndReentryEarnsFreshGrace()
    {
        long now = 100_000;
        var rows = Enumerable.Range(101, 20).Select(i => MakeProc((uint)i, "job.exe", cpu: 2)).ToArray();
        var shifted = rows.Prepend(MakeProc(100, "added.exe")).ToArray();
        var state = new ProcessProjectionStabilizer(() => now);
        var filter = new TelemetryViewFilterSnapshot("all", "", "pid", false, "", -1, 20, "overview", Array.Empty<string>(), false);
        Assert.Equal(20, state.Project(rows, filter).Selected.Count);
        for (int round = 0; round < 2; round++)
        {
            now += 200;
            var (pending, noTail) = state.Project(shifted, filter);
            Assert.Equal(21, pending.Count);
            Assert.Equal("grace_leaving", pending.Single(p => p.Pid == 120).RowState);
            Assert.Equal(0, noTail.ProcessCount);
            now += 2100;
            Assert.Equal(21, state.Project(shifted, filter).Selected.Count);
            if (round == 0)
            {
                now += 200;
                Assert.Equal("normal", state.Project(rows, filter).Selected.Single(p => p.Pid == 120).RowState);
            }
        }
        now += 401;
        var (expired, tail) = state.Project(shifted, filter);
        Assert.Equal(20, expired.Count);
        Assert.DoesNotContain(expired, p => p.Pid == 120);
        Assert.Equal(1, tail.ProcessCount);
        Assert.Equal(2.0, tail.CpuPct);
        Assert.Equal(21, tail.FilteredMatchedCount);
    }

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

    internal static CpuTopology SingleGroupTopology(int count = 4)
    {
        var cores = Enumerable.Range(0, count).Select(i => new CoreTopologyInfo(
            i, i, 0, i % 2 == 0 ? CoreClusterType.Performance : CoreClusterType.Efficiency,
            $"CPU{i}", 3800, CpuSetId: (uint)(100 + i), LogicalProcessorIndex: i)).ToArray();
        return new CpuTopology("Synthetic", count, count, true, count / 2, count / 2, 3.8, cores);
    }

    [Fact]
    public void ClusterMatchesKnownAffinityNotEcoModeAndReplayHasNoActivityGrace()
    {
        var topo = SingleGroupTopology();
        var projection = new ProcessProjectionStabilizer(() => 100, topo);
        var filter = new TelemetryViewFilter { ClusterFilter = "p" }.ToSnapshot();
        var rows = new[]
        {
            MakeProc(1, "eco.exe", cpu: 0.05, eco: true, affinityMask: 4),
            MakeProc(2, "busy.exe", cpu: 10, affinityMask: 2),
            MakeProc(3, "all.exe", affinityMask: 15),
            MakeProc(4, "unknown.exe", cpu: 10),
            MakeProc(5, "idle.exe", cpu: 0, eco: true, affinityMask: 15),
            MakeProc(6, "unverified.exe", createTime: 0, affinityMask: 15)
        };
        Assert.True(topo.AffinityFilterSupported);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(topo,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.True(json.GetProperty("affinityFilterSupported").GetBoolean());
        Assert.Equal(new uint[] { 1, 3 }, projection.Project(rows, filter).Selected.Select(p => p.Pid).OrderBy(id => id));
        var efficiency = filter with { ClusterFilter = "E", SelectedKey = rows[4].Key };
        Assert.Equal(new uint[] { 2, 3 }, projection.Project(rows, efficiency).Selected.Select(p => p.Pid));
        var replay = new[] { rows[1] with { CpuPct = 0 }, rows[2] with { AffinityMask = 1 }, rows[0] with { AffinityMask = 8 } };
        Assert.Equal(1u, Assert.Single(projection.Project(replay, efficiency, isReplay: true).Selected).Pid);
    }

    [Fact]
    public void Core63UsesHighBitAndStaleOrAmbiguousMappingsDoNotAliasGroupZero()
    {
        var rows = new[] { MakeProc(1, "lo.exe", affinityMask: 1), MakeProc(2, "hi.exe", affinityMask: 1UL << 63) };
        var filter = new TelemetryViewFilter { CoreFilterIndex = 63 }.ToSnapshot();
        var projection = new ProcessProjectionStabilizer(topology: SingleGroupTopology(64));
        Assert.Equal(2u, Assert.Single(projection.Project(rows, filter).Selected).Pid);
        Assert.Equal(2, projection.Project(rows, filter with { CoreFilterIndex = 64 }).Selected.Count);

        var first = SingleGroupTopology().Cores[0];
        var second = SingleGroupTopology().Cores[1];
        foreach (var invalid in new[]
        {
            second with { Group = 1, LogicalIndex = 64, LogicalProcessorIndex = 0 },
            second with { CpuSetId = 0 }, second with { CpuSetId = first.CpuSetId },
            second with { LogicalProcessorIndex = 0 }, second with { LogicalProcessorIndex = 64, LogicalIndex = 64 },
            second with { LogicalProcessorIndex = 0, LogicalIndex = 0 }
        })
        {
            var topo = new CpuTopology("Unmapped", 2, 2, true, 1, 1, 3.8, new[] { first, invalid });
            Assert.False(topo.AffinityFilterSupported);
            var unmapped = new ProcessProjectionStabilizer(topology: topo);
            Assert.Equal(2, unmapped.Project(rows, filter with { CoreFilterIndex = 0 }).Selected.Count);
            Assert.Equal(2, unmapped.Project(rows, filter with { ClusterFilter = "P" }).Selected.Count);
        }
    }

    [Fact]
    public void CoreFilter_WallClock3000msHysteresis_And_AffinityMaskGuard()
    {
        long now = 20_000;
        var stabilizer = new ProcessProjectionStabilizer(() => now, SingleGroupTopology());
        var filter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", CoreFilterIndex: 0, 40, "overview", Array.Empty<string>(), false);

        // PID 1: affinity core 0 (0b01), active
        // PID 2: affinity core 1 only (0b10), active -> MUST be excluded
        // PID 3: affinity 0 (access denied) cannot prove eligibility
        var frame1 = new[]
        {
            MakeProc(1, "core0.exe", cpu: 5.0, affinityMask: 0b01UL),
            MakeProc(2, "core1.exe", cpu: 5.0, affinityMask: 0b10UL),
            MakeProc(3, "denied.exe", cpu: 5.0, affinityMask: 0UL)
        };
        var (r1, _) = stabilizer.Project(frame1, filter);
        Assert.Contains(r1, p => p.Pid == 1);
        Assert.DoesNotContain(r1, p => p.Pid == 2);
        Assert.DoesNotContain(r1, p => p.Pid == 3);

        // +2000ms: PID 1 drops to 0% CPU -> still retained by 3000ms core-filter hysteresis
        now += 2000;
        var frame2 = new[]
        {
            MakeProc(1, "core0.exe", cpu: 0.0, affinityMask: 0b01UL),
            MakeProc(3, "denied.exe", cpu: 5.0, affinityMask: 0UL)
        };
        var (r2, _) = stabilizer.Project(frame2, filter);
        Assert.Contains(r2, p => p.Pid == 1 && p.RowState == "normal");

        now += 1000;
        Assert.Equal(1u, Assert.Single(stabilizer.Project(frame2, filter).Selected).Pid);
        now++;
        // Neither the general leaving grace nor hover may extend the 3s activity window.
        Assert.Empty(stabilizer.Project(frame2, filter).Selected);
        Assert.Empty(stabilizer.Project(frame2, filter with { PinnedKeys = new[] { frame2[0].Key } }).Selected);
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

    [Fact]
    public void NtSystemSnapshotReader_CurrentProcessSessionId_MatchesKernel32ProcessIdToSessionId()
    {
        uint myPid = (uint)Environment.ProcessId;
        Assert.True(Kernel32Api.ProcessIdToSessionId(myPid, out uint expectedSessionId));

        using var reader = new NtSystemSnapshotReader();
        var list = new List<RawProcessRecord>(512);
        int count = reader.ReadAllProcesses(list, out bool complete);
        Assert.True(count > 0);
        Assert.True(complete);

        var self = list.FirstOrDefault(r => r.Pid == myPid);
        Assert.Equal(myPid, self.Pid);
        Assert.Equal(expectedSessionId, self.SessionId);
    }

    [Fact]
    public void LocateKey_IncludesLowRankProcessBeyondMaxRows_AndDoesNotFabricateInReplay()
    {
        var stabilizer = new ProcessProjectionStabilizer(() => 1000);
        var all = new List<ProcessEntry>(300);
        for (uint i = 1; i <= 300; i++)
        {
            all.Add(MakeProc(i, $"app_{i:D3}.exe", cpu: 301 - i, mem: 100, commit: 120));
        }

        var rank260 = all[259]; // 0-indexed 259 => rank 260, well beyond MaxRows=80
        var filter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, MaxRows: 80, "overview",
            Array.Empty<string>(), false, LocateKey: rank260.Key);
        var (selected, tail) = stabilizer.Project(all, filter);

        Assert.Contains(selected, p => p.Key == rank260.Key);
        Assert.Equal(300, tail.FilteredMatchedCount);
        Assert.Equal(300 - selected.Count, tail.ProcessCount);

        // Replay mode: LocateKey pointing to an absent historical process (even if alive in live frame) must NEVER fabricate a row.
        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true);
        var live = engine.SampleOnce(forceProcessScan: true);
        const long histTs = 1_700_009_000_000;
        var histTick = new HistoryTickSummary(histTs, "12:20:00", 20, 22, 1.0, 40, 45, 5, 2, false, null);
        var histProcs = new[] { new HistoryTopProcess(8101, 500001, "hist-only.exe", 15, 0.8, 120, 140, 0, 0, 0) };
        engine.InjectHistoryFrameForTest(new HistoryFrame(histTick, new[] { 20.0 }, histProcs));

        var liveOnlyProc = MakeProc(8101, "same-pid-new-instance.exe", cpu: 30) with { Key = "8101:999999", CreateTime = 999999 };
        engine.InjectProcessFrameForTest(live with
        {
            TimestampMs = histTs + 1000,
            AllProcesses = new List<ProcessEntry> { liveOnlyProc }
        });

        var replayFilter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 40, "overview",
            Array.Empty<string>(), false, LocateKey: "8101:999999");
        var replay = engine.BuildSnapshot(replayFilter, replayOffsetSec: 1, replayTimestampMs: histTs);
        Assert.True(replay.IsReplay);
        Assert.DoesNotContain(replay.Processes, p => p.Key == "8101:999999");
        Assert.Single(replay.Processes, p => p.Key == "8101:500001");
    }
}
