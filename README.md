# 核鉴 · CoreSpec

> **超低自耗 Windows 系统资源与进程精密遥测指挥台（v1.3.0）**
>
> 面向高进程密度（600+ 进程）与多核异构（P-Core / E-Core）Windows 桌面环境打造，对标并超越 Windows 任务管理器：以单次批量内核快照与纯 P/Invoke ETW 实时单进程网速引擎取代高耗轮询，以三层渐进架构（L0 独立任务栏主题高清微图标 → L1 精密刻度纯原生无焦点 HUD → L2 固定视口 3D 光学主控台与 24 项工作区记忆）兼顾常驻极省与深度图形化诊断。

## 模块级需求与 UE 契约文档（权威归口）

- **[docs/ue/README.md](docs/ue/README.md)**（模块总索引与交付基线）
  - [遥测采集、指标口径与 60s 环形回放契约](docs/ue/telemetry-and-metrics.md)
  - [L0 托盘、L1 原生无焦点 HUD 与 L2 生命周期契约](docs/ue/tray-and-lifecycle.md)
  - [L2 全功能 3D 光学主控台与人因交互契约](docs/ue/main-console-and-viz.md)
  - [进程控制安全护栏、启动项、服务与开机自启契约](docs/ue/process-control-and-governance.md)

## 核心特性

- **极低自耗与硬件温度安全链路**：托盘常驻态纯原生 Win32 零 WebView2、零 GPU 占用、零磁盘/温度 IOCTL（Tier-0 严格暂停全进程遍历、连接表、SCM 服务枚举与空闲 ETW，目标 `< 0.10% CPU`、`< 45 MB` 私有工作集、零 GDI 句柄泄漏）；L2 主控台默认禁用 GPU 合成（`--disable-gpu --disable-gpu-compositing`），零显存争抢，不干扰后台 GPU 图形/计算大户，关窗空闲自动销毁 WebView2 进程回归极省托盘态。切入「硬件性能」页按需只读采集三层温度（NVML/PDH GPU、Windows 原生存储栈 IOCTL 物理盘温、HWiNFO `Global\HWiNFO_SENS_SM2` + PDH ACPI 反假温桥接，严禁 WinRing0 等内核驱动），离开即清零停采。
- **0.1s 极致丝滑过渡与无溢出全站控件闭环**：全站 3D/2D 晶格采用统一按需 rAF 时钟与自适应时间常数平滑（后端 300ms 4 槽物理计数滑窗消除 15.625ms 锯齿、250ms 物理网卡增量刷新、前端 `MeterCell` 合成层 `transform` 过渡与 4Hz 数字稳读时钟）；全站 7+1 张表支持亚像素横向滚动条自动隐藏与启动/服务操作列 `⋯` 零裁切；`:port` 纯数字精确端口匹配与筛选外选中进程 `SelectedProcess` / 控制态即时同步。
- **消灭任务管理器误导**：
  - **CPU 双口径 + 等效占用核数**：主显真实时间片（`% Time`）与等效核数（如 `3.42 / 20 核`），副显效用率与用户/内核/DPC 分解，动态识别任意 P-Core / E-Core 异构拓扑与 DPC/ISR 中断异常；
  - **内存物理 vs 虚拟提交双账本**：区分物理工作集（Private WS）与虚拟提交大小（Commit Size），以紫晶斜拉光带与双轨叠条一眼揪出物理极低但提交暴涨的高虚拟提交大户；
  - **磁盘延迟优先 + ETW 单进程实时网速**：盘符吞吐/IOPS/平均延迟 ms/队列深度 QD 四维一体；网络区分物理网卡、虚拟适配器与本机环回吞吐，支持纯 P/Invoke ETW 实时单进程与连接级网速（含全入口实时无损提权 `handoff-<32hex>.json` / `QUIT_HANDOFF` 移交与四类场景就地权限恢复）、IPv4/IPv6 全连接表、Loopback/LAN/WAN 三域分类与 `:端口` 秒搜。
- **固定视口、27 列 `.col-filler` 引擎、管理员免确认自启、64 位精确身份与全量工作区记忆**：总览固定视口三态顶舱与零裁切表头，全站 7+1 张表采用绝对像素列宽 + `.col-filler` 尾列布局（`TablePrefsVersion = 2` 无损升级）；`0.1s–5.0s` 三层解耦采样与恒定 1Hz 60 秒四维真回放（`telemetry.fast` 极速流 + ETW 单收割 1000ms 滑动字节窗）；`MeterCell` 同行精密刻度与 4 级墙钟滞回热力高亮；昼间铂白高光与五套主题纯 Hex 覆写、L0 五档 DPI（16/20/24/28/32px）与独立任务栏主题感知、24 项 `WorkspaceState` 原子持久化、64 位 `CreateTime` / `AffinityMask` 零容差字符串协议、挂起账本内存缓存与 Layer 2 O(K) 对账、Task Scheduler 2.0 COM 三态互斥开机自启及正交手动默认提权开关。

## 构建与交付形态

- **交付产物**：Windows x64 自包含免安装单文件 `dist/CoreSpec.exe`（`.NET 6.0` x64 `WinExe` `1.3.0`，`asInvoker` 清单无黑框，内嵌全部原生依赖与前端资源，复用系统 WebView2 Runtime）；默认启用程序集级裁剪（`PublishTrimmed=true` + `TrimMode=copyused` + `TrimmerDefaultAction=copyused`，仅剥离未引用程序集并完整保留已用 WinForms / WebView2 / BCL / `CoreSpec*` 成员，显式保留 `BuiltInComInteropSupport=true` 与 `System.Text.Json` 反射根，关闭 Release 内嵌调试符号并移除未用 `WebView2.Wpf`、5 个 WPF 原生 DLL、3 个 WinForms 设计器 DLL 与非中英/非 WinForms 卫星资源）及托管堆守恒配置（`System.GC.ConserveMemory=7`、`System.GC.RetainVM=false`）。
- **构建命令**（Windows PowerShell）：
  ```powershell
  .\scripts\build.ps1
  # 可选回退：关闭 IL 裁剪但仍剥离 WPF / 设计器 / 多余卫星资源
  .\scripts\build.ps1 -DisableTrim
  ```
- **数据与缓存落点**：
  - 用户配置与挂起账本：`%USERPROFILE%\.lixing\corespec\`
  - WebView2 运行缓存、一次性交接文件与有界轮转日志：`%LOCALAPPDATA%\Lixing\CoreSpec\`
  - 免安装移除：执行 `CoreSpec.exe --uninstall`（支持 `--no-uac`）或在设置页点击「清理自启与本机缓存」，双清 `HKCU\...\Run\CoreSpec`、Task Scheduler 计划任务 `\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>` 与双套 WebView2 缓存，保留用户配置目录。

## 项目维护规则

详见 [AGENTS.md](AGENTS.md)。公共控件消费锁定版本 `LixingComponents`（Web 工件 `0.3.1`，Git 提交 `24429b9`），归属声明见 [ui/vendor/lixing-components/NOTICE.txt](ui/vendor/lixing-components/NOTICE.txt)。
