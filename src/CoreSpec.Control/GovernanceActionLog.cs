using System.Text;
using System.Text.Json;

namespace CoreSpec.Control;

/// <summary>Only structured action metadata is recorded. No process command line is requested.</summary>
public sealed class GovernanceActionLog
{
    private const int Capacity = 500;
    private const int MaxBytes = 1024 * 1024;
    private readonly Queue<GovernanceActionEntry> _entries = new(Capacity);
    private readonly object _gate = new();
    private readonly string? _path;
    public int Count { get { lock (_gate) return _entries.Count; } }
    public string? LastWriteError { get; private set; }

    public GovernanceActionLog(string? path = null, bool persist = true)
    {
        if (persist) _path = Path.GetFullPath(path ?? Path.Combine(CoreSpecPaths.LogsDir, "governance-actions.jsonl"));
    }

    private static string Field(string? value, int limit)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var s = value[..Math.Min(value.Length, limit)].Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
        // Reject accidental command strings rather than logging arguments or paths.
        if (s.Contains(".exe ", StringComparison.OrdinalIgnoreCase) || s.Contains('"') ||
            s.Contains(" --") || s.Contains(":\\") || s.Contains("commandline", StringComparison.OrdinalIgnoreCase))
            return "[已省略]";
        return s;
    }

    public GovernanceActionEntry Record(string category, string processName, uint pid, string ruleId,
        string action, string outcome, string detail = "")
    {
        lock (_gate)
        {
            var now = DateTimeOffset.Now;
            var entry = new GovernanceActionEntry(Guid.NewGuid().ToString("N"), now.ToUnixTimeMilliseconds(),
                now.ToString("yyyy-MM-dd HH:mm:ss.fff"), Field(category, 64), Field(processName, 260), pid,
                Field(ruleId, 128), Field(action, 64), Field(outcome, 64), Field(detail, 1024));
            if (_entries.Count == Capacity) _entries.Dequeue();
            _entries.Enqueue(entry);
            if (_path != null)
            {
                try
                {
                    Append(_path, entry);
                    LastWriteError = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    // Losing the optional file sink must not interrupt a recovery action.
                    LastWriteError = ex.GetType().Name;
                }
            }
            return entry;
        }
    }

    private static void Append(string path, GovernanceActionEntry entry)
    {
        byte[] line = JsonSerializer.SerializeToUtf8Bytes(entry, GovernanceFile.Json);
        if (line.Length + 1 > MaxBytes) throw new IOException("治理日志条目过长。");
        GovernanceFile.Guard(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var current = new FileInfo(path);
        if (current.Exists && current.Length + line.Length + 1 > MaxBytes)
        {
            var previous = path + ".1";
            GovernanceFile.Guard(previous);
            GovernanceFile.Guard(path);
            if (current.Length > MaxBytes) throw new IOException("已有日志超出大小限制。");
            File.Move(path, previous, overwrite: true);
        }
        GovernanceFile.Guard(path);
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        if (stream.Length + line.Length + 1 > MaxBytes) throw new IOException("日志文件已被其他写入者修改。");
        stream.Write(line);
        stream.WriteByte((byte)'\n');
    }

    public IReadOnlyList<GovernanceActionEntry> Query(string? category = null, string? search = null, int limit = Capacity)
    {
        lock (_gate)
        {
            var items = _entries.Reverse();
            if (!string.IsNullOrWhiteSpace(category) && !category.Equals("all", StringComparison.OrdinalIgnoreCase))
                items = items.Where(x => x.Category.Equals(category.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(search))
                items = items.Where(x => Format(x).Contains(search.Trim(), StringComparison.OrdinalIgnoreCase));
            return items.Take(Math.Clamp(limit, 0, Capacity)).ToArray();
        }
    }

    private static string Format(GovernanceActionEntry x) =>
        $"{x.TimeLabel}\t{x.Category}\t{x.ProcessName}\t{x.Pid}\t{x.RuleId}\t{x.Action}\t{x.Outcome}\t{x.Detail}";

    public string ExportText()
    {
        lock (_gate)
        {
            var text = new StringBuilder();
            foreach (var entry in _entries) text.AppendLine(Format(entry));
            return text.ToString();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (_path != null)
            {
                GovernanceFile.Guard(_path);
                GovernanceFile.Guard(_path + ".1");
                if (Directory.Exists(Path.GetDirectoryName(_path)))
                {
                    File.Delete(_path);
                    File.Delete(_path + ".1");
                }
            }
            _entries.Clear();
            LastWriteError = null;
        }
    }
}
