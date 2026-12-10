# 核鉴（CoreSpec）模块级 UE 与契约文档

本目录是 **核鉴（CoreSpec）** 需求、用户体验（UE）、人因交互规格、底层 Windows 采集契约与安全护栏的唯一权威归口。根 [README.md](../../README.md) 直接链接本索引及全部子模块文档。

## 当前版本与架构基线

- **版本**：`v1.2.0`
- **交付形态**：Windows x64 自包含免安装单文件 `CoreSpec.exe`（`.NET 6.0` `net6.0-windows` x64 `WinExe`，无黑框，通过 `-p:CoreSpecSingleFile=true` 启用 `<SelfContained>true</SelfContained>` + `<PublishSingleFile>true</PublishSingleFile>` + `<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>`，常规 `dotnet test` 可直接引用宿主项目零冲突），内嵌前端资源与 `LixingComponents` 锁定导出包（Web `0.3.1` / `24429b9`）及 `ui/corespec-theme-overrides.css` 纯 Hex 高对比主题覆写层，复用 Windows 11 自带 WebView2 Runtime。
- **技术栈选型依据（对齐 `delivery.md` 第 5 节）**：
  - 不选 Compose Desktop/JVM：作为系统级资源监视器，常驻托盘态必须满足 `< 0.10% CPU`、`0% GPU`、`< 40 MB` 内存，而 JVM + Skiko 启动即驻留 150+ MB 与常驻 GPU 合成上下文，关窗难以释放且易与后台 GPU 图形大户冲突；
  - 选用 C# `.NET 6` WinForms 纯原生托盘/L1 外壳 + P/Invoke 零分配非托管内核采集（含纯 P/Invoke ETW 实时单进程网速引擎）+ L2 按需创建/关闭销毁 WebView2（默认 `--disable-gpu --disable-gpu-compositing`），实现托盘态 0 WebView2 / 0 GPU 与主控台 3D 光学可视化双赢；严禁引入 WPF。
- **用户数据与运行缓存落点**：
  - 用户配置与挂起恢复账本：`%USERPROFILE%\.lixing\corespec\`（`settings.json`、`suspended-ledger.json`）
  - WebView2 运行数据、一次性交接文件与有界轮转日志：普通权限 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2\`、提权运行 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2-Elevated\`（跨 IL 物理隔离）、一次性现场交接与任务操作状态文件（`handoff-<32hex>.json` / `autostart-takeover.json` / `taskop-<32hex>.json`，读后即焚）、日志 `%LOCALAPPDATA%\Lixing\CoreSpec\logs\`（≤ 2 MB × 2 轮转，不记敏感命令行）
  - 自身可执行路径统一使用 `Environment.ProcessPath`，禁止 `Assembly.Location`；清单保持 `asInvoker`，按需通过 Task Scheduler 2.0 COM 管理员自启（`\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>`）与一次性全现场无损移交实现跨 IL 无缝体验。

## 模块索引

| 模块文档 | 职责范围 | 核心源码对应 |
| --- | --- | --- |
| [遥测采集、指标口径与 60s 回放](telemetry-and-metrics.md) | 异构核识别、CPU 双口径与等效核数、`SYSTEM_PROCESS_INFORMATION` 单次批采、内存六分区、PDH 盘符与 GPU、网卡与 IPv4/IPv6 端口三域切片、60s 环形缓冲、诚实边界 | `src/CoreSpec.Native/`、`src/CoreSpec.Telemetry/` |
| [L0 托盘、L1 原生 HUD 与 L2 生命周期](tray-and-lifecycle.md) | 单实例 Mutex+NamedPipe、跨 IL 全现场交接（`handoff-<32hex>.json` / `QUIT_HANDOFF` / `QUIT_HANDOFF_AUTOSTART`）、手动默认提权、L0 4 样式动态托盘（`DestroyIcon` 零泄漏）、`TaskbarCreated` UIPI 放行与重建、L1 原生 HUD 权限微标与动作胶囊、L2 WebView2 状态机与 `corespec.localhost` 安全桥 | `src/CoreSpec.Host/` |
| [L2 3D 光学主控台与人因交互](main-console-and-viz.md) | 3D 20 核热力晶格、3D 压力地形/2.5D 总线流、内存双舱/树图、磁盘热环、网络拓扑、悬停锁序、`Space` 冻结、27 列表格引擎、顶栏权限胶囊与独立断点、四类就地恢复与设置控件 | `ui/` |
| [进程控制护栏、启动项、服务与开机自启](process-control-and-governance.md) | 单句柄 `(pid, createTime)` 绑定、L3+`IsProcessCritical`+`dwm.exe` 保护锁、`TokenPrivilegeHelper`、管理员下 `explorer.exe` 脱权重启、挂起账本、亲和性/效率模式/优先级、`OpenFileLocation` 逗号免疫、启动项/SCM 服务、Task Scheduler 2.0 COM 三态自启、`--task-op` 与 `--uninstall` | `src/CoreSpec.Control/` |

## 变更门禁

凡修改功能语义、交互状态、数据结构、安全护栏或交付入口前，须先更新对应 `docs/ue/*.md` 模块文档；提交/交付前须运行 `Apps/_maintenance/check-project-delivery.py --mode audit` 确认零死链、零孤儿文档与组件 SHA-256 一致。
