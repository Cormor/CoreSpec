using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace CoreSpec.Native;

public sealed record CpuThermalSnapshot(
    double? PackageTempC,
    IReadOnlyDictionary<int, double> CoreTempsC,
    string TempSource, // "hwinfo" | "afterburner" | "acpi_zone" | "unavailable"
    IReadOnlyDictionary<string, double>? ClusterCoreTempsC = null)
{
    public static readonly CpuThermalSnapshot Unavailable =
        new(null, new Dictionary<int, double>(0), "unavailable");
}

/// <summary>
/// Filters out static OEM ACPI ThermalZone dummy placeholders (e.g. 273.0..273.3K, 300.0K, 301.0K / 27.85°C)
/// when a zone stays frozen with zero fluctuation for 5 consecutive samples.
/// </summary>
public sealed class AcpiStaticThermalFilter
{
    private sealed class ZoneTracker
    {
        public double LastKelvin;
        public int ConsecutiveSuspectCount;
        public bool Blacklisted;
    }

    private readonly Dictionary<string, ZoneTracker> _trackers = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsSuspectStaticKelvin(double kelvin)
    {
        if (kelvin >= 272.85 && kelvin <= 273.45) return true; // 273.0..273.3K (~0°C)
        if (Math.Abs(kelvin - 300.0) <= 0.15) return true;      // 300.0K (26.85°C)
        if (Math.Abs(kelvin - 301.0) <= 0.15) return true;      // 301.0K (27.85°C)
        return false;
    }

    public bool AcceptSample(string zoneName, double kelvin)
    {
        if (!double.IsFinite(kelvin) || kelvin < 150.0 || kelvin > 450.0)
            return false;

        if (!_trackers.TryGetValue(zoneName, out var tracker))
        {
            tracker = new ZoneTracker { LastKelvin = kelvin, ConsecutiveSuspectCount = IsSuspectStaticKelvin(kelvin) ? 1 : 0 };
            _trackers[zoneName] = tracker;
            return true;
        }

        if (tracker.Blacklisted)
        {
            if (!IsSuspectStaticKelvin(kelvin) && Math.Abs(kelvin - tracker.LastKelvin) >= 0.5)
            {
                tracker.Blacklisted = false;
                tracker.ConsecutiveSuspectCount = 0;
                tracker.LastKelvin = kelvin;
                return true;
            }
            tracker.LastKelvin = kelvin;
            return false;
        }

        if (IsSuspectStaticKelvin(kelvin))
        {
            if (Math.Abs(kelvin - tracker.LastKelvin) < 0.05)
                tracker.ConsecutiveSuspectCount++;
            else
                tracker.ConsecutiveSuspectCount = 1;

            tracker.LastKelvin = kelvin;
            if (tracker.ConsecutiveSuspectCount >= 5)
            {
                tracker.Blacklisted = true;
                return false;
            }
            return true;
        }

        tracker.LastKelvin = kelvin;
        tracker.ConsecutiveSuspectCount = 0;
        return true;
    }

    public void Reset() => _trackers.Clear();
}

/// <summary>
/// Zero-driver read-only CPU temperature bridge.
/// NEVER loads WinRing0 or any kernel driver.
/// Priority 1: Read-only Global\HWiNFO_SENS_SM2 shared memory (Pack=1, VirtualQuery bounds-checked, dynamic stride).
/// Priority 2: Read-only MSI Afterburner MAHMSharedMemory v2 shared memory (Pack=1, VirtualQuery bounds-checked, dynamic stride).
/// Priority 3: On-demand PDH \Thermal Zone Information(*) with 5-sample static-dummy anti-fake-temp filter
///             (populates PackageTempC only as "acpi_zone", NEVER spoofs per-core CoreSample.TempC).
/// Strictly gated by Hardware View activation and cleared on Reset().
/// </summary>
public sealed unsafe class CpuThermalBridgeReader : IDisposable
{
    public const uint HWiNfoSignature = 0x53695748u; // "HWiS"
    public const string HWiNfoMappingName = @"Global\HWiNFO_SENS_SM2";
    public const uint AfterburnerSignature = 0x4D41484Du; // "MAHM"
    public const uint AfterburnerMinVersion = 0x00020000u;
    public const string AfterburnerMappingName = "MAHMSharedMemory";
    public const long DefaultThrottleMs = 1000;

    private static readonly Regex CoreNumberRegex = new(
        @"(?:^|\b)(?:[PE]-?Core|Core)\s*#?\s*(\d+)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HybridCoreRegex = new(
        @"(?:^|\b)([PE])-?Core\s*#?\s*(\d+)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AfterburnerCoreTempRegex = new(
        @"^CPU(\d+)\s+temperature$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly object _lock = new();
    private readonly AcpiStaticThermalFilter _acpiFilter = new();
    private CpuThermalSnapshot _cached = CpuThermalSnapshot.Unavailable;
    private long _lastSampleTickMs;

    private IntPtr _thermalQuery;
    private IntPtr _hThermalHighPrec;
    private IntPtr _hThermalStd;
    private IntPtr _thermalArrayBuf;
    private uint _thermalArrayBufSize;
    private bool _thermalInitAttempted;
    private bool _thermalWarmedUp;
    private bool _disposed;

    public CpuThermalSnapshot Sample(bool forceRefresh = false)
    {
        lock (_lock)
        {
            if (_disposed)
                return CpuThermalSnapshot.Unavailable;

            long now = Environment.TickCount64;
            if (!forceRefresh && _lastSampleTickMs > 0 && (now - _lastSampleTickMs) < DefaultThrottleMs)
            {
                return _cached;
            }

            CpuThermalSnapshot next;
            if (TryReadHWiNfo(out var hwSnapshot))
                next = hwSnapshot;
            else if (TryReadAfterburner(out var abSnapshot))
                next = abSnapshot;
            else
                next = ReadAcpiThermalZonesLocked();

            _cached = next;
            _lastSampleTickMs = now;
            return next;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _cached = CpuThermalSnapshot.Unavailable;
            _lastSampleTickMs = 0;
            _acpiFilter.Reset();
            CloseThermalQueryLocked();
            _thermalInitAttempted = false;
        }
    }

    private static bool TryReadHWiNfo(out CpuThermalSnapshot snapshot)
    {
        snapshot = CpuThermalSnapshot.Unavailable;

        IntPtr hMap = Kernel32Api.OpenFileMappingW(NativeConstants.FILE_MAP_READ, false, HWiNfoMappingName);
        if (hMap == IntPtr.Zero)
            return false;

        try
        {
            IntPtr view = Kernel32Api.MapViewOfFile(hMap, NativeConstants.FILE_MAP_READ, 0, 0, UIntPtr.Zero);
            if (view == IntPtr.Zero)
                return false;

            try
            {
                nuint vqRes = Kernel32Api.VirtualQuery(
                    view,
                    out var mbi,
                    (nuint)sizeof(MEMORY_BASIC_INFORMATION));
                if (vqRes == 0 || mbi.RegionSize == 0)
                    return false;

                ulong regionSize = mbi.RegionSize;
                if (TryParseHWiNfoBuffer((byte*)view, regionSize, out double? pkgTemp, out var coreTemps, out var clusterTemps) &&
                    (pkgTemp.HasValue || coreTemps.Count > 0 || clusterTemps.Count > 0))
                {
                    snapshot = new CpuThermalSnapshot(pkgTemp, coreTemps, "hwinfo", clusterTemps);
                    return true;
                }

                return false;
            }
            finally
            {
                Kernel32Api.UnmapViewOfFile(view);
            }
        }
        finally
        {
            Kernel32Api.CloseHandle(hMap);
        }
    }

    private static bool TryReadAfterburner(out CpuThermalSnapshot snapshot)
    {
        snapshot = CpuThermalSnapshot.Unavailable;

        IntPtr hMap = Kernel32Api.OpenFileMappingW(NativeConstants.FILE_MAP_READ, false, AfterburnerMappingName);
        if (hMap == IntPtr.Zero)
            return false;

        try
        {
            IntPtr view = Kernel32Api.MapViewOfFile(hMap, NativeConstants.FILE_MAP_READ, 0, 0, UIntPtr.Zero);
            if (view == IntPtr.Zero)
                return false;

            try
            {
                nuint vqRes = Kernel32Api.VirtualQuery(
                    view,
                    out var mbi,
                    (nuint)sizeof(MEMORY_BASIC_INFORMATION));
                if (vqRes == 0 || mbi.RegionSize == 0)
                    return false;

                ulong regionSize = mbi.RegionSize;
                if (TryParseAfterburnerBuffer((byte*)view, regionSize, out double? pkgTemp, out var coreTemps) &&
                    (pkgTemp.HasValue || coreTemps.Count > 0))
                {
                    snapshot = new CpuThermalSnapshot(pkgTemp, coreTemps, "afterburner");
                    return true;
                }

                return false;
            }
            finally
            {
                Kernel32Api.UnmapViewOfFile(view);
            }
        }
        finally
        {
            Kernel32Api.CloseHandle(hMap);
        }
    }

    /// <summary>
    /// Pure bounds-checked MSI Afterburner MAHMSharedMemory v2 parser suitable for direct unit testing.
    /// Uses overflow-safe 64-bit arithmetic and steps strictly by dwEntrySize.
    /// </summary>
    public static bool TryParseAfterburnerSharedMemory(
        ReadOnlySpan<byte> buffer,
        out double? packageTempC,
        out Dictionary<int, double> coreTempsC)
    {
        packageTempC = null;
        coreTempsC = new Dictionary<int, double>();

        if (buffer.IsEmpty)
            return false;

        fixed (byte* ptr = buffer)
        {
            return TryParseAfterburnerBuffer(ptr, (ulong)buffer.Length, out packageTempC, out coreTempsC);
        }
    }

    private static bool TryParseAfterburnerBuffer(
        byte* basePtr,
        ulong regionSize,
        out double? packageTempC,
        out Dictionary<int, double> coreTempsC)
    {
        packageTempC = null;
        coreTempsC = new Dictionary<int, double>();

        ulong minHeaderSize = (ulong)sizeof(MAHM_SHARED_MEMORY_HEADER);
        ulong minEntrySize = (ulong)sizeof(MAHM_SHARED_MEMORY_ENTRY);
        if (basePtr == null || regionSize < minHeaderSize)
            return false;

        var header = *(MAHM_SHARED_MEMORY_HEADER*)basePtr;
        if (header.dwSignature != AfterburnerSignature)
            return false;
        if (header.dwVersion < AfterburnerMinVersion)
            return false;

        ulong headerSize = header.dwHeaderSize;
        ulong entryStride = header.dwEntrySize;
        ulong numEntries = header.dwNumEntries;

        if (headerSize < minHeaderSize || headerSize > regionSize)
            return false;
        if (entryStride < minEntrySize || entryStride > 65536UL)
            return false;
        if (numEntries == 0 || numEntries > 4096UL)
            return false;
        if (entryStride > (regionSize - headerSize) / numEntries)
            return false;

        for (ulong i = 0; i < numEntries; i++)
        {
            byte* entryPtr = basePtr + headerSize + i * entryStride;
            var entry = *(MAHM_SHARED_MEMORY_ENTRY*)entryPtr;

            float rawData = entry.data;
            if (!float.IsFinite(rawData) || rawData >= 1e30f)
                continue;

            string name = DecodeFixedCString(entry.szSrcName, 260);
            if (string.IsNullOrEmpty(name))
                continue;

            string units = DecodeFixedCString(entry.szSrcUnits, 260);
            double tempC = units.Contains('F', StringComparison.OrdinalIgnoreCase)
                ? (rawData - 32.0) * 5.0 / 9.0
                : rawData;

            if (!double.IsFinite(tempC) || tempC < -20.0 || tempC > 130.0)
                continue;

            double rounded = Math.Round(tempC, 1);
            if (name.Equals("CPU temperature", StringComparison.OrdinalIgnoreCase))
            {
                packageTempC = rounded;
                continue;
            }

            var cm = AfterburnerCoreTempRegex.Match(name);
            if (cm.Success &&
                int.TryParse(cm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int oneBased) &&
                oneBased >= 1)
            {
                coreTempsC[oneBased - 1] = rounded;
            }
        }

        return packageTempC.HasValue || coreTempsC.Count > 0;
    }

    /// <summary>
    /// Pure bounds-checked HWiNFO v2 shared memory parser suitable for direct unit testing on synthetic buffers.
    /// Uses unsigned 64-bit arithmetic to guard against overflow and steps strictly by dwSizeOfReadingElement.
    /// </summary>
    public static bool TryParseHWiNfoSharedMemory(
        ReadOnlySpan<byte> buffer,
        out double? packageTempC,
        out Dictionary<int, double> coreTempsC)
    {
        return TryParseHWiNfoSharedMemory(buffer, out packageTempC, out coreTempsC, out _) &&
            (packageTempC.HasValue || coreTempsC.Count != 0);
    }

    public static bool TryParseHWiNfoSharedMemory(
        ReadOnlySpan<byte> buffer,
        out double? packageTempC,
        out Dictionary<int, double> coreTempsC,
        out Dictionary<string, double> clusterCoreTempsC)
    {
        packageTempC = null;
        coreTempsC = new Dictionary<int, double>();
        clusterCoreTempsC = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        if (buffer.IsEmpty)
            return false;

        fixed (byte* ptr = buffer)
        {
            return TryParseHWiNfoBuffer(ptr, (ulong)buffer.Length, out packageTempC, out coreTempsC, out clusterCoreTempsC);
        }
    }

    private static bool TryParseHWiNfoBuffer(
        byte* basePtr,
        ulong regionSize,
        out double? packageTempC,
        out Dictionary<int, double> coreTempsC,
        out Dictionary<string, double> clusterCoreTempsC)
    {
        packageTempC = null;
        coreTempsC = new Dictionary<int, double>();
        clusterCoreTempsC = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        ulong headerSize = (ulong)sizeof(HWiNFO_SENSORS_SHARED_MEM2);
        if (basePtr == null || regionSize < headerSize)
            return false;

        var header = *(HWiNFO_SENSORS_SHARED_MEM2*)basePtr;
        if (header.dwSignature != HWiNfoSignature)
            return false;

        ulong readingOffset = header.dwOffsetOfReadingSection;
        ulong readingStride = header.dwSizeOfReadingElement;
        ulong readingCount = header.dwNumReadingElements;

        ulong minReadingSize = (ulong)sizeof(HWiNFO_SENSORS_READING_ELEMENT);
        if (readingStride < minReadingSize || readingStride > 65536UL)
            return false;
        if (readingCount == 0 || readingCount > 65536UL)
            return false;
        if (readingOffset > regionSize)
            return false;
        // Overflow-safe 64-bit bounds check: readingCount * readingStride <= regionSize - readingOffset
        if (readingStride > (regionSize - readingOffset) / readingCount)
            return false;

        // Parse optional sensor names (strictly bounds-checked too)
        var sensorNames = new Dictionary<uint, string>();
        ulong sensorOffset = header.dwOffsetOfSensorSection;
        ulong sensorStride = header.dwSizeOfSensorElement;
        ulong sensorCount = header.dwNumSensorElements;
        ulong minSensorSize = (ulong)sizeof(HWiNFO_SENSORS_SENSOR_ELEMENT);
        if (sensorCount > 0 &&
            sensorCount <= 4096UL &&
            sensorStride >= minSensorSize &&
            sensorStride <= 65536UL &&
            sensorOffset <= regionSize &&
            sensorStride <= (regionSize - sensorOffset) / sensorCount)
        {
            for (ulong s = 0; s < sensorCount; s++)
            {
                byte* sPtr = basePtr + sensorOffset + s * sensorStride;
                var elem = *(HWiNFO_SENSORS_SENSOR_ELEMENT*)sPtr;
                string userS = DecodeFixedCString(elem.szSensorNameUser, 128);
                string origS = DecodeFixedCString(elem.szSensorNameOrig, 128);
                sensorNames[(uint)s] = !string.IsNullOrEmpty(userS) ? userS : origS;
            }
        }

        int pkgPriority = int.MaxValue;
        for (ulong i = 0; i < readingCount; i++)
        {
            byte* elemPtr = basePtr + readingOffset + i * readingStride;
            var reading = *(HWiNFO_SENSORS_READING_ELEMENT*)elemPtr;

            // SENSOR_TYPE_TEMP == 1
            if (reading.tReading != 1)
                continue;

            double rawVal = reading.Value;
            if (!double.IsFinite(rawVal))
                continue;

            string unit = DecodeFixedCString(reading.szUnit, 16);
            double tempC = rawVal;
            if (unit.Contains('F', StringComparison.OrdinalIgnoreCase))
            {
                tempC = (rawVal - 32.0) * 5.0 / 9.0;
            }

            if (tempC < -20.0 || tempC > 130.0)
                continue;

            string sensorName = sensorNames.TryGetValue(reading.dwSensorIndex, out var sn) ? sn : "";
            if (!string.IsNullOrEmpty(sensorName) && IsObviouslyNonCpuSensor(sensorName))
                continue;

            string labelUser = DecodeFixedCString(reading.szLabelUser, 128);
            string labelOrig = DecodeFixedCString(reading.szLabelOrig, 128);
            string label = !string.IsNullOrEmpty(labelOrig) ? labelOrig : labelUser;
            if (string.IsNullOrWhiteSpace(label))
                continue;

            if (label.Contains("Distance to TjMAX", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("GPU", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("DIMM", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Drive", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("SSD", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("NVMe", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("PCH", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("VRM", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int pRank = GetCpuPackageLabelRank(label, sensorName);
            if (pRank < pkgPriority)
            {
                pkgPriority = pRank;
                packageTempC = Math.Round(tempC, 1);
            }

            if (TryExtractCoreIndex(label, out int coreIdx) &&
                !label.Contains("Max", StringComparison.OrdinalIgnoreCase) &&
                !label.Contains("Average", StringComparison.OrdinalIgnoreCase) &&
                !label.Contains("Package", StringComparison.OrdinalIgnoreCase) &&
                !label.Contains("Effective", StringComparison.OrdinalIgnoreCase))
            {
                double rounded = Math.Round(tempC, 1);
                var hm = HybridCoreRegex.Match(label);
                if (hm.Success)
                {
                    // P0, E0 and an unqualified Core 0 are different
                    // identities. Never also publish P0/E0 as Core 0.
                    string cKey = $"{hm.Groups[1].Value.ToUpperInvariant()}{coreIdx}";
                    clusterCoreTempsC.TryAdd(cKey, rounded);
                }
                else coreTempsC.TryAdd(coreIdx, rounded);
            }
        }

        return packageTempC.HasValue || coreTempsC.Count > 0 || clusterCoreTempsC.Count > 0;
    }

    private static bool IsObviouslyNonCpuSensor(string sensorName)
    {
        return sensorName.Contains("GPU", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("GeForce", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("Drive", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("NVMe", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("SSD", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("SMART", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("DIMM", StringComparison.OrdinalIgnoreCase) ||
               sensorName.Contains("SPD", StringComparison.OrdinalIgnoreCase);
    }

    private static int GetCpuPackageLabelRank(string label, string sensorName)
    {
        if (label.Equals("CPU Package", StringComparison.OrdinalIgnoreCase)) return 1;
        if (label.Equals("CPU (Tctl/Tdie)", StringComparison.OrdinalIgnoreCase)) return 2;
        if (label.Equals("Tctl/Tdie", StringComparison.OrdinalIgnoreCase)) return 3;
        if (label.Equals("CPU Die (average)", StringComparison.OrdinalIgnoreCase)) return 4;
        if (label.Equals("CPU CCD1 (Tdie)", StringComparison.OrdinalIgnoreCase)) return 5;
        if (label.Contains("CPU Package", StringComparison.OrdinalIgnoreCase)) return 6;
        if (label.Contains("Package", StringComparison.OrdinalIgnoreCase) &&
            (sensorName.Contains("CPU", StringComparison.OrdinalIgnoreCase) ||
             sensorName.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
             sensorName.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
             sensorName.Contains("DTS", StringComparison.OrdinalIgnoreCase) ||
             sensorName.Contains("Enhanced", StringComparison.OrdinalIgnoreCase)))
        {
            return 7;
        }
        return int.MaxValue;
    }

    private static bool TryExtractCoreIndex(string label, out int coreIdx)
    {
        coreIdx = -1;
        var m = CoreNumberRegex.Match(label);
        if (!m.Success) return false;
        return int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out coreIdx) && coreIdx >= 0;
    }

    private static string DecodeFixedCString(byte* ptr, int maxLen)
    {
        int len = 0;
        while (len < maxLen && ptr[len] != 0) len++;
        if (len == 0) return "";
        return Encoding.UTF8.GetString(ptr, len).Trim();
    }

    private CpuThermalSnapshot ReadAcpiThermalZonesLocked()
    {
        if (!_thermalInitAttempted)
        {
            _thermalInitAttempted = true;
            if (PdhApi.PdhOpenQueryW(null, IntPtr.Zero, out _thermalQuery) == 0)
            {
                _thermalArrayBufSize = 32 * 1024;
                _thermalArrayBuf = Marshal.AllocHGlobal((int)_thermalArrayBufSize);
                if (PdhApi.PdhAddEnglishCounterW(_thermalQuery, @"\Thermal Zone Information(*)\High Precision Temperature", IntPtr.Zero, out _hThermalHighPrec) != 0)
                    _hThermalHighPrec = IntPtr.Zero;
                if (PdhApi.PdhAddEnglishCounterW(_thermalQuery, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out _hThermalStd) != 0)
                    _hThermalStd = IntPtr.Zero;

                if (_hThermalHighPrec == IntPtr.Zero && _hThermalStd == IntPtr.Zero)
                {
                    CloseThermalQueryLocked();
                    return CpuThermalSnapshot.Unavailable;
                }

                PdhApi.PdhCollectQueryData(_thermalQuery);
                _thermalWarmedUp = true;
            }
            else
            {
                _thermalQuery = IntPtr.Zero;
                return CpuThermalSnapshot.Unavailable;
            }
        }

        if (_thermalQuery == IntPtr.Zero || _thermalArrayBuf == IntPtr.Zero)
            return CpuThermalSnapshot.Unavailable;

        if (!_thermalWarmedUp)
        {
            PdhApi.PdhCollectQueryData(_thermalQuery);
            _thermalWarmedUp = true;
        }

        if (PdhApi.PdhCollectQueryData(_thermalQuery) != 0)
            return CpuThermalSnapshot.Unavailable;

        var zoneKelvin = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        if (_hThermalHighPrec != IntPtr.Zero)
        {
            ReadThermalArray(_hThermalHighPrec, (name, raw) =>
            {
                // High Precision Temperature is in tenths of Kelvin (e.g. 3010 -> 301.0K)
                double k = raw > 1000.0 ? raw / 10.0 : raw;
                if (k >= 150.0 && k <= 450.0)
                    zoneKelvin[name] = k;
            });
        }

        if (_hThermalStd != IntPtr.Zero)
        {
            ReadThermalArray(_hThermalStd, (name, raw) =>
            {
                if (zoneKelvin.ContainsKey(name)) return;
                double k = raw > 1000.0 ? raw / 10.0 : raw;
                if (k >= 150.0 && k <= 450.0)
                    zoneKelvin[name] = k;
            });
        }

        double? bestTempC = null;
        foreach (var kv in zoneKelvin)
        {
            if (!_acpiFilter.AcceptSample(kv.Key, kv.Value))
                continue;

            double tempC = kv.Value - 273.15;
            if (tempC >= -20.0 && tempC <= 130.0)
            {
                if (!bestTempC.HasValue || tempC > bestTempC.Value)
                    bestTempC = tempC;
            }
        }

        if (!bestTempC.HasValue)
            return CpuThermalSnapshot.Unavailable;

        // NEVER populate CoreTempsC from ACPI ThermalZone! Only PackageTempC with TempSource = "acpi_zone".
        return new CpuThermalSnapshot(
            PackageTempC: Math.Round(bestTempC.Value, 1),
            CoreTempsC: new Dictionary<int, double>(0),
            TempSource: "acpi_zone");
    }

    private void ReadThermalArray(IntPtr hCounter, Action<string, double> onItem)
    {
        if (hCounter == IntPtr.Zero || _thermalArrayBuf == IntPtr.Zero) return;

        uint bufSize = _thermalArrayBufSize;
        uint itemCount = 0;
        uint status = PdhApi.PdhGetFormattedCounterArrayW(
            hCounter,
            NativeConstants.PDH_FMT_DOUBLE,
            ref bufSize,
            ref itemCount,
            _thermalArrayBuf);

        if (status == NativeConstants.PDH_MORE_DATA && bufSize > _thermalArrayBufSize && bufSize <= 4 * 1024 * 1024)
        {
            uint nextSize = Math.Max(bufSize + 8192, _thermalArrayBufSize * 2);
            _thermalArrayBuf = Marshal.ReAllocHGlobal(_thermalArrayBuf, (IntPtr)nextSize);
            _thermalArrayBufSize = nextSize;
            bufSize = _thermalArrayBufSize;
            itemCount = 0;
            status = PdhApi.PdhGetFormattedCounterArrayW(
                hCounter,
                NativeConstants.PDH_FMT_DOUBLE,
                ref bufSize,
                ref itemCount,
                _thermalArrayBuf);
        }

        if (status != 0 || itemCount == 0) return;
        if (sizeof(PDH_FMT_COUNTERVALUE_ITEM_DOUBLE) != 24) return;

        var items = (PDH_FMT_COUNTERVALUE_ITEM_DOUBLE*)_thermalArrayBuf;
        for (uint i = 0; i < itemCount; i++)
        {
            uint cs = items[i].CStatus;
            if (cs != NativeConstants.PDH_CSTATUS_VALID_DATA && cs != NativeConstants.PDH_CSTATUS_NEW_DATA)
                continue;
            double v = items[i].DoubleValue;
            if (!double.IsFinite(v)) continue;
            string? name = Marshal.PtrToStringUni(items[i].szName);
            if (!string.IsNullOrWhiteSpace(name))
                onItem(name, v);
        }
    }

    private void CloseThermalQueryLocked()
    {
        if (_thermalQuery != IntPtr.Zero)
        {
            PdhApi.PdhCloseQuery(_thermalQuery);
            _thermalQuery = IntPtr.Zero;
            _hThermalHighPrec = IntPtr.Zero;
            _hThermalStd = IntPtr.Zero;
        }
        if (_thermalArrayBuf != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_thermalArrayBuf);
            _thermalArrayBuf = IntPtr.Zero;
            _thermalArrayBufSize = 0;
        }
        _thermalWarmedUp = false;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            CloseThermalQueryLocked();
        }
    }
}
