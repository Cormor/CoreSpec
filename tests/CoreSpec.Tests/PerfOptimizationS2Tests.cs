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

        public TempHostFixture(string? initialView = null, SynchronizationContext? ui = null)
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
                SynchronizationContext.SetSynchronizationContext(ui ?? new InlineSyncContext());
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

    [Theory]
    [InlineData(10, 18, 1, 120000, false)]  // ordinary close
    [InlineData(14, 32, 1, 120000, false)]  // commit alone is not a burst
    [InlineData(13, 32, 7, 120000, true)]   // repeated opens, fragmented >20%
    [InlineData(13, 32, 6, 120000, false)]
    [InlineData(11, 20, 6, 120000, false)]  // small heaps do not qualify by ratio
    [InlineData(13, 25, 5, 119999, false)]
    [InlineData(16, 24, 1, 120000, true)]
    [InlineData(12, 25, 8, 120000, true)]
    [InlineData(32, 16, 1, 120000, true)]  // recent allocation since the last GC
    [InlineData(64, 64, 18, 119999, false)]
    public void BrowserBurstCompaction_OnlyAfterPressureAndCooldown(
        long heapMiB, long committedMiB, long fragmentedMiB, long elapsed, bool expected)
    {
        Assert.Equal(expected, SystemTelemetryEngine.ShouldCompactBrowserBurst(
            heapMiB << 20, committedMiB << 20, fragmentedMiB << 20, elapsed));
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
        Assert.False(engine.TrimTier1WorkingBuffers());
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
        var win = new EtwRollingByteWindow();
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
    public void LivePages_KeepReferencedProcessesAndIdentity_WithoutFullList()
    {
        var rows = Enumerable.Range(1, 320).Select(n =>
            MakeProc((uint)n, $"task{n}.exe", suspended: n == 3)).ToArray();
        var full = MakeSnapshot(1, rows);
        full = full with
        {
            Gpu = full.Gpu with { Processes = new[] {
                new GpuProcessEntry(305, 1000, "gpu.exe", "1", "3D", 1, 2, 3),
                new GpuProcessEntry(306, 999, "exited.exe", "1", "3D", 1, 2, 3)
            } },
            Network = full.Network with { Connections = new[] {
                new NetworkConnectionEntry(307, "net.exe", "TCP", "LISTEN", "127.0.0.1", 80, "", 0, "LAN", CreateTime: 1000),
                new NetworkConnectionEntry(308, "exited.exe", "TCP", "LISTEN", "127.0.0.1", 81, "", 0, "LAN", CreateTime: 999)
            } },
            Spikes = new[] {
                new SpikeEvent(1, "now", "CPU", "peak", "cpu.exe", 309, 99, 1000),
                new SpikeEvent(2, "now", "CPU", "peak", "exited.exe", 310, 99, 999),
                new SpikeEvent(3, "now", "CPU", "peak", "unknown.exe", 311, 99)
            }
        };
        var filter = new TelemetryViewFilter { Search = "never-match", MaxRows = 20 }.ToSnapshot();
        TelemetrySnapshot Page(string name, ProcessEntry? selected = null)
        {
            var projected = SystemTelemetryEngine.ProjectPageRows(rows, name, full.Gpu, full.Network, full.Spikes, selected);
            return MainConsoleHost.SlimLiveSnapshot(full with { Processes = projected, SelectedProcess = selected },
                filter with { ActiveView = name, SelectedKey = selected?.Key }, null, false);
        }
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        int baseline = JsonSerializer.SerializeToUtf8Bytes(full, json).Length;
        foreach (var (name, expected) in new[] {
            ("hardware", new uint[] { 3, 305 }), ("network", new uint[] { 3, 307 }),
            ("settings", new uint[] { 3, 309 }), ("about", new uint[] { 3 }),
            ("governance", new uint[] { 3 }), ("startup", new uint[] { 3 })
        })
        {
            var page = Page(name);
            Assert.Equal(expected, page.Processes.Select(row => row.Pid));
            foreach (var row in page.Processes) Assert.Same(rows[row.Pid - 1], row);
            Assert.Equal(full.TotalProcessCount, page.TotalProcessCount);
            Assert.Same(full.Network, page.Network);
            Assert.Same(full.Gpu, page.Gpu);
            Assert.Same(full.Timeline, page.Timeline);
            int bytes = JsonSerializer.SerializeToUtf8Bytes(page, json).Length;
            Assert.True(bytes < baseline / 2, $"{name}: {baseline} -> {bytes}");
            var selected = rows[^1] with { CpuHist = new[] { 14.0, 8.0 } };
            var drawer = Page(name, selected);
            Assert.Same(selected, drawer.SelectedProcess);
            Assert.Same(selected, drawer.Processes[^1]);
            Assert.Equal(expected.Length + 1, drawer.Processes.Count);
        }
    }

    private static JsonElement SearchResults(ProcessEntry[] rows, string query, bool exactName = false) =>
        JsonSerializer.SerializeToElement(ProcessSearchProjection.Search(rows, query, exactName),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    [Fact]
    public void ProcessSearch_GroupsBeforeLimitingAndExcludesDirectPidFromGroupTotals()
    {
        var rows = new[]
        {
            MakeProc(42, "42app", cpu: 19, mem: 300, createTime: 133456789012345678),
            MakeProc(43, "42App", cpu: 1.5, mem: 120), MakeProc(44, "42APP", cpu: 2, mem: 40),
            MakeProc(45, "42app", createTime: 0), MakeProc(0, "42app"),
            MakeProc(46, "42"), MakeProc(47, "a42")
        };
        var hits = SearchResults(rows, "42");
        Assert.Equal(4, hits.GetArrayLength());
        Assert.Equal(42, hits[0].GetProperty("pid").GetInt32());
        Assert.Equal("133456789012345678", hits[0].GetProperty("createTime").GetString());
        Assert.Equal(46, hits[1].GetProperty("pid").GetInt32());
        Assert.Equal(47, hits[3].GetProperty("pid").GetInt32());
        var group = hits[2];
        Assert.Equal(4, group.EnumerateObject().Count());
        Assert.Equal("42App", group.GetProperty("name").GetString());
        Assert.Equal(2, group.GetProperty("count").GetInt32());
        Assert.Equal(3.5, group.GetProperty("cpuPct").GetDouble());
        Assert.Equal(160d, group.GetProperty("privateWsMb").GetDouble());
        var numeric = SearchResults(rows, "42", true);
        Assert.Equal(1, numeric.GetArrayLength());
        Assert.Equal(46, numeric[0].GetProperty("pid").GetInt32());

        var crowded = Enumerable.Range(1, 30).Select(i => MakeProc((uint)i, "app"))
            .Concat(Enumerable.Range(31, 15).Select(i => MakeProc((uint)i, $"app{i}"))).ToArray();
        hits = SearchResults(crowded, "app");
        Assert.Equal(12, hits.GetArrayLength());
        Assert.Equal(30, hits[0].GetProperty("count").GetInt32());
        Assert.Equal(41, hits[11].GetProperty("pid").GetInt32());
    }

    [Fact]
    public void ProcessSearch_PendingIntervalKeepsMemoryAndIdentityButNotPartialCpuTotals()
    {
        var rows = new[]
        {
            MakeProc(10, "app", cpu: 99, mem: 500, createTime: 133456789012345678) with { RatesPending = true },
            MakeProc(11, "App", cpu: 0, mem: 10),
            MakeProc(12, "app", cpu: 3, mem: 5)
        };
        var group = SearchResults(rows, "app")[0];
        Assert.Equal(4, group.EnumerateObject().Count());
        Assert.Equal(JsonValueKind.Null, group.GetProperty("cpuPct").ValueKind);
        Assert.Equal(515d, group.GetProperty("privateWsMb").GetDouble());
        var direct = SearchResults(rows, "10")[0];
        Assert.Equal(5, direct.EnumerateObject().Count());
        Assert.Equal(JsonValueKind.Null, direct.GetProperty("cpuPct").ValueKind);
        Assert.Equal(500d, direct.GetProperty("privateWsMb").GetDouble());
        Assert.Equal("133456789012345678", direct.GetProperty("createTime").GetString());
        var instances = SearchResults(rows, "app", true);
        Assert.Equal(new[] { 12, 11, 10 }, instances.EnumerateArray().Select(hit => hit.GetProperty("pid").GetInt32()));
        Assert.Equal(0d, instances[1].GetProperty("cpuPct").GetDouble());
        Assert.Equal(JsonValueKind.Null, instances[2].GetProperty("cpuPct").ValueKind);
        rows[0] = rows[0] with { RatesPending = false, CpuPct = 0 };
        Assert.Equal(3d, SearchResults(rows, "app")[0].GetProperty("cpuPct").GetDouble());
    }

    [Fact]
    public void ProcessSearch_ExpandsOnlyExactNamesByCpuMemoryPidAndCapsAfterSorting()
    {
        var rows = new[]
        {
            MakeProc(9, "App", cpu: 3, mem: 80), MakeProc(6, "APP", cpu: 3, mem: 80),
            MakeProc(7, "app", cpu: 4, mem: 10), MakeProc(8, "app", cpu: 3, mem: 90),
            MakeProc(5, "app.exe", cpu: 100), MakeProc(3, "app", cpu: 100, createTime: 0)
        };
        var hits = SearchResults(rows, "app", true);
        Assert.Equal(new[] { 7, 8, 6, 9 }, hits.EnumerateArray().Select(hit => hit.GetProperty("pid").GetInt32()));
        Assert.All(hits.EnumerateArray(), hit => Assert.Equal(5, hit.EnumerateObject().Count()));
        var many = Enumerable.Range(1, 513).Select(i => MakeProc((uint)i, "app", cpu: i)).ToArray();
        hits = SearchResults(many, "app", true);
        Assert.Equal(512, hits.GetArrayLength());
        Assert.Equal(513, hits[0].GetProperty("pid").GetInt32());
        Assert.Equal(2, hits[511].GetProperty("pid").GetInt32());
        string longName = new string('z', 256);
        var fallback = SearchResults(new[] { MakeProc(1, longName), MakeProc(2, longName, cpu: 2) }, "z");
        Assert.Equal(2, fallback[0].GetProperty("pid").GetInt32());
    }

    [Fact]
    public async Task HistoryLeaders_UsesOnlyRetainedReadingsWithIndependentMetricsAndMinimalReply()
    {
        using var fx = new TempHostFixture("settings");
        const long stamp = 1_765_580_000_123;
        var tick = new HistoryTickSummary(stamp, "then", 1, 2, 3, 4, 5, 6, 7, false, null,
            PerProcessNetRecorded: true);
        var cpu = new HistoryTopProcess(10, 133456789012345678, "first", 40, 0, 1, 2, 0, 0, 0,
            NetLoopbackBytesSec: 5000, WorkingSetMb: 999);
        var rows = new[]
        {
            cpu,
            cpu with { Pid = 11, Name = "second", CpuPct = 40, PrivateWsMb = 25, CommitMb = 0 },
            cpu with { Pid = 12, Name = "third", CpuPct = 0, CommitMb = 35, IoMbSec = 9 },
            cpu with { Pid = 13, Name = "fourth", CpuPct = 1, NetDownBytesSec = 20, NetUpBytesSec = 4 },
            cpu with { Pid = 15, CreateTime = 0, NetDownBytesSec = 999 },
            cpu with { Pid = 14, CpuPct = double.NaN, IoMbSec = double.PositiveInfinity, NetDownBytesSec = -1, NetUpBytesSec = 99 },
            cpu with { Pid = 0, CpuPct = 100 },
            cpu with { Name = " ", CpuPct = 101 }
        };
        fx.Engine.InjectHistoryFrameForTest(new HistoryFrame(tick, Array.Empty<double>(), rows));
        fx.Engine.InjectHistoryFrameForTest(new HistoryFrame(tick with
            { TimestampMs = stamp + 1000, PerProcessNetRecorded = false }, Array.Empty<double>(), rows));
        long version = fx.Engine.ReadFlyoutHistory(-1).Version;
        var reply = await fx.InvokeAsync("history.leaders", new { timestamps = new[] { stamp + 1000, stamp } });
        Assert.True(reply.GetProperty("ok").GetBoolean());
        var result = reply.GetProperty("data");
        Assert.Equal(2, result.GetArrayLength());
        Assert.Equal(stamp + 1000, result[0].GetProperty("timestampMs").GetInt64());
        Assert.Equal(JsonValueKind.Null, result[0].GetProperty("net").ValueKind);
        Assert.Equal(stamp, result[1].GetProperty("timestampMs").GetInt64());
        Assert.Equal(6, result[1].EnumerateObject().Count());
        foreach (var (key, name, pid, expected) in new[]
        {
            ("cpu", "first", 10, 40), ("mem", "second", 11, 25), ("commit", "third", 12, 35),
            ("disk", "third", 12, 9), ("net", "fourth", 13, 24)
        })
        {
            var winner = result[1].GetProperty(key);
            Assert.Equal(4, winner.EnumerateObject().Count());
            Assert.Equal(name, winner.GetProperty("name").GetString());
            Assert.Equal(pid, winner.GetProperty("pid").GetInt32());
            Assert.Equal((double)expected, winner.GetProperty("value").GetDouble());
            Assert.Equal("133456789012345678", winner.GetProperty("createTime").GetString());
        }
        Assert.Null(fx.Engine.GetLatestRawFrame());
        Assert.Null(fx.Engine.ReadFlyoutHistory(version).Ticks);
    }

    [Fact]
    public async Task HistoryLeaders_PreservesGapsAndAmbiguityAcrossRingWrapAndRejectsInvalidRequests()
    {
        using var fx = new TempHostFixture();
        var row = new HistoryTopProcess(12, 1, "then", 20, 0, 0, 0, 0, 0, 0);
        for (int i = 1; i <= 61; i++)
        {
            long timestamp = i is 3 or 4 ? 2 : i;
            var tick = new HistoryTickSummary(timestamp, "then", 0, 0, 0, 0, 0, 0, 0, false, null);
            var rows = i == 5 ? Array.Empty<HistoryTopProcess>() : new[] { row with { CpuPct = i == 6 ? 0 : 20 } };
            fx.Engine.InjectHistoryFrameForTest(new HistoryFrame(tick, Array.Empty<double>(), rows));
        }
        var timestamps = new[] { 1, 2, 5, 6, 7, 7, 62, 61 };
        var result = (await fx.InvokeAsync("history.leaders", new { timestamps })).GetProperty("data");
        Assert.Equal(timestamps.Length, result.GetArrayLength());
        for (int i = 0; i < timestamps.Length - 1; i++)
        {
            Assert.Equal(timestamps[i], result[i].GetProperty("timestampMs").GetInt32());
            foreach (string key in new[] { "cpu", "mem", "commit", "disk", "net" })
                Assert.Equal(JsonValueKind.Null, result[i].GetProperty(key).ValueKind);
        }
        Assert.Equal(12, result[7].GetProperty("cpu").GetProperty("pid").GetInt32());
        var max = await fx.InvokeAsync("history.leaders", new { timestamps = Enumerable.Range(2, 60) });
        Assert.Equal(60, max.GetProperty("data").GetArrayLength());
        foreach (object invalid in new object[] { 1, Array.Empty<int>(), Enumerable.Range(1, 61),
            new[] { 0 }, new[] { 1.5 }, new[] { "61" }, new[] { 9_007_199_254_740_992L } })
        {
            var rejected = await fx.InvokeAsync("history.leaders", new { timestamps = invalid });
            Assert.False(rejected.GetProperty("ok").GetBoolean());
            Assert.Equal("INVALID_ARGUMENT", rejected.GetProperty("errorCode").GetString());
        }
    }

    [Fact]
    public async Task CrossPageProjection_IsIndependentOfOverview_AndRulePickerGetsWholeCapture()
    {
        using var fx = new TempHostFixture("overview");
        Assert.Equal("NO_SAMPLE", (await fx.InvokeAsync("process.ruleTargets")).GetProperty("errorCode").GetString());
        var byName = new { query = "example.exe", exactName = true };
        Assert.Equal("NO_SAMPLE", (await fx.InvokeAsync("process.search", byName)).GetProperty("errorCode").GetString());
        Assert.Null(fx.Engine.GetLatestRawFrame());
        var frame = fx.Engine.SampleOnce(forceProcessScan: true);
        var self = frame.AllProcesses.First(p => p.Pid == (uint)Environment.ProcessId);
        var tick = new HistoryTickSummary(frame.TimestampMs + 1, "now", 25, 26, 2, 50, 40, 15, 6, false, null);
        var historyRows = fx.Engine.BuildHistoryProcessSliceForTest(new List<ProcessEntry> { self });
        fx.Engine.InjectHistoryFrameForTest(new HistoryFrame(tick, Array.Empty<double>(), historyRows),
            new SpikeEvent(tick.TimestampMs, "now", "CPU", "peak", self.Name, self.Pid, 95, self.CreateTime));
        fx.Engine.InjectHistoryFrameForTest(new HistoryFrame(tick with { TimestampMs = tick.TimestampMs + 1000 },
            Array.Empty<double>(), Array.Empty<HistoryTopProcess>()));
        var replay = fx.Engine.BuildSnapshot(new TelemetryViewFilter { Search = "never-match", ActiveView = "settings" }, 1);
        Assert.True(replay.IsReplay);
        Assert.Contains(replay.Processes, row => row.Key == self.Key);

        await fx.InvokeAsync("view.state", new { search = "__no_such_process__", resetStabilizer = true });
        var settings = (await fx.InvokeAsync("view.setActive", new { view = "settings" })).GetProperty("data");
        Assert.Contains(settings.GetProperty("processes").EnumerateArray(), p => p.GetProperty("pid").GetUInt32() == self.Pid);
        await fx.Host.PushLiveFrameForTestAsync(frame);
        var pushed = fx.DrainTelemetryEvents()[^1];
        Assert.Equal("settings", pushed.GetProperty("activeView").GetString());
        Assert.Contains(pushed.GetProperty("data").GetProperty("processes").EnumerateArray(), p => p.GetProperty("pid").GetUInt32() == self.Pid);

        await fx.InvokeAsync("view.setActive", new { view = "governance" });
        var targets = (await fx.InvokeAsync("process.ruleTargets")).GetProperty("data");
        Assert.Equal(frame.AllProcesses.Count, targets.GetArrayLength());
        var hit = targets.EnumerateArray().First(p => p.GetProperty("pid").GetUInt32() == self.Pid);
        Assert.Equal(self.CreateTime.ToString(System.Globalization.CultureInfo.InvariantCulture), hit.GetProperty("createTime").GetString());
        Assert.Equal(self.ExePath, hit.GetProperty("exePath").GetString());
        Assert.Equal(self.IsSelfOrOwned, hit.GetProperty("isSelfOrOwned").GetBoolean());
        Assert.Equal(7, hit.EnumerateObject().Count());
        var overview = (await fx.InvokeAsync("view.setActive", new { view = "overview" })).GetProperty("data");
        Assert.Empty(overview.GetProperty("processes").EnumerateArray());
        var latest = fx.Engine.GetLatestRawFrame();
        var byPid = new { query = self.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        var results = (await fx.InvokeAsync("process.search", byPid)).GetProperty("data");
        Assert.Equal(self.Pid, results[0].GetProperty("pid").GetUInt32());
        Assert.Same(latest, fx.Engine.GetLatestRawFrame());
        var replayState = await fx.InvokeAsync("view.state", new { replayOffsetSec = 1 });
        Assert.True(replayState.GetProperty("data").GetProperty("isReplay").GetBoolean());
        Assert.Equal("NO_SAMPLE", (await fx.InvokeAsync("process.search", byPid)).GetProperty("errorCode").GetString());
        Assert.Equal("NO_SAMPLE", (await fx.InvokeAsync("process.search", byName)).GetProperty("errorCode").GetString());
    }

    private sealed class DelayedUi : SynchronizationContext
    {
        private readonly ConcurrentQueue<Action> _pending = new();
        public int Count => _pending.Count;
        public void RunOne()
        {
            Assert.True(_pending.TryDequeue(out var pending));
            pending!();
        }
        public override void Post(SendOrPostCallback d, object? state) => _pending.Enqueue(() => d(state));
        public void Flush()
        {
            while (_pending.TryDequeue(out var pending)) pending();
        }
    }

    [Fact]
    public async Task QueuedTelemetry_BurstKeepsLatestPerLaneAndConfirmsTimelineOnlyOnDelivery()
    {
        var ui = new DelayedUi();
        using var fx = new TempHostFixture("overview", ui);
        var frame = fx.Engine.SampleOnce(forceProcessScan: true);
        var fast = new FastTelemetrySnapshot(1, 1, "now", "healthy", "", frame.Cpu,
            frame.Memory, frame.Disk, frame.Network);
        for (int seq = 1; seq <= 20; seq++)
        {
            fx.Host.PushFastFrame(fast with { FrameSeq = seq });
            if (seq % 4 == 0) await fx.Host.PushLiveFrameForTestAsync(frame);
        }
        var latest = fx.Engine.SampleOnce(forceProcessScan: true);
        await fx.Host.PushLiveFrameForTestAsync(latest);
        Assert.Equal(2, ui.Count);
        Assert.Equal(-1, fx.Host.LastPushedTimelineVersionForTest);
        ui.Flush();
        var full = Assert.Single(fx.DrainTelemetryEvents());
        Assert.Equal(latest.FrameSeq, full.GetProperty("data").GetProperty("frameSeq").GetInt64());
        Assert.False(full.TryGetProperty("timelineUnchanged", out _));
        Assert.True(fx.Host.LastPushedTimelineVersionForTest >= 0);
        var receivedFast = Assert.Single(fx.Messages.Where(m =>
            m.RootElement.GetProperty("type").GetString() == "telemetry.fast"));
        Assert.Equal(20L, receivedFast.RootElement.GetProperty("data").GetProperty("frameSeq").GetInt64());

        await fx.Host.PushLiveFrameForTestAsync(latest);
        ui.Flush();
        Assert.True(fx.DrainTelemetryEvents()[^1].GetProperty("timelineUnchanged").GetBoolean());
    }

    [Fact]
    public async Task QueuedTelemetry_OldCallbacksCannotConsumeAnotherActivationOnSameBrowser()
    {
        var ui = new DelayedUi();
        using var fx = new TempHostFixture("overview", ui);
        var frame = fx.Engine.SampleOnce(forceProcessScan: true);
        var fast = new FastTelemetrySnapshot(1, 1, "now", "healthy", "", frame.Cpu,
            frame.Memory, frame.Disk, frame.Network);
        for (int i = 0; i < 3; i++)
        {
            await fx.Host.PushLiveFrameForTestAsync(frame);
            fx.Host.PushFastFrame(fast);
            fx.Host.SetWindowMinimizedForTest(true);
            fx.Host.SetWindowMinimizedForTest(false);
        }
        await fx.Host.PushLiveFrameForTestAsync(frame);
        fx.Host.PushFastFrame(fast with { FrameSeq = 42 });
        for (int i = 0; i < 6; i++) ui.RunOne();
        Assert.Empty(fx.Messages);
        Assert.Equal(-1, fx.Host.LastPushedTimelineVersionForTest);
        ui.Flush();
        Assert.Equal(2, fx.Messages.Count);
        Assert.Equal(42L, fx.Messages[^1].RootElement.GetProperty("data").GetProperty("frameSeq").GetInt64());
    }

    [Fact]
    public void LiveFrameSlot_RejectsLateRevisionReleasesBeforeDeliveryAndRecoversFromFailedDispatch()
    {
        var generation = new BrowserGeneration();
        var slot = generation.Full;
        var queue = new Queue<Action>();
        var delivered = new List<int>();
        Assert.Throws<InvalidOperationException>(() =>
            slot.Publish(1, () => delivered.Add(-1), _ => throw new InvalidOperationException()));
        slot.Publish(1, () => delivered.Add(1), queue.Enqueue);
        slot.Publish(2, () =>
        {
            delivered.Add(2);
            slot.Publish(2, () => delivered.Add(3), queue.Enqueue);
        }, queue.Enqueue);
        slot.Publish(1, () => delivered.Add(-2), queue.Enqueue);
        Assert.Single(queue);
        queue.Dequeue()();
        Assert.Single(queue);
        queue.Dequeue()();
        Assert.Equal(new[] { 2, 3 }, delivered);
        generation.ResetLiveFrames();
        slot.Publish(3, () => delivered.Add(-3), queue.Enqueue);
        Assert.Empty(queue);
    }

    [Fact]
    public async Task QueuedTelemetry_RejectsChangedFilterAndRoundTripBeforeDelivery()
    {
        var ui = new DelayedUi();
        using var fx = new TempHostFixture("overview", ui);
        var frame = fx.Engine.SampleOnce(forceProcessScan: true);
        var fast = new FastTelemetrySnapshot(1, 1, "now", "healthy", "", frame.Cpu,
            frame.Memory, frame.Disk, frame.Network);

        await fx.Host.PushLiveFrameForTestAsync(frame);
        fx.Host.PushFastFrame(fast);
        Assert.Equal(-1, fx.Host.LastPushedTimelineVersionForTest);
        await fx.InvokeAsync("view.state", new { search = "missing-123-abc", resetStabilizer = true });
        ui.Flush();
        Assert.Empty(fx.DrainTelemetryEvents());
        Assert.DoesNotContain(fx.Messages, msg => msg.RootElement.GetProperty("type").GetString() == "telemetry.fast");
        Assert.Equal(-1, fx.Host.LastPushedTimelineVersionForTest);

        await fx.Host.PushLiveFrameForTestAsync(frame);
        await fx.InvokeAsync("view.setActive", new { view = "settings" });
        await fx.InvokeAsync("view.setActive", new { view = "overview" });
        ui.Flush();
        Assert.Empty(fx.DrainTelemetryEvents());

        await fx.Host.PushLiveFrameForTestAsync(frame);
        ui.Flush();
        var accepted = Assert.Single(fx.DrainTelemetryEvents());
        Assert.Empty(accepted.GetProperty("data").GetProperty("processes").EnumerateArray());
        Assert.False(accepted.TryGetProperty("timelineUnchanged", out _));
        Assert.True(fx.Host.LastPushedTimelineVersionForTest >= 0);
    }

    [Fact]
    public void FastRates_OnlyIncludeKnownActiveInstances_AndMatchSelectedCreationTime()
    {
        const long created = 133456789012345679;
        var rows = new[] { MakeProc(11, "one", createTime: created), MakeProc(12, "two"),
            MakeProc(13, "missing", createTime: 0), MakeProc(14, "idle") };
        var rates = new Dictionary<uint, PidNetRate> {
            [11] = new(1, 2, 3), [12] = new(5, 6, 7), [13] = new(8, 9, 10),
            [14] = new(0, 0, 0), [15] = new(11, 12, 13)
        };
        var all = SystemTelemetryEngine.ProjectFastRates(rows, rates, true, null, null);
        Assert.Equal(new[] { "11", "12" }, all.Rates!.Keys);
        Assert.Equal(all.Rates.Keys.ToArray(), all.Created!.Keys.ToArray());
        Assert.Equal("133456789012345679", all.Created["11"]);
        var one = SystemTelemetryEngine.ProjectFastRates(rows, rates, false, 11, created);
        Assert.Equal("11", Assert.Single(one.Rates!).Key);
        Assert.Equal("133456789012345679", Assert.Single(one.Created!).Value);
        Assert.Null(SystemTelemetryEngine.ProjectFastRates(rows, rates, false, 11, created - 1).Rates);
        Assert.Null(SystemTelemetryEngine.ProjectFastRates(rows, rates, false, null, null).Created);
    }

    [Fact]
    public async Task OverviewPush_OmitsDeviceRowsOnly_AndLeavesSourceAndViewRepliesIntact()
    {
        const long created = 133456789012345679;
        var selected = MakeProc(567, "synthetic.exe", createTime: created);
        var snap = MakeSnapshot(1, new[] { selected }, selected);
        var disk = snap.Disk with
        {
            Drives = Enumerable.Range(0, 14).Select(i => snap.Disk.Drives[0] with { Name = $"Disk{i}" }).ToArray(),
            TotalReadMbSec = 1.2345678901234567, TotalWriteMbSec = null
        };
        var network = snap.Network with
        {
            Adapters = Enumerable.Range(0, 11).Select(i => snap.Network.Adapters[0] with { Name = $"Adapter{i}" }).ToArray(),
            PerProcessNetStatus = "active", PhysicalDownMbps = 2.345678901234567,
            Focus = new NetworkFocusTelemetry(567, created, true, 81.5, 0)
        };
        var fast = new FastTelemetrySnapshot(103, 103000, "now", "healthy", "", snap.Cpu, snap.Memory,
            disk, network, new Dictionary<string, double[]> { ["567"] = new[] { 81.5, 0, 2.5 } },
            new Dictionary<string, string> { ["567"] = "133456789012345679" });
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        string baseline = JsonSerializer.Serialize(fast, json);
        var slim = fast with
        {
            Disk = disk with { Drives = Array.Empty<DiskDriveTelemetry>() },
            Network = network with { Adapters = Array.Empty<NetworkAdapterTelemetry>() },
            DetailsOmitted = true
        };
        using var fx = new TempHostFixture("overview");
        fx.Host.PushFastFrame(fast);
        var sent = Assert.Single(fx.Messages).RootElement.GetProperty("data");
        Assert.Equal(JsonSerializer.Serialize(slim, json), sent.GetRawText());
        int before = Encoding.UTF8.GetByteCount(baseline);
        int after = Encoding.UTF8.GetByteCount(sent.GetRawText());
        Assert.True(after < before / 2, $"Fast data (14 drives, 11 adapters): {before} -> {after} UTF-8 bytes");
        Assert.Equal(baseline, JsonSerializer.Serialize(fast, json));

        foreach (var view in new[] { "overview", "network", "about" })
        {
            var reply = await fx.InvokeAsync("view.state", new { activeView = view, selectedKey = selected.Key });
            Assert.False(reply.GetProperty("data").TryGetProperty("detailsOmitted", out _));
            fx.Host.PushFastFrame(fast);
            var data = fx.Messages[^1].RootElement.GetProperty("data");
            Assert.Equal(view == "overview" ? sent.GetRawText() : baseline, data.GetRawText());
        }

        var connection = new NetworkConnectionEntry(567, selected.Name, "TCP", "LISTEN", "127.0.0.1", 80,
            "", 0, "LAN", CreateTime: created);
        snap = snap with { Disk = disk, Network = network with { Connections = new[] { connection } } };
        var filter = new TelemetryViewFilter { ActiveView = "overview", SelectedKey = selected.Key }.ToSnapshot();
        var full = MainConsoleHost.SlimLiveSnapshot(snap, filter, new HashSet<string>(), false);
        Assert.True(full.DetailsOmitted);
        Assert.Same(selected, full.SelectedProcess);
        Assert.Same(selected, Assert.Single(full.Processes));
        Assert.Equal(slim.Disk, full.Disk);
        Assert.Equal(slim.Network with { Connections = snap.Network.Connections }, full.Network);
        Assert.Same(snap.Timeline, full.Timeline);
        Assert.False(snap.DetailsOmitted);
        Assert.Equal(14, snap.Disk.Drives.Count);
        Assert.Equal(11, snap.Network.Adapters.Count);
        var replay = snap with { IsReplay = true };
        Assert.Same(replay, MainConsoleHost.SlimLiveSnapshot(replay, filter, null, false));
    }

    [Fact]
    public async Task FastPages_OnlyDeliverForChartsOrInspector()
    {
        var snap = MakeSnapshot(1, Array.Empty<ProcessEntry>());
        var fast = new FastTelemetrySnapshot(5, 100, "now", "healthy", "", snap.Cpu,
            snap.Memory, snap.Disk, snap.Network, new Dictionary<string, double[]> { ["3"] = new double[] { 1, 2, 3 } });
        using var hw = new TempHostFixture("hardware");
        hw.Host.PushFastFrame(fast);
        var msg = Assert.Single(hw.Messages).RootElement;
        Assert.Equal("hardware", msg.GetProperty("activeView").GetString());
        Assert.False(msg.GetProperty("data").TryGetProperty("pidNetRates", out _));
        Assert.False(msg.GetProperty("data").TryGetProperty("detailsOmitted", out _));
        Assert.Equal(1, msg.GetProperty("data").GetProperty("disk").GetProperty("drives").GetArrayLength());
        Assert.Equal(1, msg.GetProperty("data").GetProperty("network").GetProperty("adapters").GetArrayLength());
        Assert.NotNull(fast.PidNetRates);

        using var fx = new TempHostFixture("about");
        fx.Host.PushFastFrame(fast);
        Assert.Empty(fx.Messages);
        await fx.InvokeAsync("view.state", new { activeView = "about", selectedKey = "3:1000" });
        fx.Host.PushFastFrame(fast);
        var last = fx.Messages[^1].RootElement;
        Assert.Equal("telemetry.fast", last.GetProperty("type").GetString());
        Assert.True(last.GetProperty("data").GetProperty("pidNetRates").TryGetProperty("3", out _));
        await fx.InvokeAsync("view.state", new { activeView = "settings", selectedKey = "" });
        int count = fx.Messages.Count;
        fx.Host.PushFastFrame(fast);
        Assert.Equal(count, fx.Messages.Count);
        await fx.InvokeAsync("view.state", new { activeView = "overview" });
        fx.Host.PushFastFrame(fast);
        Assert.Equal("overview", fx.Messages[^1].RootElement.GetProperty("activeView").GetString());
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
        Assert.True(pushes1[0].GetProperty("data").GetProperty("detailsOmitted").GetBoolean());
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
        var reveal = await fx.InvokeAsync("view.state", new
        {
            visibleColumns = new[] { "name", "pid", "cpu", "exePath" }
        });
        Assert.False(reveal.GetProperty("data").TryGetProperty("detailsOmitted", out _));
        var pushesAfterReveal = fx.DrainTelemetryEvents();
        Assert.True(pushesAfterReveal.Count >= 3);
        Assert.False(pushesAfterReveal[^1].GetProperty("data").TryGetProperty("detailsOmitted", out _));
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
    public async Task ViewTransitionsDuringReplayOrMinimizeDoNotConsumeHardware()
    {
        using var fx = new TempHostFixture();
        fx.Engine.SampleOnce();
        await fx.InvokeAsync("view.state", new { activeView = "hardware", replayOffsetSec = 1 });
        await fx.InvokeAsync("view.setActive", new { activeView = "network" });
        await fx.InvokeAsync("view.setActive", new { activeView = "hardware" });
        Assert.Equal(0, fx.Engine.GpuSampledFrames);
        Assert.True(fx.Engine.IsGpuSamplerReleased);
        fx.Host.SetWindowMinimizedForTest(true);
        await fx.InvokeAsync("view.state", new { activeView = "hardware", replayOffsetSec = 0 });
        Assert.True(fx.Engine.IsGpuSamplerReleased);
        Assert.Equal(0, fx.Engine.GpuSampledFrames);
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

    [Fact]
    public void SystemTelemetryEngine_GovernanceActive_TrimsUiBuffersAndAllowsBrowserBurstCompaction()
    {
        using var engine = new SystemTelemetryEngine();
        engine.SetGovernanceActive(active: true, needsResponsivenessProbe: false, scanIntervalMs: 3000);
        Assert.False(engine.GovernanceNeedsProbeForTest);
        Assert.Equal(3000, engine.GovernanceScanIntervalMsForTest);

        engine.SetTier1Active(true);
        var f1 = engine.SampleOnce(forceProcessScan: true);
        Assert.True(f1.AllProcesses.Count > 0);
        Assert.True(engine.HasNtProcessBufferForTest);

        engine.SetTier1Active(false);
        long nowTick = Environment.TickCount64;
        engine.SetTier0IdleSinceTickForTest(nowTick - 25_000);
        engine.RunTier0TickForTest(nowTick);

        Assert.True(engine.IsUiBuffersTrimmedForTest);
        Assert.True(engine.HasNtProcessBufferForTest); // kept alive for continuous governance
        Assert.True(engine.CanReclaimBrowserBurstForTest);
        Assert.Empty(engine.GetLatestRawFrame()?.AllProcesses ?? Array.Empty<ProcessEntry>());

        // Updating probe/interval while active stays true must take effect immediately.
        engine.SetGovernanceActive(active: true, needsResponsivenessProbe: true, scanIntervalMs: 2000);
        Assert.True(engine.GovernanceNeedsProbeForTest);
        Assert.Equal(2000, engine.GovernanceScanIntervalMsForTest);
    }

    [Fact]
    public void PdhTelemetryCollector_CachesInvalidPhysicalDiskInstanceNames()
    {
        Assert.False(PdhTelemetryCollector.TryParsePhysicalDiskInstance("_Total", out _, out _));
        int countAfterFirst = PdhTelemetryCollector.PhysicalDiskParseCacheCountForTest;
        Assert.True(countAfterFirst >= 1);
        Assert.False(PdhTelemetryCollector.TryParsePhysicalDiskInstance("_Total", out _, out _));
        Assert.Equal(countAfterFirst, PdhTelemetryCollector.PhysicalDiskParseCacheCountForTest);
    }

    [Fact]
    public void NetworkTelemetryCollector_UsesFastGetIfEntry2Path_AndRescansOnInvalidate()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var collector = new NetworkTelemetryCollector();
        var first = collector.CollectAdapters(1.0);
        Assert.False(collector.UsedFastAdapterPathForTest);
        Assert.True(collector.TrackedAdapterCountForTest > 0);
        Assert.True(first.Adapters.Count > 0);

        var second = collector.CollectAdapters(0.5);
        Assert.True(collector.UsedFastAdapterPathForTest);
        Assert.Equal(first.Adapters.Count, second.Adapters.Count);
        Assert.NotNull(second.LoopbackDownMbps);

        collector.InvalidateAdapterTopology();
        var third = collector.CollectAdapters(0.5);
        Assert.False(collector.UsedFastAdapterPathForTest);
        Assert.True(third.Adapters.Count > 0);
    }
}
