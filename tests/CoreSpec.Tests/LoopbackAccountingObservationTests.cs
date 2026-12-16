using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using CoreSpec.Native;
using CoreSpec.Telemetry;
using Xunit;

namespace CoreSpec.Tests;

// Opt-in observation, not a requirement that Windows expose application bytes
// on an interface. Run alone. Output contains only counts, deltas and flags.
public sealed class LoopbackAccountingObservationTests
{
    private const string Output = "CORESPEC_LOOP_TRACE";

    public sealed class ObservationAttribute : FactAttribute
    {
        public ObservationAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Output)))
                Skip = "Local loopback accounting observation: set " + Output;
        }
    }

    private readonly record struct Pair(long In, long Out)
    {
        public static Pair operator -(Pair end, Pair start) => new(end.In - start.In, end.Out - start.Out);
    }

    private sealed record Counts(int Rows, int Up, int FilterFlag, int MatchedIpv4Index,
        int ManagedRows, Pair Octets, Pair UnicastOctets, Pair UnicastPackets, Pair ManagedOctets,
        Pair TcpSegments, Pair UdpDatagrams);

    // No absolute counters in the trace. An absent interface is not a zero.
    private static object AbsoluteZero(Counts sample) => new
    {
        nativeIn = sample.Rows > 0 && sample.Octets.In == 0,
        nativeOut = sample.Rows > 0 && sample.Octets.Out == 0,
        managedIn = sample.ManagedRows > 0 && sample.ManagedOctets.In == 0,
        managedOut = sample.ManagedRows > 0 && sample.ManagedOctets.Out == 0
    };

    // Read all software-loopback rows before any CoreSpec name/flag filters.
    // GetIPStatistics uses .NET's own GetIfEntry2 marshalling: another lookup,
    // not an independent promise that the stack records localhost bytes.
    private static unsafe Counts ReadCounters()
    {
        int rows = 0, up = 0, filtered = 0, matched = 0, managed = 0;
        int loopIndex = NetworkInterface.LoopbackInterfaceIndex;
        long rx = 0, tx = 0, urx = 0, utx = 0, prx = 0, ptx = 0, mrx = 0, mtx = 0;
        uint status = IpHelperApi.GetIfTable2(out var table);
        if (status != 0 || table == IntPtr.Zero) throw new InvalidOperationException("GetIfTable2 failed");
        try
        {
            uint count = *(uint*)table;
            var first = (MIB_IF_ROW2*)((byte*)table + 8);
            for (uint i = 0; i < count; i++)
            {
                var row = first + i;
                if (row->Type != 24) continue;
                rows++;
                if (row->OperStatus == 1) up++;
                if ((row->InterfaceAndOperStatusFlags & 2) != 0) filtered++;
                if (row->InterfaceIndex == loopIndex) matched++;
                rx += (long)row->InOctets;
                tx += (long)row->OutOctets;
                urx += (long)row->InUcastOctets;
                utx += (long)row->OutUcastOctets;
                prx += (long)row->InUcastPkts;
                ptx += (long)row->OutUcastPkts;
            }
        }
        finally { IpHelperApi.FreeMibTable(table); }

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType != NetworkInterfaceType.Loopback) continue;
            var data = nic.GetIPStatistics();
            managed++;
            mrx += data.BytesReceived;
            mtx += data.BytesSent;
        }
        var properties = IPGlobalProperties.GetIPGlobalProperties();
        var tcp = properties.GetTcpIPv4Statistics();
        var udp = properties.GetUdpIPv4Statistics();
        return new(rows, up, filtered, matched, managed, new(rx, tx), new(urx, utx),
            new(prx, ptx), new(mrx, mtx), new(tcp.SegmentsReceived, tcp.SegmentsSent),
            new(udp.DatagramsReceived, udp.DatagramsSent));
    }

    private static Socket Local(bool tcp)
    {
        var socket = new Socket(AddressFamily.InterNetwork, tcp ? SocketType.Stream : SocketType.Dgram,
            tcp ? ProtocolType.Tcp : ProtocolType.Udp);
        try
        {
            socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    // No caller-supplied endpoints. Only an explicitly paired 127.0.0.1
    // receiver gets payload. Never echo received data to an unknown peer.
    private static async Task<int> Transfer(bool tcp, CancellationToken ct)
    {
        using var sender = Local(tcp);
        using var bound = Local(tcp);
        if (tcp) bound.Listen(1);
        else await bound.ConnectAsync(sender.LocalEndPoint!, ct);
        await sender.ConnectAsync(bound.LocalEndPoint!, ct);
        using var accepted = tcp ? await bound.AcceptAsync(ct) : null;
        var receiver = accepted ?? bound;
        Assert.True(sender.LocalEndPoint!.Equals(receiver.RemoteEndPoint) &&
                    receiver.LocalEndPoint!.Equals(sender.RemoteEndPoint));
        var payload = new byte[4096];
        var read = new byte[payload.Length];
        int verified = 0;
        for (int n = 0; n < (tcp ? 256 : 64); n++)
        {
            Array.Fill(payload, (byte)n);
            int position = 0;
            while (position < payload.Length)
            {
                int sent = await sender.SendAsync(payload.AsMemory(position), SocketFlags.None, ct);
                Assert.True(sent > 0 && (tcp || sent == payload.Length));
                int end = position + sent;
                while (position < end)
                {
                    int got = await receiver.ReceiveAsync(read.AsMemory(position, end - position), SocketFlags.None, ct);
                    Assert.True(got > 0 && (tcp || got == payload.Length));
                    position += got;
                }
            }
            Assert.True(payload.AsSpan().SequenceEqual(read));
            verified += position;
        }
        return verified;
    }

    [Observation]
    public async Task CompareInterfaceCountersToVerifiedLocalPayload()
    {
        string path = Environment.GetEnvironmentVariable(Output)!;
        Assert.True(OperatingSystem.IsWindows() && Environment.Is64BitProcess);
        Assert.True(Path.IsPathFullyQualified(path) && char.IsLetter(path[0]) && path[1] == ':' &&
            !path[2..].Contains(':') && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        using var identity = WindowsIdentity.GetCurrent();
        Assert.False(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator));
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var layout = new
        {
            size = Marshal.SizeOf<MIB_IF_ROW2>(),
            type = Marshal.OffsetOf<MIB_IF_ROW2>(nameof(MIB_IF_ROW2.Type)).ToInt32(),
            input = Marshal.OffsetOf<MIB_IF_ROW2>(nameof(MIB_IF_ROW2.InOctets)).ToInt32(),
            output = Marshal.OffsetOf<MIB_IF_ROW2>(nameof(MIB_IF_ROW2.OutOctets)).ToInt32()
        };
        var observations = new List<object>();
        string? error = null;
        try
        {
            Assert.True(layout.size == 1352 && layout.type == 1128 && layout.input == 1208 && layout.output == 1280);
            Assert.Equal(24u, NativeConstants.IF_TYPE_SOFTWARE_LOOPBACK);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var collector = new NetworkTelemetryCollector();
            var before = ReadCounters();
            var clock = Stopwatch.StartNew();
            collector.CollectAdapters(1);
            double last = 0;
            foreach (string stage in new[] { "idle", "tcp", "tcpSettled", "udp", "udpSettled" })
            {
                int payload = stage is "tcp" or "udp" ? await Transfer(stage == "tcp", timeout.Token) : 0;
                await Task.Delay(stage.EndsWith("Settled", StringComparison.Ordinal) ? 1100 : 200, timeout.Token);
                double now = clock.Elapsed.TotalSeconds;
                double elapsed = now - last;
                var data = collector.CollectAdapters(elapsed);
                var after = ReadCounters();
                observations.Add(new
                {
                    stage, verifiedPayloadBytes = payload, intervalMs = Math.Round(elapsed * 1000, 2),
                    after.Rows, after.Up, after.FilterFlag, after.MatchedIpv4Index, after.ManagedRows,
                    absoluteZeroBefore = AbsoluteZero(before),
                    absoluteZeroAfter = AbsoluteZero(after),
                    nativeBytes = after.Octets - before.Octets,
                    nativeUnicastBytes = after.UnicastOctets - before.UnicastOctets,
                    nativeUnicastPackets = after.UnicastPackets - before.UnicastPackets,
                    managedBytes = after.ManagedOctets - before.ManagedOctets,
                    managedMatchesRaw = after.ManagedRows > 0 && after.Octets == after.ManagedOctets,
                    // Host-wide, not attributed to the test sockets.
                    hostTcpSegments = after.TcpSegments - before.TcpSegments,
                    hostUdpDatagrams = after.UdpDatagrams - before.UdpDatagrams,
                    collectorRows = data.Adapters.Count(a => a.IsLoopback),
                    data.LoopbackDownMbps, data.LoopbackUpMbps,
                    collectorInBytes = data.LoopbackDownMbps * elapsed * 125000,
                    collectorOutBytes = data.LoopbackUpMbps * elapsed * 125000
                });
                before = after;
                last = now;
            }
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            throw;
        }
        finally
        {
            JsonSerializer.Serialize(file, new { layout, observations, error },
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true });
        }
    }
}
