using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace CoreSpec.Native;

public sealed record StorageDriveTempReading(
    string DriveName,
    double? TempC,
    string TempStatus, // "ok" | "elevation_required" | "unsupported"
    double? WarningTempC = null,
    double? CriticalTempC = null);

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
    public const uint StorageAdapterTemperatureProperty = NativeConstants.StorageAdapterTemperatureProperty;
    public const uint StorageDeviceTemperatureProperty = NativeConstants.StorageDeviceTemperatureProperty;
    public const long DefaultThrottleMs = 5000;

    private static readonly IntPtr InvalidHandleValue = new(-1);

    private readonly object _lock = new();
    private readonly HashSet<uint> _unsupportedDiskNumbers = new();
    private readonly Dictionary<string, StorageDriveTempReading> _cachedByDrive = new(StringComparer.OrdinalIgnoreCase);
    private long _lastSampleTickMs;

    public IReadOnlyDictionary<string, StorageDriveTempReading> ReadDrives(
        IReadOnlyList<string> driveNames,
        bool forceRefresh = false)
    {
        lock (_lock)
        {
            long now = Environment.TickCount64;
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

                var reading = ReadSingleDriveLocked(drive, diskCache);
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

    private StorageDriveTempReading ReadSingleDriveLocked(
        string drive,
        Dictionary<uint, (double? TempC, string Status, double? WarnC, double? CritC)> diskCache)
    {
        if (!TryGetPhysicalDiskNumber(drive, out uint diskNumber, out bool accessDenied))
        {
            return new StorageDriveTempReading(
                drive,
                null,
                accessDenied ? "elevation_required" : "unsupported");
        }

        if (diskCache.TryGetValue(diskNumber, out var cachedDisk))
        {
            return new StorageDriveTempReading(drive, cachedDisk.TempC, cachedDisk.Status, cachedDisk.WarnC, cachedDisk.CritC);
        }

        if (_unsupportedDiskNumbers.Contains(diskNumber))
        {
            diskCache[diskNumber] = (null, "unsupported", null, null);
            return new StorageDriveTempReading(drive, null, "unsupported");
        }

        var queried = QueryPhysicalDriveTemperature(diskNumber);
        if (queried.Status == "unsupported")
        {
            _unsupportedDiskNumbers.Add(diskNumber);
        }

        diskCache[diskNumber] = queried;
        return new StorageDriveTempReading(drive, queried.TempC, queried.Status, queried.WarnC, queried.CritC);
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
                        return TryParseVolumeDiskExtents(managedBuf, bytesReturned, out diskNumber, out _);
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

    private static (double? TempC, string Status, double? WarnC, double? CritC) QueryPhysicalDriveTemperature(uint diskNumber)
    {
        string physPath = $@"\\.\PhysicalDrive{diskNumber}";

        // Try desiredAccess = 0 first; fallback to GENERIC_READ if ERROR_ACCESS_DENIED (5)
        var firstAttempt = QueryPhysicalDriveWithAccess(physPath, desiredAccess: 0);
        if (firstAttempt.ShouldRetryWithGenericRead)
        {
            var retryAttempt = QueryPhysicalDriveWithAccess(physPath, NativeConstants.GENERIC_READ);
            return (retryAttempt.TempC, retryAttempt.Status, retryAttempt.WarnC, retryAttempt.CritC);
        }

        return (firstAttempt.TempC, firstAttempt.Status, firstAttempt.WarnC, firstAttempt.CritC);
    }

    private static (double? TempC, string Status, double? WarnC, double? CritC, bool ShouldRetryWithGenericRead)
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
                return (null, "elevation_required", null, null, desiredAccess == 0);
            }
            return (null, "unsupported", null, null, false);
        }

        try
        {
            // Strictly query DeviceTemperature (52) first, then AdapterTemperature (51). NEVER 53!
            var devRes = QueryStorageTemperatureProperty(hDisk, StorageDeviceTemperatureProperty);
            if (devRes.Ok)
            {
                return (devRes.TempC, "ok", devRes.WarnC, devRes.CritC, false);
            }

            if (devRes.AccessDenied)
            {
                return (null, "elevation_required", null, null, desiredAccess == 0);
            }

            if (devRes.UnsupportedOrEmpty)
            {
                var adapterRes = QueryStorageTemperatureProperty(hDisk, StorageAdapterTemperatureProperty);
                if (adapterRes.Ok)
                {
                    return (adapterRes.TempC, "ok", adapterRes.WarnC, adapterRes.CritC, false);
                }
                if (adapterRes.AccessDenied)
                {
                    return (null, "elevation_required", null, null, desiredAccess == 0);
                }
            }

            return (null, "unsupported", null, null, false);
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
