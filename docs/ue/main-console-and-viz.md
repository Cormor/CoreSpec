# L2 全功能 3D 光学主控台与人因交互契约

> 归口索引：[docs/ue/README.md](README.md) ｜ 源码：`ui/`、`ui/vendor/lixing-components/`

## 本应用 L2 共享部件与数据归一化唯一真相源表

| 共享模块（全局出口） | 源码路径 | 职责与数据归一化唯一真相源 | 消费入口 |
| --- | --- | --- | --- |
| `CoreSpecCorePicker` | `ui/modules/core-picker.js` | CPU 拓扑归一化（`normalizeCluster` / `normalizeCores`）、64 位 `BigInt` 掩码解析与规范化（`parseMaskBigInt` / `formatHexMask`）、统一核心拓扑矩阵部件（`mountCoreGrid`：异构 P/E 分组全选、SMT 紧凑 `T0/T1` 配对、动态预设栏、只读与最小保留核数守卫） | `ui/modules/rule-editor.js`（永久规则 CPU 亲和力矩阵）、`ui/app.js`（进程抽屉 CPU Sets 软亲和 + CPU 硬亲和矩阵与 `getNormalizedTopology`） |
| `CoreSpecRuleEditor` | `ui/modules/rule-editor.js` | 受保护进程判定、通配符/路径/进程名匹配预览（`matchProcess` / `previewMatches`）、C21 富建议进程目标选择器（`mountTargetPicker`）、规则亲和力模式容器（`mountAffinityMatrix`，委托 `CoreSpecCorePicker`）、规则/看门狗优先级控件（`mountRulePriorityControls`） | `ui/app.js`（智能治理永久规则/限流/看门狗编辑器、显卡与抽屉受保护判定） |
| `CoreSpecGpu` | `ui/modules/gpu.js` | 物理显卡列表去重展示、60s 环形历史采样、全景显卡象限与 900px 显卡专页（C12 选择器 + C38 Sparkline + 双显存条 + 活跃 GPU 进程 C34 粘性表） | `ui/app.js`（硬件性能全景象限与显卡子页签） |
| `DataTableController` | `ui/table-engine.js` | 全站 7+1 张 C34 粘性表统一列宽模型（`.col-filler`、零溢出隐藏横滚、排序、列宽拖拽、列重排与偏好持久化） | `ui/app.js`（进程表、硬件核心/磁盘、网络连接、启动项、服务、审计日志、波动记录） |

## 1. 设计系统、纯 Hex 高对比主题覆写与公共控件接入契约
- 严格消费锁定版本 `LixingComponents` `0.3.2`（提交 `4441098`，`ui/vendor/lixing-components/` 7 文件含自动生成的 `CATALOG.md` 速查清单 + `ui/vendor/lixing-design/` 3 文件同 Revision 导出），构建前强制校验全部导出资产、`revision` 与 `definitionSHA256`；严禁修改 `ui/vendor/` 下任意字节，严禁新增 `ChipMatrix`、`Gauge`、`DirtySaveBar` 等伪公共组件。
  - **C34 粘性表头与紧凑数字表**：上游已修复 `.lx-table th:has(> .lx-col-resizer)` 对粘性表头的覆盖，统一消费 `.lx-table-scroll` + `.lx-table--sticky`（`thead` sticky `z-index: 10`，`th` relative `z-index: auto`，8px 双侧 resizer 热区不裁切且内置拖拽后防误排守卫）+ `.lx-table--compact` + `.lx-table__num` + `.lx-table__empty`；
  - **C20 分段选择（`Segments`）**：统一使用 `nullable: true`（未知态零选中、首可用项持 roving `tabindex="0"`、绝不自动提交默认值）与 `activation: "manual"`（方向键仅移焦，必须 `Enter`/`Space`/点击才触发 `onChange`，彻底防误写高危优先级，兼容 `multiple` 手动激活与多选勾号对齐），紧凑/换行通过 CSS 修饰类 `.lx-segments--compact` / `.lx-segments--wrap`（`--lx-segment-columns`）施加；
  - **C21 富建议输入框（`Combobox`）**：使用 `openOnFocus` + 空格多词 AND 过滤 + 规范路径/稳定业务 `value` 唯一标识 + 纯 `textContent` 安全渲染（`.lx-option--rich`/`__main`/`__desc`/`__meta`/`__group`，零 HTML 拼接防 XSS）；
  - **C38 纯函数 SVG Sparkline**：调用 `LixingComponents.sparklinePath(points, { width, height, min, max, from, to, maxGapMs })` 配合 `.lx-sparkline`（实线主线 + `.lx-sparkline__secondary` 虚线副线），无状态无定时器，优雅处理空/单点/恒定/`from==to`/`null` 采样缺口断段。
- **前端模块化极简纪律与 0-GPU 精密仪器视觉**：
  - 仅保留 3 个职责清晰的薄模块：`ui/modules/core-picker.js`（L2 共享拓扑归一化、64 位 `BigInt` 掩码工具与统一 `CorePicker` 核心矩阵，抽屉硬/软亲和与永久规则编辑器双向复用）、`ui/modules/gpu.js`（全景显卡象限 + 显卡专页局部 DOM 与 60s 环形历史）与 `ui/modules/rule-editor.js`（C21 进程目标联动 + 规则亲和力模式容器 + 规则/看门狗编辑辅助），零重写 `ui/table-engine.js`，严禁造 `*-store.js`/`*-controller.js` 套娃；
  - 三层扁平仪器层次（`L0 工作台底面 → L1 仪器表面 → L2 操纵与测量细节`），严守 `0 backdrop-filter`、零新增常驻 `rAF`（仅数据到达更新 SVG `path.d`），保留既有 CPU VU-meter、全面迁入 C25 `Tabs` 弹性滑标与 C29 抽屉弹簧，补 650ms 跨入口定位高亮与 150ms 治理状态反馈，完整受 `@media (prefers-reduced-motion: reduce)` 与 `[data-lx-reduced-motion]` 守卫；
  - 彻底删除旧 `.gov-buttons .tool-btn[aria-pressed="true"]` 撞色覆盖并修正 4 处未定义 CSS 令牌（统一落至公共 `--text-muted` / `--data-track`）。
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
- **左侧导航 Rail（7 视图）**：`进程总览`、`硬件性能`、`网络活动`、`启动与服务`、`智能治理`、`设置与记录`、`关于与说明`。
- **统一表格引擎 `ui/table-engine.js`（`DataTableController`）与 `.col-filler` + 横向滚动条无溢出自动隐藏**：
  - 全站 7+1 张表统一改用绝对像素 `<col>` + 最右不可交互弹性留白尾列 `.col-filler`，列宽上下限 `[44, 800]`，`WidthsCustomized` 独立标记；
  - `applyColWidths` 以 `Math.floor(rect.width - borderX - vScrollW)` 消除亚像素误差判定 `hasXOverflow = containerW > 0 && dataTotalW > containerW`：无溢出态置 `data-x-overflow="false"`、`--table-total-w: 100%`、`.col-filler { width: auto }`、`scrollLeft = 0`（默认 `overflow-x: hidden`，`960/1280/1440` 全部未溢出表横滚条严格为 `0px`）；真溢出态置 `data-x-overflow="true"` 才放开 `overflow-x: auto`；切换视图后同步重算当前表列宽；
  - **单滚动容器纪律**：主网络页 `#view-network`、抽屉网络连接表、显卡活跃进程表、硬件全景磁盘表均遵守外层 `overflow: hidden; min-height: 0` + 唯一 `.lx-table-scroll` 纵向滚动区，彻底消灭双滚动条带走表头；
  - **全宽启动与服务双页签重构**：`#view-startup` 改用全宽 C25 Tabs 切换「开机启动项」|「系统服务」+ 单条搜索筛选栏（移除重复刷新按钮）+ C34 粘性紧凑双行表（最小行高 `52–56px`）+ 详情抽屉，操作列保持「主按钮 + `24px` `⋯` 更多操作菜单（`Portal.openMenu`）」零裁切；启动项展示文件描述/发布者/来源/四态签名验证/文件断链三态/禁用时间，服务展示友好名/服务名/运行状态/启动类型（含自动延迟启动）/运行账户/本地化功能说明，详情明确区分 `宿主 EXE` 与 `服务 DLL` 验签目标（`ServiceDll` 不可读绝不借用 `svchost.exe` 签名）；`O-03` 工具栏核筛选徽标窄屏限宽省略不撑爆工具栏；
  - `TablePrefsVersion = 2` 无损迁移：加载 v1 旧配置若列宽完全匹配 v1.1 默认值则自动升级为 v1.2 精算默认宽并置 `WidthsCustomized = false`，真实改动过则保留旧宽并置 `WidthsCustomized = true`；
  - 主进程表锁定 **28 列（默认可见 8 列：`name(220) + pid(68) + cpu(112) + mem(88) + commit(94) + disk(96) + netTotal(104) + netConns(148) = 930px` + 可选 20 列，含零额外句柄开销的 `ruleBadge` 命中规则列）**，全部可排序；标准权限态下网速列改用短占位 `—` 并在表头附近提供单条集中提权提示（告别整列重复「需管理员」文字）；进程行右键经零裁切 `CoreSpecPortal` 唤出「仅本次生效 / 设为永久规则」双分组专业菜单（含 GPU 优先级调度入口）；
  - **硬件性能全景与 900px 单屏显卡专页**：`AllowedViews` 保持 7 项不增 `"gpu"`，硬件子页签采用 C25 Tabs（`all | cpu | memory | gpu | disk`）并持久化至 `WorkspaceState.HardwareSubTab`；宽屏 `all` 模式四象限由父网格共享剩余高度（极低视口自然转为整页滚动防嵌套双滚）：显卡象限展示去重物理卡 C12 选择 + 主读数 + 60s C38 Sparkline + 专用/共享双显存条 + 前 4 引擎百分比摘要；彻底退役裸 div `#hwDiskQuickList`，替换为 6 列紧凑粘性表（`磁盘 | 活动 | 读取 | 写入 | 温度 | 响应`，温度列 `>= 76px` 完整容纳 `需提权`、读/写 `>= 96px`，窄容器按 `6 → 5（藏延迟/队列）→ 4（再藏 IOPS，保留盘符/读写/温度/活跃度）` 降级且兼容手动列宽持久化）；显卡专页采用四层高密度同屏驾驶舱（物理卡 C12 选择 → 主 60s 波形与右侧各引擎常驻迷你 Sparkline → 专用/共享双显存条与静态传感器网格 → 活跃 GPU 进程 C34 粘性表，设计目标 900px 视口直见约 8 行进程，每行直显 `primaryEngine / utilPct / dedicatedMb / sharedMb` 并提供「调度」直跳抽屉高亮 GPU 优先级区）；`hwCores` `tempC` 列在 `cpu.tempSource === "unavailable"` 时不写盘临时隐藏（`skipPersist: true`）；`networkConn` 消费后端筛选排序前 200 条并展示完整 `TotalConnectionCount` / `FilteredConnectionCount` 底栏，默认折叠零流量虚拟网卡；
  - **智能治理视图（`#view-governance`）**：顶部设唯一 `position: sticky; top: 0` 操作栏——仅总开关 `MasterEnabled` 即时生效，ProBalance / SmartTrim / 性能模式三张平级卡片的启用开关、`ExcludeForeground`（「排除前台进程」，关闭时就地轻警示不弹模态）及全部参数统一进入草稿，由顶部栏「已修改 N 项 [放弃修改] [应用更改]」统一提交（移除性能模式卡底保存按钮；总开关与草稿分别仅发局部载荷，后端串行锁合并互不覆写）；4 段 C25 子页签（`引擎总控 | 永久进程规则 | 限流与看门狗 | 动作审计日志`）；规则编辑器内置 **C21 智能进程目标选择器**（规范路径折叠实例数、同名异径以规范路径作 `value` 分列、`openOnFocus` + 空格多词 AND 过滤 + 右侧 `[浏览…]` 调 `dialog.pickExecutable` + C20 匹配方式联动 + 与后端 `ProcessGovernanceEngine.Match` 同语义的实时命中与受保护计数预览，绝不存临时 PID）与 **可视化 CPU 拓扑亲和力矩阵**（模式 C20 + 5 快捷预设对称核自动藏 P/E + 按 `(Group, CoreIndex)` 物理核全选 + C20 多选 `.lx-segments--compact.lx-segments--wrap` 线程矩阵 + 折叠 `BigInt` 64 位规范化 `0x` Hex 查看/复制/粘贴）；Watchdog 降低 I/O 规则提供 `1 低（默认）/ 0 极低` C20 档位与固定「低负载连续稳定 5 秒自动恢复」说明（无恢复开关），并在规则列表、进程抽屉与动作日志三处一致展示降权态与 `[立即恢复]`。
- **正交三状态机**：
  1. `StreamState`（`LIVE / FROZEN / REPLAY`）：解耦 `state.backendPaused` 与 `state.streamState`；`telemetry.paused` 在任意流态均同步 `backendPaused`；`exitReplay({ resumeLive })` 点击「返回实时」回 `LIVE`，`Esc`/拖回 `0s` 按 `backendPaused` 还原 `FROZEN` 或 `LIVE`；`Space` 放行命令面板打开态与标准交互控件聚焦态；`[`/`]` 解除 `timelineMetric === 'cpu'` 限制；`Ctrl+F`/`/` 优先聚焦本页搜索框；`Ctrl+K` 完整上下键与 `Home/End/Enter` 导航；
  2. `OrderState`（`AUTO / HOVER_LOCKED`）：悬停锁序监听区域覆盖整个 `.table-scroll`，上报 `pinnedKeys` 至后端稳态器，行内数值经 Keyed DOM Patch 续刷、零删行防竞态；离开或主动操作后平滑解锁；
  3. `ActionState`（分级防误杀）：L0 直接处置或挂起试探；L1（仅 `explorer.exe`）主推安全重启，强杀需长按 1.2s；L2 系统服务主推挂起试探，强杀需长按 1.2s；L3（`System`/`csrss`/`dwm` 与 `IsProcessCritical`）永久锁死禁用结束/挂起按钮，GPU 优先级额外锁定 `audiodg.exe`；主动结束进程立即跳过 Grace 留存。
- **右侧 6-Tab 进程深度检查器抽屉（拆分独立「网络」与「服务」C25 Tab）**：
  - `概览与处置`：新增第 4 KPI「网络」（点击直跳「网络」Tab）；CPU / I/O / 内存 / GPU 四组优先级全部统一接入 C20 `Segments`（`.lx-segments--compact` + `nullable: true` + `activation: "manual"`），未知态 `null` 零选中，受保护进程收起整排显静态 `🔒 受保护，只读`；GPU 优先级支持 `0..5`（`4` 轻量高权提醒，`5` 弹 C29 二次确认默认焦点「取消」，生效后挂 `[恢复至原档位]` 记录实际 `previousPriority` 并在恢复前检测外部改权，失败/降级按真实回读复位），保留动态提升开关、一键修剪工作集、命中规则/Watchdog I/O 活跃徽标与保存永久规则；
  - `核亲和性`（并列 CPU Sets 软亲和性与 CPU 硬亲和性，**与永久规则编辑器双向共用同一 L2 共享部件 `CoreSpecCorePicker.mountCoreGrid`**，统一提供异构 P/E 分组全选、SMT 紧凑 `T0/T1` 配对、动态预设、实时核数与 64 位掩码、`minSelected` 最小保留核数守卫与保存永久规则）、独立 `网络`（4 KPI + 60s 共用动态纵轴实/虚双线 C38 Sparkline + 1s 刷新 C34 粘性连接表；标准权限自动收起曲线区，未知速率显 `—`）、独立 `服务`、`文件/路径`、`诊断与权限`，顶部对齐 `48px` 并响应 `REPLAY` 历史提示护栏；总览区同步展示实时系统响应度 % 与 ProBalance 状态微标。前端严禁对 64 位 `createTime` 或 `AffinityMask` 调用 `Number()`（掩码统一 `BigInt` 处理）。
- **全局快捷键与 `Ctrl+K` 命令面板**：支持 `Space`、`/`、`Ctrl+F`、`Ctrl+K`、`1–4`、`[`/`]`、`Esc`；命令面板提供「切换为管理员权限运行」与「前往开机自动启动设置」。

## 4. L2 权限胶囊、四类就地恢复与设置控件契约
- **顶栏状态/权限胶囊与独立断点**：`.topbar-mid` 紧邻可点实时状态胶囊（`#streamStatusPill` 弹出快捷频率/实时耗时/暂停控制）放置 30px 等高、`min-width: 98px` 权限胶囊（标准态带框次按钮「切换管理员」，授权中切换「正在授权…」并防重入；管理员态不透明胶囊「管理员」，点击展开权限摘要与自启快捷入口）。配合 3 条独立顶栏断点（`.brand-sub` `<= 1320px` 隐藏、`.topbar-low-priority` `<= 1260px` 收进「视图 ▾」、`.self-guard-pill` `<= 1120px` 隐藏并在「视图 ▾」顶部展示只读自身占用，并在 `<= 960px` 切换紧凑 `.suspended-pill`），保障最坏并发态下 `960px–1440px` 零换行零裁切。
- **四类就地权限恢复（含严格 `!isElevated` 护栏）**：仅在 `!state.isElevated` 且操作返回权限受限（`ACCESS_DENIED`、`ELEVATION_REQUIRED`、`win32Error == 5`、`downgraded == true` 或 `commandLineDenyReason == "access_denied"`）时展示持久 C08 恢复条引导就地提权；**管理员态下遇系统拒绝绝不弹提权引导**，诚实告知受系统内核级保护。覆盖：① 进程检查器动作/优先级/命令行；② 系统服务启停；③ 所有用户启动项（带盾牌预告）；④ 进程表底栏/网速列头/网络页单进程网速入口。
- **设置页自启与手动默认提权控件**：
  - **「开机自动启动」**采用 `LixingSegments`（C20）三态互斥分段控件（`关闭` ｜ `标准权限` ｜ `管理员权限`，初始默认`关闭`）；标准账户禁用「管理员权限」并说明原因；开启管理员自启后若当前仍为标准态则原位展示过渡提醒条（「立即切换为管理员」）；便携路径失配展示 C08 警告条与「更新为当前位置」按钮；可写/临时目录附分级温和提醒；
  - **「手动打开时默认以管理员权限运行」**采用 `LixingSwitch`（C19）开关（初始默认`已关闭`，标准账户禁用）；
  - 全站面向终端用户的界面提示与错误文案彻底清除内部技术黑话（保留诊断细节于技术字段、日志及关于页可折叠运行诊断中）。
- **一次性 `handoffContext` 全现场还原**：`ui.ready` 同时兼容返回 `autoStart` / `autoStartStatus`（脱敏 DTO，不含命令行）、`elevationCapability`、`autoElevateDeclined` 与一次性 `handoffContext`，无损恢复活动视图、排序、搜索/筛选/核心定位、选中检查器抽屉 Tab、`wasReplayReset` 轻提示及 2 秒柔和定位高亮 `highlightTarget`，**严禁自动重放写操作**。

## 4.5 「关于与说明」视图：签名检查更新与支持开发契约

- **「版本与检查更新」卡片（`#view-about` 直接子级 `.card`）**：
  - 展示当前版本（`v2.0.0`）、内置 Lixing 发布证书 SHA-256 指纹锚点（`18433d307b60c6962508c20e35e36206851bf69e2683a24fa43b2ec689ae69ca`）及公开仓库地址（`Cormor/CoreSpec`）；
  - 交互状态机：提供「检查更新」（`update.check`）、「下载更新」（`update.download`，实时推送 `update.progress` 进度条）、「安装并重启」（`update.apply`）与「查看 Release 页」（`update.openReleaseUrl`，后端白名单仅放行 `https://github.com/Cormor/CoreSpec/releases/...` 且拒 `UserInfo`/控制字符），并附 C03 折叠区展示已签名验证的跨版本更新日志（纯 `textContent` 渲染，零 HTML 拼接）；
  - 安全与零常驻开销契约：`ReleaseUpdateService` 惰性按需调用、单次请求 `using` 立即释放 `HttpClient`/`SocketsHttpHandler`（托盘常驻零 `HttpClient`、零后台轮询、日志禁记代理 URL）；手工校验重定向（最多 4 跳，首跳仅限 GitHub Release API，重定向仅允许 `objects.githubusercontent.com` / `release-assets.githubusercontent.com`，拒非 HTTPS / 非 443 / `UserInfo` / `Fragment`）；基于内嵌 `release-certificate.cer`（`X509Chain CustomRootTrust` + UTC 有效期 + RSA-3072 PKCS#1 SHA-256）验签 `schema == 2` 清单与唯一 `kind == "portable"` 资产绑定；防降级与同版本防篡改信任锚落 `%USERPROFILE%\.lixing\corespec\update-trust\win32-x64-stable\<version>.sha256`（全链拒 `ReparsePoint`，同版本文件先读比对一致放行、不一致拒绝，绝不盲目覆盖）；
  - 安全无窗自更新：`update.apply` 前对内存原始清单/签名与磁盘暂存包执行二次验签与单句柄长度/SHA-256 核验，并对目标 EXE 目录执行临时文件写权限探针（无写权限时 Fail-Closed 引导先切管理员或手动替换）；在 `Program.cs` 最早阶段拦截 `--apply-update`（校验暂存路径严格位于 `%LOCALAPPDATA%\Lixing\CoreSpec\updates\`、双路径全父链无 `ReparsePoint`、目标 PE `CoreSpec` 身份、`(parentPid, parentCt)` `GetProcessTimes` 等待、复制到目标同目录刷盘复核 SHA-256、同卷 `.bak` 原子切换与回滚、无窗脱离拉起目标并携带 `--cleanup-update-stage` 清理暂存包），父进程确认更新器启动后执行 `ExitCleanly(isHandoff: false)` 完整释放治理、WebView2 与单实例 Mutex。
- **「支持开发」卡片（`#view-about` 直接子级 `.card`）**：
  - 沿用公司授权 4 层图资（`ui/assets/support/{alipay,wechat}-{code,marks}.png`，内嵌单文件 `CoreSpec.exe`），展示「支付宝（`¥5.98`）」与「微信（`建议 ¥6`）」双码卡及完全自愿说明；
  - 码面 `.support-code` 声明 `forced-color-adjust: none;` 与 `24px` 等效静区；暗色主题（冷青/黑金 `html[data-theme="dark"]`）仅对 `.support-code-pattern` 施加 `filter: invert(1)` 且底色 `#000`，**严禁**对 `.support-code-marks` 施加任何 `filter`；
  - 暗色主题提供「标准扫码」切换按钮（`aria-pressed`）切回白底黑码；铂白浅色主题（`html[data-theme="light"]`）自动隐藏「标准扫码」按钮。

## 5. 交互与控制「状态—关联影响矩阵」

| 受影响控件/入口 | 全状态与数据可得性 | 对关联模块/后台/相邻控件的影响 | 跨层传输与视觉动态边界 | 最小真实装配验收路径 |
| --- | --- | --- | --- | --- |
| 全局 `Space` / 回放退出 / `Ctrl+K` / 挂起胶囊 | `LIVE` / `FROZEN` / `REPLAY` / 弹窗打开态 / 挂起空账本与提权后跨进程账本 | `telemetry.paused` 解耦同步 `backendPaused`；开挂起弹窗拉齐 `process.suspendedLedger`；`Space` 不劫持交互控件 | `process.suspendedLedger` 64 位 `createTime` 十进制无损字符串传输 | L2 启动后实测暂停、回放退出、命令面板导航与挂起弹窗 |
| 晶格画布 / `0.1s` 采样 / `MeterCell` | `0.1s..5.0s`、减弱动效、GPU 加速开关、最小化暂停 | 切频/恢复/进出 Tier-1 清空 300ms 4 槽滑窗；`<250ms` 降 NIC 节流为 250ms；L1 限 4Hz 重绘 | 唯一 rAF + 合成层 `transform` + 4Hz 数字稳读，0 `backdrop-filter` | 切 0.1s 观察无锯齿、无平顶阶梯与拖拽不卡死 |
| 全站 C34 粘性表（主网/抽屉/显卡/全景磁盘） | 零溢出态 / 真溢出态 / 纵横滚 / 拖宽排序 / 窄屏 `960×640` / 空态 | 单滚动容器防双滚；全景磁盘按 `6→5→4` 列降级且兼容手动宽持久化；拖拽 resizer 250ms 内不误排 | `thead` sticky `z-index: 10` + `th` relative `z-index: auto` + 8px 热区；`pinDelta <= 2px` | L1 无头 Chromium 1.5× 缩放 + L5 4 张粘性表实滚验针 |
| 硬件全景与显卡专页（`hardwareSubTab="gpu"`） | 首采未就绪（`null`）/ 单物理卡 / 多物理卡 / PCI 绑定 NVML / 无传感器 | 进页启 `GpuTelemetrySampler` 异步 1Hz 单循环；离页立即清 `_latest` 并在 `finally` 释放句柄；点「调度」跳抽屉高亮 | `telemetry.gpu` 冻结 JSON；C38 纯 SVG `sparklinePath` 遇 `null` 断段不补零；900px 视口约 8 行进程 | L2 快速重入单测 + L5 900px 实图 + L6 3 阶段热退场句柄归零 |
| 抽屉独立「网络」Tab 与概览网速列 | 管理员 ETW 就绪 / 标准权限（收起曲线、短占位 `—`）/ 焦点切换 / 进程退出或 PID 复用 | 传 `networkFocus: { pid, createTime }` 切 `EtwNetworkTraceCollector._connectionScope` 并提速 1s；切焦点/退出清连接桶与 60s 历史；无焦点非网页保持 `Connections=[]` | `telemetry.network` 冻结 JSON；64 位 `createTime` 禁 `Number()`；双线实/虚线无障碍双编码 | L2 双进程/切换/PID 复用/无焦点空表单测 + L5 离屏实图 |
| 四组 C20 优先级与 GPU 优先级调度 | `null` 未知态 / 正常档 `0..3` / 高权 `4` / 实时 `5` / 受保护（`dwm`/`audiodg`/L3/自身）/ 降级或拒绝 | `manual` 激活防方向键误写；`5` 弹 C29 确认默认焦点「取消」；生效挂 `[恢复至原档位]` 记录真实 `previousPriority` 并在恢复前检外部改权；受保护收起整排显静态只读 | `process.setGpuPriority` + `process.inspect`；5 主题正常与减动效正文 `>= 4.5:1`、选中 `>= 7:1` | L1 C20 手动激活单测 + L4 管理员 Job 替身四态闭环 + L5 5 主题对比度实测 |
| 启动项与服务全宽 C25 双页签 | 启动项启用/禁用/文件断链三态 / 服务启动类型（含延迟启动）/ `ServiceDll` 可读与不可读 | 进入该页或刷新时后台一次异步加载、按规范路径缓存；`ServiceDll` 不可读绝不借用 `svchost.exe` 签名；操作列 `⋯` 菜单防裁切 | `startup.list` / `service.list` 扩展字段向后兼容；原位展示 `宿主 EXE` vs `服务 DLL` 验签目标 | L2 `WinVerifyTrust`/`ServiceDll` 负例单测 + L5 `960–1440px` 零裁切验收 |
| 治理顶部粘性栏 / `ExcludeForeground` / Watchdog I/O | `MasterEnabled` 即时态 / 三卡草稿未改与已改 N 项 / 关闭前台排除警示 / Watchdog I/O 降权与 5s 回落 | 总开关与三卡草稿分别仅发局部载荷经 `governance.saveConfig` 串行合并（拒空 `{}`）；`ExcludeForeground` 贯穿 4 处门控不破 L3；Watchdog 触发/恢复在规则表、抽屉与日志三处同步且支持 `[立即恢复]` 边沿抑制 | `governance.saveConfig` 局部合并 + `governance.restoreProBalanceNow` 单目标必带 `(pid, createTime)` | L2 Watchdog 10 场景与 `saveConfig` 单测 + L5 粘性栏交互实测 |
| CPU 拓扑亲和力矩阵与 C21 目标选择器 + `[浏览…]` | 对称核（藏 P/E）/ 异构核 / 多处理器组 / `BigInt` 64 位 Hex / 同名异径 / 受保护命中 / 浏览选文件·取消·重入·关窗 | CPU Sets 存原生 `CpuSetIds`；硬掩码附 `AffinityGroup` 并核对目标组，`ReloadConfig` 硬切软恢复合法 `SystemAffinityMask`；C21 与后端 `Match` 同语义区分命中数与受保护数；`dialog.pickExecutable` 经 `BeginInvoke` 脱离回调弹模态框 | 64 位掩码规范化 `0x` Hex（兼读十进制）+ `BigInt` 无损；C21 全走 `textContent` 防 XSS；单在途防重入 | L2 多组拓扑与 `ReloadConfig` 单测 + L5 隔离桌面弹窗 4 路径实测 |
| 关于页：签名检查更新与支持开发双码卡 | 检查中/已是最新/有更新/验签或信任失败/下载中/就绪待应用/无写权限拒绝；冷青暗色/黑金暗色/标准扫码态/铂白浅色 | 惰性 `HttpClient` 单次释放零常驻；`update.apply` 写探针与二次验签后经 `ExitCleanly(false)` 移交 `--apply-update` 同卷原子替换；支持码切主题仅反色 `.support-code-pattern` 不动 `.support-code-marks` | `update.check`/`download`/`apply`/`openReleaseUrl` + `update.progress`；`.support-code` 声明 `forced-color-adjust: none` 与 24px 静区；铂白自动隐藏「标准扫码」 | L2 证书/清单/重放/重定向/自更新单测 + L5 离屏三主题 4 图加载与反色/标准扫码实拍 |
