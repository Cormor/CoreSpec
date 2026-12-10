# 进程控制安全护栏、权限特权、启动项、服务与开机自启契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Control/`

## 1. 铁壁安全护栏与防 TOCTOU 契约
- **单句柄身份强绑定与 P0 64 位零容差字符串协议（遵循 `delivery.md:118`）**：所有写操作（挂起、恢复、结束、结束进程树、设置亲和性、效率模式、优先级）均须由调用方传入 `(uint pid, long createTime)`。由于 Windows 64 位 `FILETIME`（~`1.34×10^17`，57 bit）与 `>53` 核 `AffinityMask` 会被 JS IEEE-754 binary64（53 bit）强制舍入导致 `PID_REUSED` 误拦截，跨 JS 边界的全部 7 处 `CreateTime` / `AffinityMask` / `SystemAffinityMask`（`TelemetryModels` 6 字段 + `ControlModels` `SuspendedLedgerEntry.CreateTime` + `HandoffStateStore.ToUiHandoffContextDto` + `MainConsoleHost.focusProcess` + `ProcessController` 4 处 `ControlActionResult.Data`）均通过 `Int64StringJsonConverter` / `UInt64StringJsonConverter`（`[property: JsonConverter(...)]`）统一输出精确十进制字符串并兼容读取 String/Number；`GetLong`/`GetULong` 解析字符串并 `Trim()`。后端使用**单次合并权限 `OpenProcess`**（如 `PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_TERMINATE`）拿到句柄后，**必须在同一句柄上先调用 `GetProcessTimes` 校验 `CreationTime == expectedCreateTime`**；不匹配立即关闭句柄、在日志记录 `expectedCt / actualCt / diff` 并返回 `PID_REUSED`，绝不先查后关再开。
- **L3 永久不可杀 / 不可挂起护栏（后端硬锁，前端不可绕过）**：
  1. 静态硬锁名单：`PID 0`、`PID 4 (System)`、`Registry`、`Memory Compression`、`Secure System`、`smss.exe`、`csrss.exe`、`wininit.exe`、`winlogon.exe`、`services.exe`、`lsass.exe`、`lsaiso.exe`、`fontdrvhost.exe`，以及 **`dwm.exe`**（强杀/重启 `dwm.exe` 会引发 `DXGI_ERROR_DEVICE_REMOVED` 直接崩掉后台 GPU 图形处理大户，故升级为 L3 保护锁，严禁一键重启！）；
  2. **动态内核临界锁**：在同一句柄上调用 `kernel32.dll!IsProcessCritical(hProc, out bool isCritical)`，凡 `isCritical == true` 一律拦截返回 `BLOCKED_L3`；
  3. **自身保护锁**：禁止挂起或结束自身 PID 及本应用派生的全部 `msedgewebview2.exe` 子进程（返回 `BLOCKED_SELF`）。
- **权限资格探测与管理员特权激活（`TokenPrivilegeHelper`）**：
  - 通过 `OpenProcessToken` + `GetTokenInformation(TokenElevationType = 18)` + `WindowsPrincipal.IsInRole(Administrator)` 精准区分三态资格：`already_elevated`（当前已为管理员权限）、`can_elevate_same_user`（Split-Token 管理员，支持单步提权与免确认管理员自启）与 `standard_user_no_auto_elevate`（纯标准账户，无 Linked Full Token）；
  - 每次 `AdjustTokenPrivileges` 必须同时核对返回值与 `Marshal.GetLastWin32Error() != 1300 (ERROR_NOT_ALL_ASSIGNED)`；进程以管理员身份启动时自动启用 `SeDebugPrivilege`，调整进程优先级至「实时」前按需启用 `SeIncreaseBasePriorityPrivilege`。
- **L1 可重启壳层（管理员下「先克隆再终止」脱权防泄漏）**：仅 `explorer.exe` 列为 L1。终止 `explorer.exe` 前，若当前为管理员权限，先复用已核验旧 `explorer.exe` 句柄调用 `OpenProcessToken` + `DuplicateTokenEx` 克隆其真实标准权限主令牌；终止后等待系统自动拉起窗口延长至 **`1500ms`**；若需手动补拉起且当前为管理员权限，按需启用 `SeImpersonatePrivilege` 后通过 `CreateProcessWithTokenW` 以克隆的标准令牌脱权启动 `%SystemRoot%\explorer.exe` 并核实新 PID；**严禁以管理员身份启动 `explorer.exe`**，脱权失败时诚实提示用户按 `Ctrl+Shift+Esc` 启动。

## 2. 进程控制动作、命令行受限原因与自然中文文案
- **挂起 / 恢复、账本拉齐与控制后即时内核态刷新**：调用 `ntdll.dll!NtSuspendProcess` / `NtResumeProcess`（原子挂起整进程）；每次成功挂起原子写入 `%USERPROFILE%\.lixing\corespec\suspended-ledger.json`（先写 `.tmp` 再 `File.Move(..., overwrite: true)`），恢复后移除该项；`SuspendedLedgerStore` 维护内存缓存 + `LastWriteTimeUtc`（空账本 O(1) 零扫描，Layer 2 全量批采顺带调用 `ReconcileAlive(IReadOnlyList<ProcessEntry>)` 完成 O(K) 存活对账，杜绝重复 2MB 进程快照分配与外部退出残留幽灵徽章）；L2 新增 `process.suspendedLedger` IPC 按需返回全量存活挂起账本（`SuspendedLedgerEntry[]`）。正常退出时若账本仍有存活挂起项，自动按 `(pid, createTime)` 恢复并记录日志；崩溃或提权移交（`QUIT_HANDOFF` / `QUIT_HANDOFF_AUTOSTART`）保留存活挂起项由新实例无缝接管。进程控制动作（挂起/恢复/效率模式/优先级/亲和性）完成后立即调用 `SystemTelemetryEngine.RefreshProcessControlState(pid, createTime)` 实测刷新快照态，同时 `ProcessMetadataCache.InspectProcessDetail` 优先实测内核线程 `WaitReason == Suspended` 与 `GetProcessInformation(ProcessPowerThrottling)` 判定真实挂起与效率模式（解决暂停采样态抽屉状态僵死问题）。
- **结束进程 / 结束进程树**：单进程调用 `TerminateProcess`；进程树先按 `child.CreateTime >= parent.CreateTime` 递归过滤（彻底杜绝因父 PID 复用误杀孤儿无辜进程！），按叶→根顺序逐个校验 L3 与 `(pid, createTime)`，返回逐节点成败明细。
- **CPU 亲和性**：`SetProcessAffinityMask`（拒绝 0 掩码，与系统可用掩码取交集），执行后回读 `GetProcessAffinityMask` 返回真实生效掩码。
- **效率模式**：与 Win11 任务管理器对齐，联合设置 `SetProcessInformation(ProcessPowerThrottling = 4, ControlMask=1, StateMask=1/0)` 与 `SetPriorityClass(IDLE / NORMAL)`；回读 `GetProcessInformation` 遇已知平台 `ERROR_INVALID_PARAMETER (0x57)` 时按已受理并结合优先级回读汇报，不误报失败。
- **优先级**：`SetPriorityClass` 执行后必调 `GetPriorityClass` 回读真实生效值（防止权限受限申请「实时」被内核静默降级却误报成功）。
- **打开文件位置（逗号路径免疫）**：优先在独立 STA 线程（显式 `CoInitializeEx(COINIT_APARTMENTTHREADED)` / `CoUninitialize()`）调用 `ILCreateFromPathW` + `SHOpenFolderAndSelectItems` + `ILFree`；失败校验不含 `"` 与控制字符后用 `explorer.exe` 参数 `/select,"<path>"` 回退；管理员下遇到标准会话映射的网络盘符不存在时给出清晰自然中文提示。
- **结构化命令行受限原因与去黑话**：`ProcessDetailInfo` 提供 `CommandLineDenyReason`（`"none" | "kernel_pseudo" | "exited" | "access_denied"`）；全部面向用户的操作结果与失败提示使用自然中文（保留错误码于 `ErrorCode`/`Win32Error` 及日志，不向界面暴露底层内部术语）。

## 3. 全景启动项、Windows 服务与三态互斥开机自启
- **启动项**：读取 `当前用户` / `所有用户` 注册表 `Run`（含 32 位兼容分支）与用户/公共 `Startup` 文件夹；启停状态严格读写 Windows 原生 `Explorer\StartupApproved\Run` / `StartupFolder` 的 **12 字节二进制标志**（启用 = `02 00 00 00` + 8×`00`；禁用 = `03 00 00 00` + 8 字节当前 UTC `FILETIME`），100% 可逆不删原键；非管理员修改系统级启动项返回 `ELEVATION_REQUIRED`。支持 `startup.openLocation` 仅安全解析命令行首段可执行路径（引号优先 + `.exe`/`.bat`/`.cmd`/`.lnk` 截取 + `File.Exists` 校验）后调用 `explorer.exe /select,"..."`，严禁向 `Process.Start` 透传原始命令行。
- **服务治理**：通过 SCM 枚举服务并按 `EnumServicesStatusEx`（x64 步长 56 字节）关联宿主 `svchost.exe` PID；内置关键服务防误停名单（`RpcSs`、`DcomLaunch`、`LSM`、`BFE`、`WinDefend`、`EventLog` 等）；支持 `service.restart` 经 `ServiceManager.RestartService(name)` 先停后启带 8s 有界等待并严守关键服务护栏；启动/停止/重启无权时返回 `ELEVATION_REQUIRED`。
- **自身三态互斥开机自启（遵循 `delivery.md:141`，初始默认 `off`）**：
  - 唯一三态：`AutoStartMode ∈ { "off", "standard", "elevated" }`，任何时刻最多存在一条有效通道：
    - `standard`：写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 值 `CoreSpec = "\"<Environment.ProcessPath>\" --minimized"`；
    - `elevated`（管理员权限免确认静默自启）：基于零外部依赖的 Windows Task Scheduler 2.0 COM（`Schedule.Service`，经严格连续 vtable 或 `InterfaceIsIDispatch + [DispId]` 声明，`Marshal.FinalReleaseComObject` 释放 RCW，禁调 `schtasks.exe`）。在目录 `\Lixing`（强制调用 `SetSecurityDescriptor("D:PAI(A;CI;FA;;;SY)(A;CI;FA;;;BA)(A;CI;FR;;;AU)", 0)` 防低权预建投毒）下注册当前用户 SID 隔离任务 `\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>`；任务 SDDL `D:PAI(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;<OwnerUserSid>)` 配合 `flags = 0x16 (TASK_CREATE_OR_UPDATE | TASK_DONT_ADD_PRINCIPAL_ACE)` 禁授非管理员 `FX/FW`；XML 1.2 硬参数：`LogonTrigger`（`<Enabled>true</Enabled>` 后接 `<UserId>`）、`InteractiveToken`、`HighestAvailable`、`ExecutionTimeLimit=PT0S`、`DisallowStartIfOnBatteries=false`、`StopIfGoingOnBatteries=false`、`MultipleInstancesPolicy=IgnoreNew`、`AllowHardTerminate=false`、`AllowStartOnDemand=false`、`Priority=4`、`<Arguments>--minimized --autostart-elevated</Arguments>`；
  - **严格互斥切换顺序与 `--task-op` 静默通道**：
    - `standard → elevated` 先注册并回读计划任务成功后再删除 `HKCU\Run`（失败诚实报 `HasConflict = true`）；`elevated → standard` 先删除计划任务成功（取消确认则中止，绝不造双启）后再写 `HKCU\Run`；`any → off` 双源清理并回读；
    - 中权变更统一在 `Task.Run` 后台调用自身无窗 `--task-op={install-elevated-autostart|remove-elevated-autostart} --expected-sid=<sid> --result-file="<tmpJson>"`（绝不接受外部 `--exe-path`、首行跨账户拦截返回 `21`、严格校验证明文件正则 `^taskop-[0-9a-f]{32}\.json$` 与路径无重解析点、`FileMode.CreateNew` 写入即退）；
    - 向前端统一提供脱敏 DTO `AutoStartStatusDto`（不暴露注册命令行，含 `Mode`/`PathMatches`/`RegisteredFileExists`/`RegisteredDirHint`/`HasConflict`/`IsInUserWritableDir`/`IsVolatileTempLocation`/`ElevatedSupported`），便携路径失配不静默覆盖，可写/临时目录仅温和提醒。
  - **卸载清理（`--uninstall`）**：双清 `HKCU\Run`、计划任务 `\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>`（支持 `--no-uac`）与双套 WebView2 缓存，保留用户配置目录。
