# 进程控制安全护栏、权限特权、启动项、服务与开机自启契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Control/` ｜ 持续自动治理契约：[process-governance-and-rules.md](process-governance-and-rules.md)

## 2.2 · 等待操作回执时

来源：反复走查时，已经长按确认「结束」的实例在收到结果前还能再次长按提交。确认动作防误按，不能代替提交后的等待状态。

- 检查器和进程菜单按 **PID + 精确创建时间** 识别同一次操作。结束、结束树与重启外壳互斥；挂起和恢复共享一组，修剪、效率模式与动态提升分别防重。挂起清单的恢复也要避开正在操作的实例。一个操作未完成时，不因换页、重开或从另一入口发起而重复提交。不同实例不共用等待状态，旧回执不得改写新实例。
- 等待期间明确显示正在处理，原入口保留键盘焦点；不阻塞查看、切换目标或复制。取消长按不提交。明确失败允许再试；超时告知结果尚未确认，不自动重发。成功后按真实结果更新或退出详情，操作入口消失时焦点落在可继续工作的控件上。若此时已在回看，实时回执不能摘除历史行、改写历史读数或挪动焦点。

## 2.2 · 失效实例仍能查阅

对同一进程，检查回执、控制回执和[遥测的实例结束证据](telemetry-and-metrics.md)共用一种结果。旧检查器保留身份、最近确认的数值与复制，注明已退出或 PID 已复用；关掉写入和按此实例保存规则的入口，清除待生效提示。晚到的旧查询、写入或选核回执不能覆盖最后读数、重新启用控制或影响另一个实例。历史返回实时沿用已有的原实例校核。

完整实时投影若先于选中同步到达，同 PID、可精确比较且更晚的创建时间也可作为复用证据；只比较实时行，不拿保留的退出行、较旧整帧或未知时间推断。快帧的绘图序号不改变进程投影的新旧。筛选缺行、名称或行键改变都不等于退出，更不能把新进程自动当成旧目标。

## 2.2 · 把查阅与处置分开

来源：用户指出“只读”实际连读数都看不到。保护的对象是写操作，并非已授权的查询。主表、显卡页、网络和详情入口核准 PID 与创建时间才可定位当前实例；只读仍能打开、切页、复制、查看当前优先级、效率与提升状态、亲和性及 CPU Sets。无身份不猜实例，历史只读已有快照，不发起实时查询。

网络标签同样区分查看和控制。实例禁写不取消单进程网速的查看入口。运行权限切换由用户显式发起，适用条件和恢复时的身份核对见[采集与指标](telemetry-and-metrics.md)的进程网络检查器。

- **文件/路径 → 启动命令行**：操作系统明确拒读（包括整次查询被拒）时，当前用户若可在同一账户切换权限，允许手动重启核鉴重试读取同一外部实例。与网速入口共用交接资格和授权中状态；禁止因 L3、关键进程、写操作不可用而撤掉这项读取选择。只携带定位所需的 PID、创建时间和标签等界面状态，不携带命令行、不自动请求、不重放操作、绝不承诺可读。未核实、已结束、过期结果、回放不提供按钮；核鉴及其自身派生进程、当前账户不能原位切换、管理员仍被拒时说明原因。取消后可继续查看，不改变写保护。若重启前目标已失效，不再请求切换。
- **重查与交接**：同实例连续被拒时不撤销有效的重试入口。刷新被拒、超时或暂时失败时保留同一实例已确认的详情，在各页签的可见区域标出原因和上次结果，成功重读即解除。复制有多项读数的调度摘要或亲和性摘要时，也带上这一说明；「复制命令行」始终只复制界面所列的原始字符串，不追加说明。上次命令行确实为空，要和未能取得区分。没有完整进程投影时，仅回显原请求的 PID 与创建时间不算核实，须有实际查询确认身份才能交接。详情确认了实例但尚无归属时，若可能属于核鉴自身（主程序、WebView2 子进程或名称未核实），先说明等待归属确认；同一实例明确是外部进程后自动重判。不能按进程名把其它软件的 WebView2 也永久判作自身。按钮等待授权时保留键盘焦点且不能重复触发；取消后原位恢复，按钮因账户能力变化而移除时，焦点回到当前标签。审核交接和轻提示时，不以同 PID 替代同实例，未得到新程序的实际查询结果前不宣称已定位、已读到或可操作。
- 逐项回显可得值和明确的未知态。拒绝、接口不可用、尚未核验、实例已退出或已被复用必须有据区分；读不到不能当“关闭”“正常”“无选择”或“已退出”。已读取的 0、false 和空集合与缺失有别。个别读失败不清空其他项；过时详情不能覆盖新选择，不能用于保存规则。
- 只读查询请求最小必要权限；任何返回的实例级状态均须在使用的句柄上核实创建时间。不得通过修改、提升、挂起、恢复或改权来“试读”；常规字段只取查询权限。GPU 档位沿用下文有实测依据的独立查询规则，禁止为读取而调用任何 SET。GPU 读取结果与写入资格分离，静态保护、自身与关键进程、无法确认写入条件时继续禁写。写入口的真实映像二次核验、危险操作确认和后端拒绝策略不变。

`process.inspect` 以 PID 和正数创建时间定位。检查器先尝试 `PROCESS_QUERY_INFORMATION`，拒绝时降到 `PROCESS_QUERY_LIMITED_INFORMATION`，只在打开的句柄上验证身份并查询。

- **保护按作用域，不能由入口改变**：显卡页的「查看」说明当前实例的 GPU 档位不能改，不自动等同整张检查器禁写。比如 `audiodg.exe` 属于 L2，显卡页、总览、网络、服务、搜索和快览进入都要锁 GPU 档位；非 GPU 的项目仍须按实际快照、同实例详情、临界状态、权限和 L2 确认条件独立决定。L3、关键进程、核鉴及其派生实例始终整实例只读。不能根据名称或某个入口自行扩大写权限，不能因 GPU 不可写就隐藏已读到的状态。
- **已核实的限制不会随开关抽屉消失**：同一 PID 与创建时间的 Windows 保护、自身归属和关键状态只记限制标志，后续查询明确排除才解除；关闭、迟到、缺值、超时不能当成否定，PID 复用不继承。初次读取中只展示已有值，不提前亮起操作。显卡进程按最新同实例主表或所选投影纠正旧风险标识，两处都有证据时仍服从实际详情；同一显卡同一实例的按钮换成「查看」或「调度」时，保留键盘位置和抽屉返回目标。
- **永久规则和当前实例不同**：系统外壳、核鉴同名程序的永久规则入口始终禁用并说明原因，不能等提交后才拒绝。仅当详情与快照核实当前实例非自身、非临界、风险一致，且宿主明确给出该项临时修改资格时，才按现有临时调度规则呈现 GPU 控制。这不是把名称当授权，也不放开后端保护。
- **实时处置拦截与持久化建规资格分离（四档保护分流，2.8.0）**：前端将「实时手动控制拦截（`procGuard`）」与「创建持久化治理规则资格（`ruleCreationEligibility`）」彻底解耦，并按四档严格分流，严禁出现虚假可用入口或把可强制目标误锁死：
  1. **Tier 0 · 自身与系统硬锁**（`pid <= 4`、`IsSelfOrOwned`、`IsCritical`、`RiskLevel == "L3"`、`IsProtectedName` 含 `explorer.exe`/`CoreSpec.exe`、`SCOPE_SELF/SCOPE_CRITICAL/SCOPE_PROTECTED`）：实时控制与自动建规一律永久禁用，分别明示核鉴自身防死锁 / 系统关键 / 桌面外壳 / L3 核心原因；
  2. **Tier 1 · Windows 内核保护 (PPL)**（`isWindowsProtected === true`）：实时控制与强制建规均禁用，诚实说明受 Windows 内核保护、常规与强制规则均无法写入，绝不提供无效的「新建强制管理规则」入口；
  3. **Tier 2 · 跨作用域 / 未提权高权目标**（非 Tier 0/1 且满足以下任一：后端 `ProcessEntry.SessionId != SelfSessionId`、治理观测 `scopeCode ∈ FORCEABLE_SCOPES ∪ {SCOPE_NEEDS_ADMIN}`、未提权态 `readReason === 'access_denied'`、`detail.isCrossScopeCandidate === true`）：实时手动处置仍遵守 `procGuard`，但持久化建规在进程右键菜单、检查器概览操作区开放「新建强制管理规则（按路径）…」（点击直达永久规则编辑器预勾 `forceScope: true` 并展开风险告知，未提权时诚实说明保存后需以管理员身份运行生效，不静默保存）；检查器 `#drawerRules` 对 `FORCEABLE_SCOPES` 跳过态直接提供与治理页对等的「强制启用 / 置顶强制规则」确认菜单；
  4. **Tier 3 · 普通可管进程**：维持既有全部实时控制与建规入口。
- **历史检查器桥接实时态（2.8.0）**：回放态检查器仍严格只读、不发实时 `process.inspect`；仅当宿主随回放快照下发 `TelemetrySnapshot.SelectedLiveAlive === true`（已在 `_stateLock` 内以最新实时帧严格比对 `(pid, createTime)` 证实存活）时，提供「切回实时查看此进程」入口退出回放并切换至实时检查器；已退出或同 PID 复用（`SelectedLiveAlive === false`）时隐藏入口并明确标注已退出。
- **快照与单项详情有时差**：查不到同一 PID 和创建时间的快照行时，不能按占位名推成 L0。从快览、搜索、网络等按 PID 进入，如果尚无占用行而详情已核准同一实例的映像名，标题、复制内容和附加保护提示同步使用该名称，不再显示临时的 “PID 数字”。已核准的挂起状态即使只有详情也照常显示；没有依据时不推断正在运行。读取详情不等于获得快照或写资格。快照到达后仍按实例核对；已核准的受保护映像名与另一份数据明确冲突时，保留查看，提示刷新核实，不能据此解除保护或保存规则。详情可显示同一实例已读到的信息；能核实系统保护或自身归属时如实提示，否则风险等级或归属显示「未核实」。只有完整投影和同实例核验一致，才按原控制条件判定。无快照期间不为 GPU 兼容读取申请附加权限，迟到的旧详情或异名结果不能覆盖已确认的保护。
- **派生进程的边界**：从已登记的 WebView2 浏览器根向下查完整的同帧子树，不能依赖枚举恰好先父后子或限制两层。只把核鉴进程本身、其 WebView2 树及已核验的传感器工作实例计为自身；用户经核鉴打开的其它普通应用不会仅因父 PID 是宿主就被计进去。遇到断链或本轮无法核实时不猜测名称或跨代补链。
- **Windows 进程保护**：诊断页将「Windows 进程保护」与核鉴风险等级、系统关键状态分开列示。仅在用户检查单一实例时，沿用同一已核验查询句柄读取 [ProcessProtectionLevelInfo](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getprocessinformation)。`isWindowsProtected` 为 `true` 时，检查器仅展示、不提供写操作，GPU 仍允许普通 GET，不申请兼容路径附加权限。明确为 `false` 只说明该类保护未启用，不保证有权限；无 API、拒绝或未知的级别显示未获得及原因，不虚报为非保护，也不据此把所有普通实例锁死。此项不逐进程轮询或试写，既有系统权限、临界校验及其它保护独立生效。

- `readReason` 表示实例查询状态：`ok` 已核验、`access_denied` 被拒、`unverified` 身份未核实、`exited` 已退出或 PID 已复用、`kernel_pseudo` 内核伪进程、`unsupported` 接口不可用、`unknown` 其他失败。仅凭查询创建时间失败不能判定退出。后续查询确认原实例已退出或被复用时，整份详情都不能再用于控制。仅核验成功且临界状态已知时才在检查器提供相应实例控制。
- `readFailures` 仅记录已核验实例中未能读取的字段，以字段名对应 `access_denied`、`unsupported` 或 `unknown`。优先级名称“未知”、亲和掩码零串（没有可展示的有效掩码）、`isCritical`、`isEcoMode`、I/O、内存、动态提升和 CPU Sets 的 null 或缺省均非已确认值；空 CPU Sets 表示确认未绑定。命令行另见 `commandLineDenyReason`，不能将权限不足保证为提权后可读。
- `gpuPrioritySupported` 仅表示本次读到有效档位；`gpuPriorityReason` 为上述查询状态或 `unsupported`（接口不可用）。`gpuPriorityReadOnly` 表示不能提供 GPU 写入口，false 仅表明通过保护资格检查，不承诺系统允许写入。[微软 GET 接口说明](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/d3dkmthk/nf-d3dkmthk-d3dkmtgetprocessschedulingpriorityclass)未保证特定查询权限即可读到档位。普通目标通过实名与保护检查后，如只读 GET 被系统拒绝，显示拒读而非伪造档位；用户显式发起的修改仍须由原写入口重新完整核验，不据缺失值自动恢复或保存。

### 写入中的调度读数

实测发现优先级写入被拒后，档位高亮与右侧读数可能不一致。CPU、I/O、内存和 GPU 四组统一：选中态和复制结果表示最近一次核实的读数，未读到时不猜默认档。请求目标单独标明「应用中」，同组不重复发送；危险档位确认前不算已应用。不拦截查阅、切页或其他组的操作。

普通拒写保留原读数并提示原因；宿主确认进程已退出或 PID 已复用时，旧实例只留带说明的最后读数，不能再发指令或用它保存新规则。成功重新查询实际值，不能把请求参数当作已应用的读数。多组同时提交时，每次成功均能触发对当前实例的最新复查，旧查询不得倒灌。核对完才能按当前实例保存规则。选中其他实例、关闭或回放时不再使用旧请求更新档位、恢复按钮或焦点。检查器原位刷新时保留仍有效的键盘落点；焦点已离开则不回抢。从检查器结束进程后，原行已经消失时返回进程搜索框，不选择相邻行或复用该进程号的新实例。由承载服务跳转则落到服务页的同名查询。

- 同句柄写入已提交却读回失败（如 GPU 的 `READBACK_UNVERIFIED`），以及写命令超时无法断定是否生效，均不是普通拒写。只读复核一次，不重发修改。复核前将受影响项标为「待核实」，不给旧档或请求档选中标记，当前值未知时保留上次读数及其性质；有同句柄核实值时可报告该次实读，不取请求值。复制、按钮、保存规则必须与屏幕上的判定一致。
- 悬停锁序保留的退出行（`grace_exited`）不是仍能刷新的实例。在收到最终退出判据前，停止对此行手动查新和控制；若重新收到同一实例的实时行，恢复按最新证据判断，不把临时缺行记成永久退出。刷新键失效时，键盘焦点留在检查器。
- 同一实例后续刷新超时或拒读，不抹去其他已核实的读数。清楚说明是上次读数及失败原因，保留复制、切页和刷新；不可拿旧值再次控制或保存为当前设置。新的完整回执到来后，恢复各字段实际的可用性；读不到的项仍是未知。不把旧实例的内容带给新选择。首次读取没有旧数据时按失败原因解释。
- GPU 档位以实际回读为准。已知前后两次真实档位且不同，即使系统降低了请求档，仍可恢复原档。没有核实变化、已由外部更改或不允许写入时，不猜测、不自动恢复。同一实例再次读到不同的真实档位时，立即撤下过期的恢复入口，即使随后调回同一档也不复用旧记录。恢复到实时档仍需二次确认。

「立即恢复」与该组档位共用提交状态，不与尚未完成的写入竞争；重绘后恢复一个可用的键盘落点。Watchdog 返回「未找到」也可能是抑制已自行解除，不等于进程已退出；恢复请求结束时只读复核同一实例的 I/O 档位，不再高亮未经核实的旧档。GPU 恢复只在同一实例完成回读后开放，目标为 4 档时仍提示权限要求，目标为 5 档仍须明确确认；取消或 Esc 不发送请求，不丢失恢复记录。

## 1. 铁壁安全护栏与防 TOCTOU 契约
- **拓扑共用判据**：选核控件、检查器、概览快捷保存和规则编辑器共用 `CoreSpecCorePicker.selectionSupport`，只用宿主提供的拓扑判断可操作性。全局逻辑序号 `logicalIndex` 用于旧索引；组内位号 `logicalProcessorIndex` 只与组号组合解释掩码。展示标签可以补齐，CPU Set ID 不得按行号推算。纯估算（CPU Set ID 全零）、数量不完整或组内位重复的拓扑只读；单个进程的无组别掩码还要求拓扑为单组且能覆盖实际掩码。CPU Sets 还需原始 ID 完整唯一。
- **检查器选核与离开**：按[离开前确认](tray-and-lifecycle.md)保护当前检查器未应用的硬亲和性和 CPU Sets 选核。仅进入选核页面、复原或成功应用的相同值不算编辑。迟到的回报只有在 PID 与创建时间均匹配时才能更新该实例的已应用值，不能抹掉后续选择。已核实的退出或复用结论例外：检查、应用或恢复的结果即使在切到别的实例后才到，也要对原身份生效，不抢焦点、不改变新实例，不能再从快览用刚失效的身份打开操作页。关闭确认不执行选核，不跨实例带入掩码。异步应用时，在原按钮内提示「应用中」，保持按钮位置和键盘焦点，不能重复提交。若等候时转去编辑另一格，回报后仍停在编辑的同一组、同一核心或预设，不跳回提交按钮。确认实例结束后，焦点优先落到仍能用的复制按钮。
- **选核身份与回报**：硬掩码按单个可确定的处理器组解释，组不明或跨组时改用 CPU Sets。软选核以宿主提供的正值、全局唯一原生 CPU Set ID 为准，不把不同组的同号线程视为一个核心；只在单组且映射唯一时兼容按逻辑序号读取的旧详情，缺失或冲突时不推测映射。切换标签、刷新详情或应用另一种选核不丢当前草稿。应用只发送点击时该实例的选择，失败或读回不一致保留差异；已提交但未核验的值不标成实测，后续可刷新确认。不把临时草稿保存到磁盘或在恢复窗口时自动执行。
- **保存选核到规则**：概览的“保存为同名永久规则”只取本实例已确认的读数，不夹带未应用选核。选核提交中、未核验、有绑定但无法唯一识别或受限掩码不能确定处理器组时，提示刷新或改用单独选核，不猜测、不静默漏存。核亲和性页单独保存则使用用户当前选择。新建路径规则独立于这些快捷操作。
- **长按确认**：需长按 1.2 秒的结束进程/进程树操作，必须持续停留在同一活动窗口、同一可见控件、同一 PID 与创建时间。失焦、松开、移出、切换目标、关闭抽屉或进入回放均取消，不能在旧控件上完成操作。进度条只在持按期间更新。
- **历史与现场隔离**：回放中抽屉只读，不调用实时检查。退出回放时，须在已返回的当前进程行或独立选中实例中同时核对 PID、有效创建时间后才能恢复实时详情和操作。若只有旧行、退出保留行、同 PID 新实例或身份缺失，收起并提示最新采样未找到该实例；不能用历史读数填充实时动作页，也不据此断定进程已退出。
- **单句柄身份强绑定与 P0 64 位零容差字符串协议（遵循 `delivery.md:118`）**：所有写操作（挂起、恢复、结束、结束进程树、设置亲和性、效率模式、CPU/I/O/内存/GPU 优先级）均须由调用方传入 `(uint pid, long createTime)`。由于 Windows 64 位 `FILETIME`（~`1.34×10^17`，57 bit）与 `>53` 核 `AffinityMask` 会被 JS IEEE-754 binary64（53 bit）强制舍入导致 `PID_REUSED` 误拦截，跨 JS 边界的全部 `CreateTime`（含 `GpuProcessEntry`、`process.select`/`inspect`/`setGpuPriority`、`networkFocus`、`restoreProBalanceNow`、`GovernanceRestraintRecord`、`SuspendedLedgerEntry`、`HandoffStateStore` 与 `ProcessController` 返回）均通过 `Int64StringJsonConverter` 统一输出精确十进制 64 位无损字符串；`Json64BitConverters` 严禁 `GetDouble()` 浮点降级，后端 `GetLong`/`GetULong` 严格整型解析（`GetULong` 同时兼容规范化 `0x` 十六进制与十进制无损字符串）。后端使用**单次合并权限 `OpenProcess`**拿到句柄后，**必须在同一句柄上先调用 `GetProcessTimes` 校验 `CreationTime == expectedCreateTime`**；不匹配立即关闭句柄、在日志记录 `expectedCt / actualCt / diff` 并返回 `PID_REUSED`，绝不先查后关再开。
- **L3 永久不可杀 / 不可挂起护栏与 GPU 优先级 Fail-Closed 保护（后端硬锁，前端不可绕过）**：
  1. 静态硬锁名单：`PID 0`、`PID 4 (System)`、`Registry`、`Memory Compression`、`Secure System`、`smss.exe`、`csrss.exe`、`wininit.exe`、`winlogon.exe`、`services.exe`、`lsass.exe`、`lsaiso.exe`、`fontdrvhost.exe`，以及 **`dwm.exe`**（强杀/重启 `dwm.exe` 会引发 `DXGI_ERROR_DEVICE_REMOVED` 直接崩掉后台 GPU 图形处理大户，故升级为 L3 保护锁，严禁一键重启！）；GPU 优先级控制额外通过 `ProcessClassifier.IsGpuPriorityProtected(pid, name)` 锁定 **`audiodg.exe`**；
  2. **动态内核临界锁、同句柄实名二次核验与 Fail-Closed 模式**：在同一句柄上调用 `kernel32.dll!IsProcessCritical(hProc, out bool isCritical)`，凡 `isCritical == true` 一律拦截返回 `BLOCKED_L3`；全部控制入口统一透传 `bool failClosedOnUnknownCritical = false`（所有自动治理与全部 GPU 优先级写入动作恒传 `true`），Fail-Closed 模式下若 `IsProcessCritical` 调用失败或同句柄 `QueryFullProcessImageNameW` 实名查询失败均立即关闭句柄拒绝操作；GPU 优先级写资格判定与写入入口在单句柄核验 `createTime` 后，**必须在同一句柄上读取 `QueryFullProcessImageNameW` 真实映像名并再次执行 `IsGpuPriorityProtected(pid, actualName)`**（不可读即 Fail-Closed，调用方传入的 `name?` 仅用于日志/UI 展示，严禁采信作为保护判断依据，彻底防伪造 `name?` 绕过 `audiodg.exe` 等保护）；自动治理模式额外在同一句柄校验目标进程同用户 SID、同会话且完整性级别 `<= SECURITY_MANDATORY_MEDIUM_RID (0x2000)`；
  3. **自身保护锁**：通过 `_ownedPidsProvider()` 禁止挂起、结束或改写自身 PID 及本应用派生的全部 `msedgewebview2.exe` 子进程（返回 `BLOCKED_SELF`）。临时控制按当前实例的宿主归属判断，不将“与当前映像同名”替代归属：缺少归属依据的同名行保持只读，明确不是自身的同名行仍须通过 PID、创建时间、临界、风险等校验。按名称保存永久规则仍保护整个核鉴名称；不以离屏标志、PID 数值或路径开例外。
- **权限资格探测与非嵌套线程模拟令牌隔离（`TokenPrivilegeHelper`）**：
  - 通过 `OpenProcessToken` + `GetTokenInformation(TokenElevationType = 18)` + `WindowsPrincipal.IsInRole(Administrator)` 精准区分三态资格：`already_elevated`、`can_elevate_same_user` 与 `standard_user_no_auto_elevate`；
  - **高权特权线程隔离闭环（`RunWithThreadPrivilege<T>(string privilegeName, Func<bool, T> action, BoundedLogger? logger)`，零主令牌污染）**：统一用于 WDDM GPU 优先级 `HIGH(4) / REALTIME(5)`、`SetPriority("realtime")` 与 `SetIoPriority(3)`，向回调显式传入 `bool privilegeAcquired`（保住 `SetPriority("realtime")` 标准权限降级回读语义，并让 `SetGpuPriority(4/5)` 精准映射 `STATUS_PRIVILEGE_NOT_HELD (0xC0000061)` / `PRIVILEGE_NOT_HELD`）。严格执行非嵌套句柄闭环：
    1. 首次探测调用 `OpenThreadToken(GetCurrentThread(), TOKEN_QUERY, openAsSelf: true, out var existing)`；**若探测命中既有线程模拟令牌，须立即 `CloseHandle(existing)` 并拒绝嵌套（绝不调用 `RevertToSelf`）**；
    2. **仅当明确返回 `ERROR_NO_TOKEN (1008)`** 时，才调用 `ImpersonateSelf(SecurityImpersonation)`；其他错误直接拒绝进入且不碰 `RevertToSelf`；
    3. 模拟成功后，再次调用 `OpenThreadToken(GetCurrentThread(), TOKEN_QUERY | TOKEN_ADJUST_PRIVILEGES, openAsSelf: true, out var threadToken)` 获取可调整特权的线程令牌句柄；
    4. 使用 `LookupPrivilegeValueW` 解析特权 LUID 并核验结果，调用 `AdjustTokenPrivileges`（必声明 `SetLastError = true`），**仅当 `ret != false && Marshal.GetLastWin32Error() == 0`（严判非 `ERROR_NOT_ALL_ASSIGNED = 1300`）** 时认定 `privilegeAcquired = true`；
    5. 回调 `action(privilegeAcquired)` 严格同步执行（禁止 `await`、禁止返回未完成 `Task`）；
    6. `finally` 关闭 `threadToken`，且**仅当 `impersonated == true`** 时调用 `RevertToSelf()`（若返回 `false` 立即 `Environment.FailFast`，杜绝高权线程令牌泄漏回线程池）；主进程主令牌在进入前、执行中、退出后的特权集合与启用态保持 100% 一致。
  - 进程以管理员身份启动时按需启用 `SeDebugPrivilege`；每次 `AdjustTokenPrivileges` 均必须同时核对返回值与 `Marshal.GetLastWin32Error() == 0`。
- **L1 可重启壳层（管理员下「先克隆再终止」脱权防泄漏）**：仅 `explorer.exe` 列为 L1。终止 `explorer.exe` 前，若当前为管理员权限，先复用已核验旧 `explorer.exe` 句柄调用 `OpenProcessToken` + `DuplicateTokenEx` 克隆其真实标准权限主令牌；终止后等待系统自动拉起窗口延长至 **`1500ms`**；若需手动补拉起且当前为管理员权限，按需启用 `SeImpersonatePrivilege` 后通过 `CreateProcessWithTokenW` 以克隆的标准令牌脱权启动 `%SystemRoot%\explorer.exe` 并核实新 PID；**严禁以管理员身份启动 `explorer.exe`**，脱权失败时诚实提示用户按 `Ctrl+Shift+Esc` 启动。

## 2. 进程控制动作、命令行受限原因与自然中文文案
- **核验前不可操作**：主表外目标可立即显示已有身份信息及加载状态，但不能临时赋予低风险或允许控制。只有得到 PID 和创建时间一致、包含实际风险和保护状态的进程投影，才进入正常决策。实例消失、读取失败与回放只读各按真实结果呈现。
- **挂起清单的可达性与回读（2.2）**：由顶栏打开。只允许操作当前宿主挂起账本中的已核实实例，按 PID 和创建时间去重；实时表格里可能还有上一帧的挂起标识，不用它覆盖刚刚读回的清单。正在查询或恢复时显示短状态，等候不丢键盘位置、不重复提交；同一时刻只执行一个清单请求的恢复操作，跨收起、再次打开也不重发。恢复完成或部分失败后按需重读清单，只保留仍待处理的进程；拒绝或超时不猜成功，读失败可以手动重试。最后一项消失时收起原清单，焦点退回仍可用的顶栏控件。旧请求不能关掉用户刚打开的其它弹层，不能修改新实例。无轮询，不改变宿主的挂起、恢复、退出及保护策略。
- **挂起 / 恢复、账本拉齐与控制后即时内核态刷新**：调用 `ntdll.dll!NtSuspendProcess` / `NtResumeProcess`（原子挂起整进程）；每次成功挂起原子写入 `%USERPROFILE%\.lixing\corespec\suspended-ledger.json`（先写 `.tmp` 再 `File.Move(..., overwrite: true)`），恢复后移除该项；`SuspendedLedgerStore` 维护内存缓存 + `LastWriteTimeUtc`（空账本 O(1) 零扫描，Layer 2 全量批采顺带调用 `ReconcileAlive(IReadOnlyList<ProcessEntry>)` 完成 O(K) 存活对账，杜绝重复 2MB 进程快照分配与外部退出残留幽灵徽章）；L2 新增 `process.suspendedLedger` IPC 按需返回全量存活挂起账本（`SuspendedLedgerEntry[]`）。正常退出时若账本仍有存活挂起项，自动按 `(pid, createTime)` 恢复并记录日志；崩溃或提权移交（`QUIT_HANDOFF` / `QUIT_HANDOFF_AUTOSTART`）保留存活挂起项由新实例无缝接管。进程控制动作（挂起/恢复/效率模式/优先级/亲和性）完成后立即调用 `SystemTelemetryEngine.RefreshProcessControlState(pid, createTime)` 实测刷新快照态，同时 `ProcessMetadataCache.InspectProcessDetail` 优先实测内核线程 `WaitReason == Suspended` 与 `GetProcessInformation(ProcessPowerThrottling)` 判定真实挂起与效率模式（解决暂停采样态抽屉状态僵死问题）。
- **结束进程 / 结束进程树**：单进程调用 `TerminateProcess`。整树请求先用完整快照核对根身份；在任何子节点操作前，按实际权限在同一根句柄上核验创建时间、实名、关键状态及适用的归属限制。根受保护、不可核验或无权限时整次拒绝，不先影响后代。不提升或放宽权限。按 `child.CreateTime >= parent.CreateTime` 排除早于父进程创建的记录，叶到根逐项复核保护和身份，子节点实名或关键状态无法核实时跳过该节点并记录失败。根在执行前再检关键状态与自身归属。途中发生变化须报告逐项成败，不能把已执行的操作说成原子回滚。
- **CPU 硬亲和性（多处理器组校验）与 CPU Sets（原生 `CpuSetId` 软亲和性）**：硬亲和性通过 `SetProcessAffinityMask`（拒绝 0 掩码，附带 `AffinityGroup`，应用前须先经 `GetProcessGroupAffinity` 核对目标进程组与预期 `AffinityGroup` 一致且 `(mask & systemAffinityMask) == mask`，不一致或多组超单组范围明确拒绝并引导改用 CPU Sets，绝不静默截断或落到 Group 0），执行后回读 `GetProcessAffinityMask` 返回真实生效掩码与 `readbackVerified` 标记（回读失败如实报告）；**CPU Sets 软亲和性**使用 `GetSystemCpuSetInformation` 真实原生 `CpuSetId` 通过 `SetProcessDefaultCpuSets`（权限 `PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_LIMITED_INFORMATION = 0x3000`，空集合传 `null, 0` 清除，回读 `GetProcessDefaultCpuSets` 验证，绝不把逻辑处理器编号当作 `CpuSetId`，并明示硬亲和性优先级高于软 CPU Sets）。
- **WDDM GPU 调度优先级（`InspectGpuPriorityCapability` 与 `SetGpuPriority` 归口 `ProcessController`）**：
  - 写入保持安全门禁 `OpenVerifiedProcess(..., failClosedOnUnknownCritical: true, protectGpu: true)`（校验 `_ownedPidsProvider()`、`IsProcessCritical`、单句柄 64 位 `createTime` 及同句柄 `QueryFullProcessImageNameW` 真实映像名 `IsGpuPriorityProtected`）；
  - **保守单句柄掩码与 `NTSTATUS` 契约**：通用查询仅请求 `PROCESS_QUERY_INFORMATION (0x0400)` 或更窄的查询权限，拒读时展示实际限制。GPU GET 仅允许下列例外；写+同句柄回读使用 `PROCESS_SET_INFORMATION | PROCESS_QUERY_INFORMATION (0x0600)`，全程单句柄（**严禁调用失败后换第二句柄重开续写**）；`D3DKMTGetProcessSchedulingPriorityClass` / `D3DKMTSetProcessSchedulingPriorityClass` 严格按 **`NTSTATUS`** 判定（`0 = STATUS_SUCCESS`、`0xC0000061 = STATUS_PRIVILEGE_NOT_HELD`、`0xC0000022 = STATUS_ACCESS_DENIED`），严禁当作 `BOOL`/`GetLastError()`；
  - 支持 6 档原生值（`0=空闲 / 1=低于正常 / 2=正常 / 3=高于正常 / 4=高 / 5=实时`），其中 `4/5` 经 `TokenPrivilegeHelper.RunWithThreadPrivilege<T>("SeIncreaseBasePriorityPrivilege", ...)` 线程隔离执行；返回 `{ pid, requestedPriority, previousPriority, priority, readbackVerified, downgraded, ntStatus }`，严格区分四态（支持成功 / 系统降级不冒充成功 / 系统拒绝原状不变 / 回读失败报 `READBACK_UNVERIFIED`），错误码统一冻结为 `BLOCKED_SELF` / `BLOCKED_L3` / `BLOCKED_PROTECTED` / `PRIVILEGE_NOT_HELD` / `PID_REUSED` / `PROCESS_NOT_FOUND` / `ACCESS_DENIED` / `INVALID_GPU_PRIORITY` / `READBACK_UNVERIFIED` / `UNSUPPORTED`。
  - **只读与能力边界**：本机普通令牌实测，单用查询掩码的 GET 可能返回 `STATUS_ACCESS_DENIED`，不能据此把可读项目或普通目标的旧能力一律取消。当前核鉴进程仅可用已持有的自身伪句柄，须先复核 PID、创建时间；不借用于同名进程或 WebView2 子进程。结果永远只读。普通进程和受保护进程先取最小查询路径，后者（含自身派生、系统关键、临界不明、静态保护、无法确认身份）不申请任何附加权限。身份失败或已退出时不重复打开。
  - **仅普通目标的 GPU GET 兼容分支**：只在完整查询 `0x0400` 已获准、单独 GET 明确报 `0xC0000022`，且核实目标为同用户、同会话、普通或更低完整性、L0、非临界、非自身、实名可验证时，先关查询句柄，再沿用 2.1.1 的精确 `0x0600` 掩码。该掩码含设置权限，因此仅限本次检查且必须在新句柄重核身份、归属、临界状态、实名与用户资格后只调用一次 GET；不设置、不提权、不复用作写入、不连续重试。降级查询、L1/L2 及受保护目标不走此路径。本项不影响原本可用的独立显式写入及其二次核验。隔离验收仅允许本应用与绑定 Job 的指定测试替身，记录掩码、读数和拒绝原因，禁止对真实进程做兼容路径试验。
  - **永久规则 GPU 优先级硬锁**：全入口硬锁 `0..3`，`4/5` 仅限当前实例手动调控且 `5` 须前端二次确认。
- **I/O 优先级、内存优先级、动态优先级提升与工作集修剪**：
  - **I/O 优先级**：`NtSetInformationProcess(ProcessIoPriority = 33)`（4 字节 `int`：`0=极低 / 1=低 / 2=正常 / 3=高`，严格拒绝 `4=Critical`；设 `3=高` 走 `RunWithThreadPrivilege<T>("SeIncreaseBasePriorityPrivilege", ...)`，注：WDK 将 `IoPriorityHigh=3` 标为系统保留，实测按四态如实汇报降级/拒绝），执行后经 `NtQueryInformationProcess(33)` 回读验证；
  - **内存优先级**：`SetProcessInformation(ProcessMemoryPriority = 0)`（4 字节 `uint`：`1..5`，`5=正常`），执行后经 `GetProcessInformation(0)` 回读验证；
  - **动态优先级提升（Priority Boost）**：`SetProcessPriorityBoost(hProc, disableBoost)`（显式处理反向布尔语义：`disabled=true` 表示禁用动态提升），执行后经 `GetProcessPriorityBoost` 回读验证；
  - **工作集修剪（Trim Working Set）**：合并权限 `PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA (0x1100)` 调用 `K32EmptyWorkingSet`（失败回退 `SetProcessWorkingSetSizeEx(-1, -1, 0)`）；
  - **受控脱权无焦启动（`TryAcquireVerifiedMediumToken` + `LaunchDeElevatedNoFocus`）**：供保活与看门狗重启使用；在管理员态先校验同会话 `explorer.exe` 主令牌三要素（User SID == 当前用户 SID、SessionId == 当前会话 ID、`TokenIntegrityLevel == 0x2000` Medium IL）并按需启用 `SeImpersonatePrivilege`，确认绝对路径存在且无重解析点（`HasReparsePointInPath == false`）后经 `CreateProcessWithTokenW` + `SW_SHOWNOACTIVATE` 启动，令牌预检失败即 Fail-Closed 拒绝。
- **效率模式**：与 Win11 任务管理器对齐，联合设置 `SetProcessInformation(ProcessPowerThrottling = 4, ControlMask=1, StateMask=1/0)` 与 `SetPriorityClass(IDLE / NORMAL)`；回读 `GetProcessInformation` 遇已知平台 `ERROR_INVALID_PARAMETER (0x57)` 时按已受理并结合优先级回读汇报，不误报失败。
- **优先级**：`SetPriorityClass` 执行后必调 `GetPriorityClass` 回读真实生效值（防止权限受限申请「实时」被内核静默降级却误报成功）。
- **打开文件位置（逗号路径免疫）**：优先在独立 STA 线程（显式 `CoInitializeEx(COINIT_APARTMENTTHREADED)` / `CoUninitialize()`）调用 `ILCreateFromPathW` + `SHOpenFolderAndSelectItems` + `ILFree`；失败校验不含 `"` 与控制字符后用 `explorer.exe` 参数 `/select,"<path>"` 回退；管理员下遇到标准会话映射的网络盘符不存在时给出清晰自然中文提示。
- **结构化命令行受限原因与去黑话**：`ProcessDetailInfo` 提供 `CommandLineDenyReason`（`"none" | "kernel_pseudo" | "exited" | "access_denied"`）；全部面向用户的操作结果与失败提示使用自然中文（保留错误码于 `ErrorCode`/`Win32Error` 及日志，不向界面暴露底层内部术语）。

## 3. 全景启动项、Windows 服务与三态互斥开机自启
- **启动项与服务原生元数据及数字签名校验（`FileTrustReader` + `StartupManager` + `ServiceManager`）**：
  - **原生 `WinVerifyTrust` 验签与间接字符串解析（`FileTrustReader`）**：仅在进入启动/服务页或主动刷新时后台异步执行，绝不执行或加载目标二进制，按 `(规范路径, LastWriteUtc, Length)` 或当次列表加载去重缓存。调用 `WinVerifyTrust(WTD_CHOICE_FILE | WTD_UI_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL)`，**严格判定返回值 `LONG == 0`（严禁使用 `SUCCEEDED()`）**，配对调用 `WTD_STATEACTION_VERIFY` 与 `WTD_STATEACTION_CLOSE` 释放句柄；诚实输出四态（`验证有效` / `未检出嵌入签名`（中性，不误标恶意）/ `签名无效` / `无法验证`）；本地化间接资源串统一通过 `SHLoadIndirectString` 解析；
  - **启动项（`StartupItemEntry`）**：读取 `当前用户` / `所有用户` 注册表 `Run`（含 32 位兼容分支）与用户/公共 `Startup` 文件夹；启停状态严格读写 Windows 原生 `Explorer\StartupApproved\Run` / `StartupFolder` 的 **12 字节二进制标志**（启用 = `02 00 00 00` + 8×`00`；禁用 = `03 00 00 00` + 8 字节当前 UTC `FILETIME`），100% 可逆不删原键；向后兼容扩展 `ExecutablePath`（含命令行引号与环境变量展开）、`FileDescription`、`Publisher`、`FileExists`（三态 `bool?`）、`DisabledAtUtc`、`SignatureStatus`、`SignatureTarget`；非管理员修改系统级启动项返回 `ELEVATION_REQUIRED`。支持 `startup.openLocation` 安全解析路径后调用 `explorer.exe /select,"..."`，严禁向 `Process.Start` 透传原始命令行；
  - **服务治理（`WindowsServiceEntry`）**：通过 SCM `EnumServicesStatusEx`（x64 步长 56 字节）关联宿主 `svchost.exe` PID，并经 `QueryServiceConfigW` / `QueryServiceConfig2W(SERVICE_CONFIG_DESCRIPTION)`（`SERVICE_QUERY_CONFIG`）与注册表 `Parameters\ServiceDll` 向后兼容扩展 `StartType`（区分 `自动` / `自动（延迟启动）` / `手动` / `禁用` / `引导` / `系统`）、`Account`、`Description`、`ImagePath`、`ServiceDll`、`SignatureStatus`、`SignatureTarget`（明确区分 `宿主 EXE` vs `服务 DLL`）。**红线：`svchost` 托管服务的 `ServiceDll` 不可读或缺失时，严禁回退借用 `svchost.exe` 的签名冒充服务本身已验证**；内置关键服务防误停名单（`RpcSs`、`DcomLaunch`、`LSM`、`BFE`、`WinDefend`、`EventLog` 等）；支持 `service.restart` 经 `ServiceManager.RestartService(name)` 先停后启带 8s 有界等待并严守关键服务护栏；启动/停止/重启无权时返回 `ELEVATION_REQUIRED`。
- **自身三态互斥开机自启（遵循 `delivery.md:141`，初始默认 `off`）**：
  - **同一实例只处理一笔变更**：托盘与设置页共用一个 `AutoStartManager`。在分派后台操作前占用写入权，覆盖模式校验、权限确认、变更与回读。重复请求返回 `AUTOSTART_BUSY`，不排队、不触发第二次确认、不把中间态当作最终结果推送。正常、失败、取消及异常均释放写入权；查询状态不等待写锁。此约束只协调本应用内的写入，不锁定外部系统设置。
  - 唯一三态：`AutoStartMode ∈ { "off", "standard", "elevated" }`，任何时刻最多存在一条有效通道：
    - `standard`：写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 值 `CoreSpec = "\"<Environment.ProcessPath>\" --minimized"`；
    - `elevated`（管理员权限免确认静默自启）：基于零外部依赖的 Windows Task Scheduler 2.0 COM（`Schedule.Service`，经严格连续 vtable 或 `InterfaceIsIDispatch + [DispId]` 声明，`Marshal.FinalReleaseComObject` 释放 RCW，禁调 `schtasks.exe`）。在目录 `\Lixing`（强制调用 `SetSecurityDescriptor("D:PAI(A;CI;FA;;;SY)(A;CI;FA;;;BA)(A;CI;FR;;;AU)", 0)` 防低权预建投毒）下注册当前用户 SID 隔离任务 `\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>`；任务 SDDL `D:PAI(A;;FA;;;SY)(A;;FA;;;BA)(A;;FR;;;<OwnerUserSid>)` 配合 `flags = 0x16 (TASK_CREATE_OR_UPDATE | TASK_DONT_ADD_PRINCIPAL_ACE)` 禁授非管理员 `FX/FW`；XML 1.2 硬参数：`LogonTrigger`（`<Enabled>true</Enabled>` 后接 `<UserId>`）、`InteractiveToken`、`HighestAvailable`、`ExecutionTimeLimit=PT0S`、`DisallowStartIfOnBatteries=false`、`StopIfGoingOnBatteries=false`、`MultipleInstancesPolicy=IgnoreNew`、`AllowHardTerminate=false`、`AllowStartOnDemand=false`、`Priority=4`、`<Arguments>--minimized --autostart-elevated</Arguments>`；
  - **严格互斥切换顺序与 `--task-op` 静默通道**：
    - `standard → elevated` 先注册并回读计划任务成功后再删除 `HKCU\Run`（失败诚实报 `HasConflict = true`）；`elevated → standard` 先删除计划任务成功（取消确认则中止，绝不造双启）后再写 `HKCU\Run`；`any → off` 双源清理并回读；
    - 中权变更统一在 `Task.Run` 后台调用自身无窗 `--task-op={install-elevated-autostart|remove-elevated-autostart} --expected-sid=<sid> --result-file="<tmpJson>"`（绝不接受外部 `--exe-path`、首行跨账户拦截返回 `21`、严格校验证明文件正则 `^taskop-[0-9a-f]{32}\.json$` 与路径无重解析点、`FileMode.CreateNew` 写入即退）；
    - 向前端统一提供脱敏 DTO `AutoStartStatusDto`（不暴露注册命令行，含 `Mode`/`PathMatches`/`RegisteredFileExists`/`RegisteredDirHint`/`HasConflict`/`IsInUserWritableDir`/`IsVolatileTempLocation`/`ElevatedSupported`），便携路径失配不静默覆盖，可写/临时目录仅温和提醒。
  - **卸载清理（`--uninstall`）**：双清 `HKCU\Run`、计划任务 `\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>`（支持 `--no-uac`）与双套 WebView2 缓存，保留用户配置目录。
