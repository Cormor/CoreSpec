# L0 托盘、L1 原生无焦点 HUD 与 L2 生命周期契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Host/`

## 1. 单实例、跨 IL 提权移交、手动默认提权与启动参数契约
- 使用命名互斥体 `Local\CoreSpec_SingleInstance_v1`（配置当前用户 SID 权限，可空 `Mutex?` 安全捕获 `UnauthorizedAccessException`）保证同用户仅运行一个常驻实例；辅以当前用户独占命名管道 `CoreSpec_Wakeup_v1_<UserSid>`（当前用户最小 DACL，并通过 `SetSecurityInfo` 下调 Mandatory Label 为 `S:(ML;;NW;;;ME)`，保障 High IL 提权主实例运行期间仍可被 Medium IL 二次启动唤醒）。
- **一次性全现场实时提权移交协议（`handoff-<32hex>.json` + `QUIT_HANDOFF`）**：
  - 全入口（L2 顶栏权限胶囊、L0 托盘菜单、L1 悬浮窗、`Ctrl+K`、4 类受限操作恢复条）触发提权时，旧实例先行将全现场快照写入一次性交接文件 `%LOCALAPPDATA%\Lixing\CoreSpec\handoff-<32位小写hex>.json`（60 秒 TTL、读后即焚，常规启动清理 >5 分钟残留）；快照包含 `surface`（`"console" | "flyout" | "tray"`）、`windowState` / `windowBounds`（最大化时取 `RestoreBounds`，恢复时经多屏 `WorkingArea` 钳位）、`flyoutSortBy` / `flyoutAnchorX` / `flyoutAnchorY` / `flyoutPinned`、以及筛选/搜索/排序/选中抽屉/`wasReplayReset`/`highlightTarget`，**严禁自动静默重放任何破坏性或写入操作**；
  - 旧实例在 `Task.Run` 后台线程以 `Verb = "runas"` 拉起 `--elevated-handoff --handoff-pid=<pid> --handoff-ct=<createTime> --handoff-caller-sid=<sid> --handoff-token=<32hex>`（同时向后兼容 `--handoff-view/sort/desc`），旧实例绝不提前自退（UAC 取消 `1223` 清理临时交接文件并返回 `UAC_CANCELLED` 原样续跑）；
  - **<50ms 跨账户熔断**：提权新实例首行校验 `--handoff-caller-sid` 与当前用户 SID；若不一致（确认框切换至另一管理员账户），严禁连接管道、严禁等待 8 秒或杀原实例，`<50ms` 内给出友好中文提示并退出 `1`；
  - 同账户交接强序：新实例先读删 `handoff-<token>.json` → 不先抢 Mutex，向旧实例管道发送专用 `QUIT_HANDOFF`（旧实例走静默移交退出并**明确跳过 `ResumeAllFromLedger()`**，保留挂起账本）→ 通过 `OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION)` 核对 `GetProcessTimes == handoffCt` 后 `WaitForSingleObject(..., 8000)` 等待旧进程退出 → 接管主实例 Mutex 并按 `surface` 精确还原（`tray` 静默驻留不弹窗；`flyout` 预热 ETW 后先恢复 `Pinned` 再 `ShowNearTray(anchorPt)` 不抢焦；`console` 按多屏钳位坐标原地重显并在 `ui.ready` 一次性下发 `handoffContext`）。
- **正交「手动打开时默认以管理员权限运行」（`AutoElevateOnManualLaunch`，默认关闭）与防循环红线**：
  - 启动强序：① 先检查单实例，若已有主实例在运，先调 `AllowSetForegroundWindow(ASFW_ANY)` 再经管道发 `SHOW_L2` 唤醒退出（0 次确认弹窗）；② 确认为首个新实例后，仅当 `AutoElevateOnManualLaunch == true`、当前属于同账户可提权管理员（`CanElevateSameUser`）且**未命中任何豁免条件**（已提权、`--minimized`、`--verify-offscreen`、`--self-bench`、`--uninstall`、`--elevated-handoff`、`--task-op`、`--autostart-elevated`、`--auto-elevate-attempted`、`!Environment.UserInteractive`）时才触发自动提权；③ 触发前**先 `Dispose()` 释放单实例 Mutex**再 `runas --auto-elevate-attempted`；若用户取消系统授权（`1223`），重新构造并强校验 `IsPrimary` 后以标准权限正常打开，并通知前端展示轻提示（`autoElevateDeclined`）。
- **开机管理员权限自启接管（`--autostart-elevated`）**：
  - **高权门控**：仅当当前进程真实处于管理员权限（`IsElevated == true`）且带 `--autostart-elevated` 时，才允许向现有标准权限主实例发送 `QUIT_HANDOFF_AUTOSTART`（普通权限伪造参数无效，已处于管理员权限的在运实例收到亦忽略）；
  - 旧标准权限实例若主窗真实可见（`State == Active && WindowForm.Visible`），先写一次性标记 `%LOCALAPPDATA%\Lixing\CoreSpec\autostart-takeover.json`（15 秒 TTL）再静默移交退出；新管理员实例循环等待获取主实例 Mutex **`>= 6000ms`**，接管后若存在有效 `autostart-takeover.json` 则保住 L2 主窗，否则严格静默驻留托盘。
- 命令行参数契约：
  - 无参数：首次启动按设置决定正常显示 L2 主控台或触发同账户自动提权；二次启动先调用 `AllowSetForegroundWindow(ASFW_ANY)` 再通过命名管道通知首实例唤醒主控台并退出；
  - `--minimized` / `--autostart-elevated`：静默常驻托盘，不建 L2 窗口、不建 WebView2、零焦点干扰；
  - `--task-op={install-elevated-autostart|remove-elevated-autostart} --expected-sid=<sid> --result-file="<tmpJson>"`：极速无窗静默子命令（绝不接受外部 `--exe-path`、首行校验 SID 防跨账户写、严格校验结果文件名正则与无重解析点、`FileMode.CreateNew` 写入即退，冻结退出码 `0=OK / 21=CROSS_ACCOUNT_UAC_UNSUPPORTED / 22=INVALID_ARGS / 23=OP_FAILED`）；
  - `--elevated-handoff --handoff-pid=<pid> --handoff-ct=<ct> --handoff-caller-sid=<sid> --handoff-token=<32hex>`：提权移交专用启动参数（向后兼容 `--handoff-view/sort/desc`）；
  - `--uninstall`（支持 `--no-uac`）：若已有实例在运，经命名管道发送常规 `QUIT` 指令并等待原进程退出，再双清 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\CoreSpec`、Task Scheduler 计划任务 `\Lixing\CoreSpec_ElevatedAutoStart_<UserSid>`（无管理员任务时零确认；存在且标准权限未带 `--no-uac` 时走 `--task-op=remove-elevated-autostart`；取消或带 `--no-uac` 诚实返回 `ok: false, elevatedAutoStartRemoved: false, errorCode: "ELEVATION_REQUIRED"` 与非 0 退出码）及普通/提权双套 WebView2 缓存目录（`WebView2\`、`WebView2-Elevated\`），保留 `%USERPROFILE%\.lixing\corespec\`；
  - `--self-bench=<sec>` / `--verify-offscreen=<outDir>`：隔离无窗口自测与离屏截图验收入口（`ResizeForVerification` 使用目标屏真实 DPI 与 `ClientSize` 确保 CSS 视口精确匹配）。

## 2. L0 原生系统托盘微图标
- 依托 WinForms `ApplicationContext` + `NotifyIcon` 运行，零主窗常驻。
- **4 种实时动态高 DPI 图形样式**（随 `GetDpiForSystem()` 动态渲染 16/24/32px 内存位图，支持热切换并持久化）：`bars`（四维微柱阵）、`rings`（双环表）、`matrix`（全核光学点阵）、`digits`（紧凑双读数）；附带色觉友好形状角标（健康无标、警告右上三角、危急右上圆点）。
- **GDI 零句柄泄漏硬规矩**：每次替换 `NotifyIcon.Icon` 后必须立即调用 `user32.dll!DestroyIcon(prevHicon)` 释放旧非托管 `HICON`，60 秒压测 GDI/USER 句柄增量 `<= 2`。
- **`NotifyIcon.Text` 防崩截断与权限标识**：`BuildSafeTooltip(frame, isElevated)` 管理员态首行展示 `核鉴 CoreSpec（管理员）`，经统一截断函数强制 `<= 127` 字符，防止 `.NET` 抛 `ArgumentOutOfRangeException`。
- **Shell 重启自愈（含 UIPI 跨完整性消息放行）**：`ShellEventListenerWindow` 创建句柄后立即调用 `ChangeWindowMessageFilterEx(..., MSGFLT_ALLOW)` 放行 `TaskbarCreated`、`WM_SETTINGCHANGE` 与 `WM_DISPLAYCHANGE`（根治管理员运行下资源管理器重启后托盘图标永久消失的故障），捕获 `TaskbarCreated` 后自动重建托盘图标并安全收起 L1 HUD。
- 原生 Unicode 右键菜单：打开完整主控台、显示/隐藏托盘快览、**固定权限槽**（标准态可点 `切换为管理员运行`—主窗未开时以 `surface="tray"` 无损提权不抢焦；管理员态展示禁用项 `✓ 当前为管理员权限运行`）、切换托盘样式（4 选 1）、暂停/恢复采样、**三态自启子菜单 `开机自动启动 ▸`**（`关闭` / `标准权限（静默驻留）` / `管理员权限（免确认弹窗）`，纯标准账户禁用第 3 项）、退出核鉴。

## 3. L1 纯原生无焦点托盘飞出 HUD（零 WebView2、零 GPU，多屏混 DPI 防裁切）
- **多屏混缩放与精确几何定位**：弹出前经 `MonitorFromPoint` + `GetDpiForMonitor` 取得目标屏真实 DPI 写入单一 `_effectiveDpi` 真源，并在 `WndProc` 拦截 `WM_DPICHANGED (0x02E0)` 同步重算尺寸与命中框；调用 `GetMonitorInfoW` 对比 `rcMonitor` 与 `rcWork` 判定多屏四向任务栏位置，外边距 `ScaleInt(8)`，先算物理矩形再经 `SetWindowPos(..., SWP_NOACTIVATE)` 原子落位；逻辑宽 `424px`，标准态（Top 5）`550px`（`1080p@175%` 稳住不降级，Footer 自底向上锚定 `H - 47` 留 `+14px` 净空），紧凑态（Top 3）`456px`，超矮屏自动等比缩放确保 100% 位于工作区内。带 **250ms 防抖** 防止“点托盘关后瞬开”；双击托盘直接唤醒 L2 主控台。
- **真·零抢焦点铁律**：窗体设置 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`，弹出使用 `ShowWindow(hwnd, SW_SHOWNOACTIVATE)`，重写 `WndProc` 拦截 `WM_MOUSEACTIVATE` 恒返回 `MA_NOACTIVATE`——无论弹出或点击内部排序/图钉/定位按钮，`GetForegroundWindow()` 均不离开用户前台应用（保护后台图形处理大户）。
- **内容、高对比色彩与紧凑权限交互**：GDI+ 双缓冲自绘，色板按 `tokens.json → tokens.css → corespec-theme-overrides.css` 三级级联同步（支持 `@media (forced-colors: none)` 解包、四主题与色觉友好、以及 `ThemeFollowMode == "system"` 跟随系统主题）；核心热力格采用 5 档离散色阶 + WCAG `PickReadableText`；含健康度高对比胶囊、**顶栏紧凑权限微标**（`x: 170`，高 `22px`，标准态可点 `提权` `56px` / 管理员态只读 `管理员` `66px`，距置顶按钮净空 `>= 90px`）、图钉 Pin 置顶、关闭按钮、2×2 四维速览卡（网络卡主值与副行严格统一 `NetRateUnit`，彻底清除裸 `M` 与混制；磁盘副行补全 `MB/s` 单位；点卡切换下方排行，ETW 激活态直接显示单进程实时网速；未提权按网络排行时在列表标题行右侧 `x: 306..412` 原位渲染 `开启单进程网速 ↗` 胶囊，点击后携 `surface="flyout"`、当前锚点、图钉与网络排序触发无损提权）、核心负载热力微格、物理/提交双轨条、Top 5/3 元凶列表（含四态几何形状双编码，主操作限定只读「→ 定位主控台」）、底部自耗与「打开主控台 →」按钮。
- **跨 UIPI 点击外部自动收起**：非 Pin 可见时以 **`SetWinEventHook(EVENT_SYSTEM_FOREGROUND)`** 为主监听任意前台切换（原生跨 UIPI，点管理员窗口也能可靠收起），辅以极简无托管分配的 `WH_MOUSE_LL`（仅比对 HUD 矩形并 `PostMessage` 异步收起），一旦隐藏或开启 Pin 立即卸载全部钩子。

## 4. L2 WebView2 生命周期状态机与零端口安全桥
- **默认零 GPU 干扰与跨提权目录隔离**：`CoreWebView2EnvironmentOptions.AdditionalBrowserArguments` 默认强制 `--disable-gpu --disable-gpu-compositing --disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection`（0 显存占用、0 GPU 引擎占用；设置页提供默认关闭的可选硬件加速开关，重启 L2 生效）；`UserDataFolder` 按权限物理隔离：普通权限 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2\`，提权运行 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2-Elevated\`；窗口背景与 `DefaultBackgroundColor` 从当前主题 `Canvas` 读取，消除首帧闪屏。
- **显式异步状态机**：`Unloaded → Initializing → Active ↔ Suspended → Disposing → WaitingBrowserExit → Unloaded`：
  - 关窗默认最小化至托盘：立即通知前端 `{type:"lifecycle", state:"paused"}` 停止 rAF、停止推送、`controller.IsVisible = false`、调用 `TrySuspendAsync()`；
  - 空闲达到阈值（默认 20 秒，可配置 10s / 20s / 立即 / 不释放）后进入 `Disposing → WaitingBrowserExit`：记录 `BrowserProcessId`、`Dispose()` 控件与环境，**等待 `CoreWebView2Environment.BrowserProcessExited`（带 PID 退出轮询超时兜底）完成后才回 `Unloaded`**，杜绝重开撞 `0x8007139F` 锁冲突；
  - 清理缓存前亦必须沿此状态机等 `BrowserProcessExited` 彻底释放文件锁后再删目录。
- **零监听端口安全桥**：
  - 虚拟源固定为 RFC 6761 安全非路由域 **`https://corespec.localhost/`**；
  - `AddWebResourceRequestedFilter("https://corespec.localhost/*", All)` 拦截全部前端与 `LixingComponents` 资源，从程序集 `EmbeddedResource` 每次构造独立不提前释放的 `MemoryStream` 交给 `CreateWebResourceResponse`，响应头注入完整 MIME 与严格 CSP（`default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'none'`）；
  - 拦截 `NavigationStarting`（仅放行 `https://corespec.localhost`）与 `NewWindowRequested`（`Handled = true`），关闭 `AreHostObjectsAllowed`、默认右键菜单、缩放与自动填充；
  - `WebMessageReceived` 用 `Uri.TryCreate` 严格校验 `Scheme == "https" && Host == "corespec.localhost"`，所有命令走 `{reqId, cmd, payload}` 并返回结构化 `{reqId, ok, errorCode, win32Error, message, data}`。
