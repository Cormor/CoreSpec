using System.Diagnostics;
using System.Runtime.InteropServices;
using CoreSpec.Native;

namespace CoreSpec.Telemetry;

/// <summary>
/// Single-loop-ownership asynchronous GPU telemetry sampler (DXGI + PDH + PCI-bound NVML).
/// Decoupled from Layer-1; leaving Hardware revokes publish ownership and zeroes Latest synchronously;
/// re-entering awaits prior loop handle release asynchronously.
/// </summary>
public sealed class GpuTelemetrySampler : IDisposable
{
    private const double BytesPerMiB = 1024.0 * 1024.0;
    private readonly Func<IReadOnlyList<ProcessEntry>> _processProvider;
    private readonly Func<CancellationToken, GpuTelemetry>? _customSampleStep;
    private readonly Func<CancellationToken, INvmlSource?> _openNvml;
    private INvmlSource? _activeNvml;
    private readonly object _gate = new();

    private bool _active, _disposed;
    private int _activeOwnerId, _openHandleCount, _loopRunning;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private volatile GpuTelemetry _latest = GpuTelemetry.Disabled;
    private long _sampledFrames;

    public GpuTelemetrySampler(Func<IReadOnlyList<ProcessEntry>>? processProvider = null)
        : this(processProvider, null) { }

    internal GpuTelemetrySampler(Func<IReadOnlyList<ProcessEntry>>? processProvider,
        Func<CancellationToken, GpuTelemetry>? customSampleStep, Func<CancellationToken, INvmlSource?>? openNvml = null)
    {
        _processProvider = processProvider ?? (() => Array.Empty<ProcessEntry>());
        _customSampleStep = customSampleStep;
        _openNvml = openNvml ?? (_ => NvmlReader.Open());
    }

    public GpuTelemetry Latest => _active && !_disposed ? _latest : GpuTelemetry.Disabled;
    public bool HasActiveHandles => Volatile.Read(ref _openHandleCount) > 0;
    public bool IsLoopRunning => Volatile.Read(ref _loopRunning) != 0;
    public long SampledFrames => Volatile.Read(ref _sampledFrames);
    internal NvmlProcessIdentity NvmlWorker => Volatile.Read(ref _activeNvml)?.Worker ?? default;

    public void SetActive(bool active)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (!active)
            {
                _active = false;
                _activeOwnerId++;
                _latest = GpuTelemetry.Disabled;
                try { _loopCts?.Cancel(); } catch { }
                return;
            }
            if (_active) return;
            _active = true;
            int ownerId = ++_activeOwnerId;
            var cts = new CancellationTokenSource();
            _loopCts = cts;
            Task? prevLoop = _loopTask;
            _loopTask = Task.Run(() => RunLoopAsync(ownerId, prevLoop, cts, cts.Token));
        }
    }

    public void EnsureSampledNow(int timeoutMs = 1200)
    {
        int ownerId;
        lock (_gate)
        {
            if (_disposed || !_active || _latest.Enabled) return;
            ownerId = _activeOwnerId;
        }
        long deadline = Environment.TickCount64 + Math.Clamp(timeoutMs, 50, 5000);
        while (Environment.TickCount64 < deadline)
        {
            if (_disposed || !IsOwner(ownerId) || _latest.Enabled) return;
            Thread.Sleep(15);
        }
        // A deadline is not a reading. Only the owning sampler publishes frames.
    }

    public async Task<bool> WaitForResourcesReleasedAsync(int timeoutMs = 3000)
    {
        Task? t;
        lock (_gate) t = _loopTask;
        if (t != null) { try { await Task.WhenAny(t, Task.Delay(Math.Max(50, timeoutMs))).ConfigureAwait(false); } catch { } }
        return !HasActiveHandles && !IsLoopRunning;
    }

    private bool IsOwner(int ownerId) { lock (_gate) return !_disposed && _active && _activeOwnerId == ownerId; }

    private void TryPublish(int ownerId, GpuTelemetry snapshot)
    {
        lock (_gate)
        {
            if (_disposed || !_active || _activeOwnerId != ownerId) return;
            _latest = snapshot;
        }
        Interlocked.Increment(ref _sampledFrames);
    }

    private async Task RunLoopAsync(int ownerId, Task? prevLoop, CancellationTokenSource ownCts, CancellationToken ct)
    {
        try
        {
            if (prevLoop != null) { try { await prevLoop.ConfigureAwait(false); } catch { } }
            if (!IsOwner(ownerId) || ct.IsCancellationRequested) return;

            Interlocked.Exchange(ref _loopRunning, 1);
            IntPtr gpuQuery = IntPtr.Zero, hEng = IntPtr.Zero, hAdDed = IntPtr.Zero, hAdShr = IntPtr.Zero, hPrDed = IntPtr.Zero, hPrShr = IntPtr.Zero, arrayBuf = IntPtr.Zero;
            uint arrayBufSize = 0;
            INvmlSource? nvml = null;
            bool pdhWarmed = false;
            IReadOnlyList<DxgiPhysicalAdapter> adapters = Array.Empty<DxgiPhysicalAdapter>();
            long lastEnumTick = 0;

            try
            {
                if (_customSampleStep != null)
                {
                    while (IsOwner(ownerId) && !ct.IsCancellationRequested)
                    {
                        var snap = _customSampleStep(ct);
                        if (ct.IsCancellationRequested || !IsOwner(ownerId)) break;
                        TryPublish(ownerId, snap);
                        try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                    }
                    return;
                }
                adapters = DxgiAdapterReader.EnumeratePhysicalAdapters();
                lastEnumTick = Environment.TickCount64;
                if (!ct.IsCancellationRequested && adapters.Any(a => a.VendorId == 0x10DEu))
                {
                    nvml = _openNvml(ct);
                    Volatile.Write(ref _activeNvml, nvml);
                    if (nvml != null) Interlocked.Increment(ref _openHandleCount);
                }
                if (ct.IsCancellationRequested) return;
                if (PdhApi.PdhOpenQueryW(null, IntPtr.Zero, out gpuQuery) == 0 && gpuQuery != IntPtr.Zero)
                {
                    Interlocked.Increment(ref _openHandleCount);
                    arrayBufSize = 128 * 1024;
                    arrayBuf = Marshal.AllocHGlobal((int)arrayBufSize);
                    Interlocked.Increment(ref _openHandleCount);
                    PdhTelemetryCollector.TryAddCounter(gpuQuery, @"\GPU Engine(*)\Utilization Percentage", out hEng);
                    PdhTelemetryCollector.TryAddCounter(gpuQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", out hAdDed);
                    PdhTelemetryCollector.TryAddCounter(gpuQuery, @"\GPU Adapter Memory(*)\Shared Usage", out hAdShr);
                    PdhTelemetryCollector.TryAddCounter(gpuQuery, @"\GPU Process Memory(*)\Dedicated Usage", out hPrDed);
                    PdhTelemetryCollector.TryAddCounter(gpuQuery, @"\GPU Process Memory(*)\Shared Usage", out hPrShr);
                }
                else gpuQuery = IntPtr.Zero;

                while (IsOwner(ownerId) && !ct.IsCancellationRequested)
                {
                    long nowTick = Environment.TickCount64;
                    if (adapters.Count == 0 || nowTick - lastEnumTick >= 10_000)
                    {
                        adapters = DxgiAdapterReader.EnumeratePhysicalAdapters();
                        lastEnumTick = nowTick;
                    }
                    bool pdhOk = gpuQuery != IntPtr.Zero && arrayBuf != IntPtr.Zero && PdhApi.PdhCollectQueryData(gpuQuery) == 0;
                    if (ct.IsCancellationRequested || !IsOwner(ownerId)) break;

                    var snap = BuildGpuSnapshot(adapters, nvml, pdhOk, pdhWarmed, hEng, hAdDed, hAdShr, hPrDed, hPrShr, ref arrayBuf, ref arrayBufSize);
                    if (pdhOk) pdhWarmed = true;
                    TryPublish(ownerId, snap);
                    try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
                }
            }
            catch { }
            finally
            {
                if (gpuQuery != IntPtr.Zero) { PdhApi.PdhCloseQuery(gpuQuery); Interlocked.Decrement(ref _openHandleCount); }
                if (arrayBuf != IntPtr.Zero) { Marshal.FreeHGlobal(arrayBuf); Interlocked.Decrement(ref _openHandleCount); }
                if (nvml != null)
                {
                    try { nvml.Dispose(); }
                    finally
                    {
                        Volatile.Write(ref _activeNvml, null);
                        Interlocked.Decrement(ref _openHandleCount);
                    }
                }
                // This sampler owns the handles above, not the live process working set.
                Interlocked.Exchange(ref _loopRunning, 0);
            }
        }
        finally
        {
            lock (_gate) { if (ReferenceEquals(_loopCts, ownCts)) _loopCts = null; }
            ownCts.Dispose();
        }
    }

    private GpuTelemetry BuildGpuSnapshot(
        IReadOnlyList<DxgiPhysicalAdapter> adapters, INvmlSource? nvml, bool pdhOk, bool pdhWarmed,
        IntPtr hEng, IntPtr hAdDed, IntPtr hAdShr, IntPtr hPrDed, IntPtr hPrShr,
        ref IntPtr buf, ref uint bufSize)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var luidToDev = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in adapters)
        {
            luidToDev[a.Luid] = a.Id;
            foreach (string alias in a.AliasLuids) luidToDev[alias] = a.Id;
        }

        var engInstSum = new Dictionary<(string DevId, int EngIdx, string Type), double>();
        var devEngSeen = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var adDed = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var adShr = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var procEng = new Dictionary<(string DevId, uint Pid, string Type), double>();
        var procMem = new Dictionary<(string DevId, uint Pid), (double Ded, double Shr)>();

        if (pdhOk)
        {
            PdhTelemetryCollector.ReadArray(hEng, NativeConstants.PDH_FMT_DOUBLE, ref buf, ref bufSize, (inst, val) =>
            {
                if (!TryParseEngineInstance(inst, out uint pid, out string luid, out int engIdx, out string engType) || !luidToDev.TryGetValue(luid, out string? devId)) return;
                if (!devEngSeen.TryGetValue(devId, out var set)) devEngSeen[devId] = set = new(StringComparer.OrdinalIgnoreCase);
                set.Add(engType);
                if (!pdhWarmed) return;
                double clamped = Math.Clamp(val, 0.0, 100.0);
                var ek = (devId, engIdx, engType);
                engInstSum[ek] = Math.Min(100.0, engInstSum.GetValueOrDefault(ek) + clamped);
                if (pid > 0) { var pk = (devId, pid, engType); procEng[pk] = Math.Min(100.0, procEng.GetValueOrDefault(pk) + clamped); }
            });
            ReadAdapterMem(hAdDed, luidToDev, adDed, ref buf, ref bufSize);
            ReadAdapterMem(hAdShr, luidToDev, adShr, ref buf, ref bufSize);
            ReadProcMem(hPrDed, luidToDev, procMem, isShared: false, ref buf, ref bufSize);
            ReadProcMem(hPrShr, luidToDev, procMem, isShared: true, ref buf, ref bufSize);
        }

        var nvmlSnaps = nvml?.ReadAll() ?? Array.Empty<NvmlGpuSnapshot>();
        var devices = new List<GpuDeviceTelemetry>(adapters.Count);
        foreach (var a in adapters)
        {
            var nv = a.HasValidPci ? NvmlReader.MatchByPci(nvmlSnaps, a.PciBus!.Value, a.PciDevice!.Value, a.PciFunction) : null;
            var engMax = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in engInstSum)
                if (string.Equals(kv.Key.DevId, a.Id, StringComparison.OrdinalIgnoreCase))
                    engMax[kv.Key.Type] = Math.Max(engMax.GetValueOrDefault(kv.Key.Type), kv.Value);

            var engines = new List<GpuEngineTelemetry>();
            if (devEngSeen.TryGetValue(a.Id, out var seenTypes))
                foreach (string t in seenTypes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    engines.Add(new GpuEngineTelemetry(t, pdhWarmed ? Math.Round(engMax.GetValueOrDefault(t), 1) : null));

            double? maxUtil = null;
            string? busiest = null;
            foreach (var e in engines)
                if (e.UtilPct.HasValue && (!maxUtil.HasValue || e.UtilPct.Value > maxUtil.Value)) { maxUtil = e.UtilPct.Value; busiest = e.Type; }

            double? dedTotal = a.DedicatedVideoMemoryBytes > 0 ? Math.Round(a.DedicatedVideoMemoryBytes / BytesPerMiB, 1) : null;
            double? shrLimit = a.SharedSystemMemoryBytes > 0 ? Math.Round(a.SharedSystemMemoryBytes / BytesPerMiB, 1) : null;
            double? dedUsed = adDed.TryGetValue(a.Id, out double du) ? SanitizeGpuMemMb(du, dedTotal, 131072.0)
                : (nv?.VramUsedBytes.HasValue == true ? SanitizeGpuMemMb(nv.VramUsedBytes.Value / BytesPerMiB, dedTotal, 131072.0) : null);
            double? shrUsed = adShr.TryGetValue(a.Id, out double su) ? SanitizeGpuMemMb(su, shrLimit, 262144.0) : null;
            string? pcieLink = nv is { PcieGen: > 0, PcieWidth: > 0 } ? $"PCIe Gen{nv.PcieGen} ×{nv.PcieWidth}" : null;
            var sensors = nv != null
                ? new GpuSensorsTelemetry("nvml", true, nv.TemperatureC, null, nv.PowerWatts, nv.PowerLimitWatts, nv.CoreClockMhz, nv.MemClockMhz, nv.FanPct, nv.DriverVersion, pcieLink)
                : GpuSensorsTelemetry.Unavailable;

            devices.Add(new GpuDeviceTelemetry(
                a.Id, a.Luid, a.AliasLuids, a.Name, a.VendorId, a.DeviceId, a.PciLocation, a.IsIntegrated,
                maxUtil, busiest, dedUsed, dedTotal, shrUsed, shrLimit, engines, sensors));
        }

        var snapshot = _processProvider();
        var procLookup = new Dictionary<uint, ProcessEntry>(snapshot.Count);
        foreach (var p in snapshot) procLookup[p.Pid] = p;

        var procBestEng = new Dictionary<(string DevId, uint Pid), (string Engine, double Util)>();
        foreach (var kv in procEng)
        {
            var key = (kv.Key.DevId, kv.Key.Pid);
            if (!procBestEng.TryGetValue(key, out var cur) || kv.Value > cur.Util) procBestEng[key] = (kv.Key.Type, kv.Value);
        }

        var devById = devices.ToDictionary(d => d.Id, StringComparer.OrdinalIgnoreCase);
        var allKeys = new HashSet<(string DevId, uint Pid)>(procMem.Keys);
        foreach (var k in procBestEng.Keys) allKeys.Add(k);
        var procs = new List<GpuProcessEntry>(Math.Min(allKeys.Count, 64));
        foreach (var k in allKeys)
        {
            bool hasEng = procBestEng.TryGetValue(k, out var be), hasMem = procMem.TryGetValue(k, out var pm);
            devById.TryGetValue(k.DevId, out var dev);
            double? util = pdhWarmed && hasEng ? Math.Round(be.Util, 1) : null;
            double? ded = hasMem ? SanitizeGpuMemMb(pm.Ded, dev?.DedicatedTotalMb, 131072.0) : null;
            double? shr = hasMem ? SanitizeGpuMemMb(pm.Shr, dev?.SharedLimitMb, 262144.0) : null;
            if ((util ?? 0) < 0.05 && (ded ?? 0) < 1.0 && (shr ?? 0) < 1.0) continue;
            procLookup.TryGetValue(k.Pid, out var info);
            procs.Add(new GpuProcessEntry(k.Pid, info?.CreateTime ?? 0, info?.Name ?? $"PID {k.Pid}", k.DevId,
                hasEng ? be.Engine : "", util, ded, shr, info?.RiskLevel, info?.IsCritical, info?.IsSelfOrOwned));
        }
        procs.Sort((a, b) =>
        {
            int c = (b.UtilPct ?? -1.0).CompareTo(a.UtilPct ?? -1.0);
            return c != 0 ? c : (b.DedicatedMb ?? -1.0).CompareTo(a.DedicatedMb ?? -1.0);
        });
        if (procs.Count > 64) procs.RemoveRange(64, procs.Count - 64);

        return new GpuTelemetry(true, devices, nowMs, devices.Count > 0, procs);
    }

    internal static double? SanitizeGpuMemMb(double mb, double? adapterCapMb, double fallbackFloorMb)
    {
        if (!double.IsFinite(mb) || mb < 0.0) return null;
        double upper = Math.Max((adapterCapMb ?? fallbackFloorMb) * 2.0, fallbackFloorMb);
        return mb > upper ? null : Math.Round(mb, 1);
    }

    private static void ReadAdapterMem(IntPtr hCounter, Dictionary<string, string> luidToDev, Dictionary<string, double> dst, ref IntPtr buf, ref uint bufSize)
    {
        PdhTelemetryCollector.ReadArray(hCounter, NativeConstants.PDH_FMT_DOUBLE, ref buf, ref bufSize, (inst, val) =>
        {
            if (val >= 0 && TryParseLuid(inst, out string luid) && luidToDev.TryGetValue(luid, out string? devId))
                dst[devId] = Math.Max(dst.GetValueOrDefault(devId), val / BytesPerMiB);
        });
    }

    private static void ReadProcMem(IntPtr hCounter, Dictionary<string, string> luidToDev, Dictionary<(string, uint), (double Ded, double Shr)> dst, bool isShared, ref IntPtr buf, ref uint bufSize)
    {
        PdhTelemetryCollector.ReadArray(hCounter, NativeConstants.PDH_FMT_DOUBLE, ref buf, ref bufSize, (inst, val) =>
        {
            if (val >= 0 && TryParseProcMemInstance(inst, out uint pid, out string luid) && pid > 0 && luidToDev.TryGetValue(luid, out string? devId))
            {
                var cur = dst.GetValueOrDefault((devId, pid));
                dst[(devId, pid)] = isShared ? (cur.Ded, cur.Shr + val / BytesPerMiB) : (cur.Ded + val / BytesPerMiB, cur.Shr);
            }
        });
    }

    internal static bool TryParseLuid(string inst, out string normalizedLuid)
    {
        normalizedLuid = "";
        int i = inst.IndexOf("luid_0x", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return false;
        int start = i + 5, u1 = inst.IndexOf('_', start);
        if (u1 < 0) return false;
        int u2 = inst.IndexOf('_', u1 + 1);
        string hi = inst.Substring(start, u1 - start).ToLowerInvariant();
        if (hi.StartsWith("0x", StringComparison.Ordinal)) hi = hi[2..];
        string lo = (u2 > u1 ? inst.Substring(u1 + 1, u2 - u1 - 1) : inst[(u1 + 1)..]).ToLowerInvariant();
        if (lo.StartsWith("0x", StringComparison.Ordinal)) lo = lo[2..];
        if (hi.Length == 0 || lo.Length == 0 || hi.Length > 8 || lo.Length > 8) return false;
        normalizedLuid = $"0x{hi.PadLeft(8, '0')}_{lo.PadLeft(8, '0')}";
        return true;
    }

    internal static bool TryParseProcMemInstance(string inst, out uint pid, out string luid)
    {
        pid = 0; luid = "";
        if (!inst.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return false;
        int u = inst.IndexOf('_', 4);
        return u > 4 && uint.TryParse(inst.AsSpan(4, u - 4), out pid) && TryParseLuid(inst, out luid);
    }

    internal static bool TryParseEngineInstance(string inst, out uint pid, out string luid, out int engIdx, out string engineType)
    {
        pid = 0; luid = ""; engIdx = 0; engineType = "";
        if (!TryParseProcMemInstance(inst, out pid, out luid)) return false;
        int ei = inst.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase), ti = inst.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
        if (ei < 0 || ti <= ei + 5) return false;
        if (!int.TryParse(inst.AsSpan(ei + 5, ti - (ei + 5)), out engIdx)) engIdx = 0;
        engineType = NormalizeEngineType(inst[(ti + 9)..]);
        return engineType.Length > 0;
    }

    internal static string NormalizeEngineType(string raw)
    {
        string k = raw.Trim().Replace('_', ' ').ToLowerInvariant();
        return k switch
        {
            "3d" or "3d render" => "3D",
            "vr" => "VR",
            _ when k.Contains("high priority 3d") => "High Priority 3D",
            _ when k.Contains("high priority compute") => "High Priority Compute",
            _ when k.StartsWith("copy") => "Copy",
            _ when k.StartsWith("video decode") || k == "videodecode" => "Video Decode",
            _ when k.StartsWith("video encode") || k == "videoencode" => "Video Encode",
            _ when k.StartsWith("video processing") || k == "videoprocessing" => "Video Processing",
            _ when k.StartsWith("compute") => "Compute",
            _ when k.StartsWith("jpeg") => "JPEG Decode",
            _ when k.StartsWith("optical flow") || k == "opticalflow" || k.StartsWith("ofa") => "Optical Flow",
            _ when k.StartsWith("security") => "Security",
            _ => raw.Trim().Replace('_', ' ')
        };
    }

    public void Dispose()
    {
        Task? t;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _active = false;
            _activeOwnerId++;
            _latest = GpuTelemetry.Disabled;
            try { _loopCts?.Cancel(); } catch { }
            t = _loopTask;
        }
        if (t != null)
        {
            try
            {
                if (!t.Wait(3000))
                {
                    Trace.TraceWarning("GpuTelemetrySampler.Dispose: timed out waiting 3000ms for sampling loop to exit.");
                }
            }
            catch { }
        }
    }
}
