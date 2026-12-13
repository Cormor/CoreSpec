using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

public sealed record ProcessNetAggregate(
    int ActiveConnections,
    string PrimaryDomain,
    string PortsSummary);

/// <summary>
/// Tier-0 GetIfTable2 adapter throughput (physical vs SoftwareLoopback) and
/// Tier-1 dual-stack AF_INET + AF_INET6 TCP/UDP connection table with ::ffff:x.x.x.x unwrapping.
/// </summary>
public sealed unsafe class NetworkTelemetryCollector : IDisposable
{
    private readonly record struct AdapterStaticMeta(
        string Name,
        string Description,
        bool IsVirtual,
        bool IsIgnoredFilter);

    private readonly Dictionary<ulong, (ulong InOctets, ulong OutOctets)> _prevOctets = new();
    private readonly Dictionary<ulong, (ulong BaseIn, ulong BaseOut)> _baseOctets = new();
    private readonly Dictionary<ulong, AdapterStaticMeta> _adapterMetaCache = new();
    private readonly object _adapterLock = new();
    private readonly object _connBufLock = new();

    private static readonly string[] VirtualAdapterMarkers =
    {
        "Teredo", "VMware", "VMnet", "vEthernet", "vSwitch", "Hyper-V",
        "WSL", "VirtualBox", "TAP-Windows", "WireGuard", "Tailscale",
        "ZeroTier", "Loopback", "Virtual", "6to4", "isatap", "IP-HTTPS",
        "WAN Miniport", "Kernel Debug"
    };

    public static bool IsVirtualAdapter(string? alias, string? description, uint ifType, uint tunnelType)
    {
        if (ifType == NativeConstants.IF_TYPE_SOFTWARE_LOOPBACK ||
            ifType == NativeConstants.IF_TYPE_TUNNEL ||
            tunnelType != 0)
        {
            return true;
        }

        string a = alias ?? "";
        string d = description ?? "";
        foreach (string marker in VirtualAdapterMarkers)
        {
            if (a.Contains(marker, StringComparison.OrdinalIgnoreCase) ||
                d.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static bool IsFilterInterface(byte interfaceAndOperStatusFlags) =>
        (interfaceAndOperStatusFlags & 0x02) != 0;

    public static bool ShouldCountAsPhysicalAdapter(bool isLoopback, bool isUp, bool isVirtual, bool isIgnoredFilter) =>
        !isLoopback && isUp && !isVirtual && !isIgnoredFilter;
    private IntPtr _connBuf;
    private uint _connBufSize;
    private volatile bool _disposed;

    private volatile List<NetworkConnectionEntry> _cachedConnections = new();
    private volatile Dictionary<uint, ProcessNetAggregate> _cachedPidAgg = new();
    private volatile Dictionary<uint, List<NetworkConnectionEntry>> _cachedPidConns = new();
    private volatile int _activeTcpCount;
    private volatile int _activeUdpCount;
    private volatile int _loopbackConnCount;
    private volatile int _lanConnCount;
    private volatile int _wanConnCount;

    public NetworkTelemetryCollector()
    {
    }

    public void TrimConnectionBuffer()
    {
        lock (_connBufLock)
        {
            if (_connBuf != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_connBuf);
                _connBuf = IntPtr.Zero;
                _connBufSize = 0;
            }
        }
        _cachedConnections = new List<NetworkConnectionEntry>(0);
        _cachedPidAgg = new Dictionary<uint, ProcessNetAggregate>(0);
        _cachedPidConns = new Dictionary<uint, List<NetworkConnectionEntry>>(0);
        _activeTcpCount = 0;
        _activeUdpCount = 0;
        _loopbackConnCount = 0;
        _lanConnCount = 0;
        _wanConnCount = 0;
    }

    public NetworkTelemetry CollectAdapters(double elapsedSec)
    {
        lock (_adapterLock)
        {
            return CollectAdaptersLocked(elapsedSec);
        }
    }

    private NetworkTelemetry CollectAdaptersLocked(double elapsedSec)
    {
        var adapters = new List<NetworkAdapterTelemetry>();
        double physDown = 0, physUp = 0, loopDown = 0, loopUp = 0;

        if (IpHelperApi.GetIfTable2(out IntPtr tablePtr) == 0 && tablePtr != IntPtr.Zero)
        {
            try
            {
                uint count = *(uint*)tablePtr;
                // MIB_IF_TABLE2: NumEntries (4 bytes) + 4 bytes alignment padding before MIB_IF_ROW2[0] (starts with ulong InterfaceLuid)
                byte* rowBase = (byte*)tablePtr + 8;
                int rowStride = sizeof(MIB_IF_ROW2);

                double safeDt = Math.Max(0.1, elapsedSec);

                for (uint i = 0; i < count; i++)
                {
                    MIB_IF_ROW2* row = (MIB_IF_ROW2*)(rowBase + i * rowStride);
                    bool isLoopback = row->Type == NativeConstants.IF_TYPE_SOFTWARE_LOOPBACK;
                    bool isUp = row->OperStatus == NativeConstants.IF_OPER_STATUS_UP;

                    ulong luid = row->InterfaceLuid;
                    if (!_adapterMetaCache.TryGetValue(luid, out var meta))
                    {
                        string alias = ReadFixedString(row->Alias, 257);
                        string desc = ReadFixedString(row->Description, 257);
                        bool isVirtual = IsVirtualAdapter(alias, desc, row->Type, row->TunnelType);
                        bool isIgnored = IsFilterInterface(row->InterfaceAndOperStatusFlags) ||
                                         desc.Contains("Filter", StringComparison.OrdinalIgnoreCase) ||
                                         desc.Contains("QoS Packet Scheduler", StringComparison.OrdinalIgnoreCase) ||
                                         desc.Contains("WFP ", StringComparison.OrdinalIgnoreCase);
                        string name = string.IsNullOrWhiteSpace(alias) ? desc : alias;
                        meta = new AdapterStaticMeta(name, desc, isVirtual, isIgnored);
                        if (_adapterMetaCache.Count < 512)
                        {
                            _adapterMetaCache[luid] = meta;
                        }
                    }

                    if (meta.IsIgnoredFilter)
                    {
                        continue;
                    }

                    ulong inOct = row->InOctets;
                    ulong outOct = row->OutOctets;

                    if (!_baseOctets.ContainsKey(luid))
                    {
                        _baseOctets[luid] = (inOct, outOct);
                    }

                    double downMbps = 0;
                    double upMbps = 0;
                    if (_prevOctets.TryGetValue(luid, out var prev))
                    {
                        ulong dIn = inOct >= prev.InOctets ? (inOct - prev.InOctets) : 0;
                        ulong dOut = outOct >= prev.OutOctets ? (outOct - prev.OutOctets) : 0;
                        downMbps = (dIn * 8.0) / (safeDt * 1_000_000.0);
                        upMbps = (dOut * 8.0) / (safeDt * 1_000_000.0);
                    }
                    _prevOctets[luid] = (inOct, outOct);

                    if (!isUp && downMbps < 0.001 && upMbps < 0.001 && !isLoopback)
                        continue;

                    if (isLoopback)
                    {
                        loopDown += downMbps;
                        loopUp += upMbps;
                    }
                    else if (ShouldCountAsPhysicalAdapter(isLoopback, isUp, meta.IsVirtual, meta.IsIgnoredFilter))
                    {
                        physDown += downMbps;
                        physUp += upMbps;
                    }

                    var baseVal = _baseOctets[luid];
                    double totalDownMb = inOct >= baseVal.BaseIn ? (inOct - baseVal.BaseIn) / (1024.0 * 1024.0) : 0;
                    double totalUpMb = outOct >= baseVal.BaseOut ? (outOct - baseVal.BaseOut) / (1024.0 * 1024.0) : 0;
                    double linkMbps = row->ReceiveLinkSpeed > 0 && row->ReceiveLinkSpeed < ulong.MaxValue / 2
                        ? Math.Round(row->ReceiveLinkSpeed / 1_000_000.0, 0)
                        : 0;

                    adapters.Add(new NetworkAdapterTelemetry(
                        Name: meta.Name,
                        Description: meta.Description,
                        IsLoopback: isLoopback,
                        IsUp: isUp,
                        LinkSpeedMbps: linkMbps,
                        DownMbps: Math.Round(downMbps, 2),
                        UpMbps: Math.Round(upMbps, 2),
                        TotalDownMb: Math.Round(totalDownMb, 2),
                        TotalUpMb: Math.Round(totalUpMb, 2),
                        IsVirtual: meta.IsVirtual));
                }
            }
            finally
            {
                IpHelperApi.FreeMibTable(tablePtr);
            }
        }

        adapters.Sort((a, b) =>
        {
            int rankA = a.IsLoopback ? 2 : (a.IsVirtual ? 1 : 0);
            int rankB = b.IsLoopback ? 2 : (b.IsVirtual ? 1 : 0);
            if (rankA != rankB) return rankA.CompareTo(rankB);
            int cmp = (b.DownMbps + b.UpMbps).CompareTo(a.DownMbps + a.UpMbps);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Name, b.Name);
        });

        return new NetworkTelemetry(
            PhysicalDownMbps: Math.Round(physDown, 2),
            PhysicalUpMbps: Math.Round(physUp, 2),
            LoopbackDownMbps: Math.Round(loopDown, 2),
            LoopbackUpMbps: Math.Round(loopUp, 2),
            ActiveTcpCount: _activeTcpCount,
            ActiveUdpCount: _activeUdpCount,
            LoopbackConnCount: _loopbackConnCount,
            LanConnCount: _lanConnCount,
            WanConnCount: _wanConnCount,
            Adapters: adapters,
            Connections: _cachedConnections);
    }

    public void RefreshConnections(
        IReadOnlyDictionary<uint, string> pidNames,
        IReadOnlyDictionary<TcpConnRateKey, (double DownBytesSec, double UpBytesSec)>? tcpRates = null,
        IReadOnlyDictionary<UdpConnRateKey, (double DownBytesSec, double UpBytesSec)>? udpRates = null)
    {
        if (_disposed) return;
        var list = new List<NetworkConnectionEntry>(512);
        int tcpCount = 0, udpCount = 0, loopCount = 0, lanCount = 0, wanCount = 0;

        lock (_connBufLock)
        {
            if (_disposed) return;
            if (!EnsureConnBuffer(256 * 1024)) return;
            ReadTcp4(list, pidNames, tcpRates, ref tcpCount, ref loopCount, ref lanCount, ref wanCount);
            ReadTcp6(list, pidNames, tcpRates, ref tcpCount, ref loopCount, ref lanCount, ref wanCount);
            ReadUdp4(list, pidNames, udpRates, ref udpCount, ref loopCount, ref lanCount, ref wanCount);
            ReadUdp6(list, pidNames, udpRates, ref udpCount, ref loopCount, ref lanCount, ref wanCount);
        }

        var byPid = new Dictionary<uint, List<NetworkConnectionEntry>>();
        foreach (var c in list)
        {
            if (!byPid.TryGetValue(c.Pid, out var pList))
            {
                pList = new List<NetworkConnectionEntry>();
                byPid[c.Pid] = pList;
            }
            pList.Add(c);
        }

        var agg = new Dictionary<uint, ProcessNetAggregate>(byPid.Count);
        var portSet = new HashSet<int>();
        var portList = new List<int>(16);
        var sb = new StringBuilder(64);
        foreach (var kv in byPid)
        {
            int wan = 0, lan = 0, loop = 0;
            portSet.Clear();
            foreach (var c in kv.Value)
            {
                if (c.Domain == "WAN") wan++;
                else if (c.Domain == "LAN") lan++;
                else if (c.Domain == "LOOPBACK") loop++;

                if (c.State == "LISTEN" || c.Protocol.StartsWith("UDP", StringComparison.Ordinal))
                {
                    if (c.LocalPort > 0) portSet.Add(c.LocalPort);
                }
                else if (c.RemotePort > 0)
                {
                    portSet.Add(c.RemotePort);
                }
            }

            string domain = wan > 0 ? "WAN" : (lan > 0 ? "LAN" : (loop > 0 ? "LOOPBACK" : "LISTEN"));
            string portsSummary;
            if (portSet.Count > 0)
            {
                portList.Clear();
                foreach (int p in portSet) portList.Add(p);
                portList.Sort();
                sb.Clear();
                int take = Math.Min(5, portList.Count);
                for (int i = 0; i < take; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(':').Append(portList[i]);
                }
                if (portList.Count > 5)
                {
                    sb.Append(" +").Append(portList.Count - 5);
                }
                portsSummary = sb.ToString();
            }
            else
            {
                portsSummary = "-";
            }
            agg[kv.Key] = new ProcessNetAggregate(kv.Value.Count, domain, portsSummary);
        }

        _activeTcpCount = tcpCount;
        _activeUdpCount = udpCount;
        _loopbackConnCount = loopCount;
        _lanConnCount = lanCount;
        _wanConnCount = wanCount;
        _cachedConnections = list;
        _cachedPidAgg = agg;
        _cachedPidConns = byPid;
    }

    public ProcessNetAggregate? GetProcessAggregate(uint pid) =>
        _cachedPidAgg.TryGetValue(pid, out var a) ? a : null;

    public IReadOnlyList<NetworkConnectionEntry> GetProcessConnections(uint pid) =>
        _cachedPidConns.TryGetValue(pid, out var list) ? list : Array.Empty<NetworkConnectionEntry>();

    public IReadOnlyList<NetworkConnectionEntry> CurrentConnections => _cachedConnections;

    private bool EnsureConnBuffer(uint needed)
    {
        if (needed <= _connBufSize && _connBuf != IntPtr.Zero) return true;
        if (needed > 32 * 1024 * 1024) return false;
        uint next = _connBufSize == 0
            ? Math.Max(needed, 256u * 1024u)
            : Math.Max(needed + 32768, _connBufSize * 2);
        _connBuf = _connBuf == IntPtr.Zero
            ? Marshal.AllocHGlobal((int)next)
            : Marshal.ReAllocHGlobal(_connBuf, (IntPtr)next);
        _connBufSize = next;
        return true;
    }

    private void ReadTcp4(
        List<NetworkConnectionEntry> list,
        IReadOnlyDictionary<uint, string> names,
        IReadOnlyDictionary<TcpConnRateKey, (double DownBytesSec, double UpBytesSec)>? tcpRates,
        ref int tcpCount, ref int loopCount, ref int lanCount, ref int wanCount)
    {
        uint size = _connBufSize;
        uint ret = IpHelperApi.GetExtendedTcpTable(_connBuf, ref size, false, NativeConstants.AF_INET, NativeConstants.TCP_TABLE_OWNER_PID_ALL, 0);
        if (ret == NativeConstants.ERROR_INSUFFICIENT_BUFFER && EnsureConnBuffer(size))
        {
            size = _connBufSize;
            ret = IpHelperApi.GetExtendedTcpTable(_connBuf, ref size, false, NativeConstants.AF_INET, NativeConstants.TCP_TABLE_OWNER_PID_ALL, 0);
        }
        if (ret != 0) return;

        uint num = *(uint*)_connBuf;
        var rows = (MIB_TCPROW_OWNER_PID*)((byte*)_connBuf + 4);
        for (uint i = 0; i < num; i++)
        {
            var r = rows[i];
            int lPort = Ntohs(r.LocalPort);
            int rPort = r.State == 2 ? 0 : Ntohs(r.RemotePort); // 2 = MIB_TCP_STATE_LISTEN
            string state = TcpStateName(r.State);
            string domain = r.State == 2 ? "LISTEN" : ClassifyIpv4Raw(r.RemoteAddr);
            double downBps = 0, upBps = 0;
            if (tcpRates != null && tcpRates.TryGetValue(new TcpConnRateKey(r.OwningPid, lPort, rPort), out var rate))
            {
                downBps = rate.DownBytesSec;
                upBps = rate.UpBytesSec;
            }

            tcpCount++;
            CountDomain(domain, ref loopCount, ref lanCount, ref wanCount);
            list.Add(new NetworkConnectionEntry(
                r.OwningPid,
                names.TryGetValue(r.OwningPid, out var pn) ? pn : $"PID {r.OwningPid}",
                "TCP", state, FormatIpv4(r.LocalAddr), lPort, r.State == 2 ? "*" : FormatIpv4(r.RemoteAddr), rPort, domain,
                downBps, upBps));
        }
    }

    private void ReadTcp6(
        List<NetworkConnectionEntry> list,
        IReadOnlyDictionary<uint, string> names,
        IReadOnlyDictionary<TcpConnRateKey, (double DownBytesSec, double UpBytesSec)>? tcpRates,
        ref int tcpCount, ref int loopCount, ref int lanCount, ref int wanCount)
    {
        uint size = _connBufSize;
        uint ret = IpHelperApi.GetExtendedTcpTable(_connBuf, ref size, false, NativeConstants.AF_INET6, NativeConstants.TCP_TABLE_OWNER_PID_ALL, 0);
        if (ret == NativeConstants.ERROR_INSUFFICIENT_BUFFER && EnsureConnBuffer(size))
        {
            size = _connBufSize;
            ret = IpHelperApi.GetExtendedTcpTable(_connBuf, ref size, false, NativeConstants.AF_INET6, NativeConstants.TCP_TABLE_OWNER_PID_ALL, 0);
        }
        if (ret != 0) return;

        uint num = *(uint*)_connBuf;
        var rows = (MIB_TCP6ROW_OWNER_PID*)((byte*)_connBuf + 4);
        for (uint i = 0; i < num; i++)
        {
            var r = rows[i];
            int lPort = Ntohs(r.LocalPort);
            int rPort = r.State == 2 ? 0 : Ntohs(r.RemotePort);
            var localSpan = new ReadOnlySpan<byte>(r.LocalAddr, 16);
            string localAddr = FormatIpv6OrMappedSpan(localSpan);
            string state = TcpStateName(r.State);
            string domain;
            string remoteAddr;
            if (r.State == 2)
            {
                domain = "LISTEN";
                remoteAddr = "*";
            }
            else
            {
                var remoteSpan = new ReadOnlySpan<byte>(r.RemoteAddr, 16);
                domain = ClassifyIpv6Span(remoteSpan);
                remoteAddr = FormatIpv6OrMappedSpan(remoteSpan);
            }
            double downBps = 0, upBps = 0;
            if (tcpRates != null && tcpRates.TryGetValue(new TcpConnRateKey(r.OwningPid, lPort, rPort), out var rate))
            {
                downBps = rate.DownBytesSec;
                upBps = rate.UpBytesSec;
            }

            tcpCount++;
            CountDomain(domain, ref loopCount, ref lanCount, ref wanCount);
            list.Add(new NetworkConnectionEntry(
                r.OwningPid,
                names.TryGetValue(r.OwningPid, out var pn) ? pn : $"PID {r.OwningPid}",
                "TCP6", state, localAddr, lPort, remoteAddr, rPort, domain,
                downBps, upBps));
        }
    }

    private void ReadUdp4(
        List<NetworkConnectionEntry> list,
        IReadOnlyDictionary<uint, string> names,
        IReadOnlyDictionary<UdpConnRateKey, (double DownBytesSec, double UpBytesSec)>? udpRates,
        ref int udpCount, ref int loopCount, ref int lanCount, ref int wanCount)
    {
        uint size = _connBufSize;
        uint ret = IpHelperApi.GetExtendedUdpTable(_connBuf, ref size, false, NativeConstants.AF_INET, NativeConstants.UDP_TABLE_OWNER_PID, 0);
        if (ret == NativeConstants.ERROR_INSUFFICIENT_BUFFER && EnsureConnBuffer(size))
        {
            size = _connBufSize;
            ret = IpHelperApi.GetExtendedUdpTable(_connBuf, ref size, false, NativeConstants.AF_INET, NativeConstants.UDP_TABLE_OWNER_PID, 0);
        }
        if (ret != 0) return;

        uint num = *(uint*)_connBuf;
        var rows = (MIB_UDPROW_OWNER_PID*)((byte*)_connBuf + 4);
        for (uint i = 0; i < num; i++)
        {
            var r = rows[i];
            int lPort = Ntohs(r.LocalPort);
            string domain = ((byte)(r.LocalAddr & 0xFF) == 127) ? "LOOPBACK" : "LISTEN";
            double downBps = 0, upBps = 0;
            if (udpRates != null && udpRates.TryGetValue(new UdpConnRateKey(r.OwningPid, lPort), out var rate))
            {
                downBps = rate.DownBytesSec;
                upBps = rate.UpBytesSec;
            }

            udpCount++;
            CountDomain(domain, ref loopCount, ref lanCount, ref wanCount);
            list.Add(new NetworkConnectionEntry(
                r.OwningPid,
                names.TryGetValue(r.OwningPid, out var pn) ? pn : $"PID {r.OwningPid}",
                "UDP", "OPEN", FormatIpv4(r.LocalAddr), lPort, "*", 0, domain,
                downBps, upBps));
        }
    }

    private void ReadUdp6(
        List<NetworkConnectionEntry> list,
        IReadOnlyDictionary<uint, string> names,
        IReadOnlyDictionary<UdpConnRateKey, (double DownBytesSec, double UpBytesSec)>? udpRates,
        ref int udpCount, ref int loopCount, ref int lanCount, ref int wanCount)
    {
        uint size = _connBufSize;
        uint ret = IpHelperApi.GetExtendedUdpTable(_connBuf, ref size, false, NativeConstants.AF_INET6, NativeConstants.UDP_TABLE_OWNER_PID, 0);
        if (ret == NativeConstants.ERROR_INSUFFICIENT_BUFFER && EnsureConnBuffer(size))
        {
            size = _connBufSize;
            ret = IpHelperApi.GetExtendedUdpTable(_connBuf, ref size, false, NativeConstants.AF_INET6, NativeConstants.UDP_TABLE_OWNER_PID, 0);
        }
        if (ret != 0) return;

        uint num = *(uint*)_connBuf;
        var rows = (MIB_UDP6ROW_OWNER_PID*)((byte*)_connBuf + 4);
        for (uint i = 0; i < num; i++)
        {
            var r = rows[i];
            int lPort = Ntohs(r.LocalPort);
            var localSpan = new ReadOnlySpan<byte>(r.LocalAddr, 16);
            string domain = IsIpv6LoopbackOrMappedSpan(localSpan) ? "LOOPBACK" : "LISTEN";
            string localAddr = FormatIpv6OrMappedSpan(localSpan);
            double downBps = 0, upBps = 0;
            if (udpRates != null && udpRates.TryGetValue(new UdpConnRateKey(r.OwningPid, lPort), out var rate))
            {
                downBps = rate.DownBytesSec;
                upBps = rate.UpBytesSec;
            }

            udpCount++;
            CountDomain(domain, ref loopCount, ref lanCount, ref wanCount);
            list.Add(new NetworkConnectionEntry(
                r.OwningPid,
                names.TryGetValue(r.OwningPid, out var pn) ? pn : $"PID {r.OwningPid}",
                "UDP6", "OPEN", localAddr, lPort, "*", 0, domain,
                downBps, upBps));
        }
    }

    private static string FormatIpv4(uint rawAddr)
    {
        byte b0 = (byte)(rawAddr & 0xFF);
        byte b1 = (byte)((rawAddr >> 8) & 0xFF);
        byte b2 = (byte)((rawAddr >> 16) & 0xFF);
        byte b3 = (byte)((rawAddr >> 24) & 0xFF);
        if (b0 == 0 && b1 == 0 && b2 == 0 && b3 == 0) return "0.0.0.0";
        if (b0 == 127 && b1 == 0 && b2 == 0 && b3 == 1) return "127.0.0.1";
        Span<char> buf = stackalloc char[16];
        int pos = 0;
        b0.TryFormat(buf.Slice(pos), out int w); pos += w; buf[pos++] = '.';
        b1.TryFormat(buf.Slice(pos), out w); pos += w; buf[pos++] = '.';
        b2.TryFormat(buf.Slice(pos), out w); pos += w; buf[pos++] = '.';
        b3.TryFormat(buf.Slice(pos), out w); pos += w;
        return new string(buf.Slice(0, pos));
    }

    private static string ClassifyIpv4Raw(uint rawAddr)
    {
        if (rawAddr == 0) return "LISTEN";
        byte b0 = (byte)(rawAddr & 0xFF);
        if (b0 == 127) return "LOOPBACK";
        if (b0 == 10) return "LAN";
        byte b1 = (byte)((rawAddr >> 8) & 0xFF);
        if (b0 == 172 && b1 >= 16 && b1 <= 31) return "LAN";
        if (b0 == 192 && b1 == 168) return "LAN";
        if (b0 == 169 && b1 == 254) return "LAN";
        if (b0 == 100 && b1 >= 64 && b1 <= 127) return "LAN";
        return "WAN";
    }

    public static int Ntohs(uint rawPort)
    {
        ushort p = (ushort)(rawPort & 0xFFFF);
        return ((p & 0xFF) << 8) | ((p >> 8) & 0xFF);
    }

    public static IPAddress UnwrapIp(IPAddress ip)
    {
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
    }

    private static string FormatIpv6OrMappedSpan(ReadOnlySpan<byte> addr16)
    {
        if (addr16.Length < 16) return "::";
        bool z0To9 = true;
        for (int i = 0; i < 10; i++)
        {
            if (addr16[i] != 0)
            {
                z0To9 = false;
                break;
            }
        }
        if (z0To9)
        {
            if (addr16[10] == 0xFF && addr16[11] == 0xFF)
            {
                uint rawV4 = (uint)(addr16[12] | (addr16[13] << 8) | (addr16[14] << 16) | (addr16[15] << 24));
                return FormatIpv4(rawV4);
            }
            if (addr16[10] == 0 && addr16[11] == 0 && addr16[12] == 0 && addr16[13] == 0 && addr16[14] == 0)
            {
                if (addr16[15] == 0) return "::";
                if (addr16[15] == 1) return "::1";
            }
        }
        return new IPAddress(addr16).ToString();
    }

    internal static string ClassifyIpv6Span(ReadOnlySpan<byte> addr16)
    {
        if (addr16.Length < 16) return "WAN";
        bool z0To9 = true;
        for (int i = 0; i < 10; i++)
        {
            if (addr16[i] != 0)
            {
                z0To9 = false;
                break;
            }
        }
        if (z0To9)
        {
            if (addr16[10] == 0xFF && addr16[11] == 0xFF)
            {
                uint rawV4 = (uint)(addr16[12] | (addr16[13] << 8) | (addr16[14] << 16) | (addr16[15] << 24));
                return ClassifyIpv4Raw(rawV4);
            }
            if (addr16[10] == 0 && addr16[11] == 0 && addr16[12] == 0 && addr16[13] == 0 && addr16[14] == 0)
            {
                if (addr16[15] == 0) return "LISTEN";
                if (addr16[15] == 1) return "LOOPBACK";
            }
        }

        if (addr16[0] == 0xFE && (addr16[1] & 0xC0) == 0x80) return "LAN"; // fe80::/10 link-local
        if (addr16[0] == 0xFE && (addr16[1] & 0xC0) == 0xC0) return "LAN"; // fec0::/10 site-local
        if ((addr16[0] & 0xFE) == 0xFC) return "LAN"; // fc00::/7 ULA
        return "WAN";
    }

    private static bool IsIpv6LoopbackOrMappedSpan(ReadOnlySpan<byte> addr16)
    {
        if (addr16.Length < 16) return false;
        for (int i = 0; i < 10; i++)
        {
            if (addr16[i] != 0) return false;
        }
        if (addr16[10] == 0 && addr16[11] == 0 && addr16[12] == 0 && addr16[13] == 0 && addr16[14] == 0 && addr16[15] == 1)
            return true;
        return addr16[10] == 0xFF && addr16[11] == 0xFF && addr16[12] == 127;
    }

    public static string ClassifyIp(IPAddress rawIp)
    {
        Span<byte> bytes = stackalloc byte[16];
        if (rawIp.AddressFamily == AddressFamily.InterNetwork && rawIp.TryWriteBytes(bytes, out int w4) && w4 == 4)
        {
            uint rawV4 = (uint)(bytes[0] | (bytes[1] << 8) | (bytes[2] << 16) | (bytes[3] << 24));
            return ClassifyIpv4Raw(rawV4);
        }

        if (rawIp.AddressFamily == AddressFamily.InterNetworkV6 && rawIp.TryWriteBytes(bytes, out int w6) && w6 == 16)
        {
            return ClassifyIpv6Span(bytes);
        }

        return "WAN";
    }

    private static void CountDomain(string domain, ref int loopCount, ref int lanCount, ref int wanCount)
    {
        if (domain == "LOOPBACK") loopCount++;
        else if (domain == "LAN") lanCount++;
        else if (domain == "WAN") wanCount++;
    }

    private static string TcpStateName(uint s) => s switch
    {
        1 => "CLOSED",
        2 => "LISTEN",
        3 => "SYN_SENT",
        4 => "SYN_RCVD",
        5 => "ESTAB",
        6 => "FIN_WAIT1",
        7 => "FIN_WAIT2",
        8 => "CLOSE_WAIT",
        9 => "CLOSING",
        10 => "LAST_ACK",
        11 => "TIME_WAIT",
        12 => "DELETE_TCB",
        _ => $"STATE_{s}"
    };

    private static string ReadFixedString(char* ptr, int maxLen)
    {
        int len = 0;
        while (len < maxLen && ptr[len] != '\0') len++;
        return len == 0 ? string.Empty : new string(ptr, 0, len);
    }

    public void Dispose()
    {
        lock (_connBufLock)
        {
            if (_disposed) return;
            _disposed = true;
            if (_connBuf != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_connBuf);
                _connBuf = IntPtr.Zero;
                _connBufSize = 0;
            }
        }
    }
}
