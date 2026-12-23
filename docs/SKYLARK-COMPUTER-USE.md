# Skylark Computer Use：CageUGC 0.4.0 设计、实现与测量

- 日期：2026-12-23
- 前置研究：Skydive 原理与加速来源分析、平替方案设计（内部调研笔记不随公开仓库分发）
- 本文记录：从 Skydive 研究到 CageUGC 0.4.0 的 cage_ui（UI Automation 快速路径）的设计、实现、逐轮测量和边界。

## 0. 结论摘要

1. Skydive 的快主要不是模型更强，而是把「截图请求 → 上传 → 看图 → 动作」换成常驻会话、连续输入和动作与画面帧绑定；代价是持续上传整屏视频、依赖前沿模型和订阅。
2. 对大众 Windows 电脑，最现实的快速路径是研究中的原则一、二：**能用结构就不用像素，能不用模型就不用模型**。Windows 10/11 自带的 UI Automation 能直接给出控件名称、角色、值和矩形；无需独显、无需下载本地大模型、无需新增运行时依赖。
3. 0.4.0 新增 MCP 工具 **cage_ui**：observe 返回带 rev 和 ref 的控件树；invoke / toggle / set_value / focus / select / expand / collapse / scroll_into_view / click 执行结构化动作；wait 用本地状态条件等待；rev 绑定界面版本，动作前实时核对控件，失效返回 CG321。
4. 在 1600×900 的 CageUGC 0.4.0 发布构建（子会话）上：记事本 observe 中位 **28.3 ms**、42 个控件/4.4 KB 文本；原来截图 base64 为 **655,008 字符**、OCR 中位 **302.8 ms**。单次观察文本量约为截图 base64 的 1/149。记事本 set_value 35.6 ms，wait 32.3 ms（实际等 25 ms）。另一轮子会话的对照为 26.7 ms；两次量级一致。
5. 并非所有窗口都 <50 ms：任务管理器（WPF DataGrid、110 个控件）observe 中位 144.1 ms；它的 invoke 刷新 190.7 ms 并正确返回下一次状态。这是本项目实现的边界，详见第 5 节。

## 1. 从研究里采用什么

01 报告的三点事实直接决定方案：

- 速度来自运行方式：常驻输入、流式动作、动作与所依据的画面帧绑定；
- 持续送像素很贵，也不稳：成本、隐私和读小字的问题都在这里；
- 单步快了以后，瓶颈转到步数和等待上。

02 报告给出三条原则：状态优先、本地规则、需要模型时常驻会话；并提醒大多数普通桌面应用有可读的结构化界面，游戏/自绘界面才必须看像素。

本轮落到 CageUGC 的是最小可用的 L0 结构化层：

- 感知：读当前窗口（或 cage_windows 返回的指定窗口）的 UI Automation 控件树。
- 动作：优先走 UIA pattern，不移动鼠标、不抢焦点（click 坐标兜底除外）。
- 版本：每个快照有 rev；动作带 rev + ref（也可 name + role）；执行前核对控件仍然可用。
- 验证：wait 用本地 UIA 状态/值/窗口标题等待，代替睡固定时长或再截一张图交给模型。
- 回退：自绘/无结构能力不足时继续用 cage_screenshot、cage_ocr、cage_input。

没有在本轮实现的 Skylark 部分：常驻流式会话（L2）、本地视觉定位器（L1）、语音、技能录制回放、投机执行和后台规划器。它们保留为后续路线，不写成已完成的能力。

## 2. 当前软件基线与约束

0.3.6 的 Computer Use 主要是像素路径：

- cage_screenshot：CopyFromScreen → 缩放 → JPEG → base64（1600×900 约 655 KB base64）。
- cage_ocr：截图后启动 CageUGC.Ocr.exe（Windows.Media.Ocr），返回识别词和坐标。
- cage_input：SendInput；只对当前前台窗口生效，点击前校验坐标落在窗口可见区域。

这带来两类成本：

1. **像素成本**：OCR 要起外部 helper，典型数百毫秒；截图要编码、传输和给模型读大图像。基准中 JPEG 44-51 ms，OCR 约 250-323 ms。
2. **固定节流**：DesktopTools.Capture / Recognize 有 850 ms 的 lastFrame 冷却（压力时 3500 ms），cage_input 有 90 ms lastInput 冷却。也就是说，即使模型和 OCR 足够快，连续截图观察仍被固定节流卡住；这是以前为了防输入风暴加的安全阀。cage_ui 不复用这两个闸门；它用实时控件核对和每次操作返回的状态防过期，不靠睡固定时间。

普通用户硬件前提：常见 8–16 GB 内存的 Windows 笔记本/台式机，很多没有可用独显或只有入门独显；本地 7–9B 级 VLM 视觉定位在无独显机器上不可靠。UI Automation 是 Windows 自带、纯 CPU 的 OS API；本方案不要求 GPU 或模型。自包含发布已带 WindowsDesktop 运行时，UIAutomationClient 属于框架，无需新增下载。

## 3. cage_ui API

### 3.1 observe

    cage_ui { "action": "observe" }                    // 默认：当前前台窗口
    cage_ui { "action": "observe", "window": "10266" }  // cage_windows 返回的窗口标识

返回：

    {
      "rev": 34,
      "window": "10266", "title": "...", "process": "CageUGC", "pid": 1234,
      "foreground": true, "count": 110, "truncated": false, "tookMs": 26.7,
      "elements": [
        { "ref": "e31", "role": "Button", "name": "任务管理器", "enabled": true,
          "actions": ["invoke"], "bounds": [...] },
        { "ref": "e47", "role": "CheckBox", "name": "允许 AI 向分身前台窗口发送键鼠",
          "enabled": true, "actions": ["toggle"], "state": "toggle=off", "bounds": [...] },
        { "ref": "e52", "role": "Edit", "name": "搜索", "value": "报告", "actions": ["set_value"], "bounds": [...] }
      ]
    }

- 每个快照有单调 rev；ref 只在产生它的快照内有效。最多保留最近 8 个快照供动作使用。
- 默认只返回可见控件（IsOffscreen=false），最多 170 个；超过时 truncated=true，优先保留有动作提示的控件。全树最多枚举 1400 个原始控件，避免超大页面卡死。
- actions 是按 ControlType 给出的**提示**（Button/MenuItem → invoke，CheckBox → toggle，Edit/Document → set_value，ListItem/TabItem → select，TreeItem → select/expand/collapse，ComboBox → expand/collapse/set_value，Slider/Spinner → set_value）。具体是否支持由动作时的 pattern 探测决定；不支持返回 CG323 并列出该控件实际可用的动作。
- CheckBox 的 toggle 状态、Edit 的 value 和只读状态、Slider/Spinner 的范围值按需读取（只对这些角色做 pattern 查询），其余大量控件不逐个探测 pattern——这是第二轮优化后能快一倍的关键。
- 不读取 Document 的整段正文：笔记本文档可很长，读全文会让快照又慢又贵；改由 wait 的 value_contains 或单独动作在需要时读取。

### 3.2 动作

| action | UIA 做法 | 说明 |
| --- | --- | --- |
| invoke | InvokePattern.Invoke | 默认按钮、菜单项、超链接 |
| toggle | TogglePattern.Toggle | 复选框等 |
| set_value | ValuePattern.SetValue → RangeValuePattern | 单行输入/内容可设的文本框；文档值可写，但不读取整段值 |
| focus | AutomationElement.SetFocus | 设键盘焦点 |
| select | SelectionItemPattern.Select | 列表项、标签页、单选项 |
| expand / collapse | ExpandCollapsePattern | 下拉框、树、菜单 |
| scroll_into_view | ScrollItemPattern.ScrollIntoView | 不靠滚轮坐标 |
| click | GetClickablePoint → SendInput click | 只在控件没有 pattern 时用；要求目标窗口仍在焦点；受原 90 ms 输入闸门 |

选择方式：

- 慢一点但最稳：先 observe，拿 rev + ref，再 action 指定 rev/ref。
- 一步快：action 只给 name（可加 role）和 window，工具直接用 UIA Name 条件（FindAll）查唯一控件，避免全树快照。实测 Name 条件查找 2.1 ms，全子树缓存快照 90–130 ms。
- 动作失败时给出具体 code（CG321 快照失效、CG322 找不到/不唯一、CG323 无适用 pattern、CG324 动作失败、CG325 参数）。
- 默认动作成功后会返回新快照 state（方便直接读下一次界面）；returnState:false 时只返回回执，避免又一次整树扫描。模型驱动流程可用 wait 来确认。

### 3.3 wait：本地验证替代固定睡眠

    cage_ui { "action": "wait", "until": "value_contains", "name": "文本编辑器",
              "role": "Document", "value": "报告", "timeoutMs": 800 }

条件：exists、gone、enabled、disabled、focused、value_equals、value_contains、title_contains、changed。25 ms 轮询，默认超时 1200 ms，最长 8000 ms。超时返回 reached=false 以及当前 state/hint；不抛异常。value_* 读取匹配节点当前值（不依赖快照里是否带 value）；title_contains 读 Win32 窗口标题。

这是 Skylark 3.4 的本地规则：动作之后不截屏也不问模型，直接等控件条件成立。

### 3.4 rev 绑定与实时核对

执行动作前，对快照节点和当前 UI 逐项核对：

- snapshot 的窗口仍存在、可见；
- 控件仍存在且非 offscreen、enabled；
- role、name 不变；BoundingRectangle 与快照相差不超过 1.5 px；
- 快照在最近 8 个 rev 内。

任一项失败 → CG321，提示重新 observe。这样旧 rev 的动作不会在新界面上随便点。窗口关闭后旧 rev 也报 CG321（基准覆盖率）。
rev 不要求 equal latest；如果只是无关字段变化但目标控件仍同名、可见、同位，旧 rev 仍可执行——这是有意保留的灵活性和速度平衡。涉及目标控件本身的变化会被抓住。

### 3.5 安全与权限

- cage_ui 在 SessionPipe.Dispatch 的 desktop 列表中：仅分身工作台可调用（viewer 拒绝），走同一 DesktopProtection 租期/暂停门禁。
- 只有 observe/wait 是只读；invoke/toggle/set_value/focus/select/expand/collapse/scroll_into_view/click 需要 MCP 键鼠许可（CG309），否则拒绝。
- 只能读/操作当前 Windows 分身会话内的窗口；window 参数要经过 IsWindowVisible + WindowSession 校验。
- click 方式额外要求目标窗口是前台，否则拒绝；结构 pattern 可操作明确指定的后台控件（不移动用户鼠标），这是结构路径相对坐标输入的优势。
- 没有把页面文字当指令、没有把截图发给模型；cage_ui 返回的控件名/值来自 UI Automation，属于不可信界面文本，模型调用方仍应按数据处理。

## 4. 测试方法

- 环境：Windows 11 x64，CageUGC 0.4.0 发布构建（version=0.4.0+20261223.3），1600×900 分身会话；输入许可已开启（cage_status.inputAllowed=true）。
- 自动化：tests/computer-use-bench.cjs 通过 mcp-client.cjs 调用真实发布构建（.tmp 试装，后由 release 0.4.0 重新验证）。7 次 observe 取中位/p95；3 次 screenshot 之间停 1.05 s 以绕过 850 ms 冷却；OCR 2 次；时间含 MCP 往返和 JSON 序列化。
- 目标场景：
  1. 记事本 observe 7 次；set_value 插入唯一文本；wait value_contains 验证字段和窗口标题写入。
  2. cage_ui invoke 一个旧 rev / 超界 ref → 期望 CG321。
  3. cage_launch resources 打开 CageUGC 任务管理器；observe 3 次；invoke 刷新（rev+ref）→ 新 state.title=任务管理器、changed=true；从新 state 取关闭按钮 invoke → 窗口关闭；关闭后用旧 rev+ref → 期望 CG321。
  4. 再次打开任务管理器，直接 by-name+returnState:false 调刷新，不先 observe；验证成功且没有 state 字段；observe 后关闭。

## 5. 结果（子会话，1600×900，0.4.0 发布构建）

| 路径 | 中位 | 规模 | 备注 |
| --- | ---: | --- | --- |
| cage_screenshot | 45.6 ms（3 次，29.1–80.0） | JPEG 1600×900，base64 655,008 字符 | 仅截图；捕获有 850 ms 冷却 |
| cage_ocr | 302.8 ms（2 次） | 134 词，JSON 7,584 字符 | 还要等截图冷却 |
| cage_ui observe 记事本 | **28.3 ms**（7 次；首次 103.1，后 6 次 26.5–29.2） | 42 个控件，4,386 字符 | 两次会话中位 26.7 / 28.3 |
| cage_ui set_value 记事本 | **35.6 ms** | 返回新 state | 含 MCP + 快照 |
| cage_ui wait（value_contains） | **32.3 ms** | 实际等待 25 ms | 无需固定睡眠 |
| cage_ui observe 任务管理器 | 144.1 ms（3 次，144.0–192.3） | 110 个控件，10,704 字符 | WPF DataGrid |
| cage_ui invoke 刷新（rev+ref，返回 state） | 190.7 ms | 正确返回 title=任务管理器·CageUGC | 包含动作后的 state |
| cage_ui invoke 关闭（rev+ref） | 53.3 ms | 返回关闭后的状态（记事本） | 关闭立即生效 |
| cage_ui by-name invoke 刷新（returnState:false） | 65.3 ms | 不先 observe，也无 state | 前一次会话 114.3 ms，波动较大 |
| by-name set_value（returnState:false，手工补测） | 43.0 ms | Document 值写入成功，随后 wait 34 ms | 单步直连 |

解读与不要过度声称的地方：

- 记事本这样的普通 Win32 应用：结构化观察中位 28.3 ms，低于研究设定的 50 ms；单步 set_value 35.6 ms。文本量约 4.4 KB 对截图 base64 655 KB，约 1/149。
- WPF 的 TaskManager 窗口有 110 个控件、派生/自绘 DataItem/Custom 多，Windows UIA 的跨进程往返使它到 144.1 ms；未达到 50 ms，但比同一会话的 OCR（302.8 ms）快约 2.1 倍，且结果更准、更小（10.7 KB vs 7.6 KB OCR JSON 但 OCR 无坐标语义；vs 655 KB 截图）。
- 5 个基准断言全部通过：cage_ui 在 tools/list 中；无效 ref 报 CG321；结构化刷新/关闭给出下一状态；关闭后旧 rev 被拒；by-name 无 state 快速路径成功。
- 数值是开发机（RTX 4070 Ti SUPER、51 GB RAM）上的 1600×900 环境，不代表每个普通用户机器；但 UIA 路径不依赖独显或模型。Windows 和 CageUGC 的 UIA provider 性能、应用繁忙程度会造成波动；多次运行里 TaskManager observe 在约 104–144 ms 之间，记事本中位 26.7–28.3 ms。

## 6. 逐轮迭代：测试 → 优化

| 轮次 | 改动 | 观测 | 决定 |
| --- | --- | --- | --- |
| 0 | 0.3.6 像素基线 | screenshot 44–51 ms / OCR 251–323 ms；Capture 850 ms 冷却 | 避免把改善建立在调低安全节流上 |
| 1 | 第一版：CacheRequest 子树快照 + 给每个控件探测 10 个 pattern + 全部性能字段 | 同一 59 控件 WPF 工作台窗口 warm 139–186 ms，冷 208–222 ms；Notepad 约 20–31 ms | 每个控件的 pattern 探测是最大额外成本 |
| 2 | 去掉逐控件 pattern 探测，用 ControlType→actions 提示；仅为 CheckBox/Edit/Slider 这类少量角色按需读 state/value；去掉未用的 AutomationId/ClassName 等缓存字段 | 工作台窗口 75–80 ms（此前 139–186），约 2× 加速 | 采纳。快照结构仍是全树，精度不丢 |
| 3 | 修动作后状态时机：Invoke 返回时新窗口尚未变前台 → 旧 state 标题是工作台。为 invoke/click/expand/collapse 加最多 32 ms 的 8 ms 前台切换检查；然后捕获新前台。return state 比固定 sleep 早。 | 返回的 state 正确切换为 TaskManager；代价在非切窗动作上有 32 ms 等待 |
| 4 | 只在可能打开窗口的动作（invoke/click/expand/collapse）等前台切换；set_value/toggle/select/focus/scroll 不等 | setValue 从 110.3 ms（被误加 32 ms 轮询）回到 38.6 ms | 采纳 |
| 5 | by-name 直查：UIA Name 条件（FindAll）不走全树；无 rev 的 name+role 动作直接找唯一控件。增加 returnState:false | 剖析：Name 条件 2.1 ms，全子树 90–130 ms。by-name set_value(no state) 43.0 ms；by-name 刷新 114.3 ms（刷新本身和 WPF pattern 调用耗时大） | 采纳 by-name 作为独立快路径；全量 observe 仍是主要界面理解方式 |
| 6 | 删除临时 profiling/diag 动作、调试字段，收紧日志与 API 描述 | 编译 0 警告；最终回归见 5 节 | 交付 |

被测试否定或未采纳的想法：

- 不用 CacheRequest、逐次读 live property：112–252 ms，比 CacheRequest 72–133 ms 慢，且中途可能 ElementNotAvailable。放弃。
- 用 ControlType 的 OrCondition 过滤只保留某几类控件：131.8 ms vs 全子树 133.4 ms，无收益；改为保留全树用 role hints。放弃。
- 用 Name 条件查找单个按钮：2.1 ms，有效；但仅适合「已知目标名」的一步快路，不适合作为默认观察。保留为 by-name 动作路径。
- 减掉 AutomationId/KeyboardFocusable 等少量缓存字段：无可测收益；最终仅保留必要字段。
- 不做 UIA 事件订阅（事件可能丢失/线程复杂），用 25 ms wait 轮询代替；实测 value wait 36 ms 可接受。

## 7. 与 Skylark 目标的映射

| Skylark 设计 | 0.4.0 实现 | 状态 |
| --- | --- | --- |
| 感知状态优先、像素兜底 | UIA observe + screenshot/ocr fallback | 已实现 |
| 结构化动作优先 | invoke/toggle/set_value/focus/select/expand/collapse/scroll_into_view；click 兜底 | 已实现 |
| 动作与界面版本绑定 | rev + ref + realtime name/role/rect/enabled check，CG321 | 已实现 |
| 本地规则验证 | cage_ui wait 的 9 种条件 | 已实现 |
| 常驻流式会话 | 未实现（设计上可复用 OpenAI Responses/Realtime、Gemini Live 等，但依赖账号） | 后续 |
| 技能录制回放 | 未实现；本轮只提供单步原语 | 后续 |
| 投机执行、规划层、语音 | 未实现 | 后续 |
| 普通硬件可跑 | 无 GPU、无本地模型、Windows 自带 UIA | 已满足 |

下一步建议：在真实 AI 客户端的系统提示中固定「先 cage_ui.observe，有结构就 cage_ui action；无结构/缺 control 才截图+OCR」的工作流；给常见应用积累 name/role 提示；对 WPF 密集窗口做只采样可操作控件的第二个 observe 模式；再把成功步骤记录为参数化 skill，在模型调用前先试回放。

## 8. 复现与文件

- 实现：src/CageUGC/ComputerUse.cs；注册与 schema：src/CageUGC/Mcp.cs；授权：src/CageUGC/SessionPipe.cs；DesktopTools.WindowSession 改为 internal 供窗口会话校验。
- 自动化：tests/computer-use-bench.cjs（真实 MCP 端到端基准）、tests/mcp-smoke.cjs（新增 cage_ui schema 断言）。
- 原始基准 JSON 与验证摘要留存于本地、不随公开仓库分发；可在已有活动分身且开启 MCP 输入后运行 `node tests/computer-use-bench.cjs <CageUGC.exe> <out.json>` 重新生成。
- 运行 benchmark 前要已有活动 worker 且开启 MCP 输入：cage_input_mode {enabled:true}。脚本会启动 Notepad，cage_launch resources 打开/关闭 CageUGC 任务管理器，并自己清理。
- MCP 示例：

    cage_ui {action:"observe", window:"<工作台窗口>"}
    cage_ui {action:"invoke", rev:34, ref:"e31"}
    cage_ui {action:"set_value", rev:35, ref:"e52", value:"报告.docx"}
    cage_ui {action:"wait", until:"value_contains", name:"搜索", role:"Edit", value:"报告", timeoutMs:800}
    cage_ui {action:"invoke", window:"<窗口>", name:"刷新", role:"Button", returnState:false}
    cage_screenshot {}   // 仅当 role/name 无法覆盖，或需要看自绘图形
