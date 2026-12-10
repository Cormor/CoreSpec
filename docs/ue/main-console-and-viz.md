# L2 全功能 3D 光学主控台与人因交互契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`ui/`、`ui/vendor/lixing-components/`

## 1. 设计系统、纯 Hex 高对比主题覆写与公共控件接入契约
- 严格消费锁定版本 `LixingComponents` `0.3.1`（`ui/vendor/lixing-components/`：`tokens.css`、`components.css`、`components.js`、`motion.js`、`NOTICE.txt`、`release.json`），构建前强制校验全部 5 资产与 `definitionSHA256`；严禁修改 `ui/vendor/` 下任意字节。
- **唯一高对比覆写层 `ui/corespec-theme-overrides.css`**：按 `tokens.css → components.css → corespec-theme-overrides.css → styles.css` 加载，全部颜色覆写包裹于 `@media (forced-colors: none)` 且使用 `:where(...)` 零权重选择器，全部颜色值强制纯 `#RRGGBB` Hex（严禁 `color-mix()` 与嵌套 `var()`），保障 Windows 高对比模式 100% 接管；升级昼间铂白（`telemetry/light`）高亮文字/控件墨水（`--accent: #00647A`、`--accent-fill / --choice-fill: #00738C`、`--primary-hover: #005D73`、`--primary-pressed: #004A5C`、`--success: #046A46`、`--info: #0E58A8`、`--warning: #994800`、`--danger: #BD1737`）与光学图形色（含 `--viz-danger: #DC2244`），并补齐全部五套主题 `--heat-1..3-bg` / `--heat-1..3-bg-selected` / `--heat-1..3-bar` / `--heat-1..3-ink`；全主题组合 WCAG 文本对比度 `>= 4.5:1`、控件边框与热力条 `>= 3.0:1`。
- **三轴主题属性严格对齐组件库协议**：
  - 深空冷青遥测（默认）：`data-palette="telemetry" data-theme="dark"`
  - 砺行精密黑金：`data-palette="gold" data-theme="dark"`
  - 昼间铂白浅色：`data-palette="telemetry" data-theme="light"`（历史 `gold/light` 自动无损迁移至 `telemetry/light`）
  - 色觉友好模式：`data-a11y="color-vision"`（仅覆写状态/强调/选中/图表与热力色，中性底板严格继承冷青/黑金/铂白，并叠加四态几何形状双编码：`◆` 正常、`■` 提示/挂起、`▲` 警告、`●` 关键锁）
  - 支持 `ThemeFollowMode`（`system` 跟随系统 / `manual` 手动）；切主题瞬时禁用 1 帧 CSS `transition`（`.theme-switching`）杜绝灰帧残影；焦点外环仅响应 `:focus-visible`（`.lx-input` 强制 `outline-offset: -3px` 与紧凑高度覆写）；完整响应 `prefers-reduced-motion` 与应用内一键「减弱动效」。
- 通用控件遵循组件库规范与 `design/README.md`：`LixingSwitch`（开关项，宿主回填调用 `setChecked` 防双切）、`LixingSelect`（下拉项，C12 触发器 `.lx-combobox`）、`LixingSegments`（2–3 项短枚举）、C07 `.lx-range-preset`（`0.1s–5.0s` 连续/快捷档位）；同行控件等高，所有动态数字强制 `tabular-nums`。

## 2. 固定视口骨架、零裁切、精密刻度（`MeterCell`）与 4 级墙钟热力
- **固定视口零跳动零裁切骨架**：`.app-shell` 锁定两行 Grid（`48px minmax(0, 1fr)`），挂起恢复提醒改置顶栏胶囊（`SuspendedLedgerCount` 驱动，0px 位移）；总览页三行 Grid 使用 `--overview-top-h` + `--timeline-h`（常态 `44px`、`<=700px` 矮屏 `36px`）+ `minmax(0, 1fr)`；紧凑态顶舱 `146px`、`<=700px` 进程行高 `32px` 稳守首屏 `>= 8.34` 行；卡片宽按 `275px` 分双档展示盘/网实时读数，60s 回放轨划出顶部 8px 独立尖峰泳道；`.table-scroll` 强制 `scrollbar-gutter: stable`、`table-layout: fixed` 与独立固定 `28px` 底栏（`.table-footer-bar`）。
- **`MeterCell` 与 4 级墙钟异常热力高亮**：`.lx-meter-cell` 保持同行水平数字 + 底缘 `3px` 累计 `scaleX` 轨道（0.5% 量化脏缓存），覆盖主表/硬件/网络/顶栏折叠条/抽屉共 11 处视图；`data-heat="0|1|2|3"` 采用墙钟滞回协议（升 L1/L2 `>=600ms`、直跃 L3 `>=300ms`、降级 `-5%` 且 `>=1500ms`）标定 12 类异常。
- **事件驱动重绘、10Hz 极速通道与按需限帧 rAF**：`telemetry` 与 `telemetry.fast` 共带单调 `frameSeq` 防乱序覆盖，`sampleIntervalMs < 250ms` 时波形/刻度条跑满 10Hz、大字 KPI 与数字文本 4Hz (250ms) 稳读防抖，3D 画布在 `<=300ms` 切数据驱动重绘、拖拽按需唤醒 `<=30fps` rAF；`Viz.getPalette()` 仅初始化与切主题时计算。

## 3. 六大视图、7+1 表 `.col-filler` 统一列宽模型与核心人因状态机
- **左侧导航 Rail（6 视图）**：`进程总览`、`硬件性能`、`网络活动`、`启动与服务`、`设置与记录`、`关于与说明`。
- **统一表格引擎 `ui/table-engine.js`（`DataTableController`）与 `.col-filler` 列宽模型**：
  - 全站 7+1 张表统一改用绝对像素 `<col>` + 最右不可交互弹性留白尾列 `.col-filler`（$w_{\text{filler}} = \max(0, C - S)$，表宽 $W = S + w_{\text{filler}}$；独立维护 `fillerTd`、拖列换序严格过滤 `th[data-col-id]`、空态行 `colspan="${visCols.length + 1}"`），列宽上下限统一放宽至 **`[44, 800]`**，`WidthsCustomized` 独立标记；
  - `TablePrefsVersion = 2` 无损迁移：加载 v1 旧配置若列宽完全匹配 v1.1 默认值则自动升级为 v1.2 精算默认宽并置 `WidthsCustomized = false`，真实改动过则保留旧宽并置 `WidthsCustomized = true`；
  - 主进程表锁定 **27 列（默认可见 8 列：`name(220) + pid(68) + cpu(112) + mem(88) + commit(94) + disk(96) + netTotal(104) + netConns(148) = 930px` + 可选 19 列）**，全部 27 列 100% 可排序；`hwCores` / `hwDisks` / `networkConn` / `spikes` 全数升级 Keyed Row Patch；`networkConn` 消费后端筛选排序前 200 条并展示完整 `TotalConnectionCount` / `FilteredConnectionCount` 底栏。
- **正交三状态机**：
  1. `StreamState`（`LIVE / FROZEN / REPLAY`）：`Space` 一键冻结，点击/拖动 `44px` 60s 多维回放轨（支持 `[CPU | 网速 | 内存 | 磁盘]` 四维切换）进入 `REPLAY` 态，展示真实历史磁盘/网络/进程快照并通过 4 处琥珀视觉信号清晰区分，`Esc` 返回 `LIVE`；
  2. `OrderState`（`AUTO / HOVER_LOCKED`）：悬停锁序监听区域覆盖整个 `.table-scroll`，上报 `pinnedKeys` 至后端稳态器，行内数值经 Keyed DOM Patch 续刷、零删行防竞态；离开或主动操作后平滑解锁；
  3. `ActionState`（分级防误杀）：L0 直接处置或挂起试探；L1（仅 `explorer.exe`）主推安全重启，强杀需长按 1.2s；L2 系统服务主推挂起试探，强杀需长按 1.2s；L3（`System`/`csrss`/`dwm` 与 `IsProcessCritical`）永久锁死禁用结束/挂起按钮；主动结束进程立即跳过 Grace 留存。
- **右侧 5-Tab 进程深度检查器抽屉**：`概览与处置`、`核亲和性`、`网络/服务`、`文件/路径`、`诊断与权限`，顶部对齐 `48px` 并响应 `REPLAY` 历史提示护栏。
- **全局快捷键与 `Ctrl+K` 命令面板**：支持 `Space`、`/`、`Ctrl+F`、`Ctrl+K`、`1–4`、`[`/`]`、`Esc`；命令面板提供「切换为管理员权限运行」与「前往开机自动启动设置」。

## 4. L2 权限胶囊、四类就地恢复与设置控件契约
- **顶栏状态/权限胶囊与独立断点**：`.topbar-mid` 紧邻可点实时状态胶囊（`#streamStatusPill` 弹出快捷频率/实时耗时/暂停控制）放置 30px 等高、`min-width: 98px` 权限胶囊（标准态带框次按钮「切换管理员」，授权中切换「正在授权…」并防重入；管理员态不透明胶囊「管理员」，点击展开权限摘要与自启快捷入口）。配合 3 条独立顶栏断点（`.brand-sub` `<= 1320px` 隐藏、`.topbar-low-priority` `<= 1260px` 收进「视图 ▾」、`.self-guard-pill` `<= 1120px` 隐藏并在「视图 ▾」顶部展示只读自身占用，并在 `<= 960px` 切换紧凑 `.suspended-pill`），保障最坏并发态下 `960px–1440px` 零换行零裁切。
- **四类就地权限恢复（含严格 `!isElevated` 护栏）**：仅在 `!state.isElevated` 且操作返回权限受限（`ACCESS_DENIED`、`ELEVATION_REQUIRED`、`win32Error == 5`、`downgraded == true` 或 `commandLineDenyReason == "access_denied"`）时展示持久 C08 恢复条引导就地提权；**管理员态下遇系统拒绝绝不弹提权引导**，诚实告知受系统内核级保护。覆盖：① 进程检查器动作/优先级/命令行；② 系统服务启停；③ 所有用户启动项（带盾牌预告）；④ 进程表底栏/网速列头/网络页单进程网速入口。
- **设置页自启与手动默认提权控件**：
  - **「开机自动启动」**采用 `LixingSegments`（C20）三态互斥分段控件（`关闭` ｜ `标准权限` ｜ `管理员权限`，初始默认`关闭`）；标准账户禁用「管理员权限」并说明原因；开启管理员自启后若当前仍为标准态则原位展示过渡提醒条（「立即切换为管理员」）；便携路径失配展示 C08 警告条与「更新为当前位置」按钮；可写/临时目录附分级温和提醒；
  - **「手动打开时默认以管理员权限运行」**采用 `LixingSwitch`（C19）开关（初始默认`已关闭`，标准账户禁用）；
  - 全站面向终端用户的界面提示与错误文案彻底清除内部技术黑话（保留诊断细节于技术字段、日志及关于页可折叠运行诊断中）。
- **一次性 `handoffContext` 全现场还原**：`ui.ready` 同时兼容返回 `autoStart` / `autoStartStatus`（脱敏 DTO，不含命令行）、`elevationCapability`、`autoElevateDeclined` 与一次性 `handoffContext`，无损恢复活动视图、排序、搜索/筛选/核心定位、选中检查器抽屉 Tab、`wasReplayReset` 轻提示及 2 秒柔和定位高亮 `highlightTarget`，**严禁自动重放写操作**。
