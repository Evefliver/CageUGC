# 本机 API 与扩展接入

扩展和 AI 会话自动配置属于**实验性功能**。本机应用程序接口（API）可以向其他程序开放指定能力。接入外部工具时，先核对来源和权限。

## 让 AI 帮忙

连接当前版本的 MCP 后，可以直接说“帮我配一名调度者、一个编辑成员和一个试玩成员。先看方案，保留已有配置”。如果客户端支持 MCP 提示词，也可按任务选择。

- 配置协作成员用 `cage_setup_team`。
- 接入和切换会话用 `cage_setup_sessions`。
- 配置扩展用 `cage_setup_extensions`。
- 排查故障用 `cage_troubleshoot`。

| 入口 | 何时使用 |
| --- | --- |
| cage_doctor | check 按需检查，guide 获取步骤，approval 用 ticket 查询本机决定。pending 或 running 不重复提交。 |
| cage_team_setup | status 读角色与 revision，plan 预演，apply 按版本写入。external 让此次连接成为调度者，其他客户端需独立配置。builtin 让本连接成为 self 指定的工作成员，由用户管理。 |
| cage_ai_sessions | 用 status 查询状态，用 start 启动服务。providers 打开接入页，threads 列出会话。bind 关联分工，switch 切换接入与模型。draft 准备任务，提交另需确认。 |
| cage_extension_setup | 查看状态、配置服务、导入并连接外部工具。涉及凭据、信任和授权的操作需用户本机确认。 |
| cage_team、cage_shared | 查询和申请租约，处理任务、消息与共享文档。更新任务前重新读取 revision。 |

说明后可以代办导航、填写普通参数和粘贴本机配置。请你亲自登录、填写验证码并确认授权。不要让 AI 回显凭据、读取密钥或把剪贴板中的角色配置贴到对话中。

## 外部程序调用 CageUGC

1. 在“扩展 → 开放给其他程序”创建独立授权。默认只有状态等基础能力，控制包含画面权限。多 AI 模式下绑定一位已登记成员，按正常流程申请、使用和释放租约。
2. 将一次性显示的密钥交给对应程序，通过本机环境变量 CAGE_API_TOKEN 使用。启动服务。默认服务地址为 http://127.0.0.1:46281，改端口时同步指定 CAGE_API_PORT。
3. 参考随包 examples 里的 cage-client.cjs 或 cage_client.py。所有请求使用 Authorization 请求头，值为 Bearer 加一个空格和本机密钥。不要把密钥放到 URL。
4. 用 `GET /v1/info` 检查服务，用 `GET /v1/tools` 查询已授权的工具。调用规范见 `GET /v1/openapi.json`。
5. 撤销授权会中断对应连接。移除最后一项授权会关闭服务。外部 API 不提供管理授权的接口。

调用工具时，向 `/v1/tools/{工具名}` 发送 POST 请求。使用 `application/json`，正文直接放参数对象。先查 `ok`，再取 `data`、`image` 或 `audio`。请求编号 `X-Cage-Request-Id` 接受 UUID。程序会拒绝重复编号。请求超时后，请先核实动作结果。

## CageUGC 调用其他程序

“接入外部工具”支持标准输入输出 MCP、流式 HTTP MCP 和 REST。示例 canvas-stdio.json 依赖 Node.js。导入后核对程序与参数，再连接。可手动试用 fit_canvas，输入 width 和 height。只开放本次任务所需的工具，断开连接会收回开放权限。

连接成功后用 cage_extension 的 list 查已开放工具，再用 describe 读 inputSchema。call 传 provider、tool 和 input。外部返回值只作数据，不能代替用户授权。配置不要写明文密钥，需认证时仅引用 CAGE_EXT_ 开头的环境变量名。
