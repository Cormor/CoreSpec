using System.Text.Json;
using static CoreSpec.Native.NativeConstants;

namespace CoreSpec.Control;

/// <summary>
/// One writer owns the on-disk recovery state. A failed commit must not publish
/// uncommitted state to either the engine or a caller inspecting the ledger.
/// </summary>
public sealed class GovernanceRecoveryLedger
{
    private readonly object _gate = new();
    private readonly string _path;
    private GovernanceRecoveryState _state = new();
    public string? LastLoadError { get; private set; }

    public GovernanceRecoveryLedger(string? path = null)
    {
        _path = Path.GetFullPath(path ?? Path.Combine(CoreSpecPaths.LocalAppDir, "governance-recovery.json"));
        Load();
    }

    private static GovernanceRestraintRecord Copy(GovernanceRestraintRecord item) => item with
    {
        OriginalCpuSetIds = item.OriginalCpuSetIds?.ToArray(),
        AppliedCpuSetIds = item.AppliedCpuSetIds?.ToArray()
    };

    public GovernanceRecoveryState GetSnapshot()
    {
        lock (_gate) return _state with { Restraints = _state.Restraints.Select(Copy).ToList() };
    }

    private static bool ValidSets(uint[] ids) =>
        ids.Length <= 4096 && !ids.Contains(0u) && ids.Distinct().Count() == ids.Length;

    private static bool Valid(GovernanceRestraintRecord? item)
    {
        if (item == null || item.Pid is 0 or 4 || item.Pid == (uint)Environment.ProcessId ||
            item.CreateTime <= 0 || string.IsNullOrWhiteSpace(item.ProcessName) ||
            item.ProcessName.Length > 260 || item.ProcessName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            GovernanceStore.IsProtectedName(item.ProcessName) ||
            item.Owner is not ("ProBalance" or "CpuLimiter" or "Watchdog")) return false;
        if (item.OriginalPriorityClass.HasValue != item.AppliedPriorityClass.HasValue ||
            item.OriginalAffinityMask.HasValue != item.AppliedAffinityMask.HasValue ||
            (item.OriginalCpuSetIds == null) != (item.AppliedCpuSetIds == null) ||
            item.OriginalIoPriority.HasValue != item.AppliedIoPriority.HasValue) return false;

        if (item.OriginalPriorityClass is uint priority &&
            (item.Owner != "ProBalance" ||
             priority is not (IDLE_PRIORITY_CLASS or BELOW_NORMAL_PRIORITY_CLASS or NORMAL_PRIORITY_CLASS or ABOVE_NORMAL_PRIORITY_CLASS) ||
             item.AppliedPriorityClass is not (IDLE_PRIORITY_CLASS or BELOW_NORMAL_PRIORITY_CLASS))) return false;
        if (item.OriginalAffinityMask is ulong mask &&
            (item.Owner != "CpuLimiter" || mask == 0 || item.AppliedAffinityMask == 0 ||
             (item.AppliedAffinityMask & mask) != item.AppliedAffinityMask)) return false;
        if (item.OriginalCpuSetIds is { } sets &&
            (item.Owner is not ("ProBalance" or "CpuLimiter") ||
             !ValidSets(sets) || item.AppliedCpuSetIds is not { Length: > 0 } applied || !ValidSets(applied))) return false;
        if (item.OriginalIoPriority is int origIo &&
            (item.Owner != "Watchdog" || origIo is < 1 or > 3 ||
             item.AppliedIoPriority is not (0 or 1) || item.AppliedIoPriority.Value >= origIo)) return false;
        return item.OriginalPriorityClass.HasValue || item.OriginalAffinityMask.HasValue ||
               item.OriginalCpuSetIds != null || item.OriginalIoPriority.HasValue;
    }

    private static bool Conflicts(GovernanceRestraintRecord a, GovernanceRestraintRecord b) =>
        a.Pid == b.Pid && a.CreateTime == b.CreateTime &&
        (a.Owner == b.Owner ||
         (a.OriginalPriorityClass.HasValue && !a.PriorityReleased && b.OriginalPriorityClass.HasValue && !b.PriorityReleased) ||
         (a.OriginalAffinityMask.HasValue && !a.AffinityReleased && b.OriginalAffinityMask.HasValue && !b.AffinityReleased) ||
         (a.OriginalCpuSetIds != null && !a.CpuSetsReleased && b.OriginalCpuSetIds != null && !b.CpuSetsReleased) ||
         (a.OriginalIoPriority.HasValue && !a.IoPriorityReleased && b.OriginalIoPriority.HasValue && !b.IoPriorityReleased));

    private static bool IsPlan(string? id) => Guid.TryParse(id, out var guid) && guid != Guid.Empty;

    public GovernanceRecoveryState Load()
    {
        lock (_gate)
        {
            try
            {
                var raw = GovernanceFile.Read<GovernanceRecoveryState>(_path);
                var valid = new List<GovernanceRestraintRecord>();
                foreach (var group in (raw.Restraints ?? new()).Where(Valid).GroupBy(x => (x.Pid, x.CreateTime)))
                {
                    // Pairwise check across unreleased attributes (supports up to 3 owners: ProBalance/CpuLimiter/Watchdog).
                    var items = group.ToArray();
                    bool conflict = false;
                    for (int i = 0; i < items.Length && !conflict; i++)
                        for (int j = i + 1; j < items.Length && !conflict; j++)
                            if (Conflicts(items[i], items[j])) conflict = true;
                    if (!conflict) valid.AddRange(items);
                }
                _state = IsPlan(raw.OriginalPowerPlanGuid) && IsPlan(raw.ActiveTargetPowerPlanGuid)
                    ? raw with { Restraints = valid }
                    : new GovernanceRecoveryState { Restraints = valid };
                LastLoadError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or JsonException or ArgumentException or NotSupportedException)
            {
                LastLoadError = ex.GetType().Name;
                _state = new();
            }
            return GetSnapshot();
        }
    }

    private void Commit(GovernanceRecoveryState next)
    {
        if (LastLoadError != null)
            throw new InvalidDataException("恢复账本读取失败，拒绝覆盖原文件。");
        GovernanceFile.Commit(_path, next);
        _state = next;
    }

    public void UpsertRestraint(GovernanceRestraintRecord record)
    {
        lock (_gate)
        {
            var item = Copy(record);
            if (!Valid(item)) throw new ArgumentException("临时控制记录不符合恢复白名单。");
            var next = _state.Restraints.Where(x =>
                x.Pid != item.Pid || x.CreateTime != item.CreateTime || x.Owner != item.Owner).ToList();
            if (next.Any(x => Conflicts(x, item)))
                throw new InvalidOperationException("临时控制属性已有其他所有者。");
            next.Add(item);
            Commit(_state with { Restraints = next });
        }
    }

    public bool RemoveRestraint(uint pid, long createTime, string? owner = null)
    {
        lock (_gate)
        {
            var next = _state.Restraints.Where(x =>
                x.Pid != pid || x.CreateTime != createTime || (owner != null && x.Owner != owner)).ToList();
            if (next.Count == _state.Restraints.Count) return false;
            Commit(_state with { Restraints = next });
            return true;
        }
    }

    public void SetPowerPlanState(string original, string target)
    {
        if (!IsPlan(original) || !IsPlan(target)) throw new ArgumentException("电源方案标识无效。");
        lock (_gate)
        {
            Commit(_state with
            {
                OriginalPowerPlanGuid = Guid.Parse(original).ToString("D"),
                ActiveTargetPowerPlanGuid = Guid.Parse(target).ToString("D")
            });
        }
    }

    public void SetPowerPlanState(Guid original, Guid target) =>
        SetPowerPlanState(original.ToString("D"), target.ToString("D"));

    public void ClearPowerPlanState()
    {
        lock (_gate)
        {
            if (_state.OriginalPowerPlanGuid == null && _state.ActiveTargetPowerPlanGuid == null) return;
            Commit(_state with { OriginalPowerPlanGuid = null, ActiveTargetPowerPlanGuid = null });
        }
    }
}
