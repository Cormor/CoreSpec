# 进程持续治理引擎、持久化规则、ProBalance 与动作审计契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Control/ProcessGovernanceEngine.cs`、`GovernanceRuleMatcher.cs`、`GovernanceRuleArbiter.cs`、`PowerPlanManager.cs`、`GovernanceStore.cs`、`GovernanceRecoveryLedger.cs`、`GovernanceActionLog.cs`
>
> 本文档定义 CoreSpec v2.0 对标 Process Lasso Pro 的**持续自动治理引擎**契约；单步手动进程控制、L3 护栏与开机自启边界见 [process-control-and-governance.md](process-control-and-governance.md)。

## 2.2 · 从进程生成规则

右键菜单和抽屉的按实例操作，要在使用时重新核对原 PID、创建时间、当前保护状态和[实例结束证据](process-control-and-governance.md)。菜单停留期间，原行已退出、同一 PID 被其他实例取代，不能再提交曾打开的确认项、同名永久规则或带旧目标的新建入口。菜单操作缺少可核对的原行时提示重新选取，不把过滤脱榜说成退出。治理页手动新建、编辑规则无需运行中的进程；独立编辑器不因后续遥测而丢弃草稿。

## 1. 架构分层、默认低自耗与跨权限信任边界

**规则预览与保存同口径（2.2）**：从检查器按路径或名称带入、新建、修改已存规则，目标匹配和动作选择都要触发重新判断。以当前输入为准，包含正常档在内的任意 GPU 档位都要检查其额外保护。指定 `audiodg.exe` 时，选中 GPU 档位须说明这一项受保护并阻止提交；改为不设置 GPU 或换目标后解除该项限制，其他保护仍生效。保留已填字段与焦点，不能把系统音频进程的 GPU 限制扩展到全部动作。通配规则与具体实例的适用范围按存储层和执行层各自的判据展示；已存但被判定不得启用的规则保留编辑、更换目标和删除入口，启用控件说明具体原因；有效豁免不受额外限制。界面不替代宿主核验。

**治理草稿与关窗**：为避免收到真实改动后在别页关窗丢稿，按[离开前确认](tray-and-lifecycle.md)保护三张引擎卡与永久规则、限流、看门狗表单。引擎使用待应用的字段差异，表单以打开时的语义初值为准，含匹配方式、路径、优先级及处理器选择。迟到的自动补路径不是输入；仅打开、未改、恢复原值、展开/收起命中清单、运行「演练影响」或操作「离线路径试匹配演练」均不视为草稿。提交失败继续保护，成功和明确点击「取消」后清除；当存在未保存修改时，按 `Esc`（无更上层浮层）或从外部入口切换打开另一条规则编辑须弹出 C29 确认框（默认焦点在「继续编辑」，提供「继续编辑 / 舍弃修改」），切至其他治理子页时在顶栏展示「有未保存的规则草稿 · 返回继续编辑」非阻断横幅。确认关窗不得调用保存、应用或进程控制。

**高级掩码**：仅在硬亲和性模式下采用输入框中正在编辑的掩码。十六进制前导零、大小写和等价十进制写法不构成修改。空值、零、超出 64 位、非数字或含当前处理器组未列出的位时，保留输入，提示纠正，不得保存上次有效掩码或静默丢弃部分位。用户重新点选有效核心可替代该输入；切换「不限制」或 CPU Sets 后，隐藏的掩码不参与保存、校验和草稿判定。

**高级区展开与纠错**：按[主控台披露与定位约定](main-console-and-viz.md)统一使用 C03。编辑器初始收起，用非提交按钮承载标题与处理器组提示，点击、Enter 或空格展开后同时看得到标题和输入框，Tab 可进入输入，减弱动效时直接落位。收起不丢弃硬亲和性草稿，也不算修改。手输有误时保留原文，输入框关联就地提示；若收起后提交仍有误，重新展开并把焦点送回输入框。普通读取、关窗检查和切换模式不触发纠错跳转。取消、保存成功或重建编辑器时释放披露实例，不让旧动效或定位影响后续操作。

- **默认关闭保卫 Tier-0 极省红线**：首次安装或默认配置下 `GovernanceConfig.MasterEnabled = false`，`SystemTelemetryEngine` 保持原 Tier-0 零全进程遍历（`--self-bench=35` 实测 `< 0.10% CPU`、真实私有工作集 `< 45 MB`、`0` WebView2、`gdiDelta == 0 && userDelta == 0`）。用户启用治理后，与 `SystemTelemetryEngine` 共享单次 `NtQuerySystemInformation(5)` 快照（Tier-0 后台治理节拍 `2000ms`），零 WebView2 唤醒、零 GPU 占用。
- **锁外不可变快照 + 单写者异步队列**：`SystemTelemetryEngine` 在释放 `_sampleLock` 与 `_procScanLock` 之后才触发 `GovernanceSnapshotCaptured(GovernanceInputSnapshot)`；`ProcessGovernanceEngine` 通过 `Channel.CreateBounded<GovernanceInputSnapshot>(capacity: 1, DropOldest, SingleReader: true)` 异步消费，仅接受 `Seq > _lastSeq && IsCompleteProcessScan && (clockMs - TimestampMs <= 5000)` 的有序完整帧；遇帧断档 `> 5000ms` 自动重置持续计时器，杜绝休眠唤醒或截断快照导致的误判。
- **自动治理目标边界（2.4.0 起覆盖同用户管理员进程，2.7.0 新增按规则 Opt-In【强制启用 `ForceScope`】）**：
  - 配置文件 `%USERPROFILE%\.lixing\corespec\governance.json` 与恢复账本 `%LOCALAPPDATA%\Lixing\CoreSpec\governance-recovery.json` 在保存与加载两阶段均校验 `HasReparsePointInPath == false` 并全量重验合法性；
  - 由用户可写配置文件/恢复账本驱动的**全部自动治理与崩溃恢复动作**均在执行端强制开启 `failClosedOnUnknownCritical = true` 与三要素目标边界核验（在同一已核验句柄校验：① `TokenUser` SID == 当前用户 SID；② `ProcessIdToSessionId` == 当前会话 ID；③ `TokenIntegrityLevel <= SECURITY_MANDATORY_HIGH_RID (0x3000)`）。即**同一用户、同一会话中以管理员身份运行的程序也在治理范围内**（甲方 2026-12-16 决定：让以管理员运行的游戏按规则用 P 核）；默认规则下，其他用户、其他会话（含会话 0 服务）、SYSTEM 及以上完整性仍一律拒绝。核鉴未以管理员运行时系统不允许写入管理员或跨账户/系统进程，这类目标记 `SCOPE_NEEDS_ADMIN` 一次后跳过。
  - **强制启用（`ProcessRule.ForceScope`，仅限永久规则，2.7.0，甲方 2026-12-19 拍板）**：
    - 允许用户对指定**非全量兜底**的永久规则显式开启 `ForceScope = true`，放开该规则自身对**其他用户、其他会话及 SYSTEM 及以上完整性**目标的治理能力，覆盖**全部永久规则动作**（含禁止运行、结束、挂起、保活、实例上限、多实例均衡、性能模式与全部调度动作）；限流、看门狗及普通规则（`ForceScope == false`）边界保持不变，**严禁搭便车越界**。
    - **全量兜底硬禁**：`*` / `*.*` / `**` / `**.*` 等通配兜底、`path_glob` 全量兜底（`*` / `**` / `*.*` / `*/*` / `**/*`）、`regex` 全量兜底（`.*` / `.+` 等）在存储与界面双层禁止开启 `ForceScope`；`AreQuarantinedFieldsUnchanged` 同步比对 `ForceScope` 以确保取消勾选后可解除隔离。
    - **永久硬锁与脱权边界不变**：即使开启 `ForceScope`，仍 100% 强制校验 `PID > 4`、`expectedCreateTime > 0` 与同句柄创建时间、`IsProcessCritical`（Fail-Closed）、静态 L3（含 `dwm.exe` 等）、`explorer.exe`（L1）、`GovernanceStore.IsProtectedName`、核鉴自身及 WebView2 子进程树；`audiodg.exe` 仍硬锁 GPU 优先级（`0..3`）；`KeepRunning`/`restart` 仍只借用标准 Medium 令牌，跨作用域目标执行 `restart` 拒绝并返回 `RESTART_ELEVATED`（不结束进程）。
    - **零搭便车隔离（`Candidate.PathFromForce`）**：`Resolve()` 仅在常规路径为空且存在匹配强制规则（或须验证高优路径类白名单规则防低优强制 `name/wildcard` 规则误杀）时以 `allowCrossScope: true` 查询核验路径并置 `PathFromForce = true`。`MaxInstances`/`InstanceBalance`/`PerformanceMode` 仅允许 `r.ForceScope == true` 的规则消费 `PathFromForce` 路径；路径类 `Watchdog`（含 `instance_count` 与 `log`）与 `CpuLimiter` 严禁消费 `PathFromForce` 路径；`StartFast` 仅在赢家规则自身 `ForceScope == true` 时放行强制探测结果。
    - **跨规则脱离回退与错误分流**：`Target.AppliedWithForceScope` 记录硬亲和/CPU Sets 是否经强制作用域施加；当用户关闭 `ForceScope`（`true → false`）、切换至普通规则或删除规则时，`ReloadConfig` 使用 `t.AppliedWithForceScope` 探测并条件恢复默认亲和/清除默认 CPU Sets。未提权核鉴执行跨作用域写入时稳定返回 `SCOPE_NEEDS_ADMIN`（提示需以管理员运行，不伪报部分生效或反复刷失败）；已提权遇内核保护剥离写权限时，`ban`/`excess` 返回 `ACCESS_DENIED` 后按 `SCOPE_DENIED` 走 10 分钟静默重探并细化提示「强制启用仍被系统拒绝访问（可能受内核保护）」。
    - **UI 入口与安全派生**：永久规则编辑器提供「强制启用」开关及风险提示（全量兜底自动禁用并取消）；规则表摘要展示「强制启用」徽标；`governance.dryRun` 对启用 `ForceScope` 的候选规则追加风险提示；在非回放、非只读保护的永久规则展开实例清单中，对 `skipped_scope` 且属 `SCOPE_OTHER_USER / SCOPE_OTHER_SESSION / SCOPE_ELEVATED / SCOPE_DENIED` 的非受保护实例提供「强制启用」按钮（已开启时显示禁用态「已强制启用」）。宽泛规则点击弹出 `.portal-menu.gov-menu` 确认框（防实时观测撕裂），优先提供「仅为此路径置顶强制规则」（新规则剥离 `id`/隔离字段、不匹配时清零 `keepRunning`/`keepRunningPath`、`audiodg.exe` 自动清空 `gpuPriority` 并告知），非全量兜底规则另可选「对整条规则强制启用」。
  - **风险告知（界面永久规则区有简短声明）**：规则文件和账本位于用户目录，普通权限程序改写它们，同样能让以管理员运行的核鉴对你的管理员进程（开启强制启用的规则可含其他用户/SYSTEM 进程）调整调度、结束或挂起；对带内核反作弊的游戏或系统服务施加规则的后果由用户自行判断。
  - 仍保留的正确性约束：降权启动令牌（KeepRunning、看门狗重启拉起）只选取**恰为 Medium** 的同用户令牌，绝不借用管理员令牌；看门狗「重启」遇到完整性高于 Medium 的目标时**不结束进程**，记 `RESTART_ELEVATED`（无法以原权限重启）；核鉴自身映像及其 WebView2 子进程树（按父进程链与创建时间判定）不受任何规则作用。
  - 手动在提权 L2 界面中点击的即时控制仍遵循用户交互权限模型，不受上述自动配置边界限制。

## 2. 持久化进程规则（Always Rules）与跨规则互斥仲裁

- **查找与编辑**：永久、限流、看门狗规则的编辑器可见时，Ctrl+F（非输入区也可用 /）定位当前目标进程框，不全选已有路径，不改变规则类型、草稿或子页。日志页始终定位日志搜索；其他非编辑视图进入永久规则列表搜索。如果返回永久规则页后恢复了未提交的编辑，焦点跟随实际可见的目标进程框。

- **编辑已有选核**：未更改选核或改回原值时，原样保留 `cpuSetMode / cpuSetIds / cpuSetIndices / affinityMask / affinityGroup`；调整优先级等操作不能把动态 P/E 核规则固化。按引擎语义预览：`none` 忽略残留 ID，P/E 按簇，`custom` 优先原生 ID、无 ID 时按全局 LogicalIndex（不是组内位）匹配。改选具体软核后才改为固定 ID。
- **不能完整显示时**：旧选核跨设备缺失、组不明、位或 ID 无法完整对应，或软硬两种规则同时生效时，显示原因并默认「保留原设置」，不可把局部交集当成原值；仅主动改选有效新方案或「不限制」才整体替换。只从宿主提供的真实拓扑生成写入目标，不用采样序号猜 CPU Set ID；缺失映射只限制对应模式。宿主降级为所有 ID 为 0 的合成拓扑时，组与位也无法核实，只可保留或取消限制。硬掩码清空后重输沿用当前组，多组机器不能擅自改到组 0。

- 通过进程入口打开编辑器时，目标输入框获得焦点，匹配方式、命中预览和保存操作一并可见，不让顶部固定操作栏遮住新建表单。
- **从具体进程新建**：总览右键的永久规则、CPU 限流和看门狗，以及检查器的「按路径新建…」，均从「仅此路径」开始。只采用原行、同实例检查详情或本次完整采样中 PID 与完整十进制创建时间同时一致的本地 .exe 路径。即使路径列隐藏，也不按名称或仅按 PID 补齐。缺少可用路径、原实例退出或 PID 已复用时，若没有已知路径就留空，说明可浏览文件或主动改选「同名程序」；空目标不提交。异步结果不得改写用户输入、清空、输入法组词、选择或匹配方式，切换草稿不得沿用旧回复。
- **按名称快捷保存**：右键的固定、豁免、性能模式和禁止运行，以及检查器中保存配置、CPU Sets 和硬掩码的按钮，都明确是对所有目录中的同名程序生效；它们沿用既有同名规则合并及冲突检查。仅需一个安装位置时使用「按路径新建…」，不会因隐藏路径列而扩大作用范围。
- **规则优先级与排序（2.6.6 纯「命中即停」）**：同一进程命中多条已启用且非隔离的永久进程规则时，以 `governance.json` 中 `rules` 数组顺序为优先级，**命中第 1 条后整条生效并立即停止**（纯 First-Match Wins，不再向后匹配或叠加任何后续永久规则，包括调度设置及 `Disallowed` / `MaxInstances` / `PerformanceMode` / `ExcludeFromProBalance` / `KeepRunning`）；排在其后的同进程永久规则统一归为 `shadowed`（标注 `被 #R 遮蔽`）。未配置任何调度或策略字段的规则即正式的**白名单（不调整）**规则（命中即停，保持进程原样不碰，不触发空规则告警）。`CPU Limiter` 与 `Watchdog` 位于独立列表，维持各自独立评估，不受永久规则顺序影响。治理页「永久规则」表首列「优先级」显示序号，支持**拖动整行**调整，并提供 `↑`/`↓` 按钮作键盘与读屏等价入口。仅在无搜索词且按「优先级」升序时可拖动，否则提示先清空搜索/恢复排序；是否可拖动只由视图条件决定，保存回执引起的重绘不得因「提交中」状态让整表失去拖动能力，提交中仅在开始拖动时拦截；拖动中以插入线标示落点。前端提交 `governance.reorderRules { ids: [...] }`（完整 id 序列），宿主要求序列与当前规则集合恰好一致，否则返回「规则已变化」且不写入；成功后单次原子保存并重判生效。**新建规则插入位置与遮蔽提醒（2.5.0）**：新建非全量兜底通配（非 `*`/`*.*`）的永久规则时，若列表尾部存在全量兜底通配规则，自动插入首个尾部兜底规则之前（编辑保持原位）；永久规则表与编辑器实时静态检测被上方已启用规则遮蔽的情形，并在规则内容区给出遮蔽提示与一键「移至上方」（保持第二列 `pattern` 文本纯净）。
- **匹配方式与统一路径匹配引擎（`GovernanceRuleMatcher`，2.6.0 升级，2.6.5 支持单规则多匹配 `ExtraMatches`）**：支持 6 种匹配模式（覆盖永久规则、限流与看门狗）：`规范完整绝对路径 (path)`、`目录下程序 (dir)`、`部分路径/通配 (path_glob)`、`路径正则 (regex)`、`精确进程名 (name)`、`名称通配 (wildcard)`（默认均忽略大小写）。**单规则多匹配**：每条规则保留 `MatchMode` + `Pattern` 作为主匹配（第 0 条），可选追加 `ExtraMatches`（上限 `31` 条，总计 ≤ `32` 条），按 OR 语义合并匹配；`CompiledRule.Conditions` 统一承载全部条件，粗筛集合、50ms 单帧 `FrameRegexBudget` 与罪魁熔断、静态遮蔽、全量兜底检测（任意一条兜底即禁止开启 `ForceScope`）、受保护进程与 `audiodg.exe` GPU 锁校验、`KeepRunningPath` 保存期校验、隔离规则 `AreQuarantinedFieldsUnchanged` 比对以及 `PathFromForce` 零搭便车守卫（`Evaluate` 对 `ForceScope || IsWhitelistRule` 规则放行核验路径，其余规则与限流/看门狗传 `allowPath: !pathFromForce`）均覆盖全部条件；`MaxInstances` / `InstanceBalance` / `Watchdog(instance_count)` 天然按规则维度聚合多匹配实例。后端 `GovernanceRuleMatcher` 为唯一权威匹配实现：
  - **单一正斜杠路径归一化**：所有路径类模式在匹配前统一将目标路径去除 `\\?\` / `\??\` 前缀、将 `\` 转为 `/`、合并连续 `/` 形成单一规范串（严禁双路径 OR 匹配防负向前瞻绕过）；空路径进程永不命中任何路径类模式。
  - `dir` 要求本地盘符完整绝对目录（禁 UNC、禁盘符后冒号、禁通配符），按目录边界前缀匹配（根目录保留尾 `\`，子目录补 `\` 防 `D:\Games` 误匹 `D:\Games2`）；主机提供防重入 `dialog.pickFolder`。
  - **`path_glob`（部分路径 / 路径通配）**：输入自动归一化 `\` → `/` 并合并多余 `/`；**不含 `*`/`?` 时**对规范路径做不区分大小写子串包含匹配（可跨盘符匹配任意目录或文件片段，如 `SteamLibrary\steamapps\common`）；**含 `*`/`?` 时**若以盘符（`^[a-z]:/`）或 `*` 开头则整串线性 `O(N+M)` 通配匹配，否则**仅在前部自动补 `*`**（绝不擅自在尾部补 `*`，防止 `*.exe` 或 `Games/*/app.exe` 误匹 `.bak` 或子目录），天然免疫 ReDoS。
  - **`regex`（路径正则）与 .NET 6 四层防 ReDoS 硬护栏**：基于 .NET 6 `Regex`（`IgnoreCase | CultureInvariant`，支持内联 `(?-i)`、`(?n)`、原子组 `(?>...)` 等标准 .NET 语法）对规范正斜杠路径匹配，统一返回基于规范路径 UTF-16 索引的 `matchSpan: [start, length]`：① **L1 静态预检**：非空、禁控制字符、长度 `<= 256`（`path_glob <= 260` 且禁双引号 `"`）、语法解析校验并拒绝嵌套量词分组（含非捕获 `(?:...)` / 内联标志 `(?i:...)` 下的 `(.+)+`、`(\w*)*`、`(a|aa)+`）与超大显式重复（`> 200`）；② **L2 预编译只读快照（`CompiledGovernanceRuleSet`）**：加载/重载时一次性编译全部启用且未隔离正则，附 `20ms` 硬超时；③ **L3 运行态超时熔断**：捕获 `RegexMatchTimeoutException` 视为不匹配，单帧全正则累计 `50ms` 预算覆盖两阶段粗筛与精配全流程；预算耗尽仅跳过本帧剩余正则，**只对自身连续超时 `>= 3` 次或自身累计超预算的罪魁规则触发 `REGEX_TIMEOUT_TRIPPED` 熔断（严禁连坐无辜规则）**，写 `1` 条 `SKIPPED` 审计日志并标示“修改保存后恢复”；④ **L4 两阶段低开销路径核验**：`NeedsPath()` 对 `path_glob` / `regex` 先用缓存 `proc.ExePath` 零句柄粗筛（同受帧正则预算约束），并将启用且基于路径的 `KeepRunning` 规则的 `Path.GetFileName(KeepRunningPath)` 纳入粗筛必查集合（防止异目录同名进程因跳过路径核验导致 `KeepRunning` 误判目标仍存活而漏拉起），仅对粗筛命中、必查同名或路径缺失的 `Eligible` 进程调 `TryQueryVerifiedExePath` 单句柄二次核验；同步贯通 `KeepRunning` 路径校验与存活检测（统一 `RequiresPath`，保存校验遇坏规则/超时 Fail-Closed，**存活判定遇 `RegexMatchTimeoutException` 按 Fail-Closed 视为无法确认已退出、跳过本次拉起不重复启动**）、全量兜底识别（含 `path_glob` 的 `*`/`**` 与 `regex` 的 `.*`/`^.*$`/`.+`/`^.+$`）、静态 GPU 保护复核与 `FormatRuleTag` 安全短标签（规避 `GovernanceActionLog` 全部 5 项脱敏触发词：`.exe `、`"`、` --`、`:\`、`commandline`）。
  - **后端权威即时校验与离线试匹配演练（`governance.testPattern`）**：单次预算 `<= 100ms`（`samplePaths` 上限 20 行、单行 `<= 512` 字符），返回权威语法校验、反斜杠纠偏提醒（按后继是否 ASCII 字母区分 Windows 目录分隔符如 `\Steam\` 与正则类转义如 `\s+`）、实时命中分组与 `matchSpan`、以及离线测试路径逐行命中结果；连宿主运行时 `regex` 语法校验以 `.NET` 后端为唯一权威（前端不得以 V8 `RegExp` 拒掉合法 .NET 语法）；回放态仍可用离线演练与语法校验。编辑器中用户处于 `path_glob`/`regex` 模式时，输入 `*`/`?` 禁止自动抢切为 `wildcard`。
- **规则优先级插入锚点（`insertBeforeRuleId`，2.6.0）**：`governance.upsertRule` 支持可选字段 `insertBeforeRuleId`（仅限永久规则），在串行写锁内将新规则原子插入至目标规则正上方（用于从宽泛规则命中实例一键派生精准路径规则或置顶白名单）；未指定或锚点不存在时自动回落既有插入规则（非全量兜底插在尾部兜底规则之前）。
- **统一多规则裁决器（`GovernanceRuleArbiter`）、即时重算与跨规则安全回退（2.6.0 / 2.6.7 纯命中即停）**：
  - **真实 1-based Rank 与纯「命中即停」裁决**：永久规则始终以 `config.Rules` 原始数组索引 `+ 1` 为真实 `Rank`（禁用或隔离规则占位但不参与命中，彻底消除序号错位）；`KeepRunning()` 与 `Conflicts()` 统一经 `Arbiter` 遵循纯「命中即停」语义，消灭运行态与退出态绕过分裂；未配置任何调度或策略字段的规则为正式白名单（不再报空壳告警）；遮蔽提醒融合静态确定遮蔽与实时实例交集遮蔽（覆盖正则/`path_glob`/`dir ↔ name` 交叉）。
  - **全路径跨规则脱离条件回退**：在 `next.MasterEnabled == true` 的 `ReloadConfig` 中（关闭总开关仍仅恢复临时调控，不强退永久设置），基于 `Target` 缓存的 `ProcessName / VerifiedPath / AppliedAffinityGroup`（缺失仅对已施控少数实例查一次核验路径；若仍缺失且新配置含路径规则则保守跳过防误退），经 `Arbiter` 算出新胜出规则 `nextWinner`：当实例脱离原硬亲和性（无胜出 / 白名单 / 新胜出无硬亲和）时，核对实测掩码精确等于 `prevMask`（多组机器须核实同组，不可核实则保守跳过）且 `SystemAffinityMask != 0` 后条件恢复；当实例脱离原永久 CPU Sets（无胜出 / 白名单 / 新胜出 `CpuSetMode == "none"` 且非多实例均衡，且无活跃临时调控占 CPU Sets）时，核对实测 `CpuSetIds` 精确等于 `prevSets` 后直接经 `_control.Apply(..., new("sets", Sets: Array.Empty<uint>()))` 条件清除默认 CPU Sets 并回读确认。脱离回退须在 `ReloadConfig` 后台阶段或独立待回退状态确定性执行，绝不依赖可能被 `BoundedChannel(1, DropOldest)` 挤掉的队列项。
  - **无卡顿异步重算**：重型治理命令（写盘、备份回滚、`testPattern`、`dryRun`、遍历控制）脱离 WinForms UI 线程异步执行；`ReloadConfig` 同步无句柄刷新观测投影并推送，随后投递专用 `IsConfigRecalc` 工作项跳过 `Seq` 拦截、不推进 `_lastSeq`/`_lastTime`、不进入 `ProBalance/LimitCpu/Watch/Trim`（绝不误累 `Holds` 计时器），即时落定新胜出永久规则。
- **实时观测推送通道（`governance.observationChanged` / `governance.getObservation`）与 6 态生效差异（2.6.0）**：
  - **按需订阅与稳态 0 推送**：仅当主控台激活、未最小化、非回放且处于 `governance` 视图（或总览可见 `ruleBadge` 列 / 打开检查器）时订阅；遥测驱动的观测构建与推送在调用 `BuildCurrentObservation` 前按 `1000ms` 节流（`force: true` 的配置变更与选行/显隐切换即时推送），仅在 `overview` 且 `ruleBadge` 列可见时输出全量 `byProcess`（否则置 `byProcessComplete = false` 并仅含 `onlyProcessKey`，且 `ComputeObservationDigest` 纳入 `ByProcessComplete` 防止状态翻转被去重吞掉）。汇聚配置变更、全进程扫描完成、托盘/主控台暂停与恢复切换（暂停时仍强制推一次 `PAUSED` 状态）与 ETW 启动落定通知；经 64 位 FNV-1a `MatchDigest` 去重（并在推送锁内保序核验 `_lastPushedObsSeq`）。前端 `matchingRuleEntries` 与 `locateGovInstance` 在 `byProcessComplete === false` 时优先反查 `obs.byRule` 实例列表（覆盖 `path`/`dir`/`path_glob`/`regex`）。单规则返回实例上限 `200` 条并附 `totalMatchedCount / truncatedCount`。
- **固定作用域保留与备份计数缓存（2.7.0 性能优化）**：`ReloadConfig` 对此前命中 5 种固定作用域码（`SCOPE_OTHER_SESSION` / `SCOPE_OTHER_USER` / `SCOPE_ELEVATED` / `SCOPE_PROTECTED` / `SCOPE_NEEDS_ADMIN`）的实例重建全新 `Target` 对象，仅保留 `Scope`、`ScopeRetry` 与 `ScopeCrossScopeAttempted`（清空 `Retry`/`Denied`/`CalibrateStopped`/`Applied*`/`Holds` 等脏状态）；`SkippedScope(t, now, allowCrossScope)` 在 `allowCrossScope && !t.ScopeCrossScopeAttempted && t.Scope != ScopeProtected` 时立即放行重探，避免在含 `*` 兜底规则时每次改规则都在审计日志刷出数百条重复跳过记录。`GovernanceStore.GetBackupCount()` 在 `_gate` 锁内维护计数（仅在建备/裁剪/列表时更新，零 JSON 反序列化）。
- **交互确认、菜单、推荐规则库、Tooltip 与日志分页（2.7.0 体验优化）**：
  - **悬停 `[i]` 说明气泡**：保持 C30 垂直堆叠语义（兼容 `inGap`），优先置于 `[i]` 正上方（`10px` 间隙），顶部空间不足时置于正下方（`26px` 间隙）避开鼠标光标主体，保留作用域主题属性同步与双向视口夹紧。
  - **动作审计日志右键菜单与分页渲染**：所有非空日志行支持右键菜单（复制详情、定位关联规则、添加永久/限流/看门狗规则）；打开时拉取最新 `process.ruleTargets` 并按 `liveCreateTimeMs <= row.timestampMs + 2000` 排除同名 PID 复用后，方开放「查看进程详情/调度」「在总览中定位」「按路径添加规则」。日志表默认渲染前 `100` 条（可展开全部，搜索/导出覆全部），按可见列 ID 序列与行内容指纹跳过无变化行的 DOM 重建，避免抹除文本拖选与主线程卡顿。
  - **规则右键菜单与显示名称**：非隔离规则支持启用/停用、编辑、重命名（修改 `note`，进程总览 `ruleBadge` 列优先展示 `note`，`title` 保留完整 `note · 动作摘要 · pattern`）、移至最顶部/最底部、开启/关闭强制启用、复制、展开命中实例、复制匹配表达式与删除；隔离规则仅允许编辑修复、复制匹配表达式与删除。
  - **操作确认分级**：以下低频/大范围或影响优先级的操作均须先弹二次确认框：**永久规则遮蔽处「移至其上方」**（确认时按 `rule.id` 重新解析索引）、规则右键「移至最顶部/最底部」「开启强制启用」、引擎卡「立即修剪 (SmartTrim)」「批量恢复 ProBalance」「切换电源方案」、检查器「安全重启 `explorer.exe`」及服务页「停止/重启服务」（删除规则、清空日志、回滚快照、高危规则保存与 `#actKill`/`#actKillTree` 长按 1.2s 沿用既有确认）。
  - **推荐规则库**：内置 6 条动态拓扑自适应模板（`C:\Windows` 系统排除置顶、`Microsoft GameInput`、`wegame*`、`/steamapps/common/` 参照 `game*`、`/AntiCheatExpert/SGuard/` 极低干扰、`*` 后台兜底置底）。`path_glob` 统一正斜杠并做等价去重；非大小核 CPU 禁用纯核绑空壳模板（Steam 与 `*`），多处理器组跨组簇自动回退 `p_cores` / `e_cores`，单 E 核使用 `logicalProcessorIndex` + 对应 `affinityGroup`；批量加入经单次原子 `governance.saveConfig({ rules })` 提交。
  - **公共控件主题化矢量 SVG 游标与平滑折叠（`LixingComponents 0.3.8`）**：保留原生 `default` 指针不变，其余 19 种非默认游标（含 `NestedScroll` 中键滚动 `data-lx-autoscroll="up|down|idle"`）均由 L1 `Cursors` 按实时主题令牌生成 crisp SVG `data:image/svg+xml` 游标（`forced-colors: active` 自动回退原生）；`Disclosure` / `foldMotion` 按盒模型同步缩放逻辑轴 `padding`/`border`/`minSize` 并以 `clip-path` + `marginEnd` 消除 Chromium `<1px` 边框取整尾跳与 flex/grid `gap` 跳变，提供 `remeasure()` 在异步内容到达时续接展开弹簧不瞬跳，治理「演练影响」与「展开命中程序」统一复用该平滑展开/收起弹簧，并在 1s 观察推送重绘时按所属容器续接展开/收起动效状态以免打断或误清其他页签动效。
  - **6 态权威生效模型**：只读投影 `_targets` 与 `_active`（零额外句柄），精确区分 `standby`（待机未执行）、`applied`（已生效/白名单/静默折叠/禁止运行生效）、`partial_denied`（部分生效·单项被拒或仅跳过 GPU）、`skipped_scope`（受保护或 `SCOPE_*` 跳过含中文原因与重探周期）、`shadowed`（被 `#R` 遮蔽）、`temp_or_retry`（临时调控中含实时指标与进度/退避重试中）；当同一非受保护实例在开启治理下命中任意未截断的 `Disallowed` 规则时，`Disallowed` 规则自身归为有效命中（`applied` 标「禁止运行」，除非命中 `target.Scope`），同进程其他非禁止永久规则统一体现被该 `Disallowed` 规则压制/终止（`shadowed`），绝不伪报「已生效」或「退避重试中」；编辑外规则表、限流/看门狗卡片、引擎总控、进程检查器 `#drawerRules`、总览 `ruleBadge` 列共享同一事实源；托盘 Tooltip 在开启治理且有启用规则或活跃抑制时附紧凑单行摘要。
- **两级容错加载、保存前零副作用演练（`governance.dryRun`）与滚动快照回滚（2.6.0）**：
  - `GovernanceConfig.Version` 保持 `1` 向下无损兼容，并通过 `[JsonExtensionData]` 往返保留未知扩展字段。
  - **A 类整文件硬只读保护**（JSON 损坏 / 超 8 MB / 重解析点 / `Version > 1`）置位 `ReadOnlyReason` 严禁写盘覆写原文件，界面告警横幅直达「历史快照」入口且同步禁用全部治理写控件（含应用更改、电源方案切换、恢复/修剪按钮、调序与派生菜单，提示原因为只读保护而非筛选锁）；**B 类单条规则损坏隔离**不清空其余有效规则、不锁死其他规则保存，将该条强制设 `Enabled = false` 保留原文并经 `loadIssues` 透传 UI，仅在用户编辑或尝试启用该条时强校验，合法即解除隔离。
  - **自动滚动快照与一键可逆回滚**：每次覆盖写入 `governance.json` 前（全路径校验无重解析点）原子归档上一有效版本至 `%USERPROFILE%\.lixing\corespec\backups\`（按解析时间戳与整数序号降序滚动保留最近 10 份，杜绝同毫秒字典序错位误删最新份）；提供 `governance.listBackups` 与 `governance.rollbackBackup`（严格校验纯文件名无路径穿越，回滚前自动备份当前状态保证可逆，对 `Version == 1` 备份按 B 类容错加载恢复含隔离规则的快照与 `loadIssues`，`Version > 1` 仍拒绝，记 `Config / rollback / SUCCESS` 审计日志；`rollbackBackup` 严禁加入离屏验收白名单）。
  - **保存前零副作用演练（`governance.dryRun`）**：纯内存构造候选配置（保留已隔离规则原始槽位确保 `toRank` 与真实列表一致，新建无 ID 规则单次反序列化并复用实际入表 `Id`）运行 `GovernanceRuleArbiter`（同受只读 50ms `FrameRegexBudget` 保护防慢正则卡顿干跑，且不熔断运行态规则）输出新增命中、脱离命中、胜出规则变更与高风险预警（如新增命中 `>= 10` 个可执行实例或触发终止冲突），严禁落盘、严禁调用任何 `IGovernanceControlAdapter.Apply`。
- **规则备注与白名单（2.6.7 移除 `PassThrough` 字段）**：`ProcessRule` 支持可选 `Note`（去控制字符，限 `<= 80` 字）。在纯「命中即停」模型下，**已正式移除 `PassThrough`（「不干预放行」）开关与配置字段**：新建与保存的 `governance.json` 均不包含 `"passThrough"` 键；加载旧版配置时自动无视并剥离该字段（零报错、零隔离、不经 `ExtensionData` 回写）。不配置任何调度或策略字段的规则即正式的**白名单（不调整）**规则。
- **规则候选按需加载**：进入编辑器后请求只读 `process.ruleTargets`，从最近完整采样取每个实例的 `pid/createTime/name/exePath/isSelfOrOwned/isCritical/riskLevel`；不依赖总览页搜索、筛选、已显示的列或行数。创建时间为十进制字符串；缺失路径不推测，同名实例不在宿主层折叠。未采样或处于回放返回 `NO_SAMPLE`，不能把失败当作“零匹配”。不轮询、不开新扫描；编辑器关闭或切换后丢弃旧回复。
- **控制维度与硬边界**：
  - CPU 优先级（`Idle..High`）、I/O 优先级（`0=极低 / 1=低 / 2=正常 / 3=高`，禁 `4`）、内存优先级（`1..5`）、**GPU 优先级（`ProcessRule.GpuPriority`，全入口硬锁 `0..3`，`GovernanceStore.NormalizeAndValidate` 直接拦截命中 `IsGpuPriorityProtected` 目标的规则，通配符规则在执行前按真实映像名二次复核）**、动态优先级提升（`PriorityBoostDisabled`）、效率模式（`EcoQoS`）；
  - **64 位硬亲和性掩码与原生 `CpuSetIds`**：`ProcessRule.AffinityMask` 在 JSON 序列化与前端编辑器统一使用**规范化十六进制字符串（`"0x..."`）**（读取侧同时兼容既有十进制无损字符串以保护旧 `governance.json`），附带 `AffinityGroup` 并在应用前经 `GetProcessGroupAffinity` 核对目标组与合法 `SystemAffinityMask` 一致（绝不静默落到 Group 0）；CPU Sets 保存真实原生 `ProcessRule.CpuSetIds`（仅当 `CpuSetIds` 为空时兼容读旧 `CpuSetIndices`，绝不把逻辑处理器编号当作 `CpuSetId`）；
  - **`ReloadConfig` 硬切软安全恢复**：`ProcessGovernanceEngine.ReloadConfig` 在 `_targets.Clear()` **之前**识别「硬亲和性 → CPU Sets」配置切换，仅对当前实测掩码仍等于此前规则所设掩码的目标进程恢复为合法 `SystemAffinityMask`（绝不写 `0`、不盲写全 `1`、不覆盖用户或外部工具已改写的掩码）；
  - ProBalance 豁免、性能模式触发、禁止运行（`Disallowed`，启动后处置）、崩溃保活（`KeepRunning`，显式绝对路径 Opt-In）、最大实例数限制（`MaxInstances`）与多实例核均衡（`InstanceBalance`）。
  - **多实例只用真实物理核及完整软核集**：按处理器组和物理核编号分配实例，未知物理核编号（如 `CoreIndex = -1`）不能当作一颗核。分组不可靠或所分物理核的任一逻辑线程缺少唯一、非零 CPU Set ID 时，跳过该次均衡并记录原因，不缩减为部分线程、不改写为硬亲和性；优先级等独立设置照常执行。只有规则显式指定的硬掩码才可用于永久硬亲和性。
  - **软核目标须能完整映射**：自定义 ID 或旧全局逻辑编号必须逐项唯一匹配，既有 ID 缺失时不得退回逻辑编号；按簇选核也不得过滤掉缺 ID 的线程后仅应用其余部分。永久规则缺少完整映射时记录跳过原因，保留原配置，不在每帧重复执行其他已成功的设置。
- **配置局部合并（`governance.saveConfig`）**：拒空 `{}`，保留完整 `{ config }` 向后兼容，支持局部 `{ masterEnabled }` 或 `{ proBalance, smartTrim, performanceMode }` 在串行写入锁内基于最新持久化对象局部合并，保证顶部即时总开关与三张卡片草稿互不覆写。
  - **同卡也逐字段合并**：托盘、快速命令或宿主更新其他选项时，沿用本地相对上次保存值实际改过的控件，其余跟随新配置，按最新配置重算「已修改」项数。应用时只发确有改动的字段；宿主在写锁内保留同组未提供的值（包括前台豁免与启用状态），允许显式将目标电源方案置为 null。无有效设置字段的空组不触发重载。按下「应用」后新编辑的内容也不能被上一笔成功回复清空。
- **去重、无变更折叠与退避（2.5.0 强化）**：按 `(pid, createTime, configRevision)` 记录已应用规则版本，避免周期重复系统调用；`Always()` 写前只读核对当前状态（含 `PriorityClass`、`IoPriority`、`MemoryPriority`、`PriorityBoostDisabled`、`EcoMode`、单组 `AffinityMask`、`CpuSetIds`），与目标完全一致时静默折叠（不重复系统调用、不写重复审计日志），同时仍登记 `AppliedHardAffinityMask` + `AppliedRuleId` / `AppliedSets` 供运行中校准与硬切软恢复；`EcoMode` 实际触发写入时立即令写前 `PriorityClass` 快照失效确保同规则 `CpuPriority` 不被误折；多组硬亲和与 `GpuPriority` 不跳过；写前读探为空时回落常规写入路径以保 `SCOPE_*` 分类。连续失败进程进入 `60s` 退避；`Always()` 执行前避让活跃 `"Watchdog"` I/O 抑制记录，防止永久规则覆盖看门狗临时 I/O 降权状态。
- **可读脱敏审计详情（2.5.0）**：`Execute()` 成功时写入紧凑可读详情（目标规则短名 + 箭头 + 设定值，如 `YuanShen.exe→0xC03C3`、`Games/→效率开`），严避 `GovernanceActionLog.Field` 的 `".exe "`、`":\\"` 命令行/路径脱敏规则。
- **控制不了的实例直接跳过（2.3.2）**：自动治理安全门（同用户、同会话、完整性不高于 High、非关键进程、非保护名单）只在相应系统查询**成功且比较结果确定不符**时给出实例级结论 `SCOPE_*`；查询失败、进程已退出、PID 复用及控制器复核返回的 `BLOCKED_CROSS_IL_BOUNDARY` 仍按瞬时失败处理，维持 `60s` 退避。
  - 适用范围：仅永久规则（Always）以及禁止运行/超出实例上限的终止；看门狗（含 `log`）、CPU 限流、ProBalance、SmartTrim（含手动立即整理）及全部恢复分支不受影响，沿用各自预算与冷却。
  - `SCOPE_ELEVATED`（SYSTEM 或更高完整性）、`SCOPE_NEEDS_ADMIN`（核鉴未以管理员运行而目标是管理员进程）、`SCOPE_OTHER_USER`、`SCOPE_OTHER_SESSION`（如会话 0 服务）、`SCOPE_PROTECTED`：该进程实例存续期间不再尝试。`SCOPE_DENIED`（打开进程或令牌被拒）与 `SCOPE_CRITICAL` 可能在运行期变化，改为 `10` 分钟后静默重探，重探通过即正常应用规则。
  - 瞬时失败兜底：同一实例连续 `5` 轮永久规则都只得到 `UNVERIFIED`、没有任何一项成功（如 `vmmemWSL` 等没有映像路径的特殊进程），改按 `UNVERIFIED_REPEATED` 每 `10` 分钟重探，首次写 1 条 `SKIPPED`；任一项成功即清零。
  - 首个动作命中 `SCOPE_*` 即停止本轮其余动作，审计只写 **1 条** `SKIPPED`（中文原因及"不再重试 / 10 分钟后重新检查"），不再每分钟写 `FAILED`。通配规则（如 `*`）会让每个此类实例在每个配置版本各留 1 条记录。
  - 安全门通过但单项写入返回 `ACCESS_DENIED`（如反作弊拒绝改亲和性）：该实例后续跳过这一项并写 1 条 `SKIPPED`，其余项照常应用、规则视为已落定；`gpu_priority` 的拒绝码含未知 NTSTATUS 兜底，不按此跳过。
  - 结论按 `(pid, createTime)` 保存在内存：进程退出即清除；保存或调整规则（`ReloadConfig`）后所有实例重新检查一次；同名新实例各自检查。CoreSpec 不为此自行提权。
- **启动瞬间应用（2.4.0）**：核鉴以管理员运行、治理已开启且有启用的永久规则时，开一个私有实时 ETW 会话 `CoreSpec_GovProcStart_v1_<用户 SID>`（`EVENT_TRACE_SYSTEM_LOGGER_MODE` + `EVENT_TRACE_FLAG_PROCESS`，100ms 毫秒刷新），解析经典 Process 事件类 opcode 1（Start）中的新进程 PID 与父 PID。不用 `Microsoft-Windows-Kernel-Process`：实测它在本机不向用户会话投递 ProcessStart（全关键字抓取只有线程/映像事件）。事件到达后在治理单写者锁内按 `(pid, createTime)` 重新核验身份与路径，并走与 2 秒轮询完全相同的匹配、资格与目标边界，几十毫秒内应用首条匹配的永久规则，赶在游戏启动后期被反作弊锁定之前。
  - 只处理创建不足 `10s` 的进程；含禁止运行、实例上限或多实例均衡的规则仍交给轮询（需要完整进程列表）。
  - 首次失败（非 `SCOPE_*`、非单项拒绝）在 `250/500/1000/2000ms` 快速重试，最多 4 次，之后回到常规退避。单项 `ACCESS_DENIED` 照旧永久跳过该项，不在重试中反复打开句柄。
  - 会话名带用户 SID，同名残留只可能是本用户上次异常退出留下的，停止后接管一次；仍失败或运行中被外部停止时记一条日志，回落 2 秒轮询。普通权限运行、治理关闭或没有启用规则时不开会话。
  - 事件回调在治理单写者锁内同步执行；帧处理过长导致实时缓冲溢出丢事件时，由 2 秒轮询兜底。
  - 看门狗「E 核 CPU Sets」成功写入后，该实例停止运行中校准，避免两者来回覆盖。
  - 事件先于下一帧快照到达时，新目标保留 `5s` 不被旧快照清除，避免重复应用。
- **运行中校准（全局默认 + 规则级三态覆盖，2.5.0）**：全局开关 `GovernanceConfig.RecalibrateAffinity`（默认关）配合单条永久规则 `ProcessRule.RecalibrateAffinity`（`null`=跟随全局、`true`=开、`false`=关），按 `rule.RecalibrateAffinity ?? config.RecalibrateAffinity` 生效。关闭时永久规则对每个进程实例只在首次落定时处理一次。开启后，对已由永久规则落定硬亲和性或 CPU Sets（含继承后无变更折叠登记）的实例，首次落定 `60s` 后起每 `60s` 只读回读一次；被改回就重设一次；重设失败（进程已锁定或超出范围）写 1 条 `SKIPPED` 并停止该实例校准，保留现状。该实例有 ProBalance、CPU 限流或看门狗临时调控在生效时跳过本轮，不与临时调控争夺同一属性。
- **跨规则统一目标级互斥**：按实际目标进程名/路径做全规则统一仲裁——只要任意已启用规则或 Watchdog 对该目标具备终止类动作（`Disallowed == true`、`MaxInstances > 0` 或任意 `Watchdog.Action == "terminate"` 命中该目标），即跨全部规则自动屏蔽该目标的 `KeepRunning` 与 `Watchdog.restart` 并记录 `CONFLICT_SUPPRESSED` 审计日志，杜绝交叉杀拉死循环。

## 3. 六大动态治理算法契约

**待测不是条件命中或解除。** [进程速率](telemetry-and-metrics.md)没有同实例基线时，不允许将占位零交给看门狗 CPU/I/O 条件、进程 CPU 限制或 ProBalance 的进程负载判断，包括小于阈值的恢复。按计时器原有连续性要求处理，不凭缺测触发或解除。内存、提交、实例数、整机条件、身份校验、退出恢复等独立依据照常生效。

1. **ProBalance 动态响应保护**：
   - `ProBalanceConfig` 提供持久化 `bool ExcludeForeground = true`（缺省兼容旧配置为 `true`），贯穿前台判断全部门控；关闭「排除前台进程」时仍严守 L3/自身/系统保护红线，前台 PID 未知时按安全策略跳过；
   - 整机 CPU `>= CpuTotalThresholdPct`（默认 `80%`）且符合条件的后台（或允许前台）非 L3、非自身、非服务（可配）、非豁免、非性能模式进程 CPU `>= ProcessCpuThresholdPct`（默认 `10%`）持续 `TriggerHoldSec`（默认 `3s`）→ 保存原始优先级/CPU Sets 入恢复账本，实施临时抑制（默认降至 `BELOW_NORMAL`，可选 `IDLE` / `E-Core CPU Sets` / 联合）；
   - 整机 CPU `< RestoreTotalThresholdPct`（默认 `60%`）或目标进程负载回落持续 `RestoreHoldSec`（默认 `5s`）→ **条件恢复**（先实测当前值，仅当仍等于本引擎施加的抑制值才恢复原值，不覆盖用户中途手动修改）并进入 `CooldownSec`（默认 `15s`）冷却；
   - 整机 CPU 时间缺读不是 0%，也不是进程扫描失败。缺读仅打断依赖整机负载的触发和恢复计时；整机回落与单进程回落独立计时，不拼接两段不同的低负载证据。进程自身持续低负载仍可恢复，命中前台等豁免仍立即尝试恢复。其他规则按各自读数照常执行。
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
   - `restart` 必须先预验脱权标准令牌（SID + 会话 + Medium IL），再在同一已核验句柄读取真实路径并确认无重解析点，之后才终止旧进程并经 `LaunchDeElevatedNoFocus`（`SW_SHOWNOACTIVATE`）拉起；目标完整性高于 Medium 时直接返回 `RESTART_ELEVATED` 且不结束原进程；
   - 按 **`RuleId` 维度** 执行冷却与每小时上限熔断（`MaxTriggersPerHour`，默认 `10`）。
4. **Instance Balancer & Instance Limit（多实例均衡与上限）**：
   - 多实例按物理核心（`CoreIndex`）轮转分配 CPU Sets（优先）或硬亲和性；
   - 实例上限超额时仅对创建最晚的非 L3/非自身/非 `explorer.exe` 实例执行处置。
5. **SmartTrim（压力门控智能工作集修剪）**：
   - `SmartTrimConfig` 提供持久化 `bool ExcludeForeground = true`（缺省兼容旧配置为 `true`），贯穿前台判断门控；关闭「排除前台进程」不放松系统/L3 保护；
   - 仅当整机物理内存使用率 `>= RamThresholdPct`（默认 `85%`）时，筛选符合条件且非 L3/非自身/非豁免、`PrivateWsMb >= MinWorkingSetMb`（默认 `512 MB`）的同用户同会话（完整性不高于 High）进程调用 `TrimWorkingSet`，按进程冷却 `CooldownMin`（默认 `10` 分钟）。
6. **Performance Mode（真实电源方案自动切换）与 KeepRunning / Disallowed**：
   - 通过 `powrprof.dll` 枚举本机真实电源方案，不凭空创建自定义方案；首次命中性能模式进程时将 `OriginalPlanGuid` 与 `ActiveTargetPlanGuid` 原子写入恢复账本并切换至目标方案；当所有性能模式进程退出且当前活动方案仍等于 `ActiveTargetPlanGuid` 时条件恢复 `OriginalPlanGuid`（若用户中途手动切换电源方案则放弃覆盖）；
   - `KeepRunning` 仅接受显式完整绝对路径、无重解析点、走 `LaunchDeElevatedNoFocus`（注：`SW_SHOWNOACTIVATE` 仅约束初始显示，不能阻止第三方程序主动抢焦，故严格为逐规则 Opt-In），内置指数退避（`5s → 15s → 45s`）与按 `RuleId` 10 分钟最多 3 次熔断；
   - `Disallowed` 明确为启动后处置（严禁 L3 / 自身 / `explorer.exe`）。

## 4. 持久化恢复账本、优雅退出、提权交接与动作审计日志

- **排空后条件恢复与仅移已确认项**：常规退出、禁用治理引擎及提权交接（`isHandoff`）前，先停止接帧并**排空治理单写者队列**，再执行 `RestoreAllTemporaryStates()`；仅从 `governance-recovery.json` 移除已确认恢复成功或进程已退出的记录，权限受限/回读失败条目保留供诊断与重试；应用启动时若检测到上次异常退出遗留账本，在严格边界校验（白名单优先级 `IDLE..ABOVE_NORMAL`、合法 I/O 降档区间 `OriginalIoPriority in [1..3] && AppliedIoPriority in [0..1] && AppliedIoPriority < OriginalIoPriority`、按 `(pid, createTime, 未释放受控属性)` 两两交集去冲突、本机真实存在电源方案 GUID、同用户同会话且完整性不高于 High 的目标）下自动执行条件恢复。
- **动作审计日志（`GovernanceActionLog`）**：内存 `500` 条环形队列 + `%LOCALAPPDATA%\Lixing\CoreSpec\logs\governance-actions.jsonl`（单文件 `<= 1 MB`，最多 `2` 份轮转，绝不记录命令行敏感参数），支持在 L2「智能治理 → 动作审计日志」按类别/关键词检索、清空与导出。

## 5. 低开销核验、自适应对账与按需前台监听

- **`GovernanceControlAdapter` 同生命周期路径缓存与零分配 SID 校验**：
  - 进程启动后一次性缓存自身 `(UserSid, SessionId)`；`Verified<T>` 使用栈上 `GetTokenInformation(TokenUser)` 与 `EqualSid` 替代每进程创建 `WindowsIdentity` 对象。
  - `TryQueryVerifiedExePath(pid, ct, allowCrossScope)` 维护线程安全有界缓存（上限 `4096`）：仅**永久缓存**已验证非空路径与 `ScopeReprobeMs < 0` 的生命周期不可变作用域（`Protected`/`OtherSession`/`OtherUser`/`Elevated`/`NeedsAdmin`）；`ScopeDenied` 与 `ScopeCritical` 仅缓存最多 `60s` TTL，严格保留 10 分钟重探契约；瞬态失败（`scope == null && path == null`）绝不缓存。缓存随帧剪枝退出进程，并在 `ReloadConfig` 时清空。
  - **`Apply(...)` 与 `TryReadCurrentControlState(...)` 仍每次打开实时句柄并完整校验，绝不使用缓存。**
- **规则聚合标记预计算**：`CompiledGovernanceRules` 预计算 `HasAggregateOrInstanceCountRules`，避免 `Resolve()` 对每个进程重复 LINQ 扫规则集。
- **自适应空载对账周期（上限 `3000ms`）**：仅当 `EtwProcessStartCollector` 活跃运行且不存在需要快速轮询的功能（无 `ProBalance`、`SmartTrim`、`PerformanceMode`、活跃 `CpuLimiterRules`、活跃 `WatchdogRules`，且无启用中的 `Disallowed`/`MaxInstances > 0`/`InstanceBalance`/`PerformanceMode`/`KeepRunning` 规则）时，空载对账间隔放宽至 `3000ms`（含 `50ms` 抖动容差，确保即使错过一帧仍远低于 `5000ms` `Fresh()` 阈值）；一旦启动事件通道中断或规则变更，立即切回 `2000ms`。`UpdateProcessStartChannel()` 必须先于同步治理需求调用，且异常中断回调不争用配置保存锁。
- **Tier-0 治理扫描零元数据 I/O**：`governanceOnly` 扫描调用 `_meta.TryGetCached`（不向元数据队列入队），但**保留**无锁 `GetServiceSummaryForPid`，保障 `ProBalance.ExcludeServices` 且避免 `_procIdentityCache` 抖动。
- **`WindowsForegroundProcessProvider` 按需启动**：仅当治理总控开启且 `ProBalance` 或 `SmartTrim` 启用并勾选 `ExcludeForeground` 时才启动后台 `WinEventHook` 线程；其余场景直接回退按需 `GetForegroundWindow()` 查询，空载零额外钩子线程与全局焦点回调。
