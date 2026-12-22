using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using CoreSpec.Native;
using CoreSpec.Telemetry;

namespace CoreSpec.Control;

public sealed record GpuPriorityCapability(int? GpuPriority, bool Supported, string Reason, int NtStatus = 0, bool ReadOnly = true);

/// <summary>
/// Hardened process controller implementing single-handle TOCTOU protection,
/// L3 static + dynamic IsProcessCritical + self/WebView2 guardrails,
/// atomic suspended-ledger persistence, and readback verification on every write.
/// </summary>
public sealed partial class ProcessController
{
    internal delegate int D3dGetPriorityDelegate(IntPtr hProcess, out D3DKMT_SCHEDULINGPRIORITYCLASS priority);
    internal delegate int D3dSetPriorityDelegate(IntPtr hProcess, D3DKMT_SCHEDULINGPRIORITYCLASS priority);

    private readonly SuspendedLedgerStore _ledger;
    private readonly BoundedLogger _logger;
    private readonly Func<IReadOnlySet<uint>> _ownedPidsProvider;
    private readonly D3dGetPriorityDelegate _d3dGetGpuPriority;
    private readonly D3dSetPriorityDelegate _d3dSetGpuPriority;
    private readonly uint _selfPid = (uint)Environment.ProcessId;

    public ProcessController(
        SuspendedLedgerStore ledger,
        BoundedLogger logger,
        Func<IReadOnlySet<uint>>? ownedPidsProvider = null)
        : this(ledger, logger, ownedPidsProvider,
            D3dKmtApi.D3DKMTGetProcessSchedulingPriorityClass,
            D3dKmtApi.D3DKMTSetProcessSchedulingPriorityClass) { }

    internal ProcessController(
        SuspendedLedgerStore ledger,
        BoundedLogger logger,
        Func<IReadOnlySet<uint>>? ownedPidsProvider,
        D3dGetPriorityDelegate d3dGetGpuPriority,
        D3dSetPriorityDelegate d3dSetGpuPriority)
    {
        _ledger = ledger;
        _logger = logger;
        _ownedPidsProvider = ownedPidsProvider ?? (() => new HashSet<uint> { _selfPid });
        _d3dGetGpuPriority = d3dGetGpuPriority;
        _d3dSetGpuPriority = d3dSetGpuPriority;
    }

    public SuspendedLedgerStore Ledger => _ledger;

    public ControlActionResult SuspendProcess(uint pid, long expectedCreateTime, string? hintName = null,
        bool failClosed = false, bool requireAutoGovernanceScope = false)
    {
        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_SUSPEND_RESUME,
            out IntPtr hProc, out string actualName, failClosed, requireAutoGovernanceScope);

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

    public ControlActionResult ResumeProcess(uint pid, long expectedCreateTime, string? hintName = null,
        bool failClosed = false, bool requireAutoGovernanceScope = false)
    {
        // Note: Resume still verifies (pid, createTime) on same handle to prevent resuming wrong reused PID
        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_SUSPEND_RESUME,
            out IntPtr hProc, out string actualName, failClosed, requireAutoGovernanceScope);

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

    public IReadOnlyList<SuspendedLedgerEntry> GetAliveSuspendedLedger(IReadOnlyList<ProcessEntry>? aliveProcesses = null, long? snapshotTimestampTicks = null) =>
        _ledger.GetAliveSuspendedEntries(aliveProcesses, snapshotTimestampTicks);

    public IReadOnlyList<SuspendedLedgerEntry> ReconcileSuspendedLedger(IReadOnlyList<ProcessEntry> aliveProcesses, long? snapshotTimestampTicks = null) =>
        _ledger.ReconcileAlive(aliveProcesses, snapshotTimestampTicks);

    public ControlActionResult ResumeAllFromLedger(bool failClosed = false, bool requireAutoGovernanceScope = false)
    {
        var entries = _ledger.GetAliveSuspendedEntries();
        if (entries.Count == 0)
            return ControlActionResult.Success("当前没有待恢复的挂起进程。", new { resumed = 0, failed = 0 });

        int okCount = 0;
        int failCount = 0;
        var details = new List<object>();

        foreach (var e in entries)
        {
            var r = ResumeProcess(e.Pid, e.CreateTime, e.Name, failClosed, requireAutoGovernanceScope);
            if (r.Ok) okCount++;
            else failCount++;
            details.Add(new { e.Pid, e.Name, r.Ok, r.ErrorCode, r.Message });
        }

        return failCount == 0
            ? ControlActionResult.Success($"已安全恢复全部 {okCount} 个挂起进程。", new { resumed = okCount, failed = 0, details })
            : ControlActionResult.Fail("PARTIAL_RESUME", 0, $"已恢复 {okCount} 个，{failCount} 个恢复失败。", new { resumed = okCount, failed = failCount, details });
    }

    public ControlActionResult TerminateProcess(uint pid, long expectedCreateTime, string? hintName = null,
        bool failClosed = false, bool requireAutoGovernanceScope = false)
    {
        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_TERMINATE,
            out IntPtr hProc, out string actualName, failClosed, requireAutoGovernanceScope);

        if (openErr != null) return openErr;

        try { return TerminateVerified(hProc, pid, expectedCreateTime, actualName); }
        finally { Kernel32Api.CloseHandle(hProc); }
    }

    // Caller owns this already verified handle, including when held across
    // descendant processing. Never reopen the root by numeric PID.
    private ControlActionResult TerminateVerified(IntPtr hProc, uint pid, long expectedCreateTime, string actualName)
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

    // Keep the existing named arguments for API compatibility. Unlike a
    // single-process action a tree always requires positive verification.
    public ControlActionResult TerminateProcessTree(uint rootPid, long rootCreateTime, string? hintName = null,
        bool failClosed = false, bool requireAutoGovernanceScope = false)
    {
        if (rootCreateTime <= 0)
            return ControlActionResult.Fail("INVALID_IDENTITY", 0, "缺少进程创建时间指纹，拒绝执行结束进程树。");

        // Snapshot all processes to find verified descendants with child.CreateTime >= parent.CreateTime
        var all = new List<RawProcessRecord>(1024);
        bool complete;
        using (var reader = new NtSystemSnapshotReader())
            reader.ReadAllProcesses(all, out complete);

        IntPtr rootHandle = IntPtr.Zero;
        string actualName = "";
        ControlActionResult? VerifyRoot(RawProcessRecord root)
        {
            if (rootHandle == IntPtr.Zero)
            {
                var error = OpenVerifiedProcess(root.Pid, root.CreateTime, root.Name,
                    NativeConstants.PROCESS_TERMINATE, out rootHandle, out actualName,
                    failClosedOnUnknownCritical: true, requireAutoGovernanceScope: requireAutoGovernanceScope);
                if (error != null) return error;
            }
            else
            {
                // The handle pins identity, not critical status or ownership.
                if (IsSelfOrOwned(root.Pid))
                    return ControlActionResult.Fail("BLOCKED_SELF", 0, "根进程已纳入自身保护，未结束根进程。");
                if (requireAutoGovernanceScope && !IsAllowedTarget(rootHandle, root.Pid))
                    return ControlActionResult.Fail("BLOCKED_CROSS_IL_BOUNDARY", 0, "无法确认根进程仍符合治理边界。");
                bool? critical = ProcessMetadataCache.QueryCritical(rootHandle);
                if (critical == null)
                    return ControlActionResult.Fail("CRITICAL_CHECK_FAILED", Marshal.GetLastWin32Error(), "无法再次核实根进程的关键状态。");
                if (critical.Value)
                    return ControlActionResult.Fail("BLOCKED_L3", 0, "根进程为系统关键进程，已拒绝结束。");
            }
            if (!Kernel32Api.GetExitCodeProcess(rootHandle, out uint code))
                return ControlActionResult.Fail("VERIFY_STATE_FAILED", Marshal.GetLastWin32Error(), "无法确认根进程是否仍在运行。");
            return code == 259 /* STILL_ACTIVE */ ? null :
                ControlActionResult.Fail("PROCESS_NOT_FOUND", 0, "根进程已退出。");
        }

        try
        {
            return ExecuteVerifiedTree(all, complete, rootPid, rootCreateTime, VerifyRoot,
                node => TerminateProcess(node.Pid, node.CreateTime, node.Name, failClosed: true,
                    requireAutoGovernanceScope: requireAutoGovernanceScope),
                () => TerminateVerified(rootHandle, rootPid, rootCreateTime, actualName),
                actualCt => _logger.Warn("Control", $"PID_REUSED tree pid={rootPid} expectedCt={rootCreateTime} actualCt={actualCt} diff={actualCt - rootCreateTime}"));
        }
        finally
        {
            if (rootHandle != IntPtr.Zero) Kernel32Api.CloseHandle(rootHandle);
        }
    }

    internal static ControlActionResult ExecuteVerifiedTree(List<RawProcessRecord> all, bool complete,
        uint rootPid, long rootCreateTime, Func<RawProcessRecord, ControlActionResult?> verifyRoot,
        Func<RawProcessRecord, ControlActionResult> terminateChild, Func<ControlActionResult> terminateRoot,
        Action<long>? logMismatch = null)
    {
        if (!complete)
            return ControlActionResult.Fail("INCOMPLETE_SNAPSHOT", 0, "未能取得完整的进程树，未执行操作。");

        var rootIdx = all.FindIndex(p => p.Pid == rootPid && p.CreateTime == rootCreateTime);
        if (rootIdx < 0)
        {
            int pidIdx = all.FindIndex(p => p.Pid == rootPid);
            long actualCt = pidIdx >= 0 ? all[pidIdx].CreateTime : 0;
            logMismatch?.Invoke(actualCt);
            return ControlActionResult.Fail("PID_REUSED", 0, $"进程 PID {rootPid} 已退出或已被系统复用，未执行操作。");
        }

        var root = all[rootIdx];
        var denied = verifyRoot(root);
        if (denied != null) return denied;

        // Build post-order list (leaves -> root) strictly enforcing child.CreateTime >= parent.CreateTime
        var orderedTargets = new List<RawProcessRecord>();
        var visited = new HashSet<(uint, long)>();

        void CollectPostOrder(RawProcessRecord parent)
        {
            if (!visited.Add((parent.Pid, parent.CreateTime))) return;
            foreach (var candidate in all)
            {
                if (candidate.ParentPid == parent.Pid && candidate.Pid != rootPid &&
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
            var r = node.Pid == rootPid
                ? verifyRoot(root) ?? terminateRoot()
                : terminateChild(node);
            if (r.Ok) okCount++;
            else failCount++;
            results.Add(new TreeKillNodeResult(node.Pid, node.Name, r.Ok, r.ErrorCode, r.Message));
        }

        return failCount == 0
            ? ControlActionResult.Success($"已按叶→根安全结束进程树共 {okCount} 个进程。", new { okCount, failCount, nodes = results })
            : ControlActionResult.Fail("PARTIAL_TREE_KILL", 0, $"进程树结束完成：成功 {okCount} 个，拦截或失败 {failCount} 个。", new { okCount, failCount, nodes = results });
    }

    public ControlActionResult RestartExplorer(uint pid, long expectedCreateTime,
        bool failClosed = false, bool requireAutoGovernanceScope = false)
    {
        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, "explorer.exe",
            NativeConstants.PROCESS_TERMINATE,
            out IntPtr hProc, out string actualName, failClosed, requireAutoGovernanceScope);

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

                // Step 1 (Acquire & Verify Medium-IL primary token BEFORE Terminate):
                // Fail-closed BEFORE killing the user's desktop shell if a verified same-user/same-session Medium-IL token cannot be secured.
                if (isElevated)
                {
                    IntPtr cloned = TryClonePrimaryTokenFromProcess(hProc, _logger);
                    if (cloned != IntPtr.Zero)
                    {
                        if (VerifyToken(cloned, exactMedium: true))
                        {
                            hMediumPrimary = cloned;
                        }
                        else
                        {
                            _logger.Warn("Control", "RestartExplorer cloned token failed strict same-user/same-session/Medium-IL verification.");
                            Kernel32Api.CloseHandle(cloned);
                        }
                    }

                    if (hMediumPrimary == IntPtr.Zero)
                    {
                        TryAcquireVerifiedMediumToken(out hMediumPrimary, out _);
                    }

                    if (hMediumPrimary == IntPtr.Zero)
                    {
                        _logger.Warn("Control", "RestartExplorer aborted BEFORE terminate: no verified Medium-IL primary token available.");
                        return ControlActionResult.Fail(
                            "EXPLORER_DEELEVATE_FAILED",
                            0,
                            "未能获取通过同用户、同会话及标准权限核验的脱权令牌，已中止操作（未关闭当前桌面资源管理器）。");
                    }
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
                    var si = new STARTUPINFOW { cb = (uint)Marshal.SizeOf<STARTUPINFOW>() };
                    if (!Kernel32Api.CreateProcessW(
                            explorerExe,
                            null,
                            IntPtr.Zero,
                            IntPtr.Zero,
                            false,
                            NativeConstants.CREATE_SUSPENDED,
                            IntPtr.Zero,
                            Path.GetDirectoryName(explorerExe),
                            ref si,
                            out var pi))
                    {
                        int launchErr = Marshal.GetLastWin32Error();
                        return ControlActionResult.Fail("RESTART_LAUNCH_FAILED", launchErr, $"重启桌面资源管理器失败（Win32 {launchErr}）。");
                    }
                    try
                    {
                        ResetProcessAffinityToSystemMask(pi.hProcess);
                        if (Kernel32Api.ResumeThread(pi.hThread) == uint.MaxValue)
                        {
                            int resumeErr = Marshal.GetLastWin32Error();
                            Kernel32Api.TerminateProcess(pi.hProcess, 1);
                            return ControlActionResult.Fail("RESTART_LAUNCH_FAILED", resumeErr, $"恢复桌面资源管理器失败（Win32 {resumeErr}）。");
                        }
                    }
                    finally
                    {
                        if (pi.hThread != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hThread);
                        if (pi.hProcess != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hProcess);
                    }
                }
                else
                {
                    // NEVER launch explorer.exe directly as High-IL!
                    if (hMediumPrimary == IntPtr.Zero || !VerifyToken(hMediumPrimary, exactMedium: true))
                    {
                        _logger.Warn("Control", "RestartExplorer de-elevate token unavailable or failed re-verification; instructing user to launch via Ctrl+Shift+Esc.");
                        return ControlActionResult.Fail(
                            "EXPLORER_DEELEVATE_FAILED",
                            0,
                            "已关闭旧的桌面资源管理器，但未能核验标准权限令牌。为保障系统安全，请按 Ctrl+Shift+Esc 打开任务管理器，点击「运行新任务」并输入 explorer.exe 启动。");
                    }

                    if (!TokenPrivilegeHelper.TryEnablePrivilege(TokenPrivilegeHelper.SeImpersonatePrivilege, _logger))
                    {
                        _logger.Warn("Control", "RestartExplorer failed to enable SeImpersonatePrivilege before de-elevated relaunch.");
                        return ControlActionResult.Fail(
                            "EXPLORER_DEELEVATE_FAILED",
                            1314,
                            "已关闭旧的桌面资源管理器，但未能启用模拟权限以标准权限拉起桌面。请按 Ctrl+Shift+Esc 打开任务管理器，点击「运行新任务」并输入 explorer.exe 启动。");
                    }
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

    public static bool ResetProcessAffinityToSystemMask(IntPtr hProcess)
    {
        if (hProcess == IntPtr.Zero || !OperatingSystem.IsWindows()) return false;
        // Best-effort clear any inherited soft CPU Sets (e.g. CpuSetsFallback mode).
        try { Kernel32Api.SetProcessDefaultCpuSets(hProcess, null, 0); }
        catch (EntryPointNotFoundException) { }

        ushort groupCount = 16;
        ushort[] groups = new ushort[16];
        if (!Kernel32Api.GetProcessGroupAffinity(hProcess, ref groupCount, groups) || groupCount != 1)
            return false;
        if (!Kernel32Api.GetProcessAffinityMask(hProcess, out nuint procMask, out nuint sysMask) || sysMask == 0)
            return false;
        if (procMask == sysMask) return true;
        return Kernel32Api.SetProcessAffinityMask(hProcess, sysMask);
    }

    internal static string QuoteWin32Argument(string value)
    {
        int trailingBackslashes = 0;
        for (int i = value.Length - 1; i >= 0 && value[i] == '\\'; i--)
            trailingBackslashes++;
        return trailingBackslashes == 0
            ? $"\"{value}\""
            : $"\"{value}{new string('\\', trailingBackslashes)}\"";
    }

    public static bool StartExplorerWithFullAffinity(string targetPath, bool selectFile, out int win32Error)
    {
        win32Error = 0;
        if (string.IsNullOrWhiteSpace(targetPath) ||
            targetPath.Contains('"') ||
            targetPath.Any(char.IsControl))
        {
            win32Error = 87; // ERROR_INVALID_PARAMETER
            return false;
        }

        string explorerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        string quoted = QuoteWin32Argument(targetPath);
        string arguments = selectFile ? $"/select,{quoted}" : quoted;
        return StartProcessWithFullAffinity(explorerExe, arguments, createNoWindow: true, out win32Error);
    }

    public static bool StartProcessWithFullAffinity(
        string applicationPath,
        string? arguments,
        bool createNoWindow,
        out int win32Error)
    {
        win32Error = 0;
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(applicationPath))
        {
            win32Error = 87;
            return false;
        }

        uint flags = NativeConstants.CREATE_SUSPENDED | (createNoWindow ? NativeConstants.CREATE_NO_WINDOW : 0u);
        var si = new STARTUPINFOW { cb = (uint)Marshal.SizeOf<STARTUPINFOW>() };
        System.Text.StringBuilder? cmdLine = string.IsNullOrEmpty(arguments)
            ? null
            : new System.Text.StringBuilder($"\"{applicationPath}\" {arguments}");
        string? workDir = Path.GetDirectoryName(applicationPath);
        if (string.IsNullOrEmpty(workDir)) workDir = null;

        if (!Kernel32Api.CreateProcessW(
                applicationPath,
                cmdLine,
                IntPtr.Zero,
                IntPtr.Zero,
                false,
                flags,
                IntPtr.Zero,
                workDir,
                ref si,
                out var pi))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        try
        {
            ResetProcessAffinityToSystemMask(pi.hProcess);
            if (Kernel32Api.ResumeThread(pi.hThread) == uint.MaxValue)
            {
                win32Error = Marshal.GetLastWin32Error();
                Kernel32Api.TerminateProcess(pi.hProcess, 1);
                return false;
            }
            return true;
        }
        finally
        {
            if (pi.hThread != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hProcess);
        }
    }

    public ControlActionResult SetAffinity(uint pid, long expectedCreateTime, ulong requestedMask, string? hintName = null,
        bool failClosed = false, bool requireAutoGovernanceScope = false, ushort? expectedGroup = null)
    {
        if (requestedMask == 0)
            return ControlActionResult.Fail("INVALID_MASK", 0, "CPU 亲和性掩码不能为 0，至少需勾选 1 颗核心。");

        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_SET_INFORMATION,
            out IntPtr hProc, out string actualName, failClosed, requireAutoGovernanceScope);

        if (openErr != null) return openErr;

        try
        {
            ushort groupCount = 16;
            ushort[] groups = new ushort[16];
            if (!Kernel32Api.GetProcessGroupAffinity(hProc, ref groupCount, groups))
            {
                int grpErr = Marshal.GetLastWin32Error();
                if (grpErr == 122)
                    return ControlActionResult.Fail("AFFINITY_MULTI_GROUP", grpErr, "目标进程跨多个处理器组，硬亲和性掩码不适用，请改用 CPU Sets 软亲和性。");
                if (expectedGroup.HasValue)
                    return ControlActionResult.Fail("AFFINITY_GROUP_MISMATCH", grpErr, "无法核验目标进程所属处理器组，请改用 CPU Sets 软亲和性。");
            }
            else if (groupCount > 1)
            {
                return ControlActionResult.Fail("AFFINITY_MULTI_GROUP", 0, "目标进程跨多个处理器组，硬亲和性掩码不适用，请改用 CPU Sets 软亲和性。");
            }
            else if (expectedGroup.HasValue && (groupCount != 1 || groups[0] != expectedGroup.Value))
            {
                return ControlActionResult.Fail("AFFINITY_GROUP_MISMATCH", 0, $"目标进程所属处理器组与规则不符（预期组 {expectedGroup.Value}），请改用 CPU Sets 软亲和性。");
            }

            if (!Kernel32Api.GetProcessAffinityMask(hProc, out _, out nuint sysMask))
            {
                int err = Marshal.GetLastWin32Error();
                return ControlActionResult.Fail(err == 5 ? "ACCESS_DENIED" : "WIN32_ERROR", err,
                    err == 5 ? $"无权读取 {actualName} (PID {pid}) 的处理器核心分配。" : "读取系统处理器核心掩码失败。");
            }

            if ((requestedMask & (ulong)sysMask) != requestedMask)
            {
                return ControlActionResult.Fail("INVALID_MASK", 0, $"所选核心掩码 0x{requestedMask:X} 超出当前处理器组可用掩码 0x{(ulong)sysMask:X}，请改用 CPU Sets 或调整核心选择。");
            }

            ulong effectiveReq = requestedMask;

            if (!Kernel32Api.SetProcessAffinityMask(hProc, (nuint)effectiveReq))
            {
                int err = Marshal.GetLastWin32Error();
                return ControlActionResult.Fail(err == 5 ? "ACCESS_DENIED" : "WIN32_ERROR", err,
                    err == 5 ? $"无权修改 {actualName} (PID {pid}) 的 CPU 亲和性。" : $"设置 {actualName} (PID {pid}) 的 CPU 亲和性失败。");
            }

            // Mandatory readback verification
            ulong readbackMask = effectiveReq;
            bool readbackVerified = Kernel32Api.GetProcessAffinityMask(hProc, out nuint actualMask, out nuint actualSysMask);
            if (readbackVerified)
            {
                readbackMask = actualMask;
                sysMask = actualSysMask;
            }

            _logger.Info("Control", $"SetAffinity pid={pid} name={actualName} req=0x{effectiveReq:X} verified={readbackVerified} actual=0x{actualMask:X}");
            return ControlActionResult.Success(
                !readbackVerified ? "CPU 亲和性已提交设定但回读核验受限。" :
                $"已更新 {actualName} (PID {pid}) CPU 亲和性（生效掩码 0x{readbackMask:X}）。",
                new
                {
                    pid,
                    readbackVerified,
                    affinityMask = readbackMask.ToString(CultureInfo.InvariantCulture),
                    systemAffinityMask = ((ulong)sysMask).ToString(CultureInfo.InvariantCulture)
                });
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }

    public ControlActionResult SetEcoMode(uint pid, long expectedCreateTime, bool enable, string? hintName = null,
        bool failClosed = false, bool requireAutoGovernanceScope = false)
    {
        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_SET_INFORMATION,
            out IntPtr hProc, out string actualName, failClosed, requireAutoGovernanceScope);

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

    public ControlActionResult SetPriority(uint pid, long expectedCreateTime, string level, string? hintName = null,
        bool failClosed = false, bool requireAutoGovernanceScope = false)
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

        var openErr = OpenVerifiedProcess(
            pid, expectedCreateTime, hintName,
            NativeConstants.PROCESS_SET_INFORMATION,
            out IntPtr hProc, out string actualName, failClosed, requireAutoGovernanceScope);

        if (openErr != null) return openErr;

        try
        {
            (bool setOk, int setErr) = requestedClass == NativeConstants.REALTIME_PRIORITY_CLASS
                ? TokenPrivilegeHelper.RunWithThreadPrivilege(
                    TokenPrivilegeHelper.SeIncreaseBasePriorityPrivilege,
                    _ =>
                    {
                        bool ok = Kernel32Api.SetPriorityClass(hProc, requestedClass);
                        return (ok, ok ? 0 : Marshal.GetLastWin32Error());
                    }, _logger)
                : Kernel32Api.SetPriorityClass(hProc, requestedClass) ? (true, 0) : (false, Marshal.GetLastWin32Error());

            if (!setOk)
            {
                return ControlActionResult.Fail(setErr == 5 ? "ACCESS_DENIED" : "WIN32_ERROR", setErr,
                    setErr == 5 ? $"无权调整 {actualName} (PID {pid}) 的优先级。" : $"调整 {actualName} (PID {pid}) 优先级失败。");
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

    private ControlActionResult ApplyVerified(uint pid, long expectedCreateTime, string? hintName,
        bool failClosed, bool requireAutoGovernanceScope, uint access, Func<IntPtr, ControlActionResult> apply)
    {
        var error = OpenVerifiedProcess(pid, expectedCreateTime, hintName, access, out var process,
            out _, failClosed, requireAutoGovernanceScope);
        if (error != null) return error;
        try { return apply(process); }
        catch (EntryPointNotFoundException)
        {
            return ControlActionResult.Fail("UNSUPPORTED", 127, "当前系统不支持此操作。");
        }
        finally { Kernel32Api.CloseHandle(process); }
    }

    private static ControlActionResult WriteFailed(string action)
    {
        int error = Marshal.GetLastWin32Error();
        return ControlActionResult.Fail(error == NativeConstants.ERROR_ACCESS_DENIED ? "ACCESS_DENIED" : "WIN32_ERROR",
            error, $"{action}失败（Win32 {error}）。");
    }

    public ControlActionResult SetCpuSets(uint pid, long expectedCreateTime, IReadOnlyList<uint>? cpuSetIds,
        string? hintName = null, bool failClosed = false, bool requireAutoGovernanceScope = false)
    {
        var requested = cpuSetIds?.Distinct().ToArray() ?? Array.Empty<uint>();
        return ApplyVerified(pid, expectedCreateTime, hintName, failClosed, requireAutoGovernanceScope,
            NativeConstants.PROCESS_SET_LIMITED_INFORMATION, process =>
            {
                bool clear = requested.Length == 0;
                if (!Kernel32Api.SetProcessDefaultCpuSets(process, clear ? null : requested, (uint)requested.Length))
                    return WriteFailed("设置 CPU Sets");
                var actual = ProcessMetadataCache.QueryDefaultCpuSets(process);
                bool verified = actual != null && requested.ToHashSet().SetEquals(actual);
                string message = actual == null ? "CPU Sets 已提交设定但回读核验受限。" :
                    !verified ? "CPU Sets 回读与请求不一致。" : clear ? "已清除 CPU Sets。" : "已设置 CPU Sets。";
                return ControlActionResult.Success(message + "硬亲和性优先于 CPU Sets。",
                    new { pid, cpuSetIds = actual ?? requested, cleared = (actual ?? requested).Length == 0, readbackVerified = verified });
            });
    }

    public unsafe ControlActionResult SetIoPriority(uint pid, long expectedCreateTime, int ioPriority,
        string? hintName = null, bool failClosed = false, bool requireAutoGovernanceScope = false)
    {
        if (ioPriority is < 0 or > 3)
            return ControlActionResult.Fail("INVALID_IO_PRIORITY", 0, "I/O 优先级仅允许 0 至 3。");
        return ApplyVerified(pid, expectedCreateTime, hintName, failClosed, requireAutoGovernanceScope,
            NativeConstants.PROCESS_SET_INFORMATION, process =>
            {
                int CallSet()
                {
                    int value = ioPriority;
                    return NtApi.NtSetInformationProcess(process, NativeConstants.ProcessIoPriority, (IntPtr)(&value), sizeof(int));
                }
                int status = ioPriority == 3
                    ? TokenPrivilegeHelper.RunWithThreadPrivilege(TokenPrivilegeHelper.SeIncreaseBasePriorityPrivilege, _ => CallSet(), _logger)
                    : CallSet();
                if (status != 0)
                    return ControlActionResult.Fail("NTSTATUS_FAILED", status, $"设置 I/O 优先级失败（NTSTATUS 0x{status:X8}）。");
                int? actual = ProcessMetadataCache.QueryIoPriority(process);
                bool? downgraded = actual.HasValue ? actual < ioPriority : null;
                string message = actual == null ? "I/O 优先级已提交设定但回读核验受限。" :
                    downgraded == true ? $"I/O 优先级由请求值 {ioPriority} 降至 {actual}。" : $"I/O 优先级实际为 {actual}。";
                return ControlActionResult.Success(message, new { pid, requestedIoPriority = ioPriority,
                    actualIoPriority = actual, downgraded, readbackVerified = actual.HasValue });
            });
    }

    public ControlActionResult SetGpuPriority(uint pid, long expectedCreateTime, int level,
        bool confirmedRealtime = false, string? displayName = null, bool requireAutoGovernanceScope = false)
    {
        if (level is < 0 or > 5)
            return ControlActionResult.Fail("INVALID_GPU_PRIORITY", 0, "GPU 调度优先级仅允许 0 至 5。");
        if (level == 5 && !confirmedRealtime)
            return ControlActionResult.Fail("CONFIRMATION_REQUIRED", 0, "设置实时 GPU 调度优先级需要二次确认。");

        // Never trust caller displayName for protection decisions; OpenVerifiedProcess verifies real image on handle.
        var openErr = OpenVerifiedProcess(pid, expectedCreateTime, null,
            NativeConstants.PROCESS_SET_INFORMATION | NativeConstants.PROCESS_QUERY_INFORMATION,
            out IntPtr hProc, out string actualName, failClosedOnUnknownCritical: true,
            requireAutoGovernanceScope: requireAutoGovernanceScope, protectGpu: true, useExactAccessMask: true);
        if (openErr != null) return openErr;

        try
        {
            int prevNt = _d3dGetGpuPriority(hProc, out var prevEnum);
            int? previousPriority = prevNt == NativeConstants.STATUS_SUCCESS ? (int)prevEnum : null;
            var targetEnum = (D3DKMT_SCHEDULINGPRIORITYCLASS)level;

            int setNt = level >= 4
                ? TokenPrivilegeHelper.RunWithThreadPrivilege(
                    TokenPrivilegeHelper.SeIncreaseBasePriorityPrivilege,
                    acquired => acquired ? _d3dSetGpuPriority(hProc, targetEnum) : NativeConstants.STATUS_PRIVILEGE_NOT_HELD,
                    _logger)
                : _d3dSetGpuPriority(hProc, targetEnum);

            if (setNt != NativeConstants.STATUS_SUCCESS)
            {
                string code = setNt switch
                {
                    NativeConstants.STATUS_PRIVILEGE_NOT_HELD => "PRIVILEGE_NOT_HELD",
                    NativeConstants.STATUS_ACCESS_DENIED => "ACCESS_DENIED",
                    NativeConstants.STATUS_NOT_SUPPORTED or NativeConstants.STATUS_INVALID_PARAMETER => "UNSUPPORTED",
                    _ => "ACCESS_DENIED"
                };
                string msg = code switch
                {
                    "PRIVILEGE_NOT_HELD" => $"设置 {actualName} (PID {pid}) 的高/实时 GPU 优先级需要管理员及提高基优先级权限。",
                    "UNSUPPORTED" => $"当前显卡驱动或系统不支持调整 {actualName} (PID {pid}) 的 GPU 调度优先级。",
                    _ => $"系统拒绝调整 {actualName} (PID {pid}) 的 GPU 调度优先级。"
                };
                _logger.Warn("Control", $"SetGpuPriority failed pid={pid} name={actualName} req={level} ntstatus=0x{setNt:X8}");
                return ControlActionResult.Fail(code, setNt, msg, new { pid, requestedPriority = level, previousPriority, priority = previousPriority, readbackVerified = false, downgraded = false, ntStatus = setNt });
            }

            int rbNt = _d3dGetGpuPriority(hProc, out var rbEnum);
            if (rbNt != NativeConstants.STATUS_SUCCESS)
            {
                _logger.Warn("Control", $"SetGpuPriority readback failed pid={pid} name={actualName} req={level} rbNt=0x{rbNt:X8}");
                return ControlActionResult.Fail("READBACK_UNVERIFIED", rbNt,
                    $"已提交 {actualName} (PID {pid}) GPU 优先级设定，但同句柄回读失败，未确认生效档位。",
                    new { pid, requestedPriority = level, previousPriority, priority = (int?)null, readbackVerified = false, downgraded = false, ntStatus = rbNt });
            }

            int actual = (int)rbEnum;
            bool downgraded = actual != level;
            _logger.Info("Control", $"SetGpuPriority pid={pid} name={actualName} prev={previousPriority} req={level} actual={actual}");
            string okMsg = downgraded
                ? $"已设置 {actualName} (PID {pid}) GPU 优先级，系统按权限实际生效为档位 {actual}。"
                : $"已将 {actualName} (PID {pid}) GPU 调度优先级调整为档位 {actual}。";
            return ControlActionResult.Success(okMsg, new
            {
                pid, requestedPriority = level, previousPriority, priority = actual,
                readbackVerified = true, downgraded, ntStatus = 0
            });
        }
        catch (EntryPointNotFoundException)
        {
            return ControlActionResult.Fail("UNSUPPORTED", 127, "当前系统不支持 WDDM GPU 调度优先级控制。");
        }
        finally { Kernel32Api.CloseHandle(hProc); }
    }

    public ControlActionResult SetMemoryPriority(uint pid, long expectedCreateTime, uint memoryPriority,
        string? hintName = null, bool failClosed = false, bool requireAutoGovernanceScope = false)
    {
        if (memoryPriority is < 1 or > 5)
            return ControlActionResult.Fail("INVALID_MEMORY_PRIORITY", 0, "内存优先级仅允许 1 至 5。");
        return ApplyVerified(pid, expectedCreateTime, hintName, failClosed, requireAutoGovernanceScope,
            NativeConstants.PROCESS_SET_INFORMATION, process =>
            {
                var info = new MEMORY_PRIORITY_INFORMATION { MemoryPriority = memoryPriority };
                if (!Kernel32Api.SetProcessInformation(process, NativeConstants.ProcessMemoryPriority, ref info, sizeof(uint)))
                    return WriteFailed("设置内存优先级");
                int? actual = ProcessMetadataCache.QueryMemoryPriority(process);
                return ControlActionResult.Success(actual == null ? "内存优先级已提交设定但回读核验受限。" :
                    $"内存优先级实际为 {actual}。", new { pid, requestedMemoryPriority = memoryPriority,
                        actualMemoryPriority = actual, readbackVerified = actual == memoryPriority });
            });
    }

    public ControlActionResult SetPriorityBoost(uint pid, long expectedCreateTime, bool disableBoost,
        string? hintName = null, bool failClosed = false, bool requireAutoGovernanceScope = false) =>
        ApplyVerified(pid, expectedCreateTime, hintName, failClosed, requireAutoGovernanceScope,
            NativeConstants.PROCESS_SET_INFORMATION, process =>
            {
                if (!Kernel32Api.SetProcessPriorityBoost(process, disableBoost))
                    return WriteFailed("设置动态优先级提升");
                bool? actual = ProcessMetadataCache.QueryPriorityBoostDisabled(process);
                return ControlActionResult.Success(actual == null ? "动态优先级提升已提交设定但回读核验受限。" :
                    actual.Value ? "动态优先级提升已禁用。" : "动态优先级提升已启用。",
                    new { pid, priorityBoostDisabled = actual, readbackVerified = actual == disableBoost });
            });

    public ControlActionResult TrimWorkingSet(uint pid, long expectedCreateTime, string? hintName = null,
        bool failClosed = false, bool requireAutoGovernanceScope = false) =>
        ApplyVerified(pid, expectedCreateTime, hintName, failClosed, requireAutoGovernanceScope,
            NativeConstants.PROCESS_SET_QUOTA, process =>
            {
                bool trimmed;
                try { trimmed = Kernel32Api.K32EmptyWorkingSet(process); }
                catch (EntryPointNotFoundException) { trimmed = false; }
                if (!trimmed && !Kernel32Api.SetProcessWorkingSetSizeEx(process,
                        unchecked((nuint)(-1)), unchecked((nuint)(-1)), 0))
                    return WriteFailed("修剪工作集");
                return ControlActionResult.Success("已提交工作集修剪。", new { pid, fallbackUsed = !trimmed });
            });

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
            if (!StartExplorerWithFullAffinity(exePath, selectFile: true, out int err))
                return ControlActionResult.Fail("LAUNCH_FAILED", err, $"打开文件位置失败（Win32 {err}）。");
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

    private ControlActionResult? OpenVerifiedProcess(
        uint pid,
        long expectedCreateTime,
        string? hintName,
        uint actionAccess,
        out IntPtr hProc,
        out string actualName,
        bool failClosedOnUnknownCritical = false,
        bool requireAutoGovernanceScope = false,
        bool protectGpu = false,
        bool useExactAccessMask = false)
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
        uint combinedMask = useExactAccessMask ? actionAccess : (NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION | actionAccess);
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
                return ControlActionResult.Fail("VERIFY_TIME_FAILED", err, $"无法核对进程 {actualName} (PID {pid}) 的启动时间，已中止操作。");
            }

            long actualCt = ct.ToInt64();
            if (actualCt != expectedCreateTime)
            {
                _logger.Warn("Control", $"PID_REUSED pid={pid} name={actualName} expectedCt={expectedCreateTime} actualCt={actualCt} diff={actualCt - expectedCreateTime}");
                return ControlActionResult.Fail("PID_REUSED", 0, $"防误杀拦截：进程号 {pid} 已被其他新进程复用，已中止本次操作。");
            }

            bool known, isCritical;
            try { known = Kernel32Api.IsProcessCritical(handle, out isCritical); }
            catch (EntryPointNotFoundException)
            {
                return ControlActionResult.Fail("CRITICAL_CHECK_FAILED", 127, "系统无法核验关键进程状态，已拒绝操作。");
            }
            if (!known && failClosedOnUnknownCritical)
                return ControlActionResult.Fail("CRITICAL_CHECK_FAILED", Marshal.GetLastWin32Error(), "无法确认进程是否为系统关键进程，已拒绝操作。");
            if (known && isCritical)
                return ControlActionResult.Fail("BLOCKED_L3", 0, $"安全保护拦截：{actualName} (PID {pid}) 为系统关键进程。");

            string? image = ReadImage(handle);
            string? fileName = Path.GetFileName(image);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                if (protectGpu)
                    return ControlActionResult.Fail("BLOCKED_PROTECTED", 0, "无法核验进程真实映像名，GPU 调度保护已拒绝操作。");
                if (failClosedOnUnknownCritical)
                    return ControlActionResult.Fail("IDENTITY_UNVERIFIED", 0, "无法核验进程实名，已拒绝操作。");
            }
            else
            {
                actualName = fileName;
                if (ProcessClassifier.IsStaticL3(pid, actualName))
                    return ControlActionResult.Fail("BLOCKED_L3", 0, $"安全保护拦截：{actualName} (PID {pid}) 为受保护系统核心进程。");
                if (protectGpu && ProcessClassifier.IsGpuPriorityProtected(pid, actualName))
                    return ControlActionResult.Fail("BLOCKED_PROTECTED", 0, $"安全保护拦截：禁止调整受保护音视频/系统进程 {actualName} (PID {pid}) 的 GPU 优先级。");
            }

            if (requireAutoGovernanceScope && !IsAllowedTarget(handle, pid))
                return ControlActionResult.Fail("BLOCKED_CROSS_IL_BOUNDARY", 0, "用户、会话或完整性级别不符合治理边界，或无法核实。");

            hProc = handle;
            return null;
        }
        finally
        {
            if (hProc == IntPtr.Zero) Kernel32Api.CloseHandle(handle);
        }
    }

    private static unsafe string? ReadImage(IntPtr process)
    {
        char* buffer = stackalloc char[1024];
        uint length = 1024;
        return Kernel32Api.QueryFullProcessImageNameW(process, 0, buffer, ref length) && length > 0
            ? new string(buffer, 0, (int)length) : null;
    }

    private static bool IsAllowedTarget(IntPtr process, uint pid)
    {
        if (!Kernel32Api.ProcessIdToSessionId(pid, out uint session) ||
            !Kernel32Api.ProcessIdToSessionId((uint)Environment.ProcessId, out uint current) ||
            session != current || !Advapi32Api.OpenProcessToken(process, NativeConstants.TOKEN_QUERY, out var token))
            return false;
        try { return VerifyToken(token, exactMedium: false); }
        finally { Kernel32Api.CloseHandle(token); }
    }

    private static unsafe bool ReadTokenNumber(IntPtr token, int info, out uint value)
    {
        uint number = 0;
        bool ok = Advapi32Api.GetTokenInformation(token, info, (IntPtr)(&number), sizeof(uint), out uint size);
        value = number;
        return ok && size == sizeof(uint);
    }

    private static unsafe string? ReadUserSid(IntPtr token)
    {
        // TOKEN_USER plus SECURITY_MAX_SID_SIZE; pointers refer to this buffer.
        byte* buffer = stackalloc byte[sizeof(TOKEN_USER) + 68];
        if (!Advapi32Api.GetTokenInformation(token, NativeConstants.TokenUser, (IntPtr)buffer,
                (uint)sizeof(TOKEN_USER) + 68, out _) ||
            !Advapi32Api.ConvertSidToStringSidW(((TOKEN_USER*)buffer)->User.Sid, out var sid))
            return null;
        try { return Marshal.PtrToStringUni(sid); }
        finally { Kernel32Api.LocalFree(sid); }
    }

    private static unsafe uint? IntegrityRid(IntPtr token)
    {
        byte* buffer = stackalloc byte[sizeof(TOKEN_MANDATORY_LABEL) + 68];
        if (!Advapi32Api.GetTokenInformation(token, NativeConstants.TokenIntegrityLevel,
                (IntPtr)buffer, (uint)sizeof(TOKEN_MANDATORY_LABEL) + 68, out _)) return null;
        var sid = ((TOKEN_MANDATORY_LABEL*)buffer)->Label.Sid;
        var countPtr = Advapi32Api.GetSidSubAuthorityCount(sid);
        if (countPtr == IntPtr.Zero || Marshal.ReadByte(countPtr) == 0) return null;
        var rid = Advapi32Api.GetSidSubAuthority(sid, (uint)Marshal.ReadByte(countPtr) - 1);
        return rid == IntPtr.Zero ? null : (uint)Marshal.ReadInt32(rid);
    }

    // exactMedium: picking a token to launch programs de-elevated; must stay exactly Medium so
    // configured launches can never borrow an elevated token. Otherwise this verifies an
    // automatic-governance target: same user and session, integrity up to High (never System).
    internal static bool VerifyToken(IntPtr token, bool exactMedium)
    {
        uint limit = exactMedium ? NativeConstants.SECURITY_MANDATORY_MEDIUM_RID : NativeConstants.SECURITY_MANDATORY_HIGH_RID;
        if (!Kernel32Api.ProcessIdToSessionId((uint)Environment.ProcessId, out uint current) ||
            !ReadTokenNumber(token, NativeConstants.TokenSessionId, out uint session) || current != session ||
            !ReadTokenNumber(token, NativeConstants.TokenType, out uint type) || type != NativeConstants.TokenPrimary ||
            IntegrityRid(token) is not uint rid || rid > limit ||
            (exactMedium && rid != NativeConstants.SECURITY_MANDATORY_MEDIUM_RID) ||
            !Advapi32Api.OpenProcessToken(Kernel32Api.GetCurrentProcess(), NativeConstants.TOKEN_QUERY, out var self))
            return false;
        try { return ReadUserSid(self) is { Length: > 0 } user && user == ReadUserSid(token); }
        finally { Kernel32Api.CloseHandle(self); }
    }

    /// <summary>On success the caller owns the primary token and must close it.</summary>
    public bool TryAcquireVerifiedMediumToken(out IntPtr hMediumPrimary, out string failReason)
    {
        hMediumPrimary = IntPtr.Zero;
        failReason = "找不到同用户、同会话的标准权限资源管理器令牌。";
        if (!Kernel32Api.ProcessIdToSessionId(_selfPid, out uint session)) return false;
        string shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var reader = new NtSystemSnapshotReader();
        var snapshot = new List<RawProcessRecord>();
        try { reader.ReadAllProcesses(snapshot); }
        catch (InvalidOperationException ex)
        {
            failReason = $"无法枚举当前会话的资源管理器：{ex.Message}";
            return false;
        }
        foreach (var entry in snapshot)
        {
            if (!ProcessClassifier.IsRestartableShellL1(entry.Name) ||
                !Kernel32Api.ProcessIdToSessionId(entry.Pid, out uint candidate) || candidate != session)
                continue;
            var process = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, entry.Pid);
            if (process == IntPtr.Zero) continue;
            IntPtr clone = IntPtr.Zero;
            try
            {
                if (!Kernel32Api.GetProcessTimes(process, out var ct, out _, out _, out _) ||
                    ct.ToInt64() != entry.CreateTime ||
                    !shell.Equals(ReadImage(process), StringComparison.OrdinalIgnoreCase)) continue;
                clone = TryClonePrimaryTokenFromProcess(process, _logger);
                if (clone == IntPtr.Zero || !VerifyToken(clone, exactMedium: true)) continue;
                hMediumPrimary = clone;
                clone = IntPtr.Zero;
                failReason = "";
                return true;
            }
            finally
            {
                if (clone != IntPtr.Zero) Kernel32Api.CloseHandle(clone);
                Kernel32Api.CloseHandle(process);
            }
        }
        return false;
    }

    /// <summary>A supplied token is borrowed for this call only and rechecked before use.</summary>
    public bool LaunchDeElevatedNoFocus(string exePath, IntPtr preverifiedMediumToken,
        out uint newPid, out int win32Error, out string failReason)
    {
        newPid = 0;
        win32Error = 0;
        failReason = "启动路径无效、包含重解析点或目标受保护。";
        IntPtr owned = IntPtr.Zero;
        try
        {
            if (string.IsNullOrWhiteSpace(exePath) ||
                exePath.TrimStart().StartsWith(@"\\", StringComparison.Ordinal) ||
                !Path.IsPathFullyQualified(exePath) ||
                !Path.GetExtension(exePath).Equals(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            exePath = Path.GetFullPath(exePath);
            string name = Path.GetFileName(exePath);
            if (name.Contains(':') || name.Contains('"')) return false;
            if (ProcessClassifier.IsStaticL3(uint.MaxValue, name) || ProcessClassifier.IsRestartableShellL1(name) ||
                name.Equals("CoreSpec.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals(Path.GetFileName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(exePath) || HandoffStateStore.HasReparsePointInPath(exePath)) return false;

            failReason = "无法确认当前进程权限，已拒绝启动。";
            if (!Advapi32Api.OpenProcessToken(Kernel32Api.GetCurrentProcess(), NativeConstants.TOKEN_QUERY, out var self))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }
            uint? currentRid;
            try { currentRid = IntegrityRid(self); }
            finally { Kernel32Api.CloseHandle(self); }
            if (!currentRid.HasValue) return false;

            string directory = Path.GetDirectoryName(exePath)!;
            if (currentRid <= NativeConstants.SECURITY_MANDATORY_MEDIUM_RID && !TokenPrivilegeHelper.IsCurrentProcessElevated())
            {
                var si = new STARTUPINFOW
                {
                    cb = (uint)Marshal.SizeOf<STARTUPINFOW>(),
                    dwFlags = NativeConstants.STARTF_USESHOWWINDOW,
                    wShowWindow = (ushort)NativeConstants.SW_SHOWNOACTIVATE
                };
                if (!Kernel32Api.CreateProcessW(
                        exePath,
                        null,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        false,
                        NativeConstants.CREATE_NO_WINDOW | NativeConstants.CREATE_SUSPENDED,
                        IntPtr.Zero,
                        directory,
                        ref si,
                        out var pi))
                {
                    win32Error = Marshal.GetLastWin32Error();
                    failReason = "标准权限无焦点启动失败。";
                    return false;
                }
                try
                {
                    ResetProcessAffinityToSystemMask(pi.hProcess);
                    if (Kernel32Api.ResumeThread(pi.hThread) == uint.MaxValue)
                    {
                        win32Error = Marshal.GetLastWin32Error();
                        Kernel32Api.TerminateProcess(pi.hProcess, 1);
                        failReason = "恢复标准权限进程失败。";
                        return false;
                    }
                    newPid = pi.dwProcessId;
                }
                finally
                {
                    if (pi.hThread != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hThread);
                    if (pi.hProcess != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hProcess);
                }
                if (newPid == 0)
                {
                    failReason = "未取得新进程号。";
                    return false;
                }
            }
            else
            {
                var token = preverifiedMediumToken;
                if (token == IntPtr.Zero)
                {
                    if (!TryAcquireVerifiedMediumToken(out owned, out failReason)) return false;
                    token = owned;
                }
                failReason = "标准权限主令牌核验失败，已拒绝启动。";
                if (!VerifyToken(token, exactMedium: true)) return false;
                if (!TokenPrivilegeHelper.TryEnablePrivilege(TokenPrivilegeHelper.SeImpersonatePrivilege, _logger))
                {
                    failReason = "未能启用模拟权限，已拒绝启动。";
                    win32Error = 1314;
                    return false;
                }
                var si = new STARTUPINFOW
                {
                    cb = (uint)Marshal.SizeOf<STARTUPINFOW>(),
                    dwFlags = NativeConstants.STARTF_USESHOWWINDOW,
                    wShowWindow = (ushort)NativeConstants.SW_SHOWNOACTIVATE
                };
                if (!Advapi32Api.CreateProcessWithTokenW(token, NativeConstants.LOGON_WITH_PROFILE, exePath,
                        null, NativeConstants.CREATE_NO_WINDOW | NativeConstants.CREATE_SUSPENDED, IntPtr.Zero, directory, ref si, out var pi))
                {
                    win32Error = Marshal.GetLastWin32Error();
                    failReason = $"标准权限启动失败（Win32 {win32Error}）。";
                    return false;
                }
                try
                {
                    ResetProcessAffinityToSystemMask(pi.hProcess);
                    if (Kernel32Api.ResumeThread(pi.hThread) == uint.MaxValue)
                    {
                        win32Error = Marshal.GetLastWin32Error();
                        Kernel32Api.TerminateProcess(pi.hProcess, 1);
                        failReason = "恢复标准权限进程失败。";
                        return false;
                    }
                    newPid = pi.dwProcessId;
                }
                finally
                {
                    if (pi.hThread != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hThread);
                    if (pi.hProcess != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hProcess);
                }
            }
            failReason = newPid == 0 ? "未取得新进程号。" : "";
            return newPid != 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or
            InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (ex is System.ComponentModel.Win32Exception native) win32Error = native.NativeErrorCode;
            failReason = $"启动失败：{ex.Message}";
            return false;
        }
        finally { if (owned != IntPtr.Zero) Kernel32Api.CloseHandle(owned); }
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
                    NativeConstants.TOKEN_QUERY | NativeConstants.TOKEN_DUPLICATE | NativeConstants.TOKEN_ASSIGN_PRIMARY,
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
                NativeConstants.CREATE_SUSPENDED,
                IntPtr.Zero,
                null,
                ref si,
                out var pi))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        try
        {
            ResetProcessAffinityToSystemMask(pi.hProcess);
            if (Kernel32Api.ResumeThread(pi.hThread) == uint.MaxValue)
            {
                win32Error = Marshal.GetLastWin32Error();
                Kernel32Api.TerminateProcess(pi.hProcess, 1);
                return false;
            }
            win32Error = 0;
            return true;
        }
        finally
        {
            if (pi.hThread != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) Kernel32Api.CloseHandle(pi.hProcess);
        }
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
        IntPtr shellHwnd = User32Api.GetShellWindow();
        if (shellHwnd == IntPtr.Zero) return 0;

        User32Api.GetWindowThreadProcessId(shellHwnd, out uint shellPid);
        if (shellPid == 0 || shellPid == excludedPid) return 0;

        if (!Kernel32Api.ProcessIdToSessionId(shellPid, out uint shellSession) ||
            !Kernel32Api.ProcessIdToSessionId((uint)Environment.ProcessId, out uint ownSession) ||
            shellSession != ownSession)
        {
            return 0;
        }

        string expectedShellExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        IntPtr hProc = Kernel32Api.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, shellPid);
        if (hProc == IntPtr.Zero) return 0;
        try
        {
            string? actualExe = ReadImage(hProc);
            return string.Equals(actualExe, expectedShellExe, StringComparison.OrdinalIgnoreCase) ? shellPid : 0;
        }
        finally
        {
            Kernel32Api.CloseHandle(hProc);
        }
    }
}
