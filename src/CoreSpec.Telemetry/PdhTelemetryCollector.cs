using System.Runtime.InteropServices;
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
    double ReadBytesSec,
    double WriteBytesSec,
    double ReadIops,
    double WriteIops,
    double AvgSecPerTransfer,
    double QueueLength,
    double DiskTimePct);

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

    private IntPtr _arrayBuf;
    private uint _arrayBufSize;

    // Decoupled LogicalDisk PDH query (Windows Perfdisk.dll rescans geometry ~every 6s taking ~45ms;
    // running it asynchronously prevents 42ms P95 latency spikes on the main sample loop)
    private readonly object _diskLock = new();
    private IntPtr _diskQuery;
    private IntPtr _diskArrayBuf;
    private uint _diskArrayBufSize;
    private volatile IReadOnlyList<PdhLogicalDiskSample> _cachedDisks = Array.Empty<PdhLogicalDiskSample>();

    private bool _warmedUp;
    private volatile bool _disposed;

    public PdhTelemetryCollector()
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
        }
        else
        {
            _diskQuery = IntPtr.Zero;
        }

        // Mandatory 2-pass warmup for rate/utility counters (both fast and disk queries)
        PdhApi.PdhCollectQueryData(_query);
        if (_diskQuery != IntPtr.Zero) PdhApi.PdhCollectQueryData(_diskQuery);
        Thread.Sleep(50);
        PdhApi.PdhCollectQueryData(_query);
        _warmedUp = true;
        RefreshDiskSamples();
    }

    public PdhSampleResult Collect()
    {
        RefreshDiskSamples();
        return CollectFast();
    }

    public PdhSampleResult CollectFast()
    {
        var corePerf = new Dictionary<int, double>();

        lock (_fastLock)
        {
            if (_disposed || _query == IntPtr.Zero || _arrayBuf == IntPtr.Zero)
            {
                return new PdhSampleResult(null, corePerf, null, null, null, _cachedDisks);
            }

            if (!_warmedUp)
            {
                PdhApi.PdhCollectQueryData(_query);
                _warmedUp = true;
            }

            if (PdhApi.PdhCollectQueryData(_query) != 0)
            {
                return new PdhSampleResult(null, corePerf, null, null, null, _cachedDisks);
            }

            double? cpuUtil = ReadScalar(_hCpuUtility, NativeConstants.PDH_FMT_DOUBLE | NativeConstants.PDH_FMT_NOCAP100);
            if (cpuUtil.HasValue) cpuUtil = Math.Clamp(cpuUtil.Value, 0.0, 200.0);

            ReadArray(_hCpuPerfArray, NativeConstants.PDH_FMT_DOUBLE | NativeConstants.PDH_FMT_NOCAP100,
                ref _arrayBuf, ref _arrayBufSize, (name, val) =>
                {
                    if (TryParseProcessorInstance(name, out int idx))
                    {
                        corePerf[idx] = Math.Clamp(val, 5.0, 250.0);
                    }
                });

            double? sCore = ReadScalar(_hStandbyCore, NativeConstants.PDH_FMT_DOUBLE);
            double? sNorm = ReadScalar(_hStandbyNormal, NativeConstants.PDH_FMT_DOUBLE);
            double? sResv = ReadScalar(_hStandbyReserve, NativeConstants.PDH_FMT_DOUBLE);
            double? standby = (sCore.HasValue && sNorm.HasValue && sResv.HasValue)
                ? Math.Max(0.0, sCore.Value + sNorm.Value + sResv.Value)
                : null;
            double? freeBytes = ReadScalar(_hFreeZero, NativeConstants.PDH_FMT_DOUBLE);
            double? modBytes = ReadScalar(_hModified, NativeConstants.PDH_FMT_DOUBLE);

            return new PdhSampleResult(cpuUtil, corePerf, standby, freeBytes, modBytes, _cachedDisks);
        }
    }

    public IReadOnlyList<PdhLogicalDiskSample> RefreshDiskSamples()
    {
        lock (_diskLock)
        {
            if (_disposed || _diskQuery == IntPtr.Zero || _diskArrayBuf == IntPtr.Zero)
                return _cachedDisks;

            if (PdhApi.PdhCollectQueryData(_diskQuery) != 0)
                return _cachedDisks;

            var diskMap = new Dictionary<string, MutableDisk>(StringComparer.OrdinalIgnoreCase);
            ReadDiskArray(_hDiskReadBytes, diskMap, (d, v) => d.ReadBytesSec = Math.Max(0, v));
            ReadDiskArray(_hDiskWriteBytes, diskMap, (d, v) => d.WriteBytesSec = Math.Max(0, v));
            ReadDiskArray(_hDiskReads, diskMap, (d, v) => d.ReadIops = Math.Max(0, v));
            ReadDiskArray(_hDiskWrites, diskMap, (d, v) => d.WriteIops = Math.Max(0, v));
            ReadDiskArray(_hDiskLatency, diskMap, (d, v) => d.AvgSecPerTransfer = Math.Max(0, v));
            ReadDiskArray(_hDiskQueue, diskMap, (d, v) => d.QueueLength = Math.Max(0, v));
            ReadDiskArray(_hDiskTime, diskMap, (d, v) => d.DiskTimePct = Math.Clamp(v, 0, 100));

            var disks = diskMap.Values
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d => new PdhLogicalDiskSample(
                    d.Name, d.ReadBytesSec, d.WriteBytesSec, d.ReadIops, d.WriteIops,
                    d.AvgSecPerTransfer, d.QueueLength, d.DiskTimePct))
                .ToList();

            _cachedDisks = disks;
            return disks;
        }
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
            if (string.IsNullOrEmpty(name) || name.Equals("_Total", StringComparison.OrdinalIgnoreCase))
                return;
            // Only keep drive letters like "C:" or "D:" (skip HarddiskVolumeX)
            if (name.Length != 2 || name[1] != ':')
                return;

            if (!map.TryGetValue(name, out var d))
            {
                d = new MutableDisk { Name = name.ToUpperInvariant() };
                map[name] = d;
            }
            assign(d, val);
        });
    }

    internal static void ReadArray(
        IntPtr hCounter,
        uint format,
        ref IntPtr buf,
        ref uint bufSizeLimit,
        Action<string, double> onItem)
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
            uint cs = items[i].CStatus;
            if (cs != NativeConstants.PDH_CSTATUS_VALID_DATA && cs != NativeConstants.PDH_CSTATUS_NEW_DATA)
                continue;
            double v = items[i].DoubleValue;
            if (!double.IsFinite(v)) continue;
            string? name = Marshal.PtrToStringUni(items[i].szName);
            if (name != null)
            {
                onItem(name, v);
            }
        }
    }

    private static bool TryParseProcessorInstance(string name, out int logicalIndex)
    {
        logicalIndex = -1;
        if (string.IsNullOrEmpty(name) || name.StartsWith("_", StringComparison.Ordinal))
            return false;

        int comma = name.IndexOf(',');
        if (comma > 0)
        {
            if (int.TryParse(name.AsSpan(0, comma), out int group) &&
                int.TryParse(name.AsSpan(comma + 1), out int core))
            {
                logicalIndex = group * 64 + core;
                return logicalIndex >= 0;
            }
            return false;
        }

        return int.TryParse(name, out logicalIndex) && logicalIndex >= 0;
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
        public double ReadBytesSec;
        public double WriteBytesSec;
        public double ReadIops;
        public double WriteIops;
        public double AvgSecPerTransfer;
        public double QueueLength;
        public double DiskTimePct;
    }
}
