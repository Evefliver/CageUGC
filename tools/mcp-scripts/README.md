# CageUGC MCP 基础操作脚本（0.5.0）

`basic-ops.cjs` 是一个带命令行界面的 MCP 客户端脚本，调用 CageUGC 的 `mcp --auto`；不会另起工作台。

下面示例在**解压后的 CageUGC 发布目录**中执行（也可把 `$exe` 改成任意本机 `CageUGC.exe` 的路径，或设置环境变量 `CAGEUGC_EXE` 后省略第一个参数）：

```powershell
$exe = Join-Path (Get-Location) 'CageUGC.exe'
node tools/basic-ops.cjs $exe status
node tools/basic-ops.cjs $exe windows
node tools/basic-ops.cjs $exe capture --window '1A2B' --out "$env:TEMP\cage-capture.jpg"
node tools/basic-ops.cjs $exe wait-window --title 记事本 --timeout 5000
node tools/basic-ops.cjs $exe focus-window --title 记事本
node tools/basic-ops.cjs $exe wait-text --text 点击进入 --timeout 8000
node tools/basic-ops.cjs $exe click-text --text 点击进入
node tools/basic-ops.cjs $exe type --window '1A2B' --text 'hello'
node tools/basic-ops.cjs $exe history --limit 20
node tools/basic-ops.cjs $exe undo
node tools/basic-ops.cjs $exe record-start --name my-step
node tools/basic-ops.cjs $exe record-stop --name my-step
node tools/basic-ops.cjs $exe script-list
node tools/basic-ops.cjs $exe script-run --name my-step
```

源码仓库内直接运行时，脚本位置为 `tools/mcp-scripts/basic-ops.cjs`（引用同目录下的 `mcp-client.cjs`）。发布压缩包会将这两个文件复制到包内 `tools/`，方便随包使用。

可用 `CAGEUGC_EXE` 环境变量省略 exe 参数；`--session N` 指定工作台会话。`basic-ops.cjs ... help` 查看全部命令。

`ported/` 是从维护者 BetterUGC 工作区迁入的通用辅助模块：`step-timing.cjs`、`screenshot-cache.cjs`、`game-preview-layout.cjs`、`editor-ocr.cjs`、`read-editor-text.ps1`。`mcp-client.cjs` 与 `tests/mcp-client.cjs` 相同。

> 提示：截图输出可能包含窗口内的账号或个人信息，请把截图保存到本机临时目录或自己的私有目录，不要直接提交到公开仓库。授权与平台风险见包内 `使用声明.md`。