# 进程控制安全护栏、启动项、服务与开机自启契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Control/`

## 1. 铁壁安全护栏与防 TOCTOU 契约
- **单句柄身份强绑定（遵循 `delivery.md:118`）**：所有写操作（挂起、恢复、结束、结束进程树、设置亲和性、效率模式、优先级）均须由调用方传入 `(uint pid, long createTime)`。后端使用**单次合并权限 `OpenProcess`**（如 `PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_TERMINATE`）拿到句柄后，**必须在同一句柄上先调用 `GetProcessTimes` 校验 `CreationTime == expectedCreateTime`**；不匹配立即关闭句柄并返回 `PID_REUSED`，绝不先查后关再开。
- **L3 永久不可杀 / 不可挂起护栏（后端硬锁，前端不可绕过）**：
  1. 静态硬锁名单：`PID 0`、`PID 4 (System)`、`Registry`、`Memory Compression`、`Secure System`、`smss.exe`、`csrss.exe`、`wininit.exe`、`winlogon.exe`、`services.exe`、`lsass.exe`、`lsaiso.exe`、`fontdrvhost.exe`，以及 **`dwm.exe`**（强杀/重启 `dwm.exe` 会引发 `DXGI_ERROR_DEVICE_REMOVED` 直接崩掉后台 GPU 图形处理大户，故升级为 L3 保护锁，严禁一键重启！）；
  2. **动态内核临界锁**：在同一句柄上调用 `kernel32.dll!IsProcessCritical(hProc, out bool isCritical)`，凡 `isCritical == true` 一律拦截返回 `BLOCKED_L3`；
  3. **自身保护锁**：禁止挂起或结束自身 PID 及本应用派生的全部 `msedgewebview2.exe` 子进程（返回 `BLOCKED_SELF`）。
- **L1 可重启壳层**：仅 `explorer.exe` 列为 L1，支持优雅退出并重启 `explorer.exe` 且核实新 PID 出现。

## 2. 进程控制动作与回读核验语义
- **挂起 / 恢复**：调用 `ntdll.dll!NtSuspendProcess` / `NtResumeProcess`（原子挂起整进程）；每次成功挂起原子写入 `%USERPROFILE%\.lixing\corespec\suspended-ledger.json`（先写 `.tmp` 再 `File.Move(..., overwrite: true)`），恢复后移除该项。正常退出时若账本仍有存活挂起项，自动按 `(pid, createTime)` 恢复并记录日志；崩溃重启发现同 `(pid, createTime)` 存活挂起项，经界面横幅提供一键恢复。
- **结束进程 / 结束进程树**：单进程调用 `TerminateProcess`；进程树先按 `child.CreateTime >= parent.CreateTime` 递归过滤（彻底杜绝因父 PID 复用误杀孤儿无辜进程！），按叶→根顺序逐个校验 L3 与 `(pid, createTime)`，返回逐节点成败明细。
- **CPU 亲和性**：`SetProcessAffinityMask`（拒绝 0 掩码，与系统可用掩码取交集），执行后回读 `GetProcessAffinityMask` 返回真实生效掩码。
- **效率模式（EcoQoS）**：与 Win11 任务管理器对齐，联合设置 `SetProcessInformation(ProcessPowerThrottling = 4, ControlMask=1, StateMask=1/0)` 与 `SetPriorityClass(IDLE / NORMAL)`；回读 `GetProcessInformation` 遇已知平台 `ERROR_INVALID_PARAMETER (0x57)` 时按已受理并结合优先级回读汇报，不误报失败。
- **优先级**：`SetPriorityClass` 执行后必调 `GetPriorityClass` 回读真实生效值（防止非管理员申请 `REALTIME` 被内核静默降级却误报成功）。
- **打开文件位置**：校验 `File.Exists(path)` 后使用 `ProcessStartInfo("explorer.exe")` + `ArgumentList.Add("/select," + path)`（绝不字符串拼接命令行防注入）。
- **权限失败诚实反馈**：所有 `ACCESS_DENIED (5)` 均原样返回 `ok: false, errorCode: "ACCESS_DENIED", win32Error: 5`，绝不伪造成功。

## 3. 全景启动项、Windows 服务与自身登录自启
- **启动项**：读取 `HKCU` / `HKLM` 下 `Software\Microsoft\Windows\CurrentVersion\Run`（含 `WOW6432Node`）与用户/公共 `Startup` 文件夹；启停状态严格读写 Windows 原生 `Explorer\StartupApproved\Run` / `StartupFolder` 的 **12 字节二进制标志**（启用 = `02 00 00 00` + 8×`00`；禁用 = `03 00 00 00` + 8 字节当前 UTC `FILETIME`），100% 可逆不删原键；非管理员修改 `HKLM` 返回 `ELEVATION_REQUIRED`。
- **服务治理**：通过 `ServiceController` / SCM 枚举服务并按 `EnumServicesStatusEx`（x64 步长 56 字节）关联宿主 `svchost.exe` PID；内置关键服务防误停名单（`RpcSs`、`DcomLaunch`、`LSM`、`BFE`、`WinDefend`、`EventLog` 等）；启动/停止无权时返回 `ELEVATION_REQUIRED`。
- **自身登录时启动（遵循 `delivery.md:141`）**：
  - 初始默认关闭；开启时向 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 写入 `CoreSpec = "\"<Environment.ProcessPath>\" --minimized"`（无黑框静默进托盘）；
  - 状态查询每次实时回读注册表并比对当前可执行路径；关闭或执行 `--uninstall` 立即删除 `CoreSpec` 键并回读确认清理完成。
