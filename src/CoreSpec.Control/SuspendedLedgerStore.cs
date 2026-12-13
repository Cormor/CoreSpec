using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Control;

/// <summary>
/// Atomic JSON ledger tracking processes suspended by CoreSpec, keyed strictly by (Pid, CreateTime).
/// Includes mtime-guarded in-memory cache (O(1) zero-scan fast path when empty) and Layer 2 O(K) snapshot reconciliation.
/// </summary>
public sealed class SuspendedLedgerStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private const long CountMtimeThrottleMs = 5000;

    private readonly string _path;
    private readonly object _lock = new();
    private List<SuspendedLedgerEntry>? _cachedEntries;
    private DateTime _cachedLastWriteUtc = DateTime.MinValue;
    private bool _cachedExists;
    private long _lastCountCheckTickMs;
    private long _lastRecordTimestampTicks;

    public SuspendedLedgerStore(string? path = null)
    {
        _path = path ?? CoreSpecPaths.SuspendedLedgerFilePath;
    }

    public string FilePath => _path;

    public int GetCachedCount()
    {
        lock (_lock)
        {
            long now = Environment.TickCount64;
            if (_cachedEntries != null &&
                _lastCountCheckTickMs != 0 &&
                (now - _lastCountCheckTickMs) < CountMtimeThrottleMs)
            {
                return _cachedEntries.Count;
            }

            var list = EnsureCacheLoadedLocked();
            _lastCountCheckTickMs = now;
            return list.Count;
        }
    }

    public IReadOnlyList<SuspendedLedgerEntry> LoadAll()
    {
        lock (_lock)
        {
            return EnsureCacheLoadedLocked().ToList();
        }
    }

    public void RecordSuspended(uint pid, long createTime, string name)
    {
        lock (_lock)
        {
            var list = EnsureCacheLoadedLocked();
            list.RemoveAll(x => x.Pid == pid && x.CreateTime == createTime);
            list.Add(new SuspendedLedgerEntry(pid, createTime, name, DateTimeOffset.Now.ToString("O")));
            _lastRecordTimestampTicks = Stopwatch.GetTimestamp();
            SaveInternal(list);
        }
    }

    public void Remove(uint pid, long createTime)
    {
        lock (_lock)
        {
            var list = EnsureCacheLoadedLocked();
            int removed = list.RemoveAll(x => x.Pid == pid && x.CreateTime == createTime);
            if (removed > 0) SaveInternal(list);
        }
    }

    public IReadOnlyList<SuspendedLedgerEntry> ReconcileAlive(IReadOnlyList<ProcessEntry>? processes, long? snapshotTimestampTicks = null)
    {
        lock (_lock)
        {
            var list = EnsureCacheLoadedLocked();
            if (list.Count == 0) return Array.Empty<SuspendedLedgerEntry>();

            // Empty/null snapshots, or snapshots captured before/at the latest suspend mutation
            // (including pause->resume window before the first fresh scan completes),
            // must NEVER purge the ledger; fall back to a live NT snapshot instead.
            if (processes == null || processes.Count == 0 ||
                (snapshotTimestampTicks.HasValue && (snapshotTimestampTicks.Value <= 0 || snapshotTimestampTicks.Value <= _lastRecordTimestampTicks)))
                return ReconcileAliveFromNtLocked(list);

            var targetMap = new Dictionary<(uint Pid, long CreateTime), bool>(list.Count);
            foreach (var entry in list)
                targetMap[(entry.Pid, entry.CreateTime)] = false;

            for (int i = 0; i < processes.Count; i++)
            {
                var p = processes[i];
                var key = (p.Pid, p.CreateTime);
                if (targetMap.ContainsKey(key) && p.IsSuspended)
                    targetMap[key] = true;
            }

            var alive = new List<SuspendedLedgerEntry>(list.Count);
            bool dirty = false;
            foreach (var entry in list)
            {
                if (targetMap.TryGetValue((entry.Pid, entry.CreateTime), out bool stillSuspended) && stillSuspended)
                    alive.Add(entry);
                else
                    dirty = true;
            }

            if (dirty) SaveInternal(alive);
            return alive;
        }
    }

    public IReadOnlyList<SuspendedLedgerEntry> GetAliveSuspendedEntries(IReadOnlyList<ProcessEntry>? aliveProcesses = null, long? snapshotTimestampTicks = null)
        => ReconcileAlive(aliveProcesses, snapshotTimestampTicks);

    private IReadOnlyList<SuspendedLedgerEntry> ReconcileAliveFromNtLocked(List<SuspendedLedgerEntry> list)
    {
        var alive = new List<SuspendedLedgerEntry>(list.Count);
        bool dirty = false;

        using var reader = new NtSystemSnapshotReader();
        var snapshot = new List<RawProcessRecord>(1024);
        reader.ReadAllProcesses(snapshot, out bool isComplete);
        if (!isComplete)
        {
            return list.ToList();
        }

        var aliveMap = new Dictionary<(uint, long), RawProcessRecord>(snapshot.Count);
        foreach (var r in snapshot) aliveMap[(r.Pid, r.CreateTime)] = r;

        foreach (var entry in list)
        {
            if (aliveMap.TryGetValue((entry.Pid, entry.CreateTime), out var rec) && rec.IsSuspended)
            {
                alive.Add(entry);
            }
            else
            {
                dirty = true;
            }
        }

        if (dirty) SaveInternal(alive);
        return alive;
    }

    private List<SuspendedLedgerEntry> EnsureCacheLoadedLocked()
    {
        try
        {
            bool exists = File.Exists(_path);
            if (!exists)
            {
                _cachedExists = false;
                _cachedLastWriteUtc = DateTime.MinValue;
                _cachedEntries ??= new List<SuspendedLedgerEntry>();
                if (_cachedEntries.Count > 0) _cachedEntries = new List<SuspendedLedgerEntry>();
                _lastCountCheckTickMs = Environment.TickCount64;
                return _cachedEntries;
            }

            DateTime writeUtc = File.GetLastWriteTimeUtc(_path);
            if (_cachedEntries != null && _cachedExists && writeUtc == _cachedLastWriteUtc)
            {
                _lastCountCheckTickMs = Environment.TickCount64;
                return _cachedEntries;
            }

            string json = File.ReadAllText(_path, Encoding.UTF8);
            var items = JsonSerializer.Deserialize<List<SuspendedLedgerEntry>>(json, JsonOpts) ?? new List<SuspendedLedgerEntry>();
            _cachedEntries = items;
            _cachedExists = true;
            _cachedLastWriteUtc = writeUtc;
            _lastCountCheckTickMs = Environment.TickCount64;
            return _cachedEntries;
        }
        catch
        {
            _cachedEntries ??= new List<SuspendedLedgerEntry>();
            return _cachedEntries;
        }
    }

    private void SaveInternal(List<SuspendedLedgerEntry> entries)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(entries, JsonOpts), new UTF8Encoding(false));
            File.Move(tmp, _path, overwrite: true);
            _cachedEntries = new List<SuspendedLedgerEntry>(entries);
            _cachedExists = true;
            _cachedLastWriteUtc = File.GetLastWriteTimeUtc(_path);
            _lastCountCheckTickMs = Environment.TickCount64;
        }
        catch
        {
        }
    }
}
