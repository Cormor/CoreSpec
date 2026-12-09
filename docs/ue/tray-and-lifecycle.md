# L0 托盘、L1 原生无焦点 HUD 与 L2 生命周期契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`src/CoreSpec.Host/`

## 1. 单实例与启动参数契约
- 使用命名互斥体 `Local\CoreSpec_SingleInstance_v1` 保证同用户仅运行一个常驻实例；辅以当前用户独占命名管道 `CoreSpec_Wakeup_v1_<UserSid>`（仅接受本用户连接）。
- 命令行参数契约：
  - 无参数：首次启动展示 L2 主控台；二次启动通过命名管道通知首实例唤醒主控台并退出；
  - `--minimized`（登录自启默认参数）：静默常驻托盘，不建 L2 窗口、不建 WebView2、零焦点干扰；二次启动带 `--minimized` 静默退出；
  - `--uninstall`：若已有实例在运，经命名管道发送退出指令并等待原进程退出，再清理 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\CoreSpec` 与 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2\`，保留 `%USERPROFILE%\.lixing\corespec\` 并回报清理结果；
  - `--self-bench=<sec>` / `--verify-offscreen=<outDir>`：隔离无窗口自测与离屏截图验收入口。

## 2. L0 原生系统托盘微图标
- 依托 WinForms `ApplicationContext` + `NotifyIcon` 运行，零主窗常驻。
- **4 种实时动态高 DPI 图形样式**（随 `GetDpiForSystem()` 动态渲染 16/24/32px 内存位图，支持热切换并持久化）：`bars`（四维微柱阵）、`rings`（双环表）、`matrix`（全核光学点阵）、`digits`（紧凑双读数）；附带色觉友好形状角标（健康无标、警告右上三角、危急右上圆点）。
- **GDI 零句柄泄漏硬规矩**：每次替换 `NotifyIcon.Icon` 后必须立即调用 `user32.dll!DestroyIcon(prevHicon)` 释放旧非托管 `HICON`，60 秒压测 GDI/USER 句柄增量 `<= 2`。
- **`NotifyIcon.Text` 防崩截断**：实时 Tooltip 经统一截断函数强制 `<= 127` 字符，防止 `.NET` 抛 `ArgumentOutOfRangeException`。
- **Shell 重启自愈**：捕获 `RegisterWindowMessage("TaskbarCreated")` 后自动重建托盘图标并安全收起 L1 HUD；捕获 `WM_DISPLAYCHANGE` / `WM_SETTINGCHANGE` 重算定位。
- 原生 Unicode 右键菜单：打开完整主控台、显示/隐藏托盘快览、切换托盘样式（4 选 1）、冻结/恢复采样、开机登录时启动（实时勾选态）、退出核鉴。

## 3. L1 纯原生无焦点托盘飞出 HUD（零 WebView2、零 GPU）
- **交互触发**：左键单击托盘图标在任务栏工作区附近（经 `Cursor.Position` + `MonitorFromPoint` + `WorkingArea` 边界夹逼）毫秒级（`< 15 ms`）弹出，带 **250ms 防抖** 彻底防止“点托盘关后瞬开”；双击托盘直接唤醒 L2 主控台。
- **真·零抢焦点铁律**：窗体设置 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`，弹出使用 `ShowWindow(hwnd, SW_SHOWNOACTIVATE)`，重写 `WndProc` 拦截 `WM_MOUSEACTIVATE` 恒返回 `MA_NOACTIVATE`——无论弹出或点击内部排序/图钉/定位按钮，`GetForegroundWindow()` 均不离开用户前台应用（保护后台图形处理大户）。
- **内容与安全交互**：GDI+ 双缓冲自绘，色板同步读取 `ui/vendor/lixing-design/tokens.json`（支持冷青/黑金/白金与色觉友好）；含健康度徽章、图钉 Pin 置顶、关闭按钮、2×2 四维速览卡（点卡切换下方 Top 5 排序）、全核热力微格、物理/提交双轨条、Top 5 元凶列表（**主操作限定为只读「→ 定位主控台」**，不在轻浮层放一键误挂起按钮）、底部自耗徽章与「展开完整主控台」主按钮。
- **跨 UIPI 点击外部自动收起**：非 Pin 可见时以 **`SetWinEventHook(EVENT_SYSTEM_FOREGROUND)`** 为主监听任意前台切换（原生跨 UIPI，点管理员窗口也能可靠收起），辅以极简无托管分配的 `WH_MOUSE_LL`（仅比对 HUD 矩形并 `PostMessage` 异步收起），一旦隐藏或开启 Pin 立即卸载全部钩子。

## 4. L2 WebView2 生命周期状态机与零端口安全桥
- **默认零 GPU 干扰**：`CoreWebView2EnvironmentOptions.AdditionalBrowserArguments` 默认强制 `--disable-gpu --disable-gpu-compositing --disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection`（0 显存占用、0 GPU 引擎占用；设置页提供默认关闭的可选硬件加速开关，重启 L2 生效）；`UserDataFolder` 固定 `%LOCALAPPDATA%\Lixing\CoreSpec\WebView2\`。
- **显式异步状态机**：`Unloaded → Initializing → Active ↔ Suspended → Disposing → WaitingBrowserExit → Unloaded`：
  - 关窗默认最小化至托盘：立即通知前端 `{type:"lifecycle", state:"paused"}` 停止 rAF、停止推送、`controller.IsVisible = false`、调用 `TrySuspendAsync()`；
  - 空闲达到阈值（默认 20 秒，可配置 10s / 20s / 立即 / 不释放）后进入 `Disposing → WaitingBrowserExit`：记录 `BrowserProcessId`、`Dispose()` 控件与环境，**等待 `CoreWebView2Environment.BrowserProcessExited`（带 PID 退出轮询超时兜底）完成后才回 `Unloaded`**，杜绝重开撞 `0x8007139F` 锁冲突；
  - 清理缓存前亦必须沿此状态机等 `BrowserProcessExited` 彻底释放文件锁后再删目录。
- **零监听端口安全桥**：
  - 虚拟源固定为 RFC 6761 安全非路由域 **`https://corespec.localhost/`**；
  - `AddWebResourceRequestedFilter("https://corespec.localhost/*", All)` 拦截全部前端与 `LixingComponents` 资源，从程序集 `EmbeddedResource` 每次构造独立不提前释放的 `MemoryStream` 交给 `CreateWebResourceResponse`，响应头注入完整 MIME 与严格 CSP（`default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'none'`）；
  - 拦截 `NavigationStarting`（仅放行 `https://corespec.localhost`）与 `NewWindowRequested`（`Handled = true`），关闭 `AreHostObjectsAllowed`、默认右键菜单、缩放与自动填充；
  - `WebMessageReceived` 用 `Uri.TryCreate` 严格校验 `Scheme == "https" && Host == "corespec.localhost"`，所有命令走 `{reqId, cmd, payload}` 并返回结构化 `{reqId, ok, errorCode, win32Error, message, data}`。
