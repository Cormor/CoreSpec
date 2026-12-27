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
    private readonly CoreAffinityMap _affinityMap;
    private readonly object _lock = new();

    private FilterFingerprint _lastFingerprint;
    private bool _hasFingerprint;

    private readonly Dictionary<string, long> _coreFilterLastActiveMs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _graceLeavingSinceMs = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Challenger, string Incumbent), long> _challengerLeadSinceMs = new();
    private readonly Dictionary<string, long> _terminatedKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, long> _terminatedPids = new();
    private readonly Dictionary<string, ProcessEntry> _lastKnownEntries = new(StringComparer.Ordinal);
    private readonly List<(string Key, bool Comparable)> _prevVisibleKeys = new(256);

    // Reusable per-Project scratch containers (always accessed under _lock)
    private readonly Dictionary<string, ProcessEntry> _reusableAllByKey = new(1024, StringComparer.Ordinal);
    private readonly List<ProcessEntry> _reusableMatched = new(1024);
    private readonly HashSet<string> _matchedKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reusableIncluded = new(256, StringComparer.Ordinal);
    private readonly Dictionary<string, int> _reusablePrevRank = new(256, StringComparer.Ordinal);
    private readonly HashSet<(string, string)> _reusableActivePairs = new();
    private readonly List<string> _reusablePruneStr = new();
    private readonly List<uint> _reusablePruneUint = new();
    private readonly List<(string, string)> _reusablePrunePairs = new();

    private static readonly Dictionary<(string Key, bool Desc), IComparer<ProcessEntry>> ColumnComparers = BuildColumnComparers();

    public ProcessProjectionStabilizer(Func<long>? clockMs = null, CpuTopology? topology = null)
    {
        _affinityMap = topology?.AffinityMap ?? default;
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

    public void TrimBuffers()
    {
        lock (_lock)
        {
            ResetLocked();
            _hasFingerprint = false;
            _lastFingerprint = default;
            _graceLeavingSinceMs.TrimExcess();
            _coreFilterLastActiveMs.TrimExcess();
            _challengerLeadSinceMs.TrimExcess();
            _lastKnownEntries.Clear();
            _lastKnownEntries.TrimExcess();
            _terminatedKeys.Clear();
            _terminatedKeys.TrimExcess();
            _terminatedPids.Clear();
            _terminatedPids.TrimExcess();
            _prevVisibleKeys.Clear();
            _prevVisibleKeys.TrimExcess();
            _reusableAllByKey.Clear();
            _reusableAllByKey.TrimExcess();
            _reusableMatched.Clear();
            _reusableMatched.TrimExcess();
            _matchedKeys.Clear();
            _matchedKeys.TrimExcess();
            _reusableIncluded.Clear();
            _reusableIncluded.TrimExcess();
            _reusablePrevRank.Clear();
            _reusablePrevRank.TrimExcess();
            _reusableActivePairs.Clear();
            _reusableActivePairs.TrimExcess();
            _reusablePruneStr.Clear();
            _reusablePruneStr.TrimExcess();
            _reusablePruneUint.Clear();
            _reusablePruneUint.TrimExcess();
            _reusablePrunePairs.Clear();
            _reusablePrunePairs.TrimExcess();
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

            ulong affinity = _affinityMap.Resolve(normCluster, filter.CoreFilterIndex);
            var fp = new FilterFingerprint(
                filter.Category ?? "all",
                (filter.Search ?? "").Trim(),
                affinity,
                NormalizeSortBy(filter.SortBy),
                filter.SortDesc);

            if (isReplay || filter.ResetStabilizer || !_hasFingerprint || !fp.Equals(_lastFingerprint))
            {
                ResetLocked();
                _lastFingerprint = fp;
                _hasFingerprint = !isReplay;
            }

            _reusableAllByKey.Clear();
            // Historical rows omit live metadata and must never seed hover-locked exit rows.
            if (!isReplay)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    var p = all[i];
                    _reusableAllByKey[p.Key] = p;
                    if (!IsTerminatedLocked(p.Key, p.Pid))
                        _lastKnownEntries[p.Key] = p;
                }
            }

            // 1. Filter by category, search and known process affinity, never guessed scheduling.
            var matchedOrdered = _reusableMatched;
            FilterProcessesLocked(all, filter, affinity, now, isReplay, matchedOrdered);

            // Only live UI rows can compute rule badges. Give those rows stable
            // PID order before the local sort; history never borrows live rules.
            bool fallbackReplaySort = isReplay && IsReplayUnsupportedSortColumn(fp.SortBy);
            if (fallbackReplaySort)
                SortListInPlace(matchedOrdered, "cpu", sortDesc: true);
            else if (fp.SortBy == "ruleBadge")
                SortListInPlace(matchedOrdered, "pid", sortDesc: false);
            else
                SortListInPlace(matchedOrdered, fp.SortBy, fp.SortDesc);

            int filteredMatchedCount = matchedOrdered.Count;

            bool isHoverLocked = !isReplay && filter.PinnedKeys is { Count: > 0 };

            // 3. Apply AUTO numeric light hysteresis when not hover-locked and not replaying
            if (!isHoverLocked && !isReplay && _prevVisibleKeys.Count > 0 && TryGetNumericSortMetric(fp.SortBy, out double epsilon))
            {
                ApplyAutoHysteresisLocked(matchedOrdered, fp.SortBy, fp.SortDesc, epsilon, now);
            }
            else
            {
                _challengerLeadSinceMs.Clear();
            }

            _matchedKeys.Clear();
            bool trackMatches = isHoverLocked || (!isReplay && affinity != 0);
            if (trackMatches)
            {
                for (int i = 0; i < matchedOrdered.Count; i++)
                    _matchedKeys.Add(matchedOrdered[i].Key);
            }

            int maxRows = Math.Clamp(filter.MaxRows, 20, 200);
            var selected = new List<ProcessEntry>(Math.Min(maxRows + 32, Math.Max(matchedOrdered.Count, 16)));
            _reusableIncluded.Clear();
            var included = _reusableIncluded;

            if (isHoverLocked)
            {
                // Pin order, but never use an old pin to bypass the affinity or activity gate.
                foreach (var key in filter.PinnedKeys)
                {
                    if (affinity != 0 && !_matchedKeys.Contains(key)) continue;
                    if (string.IsNullOrEmpty(key) || !included.Add(key)) continue;

                    if (_reusableAllByKey.TryGetValue(key, out var liveProc))
                    {
                        if (IsTerminatedLocked(key, liveProc.Pid))
                        {
                            included.Remove(key);
                            continue;
                        }

                        if (_matchedKeys.Contains(key))
                        {
                            selected.Add(liveProc.RowState == "pinned_hold" ? liveProc : liveProc with { RowState = "pinned_hold" });
                        }
                        else
                        {
                            _graceLeavingSinceMs.TryAdd(key, now);
                            selected.Add(liveProc.RowState == "grace_leaving" ? liveProc : liveProc with { RowState = "grace_leaving" });
                        }
                    }
                    else if (_lastKnownEntries.TryGetValue(key, out var lastKnown) && !IsTerminatedLocked(key, lastKnown.Pid))
                    {
                        // grace_exited ONLY enabled in HOVER_LOCKED
                        selected.Add(lastKnown with
                        {
                            RowState = "grace_exited",
                            RatesPending = true,
                            CpuPct = 0,
                            CpuUtilityPct = null,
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
                for (int i = 0; i < matchedOrdered.Count; i++)
                {
                    if (selected.Count >= maxRows) break;
                    var p = matchedOrdered[i];
                    if (included.Add(p.Key))
                    {
                        selected.Add(p.RowState == "normal" ? p : p with { RowState = "normal" });
                    }
                }
            }
            else
            {
                // AUTO mode (or REPLAY)
                for (int i = 0; i < matchedOrdered.Count; i++)
                {
                    var p = matchedOrdered[i];
                    if (selected.Count < maxRows)
                    {
                        selected.Add(p.RowState == "normal" ? p : p with { RowState = "normal" });
                        included.Add(p.Key);
                    }
                    else if (!string.IsNullOrEmpty(filter.SelectedKey) && p.Key == filter.SelectedKey && included.Add(p.Key))
                    {
                        selected.Add(p.RowState == "normal" ? p : p with { RowState = "normal" });
                    }
                }

                // Only a real re-entry earns fresh grace. A process can still
                // match the filter long after falling below the visible ranks.
                if (!isReplay)
                {
                    if (_graceLeavingSinceMs.Count != 0)
                        foreach (var key in included) _graceLeavingSinceMs.Remove(key);

                    for (int i = 0; i < _prevVisibleKeys.Count; i++)
                    {
                        var prevKey = _prevVisibleKeys[i].Key;
                        if (included.Contains(prevKey)) continue;
                        if ((affinity != 0 && !_matchedKeys.Contains(prevKey)) ||
                            !_reusableAllByKey.TryGetValue(prevKey, out var liveProc))
                        {
                            // No grace for exited processes or invalid/expired affinity matches.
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
                            selected.Add(liveProc.RowState == "grace_leaving" ? liveProc : liveProc with { RowState = "grace_leaving" });
                            included.Add(prevKey);
                        }
                        else
                        {
                            _graceLeavingSinceMs.Remove(prevKey);
                        }
                    }
                }
            }

            if (!string.IsNullOrEmpty(filter.LocateKey) && !included.Contains(filter.LocateKey))
            {
                for (int i = 0; i < matchedOrdered.Count; i++)
                {
                    var p = matchedOrdered[i];
                    if (string.Equals(p.Key, filter.LocateKey, StringComparison.Ordinal))
                    {
                        if (included.Add(p.Key))
                        {
                            selected.Add(p.RowState == "normal" ? p : p with { RowState = "normal" });
                        }
                        break;
                    }
                }
            }

            if (!isReplay)
            {
                _prevVisibleKeys.Clear();
                bool rateSort = IsIntervalRate(fp.SortBy);
                for (int i = 0; i < selected.Count; i++)
                {
                    var row = selected[i];
                    _prevVisibleKeys.Add((row.Key, CanCompareForHold(row, fp.SortBy, rateSort)));
                }
                PruneDepartedLocked(_lastKnownEntries, included);
                PruneDepartedLocked(_coreFilterLastActiveMs, included);
                PruneDepartedLocked(_graceLeavingSinceMs, included);
            }

            // 4. TailSummary strictly counts ONLY omitted items from matchedOrdered (not all OS processes)
            int tailCount = 0;
            bool tailRatesPending = false;
            double tailCpu = 0, tailCores = 0, tailWs = 0, tailWorkingSet = 0, tailCommit = 0;
            double tailR = 0, tailW = 0, tailNetDown = 0, tailNetUp = 0, tailNetLoop = 0;
            int tailThreads = 0, tailHandles = 0, tailConns = 0;

            for (int i = 0; i < matchedOrdered.Count; i++)
            {
                var p = matchedOrdered[i];
                if (included.Contains(p.Key)) continue;
                tailCount++;
                if (p.RatesPending)
                {
                    tailRatesPending = true;
                }
                else
                {
                    tailCpu += p.CpuPct;
                    tailCores += p.EquivCores;
                    tailR += p.IoReadMbSec;
                    tailW += p.IoWriteMbSec;
                }
                tailWs += p.PrivateWsMb;
                tailWorkingSet += p.WorkingSetMb;
                tailCommit += p.CommitMb;
                tailNetDown += p.NetDownBytesSec;
                tailNetUp += p.NetUpBytesSec;
                tailNetLoop += p.NetLoopbackBytesSec;
                tailThreads += (int)p.Threads;
                tailHandles += (int)p.Handles;
                tailConns += p.ActiveConnections;
            }

            var tail = new TailSummary(
                ProcessCount: tailCount,
                CpuPct: Math.Round(tailCpu, 2, MidpointRounding.AwayFromZero),
                EquivCores: Math.Round(tailCores, 2, MidpointRounding.AwayFromZero),
                PrivateWsMb: Math.Round(tailWs, 1, MidpointRounding.AwayFromZero),
                CommitMb: Math.Round(tailCommit, 1, MidpointRounding.AwayFromZero),
                IoReadMbSec: Math.Round(tailR, 2, MidpointRounding.AwayFromZero),
                IoWriteMbSec: Math.Round(tailW, 2, MidpointRounding.AwayFromZero),
                FilteredMatchedCount: filteredMatchedCount,
                NetDownBytesSec: Math.Round(tailNetDown, 1, MidpointRounding.AwayFromZero),
                NetUpBytesSec: Math.Round(tailNetUp, 1, MidpointRounding.AwayFromZero),
                NetLoopbackBytesSec: Math.Round(tailNetLoop, 1, MidpointRounding.AwayFromZero),
                WorkingSetMb: Math.Round(tailWorkingSet, 1, MidpointRounding.AwayFromZero),
                Threads: tailThreads,
                Handles: tailHandles,
                ActiveConnections: tailConns,
                RatesPending: tailRatesPending);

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

            ("mem", true) => source.OrderByDescending(p => p.PrivateWsMb),
            ("mem", false) => source.OrderBy(p => p.PrivateWsMb),

            ("workingSet", true) => source.OrderByDescending(p => p.WorkingSetMb),
            ("workingSet", false) => source.OrderBy(p => p.WorkingSetMb),

            ("commit", true) => source.OrderByDescending(p => p.CommitMb),
            ("commit", false) => source.OrderBy(p => p.CommitMb),

            ("commitRatio", true) => source.OrderByDescending(p => p.CommitRatio),
            ("commitRatio", false) => source.OrderBy(p => p.CommitRatio ?? double.PositiveInfinity),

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

            // CPU, utility, spark and I/O share availability; unknown columns fall back to CPU.
            _ => sortDesc
                ? source.OrderByDescending(p => AvailableRate(p, key))
                : source.OrderBy(p => AvailableRate(p, key) ?? double.PositiveInfinity)
        };

        return primary
            .ThenByDescending(p => p.RatesPending ? (double?)null : p.CpuPct)
            .ThenBy(p => p.Pid)
            .ThenBy(p => p.CreateTime);
    }

    private static bool IsIntervalRate(string key) =>
        key is "cpu" or "cpuUtil" or "spark" or "disk" or "ioRead" or "ioWrite";

    private static bool CanCompareForHold(ProcessEntry row, string key, bool rateSort) =>
        !(rateSort && row.RatesPending) &&
        (key != "cpuUtil" || row.CpuUtilityPct.HasValue) &&
        (key != "commitRatio" || row.CommitRatio.HasValue);

    private static double? AvailableRate(ProcessEntry p, string key) =>
        p.RatesPending ? null : key == "cpuUtil" ? p.CpuUtilityPct : ReadNumericSortValue(p, key);

    internal static void SortListInPlace(List<ProcessEntry> list, string? sortBy, bool sortDesc)
    {
        if (list.Count < 2) return;
        string key = NormalizeSortBy(sortBy);
        if (!ColumnComparers.TryGetValue((key, sortDesc), out var comparer))
            comparer = ColumnComparers[("cpu", sortDesc)];
        list.Sort(comparer);
    }

    private static Dictionary<(string Key, bool Desc), IComparer<ProcessEntry>> BuildColumnComparers()
    {
        string[] keys =
        {
            "name", "pid", "ppid", "cpu", "cpuUtil", "spark", "mem", "workingSet",
            "commit", "commitRatio", "disk", "ioRead", "ioWrite", "netTotal", "netDown",
            "netUp", "netLoopback", "netConns", "threads", "handles", "status", "risk",
            "priority", "startTime", "publisher", "services", "exePath"
        };
        var dict = new Dictionary<(string Key, bool Desc), IComparer<ProcessEntry>>(keys.Length * 2);
        foreach (string k in keys)
        {
            dict[(k, true)] = new ProcessColumnComparer(k, true);
            dict[(k, false)] = new ProcessColumnComparer(k, false);
        }
        return dict;
    }

    private sealed class ProcessColumnComparer : IComparer<ProcessEntry>
    {
        private readonly string _key;
        private readonly bool _desc;
        private readonly bool _isIntervalRate;

        public ProcessColumnComparer(string key, bool desc)
        {
            _key = key;
            _desc = desc;
            _isIntervalRate = IsIntervalRate(key);
        }

        public int Compare(ProcessEntry? x, ProcessEntry? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;
            if (_isIntervalRate && (x.RatesPending || y.RatesPending))
                return x.RatesPending == y.RatesPending ? CompareIdentity(x, y) : x.RatesPending ? 1 : -1;
            if (_key == "commitRatio" && x.CommitRatio.HasValue != y.CommitRatio.HasValue)
                return x.CommitRatio.HasValue ? -1 : 1;
            if (_key == "cpuUtil" && x.CpuUtilityPct.HasValue != y.CpuUtilityPct.HasValue)
                return x.CpuUtilityPct.HasValue ? -1 : 1;

            int cmp = _desc ? ComparePrimary(y, x, _key) : ComparePrimary(x, y, _key);
            if (cmp != 0) return cmp;
            // Never use the placeholder CPU field even as a secondary sort key.
            if (x.RatesPending || y.RatesPending)
                return x.RatesPending == y.RatesPending ? CompareIdentity(x, y) : x.RatesPending ? 1 : -1;
            cmp = y.CpuPct.CompareTo(x.CpuPct);
            return cmp != 0 ? cmp : CompareIdentity(x, y);
        }

        private static int CompareIdentity(ProcessEntry x, ProcessEntry y)
        {
            int cmp = x.Pid.CompareTo(y.Pid);
            if (cmp != 0) return cmp;
            return x.CreateTime.CompareTo(y.CreateTime);
        }

        private static int ComparePrimary(ProcessEntry a, ProcessEntry b, string key) => key switch
        {
            "name" => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name),
            "pid" => a.Pid.CompareTo(b.Pid),
            "ppid" => a.ParentPid.CompareTo(b.ParentPid),
            "cpu" => a.CpuPct.CompareTo(b.CpuPct),
            "cpuUtil" => Nullable.Compare(a.CpuUtilityPct, b.CpuUtilityPct),
            "spark" => GetSparkPeak(a).CompareTo(GetSparkPeak(b)),
            "mem" => a.PrivateWsMb.CompareTo(b.PrivateWsMb),
            "workingSet" => a.WorkingSetMb.CompareTo(b.WorkingSetMb),
            "commit" => a.CommitMb.CompareTo(b.CommitMb),
            "commitRatio" => Nullable.Compare(a.CommitRatio, b.CommitRatio),
            "disk" => (a.IoReadMbSec + a.IoWriteMbSec).CompareTo(b.IoReadMbSec + b.IoWriteMbSec),
            "ioRead" => a.IoReadMbSec.CompareTo(b.IoReadMbSec),
            "ioWrite" => a.IoWriteMbSec.CompareTo(b.IoWriteMbSec),
            "netTotal" => a.NetTotalBytesSec.CompareTo(b.NetTotalBytesSec),
            "netDown" => a.NetDownBytesSec.CompareTo(b.NetDownBytesSec),
            "netUp" => a.NetUpBytesSec.CompareTo(b.NetUpBytesSec),
            "netLoopback" => a.NetLoopbackBytesSec.CompareTo(b.NetLoopbackBytesSec),
            "netConns" => a.ActiveConnections.CompareTo(b.ActiveConnections),
            "threads" => a.Threads.CompareTo(b.Threads),
            "handles" => a.Handles.CompareTo(b.Handles),
            "status" => GetStatusRank(a).CompareTo(GetStatusRank(b)),
            "risk" => GetRiskRank(a).CompareTo(GetRiskRank(b)),
            "priority" => a.BasePriority.CompareTo(b.BasePriority),
            "startTime" => a.CreateTime.CompareTo(b.CreateTime),
            "publisher" => StringComparer.OrdinalIgnoreCase.Compare(a.Publisher, b.Publisher),
            "services" => StringComparer.OrdinalIgnoreCase.Compare(a.ServicesSummary, b.ServicesSummary),
            "exePath" => StringComparer.OrdinalIgnoreCase.Compare(a.ExePath, b.ExePath),
            _ => a.CpuPct.CompareTo(b.CpuPct)
        };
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
        "publisher" or "exePath" or "services" or "ruleBadge" => true,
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

    private void FilterProcessesLocked(
        IReadOnlyList<ProcessEntry> all,
        TelemetryViewFilterSnapshot filter,
        ulong affinity,
        long now,
        bool isReplay,
        List<ProcessEntry> result)
    {
        result.Clear();
        string cat = filter.Category ?? "all";
        string search = (filter.Search ?? "").Trim();
        bool isPortSearch = search.StartsWith(':') && search.Length > 1;
        int exactSearchPort = 0;
        bool isExactPortSearch = isPortSearch &&
            int.TryParse(search.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out exactSearchPort) &&
            exactSearchPort > 0;
        // Normalize leading zeroes once per query, not once per process.
        string? portToken = isExactPortSearch ? ":" + exactSearchPort.ToString(CultureInfo.InvariantCulture) : null;
        uint searchPid = 0;
        bool hasSearchPid = !isPortSearch && !string.IsNullOrEmpty(search) && uint.TryParse(search, out searchPid);

        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            // A final queued live capture may predate termination. Exclude the
            // precise instance before ranking and tail sums, never an older replay.
            if (!isReplay && _terminatedKeys.Count != 0 && _terminatedKeys.ContainsKey(p.Key)) continue;
            if (affinity != 0)
            {
                if (p.Pid == 0 || p.CreateTime <= 0 || (p.AffinityMask & affinity) == 0)
                {
                    _coreFilterLastActiveMs.Remove(p.Key);
                    continue;
                }

                if (!p.RatesPending && p.CpuPct >= 0.05)
                {
                    if (!isReplay) _coreFilterLastActiveMs[p.Key] = now;
                }
                else if (isReplay || !_coreFilterLastActiveMs.TryGetValue(p.Key, out long lastActiveMs) ||
                         now - lastActiveMs > CoreFilterHysteresisMs)
                {
                    _coreFilterLastActiveMs.Remove(p.Key);
                    continue;
                }
            }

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
                if (portToken != null)
                {
                    searchMatch = ContainsPortToken(p.PortsSummary, portToken);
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

            result.Add(p);
        }
    }

    private void ApplyAutoHysteresisLocked(
        List<ProcessEntry> sorted,
        string sortBy,
        bool sortDesc,
        double epsilon,
        long now)
    {
        if (sorted.Count < 2)
        {
            _challengerLeadSinceMs.Clear();
            return;
        }

        _reusablePrevRank.Clear();
        for (int i = 0; i < _prevVisibleKeys.Count; i++)
        {
            // Keep position for hover/exit grace, not a rank inferred from missing data.
            var previous = _prevVisibleKeys[i];
            if (previous.Comparable) _reusablePrevRank[previous.Key] = i;
        }

        // Work on a mutable copy of top window (avoid O(N^2) on huge lists)
        bool intervalRate = IsIntervalRate(sortBy);
        int limit = Math.Min(sorted.Count, 120);
        _reusableActivePairs.Clear();

        // Single bubble pass from top: if an item jumped immediately ahead of a previously higher-ranked item
        // by less than max(3%, epsilon) and hasn't held the lead for >= 1800ms, defer the swap.
        for (int i = 0; i < limit - 1; i++)
        {
            var challenger = sorted[i];
            var incumbent = sorted[i + 1];

            if (!_reusablePrevRank.TryGetValue(challenger.Key, out int cPrev) ||
                !_reusablePrevRank.TryGetValue(incumbent.Key, out int iPrev))
            {
                continue;
            }

            // Only dampen when challenger was previously ranked BELOW incumbent (cPrev > iPrev)
            if (cPrev <= iPrev) continue;
            if (!CanCompareForHold(challenger, sortBy, intervalRate) ||
                !CanCompareForHold(incumbent, sortBy, intervalRate))
                continue;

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

            _reusableActivePairs.Add(pair);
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
        if (_challengerLeadSinceMs.Count > _reusableActivePairs.Count)
        {
            _reusablePrunePairs.Clear();
            foreach (var k in _challengerLeadSinceMs.Keys)
            {
                if (!_reusableActivePairs.Contains(k))
                    _reusablePrunePairs.Add(k);
            }
            for (int i = 0; i < _reusablePrunePairs.Count; i++)
                _challengerLeadSinceMs.Remove(_reusablePrunePairs[i]);
            _reusablePrunePairs.Clear();
        }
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
        "cpuUtil" => p.CpuUtilityPct.GetValueOrDefault(),
        "spark" => GetSparkPeak(p),
        "mem" => p.PrivateWsMb,
        "workingSet" => p.WorkingSetMb,
        "commit" => p.CommitMb,
        "commitRatio" => p.CommitRatio.GetValueOrDefault(),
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
            _reusablePruneStr.Clear();
            foreach (var kv in _terminatedKeys)
            {
                if (now - kv.Value > TerminatedMemoryDurationMs)
                    _reusablePruneStr.Add(kv.Key);
            }
            for (int i = 0; i < _reusablePruneStr.Count; i++)
                _terminatedKeys.Remove(_reusablePruneStr[i]);
            _reusablePruneStr.Clear();
        }
        if (_terminatedPids.Count > 0)
        {
            _reusablePruneUint.Clear();
            foreach (var kv in _terminatedPids)
            {
                if (now - kv.Value > TerminatedMemoryDurationMs)
                    _reusablePruneUint.Add(kv.Key);
            }
            for (int i = 0; i < _reusablePruneUint.Count; i++)
                _terminatedPids.Remove(_reusablePruneUint[i]);
            _reusablePruneUint.Clear();
        }
    }

    private void PruneDepartedLocked<T>(Dictionary<string, T> cache, HashSet<string> included)
    {
        if (cache.Count <= _reusableAllByKey.Count + 128) return;

        _reusablePruneStr.Clear();
        foreach (var key in cache.Keys)
        {
            if (!_reusableAllByKey.ContainsKey(key) && !included.Contains(key))
                _reusablePruneStr.Add(key);
        }
        foreach (var key in _reusablePruneStr) cache.Remove(key);
        _reusablePruneStr.Clear();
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

        return ContainsPortToken(portsSummary, ":" + port.ToString(CultureInfo.InvariantCulture));
    }

    private static bool ContainsPortToken(string? portsSummary, string token)
    {
        if (string.IsNullOrEmpty(portsSummary)) return false;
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
        ulong Affinity,
        string SortBy,
        bool SortDesc);
}
