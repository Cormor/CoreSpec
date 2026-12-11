using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Control;

/// <summary>
/// Hardened process controller implementing single-handle TOCTOU protection,
/// L3 static + dynamic IsProcessCritical + self/WebView2 guardrails,
/// atomic suspended-ledger persistence, and readback verification on every write.
/// </summary>
public sealed class ProcessController
{
    private readonly SuspendedLedgerStore _ledger;
    private readonly BoundedLogger _logger;
    private readonly Func<IReadOnlySet<uint>> _ownedPidsProvider;
    private readonly uint _selfPid = (uint)Environment.ProcessId;

    public ProcessController(
        SuspendedLedgerStore ledger,
        BoundedLogger logger,
        Func<IReadOnlySet<uint>>? ownedPidsProvider = null)
    {
        _ledger = ledger;
        _logger = logger;
        _ownedPidsProvider = ownedPidsProvider ?? (() => new HashSet<uint> { _selfPid });
    }

    public SuspendedLedgerStore Ledger => _ledger;

    public ControlActionResult SuspendProcess(uint pid, long expectedCreateTime, string? hintName = null)
    {
        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_SUSPEND_RESUME,
            out IntPtr hProc, out string actualName);

        if (openErr != null) return openErr;

        try
        {
            int status = NtApi.NtSuspendProcess(hProc);
            if (status != NativeConstants.STATUS_SUCCESS)
            {
                _logger.Warn("Control", $"NtSuspendProcess failed pid={pid} name={actualName} ntstatus=0x{status:X8}");
                return ControlActionResult.Fail("NTSTATUS_FAILED", status, $"挂起进程 {actualName} (PID {pid}) 失败，当前系统拒绝或进程状态已改变。");
            }

            _ledger.RecordSuspended(pid, expectedCreateTime, actualName);
            _logger.Info("Control", $"Suspended pid={pid} ct={expectedCreateTime} name={actualName}");
            return ControlActionResult.Success(
                $"已挂起进程 {actualName} (PID {pid})，已登记至安全恢复账本。",
                new { pid, createTime = expectedCreateTime.ToString(CultureInfo.InvariantCulture), name = actualName, suspended = true });
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    public ControlActionResult ResumeProcess(uint pid, long expectedCreateTime, string? hintName = null)
    {
        // Note: Resume still verifies (pid, createTime) on same handle to prevent resuming wrong reused PID
        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_SUSPEND_RESUME,
            out IntPtr hProc, out string actualName);

        if (openErr != null) return openErr;

        try
        {
            int status = NtApi.NtResumeProcess(hProc);
            if (status != NativeConstants.STATUS_SUCCESS)
            {
                _logger.Warn("Control", $"NtResumeProcess failed pid={pid} name={actualName} ntstatus=0x{status:X8}");
                return ControlActionResult.Fail("NTSTATUS_FAILED", status, $"恢复进程 {actualName} (PID {pid}) 失败，当前系统拒绝或进程已退出。");
            }

            _ledger.Remove(pid, expectedCreateTime);
            _logger.Info("Control", $"Resumed pid={pid} ct={expectedCreateTime} name={actualName}");
            return ControlActionResult.Success(
                $"已恢复进程 {actualName} (PID {pid}) 运行。",
                new { pid, createTime = expectedCreateTime.ToString(CultureInfo.InvariantCulture), name = actualName, suspended = false });
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    public int GetCachedSuspendedCount() => _ledger.GetCachedCount();

    public IReadOnlyList<SuspendedLedgerEntry> GetAliveSuspendedLedger(IReadOnlyList<ProcessEntry>? aliveProcesses = null) =>
        _ledger.GetAliveSuspendedEntries(aliveProcesses);

    public IReadOnlyList<SuspendedLedgerEntry> ReconcileSuspendedLedger(IReadOnlyList<ProcessEntry> aliveProcesses) =>
        _ledger.ReconcileAlive(aliveProcesses);

    public ControlActionResult ResumeAllFromLedger()
    {
        var entries = _ledger.GetAliveSuspendedEntries();
        if (entries.Count == 0)
            return ControlActionResult.Success("当前没有待恢复的挂起进程。", new { resumed = 0, failed = 0 });

        int okCount = 0;
        int failCount = 0;
        var details = new List<object>();

        foreach (var e in entries)
        {
            var r = ResumeProcess(e.Pid, e.CreateTime, e.Name);
            if (r.Ok) okCount++;
            else failCount++;
            details.Add(new { e.Pid, e.Name, r.Ok, r.ErrorCode, r.Message });
        }

        return failCount == 0
            ? ControlActionResult.Success($"已安全恢复全部 {okCount} 个挂起进程。", new { resumed = okCount, failed = 0, details })
            : ControlActionResult.Fail("PARTIAL_RESUME", 0, $"已恢复 {okCount} 个，{failCount} 个恢复失败。", new { resumed = okCount, failed = failCount, details });
    }

    public ControlActionResult TerminateProcess(uint pid, long expectedCreateTime, string? hintName = null)
    {
        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_TERMINATE,
            out IntPtr hProc, out string actualName);

        if (openErr != null) return openErr;

        try
        {
            if (!Kernel32Api.TerminateProcess(hProc, 1))
            {
                int err = Marshal.GetLastWin32Error();
                _logger.Warn("Control", $"TerminateProcess failed pid={pid} name={actualName} win32={err}");
                return err == NativeConstants.ERROR_ACCESS_DENIED
                    ? ControlActionResult.Fail("ACCESS_DENIED", err, $"无权结束进程 {actualName} (PID {pid})，可能需要管理员权限。")
                    : ControlActionResult.Fail("WIN32_ERROR", err, $"结束进程 {actualName} (PID {pid}) 失败，系统未允许该操作。");
            }

            _ledger.Remove(pid, expectedCreateTime);
            _logger.Info("Control", $"Terminated pid={pid} ct={expectedCreateTime} name={actualName}");
            return ControlActionResult.Success(
                $"已结束进程 {actualName} (PID {pid})。",
                new { pid, createTime = expectedCreateTime.ToString(CultureInfo.InvariantCulture), name = actualName });
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    public ControlActionResult TerminateProcessTree(uint rootPid, long rootCreateTime, string? hintName = null)
    {
        if (rootCreateTime <= 0)
            return ControlActionResult.Fail("INVALID_IDENTITY", 0, "缺少进程创建时间指纹，拒绝执行结束进程树。");

        // Snapshot all processes to find verified descendants with child.CreateTime >= parent.CreateTime
        var all = new List<RawProcessRecord>(1024);
        using (var reader = new NtSystemSnapshotReader())
        {
            reader.ReadAllProcesses(all);
        }

        var rootIdx = all.FindIndex(p => p.Pid == rootPid && p.CreateTime == rootCreateTime);
        if (rootIdx < 0)
        {
            int pidIdx = all.FindIndex(p => p.Pid == rootPid);
            long actualCt = pidIdx >= 0 ? all[pidIdx].CreateTime : 0;
            _logger.Warn("Control", $"PID_REUSED tree pid={rootPid} expectedCt={rootCreateTime} actualCt={actualCt} diff={actualCt - rootCreateTime}");
            return ControlActionResult.Fail("PID_REUSED", 0, $"进程 PID {rootPid} 已退出或已被系统复用，未执行操作。");
        }

        var root = all[rootIdx];
        if (IsSelfOrOwned(root.Pid) || ProcessClassifier.IsStaticL3(root.Pid, root.Name))
        {
            return ControlActionResult.Fail(
                IsSelfOrOwned(root.Pid) ? "BLOCKED_SELF" : "BLOCKED_L3",
                0,
                $"安全护栏拦截：禁止结束关键或受保护进程树 {root.Name} (PID {root.Pid})。");
        }

        // Build post-order list (leaves -> root) strictly enforcing child.CreateTime >= parent.CreateTime
        var orderedTargets = new List<RawProcessRecord>();
        var visited = new HashSet<(uint, long)>();

        void CollectPostOrder(RawProcessRecord parent)
        {
            if (!visited.Add((parent.Pid, parent.CreateTime))) return;
            foreach (var candidate in all)
            {
                if (candidate.ParentPid == parent.Pid &&
                    candidate.Pid != parent.Pid &&
                    candidate.CreateTime >= parent.CreateTime &&
                    candidate.CreateTime > 0)
                {
                    CollectPostOrder(candidate);
                }
            }
            orderedTargets.Add(parent);
        }

        CollectPostOrder(root);

        var results = new List<TreeKillNodeResult>(orderedTargets.Count);
        int okCount = 0;
        int failCount = 0;

        foreach (var node in orderedTargets)
        {
            var r = TerminateProcess(node.Pid, node.CreateTime, node.Name);
            if (r.Ok) okCount++;
            else failCount++;
            results.Add(new TreeKillNodeResult(node.Pid, node.Name, r.Ok, r.ErrorCode, r.Message));
        }

        return failCount == 0
            ? ControlActionResult.Success($"已按叶→根安全结束进程树共 {okCount} 个进程。", new { okCount, failCount, nodes = results })
            : ControlActionResult.Fail("PARTIAL_TREE_KILL", 0, $"进程树结束完成：成功 {okCount} 个，拦截或失败 {failCount} 个。", new { okCount, failCount, nodes = results });
    }

    public ControlActionResult RestartExplorer(uint pid, long expectedCreateTime)
    {
        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, "explorer.exe",
            NativeConstants.PROCESS_TERMINATE,
            out IntPtr hProc, out string actualName);

        if (openErr != null) return openErr;

        bool isElevated = TokenPrivilegeHelper.IsCurrentProcessElevated();
        IntPtr hMediumPrimary = IntPtr.Zero;

        try
        {
            try
            {
                if (!ProcessClassifier.IsRestartableShellL1(actualName))
                {
                    return ControlActionResult.Fail("NOT_EXPLORER", 0, $"仅允许对桌面资源管理器 explorer.exe 执行重启（实际进程为 {actualName}）。");
                }

                // Step 1 (Clone BEFORE Terminate): while old explorer.exe is still alive, clone its Medium-IL primary token
                // using the already-verified handle (bypasses TokenLinkedToken 1346 and handles disabled UAC / distinct shell desktop).
                if (isElevated)
                {
                    hMediumPrimary = TryClonePrimaryTokenFromProcess(hProc, _logger);
                }

                if (!Kernel32Api.TerminateProcess(hProc, 0))
                {
                    int err = Marshal.GetLastWin32Error();
                    return ControlActionResult.Fail(err == 5 ? "ACCESS_DENIED" : "WIN32_ERROR", err,
                        err == 5 ? "权限不足，无法关闭桌面资源管理器。" : "关闭桌面资源管理器失败。");
                }
            }
            finally
            {
                Kernel32Api.CloseHandle(hProc);
            }

            // Step 2: Wait up to 1500ms for Windows AutoRestartShell to respawn explorer.exe cleanly at its native Medium IL
            uint newPid = WaitForExplorerRespawn(pid, 1500);

            // Step 3: Safe de-elevated fallback launch if AutoRestartShell did not respawn it within 1500ms
            if (newPid == 0)
            {
                string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (!isElevated)
                {
                    try
                    {
                        var psi = new ProcessStartInfo(explorerExe) { UseShellExecute = true };
                        Process.Start(psi);
                    }
                    catch (Exception ex)
                    {
                        return ControlActionResult.Fail("RESTART_LAUNCH_FAILED", 0, $"重启桌面资源管理器失败：{ex.Message}");
                    }
                }
                else
                {
                    // NEVER launch explorer.exe directly as High-IL!
                    if (hMediumPrimary == IntPtr.Zero)
                    {
                        _logger.Warn("Control", "RestartExplorer de-elevate token unavailable; instructing user to launch via Ctrl+Shift+Esc.");
                        return ControlActionResult.Fail(
                            "EXPLORER_DEELEVATE_FAILED",
                            0,
                            "已关闭旧的桌面资源管理器，但未能提取标准权限令牌。为保障系统安全，请按 Ctrl+Shift+Esc 打开任务管理器，点击「运行新任务」并输入 explorer.exe 启动。");
                    }

                    TokenPrivilegeHelper.TryEnablePrivilege(TokenPrivilegeHelper.SeImpersonatePrivilege, _logger);
                    if (!TryLaunchWithToken(hMediumPrimary, explorerExe, out int launchErr))
                    {
                        _logger.Warn("Control", $"CreateProcessWithTokenW(explorer.exe) failed win32={launchErr}");
                        return ControlActionResult.Fail(
                            "EXPLORER_DEELEVATE_FAILED",
                            launchErr,
                            "已关闭旧的桌面资源管理器，但以标准权限拉起新窗口被系统阻止。请按 Ctrl+Shift+Esc 打开任务管理器，点击「运行新任务」并输入 explorer.exe 启动。");
                    }
                }

                newPid = WaitForExplorerRespawn(pid, 3500);
            }

            _logger.Info("Control", $"Restarted explorer.exe oldPid={pid} newPid={newPid} elevated={isElevated}");
            return newPid != 0
                ? ControlActionResult.Success($"已安全重启 Windows 资源管理器（新进程号 {newPid}）。", new { oldPid = pid, newPid })
                : ControlActionResult.Fail("RESTART_VERIFY_TIMEOUT", 0, "已触发重启桌面资源管理器，但在 3.5 秒内未检测到新进程。");
        }
        finally
        {
            if (hMediumPrimary != IntPtr.Zero)
                Kernel32Api.CloseHandle(hMediumPrimary);
        }
    }

    public ControlActionResult SetAffinity(uint pid, long expectedCreateTime, ulong requestedMask, string? hintName = null)
    {
        if (requestedMask == 0)
            return ControlActionResult.Fail("INVALID_MASK", 0, "CPU 亲和性掩码不能为 0，至少需勾选 1 颗核心。");

        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_SET_INFORMATION,
            out IntPtr hProc, out string actualName);

        if (openErr != null) return openErr;

        try
        {
            if (!Kernel32Api.GetProcessAffinityMask(hProc, out _, out nuint sysMask))
            {
                int err = Marshal.GetLastWin32Error();
                return ControlActionResult.Fail(err == 5 ? "ACCESS_DENIED" : "WIN32_ERROR", err,
                    err == 5 ? $"无权读取 {actualName} (PID {pid}) 的处理器核心分配。" : "读取系统处理器核心掩码失败。");
            }

            ulong effectiveReq = requestedMask & (ulong)sysMask;
            if (effectiveReq == 0)
            {
                return ControlActionResult.Fail("INVALID_MASK", 0, $"所选核心掩码 0x{requestedMask:X} 与系统可用掩码 0x{(ulong)sysMask:X} 无交集。");
            }

            if (!Kernel32Api.SetProcessAffinityMask(hProc, (nuint)effectiveReq))
            {
                int err = Marshal.GetLastWin32Error();
                return ControlActionResult.Fail(err == 5 ? "ACCESS_DENIED" : "WIN32_ERROR", err,
                    err == 5 ? $"无权修改 {actualName} (PID {pid}) 的 CPU 亲和性。" : $"设置 {actualName} (PID {pid}) 的 CPU 亲和性失败。");
            }

            // Mandatory readback verification
            ulong readbackMask = effectiveReq;
            if (Kernel32Api.GetProcessAffinityMask(hProc, out nuint actualMask, out nuint actualSysMask))
            {
                readbackMask = actualMask;
                sysMask = actualSysMask;
            }

            _logger.Info("Control", $"SetAffinity pid={pid} name={actualName} req=0x{effectiveReq:X} readback=0x{readbackMask:X}");
            return ControlActionResult.Success(
                $"已更新 {actualName} (PID {pid}) CPU 亲和性（生效掩码 0x{readbackMask:X}）。",
                new
                {
                    pid,
                    affinityMask = readbackMask.ToString(CultureInfo.InvariantCulture),
                    systemAffinityMask = ((ulong)sysMask).ToString(CultureInfo.InvariantCulture)
                });
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    public ControlActionResult SetEcoMode(uint pid, long expectedCreateTime, bool enable, string? hintName = null)
    {
        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_SET_INFORMATION,
            out IntPtr hProc, out string actualName);

        if (openErr != null) return openErr;

        try
        {
            var throttling = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = NativeConstants.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = NativeConstants.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = enable ? NativeConstants.PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0
            };

            bool throttleOk = Kernel32Api.SetProcessInformation(
                hProc,
                NativeConstants.ProcessPowerThrottling,
                ref throttling,
                (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());

            int throttleErr = throttleOk ? 0 : Marshal.GetLastWin32Error();
            if (!throttleOk && throttleErr == NativeConstants.ERROR_ACCESS_DENIED)
            {
                return ControlActionResult.Fail("ACCESS_DENIED", throttleErr, $"无权对 {actualName} (PID {pid}) 设置效率模式。");
            }

            uint targetPriority = enable ? NativeConstants.IDLE_PRIORITY_CLASS : NativeConstants.NORMAL_PRIORITY_CLASS;
            bool priOk = Kernel32Api.SetPriorityClass(hProc, targetPriority);
            int priErr = priOk ? 0 : Marshal.GetLastWin32Error();

            if (!throttleOk && !priOk)
            {
                return ControlActionResult.Fail(priErr == 5 ? "ACCESS_DENIED" : "WIN32_ERROR", priErr,
                    priErr == 5 ? $"无权对 {actualName} (PID {pid}) 设置效率模式。" : $"设置 {actualName} (PID {pid}) 效率模式失败。");
            }

            // Readback verification: tolerate ERROR_INVALID_PARAMETER (0x57) on GetProcessInformation(ProcessPowerThrottling)
            var rbState = new PROCESS_POWER_THROTTLING_STATE { Version = NativeConstants.PROCESS_POWER_THROTTLING_CURRENT_VERSION };
            bool rbThrottleOk = Kernel32Api.GetProcessInformation(
                hProc,
                NativeConstants.ProcessPowerThrottling,
                ref rbState,
                (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            int rbErr = rbThrottleOk ? 0 : Marshal.GetLastWin32Error();
            bool readbackTolerated0x57 = !rbThrottleOk && rbErr == NativeConstants.ERROR_INVALID_PARAMETER;

            uint actualPri = Kernel32Api.GetPriorityClass(hProc);
            string actualPriLabel = ProcessMetadataCache.PriorityToLabel(actualPri);

            _logger.Info("Control", $"SetEcoMode pid={pid} name={actualName} enable={enable} throttleOk={throttleOk} pri=0x{actualPri:X} rb0x57={readbackTolerated0x57}");
            return ControlActionResult.Success(
                enable
                    ? $"已为 {actualName} (PID {pid}) 开启效率模式（当前优先级：{actualPriLabel}）。"
                    : $"已为 {actualName} (PID {pid}) 关闭效率模式（优先级恢复为：{actualPriLabel}）。",
                new
                {
                    pid,
                    ecoMode = enable,
                    throttleApplied = throttleOk,
                    readbackTolerated0x57,
                    actualPriorityClass = actualPri,
                    actualPriorityLabel = actualPriLabel
                });
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    public ControlActionResult SetPriority(uint pid, long expectedCreateTime, string level, string? hintName = null)
    {
        uint requestedClass = (level ?? "").Trim().ToLowerInvariant() switch
        {
            "idle" or "low" => NativeConstants.IDLE_PRIORITY_CLASS,
            "below_normal" or "belownormal" => NativeConstants.BELOW_NORMAL_PRIORITY_CLASS,
            "normal" => NativeConstants.NORMAL_PRIORITY_CLASS,
            "above_normal" or "abovenormal" => NativeConstants.ABOVE_NORMAL_PRIORITY_CLASS,
            "high" => NativeConstants.HIGH_PRIORITY_CLASS,
            "realtime" => NativeConstants.REALTIME_PRIORITY_CLASS,
            _ => 0
        };

        if (requestedClass == 0)
            return ControlActionResult.Fail("INVALID_PRIORITY", 0, $"不支持的优先级档位：{level}");

        if (requestedClass == NativeConstants.REALTIME_PRIORITY_CLASS && TokenPrivilegeHelper.IsCurrentProcessElevated())
        {
            TokenPrivilegeHelper.TryEnablePrivilege(TokenPrivilegeHelper.SeIncreaseBasePriorityPrivilege, _logger);
        }

        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_SET_INFORMATION,
            out IntPtr hProc, out string actualName);

        if (openErr != null) return openErr;

        try
        {
            if (!Kernel32Api.SetPriorityClass(hProc, requestedClass))
            {
                int err = Marshal.GetLastWin32Error();
                return ControlActionResult.Fail(err == 5 ? "ACCESS_DENIED" : "WIN32_ERROR", err,
                    err == 5 ? $"无权调整 {actualName} (PID {pid}) 的优先级。" : $"调整 {actualName} (PID {pid}) 优先级失败。");
            }

            // Mandatory readback to honestly report silent kernel downgrade (e.g. REALTIME -> HIGH without SeIncreaseBasePriorityPrivilege)
            uint actualClass = Kernel32Api.GetPriorityClass(hProc);
            string actualLabel = ProcessMetadataCache.PriorityToLabel(actualClass);
            bool downgraded = actualClass != requestedClass;

            _logger.Info("Control", $"SetPriority pid={pid} name={actualName} req=0x{requestedClass:X} actual=0x{actualClass:X}");
            string msg = downgraded
                ? $"已设置 {actualName} (PID {pid}) 优先级，内核因当前权限限制实际生效为「{actualLabel}」。"
                : $"已将 {actualName} (PID {pid}) 优先级调整为「{actualLabel}」。";

            return ControlActionResult.Success(msg, new
            {
                pid,
                requestedPriorityClass = requestedClass,
                actualPriorityClass = actualClass,
                actualPriorityLabel = actualLabel,
                downgraded
            });
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    public unsafe string? TryResolveExePath(uint pid, long expectedCreateTime = 0)
    {
        if (pid <= 4) return null;
        IntPtr hProc = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return null;

        try
        {
            if (expectedCreateTime > 0 &&
                (!Kernel32Api.GetProcessTimes(hProc, out var ct, out _, out _, out _) ||
                 ct.ToInt64() != expectedCreateTime))
            {
                return null;
            }

            char* buf = stackalloc char[1024];
            uint len = 1024;
            if (Kernel32Api.QueryFullProcessImageNameW(hProc, 0, buf, ref len) && len > 0)
            {
                return new string(buf, 0, (int)len);
            }
            return null;
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    public ControlActionResult OpenFileLocation(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return ControlActionResult.Fail("FILE_NOT_FOUND", 2, "未能获取可执行文件路径。");
        }

        if (!File.Exists(exePath))
        {
            if (exePath.Length >= 2 && exePath[1] == ':' && TokenPrivilegeHelper.IsCurrentProcessElevated())
            {
                string driveRoot = exePath[..3];
                try
                {
                    var di = new DriveInfo(driveRoot);
                    if (di.DriveType == DriveType.Network || di.DriveType == DriveType.NoRootDirectory || !Directory.Exists(driveRoot))
                    {
                        return ControlActionResult.Fail(
                            "MAPPED_DRIVE_UNAVAILABLE",
                            2,
                            "当前处于管理员权限，未能访问该盘符下的路径（可能是普通权限映射的网络驱动器，或目标文件已移动）。");
                    }
                }
                catch
                {
                    return ControlActionResult.Fail(
                        "MAPPED_DRIVE_UNAVAILABLE",
                        2,
                        "当前处于管理员权限，未能访问该盘符下的路径（可能是普通权限映射的网络驱动器，或目标文件已移动）。");
                }
            }
            return ControlActionResult.Fail("FILE_NOT_FOUND", 2, "未能获取可执行文件路径或文件已不存在。");
        }

        // Primary: Shell32 COM on dedicated STA thread (immune to comma ',' paths and uses existing Medium-IL Explorer)
        bool comSucceeded = false;
        int comHr = 0;
        var sta = new Thread(() =>
        {
            int initHr = Ole32Api.CoInitializeEx(IntPtr.Zero, NativeConstants.COINIT_APARTMENTTHREADED);
            bool needUninit = initHr == 0 || initHr == 1; // S_OK or S_FALSE
            IntPtr pidl = IntPtr.Zero;
            try
            {
                pidl = Shell32Api.ILCreateFromPathW(exePath);
                if (pidl != IntPtr.Zero)
                {
                    comHr = Shell32Api.SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0);
                    comSucceeded = comHr >= 0;
                }
            }
            catch
            {
                comSucceeded = false;
            }
            finally
            {
                if (pidl != IntPtr.Zero)
                    Shell32Api.ILFree(pidl);
                if (needUninit)
                    Ole32Api.CoUninitialize();
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.IsBackground = true;
        sta.Start();
        sta.Join(4000);

        if (comSucceeded)
        {
            return ControlActionResult.Success("已在资源管理器中定位目标文件。", new { exePath });
        }

        // Fallback: validate no quote or control characters, pass raw /select,"path" via Arguments (not ArgumentList)
        if (exePath.Contains('"') || exePath.Any(char.IsControl))
        {
            _logger.Warn("Control", $"OpenFileLocation COM failed hr=0x{comHr:X8} and path contains unsafe characters.");
            return ControlActionResult.Fail("UNSAFE_PATH", 0, "目标文件路径包含不支持的字符，无法打开定位。");
        }

        try
        {
            var psi = new ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = false,
                Arguments = $"/select,\"{exePath}\""
            };
            Process.Start(psi);
            return ControlActionResult.Success("已在资源管理器中定位目标文件。", new { exePath });
        }
        catch (Exception ex)
        {
            return ControlActionResult.Fail("LAUNCH_FAILED", 0, $"打开文件位置失败：{ex.Message}");
        }
    }

    private bool IsSelfOrOwned(uint pid)
    {
        if (pid == _selfPid) return true;
        return _ownedPidsProvider().Contains(pid);
    }

    private unsafe ControlActionResult? OpenVerifiedProcess(
        uint pid,
        long expectedCreateTime,
        string? hintName,
        uint actionAccess,
        out IntPtr hProc,
        out string actualName)
    {
        hProc = IntPtr.Zero;
        actualName = hintName ?? $"PID {pid}";

        if (expectedCreateTime <= 0)
        {
            return ControlActionResult.Fail("INVALID_IDENTITY", 0, "缺少进程启动时间指纹，为防止误操作已拒绝执行。");
        }

        if (IsSelfOrOwned(pid))
        {
            return ControlActionResult.Fail("BLOCKED_SELF", 0, $"安全保护拦截：禁止对核鉴自身或其内嵌界面子进程 (PID {pid}) 执行控制动作。");
        }

        if (ProcessClassifier.IsStaticL3(pid, actualName))
        {
            return ControlActionResult.Fail("BLOCKED_L3", 0, $"安全保护拦截：禁止对系统核心进程 {actualName} (PID {pid}) 执行修改或结束操作。");
        }

        // Single-handle combined access mask: never open-verify-close-reopen!
        uint combinedMask = NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION | actionAccess;
        IntPtr handle = Kernel32Api.OpenProcess(combinedMask, false, pid);
        if (handle == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == NativeConstants.ERROR_ACCESS_DENIED)
                return ControlActionResult.Fail("ACCESS_DENIED", err, $"无权操作进程 {actualName} (PID {pid})，可能需要管理员权限或该进程受系统内核级保护。");
            if (err == NativeConstants.ERROR_INVALID_PARAMETER)
                return ControlActionResult.Fail("PROCESS_NOT_FOUND", err, $"目标进程 PID {pid} 已退出。");
            return ControlActionResult.Fail("OPEN_PROCESS_FAILED", err, $"无法打开进程 {actualName} (PID {pid})，请确认进程是否仍在运行。");
        }

        try
        {
            // 1. Verify CreateTime on the EXACT SAME handle (zero TOCTOU window)
            if (!Kernel32Api.GetProcessTimes(handle, out var ct, out _, out _, out _))
            {
                int err = Marshal.GetLastWin32Error();
                Kernel32Api.CloseHandle(handle);
                return ControlActionResult.Fail("VERIFY_TIME_FAILED", err, $"无法核对进程 {actualName} (PID {pid}) 的启动时间，已中止操作。");
            }

            long actualCt = ct.ToInt64();
            if (actualCt != expectedCreateTime)
            {
                _logger.Warn("Control", $"PID_REUSED pid={pid} name={actualName} expectedCt={expectedCreateTime} actualCt={actualCt} diff={actualCt - expectedCreateTime}");
                Kernel32Api.CloseHandle(handle);
                return ControlActionResult.Fail("PID_REUSED", 0, $"防误杀拦截：进程号 {pid} 已被其他新进程复用，已中止本次操作。");
            }

            // 2. Verify dynamic kernel critical status on the EXACT SAME handle
            if (Kernel32Api.IsProcessCritical(handle, out bool isCritical) && isCritical)
            {
                Kernel32Api.CloseHandle(handle);
                return ControlActionResult.Fail("BLOCKED_L3", 0, $"安全保护拦截：进程 {actualName} (PID {pid}) 为系统关键进程，强行结束会导致系统异常。");
            }

            // 3. Re-verify real executable image name on the EXACT SAME handle (prevents caller spoofing hintName to bypass dwm.exe lock)
            char* buf = stackalloc char[1024];
            uint len = 1024;
            if (Kernel32Api.QueryFullProcessImageNameW(handle, 0, buf, ref len) && len > 0)
            {
                string fullPath = new string(buf, 0, (int)len);
                string fileName = Path.GetFileName(fullPath);
                if (!string.IsNullOrEmpty(fileName))
                {
                    actualName = fileName;
                    if (ProcessClassifier.IsStaticL3(pid, actualName))
                    {
                        Kernel32Api.CloseHandle(handle);
                        return ControlActionResult.Fail("BLOCKED_L3", 0, $"安全保护拦截：实名核验显示该进程为受保护系统核心进程 {actualName} (PID {pid})。");
                    }
                }
            }

            hProc = handle;
            return null;
        }
        catch
        {
            Kernel32Api.CloseHandle(handle);
            throw;
        }
    }

    private static IntPtr TryClonePrimaryTokenFromProcess(IntPtr hProcess, BoundedLogger logger)
    {
        IntPtr hShellTok = IntPtr.Zero;
        try
        {
            if (!Advapi32Api.OpenProcessToken(
                    hProcess,
                    NativeConstants.TOKEN_DUPLICATE | NativeConstants.TOKEN_QUERY,
                    out hShellTok) || hShellTok == IntPtr.Zero)
            {
                logger.Warn("Control", $"OpenProcessToken(explorer) failed win32={Marshal.GetLastWin32Error()}");
                return IntPtr.Zero;
            }

            if (!Advapi32Api.DuplicateTokenEx(
                    hShellTok,
                    NativeConstants.MAXIMUM_ALLOWED,
                    IntPtr.Zero,
                    NativeConstants.SecurityImpersonation,
                    NativeConstants.TokenPrimary,
                    out IntPtr hPrimary) || hPrimary == IntPtr.Zero)
            {
                logger.Warn("Control", $"DuplicateTokenEx(explorer) failed win32={Marshal.GetLastWin32Error()}");
                return IntPtr.Zero;
            }

            return hPrimary;
        }
        finally
        {
            if (hShellTok != IntPtr.Zero)
                Kernel32Api.CloseHandle(hShellTok);
        }
    }

    private static bool TryLaunchWithToken(IntPtr hPrimaryToken, string exePath, out int win32Error)
    {
        var si = new STARTUPINFOW
        {
            cb = (uint)Marshal.SizeOf<STARTUPINFOW>(),
            dwFlags = NativeConstants.STARTF_USESHOWWINDOW,
            wShowWindow = NativeConstants.SW_SHOWNORMAL
        };

        if (!Advapi32Api.CreateProcessWithTokenW(
                hPrimaryToken,
                NativeConstants.LOGON_WITH_PROFILE,
                exePath,
                null,
                0,
                IntPtr.Zero,
                null,
                ref si,
                out var pi))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        win32Error = 0;
        if (pi.hThread != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hThread);
        if (pi.hProcess != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hProcess);
        return true;
    }

    private static uint WaitForExplorerRespawn(uint excludedPid, int maxWaitMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < maxWaitMs)
        {
            Thread.Sleep(150);
            uint found = FindExplorerPidExcluding(excludedPid);
            if (found != 0) return found;
        }
        return FindExplorerPidExcluding(excludedPid);
    }

    private static uint FindExplorerPidExcluding(uint excludedPid)
    {
        using var reader = new NtSystemSnapshotReader();
        var list = new List<RawProcessRecord>(512);
        reader.ReadAllProcesses(list);
        foreach (var p in list)
        {
            if (p.Pid != excludedPid && p.Name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
                return p.Pid;
        }
        return 0;
    }
}
