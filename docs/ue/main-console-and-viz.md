# L2 全功能 3D 光学主控台与人因交互契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`ui/`、`ui/vendor/lixing-components/`

## 1. 设计系统、高对比主题覆写与公共控件接入契约
- 严格消费锁定版本 `LixingComponents`（`ui/vendor/lixing-components/`：`tokens.css`、`components.css`、`components.js`、`motion.js`、`NOTICE.txt`、`release.json`），构建前强制校验全部 5 资产与 `definitionSHA256`；严禁修改 `ui/vendor/` 下任意字节。
- **唯一高对比覆写层 `ui/corespec-theme-overrides.css`**：按 `tokens.css → components.css → corespec-theme-overrides.css → styles.css` 加载，全部颜色覆写包裹于 `@media (forced-colors: none)` 且使用 `:where(...)` 零权重选择器，保障 Windows 高对比模式 100% 接管；全主题 6 组组合 WCAG 文本对比度 `>= 4.74:1`、控件边框 `>= 3.40:1`。
- **三轴主题属性严格对齐组件库协议**：
  - 深空冷青遥测（默认）：`data-palette="telemetry" data-theme="dark"`
  - 砺行精密黑金：`data-palette="gold" data-theme="dark"`
  - 昼间铂白浅色：`data-palette="telemetry" data-theme="light"`（历史 `gold/light` 自动无损迁移至 `telemetry/light`）
  - 色觉友好模式：`data-a11y="color-vision"`（仅覆写状态/强调/选中/图表色，中性底板严格继承冷青/黑金/铂白，并叠加四态几何形状双编码：`◆` 正常、`■` 提示/挂起、`▲` 警告、`●` 关键锁）
  - 支持 `ThemeFollowMode`（`system` 跟随系统 / `manual` 手动）；切主题瞬时禁用 1 帧 CSS `transition`（`.theme-switching`）杜绝灰帧残影；焦点外环仅响应 `:focus-visible`；完整响应 `prefers-reduced-motion` 与应用内一键「减弱动效」。
- 通用控件遵循组件库规范与 `design/README.md`：`LixingSwitch`（开关项）、`LixingSelect`（下拉项）、`LixingSegments`（2–3 项短枚举）；同行控件等高（顶栏 `30px`、卡片头 `26px`），所有动态数字强制 `tabular-nums`。

## 2. 固定视口骨架、三态顶舱与图形化性能契约
- **固定视口零跳动骨架**：`.app-shell` 锁定两行 Grid（`48px minmax(0, 1fr)`），挂起恢复提醒改置顶栏胶囊（`SuspendedLedgerCount` 驱动，0px 位移）；总览页锁定三行 Grid（顶舱 + `44px` 60s 多维回放轨 + 弹性进程表），`.table-scroll` 强制 `scrollbar-gutter: stable`、`table-layout: fixed`、`36px` 固定单行高与独立固定 `28px` 底栏（`.table-footer-bar`）。
- **总览顶舱三态（`OverviewHeaderMode`：`auto / standard / compact / collapsed`）**：标准态 `248px`（可拖拽 `[148, 360]`，3D 画布保底 `>= 176px`）、紧凑态 `156px`（切换 2D 全核微阵 + 横向双轨内存 + 极简趋势线，绝不压扁 3D）、折叠态 `48px`（单行 4 指标摘要条）；左导航在 `<= 1360px` 自动收折为 `56px` SVG 图标轨。
- **全局 Portal 与 Z-index 阶梯**：统一 `#floating-portal` 挂载弹出层，严格阶梯 `表头 10 → 抽屉 40 → Ctrl+K 60 → 菜单/Popover/LixingSelect 80 → Tooltip 90 → Toast 100`，带视口防裁切与 `Esc` 分层消费栈（含焦点回还）。
- **事件驱动重绘与按需限帧 rAF**：内存双舱透视图 / 空间树图、磁盘双极对数示波器与盘符队列热环、60 秒时间轴回放条、网络双极频谱仅在收到新遥测帧或交互时重绘 1 帧；仅 3D 热力晶格（拖拽/阻尼收敛期间）、3D 压力地形与 2.5D 总线流使用上限 **30fps** 按需 rAF，暂停/切页/减弱动效立即停帧。

## 3. 六大视图、27 列统一表格引擎与核心人因状态机
- **左侧导航 Rail（6 视图）**：`进程总览`、`硬件性能`、`网络活动`、`启动与服务`、`设置与记录`、`关于与说明`。
- **统一表格引擎 `ui/table-engine.js`（`DataTableController`）与 27 列主进程表**：
  - 统一覆盖全站 6+1 张表（`process`, `networkConn`, `hwCores`, `hwDisks`, `startup`, `services`, `spikes`），全部开放列宽拖拽（`250ms` `suppressSortClick` 防误触）、双击自适应、Pointer 列换序（主标识列锁定第 0 位）、列显隐与按 `tableId` 持久化；
  - 主进程表锁定 **27 列（默认可见 8 列：`name(228) + pid(64) + cpu(108) + mem(90) + commit(118) + disk(90) + netTotal(132) + netConns(126) = 956px` + 可选 19 列）**，全部 27 列 100% 可排序；未提权点击网速表头弹出诚实 Portal 引导（一键提权或暂按连接数排序）。
- **正交三状态机**：
  1. `StreamState`（`LIVE / FROZEN / REPLAY`）：`Space` 一键冻结，点击/拖动 `44px` 60s 多维回放轨（支持 `[CPU | 网速 | 内存 | 磁盘]` 四维切换）进入 `REPLAY` 态，展示真实历史磁盘/网络/进程快照并通过 4 处琥珀视觉信号清晰区分，`Esc` 返回 `LIVE`；
  2. `OrderState`（`AUTO / HOVER_LOCKED`）：悬停锁序监听区域覆盖整个 `.table-scroll`，上报 `pinnedKeys` 至后端稳态器，行内数值经 Keyed DOM Patch 续刷、零删行防竞态；离开或主动操作后平滑解锁；
  3. `ActionState`（分级防误杀）：L0 直接处置或挂起试探；L1（仅 `explorer.exe`）主推安全重启，强杀需长按 1.2s；L2 系统服务主推挂起试探，强杀需长按 1.2s；L3（`System`/`csrss`/`dwm` 与 `IsProcessCritical`）永久锁死禁用结束/挂起按钮；主动结束进程立即跳过 Grace 留存。
- **右侧 5-Tab 进程深度检查器抽屉**：`概览与处置`、`核亲和性`、`网络/服务`、`文件/路径`、`诊断与权限`，顶部对齐 `48px` 并响应 `REPLAY` 历史提示护栏。
- **全局快捷键与 `Ctrl+K` 命令面板**：支持 `Space`、`/`、`Ctrl+F`、`Ctrl+K`、`1–4`、`[`/`]`、`Esc`；命令面板提供「切换为管理员权限运行」与「前往开机自动启动设置」。

## 4. L2 权限胶囊、四类就地恢复与设置控件契约
- **顶栏权限胶囊与独立断点**：`.topbar-mid` 紧邻实时状态胶囊放置 30px 等高、`min-width: 98px` 权限胶囊（标准态带框次按钮「切换管理员」，授权中切换「正在授权…」并防重入；管理员态不透明胶囊「管理员」，点击展开权限摘要与自启快捷入口）。配合 3 条独立顶栏断点（`.brand-sub` `<= 1320px` 隐藏、`.topbar-low-priority` `<= 1200px` 收进「视图 ▾」、`.self-guard-pill` `<= 1120px` 隐藏并在「视图 ▾」顶部展示只读自身占用），保障 `960px–1440px` 零换行零裁切。
- **四类就地权限恢复（含严格 `!isElevated` 护栏）**：仅在 `!state.isElevated` 且操作返回权限受限（`ACCESS_DENIED`、`ELEVATION_REQUIRED`、`win32Error == 5`、`downgraded == true` 或 `commandLineDenyReason == "access_denied"`）时展示持久 C08 恢复条引导就地提权；**管理员态下遇系统拒绝绝不弹提权引导**，诚实告知受系统内核级保护。覆盖：① 进程检查器动作/优先级/命令行；② 系统服务启停；③ 所有用户启动项（带盾牌预告）；④ 进程表底栏/网速列头/网络页单进程网速入口。
- **设置页自启与手动默认提权控件**：
  - **「开机自动启动」**采用 `LixingSegments`（C20）三态互斥分段控件（`关闭` ｜ `标准权限` ｜ `管理员权限`，初始默认`关闭`）；标准账户禁用「管理员权限」并说明原因；开启管理员自启后若当前仍为标准态则原位展示过渡提醒条（「立即切换为管理员」）；便携路径失配展示 C08 警告条与「更新为当前位置」按钮；可写/临时目录附分级温和提醒；
  - **「手动打开时默认以管理员权限运行」**采用 `LixingSwitch`（C19）开关（初始默认`已关闭`，标准账户禁用）；
  - 全站面向终端用户的界面提示与错误文案彻底清除内部技术黑话（保留诊断细节于技术字段、日志及关于页可折叠运行诊断中）。
- **一次性 `handoffContext` 全现场还原**：`ui.ready` 同时兼容返回 `autoStart` / `autoStartStatus`（脱敏 DTO，不含命令行）、`elevationCapability`、`autoElevateDeclined` 与一次性 `handoffContext`，无损恢复活动视图、排序、搜索/筛选/核心定位、选中检查器抽屉 Tab、`wasReplayReset` 轻提示及 2 秒柔和定位高亮 `highlightTarget`，**严禁自动重放写操作**。
