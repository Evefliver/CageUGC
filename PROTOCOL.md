# CageUGC 协作协议 v1

协作协议采用本机 Windows 命名管道。常用 AI 客户端继续使用标准 stdio MCP。CageUGC 会把 MCP 工具调用转为协作帧，再发给当前安装的主桌面控制台或指定分身。多 AI 模式无须加载 Skills，也无须配置外部模型密钥。

## 帧与身份

1.2.0 的工作台响应可携带 timing 字段。新增 cage_operate 在桌面操作锁和租约内执行队列，整批执行时限 120 秒，dryRun 只在客户端进程检查。cage_live 在同一条 stdio 连接中执行一组后台动作，最长 30 秒。start 返回 stream，next 按 sequence 读取最新变化帧，status 查询进度，支持编辑的动作使用 update 改键或转向，stop 等待中断清理。连接结束会取消动作。cage_timings 从本连接读取最近耗时。增量图像沿用 JPEG 内容块，矩形元数据在响应的 patch 字段中。见[连续操控](docs/CONTROL-1.2.0.md)。

应用 1.1.0 继续使用协议 v1。离线 `cage_key_list` 返回键名和别名。`cage_input_combo` 在一个桌面请求内协调持续按键、短按、鼠标按键与移动，沿用租约和断线清理。专注预览中 begin/end 不触发自动最小化或自动还原。见[参数和示例](docs/INPUT-1.1.0.md)。

每帧以 4 字节小端无符号长度开头，后接 UTF-8 JSON。请求上限为 64 KiB，响应上限为 16 MiB。一次管道连接传输一个请求和一个回执。两端核对协议版本、请求编号及 Windows 会话。管道限定同一 Windows 用户。

0.8.2 的 `cage_key_hold`、`cage_mouse_hold`、`cage_drag`、`cage_long_drag` 使用已有桌面请求帧。按下、保持、移动与释放在同一请求内完成。断开管道触发取消。每次手势最多 10 秒，单次请求期限仍为 16 秒。见[键鼠参数与按帧操作](docs/INPUT-0.8.2.md)。

0.8.1 在结果中增加可空的 `audio` 字段。非空值是 PCM16 WAV 的 Base64，stdio 端把它转为 `type=audio`、`mimeType=audio/wav` 的内容块，与 JSON 测量信息一同返回。后台音频流限定到同一 MCP 实例，读取使用采样序号。见[分身音频协议及实例](docs/AUDIO-0.8.1.md)。

```json
{"version":1,"id":"32 位 GUID","actor":{"id":"worker-a","role":"worker","instance":"32 位 GUID","token":"本地凭据"},"call":{"name":"cage_team","arguments":{"action":"status"}}}
{"version":1,"id":"同一请求编号","result":{"text":"JSON 字符串","image":null,"isError":false}}
```

单 AI 使用 `mcp --auto`。外部协调者与工作 AI 从协作面板复制各自的 MCP 配置。配置填写 `CAGE_AI_ID`、`CAGE_AI_ROLE`、`CAGE_AI_TOKEN` 环境变量，角色凭据只用于本机，避免把它分享到公共渠道。程序为在线工作 AI 和外部调度者发送轻量心跳，15 秒未出现则回收身份和租约。主桌面里的独立共享工作区可在分身未连接时使用。此权限机制面向以同一个 Windows 用户运行的本机客户端。

## 租期

- 使用 `cage_team` 的 `status` 查看模式、在线角色、规则、队列和当前租约。
- 工作 AI 用 `request` 提交 `reason`、可选的 `rule`、`seconds`、`priority`。优先级和时长按规则裁剪，排队按优先级与等待时间排序。
- 调度者用 `grant` 或 `deny` 和申请编号处理请求。一个分身同时只有一个持有者。调度者可设置单次批准时长，也可收回租约。
- 规则支持名字、优先级、默认租期、单次上限和累计上限。例如规则 `scene` 可设优先级 8、默认 420 秒、单次 600 秒、累计 1800 秒。界面或调度者的 `save_rule` 可保存规则。变更规则会清除旧租约。
- 客户端可用 `renew`、`release`、`cancel` 完成控制交接。手动控制、会话断开、用户暂停与超时会挡住自动桌面调用。启动保护仅处理新分身会话中匹配的已登记启动项。

## 共享资料与内置执行

- `cage_shared list/read/write` 管理共享文档。新文档以 revision 0 写入，后续写入带上读到的 revision，过期提交返回 CG821。
- `cage_shared post/poll` 传递任务、结果、交接和便笺。消息含序号、发送者与可选收件人。poll 返回续读游标和是否存在过期记录。
- `cage_shared_file publish/receive/inspect` 在配置的 UGC 项目与共享区 Files 之间复制材料并检查文本。两处均保留同名文件。
- `cage_assistant` 可执行「检查会话」「查找 UGC」「整理窗口」「打开浏览器」「打开原神」「打开文件管理」「截图」「识别文字」「查看共享工作区」等明确任务。使用「然后」组合最多三步。它调用相同的程序工具与租约保护。

工作区位于 `Data/SharedWorkspace`。分身操作保护状态由 `cage_guard` 查询，启动项登记和处理结果由 `cage_startup` 查询。CG802 表示角色或凭据无效，CG803 表示缺少调度权限或调度者离线，CG804 表示需要租约，CG807 表示规则无效，CG810 表示协作帧无效。

## 1.2.0 接入

完整工具集 78 项，qx 45 项，core 26 项。通过 tools/list、resources/list 以及 prompts/list 获取本连接的定义、操作示例与接入引导。

主工作台提供 cage_team_setup、cage_ai_sessions、cage_extension_setup 和 cage_doctor。工作成员可查询配置、预演和诊断。写入协作配置时以最新 revision 为准，应用后仅本次 stdio 连接按新角色续接。用户在本机审批敏感请求，发起连接用 ticket 查询处理结果。外部 API 客户端不开放管理权限。任务分工不会转移桌面租约。
