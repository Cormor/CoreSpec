# 进程持续治理引擎、持久化规则、ProBalance 与动作审计契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Control/ProcessGovernanceEngine.cs`、`PowerPlanManager.cs`、`GovernanceStore.cs`、`GovernanceRecoveryLedger.cs`、`GovernanceActionLog.cs`
>
> 本文档定义 CoreSpec v2.0 对标 Process Lasso Pro 的**持续自动治理引擎**契约；单步手动进程控制、L3 护栏与开机自启边界见 [process-control-and-governance.md](process-control-and-governance.md)。

## 1. 架构分层、默认低自耗与跨权限信任边界

- **默认关闭保卫 Tier-0 极省红线**：首次安装或默认配置下 `GovernanceConfig.MasterEnabled = false`，`SystemTelemetryEngine` 保持原 Tier-0 零全进程遍历（`--self-bench=35` 实测 `< 0.10% CPU`、真实私有工作集 `< 45 MB`、`0` WebView2、`gdiDelta == 0 && userDelta == 0`）。用户启用治理后，与 `SystemTelemetryEngine` 共享单次 `NtQuerySystemInformation(5)` 快照（Tier-0 后台治理节拍 `2000ms`），零 WebView2 唤醒、零 GPU 占用。
- **锁外不可变快照 + 单写者异步队列**：`SystemTelemetryEngine` 在释放 `_sampleLock` 与 `_procScanLock` 之后才触发 `GovernanceSnapshotCaptured(GovernanceInputSnapshot)`；`ProcessGovernanceEngine` 通过 `Channel.CreateBounded<GovernanceInputSnapshot>(capacity: 1, DropOldest, SingleReader: true)` 异步消费，仅接受 `Seq > _lastSeq && IsCompleteProcessScan && (clockMs - TimestampMs <= 5000)` 的有序完整帧；遇帧断档 `> 5000ms` 自动重置持续计时器，杜绝休眠唤醒或截断快照导致的误判。
- **跨权限防提权铁壁（Medium-IL 信任边界）**：
  - 配置文件 `%USERPROFILE%\.lixing\corespec\governance.json` 与恢复账本 `%LOCALAPPDATA%\Lixing\CoreSpec\governance-recovery.json` 在保存与加载两阶段均校验 `HasReparsePointInPath == false` 并全量重验合法性；
  - 即使以管理员权限运行且启用了 `SeDebugPrivilege`，由用户可写配置文件/恢复账本驱动的**全部自动治理与崩溃恢复动作**均在执行端强制开启 `failClosedOnUnknownCritical = true` 与三要素目标边界核验（在同一已核验句柄校验：① `TokenUser` SID == 当前用户 SID；② `ProcessIdToSessionId` == 当前会话 ID；③ `TokenIntegrityLevel <= SECURITY_MANDATORY_MEDIUM_RID (0x2000)`）；任一校验失败一律 Fail-Closed 拒绝，彻底切断普通权限写配置借高权实例干预 High-IL 或 SYSTEM 进程的提权链；
  - 手动在提权 L2 界面中点击的即时控制仍遵循用户交互权限模型，不受上述自动配置边界限制。

## 2. 持久化进程规则（Always Rules）与跨规则互斥仲裁

- **匹配优先级**：`规范完整绝对路径 (path)` > `精确进程名 (name)` > `通配符 (wildcard)`（均忽略大小写）；前端 C21 进程目标选择器的实时预览严格复用与 `ProcessGovernanceEngine.Match` 一致的匹配语义，并明确区分「规则命中数」与「命中但受保护（不会执行）数」。
- **控制维度与硬边界**：
  - CPU 优先级（`Idle..High`）、I/O 优先级（`0=极低 / 1=低 / 2=正常 / 3=高`，禁 `4`）、内存优先级（`1..5`）、**GPU 优先级（`ProcessRule.GpuPriority`，全入口硬锁 `0..3`，`GovernanceStore.NormalizeAndValidate` 直接拦截命中 `IsGpuPriorityProtected` 目标的规则，通配符规则在执行前按真实映像名二次复核）**、动态优先级提升（`PriorityBoostDisabled`）、效率模式（`EcoQoS`）；
  - **64 位硬亲和性掩码与原生 `CpuSetIds`**：`ProcessRule.AffinityMask` 在 JSON 序列化与前端编辑器统一使用**规范化十六进制字符串（`"0x..."`）**（读取侧同时兼容既有十进制无损字符串以保护旧 `governance.json`），附带 `AffinityGroup` 并在应用前经 `GetProcessGroupAffinity` 核对目标组与合法 `SystemAffinityMask` 一致（绝不静默落到 Group 0）；CPU Sets 保存真实原生 `ProcessRule.CpuSetIds`（仅当 `CpuSetIds` 为空时兼容读旧 `CpuSetIndices`，绝不把逻辑处理器编号当作 `CpuSetId`）；
  - **`ReloadConfig` 硬切软安全恢复**：`ProcessGovernanceEngine.ReloadConfig` 在 `_targets.Clear()` **之前**识别「硬亲和性 → CPU Sets」配置切换，仅对当前实测掩码仍等于此前规则所设掩码的目标进程恢复为合法 `SystemAffinityMask`（绝不写 `0`、不盲写全 `1`、不覆盖用户或外部工具已改写的掩码）；
  - ProBalance 豁免、性能模式触发、禁止运行（`Disallowed`，启动后处置）、崩溃保活（`KeepRunning`，显式绝对路径 Opt-In）、最大实例数限制（`MaxInstances`）与多实例核均衡（`InstanceBalance`）。
- **配置局部合并（`governance.saveConfig`）**：拒空 `{}`，保留完整 `{ config }` 向后兼容，支持局部 `{ masterEnabled }` 或 `{ proBalance, smartTrim, performanceMode }` 在串行写入锁内基于最新持久化对象局部合并，保证顶部即时总开关与三张卡片草稿互不覆写。
- **去重与退避**：按 `(pid, createTime, configRevision)` 记录已应用规则版本，避免周期重复系统调用；连续失败进程进入 `60s` 退避；`Always()` 执行前避让活跃 `"Watchdog"` I/O 抑制记录，防止永久规则覆盖看门狗临时 I/O 降权状态。
- **跨规则统一目标级互斥**：按实际目标进程名/路径做全规则统一仲裁——只要任意已启用规则或 Watchdog 对该目标具备终止类动作（`Disallowed == true`、`MaxInstances > 0` 或任意 `Watchdog.Action == "terminate"` 命中该目标），即跨全部规则自动屏蔽该目标的 `KeepRunning` 与 `Watchdog.restart` 并记录 `CONFLICT_SUPPRESSED` 审计日志，杜绝交叉杀拉死循环。

## 3. 六大动态治理算法契约

1. **ProBalance 动态响应保护**：
   - `ProBalanceConfig` 提供持久化 `bool ExcludeForeground = true`（缺省兼容旧配置为 `true`），贯穿前台判断全部门控；关闭「排除前台进程」时仍严守 L3/自身/系统保护红线，前台 PID 未知时按安全策略跳过；
   - 整机 CPU `>= CpuTotalThresholdPct`（默认 `80%`）且符合条件的后台（或允许前台）非 L3、非自身、非服务（可配）、非豁免、非性能模式进程 CPU `>= ProcessCpuThresholdPct`（默认 `10%`）持续 `TriggerHoldSec`（默认 `3s`）→ 保存原始优先级/CPU Sets 入恢复账本，实施临时抑制（默认降至 `BELOW_NORMAL`，可选 `IDLE` / `E-Core CPU Sets` / 联合）；
   - 整机 CPU `< RestoreTotalThresholdPct`（默认 `60%`）或目标进程负载回落持续 `RestoreHoldSec`（默认 `5s`）→ **条件恢复**（先实测当前值，仅当仍等于本引擎施加的抑制值才恢复原值，不覆盖用户中途手动修改）并进入 `CooldownSec`（默认 `15s`）冷却；
   - 前台进程通过 `GetForegroundWindow` + `GetWindowThreadProcessId` + 按需 `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` 实时追踪。
2. **CPU Limiter（动态限流器）**：
   - 命中进程 CPU `>= CpuThresholdPct` 持续 `TriggerSeconds` → 临时收窄至 E-Core CPU Sets 或缩减指定核心数持续 `RestrictSeconds`（写入恢复账本）→ 到期条件恢复原亲和性/CPU Sets 并进入冷却。
   - **单属性独占归属**：`GovernanceRecoveryLedger` 独占键冻结为 **`(pid, createTime, 未释放受控属性)`**（`Priority` / `CpuSets` / `Affinity` / `IoPriority`），支持最多 3 个所有者（`ProBalance` / `CpuLimiter` / `Watchdog`）在同一进程上按实际受控属性交集互不冲突并存，同一属性禁止叠加覆盖丢失原值（优先级/核集 `CpuLimiter > ProBalance`）。
3. **Watchdog（IFTTT 看门狗与 I/O 降档 5s 自动恢复闭环）**：
   - 支持 5 类指标：`cpu_pct`、`private_ws_mb`、`commit_mb`、`io_mb_sec`、`instance_count`（统计查找使用 `GetValueOrDefault` 防止键缺失异常），持续 `DurationSeconds` 后执行 `log / trim_ws / lower_priority / lower_io / ecore_cpusets / suspend / terminate / restart`；
   - **`lower_io` 自动恢复闭环（不暴露 `AutoRestore` 开关）**：`WatchdogRule` 仅增 `int TargetIoPriority = 1`（校验 `0=极低 | 1=低（默认）`），固定「指标回落至阈值以下并连续有效稳定 5 秒后自动恢复原档位」。复用既有 `GovernanceRestraintRecord` 仅增 3 属性（`OriginalIoPriority`、`AppliedIoPriority`、`IoReleased`）+ `GovernanceControlState.IoPriority`（绝不增第 4 恢复字段或独立状态机）。强校验 `OriginalIoPriority in [1..3] && AppliedIoPriority in [0..1] && AppliedIoPriority < OriginalIoPriority`；
   - **运行态确定性约束与 10 种单阶段账本边界**：
     1. **只降不升**：触发前实测原 I/O 优先级，原为 `0` 目标 `1` 不升不记，原为 `1` 目标 `1` 不写不占；
     2. **单属性避让与防重复加键**：`Watch()` 触发前先查 `_active.TryGetValue((Id(p), "Watchdog"), out var active)`，若 `!Owned(active)`（外部已改权或非本引擎所有）尊重外部且绝不重复 `_active.Add` 崩溃；`Always()` 避让活跃 Watchdog I/O；
     3. **5s 独立计时与边沿抑制**：`Target` 维护 `WatchdogIoRuleId` 与 `SuppressedWatchdogRules` 边沿抑制集合，暴露只读 `TryGetActiveWatchdogIo(pid, ct)` 供 `process.inspect` 展示；5s 回落计时在 `Target.Holds` 使用独立前缀 `"wr:" + ruleId`，采样断档超过阈值清零计时（绝不按墙钟假计 5s）；手动恢复（`governance.restoreProBalanceNow` 传 `{ owner: "Watchdog", pid, createTime }`，必带完整身份禁误扩批量）后在同一高负载期内边沿抑制，待指标真实回落后重新武装；
     4. **全路径统一释放与单阶段回读判准**：指标回落、手动恢复、规则删禁、总控关闭、正常退出与重启自愈统一走 `Restore`；写前入账但降档失败即清账不盲恢；降档后恢复或重启自愈按同句柄实测回读判定——现值 `== AppliedIoPriority` 则写回 `OriginalIoPriority`、现值 `== OriginalIoPriority` 标已恢、现值 `==` 第三值尊重外部标记 `IoReleased`、不可读或恢复写失败保留待重试、进程退出或 PID 复用永不写入；
   - `restart` 必须先预验脱权标准令牌（SID + 会话 + Medium IL），再在同一已核验句柄读取真实路径并确认无重解析点，之后才终止旧进程并经 `LaunchDeElevatedNoFocus`（`SW_SHOWNOACTIVATE`）拉起；
   - 按 **`RuleId` 维度** 执行冷却与每小时上限熔断（`MaxTriggersPerHour`，默认 `10`）。
4. **Instance Balancer & Instance Limit（多实例均衡与上限）**：
   - 多实例按物理核心（`CoreIndex`）轮转分配 CPU Sets（优先）或硬亲和性；
   - 实例上限超额时仅对创建最晚的非 L3/非自身/非 `explorer.exe` 实例执行处置。
5. **SmartTrim（压力门控智能工作集修剪）**：
   - `SmartTrimConfig` 提供持久化 `bool ExcludeForeground = true`（缺省兼容旧配置为 `true`），贯穿前台判断门控；关闭「排除前台进程」不放松系统/L3 保护；
   - 仅当整机物理内存使用率 `>= RamThresholdPct`（默认 `85%`）时，筛选符合条件且非 L3/非自身/非豁免、`PrivateWsMb >= MinWorkingSetMb`（默认 `512 MB`）的同用户 Medium-IL 进程调用 `TrimWorkingSet`，按进程冷却 `CooldownMin`（默认 `10` 分钟）。
6. **Performance Mode（真实电源方案自动切换）与 KeepRunning / Disallowed**：
   - 通过 `powrprof.dll` 枚举本机真实电源方案，不凭空创建自定义方案；首次命中性能模式进程时将 `OriginalPlanGuid` 与 `ActiveTargetPlanGuid` 原子写入恢复账本并切换至目标方案；当所有性能模式进程退出且当前活动方案仍等于 `ActiveTargetPlanGuid` 时条件恢复 `OriginalPlanGuid`（若用户中途手动切换电源方案则放弃覆盖）；
   - `KeepRunning` 仅接受显式完整绝对路径、无重解析点、走 `LaunchDeElevatedNoFocus`（注：`SW_SHOWNOACTIVATE` 仅约束初始显示，不能阻止第三方程序主动抢焦，故严格为逐规则 Opt-In），内置指数退避（`5s → 15s → 45s`）与按 `RuleId` 10 分钟最多 3 次熔断；
   - `Disallowed` 明确为启动后处置（严禁 L3 / 自身 / `explorer.exe`）。

## 4. 持久化恢复账本、优雅退出、提权交接与动作审计日志

- **排空后条件恢复与仅移已确认项**：常规退出、禁用治理引擎及提权交接（`isHandoff`）前，先停止接帧并**排空治理单写者队列**，再执行 `RestoreAllTemporaryStates()`；仅从 `governance-recovery.json` 移除已确认恢复成功或进程已退出的记录，权限受限/回读失败条目保留供诊断与重试；应用启动时若检测到上次异常退出遗留账本，在严格边界校验（白名单优先级 `IDLE..ABOVE_NORMAL`、合法 I/O 降档区间 `OriginalIoPriority in [1..3] && AppliedIoPriority in [0..1] && AppliedIoPriority < OriginalIoPriority`、按 `(pid, createTime, 未释放受控属性)` 两两交集去冲突、本机真实存在电源方案 GUID、同用户 Medium-IL 目标）下自动执行条件恢复。
- **动作审计日志（`GovernanceActionLog`）**：内存 `500` 条环形队列 + `%LOCALAPPDATA%\Lixing\CoreSpec\logs\governance-actions.jsonl`（单文件 `<= 1 MB`，最多 `2` 份轮转，绝不记录命令行敏感参数），支持在 L2「智能治理 → 动作审计日志」按类别/关键词检索、清空与导出。
