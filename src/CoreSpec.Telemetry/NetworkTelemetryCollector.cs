using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

public sealed record ProcessNetAggregate(
    int ActiveConnections,
    string PrimaryDomain,
    string PortsSummary)
{
    internal long OwnerCreateTime { get; init; }
}

/// <summary>Identity from a completed process sample, not a lookup against a later live PID.</summary>
public readonly record struct CapturedProcessIdentity(
    string Name,
    [property: System.Text.Json.Serialization.JsonConverter(typeof(Int64StringJsonConverter))] long CreateTime)
{
    public static Dictionary<uint, CapturedProcessIdentity> IndexOwners(IReadOnlyList<ProcessEntry> processes)
    {
        var owners = new Dictionary<uint, CapturedProcessIdentity>(processes.Count);
        for (int i = 0; i < processes.Count; i++)
        {
            var p = processes[i];
            if (p.Pid == 0) continue;
            var identity = new CapturedProcessIdentity(p.Name, Math.Max(0L, p.CreateTime));
            // Conflicting instances in a composite snapshot must not select a winner by order.
            if (!owners.TryAdd(p.Pid, identity) && owners[p.Pid].CreateTime != identity.CreateTime)
                owners[p.Pid] = new CapturedProcessIdentity($"PID {p.Pid}", 0);
        }
        return owners;
    }
}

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

    internal sealed class AdapterCounters
    {
        private readonly record struct Sample(long Sequence, ulong BaseIn, ulong BaseOut, ulong In, ulong Out);
        private readonly Dictionary<ulong, Sample> _samples = new();
        private long _sequence;
        private long _lastSuccessfulTable = -1;

        // Skip a sequence on resume. Failed reads and adapters missing for
        // one scan also break adjacency, but never reset launch totals.
        internal void BeginScan(bool resetRates) => _sequence += resetRates ? 2 : 1;

        // A successful, empty table is distinct from a failed query. Offline
        // traffic can be a real zero even though no NIC could feed the baseline.
        internal bool CompleteTable()
        {
            bool adjacent = _lastSuccessfulTable == _sequence - 1;
            _lastSuccessfulTable = _sequence;
            return adjacent;
        }

        internal (bool Valid, double Down, double Up, double TotalDown, double TotalUp) Read(
            ulong luid, ulong incoming, ulong outgoing, double elapsedSec)
        {
            if (!_samples.TryGetValue(luid, out var prev))
                prev = new Sample(_sequence, incoming, outgoing, incoming, outgoing);
            _samples[luid] = new Sample(_sequence, prev.BaseIn, prev.BaseOut, incoming, outgoing);
            bool valid = prev.Sequence == _sequence - 1 && incoming >= prev.In && outgoing >= prev.Out;
            double scale = 8.0 / (Math.Max(0.1, elapsedSec) * 1_000_000.0);
            return (valid,
                valid ? (incoming - prev.In) * scale : 0,
                valid ? (outgoing - prev.Out) * scale : 0,
                incoming >= prev.BaseIn ? (incoming - prev.BaseIn) / 1048576.0 : 0,
                outgoing >= prev.BaseOut ? (outgoing - prev.BaseOut) / 1048576.0 : 0);
        }
    }

    internal struct RateSum
    {
        private bool _seen, _incomplete;
        private double _down, _up;

        internal void Add(bool valid, double down, double up)
        {
            _seen = true;
            _incomplete |= !valid;
            _down += down;
            _up += up;
        }

        internal readonly (double? Down, double? Up, bool Measured) Read(bool adjacent) =>
            adjacent && !_incomplete
                ? (_down, _up, _seen)
                : (null, null, false);
    }

    private readonly AdapterCounters _adapterCounters = new();
    private readonly Dictionary<ulong, AdapterStaticMeta> _adapterMetaCache = new();
    private readonly record struct FastAdapterRow(
        ulong Luid, uint Type, uint OperStatus, ulong InOctets, ulong OutOctets, ulong ReceiveLinkSpeed, AdapterStaticMeta Meta);
    private readonly List<ulong> _trackedAdapterLuids = new();
    private readonly List<FastAdapterRow> _fastRowScratch = new();
    private long _nextFullAdapterTableTickMs;
    private const long FullAdapterTableRefreshMs = 15_000;
    private readonly object _adapterLock = new();
    private readonly object _connBufLock = new();

    internal void InvalidateAdapterTopology()
    {
        lock (_adapterLock) _nextFullAdapterTableTickMs = 0;
    }

    internal int TrackedAdapterCountForTest
    {
        get { lock (_adapterLock) return _trackedAdapterLuids.Count; }
    }

    internal bool UsedFastAdapterPathForTest { get; private set; }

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

    internal sealed record ConnectionSnapshot(
        IReadOnlyList<NetworkConnectionEntry> Rows,
        IReadOnlyDictionary<uint, (ProcessNetAggregate Aggregate, IReadOnlyList<NetworkConnectionEntry> Rows)> ByPid,
        int Tcp, int Udp, int Loopback, int Lan, int Wan)
    {
        internal static readonly ConnectionSnapshot Empty = new(Array.Empty<NetworkConnectionEntry>(),
            new Dictionary<uint, (ProcessNetAggregate, IReadOnlyList<NetworkConnectionEntry>)>(), 0, 0, 0, 0, 0);

        internal ProcessNetAggregate? GetAggregate(uint pid, long created) =>
            pid != 0 && created > 0 && ByPid.TryGetValue(pid, out var owner) &&
            owner.Aggregate.OwnerCreateTime == created ? owner.Aggregate : null;

        internal IReadOnlyList<NetworkConnectionEntry> GetRows(uint pid, long created) =>
            pid != 0 && created > 0 && ByPid.TryGetValue(pid, out var owner) &&
            owner.Aggregate.OwnerCreateTime == created ? owner.Rows : Array.Empty<NetworkConnectionEntry>();
    }

    private volatile ConnectionSnapshot _connections = ConnectionSnapshot.Empty;
    private long _connectionGeneration;
    private readonly object _publicationLock = new();
    internal ConnectionSnapshot Connections => _connections;

    // Reserve before queueing work, not when a delayed worker happens to start.
    internal long BeginRefresh()
    {
        // Pause can retire a ticket from the STA without waiting for the
        // native table lock. Only ticket changes and pointer swaps serialize.
        lock (_publicationLock) return Interlocked.Increment(ref _connectionGeneration);
    }
    internal bool IsCurrentRefresh(long generation) =>
        !_disposed && Volatile.Read(ref _connectionGeneration) == generation;

    public void TrimConnectionBuffer()
    {
        lock (_connBufLock) ResetConnectionsLocked();
    }

    private void ResetConnectionsLocked()
    {
        lock (_publicationLock)
        {
            Interlocked.Increment(ref _connectionGeneration);
            _connections = ConnectionSnapshot.Empty;
        }
        if (_connBuf == IntPtr.Zero) return;
        Marshal.FreeHGlobal(_connBuf);
        _connBuf = IntPtr.Zero;
        _connBufSize = 0;
    }

    public NetworkTelemetry CollectAdapters(double elapsedSec) => CollectAdapters(elapsedSec, true, false, out _);

    private NetworkTelemetry CollectAdaptersLocked(double elapsedSec, bool includeConnections, out bool hasPhysicalRate) =>
        CollectAdaptersLocked(elapsedSec, includeConnections, resetRates: false, out hasPhysicalRate);

    internal NetworkTelemetry CollectAdapters(double elapsedSec, bool includeConnections, bool resetRates, out bool hasPhysicalRate)
    {
        lock (_adapterLock)
        {
            _adapterCounters.BeginScan(resetRates);
            return CollectAdaptersLocked(elapsedSec, includeConnections, resetRates, out hasPhysicalRate);
        }
    }

    private NetworkTelemetry CollectAdaptersLocked(double elapsedSec, bool includeConnections, bool resetRates, out bool hasPhysicalRate)
    {
        var adapters = new List<NetworkAdapterTelemetry>();
        var physical = new RateSum();
        var loopback = new RateSum();
        bool adjacent = false;
        long nowTick = Environment.TickCount64;
        UsedFastAdapterPathForTest = false;

        bool fastOk = false;
        if (!resetRates && _trackedAdapterLuids.Count > 0 && nowTick < _nextFullAdapterTableTickMs)
        {
            _fastRowScratch.Clear();
            fastOk = true;
            for (int i = 0; i < _trackedAdapterLuids.Count; i++)
            {
                ulong luid = _trackedAdapterLuids[i];
                if (!_adapterMetaCache.TryGetValue(luid, out var cachedMeta))
                {
                    fastOk = false;
                    break;
                }
                MIB_IF_ROW2 row = default;
                row.InterfaceLuid = luid;
                if (IpHelperApi.GetIfEntry2(ref row) != 0)
                {
                    fastOk = false;
                    break;
                }
                _fastRowScratch.Add(new FastAdapterRow(
                    luid, row.Type, row.OperStatus, row.InOctets, row.OutOctets, row.ReceiveLinkSpeed, cachedMeta));
            }
        }

        if (fastOk)
        {
            UsedFastAdapterPathForTest = true;
            for (int i = 0; i < _fastRowScratch.Count; i++)
            {
                var r = _fastRowScratch[i];
                bool isLoopback = r.Type == NativeConstants.IF_TYPE_SOFTWARE_LOOPBACK;
                bool isUp = r.OperStatus == NativeConstants.IF_OPER_STATUS_UP;

                var (hasPrevious, downMbps, upMbps, totalDownMb, totalUpMb) =
                    _adapterCounters.Read(r.Luid, r.InOctets, r.OutOctets, elapsedSec);

                if (!isUp && downMbps < 0.001 && upMbps < 0.001 && !isLoopback)
                    continue;

                if (isLoopback)
                    loopback.Add(hasPrevious, downMbps, upMbps);
                else if (ShouldCountAsPhysicalAdapter(isLoopback, isUp, r.Meta.IsVirtual, r.Meta.IsIgnoredFilter))
                    physical.Add(hasPrevious, downMbps, upMbps);

                double linkMbps = r.ReceiveLinkSpeed > 0 && r.ReceiveLinkSpeed < ulong.MaxValue / 2
                    ? Math.Round(r.ReceiveLinkSpeed / 1_000_000.0, 0)
                    : 0;

                adapters.Add(new NetworkAdapterTelemetry(
                    Name: r.Meta.Name,
                    Description: r.Meta.Description,
                    IsLoopback: isLoopback,
                    IsUp: isUp,
                    LinkSpeedMbps: linkMbps,
                    DownMbps: hasPrevious ? downMbps : null,
                    UpMbps: hasPrevious ? upMbps : null,
                    TotalDownMb: Math.Round(totalDownMb, 2),
                    TotalUpMb: Math.Round(totalUpMb, 2),
                    IsVirtual: r.Meta.IsVirtual));
            }
            adjacent = _adapterCounters.CompleteTable();
        }
        else if (IpHelperApi.GetIfTable2(out IntPtr tablePtr) == 0 && tablePtr != IntPtr.Zero)
        {
            try
            {
                _trackedAdapterLuids.Clear();
                uint count = *(uint*)tablePtr;
                // MIB_IF_TABLE2: NumEntries (4 bytes) + 4 bytes alignment padding before MIB_IF_ROW2[0] (starts with ulong InterfaceLuid)
                byte* rowBase = (byte*)tablePtr + 8;
                int rowStride = sizeof(MIB_IF_ROW2);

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

                    var (hasPrevious, downMbps, upMbps, totalDownMb, totalUpMb) =
                        _adapterCounters.Read(luid, row->InOctets, row->OutOctets, elapsedSec);

                    if (isLoopback || isUp || !meta.IsVirtual || downMbps >= 0.001 || upMbps >= 0.001)
                    {
                        _trackedAdapterLuids.Add(luid);
                    }

                    if (!isUp && downMbps < 0.001 && upMbps < 0.001 && !isLoopback)
                        continue;

                    if (isLoopback)
                        loopback.Add(hasPrevious, downMbps, upMbps);
                    else if (ShouldCountAsPhysicalAdapter(isLoopback, isUp, meta.IsVirtual, meta.IsIgnoredFilter))
                        physical.Add(hasPrevious, downMbps, upMbps);

                    double linkMbps = row->ReceiveLinkSpeed > 0 && row->ReceiveLinkSpeed < ulong.MaxValue / 2
                        ? Math.Round(row->ReceiveLinkSpeed / 1_000_000.0, 0)
                        : 0;

                    adapters.Add(new NetworkAdapterTelemetry(
                        Name: meta.Name,
                        Description: meta.Description,
                        IsLoopback: isLoopback,
                        IsUp: isUp,
                        LinkSpeedMbps: linkMbps,
                        DownMbps: hasPrevious ? downMbps : null,
                        UpMbps: hasPrevious ? upMbps : null,
                        TotalDownMb: Math.Round(totalDownMb, 2),
                        TotalUpMb: Math.Round(totalUpMb, 2),
                        IsVirtual: meta.IsVirtual));
                }
                adjacent = _adapterCounters.CompleteTable();
                _nextFullAdapterTableTickMs = nowTick + FullAdapterTableRefreshMs;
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
            int cmp = Nullable.Compare(b.DownMbps + b.UpMbps, a.DownMbps + a.UpMbps);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Name, b.Name);
        });

        var snapshot = includeConnections ? _connections : ConnectionSnapshot.Empty;
        var phys = physical.Read(adjacent);
        var loop = loopback.Read(adjacent);
        hasPhysicalRate = phys.Measured;
        return new NetworkTelemetry(
            PhysicalDownMbps: phys.Down,
            PhysicalUpMbps: phys.Up,
            LoopbackDownMbps: loop.Down,
            LoopbackUpMbps: loop.Up,
            ActiveTcpCount: snapshot.Tcp,
            ActiveUdpCount: snapshot.Udp,
            LoopbackConnCount: snapshot.Loopback,
            LanConnCount: snapshot.Lan,
            WanConnCount: snapshot.Wan,
            Adapters: adapters,
            Connections: snapshot.Rows);
    }

    public void RefreshConnections(
        IReadOnlyDictionary<uint, string> pidNames,
        IReadOnlyDictionary<TcpConnRateKey, (double DownBytesSec, double UpBytesSec)>? tcpRates = null,
        IReadOnlyDictionary<UdpConnRateKey, (double DownBytesSec, double UpBytesSec)>? udpRates = null)
    {
        if (_disposed) return;
        // Legacy name-only callers can still read the endpoints, but not infer an instance.
        RefreshConnections(BeginRefresh(), pidNames.ToDictionary(p => p.Key, p => new CapturedProcessIdentity(p.Value, 0)), tcpRates, udpRates);
    }

    internal bool RefreshConnections(long generation,
        IReadOnlyDictionary<uint, CapturedProcessIdentity> owners,
        IReadOnlyDictionary<TcpConnRateKey, (double DownBytesSec, double UpBytesSec)>? tcpRates,
        IReadOnlyDictionary<UdpConnRateKey, (double DownBytesSec, double UpBytesSec)>? udpRates)
    {
        if (!IsCurrentRefresh(generation)) return false;
        var list = new List<NetworkConnectionEntry>(512);
        int tcpCount = 0, udpCount = 0, loopCount = 0, lanCount = 0, wanCount = 0;

        lock (_connBufLock)
        {
            if (!IsCurrentRefresh(generation)) return false;
            if (!EnsureConnBuffer(256 * 1024)) return false;
            bool read = ReadTcp4(list, owners, tcpRates, ref tcpCount, ref loopCount, ref lanCount, ref wanCount);
            read |= ReadTcp6(list, owners, tcpRates, ref tcpCount, ref loopCount, ref lanCount, ref wanCount);
            read |= ReadUdp4(list, owners, udpRates, ref udpCount, ref loopCount, ref lanCount, ref wanCount);
            read |= ReadUdp6(list, owners, udpRates, ref udpCount, ref loopCount, ref lanCount, ref wanCount);
            // A confirmed empty table differs from every provider failing.
            // Keep partial coverage when a protocol family is unavailable.
            if (!read) return false;
        }

        return PublishConnections(list, tcpCount, udpCount, loopCount, lanCount, wanCount, generation);
    }

    internal static NetworkConnectionEntry DescribeConnection(
        IReadOnlyDictionary<uint, CapturedProcessIdentity> owners, uint pid, string protocol, string state,
        string localAddress, int localPort, string remoteAddress, int remotePort, string domain,
        double downBytesSec, double upBytesSec)
    {
        owners.TryGetValue(pid, out var owner);
        return new NetworkConnectionEntry(pid, owner.Name ?? $"PID {pid}", protocol, state, localAddress,
            localPort, remoteAddress, remotePort, domain, downBytesSec, upBytesSec, owner.CreateTime);
    }

    // Input is one finished table sample. The caller must not mutate it after publication.
    internal bool PublishConnections(List<NetworkConnectionEntry> list,
        int tcpCount, int udpCount, int loopCount, int lanCount, int wanCount, long? generation = null)
    {
        long ticket = generation ?? BeginRefresh();
        if (!IsCurrentRefresh(ticket)) return false;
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

        var index = new Dictionary<uint, (ProcessNetAggregate, IReadOnlyList<NetworkConnectionEntry>)>(byPid.Count);
        var portSet = new HashSet<int>();
        var portList = new List<int>(16);
        var sb = new StringBuilder(64);
        foreach (var kv in byPid)
        {
            int wan = 0, lan = 0, loop = 0;
            long ownerCreateTime = kv.Value[0].CreateTime;
            portSet.Clear();
            foreach (var c in kv.Value)
            {
                if (c.CreateTime != ownerCreateTime) ownerCreateTime = 0;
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
            // Never bind a mixed or unverified group to a single instance.
            var aggregate = new ProcessNetAggregate(kv.Value.Count, domain, portsSummary)
            {
                OwnerCreateTime = ownerCreateTime
            };
            index.Add(kv.Key, (aggregate, kv.Value.AsReadOnly()));
        }

        return CommitConnections(ticket, new ConnectionSnapshot(list.AsReadOnly(), index, tcpCount, udpCount, loopCount, lanCount, wanCount));
    }

    internal bool CommitConnections(long ticket, ConnectionSnapshot snapshot)
    {
        // Check and publish atomically with respect to pause, trim and disposal.
        lock (_publicationLock)
        {
            if (!IsCurrentRefresh(ticket)) return false;
            _connections = snapshot;
            return true;
        }
    }

    public ProcessNetAggregate? GetProcessAggregate(uint pid) =>
        _connections.ByPid.TryGetValue(pid, out var owner) ? owner.Aggregate : null;

    public IReadOnlyList<NetworkConnectionEntry> GetProcessConnections(uint pid) =>
        _connections.ByPid.TryGetValue(pid, out var owner) ? owner.Rows : Array.Empty<NetworkConnectionEntry>();

    internal ProcessNetAggregate? GetProcessAggregate(uint pid, long createTime) =>
        _connections.GetAggregate(pid, createTime);

    internal IReadOnlyList<NetworkConnectionEntry> GetProcessConnections(uint pid, long createTime) =>
        _connections.GetRows(pid, createTime);

    public IReadOnlyList<NetworkConnectionEntry> CurrentConnections => _connections.Rows;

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

    private bool ReadTcp4(
        List<NetworkConnectionEntry> list,
        IReadOnlyDictionary<uint, CapturedProcessIdentity> owners,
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
        if (ret != 0) return false;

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
            list.Add(DescribeConnection(owners, r.OwningPid,
                "TCP", state, FormatIpv4(r.LocalAddr), lPort, r.State == 2 ? "*" : FormatIpv4(r.RemoteAddr), rPort, domain,
                downBps, upBps));
        }
        return true;
    }

    private bool ReadTcp6(
        List<NetworkConnectionEntry> list,
        IReadOnlyDictionary<uint, CapturedProcessIdentity> owners,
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
        if (ret != 0) return false;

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
            list.Add(DescribeConnection(owners, r.OwningPid,
                "TCP6", state, localAddr, lPort, remoteAddr, rPort, domain,
                downBps, upBps));
        }
        return true;
    }

    private bool ReadUdp4(
        List<NetworkConnectionEntry> list,
        IReadOnlyDictionary<uint, CapturedProcessIdentity> owners,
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
        if (ret != 0) return false;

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
            list.Add(DescribeConnection(owners, r.OwningPid,
                "UDP", "OPEN", FormatIpv4(r.LocalAddr), lPort, "*", 0, domain,
                downBps, upBps));
        }
        return true;
    }

    private bool ReadUdp6(
        List<NetworkConnectionEntry> list,
        IReadOnlyDictionary<uint, CapturedProcessIdentity> owners,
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
        if (ret != 0) return false;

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
            list.Add(DescribeConnection(owners, r.OwningPid,
                "UDP6", "OPEN", localAddr, lPort, "*", 0, domain,
                downBps, upBps));
        }
        return true;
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
            ResetConnectionsLocked();
        }
    }
}
