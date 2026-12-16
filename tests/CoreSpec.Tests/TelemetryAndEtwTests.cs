using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;
using Xunit.Abstractions;

namespace CoreSpec.Tests;

public class TelemetryAndEtwTests
{
    private readonly ITestOutputHelper _output;

    public TelemetryAndEtwTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public unsafe void EtwAndDpiNativeStructSizes_MatchWindowsX64Abi()
    {
        Assert.Equal(48, sizeof(WNODE_HEADER));
        Assert.Equal(120, Marshal.SizeOf<EVENT_TRACE_PROPERTIES>());
        Assert.Equal(80, sizeof(EVENT_HEADER));
        Assert.Equal(112, sizeof(EVENT_RECORD));
        Assert.Equal(448, Marshal.SizeOf<EVENT_TRACE_LOGFILEW>());
        Assert.Equal(40, sizeof(MONITORINFO));
        Assert.Equal(unchecked((ulong)-1), EtwApi.INVALID_PROCESSTRACE_HANDLE);
    }

    [Fact]
    public void TryParseNetworkEvent_Ipv4TcpAndUdp_SendRecvDirectionAndPorts()
    {
        // IPv4 TCP Send (eventId=10): local=sport(54321), remote=dport(443), non-loopback 8.8.8.8 -> 192.168.1.10
        byte[] buf = new byte[36];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 4321u);   // PID
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 1460u);   // size
        buf[8] = 8; buf[9] = 8; buf[10] = 8; buf[11] = 8;                    // daddr = 8.8.8.8
        buf[12] = 192; buf[13] = 168; buf[14] = 1; buf[15] = 10;             // saddr = 192.168.1.10
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(16, 2), 443);       // dport
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(18, 2), 54321);     // sport

        Assert.True(EtwNetworkTraceCollector.TryParseNetworkEvent(10, buf, out var tcpSend));
        Assert.Equal(4321u, tcpSend.Pid);
        Assert.Equal(1460u, tcpSend.SizeBytes);
        Assert.True(tcpSend.IsSend);
        Assert.False(tcpSend.IsUdp);
        Assert.False(tcpSend.IsIpv6);
        Assert.False(tcpSend.IsLoopback);
        Assert.Equal(54321, tcpSend.LocalPort);
        Assert.Equal(443, tcpSend.RemotePort);

        // IPv4 TCP Recv (eventId=11): direction flipped -> local=dport(443), remote=sport(54321)
        Assert.True(EtwNetworkTraceCollector.TryParseNetworkEvent(11, buf, out var tcpRecv));
        Assert.False(tcpRecv.IsSend);
        Assert.False(tcpRecv.IsUdp);
        Assert.Equal(443, tcpRecv.LocalPort);
        Assert.Equal(54321, tcpRecv.RemotePort);

        // IPv4 UDP Send (42) & Recv (43) with loopback 127.0.0.1
        buf[8] = 127; buf[9] = 0; buf[10] = 0; buf[11] = 1;
        Assert.True(EtwNetworkTraceCollector.TryParseNetworkEvent(42, buf, out var udpSend));
        Assert.True(udpSend.IsSend);
        Assert.True(udpSend.IsUdp);
        Assert.True(udpSend.IsLoopback);
        Assert.Equal(54321, udpSend.LocalPort);
        Assert.Equal(443, udpSend.RemotePort);

        Assert.True(EtwNetworkTraceCollector.TryParseNetworkEvent(43, buf, out var udpRecv));
        Assert.False(udpRecv.IsSend);
        Assert.True(udpRecv.IsUdp);
        Assert.True(udpRecv.IsLoopback);
        Assert.Equal(443, udpRecv.LocalPort);
        Assert.Equal(54321, udpRecv.RemotePort);
    }

    [Fact]
    public void TryParseNetworkEvent_Ipv6TcpAndUdp_LoopbackAndMappedV4()
    {
        byte[] buf = new byte[52];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 9876u);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), 2048u);
        // daddr = ::1
        buf[8 + 15] = 1;
        // saddr = 2001:4860::8888
        buf[24] = 0x20; buf[25] = 0x01; buf[26] = 0x48; buf[27] = 0x60; buf[38] = 0x88; buf[39] = 0x88;
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(40, 2), 8080); // dport
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(42, 2), 60001); // sport

        Assert.True(EtwNetworkTraceCollector.TryParseNetworkEvent(26, buf, out var tcp6Send));
        Assert.True(tcp6Send.IsIpv6);
        Assert.True(tcp6Send.IsSend);
        Assert.False(tcp6Send.IsUdp);
        Assert.True(tcp6Send.IsLoopback);
        Assert.Equal(60001, tcp6Send.LocalPort);
        Assert.Equal(8080, tcp6Send.RemotePort);

        // ::ffff:127.0.0.1 mapped IPv4 loopback
        Array.Clear(buf, 8, 16);
        buf[8 + 10] = 0xFF; buf[8 + 11] = 0xFF; buf[8 + 12] = 127; buf[8 + 15] = 1;
        Assert.True(EtwNetworkTraceCollector.TryParseNetworkEvent(59, buf, out var udp6Recv));
        Assert.True(udp6Recv.IsIpv6);
        Assert.False(udp6Recv.IsSend);
        Assert.True(udp6Recv.IsUdp);
        Assert.True(udp6Recv.IsLoopback);
        Assert.Equal(8080, udp6Recv.LocalPort);
        Assert.Equal(60001, udp6Recv.RemotePort);

        // Non-loopback IPv6
        Array.Clear(buf, 8, 16);
        buf[8] = 0x26; buf[9] = 0x06;
        Assert.True(EtwNetworkTraceCollector.TryParseNetworkEvent(27, buf, out var tcp6Wan));
        Assert.False(tcp6Wan.IsLoopback);
    }

    [Fact]
    public void TryParseNetworkEvent_RejectsShortBuffersAndNonTrafficEvents()
    {
        Assert.False(EtwNetworkTraceCollector.TryParseNetworkEvent(10, new byte[19], out _));
        Assert.False(EtwNetworkTraceCollector.TryParseNetworkEvent(42, new byte[0], out _));
        Assert.False(EtwNetworkTraceCollector.TryParseNetworkEvent(26, new byte[43], out _));
        Assert.False(EtwNetworkTraceCollector.TryParseNetworkEvent(59, new byte[20], out _));
        // Non-traffic event IDs (Connect=12, Disconnect=13, TcpCopy=18, FailUdp=49)
        Assert.False(EtwNetworkTraceCollector.TryParseNetworkEvent(12, new byte[64], out _));
        Assert.False(EtwNetworkTraceCollector.TryParseNetworkEvent(13, new byte[64], out _));
        Assert.False(EtwNetworkTraceCollector.TryParseNetworkEvent(18, new byte[64], out _));
        Assert.False(EtwNetworkTraceCollector.TryParseNetworkEvent(49, new byte[64], out _));
    }

    [Fact]
    public async Task EtwCollector_RealLoopbackTcpAndUdpSelfCheck()
    {
        using var collector = new EtwNetworkTraceCollector("CoreSpec_NetTrace_UnitTest_v1");
        collector.SetConnectionTrackingEnabled(true);
        bool started = collector.Start();

        if (!collector.IsElevated)
        {
            Assert.False(started);
            Assert.Equal("elevation_required", collector.Status);
            _output.WriteLine($"[HONEST SKIP] Non-elevated test runner: EtwCollector.Status={collector.Status}, Error={collector.LastError}");
            return;
        }

        Assert.True(started, $"Elevated ETW Start failed: {collector.Status} / {collector.LastError}");
        Assert.Equal("active", collector.Status);

        uint myPid = (uint)Environment.ProcessId;
        byte[] payload = new byte[4096];
        new Random(42).NextBytes(payload);

        // Real loopback TCP transfer
        var tcpListener = new TcpListener(IPAddress.Loopback, 0);
        tcpListener.Start();
        int tcpPort = ((IPEndPoint)tcpListener.LocalEndpoint).Port;
        var acceptTask = tcpListener.AcceptTcpClientAsync();
        using (var client = new TcpClient())
        {
            client.Connect(IPAddress.Loopback, tcpPort);
            using var server = await acceptTask;
            for (int i = 0; i < 4; i++)
            {
                client.GetStream().Write(payload, 0, payload.Length);
                byte[] rx = new byte[payload.Length];
                int read = 0;
                while (read < rx.Length)
                {
                    int n = server.GetStream().Read(rx, read, rx.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
            }
        }
        tcpListener.Stop();

        // Real loopback UDP transfer
        using (var udpServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
        using (var udpClient = new UdpClient())
        {
            int udpPort = ((IPEndPoint)udpServer.Client.LocalEndPoint!).Port;
            byte[] udpPayload = new byte[1024];
            for (int i = 0; i < 4; i++)
            {
                udpClient.Send(udpPayload, udpPayload.Length, new IPEndPoint(IPAddress.Loopback, udpPort));
            }
        }

        // Wait up to 2.5s for 1s ETW FlushTimer to flush events
        double totalLoopbackObserved = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(500);
            var harvest = collector.HarvestRates(0.5);
            if (harvest.PidRates.TryGetValue(myPid, out var rate))
            {
                totalLoopbackObserved += rate.LoopbackBytesSec * 0.5;
                if (totalLoopbackObserved > 0) break;
            }
        }

        collector.Stop("paused_tier0");
        Assert.Equal("paused_tier0", collector.Status);
        Assert.True(totalLoopbackObserved > 0, $"Expected >0 loopback bytes captured by ETW for PID {myPid}");
        _output.WriteLine($"[ELEVATED PASS] Captured ~{totalLoopbackObserved:F0} loopback bytes for PID {myPid}");
    }

    [Fact]
    public void ProcessMetadataCache_600Items_ZeroPermanentDropsAndCachesAffinity()
    {
        using var cache = new ProcessMetadataCache();
        uint myPid = (uint)Environment.ProcessId;
        long myCreateTime = 0;
        IntPtr hSelf = Kernel32Api.GetCurrentProcess();
        if (Kernel32Api.GetProcessTimes(hSelf, out var ct, out _, out _, out _))
        {
            myCreateTime = ct.ToInt64();
        }

        // Enqueue 600 distinct items (far exceeding old 128 DropOldest channel limit)
        cache.GetOrSchedule(myPid, myCreateTime);
        for (uint i = 1; i < 600; i++)
        {
            // Use high synthetic PIDs that safely fail OpenProcess and cache empty ProcessMeta
            cache.GetOrSchedule(900_000u + i, 123456789L + i);
        }

        var sw = Stopwatch.StartNew();
        while (cache.CachedCount < 600 && sw.ElapsedMilliseconds < 5000)
        {
            Thread.Sleep(25);
        }

        Assert.Equal(600, cache.CachedCount);
        var selfMeta = cache.GetOrSchedule(myPid, myCreateTime);
        Assert.NotNull(selfMeta);
        Assert.False(string.IsNullOrEmpty(selfMeta!.ExePath));
        Assert.True(selfMeta.AffinityMask != 0, "Expected non-zero cached AffinityMask for current process");
    }

    [Fact]
    public void TelemetryEngine_SetTier1ActiveNonBlocking_And_NetworkConnectionsScoped()
    {
        using var engine = new SystemTelemetryEngine();
        var sw = Stopwatch.StartNew();
        engine.SetTier1Active(true);
        engine.SetFlyoutVisible(true);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 100, $"SetTier1Active/SetFlyoutVisible blocked for {sw.ElapsedMilliseconds}ms");

        engine.SampleOnce(forceProcessScan: true);

        var overviewFilter = new TelemetryViewFilterSnapshot(
            Category: "all", Search: "", SortBy: "cpu", SortDesc: true,
            ClusterFilter: "", CoreFilterIndex: -1, MaxRows: 40,
            ActiveView: "overview", PinnedKeys: Array.Empty<string>(), ResetStabilizer: false);

        var overviewSnap = engine.BuildSnapshot(overviewFilter, replayOffsetSec: 0, suspendedLedgerCount: 3);
        Assert.Empty(overviewSnap.Network.Connections);
        Assert.Equal(3, overviewSnap.SuspendedLedgerCount);
    }

    [Theory]
    [InlineData("Teredo Tunneling Pseudo-Interface", "Microsoft Teredo Tunneling Adapter", 6u, 0u, true)]
    [InlineData("VMware Network Adapter VMnet8", "VMware Virtual Ethernet Adapter for VMnet8", 6u, 0u, true)]
    [InlineData("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", 6u, 0u, true)]
    [InlineData("vSwitch", "Hyper-V Virtual Switch Extension Adapter", 6u, 0u, true)]
    [InlineData("VirtualBox Host-Only Network", "VirtualBox Host-Only Ethernet Adapter", 6u, 0u, true)]
    [InlineData("OpenVPN TAP", "TAP-Windows Adapter V9", 6u, 0u, true)]
    [InlineData("WireGuard Tunnel", "WireGuard Tunnel", 6u, 0u, true)]
    [InlineData("Tailscale", "Tailscale Tunnel", 6u, 0u, true)]
    [InlineData("ZeroTier One", "ZeroTier Virtual Port", 6u, 0u, true)]
    [InlineData("Loopback Pseudo-Interface 1", "Software Loopback Interface 1", 24u, 0u, true)]
    [InlineData("Custom Tunnel", "Generic Tunnel", 131u, 11u, true)]
    [InlineData("以太网", "Intel(R) Ethernet Controller I225-V", 6u, 0u, false)]
    [InlineData("WLAN", "Intel(R) Wi-Fi 6E AX211 160MHz", 71u, 0u, false)]
    public void NetworkTelemetryCollector_IsVirtualAdapter_DistinguishesVirtualVsPhysicalNics(
        string alias, string desc, uint ifType, uint tunnelType, bool expectedVirtual)
    {
        Assert.Equal(expectedVirtual, NetworkTelemetryCollector.IsVirtualAdapter(alias, desc, ifType, tunnelType));
    }

    [Fact]
    public void EtwCollector_ErrorsAndProcessDetail_UseNaturalMessagesWithoutSystemJargon()
    {
        using var collector = new EtwNetworkTraceCollector("CoreSpec_JargonCheck_v1");
        if (!collector.IsElevated)
        {
            Assert.False(collector.Start());
            Assert.DoesNotContain("StartTraceW", collector.LastError);
            Assert.DoesNotContain("EnableTraceEx2", collector.LastError);
            Assert.DoesNotContain("OpenTraceW", collector.LastError);
            Assert.DoesNotContain("Win32=", collector.LastError);
        }

        using var cache = new ProcessMetadataCache();
        var sysDetail = cache.InspectProcessDetail(4, 0, "System", "L3", false, Array.Empty<NetworkConnectionEntry>());
        Assert.Equal("kernel_pseudo", sysDetail.CommandLineDenyReason);
        Assert.DoesNotContain("PPL", sysDetail.CommandLine);
        Assert.DoesNotContain("NTSTATUS", sysDetail.CommandLine);

        uint selfPid = (uint)Environment.ProcessId;
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var selfDetail = cache.InspectProcessDetail(selfPid, self.StartTime.ToFileTimeUtc(), "dotnet.exe", "L3", false, Array.Empty<NetworkConnectionEntry>());
        Assert.Equal("none", selfDetail.CommandLineDenyReason);
    }

    [Fact]
    public void EtwSplitHarvest_And_Rolling1sWindow_PreventPrematureConnBucketDropAndSawtooth()
    {
        using var collector = new EtwNetworkTraceCollector("CoreSpec_SingleHarvestTest_v1");
        collector.SetConnectionTrackingEnabled(true);

        // Inject physical outbound + connection packet (non-loopback)
        collector.AccumulateParsedPacket(new ParsedNetPacket(
            Pid: 4242, SizeBytes: 1_000_000, IsSend: false, IsUdp: false, IsIpv6: false, IsLoopback: false, LocalPort: 50000, RemotePort: 443));

        // HarvestPidDeltaBytes ONLY harvests PID deltas and NEVER clears _tcpConnAccum / _udpConnAccum
        var pidBatch1 = collector.HarvestPidDeltaBytes();
        Assert.True(pidBatch1.PidDeltas.ContainsKey(4242u));
        Assert.Equal(1_000_000, pidBatch1.PidDeltas[4242u].PhysDownBytes);

        // Connection buckets must STILL hold full 1_000_000 bytes after HarvestPidDeltaBytes!
        var connRates = collector.HarvestConnRates(1.0);
        Assert.True(connRates.TcpConnRates.TryGetValue(new TcpConnRateKey(4242u, 50000, 443), out var cr));
        Assert.Equal(1_000_000.0, cr.DownBytesSec);

        // 1000ms rolling byte window smooths a 1s ETW FlushTimer burst across 10 x 100ms Layer 1 ticks (~1 MB/s, zero 0/10x sawtooth)
        var win = new EtwRollingByteWindow();
        win.Push(pidBatch1, 1000, 100);
        for (int t = 1100; t <= 1900; t += 100)
        {
            var empty = new EtwPidDeltaBatch(new Dictionary<uint, PidDeltaBytes>(0), 0, 0);
            win.Push(empty, t, 100);
            var smoothed = win.GetSmoothedRates(t, out _);
            Assert.True(smoothed.TryGetValue(4242u, out var r), $"Expected PID 4242 rate to stay smoothed at tick {t}");
            Assert.InRange(r.PhysDownBytesSec, 900_000.0, 1_100_000.0);
        }
    }

    [Fact]
    public void FilterSortConnections_9Cols_DomainSearchAndTop200Truncation_Work()
    {
        var list = new List<NetworkConnectionEntry>();
        for (uint i = 1; i <= 250; i++)
        {
            list.Add(new NetworkConnectionEntry(
                Pid: i,
                ProcessName: i == 7 ? "curl.exe" : $"app{i:000}.exe",
                Protocol: i % 2 == 0 ? "TCP" : "UDP",
                State: i % 3 == 0 ? "LISTEN" : "ESTABLISHED",
                LocalAddress: "192.168.1.10",
                LocalPort: (int)(10000 + i),
                RemoteAddress: i % 5 == 0 ? "192.168.1.99" : "1.1.1.1",
                RemotePort: 443,
                Domain: i % 5 == 0 ? "LAN" : "WAN",
                DownBytesSec: i * 100.0,
                UpBytesSec: i * 10.0));
        }

        // Top 200 truncation + ALL domain case-insensitive
        var allFilter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 80, "network", Array.Empty<string>(), false, null, "all", "", "downBytesSec", true);
        var (top200, totalCount, filteredCount) = SystemTelemetryEngine.FilterSortConnections(list, allFilter);
        Assert.Equal(250, totalCount);
        Assert.Equal(250, filteredCount);
        Assert.Equal(200, top200.Count);
        Assert.Equal(250u, top200[0].Pid);

        // Domain filter + endpoint search + sort by localEndpoint asc
        var lanFilter = new TelemetryViewFilterSnapshot("all", "", "cpu", true, "", -1, 80, "network", Array.Empty<string>(), false, null, "LAN", "10005", "localEndpoint", false);
        var (lanFiltered, _, lanCount) = SystemTelemetryEngine.FilterSortConnections(list, lanFilter);
        Assert.Equal(1, lanCount);
        Assert.Equal(5u, lanFiltered[0].Pid);
    }

    [Fact]
    public void SuspendedLedgerStore_ReconcileAlive_WorksWithoutNtScan_And_EmptyFastPath()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "CoreSpecLedgerReconcile_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var store = new CoreSpec.Control.SuspendedLedgerStore(Path.Combine(tmpDir, "suspended-ledger.json"));
            Assert.Equal(0, store.GetCachedCount());
            Assert.Empty(store.ReconcileAlive(Array.Empty<ProcessEntry>()));

            store.RecordSuspended(101, 555L, "alive-susp.exe");
            store.RecordSuspended(102, 666L, "externally-resumed.exe");
            store.RecordSuspended(103, 777L, "exited.exe");
            Assert.Equal(3, store.GetCachedCount());

            var snapshot = new[]
            {
                new ProcessEntry("101:555", 101, 4, 555L, "alive-susp.exe", "alive", "app", "L0", false, false, IsSuspended: true, IsEcoMode: false,
                    0, 0, 0, 10, 10, 10, 1, false, 0, 0, 1, 1, 8, 0, "-", "-", "", "", "", "", Array.Empty<double>()),
                new ProcessEntry("102:666", 102, 4, 666L, "externally-resumed.exe", "res", "app", "L0", false, false, IsSuspended: false, IsEcoMode: false,
                    0, 0, 0, 10, 10, 10, 1, false, 0, 0, 1, 1, 8, 0, "-", "-", "", "", "", "", Array.Empty<double>())
            };

            var alive = store.ReconcileAlive(snapshot);
            var single = Assert.Single(alive);
            Assert.Equal(101u, single.Pid);
            Assert.Equal(1, store.GetCachedCount());
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Theory]
    [InlineData(false, true, false, false, true)]   // Physical UP NIC -> counted
    [InlineData(false, true, true, false, false)]   // Virtual UP NIC (vEthernet/VMnet/VPN) -> excluded
    [InlineData(false, true, false, true, false)]   // Filter interface -> excluded
    [InlineData(true, true, false, false, false)]   // Loopback -> excluded from physical
    [InlineData(false, false, false, false, false)] // Down physical NIC -> excluded
    public void NetworkTelemetryCollector_ShouldCountAsPhysicalAdapter_ExcludesVirtualAndFilterAndLoopback(
        bool isLoopback, bool isUp, bool isVirtual, bool isIgnoredFilter, bool expected)
    {
        Assert.Equal(expected, NetworkTelemetryCollector.ShouldCountAsPhysicalAdapter(isLoopback, isUp, isVirtual, isIgnoredFilter));
        Assert.True(NetworkTelemetryCollector.IsFilterInterface(0x02));
        Assert.False(NetworkTelemetryCollector.IsFilterInterface(0x01));
    }

    [Fact]
    public void EtwRollingByteWindow_Jittered1sPeriod_MaintainsSteadyRateWithoutHalfDrop()
    {
        var win = new EtwRollingByteWindow();
        EtwPidDeltaBatch MakeBatch(long bytes, long t0) => new(
            new Dictionary<uint, PidDeltaBytes> { [777u] = new PidDeltaBytes(bytes, 0, 0) },
            10, 0);

        // Steady 1,000,000 B/s with jittered 1s period: 985ms, 1015ms, 990ms, 1010ms
        long[] ticks = { 1000, 1985, 3000, 3990, 5000 };
        long[] deltas = { 1_000_000, 985_000, 1_015_000, 990_000, 1_010_000 };
        for (int i = 0; i < ticks.Length; i++)
        {
            win.Push(MakeBatch(deltas[i], ticks[i]), ticks[i], 1000);
            var rates = win.GetSmoothedRates(ticks[i], out _);
            Assert.True(rates.TryGetValue(777u, out var r));
            // Must remain within +-5% of 1,000,000 B/s (previously dropped to ~500,000 B/s on 985ms tick!)
            Assert.InRange(r.PhysDownBytesSec, 950_000.0, 1_050_000.0);
        }

        // Partial slide-out check: advancing 500ms with zero new bytes must decay linearly (~500,000 B/s), never stuck at 1,000,000 B/s
        win.Push(new EtwPidDeltaBatch(new Dictionary<uint, PidDeltaBytes>(0), 0, 0), 5500, 500);
        var decayed = win.GetSmoothedRates(5500, out _);
        Assert.True(decayed.TryGetValue(777u, out var rDecay));
        Assert.InRange(rDecay.PhysDownBytesSec, 450_000.0, 550_000.0);
    }

    private sealed record Strict64Dto(
        [property: System.Text.Json.Serialization.JsonConverter(typeof(Int64StringJsonConverter))] long Ct,
        [property: System.Text.Json.Serialization.JsonConverter(typeof(UInt64StringJsonConverter))] ulong Mask);

    [Fact]
    public void Json64BitConverters_PreserveBit63AndAdjacentFiletime_AndRejectFloatLoss()
    {
        var a = new Strict64Dto(134000000000000000L, 0x8000000000000001UL);
        var b = new Strict64Dto(134000000000000001L, 0x8000000000000001UL);
        string ja = System.Text.Json.JsonSerializer.Serialize(a), jb = System.Text.Json.JsonSerializer.Serialize(b);
        Assert.NotEqual(ja, jb);
        Assert.Equal(a, System.Text.Json.JsonSerializer.Deserialize<Strict64Dto>(ja));
        Assert.Equal(b, System.Text.Json.JsonSerializer.Deserialize<Strict64Dto>(jb));

        var fromHex = System.Text.Json.JsonSerializer.Deserialize<Strict64Dto>("{\"Ct\":\"134000000000000001\",\"Mask\":\"0x8000000000000001\"}");
        Assert.Equal(b, fromHex);
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<Strict64Dto>("{\"Ct\":134000000000000000.5,\"Mask\":\"1\"}"));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<Strict64Dto>("{\"Ct\":\"1\",\"Mask\":1.5}"));
        Assert.False(UInt64StringJsonConverter.TryParseStrict("0x10000000000000000", out _));
    }

    [Fact]
    public void EtwConnectionScope_FocusPidIsolatesConnBucketsWithoutHarmingPidTotals_AndClearsOnSwitch()
    {
        using var etw = new EtwNetworkTraceCollector("CoreSpec_ScopeTest_" + Guid.NewGuid().ToString("N"));
        etw.SetConnectionScope(1001);
        etw.AccumulateParsedPacket(new ParsedNetPacket(1001, 4000, IsSend: false, IsUdp: false, IsIpv6: false, IsLoopback: false, 50001, 443));
        etw.AccumulateParsedPacket(new ParsedNetPacket(2002, 9000, IsSend: true, IsUdp: false, IsIpv6: false, IsLoopback: false, 50002, 443));

        var pidDeltas = etw.HarvestPidDeltaBytes();
        Assert.Equal(4000L, pidDeltas.PidDeltas[1001].PhysDownBytes);
        Assert.Equal(9000L, pidDeltas.PidDeltas[2002].PhysUpBytes); // Unfocused PID totals intact

        var connRates = etw.HarvestConnRates(1.0);
        Assert.Single(connRates.TcpConnRates);
        Assert.True(connRates.TcpConnRates.ContainsKey(new TcpConnRateKey(1001, 50001, 443)));
        Assert.False(connRates.TcpConnRates.ContainsKey(new TcpConnRateKey(2002, 50002, 443)));

        etw.AccumulateParsedPacket(new ParsedNetPacket(1001, 2000, false, false, false, false, 50001, 443));
        etw.SetConnectionScope(2002); // Scope change must immediately purge old connection buckets
        Assert.Empty(etw.HarvestConnRates(1.0).TcpConnRates);
    }
}
