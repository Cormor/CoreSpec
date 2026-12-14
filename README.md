<div align="center">

<img src="assets/corespec-logo.svg" alt="核鉴 CoreSpec Logo" width="76" height="76" />

# 核鉴 · CoreSpec

**超低自耗 Windows 精密系统监视器、显卡驾驶舱与智能进程治理台**

> 把任务管理器的直观、Process Lasso 级的持续调度，装进一个 **20 MB 免安装单文件**——后台驻留近乎零存在感，开窗即见 3D 异构核晶格，且**默认 0 显存占用，绝不抢占游戏、渲染与本地 AI 推理资源**。

[![Release](https://img.shields.io/github/v/release/Cormor/CoreSpec?style=flat-square&color=1f9db0&label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC)](https://github.com/Cormor/CoreSpec/releases/latest)
![Platform](https://img.shields.io/badge/Windows%2010%2F11-x64%20%E5%8D%95%E6%96%87%E4%BB%B6%E5%85%8D%E5%AE%89%E8%A3%85-0e7490?style=flat-square)
![Overhead](https://img.shields.io/badge/%E6%89%98%E7%9B%98%E9%A9%BB%E7%95%99-0.03%25%20CPU%20%C2%B7%2014.8%20MB-0f766e?style=flat-square)
![ZeroGPU](https://img.shields.io/badge/%E4%B8%BB%E6%8E%A7%E5%8F%B0%E6%98%BE%E5%AD%98-0%20MiB%20(%E5%BC%BA%E5%88%B6%E8%BD%AF%E6%B8%B2)-155e75?style=flat-square)
![SignedUpdate](https://img.shields.io/badge/%E6%9B%B4%E6%96%B0%E6%A0%A1%E9%AA%8C-RSA--3072%20%E7%AD%BE%E5%90%8D%E9%AA%8C%E7%AD%BE-334155?style=flat-square)

[**立即下载最新版**](https://github.com/Cormor/CoreSpec/releases/latest) · [**30 秒快速上手**](#-30-秒快速上手) · [**真机界面实拍**](#-核心能力与实拍导览) · [**高频实战指南**](#-高频实战场景指南) · [**性能实测**](#-实测占用与诚实边界) · [**模块文档 (`docs/ue/`)**](docs/ue/README.md)

<br />

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/images/hero-overview-light.png" />
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/hero-overview-dark.png" />
  <img src="docs/images/hero-overview-dark.png" alt="核鉴 CoreSpec 主控台：3D 异构核晶格、物理/虚拟提交双账本、60 秒回放与单进程实时网速" width="100%" />
</picture>

<sub>自动跟随 GitHub 深浅主题切换预览 · 支持「冷青」「黑金」「铂白」与色觉友好主题 · 以上均为 Windows 真机实拍，非概念效果图</sub>

</div>

---

## 为什么选择 核鉴 · CoreSpec？

常规监控软件要么功能简陋看不到细账，要么常驻吃 CPU、占几百 MB 显存，甚至悄悄塞入高危未签名内核驱动。**核鉴 · CoreSpec** 从底层重写了 Windows 遥测与治理链路：

| 痛点对比 | 传统任务管理器 / 常规监控工具 | 核鉴 · CoreSpec v2.0 |
| --- | --- | --- |
| **常驻开销** | Web/Electron 面板常驻动辄 150–400 MB、持续占显存 | **冷态 0.033% CPU / 26.6 MB**；关闭主窗热退场后 **0.038% CPU / 14.8 MB**、**0 WebView2** |
| **显卡零干扰** | 界面硬件加速与全屏游戏/渲染/本地大模型争抢显存 | 主控台默认 `--disable-gpu --disable-gpu-compositing`，**零硬件 GPU 子进程** |
| **单进程实时网速** | 看不清具体哪个进程在跑流量或只给粗略总值 | 原生 P/Invoke ETW 实时单进程网速 + 60 秒双线波形 + 吸顶连接明细 |
| **显卡到底被谁吃了** | 只有一个笼统百分比，查不到引擎与进程显存明细 | **专属显卡驾驶舱**：物理卡去重、3D/编解码引擎趋势、专用/共享显存与活跃进程一键调度 |
| **异构大小核调优** | 手算十六进制亲和力掩码（如 `0xC03C3`），极易配错 | **可视化 P-Core / E-Core 拓扑核心矩阵**，点选分组即刻生效，告别手算掩码 |
| **系统安全边界** | 依赖 WinRing0 等高危第三方驱动，易触发反作弊拦截 | **零第三方内核驱动**；纯标准 Windows 只读接口 + L0–L3 四级护栏防误杀关键进程 |

---

## 核心能力与实拍导览

### 1. 三层渐进架构：轻看一眼不打扰，点开即深度掌控

- **L0 托盘微图标**：常驻任务栏实时映射系统状态，后台零 WebView2、零磁盘/温度 IOCTL 唤醒。
- **L1 纯原生无焦点飞出 HUD**：单击托盘瞬时弹出，**绝不抢占全屏游戏或文档焦点**，一眼看完核心负载、高虚拟提交预警与 Top 5 占用进程，并支持一键定位。
- **L2 3D 光学主控台**：按需唤醒、关闭自动释放进程回归托盘极省态；提供冷青 / 黑金 / 铂白与色觉友好配色。

<table>
  <tr>
    <td width="34%" align="center">
      <img src="docs/images/l1-flyout-hud.png" alt="L1 纯原生无焦点托盘飞出 HUD" width="100%" />
      <br /><sub><b>L1 原生无焦点 HUD</b>：零 WebView2、不抢焦点、一眼看清 P/E 核与 Top 5</sub>
    </td>
    <td width="66%" align="center">
      <img src="docs/images/hero-overview-light.png" alt="L2 铂白浅色主控台" width="100%" />
      <br /><sub><b>L2 铂白浅色主题</b>：3D 异构核负载晶格、物理/虚拟提交双账本与 60s 时间轴回放</sub>
    </td>
  </tr>
</table>

---

### 2. 进程深度检查器：实时单进程网速 + 四组优先级一键调度

点击任意进程滑出右侧深度检查器，**无需翻找多级右键菜单**：
- **四组统一优先级面板**：同屏直接调节 **CPU / I/O / 内存 / WDDM GPU 优先级**（对齐 Process Lasso，GPU 支持 0–5 档且高危档位带二次确认与一键还原，永久规则硬锁安全上限 0–3）。
- **独立网络与服务页签**：单进程 4 项网络 KPI、60 秒收发双线波形与吸顶连接列表；支持安全挂起（带崩溃恢复账本）、效率模式、修剪工作集及「保存当前配置为永久规则」。

<div align="center">
  <img src="docs/images/process-drawer.png" alt="进程深度检查器抽屉：四组优先级、网络 KPI 与快捷处置" width="96%" />
</div>

---

### 3. 硬件全景四象限 & 显卡驾驶舱：看清每一瓦功耗与每一块显存

切入「硬件性能」页才按需启动硬件采集链，离开即刻释放全部句柄（不拖累常驻）：
- **全景四象限**：单屏同时浏览 20+ 异构核心热力、去重物理显卡、8 格精细内存分区（活跃/修改页/备用缓存/分页池）与带温度/IOPS/延迟队列的紧凑磁盘表。
- **显卡专属驾驶舱**：自动滤除虚拟显示节点还原物理独显，实时展示 **3D 渲染 / 显存复制 / 编解码等引擎占用**、专用与共享显存条、温度/功耗/频率/风扇传感器，以及 **活跃 GPU 进程排行**（点击「调度」直达抽屉定位）。

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/images/hardware-overview.png" alt="硬件性能全景四象限" width="100%" />
      <br /><sub><b>硬件全景概览</b>：异构核、物理显卡、8 格内存与磁盘温度/IOPS 同屏尽览</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/images/gpu-cockpit.png" alt="显卡专属驾驶舱" width="100%" />
      <br /><sub><b>显卡驾驶舱</b>：引擎趋势、显存分布、板卡传感器与活跃 GPU 进程一键调度</sub>
    </td>
  </tr>
</table>

---

### 4. 智能持续治理 & 可视化 P/E 拓扑选核：彻底告别手算掩码

- **持续治理引擎**：内置 **ProBalance 动态响应保护**（自动压制抢占 CPU 的后台进程，支持真实「排除前台进程」防误伤当前游戏/工作窗）、**SmartTrim 智能内存修剪**、**性能模式电源方案联动**与 **Watchdog 看门狗**（支持按负载自动降 CPU/I/O 优先级，并在负载回稳连续 **5 秒后自动恢复**，附带可审计恢复账本）。
- **永久规则零门槛配置**：智能目标选择器直接从运行中进程或 `.exe` 文件选取；**可视化 CPU 拓扑核心矩阵** 自动识别本机 P-Core / E-Core 分组与超线程配对，一键「仅性能核」「仅能效核」「避开 Core 0」，十六进制掩码自动折叠收纳在高级区。

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/images/governance-engine.png" alt="智能治理引擎：ProBalance、SmartTrim 与顶置统一保存栏" width="100%" />
      <br /><sub><b>智能治理总控</b>：顶栏唯一状态保存条、ProBalance & SmartTrim 排除前台真开关</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/images/core-picker-matrix.png" alt="可视化异构 P/E 拓扑核心选择器矩阵" width="100%" />
      <br /><sub><b>可视化拓扑选核</b>：自动分出 P-Core / E-Core 物理核组，点选即生成精准亲和力</sub>
    </td>
  </tr>
</table>

---

### 5. 开机启动项、系统服务验签 & 四级进程安全护栏

- **开机启动项 & 系统服务双页签**：一键「隐藏 Microsoft 签名」快速聚焦第三方驻留项；基于 Windows 原生 `WinVerifyTrust` 区分 **宿主 EXE** 与 **服务 DLL** 真实签名（`svchost` 缺失 `ServiceDll` 绝不借壳冒充有效签名），自带断链检测与本地化说明。
- **L0–L3 四级防误杀护栏**：
  - `L0 普通应用`：支持挂起、效率模式、核亲和、四组优先级与安全结束。
  - `L1 桌面外壳`（如 `explorer.exe`）：引导「安全重启外壳」，强杀需二次确认。
  - `L2 系统服务`（如 `svchost` / `vmmemWSL`）：建议先挂起观察，结束需长按 `1.2s`。
  - `L3 核心保护`（`dwm.exe` 及所有 `IsProcessCritical` 进程）：**永久锁定禁止挂起或结束**，全部操作绑定 `(PID, CreateTime)` 防止 PID 复用误杀。

---

## 30 秒快速上手

### 第一步：下载并直接运行（零安装、零运行库依赖）

1. 前往 [**GitHub Releases**](https://github.com/Cormor/CoreSpec/releases/latest) 下载单文件可执行程序 `CoreSpec-v2.0.1-win-x64.exe`（约 `20.4 MB`，已自包含 `.NET 6` 运行时，仅复用系统自带 WebView2）。
2. 将文件放到任意固定目录（例如 `D:\Tools\CoreSpec\CoreSpec.exe`）双击即可运行，**无需安装**。
   - **普通权限即可使用**：系统遥测、硬件监控、显卡驾驶舱、L1 托盘 HUD 与普通应用调度。
   - **按需一键提权**：如需查看**单进程实时网速（ETW）**、调整系统进程优先级或管理开机管理员自启，点击主控台顶栏「**切换管理员**」即可无损无缝移交当前视图现场。

### 第二步：记住 3 个最顺手的日常入口

- **单击托盘图标** → 弹出 **L1 原生无焦点 HUD**（瞄一眼负载、不打断全屏游戏或输入）。
- **点击 HUD 底部「打开主控台」** 或 **右键托盘** → 进入 **L2 3D 主控台**；关窗后自动释放浏览器进程回到极省托盘态。
- **主控台内按 `Ctrl+K`** → 打开全局快捷命令面板（直接键入「冷青」「铂白」「显卡」「启动项」「高虚拟提交」直达目标）。

---

## 高频实战场景指南

| 你想解决什么问题 | 在 CoreSpec 里怎么做（3 步搞定） |
| --- | --- |
| **玩游戏 / 剪辑时后台程序突然拉满 CPU 卡顿** | 进入左侧 **智能治理 → 引擎总控** → 开启 **ProBalance** 并确认 **「排除前台进程」** 已开 → 点击右上角 **「应用更改」** 并打开 **「治理引擎总开关」**。 |
| **给大型编译 / 下载器限制只跑能效核（E-Core），把性能核留给前台** | 在 **进程总览** 点击目标进程打开抽屉 → 切到 **核亲和性** 点 **「仅能效核 (E)」** 即时生效；若想以后每次启动自动生效，点 **「保存当前配置为永久规则」**。 |
| **风扇狂转 / 显存爆满，想知道谁在偷偷用显卡** | 进入 **硬件性能 → 显卡** → 顶部看总占用与功耗温度，右侧点击忙碌引擎（如「3D 渲染」「视频解码」）自动筛选下方进程 → 点击目标行 **「调度」** 直达抽屉处理。 |
| **后台某程序偶发狂吃磁盘 I/O 拖慢整机** | 进入 **智能治理 → 限流与看门狗** → 新建规则选择进程（直接下拉选或浏览 `.exe`）→ 动作选 **「降低 I/O 优先级」** 并指定目标档位；负载回落稳定 **5 秒后自动恢复原优先级**。 |

---

## 实测占用与诚实边界

以下均为单文件正式版独立 35 秒压测实测数据（无人工修饰）：

| 运行阶段 | 平均 CPU 占用 | 峰值工作集 (MaxWS) | 单帧采样 P95 | WebView2 残留 | 硬件 GPU 子进程 |
| --- | --- | --- | --- | --- | --- |
| **冷启动托盘驻留（35s）** | **0.033%** | **26.6 MB**（私有 21.3 MB） | **0.78 ms** | **0** | **0** |
| **开窗遍历硬件/显卡页后热退场（35s）** | **0.038%** | **14.8 MB**（私有 12.1 MB） | **0.38 ms** | **0** | **0** |

**诚实数据边界（绝不造假）**：
- 严禁安装 WinRing0 等未签名或高危内核驱动；仅使用标准只读接口（`NtQuerySystemInformation`、PDH、DXGI/D3DKMT、NVML、原生存储 IOCTL、可选 HWiNFO 只读共享内存）。
- 当普通权限无法开启内核网络 ETW 会话或主板未暴露温度传感器时，界面如实显示 `—` 并给出说明，绝不伪造 `0 B/s` 或假温度。

---

## 安全更新、校验、构建与卸载

CoreSpec 在「**关于与说明**」页内置按需签名检查更新（托盘驻留态零网络连接与零后台轮询）：下载更新前严格通过内置 `Lixing Release Signing 2026` RSA-3072 公钥证书验签，并校验 `update-trust` 防降级/防篡改锚点，确认后执行无窗同卷原子替换重启。

<details>
<summary><b>展开：首次安装离线完整性校验（SHA-256 与 RSA-3072 签名核验命令）</b></summary>

- **内置发布公钥证书 SHA-256 指纹**：`18433d307b60c6962508c20e35e36206851bf69e2683a24fa43b2ec689ae69ca`
- **核对安装包摘要**（与 Release 中的 `SHA256SUMS.txt` 一致）：
  ```powershell
  Get-FileHash -Algorithm SHA256 .\CoreSpec-v2.0.1-win-x64.exe
  ```
- **使用仓库公钥证书离线核验 `lixing-update-manifest.json` 与 `lixing-update-manifest.sig`**：
  ```powershell
  $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path .\assets\release-certificate.cer))
  $certHash = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($cert.RawData)).ToLowerInvariant()
  if ($certHash -ne '18433d307b60c6962508c20e35e36206851bf69e2683a24fa43b2ec689ae69ca') { throw 'Certificate fingerprint mismatch' }
  $rsa = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($cert)
  $ok = $rsa.VerifyData(
    [IO.File]::ReadAllBytes('.\lixing-update-manifest.json'),
    [IO.File]::ReadAllBytes('.\lixing-update-manifest.sig'),
    [Security.Cryptography.HashAlgorithmName]::SHA256,
    [Security.Cryptography.RSASignaturePadding]::Pkcs1
  )
  Write-Host "Manifest signature verified: $ok"
  ```

</details>

<details>
<summary><b>展开：从源码自行构建、数据目录与一键卸载清理</b></summary>

- **环境要求**：Windows 10/11 x64、.NET 6.0 SDK（`win-x64`）。
- **一键构建单文件 `dist/CoreSpec.exe`**（内置组件哈希校验 + 全量自动化测试 + 程序集级裁剪）：
  ```powershell
  .\scripts\build.ps1
  # 可选：关闭 IL 裁剪构建
  .\scripts\build.ps1 -DisableTrim
  ```
- **数据与缓存目录**（跨运行目录共享配置，方便升级）：
  - 用户配置、规则、挂起账本与更新信任锚：`%USERPROFILE%\.lixing\corespec\`
  - WebView2 缓存、恢复账本、更新暂存与轮转日志：`%LOCALAPPDATA%\Lixing\CoreSpec\`
- **免安装彻底清理**：运行 `CoreSpec.exe --uninstall`（支持 `--no-uac`）或在「设置与记录」页点击「清理自启与本机缓存」，将自动移除自启注册表、计划任务与双套 WebView2 缓存（默认保留你的配置目录）。

</details>

---

## 模块级需求与设计文档（开发者入口）

所有功能模块的详细规格、数据链路、交互状态机与对外契约统一归口在 **`docs/ue/`**：

- **[docs/ue/README.md](docs/ue/README.md)** — 模块总索引与交付基线
  - [遥测采集、指标口径与 60s 环形回放契约](docs/ue/telemetry-and-metrics.md)
  - [L0 托盘、L1 原生无焦点 HUD 与 L2 生命周期契约](docs/ue/tray-and-lifecycle.md)
  - [L2 全功能 3D 光学主控台、L2 共享部件真相源与人因交互契约](docs/ue/main-console-and-viz.md)
  - [进程控制安全护栏、启动项、服务与开机自启契约](docs/ue/process-control-and-governance.md)
  - [进程持续治理引擎、持久化规则、ProBalance 与动作审计契约](docs/ue/process-governance-and-rules.md)
- 项目协作与构建维护规则见 [AGENTS.md](AGENTS.md)；公共控件消费锁定 `LixingComponents 0.3.2`（提交 `4441098`），归属见 [ui/vendor/lixing-components/NOTICE.txt](ui/vendor/lixing-components/NOTICE.txt)。

---

## 许可协议与支持开发

- **许可协议**：本项目原创源码与文档采用非商业源码可见许可 **CoreSpec Non-Commercial Source-Available License 1.0**（非 OSI 开源许可证），详见 [LICENSE](LICENSE)；第三方组件与共用资源归属见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
- **支持开发**：如果 CoreSpec 帮你在高负载下稳住了帧率或排查出了疑难占用，欢迎在应用内 **「关于与说明 → 支持开发」** 扫码自愿请作者喝杯咖啡，也欢迎点一颗 Star 支持项目持续迭代。
