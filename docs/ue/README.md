# 核鉴（CoreSpec）模块级 UE 与契约文档

本目录是 **核鉴（CoreSpec）** 需求、用户体验（UE）、人因交互规格、底层 Windows 采集契约与安全护栏的唯一权威归口。根 [README.md](../../README.md) 直接链接本索引及全部子模块文档。

## 当前版本与架构基线

- **版本**：`v2.0.0`（PE `2.0.0.0`）
- **交付形态**：Windows x64 自包含免安装单文件 `CoreSpec.exe`（`.NET 6.0` `net6.0-windows` x64 `WinExe`，无黑框，通过 `-p:CoreSpecSingleFile=true` 启用 `<SelfContained>true</SelfContained>` + `<PublishSingleFile>true</PublishSingleFile>` + `<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>`，常规 `dotnet test` 可直接引用宿主项目零冲突），内嵌前端资源（含薄模块 `ui/modules/gpu.js` 与 `ui/modules/rule-editor.js`，零重写 `ui/table-engine.js`）、支持开发 4 层图资（`ui/assets/support/`）、内置 Lixing 发布证书（`assets/release-certificate.cer`）、`LixingComponents` 锁定导出包（Web 与 Design 双包同 Revision `0.3.2` / `4441098`，仅 C34/C20/C21/C38 Sparkline 四项精准增强，严守 `C01–C40` 不增伪公共组件）及 `ui/corespec-theme-overrides.css` 纯 Hex 高对比主题覆写层，复用 Windows 11 自带 WebView2 Runtime。
- **IPC 极简约束**：`AllowedViews` 保持既有 7 项（绝不新增 `"gpu"`，显卡专页走 `hardwareSubTab="gpu"`）；在既有遥测、进程控制、启动/服务与治理 IPC 通道基础上提供 `process.setGpuPriority`、`dialog.pickExecutable` 以及签名更新通道 `update.check`、`update.download`、`update.apply`、`update.openReleaseUrl`。
- **技术栈选型依据（对齐 `delivery.md` 第 5 节）**：
  - 不选 Compose Desktop/JVM：作为系统级资源监视器，常驻托盘态必须满足 `< 0.10% CPU`、`0% GPU`、`< 40 MB` 内存，而 JVM + Skiko 启动即驻留 150+ MB 与常驻 GPU 合成上下文，关窗难以释放且易与后台 GPU 图形大户冲突；
  - 选用 C# `.NET 6` WinForms 纯原生托盘/L1 外壳 + P/Invoke 零分配非托管内核采集（含纯 P/Invoke ETW 实时单进程网速引擎）+ L2 按需创建/关闭销毁 WebView2（默认 `--disable-gpu --disable-gpu-compositing`），实现托盘态 0 WebView2 / 0 GPU 与主控台 3D 光学可视化双赢；严禁引入 WPF。
- **用户数据与运行缓存落点**：
  - 用户配置、挂起恢复账本、治理规则与更新信任锚：`%USERPROFILE%\.lixing\corespec\`（`settings.json`、`suspended-ledger.json`、`governance.json`、`update-trust\win32-x64-stable\<version>.sha256`）
  - WebView2 运行数据、一次性交接文件、治理恢复账本、更新暂存包与有界轮转日志：普通权限 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2\`、提权运行 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2-Elevated\`（跨 IL 物理隔离）、一次性现场交接与任务操作状态文件（`handoff-<32hex>.json` / `autostart-takeover.json` / `taskop-<32hex>.json`，读后即焚）、崩溃自愈治理恢复账本 `governance-recovery.json`、签名更新暂存目录 `%LOCALAPPDATA%\Lixing\CoreSpec\updates\`、日志 `%LOCALAPPDATA%\Lixing\CoreSpec\logs\`（`corespec.log` 与 `governance-actions.jsonl`，有界轮转，不记敏感命令行）
  - 自身可执行路径统一使用 `Environment.ProcessPath`，禁止 `Assembly.Location`；清单保持 `asInvoker`，按需通过 Task Scheduler 2.0 COM 管理员自启（`\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>`）与一次性全现场无损移交实现跨 IL 无缝体验。

## 模块索引

| 模块文档 | 职责范围 | 核心源码对应 |
| --- | --- | --- |
| [遥测采集、指标口径与 60s 回放](telemetry-and-metrics.md) | 异构核拓扑透传（`CpuSetId/Group/LogicalProcessorIndex/CoreIndex`）、300ms 4 槽去量子化滑窗、CPU 双口径与等效核数、`SYSTEM_PROCESS_INFORMATION` 单次批采、内存六分区、异步单循环 `GpuTelemetrySampler` 与 WDK 官方 ABI 物理卡去重、ETW 单进程焦点连接追踪、冻结 `telemetry.gpu`/`telemetry.network` JSON 契约、64 位严格无损解析、60s 环形缓冲与 `SelectedProcess` | `src/CoreSpec.Native/`、`src/CoreSpec.Telemetry/` |
| [L0 托盘、L1 原生 HUD 与 L2 生命周期](tray-and-lifecycle.md) | 单实例 Mutex+NamedPipe、跨 IL 全现场交接、手动默认提权、L0 4 样式动态托盘、`TaskbarCreated` UIPI 放行、L1 原生无焦点 HUD、L2 WebView2 状态机、0-GPU 4 态 Fail-Closed 分类、3 阶段热退场 `--self-bench=35 --warm-exit`、`corespec.localhost` 安全桥与非重入 `dialog.pickExecutable` | `src/CoreSpec.Host/` |
| [L2 3D 光学主控台与人因交互](main-console-and-viz.md) | `LixingComponents 0.3.2`（C34/C20/C21/C38）、0-GPU 精密仪器视觉与微动效、全景四象限显卡与 6 列紧凑粘性磁盘表、900px 单屏显卡专页、全站单滚动容器粘性表、抽屉独立网络/服务页签与四组 C20 优先级、全宽启动与服务双页签、治理顶部粘性操作栏、CPU 拓扑亲和力矩阵、C21 智能目标选择器与 5 列「状态—关联影响矩阵」 | `ui/`、`ui/modules/` |
| [进程控制护栏、启动项、服务与开机自启](process-control-and-governance.md) | 单句柄 `(pid, createTime)` 绑定、Fail-Closed L3+`IsProcessCritical`+`dwm.exe`+`audiodg.exe` 保护锁、非嵌套线程模拟令牌 `RunWithThreadPrivilege<T>`、WDDM GPU 优先级（`InspectGpuPriorityCapability`/`SetGpuPriority`）、多组硬亲和与原生 `CpuSetIds`、`WinVerifyTrust` 启动项与服务（`ServiceDll`）元数据与三态自启 | `src/CoreSpec.Control/` |
| [进程持续治理引擎、持久化规则与动作审计](process-governance-and-rules.md) | 锁外单写者治理通道、跨权限 Medium-IL 信任边界、持久化 Always 规则（含 `GpuPriority 0..3` 硬锁、规范化 `0x` Hex 亲和力与 `ReloadConfig` 硬切软恢复）、ProBalance/SmartTrim 真实 `ExcludeForeground`、CPU Limiter、Watchdog I/O 5s 自动恢复闭环、单属性独占 `(pid, createTime, 未释放受控属性)` 账本与审计日志 | `src/CoreSpec.Control/` |

## 变更门禁

凡修改功能语义、交互状态、数据结构、安全护栏或交付入口前，须先更新对应 `docs/ue/*.md` 模块文档；验收须严格按「`L1、L2、L4、L5、L6` 实证通过 → 按实回填根 `README.md`（及必要 `docs/ue/*.md` 细节）→ `L3` 运行 `Apps/_maintenance/check-project-delivery.py --mode audit` 确认零死链、零孤儿文档与组件 SHA-256 一致 → `L7` 全仓预算与独立终审」顺序收口。
