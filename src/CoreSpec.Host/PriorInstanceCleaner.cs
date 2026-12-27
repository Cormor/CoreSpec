using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using CoreSpec.Control;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Host;

public enum PriorCleanMode
{
    FullReplace,
    OrphansOnly
}

public sealed record PriorCleanOptions(
    PriorCleanMode Mode,
    bool OnlyMediumIl = false,
    bool RespectColdStartGrace = false,
    uint PriorityPid = 0,
    long PriorityCreateTime = 0,
    int ColdStartThresholdMs = 5000,
    bool CleanupOrphanEtw = true);

public sealed record PriorCleanResult(
    IReadOnlyList<uint> TerminatedPrimaryPids,
    IReadOnlyList<uint> TerminatedChildPids,
    IReadOnlyList<uint> AccessDeniedPids,
    bool ColdStartInProgress,
    bool EtwNetCleaned,
    bool EtwProcStartCleaned)
{
    public bool HadAccessDenied => AccessDeniedPids.Count > 0;
    public int TotalTerminated => TerminatedPrimaryPids.Count + TerminatedChildPids.Count;
}

internal readonly record struct PriorProcessSnapshotRow(
    uint Pid,
    uint ParentPid,
    long CreateTime,
    uint SessionId,
    string Name);

internal enum PriorCandidateRole
{
    Ignore,
    OldPrimary,
    NvmlWorker,
    WebView2,
    AccessDeniedCoreSpec
}

internal readonly record struct PriorCandidateInfo(
    PriorProcessSnapshotRow Row,
    PriorCandidateRole Role,
    bool SameUser,
    bool IsHighIlOrAbove,
    bool MatchesCoreSpecWebViewUdf,
    bool IsExcludedUtility);

/// <summary>
/// Fail-closed cleaner for stale/prior CoreSpec primary instances, their orphaned WebView2
/// (msedgewebview2.exe) and --nvml-worker process trees, and orphaned ETW kernel sessions.
/// Uses NtQuerySystemInformation(5) + single-handle (PID, CreateTime) verification; never uses
/// WMI or Process.GetProcesses().
/// </summary>
public static unsafe class PriorInstanceCleaner
{
    private static readonly string[] ExcludedCommandLineTokens =
    {
        "--verify-offscreen",
        "--self-bench",
        "--verify-dummy-target",
        "--apply-update",
        "--task-op",
        "--uninstall"
    };

    public static bool IsExcludedCommandLine(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return false;
        foreach (string token in ExcludedCommandLineTokens)
        {
            if (ContainsArgumentToken(commandLine, token))
                return true;
        }
        return false;
    }

    public static bool IsNvmlWorkerCommandLine(string? commandLine) =>
        !string.IsNullOrWhiteSpace(commandLine) &&
        ContainsArgumentToken(commandLine, NvmlSession.Argument);

    internal static bool ContainsArgumentToken(string commandLine, string token)
    {
        int idx = 0;
        while ((idx = commandLine.IndexOf(token, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            bool leftOk = idx == 0 || char.IsWhiteSpace(commandLine[idx - 1]) || commandLine[idx - 1] == '"';
            int end = idx + token.Length;
            bool rightOk = end == commandLine.Length ||
                           char.IsWhiteSpace(commandLine[end]) ||
                           commandLine[end] == '=' ||
                           commandLine[end] == '"';
            if (leftOk && rightOk) return true;
            idx = end;
        }
        return false;
    }

    /// <summary>
    /// Lightweight PE identity check for process cleanup. Checks ProductName and OriginalFilename
    /// without rejecting 4-part internal build numbers (FilePrivatePart != 0).
    /// </summary>
    public static bool IsCoreSpecExecutableImage(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return false;
        try
        {
            if (!File.Exists(imagePath)) return false;
            var info = FileVersionInfo.GetVersionInfo(imagePath);
            bool productOk =
                string.Equals(info.ProductName, "CoreSpec", StringComparison.OrdinalIgnoreCase) ||
                info.ProductName?.StartsWith("CoreSpec ", StringComparison.OrdinalIgnoreCase) == true;
            bool origOk =
                string.Equals(info.OriginalFilename, "CoreSpec.dll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(info.OriginalFilename, "CoreSpec.exe", StringComparison.OrdinalIgnoreCase);
            return productOk && origOk;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Extracts the --user-data-dir=... value from a Chromium/WebView2 command line (quoted or unquoted).
    /// </summary>
    public static string? ExtractUserDataDirArg(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return null;
        const string key = "--user-data-dir=";
        int idx = 0;
        while ((idx = commandLine.IndexOf(key, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            bool leftOk = idx == 0 || char.IsWhiteSpace(commandLine[idx - 1]) || commandLine[idx - 1] == '"';
            int valStart = idx + key.Length;
            if (!leftOk)
            {
                idx = valStart;
                continue;
            }
            if (valStart >= commandLine.Length) return null;

            bool outerQuoted = idx > 0 && commandLine[idx - 1] == '"';
            if (commandLine[valStart] == '"')
            {
                int close = commandLine.IndexOf('"', valStart + 1);
                string raw = close > valStart ? commandLine[(valStart + 1)..close] : commandLine[(valStart + 1)..];
                return raw.Trim();
            }
            if (outerQuoted)
            {
                int close = commandLine.IndexOf('"', valStart);
                string raw = close >= valStart ? commandLine[valStart..close] : commandLine[valStart..];
                return raw.Trim();
            }
            int end = valStart;
            while (end < commandLine.Length && !char.IsWhiteSpace(commandLine[end]) && commandLine[end] != '"')
                end++;
            return commandLine[valStart..end].Trim();
        }
        return null;
    }

    /// <summary>
    /// Matches a WebView2 --user-data-dir argument against CoreSpec's owned UserDataFolder roots
    /// using exact directory or strict subdirectory match (covering ...\WebView2\EBWebView while
    /// excluding sibling directories like ...\WebView2Other or Microsoft Edge).
    /// </summary>
    public static bool IsCoreSpecWebViewCommandLine(string? commandLine, IReadOnlyList<string> allowedUserDataDirs)
    {
        if (string.IsNullOrWhiteSpace(commandLine) || allowedUserDataDirs == null || allowedUserDataDirs.Count == 0)
            return false;
        string? rawDir = ExtractUserDataDirArg(commandLine);
        if (string.IsNullOrWhiteSpace(rawDir)) return false;

        string normalizedCandidate;
        try
        {
            normalizedCandidate = NormalizeDir(rawDir);
        }
        catch
        {
            return false;
        }

        foreach (string allowed in allowedUserDataDirs)
        {
            if (string.IsNullOrWhiteSpace(allowed)) continue;
            string normAllowed;
            try { normAllowed = NormalizeDir(allowed); }
            catch { continue; }

            if (string.Equals(normalizedCandidate, normAllowed, StringComparison.OrdinalIgnoreCase) ||
                normalizedCandidate.StartsWith(normAllowed + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string NormalizeDir(string dir) =>
        Path.GetFullPath(dir.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>
    /// Pure-logic tree planner operating on snapshot S1. Deterministically binds all root
    /// primaries and their full descendant msedgewebview2.exe / --nvml-worker trees (plus
    /// orphaned CoreSpec WebView2 UDF trees and orphaned --nvml-worker processes) before any
    /// TerminateProcess is called.
    /// </summary>
    internal static (
        List<PriorProcessSnapshotRow> Primaries,
        List<PriorProcessSnapshotRow> Children,
        List<uint> AccessDeniedPids,
        bool ColdStartInProgress)
        BuildCleanupPlan(
            IReadOnlyList<PriorProcessSnapshotRow> snapshot,
            bool snapshotComplete,
            IReadOnlyDictionary<uint, PriorCandidateInfo> classified,
            PriorCleanOptions options,
            uint selfPid,
            long nowFileTimeUtc)
    {
        var primaries = new List<PriorProcessSnapshotRow>();
        var children = new List<PriorProcessSnapshotRow>();
        var accessDenied = new List<uint>();

        var aliveByPid = new Dictionary<uint, PriorProcessSnapshotRow>(snapshot.Count);
        var byParent = new Dictionary<uint, List<PriorProcessSnapshotRow>>();
        foreach (var row in snapshot)
        {
            if (row.Pid <= 4) continue;
            aliveByPid[row.Pid] = row;
            if (!byParent.TryGetValue(row.ParentPid, out var list))
            {
                list = new List<PriorProcessSnapshotRow>();
                byParent[row.ParentPid] = list;
            }
            list.Add(row);
        }

        bool IsOrphan(PriorProcessSnapshotRow row)
        {
            if (!snapshotComplete) return false;
            if (!aliveByPid.TryGetValue(row.ParentPid, out var parent)) return true;
            return parent.CreateTime > row.CreateTime;
        }

        var primaryPidSet = new HashSet<uint>();
        var seenChildPids = new HashSet<uint>();
        bool coldStartDetected = false;

        if (options.Mode == PriorCleanMode.FullReplace)
        {
            foreach (var kv in classified)
            {
                var info = kv.Value;
                if (info.Row.Pid == selfPid) continue;
                if (info.Role == PriorCandidateRole.AccessDeniedCoreSpec)
                {
                    accessDenied.Add(info.Row.Pid);
                    continue;
                }
                if (info.Role != PriorCandidateRole.OldPrimary || !info.SameUser || info.IsExcludedUtility)
                    continue;
                if (options.OnlyMediumIl && info.IsHighIlOrAbove)
                    continue;

                if (options.PriorityPid > 0 && info.Row.Pid == options.PriorityPid &&
                    options.PriorityCreateTime > 0 && info.Row.CreateTime != options.PriorityCreateTime)
                    continue;

                if (options.RespectColdStartGrace && info.Row.CreateTime > 0 && nowFileTimeUtc > info.Row.CreateTime)
                {
                    long ageMs = (nowFileTimeUtc - info.Row.CreateTime) / 10_000L;
                    if (ageMs >= 0 && ageMs < options.ColdStartThresholdMs)
                    {
                        coldStartDetected = true;
                    }
                }

                if (primaryPidSet.Add(info.Row.Pid))
                    primaries.Add(info.Row);
            }

            if (coldStartDetected)
            {
                return (new List<PriorProcessSnapshotRow>(), new List<PriorProcessSnapshotRow>(), accessDenied, true);
            }

            // Order priorityPid first if present so handoff target stops first.
            if (options.PriorityPid > 0 && primaries.Count > 1)
            {
                primaries.Sort((a, b) =>
                    (a.Pid == options.PriorityPid ? 0 : 1).CompareTo(b.Pid == options.PriorityPid ? 0 : 1));
            }
        }

        // BFS helper: collects all msedgewebview2.exe and CoreSpec --nvml-worker descendants
        // strictly verifying child.CreateTime >= parent.CreateTime to defeat PID reuse.
        void CollectDescendants(PriorProcessSnapshotRow root, bool includeRootAsChild)
        {
            var queue = new Queue<PriorProcessSnapshotRow>();
            if (includeRootAsChild && root.Pid != selfPid && !primaryPidSet.Contains(root.Pid) && seenChildPids.Add(root.Pid))
                children.Add(root);
            queue.Enqueue(root);

            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                if (!byParent.TryGetValue(cur.Pid, out var kids)) continue;
                foreach (var child in kids)
                {
                    if (child.Pid == selfPid || primaryPidSet.Contains(child.Pid)) continue;
                    if (child.CreateTime < cur.CreateTime) continue;
                    if (!classified.TryGetValue(child.Pid, out var cInfo)) continue;
                    if (cInfo.Role is PriorCandidateRole.WebView2 or PriorCandidateRole.NvmlWorker)
                    {
                        if (seenChildPids.Add(child.Pid))
                        {
                            children.Add(child);
                            queue.Enqueue(child);
                        }
                    }
                }
            }
        }

        // 1. Descendants of every targeted primary instance
        foreach (var primary in primaries)
        {
            CollectDescendants(primary, includeRootAsChild: false);
        }

        // 2. Orphaned CoreSpec WebView2 UDF roots (plus all their descendants) & orphaned --nvml-worker
        if (snapshotComplete)
        {
            foreach (var kv in classified)
            {
                var info = kv.Value;
                if (info.Row.Pid == selfPid || primaryPidSet.Contains(info.Row.Pid)) continue;
                if (!info.SameUser) continue;
                if (options.OnlyMediumIl && info.IsHighIlOrAbove) continue;

                if (info.Role == PriorCandidateRole.NvmlWorker && IsOrphan(info.Row))
                {
                    if (seenChildPids.Add(info.Row.Pid))
                        children.Add(info.Row);
                }
                else if (info.Role == PriorCandidateRole.WebView2 &&
                         info.MatchesCoreSpecWebViewUdf &&
                         IsOrphan(info.Row))
                {
                    CollectDescendants(info.Row, includeRootAsChild: true);
                }
            }
        }

        return (primaries, children, accessDenied, false);
    }

    /// <summary>
    /// Executes the 3-stage fail-closed cleanup protocol (S1 tree snapshot -> kill roots then bound
    /// descendants -> S2 follow-up sweep + optional ETW orphan cleanup).
    /// </summary>
    public static PriorCleanResult Clean(PriorCleanOptions options, BoundedLogger? logger = null)
    {
        uint selfPid = (uint)Environment.ProcessId;
        uint selfSessionId = GetSelfSessionId();
        byte[]? selfSid = TryGetCurrentUserSidBytes();
        var allowedUdfs = AppPaths.GetAllWebView2UserDataDirs();
        uint skipApplyUpdateParentPid = GetDirectApplyUpdateParentPid(selfPid);

        if (TokenPrivilegeHelper.IsCurrentProcessElevated())
        {
            TokenPrivilegeHelper.EnableHighIlStartupPrivileges(logger);
        }

        // Stage 1: Full pre-termination snapshot S1
        var (s1, s1Complete) = CaptureSnapshot();
        var s1Classified = ClassifySnapshot(s1, selfPid, selfSessionId, selfSid, allowedUdfs, skipApplyUpdateParentPid);
        long nowFt = DateTime.UtcNow.ToFileTimeUtc();

        var (primaries, children, accessDenied, coldStart) = BuildCleanupPlan(
            s1, s1Complete, s1Classified, options, selfPid, nowFt);

        if (coldStart)
        {
            return new PriorCleanResult(
                Array.Empty<uint>(), Array.Empty<uint>(), accessDenied,
                ColdStartInProgress: true, EtwNetCleaned: false, EtwProcStartCleaned: false);
        }

        var killedPrimaryPids = new List<uint>();
        var killedChildPids = new List<uint>();
        var deniedSet = new HashSet<uint>(accessDenied);
        var killedParents = new Dictionary<uint, long>();

        // Stage 2: Terminate roots first to block respawning, then bound descendants
        foreach (var root in primaries)
        {
            var outcome = TerminateVerified(root.Pid, root.CreateTime, waitMs: 3000);
            if (outcome == TerminateOutcome.Terminated || outcome == TerminateOutcome.AlreadyExited)
            {
                killedPrimaryPids.Add(root.Pid);
                killedParents[root.Pid] = root.CreateTime;
            }
            else if (outcome == TerminateOutcome.AccessDenied)
            {
                deniedSet.Add(root.Pid);
            }
        }

        foreach (var child in children)
        {
            var outcome = TerminateVerified(child.Pid, child.CreateTime, waitMs: 2500);
            if (outcome == TerminateOutcome.Terminated)
            {
                killedChildPids.Add(child.Pid);
                killedParents[child.Pid] = child.CreateTime;
            }
            else if (outcome == TerminateOutcome.AccessDenied)
            {
                deniedSet.Add(child.Pid);
            }
        }

        // Stage 3: Follow-up snapshot S2 to sweep any child spawned in the S1 -> Terminate(root) gap
        if (killedParents.Count > 0)
        {
            var (s2, s2Complete) = CaptureSnapshot();
            var s2Classified = ClassifySnapshot(s2, selfPid, selfSessionId, selfSid, allowedUdfs, skipApplyUpdateParentPid);
            var sweepTargets = PlanFollowUpSweep(s2, s2Complete, s2Classified, killedParents, selfPid, options);
            foreach (var cur in sweepTargets)
            {
                var sweepOutcome = TerminateVerified(cur.Pid, cur.CreateTime, waitMs: 2000);
                if (sweepOutcome == TerminateOutcome.Terminated)
                {
                    killedChildPids.Add(cur.Pid);
                }
                else if (sweepOutcome == TerminateOutcome.AccessDenied)
                {
                    deniedSet.Add(cur.Pid);
                }
            }
        }

        // Optional ETW orphan session cleanup (only when elevated and no other same-user live CoreSpec remains)
        bool etwNetCleaned = false;
        bool etwProcStartCleaned = false;
        if (options.CleanupOrphanEtw &&
            TokenPrivilegeHelper.IsCurrentProcessElevated() &&
            deniedSet.Count == 0 &&
            !HasOtherLiveSameUserCoreSpecPrimary())
        {
            string sidSession = EtwNetworkTraceCollector.GetCurrentUserSessionName();
            etwNetCleaned = EtwNetworkTraceCollector.TryCleanupOrphanSession(sidSession, allowLegacySignature: true);
            if (!HasOtherLiveAnyCoreSpecPrimary())
            {
                etwNetCleaned |= EtwNetworkTraceCollector.TryCleanupOrphanSession(
                    EtwNetworkTraceCollector.DefaultSessionName, allowLegacySignature: true);
            }
            string sid = TokenPrivilegeHelper.GetCurrentUserSid();
            if (!string.IsNullOrWhiteSpace(sid))
            {
                etwProcStartCleaned = EtwProcessStartCollector.TryCleanupOrphanSession(
                    $"{EtwProcessStartCollector.DefaultSessionName}_{sid}");
            }
        }

        if (killedPrimaryPids.Count > 0 || killedChildPids.Count > 0 || deniedSet.Count > 0 || etwNetCleaned || etwProcStartCleaned)
        {
            logger?.Info("Lifecycle",
                $"PriorInstanceCleaner mode={options.Mode} killedPrimaries=[{string.Join(",", killedPrimaryPids)}] " +
                $"killedChildren=[{string.Join(",", killedChildPids)}] accessDenied=[{string.Join(",", deniedSet)}] " +
                $"etwNetCleaned={etwNetCleaned} etwProcStartCleaned={etwProcStartCleaned}");
        }

        return new PriorCleanResult(
            killedPrimaryPids,
            killedChildPids,
            deniedSet.ToList(),
            ColdStartInProgress: false,
            EtwNetCleaned: etwNetCleaned,
            EtwProcStartCleaned: etwProcStartCleaned);
    }

    internal static List<PriorProcessSnapshotRow> PlanFollowUpSweep(
        IReadOnlyList<PriorProcessSnapshotRow> s2,
        bool s2Complete,
        IReadOnlyDictionary<uint, PriorCandidateInfo> s2Classified,
        IReadOnlyDictionary<uint, long> killedParents,
        uint selfPid,
        PriorCleanOptions options)
    {
        var targets = new List<PriorProcessSnapshotRow>();
        var sweepQueue = new Queue<PriorProcessSnapshotRow>();
        var sweepSeen = new HashSet<uint>();
        var s2AliveByPid = new Dictionary<uint, PriorProcessSnapshotRow>(s2.Count);
        var s2ByParent = new Dictionary<uint, List<PriorProcessSnapshotRow>>();

        foreach (var row in s2)
        {
            if (row.Pid <= 4) continue;
            s2AliveByPid[row.Pid] = row;
            if (!s2ByParent.TryGetValue(row.ParentPid, out var list))
            {
                list = new List<PriorProcessSnapshotRow>();
                s2ByParent[row.ParentPid] = list;
            }
            list.Add(row);
        }

        bool IsOrphanInS2(PriorProcessSnapshotRow row)
        {
            if (row.ParentPid <= 4) return true;
            if (!s2AliveByPid.TryGetValue(row.ParentPid, out var parent)) return true;
            return parent.CreateTime > row.CreateTime;
        }

        foreach (var row in s2)
        {
            if (row.Pid == selfPid) continue;
            if (!s2Classified.TryGetValue(row.Pid, out var info)) continue;
            if (info.Role is not (PriorCandidateRole.WebView2 or PriorCandidateRole.NvmlWorker)) continue;
            if (!info.SameUser) continue;
            if (options.OnlyMediumIl && info.IsHighIlOrAbove) continue;

            bool fromKilledParent = killedParents.TryGetValue(row.ParentPid, out long killedCt) &&
                                    row.CreateTime >= killedCt;
            bool orphanUdf = s2Complete &&
                             info.Role == PriorCandidateRole.WebView2 &&
                             info.MatchesCoreSpecWebViewUdf &&
                             IsOrphanInS2(row);
            if ((fromKilledParent || orphanUdf) && sweepSeen.Add(row.Pid))
            {
                sweepQueue.Enqueue(row);
            }
        }

        while (sweepQueue.Count > 0)
        {
            var cur = sweepQueue.Dequeue();
            targets.Add(cur);
            if (s2ByParent.TryGetValue(cur.Pid, out var kids))
            {
                foreach (var kid in kids)
                {
                    if (kid.Pid == selfPid || kid.CreateTime < cur.CreateTime) continue;
                    if (s2Classified.TryGetValue(kid.Pid, out var kInfo) &&
                        kInfo.SameUser &&
                        (!options.OnlyMediumIl || !kInfo.IsHighIlOrAbove) &&
                        kInfo.Role is PriorCandidateRole.WebView2 or PriorCandidateRole.NvmlWorker &&
                        sweepSeen.Add(kid.Pid))
                    {
                        sweepQueue.Enqueue(kid);
                    }
                }
            }
        }

        return targets;
    }

    public static bool HasOtherLiveSameUserCoreSpecPrimary()
    {
        try
        {
            uint selfPid = (uint)Environment.ProcessId;
            uint selfSessionId = GetSelfSessionId();
            byte[]? selfSid = TryGetCurrentUserSidBytes();
            var (snap, complete) = CaptureSnapshot();
            if (!complete) return true; // Fail-closed when snapshot is incomplete
            var classified = ClassifySnapshot(snap, selfPid, selfSessionId, selfSid, Array.Empty<string>(), 0);
            foreach (var info in classified.Values)
            {
                if (info.Role == PriorCandidateRole.AccessDeniedCoreSpec)
                    return true; // Conservative: a higher-IL same-session CoreSpec is alive
                if (info.Role == PriorCandidateRole.OldPrimary && info.SameUser && !info.IsExcludedUtility)
                    return true;
            }
            return false;
        }
        catch
        {
            return true; // Fail-closed
        }
    }

    public static bool HasOtherLiveAnyCoreSpecPrimary()
    {
        try
        {
            uint selfPid = (uint)Environment.ProcessId;
            var (snap, complete) = CaptureSnapshot();
            if (!complete) return true;
            var peCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in snap)
            {
                if (row.Pid <= 4 || row.Pid == selfPid) continue;
                if (row.Name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) continue;
                IntPtr h = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, row.Pid);
                if (h == IntPtr.Zero) continue;
                try
                {
                    string path = QueryExePath(h);
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!peCache.TryGetValue(path, out bool isCoreSpec))
                    {
                        isCoreSpec = IsCoreSpecExecutableImage(path);
                        peCache[path] = isCoreSpec;
                    }
                    if (!isCoreSpec) continue;

                    var (cmdLine, denied) = TryQueryCommandLine(h);
                    if (denied) return true;
                    if (IsExcludedCommandLine(cmdLine) || IsNvmlWorkerCommandLine(cmdLine)) continue;
                    return true;
                }
                finally
                {
                    Kernel32Api.CloseHandle(h);
                }
            }
            return false;
        }
        catch
        {
            return true; // Fail-closed
        }
    }

    private static (List<PriorProcessSnapshotRow> Rows, bool IsComplete) CaptureSnapshot()
    {
        using var reader = new NtSystemSnapshotReader();
        var raw = new List<RawProcessRecord>(256);
        reader.ReadAllProcesses(raw, out bool isComplete);
        var rows = new List<PriorProcessSnapshotRow>(raw.Count);
        foreach (var r in raw)
        {
            rows.Add(new PriorProcessSnapshotRow(r.Pid, r.ParentPid, r.CreateTime, r.SessionId, r.Name));
        }
        return (rows, isComplete);
    }

    private static Dictionary<uint, PriorCandidateInfo> ClassifySnapshot(
        List<PriorProcessSnapshotRow> snap,
        uint selfPid,
        uint selfSessionId,
        byte[]? selfSid,
        IReadOnlyList<string> allowedUdfs,
        uint skipApplyUpdateParentPid)
    {
        var result = new Dictionary<uint, PriorCandidateInfo>();
        var peCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in snap)
        {
            if (row.Pid <= 4 || row.Pid == selfPid || row.Pid == skipApplyUpdateParentPid)
                continue;

            // Zero-handle session filter first (B-3 order)
            if (row.SessionId != selfSessionId)
                continue;

            bool isWebViewName = row.Name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase);
            IntPtr hProc = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, row.Pid);
            if (hProc == IntPtr.Zero)
                continue;

            try
            {
                if (!Kernel32Api.GetProcessTimes(hProc, out var ftCreate, out _, out _, out _) ||
                    ftCreate.ToInt64() != row.CreateTime)
                {
                    continue;
                }

                if (isWebViewName)
                {
                    // Skip PE check for msedgewebview2.exe; inspect TokenUser, IntegrityLevel & --user-data-dir
                    var (sameUser, wvHighIl, tokenDenied) = CheckTokenUserAndIntegrity(hProc, selfSid);
                    if (tokenDenied || !sameUser) continue;
                    var (cmdLine, _) = TryQueryCommandLine(hProc);
                    bool udfMatch = IsCoreSpecWebViewCommandLine(cmdLine, allowedUdfs);
                    result[row.Pid] = new PriorCandidateInfo(
                        row, PriorCandidateRole.WebView2, SameUser: true,
                        IsHighIlOrAbove: wvHighIl, MatchesCoreSpecWebViewUdf: udfMatch, IsExcludedUtility: false);
                    continue;
                }

                // Check PE identity BEFORE OpenProcessToken so Medium-IL accurately records High-IL CoreSpec as AccessDenied
                string exePath = QueryExePath(hProc);
                if (string.IsNullOrEmpty(exePath)) continue;

                if (!peCache.TryGetValue(exePath, out bool isCoreSpec))
                {
                    isCoreSpec = IsCoreSpecExecutableImage(exePath);
                    peCache[exePath] = isCoreSpec;
                }
                if (!isCoreSpec) continue;

                var (isSameUser, isHighIl, tokDenied) = CheckTokenUserAndIntegrity(hProc, selfSid);
                if (tokDenied)
                {
                    // Confirmed same-session CoreSpec, but cannot open token (typically Medium-IL inspecting High-IL)
                    result[row.Pid] = new PriorCandidateInfo(
                        row, PriorCandidateRole.AccessDeniedCoreSpec, SameUser: false,
                        IsHighIlOrAbove: true, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false);
                    continue;
                }
                if (!isSameUser) continue;

                var (coreCmd, cmdDenied) = TryQueryCommandLine(hProc);
                if (cmdDenied)
                {
                    result[row.Pid] = new PriorCandidateInfo(
                        row, PriorCandidateRole.AccessDeniedCoreSpec, SameUser: true,
                        IsHighIlOrAbove: isHighIl, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false);
                    continue;
                }

                if (IsExcludedCommandLine(coreCmd))
                {
                    result[row.Pid] = new PriorCandidateInfo(
                        row, PriorCandidateRole.Ignore, SameUser: true,
                        IsHighIlOrAbove: isHighIl, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: true);
                    continue;
                }

                var role = IsNvmlWorkerCommandLine(coreCmd)
                    ? PriorCandidateRole.NvmlWorker
                    : PriorCandidateRole.OldPrimary;

                result[row.Pid] = new PriorCandidateInfo(
                    row, role, SameUser: true,
                    IsHighIlOrAbove: isHighIl, MatchesCoreSpecWebViewUdf: false, IsExcludedUtility: false);
            }
            finally
            {
                Kernel32Api.CloseHandle(hProc);
            }
        }

        return result;
    }

    internal enum TerminateOutcome
    {
        Terminated,
        AlreadyExited,
        AccessDenied,
        MismatchOrFailed
    }

    internal static TerminateOutcome TerminateVerified(uint pid, long expectedCreateTime, uint waitMs)
    {
        if (pid <= 4 || pid == (uint)Environment.ProcessId || expectedCreateTime <= 0)
            return TerminateOutcome.MismatchOrFailed;

        IntPtr hProc = Kernel32Api.OpenProcess(
            NativeConstants.PROCESS_TERMINATE | NativeConstants.SYNCHRONIZE | NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            pid);
        if (hProc == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            return err == NativeConstants.ERROR_ACCESS_DENIED
                ? TerminateOutcome.AccessDenied
                : TerminateOutcome.AlreadyExited;
        }

        try
        {
            if (!Kernel32Api.GetProcessTimes(hProc, out var ct, out _, out _, out _) ||
                ct.ToInt64() != expectedCreateTime)
            {
                return TerminateOutcome.MismatchOrFailed;
            }

            if (Kernel32Api.WaitForSingleObject(hProc, 0) == 0)
                return TerminateOutcome.AlreadyExited;

            if (!Kernel32Api.TerminateProcess(hProc, 1))
            {
                int err = Marshal.GetLastWin32Error();
                if (Kernel32Api.WaitForSingleObject(hProc, 100) == 0)
                    return TerminateOutcome.AlreadyExited;
                return err == NativeConstants.ERROR_ACCESS_DENIED
                    ? TerminateOutcome.AccessDenied
                    : TerminateOutcome.MismatchOrFailed;
            }

            Kernel32Api.WaitForSingleObject(hProc, waitMs);
            return TerminateOutcome.Terminated;
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    private static uint GetDirectApplyUpdateParentPid(uint selfPid)
    {
        try
        {
            using var reader = new NtSystemSnapshotReader();
            var raw = new List<RawProcessRecord>(256);
            reader.ReadAllProcesses(raw, out _);
            uint parentPid = 0;
            long selfCt = 0;
            foreach (var r in raw)
            {
                if (r.Pid == selfPid)
                {
                    parentPid = r.ParentPid;
                    selfCt = r.CreateTime;
                    break;
                }
            }
            if (parentPid <= 4) return 0;
            foreach (var r in raw)
            {
                if (r.Pid == parentPid && r.CreateTime <= selfCt)
                {
                    IntPtr h = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, parentPid);
                    if (h == IntPtr.Zero) return 0;
                    try
                    {
                        var (cmd, denied) = TryQueryCommandLine(h);
                        if (!denied && ContainsArgumentToken(cmd, "--apply-update"))
                            return parentPid;
                    }
                    finally { Kernel32Api.CloseHandle(h); }
                    break;
                }
            }
        }
        catch { }
        return 0;
    }

    private static uint GetSelfSessionId()
    {
        Kernel32Api.ProcessIdToSessionId((uint)Environment.ProcessId, out uint sid);
        return sid;
    }

    private static byte[]? TryGetCurrentUserSidBytes()
    {
        try
        {
            var sid = WindowsIdentity.GetCurrent().User;
            if (sid == null) return null;
            byte[] bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    private static (bool SameUser, bool IsHighIlOrAbove, bool AccessDenied) CheckTokenUserAndIntegrity(
        IntPtr hProc, byte[]? selfSid)
    {
        if (selfSid == null) return (false, false, false);
        if (!Advapi32Api.OpenProcessToken(hProc, NativeConstants.TOKEN_QUERY, out IntPtr hToken))
        {
            int err = Marshal.GetLastWin32Error();
            return (false, false, err == NativeConstants.ERROR_ACCESS_DENIED);
        }

        try
        {
            byte* userBuf = stackalloc byte[128];
            if (!Advapi32Api.GetTokenInformation(hToken, NativeConstants.TokenUser, (IntPtr)userBuf, 128, out _))
            {
                int err = Marshal.GetLastWin32Error();
                return (false, false, err == NativeConstants.ERROR_ACCESS_DENIED);
            }
            IntPtr pSid = *(IntPtr*)userBuf;
            if (pSid == IntPtr.Zero) return (false, false, false);

            var targetSid = new SecurityIdentifier(pSid);
            byte[] targetBytes = new byte[targetSid.BinaryLength];
            targetSid.GetBinaryForm(targetBytes, 0);
            bool sameUser = targetBytes.AsSpan().SequenceEqual(selfSid);
            if (!sameUser) return (false, false, false);

            bool isHighIl = false;
            byte* ilBuf = stackalloc byte[128];
            if (Advapi32Api.GetTokenInformation(hToken, NativeConstants.TokenIntegrityLevel, (IntPtr)ilBuf, 128, out _))
            {
                IntPtr pIlSid = *(IntPtr*)ilBuf;
                if (pIlSid != IntPtr.Zero)
                {
                    byte subAuthCount = Marshal.ReadByte(pIlSid, 1);
                    if (subAuthCount > 0)
                    {
                        uint rid = unchecked((uint)Marshal.ReadInt32(pIlSid, 8 + (subAuthCount - 1) * 4));
                        isHighIl = rid >= NativeConstants.SECURITY_MANDATORY_HIGH_RID;
                    }
                }
            }

            return (true, isHighIl, false);
        }
        catch
        {
            return (false, false, false);
        }
        finally
        {
            Kernel32Api.CloseHandle(hToken);
        }
    }

    private static string QueryExePath(IntPtr hProc)
    {
        char* buf = stackalloc char[1024];
        uint len = 1024;
        return Kernel32Api.QueryFullProcessImageNameW(hProc, 0, buf, ref len) && len > 0
            ? new string(buf, 0, (int)len)
            : "";
    }

    private static (string CommandLine, bool AccessDenied) TryQueryCommandLine(IntPtr hProc)
    {
        uint bufSize = 4096;
        IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            int status = NtApi.NtQueryInformationProcess(
                hProc, NativeConstants.ProcessCommandLineInformation, buf, bufSize, out uint needed);
            if ((status == NativeConstants.STATUS_INFO_LENGTH_MISMATCH ||
                 status == NativeConstants.STATUS_BUFFER_OVERFLOW ||
                 status == NativeConstants.STATUS_BUFFER_TOO_SMALL) &&
                needed > bufSize && needed <= 1024 * 1024)
            {
                buf = Marshal.ReAllocHGlobal(buf, (IntPtr)needed);
                bufSize = needed;
                status = NtApi.NtQueryInformationProcess(
                    hProc, NativeConstants.ProcessCommandLineInformation, buf, bufSize, out _);
            }

            if (status == NativeConstants.STATUS_ACCESS_DENIED)
                return ("", true);
            if (status != NativeConstants.STATUS_SUCCESS)
                return ("", false);

            var us = *(UNICODE_STRING*)buf;
            if (us.Buffer == IntPtr.Zero || us.Length == 0)
                return ("", false);
            int chars = Math.Min(us.Length / 2, 16384);
            return (Marshal.PtrToStringUni(us.Buffer, chars) ?? "", false);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }
}
