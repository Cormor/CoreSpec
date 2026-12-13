# 遥测采集、指标口径与 60s 环形回放契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Native/`、`src/CoreSpec.Telemetry/`

## 1. 性能与采样分层契约（`0.1s–5.0s` 三层解耦与恒定 1Hz 历史环）
- 严禁 WMI 与 `Process.GetProcesses()` 全量托管遍历；所有热路径（`SampleIntervalMs ∈ [100, 5000]` 连续刷新间隔，Tier-0 强锁 `1000ms`）在单一后台自适应循环复用预分配非托管缓冲完成，使用单调时钟 `Stopwatch.GetTimestamp()` 计算采样间隔防 NTP 校时跳变。
- **三层快慢解耦调度（Layer 1 / Layer 2 / Layer 3）**：
  - **Layer 1（前台极速层，支持真 `100ms` / 10Hz，`<0.35ms`）**：`NtQuerySystemInformation(8)`（每核时间片）+ `K32GetPerformanceInfo`/`GlobalMemoryStatusEx`（内存）+ `EtwNetworkTraceCollector.HarvestPidDeltaBytes()` 推入 1000ms 滚动字节环形窗，生成单调递增 `long FrameSeq` 并向激活态 L2 推送轻量 `telemetry.fast`（`{ frameSeq, timestampMs, timeLabel, healthLevel, healthReason, cpu, memory, disk, network(connections=[]), pidNetRates? }`，在 `_replayOffsetSec > 0 || IsPaused` 时禁发；`pidNetRates` 仅在 `SampleIntervalMs < 250` 且 ETW active 时下发有流量 PID 的 `[downBps, upBps, loopBps]`）。
    - **300ms 4 槽环形物理计数滑窗（CPU 去量子化）**：为消除 `0.1s` 高频下 Windows 15.625ms 系统时钟量化锯齿，`SystemTelemetryEngine` 维护 4 槽 `SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[]` + `Stopwatch` 环形快照（`< 4KB`）。**仅当 `isTier1 && _sampleIntervalMs < 300` 时启用**，在窗口内寻找满足 **`260ms <= ageMs <= 600ms`** 且最接近 `300ms` 的历史原始快照计算物理时间差分（未凑齐窗口时回退相邻两帧差分）；在 `SetPaused(false)`、`SetSampleIntervalMs(...)`、`SetTier1Active(true)` 时**强制清空**该滑窗，防止暂停恢复或切频瞬间混入陈旧历史均值；Tier-0 后台完全旁路。
  - **Layer 2（全量进程批采，串行背压）**：`T_proc = Clamp(Max(T_ui, Min(T_ui < 500 ? 650 : 950, Max(200, Ceil(ewmaScanMs * 5.0)))), 200, 5000)`（低频视图另经 `ComputeEffectiveLayer2IntervalMs` 降至 `>= 2000ms`）；按需执行 `NtQuerySystemInformation(5)` 全进程单次批采（进程名按 `(Pid, CreateTime)` 缓存复用，Tier-0 宽限后释放原生缓冲）、读取 1000ms 平滑 `PidNetRate` 快照（绝不二次收割 ETW）并调用 `SuspendedLedgerStore.ReconcileAlive(allEntries)` 完成 O(K) 账本存活对账；`ProcessEntry` 移除零消费的 `MemHist` / `NetHist`，新增标量 `SparkPeak`，仅在 `IncludeCpuHist == true` 或选中抽屉目标行时懒拷贝 `CpuHist`；主控台活跃推帧同步执行按视图/可见列/时间轴版本号（`timelineUnchanged`）瘦身。
  - **Layer 3（外围异步节流）**：快 PDH 采集 `>= 500ms`、网卡 `GetIfTable2` 在 `isTier1 && _sampleIntervalMs <= 250` 时降至 `>= 250ms`（其余 Tier-1 `>= 500ms`、Tier-0 `>= 2000ms`，消除 0.1s 多帧平顶阶梯）、磁盘 PDH 保持 `>= 1000ms`、托盘微图标 `>= 1000ms`、TCP/UDP 连接表（`network` 页或存在单进程 `networkFocus` 时 `>= 1000ms` / 其余页无焦点时停采或保持空表，且仅在 `TriggerConnectionsRefreshIfDue` 实际执行时唯一调用 `EtwNetworkTraceCollector.HarvestConnRates(connDtSec)`）、SCM 服务枚举 `10s`、`DriveInfo` 固定盘符容量 `30s`；硬件采集（物理磁盘 IOCTL `>= 5000ms`、CPU 温度桥接 `>= 1000ms` 与独立异步 `GpuTelemetrySampler` `1Hz` 单循环）**严格门控 `_hardwareViewActive == true`**；`SetTier1Active` / `SetFlyoutVisible` 仅置位并经 `SemaphoreSlim` 异步唤醒（UI 线程 `< 1ms` 返回）；GPU `\GPU Engine(*)` 等 PDH 采集彻底移出 Layer-1 主循环，并删除 `PdhTelemetryCollector` 中“有 NVML 即跳过 PDH”的 `devices.Count == 0` 核显消失分支。
- **64 位零容差字符串序列化（零浮点降级）**：`TelemetryModels.cs` 中全部 `CreateTime`（含 `GpuProcessEntry.CreateTime`、`ProcessEntry.CreateTime`、`HistoryTopProcess.CreateTime`、`ProcessDetailInfo.CreateTime`）与 `AffinityMask` / `SystemAffinityMask` 均标注 `Int64StringJsonConverter` / `UInt64StringJsonConverter`。移除 `Json64BitConverters` 中的 `GetDouble()` 浮点降级逻辑，严格整型解析拒浮点与溢出；`createTime` 跨 WebView2 JSON 全链路输出精确十进制 64 位无损字符串；`UInt64StringJsonConverter.Read` 同时兼容规范化 `0x` 十六进制字符串与十进制无损字符串（保护旧配置与既有单测）。
- **恒定 1Hz 墙钟历史环与向后兼容**：公开 `SampleOnce(bool forceProcessScan = false)` 保持同步并默认强制入环以兼容既有单测；内部高频循环每跨过 `1000ms` 墙钟边界才写入 1 帧聚合 `HistoryFrame`（携带 Sticky-Max `HistoryTickSummary.SpikeType ∈ {"CPU","COMMIT","DISK","NET",""}`，优先级 `CPU/COMMIT > DISK > NET`）并同步推进 `_recentNetMbps` 10s 均线窗口；`T_ui > 1000ms`（如 5s）且处于 Tier-1 时，中间 1Hz 历史帧复用最近一次 Layer 2 `lastHistoryTopProcesses`（刷新 1s 平滑 ETW 网速）杜绝回放空表。
- **Tier-0（托盘最小化常驻，L1/L2 均不可见）**：强制锁定 `1000ms` 采样周期（无视前台 `SampleIntervalMs` 高频配置），仅运行极轻量内核采集写入 60s 原生环形缓冲；**暂停全进程遍历（仅在 CPU `>= 85%` / Commit `>= 88%` / Disk `>= 400 MB/s` / Net 物理总速率 `>= 50 Mbps` 或超近 10s 均线 `3×` 且 `>= 16 Mbps` 尖峰且满足 15s 冷却窗口时记录系统级尖峰事件）、暂停连接表轮询、暂停 SCM 服务枚举，且 `netTraceMode == "tier1_only"` 下 20s 宽限后停止 ETW 会话**。门禁：单次采样 P95 `< 5 ms`，常驻 CPU `< 0.10%`（`--self-bench=35` 硬门禁）。
- **Tier-1（L1 悬浮窗或 L2 主控台可见）**：即时开启全进程单次批采、异步连接表与服务枚举；提权态自动激活独立 ETW 实时网速会话（`CoreSpec_NetTrace_v1`）；仅切换至「硬件性能」页时启用 GPU 采集（NVML 优先，缺失才回退 PDH）。
- **64 位严格解析与拓扑透传**：见上文 64 位零容差字符串序列化约束；`CoreTopologyInfo` 透传 `CpuSetId`、`Group`、`LogicalProcessorIndex`、`CoreIndex`、`LogicalIndex`、`Cluster`、`Label`，直接随既有 `ui.ready` `topology` 与遥测快照送达前端，**严禁新增 `system.getCpuTopology` IPC**。
- **GPU 优先级保护判定（`ProcessClassifier.IsGpuPriorityProtected`）**：`ProcessClassifier` 新增 `IsGpuPriorityProtected(uint pid, string? name)`，覆盖全部 `IsStaticL3` 名单及 `audiodg.exe`（保持既有 `GetRiskLevel` 语义不变），供控制层与治理存储统一复用。
- **异步有界元数据队列（防丢弃与亲和性缓存）**：按 `(uint pid, long createTime)` 键控（防 PID 复用错配），投递至容量 **`2048`**、满队策略 **`DropWrite`**、并发 2 的后台 `Channel`；仅在 `_enqueued.TryAdd(key, 0)` 后执行 `TryWrite`，若 `TryWrite` 返回 `false` 立即回滚 `_enqueued.TryRemove`，确保高密度进程下永不永久丢弃元数据与 `IsProcessCritical` 标记；同步在后台缓存进程 `AffinityMask`（`GetProcessAffinityMask`，权限不足时保留 `0`）；命令行与模块信息仅在展开进程检查器抽屉时按需单进程查询。

## 2. 精确内核结构与指标公式

### 2.1 CPU 异构核与双口径
- **异构识别与真实 CPU Set ID / 多组拓扑透传（启动一次）**：调用 `GetSystemCpuSetInformation` 读取每颗逻辑核 `Id (+8, uint CpuSetId)`、`Group`、`LogicalProcessorIndex`、`CoreIndex`、`EfficiencyClass` 并完整写入 `CoreTopologyInfo`（`CpuSetId / Group / LogicalProcessorIndex / CoreIndex / Cluster / Label`）；存在多档 `EfficiencyClass` 时最高档标为 `P-Core`、其余标为 `E-Core`；同构 CPU 自动展示为统一核阵列，绝不硬编码核心数或猜测多 CCD。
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
- 单次调用 `NtQuerySystemInformation(SystemProcessInformation = 5)`，遇 `STATUS_INFO_LENGTH_MISMATCH (0xC0000004)` 按 1.5× 扩容并循环重试（带上限防死循环）；`ReadAllProcesses(output, out bool isComplete)` 显式返回快照完整性（遇 API 失败、截断或越界提前退出置 `isComplete = false`），供治理引擎安全过滤不完整帧。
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
  - `GetIfTable2`（必 `FreeMibTable`）按网卡类型区分物理网卡、虚拟适配器与 `SoftwareLoopback` 实时上下行 Mbps 及累计 MB；`AdapterStaticMeta` 缓存 `InterfaceAndOperStatusFlags & 0x02`（`FilterInterface`）直接跳过 NDIS 过滤层，`ShouldCountAsPhysicalAdapter` 严格仅将 `!isLoopback && isUp && !isVirtual && !isIgnoredFilter` 计入 `PhysicalDownMbps` / `PhysicalUpMbps`，杜绝 Hyper-V `vEthernet` / VMware / VPN-TUN 虚拟网卡流量重复叠加；`Adapters` 按 `物理 > 虚拟 > 环回` 及总速率降序排列；`GetExtendedTcpTable` / `GetExtendedUdpTable` 双查 `AF_INET (2)` 与 `AF_INET6 (23)`，端口经 `ntohs` 转换，`::ffff:x.x.x.x` 先解包为 IPv4 再分类为 `LOOPBACK / LAN / WAN`。
  - **提权态 ETW 实时网速引擎（单收割 + 焦点 PID 连接隔离 + 精确 1000ms 重叠滑动窗）**：建立独立实时会话 `CoreSpec_NetTrace_v1`，订阅 `Microsoft-Windows-Kernel-Network`（`{7dd42a49-5329-4832-8dfd-43d979153a88}`，`MatchAnyKeyword = 0x10 | 0x20`，`Level = 4`，`FlushTimer = 1` 秒强制刷出）；仅解析流量事件 IPv4 (`10/11/42/43`, `UserDataLength >= 20`) 与 IPv6 (`26/27/58/59`, `UserDataLength >= 44`)，从 `UserData+0` 读取真实 PID，按 Send (`sport/dport`) 与 Recv (`dport/sport`) 方向翻转并经 `ntohs` 还原端口，原生分离物理流量与环回流量（`127.0.0.0/8`、`::1`、`::ffff:127.x`）；连接级速率 TCP/TCP6 按 `(pid, localPort, remotePort)`、UDP/UDP6 按 `(pid, localPort)` 聚合。`EtwNetworkTraceCollector` 新增 `volatile int _connectionScope`（`0` 关闭 / `-1` 全量 / `> 0` 焦点 PID）：热路径**先执行 `UpdateProcessCounters` 统计全进程总流量，再按 `_connectionScope` 过滤连接分桶**（保护概览表其他进程网速不归零）。`SystemTelemetryEngine` 保留完整焦点身份 `(pid, createTime)`，由统一 `ApplyViewDemand()` 驱动全量/焦点切换并将连接刷新周期提速至 `1000ms`；焦点切换、目标退出或 PID 复用时立即清空 `_tcpConnAccum` / `_udpConnAccum` 与历史（严禁串进程回灌）；无焦点且非 `network` 视图时 `Network.Connections` 严格保持空。彻底拆分为 `HarvestPidDeltaBytes()`（仅 Layer 1 调用，绝不触碰连接桶；`_pidAccum` 闲置清理阈值 `>= 3000ms` 墙钟 / `>= 30` 轮防 1s `FlushTimer` 抖动删桶）与 `HarvestConnRates(connDtSec)`（仅 `TriggerConnectionsRefreshIfDue` 调用），由 `SystemTelemetryEngine` 维护精确 `[nowTickMs - 1000, nowTickMs]` 重叠比例裁剪 1000ms 滑动字节窗；遇 `ERROR_ALREADY_EXISTS (183)` 自动清理残留后重试，`ERROR_ACCESS_DENIED (5)` 诚实标记 `perProcessNetStatus = "elevation_required"`（绝不伪造单进程网速）。
- **GPU 异步单循环采样、WDK 官方 ABI 物理卡去重与三层温度只读链路**：
  - **官方 WDK ABI 与物理卡去重（`D3dKmtApi` + `DxgiAdapterReader`）**：冻结微软官方常量与结构布局：`KMTQAITYPE_ADAPTERTYPE = 15`、**`KMTQAITYPE_ADAPTERADDRESS = 6`**（绝非 `31`）、`D3DKMT_ADAPTERTYPE` 32 位位掩码（`RenderSupported = 0x00000001`、`SoftwareDevice = 0x00000004`、`IndirectDisplayDevice = 0x00000040`、`ComputeOnly = 0x00000800`）、12 字节 `D3DKMT_ADAPTERADDRESS`（3×`uint`）与 x64 `D3DKMT_QUERYADAPTERINFO`。枚举 DXGI 适配器并对每个 LUID 执行单次 `D3DKMTOpenAdapterFromLuid`（必在 `finally` 配对 `D3DKMTCloseAdapter`），过滤软件卡与 `IndirectDisplayDevice=1`（排除 IDD 虚拟显示节点与 WARP），校验有效 PCI 位置（`bus <= 255, dev <= 31, fn <= 7`；查询失败绝不把 `0:0:0` 当有效地址、地址未确认绝不按型号强并）并按有效 PCI 归并 `AliasLuids`，准确保留多物理同型号卡与核显+独显。
  - **异步单循环所有权（`GpuTelemetrySampler`，零 `viewGen` 套娃）**：GPU 采集（独立 PDH `GpuQuery`：`\GPU Engine(*)`、`\GPU Adapter Memory(*)`、`\GPU Process Memory(*)` + DXGI 容量 + NVML PCI 绑定传感器）彻底迁出 Layer-1 主循环至 `GpuTelemetrySampler` 独立 `1Hz` 后台任务。同一时刻最多存在 1 个运行中循环；离开硬件/显卡页立即撤销发布资格、同步清空 `_latest`（保住 `SetHardwareViewActive(false)` 同步归零契约）并取消 Token；正在阻塞的旧原生调用（如 641ms PDH）返回时核验所有权与取消态，**严禁写回覆盖 `_latest`**；快速重进时异步等待旧循环在 `finally` 释放全部 PDH/NVML/KMT 句柄后再启新循环（不阻塞 UI 与 Layer-1）。`SystemTelemetryEngine.EnsureHardwareSensorsSampledNow()` 与 `CleanupHardwareResourcesNonBlocking()` 全量转调 `GpuTelemetrySampler`，消除一切同步直调残留。
  - **指标口径与 PCI 严格绑定**：整卡专用/共享显存已用取 PDH `GPU Adapter Memory`，总容量取 DXGI `DedicatedVideoMemory / SharedSystemMemory`（绝不以单进程 `QueryVideoMemoryInfo().CurrentUsage` 冒充整卡）；先按物理卡 `AliasLuids` 与引擎类型聚合再算各引擎利用率（不跨引擎求和、不拿单 PID 最大值冒充整卡、整体利用率取最忙引擎）；PDH 首采未就绪一律返回 `null`（前端显 `—`）绝不补零；`NvmlReader` 仅按已证实的 PCI `(Bus, Dev, Fn)` 绑定物理卡（绝不按枚举序号绑定，同型号 PCI 不确定宁显传感器未知也不串卡；`nvml.dll` 加载严守 `LOAD_LIBRARY_SEARCH_SYSTEM32` 及非重解析点 NVSMI 路径校验）；60 秒历史仅由前端按时间戳维护，后端 DTO 不重复传输历史数组。
  - **严格门控与首帧同步接口**：全部硬件传感器采集（GPU、物理磁盘、CPU 温度桥接）仅在 `_hardwareViewActive == true` 时运行，Tier-0 后台完全零磁盘/温度/GPU IOCTL 与零额外句柄；`SetHardwareViewActive(false)` 立即清零全部硬件缓存并复位 `TempC = null`、`TempSource = "unavailable"`、`TempStatus = "unsupported"`。
  - **物理磁盘温度（`StorageTemperatureReader`）**：仅在 `_hardwareViewActive == true` 且节流 `>= 5000ms`（或 `EnsureHardwareSensorsSampledNow()`）时采样。经 `CreateFileW("\\.\X:", ...)` + `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS (0x00560000)`（处理 x64 `VOLUME_DISK_EXTENTS` 4 字节填充及 `ERROR_MORE_DATA (234)` 扩容）映射 `\\.\PhysicalDrive{N}`；先试 `dwDesiredAccess = 0` 再降级 `GENERIC_READ` 发 `IOCTL_STORAGE_QUERY_PROPERTY (0x002D1400)`，首选 `StorageDeviceTemperatureProperty = 52`，不支持（`50/87/1`）降级 `StorageAdapterTemperatureProperty = 51`（严禁 `53`）；严格核对 `bytesReturned >= 24 + InfoCount * 16` 与温度范围 `[-20, 120]`，提取 `WarningTemperature` / `CriticalTemperature`，全部句柄在 `finally` 释放，非管理员静默标 `TempStatus = "elevation_required"`，不支持则缓存停采并标 `"unsupported"`；`DiskDriveTelemetry` 尾参增 `string TempStatus = "unsupported", double? TempWarningC = null, double? TempCriticalC = null`。
  - **CPU 温度零驱动只读桥接（`CpuThermalBridgeReader`）**：**严禁 WinRing0 或任何内核驱动**，仅在 `_hardwareViewActive == true` 且节流 `>= 1000ms` 时读取：
    1. 优先只读 `Global\HWiNFO_SENS_SM2`（`OpenFileMappingW(FILE_MAP_READ, false, ...)` + `MapViewOfFile` + `VirtualQuery` 获取 `RegionSize`；结构体强制 `[StructLayout(LayoutKind.Sequential, Pack = 1)]`，校验 `dwSignature == 0x53695748` 与无符号 64 位乘法边界；按 `dwSizeOfReadingElement` 动态步进读取 `CPU Package` / `Core #N` 温度并在 `finally` 释放视图与句柄，标 `TempSource = "hwinfo"`）；
    2. 次级 PDH `\Thermal Zone Information(*)` 探测（`TempSource = "acpi_zone"`，绝不填入 `CoreSample.TempC` 冒充核温），过滤 `{273.0..273.3K, 300.0K, 301.0K}` 且连续 5 次零波动的静态占位假温；
    3. 无真实传感器时诚实返回 `PackageTempC = null`、`CoreSample.TempC = null`、`TempSource = "unavailable"`（`CpuTelemetry` 尾参增 `string TempSource = "unavailable"`）。

## 3. 27 列排序、墙钟稳态器与真·60s 多维环形回放
- **27 列全量排序与确定性次级键**：支持全部 27 列（`name, pid, ppid, cpu, cpuUtil, spark, mem, workingSet, commit, commitRatio, disk, ioRead, ioWrite, netTotal(+net), netDown, netUp, netLoopback, netConns, threads, handles, status, risk, priority, startTime, publisher, services, exePath`）服务端排序，统一追加确定性次级键 `.ThenByDescending(CpuPct).ThenBy(Pid).ThenBy(CreateTime)`。
- **墙钟进程列表稳态器（`ProcessProjectionStabilizer`）**：全部滞回与 Grace 均按墙钟毫秒计算（免疫 0.1s–5s 刷新膨胀）：核心筛选滞回 `3000ms`（仅在 `AffinityMask != 0` 时排除明确绑定他核的进程；`ClusterFilter` 忽略大小写识别 `"all"` 为未过滤）；数值列 `AUTO` 轻滞回 `>= max(3%, ε)` 或持续领先 `>= 1800ms`；`"spark"` 排序直读标量 `SparkPeak`；主动筛选/排序变化或切入 `REPLAY` 立即清空；用户主动终止的进程经 `NotifyProcessTerminated` 立即跳过 Grace；`AUTO` 态不留存已退出进程，`grace_exited` 仅 `HOVER_LOCKED` 启用；`grace_leaving` 留存 `2500ms`；`HOVER_LOCKED` 经 `PinnedKeys` 保底全量返回。
- **真·60s 多维环形回放与 `NET` 尖峰**：60 秒环形缓冲每帧真实保存 `DiskSummary`、`NetworkSummary`（含 `DiskReadMbSec`/`DiskWriteMbSec`/`NetDownMbps`/`NetUpMbps`/`NetLoopbackMbps`/`PerProcessNetRecorded`）及 `Top 25 CPU ∪ Top 15 Net ∪ Top 10 Commit ∪ Top 10 Disk` 去重进程切片，回放时严格展示历史帧的磁盘与网络数据（绝不混用 LIVE 实时盘/网数据），并新增 `NET` 异常尖峰自动检测。
- **分层打包、后端连接筛选、精确端口匹配、筛选外进程跟踪与控制态即时同步**：
  - 仅在 `activeView == "network"` 或存在 `networkFocus` 时按对应作用域输出连接表：在 `activeView == "network"` 按 `TelemetryViewFilterSnapshot` 的 `NetDomain`、`NetSearch` 与 9 列白名单 `NetSortBy` / `NetSortDesc` 筛选排序并截断前 200 条 `Connections`（返回 `TotalConnectionCount` / `FilteredConnectionCount`）；在非 `network` 视图且存在有效 `networkFocus` 时仅输出聚焦进程 `(pid, createTime)` 归属的连接与焦点速率；无焦点且非 `network` 视图时 `Connections` 严格为空数组；
  - **精确 `:port` 端口搜索与环回分离**：进程搜索与连接搜索遇到以 `:` 开头且后续为纯数字的查询（如 `:80`）时，严格执行完整端口匹配（`LocalPort == 80 || RemotePort == 80` 或独立 token `:80`，绝不误匹配 `:8080`），IPv6 地址片段（如 `::1`）仍按地址匹配；环回速率（`NetLoopbackBytesSec` / `LoopbackDownMbps` / `LoopbackUpMbps`）严格与物理总速率（`NetTotalBytesSec` / `PhysicalDownMbps` / `PhysicalUpMbps`）分离；
  - **筛选外选中进程跟踪（`SelectedProcess`）与控制态即时回测**：`SystemTelemetryEngine` 新增 `SetSelectedProcess(uint? pid, long? createTime = null)` 与 `TelemetrySnapshot` 尾参 `ProcessEntry? SelectedProcess = null`。LIVE 态下 `BuildSnapshot` 优先按 `SelectedKey`（`"pid:ct"`，若 `ct <= 0` 或无冒号回退按 `Pid`）其次按 `SetSelectedProcess` 在全量活进程表匹配写入 `SelectedProcess`（并按需填充 `CpuHist`），进程已退出或处于 `REPLAY` 态置 `null`；新增 `RefreshProcessControlState(uint pid, long createTime)` 立即经 `NtSystemSnapshotReader` 线程 `WaitReason` 与 `GetProcessInformation(ProcessPowerThrottling)` 实测刷新 `_latestFrame.AllProcesses` 对应项的 `IsSuspended` / `IsEcoMode` / `BasePriority` / `AffinityMask`；`ProcessMetadataCache.InspectProcessDetail` 同样优先实测内核真实挂起态与 `IsEcoMode`。
  - **系统响应度零窗口探针（`SystemResponsivenessProbe`）与锁外治理通道**：
  - 独立普通优先级后台线程经 `PeekMessageW` + `GetMessageW` 建立纯线程消息队列（零 HWND、零 WinForms 依赖、零 USER 句柄泄漏），按需启停（默认未启用治理且无 L2 打开时 0 线程 0 句柄）；每秒经 `PostThreadMessageW` 投递 1 枚探针（最多 1 个在飞），以最近 30 个有效样本 P95 派发延迟计算 `R = 100 * exp(-max(0, P95ms - 5) / 50)`（预热 `< 3` 样本或休眠跳变 `> 10s` 返回 `null`）；
  - `SystemTelemetryEngine` 新增 `SetGovernanceActive(bool active)` 与锁外事件 `GovernanceSnapshotCaptured(GovernanceInputSnapshot)`（定义于 `TelemetryModels.cs` 保持 `CoreSpec.Telemetry` 单向依赖）；`TrimTier1WorkingBuffers()` 豁免 `_governanceActive`；UI 暂停但 `_governanceActive == true` 时仍按 `2000ms` 节拍投递治理帧保障临时态按时恢复；`MeasureSelfOverhead` 优先读取 `PROCESS_MEMORY_COUNTERS_EX2.PrivateWorkingSetSize`（不支持时回退单次自进程 `NtQuerySystemInformation(5)` `WorkingSetPrivateSize`）；
  - `ProcessMetadataCache.InspectProcessDetail` 在同一只读句柄上按需补读 `IoPriority`、`MemoryPriority`、`PriorityBoostDisabled` 与 `DefaultCpuSetIds` / `DefaultCpuSetLogicalIndices`。
- `TailSummary` 严格仅统计当前筛选命中中超出 `MaxRows` 的省略项（含 `FilteredMatchedCount`、网速、工作集、线程/句柄与连接数）；`TelemetrySnapshot.FrameSeq` 携带单调帧序号防 `telemetry.fast` 乱序覆盖；`TelemetrySnapshot.SuspendedLedgerCount` 由宿主按全机真实挂起账本独立传入，不受筛选影响。

## 4. 冻结的 `telemetry.gpu` 与 `telemetry.network` 精确 JSON 契约样例

以下 JSON 片段为前后端跨切片并行开发的唯一权威契约样例（与 `master-plan-v2.md` §3.3 严格一致）：

```json
{
  "gpu": {
    "sampledAtMs": 1765580000123,
    "available": true,
    "devices": [
      {
        "id": "pci:10de:2b85:1:0:0",
        "luid": "0x00000000_00012a40",
        "aliasLuids": ["0x00000000_00012a40"],
        "name": "NVIDIA GeForce RTX 5090 D",
        "vendorId": 4318,
        "deviceId": 11141,
        "pciLocation": "01:00.0",
        "isIntegrated": false,
        "utilizationPct": 42.5,
        "busiestEngine": "3D",
        "dedicatedUsedMb": 4120.0,
        "dedicatedTotalMb": 32607.0,
        "sharedUsedMb": 380.0,
        "sharedLimitMb": 65536.0,
        "engines": [
          { "type": "3D", "utilPct": 42.5 },
          { "type": "Copy", "utilPct": 8.1 },
          { "type": "Video Decode", "utilPct": 14.0 },
          { "type": "Compute", "utilPct": null }
        ],
        "sensors": {
          "source": "nvml",
          "pciBound": true,
          "tempC": 51.0,
          "hotspotTempC": 62.0,
          "powerW": 145.2,
          "powerLimitW": 575.0,
          "coreClockMhz": 2415,
          "memClockMhz": 14001,
          "fanPct": 35
        }
      }
    ],
    "processes": [
      {
        "pid": 18420,
        "createTime": "134000000000000001",
        "name": "blender.exe",
        "deviceId": "pci:10de:2b85:1:0:0",
        "primaryEngine": "3D",
        "utilPct": 38.4,
        "dedicatedMb": 2940.0,
        "sharedMb": 120.0
      }
    ]
  },
  "network": {
    "sampledAtMs": 1765580000123,
    "focus": {
      "pid": 18420,
      "createTime": "134000000000000001",
      "etwAvailable": true,
      "downBytesSec": 124800.0,
      "upBytesSec": 18432.0
    },
    "connections": []
  }
}
```

- **诚实空值与进程明细约定**：
  1. 任何缺失、无权限或首次双样本未就绪的利用率、速率与传感器字段一律传 `null`（前端显示 `—`），严禁以 `0` 冒充不可得；
  2. `gpu.processes[].createTime` 与 `network.focus.createTime` 一律为十进制 64 位无损字符串，前端严禁对其调用 `Number()`；
  3. `gpu.processes[]` 每行必须直接提供 `primaryEngine`、`utilPct`、`dedicatedMb`、`sharedMb`，让活跃 GPU 进程表在单行内完整回答“谁在用、忙在哪个引擎、占了多少专用/共享显存”。
