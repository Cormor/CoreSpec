# CoreSpec 项目维护规范

- **文档先行**：凡涉及新增功能、交互变更、数据结构或接口契约调整，先更新 `docs/ue/` 对应模块文档再改代码；交付前同步核对根 `README.md` 与 `docs/ue/README.md` 索引一致性（零死链、零孤儿文档）。
- **交互按真实路径走查**：披露或列表展开检查实际可见文字、命中与最近一次操作的定位，浮层在滚动条可见的环境检查退场中间帧、焦点和收尾。读数从采集时间戳追到托盘重开、回看和绘图区间，缺测不能补零、补线或画成散点。只读保护逐项验证可读、未知与禁写，不能只查按钮禁用。分片未操作、未命中或缺来源的项目不能计入通过；具体执行见 [UE](docs/ue/README.md) 与离屏验收脚本。
- **公共组件锁定**：`ui/vendor/lixing-components/`（含自动生成的 `CATALOG.md` 控件速查清单）与 `ui/vendor/lixing-design/` 均由 `LixingComponents` `0.3.8`（固定提交 `e9fa4fc`，完整 `e9fa4fcd2550765f54602270602d0fc7e13119a6`）导出，禁止手改导出资产；构建前必校验 `release.json` SHA-256。
- **技术栈与零干扰红线**：
  - 固定 `net10.0-windows` x64 `WinExe`（禁止 `AnyCPU`、禁止引入 WPF、禁止 WMI 与 `Process.GetProcesses()` 全量轮询、禁止 `Assembly.Location` 改用 `Environment.ProcessPath`）；
  - WebView2 默认强制 `--disable-gpu --disable-gpu-compositing`（0 显存占用，绝不干扰后台图形处理大户）；
  - L1 托盘飞出 HUD 必须保持纯原生无焦点（`WS_EX_NOACTIVATE` + `MA_NOACTIVATE`），禁止拉起 WebView2；
  - `dwm.exe` 及所有 `IsProcessCritical` 进程永久锁定禁止结束/挂起；所有自动化控制测试仅允许针对 Job Object 隔离的无害测试替身子进程，严禁触碰真实用户进程；
  - 签名更新仅内嵌公钥证书 `assets/release-certificate.cer`，私钥严禁入仓、入包或写入日志。
- **构建与校验命令**（仓库根目录执行）：
  - 构建单文件：`.\scripts\build.ps1`（加 `-IncludeLite` 并行输出轻量包 `dist\CoreSpec-lite\` 与 zip；`-LiteOnly` 仅构轻量包）
  - 运行测试：`dotnet test CoreSpec.sln`
