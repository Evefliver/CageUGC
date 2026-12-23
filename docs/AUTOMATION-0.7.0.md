# CageUGC 0.7.0 自动化说明

Windows x64 构建号为 `0.7.0+20261223.1`。启动发布目录里的 `CageUGC-Start.cmd`，通过应用的「复制 MCP 配置」接入，同机客户端使用 `mcp --auto`。0.7.0 使用独立发布目录。已有配置可以通过软件设置页重新指定，也可将上一版的 `Data/settings.json` 复制到新目录后检查相对路径。

## MCP 实操入口

| 任务 | 工具与参数 | 可核对的回执 |
| --- | --- | --- |
| 准备分身 | `cage_connection {"action":"prepare"}` | 复用同一安装的在线工作台，或按现有 Windows 会话状态启动，返回真实会话、输入许可和就绪状态 |
| 查询可用操作 | `cage_tool_catalog`、`cage_workflow_list`、`cage_script {"action":"list"}` | 工具、工作流、脚本用途及必填参数 |
| 验证原神页面 | `cage_genshin_state` | 页面、候选得分、窗口和抓图后端 |
| 打开我的奇域 | `cage_genshin_open {"page":"my_qiyu"}` | 派蒙菜单、千星分区和本地存档按当前页面继续，最终验证列表 |
| 编辑并检查存档名 | `cage_genshin_open {"page":"editor","archiveName":"存档名"}` | 核对首张卡片标题，确认编辑器结束加载，返回 `verifiedArchive` |
| 研究外部系统 | `cage_genshin_open {"page":"external_system"}` 或 `{"page":"achievement"}` | 从已知页面进入抽屉、外部系统或默认成就编辑框，返回已确认页面 |
| 保存退出 | `cage_script {"action":"run","name":"yx.save-exit"}` | 根据保存提示分流，验证回到游戏世界 |
| 批量操作 | `cage_flow_run` | 汇总步骤与耗时，失败返回 `failedAt`、原因和复查工具 |

状态驱动导航采用原神 7.3 的中文窗口参考样本。优先按可见页面和按钮锚点继续，识别到外部资产加载时继续等编辑器。已有本地锚点可覆盖随包同名项。原神坐标导航适用于窗口比例 1.64–1.80。指定档名时核对当前本地列表首张卡片。窗口、页面或文字判断失败时，回执包含可再次查询的页面状态入口。

`cage_flow_run` 支持 `{"action":"ui","ui":{"action":"invoke","name":"保存","role":"Button"}}`，也能添加 `ui.wait` 读回控件状态。自绘 UI 可用 `ocrClick` 搭配四项相对坐标的 `region`，定位同一行的完整文字和唯一目标。直接坐标点击和滚动只读取窗口几何。页面匹配优先取无遮挡的前台画面，后台或遮挡画面由 WGC 接续。输入前复查焦点、几何和会话权限。键盘支持 `Ctrl+Shift+S` 这类组合。

长工作流、脚本和原神导航的本地执行上限为 120 秒。随仓库的脚本客户端等待 135 秒，给回执留出传输时间。发布包可通过同机已有输入许可和多 AI 租约运行，操作期间关闭输入许可或收回租约会影响后续输入。

## GIL 回读脚本

以下脚本从 BetterUGC 迁入并通过 `cage_script` 调用。参数 `gil`、`expected` 都是设置里项目目录的相对路径。结果含预期与实测字段、关卡标识、文件摘要和 `ok`。

| 脚本名 | 检查内容 |
| --- | --- |
| `ugc.check-entity-variables` | 实体和模板自定义变量 |
| `ugc.check-graph-mounts` | 节点图挂载 |
| `ugc.check-round-setup` | 预设点、计时器和宿主 |
| `ugc.check-skill-start` | 职业技能槽与快速起手通知 |
| `ugc.check-ui-text` | 客户端控件文本 |
| `ugc.check-scene-transforms` | 按 GUID 核验实体位置和变换 |

```json
{"action":"run","name":"ugc.check-round-setup","gil":"samples/关卡.gil","expected":"samples/回合预期.json"}
```

GIL 脚本使用本机 Python 和 Miliastra-Tools 解析器。在「设置 → 应用与项目」选现有 Miliastra-Tools 目录。便携安装可使用应用目录下的 `Tools/Miliastra-Tools`，或在启动前设置 `CAGEUGC_MILIASTRA_TOOLS`。诊断工具会返回 Python 路径、解析器位置和可用状态。

## BetterUGC 对照

现有的 Windows 分身连接与迁入、会话启动保护、窗口捕获、预览自动最小化、多 AI 调度与共享、回退和录制都从原有入口继续使用。本版新增状态驱动原神导航和 GIL 只读回读，并将离线编辑器的档案页切换增加页面复核。

仍需单独迁移和验收的 BetterUGC 专项能力包括浏览器结构化控制、节点图批量编辑、官方导入导出、试玩设置与结算、视觉追踪和模型兜底，以及实体资源目录和部分数据工具。对照旧工具入口见 [BetterUGC 迁移记录](BETTERUGC-MCP-MIGRATION.md)。

## 验收记录

- 构建通过，68 项回归检查通过。命名管道实测返回耗时 19.0 秒的请求，客户端断开后取消服务端操作。
- 发布包在 1600×900 Windows 测试分身中，`prepare` 约 4.3 秒后返回 `desktopReady:true`，紧接着读取到窗口列表。再次调用复用工作台。测试会话已注销。
- 同一个无遮挡记事本窗口、各 5 次测量，前台页面取图中位 26 ms，WGC 窗口捕获中位 222 ms。遮挡或几何条件不适合时，页面识别依然使用 WGC。另测得分身工作台 61 个 UIA 控件的观察中位 57 ms。
- 7 张原神归档截图均匹配预期页面，能区分「外部资产加载」与编辑器就绪。匹配阶段均值约 5–6 ms。原神实际点击导航、存档名 OCR 和保存退出尚需用 0.7.0 在运行中的游戏复测。
- 发布包 MCP 返回 17 项内置脚本。《渠边丰收》GIL 的两个预设点、计时器及宿主回读通过。
