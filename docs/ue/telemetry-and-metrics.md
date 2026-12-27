# 遥测采集、指标口径与 60s 环形回放契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Native/`、`src/CoreSpec.Telemetry/`

## 2.2 · 已选实例的结束证据

实测发现：进程换了主人，列表已经更新，旧抽屉仍可保存规则。为使过滤、截断与真正退出有不同含义，实时整帧增加可选的 `selectionEnd: { key, reason }`，仅在确认失效时发送。键是原实例的十进制 `PID:创建时间`，不转浮点数。原因只有 `PROCESS_NOT_FOUND`（无此 PID）和 `PID_REUSED`（同 PID 有另一个可核验的正创建时间），不捎带新实例内容。

使用已选身份改变后开始的同一份完整非空进程扫描，按单调时钟比较；重发同一选择不重置观察起点。判定在筛选、前 N 名和页面投影之前进行。仅精确选中且原 PID 与正创建时间仍对应同一选择时适用。旧缓存、采集未完成、托盘空帧、身份不详、缺少创建时间、快帧、回放和单纯脱榜均不出具结束证据。不为检查器增加采样或打开新句柄。

### 2.2 · 内存明细与系统提交分别判断来源

来源：内存账本复验发现，未返回的内核池、已修改页被写为零，当期提交量还被当作历史峰值。主控台、快览、托盘、快帧和回放使用同一口径。

- [系统性能信息](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-performance_information)及其核验过的快速读数提供系统提交量、上限、峰值和内核分页/非分页池，页数按返回页大小换算。系统缓存只取实际取得的慢层样本。读不到时 `commitPeakGb`、`kernelPagedGb`、`kernelNonPagedGb`、`systemCacheGb` 各自为 `null`，不能用当期数值冒充峰值。
- [GlobalMemoryStatusEx](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/ns-sysinfoapi-memorystatusex) 可兜底物理总量和物理可用量，但其提交字段受当前进程限制，不能相减后当作系统提交量。没有可信系统提交信息时 `commitChargeGb`、`commitLimitGb`、`commitPct` 和 `pagefileLimitGb` 均为空。后者是提交上限超出物理总量的差额（下限 0），不是分页文件的实测大小。历史 `commitPct` 同样可空，缺口不能补零、连线、产生提交压力、尖峰或提前解除观测冷却。
- 已修改页未读到则 `modifiedGb` 为空；未单独读到的已修改页和压缩部分留在未细分的使用中区域。备用和空闲/零页任一缺测时 `hasDetailedStandbySplit=false`，`standbyGb`、`freeGb` 均为空，合并区直接采用 `physicalAvailableGb`。有效零值仍为数字 0。
- 物理两路来源均失效时，完整和快速快照保留 `physicalTotalGb=0` 作为不可用标记，不展示依赖物理总量的数值，历史 `physicalUsedPct` 为 `null`，不得以此判断系统空闲或触发内存操作。独立取得的压缩进程读数仍可用。
- 系统缓存与核验页大小仅在同一采样时段内复用。暂停、恢复和退出时隔离旧查询；同一时段内若较新的查询先完成，旧结果或旧错误都不能覆盖它。刷新失败时清空系统缓存读数，不因此否定同一时段仍能正常获取的快速提交、池计数和物理数据。慢刷新档位正常复用上次有效读数，不按固定超时制造缺口。

### 2.2 · 采集跟着时钟，不跟着窗口

来源：用户退回托盘重开后磁盘、网络变成孤点，要求优化开销而非减少采样。分别核对实际采集、历史入环、推送和呈现，不能拿 UI 刷新次数证明设备有新读数。整机和设备读写保留换算精度；主窗、托盘、快览、历史及硬件页的低速读数按二进制量级显示（KiB/s、B/s），正数不能被抹成 0。进程 I/O 沿用自身计数定义。

- 整机读写、物理上下行及环回在主界面、快览和仅驻托盘使用一致的源采集策略。磁盘速率遵循 PDH 计数器约 1 秒的有效周期；网卡保留快档，不能因关窗、换页或释放 WebView 降到两秒。用单调截止时间和单飞采集控制开销。慢任务不得阻塞另一源、叠加任务、无限复用过期结果或超过截止后再白等一轮。
- 磁盘读写（MiB/s）、网卡上下行和环回（Mbps）及各自的合计，从单盘/单接口到历史和快照均保留原换算精度，仅在显示时按所选单位格式化。500 B/s 仍是 0.004 Mbps，4 KiB/s 仍是 0.00390625 MiB/s，不能提前舍入为零；真实零和缺测仍分别为数字 0 和 `null`。
- 独立维护约 1 秒一笔的 60 笔历史；0.1–5 秒刷新、非整除间隔、切档、快照请求和显隐唤醒不得推迟历史时钟。保留两笔之间实收的整机速率用于补图（有界、时间戳与读数同源，前端可兼容只有秒级摘要的输入），不能用前值冒充新测量。正常速度下不漏周期，系统睡眠、暂停和真实采集失败不伪造补帧。视图回放不改后台真实时钟。
- 只裁剪不需要的渲染、序列化和明细查询。进程归属、敏感跟踪、连接表、硬件页专用传感器等有独立用途、开关和权限，不因整机曲线而偷偷启动。验收须在实际循环中测量入环间距、源更新时间、回看及重开后的真实覆盖和驻留代价，不以反复强制 SampleOnce 充数。
- 快帧和完整帧的 `disk.rateTimestampMs`、`network.rateTimestampMs` 分别标记该源最近一次实际读数的 UTC 毫秒时标（不是连接表的 `sampledAtMs`）。秒级历史对应 `diskTimestampMs`、`netTimestampMs`。同一批反复出现只绘一次；确有采集但读数无效则带本次时标及空读数；尚无记录或停更超过 1500ms 时，时标和该源速率均为空。恢复第一笔历史用 `breakBefore: true` 断开停前曲线。
- **快照和记录有各自的时间**：实际采样复验中，独立入环的秒记录可比最近的完整进程帧新。实时总览的磁盘、网络示波图以已收到的最新刻度与帧时刻中较晚者为右端，保留整个窗口的额外源读数；相应卡片数字同步使用较新记录，不能把前一批的延迟、IOPS 当作新一批的测量。不能改写进程帧时间或用显示时刻代替实际源时标。冻结以冻结快照为界，回放只用选中刻度及此前的记录，不借用之后的额外样本。
- 托盘磁盘观测的连续回落按不同实测批次判定，重复引用同一批不可提前解除冷却或再次触发。额外盘样本按实收顺序参与连续性判断，不独立触发观测；暂停和失采打断连续回落。物理网速秒级基线也不重复计入同一批。旧记录没有源时标时仍按原先的秒级读数判定。
- 暂停时将上次入环后已实际发布的整机速率保留到恢复第一笔历史的 `priorRateSamples`（同下方额外点格式，最多 8 笔，无则省略）。先绘制这些停前点，再从 `breakBefore` 另起恢复段。不改旧历史，也不补造暂停刻度。多次快速暂停恢复之间尚无秒历史时，停前点中对应段首也标记 `breakBefore: true`，对两个源均生效。校时造成冲突时只保留早于恢复段的点。
- 相邻历史之间另有实际采集时，后一个刻度的 `rateSamples` 仅保存秒摘要所用批次之前的额外点，按实际 `timestampMs` 排序，最多 8 笔，无额外点则省略。字段 `diskReadMbSec/diskWriteMbSec/netDownMbps/netUpMbps/netLoopbackMbps` 同秒历史；`diskSampled: false` 或 `netSampled: false` 表示本点不是该源采集，不绘点也不断线；采过的源（标识省略或为真）中空值仅中断相应方向。同一毫秒内，秒摘要已经采用的源不重记；摘要截取之后才到达的另一源留给下一刻度。时钟回退不倒填。回放不读取所选刻度之后的嵌套样本。

### 2.1.1 · 整机磁盘与网络各自判断可用性

- 计数器报告盘符存在但本次值无效或计算失败时保留该行，不能只加总其余盘冒充完整读写。明确报告实例不存在则不保留。缺测也打断托盘 CPU 或磁盘的连续回落计数；不因空值重新允许抓取，必须看到连续三份实际低读数或等到原冷却结束。

来源：首轮及恢复验证中，已有网卡列表但没有相邻计数时，界面曾显示 0 B/s。磁盘在已有有效基线时的 0 MiB/s 则可能完全真实。不能用屏幕上的零或启动时长猜测可用性。

- **兼容约定**：沿用现有字段名和单位。当前快照、快帧、历史摘要、回放中实测值仍为数字，缺测为 `null`，旧快照中的数值照常可用。磁盘与网卡速率、单进程读写、进程网络、连接、容量和温度是独立数据源。读数缺失不额外请求扫描，不给定时器提频，不阻塞窗口。
- **磁盘**：遵循 [PDH 数据状态](https://learn.microsoft.com/en-us/windows/win32/perfctrs/checking-pdh-interface-return-values)。查询失败或无盘符样本时不复用旧一轮数据。按盘符区分读写、IOPS、延迟、队列及活动时间的有效值；读写各自求合计，不拿部分读数充当完整合计。最大延迟取可读盘符的最大值，没有有效项为空。
- **网络**：物理网卡和环回分别按[接口累计字节](https://learn.microsoft.com/en-us/windows/win32/api/netioapi/ns-netioapi-mib_if_row2)相邻差分。整表初次采集、断采或读表失败时没有可比较的区间；某组有新接口、计数回退时不把部分速率当作全量。连续成功读表后，某组没有符合条件的在线接口，显示该组合计 0（如飞行模式或只有虚拟网卡），而不是永久等待。有效网卡的零流量参与基线，缺测和没有在线物理接口时不填入物理网速基线。已采集的接口仍可单独查看，物理速率缺失不等于断网。环回接口报告的是系统接口累计量的差分，不是所有本机通信的字节总量。实测同机 IPv4 TCP 与 UDP 收发完成时，软件环回接口计数仍可保持 0；在汇总和提示中注明口径。已测零保留 0，未测显示「—」。不以进程级 ETW 事件、包数或物理接口推算替代。
- **回顾**：时间轴 `diskReadMbSec/diskWriteMbSec/diskTotalMbSec`、`netDownMbps/netUpMbps/netPhysicalMbps/netLoopbackMbps` 可空。缺任一方向则对应合计为空。独立读数、历史点的时间与其他维度仍保留；不得跨缺口连线、计峰值或伪造变化量。

### 2.1.1 · 进程速率须有同一实例的测量区间

来源：核鉴实际快览中，刚打开和恢复采样时整机已有 CPU 读数，首轮进程却因没有差值而被列为零负载，按内存同分排出错误的 CPU 前五。**整机时间、进程速率、内存快照和逐进程网络分别判断有效性。**

- 以 PID 和创建时间识别实例。新实例、首轮、清除进程基线后、暂停恢复时需要重新建立基线的首轮，若没有该实例的前一份有效累计计数，则该行标记 `ratesPending: true`。进程 CPU、等效核、效用估算、I/O 读写速率尚无数值。普通有效行省略此字段（旧数据未提供时兼容为有效），不把真实的零负载当成缺测。内存、提交、句柄、线程、独立网络数据与实例操作按各自条件继续。
- 此标记随历史留存、回放行和列表投影传递；未测到的速率不参与 CPU/I/O 领导进程、异常归因、速率历史填点。速率列升序和降序都把待测行放在可比较行之后，覆盖显式固定或悬停保护时仍保留原行。尾部和同名组中有待测项，不把部分值冒充完整速率合计。不得靠持续扫描或同步等待第二次采样来隐藏首帧。
- 验收应覆盖单个新 PID、同号复用、冷开、恢复、已测的真零、混合已测/待测及历史只读回看。观察实际下一帧就绪的依据是同实例基线已建立，而非至少一个值大于零。
- 全部待测的历史候选切片不阻挡同一周期内首份实测切片；只更新待提交内容，绝不回填已提交的历史。强制提交单点后不额外补零。恢复后的验收必须取恢复以后新启动的扫描，不能凭恢复前留存的最后一帧通过。
- **尽快给出首份真排行**：仅在前台全冷时，沿现有采样回路安排一次约 300 ms 的异步补测，原本更快的刷新不加速。切回托盘、暂停、代际更换或已有更新的扫描时不追加旧任务。单个新进程不会触发额外全量扫描。首轮的内存与连接可以留作历史资料，CPU/读写速率及尚无比较点的差值留空。自身开销缺乏可比较的 CPU 计数时标注 `cpuPending`，内存不受影响。

### 2.1 · 硬件读数的采集边界

- **回放读历史，不唤醒硬件**。只在实时硬件页激活连续 GPU 采集。切入回放、最小化或收起后立即撤销实时采集需求，保留已记录的历史样本。拖动、切页和改筛选不为旧时刻重读温度、显卡或连接表。回到实时硬件页再预取。暂停后的单帧预取不因改筛选反复启动；历史缺读数显示未知，超时不伪造一次成功采样。
- **只隔离 NVIDIA 传感器**。本机用独立线程完成 `nvmlShutdown` 与库释放后，仍能观察到驱动库映射和约 20 MiB 额外私有提交；不能以强清工作集代替释放。正式单文件在确认为普通权限且有 NVIDIA 适配器时，按需用同一程序的只读辅助进程采集 NVML；其余 DXGI、PDH、PCI 匹配仍在宿主。进入和退出硬件页时最多一轮持有采集权。不同适配器、同名进程或复用 PID 不能互相借用读数或身份。
- **计量与兼容**。辅助进程以 PID 与创建时间识别，CPU 与私有工作集合入宿主开销，不计作 WebView。退出时只等本轮拥有的对象。非单文件、管理员或权限无法确认、启动条件不满足时沿用原进程内只读路径；后者退场可能保留驱动库开销。传感器响应超时或异常时保留 DXGI/PDH，不在该轮反复拉起或重试同一驱动。

## 1. 性能与采样分层契约（`0.1s–5.0s` 三层解耦与恒定 1Hz 历史环）
- 严禁 WMI 与 `Process.GetProcesses()` 全量托管遍历；所有热路径（`SampleIntervalMs ∈ [100, 5000]` 连续刷新间隔，历史独立按秒推进）在单一后台自适应循环复用预分配非托管缓冲完成，使用单调时钟 `Stopwatch.GetTimestamp()` 计算采样间隔防 NTP 校时跳变。
- **三层快慢解耦调度（Layer 1 / Layer 2 / Layer 3）**：
  - **Layer 1（前台极速层，支持真 `100ms` / 10Hz，`<0.35ms`）**：`NtQuerySystemInformation(8)`（每核时间片）+ `K32GetPerformanceInfo`/`GlobalMemoryStatusEx`（内存）+ `EtwNetworkTraceCollector.HarvestPidDeltaBytes()` 推入 1000ms 滚动字节环形窗，生成单调递增 `long FrameSeq` 并向激活态 L2 推送轻量 `telemetry.fast`（`{ frameSeq, timestampMs, timeLabel, healthLevel, healthReason, cpu, memory, disk, network(connections=[]), pidNetRates? }`，在 `_replayOffsetSec > 0 || IsPaused` 时禁发；`pidNetRates` 仅在 `SampleIntervalMs < 250` 且 ETW active 时下发有流量 PID 的 `[downBps, upBps, loopBps]`）。
    - **300ms 4 槽环形物理计数滑窗（CPU 去量子化）**：为消除 `0.1s` 高频下 Windows 15.625ms 系统时钟量化锯齿，`SystemTelemetryEngine` 维护 4 槽 `SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[]` + `Stopwatch` 环形快照（`< 4KB`）。**仅当 `isTier1 && _sampleIntervalMs < 300` 时启用**，在窗口内寻找满足 **`260ms <= ageMs <= 600ms`** 且最接近 `300ms` 的历史原始快照计算物理时间差分（未凑齐窗口时回退相邻两帧差分）；在 `SetPaused(false)`、`SetSampleIntervalMs(...)`、`SetTier1Active(true)` 时**强制清空**该滑窗，防止暂停恢复或切频瞬间混入陈旧历史均值；Tier-0 后台完全旁路。
  - **Layer 2（全量进程批采，串行背压）**：`T_proc = Clamp(Max(T_ui, Min(T_ui < 500 ? 650 : 950, Max(200, Ceil(ewmaScanMs * 5.0)))), 200, 5000)`（低频视图另经 `ComputeEffectiveLayer2IntervalMs` 降至 `>= 2000ms`）；按需执行 `NtQuerySystemInformation(5)` 全进程单次批采（进程名按 `(Pid, CreateTime)` 缓存复用，Tier-0 宽限后释放原生缓冲）、读取 1000ms 平滑 `PidNetRate` 快照（绝不二次收割 ETW）并调用 `SuspendedLedgerStore.ReconcileAlive(allEntries)` 完成 O(K) 账本存活对账；`ProcessEntry` 移除零消费的 `MemHist` / `NetHist`，新增标量 `SparkPeak`，仅在 `IncludeCpuHist == true` 或选中抽屉目标行时懒拷贝 `CpuHist`；主控台活跃推帧同步执行按视图/可见列/时间轴版本号（`timelineUnchanged`）瘦身。
  - **Layer 3（外围异步节流）**：快 PDH 采集 `>= 500ms`、网卡 `GetIfTable2` 不因页面或驻留减速（配置 ≤250ms 时约 250ms、251–1000ms 时约 500ms、>1000ms 时约 1000ms），磁盘 PDH 约 `1000ms`、托盘微图标按自身约 1 秒的截止时间节流、TCP/UDP 连接表（`network` 页或存在单进程 `networkFocus` 时 `>= 1000ms` / 其余页无焦点时停采或保持空表，且仅在 `TriggerConnectionsRefreshIfDue` 实际执行时唯一调用 `EtwNetworkTraceCollector.HarvestConnRates(connDtSec)`）、SCM 服务枚举 `10s`；硬件采集（`DriveInfo` 固定盘符容量 `>= 30s`、物理磁盘 IOCTL `>= 5000ms`、CPU 温度桥接 `>= 1000ms` 与独立异步 `GpuTelemetrySampler` `1Hz` 单循环）**严格门控 `_hardwareViewActive == true`**；`SetTier1Active` / `SetFlyoutVisible` 仅置位并经 `SemaphoreSlim` 异步唤醒（UI 线程 `< 1ms` 返回）；GPU `\GPU Engine(*)` 等 PDH 采集彻底移出 Layer-1 主循环，并删除 `PdhTelemetryCollector` 中“有 NVML 即跳过 PDH”的 `devices.Count == 0` 核显消失分支。
- **64 位零容差字符串序列化（零浮点降级）**：`TelemetryModels.cs` 中全部 `CreateTime`（含 `GpuProcessEntry.CreateTime`、`ProcessEntry.CreateTime`、`HistoryTopProcess.CreateTime`、`ProcessDetailInfo.CreateTime`）与 `AffinityMask` / `SystemAffinityMask` 均标注 `Int64StringJsonConverter` / `UInt64StringJsonConverter`。移除 `Json64BitConverters` 中的 `GetDouble()` 浮点降级逻辑，严格整型解析拒浮点与溢出；`createTime` 跨 WebView2 JSON 全链路输出精确十进制 64 位无损字符串；`UInt64StringJsonConverter.Read` 同时兼容规范化 `0x` 十六进制字符串与十进制无损字符串（保护旧配置与既有单测）。
- **恒定 1Hz 单调时钟历史环与向后兼容**：公开 `SampleOnce(bool forceProcessScan = false)` 保持同步，未启动自动循环时按次入环；启动后手动请求与自动循环共享同一截止时间，不能挤占或重置下一秒。每跨过 `1000ms` 单调时钟边界才写入 1 帧聚合 `HistoryFrame`（携带 Sticky-Max `HistoryTickSummary.SpikeType ∈ {"CPU","COMMIT","DISK","NET",""}`，优先级 `CPU/COMMIT > DISK > NET`）并同步推进物理网速 10s 均线窗口；`T_ui > 1000ms`（如 5s）且处于 Tier-1 时，中间 1Hz 历史帧复用最近一次 Layer 2 `lastHistoryTopProcesses`（刷新 1s 平滑 ETW 网速）杜绝回放空表。
- **Tier-0（托盘最小化常驻，L1/L2 均不可见）**：维持与前台等时的整机磁盘与网络采集以及独立的 60s 历史，省去未显示的绘图与推送；**不做持续的界面进程遍历（已启用的治理按自己的周期工作；另有下述可关闭的异常后短观测）。在 CPU `>= 85%` / Commit `>= 88%` / Disk `>= 400 MiB/s` / Net 物理总速率 `>= 50 Mbps` 或超近 10s 均线 `3×` 且 `>= 16 Mbps` 尖峰且满足 15s 冷却窗口时记录系统级尖峰事件，暂停连接表轮询、暂停 SCM 服务枚举，且 `netTraceMode == "tier1_only"` 下 20s 宽限后停止 ETW 会话**。门禁：单次采样 P95 `< 5 ms`，常驻 CPU `< 0.10%`（`--self-bench=35` 硬门禁）。
- **Tier-1（L1 悬浮窗或 L2 主控台可见）**：即时开启全进程单次批采、异步连接表与服务枚举；提权态自动激活独立 ETW 实时网速会话（`CoreSpec_NetTrace_v1`）；仅切换至「硬件性能」页时启用 GPU 采集（NVML 优先，缺失才回退 PDH）。
- **64 位严格解析与拓扑透传**：见上文 64 位零容差字符串序列化约束；`CoreTopologyInfo` 透传 `CpuSetId`、`Group`、`LogicalProcessorIndex`、`CoreIndex`、`LogicalIndex`、`Cluster`、`Label`，直接随既有 `ui.ready` `topology` 与遥测快照送达前端，**严禁新增 `system.getCpuTopology` IPC**。
- **GPU 优先级保护判定（`ProcessClassifier.IsGpuPriorityProtected`）**：`ProcessClassifier` 新增 `IsGpuPriorityProtected(uint pid, string? name)`，覆盖全部 `IsStaticL3` 名单及 `audiodg.exe`（保持既有 `GetRiskLevel` 语义不变），供控制层与治理存储统一复用。
- **显卡进程行的来源**：`GpuProcessEntry` 从同一进程样本携带名称、启动时间、`riskLevel`、`isCritical` 和 `isSelfOrOwned`，不能把行是否出现在当前分页当作判断条件。缺系统进程行时保留设备读数，启动时间为 0，控制入口显示待核验。标签仅为入口提示；真正打开后仍按[实例控制契约](process-control-and-governance.md)核对。
- **异步有界元数据队列**：按 `(uint pid, long createTime)` 区分进程实例，容量 2048、后台并发 2。同一实例排队或解析期间不重复投递。采用 `Wait` 满队策略，但采样线程只调用非阻塞的 `TryWrite`：满队立即撤销在途标记，后续扫描可重新投递（[.NET 6 的 DropWrite 满队也报告成功](https://github.com/dotnet/runtime/blob/v6.0.0/src/libraries/System.Threading.Channels/src/System/Threading/Channels/BoundedChannel.cs#L378-L391)）。解析成功先发布缓存再撤销标记；未得到结果或发生异常时，同一实例冷却 30 秒后才可按需重试，不增设轮询。无法打开进程仍按实例缓存空信息；后台尽可能读取 `IsProcessCritical`、`AffinityMask`（权限不足时亲和性保留 `0`）；命令行与模块信息仅在展开检查器时按需查询。

## 2. 精确内核结构与指标公式

### 2.1 CPU 异构核与双口径

**多处理器组与缺测（2.1）**：面向 Windows 10/11 x64，包括核心数较多的工作站、受限亲和性与配额。Windows 按[处理器组](https://learn.microsoft.com/en-us/windows/win32/procthread/processor-groups)调度；不可把调用线程所在的一个组当作整机。48 + 48 的例子中，第二组第一核的逻辑标识是 64，采样数组位置却是 48。

- 启动时只读核对[活动组数](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getactiveprocessorgroupcount)和[每组处理器数](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getactiveprocessorcount)，不要仅用受调用进程限制的 `Environment.ProcessorCount`。按组号和组内位排序，保持原有逻辑标识；缓存稠密分段和已核对的总容量。CPU Sets 缺失、损坏或与组信息不一致时保留可确认的只读展示，不编造可写 ID、P/E 或物理核关系。
- 单组沿用 class 8；仅对确认的多组，按组用只读 `NtQuerySystemInformationEx` 固定 class 8、2 字节组号和精确的本组输出范围，依次填入已有缓冲区。核对组号连续、组内 1–64、位号无洞无重复、长度与拓扑和缓冲区一致。参考 [System Informer](https://github.com/winsiderss/systeminformer/blob/master/SystemInformer/procprv.c#L1694-L1734) 与 [gopsutil](https://github.com/shirou/gopsutil/blob/master/cpu/cpu_windows.go#L283-L378)；Ex 不作为微软稳定公开契约。无需提权、驱动、线程或进程亲和性切换。任何组读失败、短读或入口不可用，不用别组补，整次 CPU 时间缺测，新的完整读数重新建立基线；差分按全部核心时间加权，非各组百分比平均。
- 当 `cpu.timeAvailable === false`，本帧的 CPU 时间、等效核数、时间分项和核心负载不可用，`cores` 为空，不把兼容字段的占位值报作 0%，不参与压力判断、CPU 异常后采样或治理。独立的内存、磁盘、网络等继续更新。此时历史的 `cpuTimePct`、`equivCores` 为 null。效用率 `utilityPct` / `cpuUtilityPct` 与 CPU 时间分开，缺读时为 null，不互相顶替。旧数据没有可用性标记时沿用原口径。
- 功耗信息缓冲区须初始化，检查处理器编号与覆盖范围。名义频率和组间映射未证实时不以固定 3 GHz 回填；没有 PDH 实读不乘默认 100%。`baseClockGhz` 非正表示未读到标称值；`freqGhz` 与 `currentFreqGhz` 无可靠数据时为 null，逐核映射不明不猜测。频率仅为估算。多组与读失败通过模拟响应验证，单组在真实系统复测，二者分别认定。
- CPU 时间、效用和时钟是三种读数：时间或效用实读为零时保留 0%，性能比例非正时不能由此推断硬件时钟为 0 GHz，频率估算留空。同步快照中若所有处理器累计时间均未推进，也不把零长采样区间报作空闲。
- 单进程效用率为估算：仅在系统效用率可用且系统时间占比大于 1% 时才按二者之比（限制在 0.5–2）修正进程时间占比，上限 100%。其余情况实时和历史均为空，排序时两种方向均排在有读数的进程之后。它不改变进程自身的时间占比。整机缺测只中断依赖该输入的治理条件，不得假装进程扫描失败。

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
- **存活索引**：完整扫描在同一把进程扫描锁内复用并重建 `(Pid, CreateTime)` 集合，仅同步剪枝使用。扫描不完整时不据此清理；异步消费者继续持有各自的快照，不共享可变索引。关闭前台且无治理需求后随 Tier-1 缓冲一起回收。
- 单次调用 `NtQuerySystemInformation(SystemProcessInformation = 5)`，遇 `STATUS_INFO_LENGTH_MISMATCH (0xC0000004)` 按 1.5× 扩容并循环重试（带上限防死循环）；`ReadAllProcesses(output, out bool isComplete)` 显式返回快照完整性（遇 API 失败、截断或越界提前退出置 `isComplete = false`），供治理引擎安全过滤不完整帧。
- 精确 x64 偏移与单位（每项解析前必做 `offset + 0x100 + NumberOfThreads * 0x50 <= returnedLength` 边界检查）：
  - `0x00` `NextEntryOffset` (`uint`), `0x04` `NumberOfThreads` (`uint`)
  - `0x08` `WorkingSetPrivateSize` (`long`, **字节**，私有物理常驻)
  - `0x20` `CreateTime` (`long`, 100ns FILETIME), `0x28` `UserTime` (`long`), `0x30` `KernelTime` (`long`)
  - `0x38` `ImageName` (`UNICODE_STRING`: `Length @ 0x38`, `Buffer @ 0x40`)
  - `0x48` `BasePriority` (`int`), `0x50` `UniqueProcessId` (`IntPtr`), `0x58` `InheritedFromUniqueProcessId` (`IntPtr`)
  - `0x60` `HandleCount` (`uint`), **`0x64` `SessionId` (`uint`，2.8.0 零句柄直接读取当前进程记录 `*(uint*)(entry + 0x64)`，区分 Session 0 系统服务与用户交互会话，严禁误读 `entry + 0x40..0x47` 的 `ImageName.Buffer` 指针)**, `0x90` `WorkingSetSize` (`ulong`, **字节**)
  - `0xB8` `PagefileUsage` (`ulong`, **字节**), `0xC8` `PrivatePageCount` (`ulong`, **字节**，绝不乘 4096！)
  - `0xE8` `ReadTransferCount` (`long`, 字节), `0xF0` `WriteTransferCount` (`long`, 字节)
  - `0x100` 起为 `NumberOfThreads` 个 `SYSTEM_THREAD_INFORMATION`（每项 `0x50 = 80` 字节）：仅当 **`NumberOfThreads > 0`**、全部线程均处于 `ThreadState(@+0x44) == 5`（Waiting）、`WaitReason(@+0x48) ∈ {5, 12}` 的线程数大于 0，且无任何非内核同步等待线程（其余等待线程仅允许因同步 I/O 阻塞在内核不可打断 `WaitReason == 0 (Executive)` 且挂起线程占比 `>= 50%`）时判定为真实 `Suspended`（零线程系统进程如 `Idle/Registry/Memory Compression` 与正常进程永不误判挂起，同时兼容带同步管道/文件 I/O 的 `.NET`/`node`/`python` 进程被 `NtSuspendProcess` 冻结时的真实状态）。
- `RawProcessRecord` 与 `ProcessEntry` 透传 `SessionId`（默认 `0` 向后兼容），`TelemetrySnapshot` / `ui.ready` 透传核鉴自身 `SelfSessionId`；必须包含启动/单测自校验：对照当前进程 `Environment.ProcessId`、`PrivateMemorySize64`、线程数以及 `Kernel32Api.ProcessIdToSessionId` 返回的 `SessionId` 断言零偏移错位。

### 2.3 内存六分区、磁盘、网络与诚实边界
- **内存**：`K32GetPerformanceInfo` 返回内存字段单位为**页**（必乘 `PageSize`）；结合 `GlobalMemoryStatusEx`、PDH Standby/Free（失败时合并为「系统可用与缓存」）及 `Memory Compression` 进程 `WorkingSetPrivateSize` 展示物理内存各区，并区分系统提交率与进程提交倍率。没有完整进程扫描时高提交计数为 null，没有压缩进程读数时压缩值为 null（计入未细分的使用中区域）。可用的实测零保留为 0。快速帧使用最近完整的一组进程内存读数，托盘记录不为此唤起扫描。
- **高虚拟提交**：提交量至少 500 MiB，且私有工作集为 0 或提交达到私有工作集的 3 倍。分母大于 0 时保留按原始读数计算的真实倍率，不将小于 1 MiB 的工作集当作 1 MiB、不截到 99.9；分母为零时仍可标记高提交，但倍率为 null，不参加最高倍率比较，双向排序均放在有效读数之后。两数均为零不高亮，提交为零、工作集为正时显示 0 倍。历史同口径。
- **磁盘**：`PdhAddEnglishCounterW` 批量采 `\LogicalDisk(*)` 与 `\PhysicalDisk(*)` 的 `Disk Read Bytes/sec`、`Disk Write Bytes/sec`、`Disk Reads/sec`、`Disk Writes/sec`、`Avg. Disk sec/Transfer`、`Avg. Disk Queue Length`、`% Disk Time`，读写趋势与总量不依赖容量查询；`\PhysicalDisk(*)` 仅解析 `<数字> <盘符...>` 实例（跳过 `_Total`、无盘符纯数字盘与挂载点），**直接输出真实物理盘指标（不从分区求和/平均）**，由 `DiskRateProjection` 以单一不可变采样批对象缓存并随 `DiskTelemetry.PhysicalDisks` 下发（总览精简帧 `OverviewDevices` 同步清空）；进程级读写字节诚实标注为进程总文件/IO 速率（不猜盘符）。
  - **跨盘动态卷边界**：`TryParseVolumeDiskExtents` 遇 `extentCount > 1`（跨多物理盘动态卷/Storage Spaces）时不强绑单块物理盘；`StorageDeviceProperty(0)` 型号缓存独立于温度权限/支持状态，并在离开硬件页时经 `DiskDetails.Empty.Apply` 一并剥离物理盘 `Model / TotalGb / FreeGb / Temp*`（`CapacityOnly` 时按 `PhysicalDiskIndex` 安全聚合容量与盘温）。
  - 卷标、可用空间与总量只在硬件页按需读取，复用该页的后台刷新与暂停首屏预览，不在采样主循环、托盘、快览和其他页面另起定时任务。固定磁盘枚举至少间隔 30 秒，空集和读取失败也节流，不能让慢卷拖住界面、退出或其他指标的采样。离开硬件页后不补发旧结果。
  - 按盘符将当前批次的容量和温度合并到实时磁盘行。没有温度也能看到容量，无法读取容量时显示“—”，不能用旧盘符的容量推算使用率。暂停首屏只补硬件信息，不伪造读写或重写已记录的历史。
  - 整批没有计数器行时，硬件页仍可显示现有固定盘容量与盘温，速率留空；若已有部分计数器行，不把旧容量表中的失踪盘补回当前列表。常态快帧复用同批不可变计数器投影，不在此处查询卷。
  - 只有进程总览的精简实时包（含快帧）以 `detailsOmitted:true` 标明未发送逐盘和网卡明细；数组依然存在但为空，其他页不得当成所有磁盘和网卡都已消失。切页后整帧可补明细，不回拨更新的汇总数。旧包及新包中未标记的空数组仍表示确实没有记录。
- **网络与纯 P/Invoke ETW 单进程实时网速**：
  - **连接快照与退场**：连接列表、按 PID 索引、端口汇总与各域计数以同一只读快照发布。进程批采和网络页各自只读取一个版本；筛选和焦点切换不修改源表。后台任务入队前取得刷新代次；退场释放连接缓冲或销毁采集器时同时撤销旧代次、清空快照，旧任务不能重建缓冲或回填明细。适配器缓存、Tier-0 帧与历史记录不持有连接明细，公开的 `CollectAdapters`、实时 Tier-1 原始帧仍可读取；向界面提供的明细沿用网络页和焦点进程的范围限制。
  - **网络速率统一使用十进制**：接口 `*Mbps` 来自 `ΔOctets × 8 / (Δ秒 × 1,000,000)`，ETW `*BytesSec` 为字节/秒。显示按 1 KB/s = 1,000 B/s、1 MB/s = 1,000,000 B/s = 8 Mbps、1 Gbps = 1,000 Mbps 进位，适用于实时、回放、进程和连接。累计网卡量沿用 `TotalDownMb/TotalUpMb` 旧字段名和二进制值，明确显示 MiB（2²⁰ B），链路速度和原始 NET 事件记录仍以 Mbps 记载。磁盘 I/O 采集、内存和文件大小不跟随网速单位切换。
  - **容量与磁盘 I/O 使用二进制**：进程、系统内存与界面自耗、显存及盘符容量按 2²⁰ / 2³⁰ 字节标记 MiB / GiB，进程 I/O、磁盘吞吐及其尖峰、对照和规则阈值同理标 MiB/s。事件回看与快览、总览沿用相同口径。紧凑图表的 G/M 缩写也按二进制，完整名称见说明或悬停提示。只修正标签，保留现有字段名、配置、数值及阈值（如原磁盘 400 线仍为 400 MiB/s）；不改变十进制网络速率。
  - **统一舍入与对账规范**：跨 C# 遥测/宿主与前端视图统一采用远离零四舍五入（`MidpointRounding.AwayFromZero`，与 JS `.toFixed()` / `Math.round()` 正数语义一致）。CPU 总占用与分项（`userPct / kernelPurePct / dpcPct / isrPct`）经最大余数法对账至 `0.1%`，保证四项之和严格等于 `timePct`（逐核同口径）；物理内存 `PhysicalUsedGb = PhysicalTotalGb - PhysicalAvailableGb` 在两位小数层面对账；进程 `NetTotalBytesSec = round1(NetDownBytesSec) + round1(NetUpBytesSec)`。等效核数在总览、检查器、快览统一显示 2 位小数（`0.00`）；**紧凑进程表行**为适配窄列密度保留 `equivCores` 1 位小数（`0.0核`，与 `process-rates.cjs` 一致）。磁盘吞吐在总览、示波图、60s 回溯、回顾对照、进程表与快览统一保留 `MiB/s`（低于 1 MiB/s 降级为 `KiB/s` / `B/s` / `<1 B/s`，不自动升为 `GiB/s`）；内存用量与提交倍率在快览与主窗统一采用 `fmtMb`（`<100 MiB` 1 位、`>=100 MiB` 0 位、`>=1023.95 MiB` 升 `GiB` 2 位）与 `fmtCommitRatio`（2 位、`>=1000×` 0 位）。仅托盘 127 字符提示沿用紧凑整数形式（磁盘 `compact: true`、CPU/内存 `%` 整数）；进程 ETW `1000 ms` 滑动窗源于内核 `FlushTimer = 1 s` 刷出周期，与网卡 `GetIfTable2`（250–500 ms）独立，不伪造瞬时插值。
  - `GetIfTable2`（必 `FreeMibTable`）按网卡类型区分物理网卡、虚拟适配器与 `SoftwareLoopback` 实时上下行 Mbps 及累计 MiB；`AdapterStaticMeta` 缓存 `InterfaceAndOperStatusFlags & 0x02`（`FilterInterface`）直接跳过 NDIS 过滤层，`ShouldCountAsPhysicalAdapter` 严格仅将 `!isLoopback && isUp && !isVirtual && !isIgnoredFilter` 计入 `PhysicalDownMbps` / `PhysicalUpMbps`，杜绝 Hyper-V `vEthernet` / VMware / VPN-TUN 虚拟网卡流量重复叠加；`Adapters` 按 `物理 > 虚拟 > 环回` 及总速率降序排列；`GetExtendedTcpTable` / `GetExtendedUdpTable` 双查 `AF_INET (2)` 与 `AF_INET6 (23)`，端口经 `ntohs` 转换，`::ffff:x.x.x.x` 先解包为 IPv4 再分类为 `LOOPBACK / LAN / WAN`。
  - **ETW 会话归属与孤儿自愈**：生产宿主采用按当前用户 SID 隔离的会话名 `CoreSpec_NetTrace_v1_<UserSid>`（进程启动治理通道采用 `CoreSpec_GovProcStart_v1_<UserSid>`），并按 `(基础命名空间 Guid, 会话名)` 确定性派生各会话专属 `Wnode.Guid` 归属签名（网速基础命名空间 `{6E4B9D2A-7F1C-4E83-A5B2-3C9F1D8E4A71}`，进程启动基础命名空间 `{9B2D5F71-4C3A-4E6D-8F19-2A7E6C4D1B85}`；默认会话名直接使用基础 Guid，带 SID/自定义会话名经 SHA-256 派生唯一 Guid，避免多用户或多会话并存时因共享同一 `Wnode.Guid` 触发内核 `183` 冲突）。日常停止仍只允许通过本实例创建后持有的非零 `_sessionHandle`；仅当持有单实例主权、确认无其他同用户活体核鉴进程、且 `StartTraceW` 返回 `ERROR_ALREADY_EXISTS (183)` 时，才允许按 `propsStructSize + 4096` 缓冲调用 `ControlTraceW(0, name, props, EVENT_TRACE_CONTROL_QUERY)`（遇 `ERROR_MORE_DATA (234)` 在 `<= 64 KiB` 内单次扩容，越界偏移一律 Fail-Closed），严格核验为实时无文件会话且命中自身派生/基础 `Wnode.Guid`（或旧版无 Guid 的内核保真参数：`BufferSize == 64`、`FlushTimer == 1`、`EnableFlags == 0`、`ClientContext == 1`、`MinimumBuffers >= 4`、`MaximumBuffers >= 32` 且无任何文件/缓冲/私有/系统模式位，允许内核自动置入 `EVENT_TRACE_USE_PAGED_MEMORY`）后，执行**单次**定向 `ControlTraceW(0, name, props, EVENT_TRACE_CONTROL_STOP)` 回收孤儿并重试创建一次；同步在全机无其他存活核鉴进程时对升级遗留旧名 `CoreSpec_NetTrace_v1` 做最多一次同等只读 `QUERY` 与定向清理。非己方归属、存在活体冲突或二次重试仍报 `183` 时严禁继续强停，落回单调时钟有界退避（5 秒、15 秒、此后每 60 秒；权限不足或非冲突错误不重试，状态为 `error`，网卡总速率仍独立采集）。
  - **提权态 ETW 实时网速引擎（单收割 + 焦点 PID 连接隔离 + 精确 1000ms 重叠滑动窗）**：建立独立实时会话 `CoreSpec_NetTrace_v1_<UserSid>`（保留旧名常量 `CoreSpec_NetTrace_v1` 兼容清理），订阅 `Microsoft-Windows-Kernel-Network`（`{7dd42a49-5329-4832-8dfd-43d979153a88}`，`MatchAnyKeyword = 0x10 | 0x20`，`Level = 4`，`FlushTimer = 1` 秒强制刷出）；仅解析流量事件 IPv4 (`10/11/42/43`, `UserDataLength >= 20`) 与 IPv6 (`26/27/58/59`, `UserDataLength >= 44`)，从 `UserData+0` 读取真实 PID，按 Send (`sport/dport`) 与 Recv (`dport/sport`) 方向翻转并经 `ntohs` 还原端口，原生分离物理流量与环回流量（`127.0.0.0/8`、`::1`、`::ffff:127.x`）；连接级速率 TCP/TCP6 按 `(pid, localPort, remotePort)`、UDP/UDP6 按 `(pid, localPort)` 聚合。`EtwNetworkTraceCollector` 新增 `volatile int _connectionScope`（`0` 关闭 / `-1` 全量 / `> 0` 焦点 PID）：热路径**先执行 `UpdateProcessCounters` 统计全进程总流量，再按 `_connectionScope` 过滤连接分桶**（保护概览表其他进程网速不归零）。`SystemTelemetryEngine` 保留完整焦点身份 `(pid, createTime)`，由统一 `ApplyViewDemand()` 驱动全量/焦点切换并将连接刷新周期提速至 `1000ms`；焦点切换、目标退出或 PID 复用时立即清空 `_tcpConnAccum` / `_udpConnAccum` 与历史（严禁串进程回灌）；无焦点且非 `network` 视图时 `Network.Connections` 严格保持空。彻底拆分为 `HarvestPidDeltaBytes()`（仅 Layer 1 调用，绝不触碰连接桶；`_pidAccum` 闲置清理阈值 `>= 3000ms` 墙钟 / `>= 30` 轮防 1s `FlushTimer` 抖动删桶）与 `HarvestConnRates(connDtSec)`（仅 `TriggerConnectionsRefreshIfDue` 调用），由 `SystemTelemetryEngine` 维护精确 `[nowTickMs - 1000, nowTickMs]` 重叠比例裁剪 1000ms 滑动字节窗；遇 `ERROR_ALREADY_EXISTS (183)` 遵循前述归属核验与退避规则，`ERROR_ACCESS_DENIED (5)` 诚实标记 `perProcessNetStatus = "elevation_required"`（绝不伪造单进程网速）。
- **GPU 异步单循环采样、WDK 官方 ABI 物理卡去重与三层温度只读链路**：
  - **官方 WDK ABI 与物理卡去重（`D3dKmtApi` + `DxgiAdapterReader`）**：冻结微软官方常量与结构布局：`KMTQAITYPE_ADAPTERTYPE = 15`、**`KMTQAITYPE_ADAPTERADDRESS = 6`**（绝非 `31`）、`D3DKMT_ADAPTERTYPE` 32 位位掩码（`RenderSupported = 0x00000001`、`SoftwareDevice = 0x00000004`、`IndirectDisplayDevice = 0x00000040`、`ComputeOnly = 0x00000800`）、12 字节 `D3DKMT_ADAPTERADDRESS`（3×`uint`）与 x64 `D3DKMT_QUERYADAPTERINFO`。枚举 DXGI 适配器并对每个 LUID 执行单次 `D3DKMTOpenAdapterFromLuid`（必在 `finally` 配对 `D3DKMTCloseAdapter`），过滤软件卡与 `IndirectDisplayDevice=1`（排除 IDD 虚拟显示节点与 WARP），校验有效 PCI 位置（`bus <= 255, dev <= 31, fn <= 7`；查询失败绝不把 `0:0:0` 当有效地址、地址未确认绝不按型号强并）并按有效 PCI 归并 `AliasLuids`，准确保留多物理同型号卡与核显+独显。
  - **异步单循环所有权（`GpuTelemetrySampler`，零 `viewGen` 套娃）**：GPU 采集（独立 PDH `GpuQuery`：`\GPU Engine(*)`、`\GPU Adapter Memory(*)`、`\GPU Process Memory(*)` + DXGI 容量 + NVML PCI 绑定传感器）彻底迁出 Layer-1 主循环至 `GpuTelemetrySampler` 独立 `1Hz` 后台任务。同一时刻最多存在 1 个运行中循环；离开硬件/显卡页立即撤销发布资格、同步清空 `_latest`（保住 `SetHardwareViewActive(false)` 同步归零契约）并取消 Token；正在阻塞的旧原生调用（如 641ms PDH）返回时核验所有权与取消态，**严禁写回覆盖 `_latest`**；快速重进时异步等待旧循环在 `finally` 释放全部 PDH/NVML/KMT 句柄后再启新循环（不阻塞 UI 与 Layer-1）。`SystemTelemetryEngine.EnsureHardwareSensorsSampledNow()` 与 `CleanupHardwareResourcesNonBlocking()` 全量转调 `GpuTelemetrySampler`，消除一切同步直调残留。
  - **指标口径与 PCI 严格绑定**：整卡专用/共享显存已用取 PDH `GPU Adapter Memory`，总容量取 DXGI `DedicatedVideoMemory / SharedSystemMemory`（绝不以单进程 `QueryVideoMemoryInfo().CurrentUsage` 冒充整卡）；先按物理卡 `AliasLuids` 与引擎类型聚合再算各引擎利用率（不跨引擎求和、不拿单 PID 最大值冒充整卡、整体利用率取最忙引擎）；PDH 首采未就绪一律返回 `null`（前端显 `—`）绝不补零；`NvmlReader` 仅按已证实的 PCI `(Bus, Dev, Fn)` 绑定物理卡（绝不按枚举序号绑定，同型号 PCI 不确定宁显传感器未知也不串卡；`nvml.dll` 加载严守 `LOAD_LIBRARY_SEARCH_SYSTEM32` 及非重解析点 NVSMI 路径校验）；实时趋势由前端按时间戳维护；后端仅保留历史时刻的设备读数，不传输重复的历史曲线数组。
  - **严格门控与首帧同步接口**：全部硬件传感器采集（GPU、物理磁盘、CPU 温度桥接）仅在 `_hardwareViewActive == true` 时运行，Tier-0 后台完全零磁盘/温度/GPU IOCTL 与零额外句柄；`SetHardwareViewActive(false)` 立即从当前帧移除硬件详情（固定盘快照仅留作 30 秒内的节流复用）并复位 `TempC = null`、`TempSource = "unavailable"`、`TempStatus = "unsupported"`。
  - **物理磁盘温度（`StorageTemperatureReader`）**：仅在 `_hardwareViewActive == true` 且节流 `>= 5000ms`（或 `EnsureHardwareSensorsSampledNow()`）时采样。经 `CreateFileW("\\.\X:", ...)` + `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS (0x00560000)`（处理 x64 `VOLUME_DISK_EXTENTS` 4 字节填充及 `ERROR_MORE_DATA (234)` 扩容）映射 `\\.\PhysicalDrive{N}`；先试 `dwDesiredAccess = 0` 再降级 `GENERIC_READ` 发 `IOCTL_STORAGE_QUERY_PROPERTY (0x002D1400)`，首选 `StorageDeviceTemperatureProperty = 52`，不支持（`50/87/1`）降级 `StorageAdapterTemperatureProperty = 51`（严禁 `53`）；严格核对 `bytesReturned >= 24 + InfoCount * 16` 与温度范围 `[-20, 120]`，提取 `WarningTemperature` / `CriticalTemperature`，全部句柄在 `finally` 释放，非管理员静默标 `TempStatus = "elevation_required"`，不支持则缓存停采并标 `"unsupported"`；`DiskDriveTelemetry` 尾参增 `string TempStatus = "unsupported", double? TempWarningC = null, double? TempCriticalC = null`。
  - **CPU 温度零驱动只读桥接（`CpuThermalBridgeReader`）**：**严禁 WinRing0 或任何内核驱动**，仅在 `_hardwareViewActive == true` 且节流 `>= 1000ms` 时读取：
    1. 优先只读 `Global\HWiNFO_SENS_SM2`（`OpenFileMappingW(FILE_MAP_READ, false, ...)` + `MapViewOfFile` + `VirtualQuery` 获取 `RegionSize`；结构体强制 `[StructLayout(LayoutKind.Sequential, Pack = 1)]`，校验 `dwSignature == 0x53695748` 与无符号 64 位乘法边界；按 `dwSizeOfReadingElement` 动态步进读取 `CPU Package` / `Core #N` 温度并在 `finally` 释放视图与句柄，标 `TempSource = "hwinfo"`）；
       - 不把单核最高温当作 CPU 封装温度。纯数字、P 核与 E 核的编号分开解析；单组按已核对的物理核、簇内物理核序号匹配，SMT 兄弟共享同一核温，不能按逻辑标签挪用相邻核或另一簇读数。多组没有可靠的跨组热传感器映射，仅保留独立的封装级读数和来源。
    2. 次级只读 MSI Afterburner `MAHMSharedMemory`（`OpenFileMappingW(FILE_MAP_READ, false, "MAHMSharedMemory")` + `VirtualQuery`；校验 `dwSignature == 0x4D41484D`、`dwVersion >= 0x00020000`、`dwHeaderSize >= 32`、`dwEntrySize ∈ [1324, 65536]`、`dwNumEntries ∈ [1, 4096]` 与无符号 64 位防溢出步进；过滤 `NaN/Infinity/>= 1e30f` 哨兵并支持 `szSrcUnits` 华氏度转摄氏度；匹配英文不变源名 `CPU temperature` 与 `CPU<n> temperature` 并标 `TempSource = "afterburner"`；`CpuThermalMap` 仅在单组且 `CoreTempsC.Count >= _bySlot.Length` 时按逻辑索引映射每核温度，HT/SMT 机器条目不足时保守仅保留 `PackageTempC`）；
    3. 第三级 PDH `\Thermal Zone Information(*)` 探测（`TempSource = "acpi_zone"`，绝不填入 `CoreSample.TempC` 冒充核温），过滤 `{273.0..273.3K, 300.0K, 301.0K}` 且连续 5 次零波动的静态占位假温；
    4. 无真实传感器时诚实返回 `PackageTempC = null`、`CoreSample.TempC = null`、`TempSource = "unavailable"`（`CpuTelemetry` 尾参增 `string TempSource = "unavailable"`）。

## 3. 27 列排序、墙钟稳态器与真·60s 多维环形回放

- **历史连续区间**：暂停、恢复、最后一个前台窗口退场和第一个窗口重入均切断未入环的尖峰与 Top 进程切片。已入环记录保持不变。同一连续区间内允许低频进程快照跨秒复用；恢复后新进程扫描完成前只显示本次已采集的整机数据，不能拿旧行填补。跨边界完成的异步扫描不回写历史。HUD 和主控台互相切换、始终有一个可见时不切断。
- **暂停后的速率**：暂停和恢复切断 CPU、进程 I/O、磁盘、网卡的差分及网络尖峰均值，不清除网卡自启动以来的累计量。恢复后异步重建速率基线，首个累计读数只作起点；正常预热期不追加历史或尖峰，不拿暂停前的高值或迟到的后台结果顶替。单一路径不可用时其他读数继续更新，缺失的网卡速率不参与相对尖峰均值。暂停时仍允许治理和显式进程核查，结果不进入回放。已运行的自动治理在暂停期间继续沿用其连续的 CPU 与进程计数器。恢复时仅用首次完整进程扫描建立差分起点，不把尚无速率的扫描作为零负载交给治理，也不推迟下一次到期的治理判断。
- **暂停时的资源边界**：用户暂停优先于前台、焦点与 `always_on`。立即关闭连接计数范围，后台停止本实例拥有的 ETW 会话，不等待托盘宽限期，也不在 UI 线程等待采集线程退出。暂停中的手动采样、治理与切页不启动 ETW；恢复按当前需求和原有失败／冲突退避状态重新判断。响应度探针仅在未暂停的主控台或启用治理时运行。暂停时硬件页保留已有读数、停止持续 GPU 采集；显式进入硬件页仍允许在后台预取一帧，取完即撤销临时采集需求，离页后旧预取不得回填。恢复时仅仍在硬件页才继续采样。
- **进程网速换代**：ETW 字节桶只带 PID。完整扫描发现同一 PID 的创建时间变化时，旧实例不得贡献给新实例的速率、尖峰或历史。立即撤下旧 PID 的速率；隔离换代后首个完整 1 秒窗口及横跨该窗口的字节批次，待有完整新批次再归因。批量淘汰已退出进程的身份缓存时，同样隔离相应 PID。连接表的 TCP/UDP 端口桶也按采集间隔剔除受影响的旧速率，不隐藏连接行，其他 PID 不中断。暂停期间累积的首批字节不折算为恢复后的瞬时吞吐。该处理基于已观测到的进程身份，不能识别两次扫描间从未采集到的短命实例。
- **按帧记录与两级有界持久回看（2.8.0）**：每个有效历史刻度保留采集时的整机与逐核 CPU 分项、内存各账目、磁盘、网卡、系统计数、自耗及当时可用的 GPU 设备读数。异步指标采用截至该刻度最近一次完成的采样；健康级别按该帧数据判定。只引用不可变快照，不保存整个进程表、连接明细、网络焦点或显卡进程；未采集 GPU 的帧显示未记录，禁止补入当前设备读数。仅提供相对偏移时，越界偏移收敛至最早可回放帧。支持两级有界回放帧锚定（零深拷贝，单窗口 `<= 60` 个既有不可变 `HistoryFrame` 引用）：① 打开「负载对照」请求 `history.leaders` 时在 `_stateLock` 内快照当前 `_ring` 至 `_reviewWindowFrames`（关闭未进入回放时经 `history.releaseReviewPin` 释放）；② 当 `BuildSnapshot` 携带 `replayOffsetSec > 0 || replayTimestampMs > 0` 时，依次按 `_pinnedReplayWindowFrames → 实时 _ring → _reviewWindowFrames` 精确查找并锁定 `_pinnedReplayFrame` 与 `_pinnedReplayTimeline`，后台持续采集推进实时 `_ring` 时绝不驱逐已定格回放帧，也绝不暂停采集；仅在显式收到 `replayOffsetSec == 0 && replayTimestampMs == 0` 或卸载主控台时调用 `ClearReplayPin()` 释放全部锚定引用。三级均未命中（如人工传入过期/非法时间戳）仍返回实时快照（`isReplay=false`），不得悄悄切换至相邻帧。回放态下当 `filter.SelectedKey` 命中 `historicalSelection` 时，在 `_stateLock` 内以最新实时帧 `_latestFrame?.AllProcesses` 严格比对 `(Pid, CreateTime)` 输出可选字段 `TelemetrySnapshot.SelectedLiveAlive`（零额外 IPC）。`HistoryTickSummary.spikeTimestampMs` 为该刻度最终入选尖峰的原始毫秒时间戳，无事件时为 0；它可能与刻度时间不同。当前挂起账本、时间轴和尖峰列表属于操作安全及导航上下文，不作为所选历史帧的读数。
- **单次反向定位保底（`TelemetryViewFilter.LocateKey`，2.8.0）**：`TelemetryViewFilter` / `TelemetryViewFilterSnapshot` 新增可选 `LocateKey`（`"<pid>:<createTime>"`）。实时与回放态在 `ProcessProjectionStabilizer.Project` 过滤排序并截取 `MaxRows` 后，若 `LocateKey` 已通过筛选但排在截断线之外，强制纳入 `selected` 并同步扣减 `Tail` 统计（不破坏 `TotalProcessCount`）；当帧不存在该 `(pid, createTime)` 时绝不伪造行或退化匹配同 PID 进程。
- **回放进程列**：只保留多维 Top 切片的紧凑读数，含真实父 PID、线程数、句柄数、基础优先级、启动时间、工作集和 CPU 效用率，可按这些列排序。发布者、可执行路径、服务和规则未随帧记录；不从当前进程补入。
- **尖峰与同期进程**：整机读数决定尖峰，进程只作同期参考，不证明因果。Tier-1 由快采样层按 CPU ≥85%、提交 ≥85%、磁盘读写合计 ≥400 MiB/s、物理网卡合计 ≥50 Mbps 或 ≥16 Mbps 且达到近期均值 3 倍的顺序判定。Tier-0 提交线仍为 88%，保留 15 秒冷却，只记录整机事件。每个历史区间仅保留一项，CPU 和提交同优先级，高于磁盘，再高于网络；同优先级取较大值，数值相同取较晚的采样。压力提示另行判定，不与尖峰混为一谈。
- **网络基线与缺失值**：相对尖峰仅比较当前采样前、单调时钟最近 10 秒内最多 10 个已提交的物理网卡速率样本；慢采样只按实际点数求均值，不补零。无有效基线或均值 ≤0.01 Mbps 时仅用 50 Mbps 绝对线。低频或暂停超过 10 秒后不沿用过期读数。历史进程网速只在当帧记录 ETW 且 PID 和创建时间均为正时有效；缺少身份的数值 0 仅为兼容占位，不能解释成已采集到零流量。
- **尖峰身份**：异步进程扫描只能补充触发其采样的原事件，不重新判定数值和类别，不把迟到结果追加到下一刻。对应待提交项已被取代、历史或事件列表已淘汰、暂停或退场切断区间时，不再补入。补充已入环事件时同步替换时间轴标签和事件记录，递增时间轴版本；已交给客户端的旧快照保持不变。按同期进程 CPU 占比、提交量、进程 I/O 或 ETW 非环回吞吐选择正读数最高的进程；进程 I/O 并非物理磁盘吞吐，ETW 非环回流量也不能区分物理与虚拟网卡。无有效读数、仅有连接数或无法确认最高项身份时，使用整机记录（`0` 和 `"0"`）。`SpikeEvent.culpritCreateTime` 为十进制 FILETIME 字符串，与 `culpritPid` 共同指向采样时的实例。旧事件缺少创建时间时不以 PID 单独打开检查器。
- **实时与回放隔离**：回放不写入实时进程的最后可见信息。回到实时后，悬停保留的已退出行只能来自同一进程身份的实时帧，不能把历史进程补进实时列表。核心活跃与离场计时随失效身份分批清理；回收前台缓冲时同步释放其容量。
- **27 列全量排序与确定性次级键**：支持全部 27 列（`name, pid, ppid, cpu, cpuUtil, spark, mem, workingSet, commit, commitRatio, disk, ioRead, ioWrite, netTotal(+net), netDown, netUp, netLoopback, netConns, threads, handles, status, risk, priority, startTime, publisher, services, exePath`）服务端排序，统一追加确定性次级键 `.ThenByDescending(CpuPct).ThenBy(Pid).ThenBy(CreateTime)`。
- **核心与 P/E 簇筛选**：筛选的是**亲和性允许且近期活跃的候选进程**，不是线程实际运行在哪个核心。仅在真实 CPU Sets 可明确映射到单一处理器组 0、逻辑编号与组内位一致且在 0–63 时，随 `ui.ready` 发送 `topology.affinityFilterSupported=true`。映射缺失、多组或索引越界不套用进程筛选；P/E 晶格视角仍可独立切换。按拓扑中的 P/E 分类汇总掩码，不猜测节能模式。仅当实例身份有效、已有非零进程硬亲和性掩码且与目标有交集时才可能入选；允许全核的进程可同时符合两个簇。掩码来自后台元数据缓存，并在本应用自我调度、手动控制、持续治理（施加/折叠/校准/恢复/脱离回退）及打开进程检查器（`InspectProcess` 实测读出有效掩码）时即时经 `UpdateCachedProcessAffinity` 同步写回 `_meta` 与当前帧 `AllProcesses`。`ProcessMetadataCache` 维护单调序号跟踪的 `_affinityOverrides`（随 `PruneExited` 剪枝）与 `TryGetKnownAffinityMask`：即使在元数据工作线程尚未完成解析或正并发解析 `ResolveProcessMeta` 期间收到亲和性更新，也不会丢弃更新或被旧初始掩码回写覆盖，确保 P0 / P 核筛选与真实系统亲和性一致。外部进程自行修改掩码但未触发检查或治理校准时未必即时反映，不代表线程级约束或 CPU Sets 偏好。[Windows 对亲和掩码与处理器组的定义](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-getprocessaffinitymask)
- **候选活跃口径**：实时列表以进程整机 CPU 占比 `>= 0.05%` 为活跃，保留近期活跃的同一实例最多 `3000ms`，失去掩码交集或掩码未知立即移除；选中、悬停与普通列表离场宽限不得把不符合条件的行补回候选。检查器仍可独立查看已选实例。回放只依据当帧 Top 切片已记录的掩码与 CPU 占比，不沿用实时滞后。
- **墙钟进程列表稳态器（`ProcessProjectionStabilizer`）**：全部滞回与 Grace 均按墙钟毫秒计算（免疫 0.1s–5s 刷新膨胀）：`ClusterFilter` 忽略大小写识别 `"all"` 为不按簇筛选；数值列 `AUTO` 轻滞回 `>= max(3%, ε)` 或持续领先 `>= 1800ms`；`"spark"` 排序直读标量 `SparkPeak`；主动筛选/排序变化或切入 `REPLAY` 立即清空；用户主动终止的进程经 `NotifyProcessTerminated` 立即跳过 Grace；`AUTO` 态不留存已退出进程，`grace_exited` 仅 `HOVER_LOCKED` 启用；`grace_leaving` 留存 `2500ms`；`HOVER_LOCKED` 经 `PinnedKeys` 保留行顺序，核心候选仍受前述条件限制。
- **排名退场和统计**：可见前列与匹配全集是不同集合。进程跌出前列但仍符合查询时，也仅在首次离开起保留 2.5 秒。只有实际重新入列才重置宽限。超时退出列表的匹配项进入尾部合计且不重复计数。悬停锁和键盘锁按当前已展示的完整实例序列保持（包含超过第 100 行的过渡行），不再按头 100 行截断；失去核心候选资格和主动终止的行不得靠旧锁续留。
- **真·60s 多维环形回放与 `NET` 尖峰**：60 秒环形缓冲每帧真实保存 `DiskSummary`、`NetworkSummary`（含 `DiskReadMbSec`/`DiskWriteMbSec`/`NetDownMbps`/`NetUpMbps`/`NetLoopbackMbps`/`PerProcessNetRecorded`）及 `Top 25 CPU ∪ Top 15 Net ∪ Top 10 Commit ∪ Top 10 Disk` 去重进程切片，回放时严格展示历史帧的磁盘与网络数据（绝不混用 LIVE 实时盘/网数据），并新增 `NET` 异常尖峰自动检测。
- **连接行所属进程**：Windows TCP/UDP 表只给出 PID。每次刷新在读取表前取得最近完整进程快照的 PID、名称与创建时间索引，IPv4/IPv6 共用同一份索引。`NetworkConnectionEntry.createTime` 用十进制 FILETIME 字符串表示关联实例；查不到、创建时间不可用或同一 PID 对应多个实例时为 `"0"`，仍保留协议、端点、状态等只读信息，不按裸 PID 跳转。两种快照并非原子采集，连接行不能作为进程控制的授权依据。点击、抽屉连接和进程聚合以正 PID 与正创建时间共同匹配，实例变化时不把旧连接带入新进程；回放不请求实时连接或进程详情。
- **分层打包、后端连接筛选、精确端口匹配、筛选外进程跟踪与控制态即时同步**：
  - 仅在 `activeView == "network"` 或存在 `networkFocus` 时按对应作用域输出连接表：在 `activeView == "network"` 按 `TelemetryViewFilterSnapshot` 的 `NetDomain`、`NetSearch` 与 9 列白名单 `NetSortBy` / `NetSortDesc` 筛选排序并截断前 200 条 `Connections`（返回 `TotalConnectionCount` / `FilteredConnectionCount`）；在非 `network` 视图且存在有效 `networkFocus` 时仅输出聚焦进程 `(pid, createTime)` 归属的连接与焦点速率；无焦点且非 `network` 视图时 `Connections` 严格为空数组；
  - **精确 `:port` 端口搜索与环回分离**：进程搜索与连接搜索遇到以 `:` 开头且后续为纯数字的查询（如 `:80`）时，严格执行完整端口匹配（`LocalPort == 80 || RemotePort == 80` 或独立 token `:80`，绝不误匹配 `:8080`），IPv6 地址片段（如 `::1`）仍按地址匹配；环回速率（`NetLoopbackBytesSec` / `LoopbackDownMbps` / `LoopbackUpMbps`）严格与物理总速率（`NetTotalBytesSec` / `PhysicalDownMbps` / `PhysicalUpMbps`）分离；
  - **筛选外选中进程跟踪（`SelectedProcess`）与控制态即时回测**：`SystemTelemetryEngine` 新增 `SetSelectedProcess(uint? pid, long? createTime = null)` 与 `TelemetrySnapshot` 尾参 `ProcessEntry? SelectedProcess = null`。LIVE 态下 `BuildSnapshot` 优先按 `SelectedKey`（`"pid:ct"`，若 `ct <= 0` 或无冒号回退按 `Pid`）其次按 `SetSelectedProcess` 在全量活进程表匹配写入 `SelectedProcess`（并按需填充 `CpuHist`），实时进程已退出时置 `null`。回放只允许以包含正 PID 和正创建时间的完整 `SelectedKey` 查找该历史帧未筛选的 Top 切片，未记录则置 `null`；不使用裸 PID、当前选中项或实时进程信息；新增 `RefreshProcessControlState(uint pid, long createTime)` 立即经 `NtSystemSnapshotReader` 线程 `WaitReason` 与 `GetProcessInformation(ProcessPowerThrottling)` 实测刷新 `_latestFrame.AllProcesses` 对应项的 `IsSuspended` / `IsEcoMode` / `BasePriority` / `AffinityMask`；`ProcessMetadataCache.InspectProcessDetail` 同样优先实测内核真实挂起态与 `IsEcoMode`。
  - **系统响应度零窗口探针（`SystemResponsivenessProbe`）与锁外治理通道**：
  - 独立普通优先级后台线程经 `PeekMessageW` + `GetMessageW` 建立纯线程消息队列（零 HWND、零 WinForms 依赖、零 USER 句柄泄漏），按需启停（默认未启用治理且无 L2 打开时 0 线程 0 句柄）；每秒经 `PostThreadMessageW` 投递 1 枚探针（最多 1 个在飞），以最近 30 个有效样本 P95 派发延迟计算 `R = 100 * exp(-max(0, P95ms - 5) / 50)`（预热 `< 3` 样本或休眠跳变 `> 10s` 返回 `null`）；
  - `SystemTelemetryEngine` 新增 `SetGovernanceActive(bool active)` 与锁外事件 `GovernanceSnapshotCaptured(GovernanceInputSnapshot)`（定义于 `TelemetryModels.cs` 保持 `CoreSpec.Telemetry` 单向依赖）；`TrimTier1WorkingBuffers()` 豁免 `_governanceActive`；UI 暂停但 `_governanceActive == true` 时仍按 `2000ms` 节拍投递治理帧保障临时态按时恢复；`MeasureSelfOverhead` 优先读取 `PROCESS_MEMORY_COUNTERS_EX2.PrivateWorkingSetSize`（不支持时回退单次自进程 `NtQuerySystemInformation(5)` `WorkingSetPrivateSize`）；
  - `ProcessMetadataCache.InspectProcessDetail` 在同一只读句柄上按需补读 `IoPriority`、`MemoryPriority`、`PriorityBoostDisabled` 与 `DefaultCpuSetIds` / `DefaultCpuSetLogicalIndices`。
- 实时总览以外的页面不运行总览筛选和稳定器，也不因保留的总览端口查询额外刷新连接。按专页对全采样选行，`TailSummary` 为空统计。总览的 `TailSummary` 严格仅统计当前筛选命中中超出 `MaxRows` 的省略项（含 `FilteredMatchedCount`、网速、工作集、线程/句柄与连接数）；`TelemetrySnapshot.FrameSeq` 携带单调帧序号防 `telemetry.fast` 乱序覆盖；`TelemetrySnapshot.SuspendedLedgerCount` 由宿主按全机真实挂起账本独立传入，不受筛选影响。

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


### 检查器网络：焦点曲线与连接不受后台页筛选干扰

来源：2.2 的「不要打点、不要为了看起来连续补造读数」复查。检查器不是整机网卡曲线，已有的进程网速收割和真实实例身份才是依据。

- 空图也要能读懂。整机进程网速通道就绪不等于当前实例已经有读数。曲线区保持原高度，尚未成线时在原位区分等待首笔、有读数但缺相邻样本、实例网速暂不可用和已暂停；不循环播放加载动画、不自动请求提权，也不挤动下面的连接表。已有有效线段就保留，单向峰值按本次订阅的可见历史计算，不能因当前速率不可用而清空。退订、换实例或换代没有历史时，旧峰值与曲线一起清除。首笔真零同样能看数，第二笔连续真零才有线。
- 只在请求了网络焦点、PID 与正创建时间同时匹配时，用第 1 层**本次**进程网速收割结果积累约 60 秒的限时轨迹。不拉高进程扫描、网络采集或推送频率，不在生成页面快照时取旧行伪造新点。无权限、回放、身份不确定、隔离、暂停及恢复预热不能记成零或跨段连接；有效收割中的真零仍要记录。身份变化即清除旧轨迹。常驻托盘不维持已关闭的进程检查器订阅，整机网卡与磁盘继续按本节前述来源时钟采集。
- `network.focus` 保持既有字段和 64 位创建时间字符串，增加 `rateTimestampMs`（读数的真实毫秒时间）与 `history[].breakBefore`（本点前断开，不以固定的显示刷新阈值猜测漏采），点为 `{t, downBytesSec, upBytesSec, breakBefore}`。快帧携带当期点，全帧携带限时历史用于补齐刷新间的点。只合并相同实例、同一现场的数据，以时标去重，较旧全帧能补中间读数但不能覆盖最新值。指标不可用为 null。单点可读不可画短横；两笔相邻有效值才连线。按真实时标裁掉窗口外读数再画图和取峰值。「单向峰值」取这段时间内上行或下行的最大读数，与当前非环回上下行相加的「总速率」区分。
- 连接表与速率轨迹是两种数据。全帧 `focus.connectionCount` 为当前实例已取得的连接数。检查器按流量取得最多 200 条，超过时明示显示数与总数。若背后同时是网络页，用 `focus.connections` 单独提供实例行，不套用网络页搜索、分类与上限；其他页继续复用 `network.connections`。快帧不重发或抹掉连接表。接收端以 PID 和创建时间双重筛选，不混入同 PID 其它实例。
- 复查边界：网络帧带非负的 `network.focusEpoch`，用于区分一次有明确开始和结束的现场，不代表采样时间。换代、退出、关闭后重订、时戳回退会切换代际；晚到帧只能合并同代读数。新代空历史、快帧明确清除焦点、暂停与隔离不是沿用旧速率的许可；`focus.loopbackBytesSec` 也按本次收割提供或为空。离开网络标签或关闭检查器时，本次订阅立即作废；即使在宿主回包前马上重开同一实例，也先给出等待读取的状态。没有确切的焦点数据前不借后台页面的筛选表、旧快照速率或界面时钟。首份连接资料尚待刷新时标注 `focus.connectionsPending`，不得报成零；仅订阅者仍匹配时，在首次刷新完成后推送一次当前投影，不等下个 5 秒界面节拍。订阅切换不抹去网络页的全机计数、搜索条件或全量连接桶。
- **曲线的右端是该订阅的观测时刻**。同一进程的网络焦点可能比进程列表新。全帧、快帧的 `network.focus.observedAtMs` 记录最近一次速率观测的宿主时间（毫秒），开始时允许为空。即使未取得有效值也更新观测时间，让 60 秒窗口自然前进，不制造零速率；`rateTimestampMs` 仍只描述有效速率。没有新观测时暂停、重绘、迟到的同代快照都不能推动时标。时钟退回时从新时域重新开始，包括缺测期间的回退。旧协议优先以当前速率的时间定位；缺测才参考整帧与末个历史点，不能用界面墙钟或上一时域的整帧时间抹掉新曲线。
- **连接表不等于曲线**。进入托盘、最小化停用现场或换实例，会销毁本次订阅；恢复前不闪旧表或旧速率。宿主收回需求时，托盘挂起沿用 `lifecycle: paused`，最小化使用 `network.retired` 携带已注销的 `focusEpoch`，晚到的注销通知不能清理较新的订阅。暂停和时钟回拨可以让曲线断开或重建，但同次订阅、同一实例已确认的连接表留到下一次完整刷新，不因快帧而闪空。为区分这两种情况，`focus.subscriptionId` 标记订阅，`focus.projectionId` 在同一宿主中按读取焦点的先后递增；它们不是传感器时间。即使进程整帧序号相同，旧回包也不能覆盖较新速率、恢复已经缺测的读数或抹掉就绪连接表。
- 若完整、非空且开始于订阅之后的原始进程扫描证实原实例消失或 PID 复用，即便退托时已修剪进程缓存，也须结束该订阅、收回对应的额外采集需求。无身份、空扫描、页面不显示均不能充当死亡判据。选中实例被确认已结束，网络页改为说明已退出，最后可信读数保留在概览中，不再等待连接、请求实测速率或引导提权。
- **恢复时的先后次序**：刚重开时，旧缓存可能已被收回。同代、较早的空投影即使晚到也不能清掉已显示的连接与速率（含相同进程帧序号）；更新的明确清除、换代和身份不明仍不能沿用旧读数。首份连接就绪是一次订阅的事件，不是速率曲线分段的事件。相同订阅内遇到时钟回拨，按当前状态投影已就绪的表，不用旧曲线，也不等下一次慢档刷新；暂停时不推，恢复按当前数据更新。退托、换人或重订后绝不能借用原回调。
- **权限说明与写保护分开**：当前权限可用的连接直接读。实时、身份明确的外部进程，即使禁写，也可由用户主动从网络标签切换核鉴的运行权限，以使用单进程网速采集；不自动请求、不承诺能读受限字段。对不支持同账户切换的用户、重启后会随核鉴退出的自身实例、无法确认身份、已结束或回放的实例，不提供无法兑现的切换入口，按原因说明。任何切换均不解除目标保护。

- **不打断连接查阅**：同一实例的详情刷新、暂停和恢复只更新网络标签中的读数和状态，不重建连接表容器。连接行仍在的情况下保留滚动位置和焦点。暂停时将连接表的刷新说明改为已暂停，结束时停止显示刷新频率。若宿主在下一批数据到达前就确认恢复，立刻撤销已暂停提示。切换标签、实例与退订仍按上面的隔离边界处理。

- **曲线右边界**：新宿主按最新一帧的实际采集时标和当前订阅读数中较新者确定，不随界面重绘计时。当前不可用而采集时钟仍推进时，旧线左移、右侧留空，超过 60 秒的点和峰值一起退出。暂停时无新采集，保留已有观察窗口。只有检查详情、尚缺进程列表投影时，网络页也要及时收到暂停和恢复状态。

### 命令面板：按进程名分组检索

`process.search` 只查最近一次完整进程采样，不受当前页面、总览筛选或显示行数影响。不触发采样，不查路径或命令行。回放期间和没有可用采样时返回 `NO_SAMPLE`，有采样但无匹配时返回空数组。只展示 PID 和创建时间均为正的实例。

- 普通查询 `{query}` 去除两端空白后须为 1–128 个字符，否则返回 `INVALID_QUERY`。至多返回 12 个入口：精确 PID 命中单列第一，剩余实例按名称完整匹配、前缀、包含的顺序，再按名称排列。名称比较和分组均使用 `OrdinalIgnoreCase`。精确 PID 命中者不再参与本次名称分组和统计。
- 单实例返回 `{name,pid,createTime,cpuPct,privateWsMb}`，创建时间为无损十进制字符串；同名多个实例只返回 `{name,count,cpuPct,privateWsMb}`，读数分别为这些实例 CPU 时间占比与私有工作集的总和。分组不携带进程身份，不能直接打开检查器。
- 展开组时发送 `{query:进程全名,exactName:true}`，保留原始名称两侧空格，允许 1–255 个字符，不能全为空白。从最新采样重新筛选完整同名实例，不解释数字为 PID。按 CPU 时间占比降序、私有工作集降序、PID 升序返回最多 512 条单实例记录。两次请求间进程可能启动或退出，分组数量按首次采样给出，不能当作第二次结果的精确总数。异常超长名称（超过 255 个字符）不产生无法展开的组，普通查询只列上述顺序的首个实例，其他实例仍可按 PID 直达。

### 回顾对照：同期进程

打开回顾时一次性查询固定窗口内各刻度的留存进程，供对照整机曲线。每项只列该刻度 `TopProcesses` 切片中读数最大的一个进程；并列时取切片中先出现者。低频扫描时多个刻度可能沿用同一份进程切片。结果不是整机排行，也不能据此认定某个进程造成了尖峰。

- 只读请求 `history.leaders` 的 `payload.timestamps` 为 1–60 个正整数毫秒时间戳（JSON number，须在安全整数范围内）；非法请求返回 `INVALID_ARGUMENT`。成功时 `data` 与请求等长、同序，每项为 `{timestampMs, cpu, mem, commit, disk, net}`。在同一份历史环中精确查找，已过期、请求或环中同一时间戳出现多次、没有留存进程的刻度保留位置，五项均为 `null`。不按邻近时刻猜测，也不取当前进程补齐。
- 各项独立返回 `{name, pid, value, createTime}` 或 `null`（`createTime` 为 64 位无损十进制字符串，默认兼容 `0`）。只展示名称非空、PID 为正且该项读数为有限正值的记录。`cpu` 为 CPU 时间占比（%），`mem` 为私有工作集、`commit` 为提交量（均沿用原进程列单位），`disk` 为进程 I/O 读写合计（`IoMbSec`，不等同物理磁盘吞吐）。`net` 仅在该刻度记录了逐进程网速且身份有效时取非环回下行与上行之和（字节/秒）。列表和检查器也不得把未知创建时间、权限不足或采集器暂不可用的状态写成零网速或一律提示提权。
- 切换指标和移动对照点复用该窗口的结果。查询同步在 `_stateLock` 内缓存当前窗口 `_reviewWindowFrames`（最多 60 帧不可变引用，不扩大常驻切片，关闭弹窗且未进入回放时由 `history.releaseReviewPin` 释放），不改变视图、筛选或采集开关，不返回路径或命令行；同期 5 项在 `createTime` 有效时供前端点击定格进入该刻回放并在历史进程表定位，而托盘异常后短时观测 `#reviewFollowUp` 仍保持独立非交互证据，不提供跳转。

### 托盘快览的同帧投影
`GetTopProcessesForFlyout(frame, sortBy, count)` 使用显式快照的进程与 `Network.PerProcessNetStatus`，不在排行中读取下一帧或跟随 ETW 采集器的瞬时状态。网络模式在该帧为 `active` 时按吞吐排序，否则按连接数排序。原实例方法保留，从最近帧委托给相同投影。

兼容旧遥测调用：`TelemetryViewFilterSnapshot.ActiveView = "processes"` 按进程总览处理（含历史筛选和排序），不增加主控台导航页。

快览小趋势按 `ReadFlyoutHistory(knownVersion)` 在状态锁内取得同一版本与历史摘要列表，版本未变返回空引用，不复制完整历史帧、进程对象或硬件读数，不触发采样。排序、断线与时间窗口由快览绘制层按[快览契约](tray-and-lifecycle.md)处理。

实时的「命中规则」由界面在当前投影内排序，宿主先按 PID 升序稳定取行。历史未记录规则、发布者、路径或服务时，统一由采样投影器按 CPU 降序回放，不能提前把规则排序改写成 PID，也不把当前规则补到历史中。

**快慢帧合并**：同一个采样时刻可能先分配整帧序号，后分配快帧序号，而整帧因扫描或页面请求更晚到达。强制刷新只催绘文字，不把补推算成新采样。以实际已显示的实时快照与来包正序号比较，旧整帧不回拨时钟、负载、健康状态、读写与吞吐，但可补充温度、卷标和容量、GPU、进程、连接、历史与选中信息。逐核和逐盘读数按核心索引与盘符对应。压缩量与使用中内存保持同一组口径。缺省序号沿用整帧兼容路径，回放与恢复实时第一帧按各自的快照重建，不与另一现场拼接。

- 单进程只保留最近一帧的网速与创建时间映射。仅在同一实时现场、采样可用、进程仍活动且 PID 和正创建时间均相同时，才把更新的网速补到较晚抵达的列表、选中项与同身份网络焦点。没有匹配时不猜数，不按 PID 跨代复用。
- 隐藏时只保留最后合并结果；恢复显示不退回早先的完整帧，冻结现场不追加趋势点。盘温权限入口在点击时再核对当前盘符、温度和权限状态，失效只重绘，不发起权限切换。

**失采与快速帧**：实时网络消费者如意外退出，即停止报告 active。采样侧清理本实例向系统申请的句柄、平滑窗口与缓存速率，提示失败而非绘制一串 0；正常主动停止不误报。快速帧只更换快速层读数，不清空完整帧的连接明细与焦点身份；过渡态、已退出或身份未知的进程行不接受仅以 PID 标记的速率。

### 快速进程网速的身份与范围

仅在快速采样启用并有有效 ETW 网速时，按最近完整进程采样核对身份。总览仅构造活跃、创建时间有效的实例；其余页面只为明确选中的 PID + 创建时间构造单项，未打开检查器不生成进程速率表。保留 `pidNetRates` 三元组，增加同键的 `pidNetCreateTimes`（十进制字符串），避免快速帧迟到覆盖同 PID 的其他实例。前端对 `normal` 与悬停稳定的 `pinned_hold` 行逐项核对 PID 和创建时间，二者都可以更新；缺少身份、正在离开筛选或已退出时不得用快速帧改写速率。检查器和表格使用同一判据。

## 2.1 压力灯与历史事件的解释

- 用途：从托盘颜色追到当时的证据，不再依据一张瞬时排名猜测原因。复用当前钟点和 60 个历史刻度，压力灯本身不增加轮询、进程扫描、常驻抓拍、弹窗、声音或磁盘历史。只有命中下述条件时才另做一次短观测。每个刻度可携带 `pressure: { metric, value, threshold, level }`，无压力时省略。指标和阈值统一由原有健康判定产生，`level` 为 `warn` 或 `crit`。
- 现有优先级不变。红色先看物理内存 ≥95% 或虚拟提交 ≥92%，再看 CPU ≥90% 或最高磁盘响应时间 ≥100 ms；黄色先看物理内存 ≥82% 或提交 ≥75%，再看 DPC ≥8% 或 CPU ≥65%，最后看磁盘总队列深度 ≥4。对应标识 `mem/commit/cpu/latency/dpc/queue`，快览与回放沿用同一判定。单灯展示命中优先级最高的一项，并非整机故障结论。
- 独立保留原有尖峰（`CPU/COMMIT/DISK/NET`）、触发时间及 `spikeValue`（依次为百分比、百分比、MiB/s、Mbps），不把网络或磁盘吞吐尖峰等同于异常压力。两者同刻优先说明压力。点击事件按环中刻度的毫秒时间戳定位；同一秒内的更早点状峰值可以与该刻度读数不同，需明确区分。只有整机样本时不补造进程、因果或处理建议。

### 仅驻托盘时的异常后观测

- 用途：主窗和快览均收起时，偶发卡顿可能只留下整机曲线。兼顾查证与平时自耗，不常开进程跟踪。设置项 `trayFollowUp` 初始开启，关闭不再发起，已有记录随最近 60 个刻度移出；不写文件、不发通知。
- 只有已入环的托盘 CPU、提交、磁盘尖峰或物理内存 ≥95% 才触发。按实际尖峰类型优先，物理压力次之；无单进程网络速率时不猜测来源，网络、队列、延迟、DPC 或普通黄色压力本身不触发。单飞、不排队、全局至少 15 秒间隔；同项须连续 3 次低于触发线才可重新触发，持续异常至少间隔 60 秒。独立异步读取，不动现有采样、治理、元数据缓存和权限。
- 内存和提交只取触发后第一份完整进程快照中最高的私有工作集或私有提交，至少 256 MiB 且占对应整机容量或提交上限 ≥5%。CPU 与读写 I/O 对两次完整快照的同一 PID 和正创建时间取差，间隔约 700 ms，用实际单调时间换算；计数倒退视为无效。只留占整机 CPU ≥10% 或进程 I/O ≥32 MiB/s 的首位。它们是显示线索的阈值，不是判定故障的依据。进程读写包含非物理磁盘 I/O。首点迟于触发 500 ms、差分不在 350–1500 ms、跨越暂停或前后台切换、原刻度已移出或任务失败时不补写。
- 仅在原刻度附可选 `followUp: {metric, delayMs, windowMs, leader}`，`leader` 为名称、PID、值或空，不携带路径、命令行。没有满足条件者不指名。它独立于 `TopProcesses`、`history.leaders` 与尖峰进程字段，不得作为触发当时的证据、控制对象或治理输入。

### 连接采集与投递互不反向驱动

连接快照周期由当前页面与真实交互决定：网络页或有效抽屉焦点约 1 秒，总览端口查询约 4 秒，其他场景约 8 秒（暂停等原有抑制条件仍适用）。进入网络页、首次进入端口查询、焦点切换到新实例可请求即刻刷新；同一条件下排序、翻行或重建投影不应持续打破周期。构建快照不能写回焦点或搜索状态。挂起或最小化时清除需求，恢复时仅重建仍对应当前实例与实时页面的需求。

## 2.2 多线程收敛与 Layer-3 传感器合并调度

- **Layer-3 统一合并调度**：冷启动预热、时钟到期与主循环后调度三处入口统一经 `TriggerSensorRefreshesLocked` 协调，并复用既有单飞标志（`_adapterRefreshRunning`、`_fastPdhRefreshRunning`、`_diskRefreshRunning`）杜绝 Tier-0 与 Tier-1 并发重叠：
  - **Tier-0 托盘空载**：全部到期传感器（`Adapters -> FastPdh -> Disk`）合并为单个后台任务依次执行，`NextDelay` 在合并批次活跃期间抑制过期网卡/磁盘唤醒以防空转自旋。
  - **Tier-1 前台交互**：`Adapters + FastPdh` 合并为单个任务，`Disk` 独立运行以避免 `Perfdisk.dll` 几何重扫拖慢快速指标刷新。
  - 同一批次内的多个预热源先逐一调用 `Prime*()`，再共享**单次** 150 ms 等待；各源独立捕获异常并即时释放各自单飞标志，批次结束若存在新到期源则唤醒采样循环。
- **`ProcessMetadataCache` 惰性按需工作线程**：不再常驻 2 条空闲后台线程；仅在入队时按需拉起（空载 0 线程、轻载 1 线程，当活跃工作线程均处于阻塞解析或队列积压 `> 16` 时扩容至最多 2 线程）。队列清空满 5 秒后在锁内双检无新项即自行退出；`Dispose()` 与启动共享锁完成并发排空。提供无锁只读 `TryGetCached(pid, createTime)`，供 Tier-0 后台治理扫描在不触发 PE 版本信息 I/O 的前提下复用已缓存元数据。
- **`SystemResponsivenessProbe` 按需启停**：仅在「主控台活跃且未暂停」或「治理启用且 `ProBalance` 启用」时启动消息队列探测线程；纯静态规则治理驻留托盘时停止该线程。
- **`PdhTelemetryCollector` 解析缓存与缓冲复用**：`TryParsePhysicalDiskInstance` 维护上限 64 条的有界缓存（含 `"_Total"` 等无效名负缓存）；`RefreshDiskBatch()` 在 `_diskLock` 下清空并复用逻辑盘/物理盘临时字典并原地排序，减少每秒 regex 与 LINQ 分配；`CollectFast()` 按上次核数预分配 `corePerf` 字典。
- **`NetworkTelemetryCollector` `GetIfEntry2` 快速路径**：首次枚举、`resetRates`、每 15 秒拓扑重扫或打开主控台时走 `GetIfTable2` 维护非过滤活跃网卡与全部物理网卡的 LUID 列表；稳定期仅调用 `GetIfEntry2` 逐条读取已跟踪 LUID（避免重复扫描数十个 WFP/QoS 过滤接口），任意单条读取失败时零副作用回退至 `GetIfTable2`。
