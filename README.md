# 核鉴 · CoreSpec

> **超低自耗 Windows 系统资源精密遥测与进程持续治理指挥台（v2.0.0）**
>
> 面向高进程密度（600+ 进程）与多核异构（P-Core / E-Core）Windows 桌面环境打造，对标并融合 Windows 任务管理器与 Process Lasso Pro 专业治理能力：以单次批量内核快照与纯 P/Invoke ETW 实时单进程网速引擎取代高耗轮询，内置独立可恢复的进程持续治理引擎（ProBalance 动态响应保护、系统响应度 0–100% 探针、CPU Sets 软亲和性、I/O 与内存优先级、持久化 Always 规则、CPU Limiter、Watchdog 看门狗、SmartTrim 智能工作集修剪、真实电源方案性能模式切换与动作审计日志），并以三层渐进架构（L0 独立任务栏主题高清微图标 → L1 精密刻度纯原生无焦点 HUD → L2 固定视口 3D 光学主控台与智能治理中心）兼顾常驻极省与深度治理。

## 模块级需求与 UE 契约文档（权威归口）

- **[docs/ue/README.md](docs/ue/README.md)**（模块总索引与交付基线）
  - [遥测采集、指标口径与 60s 环形回放契约](docs/ue/telemetry-and-metrics.md)
  - [L0 托盘、L1 原生无焦点 HUD 与 L2 生命周期契约](docs/ue/tray-and-lifecycle.md)
  - [L2 全功能 3D 光学主控台与人因交互契约](docs/ue/main-console-and-viz.md)
  - [进程控制安全护栏、启动项、服务与开机自启契约](docs/ue/process-control-and-governance.md)
  - [进程持续治理引擎、持久化规则、ProBalance 与动作审计契约](docs/ue/process-governance-and-rules.md)

## 核心特性

- **极低自耗、异步硬件链路与 0-GPU 主控台**：
  - 托盘常驻态纯原生 Win32 零 WebView2、零 GPU 占用、零磁盘/温度 IOCTL（Tier-0 严格暂停全进程遍历、连接表、SCM 服务枚举与空闲 ETW，实测冷启动 `0.033% CPU / 26.6 MB` MaxWS，经历硬件与显卡页 3 阶段热退场后即时释放全部 PDH/NVML/KMT 句柄并收缩工作集至 `0.038% CPU / 14.8 MB` MaxWS、`0 WebView2` 常驻、零 GDI/User 句柄泄漏）；
  - L2 主控台默认强制 `--disable-gpu --disable-gpu-compositing`（4 态 Fail-Closed 0-GPU 审计核验主进程实参及零硬件 GPU 子进程），关窗空闲自动销毁 WebView2 进程回归极省托盘态；
  - 切入「硬件性能」页按需启动单循环异步 `GpuTelemetrySampler` 与三层只读温度链（DXGI + WDK `D3DKMT` 去重滤除 IDD/WARP 虚拟节点还原唯一物理卡、PCI 绑定 NVML + PDH 引擎/双显存/活跃进程明细与驱动坏计数上界过滤、原生存储栈 IOCTL 物理盘温、HWiNFO `Global\HWiNFO_SENS_SM2` + PDH ACPI 反假温桥接，严禁 WinRing0 等内核驱动），离开即同步归零并异步释放全部句柄。
- **显卡驾驶舱、6 列紧凑磁盘表与全站粘性表头**：
  - 硬件全景四象限同屏呈现异构核心、去重物理卡（主读数 + 60s SVG Sparkline + 专用/共享双显存条 + Top 活跃进程）、8 格精细内存分区与 6 列紧凑吸顶磁盘表（盘符/读写/温度/IOPS/延迟队列，`6→5→4` 响应式降级），顶部「整机热力」条实时联动 NVML / SMART / ACPI；
  - 显卡专页（`hardwareSubTab="gpu"`）900px 单屏同见主 60s 波形、右侧中文化引擎迷你趋势（点击联动筛选）、双显存条、6 项 PCI 绑定板卡传感器及活跃 GPU 进程表（含主要引擎/利用率/专用与共享显存，一键「调度」直达抽屉定位高亮）；
  - 全站表格消费 `LixingComponents 0.3.2` C34 `.lx-table-scroll` + `.lx-table--sticky.lx-table--compact` 单滚动容器（总览、全景磁盘、网络、显卡进程、抽屉连接、启动项与服务表均实现真滚动零漂移吸顶与三分辨率零横向溢出）。
- **进程抽屉四组优先级、WDDM GPU 调度与单进程实时网速**：
  - 进程抽屉采用 C25 `Tabs` 弹性滑标，拆分独立「网络」与「服务」页签：纯 P/Invoke ETW 焦点连接追踪（`FocusPid` 仅滤连接桶不伤主表速率，切换/退出/PID 复用清桶）驱动 4 KPI + 60s 共用纵轴双线 SVG Sparkline + 吸顶连接明细，标准权限诚实显 `—` 不造假 `0 B/s`；
  - CPU / I/O / 内存 / GPU 四组优先级统一接入 C20 `Segments`（`nullable: true, activation: 'manual'`，五套主题选中态对比度全超 WCAG AAA，方向键仅移焦防误写）；WDDM GPU 优先级（`process.setGpuPriority`）采用单句柄 `(pid, createTime)` + 同句柄实名校验与非嵌套线程模拟令牌（`RunWithThreadPrivilege<T>`，零主进程令牌污染），对 L3 / `IsProcessCritical` / `dwm.exe` / `audiodg.exe` / 自身实施 Fail-Closed 零写入保护，手动 `REALTIME(5)` 二次确认并支持恢复至实际原档位，永久规则后端硬锁 `0..3`；
  - 保留 CPU 双口径 + 等效核数、内存物理 vs 虚拟提交双账本、0.1s–5.0s 三层解耦采样与 60s 四维真回放、Task Scheduler 2.0 COM 三态开机自启、跨 IL 全现场无损提权移交及全链路 64 位无损字符串协议。
- **启动与服务元数据、持续治理引擎与可视化规则编辑器**：
  - 启动与服务页升级为全宽 C25 双页签（「开机启动项」|「系统服务」），提供「隐藏 Microsoft 签名」筛选、本地化描述、断链检测，并基于 Windows 原生 `WinVerifyTrust`（`LONG == 0` 缓存校验）、`QueryServiceConfig/2` 与 `SHLoadIndirectString` 呈现四态签名与验签目标（`宿主 EXE` vs `服务 DLL`，`svchost` 缺 `ServiceDll` 绝不借壳冒充）；
  - 智能治理页配备顶栏唯一 sticky 操作栏（总开关即时生效，ProBalance / SmartTrim / 性能模式三卡统一草稿按串行锁局部合并互不覆写）；ProBalance 与 SmartTrim 的「排除前台进程」真实生效；Watchdog `lower_io`（低/极低，只降不升）在负载回落连续稳定 5 秒后自动恢复，支持单目标精准恢复与 `(pid, createTime, 未释放受控属性)` 崩溃自愈账本；
  - 永久规则编辑器接入 C21 富建议智能进程选择器（多词 AND + 非重入 `dialog.pickExecutable` + 同语义命中与受保护跳过预览）与可视化 CPU 拓扑亲和力矩阵（C20 多选物理核/线程 + 原生 `CpuSetIds` + 多处理器组校验 + 折叠 `BigInt` 64 位规范化 `0x` Hex）。

## 构建与交付形态

- **交付产物**：Windows x64 自包含免安装单文件 `dist/CoreSpec.exe`（`.NET 6.0` x64 `WinExe` `2.0.0`，`asInvoker` 清单无黑框，内嵌全部原生依赖与前端资源，复用系统 WebView2 Runtime）；默认启用程序集级裁剪（`PublishTrimmed=true` + `TrimMode=copyused` + `TrimmerDefaultAction=copyused`，仅剥离未引用程序集并完整保留已用 WinForms / WebView2 / BCL / `CoreSpec*` 成员，显式保留 `BuiltInComInteropSupport=true` 与 `System.Text.Json` 反射根，关闭 Release 内嵌调试符号并移除未用 `WebView2.Wpf`、5 个 WPF 原生 DLL、3 个 WinForms 设计器 DLL 与非中英/非 WinForms 卫星资源）及托管堆守恒配置（`System.GC.ConserveMemory=7`、`System.GC.RetainVM=false`）。
- **构建命令**（Windows PowerShell）：
  ```powershell
  .\scripts\build.ps1
  # 可选回退：关闭 IL 裁剪但仍剥离 WPF / 设计器 / 多余卫星资源
  .\scripts\build.ps1 -DisableTrim
  ```
- **数据与缓存落点**：
  - 用户配置、挂起账本、治理规则与更新信任锚：`%USERPROFILE%\.lixing\corespec\`（`settings.json`、`suspended-ledger.json`、`governance.json`、`update-trust\win32-x64-stable\<version>.sha256`）
  - WebView2 运行缓存、一次性交接文件、治理恢复账本、更新暂存包与有界轮转日志：`%LOCALAPPDATA%\Lixing\CoreSpec\`（`governance-recovery.json`、`updates\`、`logs/governance-actions.jsonl`）
  - 免安装移除：执行 `CoreSpec.exe --uninstall`（支持 `--no-uac`）或在设置页点击「清理自启与本机缓存」，双清 `HKCU\...\Run\CoreSpec`、Task Scheduler 计划任务 `\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>` 与双套 WebView2 缓存，保留用户配置目录。

## 公开仓库、签名检查更新与首次安装校验

- **官方公开仓库**：`https://github.com/Cormor/CoreSpec`（稳定版发布通道 `win32 / x64 / stable`）。
- **应用内签名检查更新与安全无窗自更新**：在「关于与说明」页点击「检查更新」可按需连接 GitHub Release API（托盘常驻态零 `HttpClient`、零后台轮询）；客户端通过内嵌发布公钥证书（`assets/release-certificate.cer`，RSA-3072 PKCS#1 SHA-256 + `CustomRootTrust` 自签验证与有效期核对）验证 `lixing-update-manifest.json` / `lixing-update-manifest.sig`（`schema == 2`），校验唯一 `portable` 资产名称/大小/SHA-256 与跨版本更新日志，并在 `%USERPROFILE%\.lixing\corespec\update-trust\win32-x64-stable\` 落盘防降级与同版本防篡改信任锚；用户显式点击「安装并重启」后执行二次验签、目录写权限探针与同卷原子替换重启。
- **首次安装离线校验（推荐）**：
  - 内置发布证书 SHA-256 指纹：`18433d307b60c6962508c20e35e36206851bf69e2683a24fa43b2ec689ae69ca`
  - 核对发布包 SHA-256（与 Release 中的 `SHA256SUMS.txt` 一致）：
    ```powershell
    Get-FileHash -Algorithm SHA256 .\CoreSpec-v2.0.0-win-x64.exe
    ```
  - 使用仓库内的公钥证书离线核验 `lixing-update-manifest.json` 与 `lixing-update-manifest.sig`：
    ```powershell
    $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path .\assets\release-certificate.cer))
    $certHash = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($cert.RawData)).ToLowerInvariant()
    if ($certHash -ne '18433d307b60c6962508c20e35e36206851bf69e2683a24fa43b2ec689ae69ca') { throw 'Certificate fingerprint mismatch' }
    $rsa = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($cert)
    $ok = $rsa.VerifyData([IO.File]::ReadAllBytes('.\lixing-update-manifest.json'), [IO.File]::ReadAllBytes('.\lixing-update-manifest.sig'), [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    Write-Host "Manifest signature verified: $ok"
    ```

## 许可证与第三方声明

- 本项目原创源码与文档采用非商业源码可见许可 **CoreSpec Non-Commercial Source-Available License 1.0**（非 OSI 开源许可证），详见 [LICENSE](LICENSE)。
- 第三方组件与共用资源归属详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

## 项目维护规则

详见 [AGENTS.md](AGENTS.md)。公共控件消费锁定版本 `LixingComponents`（Web 与 Design 双包 `0.3.2`，Git 提交 `4441098`），归属声明见 [ui/vendor/lixing-components/NOTICE.txt](ui/vendor/lixing-components/NOTICE.txt)。
