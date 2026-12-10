# 遥测采集、指标口径与 60s 环形回放契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Native/`、`src/CoreSpec.Telemetry/`

## 1. 性能与采样分层契约
- 严禁 WMI 与 `Process.GetProcesses()` 全量托管遍历；所有热路径（支持 `SampleIntervalMs ∈ {1000, 2000, 5000}` 刷新频率）在单一后台 `PeriodicTimer` 线程复用预分配非托管缓冲完成，使用单调时钟 `Stopwatch.GetTimestamp()` 计算采样间隔防 NTP 校时跳变。
- **慢速采集彻底异步解耦**：`DriveInfo` 固定盘符容量（30s）、TCP/UDP 连接表（`network` 页 2s / 其余页 4s）、SCM 服务枚举（10s）均移入独立异步后台通道，主采样热路径仅读取 `volatile` 不可变快照；`SetTier1Active` / `SetFlyoutVisible` 仅置位并经 `SemaphoreSlim` 异步唤醒（UI 线程 `< 1ms` 返回）；NVML 可用时彻底短路跳过 PDH `\GPU Engine(*)` 查询打开，消除硬件页尖刺。
- **Tier-0（托盘最小化常驻，L1/L2 均不可见）**：仅运行极轻量内核采集：`NtQuerySystemInformation(8)`（全核 CPU）+ `K32GetPerformanceInfo`/`GlobalMemoryStatusEx`（内存/提交）+ `PdhAddEnglishCounterW`（效用率/盘符/Standby）+ 低频 `GetIfTable2`（2s 节律），写入 60s 原生环形缓冲；**暂停全进程遍历（仅在 CPU `>= 85%` / Commit `>= 88%` / Disk `>= 400 MB/s` / Net 物理总速率 `>= 50 Mbps` 或超近 10s 均线 `3×` 且 `>= 16 Mbps` 尖峰且满足 15s 冷却窗口时按需单拍记录元凶）、暂停连接表轮询、暂停 SCM 服务枚举，且 `netTraceMode == "tier1_only"` 下 20s 宽限后停止 ETW 会话**。目标：单次采样 P95 `< 5 ms`，600+ 进程下常驻 CPU `< 0.10%`。
- **Tier-1（L1 悬浮窗或 L2 主控台可见）**：即时开启 `NtQuerySystemInformation(5)` 全进程单次批采、异步连接表与服务枚举；提权态自动激活独立 ETW 实时网速会话（`CoreSpec_NetTrace_v1`）；仅切换至「硬件性能」页时启用 GPU 采集（NVML 优先，缺失才回退 PDH）。
- **异步有界元数据队列（防丢弃与亲和性缓存）**：按 `(uint pid, long createTime)` 键控（防 PID 复用错配），投递至容量 **`2048`**、满队策略 **`DropWrite`**、并发 2 的后台 `Channel`；仅在 `_enqueued.TryAdd(key, 0)` 后执行 `TryWrite`，若 `TryWrite` 返回 `false` 立即回滚 `_enqueued.TryRemove`，确保高密度进程下永不永久丢弃元数据与 `IsProcessCritical` 标记；同步在后台缓存进程 `AffinityMask`（`GetProcessAffinityMask`，权限不足时保留 `0`）；命令行与模块信息仅在展开进程检查器抽屉时按需单进程查询。

## 2. 精确内核结构与指标公式

### 2.1 CPU 异构核与双口径
- **异构识别（启动一次）**：调用 `GetSystemCpuSetInformation` 读取每颗逻辑核 `LogicalProcessorIndex`、`CoreIndex`、`EfficiencyClass`；存在多档 `EfficiencyClass` 时最高档标为 `P-Core`、其余标为 `E-Core`；同构 CPU 自动展示为统一核阵列，绝不硬编码核心数。
- **每核真实时间片与 DPC/ISR**：`NtQuerySystemInformation(SystemProcessorPerformanceInformation = 8)`，结构体 48 字节（`IdleTime`, `KernelTime`, `UserTime`, `DpcTime`, `InterruptTime`）：
  - Windows `KernelTime` 已包含 `IdleTime`、`DpcTime` 与 `InterruptTime`；
  - `ΔTotal = max(1, ΔKernel + ΔUser)`
  - `ΔActiveTotal = max(0, (ΔKernel - ΔIdle) + ΔUser)`
  - `ΔKernelPure = max(0, ΔKernel - ΔIdle - ΔDpc - ΔInterrupt)`
  - 严格满足 `(ΔUser + ΔKernelPure + ΔDpc + ΔInterrupt) / ΔTotal <= 100%`。
- **等效核数与双口径**：
  - 整机真实时间片 `cpuTimePct = ΣΔActiveTotal / ΣΔTotal * 100`，等效核数 `equivCores = cpuTimePct / 100 * LogicalCores`；
  - 单进程等效核数 `coresUsed = (ΔProcUser + ΔProcKernel) / ΔWall100ns`，`cpuPct = coresUsed / LogicalCores * 100`；
  - 睿频效用率与等效频率：启动一次 `CallNtPowerInformation(ProcessorInformation=11)` 取标称 `MaxMhz`；PDH 必须用 **`PdhAddEnglishCounterW`** 采集 `\Processor Information(_Total)\% Processor Utility` 与 `\Processor Information(*)\% Processor Performance`（执行 2 次 `PdhCollectQueryData` 预热；x64 `PDH_FMT_COUNTERVALUE_ITEM_W` 步长 24 字节，`doubleValue @ +16`）。

### 2.2 全进程单次批采（x64 `SYSTEM_PROCESS_INFORMATION`）
- 单次调用 `NtQuerySystemInformation(SystemProcessInformation = 5)`，遇 `STATUS_INFO_LENGTH_MISMATCH (0xC0000004)` 按 1.5× 扩容并循环重试（带上限防死循环）。
- 精确 x64 偏移与单位（每项解析前必做 `offset + 0x100 + NumberOfThreads * 0x50 <= returnedLength` 边界检查）：
  - `0x00` `NextEntryOffset` (`uint`), `0x04` `NumberOfThreads` (`uint`)
  - `0x08` `WorkingSetPrivateSize` (`long`, **字节**，私有物理常驻)
  - `0x20` `CreateTime` (`long`, 100ns FILETIME), `0x28` `UserTime` (`long`), `0x30` `KernelTime` (`long`)
  - `0x38` `ImageName` (`UNICODE_STRING`: `Length @ 0x38`, `Buffer @ 0x40`)
  - `0x48` `BasePriority` (`int`), `0x50` `UniqueProcessId` (`IntPtr`), `0x58` `InheritedFromUniqueProcessId` (`IntPtr`)
  - `0x60` `HandleCount` (`uint`), `0x90` `WorkingSetSize` (`ulong`, **字节**)
  - `0xB8` `PagefileUsage` (`ulong`, **字节**), `0xC8` `PrivatePageCount` (`ulong`, **字节**，绝不乘 4096！)
  - `0xE8` `ReadTransferCount` (`long`, 字节), `0xF0` `WriteTransferCount` (`long`, 字节)
  - `0x100` 起为 `NumberOfThreads` 个 `SYSTEM_THREAD_INFORMATION`（每项 `0x50 = 80` 字节）：仅当 **`NumberOfThreads > 0`**、全部线程均处于 `ThreadState(@+0x44) == 5`（Waiting）、`WaitReason(@+0x48) ∈ {5, 12}` 的线程数大于 0，且无任何非内核同步等待线程（其余等待线程仅允许因同步 I/O 阻塞在内核不可打断 `WaitReason == 0 (Executive)` 且挂起线程占比 `>= 50%`）时判定为真实 `Suspended`（零线程系统进程如 `Idle/Registry/Memory Compression` 与正常进程永不误判挂起，同时兼容带同步管道/文件 I/O 的 `.NET`/`node`/`python` 进程被 `NtSuspendProcess` 冻结时的真实状态）。
- 必须包含启动/单测自校验：对照当前进程 `Environment.ProcessId`、`PrivateMemorySize64` 与线程数断言零偏移错位。

### 2.3 内存六分区、磁盘、网络与诚实边界
- **内存**：`K32GetPerformanceInfo` 返回各字段单位为**页**（必乘 `PageSize`）；结合 `GlobalMemoryStatusEx`、PDH Standby/Free 计数器（读取失败时优雅合并为「系统可用与缓存」，绝不按假比例硬拆）及 `Memory Compression` 进程 `WorkingSetPrivateSize` 实现物理 RAM 六分区自洽，并独立高亮虚拟提交（Commit Charge / Commit Limit）及 `Commit / PrivateWS >= 3.0 && Commit >= 500 MB` 高虚拟提交大户。
- **磁盘**：`PdhAddEnglishCounterW` 批量采 `\LogicalDisk(*)` 的 `Disk Read Bytes/sec`、`Disk Write Bytes/sec`、`Disk Reads/sec`、`Disk Writes/sec`、`Avg. Disk sec/Transfer`、`Avg. Disk Queue Length`、`% Disk Time`，加 30s 低频 `DriveInfo` 固定盘符容量；进程级读写字节诚实标注为进程总文件/IO 速率（不猜盘符）。
- **网络与纯 P/Invoke ETW 单进程实时网速**：
  - `GetIfTable2`（必 `FreeMibTable`）按网卡类型区分物理网卡与 `SoftwareLoopback` 实时上下行 Mbps 及累计 MB；`GetExtendedTcpTable` / `GetExtendedUdpTable` 双查 `AF_INET (2)` 与 `AF_INET6 (23)`，端口经 `ntohs` 转换，`::ffff:x.x.x.x` 先解包为 IPv4 再分类为 `LOOPBACK / LAN / WAN`。
  - **提权态 ETW 实时网速引擎**：建立独立实时会话 `CoreSpec_NetTrace_v1`，订阅 `Microsoft-Windows-Kernel-Network`（`{7dd42a49-5329-4832-8dfd-43d979153a88}`，`MatchAnyKeyword = 0x10 | 0x20`，`Level = 4`，`FlushTimer = 1` 秒强制刷出）；仅解析流量事件 IPv4 (`10/11/42/43`, `UserDataLength >= 20`) 与 IPv6 (`26/27/58/59`, `UserDataLength >= 44`)，从 `UserData+0` 读取真实 PID，按 Send (`sport/dport`) 与 Recv (`dport/sport`) 方向翻转并经 `ntohs` 还原端口，原生分离物理流量与环回流量（`127.0.0.0/8`、`::1`、`::ffff:127.x`）；连接级速率 TCP/TCP6 按 `(pid, localPort, remotePort)`、UDP/UDP6 按 `(pid, localPort)` 聚合；遇 `ERROR_ALREADY_EXISTS (183)` 自动清理残留后重试，`ERROR_ACCESS_DENIED (5)` 诚实标记 `perProcessNetStatus = "elevation_required"`（绝不伪造单进程网速）。
- **传感器边界**：无 Ring0 内核驱动，CPU 每核温度与磁盘温度诚实标 `N/A`（不造假）；NVIDIA GPU 温度/功耗/显存仅通过 `LOAD_LIBRARY_SEARCH_SYSTEM32` 按需只读加载 `nvml.dll`，缺失则回退 PDH 并标 `N/A`。

## 3. 27 列排序、墙钟稳态器与真·60s 多维环形回放
- **27 列全量排序与确定性次级键**：支持全部 27 列（`name, pid, ppid, cpu, cpuUtil, spark, mem, workingSet, commit, commitRatio, disk, ioRead, ioWrite, netTotal(+net), netDown, netUp, netLoopback, netConns, threads, handles, status, risk, priority, startTime, publisher, services, exePath`）服务端排序，统一追加确定性次级键 `.ThenByDescending(CpuPct).ThenBy(Pid).ThenBy(CreateTime)`。
- **墙钟进程列表稳态器（`ProcessProjectionStabilizer`）**：全部滞回与 Grace 均按墙钟毫秒计算（免疫 2s/5s 刷新膨胀）：核心筛选滞回 `3000ms`（仅在 `AffinityMask != 0` 时排除明确绑定他核的进程）；数值列 `AUTO` 轻滞回 `>= max(3%, ε)` 或持续领先 `>= 1800ms`；主动筛选/排序变化或切入 `REPLAY` 立即清空；用户主动终止的进程经 `NotifyProcessTerminated` 立即跳过 Grace；`AUTO` 态不留存已退出进程，`grace_exited` 仅 `HOVER_LOCKED` 启用；`grace_leaving` 留存 `2500ms`；`HOVER_LOCKED` 经 `PinnedKeys` 保底全量返回。
- **真·60s 多维环形回放与 `NET` 尖峰**：60 秒环形缓冲每帧真实保存 `DiskSummary`、`NetworkSummary`（含 `DiskReadMbSec`/`DiskWriteMbSec`/`NetDownMbps`/`NetUpMbps`/`NetLoopbackMbps`/`PerProcessNetRecorded`）及 `Top 25 CPU ∪ Top 15 Net ∪ Top 10 Commit ∪ Top 10 Disk` 去重进程切片，回放时严格展示历史帧的磁盘与网络数据（绝不混用 LIVE 实时盘/网数据），并新增 `NET` 异常尖峰自动检测。
- **分层打包与瘦身推送**：仅在 `activeView == "network"` 时序列化完整 `Connections` 数组（其余视图为空数组）；`TailSummary` 严格仅统计当前筛选命中中超出 `MaxRows` 的省略项（含 `FilteredMatchedCount`、网速、工作集、线程/句柄与连接数）；`TelemetrySnapshot.SuspendedLedgerCount` 由宿主按全机真实挂起账本独立传入，不受筛选影响。
