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
- **事件驱动重绘、10Hz 极速通道、统一单一按需 rAF 时钟与 `0.1s` 全站丝滑过渡**：`telemetry` 与 `telemetry.fast` 共带单调 `frameSeq` 防乱序覆盖。废除旧 `dataDriven` 硬跳与 `animSettleFrames > 6` 第 7 帧暴力截断：改用 `wake3D(opts)` 唯一按需 `requestAnimationFrame` 时钟与 5 画布独立脏标记 `canvasDirty`（3D 拖拽/相机运动 `16.6ms <= 60fps`、`<500ms` 高频档 `31.0ms <= 32fps`、`>=500ms` 常规档 GPU 开 `40.0ms <= 25fps` / 软件默认 `62.0ms <= 16fps`；全部画布返回 `stillNeeds === false` 立即停帧休眠；全画布 `{ alpha: false }` + DPR 上限 `1.5`）；拖拽 1:1 跟手、滚轮/复位 $\tau_{\text{cam}} = 55\text{ms}$、核心柱体自适应 $\tau_{\text{core}} = \text{clamp}(T_{\text{sample}} \times 0.45, 55\text{ms}, 110\text{ms})$；磁盘/网络频谱采用 `250ms` 恒定墙钟桶（120 桶 = 30s）；监听 `prefers-reduced-motion` 系统实时变化同步停帧；`MeterCell` 在非减弱动效与非回放态下启用 `transform` 过渡（`90ms / 140ms / 180ms` 自适应，进程表单元格显式 `will-change: auto` 消除常驻合成层爆炸），进程表采用视口窗口懒补丁与 `tbody` 单一事件委托；`shouldUpdateDigitalText` 在 `< 250ms` 档统一 4Hz (`250ms`) 稳读数字；`Viz.getPalette()` 预解析 RGB 与 `ResizeObserver` 缓存尺寸消除回流；硬件页 `hwMemLedgerGrid`、`hwGpuContainer`、`netAdaptersGrid` 升级 Keyed DOM Patch。

## 3. 六大视图、7+1 表 `.col-filler` 统一列宽模型与核心人因状态机
- **左侧导航 Rail（6 视图）**：`进程总览`、`硬件性能`、`网络活动`、`启动与服务`、`设置与记录`、`关于与说明`。
- **统一表格引擎 `ui/table-engine.js`（`DataTableController`）与 `.col-filler` + 横向滚动条无溢出自动隐藏**：
  - 全站 7+1 张表统一改用绝对像素 `<col>` + 最右不可交互弹性留白尾列 `.col-filler`，列宽上下限 `[44, 800]`，`WidthsCustomized` 独立标记；
  - `applyColWidths` 以 `Math.floor(rect.width - borderX - vScrollW)` 消除亚像素误差判定 `hasXOverflow = containerW > 0 && dataTotalW > containerW`：无溢出态置 `data-x-overflow="false"`、`--table-total-w: 100%`、`.col-filler { width: auto }`、`scrollLeft = 0`（默认 `overflow-x: hidden`，`960/1280/1440` 全部未溢出表横滚条严格为 `0px`）；真溢出态置 `data-x-overflow="true"` 才放开 `overflow-x: auto`；切换视图后同步重算当前表列宽；
  - 启动项与服务表操作列采用「主按钮 + `24px` `⋯` 更多操作菜单（`Portal.openMenu`）」且调宽至 `minWidth: 104 / defaultWidth: 116`，保证 `960×640` 双列与 `4.5px` 焦点环零裁切；`O-03` 工具栏核筛选徽标窄屏限宽省略不撑爆工具栏；
  - `TablePrefsVersion = 2` 无损迁移：加载 v1 旧配置若列宽完全匹配 v1.1 默认值则自动升级为 v1.2 精算默认宽并置 `WidthsCustomized = false`，真实改动过则保留旧宽并置 `WidthsCustomized = true`；
  - 主进程表锁定 **27 列（默认可见 8 列：`name(220) + pid(68) + cpu(112) + mem(88) + commit(94) + disk(96) + netTotal(104) + netConns(148) = 930px` + 可选 19 列）**，全部 27 列 100% 可排序；硬件页顶部增「温度与热力摘要条」，`hwDisks` 新增 `tempC` 列（含 `elevation_required` 提权引导与 `unsupported` 提示），`hwCores` `tempC` 列在 `cpu.tempSource === "unavailable"` 时不写盘临时隐藏（`skipPersist: true`）；`networkConn` 消费后端筛选排序前 200 条并展示完整 `TotalConnectionCount` / `FilteredConnectionCount` 底栏。
- **正交三状态机**：
  1. `StreamState`（`LIVE / FROZEN / REPLAY`）：解耦 `state.backendPaused` 与 `state.streamState`；`telemetry.paused` 在任意流态均同步 `backendPaused`；`exitReplay({ resumeLive })` 点击「返回实时」回 `LIVE`，`Esc`/拖回 `0s` 按 `backendPaused` 还原 `FROZEN` 或 `LIVE`；`Space` 放行命令面板打开态与标准交互控件聚焦态；`[`/`]` 解除 `timelineMetric === 'cpu'` 限制；`Ctrl+F`/`/` 优先聚焦本页搜索框；`Ctrl+K` 完整上下键与 `Home/End/Enter` 导航；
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

## 5. v1.3 交互与控制「状态—关联影响矩阵」

| 受影响控件/入口 | 全状态与数据可得性 | 对关联模块/后台/相邻控件的影响 | 跨层传输与视觉动态边界 | 最小真实装配验收路径 |
| --- | --- | --- | --- | --- |
| 全局 `Space` / 回放退出 / `Ctrl+K` / 挂起胶囊 | `LIVE` / `FROZEN` / `REPLAY` / 弹窗打开态 / 挂起空账本与提权后跨进程账本 | `telemetry.paused` 解耦同步 `backendPaused`；开挂起弹窗拉齐 `process.suspendedLedger`；`Space` 不劫持交互控件 | `process.suspendedLedger` 64 位 `createTime` 字符串传输 | L2 启动后实测暂停、回放退出、命令面板导航与挂起弹窗 |
| 晶格画布 / `0.1s` 采样 / `MeterCell` | `0.1s..5.0s`、减弱动效、GPU 加速开关、最小化暂停 | 切频/恢复/进出 Tier-1 清空 300ms 4 槽滑窗；`<250ms` 降 NIC 节流为 250ms；L1 限 4Hz 重绘 | 唯一 rAF + 合成层 `transform` + 4Hz 数字稳读，拖拽 1:1 | 切 0.1s 观察无锯齿、无平顶阶梯与拖拽不卡死 |
| 7+1 表格横向滚动与操作列 | 零溢出态 / 真溢出态 / 窄屏 `960×640` / 筛选后空态 | 切页重算列宽；隐藏排序列自动回退；操作列主按钮 + `⋯` 菜单防裁切 | `data-x-overflow` 与 `--table-total-w: 100%` 亚像素零溢出 | `verifyHorizontalScrollbarAutoHide()` + `verifyZeroClipping()` |
| 硬件页温度摘要 / 磁盘 `tempC` / CPU 每核温 | `nvml` / `pdh` / `hwinfo` / `acpi_zone` / `elevation_required` / `unsupported` / `unavailable` | `view.state`/`ui.ready` 在 `Task.Run` 同步预采；离开硬件页立刻停采清零；CPU 不可得时临时隐藏列（不写盘） | IOCTL `52->51`、HWiNFO `Pack=1 + VirtualQuery` 越界校验 | 硬件页首帧/暂停/5s 档立即可见，Tier-0 零额外句柄 |
| 检查器抽屉 / 筛选外选中 / 启动项与服务 | 活进程 / 已退出（含 `exited` 拒因）/ 挂起与效率模式 / 关键服务 / 未提权 | 控制动作后调 `RefreshProcessControlState` 实测刷新；`SelectedProcess` 保底更新筛选外进程；服务 `inFlight` 锁与 8s 重启退避 | `SelectedProcess` 与 `CreateTime`/`AffinityMask` 精确字符串往返 | 隔离靶进程控态、服务重启、启动项 `⋯` 定位闭环 |
