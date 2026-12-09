# L2 全功能 3D 光学主控台与人因交互契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`ui/`、`ui/vendor/lixing-components/`

## 1. 设计系统与公共控件接入契约
- 严格消费锁定版本 `LixingComponents`（`ui/vendor/lixing-components/`：`tokens.css`、`components.css`、`components.js`、`motion.js`、`NOTICE.txt`、`release.json`），构建前强制校验全部 5 资产与 `definitionSHA256`。
- **三轴主题属性严格对齐组件库协议**：
  - 深空冷青遥测（默认）：`data-palette="telemetry" data-theme="dark"`
  - 砺行精密黑金：`data-palette="gold" data-theme="dark"`
  - 昼间铂金白：`data-palette="gold" data-theme="light"`
  - 色觉友好模式：`data-a11y="color-vision"`（与常规 `standard` 切换，叠加形状编码）
  - 切主题时瞬时禁用 1 帧 CSS `transition`（`.theme-switching`）杜绝灰帧残影；焦点外环仅响应 `:focus-visible`；完整响应 `prefers-reduced-motion` 与应用内一键「减动」。
- 通用控件遵循组件库规范与 `design/README.md`：分段控制与页签指示条严格区分不混用、同行按钮等高、所有动态数字强制 `tabular-nums`。

## 2. 图形化与 3D 渲染性能契约（消除 60fps 空转）
- **事件驱动重绘**：内存双舱透视图 / 空间树图、磁盘双极对数示波器与盘符队列热环、60 秒时间轴回放条、网络双极频谱改为**仅在收到新 1Hz 遥测帧或用户指针交互时重绘 1 帧**，静态 0% 渲染耗损。
- **按需限帧 rAF**：仅 3D 20 核光学热力晶格（拖拽旋转或阻尼收敛期间）、3D 压力地形与 2.5D 总线流 / 网络粒子流使用上限 **30fps** 的按需 `requestAnimationFrame`，阻尼误差 `< 0.002` 或开启「减动」/ 收到宿主 `{type:"lifecycle", state:"paused"}` / 离开总览页时立即停止 rAF 调度。
- **3D 20 核热力晶格几何与交互契约**：
  - 严格右手坐标系（`+X` 右、`+Y` 上、`+Z` 朝观察者）、真透视近大远小、由远及近画家算法 + 2D 叉积背面剔除（360° 拖拽零穿帮），双层玻璃满载罩封装 + CNC 透视基板，动态适配任意物理核心拓扑（支持异构 P/E 分区或同构统一阵列）；
  - 点击任意 3D 晶柱的筛选语义诚实标注为「按核心亲和性允许 / 核集群筛选活跃进程」。

## 3. 六大视图与核心人因状态机
- **左侧导航 Rail（6 视图）**：`总览与进程`、`硬件与性能`、`网络与端口`、`启动与服务`、`档案与设置`、`关于与架构说明`。
- **正交三状态机**：
  1. `StreamState`（`LIVE / FROZEN / REPLAY`）：`Space` 一键冻结，点击/拖动 60s 时间轴任一点进入 `REPLAY` 态向后端取真实历史切片同步定格 3D 晶格/双舱/进程表，`Esc` 返回 `LIVE`；
  2. `OrderState`（`AUTO / HOVER_LOCKED`）：指针进入进程表 `tbody` 立即锁定行 ID 序列不乱跳，行内数值与 15s 火花线经 **Keyed DOM Patch**（禁止 `innerHTML` 重建整表！）持续实时刷新，表头浮现锁序状态条与新升高数量提示，离开 400ms 后平滑恢复；
  3. `ActionState`（分级防误杀）：L0 直接处置或挂起试探；L1（仅 `explorer.exe`）主推安全重启，强杀需长按 1.2s 进度环；L2 系统服务主推挂起试探观察秒表，强杀需长按 1.2s；L3（`System`/`csrss`/`dwm` 与 `IsProcessCritical`）永久锁死禁用结束/挂起按钮。
- **真实数据连接与诚实空态/异常态**：顶部显示真实自耗守卫徽章（本应用进程 + 归属 WebView2 子进程合并统计）；若上次存在崩溃残留挂起账本，顶部展示醒目「一键恢复挂起进程」横幅；权限不足或不可得字段（如核温 `N/A`、未提权命令行/单进程网速）清晰标注边界与提权说明，绝不虚构假数。
- **右侧 5-Tab 进程深度检查器抽屉**：`概览与处置`、`核亲和性`（动态生成与主机核数一致的 P/E 核矩阵，一键设全核/仅P/仅E/单核切换并即时回读生效值）、`网络/服务`（真实端口与 `svchost` 服务名）、`文件/路径`（按需查询命令行、发行商与打开所在目录）、`诊断与权限`。
- **全局快捷键与 `Ctrl+K` 命令面板**：支持 `Space`、`/`、`Ctrl+F`、`Ctrl+K`、`1–4`、`[`/`]`、`Esc`。
