# CoreSpec 项目维护规范

- **文档先行**：凡涉及新增功能、交互变更、数据结构或接口契约调整，先更新 `docs/ue/` 对应模块文档再改代码；交付前同步核对根 `README.md` 与 `docs/ue/` 索引一致性。
- **公共组件锁定**：`ui/vendor/lixing-components/`（含自动生成的 `CATALOG.md` 控件速查清单）与 `ui/vendor/lixing-design/` 均由 `LixingComponents` `0.3.2`（固定提交 `4441098`，完整 `44410989cc3cc7c4b5778fd11a192d4d54b619d7`）导出，禁止手改导出资产；构建前必校验 `release.json` SHA-256。
- **技术栈与零干扰红线**：
  - 固定 `net6.0-windows` x64 `WinExe`（禁止 `AnyCPU`、禁止引入 WPF、禁止 WMI 与 `Process.GetProcesses()` 全量轮询、禁止 `Assembly.Location` 改用 `Environment.ProcessPath`）；
  - WebView2 默认强制 `--disable-gpu --disable-gpu-compositing`（0 显存占用，绝不干扰后台图形处理大户）；
  - L1 托盘飞出 HUD 必须保持纯原生无焦点（`WS_EX_NOACTIVATE` + `MA_NOACTIVATE`），禁止拉起 WebView2；
  - `dwm.exe` 及所有 `IsProcessCritical` 进程永久锁定禁止结束/挂起；所有自动化控制测试仅允许针对 Job Object 隔离的无害测试替身子进程，严禁触碰真实用户进程。
- **构建与校验命令**：
  - 构建单文件：`powershell.exe -NoProfile -NonInteractive -File scripts\build.ps1 < /dev/null`
  - 运行测试：`powershell.exe -NoProfile -NonInteractive -Command "dotnet test CoreSpec.sln" < /dev/null`
