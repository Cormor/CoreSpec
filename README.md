# 核鉴 · CoreSpec

> **超低自耗 Windows 系统资源与进程精密遥测指挥台（v1.0.0）**
>
> 面向高进程密度（600+ 进程）与多核异构（P-Core / E-Core）Windows 桌面环境打造，对标并超越 Windows 任务管理器：以单次批量内核快照取代高耗轮询，以三层渐进架构（L0 托盘微图标 → L1 纯原生无焦点飞出 HUD → L2 按需 3D 光学主控台）兼顾常驻极省与深度图形化诊断。

## 模块级需求与 UE 契约文档（权威归口）

- **[docs/ue/README.md](docs/ue/README.md)**（模块总索引与交付基线）
  - [遥测采集、指标口径与 60s 环形回放契约](docs/ue/telemetry-and-metrics.md)
  - [L0 托盘、L1 原生无焦点 HUD 与 L2 生命周期契约](docs/ue/tray-and-lifecycle.md)
  - [L2 全功能 3D 光学主控台与人因交互契约](docs/ue/main-console-and-viz.md)
  - [进程控制安全护栏、启动项、服务与开机自启契约](docs/ue/process-control-and-governance.md)

## 核心特性

- **极低自耗**：托盘常驻态纯原生 Win32 零 WebView2、零 GPU 占用（目标 `< 0.10% CPU`、`< 40 MB` 私有工作集、零 GDI 句柄泄漏）；L2 主控台默认禁用 GPU 合成（`--disable-gpu --disable-gpu-compositing`），零显存争抢，不干扰后台 GPU 图形/计算大户，关窗空闲自动销毁 WebView2 进程回归极省托盘态。
- **消灭任务管理器误导**：
  - **CPU 双口径 + 等效占用核数**：主显真实时间片（`% Time`）与等效核数（如 `3.42 / 20 核`），副显睿频效用率（`% Utility`）与等效睿频倍率，动态识别任意 P-Core / E-Core 异构拓扑与 DPC/ISR 中断异常；
  - **内存物理 vs 提交双账本**：区分物理工作集（Private WS）与虚拟提交大小（Commit Size），以紫晶斜拉光带与双轨叠条一眼揪出物理极低但提交暴涨的隐性提交大户；
  - **磁盘延迟优先 + 网络三域切片**：盘符吞吐/IOPS/平均延迟 ms/队列深度 QD 四维一体；网络区分物理网卡与本机环回吞吐，提供 IPv4/IPv6 全连接表、Loopback/LAN/WAN 三域分类与 `:端口` 秒搜。
- **人因工程与防误杀**：悬停锁序（鼠标移入表格锁定行位不乱跳、数值续刷）、`Space` 一键冻结、60 秒时间轴刷选回放（Time-Scrubbing）、L0–L3 风险分级（`System`/`csrss`/`dwm` 与 `IsProcessCritical` 动态蓝屏/图形合成保护锁、`explorer.exe` 安全重启、单句柄 `(pid, createTime)` 绑定防 TOCTOU、挂起持久化账本崩溃自动提示恢复）。

## 构建与交付形态

- **交付产物**：Windows x64 自包含免安装单文件 `dist/CoreSpec.exe`（`.NET 6.0` x64 `WinExe`，无黑框，内嵌全部原生依赖与前端资源，复用系统 WebView2 Runtime）。
- **构建命令**（Windows PowerShell）：
  ```powershell
  .\scripts\build.ps1
  ```
- **数据与缓存落点**：
  - 用户配置与挂起账本：`%USERPROFILE%\.lixing\corespec\`
  - WebView2 运行缓存与有界轮转日志：`%LOCALAPPDATA%\Lixing\CoreSpec\`
  - 免安装移除：执行 `CoreSpec.exe --uninstall` 或在设置页点击「清理自启与本机缓存」，自动清理 `HKCU\...\Run\CoreSpec` 与本机 WebView2 缓存，保留用户配置目录。

## 项目维护规则

详见 [AGENTS.md](AGENTS.md)。公共控件消费锁定版本 `LixingComponents`（Web 工件 `0.1.6`，Git 提交 `bb8872c`），归属声明见 [ui/vendor/lixing-components/NOTICE.txt](ui/vendor/lixing-components/NOTICE.txt)。
