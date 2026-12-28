# CageUGC 1.2.0 连续操控

## 从一次观察开始

MCP 使用原有的 `mcp --auto` 配置。先调用 `cage_operate`，参数为 `{}`。普通应用优先返回可用控件和窗口标识。原神、BetterUGC、Unity 和缺少可操作控件的窗口返回画面及帧标识。用 `view:"frame"` 强制取画面，或用 `view:"ui"` 只读控件树。

在同一前台窗口执行一组动作时，传入刚才返回的 `window` 或 `frame`。以下示例中的窗口、控件、坐标、帧和锚点均需换成实际值。加 `dryRun:true` 可在本地检查队列格式，跳过分身连接、控件定位和输入。

```json
{
  "window": "ABCD",
  "steps": [
    {"action":"click", "target":"搜索", "role":"Button"},
    {"action":"ui", "ui":{"action":"wait","name":"关键词","role":"Edit","until":"enabled"}},
    {"action":"text","value":"CageUGC"}
  ]
}
```

按名称点击时优先匹配普通应用的控件，再尝试同名锚点和唯一 OCR 文字。游戏窗口优先用锚点和 OCR。指定 role 时只在该角色内定位控件。按钮及其同名的直接子文本视作一个目标。多个同名控件会停止。UI 步骤沿用 `cage_ui` 的参数，执行时默认省去每一步的完整控件快照。

## 动作还没结束时查看画面

需要在移动中决定何时停下时，用 `cage_live`。先确认前台窗口和输入权限。多 AI 协作时先取得租约，结束后释放。在**同一条 MCP 连接**上按顺序调用，不能在每次请求后退出 MCP 进程。

1. 用 `start` 开始动作。下例按住 W 前进，同时水平移动鼠标，最多持续 3 秒。可选的 `region` 只返回画面中间区域。

```json
{
  "action": "start",
  "profile": "playtest",
  "window": "ABCD",
  "region": [0.12,0.09,0.76,0.8],
  "steps": [{"action":"combo","value":"W","dx":30,"durationMs":3000}]
}
```

2. 取出返回的 `stream`，代入下面的请求。第一次用 `after:0`，以后用上次收到的图像序号 `sequence`。`waitMs` 默认 500，范围 0–3000。

```json
{"action":"next","stream":"替换为实际标识","after":0,"waitMs":250}
```

3. `changed:true` 时读取 JPEG 和 `observation`。`observedMs` 是采样时距启动的毫秒数。工作台只保留最新变化帧，读得慢会跳帧。`changed:false` 可能仅表示这次等候没有新图。仍然要看 `running`。
4. 确认需要停下时立即调用 `stop`。若 editable 为 true，可在同一连接中传 stream，使用 update 更新按键或转向。其他队列先停止并核对回执再开始下一组。用 cage_tool_catalog 查询 live 示例。查询状态可用 `{"action":"status"}`，不取图。

```json
{"action":"stop","stream":"替换为实际标识"}
```

每条连接同时只运行一组 1–16 步的动作，单次长按最多 10 秒，整组到 30 秒自动取消。连接断开会取消动作。重复启动或标识不一致会返回 `CG333`。启动回执只说明任务已受理。结束时检查 `ok`、`stopped`、`code` 及可用的 `result`，中断不会撤回已发送的输入。短动作可能在首帧前结束，必要时用 `cage_operate` 重新观察。格式检查可用 `cage_operate` 的 `dryRun:true`。

### 试玩和编辑

- `cage_live` 和 `cage_operate` 都支持 `profile`。`playtest` 把单次按键、坐标左击和右击默认保持 60 ms，`editor` 默认 42 ms。可用 `durationMs` 覆盖。按名称点击保留原有定位方式。
- `{"action":"look","dx":80,"dy":-12,"durationMs":200}` 只移动视角。`combo` 可在按键的同时移动视角。`dx/dy` 表示相对鼠标位移，实际转角受游戏灵敏度影响。
- 模型读图和判断需要时间。遇到已知提示，可在长按、组合或转向的步骤里设 `releaseOnAnchor`，让工作台匹配已保存的单个锚点并松键。若要求该页面成为首选匹配，用 `releaseOnPage`。区域一变就停可用 `releaseOnChange:true` 并在该步骤指定 `region`。三种条件选一种。动态背景可能误触发区域变化，优先选择固定按钮或提示。
- 顶层 `region:[x,y,宽,高]` 按完整画面的比例指定取图范围。返回裁剪图的 `patch.after` 为 null，偏移仍相对整图。步骤内的 `region` 供该步 `waitChange`、`releaseOnChange` 或 `ocrclick` 使用。点击坐标始终按整图换算。

## 根据画面决定下一步

```json
{
  "frame": "上次观察返回的帧标识",
  "steps": [
    {"action":"click","point":[0.48,0.72],"untilPage":"walk","timeoutMs":2500},
    {"action":"keyhold","value":"W+D","durationMs":1800,"whenPage":"walk","releaseOnPage":"arrival","untilPage":"arrival"}
  ],
  "view":"frame",
  "waitMs":500,
  "settleMs":80,
  "deltaImage":true
}
```

- `steps` 接受 1–16 步。键鼠动作沿用 `cage_desktop_action`。在执行前检查格式，执行时核对前台进程、输入许可、暂停和协作权限。队列中途切窗会停止，避免切回用户已离开的窗口。按窗口连续操作时，每一步都检查窗口归属、遮挡和落点，跳过无需比对的中间截图。普通负载下队列内输入最小间隔 16 ms，高负载或单独输入时为 35 ms。
- `whenPage` 在当前步骤前检查页面锚点。使用外部帧时，第一步复核原画面。后续坐标默认仍核对原帧，若跨页面要在下一步写明新页面的 `whenPage`，命中后改用现场帧。
- `untilPage` 在动作后等待指定页面成为首选匹配。若只需要画面变化，用 `waitChange:true`。条件各自默认等待 1500 ms，可传 `timeoutMs` 100–10000 ms。
- `releaseOnPage` 在 keyhold、longpress、combo 持续期间并行检查页面，命中即提前释放，最晚在手势结束时释放。只需提前释放可单用此字段。下一步必须等到目标页面时，同时使用 `untilPage`。
- `view:"none"` 只返回回执。其他模式会尝试附带下一状态，新的帧标识位于 `observation.frame`。操作后观察最大等待 2000 ms。失败时检查 `failedAt`、`steps` 和 `submitted`，中断可能留下部分效果。若 `applied:true` 但 `observation.ok:false`，只重新观察，避免重放动作。
- `cage_desktop_action` 仍可单独调用。加 `returnFrame:true` 可带回下一帧。程序在输入前会再次核对旧帧，整批动作共用一次预览控制。普通预览在最后一次动作结束约 600 ms 后恢复，期间若有新动作会继续保持收起。专注预览可手动最小化。

## 控制图像大小

`cage_desktop_watch` 可传 `after`、`waitMs` 和 `settleMs`。在等待预算内等画面变化后持续稳定指定毫秒数，最长 1000 ms，超时后可检查 `settled`。观察期间根据捕获成本、画面变化和系统负载调整检查频率。

`deltaImage:true` 适合能保留上一帧的客户端。小范围变化时返回局部 JPEG，`patch.after` 是基准帧，`patch.x/y/width/height` 是局部图在完整缩放图中的像素范围。缺少基准或变化过大时返回整图。无变化时可只返回状态。动作坐标始终相对整图，左上角为 [0,0]，右下角为 [1,1]。缺少上次图像时省略 after 重新取整图。只需要状态可传 `includeImage:false`。

## 查明等待发生在哪里

调用 `cage_timings`，可传 `{"tool":"cage_operate","limit":32}`。当前连接在内存中保留最近 128 条，默认返回最近 16 条和总耗时 P50、P95。计时记录只包含工具名、成功状态和各段耗时。

| 字段 | 统计范围 |
| --- | --- |
| queueMs | MCP 工具排队 |
| routeMs | 路由、分身通信和执行 |
| stages.workerMs | 工作台处理，包括状态等待与预览通知 |
| stages.captureMs | 图像捕获与缩放等 |
| stages.recognitionMs | OCR、锚点及控件识别 |
| stages.inputMs | 输入动作，包含手势保持时间 |
| replyMs | 结果组装、序列化和标准输出写入 |
| totalMs | 本次 MCP 请求在服务端的总时间 |

分段存在包含和并行关系。仅本地处理的请求没有工作台分段。模型读图、思考和客户端网络延迟在服务端计时范围之外。

截图与识别复用限速器。识别图像通过内存管道发送，识别进程空闲约 60 秒后退出。窗口图形设备和读回纹理按需复用，空闲约 15 秒后释放。每次取图结束时，捕获会话和帧池一起关闭。仅授权的观察和动作请求会取图。
