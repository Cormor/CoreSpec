using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace CoreSpec.Native;

public sealed record StorageDriveTempReading(
    string DriveName,
    double? TempC,
    string TempStatus, // "ok" | "elevation_required" | "unsupported"
    double? WarningTempC = null,
    double? CriticalTempC = null,
    uint? PhysicalDiskIndex = null,
    string PhysicalModel = "");

/// <summary>
/// Zero-driver Windows native storage temperature reader.
/// Maps logical drive letters via IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS (x64 4-byte aligned),
/// then queries \\.\PhysicalDrive{N} via IOCTL_STORAGE_QUERY_PROPERTY:
/// StorageDeviceTemperatureProperty (52) -> fallback StorageAdapterTemperatureProperty (51).
/// Strictly NEVER passes property ID 53 (topology) and NEVER runs in Tier-0 background.
/// </summary>
public sealed unsafe class StorageTemperatureReader
{
    public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = NativeConstants.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS;
    public const uint IOCTL_STORAGE_QUERY_PROPERTY = NativeConstants.IOCTL_STORAGE_QUERY_PROPERTY;
    public const uint StorageDeviceProperty = 0u;
    public const uint StorageAdapterTemperatureProperty = NativeConstants.StorageAdapterTemperatureProperty;
    public const uint StorageDeviceTemperatureProperty = NativeConstants.StorageDeviceTemperatureProperty;
    public const long DefaultThrottleMs = 5000;
    private const long ElevationCooldownMs = 300_000; // 5 minutes
    private static readonly long[] FailureBackoffMs = { 5_000, 30_000, 120_000, 300_000 };

    private static readonly IntPtr InvalidHandleValue = new(-1);

    private readonly record struct FailureBackoffEntry(
        int Attempts,
        long NextRetryTickMs,
        string Status,
        uint? PhysicalDiskIndex = null,
        string PhysicalModel = "");

    private readonly object _lock = new();
    private readonly Func<long> _clockMs;
    private readonly Func<string, (bool Ok, uint DiskNumber, bool AccessDenied)>? _volumeResolver;
    private readonly Func<uint, (double? TempC, string Status, double? WarnC, double? CritC, bool IsPermanentUnsupported)>? _tempQuery;
    private readonly Func<uint, string>? _modelQuery;
    private readonly HashSet<uint> _unsupportedDiskNumbers = new();
    private readonly Dictionary<uint, FailureBackoffEntry> _diskBackoff = new();
    private readonly Dictionary<string, FailureBackoffEntry> _driveBackoff = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, string> _diskModels = new();
    private readonly Dictionary<string, StorageDriveTempReading> _cachedByDrive = new(StringComparer.OrdinalIgnoreCase);
    private long _lastSampleTickMs;

    public StorageTemperatureReader()
        : this(null, null, null, null)
    {
    }

    internal StorageTemperatureReader(
        Func<long>? clockMs,
        Func<string, (bool Ok, uint DiskNumber, bool AccessDenied)>? volumeResolver,
        Func<uint, (double? TempC, string Status, double? WarnC, double? CritC, bool IsPermanentUnsupported)>? tempQuery,
        Func<uint, string>? modelQuery)
    {
        _clockMs = clockMs ?? (static () => Environment.TickCount64);
        _volumeResolver = volumeResolver;
        _tempQuery = tempQuery;
        _modelQuery = modelQuery;
    }

    public IReadOnlyDictionary<string, StorageDriveTempReading> ReadDrives(
        IReadOnlyList<string> driveNames,
        bool forceRefresh = false)
    {
        lock (_lock)
        {
            long now = _clockMs();
            if (!forceRefresh &&
                _lastSampleTickMs > 0 &&
                (now - _lastSampleTickMs) < DefaultThrottleMs &&
                AllRequestedCachedLocked(driveNames))
            {
                return new Dictionary<string, StorageDriveTempReading>(_cachedByDrive, StringComparer.OrdinalIgnoreCase);
            }

            var diskCache = new Dictionary<uint, (double? TempC, string Status, double? WarnC, double? CritC)>();
            var nextMap = new Dictionary<string, StorageDriveTempReading>(driveNames.Count, StringComparer.OrdinalIgnoreCase);

            foreach (string rawDrive in driveNames)
            {
                string drive = NormalizeDriveKey(rawDrive);
                if (string.IsNullOrEmpty(drive))
                    continue;

                var reading = ReadSingleDriveLocked(drive, now, diskCache);
                nextMap[drive] = reading;
            }

            _cachedByDrive.Clear();
            foreach (var kv in nextMap)
                _cachedByDrive[kv.Key] = kv.Value;

            _lastSampleTickMs = now;
            return new Dictionary<string, StorageDriveTempReading>(_cachedByDrive, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void ClearCache()
    {
        lock (_lock)
        {
            _cachedByDrive.Clear();
            _unsupportedDiskNumbers.Clear();
            _diskBackoff.Clear();
            _driveBackoff.Clear();
            _diskModels.Clear();
            _lastSampleTickMs = 0;
        }
    }

    private bool AllRequestedCachedLocked(IReadOnlyList<string> driveNames)
    {
        for (int i = 0; i < driveNames.Count; i++)
        {
            string key = NormalizeDriveKey(driveNames[i]);
            if (!string.IsNullOrEmpty(key) && !_cachedByDrive.ContainsKey(key))
                return false;
        }
        return true;
    }

    private static string NormalizeDriveKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string trimmed = raw.Trim().TrimEnd('\\');
        if (trimmed.Length == 2 && trimmed[1] == ':' && char.IsLetter(trimmed[0]))
            return trimmed.ToUpperInvariant();
        return "";
    }

    private static long ComputeCooldownMs(string status, int prevAttempts, out int nextAttempts)
    {
        nextAttempts = prevAttempts < int.MaxValue ? prevAttempts + 1 : prevAttempts;
        if (string.Equals(status, "elevation_required", StringComparison.Ordinal))
            return ElevationCooldownMs;
        int idx = Math.Clamp(prevAttempts, 0, FailureBackoffMs.Length - 1);
        return FailureBackoffMs[idx];
    }

    private StorageDriveTempReading ReadSingleDriveLocked(
        string drive,
        long now,
        Dictionary<uint, (double? TempC, string Status, double? WarnC, double? CritC)> diskCache)
    {
        if (_driveBackoff.TryGetValue(drive, out var driveFail) && (now - driveFail.NextRetryTickMs) < 0)
        {
            return new StorageDriveTempReading(
                drive, null, driveFail.Status,
                PhysicalDiskIndex: driveFail.PhysicalDiskIndex,
                PhysicalModel: driveFail.PhysicalModel);
        }

        bool resolvedDisk;
        uint diskNumber;
        bool accessDenied;
        if (_volumeResolver != null)
        {
            var r = _volumeResolver(drive);
            resolvedDisk = r.Ok;
            diskNumber = r.DiskNumber;
            accessDenied = r.AccessDenied;
        }
        else
        {
            resolvedDisk = TryGetPhysicalDiskNumber(drive, out diskNumber, out accessDenied);
        }

        if (!resolvedDisk)
        {
            string status = accessDenied ? "elevation_required" : "unsupported";
            int prevAttempts = _driveBackoff.TryGetValue(drive, out var existing) ? existing.Attempts : 0;
            long cooldownMs = ComputeCooldownMs(status, prevAttempts, out int nextAttempts);
            _driveBackoff[drive] = new FailureBackoffEntry(nextAttempts, now + cooldownMs, status);
            return new StorageDriveTempReading(drive, null, status);
        }

        string model = GetOrQueryPhysicalDiskModelLocked(diskNumber);

        if (diskCache.TryGetValue(diskNumber, out var cachedDisk))
        {
            if (cachedDisk.Status == "ok")
                _driveBackoff.Remove(drive);
            else if (_diskBackoff.TryGetValue(diskNumber, out var sharedBackoff))
                _driveBackoff[drive] = sharedBackoff with { PhysicalDiskIndex = diskNumber, PhysicalModel = model };
            return new StorageDriveTempReading(
                drive, cachedDisk.TempC, cachedDisk.Status, cachedDisk.WarnC, cachedDisk.CritC,
                PhysicalDiskIndex: diskNumber, PhysicalModel: model);
        }

        if (_unsupportedDiskNumbers.Contains(diskNumber))
        {
            _driveBackoff.Remove(drive);
            diskCache[diskNumber] = (null, "unsupported", null, null);
            return new StorageDriveTempReading(
                drive, null, "unsupported",
                PhysicalDiskIndex: diskNumber, PhysicalModel: model);
        }

        if (_diskBackoff.TryGetValue(diskNumber, out var diskFail) && (now - diskFail.NextRetryTickMs) < 0)
        {
            _driveBackoff[drive] = diskFail with { PhysicalDiskIndex = diskNumber, PhysicalModel = model };
            diskCache[diskNumber] = (null, diskFail.Status, null, null);
            return new StorageDriveTempReading(
                drive, null, diskFail.Status,
                PhysicalDiskIndex: diskNumber, PhysicalModel: model);
        }

        var queried = _tempQuery != null
            ? _tempQuery(diskNumber)
            : QueryPhysicalDriveTemperature(diskNumber);
        if (queried.Status == "ok")
        {
            _diskBackoff.Remove(diskNumber);
            _driveBackoff.Remove(drive);
        }
        else if (queried.IsPermanentUnsupported)
        {
            _diskBackoff.Remove(diskNumber);
            _driveBackoff.Remove(drive);
            _unsupportedDiskNumbers.Add(diskNumber);
        }
        else
        {
            int prevAttempts = _diskBackoff.TryGetValue(diskNumber, out var existing) ? existing.Attempts : 0;
            long cooldownMs = ComputeCooldownMs(queried.Status, prevAttempts, out int nextAttempts);
            var entry = new FailureBackoffEntry(nextAttempts, now + cooldownMs, queried.Status, diskNumber, model);
            _diskBackoff[diskNumber] = entry;
            _driveBackoff[drive] = entry;
        }

        var result = (queried.TempC, queried.Status, queried.WarnC, queried.CritC);
        diskCache[diskNumber] = result;
        return new StorageDriveTempReading(
            drive, queried.TempC, queried.Status, queried.WarnC, queried.CritC,
            PhysicalDiskIndex: diskNumber, PhysicalModel: model);
    }

    private string GetOrQueryPhysicalDiskModelLocked(uint diskNumber)
    {
        if (_diskModels.TryGetValue(diskNumber, out var cached))
            return cached;

        string model = _modelQuery != null
            ? _modelQuery(diskNumber)
            : QueryPhysicalDriveModel(diskNumber);
        _diskModels[diskNumber] = model;
        return model;
    }

    private static string QueryPhysicalDriveModel(uint diskNumber)
    {
        string physPath = $@"\\.\PhysicalDrive{diskNumber}";
        IntPtr hDisk = Kernel32Api.CreateFileW(
            physPath,
            0, // desiredAccess = 0 works without elevation for StorageDeviceProperty
            NativeConstants.FILE_SHARE_READ | NativeConstants.FILE_SHARE_WRITE,
            IntPtr.Zero,
            NativeConstants.OPEN_EXISTING,
            NativeConstants.FILE_ATTRIBUTE_NORMAL,
            IntPtr.Zero);

        if (!IsValidHandle(hDisk))
            return "";

        try
        {
            var query = new STORAGE_PROPERTY_QUERY
            {
                PropertyId = StorageDeviceProperty,
                QueryType = NativeConstants.PropertyStandardQuery,
                AdditionalParameters = 0
            };

            byte[] outBuf = new byte[1024];
            fixed (byte* pOut = outBuf)
            {
                bool ok = Kernel32Api.DeviceIoControl(
                    hDisk,
                    IOCTL_STORAGE_QUERY_PROPERTY,
                    (IntPtr)(&query),
                    (uint)sizeof(STORAGE_PROPERTY_QUERY),
                    (IntPtr)pOut,
                    (uint)outBuf.Length,
                    out uint bytesReturned,
                    IntPtr.Zero);

                if (!ok)
                    return "";

                return TryParseDeviceDescriptorModel(outBuf, bytesReturned);
            }
        }
        finally
        {
            Kernel32Api.CloseHandle(hDisk);
        }
    }

    /// <summary>
    /// Pure managed parser for STORAGE_DEVICE_DESCRIPTOR (VendorIdOffset @ 12, ProductIdOffset @ 16).
    /// Strictly bounds-checks offsets and collapses whitespace.
    /// </summary>
    public static string TryParseDeviceDescriptorModel(ReadOnlySpan<byte> buffer, uint bytesReturned)
    {
        if (bytesReturned < 36 || bytesReturned > (uint)buffer.Length)
            return "";

        uint declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(4, 4));
        int usableLen = (int)Math.Min(bytesReturned, declaredSize >= 36 ? declaredSize : bytesReturned);
        if (usableLen < 36)
            return "";

        uint vendorOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(12, 4));
        uint productOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(16, 4));

        string vendor = ReadAsciiCStringAt(buffer, usableLen, vendorOffset);
        string product = ReadAsciiCStringAt(buffer, usableLen, productOffset);

        string combined = string.IsNullOrEmpty(vendor)
            ? product
            : (string.IsNullOrEmpty(product) ? vendor : $"{vendor} {product}");
        return CollapseSpaces(combined);
    }

    private static string ReadAsciiCStringAt(ReadOnlySpan<byte> buffer, int usableLen, uint offset)
    {
        if (offset == 0 || offset >= (uint)usableLen)
            return "";
        int start = (int)offset;
        int end = start;
        while (end < usableLen && buffer[end] != 0)
            end++;
        if (end <= start)
            return "";
        return Encoding.ASCII.GetString(buffer.Slice(start, end - start)).Trim();
    }

    private static string CollapseSpaces(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";
        var sb = new StringBuilder(value.Length);
        bool prevSpace = false;
        foreach (char ch in value.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }

    private static bool TryGetPhysicalDiskNumber(string drive, out uint diskNumber, out bool accessDenied)
    {
        diskNumber = 0;
        accessDenied = false;

        string volumePath = $@"\\.\{drive}";
        IntPtr hVol = Kernel32Api.CreateFileW(
            volumePath,
            0,
            NativeConstants.FILE_SHARE_READ | NativeConstants.FILE_SHARE_WRITE,
            IntPtr.Zero,
            NativeConstants.OPEN_EXISTING,
            NativeConstants.FILE_ATTRIBUTE_NORMAL,
            IntPtr.Zero);

        if (!IsValidHandle(hVol))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == NativeConstants.ERROR_ACCESS_DENIED)
            {
                hVol = Kernel32Api.CreateFileW(
                    volumePath,
                    NativeConstants.GENERIC_READ,
                    NativeConstants.FILE_SHARE_READ | NativeConstants.FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    NativeConstants.OPEN_EXISTING,
                    NativeConstants.FILE_ATTRIBUTE_NORMAL,
                    IntPtr.Zero);

                if (!IsValidHandle(hVol))
                {
                    accessDenied = Marshal.GetLastWin32Error() == NativeConstants.ERROR_ACCESS_DENIED;
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        try
        {
            int bufSize = 256;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                byte[] managedBuf = new byte[bufSize];
                fixed (byte* pBuf = managedBuf)
                {
                    bool ok = Kernel32Api.DeviceIoControl(
                        hVol,
                        IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS,
                        IntPtr.Zero,
                        0,
                        (IntPtr)pBuf,
                        (uint)bufSize,
                        out uint bytesReturned,
                        IntPtr.Zero);

                    if (ok)
                    {
                        return TryParseSingleDiskExtent(managedBuf, bytesReturned, out diskNumber, out _);
                    }

                    int err = Marshal.GetLastWin32Error();
                    if (err == NativeConstants.ERROR_MORE_DATA || err == NativeConstants.ERROR_INSUFFICIENT_BUFFER)
                    {
                        bufSize = Math.Min(65536, bufSize * 4);
                        continue;
                    }
                    if (err == NativeConstants.ERROR_ACCESS_DENIED)
                    {
                        accessDenied = true;
                    }
                    return false;
                }
            }
            return false;
        }
        finally
        {
            Kernel32Api.CloseHandle(hVol);
        }
    }

    private static (double? TempC, string Status, double? WarnC, double? CritC, bool IsPermanentUnsupported) QueryPhysicalDriveTemperature(uint diskNumber)
    {
        string physPath = $@"\\.\PhysicalDrive{diskNumber}";

        // Try desiredAccess = 0 first; fallback to GENERIC_READ if ERROR_ACCESS_DENIED (5)
        var firstAttempt = QueryPhysicalDriveWithAccess(physPath, desiredAccess: 0);
        if (firstAttempt.ShouldRetryWithGenericRead)
        {
            var retryAttempt = QueryPhysicalDriveWithAccess(physPath, NativeConstants.GENERIC_READ);
            return (retryAttempt.TempC, retryAttempt.Status, retryAttempt.WarnC, retryAttempt.CritC, retryAttempt.IsPermanentUnsupported);
        }

        return (firstAttempt.TempC, firstAttempt.Status, firstAttempt.WarnC, firstAttempt.CritC, firstAttempt.IsPermanentUnsupported);
    }

    private static (double? TempC, string Status, double? WarnC, double? CritC, bool ShouldRetryWithGenericRead, bool IsPermanentUnsupported)
        QueryPhysicalDriveWithAccess(string physPath, uint desiredAccess)
    {
        IntPtr hDisk = Kernel32Api.CreateFileW(
            physPath,
            desiredAccess,
            NativeConstants.FILE_SHARE_READ | NativeConstants.FILE_SHARE_WRITE,
            IntPtr.Zero,
            NativeConstants.OPEN_EXISTING,
            NativeConstants.FILE_ATTRIBUTE_NORMAL,
            IntPtr.Zero);

        if (!IsValidHandle(hDisk))
        {
            int openErr = Marshal.GetLastWin32Error();
            if (openErr == NativeConstants.ERROR_ACCESS_DENIED)
            {
                return (null, "elevation_required", null, null, desiredAccess == 0, false);
            }
            bool permanentOpen = openErr == NativeConstants.ERROR_NOT_SUPPORTED ||
                                 openErr == NativeConstants.ERROR_INVALID_FUNCTION ||
                                 openErr == NativeConstants.ERROR_INVALID_PARAMETER;
            return (null, "unsupported", null, null, false, permanentOpen);
        }

        try
        {
            // Strictly query DeviceTemperature (52) first, then AdapterTemperature (51). NEVER 53!
            var devRes = QueryStorageTemperatureProperty(hDisk, StorageDeviceTemperatureProperty);
            if (devRes.Ok)
            {
                return (devRes.TempC, "ok", devRes.WarnC, devRes.CritC, false, false);
            }

            if (devRes.AccessDenied)
            {
                return (null, "elevation_required", null, null, desiredAccess == 0, false);
            }

            if (devRes.UnsupportedOrEmpty)
            {
                var adapterRes = QueryStorageTemperatureProperty(hDisk, StorageAdapterTemperatureProperty);
                if (adapterRes.Ok)
                {
                    return (adapterRes.TempC, "ok", adapterRes.WarnC, adapterRes.CritC, false, false);
                }
                if (adapterRes.AccessDenied)
                {
                    return (null, "elevation_required", null, null, desiredAccess == 0, false);
                }
                return (null, "unsupported", null, null, false, adapterRes.UnsupportedOrEmpty);
            }

            return (null, "unsupported", null, null, false, false);
        }
        finally
        {
            Kernel32Api.CloseHandle(hDisk);
        }
    }

    private static (bool Ok, bool AccessDenied, bool UnsupportedOrEmpty, double? TempC, double? WarnC, double? CritC)
        QueryStorageTemperatureProperty(IntPtr hDisk, uint propertyId)
    {
        // Guard against accidental topology property (53)
        if (propertyId != StorageDeviceTemperatureProperty &&
            propertyId != StorageAdapterTemperatureProperty)
        {
            return (false, false, true, null, null, null);
        }

        var query = new STORAGE_PROPERTY_QUERY
        {
            PropertyId = propertyId,
            QueryType = NativeConstants.PropertyStandardQuery,
            AdditionalParameters = 0
        };

        byte[] outBuf = new byte[512];
        fixed (byte* pOut = outBuf)
        {
            bool ok = Kernel32Api.DeviceIoControl(
                hDisk,
                IOCTL_STORAGE_QUERY_PROPERTY,
                (IntPtr)(&query),
                (uint)sizeof(STORAGE_PROPERTY_QUERY),
                (IntPtr)pOut,
                (uint)outBuf.Length,
                out uint bytesReturned,
                IntPtr.Zero);

            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == NativeConstants.ERROR_ACCESS_DENIED)
                    return (false, true, false, null, null, null);

                bool unsupported = err == NativeConstants.ERROR_NOT_SUPPORTED ||
                                   err == NativeConstants.ERROR_INVALID_PARAMETER ||
                                   err == NativeConstants.ERROR_INVALID_FUNCTION;
                return (false, false, unsupported, null, null, null);
            }

            if (TryParseTemperatureDescriptor(outBuf, bytesReturned, out double tempC, out double? warnC, out double? critC))
            {
                return (true, false, false, tempC, warnC, critC);
            }

            return (false, false, true, null, null, null);
        }
    }

    /// <summary>
    /// Pure managed parser for x64 VOLUME_DISK_EXTENTS:
    /// +0 uint NumberOfDiskExtents, +4 uint pad, +8 DISK_EXTENT[0].DiskNumber.
    /// </summary>
    public static bool TryParseVolumeDiskExtents(
        ReadOnlySpan<byte> buffer,
        uint bytesReturned,
        out uint firstDiskNumber,
        out uint extentCount)
    {
        firstDiskNumber = 0;
        extentCount = 0;

        if (bytesReturned < 8 || bytesReturned > (uint)buffer.Length)
            return false;

        extentCount = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(0, 4));
        if (extentCount == 0)
            return false;

        // First DISK_EXTENT starts at offset 8 on x64 and is 24 bytes long -> minimum 32 bytes
        if (bytesReturned < 32)
            return false;

        firstDiskNumber = BinaryPrimitives.ReadUInt32LittleEndian(buffer.Slice(8, 4));
        return true;
    }

    /// <summary>
    /// Resolves a single physical disk index only when the volume has exactly one extent.
    /// Spanned/striped multi-disk volumes return false with isMultiExtent = true so they
    /// are never falsely bound to a single physical disk.
    /// </summary>
    public static bool TryParseSingleDiskExtent(
        ReadOnlySpan<byte> buffer,
        uint bytesReturned,
        out uint diskNumber,
        out bool isMultiExtent)
    {
        diskNumber = 0;
        isMultiExtent = false;

        if (!TryParseVolumeDiskExtents(buffer, bytesReturned, out uint firstDisk, out uint extentCount))
            return false;

        if (extentCount > 1)
        {
            isMultiExtent = true;
            return false;
        }

        diskNumber = firstDisk;
        return true;
    }

    /// <summary>
    /// Pure managed parser for STORAGE_TEMPERATURE_DATA_DESCRIPTOR (24B header + N * 16B STORAGE_TEMPERATURE_INFO).
    /// Strictly validates bytesReturned, infoCount, and temperature range [-20, 120]°C.
    /// </summary>
    public static bool TryParseTemperatureDescriptor(
        ReadOnlySpan<byte> buffer,
        uint bytesReturned,
        out double tempC,
        out double? warningC,
        out double? criticalC)
    {
        tempC = 0;
        warningC = null;
        criticalC = null;

        if (bytesReturned < 24 || bytesReturned > (uint)buffer.Length)
            return false;

        short critRaw = BinaryPrimitives.ReadInt16LittleEndian(buffer.Slice(8, 2));
        short warnRaw = BinaryPrimitives.ReadInt16LittleEndian(buffer.Slice(10, 2));
        ushort infoCount = BinaryPrimitives.ReadUInt16LittleEndian(buffer.Slice(12, 2));

        if (infoCount == 0)
            return false;

        ulong neededBytes = 24UL + (ulong)infoCount * 16UL;
        if (neededBytes > bytesReturned)
            return false;

        bool foundValid = false;
        short chosenTemp = 0;
        for (int i = 0; i < infoCount; i++)
        {
            int itemOffset = 24 + i * 16;
            short t = BinaryPrimitives.ReadInt16LittleEndian(buffer.Slice(itemOffset + 2, 2));
            if (t >= -20 && t <= 120)
            {
                chosenTemp = t;
                foundValid = true;
                break;
            }
        }

        if (!foundValid)
            return false;

        tempC = chosenTemp;
        if (warnRaw > 0 && warnRaw <= 150)
            warningC = warnRaw;
        if (critRaw > 0 && critRaw <= 150)
            criticalC = critRaw;

        return true;
    }

    private static bool IsValidHandle(IntPtr handle) =>
        handle != IntPtr.Zero && handle != InvalidHandleValue;
}
