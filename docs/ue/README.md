# 核鉴（CoreSpec）模块级 UE 与契约文档

本目录是 **核鉴（CoreSpec）** 需求、用户体验（UE）、人因交互规格、底层 Windows 采集契约与安全护栏的唯一权威归口。根 [README.md](../../README.md) 直接链接本索引及全部子模块文档。

## 本轮目标 · 2.2

[主控台与交互](main-console-and-viz.md)收录关于披露定位、弹层退场、内存仪表与曲线；[采集时钟](telemetry-and-metrics.md)和[托盘](tray-and-lifecycle.md)规定实收曲线连续性；[检查器](process-control-and-governance.md)分开查阅和处置。

## 当前版本与架构基线

- **读数可用性**：磁盘、物理网络、环回和各进程的时间基线相互独立。缺测和真实空闲的显示、历史比较与兼容规则见[采样口径](telemetry-and-metrics.md)。

- **版本**：`v2.7.2`（PE `2.7.2.0`）
- **交付**：Windows 10 / 11 x64，WinForms、`net10.0-windows`、`WinExe`。主发行版为自包含单文件 `CoreSpec.exe`（内置 `.NET 10.0.16` LTS，支持期至 `2028-11-14`）；另提供轻量包 `CoreSpec-v<ver>-win-x64-lite.zip`（零依赖原生中文引导器 `CoreSpec.exe` + 框架依赖 `app\CoreSpec.exe`，`RollForward=Minor`，缺失运行时时弹中文一键跳转下载引导）。主控台按需使用 WebView2 Runtime。
- **按需分层**：托盘和原生快览不创建浏览器。主控台按需加载内嵌页面，默认软件绘制；不把启动参数等同于任意设备上的显存读数。普通权限下的 NVIDIA 传感器按需在同一 EXE 的独立进程里运行。真实常驻、显卡采样退场和打开 WebView2 后的开销分开记录，判据见[生命周期与构建](tray-and-lifecycle.md)。
- **2.1 交互与兼容性**：从[快览与关窗防丢](tray-and-lifecycle.md)进入[主控台查找、对照和草稿](main-console-and-viz.md)；[整机与分组采样](telemetry-and-metrics.md)区分空闲、缺测和恢复，直接约束[动态选核及治理](process-governance-and-rules.md)的判定。
- **页面与命令**：`AllowedViews` 保持七项，显卡页属于 `hardwareSubTab="gpu"`。进程搜索、规则目标、对照与治理实时观测/试匹配/演练/回滚分别走 `process.search`、`process.ruleTargets`、`history.leaders`、`governance.getObservation / observationChanged / testPattern / dryRun / listBackups / rollbackBackup`，不在常态帧塞入全量详情。按需检查更新使用 `update.check / download / apply / openReleaseUrl`。
- **更新接续**：`update.session` 只恢复本进程检查和下载状态，不重放安装请求。
- **资源与边界**：Web 与 Design 共用 `LixingComponents 0.3.8`（`e9fa4fc`），构建校验两份 `release.json`。控件和设计包只读引用；主题调整、仪表、快捷查找和回顾留在项目层。支持开发图资在 `ui/assets/support/`，更新公钥为 `assets/release-certificate.cer`；完整离屏验收脚本独立嵌入，不随正常页面运行。
- **用户数据与运行缓存落点**：
  - 用户配置、挂起恢复账本、治理规则与更新信任锚：`%USERPROFILE%\.lixing\corespec\`（`settings.json`、`suspended-ledger.json`、`governance.json`、`update-trust\win32-x64-stable\<version>.sha256`）
  - WebView2 运行数据、一次性交接文件、治理恢复账本、更新暂存包与有界轮转日志：普通权限 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2\`、提权运行 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2-Elevated\`（跨 IL 物理隔离）、一次性现场交接与任务操作状态文件（`handoff-<32hex>.json` / `autostart-takeover.json` / `taskop-<32hex>.json`，读后即焚）、崩溃自愈治理恢复账本 `governance-recovery.json`、签名更新暂存目录 `%LOCALAPPDATA%\Lixing\CoreSpec\updates\`、日志 `%LOCALAPPDATA%\Lixing\CoreSpec\logs\`（`corespec.log` 与 `governance-actions.jsonl`，有界轮转，不记敏感命令行）
  - 自身可执行路径统一使用 `Environment.ProcessPath`，禁止 `Assembly.Location`；清单保持 `asInvoker`，按需通过 Task Scheduler 2.0 COM 管理员自启（`\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>`）与一次性现场文件移交受支持的视图与选中状态。

## 模块索引

| 模块文档 | 职责范围 | 核心源码对应 |
| --- | --- | --- |
| [遥测采集、指标口径与 60s 回放](telemetry-and-metrics.md) | 异构核拓扑透传（`CpuSetId/Group/LogicalProcessorIndex/CoreIndex`）、300ms 4 槽去量子化滑窗、CPU 双口径与等效核数、`SYSTEM_PROCESS_INFORMATION` 单次批采、内存六分区、异步单循环 `GpuTelemetrySampler` 与 WDK 官方 ABI 物理卡去重、ETW 单进程焦点连接追踪、冻结 `telemetry.gpu`/`telemetry.network` JSON 契约、64 位严格无损解析、最近 60 个刻度、压力记录、短时观测与 `SelectedProcess` | `src/CoreSpec.Native/`、`src/CoreSpec.Telemetry/` |
| [L0 托盘、L1 原生 HUD 与 L2 生命周期](tray-and-lifecycle.md) | 单实例 Mutex+NamedPipe、跨 IL 全现场交接、手动请求提权偏好（初始关闭）、L0 4 样式动态托盘、`TaskbarCreated` UIPI 放行、L1 原生无焦点 HUD、L2 WebView2 状态机、软件/硬件绘制状态核查、默认关窗恢复、冷态与硬件采样退场 `--self-bench=35 --warm-exit`、`corespec.localhost` 安全桥与非重入 `dialog.pickExecutable` | `src/CoreSpec.Host/` |
| [L2 3D 光学主控台与人因交互](main-console-and-viz.md) | `LixingComponents 0.3.8`（C34/C20/C21/C38/NestedScroll/L1 主题矢量 `Cursors`/平滑 `Disclosure` `foldMotion` 含尾段 `border`/`gap` 补偿与 `remeasure`）、按需微动效、快速定位、负载对照、全景四象限显卡与 6 列紧凑粘性磁盘表、900px 单屏显卡专页、全站单滚动容器粘性表、抽屉独立网络/服务页签与四组 C20 优先级、全宽启动与服务双页签、治理顶部粘性操作栏、编辑外实时展开命中清单、规则与审计日志右键菜单、规则重命名（总览优先显示备注）、推荐规则库、低频/高影响操作二次确认、多维筛选与排序防误锁、双向穿透定位与置顶派生、CPU 拓扑亲和力矩阵、C21 6 档目标选择器与离线演练台 | `ui/`、`ui/modules/` |
| [进程控制护栏、启动项、服务与开机自启](process-control-and-governance.md) | 单句柄 `(pid, createTime)` 绑定、Fail-Closed L3+`IsProcessCritical`+`dwm.exe`+`audiodg.exe` 保护锁、非嵌套线程模拟令牌 `RunWithThreadPrivilege<T>`、WDDM GPU 优先级（`InspectGpuPriorityCapability`/`SetGpuPriority`）、多组硬亲和与原生 `CpuSetIds`、`WinVerifyTrust` 启动项与服务（`ServiceDll`）元数据与三态自启 | `src/CoreSpec.Control/` |
| [进程持续治理引擎、持久化规则与动作审计](process-governance-and-rules.md) | 锁外单写者治理通道、统一路径匹配引擎（`path_glob` + `regex` 四层防 ReDoS 与超时熔断）、多规则裁决器 `GovernanceRuleArbiter` 与跨规则脱离条件回退、按需差分实时观测推送（6 态生效差异与稳态 0 字节去重）、A/B 两级容错加载 + 滚动快照一键回滚 + 零副作用 `dryRun`、引擎草稿逐字段合并、自动治理目标边界（默认同用户同会话 ≤ High + 按永久规则 Opt-In `ForceScope` 强制启用与 `PathFromForce` 零搭便车隔离，含启动瞬间应用与运行中校准）、ProBalance/SmartTrim/CPU Limiter/Watchdog I/O 5s 自动恢复闭环、单属性独占账本与审计日志 | `src/CoreSpec.Control/` |

## 前端复现

Windows 构建不引入 Node 运行时。可在另一台开发机按根 README 的命令运行无头界面测试；脚本使用锁定的 Playwright，逐套隔离运行 `tests/*.cjs`（跳过共用夹具）。通过真实 WebView2 的验证口径另见[托盘与生命周期](tray-and-lifecycle.md)。仓内界面图使用当前生产页面和原生快览控件、虚构工作站数据，不收集真实进程、主机名或文件位置。

在已安装测试依赖和 Chromium 的环境中，执行 `node scripts/capture-previews.cjs <空目录>` 可复现冷青、铂白、黑金总览与回顾、同名进程示例；`node scripts/capture-hardware.cjs <空目录>` 可生成硬件总览与显卡页。两者共享工作站样本，不改动实际配置。原生快览图由 Windows 的 `FlyoutReviewTests` 使用同一演示口径绘制。

本机交付目录另有离线「体验导览」和字幕演示，作为操作说明而非程序的一部分。导览用同一套模拟数据展示主题与主要任务，可用方向键切图、放大、按章节观看演示，用不同刷新档位查看对应实测结果。导览只读同目录文件，不联网、不调用主程序、不改设置；图表标明比较口径与适用范围，不把两组不同偏好解释成单项开关的收益。安装与更新以签名清单内的 EXE 为准。

## 变更门禁

凡修改功能语义、交互状态、数据结构、安全护栏或交付入口前，须先更新对应 `docs/ue/*.md` 模块文档；验收须严格按「`L1、L2、L4、L5、L6` 实证通过 → 按实回填根 `README.md`（及必要 `docs/ue/*.md` 细节）→ `L3` 运行 `Apps/_maintenance/check-project-delivery.py --mode audit` 确认零死链、零孤儿文档与组件 SHA-256 一致 → `L7` 全仓预算与独立终审」顺序收口。
