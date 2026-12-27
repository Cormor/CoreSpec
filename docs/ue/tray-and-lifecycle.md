# L0 托盘、L1 原生无焦点 HUD 与 L2 生命周期契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Host/`

### 2.2 · 快览的交互反馈

来源：用户希望按钮和选中状态的反馈自然，同时愿意让核鉴轻量常驻。快览仍是无焦点的原生窗口。用户左键点击托盘准备显示快览前（仅限真实用户点击，绝不在离屏验证或自动恢复路径执行），通过 `GetForegroundWindow` + `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` + `QueryFullProcessImageNameW` 检查前台进程；**仅当**前台确属 Windows Shell 临时浮层（`StartMenuExperienceHost.exe` / `SearchHost.exe` / `SearchApp.exe` / `ShellExperienceHost.exe`）时，调用 `SetForegroundWindow(FindWindowW("Shell_TrayWnd", null))` 礼貌收起开始菜单/搜索浮层（失败静默降级），再按 `WS_EX_NOACTIVATE` 显示快览，不抢普通应用或游戏焦点。受 Windows 11 高优先级 Z-order band 限制，非 UIAccess 桌面窗体无法直接压过在快览打开后主动唤出的开始菜单。指针进出卡片、排行和按钮时，强调色沿控件内缘短程显隐；选中指标和置顶时，边缘标记随状态舒展或收回。中途反向从当前进度接续。排序、定位、置顶、关闭及命中区域当场更新，不等动效结束；数字、核心格、榜单位置和窗口本身不参与插值。

- 每次过渡约 120 ms，按实际经过时间计算，来不及绘出的帧直接跳过。只在可见、未暂停且交互发生变化时临时调度，结束即停；停留、拖动、暂停、收起和释放期间不产生动效帧。不改变采样频率、常规 4 Hz 绘制节流、排行锁定与历史读取条件。
- 动效帧只更新相关控件，不能重排排行、改写命中目标或重新请求遥测。若有新的正常重绘，使用新画面继续；换主题、换 DPI 或中途禁用动效立即落到最终状态，收起与释放时清掉过渡资源。
- 应用开启减少动效、系统关闭[客户端动画](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-systemparametersinfow)或开启高对比时直接切换，保留同样的状态和操作。离屏验收以合成交互确认过渡、中断、减动效和隐藏停帧，不驱动真实指针。

### 2.2 · 收起省界面，不省整机读数

用户要求托盘与主窗的磁盘和网络趋势连续。收起、释放、唤醒和重新建窗不改变整机源刷新节奏，不清空历史；热恢复、冷重建均补齐期间实收的速率，按采样时间合并，详见[整机采集](telemetry-and-metrics.md)。原生快览与主窗都用线表示趋势，不给末端另打点。只有一笔时显示真实数值，第二笔到来再连线。进程网速与异常观测遵循各自选项。

物理总量不可用时，托盘图标留空内存轨或用短横表示未知，快览和悬停提示明确缺测而非 0%；虚拟提交单独核实已提交量、上限与比例。不用无效的计算结果绘图，不因一方缺测丢掉另一方，真实 0 仍显示为 0。

整机磁盘、物理网络、环回没有有效读数时，托盘提示和快览使用「—」或简短缺测提示；已测零值正常显示。缺测的历史样本不画成零或贯通两侧。整机缺测不阻止切换排行、查看连接或定位已有实测数据的进程。遵循[各自的可用性](telemetry-and-metrics.md)。

### 2.2 · 固定目录的离线换版

实测边界：Windows 同意替换一个正在使用的单文件程序，不表示旧进程仍可正常工作。隔离测试中，旧文件原地保留和换入同一内容均可正常退出；跨版本热替换后，旧进程异常结束。已经开启的管理员登录任务还可能固定到原路径，不能只把快捷方式改到另一个版本。

- 保留原始路径、启动参数、用户设置、布局和历史。安装前可在同一安装根的独立临时版本目录校验，不能把校验过的暂存版本当成当前运行版本。普通单文件不需要安装程序；退出旧实例后再换文件。
- 本机专用离线升级包不走在线发布通道。只接受对应旧版本、固定目录和校验匹配的新文件。旧实例未退出时只说明如何从托盘退出，可在保存草稿后明确重试，不代关、不自动登录启动、不提权、不挂起等候。更新期间禁止重复提交，成功后仍从原入口启动。
- 先确认文件不再映射，并在真正切换时阻止竞态启动。记录与原版备份在新程序就位前准备完毕；若切换失败，核实磁盘上仍是原程序后撤回本次所写的记录。程序一旦就位，已有可能立即被系统启动，不以二次覆盖充当回滚。遇到第三方改动，不覆盖未识别的内容。

### 更新随宿主，不随页面（2.1.1）

退到托盘、最小化、释放主控台或取消退出都不打断下载。下载时可在[关于与说明](main-console-and-viz.md)中停止本次传输。真正退出或已确认交接管理员实例时，尽早通知在途下载结束，与原退出流程并行完成清理；仅为底层传输任务留短暂、有界的收尾时间，不阻塞等待需要界面线程执行的回调。沿用本次未完成文件和空目录的定向清理；不遍历旧目录，不碰其他文件或已校验的包，不撤回已启动的安装交接。异常强退或文件占用时不保证无残留。不增加常驻计时器或跨启动续传。

### 按需显卡传感器的生命周期（2.1）

普通权限下，核鉴只从当前单文件的绝对路径启动无窗口的同名传感器进程。先核对启动时记录的可执行文件摘要，锁住正在核验的文件至握手完成；子进程不走界面、配置、提权、更新或单实例流程。父进程把子进程加入随句柄关闭而清理的独立 Job 后，才通过重定向的私有管道请求读数。通道只传固定请求与有上限的显卡读数，没有通用命令、公开端口或文件写入。正常退场关闭请求端，超时由所持 Job 清理；不按名称终止进程。普通托盘驻留不保留辅助进程。

热退场基准需记录实际采样帧、传感器来源、进程退出与资源回读；设备不支持时不作假阳性。只核算宿主的退场指标与硬件页开启时的合计开销分开报告。权限、采集与回放条件见[遥测契约](telemetry-and-metrics.md)。

常驻探针可在 `--verify-offscreen=<目录> --residency-cycles=1` 上加 `--observe-console=30`，以固定 1440×900 验证窗观察正常总览及暂停两段（每段 10–120 秒，可加 `--console-interval=100` 验证快速档）。观察段不截屏、不操作进程、不驱动额外业务采样；只用边界两次系统快照，按 PID 与创建时间核对宿主及同一组 WebView 子进程的 CPU 时间差，按逻辑核心数折算整机百分比；私有工作集为段末值。完整帧与快速帧分别按事件计数；序号差还包含内部排序，不作为推送帧数。子进程集合变化则不以该段作稳定对比。使用独立验证配置，退出后继续验证卸载和托盘空闲。

## 1. 单实例、跨 IL 提权移交、手动默认提权、旧实例彻底清理与启动参数契约
- 使用命名互斥体 `Local\CoreSpec_SingleInstance_v1`（配置当前用户 SID 权限，可空 `Mutex?` 安全捕获 `UnauthorizedAccessException`；非主实例 `createdNew == false` 时立即 `Dispose()` 并置空 `_mutex`，严禁副实例钉活内核互斥体阻断接管）保证同用户仅运行一个常驻实例；辅以当前用户独占命名管道 `CoreSpec_Wakeup_v1_<UserSid>`（当前用户最小 DACL，并通过 `SetSecurityInfo` 下调 Mandatory Label 为 `S:(ML;;NW;;;ME)`，保障 High IL 提权主实例运行期间仍可被 Medium IL 二次启动唤醒；白名单指令 `SHOW_L2 / QUIT / QUIT_HANDOFF / QUIT_HANDOFF_AUTOSTART / PING`）。
- **彻底清理过去旧自己与无主孤儿（`PriorInstanceCleaner`）**：
  - 礼貌优先：常规启动检测到已有主实例时先发 `SHOW_L2`（`--minimized` 发 `PING`）保留健康双击秒唤醒体验；仅当管道连续两次连接失败且排除 `<5s` 冷启保护窗口确认旧实例僵死、或显式传入 `--replace`、或提权/自启/卸载礼貌等待超时后，方升级进入彻底终止流程；
  - 严守 Fail-Closed 身份校验（禁止 WMI 与 `Process.GetProcesses()`）：以 `NtQuerySystemInformation(5)` 全量快照先按 `SessionId == selfSessionId` 过滤并经 `QueryFullProcessImageNameW` + PE 产品身份核验（`ProductName` 以 `CoreSpec` 开头且 `OriginalFilename` 为 `CoreSpec.dll`/`CoreSpec.exe`）锁定同会话核鉴进程，再核对 `TokenUser` 与当前用户 SID 一致并经 `ProcessCommandLineInformation (60)` 豁免 `--verify-offscreen` / `--self-bench` / `--verify-dummy-target` / `--apply-update` / `--task-op` / `--uninstall` 诊断及一次性子命令进程；同会话核鉴进程若在 Token/命令行/终止任一环节返回 `ACCESS_DENIED`（如普通权限面对僵死高权旧实例），严守不终止并记入 `AccessDeniedPids` 如实反馈；
  - 三阶段快照连根清理：① 终止前先采完整快照 `S1`（仅 `isComplete == true` 执行孤儿判定）建立血缘树（校验 `child.CreateTime >= parent.CreateTime`），一次性绑定待杀旧主实例 `(pid, createTime)` 及其全部 `msedgewebview2.exe`（含无参渲染/GPU/Utility 后代）与 `--nvml-worker` 子树，以及无主且 `--user-data-dir=` 严格落于 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2*`（含 `\EBWebView` 子目录）的孤儿 `msedgewebview2.exe` 及其全部后代；② 先按单句柄 `(pid, createTime)` 二次核对终止旧主实例阻断重生，再终止已绑定子树；③ 二次补扫 `S2` 清理窄窗口新派生残留，并在管理员权限且无存活同用户旧主实例时顺带安全回收孤儿 ETW 会话；
  - 任意主实例成功取得 Mutex 后、进入 `Application.Run` 创建 WebView2 之前，同步完成一次 `OrphansOnly` 清理（无孤儿 `<2ms`），彻底清除历史崩溃遗留的无主 `msedgewebview2.exe` / `--nvml-worker`。
- **一次性全现场实时提权移交协议（`handoff-<32hex>.json` + `QUIT_HANDOFF`）**：
  - 全入口（L2 顶栏权限胶囊、L0 托盘菜单、L1 悬浮窗、`Ctrl+K`、4 类受限操作恢复条）触发提权时，旧实例先行将全现场快照写入一次性交接文件 `%LOCALAPPDATA%\Lixing\CoreSpec\handoff-<32位小写hex>.json`（60 秒 TTL、读后即焚，常规启动清理 >5 分钟残留）；快照包含 `surface`（`"console" | "flyout" | "tray"`）、`windowState` / `windowBounds`（最大化时取 `RestoreBounds`，恢复时经多屏 `WorkingArea` 钳位）、`flyoutSortBy` / `flyoutAnchorX` / `flyoutAnchorY` / `flyoutPinned`、以及筛选/搜索/排序/选中抽屉/`wasReplayReset`/`highlightTarget`，**严禁自动静默重放任何破坏性或写入操作**；
  - 旧实例在 `Task.Run` 后台线程以 `Verb = "runas"` 拉起 `--elevated-handoff --handoff-pid=<pid> --handoff-ct=<createTime> --handoff-caller-sid=<sid> --handoff-token=<32hex>`（同时向后兼容 `--handoff-view/sort/desc`），旧实例绝不提前自退（UAC 取消 `1223` 清理临时交接文件并返回 `UAC_CANCELLED` 原样续跑）；
  - **<50ms 跨账户熔断**：提权新实例首行校验 `--handoff-caller-sid` 与当前用户 SID；若不一致（确认框切换至另一管理员账户），严禁连接管道、严禁等待或杀原实例，`<50ms` 内给出友好中文提示并退出 `1`；
  - 同账户交接强序：新实例先读删 `handoff-<token>.json` → 不先抢 Mutex，向旧实例管道发送专用 `QUIT_HANDOFF`（旧实例走静默移交退出并**明确跳过 `ResumeAllFromLedger()`**，保留挂起账本）→ 通过 `OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION)` 核对 `GetProcessTimes == handoffCt` 后等待旧进程退出（管道已送达等 `5000ms`，管道失败短等 `500ms`）；若超时未退则以同账户 High-IL 调用 `PriorInstanceCleaner` 精准终结旧主实例与子树并回收孤儿 ETW → 接管主实例 Mutex 并按 `surface` 精确还原（`tray` 静默驻留不弹窗；`flyout` 预热 ETW 后先恢复 `Pinned` 再 `ShowNearTray(anchorPt)` 不抢焦；`console` 按多屏钳位坐标原地重显并在 `ui.ready` 一次性下发 `handoffContext`）。
- **正交「手动打开时默认以管理员权限运行」（`AutoElevateOnManualLaunch`，默认关闭）与防循环红线**：
  - 启动强序：① 先检查单实例，若已有主实例在运，先调 `AllowSetForegroundWindow(ASFW_ANY)` 再经管道发 `SHOW_L2` 唤醒退出（0 次确认弹窗；仅在管道无响应且过冷启保护窗口时自动强清接管）；② 确认为首个新实例后，仅当 `AutoElevateOnManualLaunch == true`、当前属于同账户可提权管理员（`CanElevateSameUser`）且**未命中任何豁免条件**（已提权、`--minimized`、`--replace`、`--verify-offscreen`、`--self-bench`、`--uninstall`、`--elevated-handoff`、`--task-op`、`--autostart-elevated`、`--auto-elevate-attempted`、`--no-uac`、`!Environment.UserInteractive`）时才触发自动提权；③ 触发前**先 `Dispose()` 释放单实例 Mutex**再 `runas --auto-elevate-attempted`；若用户取消系统授权（`1223`），重新构造并强校验 `IsPrimary` 后以标准权限正常打开，并通知前端展示轻提示（`autoElevateDeclined`）。
- **开机管理员权限自启接管（`--autostart-elevated`）**：
  - **高权门控**：仅当当前进程真实处于管理员权限（`IsElevated == true`）且带 `--autostart-elevated` 时，才允许向现有标准权限主实例发送 `QUIT_HANDOFF_AUTOSTART`（普通权限伪造参数无效，已处于管理员权限的在运实例收到亦忽略）；
  - 旧标准权限实例若主窗真实可见（`State == Active && WindowForm.Visible`），先写一次性标记 `%LOCALAPPDATA%\Lixing\CoreSpec\autostart-takeover.json`（15 秒 TTL）再静默移交退出；新管理员实例在管道送达时严格维持 **`>= 6000ms`**（实为 `6500ms`）礼貌等待获取主实例 Mutex（管道未送达时重试 1 次短等 `1500ms`），超时后仅对经 `TokenIntegrityLevel < SECURITY_MANDATORY_HIGH_RID` 确认的同用户标准权限旧主实例执行强清接管（绝不强杀已有管理员活体）；接管后若存在有效 `autostart-takeover.json` 则保住 L2 主窗，否则严格静默驻留托盘。
- 命令行参数契约：
  - 常驻观测的私有工作集均值必须来自有效读数。任一帧缺测、读数不合法或末 10 秒无数据，均不输出摊薄后的平均值。
  - 离屏和自耗基准仅使用普通权限。进入任务、自更新、清理、卸载、正常启动或采样前识别诊断参数，缺少目录、参数混用或权限不明确时静默返回 2，不触发正式入口。替身等待归属确认最多 5 秒，错误创建时间的控制必须在执行前被拒绝。
  - 无参数：首次启动按设置决定正常显示 L2 主控台或触发同账户自动提权；二次启动先调用 `AllowSetForegroundWindow(ASFW_ANY)` 再通过命名管道通知首实例唤醒主控台并退出（仅在旧实例无响应且超出冷启保护窗口时自动强清接管）；
  - `--minimized` / `--autostart-elevated`：静默常驻托盘，不建 L2 窗口、不建 WebView2、零焦点干扰；
  - `--replace`（豁免自动提权，可与 `--minimized` / `--no-uac` 组合）：先经命名管道发 `QUIT` 并礼貌等待最多 `3500ms`，超时或管道无响应则调用 `PriorInstanceCleaner` 彻底终结同用户旧主实例及其 WebView2/`NvmlWorker` 子树并回收孤儿 ETW，随后接管单实例启动；遇普通权限无法终止高权旧实例时写日志并返回退出码 `5`（非静默且非 `--no-uac` 弹中文提示）；
  - `--task-op={install-elevated-autostart|remove-elevated-autostart} --expected-sid=<sid> --result-file="<tmpJson>"`：极速无窗静默子命令（绝不接受外部 `--exe-path`、首行校验 SID 防跨账户写、严格校验结果文件名正则与无重解析点、`FileMode.CreateNew` 写入即退，冻结退出码 `0=OK / 21=CROSS_ACCOUNT_UAC_UNSUPPORTED / 22=INVALID_ARGS / 23=OP_FAILED`）；
  - `--elevated-handoff --handoff-pid=<pid> --handoff-ct=<ct> --handoff-caller-sid=<sid> --handoff-token=<32hex>`：提权移交专用启动参数（向后兼容 `--handoff-view/sort/desc`）；
  - `--uninstall`（支持 `--no-uac`）：若已有实例在运，经命名管道发送常规 `QUIT` 指令并等待原进程退出（超时则升级 `PriorInstanceCleaner` 强清），并在删除 WebView2 缓存目录前无条件补扫一次 `OrphansOnly`（清孤儿 `msedgewebview2.exe`/`--nvml-worker` 与提权态孤儿 ETW），再双清 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\CoreSpec`、Task Scheduler 计划任务 `\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>`（无管理员任务时零确认；存在且标准权限未带 `--no-uac` 时走 `--task-op=remove-elevated-autostart`；取消或带 `--no-uac` 诚实返回 `ok: false, elevatedAutoStartRemoved: false, errorCode: "ELEVATION_REQUIRED"` 与非 0 退出码）及普通/提权双套 WebView2 缓存目录（`WebView2\`、`WebView2-Elevated\`），保留 `%USERPROFILE%\.lixing\corespec\`；
  - `--verify-offscreen=<outDir>`：普通权限、隔离桌面的全链路验收。独立的设置、账本、治理存储和 WebView2 用户目录；生成五主题、快览和各视图实图，验收资源加载、粘性表头、软件绘制状态和三轮卸载。磁盘子页另记录采样与表格实际显示容量的行数，不以有无温度或固定盘作为通用通过条件。只有完整验收注入检查脚本，不向常规主窗和驻留测量暴露自检接口。
  - `--verify-dummy-target --seconds=<N>`：仅等待、不显示界面。完整验收只运行当前核鉴映像的内置替身，兼容忽略旧 `--test-target` 的路径值，不从参数或目录启动旁置程序；孤立的验收参数应拒绝，不唤醒日常实例。创建并成功绑定随关闭清理的 Job，核对替身 PID、创建时间和存活状态后才开放必要控制；任何真实用户进程、批处理、提权、自启、更新、文件选择或治理动作均不得作为离屏写入对象。退出时核对替身已结束。
  - 主循环和按需刷新可能同时退场。处理器读数使用每次调用持有的目标区，退出时不释放读取中的存储；已退出的引擎不接受新的手动刷新。
  - `--self-bench=35` 与 `--self-bench=35 --warm-exit`：冷态或预热显卡采样、确认释放后独立观察 35 秒。只测采样和内存内图标绘制，不创建浏览器或通知区实例。验收线为 `avgCpuPct < 0.10`、`maxPrivateWsMb < 45.0`、`sampleP95Ms < 5.0`、`gdiDelta <= 0`、`userDelta <= 0`、`handleDelta <= 10`、`maxWebViewProcessCount == 0`；预热未采或退场超时按失败处理。延长观察至 180 秒或 300 秒不放宽上限；保留程序真实回收节奏，不在末次读数前清工作集或强制垃圾回收。真实 WebView2 的打开、暂停、关闭和驻留另测，不将两种内存数字混用。

## 2. L0 原生系统托盘微图标（五档 DPI + 独立任务栏主题 + 零泄漏重构）

**CPU 缺测**：服从[多组与缺测口径](telemetry-and-metrics.md)。快览、历史微图、托盘图标和悬停文字都应区分 CPU 未读到与真正空闲，不显示为 0%，频率缺失时不拼接空的 GHz；内存、独立的进程消耗与其他仍可用的指标继续正常工作。保持图标复用和无焦点。

### 收起、退出与未提交编辑（2.1）

**来源与取舍**：常驻优化实测发现，「关闭主窗」有时是暂时收起，有时会销毁页面。主窗在其他页面时，治理表单里也可能还有未提交的编辑。用户希望日常收起轻快，同时不因为腾出资源而丢掉工作。选择在**仍有原页面、有真实改动、用户主动执行可能丢弃编辑的操作**时才提供选择。不设置第二份草稿库，不把规则路径、输入值或可执行的操作搬到宿主、磁盘或新权限实例，不为保稿擅改释放时间。

- 点击 × 或 Alt+F4 时先按当前设置和浏览器实际启动配置判断：延时释放说明多少秒后丢失，立即释放、切换加速后需重建、关窗即退出分别说明实际后果。保持挂起且无重建需求、普通最小化、只看未改、改后复原均不打断。已触发的系统关机、外部接管、浏览器故障和强制终止不等待用户确认。
- 关窗按动作开始时确认的后果执行；已隐藏后才抵达的设置不能把这次「保持挂起」追改为立即/定时释放。若保留中有草稿或尚未收到页面回执，窗口重开时即便界面加速设置已变化，也先恢复原页面，再次关窗才按新策略提醒。
- 有改动时在原页用 C29 询问，默认「继续编辑」，Esc 同取消；「最小化保留」只最小化当前窗，不进入收起计时；另一项明确同意仍然收起或舍弃并退出。延时释放仍可在到期前重开同页，取消托盘手动释放不取消已有计时器。后台到期不弹窗、不自动应用操作。
- 原生窗口关闭请求按当前页面和独立请求号配对；页面只回报本轮选择，不能自主发起退出或提权。连点、取消、重建、改策略或外部重新打开后，旧答复不能关闭后来页面。未就绪、断连或无响应的页面不得造成无限等待。窗口关闭和托盘动作不在采样热路径轮询编辑状态。
- 由宿主发送 `window.closeCheck`，页面用 `ui.closeDecision` 传回同一 id 与 `prompt / cancel / minimize / proceed`。收到已展示的回执后不限时，第二次 × 取消本次问题。1.5 秒内完全没有答复先保留窗口并提示；同一页、同一动作、同一释放策略在 15 秒内重试仍无响应时才执行。切换目标或重建不能复用旧决定；原生托盘不接受最小化作为退出或提权的凭据。
- 在主控台内清缓存、应用更新或切换到管理员实例前，真实编辑也要得到保护。原生托盘退出、切换管理员及快览切换管理员不能默默丢掉已知草稿；有已挂起页面时不为检查编辑主动唤醒它。不改变系统授权与单实例交接协议。明确选择舍弃也不代表提交任何修改。
- 离屏验证用隔离配置和真实窗口的 `Form.Close` 触发，覆盖跨页、最小化、取消、定时与立即释放、重建提示、退出提示、重开和迟到设置。留存 `29_close_choices.png`；托盘退出/提权只验证选择有效性，不发起提权。
- **验收**：对每种释放偏好覆盖无修改、编辑、改回原值、取消、继续、最小化及再次关闭。测试当前窗口与后台、过期回复、草稿保留、倒计时、消息缺失、提交期间与真实浏览器退出。高权限和更新入口用测试替身验证决定，不在真实用户环境触发。

### 仅本次释放主控台（2.1）

有些人希望关窗后一直保留页面，偶尔又需要为大型任务腾出资源。**不代改这类偏好**。在主控台已收起且仍保留页面时，托盘右键菜单在「显示 / 隐藏托盘快览」下方提供「释放已收起的主控台」。主窗正在显示、仅最小化、尚未打开、已释放或正在退出时不显示。它与关窗计时到期共用卸载逻辑；不退出核鉴、不清理缓存、不改关窗设置、采样开关、治理或网络记录策略，不结束非本实例的进程。不承诺释放特定数量的内存或显存。

每次收起有独立标识，页面收到 `lifecycle:paused` 后随收尾流程回报 `ui.suspending: {id, hasEdits, hidden}`，只含本次标识、待提交编辑标志和页面当时的 `document.hidden` 状态，不传编辑内容。没有待提交编辑时点一下即可释放。智能治理、规则、选核等有实际编辑或未确认有无编辑时，改为子菜单，明确二次选择「释放并舍弃未提交的编辑」，也可直接移走取消。没有编辑回报不阻塞后续计时和关闭。入口绑定这一次收起；点击后在生命周期锁内重查标识和状态。重开（包括同页再次收起）、已计时释放、重复点击和退出竞态均不影响后来的页面。

**验收**：用独立目录和普通令牌复现黑金、500 ms、允许界面加速、持续记录偏好及保持挂起；不请求提权，不开启需要管理员权限的跟踪。检查关窗超过 20 秒未卸载、页面响应与热重开、旧入口失效、仅本次释放、实际浏览器进程退出、下次重开沿用原偏好。允许加速只说明未强制软件绘制，不据此断言运行时选择了某种图形设备。与 20 秒默认路径、立即释放和纯采样三种测试分开记录。

诊断示例：`--verify-offscreen=<空目录> --residency-cycles=1 --observe-tray-release --observe-idle=35`。该路径固定使用模拟设置，限一次循环，不与默认关窗观察混用。离屏主控台的自启状态使用固定的只读样本及明确的测试事件，不读取本机已登记的开机任务；不创建通知区图标。释放入口使用同一原生菜单项的点击事件，记录浏览器树、收起前后 CPU 和私有工作集，不能把隔离点击说成用户桌面的通知区实点。

收起时先保存窗口位置并隐藏，避免页面回报无编辑后仍接收输入。刷新间隔未提交的数字和滑动中的值同样视为待提交编辑。手动释放出错时，记录错误并从托盘给出非模态提示。卸载日志只说明宿主视图已释放，不能把有限等待当作操作系统已回收整个进程树的证据。

### 图标与菜单
- 依托 WinForms `ApplicationContext` + `NotifyIcon` 运行，零主窗常驻。
- **精准五档 DPI 与独立任务栏主题感知**：通过 `GetSystemMetricsForDpi(SM_CXSMICON = 49, dpi)`（保留回退）精确匹配 `16 / 20 / 24 / 28 / 32px`（及 `>32px` 兜底）；`SystemThemeHelper.GetTaskbarLightTheme()` 读取 `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\SystemUsesLightTheme`（回退 `AppsUseLightTheme`），收到 `ImmersiveColorSet` 时无论 `ThemeFollowMode` 为 `manual` 还是 `system` 均无条件重读并强制刷新托盘图标；深色任务栏（`#0C141C` 底 + `#4E6A82` 框）与浅色任务栏（`#FFFFFF` 底 + `#2B4257` 框）分别使用高对比专属色板与色觉友好色表。
- **4 种零遮挡实时动态样式与纯 `LockBits` 点阵**：取消右上角遮挡角标，改以 4× `FillRectangle` 整像素外框 + 顶缘告警灯带（`warn` 琥珀框 + `y=0..1`；`crit` 绯红框 + 16/20px `y=0..1` 不侵占 `matrix` 首行、24/28/32px `y=0..2`）：`bars`（16px 双宽柱、20px 双宽柱+活动条，24/28/32px 四柱）、`rings`（4× 离线超采样仅绘内环配 `WrapMode.TileFlipXY`，外框 1× 锐利）、`matrix`（16/20px 2×2、24/28/32px 4×4）、`digits`（全程纯 `Bitmap.LockBits` 直接写 BGRA 像素缓冲，0 `Graphics` / 0 `Font`，4×7 / 5×9 / 6×11 / 7×13 / 8×15 点阵数字 + 底部 2–4px 内存条）；提供 `tray-preview-grid.png` 自动化生成。
- **Tier-0 独立节流、不可变键缓存与 `DestroyIcon` 零泄漏**：`RefreshTrayIcon` 按单调时钟约 1 秒的绝对截止时刻刷新，允许调度误差 ±50ms，不因上一帧稍晚就再等一整秒，也不连续追赶（健康跃迁、`ImmersiveColorSet`、`TaskbarCreated`、`WM_DISPLAYCHANGE`、样式变更传 `force: true` 穿透）；不可变 `TrayVisualKey` 含 `Size / Style / TaskbarLight / IsColorVision / HealthLevel / CpuBucket(数字 1%、圆环 2%、柱形按实际像素) / MemBucket / DiskBucket / NetBucket / MatrixTierMask(uint)`；按可见内容生成键：16px 柱形、圆环、数字忽略磁盘和网络，矩阵只取当前尺寸 4 或 16 格的最高档，柱形键与绘制共用像素取整函数；CPU、内存 85% 变色点单独参与判定。按 `size` 复用 scratch `Bitmap`；`RenderAndApply(..., Action<Icon> apply)` 严格保证 `_notifyIcon.Icon = newIcon` 先于旧 `Icon.Dispose()` + `DestroyIcon(prevHicon)`，回调异常时释放新句柄，保留旧键和旧图供重试；60 秒压测 GDI/USER 句柄增量 `<= 2`。
- **`NotifyIcon.Text` 防崩截断与权限标识**：`BuildSafeTooltip(frame, isElevated, netRateUnit, isPaused)` 管理员态首行展示 `核鉴 CoreSpec（管理员）`，经统一截断函数强制 `<= 127` 字符，防止 `.NET` 抛 `ArgumentOutOfRangeException`。上下行分开，单位跟随快览；托盘与主控台切换暂停时，提示即时标出「已暂停」，菜单改为「恢复采样」，避免把上次读数当实时值。
- **Shell 重启自愈（含 UIPI 跨完整性消息放行）**：`ShellEventListenerWindow` 创建句柄后立即调用 `ChangeWindowMessageFilterEx(..., MSGFLT_ALLOW)` 放行 `TaskbarCreated`、`WM_SETTINGCHANGE` 与 `WM_DISPLAYCHANGE`（根治管理员运行下资源管理器重启后托盘图标永久消失的故障），捕获 `TaskbarCreated` 后自动传 `force: true` 重建托盘图标并安全收起 L1 HUD，`WM_DISPLAYCHANGE` 同步触发重绘。
- 原生 Unicode 右键菜单：打开完整主控台、显示/隐藏托盘快览、**治理引擎 / ProBalance 快捷开关与状态**、**固定权限槽**（标准态可点 `切换为管理员运行`—主窗未开时以 `surface="tray"` 无损提权不抢焦；管理员态展示禁用项 `✓ 当前为管理员权限运行`）、切换托盘样式（4 选 1，走原子 `SettingsStore.Update`）、暂停/恢复采样（同步向 L2 推送 `isPaused`）、**三态自启子菜单 `开机自动启动 ▸`**（`关闭` / `标准权限（静默驻留）` / `管理员权限（免确认弹窗）`，纯标准账户禁用第 3 项）、退出核鉴（退出及提权交接前均先排空治理队列并条件恢复临时抑制与电源方案）。

## 3. L1 纯原生无焦点托盘飞出 HUD（零 WebView2、零 GPU，多屏混 DPI 防裁切）

- 自身 CPU 计数未就绪时只显示内存等已有数据，CPU 用「—」；健康状态未知时不用健康绿。

- **等到有速率再入榜**：首轮和恢复后的进程可能还没有同一实例的差值。CPU、磁盘排行排除这样的行；整榜尚未就绪时明确提示正在采集，暂停时不暗示仍在采样，空榜没有行定位、悬停锁定或可点击的假进程。内存、提交、网络和卡片的整机数据仍可立即使用。收到下一份有效数据后自然更新，实测为零的进程仍可列入。按 [采样契约](telemetry-and-metrics.md) 区分未测与空闲。
- 点击快览的当前进程优先于先前主窗内的回放和检索弹窗，保留原有筛选、暂停状态后按最新点选的实例定位；只打开主窗则保留原浏览位置。
- **压力回顾**：托盘提示和快览标题的告警给出首要指标。快览从既有历史中找最近一条压力或尖峰，只有至少两个刻度且确有事件时，利用固定区内的紧凑入口显示时刻、指标和「回看」；不挤走自身占用或主按钮、不移动排行。当前压力不同于历史尖峰，暂停前的读数不能说成还在持续。点击以当时显示的刻度打开负载对照；已出窗口时明确提示并展示最新可用数据。快览保持无焦点，未主动点击不创建主窗。
- 极小工作区先使用紧凑版，再按可用尺寸整体缩放。不能在窗口已受屏幕限制时，仍按高于可用高度的下限绘制内容，导致底部入口不可达。
- 首次建窗或卸载后冷开时，只有初始快照和设置的 `ui.ready` 回复已排队才算宿主准备好；之后再发送快览定位。显式快览目标不再作为旧会话额外恢复一次。卸载重建或权限移交后，若原目标不在当前主表，也按 PID 和创建时间走同一核验，不合成默认权限。
- **数字和文字层次**：保留等宽主数值、核编号和 PID；含中文的卡片副行、进度条、进程指标、底部统计与标题统一用 Microsoft YaHei UI。数字与 GiB、MiB、ms、核等单位间留空。排行榜依实际排序显示处理器占用、专用工作集、提交量、进程 I/O、实时网速或网络连接数；没有 ETW 网速时不把连接数称作流量。内存排行保留专用工作集和提交量，按指标为名称和量值分别预留空间。重复点击当前排序卡不触发持久化。
- **区分同名进程**：在当前可见的前 3/5 行中，名称相同（不区分大小写）的行另列 PID，保留整行点击与悬停 PID。创建时间未知时显示「未确认」，不猜测身份。底部「自身」在采样含有主控台网页进程时标注「自身含界面」，CPU 直接使用该帧的合计占用，内存取宿主与界面私有工作集之和。全进程采样中经 PID 和创建时间匹配的传感器子进程已计入宿主，不再累加；只读到托盘宿主的初始样本不冒充全进程统计。
- **网络卡与托盘提示**：和主控台共用[十进制网速口径](telemetry-and-metrics.md)，网络卡上下行、环回、托盘提示与 ETW 排行都随字节/比特偏好切换。快览并排的上下行按较大方向选择共用单位；非零小流量不足显示精度时以小于号标示，不显示为零。磁盘和内存沿用二进制，标 MiB/s、MiB 或 GiB。
- **一眼看走向**：处理器、内存、磁盘、网络四卡利用标题和主数值右侧的空白，展示最近 30 秒内的连续实测折线与末点；上升代表负载或吞吐增加。按实际 DPI 字形测量给两行文字留足间距，下方说明行独占整宽；不足 38 逻辑像素时隐藏折线，不缩字、不改窗高、不增加点击目标。CPU 时间占比、物理内存固定 0–100%；磁盘读写合计（MiB/s）和物理网卡上下行合计（随卡片换算为字节或比特速率，不含环回）各自从 0 到可见段峰值，斜率只供同卡看变化，不跨卡比较。
- **历史和动效**：仅快览有新帧并实际绘制或显式离屏截图时，从现有约 1 Hz 历史环按版本读取摘要，磁盘和物理网络一并使用对应的源时间及刻度间实收样本，不以重复推送充当采集。横坐标按真实时间差推进，右端为最新有效读数；不晚于当前帧，暂停恢复、时间倒退、无效值或超过 1.5 秒的间隔切断，只画最新连续段。末点过期或不足两点不绘图，未覆盖时段留白。波形不另加末点，避免误作独立状态灯。暂停保持最后画面，隐藏清除引用。历史趋势不新增采样、动画循环、浏览器或定时器。
- **采样与线程边界**：托盘和快览共用一个可合并的待处理 UI 刷新请求，不在队列中捕获整帧；处理时读取最近一帧，卡片、排行及网络口径都取自这一帧。进入回调先释放排队槽，允许绘制期间再到达一帧；投递失败可重试，退出后不访问界面。定位时再核对最近帧，避免主线程繁忙时命中已过期行。
- **多核快览**：保持托盘快览两行、每行最多 16 格。32 个逻辑核以内逐核显示；超过时按采样顺序每 `ceil(N/32)` 核一组，末组保留余数，标题明示逻辑核总数、组宽与峰值口径，格内数字为从 1 开始的组号，色条取该组最忙逻辑核的负载及核型。查看单核明细仍进入主控台，不通过扩高快览挤掉排行。
- **指向即稳，整行定位**：为便于从快览直接定位突发占用，指针进入有数据的排名行时锁定最后实际绘出的榜单及网络口径，标题显示该行 PID 及「移开刷新」提示；行间空隙提示排行已定格。行间移动不中断，指针离开榜单、切换排序或收起时解锁并回到最新快照。其余卡片不受影响。单击整行与右侧定位按钮等价，按最后绘出的 PID 与创建时间配对检查最新采样；无有效身份或不再匹配时原位提示，不按 PID 猜测。收起清除榜单、命中区与帧引用，不为榜单定格或持续悬停运行计时器。
- **多屏混缩放、无焦点拖拽与最后位置记忆**：弹出前经 `MonitorFromPoint` + `GetDpiForMonitor` 取得目标屏真实 DPI 写入单一 `_effectiveDpi` 真源，并在 `WndProc` 拦截 `WM_DPICHANGED (0x02E0)` 同步重算尺寸与命中框（拖拽态下忽略 `WM_DPICHANGED`，由拖拽循环按光标所在屏 DPI 平滑重算尺寸，并配合 16ms 轮询 `GetAsyncKeyState` 兜底收口）；调用 `GetMonitorInfoW` 对比 `rcMonitor` 与 `rcWork` 判定多屏四向任务栏位置，外边距 `ScaleInt(8)`，先算物理矩形再经 `SetWindowPos(HWND_TOPMOST, ..., SWP_NOACTIVATE)` 原子落位，并在 `ShowWindow(SW_SHOWNOACTIVATE)` 后二次 `SetWindowPos(HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE)` 压过激活态 `Shell_TrayWnd`；支持在顶栏及非交互空白区按住左键执行纯客户端无焦点拖拽（禁止 `WM_NCLBUTTONDOWN + HTCAPTION` 防抢焦；拖拽中同 DPI 保持整数抓点偏移，跨不同 DPI 屏按抓点比例平滑重算尺寸与偏移且不单屏硬钳位，松手/丢失捕获时按窗体中心所在屏 `ComputeWithCustomOrigin` 严格钳入 `WorkingArea` 并经 `SettingsStore.Update` 原子持久化 `Workspace.FlyoutX` / `FlyoutY`；下次弹出、显示变更或拔屏后按 `MONITOR_DEFAULTTONEAREST` 安全恢复）；双击顶栏空白区可一键清除自定义坐标回归托盘智能吸附；逻辑宽 `424px`，标准态（Top 5）`550px`（`1080p@175%` 稳住不降级，Footer 自底向上锚定 `H - 47` 留 `+14px` 净空），紧凑态（Top 3）`456px`，超矮屏自动等比缩放确保 100% 位于工作区内。带 **250ms 防抖** 防止“点托盘关后瞬开”；双击托盘直接唤醒 L2 主控台。
- **真·零抢焦点铁律**：窗体设置 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`，弹出使用 `ShowWindow(hwnd, SW_SHOWNOACTIVATE)`，重写 `WndProc` 拦截 `WM_MOUSEACTIVATE` 恒返回 `MA_NOACTIVATE`——无论弹出或点击内部排序/图钉/定位按钮，`GetForegroundWindow()` 均不离开用户前台应用（保护后台图形处理大户）。
- **首次创建也不能抢焦点**：不能用 WinForms 的 `TopMost = true` 重复设置原生置顶位；实测该路径会在创建句柄时调用一次激活窗口的定位操作。验收在非输入桌面先让另一窗口的输入控件持有焦点，再创建、显示、悬停和反复隐藏快览。核对扩展样式、窗口消息返回值、同线程活动窗口及焦点控件均保持正确；系统前台返回空值不算前台实证。
- **精密刻度、核心格高对比闭环、4Hz 节流与紧凑权限交互**：GDI+ 双缓冲自绘，`UpdateTelemetry` 在常规实时刷新下执行 `>= 250ms` 重绘节流（交互、显隐、暂停切换与主题切换即时穿透重绘，显式展示 `❚❚ 已暂停` 标识），色板按 `tokens.json → tokens.css → corespec-theme-overrides.css` 三级级联同步（支持 `@media (forced-colors: none)` 解包、五套主题/色觉友好、以及 `ThemeFollowMode == "system"` 跟随系统主题）；**核心格改为洁净 `SurfaceRaised` 底 + 恒定 `pal.Text`（文字矩形收缩防碰撞）+ 底缘 `Math.Max(2f, S(3f))` 离散纯色刻度条（Tier 0 绘 `DataTrack`，Tier 1..4 分别以纯 `baseHue`/`Warning`/`Danger` 占 `35% / 65% / 85% / 100%` 宽，废除 `LerpColor`）**；Top-5 行底缘增 `Math.Max(2f, S(2.5f))` 刻度轨（文本上移 `S(1.5f)`，外部净空不变）；全量文本使用 `DrawString(..., RectangleF, EllipsisCharacter)` 精确裁剪；`FlyoutSortBy`/`FlyoutPinned` 切换走 `SettingsStore.Update` 原子持久化；含健康度高对比胶囊、**顶栏紧凑权限微标**（`x: 170`，高 `22px`，标准态可点 `提权` `56px` / 管理员态只读 `管理员` `66px`，距置顶按钮净空 `>= 90px`）、图钉 Pin 置顶、关闭按钮、2×2 四维速览卡（网络卡主值与副行严格统一 `NetRateUnit`，彻底清除裸 `M` 与混制；磁盘副行补全 `MB/s` 单位；点卡切换下方排行，ETW 激活态直接显示单进程实时网速；未提权按网络排行时在列表标题行右侧 `x: 306..412` 原位渲染 `开启单进程网速 ↗` 胶囊，点击后携 `surface="flyout"`、当前锚点、图钉与网络排序触发无损提权）、物理/提交双轨条、Top 5/3 元凶列表（含四态几何形状双编码，主操作限定只读「→ 定位主控台」）、底部自耗与「打开主控台 →」按钮。
- **托盘与 L2 双向同步及硬件首帧预采**：托盘菜单切换开机自启、采样暂停或托盘样式后，向打开中的 L2 推送 `{ type: "settings.externalChanged", settings }` 与 `{ type: "autostart.changed", autoStart }`；L2 从 `ui.ready`、`view.state` 或 `view.setActive` 切入实时硬件页时，先回基本快照，再在后台调用一次 `EnsureHardwareSensorsSampledNow()`。慢卷或传感器不阻塞设置、账本与页面应答；同一次访问完成后才补推当前快照，包括暂停的首帧。切页、回放、收起或重建后旧预取失效；新增 `app.openLogDir` 打开轮转日志目录。
- **跨 UIPI 点击外部自动收起与弹出宽限期**：非 Pin 可见时以 **`SetWinEventHook(EVENT_SYSTEM_FOREGROUND)`** 为主监听任意前台切换（原生跨 UIPI，点管理员窗口也能可靠收起），辅以极简无托管分配的 `WH_MOUSE_LL`（仅比对 HUD 矩形并 `PostMessage` 异步收起），一旦隐藏或开启 Pin 立即卸载全部钩子。每次 `ShowNearTray` 递增 `_showGeneration` 并记录 `_lastShownTick`：`EVENT_SYSTEM_FOREGROUND` 在弹出后 `400ms` 宽限期内及拖拽中静默忽略（根治 Windows 11 托盘/溢出区/右键菜单异步归还前台焦点导致的秒关），`WH_MOUSE_LL` 在拖拽中与 `80ms` 同击防抖内跳过；所有 `WM_APP_DISMISS` 均在 `wParam` 携带 `_showGeneration`，`WndProc` 仅在代际一致且 `!_isDragging && !_pinned && Visible` 时收起。

## 4. L2 WebView2 生命周期状态机、26 项工作区记忆与零端口安全桥
- **默认软件绘制与跨权限目录隔离**：默认向 WebView2 传入 `--disable-gpu --disable-gpu-compositing`，不把浏览器参数等同于整机零显存、零合成开销或固定内存收益。设置页可选择允许硬件加速，实际渲染方式仍由系统和运行时决定。当前窗口继续按创建时参数绘制。若保存的选择已变化，关窗时即释放浏览器，即便普通关窗策略为保持挂起；下次打开时按新参数创建。改回原选择时沿用普通释放策略。挂起期间从托盘改动的设置在复用主窗时重新同步。`UserDataFolder` 按权限隔离：普通权限 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2\`，提权运行 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2-Elevated\`；窗口背景与 `DefaultBackgroundColor` 从当前主题 `Canvas` 读取，避免首帧闪屏。
- **冷启动原生加载遮罩与首帧主题预注入**：首次创建或释放后重建主控台时，先创建并展示 `_form`，在非离屏模式下立即挂载独立无边框 Owned 非激活加载窗 `ConsoleLoadingOverlayForm`（`Owner = _form`、`ShowInTaskbar = false`、`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`），在 DWM 中严格位于 `Chrome_WidgetWin_0`（含硬件加速 DirectComposition）之上，零 Airspace 穿透、零抢焦点，同时保持下层 `_webView.Visible = true` 正常完成初始化与 `rAF`；按阶段同步展示 `正在初始化界面运行环境…` → `正在启动主控台引擎…` → `正在加载监控面板与实时遥测…` 与主题一致的进度指示（减动效、高对比或系统关闭客户端动画时静态绘制无定时器）。`OnWebResourceRequested` 在返回 `index.html` 时按当前解析的主题/配色/色觉/减动效配置预注入 `<html>` 属性与底色，消除浅色或黑金冷启暗青闪烁。前端首帧绘毕经 `ui.firstPaint` 撤除加载窗（`NavigationCompleted` 后 `1200ms` 兜底自动撤除，并在失败/挂起/销毁/退出全路径解绑宿主事件并释放资源）。
- **26 项 `WorkspaceState` 原子持久化与异 DPI 安全恢复**：
  - `SettingsStore.Update(Action<AppSettings> mutator)` 为全部 4 写源（`settings.save`、`workspace.save`/`tablePrefs`、Flyout 排序/置顶/拖拽坐标、托盘菜单切样式）的唯一锁内原子更新入口；`settings.save` 仅在视觉/采样/自启字段实质变化时触发 `_onSettingsChanged`，表宽/顶舱/工作区静默更新不重建托盘图标；
  - `AppSettings.Workspace`（`WorkspaceState`）持久化窗体几何（`WindowX/Y/Width/Height/State`，屏蔽 `FormWindowState.Minimized` 改读 `RestoreBounds` 且按目标显示器中心点 DPI 计算 `MinimumSize`）、`ActiveView`、`RailCollapsed`、`ClusterFilter`、`CoreFilterIndex`、`CameraYaw/Pitch/Zoom`、`TimelineMetric`、`ProcessCategory`、`ProcessSearch`、`NetDomain`、`NetSearch`、`ServiceSearch`、`AboutTechExpanded`、`DrawerTab`、`FlyoutSortBy`、`FlyoutPinned`、`FlyoutX`、`FlyoutY`；`workspace.save` 用 `JsonElement.TryGetProperty` 精确区分缺省与显式 `null`，宿主 500ms 统一防抖并在 `OnFormClosing`/`SuspendToTrayAsync`（发 `lifecycle: paused` 后短等待前端 flush）/ `DisposeSyncWithBrowserWait`/`ExitCleanly`/提权交接前同步执行 `FlushPendingWorkspaceState()`；
  - 严格三层恢复优先级：**`ElevatedHandoffSnapshot` > `AutostartTakeoverSnapshot` > `AppSettings.Workspace` > 默认值**；构造时从 `Workspace` 预热 `_viewFilter`；`ui.ready` 顶层返回 `workspace`、`isPaused` 及仅宿主内存、不落盘的 `sessionRestore: { selectedPid, selectedCreateTime, drawerTab }`（同进程释放重开校验 `(pid, createTime)` 存活后恢复抽屉）。
- **显式异步状态机**：`Unloaded → Initializing → Active ↔ Suspended → Disposing → WaitingBrowserExit → Unloaded`：
  - **打开失败不打断工作**：首次启动、再次启动、交接唤醒、托盘菜单或双击、快览打开或定位进程、原窗重开均观察打开结果。若缺少 Microsoft Edge WebView2 运行时，明确提示安装或修复后从托盘重试；其余失败只提示重试和查看日志，不臆断原因。复用系统托盘通知，每次失败最多一条；系统屏蔽通知时右键首项仍显示重试操作和提示，成功后恢复「打开核鉴主控台」。后发请求取代旧请求的提示，退出后不再通知。不显示阻塞对话框、不自行提权、下载、安装、打开网页或循环重试；原生托盘及快览仍可使用。
  - **关窗到托盘**：停止实时投递、保存几何后，必须先隐藏 WebView2 子控件再隐藏父窗。反过来会让 WinForms 报告子控件不可见，而浏览器仍认为页面可见，不能满足 [TrySuspendAsync 的要求](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2.trysuspendasync)。通知页面 `lifecycle:paused` 停止绘制、冲刷待保存布局。收到本次编辑状态与真实隐藏回执即继续，不用固定休眠猜完成。
  - **页面可见性和消息可能乱序**：若页面先收到收起消息，先回报当时的编辑状态，在 `visibilitychange` 确认隐藏后用同一标识和编辑快照补报一次；恢复或下一次收起取消旧的补报。若先不可见，只需回报一次。宿主接受同轮隐藏状态向已隐藏推进，不允许迟到的回报抹掉草稿。收尾最多等 250 ms；缺编辑回报按未知处理，不支持可见性回报也不无限等待。
  - **保留与真正挂起分开判断**：需要保留的页面向浏览器请求挂起，立即卸载的不必先冻结。宿主的 `Suspended` 只表示窗口收起、主窗采样与投递停止、页面还在；运行时不支持、拒绝或暂未完成挂起时，仍保留原页和草稿，继续按用户的到期策略处理，不反复请求、不因拒绝而丢弃页面。普通最小化只降低内存目标，与关窗和用户暂停采样独立。
  - **挂起超时**：单次运行时请求至多占用窗口切换通道 500 ms，超时不销毁页面、不影响到期释放、重开或退出。同一浏览器未完成前不叠加挂起请求；过期回调只能处理本代的可见性，不唤醒已再次收起的页面或新建的浏览器。
  - **恢复**：唤醒原页并恢复可见性，以 `{type:"lifecycle", state:"active", isPaused}` 同步采样暂停状态。按[浏览器内存目标契约](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2.memoryusagetargetlevel)由成功的挂起与恢复配对管理内存级别，不在已挂起时另设 Low。
  - **验收**：在支持挂起的运行时，默认软件绘制的 20 秒宽限期和允许加速的保持挂起两条路径都要核实页面隐藏回执、挂起请求返回值与浏览器在保留开始、结束前报告的 `IsSuspended`；不能在冻结期间执行网页脚本来探测。内存目标仅作辅证。热恢复后确认同一浏览器、页面可见、未继续冻结，草稿与暂停状态可用，再核实释放后子进程退出。普通桌面最小化不应用离屏收起结果代替。
  - 空闲达到阈值（默认 20 秒，可配置 10s / 20s / 立即 / 不释放）后进入 `Disposing → WaitingBrowserExit`：记录 `BrowserProcessId`、`Dispose()` 控件与环境，**等待 `CoreWebView2Environment.BrowserProcessExited`（带 PID 退出轮询超时兜底）完成后才回 `Unloaded`**，杜绝重开撞 `0x8007139F` 锁冲突；
  - 延迟释放仅在持有生命周期锁、计时器仍属于本次挂起且窗口仍挂起时执行；旧浏览器退出事件不得完成新实例的退出等待。清理缓存前亦必须沿此状态机等 `BrowserProcessExited` 彻底释放文件锁后再删目录。
  - **损坏窗口的恢复**：只有本次浏览器或主渲染进程确实退出、控件已销毁或恢复时发现控件失效，才放弃复用；初始化尚未收到 `ui.ready`、正常挂起、子框架/GPU 异常和短暂无响应都不视为主窗损坏。旧实例迟到的失败、消息和退出通知不能污染新实例。失败时停止主窗推送与专页采样；隐藏或最小化状态只释放（最小化则保留原位重开按钮），绝不自动弹窗、激活或还原。主窗处于可见且非最小化状态时，在限流窗口内（60 秒最多自动恢复 2 次，退避 `600ms → 2000ms`）先在原窗显示「正在自动恢复…」及可立即触发的重开按钮并自动尝试重建（仅在原窗仍为前台时激活，避免抢焦点）；用户在此期间关窗、最小化、手动重开或正式退出时立即取消排队恢复。自动恢复失败或触发限流熔断后停止循环，原位保留「重新打开主控台」按钮供手动恢复。用户点重开或从托盘再次打开时，先按退出流程释放旧实例，单次请求至多新建一次；正式退出优先于排队重开。
- **零监听端口安全桥与 IPC 终极契约**：
  - 进程 CPU Sets 接受一组原生 ID 或旧全局逻辑编号，后者只在逻辑编号和映射后的原生 ID 在整机各自唯一时有效。不存在、占位或歧义均拒绝整组，不凭同号组内位推测。
  - 虚拟源固定为 RFC 6761 安全非路由域 **`https://corespec.localhost/`**；
  - `AddWebResourceRequestedFilter("https://corespec.localhost/*", All)` 拦截全部前端（含 `ui/modules/gpu.js` 与 `ui/modules/rule-editor.js`）与 `LixingComponents` 资源，从程序集 `EmbeddedResource` 每次构造独立不提前释放的 `MemoryStream` 交给 `CreateWebResourceResponse`，响应头注入完整 MIME 与严格 CSP（`default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'none'`）；
  - 拦截 `NavigationStarting`（仅放行 `https://corespec.localhost`）与 `NewWindowRequested`（`Handled = true`），关闭 `AreHostObjectsAllowed`、默认右键菜单、缩放与自动填充；
  - `WebMessageReceived` 用 `Uri.TryCreate` 严格校验 `Scheme == "https" && Host == "corespec.localhost"`，所有命令走 `{reqId, cmd, payload}` 并返回结构化 `{reqId, ok, errorCode, win32Error, message, data}`；`AllowedViews` 保持既有 7 项（绝不新增 `"gpu"`，显卡页走 `hardwareSubTab="gpu"`）；`MainConsoleHost.GetULong` 兼容解析规范化 `0x` 十六进制与十进制 64 位无损字符串；
  - 每次主控台创建保留独立的消息代次。命令回复及下载进度绑定收到请求时的页面，即使旧任务在关窗重开后完成，也不能向新页面投递；热恢复仍是原页面。仅保留业务的实际结果，不重放旧命令。同步投递前和跨线程到达界面后都检查代次。命令入口统一检查离屏权限，按视图、进程、设置、治理和更新职责处理。
  - **2.1 查询**：`process.search`、`process.ruleTargets`、`history.leaders` 为按需只读命令，分别用于快速定位、规则候选和同期读数，随常规采样状态明确返回空值或不可用，不授予进程控制权限。`ui.firstPaint` 用于页面首帧渲染完成后通知宿主撤除冷启加载遮罩（绑定当前页面代次，纳入离屏白名单）。
  - **2.0 的进程调度与文件选择**：
    1. `process.setGpuPriority`：接收 `{ pid, createTime: "<decimal-u64>", priority: 0..5, name? }`（`name?` 仅用于显示/日志，严禁传作后端保护信任身份），委托 `ProcessController.SetGpuPriority` 返回四态回读结果；
    2. `dialog.pickExecutable`：来源校验后**严禁在 `WebMessageReceived` 回调内同步弹模态框**，必须经 `_form.BeginInvoke` / `SynchronizationContext.Post` 脱离回调后于主窗 STA 线程依附主窗 Owner 弹出单选 `.exe` 对话框；限制单次在途防重入，弹窗返回前核验主窗存续与未销毁/未导航；仅返回路径不执行不加载（`{ canceled: true, path: null }` 或 `{ canceled: false, path }`；`_offscreenNoActivate` 直接返回 `{ canceled: true, path: null }`）；
  - **既有 IPC 向后兼容演进**：`view.setActive` / `view.state` / `process.select` 新增可选 `networkFocus?: { pid, createTime: "<decimal-u64>" } | null` 直通 `SystemTelemetryEngine.ApplyViewDemand()`；`process.inspect` 拼装 `ProcessController.InspectGpuPriorityCapability` 与 `ProcessGovernanceEngine.TryGetActiveWatchdogIo`；`startup.list` / `service.list`（保持单数）返回扩展元数据；`governance.saveConfig` 拒绝空 `{}`、保留 `{ config }` 兼容并按串行锁局部合并总开关与三卡草稿；`governance.restoreProBalanceNow` 无参保旧 `ProBalance` 批量语义，单目标 `{ owner: "Watchdog", pid, createTime }` 必带完整身份禁误扩批量。

## 5. 单文件、构建校验与托管堆

- **退场不打断交互**：切出硬件页只停止自己的采样并释放原生缓冲、计数器和传感器，不等待全进程终结器、不强制全堆回收、不清空其他页面的工作集。关闭主窗按选择的保留策略暂停或卸载，短时收起再打开优先保留热页。过空闲宽限期后，释放低频层工作缓冲和不再需要的强引用。不能只依据工作集下降判定内存回收效果，须分别对照提交、堆分配、交互与再开耗时。
- **突发负载退场**：不对自身调用工作集清空。只有已卸载浏览器、连续回到轻量托盘至少 20 秒、重型缓冲已释放，且未暂停、未开启治理、未打开快览或主窗，才评估一次堆压力。普通 3 次和密集 12、20 次离屏开关对照中，重复打开可能留下超过五分之一的碎片。堆达 32 MiB、最近一次 GC 留下至少 8 MiB 碎片，或 GC 提交达 24 MiB 且（堆达 16 MiB 或碎片占提交的 20% 以上）时允许一次紧缩。回收在采样锁外，每隔至少两分钟，普通开关无需触发；不启用额外计时器。无需为显示更小的工作集让日常交互承担内存换入成本。

- **运行时一致性**：按项目入口保留 `net10.0-windows`、x64、WinExe。自包含单文件固定使用 .NET 和 Windows Desktop **10.0.16** LTS（支持期至 `2028-11-14`）及同版宿主；轻量包使用框架依赖单文件（`RollForward=Minor` 兼容任意 `.NET 10.0.x` Desktop Runtime）。自包含包不会随系统安装运行库自动更新，需按官方补丁节奏升级 `CoreSpecRuntimePatch`。
- 将运行时补丁纳入增量构建缓存键。发布前从实际单文件的 Bundle 头（格式版本 `6`）读取内嵌依赖及运行时描述，确认自包含包两份清单的框架版本与项目锁定值 `10.0.16` 相同、轻量包 `runtimeOptions.frameworks` 声明 `10.0.0` + `rollForward: Minor` 且不含 `includedFrameworks` / `coreclr.dll`；不一致时拒绝替换上次成功产物。构建回执记录核对过的补丁版本或轻量运行时口径。
- **输出事务**：组件先核验，测试与发布分离。在独立暂存目录完成单文件打包、摘要、产物标识与运行时核对后才可替换 `CoreSpec.exe` 和 `build-receipt.json`。回执与实际程序一致；替换失败恢复原文件。临时文件与备份仅按本次清单处理，不按文件名模式清理指定输出目录、不结束运行中的应用，也不覆盖并行构建的暂存目录。
- **常驻验证口径**：`--self-bench=35` 为托盘渲染与采样的独立基准；`--warm-exit` 只预热并释放硬件采样，不代表曾经打开主控台。使用 `--verify-offscreen=<目录> --observe-idle=35` 可在 3 次真实浏览器卸载后观察宿主：保留正常空闲回收，不触发额外采样、手动清内存或显示用户托盘图标。记录首开/重开至 ui.ready 用时、卸载后全段 CPU、私有工作集、最后 10 秒平均值、私有提交和残留浏览器数，包含验证自身开销；仅隔离验收入口生效，不给正式运行增加计时器。
- **卸载判据**：关窗前逐代记录可达 WebView2 树中每个进程的 PID 与创建时间，关窗后同时查已记录的实例和当前可达树，不能因浏览器父进程先退出而漏掉渲染子进程。完整验证另等候浏览器根的原进程句柄。缺少根实例、身份不完整、存在残留或开启常驻观测却未取得有效样本时，不判通过。
- **版本与零内嵌符号（Release）**：以[宿主项目](../../src/CoreSpec.Host/CoreSpec.Host.csproj)的 `Version` 为发布版本，PE `FileVersion` 和 `AssemblyVersion` 在其后加 `.0`；核对「关于」页、安装回执及签名清单版本一致。`CoreSpec.Host` 与 `CoreSpec.Native` / `CoreSpec.Telemetry` / `CoreSpec.Control` 四项目在 `Configuration == Release` 时统一启用 `<DebugType>none</DebugType>` 与 `<DebugSymbols>false</DebugSymbols>`（仅非 Release 保留 `<DebugType>embedded</DebugType>`）。
- **去重 Loader 与移除 `WebView2.Wpf`**：`CoreSpec.Host.csproj` 全局设置 `<WebView2NeverCopyLoaderDllToOutputDirectory>true</WebView2NeverCopyLoaderDllToOutputDirectory>`（单文件发布由 NuGet `native` 提供根路径单份 `WebView2Loader.dll`，常规测试仍由 `runtimeTargets` 提供）；并通过 `<Target Name="RemoveUnusedWebView2Wpf" BeforeTargets="ResolveAssemblyReferences">` 从 `Reference` 移除未用的 `Microsoft.Web.WebView2.Wpf`，消除 `MSB3277` 冲突且不打包 `Microsoft.Web.WebView2.Wpf.dll`。
- **双语卫星与托管堆守恒选项**：`CoreSpec.Host.csproj` 全局设置 `<SatelliteResourceLanguages>zh-Hans;en</SatelliteResourceLanguages>`（**严禁启用 `InvariantGlobalization=true`**），并写入托管堆守恒选项 `System.GC.ConserveMemory=9` 与 `System.GC.RetainVM=false`。
- **运行时基线与裁剪（`net10.0-windows`，自包含 `10.0.16` LTS）**：自包含单文件（`CoreSpecSingleFile=true` 且 `CoreSpecFlavor != 'lite'`）固定 `RuntimeFrameworkVersion=10.0.16`（EOL `2028-11-14`），启用 `<PublishTrimmed>true</PublishTrimmed>`、`<_SuppressWinFormsTrimError>true</_SuppressWinFormsTrimError>`、`<TrimMode>partial</TrimMode>`、`<JsonSerializerIsReflectionEnabledByDefault>true</JsonSerializerIsReflectionEnabledByDefault>`、**`<BuiltInComInteropSupport>true</BuiltInComInteropSupport>`**（保活 WebView2 COM 与 `TaskSchedulerCom`）与 `<TrimmerRootAssembly Include="System.Text.Json" />`；关闭 `DebuggerSupport`、`EventSourceSupport`、`HttpActivityPropagationSupport`、`MetadataUpdaterSupport`、`EnableUnsafeUTF7Encoding`、`StartupHookSupport`、`CustomResourceTypesSupport`。跨形态缓存键 `_GenerateRuntimeConfigurationPropertyInputsCacheToHash` 纳入 `$(CoreSpecFlavor)-$(SelfContained)-$(CoreSpecRuntimePatch)` 防止 `runtimeconfig.json` 串写。
- **轻量包与缺失运行时引导（`CoreSpecFlavor=lite`）**：`scripts/build.ps1 -IncludeLite`（或 `-LiteOnly`）并行产出 `dist\CoreSpec-lite\`（`CoreSpec.exe` + `app\CoreSpec.exe`）、`dist\CoreSpec-v<ver>-win-x64-lite.zip` 与 `dist\lite-receipt.json`：
  - `app\CoreSpec.exe` 为 `.NET 10` 框架依赖单文件（`SelfContained=false`、`PublishTrimmed=false`、`RollForward=Minor`、`runtimeOptions.frameworks` 基准 `10.0.0`，不打包 `coreclr.dll` 或运行时包，兼容本机已安装的任意 `.NET 10.0.x` Desktop Runtime）。
  - 外层 `CoreSpec.exe` 为 Windows 内置 `.NET Framework 4.8` 编译的零依赖中文启动器（`src/CoreSpec.LiteLauncher/`，约数十 KB，带 `Common Controls v6` + `PerMonitorV2` 清单）：启动时严格按 `.NET 10` apphost 同根优先级探测（`CORESPEC_LITE_DOTNET_ROOT` 隔离测试 → `DOTNET_ROOT_X64` → `DOTNET_ROOT` → `RegistryView.Registry32` `HKLM\SOFTWARE\dotnet\Setup\InstalledVersions\x64\InstallLocation` → `RegistryView.Registry64` `sharedhost\Path` → `%ProgramFiles%\dotnet`），在同一根目录内要求同时具备 `host\fxr\<>=10>\hostfxr.dll`、含 `System.Windows.Forms.dll` 的非预发布 `Microsoft.WindowsDesktop.App\10.<minor>.<patch>` 及同次版本且补丁不低于它的 `Microsoft.NETCore.App\10.<minor>.<patch2>`。
  - 若缺失或版本不兼容：非交互环境向 stderr 输出 UTF-8 中文提示与官方下载链接并以退出码 `2` 返回；交互环境弹出原生 `TaskDialogIndirect`（严格 `Pack=1` 对齐，失败兜底 `MessageBox`）中文对话框，提供 `[101]` 一键跳转微软官方 x64 安装程序（`https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe`，保持弹窗开启）、`[102]` 原位重新检测并启动、`[103]` 前往下载内置 `.NET` 完整单文件版及页脚中文下载页链接（硬编码 `https://` 白名单校验）。就绪后将探测命中的根路径写入子进程 `DOTNET_ROOT_X64` / `DOTNET_ROOT`（必要时），GUI 启动立即分离退场，CLI 子命令（`--uninstall`、`--self-bench`、`--verify-offscreen` 等）等待并透传退出码；支持 `--check-runtime-json` 输出结构化探测结果。
- **发布期精准去 WPF / 设计器 / 非中英卫星（`PruneUnusedWpfAndDesignFromSingleFile`）**：挂载于 `AfterTargets="ComputeResolvedFilesToPublishList;ILLink"` 与 `BeforeTargets="GeneratePublishDependencyFile;GenerateSingleFileBundle"`（仅 `CoreSpecSingleFile == 'true' and SelfContained == 'true'`），按 `%(Filename)%(Extension)` 同时从 `RuntimePackAsset` 与 `ResolvedFileToPublish` 双集合移除：
  - 5 个纯 WPF 原生 DLL：`D3DCompiler_47_cor3.dll`、`wpfgfx_cor3.dll`、`PresentationNative_cor3.dll`、`PenImc_cor3.dll`、`vcruntime140_cor3.dll`；
  - 3 个 WinForms 设计器托管 DLL：`System.Windows.Forms.Design.dll`、`System.Design.dll`、`System.Windows.Forms.Design.Editors.dll`；
  - `zh-Hans` 下除 `System.Windows.Forms.resources.dll` 与 `System.Windows.Forms.Primitives.resources.dll` 外的全部 WPF/Design/UIA 卫星资源；
  - 仅宿主的自包含单文件发布决定是否启用裁剪，不向普通引用库或轻量 FDD 包注入 `PublishTrimmed=true`。通过 `scripts/build.ps1 -DisableTrim`（`CoreSpecDisableTrim=true`）切换兜底模式时，同步按文件名清单（含 `.NET 10` 新增 `presentationframework.fluent.dll`）从双集合移除未用 WPF/XAML/UIA/Ribbon/Printing 托管 DLL，确保 `deps.json` 与单文件清单一致。

同一验证入口附加 `--residency-cycles=N` 时，只运行 N 次「打开总览、等待就绪、保持可见、走收回托盘路径」和空闲观察，使用独立目录、默认软件渲染与关闭即卸载策略，不生成截图、不创建测试进程、不运行控制测试。另记分阶段私有提交、最近一次 GC 的提交/堆大小/碎片与累计分配，用于区分工作集变化、托管堆和非托管内存。此分项不替代完整离屏验收。

另加 `--observe-default-close` 时改用新配置的默认释放时间，经过窗口自身的关闭事件。首次关闭后在宽限期内重开，确认同一浏览器、焦点与暂停状态；再次关闭后等待实际定时释放，分开记录热恢复、收回和完整退出耗时。只作用于验证用的离屏窗体，不能改变正常窗口或用户配置。

### 2.1 L2 按页投递
用户要求在不牺牲交互响应的前提下减轻常驻开销。按页投影适用于首次握手、切页、主动请求、检查器、强制刷新和普通实时帧，不改变用户筛选偏好或历史环。
- 实时消息带 `activeView`，切页后 UI 忽略旧页推送；切页首包重新同步历史。最小化、暂停、回放仍不接受实时推送。
- 总览、硬件与打开检查器的任意页保留快速帧。没有打开检查器的硬件页不传单进程网速；其余无检查器的页面不发快速帧，侧栏健康提示随正常帧刷新。
- 总览保留既有进程筛选、稳定排序、行数上限及实时列裁剪。其他页的实时快照从同一份完整进程采样直接按用途选行，不经总览列表过滤或截断。显卡、尖峰与网络行均要求 PID 与有效创建时间一致，缺失时不按单一 PID 猜测身份。其余页面不常发整张表。全局挂起行、独立的 SelectedProcess、总进程数与专页数据保留；检查器打开不触发额外全表投递。非总览回放仅从当时已记录的进程切片查找对应行，不经总览筛选，也不从实时进程补行。规则候选见[治理契约](process-governance-and-rules.md)。
- **乱序守卫**：实时帧、快速帧和强制刷新在捕获筛选、列配置或选中状态时绑定查询修订号。切页、同页改筛选、A→B→A、列显隐、选择检查器或重新握手后，已排入 STA 的早期推送不得覆盖新结果；时间轴版本只在对应消息实际送出后推进。显式命令回复仍按 reqId 返回。
- **界面繁忙时只追最新值**：每次主窗激活期间，实时全帧和快速帧各只保留一条等待界面线程处理的推送。新帧可替换同路旧帧，迟到的旧查询不可挤掉新查询。取出待发帧后立即腾出位置，投递期间新到的尾帧仍能送达。尚未成功发送的时间轴不能当作已同步。挂起、最小化、浏览器故障或释放时清空并停用旧队列，即使复用同一浏览器，恢复后也不接收上一轮回调。命令回复、回放和主动刷新不合并。

### settings.json 的保留、恢复与保存反馈

- 「设置与记录 → 托盘异常后短时观测」初始开启，平稳时不额外遍历进程。关闭后撤销在途观测，保留已完成的历史刻度到正常过期。开关仍遵守会话保护和写入失败反馈。异常条件、观测间隔与判读见[遥测契约](telemetry-and-metrics.md#仅驻托盘时的异常后观测)。

- 所有配置入口共用 SettingsStore。只有确认文件或父目录不存在才按首次使用处理。已有文件暂不可读、JSON 损坏、根值为空，或表格配置版本 tablePrefsVersion 超过当前支持的 2 时，不把默认值写回、不移走原件、不执行自动迁移。托盘、快览、工作区及退出流程可继续使用本次会话内的设置。读取失败优先沿用上次可用值；高版本配置只取能识别的值供本次使用。
- 每次读取或修改都重新检查原件，无后台轮询。原件修复、解锁或换回受支持的版本后，以磁盘为准，不回放会话内的旧操作。原有浅色金色方案和表格 v1 的迁移保留；写入时保留根、工作区、表及同一列 ID 上不认识的扩展字段，不将这些扩展传入主控台。
- 从托盘恢复已挂起的页面或重新加载主控台时，在向页面发送设置前同步应用同一份配置到托盘和采样器。原件恢复后的开关与采样间隔不依赖用户再改一次设置才生效；仅修改配色、列宽等无关项不重置采样窗口。
- **托盘更改不能丢**：在主窗暂停投递后变更自启或治理状态，保留最后一次自启结果、合并治理变更；热恢复先发送当前设置和暂停状态，再分别补发一次 `autostart.changed` / `governance.changed`。冷启动以就绪时的最新配置为准。没有变更的热恢复不额外访问计划任务或枚举电源计划。恢复网络抽屉和端口筛选所需的采集范围，不能把隐藏、历史或上个页面的焦点当作新请求。
- **自启写入跨窗口完成**：`autostart.set` 的请求号只属于发起页面。原页面暂时挂起时，恢复后结清该页的请求，再同步最近一次状态。若页面已重建，只向当前页面发送脱敏的 `autostart.changed`；未就绪时保留到初始化或恢复。关闭页面不等于撤销已发出的系统变更，失败也应同步已有的回读结果。
- 正常窗口重复收到移动、调整、关闭和卸载通知时，只把有效且变化的窗口位置和最大化状态加入保存队列；同一设置文件重写结果与磁盘相同时不创建临时文件或替换原件。
- 同目录独占创建临时文件，写完复核原件未变再替换；首次创建不覆盖同期出现的文件。显式修改通过 Update 的 persisted 结果区分已保存和未保存。未保存时，IsSessionOnly 为真表示仅本次会话有效；为假表示可读配置写入失败，沿用原值，不应显示“已保存”。托盘自动操作及退出不因配置 I/O 失败中断。
- 即时 `workspace.save` 与 `settings.save` 从同一次写入结果区分 `OK`、`SESSION_ONLY` 和 `SETTINGS_WRITE_FAILED`。工作区写入被拒绝时保留当前操作、说明下次打开可能恢复原布局，连续失败不反复弹出。仅排队尚未尝试写入时只能回答已缓存。若有效配置重新可读，主控台同步磁盘上的主题和采样等偏好，不用旧的会话偏好覆盖它，也不打断正在查看的页面。
- 主窗挂起和页面卸载都只提交仍在防抖队列内的表格布局。没有改动的表不发保存请求，不覆盖其他入口后来写入的设置；同一轮更改最多提交一次。列宽、显隐和排序的保存反馈与工作区一致。

### 2.2 混合架构 E 核自我调度、受限 NVML 隔离与托盘内存回收

- **默认 E 核硬亲和自我调度（`preferEfficiencyCores`，默认 `true`；宿主、`--nvml-worker` 与所属 WebView2 统一硬锁 E 核）**：
  - **拓扑分级、LP-E 孤岛排除与小核池降级**：`SelfSchedulerPolicy.BuildAffinityPlan` 先核验混合架构拓扑（`IsHeterogeneous && ECoreCount > 0 && PCoreCount > 0` 且所有 E 核具备唯一非零 `CpuSetId` 及有效组内逻辑索引）。当 `eCores` 内存在 `>= 2` 个 `EfficiencyClass` 档位（即 P+E+LP-E 三级架构）时，排除最低能效 LP-E 档，仅选定常规 E 核；若选定单组 E 核数量 `< 4`（极小低功耗核孤岛）、属于 2 层 `4P+4 LP-E` 隔离 LLC 拓扑（如 Lunar Lake）或 E 核跨多处理器组，自动降级为软 `CpuSetsFallback`（零硬锁）；非混合/统一架构或未验证退化拓扑下执行零亲和系统调用、保持系统默认全核调度。单组健康 E 核池（`>= 4` 核）对宿主、`--nvml-worker` 与所属 `msedgewebview2.exe` 进程树**统一施加 E 核硬亲和**（`SetProcessAffinityMask` + `GetProcessGroupAffinity` + `sysMask` 交集守卫 + 回读核验）。
  - **启动顺序、缓存同步与自定义掩码保护**：`Program.cs` 在 `engine.Start()` 之前完成首次自我硬亲和施加并注册 `--nvml-worker` 子进程亲和回调，消除首次 `SampleOnce()` 与自锁的竞态；任何实际掩码变更或继承核验均在释放 `_policyLock` 后经 `SystemTelemetryEngine.UpdateCachedProcessAffinity` 同步刷新 `_meta` 与当前帧 `AllProcesses`。以 `preferEfficiencyCores=false` 启动时，仅当当前掩码精确等于 E 核掩码（继承自此前自锁的 CoreSpec 父进程）才解锁至 `sysMask`，绝不覆盖用户通过 `start /affinity` 设置的自定义掩码。
  - **分级优先级与 EcoQoS（全平台通用）**：无论是否存在 E/P 核，L1 快览或 L2 主控台可见交互期间保持 `NORMAL_PRIORITY_CLASS` 且关闭 EcoQoS；收起到托盘进入 Tier-0 空载后降为 `BELOW_NORMAL_PRIORITY_CLASS`，且在响应探针未活跃时启用 `PROCESS_POWER_THROTTLING_EXECUTION_SPEED`（EcoQoS）；存在活跃响应探针时保持 `BELOW_NORMAL_PRIORITY_CLASS` 并关闭 EcoQoS。
  - **WebView2 进程树统一硬锁与外部派生防污染**：`--nvml-worker` 与所属 `msedgewebview2.exe` 进程树均沿用宿主同一 `ApplyAffinityToHandle` 计划（健康单组 E 核 `>= 4` 时统一硬锁至 E 核掩码，关闭偏好时解锁至 `sysMask` 且不覆盖外部自定义掩码；多组或小核池统一回退软 `CpuSetsFallback`）；浏览器 PID 变更回调脱离 STA 线程异步执行，由单调递增 `_browserEpoch` 防 PID 复用竞态，校验映像名 `msedgewebview2.exe` 后立即及 `350ms` 后枚举后代进程施加/同步亲和掩码，日志 `webViewMode` 如实记录现行模式（`HardAffinity` / `CpuSetsFallback` / `Default`）。主控台保留关闭 `LixingComponents.Cursors` 动态 SVG 游标重写（`data-lx-custom-cursors="off"`）与 `DefaultBackgroundColor` 延迟去重写入等性能优化。对全部非自有外部进程启动点（含 `ProcessController.StartProcessWithFullAffinity` 统一覆盖的 `explorer.exe` 定位与打开日志目录等路径、`LaunchDeElevatedNoFocus`、`RestartExplorer` 非提权回退及 `OpenReleaseUrlSafe`），均通过 `CREATE_SUSPENDED` → `ResetProcessAffinityToSystemMask` → `ResumeThread` 切断 E 核硬亲和传染。
- **提权态受限 Medium-IL `--nvml-worker`**：
  - 保留 `NvmlSession.IsStandardProcess()` 语义不变（诊断与离屏验收仍严格依赖）。
  - 提权单文件运行时不再因提权而把 `nvml.dll`（常驻数十 MiB 私有提交且 `nvmlShutdown` 不释放）加载进主进程，而是通过 `CreateRestrictedToken`（`DISABLE_MAX_PRIVILEGE` + 禁用 `BUILTIN\Administrators`）+ `SetTokenInformation(TokenIntegrityLevel = Medium, SE_GROUP_INTEGRITY)` + `CreateProcessAsUserW`（`PROC_THREAD_ATTRIBUTE_HANDLE_LIST` 仅继承匿名管道、`CREATE_NO_WINDOW | CREATE_SUSPENDED | EXTENDED_STARTUPINFO_PRESENT`）启动受限子进程；父进程启动前与子进程入口均通过 `IsRestrictedMediumToken` 四项校验（`TokenHasRestrictions`、完整性级别 `<= Medium`、经 `DuplicateTokenEx(SecurityIdentification, TokenImpersonation)` 后的 `CheckTokenMembership` 排除 Administrators、`TokenPrivileges` 仅允许 `SeChangeNotifyPrivilege`）。子进程挂起期间绑定 kill-on-close Job 并经亲和策略回调施加 E 核硬亲和（多组回退 CPU Sets，无 E/P 核跳过），失败则终止子进程并确认退出后再优雅回退。
- **治理开启时的 UI 专属缓冲与 GC 爆发回收**：
  - 未开启治理时，`TrimTier1WorkingBuffers()` 行为不变；开启治理且处于 Tier-0 空载满 20s 宽限后，执行 `TrimUiOnlyWorkingBuffers()`，回收 `_procHistory`、`_net` 连接缓冲、`_latestAllProcesses`、`_latestFrame.AllProcesses` 与 `_stabilizer` 缓冲，同时保留 `_ntReader` 缓冲、`_prevProcs` 与 `_procIdentityCache` 以维持治理连续采样；`NtSystemSnapshotReader` 在缓冲超过初始值 2 倍且连续 10 次读取低于初始值时自动回缩至初始大小。
  - `CanReclaimBrowserBurst` 在治理开启且 `_uiBuffersTrimmed != 0` 时同样允许在浏览器退出后执行一次性 LOH/堆压缩 GC，消除关闭主控台后的长期托管堆虚高。
- **v2.7.2 跨 Win11 壳层、全 CPU 拓扑与硬件通道稳定化契约**：
  - **`WM_SETTINGCHANGE` 防护与防抖**：`TrayApplicationContext` 对 `lParam` 执行有效用户态地址校验（`[65536, 0x0000_7FFF_FFFF_0000)`），并对连续系统设置广播做 `150ms` 防抖合并（`Dispose` 时统一释放），按实际变化刷新托盘图标。
  - **非阻塞堆压缩与调色板缓存**：`MainConsoleHost.ScheduleHeapCompaction` 跳过 `Active` 态并改为非阻塞执行（`blocking: false`，移除悬空 `CompactOnce`）；`DesignTokenPaletteLoader` 通过 `ConditionalWeakTable` 缓存不可变 `NativeThemePalette`，避免主题切换期间重复解析 CSS；`FlyoutHudForm` 在 `disposing` 分支统一卸载外部点击钩子。
  - **跨 CPU 拓扑与停泊/实时核兼容**：`CpuTopologyDetector` 读取 `SYSTEM_CPU_SET_INFORMATION.AllFlags`（偏移 `19`，校验 `size >= 32`）暴露 `Parked | RealTime` 核集合，`SelfSchedulerPolicy` 在 3 层 LP-E 剔除后过滤不可用核（全标时兜底保留防空集）；对 2 层 `4P+4 LP-E` 隔离 LLC 拓扑（如 Lunar Lake）自动降级 `CpuSetsFallback`；所有跨进程亲和 syscall 移出 `_policyLock`；硬解锁失败按终态收敛（最多重试 3 次），`NtSystemSnapshotReader` 复用并校验 `isComplete`。
  - **提权派生全核重置与日志目录启动统一**：`ProcessController` / `StartupManager` 的 `CreateProcessWithTokenW` 两处分支均采用 `CREATE_SUSPENDED` → 重置系统亲和掩码并清除 `SetProcessDefaultCpuSets` → `ResumeThread`；`StartExplorerWithFullAffinity` 统一处理尾反斜杠转义与安全路径校验（`OpenLogDirectorySafe` 同步接入）。
  - **存储 IOCTL 退避、`_hwSyncLock` 限时与 NVML 子进程清理**：`StorageTemperatureReader` 对 `elevation_required` 冷却 5 分钟、对瞬时错误做 `5s→30s→120s→300s` 退避；`SystemTelemetryEngine` 在 `Dispose()`（`1500ms`）、`EnsureHardwareSensorsSampledNow()`（`5500ms`）与 `SampleDiskDetails()`（`1500ms`）改用 `Monitor.TryEnter` 防死锁/久挂；`NvmlWorker.StartStandard` 在 `finally` 中确保 Job 绑定失败时终止并清理挂起子进程。
