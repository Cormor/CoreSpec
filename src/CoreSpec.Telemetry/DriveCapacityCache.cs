using CoreSpec.Native;
using System.Diagnostics;

namespace CoreSpec.Telemetry;

internal readonly record struct DriveCapacity(string Label, double TotalGb, double FreeGb);

/// <summary>
/// Used only on the hardware page's slow disk lane and initial preview.
/// The gate is private: the UI, fast counters and Dispose never wait for a volume.
/// Empty and failed reads are samples too, not a reason to poll every tick.
/// </summary>
internal sealed class DriveCapacityCache
{
    private readonly object _gate = new();
    private readonly Func<IReadOnlyDictionary<string, DriveCapacity>> _read;
    private long _nextRead;
    private Snapshot _last = Snapshot.Empty;

    internal sealed class Snapshot
    {
        internal static readonly Snapshot Empty = new(new Dictionary<string, DriveCapacity>(0));
        internal IReadOnlyDictionary<string, DriveCapacity> Drives { get; }
        internal IReadOnlyList<string> Names { get; }

        internal Snapshot(IReadOnlyDictionary<string, DriveCapacity> drives)
        {
            Drives = drives;
            Names = drives.Keys.ToArray();
        }
    }

    internal DriveCapacityCache(Func<IReadOnlyDictionary<string, DriveCapacity>>? read = null)
        => _read = read ?? ReadFixedDrives;

    internal Snapshot Read(long tickMs)
    {
        lock (_gate)
        {
            if (tickMs < _nextRead) return _last;
            _nextRead = tickMs + 30_000;
            try
            {
                _last = new Snapshot(_read());
            }
            catch (Exception ex) when (IsVolumeFailure(ex))
            {
                Trace.TraceWarning("Drive enumeration: {0}", ex.GetType().Name);
                _last = Snapshot.Empty;
            }
            return _last;
        }
    }

    private static bool IsVolumeFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    private static IReadOnlyDictionary<string, DriveCapacity> ReadFixedDrives()
    {
        const double GiB = 1024.0 * 1024.0 * 1024.0;
        var next = new Dictionary<string, DriveCapacity>(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var total = drive.TotalSize;
                var free = drive.AvailableFreeSpace;
                if (total <= 0 || free < 0 || free > total) continue;
                string label;
                try { label = drive.VolumeLabel; }
                catch (Exception ex) when (IsVolumeFailure(ex)) { label = ""; }
                next[drive.Name.TrimEnd('\\')] = new DriveCapacity(label,
                    Math.Round(total / GiB, 1), Math.Round(free / GiB, 1));
            }
            catch (Exception ex) when (IsVolumeFailure(ex))
            {
                // One unavailable/locked volume must not hide the other drives.
                Trace.TraceWarning("Drive capacity: {0}", ex.GetType().Name);
            }
        }
        return next;
    }
}

internal sealed record DiskDetails(
    DriveCapacityCache.Snapshot Capacity,
    IReadOnlyDictionary<string, StorageDriveTempReading> Temperatures)
{
    internal static readonly DiskDetails Empty = new(DriveCapacityCache.Snapshot.Empty,
        new Dictionary<string, StorageDriveTempReading>(0));

    // Called both at capture and at projection (also for the paused preview).
    // Reuse rows already carrying this reading; never mutate a history frame.
    internal DiskTelemetry Apply(DiskTelemetry disk)
    {
        if (disk.CapacityOnly || (disk.Drives.Count == 0 && !disk.TotalReadMbSec.HasValue && !disk.TotalWriteMbSec.HasValue))
        {
            // No PDH instances. Do not attach a stale volume to a later
            // partial scan or let a preview row outlive the hardware page.
            if (Capacity.Names.Count == 0)
                return disk.CapacityOnly
                    ? disk with { Drives = Array.Empty<DiskDriveTelemetry>(), CapacityOnly = false }
                    : disk;
            var rows = new DiskDriveTelemetry[Capacity.Names.Count];
            for (int i = 0; i < rows.Length; i++)
            {
                string name = Capacity.Names[i];
                var cap = Capacity.Drives[name];
                Temperatures.TryGetValue(name, out var temp);
                rows[i] = new DiskDriveTelemetry(name, cap.Label, null, null, null, null, null, null, null,
                    cap.TotalGb, cap.FreeGb, temp?.TempC, temp?.TempStatus ?? "unsupported",
                    temp?.WarningTempC, temp?.CriticalTempC);
            }
            return disk with { Drives = rows, CapacityOnly = true };
        }
        DiskDriveTelemetry[]? changed = null;
        for (int i = 0; i < disk.Drives.Count; i++)
        {
            var row = disk.Drives[i];
            Capacity.Drives.TryGetValue(row.Name, out var cap);
            Temperatures.TryGetValue(row.Name, out var temp);
            var label = cap.Label ?? "";
            var status = temp?.TempStatus ?? "unsupported";
            if (row.Label == label && row.TotalGb == cap.TotalGb && row.FreeGb == cap.FreeGb &&
                row.TempC == temp?.TempC && row.TempStatus == status &&
                row.TempWarningC == temp?.WarningTempC && row.TempCriticalC == temp?.CriticalTempC)
                continue;
            changed ??= disk.Drives.ToArray();
            changed[i] = row with
            {
                Label = label,
                TotalGb = cap.TotalGb,
                FreeGb = cap.FreeGb,
                TempC = temp?.TempC,
                TempStatus = status,
                TempWarningC = temp?.WarningTempC,
                TempCriticalC = temp?.CriticalTempC
            };
        }
        return changed == null ? disk : disk with { Drives = changed };
    }
}
