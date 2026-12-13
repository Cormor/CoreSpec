using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using CoreSpec.Control;
using CoreSpec.Host;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

public sealed class PerfOptimizationS2Tests
{
    private sealed class InlineSyncContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    private sealed class TempHostFixture : IDisposable
    {
        public string TempDir { get; }
        public BoundedLogger Logger { get; }
        public SettingsStore SettingsStore { get; }
        public SuspendedLedgerStore Ledger { get; }
        public SystemTelemetryEngine Engine { get; }
        public ProcessController ProcessCtrl { get; }
        public MainConsoleHost Host { get; }
        public List<JsonDocument> Messages { get; } = new();
        private readonly object _msgLock = new();

        public TempHostFixture(string? initialView = null)
        {
            TempDir = Path.Combine(Path.GetTempPath(), "CoreSpecPerfS2Tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(TempDir);
            Logger = new BoundedLogger(Path.Combine(TempDir, "logs"));
            SettingsStore = new SettingsStore(Path.Combine(TempDir, "settings.json"));
            Ledger = new SuspendedLedgerStore(Path.Combine(TempDir, "suspended-ledger.json"));
            Engine = new SystemTelemetryEngine();
            ProcessCtrl = new ProcessController(Ledger, Logger);

            var prevCtx = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new InlineSyncContext());
                Host = new MainConsoleHost(
                    Engine,
                    ProcessCtrl,
                    new StartupManager(),
                    new ServiceManager(),
                    new AutoStartManager("CoreSpec_UnitTest_S2_Unused"),
                    SettingsStore,
                    new EmbeddedAssetStore(),
                    Logger,
                    _ => { },
                    () => { },
                    initialView: initialView);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevCtx);
            }

            Host.OutboundMessageObserverForTest = json =>
            {
                lock (_msgLock)
                {
                    Messages.Add(JsonDocument.Parse(json));
                }
            };
        }

        public async Task<JsonElement> InvokeAsync(string cmd, object? payloadObj = null)
        {
            string reqId = "s2_" + Guid.NewGuid().ToString("N");
            JsonElement payload = default;
            if (payloadObj != null)
            {
                string raw = JsonSerializer.Serialize(payloadObj, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                using var doc = JsonDocument.Parse(raw);
                payload = doc.RootElement.Clone();
            }

            await Host.DispatchCommandForTestAsync(reqId, cmd, payload);

            lock (_msgLock)
            {
                for (int i = Messages.Count - 1; i >= 0; i--)
                {
                    var root = Messages[i].RootElement;
                    if (root.TryGetProperty("type", out var t) && t.GetString() == "reply" &&
                        root.TryGetProperty("reqId", out var r) && r.GetString() == reqId)
                    {
                        return root.Clone();
                    }
                }
            }

            throw new InvalidOperationException($"No reply captured for command {cmd}");
        }

        public List<JsonElement> DrainTelemetryEvents()
        {
            lock (_msgLock)
            {
                return Messages
                    .Select(d => d.RootElement)
                    .Where(e => e.TryGetProperty("type", out var t) && t.GetString() == "telemetry")
                    .Select(e => e.Clone())
                    .ToList();
            }
        }

        public int CountTelemetryEvents()
        {
            lock (_msgLock)
            {
                return Messages.Count(d =>
                    d.RootElement.TryGetProperty("type", out var t) && t.GetString() == "telemetry");
            }
        }

        public void Dispose()
        {
            lock (_msgLock)
            {
                foreach (var d in Messages) d.Dispose();
                Messages.Clear();
            }
            Engine.Dispose();
            try { Directory.Delete(TempDir, recursive: true); } catch { }
        }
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
        string description = "Desc",
        string services = "wuauserv",
        string exePath = @"C:\app.exe",
        double[]? cpuHist = null)
    {
        return new ProcessEntry(
            Key: $"{pid}:{createTime}",
            Pid: pid,
            ParentPid: ppid,
            CreateTime: createTime,
            Name: name,
            FamilyKey: name.ToLowerInvariant(),
            Category: "app",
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
            PrimaryNetDomain: "NONE",
            PortsSummary: "",
            Publisher: publisher,
            Description: description,
            ExePath: exePath,
            ServicesSummary: services,
            CpuHist: cpuHist ?? new[] { cpu },
            NetDownBytesSec: netDown,
            NetUpBytesSec: netUp,
            NetTotalBytesSec: netDown + netUp,
            NetLoopbackBytesSec: netLoop,
            RowState: "normal",
            AffinityMask: 0xFF,
            SparkPeak: (cpuHist != null && cpuHist.Length > 0) ? cpuHist.Max() : cpu);
    }

    private static TelemetrySnapshot MakeSnapshot(
        long timelineVersion,
        IReadOnlyList<ProcessEntry> processes,
        ProcessEntry? selected = null)
    {
        var cores = new[]
        {
            new CoreSample(0, "C0", "P", 25, 20, 5, 0.1, 0.1, 4.0, 52.0)
        };
        var drives = new[]
        {
            new DiskDriveTelemetry("C:", "Windows", 10, 5, 50, 50, 1.5, 0.2, 5.0, 500, 200, 42.0, "ok")
        };
        var adapters = new[]
        {
            new NetworkAdapterTelemetry("Ethernet", "Intel NIC", false, true, 1000, 5.0, 1.0, 50, 10, false)
        };
        var timeline = new[]
        {
            new HistoryTickSummary(1000, "12:00:00", 25, 26, 2.0, 50, 40, 15, 6, false, null)
        };

        return new TelemetrySnapshot(
            TimestampMs: 1000,
            TimeLabel: "12:00:00",
            IsReplay: false,
            ReplayOffsetSec: 0,
            TotalProcessCount: processes.Count,
            TotalThreadCount: 100,
            TotalHandleCount: 1000,
            HealthLevel: "healthy",
            HealthReason: "ok",
            Cpu: new CpuTelemetry("CPU", 8, 8, false, 8, 0, 3.6, 4.0, 25, 26, 2.0, 20, 5, 0.1, 0.1, 55.0, cores),
            Memory: new MemoryTelemetry(32, 16, 16, 50, 18, 40, 20, 45, 8, 12, 0.4, 3.2, 1.0, 0.2, 0.4, 0.2, 1.5, true, 0, 1.0, null),
            Disk: new DiskTelemetry(10, 5, 100, 1.5, 0.2, drives),
            Network: new NetworkTelemetry(5.0, 1.0, 0.1, 0.1, 12, 3, 1, 2, 9, adapters, Array.Empty<NetworkConnectionEntry>()),
            Gpu: new GpuTelemetry(false, Array.Empty<GpuDeviceTelemetry>()),
            Self: new SelfOverheadTelemetry(1, 0.1, 20, 0, 0, 0.4, 0.8, 10, 8, 120),
            Processes: processes,
            Tail: new TailSummary(0, 0, 0, 0, 0, 0, 0),
            Timeline: timeline,
            Spikes: Array.Empty<SpikeEvent>(),
            SuspendedLedgerCount: 0,
            FrameSeq: 1,
            SelectedProcess: selected,
            TimelineVersion: timelineVersion);
    }

    [Fact]
    public void NtSystemSnapshotReader_LazyAllocation_Release_Reallocation_And_NameCacheParity()
    {
        using var reader = new NtSystemSnapshotReader();
        Assert.False(reader.HasProcessBuffer);
        Assert.Equal(0u, reader.ProcessBufferSizeBytes);

        var cachedList = new List<RawProcessRecord>(256);
        int count1 = reader.ReadAllProcesses(cachedList, reuseNameCache: true);
        Assert.True(count1 > 0);
        Assert.True(reader.HasProcessBuffer);
        Assert.True(reader.ProcessBufferSizeBytes >= 2 * 1024 * 1024);

        // Second call with name cache enabled & disabled should both capture current process accurately
        uint selfPid = unchecked((uint)Environment.ProcessId);
        var uncachedList = new List<RawProcessRecord>(256);
        int count2 = reader.ReadAllProcesses(cachedList, reuseNameCache: true);
        int count3 = reader.ReadAllProcesses(uncachedList, reuseNameCache: false);
        Assert.True(count2 > 0 && count3 > 0);

        var selfCached = cachedList.First(p => p.Pid == selfPid);
        var selfUncached = uncachedList.First(p => p.Pid == selfPid);
        Assert.Equal(selfUncached.CreateTime, selfCached.CreateTime);
        Assert.Equal(selfUncached.Name, selfCached.Name);

        reader.ReleaseProcessBuffer();
        Assert.False(reader.HasProcessBuffer);
        Assert.Equal(0u, reader.ProcessBufferSizeBytes);

        // Re-reading after release lazily reallocates cleanly
        var afterRelease = new List<RawProcessRecord>(256);
        int count4 = reader.ReadAllProcesses(afterRelease);
        Assert.True(count4 > 0);
        Assert.True(reader.HasProcessBuffer);
        Assert.Contains(afterRelease, p => p.Pid == selfPid);
    }

    [Fact]
    public async Task SystemTelemetryEngine_Tier0BufferTrim_DecoupledFromEtwAndAlwaysOn_And_ConcurrentSafe()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetNetTraceMode("always_on"); // Must NOT prevent Tier-0 working buffer trim
        engine.SetTier1Active(true);
        var f1 = engine.SampleOnce(forceProcessScan: true);
        Assert.True(f1.AllProcesses.Count > 0);
        Assert.True(engine.HasNtProcessBufferForTest);
        Assert.False(engine.IsTier1BuffersTrimmedForTest);

        // While Tier-1 is active, TrimTier1WorkingBuffers must refuse to trim
        Assert.False(engine.TrimTier1WorkingBuffers());
        Assert.False(engine.IsTier1BuffersTrimmedForTest);
        Assert.True(engine.HasNtProcessBufferForTest);

        // Drop back to Tier-0; before 20s grace it should NOT trim yet
        engine.SetTier1Active(false);
        long nowTick = Environment.TickCount64;
        engine.SetTier0IdleSinceTickForTest(nowTick - 5_000);
        engine.RunTier0TickForTest(nowTick);
        Assert.False(engine.IsTier1BuffersTrimmedForTest);
        Assert.True(engine.HasNtProcessBufferForTest);

        // After 20s idle grace in Tier-0 (even non-admin + NetTraceMode=always_on), RunTier0TickLocked trims buffers
        engine.SetTier0IdleSinceTickForTest(nowTick - 25_000);
        engine.RunTier0TickForTest(nowTick);
        Assert.True(engine.IsTier1BuffersTrimmedForTest);
        Assert.False(engine.HasNtProcessBufferForTest);
        Assert.Empty(engine.GetLatestRawFrame()?.AllProcesses ?? Array.Empty<ProcessEntry>());

        // Returning to Tier-1 resets trimmed flag and rebuilds buffer on scan
        engine.SetTier1Active(true);
        Assert.False(engine.IsTier1BuffersTrimmedForTest);
        var f2 = engine.SampleOnce(forceProcessScan: true);
        Assert.True(f2.AllProcesses.Count > 0);
        Assert.True(engine.HasNtProcessBufferForTest);

        // Concurrent stress race: TrimTier1WorkingBuffers vs SampleOnce vs SetTier1Active -> zero exceptions/deadlock
        engine.SetTier1Active(false);
        var errors = new ConcurrentQueue<Exception>();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(450));
        var t1 = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try { engine.SampleOnce(forceProcessScan: false); }
                catch (Exception ex) { errors.Enqueue(ex); }
            }
        });
        var t2 = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    engine.SetTier1Active(false);
                    engine.TrimTier1WorkingBuffers();
                    engine.SetTier1Active(true);
                    engine.SampleOnce(forceProcessScan: false);
                }
                catch (Exception ex) { errors.Enqueue(ex); }
            }
        });
        await Task.WhenAll(t1, t2);
        Assert.Empty(errors);
    }

    [Fact]
    public void SystemTelemetryEngine_ViewGatedLayer2Cadence_And_BuildHistorySliceTopK_And_EtwWindowCache()
    {
        // View-gated Layer 2 cadence boundaries
        Assert.Equal(2000, SystemTelemetryEngine.ComputeEffectiveLayer2IntervalMs(1000, "hardware", flyoutVisible: false));
        Assert.Equal(2000, SystemTelemetryEngine.ComputeEffectiveLayer2IntervalMs(1000, "startup", flyoutVisible: false));
        Assert.Equal(2000, SystemTelemetryEngine.ComputeEffectiveLayer2IntervalMs(1000, "settings", flyoutVisible: false));
        Assert.Equal(2000, SystemTelemetryEngine.ComputeEffectiveLayer2IntervalMs(1000, "about", flyoutVisible: false));
        // Flyout visible overrides downscale to base rate
        Assert.Equal(500, SystemTelemetryEngine.ComputeEffectiveLayer2IntervalMs(500, "hardware", flyoutVisible: true));
        // Overview and Network NEVER get downscaled
        Assert.Equal(500, SystemTelemetryEngine.ComputeEffectiveLayer2IntervalMs(500, "overview", flyoutVisible: false));
        Assert.Equal(500, SystemTelemetryEngine.ComputeEffectiveLayer2IntervalMs(500, "network", flyoutVisible: false));

        using var engine = new SystemTelemetryEngine();
        engine.SetTier1Active(true);
        // Switching to hardware updates view without wakeup reset requirement, switching back to overview resets scan tick
        engine.SetActiveView("hardware");
        var list = new List<ProcessEntry>();
        for (int i = 1; i <= 80; i++)
        {
            list.Add(MakeProc(
                pid: (uint)(1000 + i),
                name: $"p{i}.exe",
                cpu: i,                      // highest CPU: 80..56 (Top 25)
                commit: i <= 20 ? 5000 - i : i, // highest Commit in pids 1001..1010 (Top 10)
                ioRead: (i > 20 && i <= 35) ? 500 - i : 0, // highest Disk in pids 1021..1030 (Top 10)
                netDown: (i > 35 && i <= 55) ? 9000 - i : 0)); // highest Net in pids 1036..1050 (Top 15)
        }

        var slice = engine.BuildHistoryProcessSliceForTest(list);
        // Union of Top 25 CPU (56..80 = 25) + Top 15 Net (36..50 = 15) + Top 10 Commit (1..10 = 10) + Top 10 Disk (21..30 = 10) = 60 disjoint items
        Assert.Equal(60, slice.Count);
        Assert.Equal(60, slice.Select(p => p.Pid).Distinct().Count());
        for (int i = 56; i <= 80; i++) Assert.Contains(slice, p => p.Pid == (uint)(1000 + i));
        for (int i = 1; i <= 10; i++) Assert.Contains(slice, p => p.Pid == (uint)(1000 + i));
        for (int i = 21; i <= 30; i++) Assert.Contains(slice, p => p.Pid == (uint)(1000 + i));
        for (int i = 36; i <= 50; i++) Assert.Contains(slice, p => p.Pid == (uint)(1000 + i));

        engine.SetActiveView("overview");
        Assert.Equal(0, engine.LastProcScanTickMsForTest);

        // EtwRollingByteWindow cache reuse when window unchanged
        var win = new SystemTelemetryEngine.EtwRollingByteWindow();
        var batch = new EtwPidDeltaBatch(new Dictionary<uint, PidDeltaBytes>
        {
            [42] = new PidDeltaBytes(1024, 512, 0)
        }, EventCountWindow: 10, EventsLost: 0);
        win.Push(batch, nowTickMs: 1000, defaultInitialSpanMs: 1000);
        var r1 = win.GetSmoothedRates(1000, out double eps1);
        var r2 = win.GetSmoothedRates(1000, out double eps2);
        Assert.Same(r1, r2);
        Assert.Equal(eps1, eps2);
        Assert.True(r1[42].PhysDownBytesSec > 1000);
    }

    [Fact]
    public void Json64BitConverters_ZeroAllocFormatAndParseRoundtrip()
    {
        long[] signedCases = { long.MinValue, -987654321098765432L, -1L, 0L, 1L, 133800000012345678L, long.MaxValue };
        ulong[] unsignedCases = { 0UL, 1UL, 0xFFFFUL, (1UL << 63) | 0x123456789ABCDEF0UL, ulong.MaxValue };

        var intConv = new Int64StringJsonConverter();
        var uintConv = new UInt64StringJsonConverter();
        var opts = new JsonSerializerOptions();

        foreach (long v in signedCases)
        {
            var buf = new ArrayBufferWriter<byte>();
            using (var w = new Utf8JsonWriter(buf))
            {
                intConv.Write(w, v, opts);
            }
            string json = Encoding.UTF8.GetString(buf.WrittenSpan);
            Assert.Equal($"\"{v}\"", json);
            var reader = new Utf8JsonReader(buf.WrittenSpan);
            Assert.True(reader.Read());
            Assert.Equal(v, intConv.Read(ref reader, typeof(long), opts));
        }

        foreach (ulong v in unsignedCases)
        {
            var buf = new ArrayBufferWriter<byte>();
            using (var w = new Utf8JsonWriter(buf))
            {
                uintConv.Write(w, v, opts);
            }
            string json = Encoding.UTF8.GetString(buf.WrittenSpan);
            Assert.Equal($"\"{v}\"", json);
            var reader = new Utf8JsonReader(buf.WrittenSpan);
            Assert.True(reader.Read());
            Assert.Equal(v, uintConv.Read(ref reader, typeof(ulong), opts));
        }
    }

    [Fact]
    public void EmbeddedAssetStore_TryOpenStream_MatchesTryReadBytesExactAndMissingReturnsFalse()
    {
        var store = new EmbeddedAssetStore();
        Assert.True(store.AssetCount > 0);

        foreach (string path in new[] { "", "/", "index.html", "/app.js", "styles.css" })
        {
            bool okBytes = store.TryReadBytes(path, out byte[] expectedBytes, out string expectedMime);
            bool okStream = store.TryOpenStream(path, out Stream? stream, out string streamMime);
            Assert.Equal(okBytes, okStream);
            Assert.Equal(expectedMime, streamMime);
            if (okBytes)
            {
                Assert.NotNull(stream);
                using (stream)
                {
                    using var ms = new MemoryStream();
                    stream!.CopyTo(ms);
                    Assert.Equal(expectedBytes, ms.ToArray());
                }
            }
        }

        Assert.False(store.TryOpenStream("definitely-missing-asset-s2.xyz", out var missingStream, out _));
        Assert.Null(missingStream);
    }

    [Fact]
    public void SuspendedLedgerStore_GetCachedCountThrottled5s_WritesImmediate_LoadAllRealTimeConsistent()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecLedgerS2_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            string ledgerPath = Path.Combine(tmpDir, "suspended-ledger.json");
            var store = new SuspendedLedgerStore(ledgerPath);
            Assert.Equal(0, store.GetCachedCount());

            store.RecordSuspended(1111, 1001, "alpha.exe");
            Assert.Equal(1, store.GetCachedCount());

            // Simulate an out-of-band external modification within 5s window + bumped mtime
            var externalList = new[]
            {
                new SuspendedLedgerEntry(1111, 1001, "alpha.exe", DateTimeOffset.Now.ToString("O")),
                new SuspendedLedgerEntry(2222, 2002, "beta.exe", DateTimeOffset.Now.ToString("O"))
            };
            File.WriteAllText(ledgerPath, JsonSerializer.Serialize(externalList, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
            File.SetLastWriteTimeUtc(ledgerPath, DateTime.UtcNow.AddSeconds(2));

            // High-frequency GetCachedCount stays throttled within 5s window...
            Assert.Equal(1, store.GetCachedCount());
            // ...while LoadAll always checks real disk mtime immediately!
            var loaded = store.LoadAll();
            Assert.Equal(2, loaded.Count);
            // After LoadAll updates the cache, GetCachedCount reflects 2 and Remove updates immediately
            Assert.Equal(2, store.GetCachedCount());
            store.Remove(1111, 1001);
            Assert.Equal(1, store.GetCachedCount());
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ProcessProjectionStabilizer_SortListInPlace_MatchesSortProcessesAcrossAll27Columns()
    {
        var items = new List<ProcessEntry>
        {
            MakeProc(10, "beta.exe", cpu: 5.0, mem: 300, commit: 400, ioRead: 2, ioWrite: 1, netDown: 200, netUp: 100, netLoop: 50, conns: 2, threads: 8, handles: 200, priority: 8, createTime: 2000, ppid: 4, risk: "L1", suspended: false, eco: false, publisher: "Acme", services: "svcB", exePath: @"C:\z\beta.exe", cpuHist: new[] { 1.0, 20.0 }),
            MakeProc(20, "Alpha.exe", cpu: 15.0, mem: 100, commit: 600, ioRead: 0.5, ioWrite: 4, netDown: 50, netUp: 300, netLoop: 10, conns: 5, threads: 2, handles: 500, priority: 13, createTime: 1000, ppid: 8, risk: "L3", suspended: true, eco: false, publisher: "Microsoft", services: "svcA", exePath: @"C:\a\alpha.exe", cpuHist: new[] { 5.0, 10.0 }),
            MakeProc(15, "gamma.exe", cpu: 5.0, mem: 300, commit: 400, ioRead: 2, ioWrite: 1, netDown: 200, netUp: 100, netLoop: 50, conns: 2, threads: 8, handles: 200, priority: 8, createTime: 1500, ppid: 4, risk: "L1", suspended: false, eco: true, publisher: "Acme", services: "svcB", exePath: @"C:\z\beta.exe", cpuHist: new[] { 5.0, 15.0 }),
            MakeProc(5, "delta.exe", cpu: 5.0, mem: 300, commit: 400, ioRead: 2, ioWrite: 1, netDown: 200, netUp: 100, netLoop: 50, conns: 2, threads: 8, handles: 200, priority: 4, createTime: 1500, ppid: 2, risk: "L0", suspended: false, eco: false, publisher: "", services: "", exePath: "", cpuHist: new[] { 15.0, 15.0 })
        };

        string[] all27Columns =
        {
            "name", "pid", "ppid", "cpu", "cpuUtil", "spark", "mem", "workingSet", "commit", "commitRatio",
            "disk", "ioRead", "ioWrite", "netTotal", "netDown", "netUp", "netLoopback", "netConns",
            "threads", "handles", "status", "risk", "priority", "startTime", "publisher", "services", "exePath"
        };

        Assert.Equal(27, all27Columns.Length);

        foreach (string col in all27Columns)
        {
            foreach (bool desc in new[] { true, false })
            {
                var expected = ProcessProjectionStabilizer.SortProcesses(items, col, desc).Select(x => x.Key).ToArray();
                var actualList = new List<ProcessEntry>(items);
                ProcessProjectionStabilizer.SortListInPlace(actualList, col, desc);
                var actual = actualList.Select(x => x.Key).ToArray();
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    public void NetworkTelemetryCollector_ClassifyIpv6SpanMatchesClassifyIp_And_TrimConnectionBufferSafe()
    {
        (IPAddress Ip, string Expected)[] cases =
        {
            (IPAddress.IPv6Loopback, "LOOPBACK"),
            (IPAddress.IPv6Any, "LISTEN"),
            (IPAddress.Parse("::ffff:127.0.0.1"), "LOOPBACK"),
            (IPAddress.Parse("::ffff:192.168.1.50"), "LAN"),
            (IPAddress.Parse("::ffff:10.0.0.5"), "LAN"),
            (IPAddress.Parse("::ffff:8.8.8.8"), "WAN"),
            (IPAddress.Parse("fe80::1"), "LAN"),
            (IPAddress.Parse("fec0::1"), "LAN"),
            (IPAddress.Parse("fc00::1234"), "LAN"),
            (IPAddress.Parse("ff02::1"), "WAN"),
            (IPAddress.Parse("2606:4700:4700::1111"), "WAN")
        };

        Span<byte> raw16 = stackalloc byte[16];
        foreach (var (ip, expected) in cases)
        {
            Assert.Equal(expected, NetworkTelemetryCollector.ClassifyIp(ip));
            Assert.True(ip.TryWriteBytes(raw16, out int written) && written == 16);
            Assert.Equal(expected, NetworkTelemetryCollector.ClassifyIpv6Span(raw16));
        }

        using var net = new NetworkTelemetryCollector();
        var pidNames = new Dictionary<uint, string>();
        net.RefreshConnections(pidNames);
        net.TrimConnectionBuffer();
        net.TrimConnectionBuffer(); // Idempotent double-trim
        net.RefreshConnections(pidNames); // Lazy re-alloc on return
        Assert.NotNull(net.CurrentConnections);
    }

    [Fact]
    public void EtwNetworkTraceCollector_AccumulateParsedPacket_TryGetValueAndIdleEviction()
    {
        using var etw = new EtwNetworkTraceCollector();
        etw.AccumulateParsedPacket(new ParsedNetPacket(
            Pid: 7777, SizeBytes: 4096, IsSend: false, IsUdp: false, IsIpv6: false, IsLoopback: false,
            LocalPort: 50000, RemotePort: 443));
        etw.AccumulateParsedPacket(new ParsedNetPacket(
            Pid: 7777, SizeBytes: 1024, IsSend: true, IsUdp: false, IsIpv6: false, IsLoopback: false,
            LocalPort: 50000, RemotePort: 443));

        var batch1 = etw.HarvestPidDeltaBytes();
        Assert.True(batch1.PidDeltas.TryGetValue(7777, out var d1));
        Assert.Equal(4096, d1.PhysDownBytes);
        Assert.Equal(1024, d1.PhysUpBytes);
        Assert.Equal(2, batch1.EventCountWindow);

        // Next empty harvest observes zero delta without throwing and eventually ages out after idle count/time
        for (int i = 0; i < 31; i++)
        {
            var idleBatch = etw.HarvestPidDeltaBytes();
            Assert.Empty(idleBatch.PidDeltas);
        }
    }

    [Fact]
    public async Task MainConsoleHost_SlimLiveSnapshot_TimelineUnchanged_RevealReset_MinimizedStop_And_OpenLocationLookup()
    {
        // Pure SlimLiveSnapshot verification first
        var pSel = MakeProc(10, "sel.exe", exePath: @"C:\sel.exe", publisher: "SelPub", description: "SelDesc", services: "svcSel");
        var pOther = MakeProc(20, "other.exe", exePath: @"C:\other.exe", publisher: "OtherPub", description: "OtherDesc", services: "svcOther");
        var fullSnap = MakeSnapshot(timelineVersion: 42, processes: new[] { pSel, pOther }, selected: pSel);

        var overviewFilter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 80, "overview", Array.Empty<string>(), false, SelectedKey: pSel.Key);
        var defaultVisibleCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "name", "pid", "cpu", "mem", "commit", "disk", "netTotal", "netConns" };

        var slimOverview = MainConsoleHost.SlimLiveSnapshot(fullSnap, overviewFilter, defaultVisibleCols, timelineUnchanged: true);
        Assert.Empty(slimOverview.Timeline);
        Assert.Empty(slimOverview.Disk.Drives);
        Assert.Empty(slimOverview.Network.Adapters);
        // Selected row & SelectedProcess preserve all metadata; non-selected keeps ServicesSummary but strips hidden metadata
        Assert.Equal(@"C:\sel.exe", slimOverview.Processes[0].ExePath);
        Assert.Equal("SelPub", slimOverview.Processes[0].Publisher);
        Assert.Equal("SelDesc", slimOverview.Processes[0].Description);
        Assert.Equal(@"C:\sel.exe", slimOverview.SelectedProcess!.ExePath);
        Assert.Equal("", slimOverview.Processes[1].ExePath);
        Assert.Equal("", slimOverview.Processes[1].Publisher);
        Assert.Equal("", slimOverview.Processes[1].Description);
        Assert.Equal("svcOther", slimOverview.Processes[1].ServicesSummary);

        // End-to-end MainConsoleHost live push lifecycle + timelineUnchanged + column reveal + minimize + openLocation
        using var fx = new TempHostFixture("overview");
        // Wait briefly for ProcessMetadataCache background worker to populate at least some ExePaths
        FullCapturedFrame frame1 = fx.Engine.SampleOnce(forceProcessScan: true);
        for (int i = 0; i < 20 && !frame1.AllProcesses.Any(p => !string.IsNullOrEmpty(p.ExePath)); i++)
        {
            await Task.Delay(50);
            frame1 = fx.Engine.SampleOnce(forceProcessScan: true);
        }
        Assert.True(frame1.AllProcesses.Count > 0);
        Assert.Contains(frame1.AllProcesses, p => !string.IsNullOrEmpty(p.ExePath));

        await fx.InvokeAsync("ui.ready", new { });
        Assert.Equal(-1, fx.Host.LastPushedTimelineVersionForTest);

        // First live push omits timelineUnchanged, sets _lastPushedTimelineVersion, and strips hidden exePath in overview
        await fx.Host.PushLiveFrameForTestAsync(frame1);
        var pushes1 = fx.DrainTelemetryEvents();
        Assert.Single(pushes1);
        Assert.False(pushes1[0].TryGetProperty("timelineUnchanged", out _));
        Assert.True(fx.Host.LastPushedTimelineVersionForTest >= 0);
        foreach (var pe in pushes1[0].GetProperty("data").GetProperty("processes").EnumerateArray())
        {
            Assert.Equal("", pe.GetProperty("exePath").GetString());
        }

        // Second live push with unchanged TimelineVersion sets timelineUnchanged = true and timeline = []
        await fx.Host.PushLiveFrameForTestAsync(frame1);
        var pushes2 = fx.DrainTelemetryEvents();
        Assert.Equal(2, pushes2.Count);
        Assert.True(pushes2[1].TryGetProperty("timelineUnchanged", out var tuProp) && tuProp.GetBoolean());
        Assert.Equal(0, pushes2[1].GetProperty("data").GetProperty("timeline").GetArrayLength());

        // Revealing exePath via view.state resets _lastPushedTimelineVersion and immediately pushes a full snapshot
        await fx.InvokeAsync("view.state", new
        {
            visibleColumns = new[] { "name", "pid", "cpu", "exePath" }
        });
        var pushesAfterReveal = fx.DrainTelemetryEvents();
        Assert.True(pushesAfterReveal.Count >= 3);
        Assert.False(pushesAfterReveal[^1].TryGetProperty("timelineUnchanged", out _));
        Assert.Contains("exePath", fx.Host.VisibleProcessColumnsForTest, StringComparer.OrdinalIgnoreCase);

        // Next push sets timelineUnchanged=true and preserves exePath on rows where exePath is known
        await fx.Host.PushLiveFrameForTestAsync(frame1);
        var pushes4 = fx.DrainTelemetryEvents();
        Assert.True(pushes4[^1].TryGetProperty("timelineUnchanged", out var tuProp4) && tuProp4.GetBoolean());
        var procs4 = pushes4[^1].GetProperty("data").GetProperty("processes");
        bool anyNonEmptyExePath = false;
        foreach (var pe in procs4.EnumerateArray())
        {
            if (pe.TryGetProperty("exePath", out var ep) && !string.IsNullOrEmpty(ep.GetString()))
            {
                anyNonEmptyExePath = true;
                break;
            }
        }
        Assert.True(anyNonEmptyExePath);

        // Switching view resets _lastPushedTimelineVersion = -1
        await fx.InvokeAsync("view.setActive", new { view = "network" });
        Assert.Equal(-1, fx.Host.LastPushedTimelineVersionForTest);

        // Minimizing stops live frame pushes completely
        int countBeforeMin = fx.CountTelemetryEvents();
        fx.Host.SetWindowMinimizedForTest(true);
        await fx.Host.PushLiveFrameForTestAsync(frame1);
        Assert.Equal(countBeforeMin, fx.CountTelemetryEvents());
        fx.Host.SetWindowMinimizedForTest(false);

        // process.openLocation with empty exePath resolves path from latest engine frame or live process query by (pid, createTime)
        var selfProc = frame1.AllProcesses.First(p => p.Pid == unchecked((uint)Environment.ProcessId));
        string? capturedPath = null;
        fx.Host.ProcessOpenLocationHookForTest = path =>
        {
            capturedPath = path;
            return ControlActionResult.Success("ok", path);
        };
        var openReply = await fx.InvokeAsync("process.openLocation", new
        {
            exePath = "",
            pid = selfProc.Pid,
            createTime = selfProc.CreateTime
        });
        Assert.True(openReply.GetProperty("ok").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(capturedPath));
        Assert.True(File.Exists(capturedPath));

        // Also test live fallback lookup before any process scan populated ExePath
        using var fxCold = new TempHostFixture("overview");
        string? coldPath = null;
        fxCold.Host.ProcessOpenLocationHookForTest = path =>
        {
            coldPath = path;
            return ControlActionResult.Success("ok", path);
        };
        var coldReply = await fxCold.InvokeAsync("process.openLocation", new
        {
            exePath = "",
            pid = selfProc.Pid,
            createTime = selfProc.CreateTime
        });
        Assert.True(coldReply.GetProperty("ok").GetBoolean());
        Assert.Equal(capturedPath, coldPath);
    }

    [Fact]
    public void MainConsoleHost_BuildWebViewBrowserArguments_ForbidsSingleProcessAndConfiguresGpuFlags()
    {
        string swArgs = MainConsoleHost.BuildWebViewBrowserArguments(hardwareGpuAccel: false);
        string hwArgs = MainConsoleHost.BuildWebViewBrowserArguments(hardwareGpuAccel: true);

        foreach (string args in new[] { swArgs, hwArgs })
        {
            Assert.DoesNotContain("--single-process", args, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("--in-process-gpu", args, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("--disable-software-rasterizer", args, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("--disable-extensions", args, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("--disk-cache-size=1", args, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("--optimize-for-size", args, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("--disable-gpu", swArgs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--disable-gpu-shader-disk-cache", swArgs, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--disable-gpu ", hwArgs, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--disable-gpu-shader-disk-cache", hwArgs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SystemTelemetryEngine_HardwareView_InTier0_SkipsGpuPolling()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetActiveView("hardware");
        engine.SetHardwareViewActive(true);
        engine.SetTier1Active(false);

        engine.RunTier0TickForTest(Environment.TickCount64);
        var raw = engine.GetLatestRawFrame();
        Assert.NotNull(raw);
        Assert.False(raw!.Gpu.Enabled);
        Assert.Empty(raw.Gpu.Devices);
        engine.SetHardwareViewActive(false);
        Assert.True(await engine.WaitForGpuResourcesReleasedAsync(3000));
        Assert.True(engine.IsGpuSamplerReleased);

        string swArgs = MainConsoleHost.BuildWebViewBrowserArguments(hardwareGpuAccel: false);
        Assert.True(Program.HasExactSwitchToken(swArgs, "--disable-gpu"));
        Assert.True(Program.HasExactSwitchToken(swArgs, "--disable-gpu-compositing"));
    }
}
