using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

public sealed record PdhSampleResult(
    double? CpuUtilityPct,
    IReadOnlyDictionary<int, double> CorePerfPct,
    double? StandbyBytes,
    double? FreeBytes,
    double? ModifiedBytes,
    IReadOnlyList<PdhLogicalDiskSample> Disks);

public sealed record PdhLogicalDiskSample(
    string DriveName,
    double? ReadBytesSec,
    double? WriteBytesSec,
    double? ReadIops,
    double? WriteIops,
    double? AvgSecPerTransfer,
    double? QueueLength,
    double? DiskTimePct);

public sealed record PdhPhysicalDiskSample(
    int DiskIndex,
    string InstanceName,
    IReadOnlyList<string> DriveLetters,
    double? ReadBytesSec,
    double? WriteBytesSec,
    double? ReadIops,
    double? WriteIops,
    double? AvgSecPerTransfer,
    double? QueueLength,
    double? DiskTimePct);

public sealed record PdhDiskBatch(
    IReadOnlyList<PdhLogicalDiskSample> Logical,
    IReadOnlyList<PdhPhysicalDiskSample> Physical)
{
    public static readonly PdhDiskBatch Empty = new(
        Array.Empty<PdhLogicalDiskSample>(),
        Array.Empty<PdhPhysicalDiskSample>());
}

/// <summary>
/// English-invariant PDH collector (PdhAddEnglishCounterW) with reused unmanaged array buffers.
/// GPU PDH sampling is owned exclusively by GpuTelemetrySampler on an isolated async loop.
/// </summary>
public sealed unsafe class PdhTelemetryCollector : IDisposable
{
    private readonly object _fastLock = new();
    private IntPtr _query;
    private IntPtr _hCpuUtility;
    private IntPtr _hCpuPerfArray;
    private IntPtr _hStandbyCore;
    private IntPtr _hStandbyNormal;
    private IntPtr _hStandbyReserve;
    private IntPtr _hFreeZero;
    private IntPtr _hModified;
    private IntPtr _hDiskReadBytes;
    private IntPtr _hDiskWriteBytes;
    private IntPtr _hDiskReads;
    private IntPtr _hDiskWrites;
    private IntPtr _hDiskLatency;
    private IntPtr _hDiskQueue;
    private IntPtr _hDiskTime;
    private IntPtr _hPhysDiskReadBytes;
    private IntPtr _hPhysDiskWriteBytes;
    private IntPtr _hPhysDiskReads;
    private IntPtr _hPhysDiskWrites;
    private IntPtr _hPhysDiskLatency;
    private IntPtr _hPhysDiskQueue;
    private IntPtr _hPhysDiskTime;

    private static readonly Regex PhysicalDiskInstanceRegex = new(
        @"^(\d+)\s+([A-Za-z]:(?:\s+[A-Za-z]:)*)$",
        RegexOptions.Compiled);

    private readonly record struct ParsedPhysicalDiskInstance(bool Valid, int DiskIndex, string InstanceName, IReadOnlyList<string> DriveLetters);
    private const int MaxPhysicalDiskParseCacheEntries = 64;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ParsedPhysicalDiskInstance> PhysicalDiskParseCache = new(StringComparer.Ordinal);

    private IntPtr _arrayBuf;
    private uint _arrayBufSize;
    private int _lastCorePerfCount;

    // Decoupled LogicalDisk + PhysicalDisk PDH query (Windows Perfdisk.dll rescans geometry ~every 6s taking ~45ms;
    // running it asynchronously prevents 42ms P95 latency spikes on the main sample loop)
    private readonly object _diskLock = new();
    private readonly Dictionary<string, MutableDisk> _diskScratchMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, MutablePhysicalDisk> _physDiskScratchMap = new();
    private readonly List<MutableDisk> _diskSortScratch = new();
    private readonly List<MutablePhysicalDisk> _physDiskSortScratch = new();
    private IntPtr _diskQuery;
    private IntPtr _diskArrayBuf;
    private uint _diskArrayBufSize;
    private volatile PdhDiskBatch _cachedDiskBatch = PdhDiskBatch.Empty;
    internal IReadOnlyList<PdhLogicalDiskSample> CachedDisks => _cachedDiskBatch.Logical;
    internal PdhDiskBatch CachedDiskBatch => _cachedDiskBatch;

    private RateBaseline _fastBaseline;
    private RateBaseline _diskBaseline;
    private volatile bool _disposed;

    public PdhTelemetryCollector() : this(true) { }

    internal PdhTelemetryCollector(bool readCorePerformance)
    {
        if (PdhApi.PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0)
        {
            _query = IntPtr.Zero;
            return;
        }

        _arrayBufSize = 128 * 1024;
        _arrayBuf = Marshal.AllocHGlobal((int)_arrayBufSize);

        // Strictly use PdhAddEnglishCounterW so counters work on zh-CN / any OS locale
        TryAddCounter(_query, @"\Processor Information(_Total)\% Processor Utility", out _hCpuUtility);
        if (readCorePerformance)
            TryAddCounter(_query, @"\Processor Information(*)\% Processor Performance", out _hCpuPerfArray);

        TryAddCounter(_query, @"\Memory\Standby Cache Core Bytes", out _hStandbyCore);
        TryAddCounter(_query, @"\Memory\Standby Cache Normal Priority Bytes", out _hStandbyNormal);
        TryAddCounter(_query, @"\Memory\Standby Cache Reserve Bytes", out _hStandbyReserve);
        TryAddCounter(_query, @"\Memory\Free & Zero Page List Bytes", out _hFreeZero);
        TryAddCounter(_query, @"\Memory\Modified Page List Bytes", out _hModified);

        if (PdhApi.PdhOpenQueryW(null, IntPtr.Zero, out _diskQuery) == 0)
        {
            _diskArrayBufSize = 64 * 1024;
            _diskArrayBuf = Marshal.AllocHGlobal((int)_diskArrayBufSize);
            TryAddCounter(_diskQuery, @"\LogicalDisk(*)\Disk Read Bytes/sec", out _hDiskReadBytes);
            TryAddCounter(_diskQuery, @"\LogicalDisk(*)\Disk Write Bytes/sec", out _hDiskWriteBytes);
            TryAddCounter(_diskQuery, @"\LogicalDisk(*)\Disk Reads/sec", out _hDiskReads);
            TryAddCounter(_diskQuery, @"\LogicalDisk(*)\Disk Writes/sec", out _hDiskWrites);
            TryAddCounter(_diskQuery, @"\LogicalDisk(*)\Avg. Disk sec/Transfer", out _hDiskLatency);
            TryAddCounter(_diskQuery, @"\LogicalDisk(*)\Avg. Disk Queue Length", out _hDiskQueue);
            TryAddCounter(_diskQuery, @"\LogicalDisk(*)\% Disk Time", out _hDiskTime);
            TryAddCounter(_diskQuery, @"\PhysicalDisk(*)\Disk Read Bytes/sec", out _hPhysDiskReadBytes);
            TryAddCounter(_diskQuery, @"\PhysicalDisk(*)\Disk Write Bytes/sec", out _hPhysDiskWriteBytes);
            TryAddCounter(_diskQuery, @"\PhysicalDisk(*)\Disk Reads/sec", out _hPhysDiskReads);
            TryAddCounter(_diskQuery, @"\PhysicalDisk(*)\Disk Writes/sec", out _hPhysDiskWrites);
            TryAddCounter(_diskQuery, @"\PhysicalDisk(*)\Avg. Disk sec/Transfer", out _hPhysDiskLatency);
            TryAddCounter(_diskQuery, @"\PhysicalDisk(*)\Avg. Disk Queue Length", out _hPhysDiskQueue);
            TryAddCounter(_diskQuery, @"\PhysicalDisk(*)\% Disk Time", out _hPhysDiskTime);
        }
        else
        {
            _diskQuery = IntPtr.Zero;
        }

        // Mandatory 2-pass warmup for rate/utility counters (both fast and disk queries)
        PrimeFast();
        PrimeDisk();
        Thread.Sleep(50);
        _fastBaseline.Accept(PdhApi.PdhCollectQueryData(_query) == 0);
        RefreshDiskSamples();
    }

    internal struct RateBaseline
    {
        private bool _primed;

        internal bool Accept(bool success)
        {
            bool usable = success && _primed;
            _primed |= success;
            return usable;
        }
    }

    // Called only by the corresponding background worker, never by the UI.
    // A failed primer must still discard the first later successful reading.
    internal void PrimeFast()
    {
        lock (_fastLock)
        {
            _fastBaseline = default;
            if (!_disposed && _query != IntPtr.Zero)
                _fastBaseline.Accept(PdhApi.PdhCollectQueryData(_query) == 0);
        }
    }

    internal void PrimeDisk()
    {
        lock (_diskLock)
        {
            _cachedDiskBatch = PdhDiskBatch.Empty;
            _diskBaseline = default;
            if (!_disposed && _diskQuery != IntPtr.Zero)
                _diskBaseline.Accept(PdhApi.PdhCollectQueryData(_diskQuery) == 0);
        }
    }

    public PdhSampleResult Collect()
    {
        RefreshDiskBatch();
        return CollectFast();
    }

    public PdhSampleResult CollectFast()
    {
        var corePerf = new Dictionary<int, double>(Volatile.Read(ref _lastCorePerfCount));

        lock (_fastLock)
        {
            if (_disposed || _query == IntPtr.Zero || _arrayBuf == IntPtr.Zero)
            {
                return new PdhSampleResult(null, corePerf, null, null, null, _cachedDiskBatch.Logical);
            }

            if (!_fastBaseline.Accept(PdhApi.PdhCollectQueryData(_query) == 0))
            {
                return new PdhSampleResult(null, corePerf, null, null, null, _cachedDiskBatch.Logical);
            }

            double? cpuUtil = ReadScalar(_hCpuUtility, NativeConstants.PDH_FMT_DOUBLE | NativeConstants.PDH_FMT_NOCAP100);
            if (cpuUtil is < 0) cpuUtil = null;

            bool unambiguous = true;
            ReadArray(_hCpuPerfArray, NativeConstants.PDH_FMT_DOUBLE | NativeConstants.PDH_FMT_NOCAP100,
                ref _arrayBuf, ref _arrayBufSize, (name, val) =>
                {
                    if (unambiguous) unambiguous = AddCorePerformance(corePerf, name, val);
                });
            if (!unambiguous) corePerf.Clear();
            else if (corePerf.Count > 0) Volatile.Write(ref _lastCorePerfCount, corePerf.Count);

            double? sCore = ReadScalar(_hStandbyCore, NativeConstants.PDH_FMT_DOUBLE);
            double? sNorm = ReadScalar(_hStandbyNormal, NativeConstants.PDH_FMT_DOUBLE);
            double? sResv = ReadScalar(_hStandbyReserve, NativeConstants.PDH_FMT_DOUBLE);
            double? standby = sCore >= 0 && sNorm >= 0 && sResv >= 0
                ? sCore + sNorm + sResv
                : null;
            double? freeBytes = ReadScalar(_hFreeZero, NativeConstants.PDH_FMT_DOUBLE);
            double? modBytes = ReadScalar(_hModified, NativeConstants.PDH_FMT_DOUBLE);

            return new PdhSampleResult(cpuUtil, corePerf, standby, freeBytes, modBytes, _cachedDiskBatch.Logical);
        }
    }

    public IReadOnlyList<PdhLogicalDiskSample> RefreshDiskSamples() => RefreshDiskBatch().Logical;

    public PdhDiskBatch RefreshDiskBatch()
    {
        lock (_diskLock)
        {
            if (_disposed || _diskQuery == IntPtr.Zero || _diskArrayBuf == IntPtr.Zero)
                return _cachedDiskBatch = PdhDiskBatch.Empty;

            if (!_diskBaseline.Accept(PdhApi.PdhCollectQueryData(_diskQuery) == 0))
                return _cachedDiskBatch = PdhDiskBatch.Empty;

            var diskMap = _diskScratchMap;
            diskMap.Clear();
            ReadDiskArray(_hDiskReadBytes, diskMap, (d, v) => d.ReadBytesSec = Math.Max(0, v));
            ReadDiskArray(_hDiskWriteBytes, diskMap, (d, v) => d.WriteBytesSec = Math.Max(0, v));
            ReadDiskArray(_hDiskReads, diskMap, (d, v) => d.ReadIops = Math.Max(0, v));
            ReadDiskArray(_hDiskWrites, diskMap, (d, v) => d.WriteIops = Math.Max(0, v));
            ReadDiskArray(_hDiskLatency, diskMap, (d, v) => d.AvgSecPerTransfer = Math.Max(0, v));
            ReadDiskArray(_hDiskQueue, diskMap, (d, v) => d.QueueLength = Math.Max(0, v));
            ReadDiskArray(_hDiskTime, diskMap, (d, v) => d.DiskTimePct = Math.Clamp(v, 0, 100));

            _diskSortScratch.Clear();
            foreach (var d in diskMap.Values) _diskSortScratch.Add(d);
            _diskSortScratch.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            var disks = _diskSortScratch.Count == 0
                ? (IReadOnlyList<PdhLogicalDiskSample>)Array.Empty<PdhLogicalDiskSample>()
                : new PdhLogicalDiskSample[_diskSortScratch.Count];
            for (int i = 0; i < _diskSortScratch.Count; i++)
            {
                var d = _diskSortScratch[i];
                ((PdhLogicalDiskSample[])disks)[i] = new PdhLogicalDiskSample(
                    d.Name, d.ReadBytesSec, d.WriteBytesSec, d.ReadIops, d.WriteIops,
                    d.AvgSecPerTransfer, d.QueueLength, d.DiskTimePct);
            }

            var physMap = _physDiskScratchMap;
            physMap.Clear();
            ReadPhysicalDiskArray(_hPhysDiskReadBytes, physMap, (d, v) => d.ReadBytesSec = Math.Max(0, v));
            ReadPhysicalDiskArray(_hPhysDiskWriteBytes, physMap, (d, v) => d.WriteBytesSec = Math.Max(0, v));
            ReadPhysicalDiskArray(_hPhysDiskReads, physMap, (d, v) => d.ReadIops = Math.Max(0, v));
            ReadPhysicalDiskArray(_hPhysDiskWrites, physMap, (d, v) => d.WriteIops = Math.Max(0, v));
            ReadPhysicalDiskArray(_hPhysDiskLatency, physMap, (d, v) => d.AvgSecPerTransfer = Math.Max(0, v));
            ReadPhysicalDiskArray(_hPhysDiskQueue, physMap, (d, v) => d.QueueLength = Math.Max(0, v));
            ReadPhysicalDiskArray(_hPhysDiskTime, physMap, (d, v) => d.DiskTimePct = Math.Clamp(v, 0, 100));

            _physDiskSortScratch.Clear();
            foreach (var d in physMap.Values) _physDiskSortScratch.Add(d);
            _physDiskSortScratch.Sort(static (a, b) => a.DiskIndex.CompareTo(b.DiskIndex));
            var physDisks = _physDiskSortScratch.Count == 0
                ? (IReadOnlyList<PdhPhysicalDiskSample>)Array.Empty<PdhPhysicalDiskSample>()
                : new PdhPhysicalDiskSample[_physDiskSortScratch.Count];
            for (int i = 0; i < _physDiskSortScratch.Count; i++)
            {
                var d = _physDiskSortScratch[i];
                ((PdhPhysicalDiskSample[])physDisks)[i] = new PdhPhysicalDiskSample(
                    d.DiskIndex, d.InstanceName, d.DriveLetters,
                    d.ReadBytesSec, d.WriteBytesSec, d.ReadIops, d.WriteIops,
                    d.AvgSecPerTransfer, d.QueueLength, d.DiskTimePct);
            }

            var batch = new PdhDiskBatch(disks, physDisks);
            _cachedDiskBatch = batch;
            return batch;
        }
    }

    internal static bool TryParsePhysicalDiskInstance(string? rawName, out int diskIndex, out IReadOnlyList<string> driveLetters)
    {
        if (rawName != null && PhysicalDiskParseCache.TryGetValue(rawName, out var cached))
        {
            diskIndex = cached.DiskIndex;
            driveLetters = cached.DriveLetters;
            return cached.Valid;
        }
        var parsed = ParsePhysicalDiskInstanceCore(rawName);
        if (rawName != null)
        {
            if (PhysicalDiskParseCache.Count >= MaxPhysicalDiskParseCacheEntries)
                PhysicalDiskParseCache.Clear();
            PhysicalDiskParseCache[rawName] = parsed;
        }
        diskIndex = parsed.DiskIndex;
        driveLetters = parsed.DriveLetters;
        return parsed.Valid;
    }

    internal static int PhysicalDiskParseCacheCountForTest => PhysicalDiskParseCache.Count;

    private static ParsedPhysicalDiskInstance ParsePhysicalDiskInstanceCore(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return new(false, -1, "", Array.Empty<string>());

        string trimmed = rawName.Trim();
        var match = PhysicalDiskInstanceRegex.Match(trimmed);
        if (!match.Success)
            return new(false, -1, "", Array.Empty<string>());
        if (!int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int diskIndex) || diskIndex < 0)
            return new(false, -1, "", Array.Empty<string>());

        var parts = match.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return new(false, -1, "", Array.Empty<string>());

        var letters = new string[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            letters[i] = parts[i].ToUpperInvariant();
        return new(true, diskIndex, $"{diskIndex} {string.Join(" ", letters)}", letters);
    }

    private void ReadPhysicalDiskArray(IntPtr hCounter, Dictionary<int, MutablePhysicalDisk> map, Action<MutablePhysicalDisk, double> assign)
    {
        ReadArray(hCounter, NativeConstants.PDH_FMT_DOUBLE, ref _diskArrayBuf, ref _diskArrayBufSize, (name, val) =>
        {
            if (FindPhysicalDisk(name, map) is { } disk) assign(disk, val);
        }, name => FindPhysicalDisk(name, map));
    }

    private static MutablePhysicalDisk? FindPhysicalDisk(string name, Dictionary<int, MutablePhysicalDisk> map)
    {
        if (!PhysicalDiskParseCache.TryGetValue(name, out var parsed))
        {
            parsed = ParsePhysicalDiskInstanceCore(name);
            if (PhysicalDiskParseCache.Count >= MaxPhysicalDiskParseCacheEntries)
                PhysicalDiskParseCache.Clear();
            PhysicalDiskParseCache[name] = parsed;
        }
        if (!parsed.Valid)
            return null;
        if (!map.TryGetValue(parsed.DiskIndex, out var disk))
        {
            disk = new MutablePhysicalDisk
            {
                DiskIndex = parsed.DiskIndex,
                InstanceName = parsed.InstanceName,
                DriveLetters = parsed.DriveLetters
            };
            map[parsed.DiskIndex] = disk;
        }
        return disk;
    }

    internal static void TryAddCounter(IntPtr query, string path, out IntPtr counter)
    {
        if (PdhApi.PdhAddEnglishCounterW(query, path, IntPtr.Zero, out counter) != 0)
        {
            counter = IntPtr.Zero;
        }
    }

    private static double? ReadScalar(IntPtr hCounter, uint format)
    {
        if (hCounter == IntPtr.Zero) return null;
        uint status = PdhApi.PdhGetFormattedCounterValue(hCounter, format, out _, out var val);
        if (status != 0) return null;
        if (val.CStatus != NativeConstants.PDH_CSTATUS_VALID_DATA && val.CStatus != NativeConstants.PDH_CSTATUS_NEW_DATA)
            return null;
        return double.IsFinite(val.DoubleValue) ? val.DoubleValue : null;
    }

    private void ReadDiskArray(IntPtr hCounter, Dictionary<string, MutableDisk> map, Action<MutableDisk, double> assign)
    {
        ReadArray(hCounter, NativeConstants.PDH_FMT_DOUBLE, ref _diskArrayBuf, ref _diskArrayBufSize, (name, val) =>
        {
            if (FindDrive(name, map) is { } drive) assign(drive, val);
        }, name => FindDrive(name, map));
    }

    private static MutableDisk? FindDrive(string name, Dictionary<string, MutableDisk> map)
    {
        // Only drive letters; skip _Total and non-mounted volume IDs.
        if (name.Length != 2 || name[1] != ':' || char.ToUpperInvariant(name[0]) is < 'A' or > 'Z')
            return null;
        if (!map.TryGetValue(name, out var drive))
            map[name] = drive = new MutableDisk { Name = name.ToUpperInvariant() };
        return drive;
    }

    internal static void ReadArray(
        IntPtr hCounter,
        uint format,
        ref IntPtr buf,
        ref uint bufSizeLimit,
        Action<string, double> onItem,
        Action<string>? onMissing = null)
    {
        if (hCounter == IntPtr.Zero || buf == IntPtr.Zero) return;

        uint bufSize = bufSizeLimit;
        uint itemCount = 0;
        uint status = PdhApi.PdhGetFormattedCounterArrayW(hCounter, format, ref bufSize, ref itemCount, buf);

        if (status == NativeConstants.PDH_MORE_DATA && bufSize > bufSizeLimit && bufSize <= 16 * 1024 * 1024)
        {
            uint nextSize = Math.Max(bufSize + 16384, bufSizeLimit * 2);
            buf = Marshal.ReAllocHGlobal(buf, (IntPtr)nextSize);
            bufSizeLimit = nextSize;
            bufSize = bufSizeLimit;
            itemCount = 0;
            status = PdhApi.PdhGetFormattedCounterArrayW(hCounter, format, ref bufSize, ref itemCount, buf);
        }

        if (status != 0 || itemCount == 0) return;

        // Strict x64 24-byte stride verification
        int stride = sizeof(PDH_FMT_COUNTERVALUE_ITEM_DOUBLE);
        if (stride != 24) return;

        var items = (PDH_FMT_COUNTERVALUE_ITEM_DOUBLE*)buf;
        for (uint i = 0; i < itemCount; i++)
        {
            VisitCounter(items[i], onItem, onMissing);
        }
    }

    internal static void VisitCounter(in PDH_FMT_COUNTERVALUE_ITEM_DOUBLE item,
        Action<string, double> onItem, Action<string>? onMissing)
    {
        bool found = item.CStatus is NativeConstants.PDH_CSTATUS_VALID_DATA or NativeConstants.PDH_CSTATUS_NEW_DATA;
        if (found && double.IsFinite(item.DoubleValue))
        {
            if (Marshal.PtrToStringUni(item.szName) is string name) onItem(name, item.DoubleValue);
        }
        else if (onMissing != null && (found || item.CStatus is
            NativeConstants.PDH_CSTATUS_INVALID_DATA or NativeConstants.PDH_CALC_NEGATIVE_DENOMINATOR or
            NativeConstants.PDH_CALC_NEGATIVE_TIMEBASE or NativeConstants.PDH_CALC_NEGATIVE_VALUE))
        {
            // Counter exists, value unusable. Preserve membership even if all
            // seven values are missing; otherwise a partial sum appears complete.
            if (Marshal.PtrToStringUni(item.szName) is string name) onMissing(name);
        }
    }

    // Processor Information can be numbered by NUMA node. A node is not
    // a processor group. Don't silently overlay two sets of local indices.
    internal static bool AddCorePerformance(Dictionary<int, double> values, string name, double value)
    {
        if (name.EndsWith("_Total", StringComparison.OrdinalIgnoreCase)) return true;
        var id = name.AsSpan();
        if (id.StartsWith("0,")) id = id[2..];
        if (!int.TryParse(id, System.Globalization.NumberStyles.None, null, out int core) ||
            (uint)core >= 64) return false;
        return !double.IsFinite(value) || value < 0 || values.TryAdd(core, value);
    }

    public void Dispose()
    {
        lock (_fastLock)
        {
            lock (_diskLock)
            {
                if (_disposed) return;
                _disposed = true;

                if (_query != IntPtr.Zero)
                {
                    PdhApi.PdhCloseQuery(_query);
                    _query = IntPtr.Zero;
                    _hCpuUtility = IntPtr.Zero;
                    _hCpuPerfArray = IntPtr.Zero;
                    _hStandbyCore = IntPtr.Zero;
                    _hStandbyNormal = IntPtr.Zero;
                    _hStandbyReserve = IntPtr.Zero;
                    _hFreeZero = IntPtr.Zero;
                    _hModified = IntPtr.Zero;
                }
                if (_arrayBuf != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_arrayBuf);
                    _arrayBuf = IntPtr.Zero;
                    _arrayBufSize = 0;
                }

                if (_diskQuery != IntPtr.Zero)
                {
                    PdhApi.PdhCloseQuery(_diskQuery);
                    _diskQuery = IntPtr.Zero;
                    _hDiskReadBytes = IntPtr.Zero;
                    _hDiskWriteBytes = IntPtr.Zero;
                    _hDiskReads = IntPtr.Zero;
                    _hDiskWrites = IntPtr.Zero;
                    _hDiskLatency = IntPtr.Zero;
                    _hDiskQueue = IntPtr.Zero;
                    _hDiskTime = IntPtr.Zero;
                    _hPhysDiskReadBytes = IntPtr.Zero;
                    _hPhysDiskWriteBytes = IntPtr.Zero;
                    _hPhysDiskReads = IntPtr.Zero;
                    _hPhysDiskWrites = IntPtr.Zero;
                    _hPhysDiskLatency = IntPtr.Zero;
                    _hPhysDiskQueue = IntPtr.Zero;
                    _hPhysDiskTime = IntPtr.Zero;
                }
                if (_diskArrayBuf != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_diskArrayBuf);
                    _diskArrayBuf = IntPtr.Zero;
                    _diskArrayBufSize = 0;
                }
            }
        }
    }

    private sealed class MutableDisk
    {
        public string Name = "";
        public double? ReadBytesSec;
        public double? WriteBytesSec;
        public double? ReadIops;
        public double? WriteIops;
        public double? AvgSecPerTransfer;
        public double? QueueLength;
        public double? DiskTimePct;
    }

    private sealed class MutablePhysicalDisk
    {
        public int DiskIndex;
        public string InstanceName = "";
        public IReadOnlyList<string> DriveLetters = Array.Empty<string>();
        public double? ReadBytesSec;
        public double? WriteBytesSec;
        public double? ReadIops;
        public double? WriteIops;
        public double? AvgSecPerTransfer;
        public double? QueueLength;
        public double? DiskTimePct;
    }
}
