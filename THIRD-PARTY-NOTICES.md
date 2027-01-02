# Third-Party Notices 与许可证说明

## 1.5.0 预览新增组件

- Windows 媒体引擎使用独立进程 [FFmpeg](https://github.com/FFmpeg/FFmpeg/commit/98908e3a4e) 和 [Windows LGPL 构建](https://github.com/FFmpeg-Builds/FFmpeg-Builds)，构建标识 N-131247-g98908e3a4e-20270101。许可证见随包 Licenses/FFmpeg-LGPL.txt。可以在本机设置中改用兼容的独立程序。
- [SIPSorcery](https://www.nuget.org/packages/SIPSorcery/10.0.24) 和 SIPSorceryMedia.Abstractions 10.0.24、Concentus 2.2.3 的许可证见随包 Licenses。SIPSorcery 含额外使用和地域限制，部署、使用和分发前请检查许可全文。
- Android 使用 [WebRTC Android SDK](https://github.com/webrtc-sdk/android) 144.7559.15，原生库使用 [WebRTC 许可证](https://webrtc.googlesource.com/src/+/refs/heads/main/LICENSE)。本地测试包不含正式发布签名。

## 1. 项目主体：MIT + NO CLAUDE License（MITNC-1.0）

Copyright (c) 2026 Evefliver

除下文明确列出的例外外，本仓库由 CageUGC 维护者拥有版权的源代码、原生组件源码、文档、构建脚本、测试和配置均按 **MIT + NO CLAUDE License（MITNC-1.0）** 提供，自定义 SPDX 标识为 `LicenseRef-MITNC-1.0`。完整许可证原文见仓库根目录 [`LICENSE`](LICENSE)。

该许可证文本来源于 `the-shop/mitnc`（原始文本提交 `c60939f0d38bcd3368c16680de33d2cf96adb87a`，原始文本的版权声明为 `Copyright (c) 2026 The Shop`；按官方采用说明将本仓库的版权行替换为 `Copyright (c) 2026 Evefliver`）。

请注意：由于排除了特定主体（Anthropic 及其关联方与相关系统），MITNC-1.0 属于 **source-available（源码可用）** 许可证，不符合 OSI 开源定义第 5/6 条；GitHub 会将其显示为 `Other` / 自定义许可证。

## 2. 保留各自许可证的例外部分（不随 MITNC-1.0 重新许可）

### 多 AI 会话

- [T3 Code 0.1.18](https://github.com/pingdotgg/t3code/releases/tag/v0.1.18) 的 Windows x64 官方归档作为独立组件随包提供。保留原有名称和版权说明，不以其名义发布 CageUGC。源码许可见 [T3 Code MIT](licenses/T3-Code-MIT.txt)，客户端第三方声明位于组件内的 `client/third-party-licenses.json`。
- 内嵌客户端使用 Microsoft.Web.WebView2 1.0.4402.50。见 [SDK 许可](licenses/WebView2-LICENSE.txt)和[第三方声明](licenses/WebView2-NOTICE.txt)。浏览器运行时由系统提供。

### 2.1 GIL 核验 Python 脚本（GPL-3.0-only）

`src/CageUGC/Assets/ResearchScripts/` 目录下的全部 `.py` 脚本标注为 **GPL-3.0-only**（文件首行带 `# SPDX-License-Identifier: GPL-3.0-only`），完整 GPL-3.0 许可证原文见 [`licenses/GPL-3.0.txt`](licenses/GPL-3.0.txt)。

原因：这些脚本在运行时会导入由用户单独获取的 `Miliastra-Tools` 项目中的 `miliastra_core` 模块，而 `Miliastra-Tools` 采用 GPL-3.0 许可证。主程序 C# 代码通过独立子进程执行这些脚本并读取标准输出的 JSON 结果，不内嵌 `miliastra_core` 代码；独立进程边界上的程序聚合可以分别保留各自的许可证。`Miliastra-Tools` 本身**不随**本仓库或 Release 压缩包分发。

### 2.2 .NET 运行时与第三方库（Microsoft .NET MIT 及其组件原许可证）

自包含发布包中自带的 .NET Desktop Runtime 10 运行时二进制文件由 Microsoft .NET 项目按 **MIT** 许可证及其随附第三方声明授权分发：

- 许可证：`licenses/DOTNET-LICENSE.txt`（源码构建时在发布脚本中一并复制到压缩包的 `licenses/`）
- 第三方声明：`licenses/DOTNET-ThirdPartyNotices.txt`

上述运行时二进制文件不受 MITNC-1.0 的 Anthropic 排除条款约束。`CageUGC.Ocr.exe` 由 `src/OcrHelper/Program.cs` 在构建时调用本机 Windows SDK 的 `Windows.winmd` 元数据编译生成；`Windows.winmd` 本身不随仓库或发布包重新分发。

### 2.3 原生窗口捕获组件与迁入模块

- `src/QxWindowCapture/WindowCapture.cpp`（构建生成 `QxWindowCapture.dll`）：由项目所有者提供，授权随本项目按 MITNC-1.0 分发。公开发布不再附带无源码随附的预编译二进制；MSBuild 默认调用 `tools/Build-Native.ps1` 从该源文件编译。
- `tools/mcp-scripts/ported/` 与 `tools/mcp-scripts/` 中从维护者本人的 BetterUGC 工作区迁入的通用辅助脚本：版权归项目所有者所有，按 MITNC-1.0 分发，未抹除来源说明。

### 2.4 局部中文识别（ONNX Runtime 及 PP-OCRv5）

- Microsoft ONNX Runtime 1.32.0。Copyright Microsoft Corporation，见 [MIT 许可](licenses/ONNXRuntime-MIT.txt)、[第三方声明](licenses/ONNXRuntime-ThirdPartyNotices.txt)与[隐私说明](licenses/ONNXRuntime-Privacy.md)。
- PP-OCRv5 移动版检测与识别模型由百度及相应 PaddleOCR 权利人享有权利。使用 RapidOCR 作者转换的 ONNX 版本，按 Apache-2.0 分发。CageUGC 没有改动模型。见[完整许可](licenses/RapidOCR-Apache-2.0.txt)、[模型声明](licenses/RapidOCR-MODEL-LICENSES.md)、[模型登记表](https://github.com/RapidAI/RapidOCR/blob/main/python/rapidocr/default_models.yaml)。
- 来源为 RapidAI/RapidOCR v3.10.0 的 [det](https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/det/ch_PP-OCRv5_det_mobile.onnx) 和 [rec](https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile.onnx)。校验值在构建脚本内。上述组件保持自己的许可。

## 3. 未随包分发的可选外部组件

以下组件由使用者在本地按需自行安装或配置路径，**不包含**在 CageUGC 源码仓库和 Release 压缩包中，各自适用其上游许可证：

| 外部组件 | 用途 | 许可证 |
| --- | --- | --- |
| Miliastra-Tools（`miliastra_core`） | GIL 二进制核验脚本的 Python 解析模块 | GPL-3.0 |
| Wireshark（`dumpcap`、`tshark`、`wireshark`） | 可选抓包、显示过滤与抓包图形界面 | GPL-2.0-or-later |
| Npcap | 可选网卡实时抓包驱动 | Npcap 专用许可（随其安装程序分发） |
| Python | 运行可选 Python 核验脚本 | PSF License |
| Node.js | 运行可选 `.cjs` / `.mjs` 辅助脚本和测试脚本 | MIT |

## 4. 第三方名称与界面锚点片段

- 原神、千星奇域、米哈游 / HoYoverse 及相关标识归其各自权利人所有；BetterUGC、BetterGI 名称仅用于说明兼容关系或代码迁移来源。
- 仓库中的 `src/CageUGC/Assets/Anchors/*.png` 及示例目录同名锚点图是用于本地模板匹配的小型界面文字/图标裁剪片段（例如按钮文字“外部资产加载”“千星奇域”等），不包含完整游戏截图、账号 UID、头像、昵称或本机路径。账号、头像和存档名等用户信息不随仓库分发。
- Windows、Windows Graphics Capture、UI Automation、Windows OCR、远程桌面与 WebView2 相关组件归 Microsoft 所有。

## 5. 风险提示

使用前请阅读并确认 [`src/CageUGC/Assets/USAGE-NOTICE.md`](src/CageUGC/Assets/USAGE-NOTICE.md)。软件按现状提供，不构成对平台封号风险、存档安全或第三方 AI 服务行为（例如特定 AI 客户端是否读取某许可证）的保证。

## 1.2.0 独立组件

- [mw_splat](https://github.com/BillGoldenWater/mw_splat/tree/72d704c673d28f2f451893669b90ff1637915185) 使用 MPL-2.0。图元工具通过独立附件提供。opt1-flash 加速版与 opt1-plus 原版一起安装，opt1-pro（实验性）提供重点拟合。各包附独立程序、对应版本 source.zip、许可文本、依赖材料 third-party.zip 和组件清单。合包还附原版源码 opt1-plus-source.zip。两份增量补丁位于 tools/splat，程序源码及修改沿用 MPL-2.0。
- [千星沙箱模拟器](https://github.com/duduk233/miliastra-beyond-simulator) 的网页端与 MCP 在选择安装后由原项目发布渠道下载，作为独立进程运行。许可证见原项目与下载包内的 GPL 3.0 文本。独立 Node.js 运行环境保留随包的许可文件。
- [AUTO-MAS](https://github.com/AUTO-MAS-Project/AUTO-MAS) 使用本机独立安装，CageUGC 仅作本地客户端。第三方程序不随项目主体重新许可。
