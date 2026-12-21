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
            {
                if (!disk.CapacityOnly)
                    return ApplyPhysicalDetails(disk, out var unchanged) ?? disk;
                return disk with
                {
                    Drives = Array.Empty<DiskDriveTelemetry>(),
                    PhysicalDisks = null,
                    CapacityOnly = false
                };
            }

            var rows = new DiskDriveTelemetry[Capacity.Names.Count];
            for (int i = 0; i < rows.Length; i++)
            {
                string name = Capacity.Names[i];
                var cap = Capacity.Drives[name];
                Temperatures.TryGetValue(name, out var temp);
                rows[i] = new DiskDriveTelemetry(
                    name, cap.Label, null, null, null, null, null, null, null,
                    cap.TotalGb, cap.FreeGb, temp?.TempC, temp?.TempStatus ?? "unsupported",
                    temp?.WarningTempC, temp?.CriticalTempC,
                    PhysicalDiskIndex: temp?.PhysicalDiskIndex is uint pi ? (int)pi : null,
                    PhysicalDiskName: temp?.PhysicalModel ?? "");
            }

            var synthPhysical = SynthesizePhysicalFromDrives(rows);
            return disk with { Drives = rows, PhysicalDisks = synthPhysical, CapacityOnly = true };
        }

        DiskDriveTelemetry[]? changed = null;
        for (int i = 0; i < disk.Drives.Count; i++)
        {
            var row = disk.Drives[i];
            Capacity.Drives.TryGetValue(row.Name, out var cap);
            Temperatures.TryGetValue(row.Name, out var temp);
            var label = cap.Label ?? "";
            var status = temp?.TempStatus ?? "unsupported";
            int? physIdx = temp?.PhysicalDiskIndex is uint pi ? (int)pi : null;
            string physModel = temp?.PhysicalModel ?? "";
            if (row.Label == label && row.TotalGb == cap.TotalGb && row.FreeGb == cap.FreeGb &&
                row.TempC == temp?.TempC && row.TempStatus == status &&
                row.TempWarningC == temp?.WarningTempC && row.TempCriticalC == temp?.CriticalTempC &&
                row.PhysicalDiskIndex == physIdx && row.PhysicalDiskName == physModel)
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
                TempCriticalC = temp?.CriticalTempC,
                PhysicalDiskIndex = physIdx,
                PhysicalDiskName = physModel
            };
        }

        var physUpdated = ApplyPhysicalDetails(disk, out _);
        if (changed == null && physUpdated == null)
            return disk;
        return disk with
        {
            Drives = changed ?? disk.Drives,
            PhysicalDisks = physUpdated?.PhysicalDisks ?? disk.PhysicalDisks
        };
    }

    private DiskTelemetry? ApplyPhysicalDetails(DiskTelemetry disk, out bool unchanged)
    {
        unchanged = true;
        var existing = disk.PhysicalDisks;
        if (existing == null || existing.Count == 0)
            return null;

        PhysicalDiskTelemetry[]? changedPhys = null;
        for (int i = 0; i < existing.Count; i++)
        {
            var p = existing[i];
            double totalGb = 0;
            double freeGb = 0;
            string model = "";
            StorageDriveTempReading? chosenTemp = null;

            for (int j = 0; j < p.DriveLetters.Count; j++)
            {
                string drive = p.DriveLetters[j];
                if (Capacity.Drives.TryGetValue(drive, out var cap))
                {
                    totalGb += cap.TotalGb;
                    freeGb += cap.FreeGb;
                }
                if (Temperatures.TryGetValue(drive, out var t))
                {
                    if (string.IsNullOrEmpty(model) && !string.IsNullOrEmpty(t.PhysicalModel))
                        model = t.PhysicalModel;
                    chosenTemp = PickPreferredTemp(chosenTemp, t);
                }
            }

            totalGb = Math.Round(totalGb, 1);
            freeGb = Math.Round(freeGb, 1);
            string tempStatus = chosenTemp?.TempStatus ?? "unsupported";
            double? tempC = chosenTemp?.TempC;
            double? warnC = chosenTemp?.WarningTempC;
            double? critC = chosenTemp?.CriticalTempC;

            if (p.Model == model && p.TotalGb == totalGb && p.FreeGb == freeGb &&
                p.TempC == tempC && p.TempStatus == tempStatus &&
                p.TempWarningC == warnC && p.TempCriticalC == critC)
                continue;

            unchanged = false;
            changedPhys ??= existing.ToArray();
            changedPhys[i] = p with
            {
                Model = model,
                TotalGb = totalGb,
                FreeGb = freeGb,
                TempC = tempC,
                TempStatus = tempStatus,
                TempWarningC = warnC,
                TempCriticalC = critC
            };
        }

        return changedPhys == null ? null : disk with { PhysicalDisks = changedPhys };
    }

    private static StorageDriveTempReading? PickPreferredTemp(StorageDriveTempReading? current, StorageDriveTempReading candidate)
    {
        if (current == null) return candidate;
        static int Rank(string s) => s switch
        {
            "ok" => 0,
            "elevation_required" => 1,
            _ => 2
        };
        return Rank(candidate.TempStatus) < Rank(current.TempStatus) ? candidate : current;
    }

    private static IReadOnlyList<PhysicalDiskTelemetry>? SynthesizePhysicalFromDrives(IReadOnlyList<DiskDriveTelemetry> drives)
    {
        var groups = new SortedDictionary<int, List<DiskDriveTelemetry>>();
        foreach (var d in drives)
        {
            if (!d.PhysicalDiskIndex.HasValue) continue;
            int idx = d.PhysicalDiskIndex.Value;
            if (!groups.TryGetValue(idx, out var list))
                groups[idx] = list = new List<DiskDriveTelemetry>();
            list.Add(d);
        }

        if (groups.Count == 0) return null;

        var result = new List<PhysicalDiskTelemetry>(groups.Count);
        foreach (var kv in groups)
        {
            var ordered = kv.Value.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var letters = ordered.Select(d => d.Name).ToArray();
            string model = ordered.FirstOrDefault(d => !string.IsNullOrEmpty(d.PhysicalDiskName))?.PhysicalDiskName ?? "";
            double totalGb = Math.Round(ordered.Sum(d => d.TotalGb), 1);
            double freeGb = Math.Round(ordered.Sum(d => d.FreeGb), 1);
            var tempRow = ordered.FirstOrDefault(d => d.TempStatus == "ok")
                ?? ordered.FirstOrDefault(d => d.TempStatus == "elevation_required")
                ?? ordered[0];

            result.Add(new PhysicalDiskTelemetry(
                DiskIndex: kv.Key,
                InstanceName: $"{kv.Key} {string.Join(" ", letters)}",
                Model: model,
                DriveLetters: letters,
                ReadMbSec: null,
                WriteMbSec: null,
                ReadIops: null,
                WriteIops: null,
                AvgLatencyMs: null,
                QueueDepth: null,
                ActivePct: null,
                TotalGb: totalGb,
                FreeGb: freeGb,
                TempC: tempRow.TempC,
                TempStatus: tempRow.TempStatus,
                TempWarningC: tempRow.TempWarningC,
                TempCriticalC: tempRow.TempCriticalC));
        }
        return result;
    }
}
