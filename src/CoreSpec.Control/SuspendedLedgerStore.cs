using System.Text;
using System.Text.Json;
using CoreSpec.Native;

namespace CoreSpec.Control;

/// <summary>
/// Atomic JSON ledger tracking processes suspended by CoreSpec, keyed strictly by (Pid, CreateTime).
/// Enables automatic clean-exit resume and crash-recovery banner resume.
/// </summary>
public sealed class SuspendedLedgerStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _path;
    private readonly object _lock = new();

    public SuspendedLedgerStore(string? path = null)
    {
        _path = path ?? CoreSpecPaths.SuspendedLedgerFilePath;
    }

    public string FilePath => _path;

    public IReadOnlyList<SuspendedLedgerEntry> LoadAll()
    {
        lock (_lock)
        {
            return LoadInternal();
        }
    }

    public void RecordSuspended(uint pid, long createTime, string name)
    {
        lock (_lock)
        {
            var list = LoadInternal();
            list.RemoveAll(x => x.Pid == pid && x.CreateTime == createTime);
            list.Add(new SuspendedLedgerEntry(pid, createTime, name, DateTimeOffset.Now.ToString("O")));
            SaveInternal(list);
        }
    }

    public void Remove(uint pid, long createTime)
    {
        lock (_lock)
        {
            var list = LoadInternal();
            int removed = list.RemoveAll(x => x.Pid == pid && x.CreateTime == createTime);
            if (removed > 0) SaveInternal(list);
        }
    }

    public IReadOnlyList<SuspendedLedgerEntry> GetAliveSuspendedEntries()
    {
        lock (_lock)
        {
            var list = LoadInternal();
            if (list.Count == 0) return Array.Empty<SuspendedLedgerEntry>();

            var alive = new List<SuspendedLedgerEntry>();
            bool dirty = false;

            using var reader = new NtSystemSnapshotReader();
            var snapshot = new List<RawProcessRecord>(1024);
            reader.ReadAllProcesses(snapshot);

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
    }

    private List<SuspendedLedgerEntry> LoadInternal()
    {
        try
        {
            if (File.Exists(_path))
            {
                string json = File.ReadAllText(_path, Encoding.UTF8);
                var items = JsonSerializer.Deserialize<List<SuspendedLedgerEntry>>(json, JsonOpts);
                if (items != null) return items;
            }
        }
        catch
        {
        }
        return new List<SuspendedLedgerEntry>();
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
        }
        catch
        {
        }
    }
}
