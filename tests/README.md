# 测试与 CI 门禁说明

本目录包含离线回归测试工程 `CageUGC.Tests.csproj`、离线 MCP 冒烟脚本 `mcp-smoke.cjs`，以及联机测试脚本。需要连接真实游戏窗口或发送键鼠的脚本只应在测试分身里运行。

## 离线回归测试

```powershell
dotnet run --project tests/CageUGC.Tests.csproj -c Release
```

测试把运行数据写入测试输出目录下的 `Data/`。测试结束时在标准输出末尾打印 JSON 摘要，常用字段为 `count`、`ocrExit` 和 `checks`。进程退出码非 `0` 表示有测试断言失败。

关于 72 项和 73 项的区别：

- 不依赖 OCR 语言包的基础项共 72 个，全部通过时 `count` 为 `72`。
- 第 73 项是 `Windows OCR fixture`，要求系统安装 `en-US` Windows OCR 语言包。该项单独在子进程里执行，子进程退出码记录在 `ocrExit` 中。
- 缺少 `en-US` 语言包时，`ocrExit` 非 `0`，外层测试进程退出码仍为 `0`，`count` 为 `72`。因此判断结果时要同时检查进程退出码和 JSON 里的 `count` / `ocrExit`。

## 发布包离线验证

假设已从 Release 下载 `CageUGC-1.0.0-win-x64.zip`，解压到 `artifacts/pkg-verify` 后运行：

```powershell
Expand-Archive -LiteralPath .\CageUGC-1.0.0-win-x64.zip -DestinationPath .\artifacts\pkg-verify -Force
$pkg = '.\artifacts\pkg-verify\CageUGC-1.0.0-win-x64'

# 1. 确认没有夹带运行数据
if (Test-Path "$pkg\Data") { throw 'zip contains Data directory' }

# 2. 非交互自检（不弹窗，写出 JSON 后退出码为 0）
& "$pkg\CageUGC.exe" --check-install "$env:TEMP\cage-install-check.json"

# 3. 离线 MCP 冒烟（需要 Node.js）
node .\tests\mcp-smoke.cjs (Resolve-Path "$pkg\CageUGC.exe").Path --offline

# 4. 全新首启 GUI 冒烟（必须用还没启动过的干净解压目录）
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Test-FirstRunSmoke.ps1 -PackageDir (Resolve-Path $pkg).Path
```

第 2 步的 `--check-install` 只向指定路径写出一份 JSON（字段有 `version`、`session`、`console`、`isRemote`、`settings` 和 `ocr`），不弹窗，正常完成时不创建 `Data/` 目录。

第 4 步会真实启动 GUI 并点击同意按钮，运行后目录里会留下 `Data/` 和同意标记。脚本启动前会检查目录里不能已有 `Data/`。要测第二次启动或直接测取消分支，请另外解压一个新目录再运行。

## CI 与 Release 门禁逻辑

`.github/workflows/ci.yml` 与 `.github/workflows/release.yml` 在干净 `windows-latest` Runner 上执行以下步骤：

1. `Test-PublicTree.ps1 -TrackedOnly` 检查跟踪文件和 `.gitignore`。
2. `Build-Native.ps1` 用 MSVC 从源码编译原生库 `QxWindowCapture.dll`。
3. 运行离线回归测试，门禁规则如下：
   - `count` 小于 72 判失败。
   - `ocrExit` 为 `0` 时，要求 `count` 不少于 73，且通过列表含 `Windows OCR fixture`。
   - `ocrExit` 非 `0` 时只输出警告。
   - “使用声明从嵌入资源加载”这一项必须在通过列表中。
4. `Build-Release.ps1` 生成 zip 与 `.sha256`。CI 与 Release 的版本号均从 `CageUGC.csproj` 的 `Version` 读取。
5. 解压 zip 到临时目录并检查：
   - 无 `Data/` 目录，且包含 `使用声明.md`。
   - 包内 `QxWindowCapture.dll` 哈希与源码构建产物一致。
   - 程序集文件版本以 csproj 的 `Version` 开头。
6. 对解压出的 exe 运行 `tests/mcp-smoke.cjs --offline`，要求退出码为 `0` 且通过项为 6 项。
7. 用 Windows PowerShell 5.1（`powershell`）对该目录运行 `tools/Test-FirstRunSmoke.ps1`：确认首启弹窗出现、同意按钮可用、主窗口打开、进程退出码为 `0`，且 `Data/Logs/` 中没有错误级日志。

以上门禁均在 Runner 上离线执行，不启动原神客户端，也不连接真实子会话测试键鼠输入。

## 联机测试脚本

目录中的 `computer-use-bench.cjs`、`skylark-bench.cjs` 和其他联机脚本会真实发送键鼠或连接工作台。运行前请先确认：

- 你在专用的测试分身会话里运行它们，而不是日常办公桌面。
- 工作台已开启键鼠许可，输入目标不会误触真实账号操作。
- 运行 `docs/examples/yx-automation/` 的脚本前，先执行该目录的 `install.ps1`，把锚点和工作流复制到测试安装目录的 `Data/` 下。
