# 遥测采集、指标口径与 60s 环形回放契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Native/`、`src/CoreSpec.Telemetry/`

## 1. 性能与采样分层契约
- 严禁 WMI 与 `Process.GetProcesses()` 全量托管遍历；所有 1Hz 热路径在单一后台 `PeriodicTimer` 线程复用预分配非托管缓冲完成，使用单调时钟 `Stopwatch.GetTimestamp()` 计算采样间隔防 NTP 校时跳变。
- **Tier-0（托盘最小化常驻，L1/L2 均不可见）**：仅运行极轻量内核采集：`NtQuerySystemInformation(8)`（全核 CPU，~0.1ms）+ `K32GetPerformanceInfo`/`GlobalMemoryStatusEx`（内存/提交，~0.7ms）+ `PdhAddEnglishCounterW`（效用率/盘符/Standby，~0.7ms）+ 低频 `GetIfTable2`（2s 节律），写入 60s 原生环形缓冲；**跳过 500+ 进程下高开销的 `NtQuerySystemInformation(5)` 全进程遍历**（仅在检测到整机尖峰 CPU `>= 85%` / Commit `>= 88%` / Disk `>= 400 MB/s` 且满足 15s 冷却窗口时按需单拍记录元凶），自身内存与 CPU 由当前进程轻量直读。目标：单次采样 P95 `< 5 ms`，600+ 进程下常驻 CPU `< 0.10%`。
- **Tier-1（L1 悬浮窗或 L2 主控台可见）**：即时开启 `NtQuerySystemInformation(5)` 全进程单次批采（打开窗口瞬间同步拍一帧零延迟展示）与 2s 节律 IPv4/IPv6 连接表（或搜索 `:端口` 即时触发）；仅切换至「硬件与性能」页时即时启用只读 PDH GPU 计数器与按需 `LOAD_LIBRARY_SEARCH_SYSTEM32` 加载只读 `nvml.dll` 并秒回首帧。
- **异步有界元数据队列**：按 `(uint pid, long createTime)` 键控（防 PID 复用错配），投递至容量 128、并发 2 的后台 `Channel`，仅在新进程出现时调用 `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageNameW`，发行商/文件描述按规范化路径二次去重；命令行（`NtQueryInformationProcess(ProcessCommandLineInformation=60)`）与模块信息仅在用户展开进程检查器抽屉时按需单进程查询。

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
- **内存**：`K32GetPerformanceInfo` 返回各字段单位为**页**（必乘 `PageSize`）；结合 `GlobalMemoryStatusEx`、PDH Standby/Free 计数器（读取失败时优雅合并为「系统可用与缓存」，绝不按假比例硬拆）及 `Memory Compression` 进程 `WorkingSetPrivateSize` 实现物理 RAM 六分区自洽，并独立高亮虚拟提交（Commit Charge / Commit Limit）及 `Commit / PrivateWS >= 3.0 && Commit >= 500 MB` 倒挂大户。
- **磁盘**：`PdhAddEnglishCounterW` 批量采 `\LogicalDisk(*)` 的 `Disk Read Bytes/sec`、`Disk Write Bytes/sec`、`Disk Reads/sec`、`Disk Writes/sec`、`Avg. Disk sec/Transfer`、`Avg. Disk Queue Length`、`% Disk Time`，加 30s 低频 `DriveInfo` 固定盘符容量；进程级读写字节诚实标注为进程总文件/IO 速率（不猜盘符）。
- **网络**：`GetIfTable2`（必 `FreeMibTable`）按网卡类型区分物理网卡与 `SoftwareLoopback` 实时上下行 Mbps 及累计 MB；`GetExtendedTcpTable` / `GetExtendedUdpTable` 双查 `AF_INET (2)` 与 `AF_INET6 (23)`，端口经 `ntohs` 转换，`::ffff:x.x.x.x` 先解包为 IPv4 再分类为 `LOOPBACK / LAN / WAN`。普通权限下进程列诚实展示活跃连接数、端口与三域归属，不拿 `OtherTransferCount` 冒充单进程网速。
- **传感器边界**：无 Ring0 内核驱动，CPU 每核温度与磁盘温度诚实标 `N/A`（不造假）；NVIDIA GPU 温度/功耗/显存仅通过 `LOAD_LIBRARY_SEARCH_SYSTEM32` 按需只读加载 `nvml.dll`，缺失则回退 PDH 并标 `N/A`。

## 3. 分层推送与 60s 环形回放
- 原生后端维护 60 秒固定容量环形缓冲，每秒记录整机摘要、全核负载与 Top 30 活跃进程切片（含 `ΔCPU` 与 `ΔCommit`）及自动检测的异常尖峰事件。
- 推给 L2 前端的数据采用分层打包：全机汇总 + 全核 + 盘符 + 网卡 + **Top 80 排序/家族聚合进程（含当前悬停锁序 ID、展开子项、选中项与搜索命中项）** + `tailSummary` 长尾聚合桶，避免 600 行全量序列化卡顿。
