using System.Globalization;

namespace CoreSpec.Telemetry;

/// <summary>
/// Wall-clock process projection stabilizer & 27-column deterministic sorter.
/// All hysteresis and grace durations are measured in wall-clock milliseconds
/// (immune to 1s/2s/5s sample interval changes).
/// </summary>
public sealed class ProcessProjectionStabilizer
{
    public const long CoreFilterHysteresisMs = 3000;
    public const long AutoSortLeadHysteresisMs = 1800;
    public const long GraceLeavingDurationMs = 2500;
    private const long TerminatedMemoryDurationMs = 30_000;

    private readonly Func<long> _clockMs;
    private readonly object _lock = new();

    private FilterFingerprint _lastFingerprint;
    private bool _hasFingerprint;

    private readonly Dictionary<string, long> _coreFilterLastActiveMs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _graceLeavingSinceMs = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Challenger, string Incumbent), long> _challengerLeadSinceMs = new();
    private readonly Dictionary<string, long> _terminatedKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, long> _terminatedPids = new();
    private readonly Dictionary<string, ProcessEntry> _lastKnownEntries = new(StringComparer.Ordinal);
    private List<string> _prevVisibleKeys = new();

    public ProcessProjectionStabilizer(Func<long>? clockMs = null)
    {
        _clockMs = clockMs ?? (() => Environment.TickCount64);
    }

    public void NotifyProcessTerminated(uint pid, long createTime)
    {
        lock (_lock)
        {
            long now = _clockMs();
            if (createTime != 0)
            {
                string key = $"{pid}:{createTime}";
                _terminatedKeys[key] = now;
                _graceLeavingSinceMs.Remove(key);
                _lastKnownEntries.Remove(key);
            }
            else
            {
                _terminatedPids[pid] = now;
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            ResetLocked();
        }
    }

    public (List<ProcessEntry> Selected, TailSummary Tail) Project(
        IReadOnlyList<ProcessEntry> all,
        TelemetryViewFilterSnapshot filter,
        bool isReplay = false)
    {
        lock (_lock)
        {
            long now = _clockMs();
            PruneTerminatedLocked(now);

            string normCluster = (filter.ClusterFilter ?? "").Trim();
            if (normCluster.Equals("all", StringComparison.OrdinalIgnoreCase)) normCluster = "";

            var fp = new FilterFingerprint(
                filter.Category ?? "all",
                (filter.Search ?? "").Trim(),
                normCluster,
                filter.CoreFilterIndex,
                NormalizeSortBy(filter.SortBy),
                filter.SortDesc);

            if (isReplay || filter.ResetStabilizer || !_hasFingerprint || !fp.Equals(_lastFingerprint))
            {
                ResetLocked();
                _lastFingerprint = fp;
                _hasFingerprint = !isReplay;
            }

            var allByKey = new Dictionary<string, ProcessEntry>(all.Count, StringComparer.Ordinal);
            foreach (var p in all)
            {
                allByKey[p.Key] = p;
                if (!IsTerminatedLocked(p.Key, p.Pid))
                {
                    _lastKnownEntries[p.Key] = p;
                }
            }

            // 1. Filter (Category + Search + Core/Cluster with wall-clock 3000ms hysteresis & AffinityMask != 0 guard)
            var matched = FilterProcessesLocked(all, filter, now, isReplay);

            // 2. Sort all 27 columns with deterministic tie-breakers (fallback to cpu desc in REPLAY for unstored metadata columns)
            bool fallbackReplaySort = isReplay && IsReplayUnsupportedSortColumn(fp.SortBy);
            var matchedOrdered = (fallbackReplaySort
                ? SortProcesses(matched, "cpu", sortDesc: true)
                : SortProcesses(matched, fp.SortBy, fp.SortDesc)).ToList();
            int filteredMatchedCount = matchedOrdered.Count;

            bool isHoverLocked = !isReplay && filter.PinnedKeys is { Count: > 0 };

            // 3. Apply AUTO numeric light hysteresis when not hover-locked and not replaying
            if (!isHoverLocked && !isReplay && _prevVisibleKeys.Count > 0 && TryGetNumericSortMetric(fp.SortBy, out double epsilon))
            {
                matchedOrdered = ApplyAutoHysteresisLocked(matchedOrdered, fp.SortBy, fp.SortDesc, epsilon, now);
            }
            else
            {
                _challengerLeadSinceMs.Clear();
            }

            var matchedByKey = new Dictionary<string, ProcessEntry>(matchedOrdered.Count, StringComparer.Ordinal);
            foreach (var p in matchedOrdered)
            {
                matchedByKey[p.Key] = p;
                _graceLeavingSinceMs.Remove(p.Key);
            }

            int maxRows = Math.Clamp(filter.MaxRows, 20, 200);
            var selected = new List<ProcessEntry>(Math.Min(maxRows + 32, Math.Max(matchedOrdered.Count, 16)));
            var included = new HashSet<string>(StringComparer.Ordinal);

            if (isHoverLocked)
            {
                // HOVER_LOCKED: preserve ALL pinned keys in order (alive -> normal/pinned_hold/grace_leaving; exited -> grace_exited unless actively terminated)
                foreach (var key in filter.PinnedKeys)
                {
                    if (string.IsNullOrEmpty(key) || !included.Add(key)) continue;

                    if (allByKey.TryGetValue(key, out var liveProc))
                    {
                        if (IsTerminatedLocked(key, liveProc.Pid))
                        {
                            included.Remove(key);
                            continue;
                        }

                        if (matchedByKey.ContainsKey(key))
                        {
                            selected.Add(liveProc with { RowState = "pinned_hold" });
                        }
                        else
                        {
                            _graceLeavingSinceMs.TryAdd(key, now);
                            selected.Add(liveProc with { RowState = "grace_leaving" });
                        }
                    }
                    else if (_lastKnownEntries.TryGetValue(key, out var lastKnown) && !IsTerminatedLocked(key, lastKnown.Pid))
                    {
                        // grace_exited ONLY enabled in HOVER_LOCKED
                        selected.Add(lastKnown with
                        {
                            RowState = "grace_exited",
                            CpuPct = 0,
                            CpuUtilityPct = 0,
                            EquivCores = 0,
                            IoReadMbSec = 0,
                            IoWriteMbSec = 0,
                            NetDownBytesSec = 0,
                            NetUpBytesSec = 0,
                            NetTotalBytesSec = 0,
                            NetLoopbackBytesSec = 0
                        });
                    }
                    else
                    {
                        included.Remove(key);
                    }
                }

                // Append remaining top matched rows up to maxRows
                foreach (var p in matchedOrdered)
                {
                    if (selected.Count >= maxRows) break;
                    if (included.Add(p.Key))
                    {
                        selected.Add(p with { RowState = "normal" });
                    }
                }
            }
            else
            {
                // AUTO mode (or REPLAY)
                foreach (var p in matchedOrdered)
                {
                    if (selected.Count < maxRows)
                    {
                        selected.Add(p with { RowState = "normal" });
                        included.Add(p.Key);
                    }
                    else if (!string.IsNullOrEmpty(filter.SelectedKey) && p.Key == filter.SelectedKey && included.Add(p.Key))
                    {
                        selected.Add(p with { RowState = "normal" });
                    }
                }

                // Retain grace_leaving rows for 2500ms wall-clock (alive in OS, temporarily left filter; NEVER retain exited in AUTO!)
                if (!isReplay)
                {
                    foreach (var prevKey in _prevVisibleKeys)
                    {
                        if (included.Contains(prevKey)) continue;
                        if (!allByKey.TryGetValue(prevKey, out var liveProc))
                        {
                            // Exited process: AUTO mode never retains grace_exited
                            _graceLeavingSinceMs.Remove(prevKey);
                            continue;
                        }

                        if (IsTerminatedLocked(prevKey, liveProc.Pid))
                        {
                            _graceLeavingSinceMs.Remove(prevKey);
                            continue;
                        }

                        if (!_graceLeavingSinceMs.TryGetValue(prevKey, out long sinceMs))
                        {
                            sinceMs = now;
                            _graceLeavingSinceMs[prevKey] = sinceMs;
                        }

                        if (now - sinceMs <= GraceLeavingDurationMs)
                        {
                            selected.Add(liveProc with { RowState = "grace_leaving" });
                            included.Add(prevKey);
                        }
                        else
                        {
                            _graceLeavingSinceMs.Remove(prevKey);
                        }
                    }
                }
            }

            if (!isReplay)
            {
                _prevVisibleKeys = selected.Select(p => p.Key).ToList();
                PruneLastKnownLocked(allByKey, included);
            }

            // 4. TailSummary strictly counts ONLY omitted items from matchedOrdered (not all OS processes)
            int tailCount = 0;
            double tailCpu = 0, tailCores = 0, tailWs = 0, tailWorkingSet = 0, tailCommit = 0;
            double tailR = 0, tailW = 0, tailNetDown = 0, tailNetUp = 0, tailNetLoop = 0;
            int tailThreads = 0, tailHandles = 0, tailConns = 0;

            foreach (var p in matchedOrdered)
            {
                if (included.Contains(p.Key)) continue;
                tailCount++;
                tailCpu += p.CpuPct;
                tailCores += p.EquivCores;
                tailWs += p.PrivateWsMb;
                tailWorkingSet += p.WorkingSetMb;
                tailCommit += p.CommitMb;
                tailR += p.IoReadMbSec;
                tailW += p.IoWriteMbSec;
                tailNetDown += p.NetDownBytesSec;
                tailNetUp += p.NetUpBytesSec;
                tailNetLoop += p.NetLoopbackBytesSec;
                tailThreads += (int)p.Threads;
                tailHandles += (int)p.Handles;
                tailConns += p.ActiveConnections;
            }

            var tail = new TailSummary(
                ProcessCount: tailCount,
                CpuPct: Math.Round(tailCpu, 2),
                EquivCores: Math.Round(tailCores, 2),
                PrivateWsMb: Math.Round(tailWs, 1),
                CommitMb: Math.Round(tailCommit, 1),
                IoReadMbSec: Math.Round(tailR, 2),
                IoWriteMbSec: Math.Round(tailW, 2),
                FilteredMatchedCount: filteredMatchedCount,
                NetDownBytesSec: Math.Round(tailNetDown, 1),
                NetUpBytesSec: Math.Round(tailNetUp, 1),
                NetLoopbackBytesSec: Math.Round(tailNetLoop, 1),
                WorkingSetMb: Math.Round(tailWorkingSet, 1),
                Threads: tailThreads,
                Handles: tailHandles,
                ActiveConnections: tailConns);

            return (selected, tail);
        }
    }

    public static IOrderedEnumerable<ProcessEntry> SortProcesses(
        IEnumerable<ProcessEntry> source,
        string? sortBy,
        bool sortDesc)
    {
        string key = NormalizeSortBy(sortBy);

        IOrderedEnumerable<ProcessEntry> primary = (key, sortDesc) switch
        {
            ("name", true) => source.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase),
            ("name", false) => source.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),

            ("pid", true) => source.OrderByDescending(p => p.Pid),
            ("pid", false) => source.OrderBy(p => p.Pid),

            ("ppid", true) => source.OrderByDescending(p => p.ParentPid),
            ("ppid", false) => source.OrderBy(p => p.ParentPid),

            ("cpu", true) => source.OrderByDescending(p => p.CpuPct),
            ("cpu", false) => source.OrderBy(p => p.CpuPct),

            ("cpuUtil", true) => source.OrderByDescending(p => p.CpuUtilityPct),
            ("cpuUtil", false) => source.OrderBy(p => p.CpuUtilityPct),

            ("spark", true) => source.OrderByDescending(GetSparkPeak),
            ("spark", false) => source.OrderBy(GetSparkPeak),

            ("mem", true) => source.OrderByDescending(p => p.PrivateWsMb),
            ("mem", false) => source.OrderBy(p => p.PrivateWsMb),

            ("workingSet", true) => source.OrderByDescending(p => p.WorkingSetMb),
            ("workingSet", false) => source.OrderBy(p => p.WorkingSetMb),

            ("commit", true) => source.OrderByDescending(p => p.CommitMb),
            ("commit", false) => source.OrderBy(p => p.CommitMb),

            ("commitRatio", true) => source.OrderByDescending(p => p.CommitRatio),
            ("commitRatio", false) => source.OrderBy(p => p.CommitRatio),

            ("disk", true) => source.OrderByDescending(p => p.IoReadMbSec + p.IoWriteMbSec),
            ("disk", false) => source.OrderBy(p => p.IoReadMbSec + p.IoWriteMbSec),

            ("ioRead", true) => source.OrderByDescending(p => p.IoReadMbSec),
            ("ioRead", false) => source.OrderBy(p => p.IoReadMbSec),

            ("ioWrite", true) => source.OrderByDescending(p => p.IoWriteMbSec),
            ("ioWrite", false) => source.OrderBy(p => p.IoWriteMbSec),

            ("netTotal", true) => source.OrderByDescending(p => p.NetTotalBytesSec),
            ("netTotal", false) => source.OrderBy(p => p.NetTotalBytesSec),

            ("netDown", true) => source.OrderByDescending(p => p.NetDownBytesSec),
            ("netDown", false) => source.OrderBy(p => p.NetDownBytesSec),

            ("netUp", true) => source.OrderByDescending(p => p.NetUpBytesSec),
            ("netUp", false) => source.OrderBy(p => p.NetUpBytesSec),

            ("netLoopback", true) => source.OrderByDescending(p => p.NetLoopbackBytesSec),
            ("netLoopback", false) => source.OrderBy(p => p.NetLoopbackBytesSec),

            ("netConns", true) => source.OrderByDescending(p => p.ActiveConnections),
            ("netConns", false) => source.OrderBy(p => p.ActiveConnections),

            ("threads", true) => source.OrderByDescending(p => p.Threads),
            ("threads", false) => source.OrderBy(p => p.Threads),

            ("handles", true) => source.OrderByDescending(p => p.Handles),
            ("handles", false) => source.OrderBy(p => p.Handles),

            ("status", true) => source.OrderByDescending(GetStatusRank),
            ("status", false) => source.OrderBy(GetStatusRank),

            ("risk", true) => source.OrderByDescending(GetRiskRank),
            ("risk", false) => source.OrderBy(GetRiskRank),

            ("priority", true) => source.OrderByDescending(p => p.BasePriority),
            ("priority", false) => source.OrderBy(p => p.BasePriority),

            ("startTime", true) => source.OrderByDescending(p => p.CreateTime),
            ("startTime", false) => source.OrderBy(p => p.CreateTime),

            ("publisher", true) => source.OrderByDescending(p => p.Publisher, StringComparer.OrdinalIgnoreCase),
            ("publisher", false) => source.OrderBy(p => p.Publisher, StringComparer.OrdinalIgnoreCase),

            ("services", true) => source.OrderByDescending(p => p.ServicesSummary, StringComparer.OrdinalIgnoreCase),
            ("services", false) => source.OrderBy(p => p.ServicesSummary, StringComparer.OrdinalIgnoreCase),

            ("exePath", true) => source.OrderByDescending(p => p.ExePath, StringComparer.OrdinalIgnoreCase),
            ("exePath", false) => source.OrderBy(p => p.ExePath, StringComparer.OrdinalIgnoreCase),

            _ => sortDesc
                ? source.OrderByDescending(p => p.CpuPct)
                : source.OrderBy(p => p.CpuPct)
        };

        return primary
            .ThenByDescending(p => p.CpuPct)
            .ThenBy(p => p.Pid)
            .ThenBy(p => p.CreateTime);
    }

    public static string NormalizeSortBy(string? sortBy)
    {
        if (string.IsNullOrWhiteSpace(sortBy)) return "cpu";
        return sortBy.Trim() switch
        {
            "net" => "netTotal",
            var s => s
        };
    }

    public static bool IsReplayUnsupportedSortColumn(string sortBy) => sortBy switch
    {
        "publisher" or "exePath" or "services" or "handles" or "threads"
            or "ppid" or "priority" or "startTime" or "workingSet" or "cpuUtil" => true,
        _ => false
    };

    public static double GetSparkPeak(ProcessEntry p)
    {
        double max = Math.Max(p.CpuPct, p.SparkPeak);
        if (p.CpuHist != null && p.CpuHist.Length > 0)
        {
            for (int i = 0; i < p.CpuHist.Length; i++)
            {
                if (p.CpuHist[i] > max) max = p.CpuHist[i];
            }
        }
        return max;
    }

    private static int GetStatusRank(ProcessEntry p)
    {
        if (p.IsSuspended) return 3;
        if (p.IsCommitInversion) return 2;
        if (p.IsEcoMode) return 1;
        return 0;
    }

    private static int GetRiskRank(ProcessEntry p) => p.RiskLevel switch
    {
        "L3" => 3,
        "L2" => 2,
        "L1" => 1,
        _ => 0
    };

    private List<ProcessEntry> FilterProcessesLocked(
        IReadOnlyList<ProcessEntry> all,
        TelemetryViewFilterSnapshot filter,
        long now,
        bool isReplay)
    {
        string cat = filter.Category ?? "all";
        string search = (filter.Search ?? "").Trim();
        bool isPortSearch = search.StartsWith(':') && search.Length > 1;
        int exactSearchPort = 0;
        bool isExactPortSearch = isPortSearch &&
            int.TryParse(search.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out exactSearchPort) &&
            exactSearchPort > 0;
        uint searchPid = 0;
        bool hasSearchPid = !isPortSearch && !string.IsNullOrEmpty(search) && uint.TryParse(search, out searchPid);

        string cluster = (filter.ClusterFilter ?? "").Trim();
        bool hasCluster = !string.IsNullOrEmpty(cluster) &&
            !cluster.Equals("all", StringComparison.OrdinalIgnoreCase);
        bool hasCore = !hasCluster && filter.CoreFilterIndex >= 0;

        var result = new List<ProcessEntry>(all.Count);

        foreach (var p in all)
        {
            // Category filter
            if (!string.IsNullOrEmpty(cat) && !cat.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                bool catMatch = cat switch
                {
                    "inversion" => p.IsCommitInversion,
                    "suspended" => p.IsSuspended,
                    _ => p.Category.Equals(cat, StringComparison.OrdinalIgnoreCase)
                };
                if (!catMatch) continue;
            }

            // Search filter
            if (!string.IsNullOrEmpty(search))
            {
                bool searchMatch;
                if (isExactPortSearch)
                {
                    searchMatch = MatchesExactPortSummary(p.PortsSummary, exactSearchPort);
                }
                else if (isPortSearch)
                {
                    searchMatch = p.PortsSummary.Contains(search, StringComparison.OrdinalIgnoreCase);
                }
                else if (hasSearchPid)
                {
                    searchMatch = p.Pid == searchPid || p.Name.Contains(search, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    searchMatch =
                        p.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        p.ServicesSummary.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        p.Publisher.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        p.Description.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        p.PortsSummary.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        p.ExePath.Contains(search, StringComparison.OrdinalIgnoreCase);
                }
                if (!searchMatch) continue;
            }

            // Core / Cluster filter with AffinityMask != 0 guard + 3000ms wall-clock hysteresis
            if (hasCluster || hasCore)
            {
                if (hasCore && filter.CoreFilterIndex < 64 && p.AffinityMask != 0)
                {
                    ulong bit = 1UL << filter.CoreFilterIndex;
                    if ((p.AffinityMask & bit) == 0)
                    {
                        _coreFilterLastActiveMs.Remove(p.Key);
                        continue;
                    }
                }

                bool activeNow;
                if (hasCluster)
                {
                    activeNow = cluster.Equals("E", StringComparison.OrdinalIgnoreCase)
                        ? (p.IsEcoMode || p.CpuPct >= 0.05)
                        : (!p.IsEcoMode && p.CpuPct >= 0.1);
                }
                else
                {
                    activeNow = p.CpuPct >= 0.05 || (!string.IsNullOrEmpty(filter.SelectedKey) && p.Key == filter.SelectedKey);
                }

                if (activeNow)
                {
                    if (!isReplay) _coreFilterLastActiveMs[p.Key] = now;
                }
                else if (!isReplay &&
                         _coreFilterLastActiveMs.TryGetValue(p.Key, out long lastActiveMs) &&
                         (now - lastActiveMs <= CoreFilterHysteresisMs))
                {
                    // Retained within 3000ms wall-clock hysteresis window
                }
                else
                {
                    _coreFilterLastActiveMs.Remove(p.Key);
                    continue;
                }
            }

            result.Add(p);
        }

        return result;
    }

    private List<ProcessEntry> ApplyAutoHysteresisLocked(
        List<ProcessEntry> sorted,
        string sortBy,
        bool sortDesc,
        double epsilon,
        long now)
    {
        if (sorted.Count < 2) return sorted;

        var prevRank = new Dictionary<string, int>(_prevVisibleKeys.Count, StringComparer.Ordinal);
        for (int i = 0; i < _prevVisibleKeys.Count; i++)
        {
            prevRank[_prevVisibleKeys[i]] = i;
        }

        // Work on a mutable copy of top window (avoid O(N^2) on huge lists)
        int limit = Math.Min(sorted.Count, 120);
        var activePairs = new HashSet<(string, string)>();

        // Single bubble pass from top: if an item jumped immediately ahead of a previously higher-ranked item
        // by less than max(3%, epsilon) and hasn't held the lead for >= 1800ms, defer the swap.
        for (int i = 0; i < limit - 1; i++)
        {
            var challenger = sorted[i];
            var incumbent = sorted[i + 1];

            if (!prevRank.TryGetValue(challenger.Key, out int cPrev) ||
                !prevRank.TryGetValue(incumbent.Key, out int iPrev))
            {
                continue;
            }

            // Only dampen when challenger was previously ranked BELOW incumbent (cPrev > iPrev)
            if (cPrev <= iPrev) continue;

            double cVal = ReadNumericSortValue(challenger, sortBy);
            double iVal = ReadNumericSortValue(incumbent, sortBy);

            double diff = sortDesc ? (cVal - iVal) : (iVal - cVal);
            if (diff <= 0) continue;

            double threshold = Math.Max(0.03 * Math.Max(Math.Abs(cVal), Math.Abs(iVal)), epsilon);
            var pair = (challenger.Key, incumbent.Key);

            if (diff >= threshold)
            {
                // Significant lead: allow swap immediately
                _challengerLeadSinceMs.Remove(pair);
                continue;
            }

            activePairs.Add(pair);
            if (!_challengerLeadSinceMs.TryGetValue(pair, out long leadSince))
            {
                leadSince = now;
                _challengerLeadSinceMs[pair] = leadSince;
            }

            if (now - leadSince < AutoSortLeadHysteresisMs)
            {
                // Hold incumbent ahead of challenger until sustained >= 1800ms
                sorted[i] = incumbent;
                sorted[i + 1] = challenger;
            }
            else
            {
                _challengerLeadSinceMs.Remove(pair);
            }
        }

        // Prune stale lead pairs
        if (_challengerLeadSinceMs.Count > activePairs.Count)
        {
            var stale = _challengerLeadSinceMs.Keys.Where(k => !activePairs.Contains(k)).ToList();
            foreach (var k in stale) _challengerLeadSinceMs.Remove(k);
        }

        return sorted;
    }

    private static bool TryGetNumericSortMetric(string sortBy, out double epsilon)
    {
        switch (sortBy)
        {
            case "cpu":
            case "cpuUtil":
            case "spark":
                epsilon = 0.15;
                return true;
            case "mem":
            case "workingSet":
            case "commit":
                epsilon = 1.0;
                return true;
            case "commitRatio":
                epsilon = 0.15;
                return true;
            case "disk":
            case "ioRead":
            case "ioWrite":
                epsilon = 0.1;
                return true;
            case "netTotal":
            case "netDown":
            case "netUp":
            case "netLoopback":
                epsilon = 4096.0; // 4 KB/s
                return true;
            default:
                epsilon = 0;
                return false;
        }
    }

    private static double ReadNumericSortValue(ProcessEntry p, string sortBy) => sortBy switch
    {
        "cpu" => p.CpuPct,
        "cpuUtil" => p.CpuUtilityPct,
        "spark" => GetSparkPeak(p),
        "mem" => p.PrivateWsMb,
        "workingSet" => p.WorkingSetMb,
        "commit" => p.CommitMb,
        "commitRatio" => p.CommitRatio,
        "disk" => p.IoReadMbSec + p.IoWriteMbSec,
        "ioRead" => p.IoReadMbSec,
        "ioWrite" => p.IoWriteMbSec,
        "netTotal" => p.NetTotalBytesSec,
        "netDown" => p.NetDownBytesSec,
        "netUp" => p.NetUpBytesSec,
        "netLoopback" => p.NetLoopbackBytesSec,
        _ => p.CpuPct
    };

    private bool IsTerminatedLocked(string key, uint pid) =>
        _terminatedKeys.ContainsKey(key) || _terminatedPids.ContainsKey(pid);

    private void PruneTerminatedLocked(long now)
    {
        if (_terminatedKeys.Count > 0)
        {
            var expired = _terminatedKeys.Where(kv => now - kv.Value > TerminatedMemoryDurationMs).Select(kv => kv.Key).ToList();
            foreach (var k in expired) _terminatedKeys.Remove(k);
        }
        if (_terminatedPids.Count > 0)
        {
            var expired = _terminatedPids.Where(kv => now - kv.Value > TerminatedMemoryDurationMs).Select(kv => kv.Key).ToList();
            foreach (var k in expired) _terminatedPids.Remove(k);
        }
    }

    private void PruneLastKnownLocked(Dictionary<string, ProcessEntry> allByKey, HashSet<string> included)
    {
        if (_lastKnownEntries.Count > allByKey.Count + 128)
        {
            var dead = _lastKnownEntries.Keys.Where(k => !allByKey.ContainsKey(k) && !included.Contains(k)).ToList();
            foreach (var k in dead) _lastKnownEntries.Remove(k);
        }
    }

    private void ResetLocked()
    {
        _coreFilterLastActiveMs.Clear();
        _graceLeavingSinceMs.Clear();
        _challengerLeadSinceMs.Clear();
        _prevVisibleKeys.Clear();
    }

    public static bool MatchesExactPortSummary(string? portsSummary, int port)
    {
        if (string.IsNullOrEmpty(portsSummary) || port <= 0)
            return false;

        string token = ":" + port.ToString(CultureInfo.InvariantCulture);
        int pos = 0;
        while (pos < portsSummary.Length)
        {
            int found = portsSummary.IndexOf(token, pos, StringComparison.Ordinal);
            if (found < 0)
                return false;

            int after = found + token.Length;
            if (after >= portsSummary.Length || !char.IsDigit(portsSummary[after]))
                return true;

            pos = after;
        }
        return false;
    }

    private readonly record struct FilterFingerprint(
        string Category,
        string Search,
        string ClusterFilter,
        int CoreFilterIndex,
        string SortBy,
        bool SortDesc);
}
