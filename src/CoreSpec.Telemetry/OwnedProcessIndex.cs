using CoreSpec.Native;

namespace CoreSpec.Telemetry;

// Each WebView registration has its own lifetime. Bind only an observed
// creation time; a later process reusing this PID is not the registered root.
internal sealed class WebViewRegistration
{
    public uint Pid { get; }
    private long _created;

    public WebViewRegistration(uint pid) => Pid = pid;

    public bool Matches(uint pid, long created)
    {
        if (Pid == 0 || pid != Pid) return false;
        long known = Volatile.Read(ref _created);
        return known == 0 || created == known;
    }

    public bool Bind(long created)
    {
        if (created <= 0) return false;
        long known = Interlocked.CompareExchange(ref _created, created, 0);
        return known == 0 || created == known;
    }
}

// Scan-local scratch space. The renderer or utility can be several hops below
// the browser and can be enumerated before its parent. Walk the actual edges;
// launching a separate program from the host never makes it part of this tree.
internal sealed class OwnedProcessIndex
{
    private readonly HashSet<uint> _owned = new();
    private readonly Dictionary<uint, int> _firstChild = new();
    private readonly Stack<(uint Pid, long Created)> _pending = new();
    private int[] _nextSibling = Array.Empty<int>();

    public IReadOnlySet<uint> Refresh(List<RawProcessRecord> processes, uint hostPid, uint browserPid) =>
        Refresh(processes, hostPid, new WebViewRegistration(browserPid));

    // The usual path uses the existing scan buffer. A late registration
    // replays only its already published rows with independent scratch space.
    public IReadOnlySet<uint> Refresh(List<RawProcessRecord> processes, uint hostPid, WebViewRegistration browser) =>
        Refresh(hostPid, browser, processes, null);

    private IReadOnlySet<uint> Refresh(uint hostPid, WebViewRegistration browser,
        List<RawProcessRecord>? raw, IReadOnlyList<ProcessEntry>? rows)
    {
        (uint Pid, uint ParentPid, long CreateTime) At(int i)
        {
            if (raw != null)
            {
                var item = raw[i];
                return (item.Pid, item.ParentPid, item.CreateTime);
            }
            var row = rows![i];
            return (row.Pid, row.ParentPid, row.CreateTime);
        }

        uint browserPid = browser.Pid;
        _owned.Clear();
        _owned.Add(hostPid);
        if (browserPid == 0 || !_owned.Add(browserPid)) return _owned;

        _firstChild.Clear();
        _pending.Clear();
        int count = raw?.Count ?? rows!.Count;
        if (_nextSibling.Length < count)
            _nextSibling = new int[Math.Max(count, _nextSibling.Length * 2)];
        long browserCreated = 0;
        for (int i = 0; i < count; i++)
        {
            var row = At(i);
            if (row.Pid == browserPid) browserCreated = row.CreateTime;
            uint parent = row.ParentPid;
            _nextSibling[i] = _firstChild.GetValueOrDefault(parent, -1);
            _firstChild[parent] = i;
        }

        if (browserCreated <= 0) return _owned;
        // A frozen/in-flight frame may predate this registration. Its CT
        // validates edges in this frame only. Bind the root's lifetime on
        // the first full scan that actually started under this registration.
        bool sameRoot = raw == null ? browser.Matches(browserPid, browserCreated) : browser.Bind(browserCreated);
        if (!sameRoot)
        {
            _owned.Remove(browserPid);
            return _owned;
        }
        _pending.Push((browserPid, browserCreated));
        while (_pending.TryPop(out var root))
        {
            for (int i = _firstChild.GetValueOrDefault(root.Pid, -1); i >= 0; i = _nextSibling[i])
            {
                var child = At(i);
                // Windows retains a numeric parent PID after that parent exits.
                if (child.CreateTime < root.Created) continue;
                if (child.Pid != 0 && _owned.Add(child.Pid))
                    _pending.Push((child.Pid, child.CreateTime));
            }
        }
        return _owned;
    }

    public static IReadOnlyList<ProcessEntry> Adopt(IReadOnlyList<ProcessEntry> rows, uint hostPid, WebViewRegistration browser)
    {
        if (browser.Pid == 0 || rows.Count == 0) return rows;
        var owned = new OwnedProcessIndex().Refresh(hostPid, browser, null, rows);
        ProcessEntry[]? updated = null;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.IsSelfOrOwned || !owned.Contains(row.Pid)) continue;
            updated ??= rows.ToArray();
            updated[i] = row with { IsSelfOrOwned = true, RiskLevel = "L3" };
        }
        return updated == null ? rows : Array.AsReadOnly(updated);
    }

    public static IReadOnlySet<uint> ControlIds(IReadOnlyList<ProcessEntry> rows, uint hostPid,
        WebViewRegistration browser, uint workerPid)
    {
        var ids = new HashSet<uint> { hostPid };
        if (workerPid != 0) ids.Add(workerPid);
        bool root = browser.Pid != 0;
        foreach (var row in rows)
        {
            if (row.Pid == browser.Pid) root = browser.Matches(row.Pid, row.CreateTime);
            if (row.IsSelfOrOwned) ids.Add(row.Pid);
        }
        if (root) ids.Add(browser.Pid);
        return ids;
    }
}
