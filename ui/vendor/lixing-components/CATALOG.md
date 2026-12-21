# LixingComponents Web 速查清单 (v0.3.8 · design 3.0.0)

> 自动生成自 `definitions.json`（提交 `e9fa4fc`，定义 SHA-256 `54a4d1840caa`）；禁止消费仓手改，消费端写界面前必查此表。

## C01–C40 公共控件速查

| ID / 控件 | 类名 / JS API | 适用场景 | ID / 控件 | 类名 / JS API | 适用场景 |
| --- | --- | --- | --- | --- | --- |
| **C01** 窗口栏 | `.lx-window-bar` / `WindowBar` | 自绘标题栏与窗口命令 | **C21** 建议输入框 | `.lx-combobox` / `Combobox` | 可编辑过滤与富选项建议 |
| **C02** 按钮 | `.lx-button` `--primary|--quiet|--danger|--selected` | 主/次/危险/切换动作 | **C22** 日期/色板 | `.lx-color` `.lx-field` | 日期时间与颜色选择 |
| **C03** 折叠披露 | `.lx-disclosure` / `Disclosure` | 单段详情展开与收起 | **C23** 步进数值 | `.lx-number-step` / `NumberStepper` | 有界数值加减与草稿保留 |
| **C04** 侧栏折叠 | `.lx-collapse-rail` / `CollapseRail` | 左右整栏折叠轨 | **C24** 文件拖放 | `.lx-drop-zone` / `DropZone` | 拖放与原生文件选择区 |
| **C05** 文本输入 | `.lx-input` `.lx-field` | 单行/多行文本与校验 | **C25** 页签 | `.lx-tablist` `.lx-tab` / `Tabs` | 3px 底标内容视图切换 |
| **C06** 原生选择 | `.lx-select-wrap` | 轻量原生 `<select>` | **C26** 面包屑/分页 | `.lx-breadcrumb` `.lx-pagination` | 层级路径与分页导航 |
| **C07** 滑杆 | `.lx-range` `.lx-range-preset` | 连续值与预设步进调节 | **C27** 折叠组/树 | `.lx-accordion` `.lx-tree-list` / `Accordion` `Tree` | 手风琴与层级树浏览 |
| **C08** 状态条 | `.lx-status` `[data-tone]` | 页内信息/成功/警告/危险条 | **C28** 集合卡片 | `.lx-collection` | 自适应流式卡片列表 |
| **C09** 导航项 | `.lx-nav` `.lx-nav-item` | 侧栏/顶栏主导航切换 | **C29** 对话框/抽屉 | `.lx-dialog` `--drawer` / `Dialog` `Drawer` | 原生 `<dialog>` 模态与侧抽屉 |
| **C10** 表面/弹层 | `.lx-surface` `.lx-popover` / `Popover` | 卡片容器与锚点浮层 | **C30** 工具提示 | `.lx-tooltip` / `Tooltip` | 450ms 单例说明气泡 |
| **C11** 图标按钮 | `.lx-icon-button` `.lx-icon` | 带命名无障碍图标动作 | **C31** 空态/轻提示 | `.lx-empty` `.lx-toast` / `ToastManager` | 空状态与非阻塞通知 |
| **C12** 非编辑选择器 | `.lx-listbox` / `Select` | 自定义下拉单选菜单 | **C32** 进度/骨架 | `.lx-progress` `.lx-skeleton` | 确定/不定进度与占位 |
| **C13** 事实键值 | `.lx-facts` | 紧凑术语/数值/单位展示 | **C33** 步骤条 | `.lx-steps` `.lx-step-number` | 多步向导与当前步指示 |
| **C14** 任务入口 | `.lx-entry` | 图标+标题+描述导航卡 | **C34** 数据表格 | `.lx-table` `.lx-table-scroll` | 行对比、排序、列宽与热力 |
| **C15** 页头 | `.lx-page-heading` | 页面标题、说明与操作区 | **C35** 标签/头像 | `.lx-chip` `.lx-avatar` | 紧凑属性芯片与可删标记 |
| **C16** 局部提交 | `.lx-submit` | 表单草稿提交/还原栏 | **C36** 分隔/分栏器 | `.lx-divider` `.lx-scroll` / `Splitter` | 分隔线、限高滚动与拖拽分栏 |
| **C17** 菜单/分裂钮 | `.lx-menu-panel` / `Menu` `SplitButton` | 命令菜单与主+下拉动作 | **C37** HUD 读数 | `.lx-hud` `.lx-hud__value` | 实时高频遥测数字读数 |
| **C18** 复选/单选 | `.lx-choice` `.lx-choice-group` | 原生勾选/三态/单选组 | **C38** 仪表/微图 | `.lx-meter` `.lx-meter-cell` `.lx-sparkline` | 占比条、待测态与折线图 |
| **C19** 开关 | `.lx-switch` `--row` / `Switch` | 即时生效布尔开关 | **C39** 重排列表 | `.lx-reorder` / `ReorderList` | 键盘与拖拽顺序调整 |
| **C20** 分段切换 | `.lx-segments` / `Segments` | 离散单选/多选/可空切换 | **C40** 命令面板 | `.lx-special-surface` / `CommandPalette` | 模糊过滤快捷命令弹窗 |

## 高频修饰类与运行时选项
- **表格（C34）**：`.lx-table--sticky`（吸顶表头）、`.lx-table--compact`（紧凑行）、`td[data-heat]`（热力着色）、`.lx-col-resizer` / `.lx-col-drop-indicator`（列宽拖拽与重排指示）；`.lx-table-scroll` 默认 `overscroll-behavior-y: auto; overscroll-behavior-x: contain;` 支持纵向嵌套接力。
- **单次滚动无缝嵌套（L1 `NestedScroll`）**：`components.js` 开箱自动挂载 `LixingComponents.NestedScroll`，同源支持单次滚轮跨界接力与鼠标中键自动滚动（单击切换 + 按住拖滚，带设计令牌中心锚点与 `data-lx-autoscroll="up|down|idle"` 主题方向 SVG 游标且退出全清理），具备物理实测位移扣减、高 DPI 亚像素免疫、平滑容器瞬时接力、触控板零延迟直通与移出非嵌套区反向急停；默认隔离 `dialog` / `[role="dialog"]` / `.lx-listbox` / `.lx-floating` / `.lx-popover` / `.lx-menu-panel` / `[data-lx-scroll-boundary]` 与 `overscroll-behavior-y: contain|none`；支持 `mount(opts)` / `configure({ boundarySelector, isReducedMotion, enabled })` / `cancel()` / `flushFor(el)` / `unmount()` / `destroy()` / `isAutoscrolling()`，局部豁免可标 `data-lx-nested-scroll="off"` 或 `data-lx-no-autoscroll`。
- **主题化矢量 SVG 游标（L1 `Cursors`）**：`components.js` 开箱自动挂载 `LixingComponents.Cursors`（保留原生 `default` 指针不变），基于实时 CSS 令牌动态生成 19 种高清晰度 SVG `data:image/svg+xml` 游标（`pointer`/`text`/`grab`/`grabbing`/`move`/`col-resize`/`row-resize`/`ew-resize`/`ns-resize`/`n-resize`/`s-resize`/`nwse-resize`/`nesw-resize`/`not-allowed`/`crosshair`/`wait`/`help`/`zoom-in`/`zoom-out`），自动随主题切换重算，`forced-colors: active` 自动回退原生；支持 `mount({ enabled, size })` / `refresh()` / `setEnabled(bool)` / `setSize(px)`（20–64 CSS px）/ `getState()` / `destroy()`，局部豁免可标 `data-lx-custom-cursors="off"`。
- **分段切换（C20）**：`.lx-segments--compact` / `.lx-segments--wrap`；`new LixingComponents.Segments(el, { nullable: true, activation: 'manual', multiple, value, onChange })`。
- **富建议框（C21）**：`new LixingComponents.Combobox(input, { openOnFocus: true, options: [{ value, label, description, meta, group, keywords }], clear, onInput, onChange })`（多词 AND 过滤，自动启用 `.lx-option--rich`）。
- **遥测与微图（C07/C38）**：`.lx-meter-cell`（单元格内联仪表）、`.lx-range-preset`（滑杆预设胶囊）、`LixingComponents.sparklinePath(points, { width, height, min, max, from, to, maxGapMs })`（断点自动分段）。
- **抽屉与开关（C19/C29）**：`.lx-switch--row` 整行点击区；`Drawer(dialog, { side: 'right' | 'bottom' })` 配合 `.lx-dialog--drawer` 与 `data-dialog-close`。
- **工具函数**：`LixingComponents.closePopups(doc?)`、`setReducedMotion(bool)`、`SupportButton` / `SupportDevelopment`。

## 消费硬约束与豁免约定
- **禁止重复造轮子**：凡上表已覆盖的基础控件与状态，一律直接使用 `.lx-*` 类名与 `LixingComponents.*` 控制器，禁止业务 CSS/JS 另起炉灶重造。
- **禁止硬编码色值/字体/圆角**：颜色、字号、间距、阴影均取自 `tokens.css` 的 `--lx-*` 变量，禁止硬编码 `#hex` / `rgb()` 破坏深浅色与对比度契约。
- **禁止违背组件语义**：`C20 Segments` 严禁画跨项底边条（留给 `C25 Tabs`）；`vendor/lixing-components/*` 严禁手改，升级须通过 `export_web.py` 原子导出并校验 `release.json`。
- **显式豁免语法**：仅在自定义可视化/矩阵画布等 L1 未覆盖的专属样式确需覆盖或直写时，紧邻该 CSS 规则声明 `/* lx-exempt: 原因 */`，以便门禁与审查核对。
