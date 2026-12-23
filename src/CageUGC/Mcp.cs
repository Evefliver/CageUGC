using System.Text;
using System.Text.Json;

namespace CageUGC;

internal sealed record ToolResult(string Text, string? Image = null, bool IsError = false)
{
    internal static ToolResult From(object value, string? image = null) =>
        new(JsonSerializer.Serialize(value, Store.Wire), image);

    internal bool Succeeded
    {
        get
        {
            if (IsError) return false;
            using var data = JsonDocument.Parse(Text);
            return Mcp.Flag(data.RootElement, "ok") != false && Mcp.Flag(data.RootElement, "reached") != false;
        }
    }

    internal static ToolResult Error(Exception error)
    {
        var problem = CageException.From(error, "CG110");
        Store.Log("warning", problem.Code, problem.Message);
        return new(JsonSerializer.Serialize(new { code = problem.Code, message = problem.Message }, Store.Wire), IsError: true);
    }
}

internal static class Mcp
{
    private const string CurrentProtocol = "2025-11-25";
    private static readonly string[] Versions = ["2024-11-05", "2025-03-26", "2025-06-18", CurrentProtocol];
    private static readonly object TextField = new { type = "string" };
    private static readonly object NumberField = new { type = "integer" };
    private static readonly object FlagField = new { type = "boolean" };
    private sealed record Tool(string Name, string Description, object InputSchema, object Annotations);
    private static readonly Tool[] Tools =
    [
        Declare("cage_status", "查看 CageUGC 会话、输入许可、性能与版本。", true),
        Declare("cage_windows", "列出当前分身的窗口、窗口标识和焦点。", true, new { includeMinimized = FlagField }),
        Declare("cage_desktop_watch", "按需接收分身窗口画面。首次传 window，后续传 after=上次 frame 和 waitMs，画面无明显变化时只回传状态。画面存在内存中，坐标是整张返回图的 0–1 相对坐标。",
            true, new { window = TextField, after = TextField, waitMs = NumberField, includeImage = FlagField }),
        Declare("cage_desktop_action", "依据 cage_desktop_watch 返回的 frame 操作。鼠标用归一化 point，键盘用 value，滚轮另传 delta。执行前复查窗口和画面，旧帧返回 CG332 与重新观察入口。",
            false, new { frame = TextField, action = new { type = "string", @enum = new[] { "click", "scroll", "move", "key", "text" } },
                point = new { type = "array", items = new { type = "number", minimum = 0, maximum = 1 }, minItems = 2, maxItems = 2 },
                value = TextField, delta = NumberField }, "frame", "action"),
        Declare("cage_ui", "结构化 Computer Use（优先于像素循环）：observe 读取当前窗口的 UI Automation 控件树，返回 rev、ref、role、name、value、state、bounds（actions 为按控件类型给出的动作提示）；用 rev+ref 或 name+role 调 invoke/toggle/set_value/focus/select/expand/collapse/scroll_into_view/click。动作会先核对控件是否仍同名、可见、同位置，失效返回 CG321。默认成功后返回新快照 state；returnState:false 只回执更快。wait 用本地条件（exists/gone/enabled/disabled/focused/value_equals/value_contains/title_contains/changed）代替固定等待。只读 observe/wait 不需要键鼠许可，动作需要。像素/自绘界面回退 cage_screenshot、cage_ocr、cage_input。", false,
            new { action = new { type = "string", @enum = new[] { "observe", "invoke", "toggle", "set_value", "focus", "select", "expand", "collapse", "scroll_into_view", "click", "wait" } },
                window = TextField, rev = NumberField, @ref = TextField, name = TextField, role = TextField, process = TextField,
                value = new { type = new[] { "string", "number" } }, timeoutMs = NumberField, returnState = FlagField,
                until = new { type = "string", @enum = new[] { "exists", "gone", "enabled", "disabled", "focused", "value_equals", "value_contains", "title_contains", "changed" } } }, "action"),

        Declare("cage_apps", "列出工作台启动项。", true),
        Declare("cage_launch", "在分身内提交预设启动项。project 需提供 cage_apps 返回的 index。", false,
            new { app = new { type = "string", @enum = new[] { "game", "browser", "files", "resources", "notepad", "project" } },
                index = NumberField }, "app"),
        Declare("cage_screenshot", "按需截取分身主屏或指定的前台窗口。返回 JPEG 和物理坐标。", false,
            new { window = TextField, save = FlagField }),
        Declare("cage_ocr", "识别分身画面中的文本，并返回识别图坐标与到分身坐标的映射。可选 region=[x,y,w,h]（相对 0..1）裁切识别，明显提速并提高精度。", true,
            new { window = TextField, region = new { type = "array", items = new { type = "number" }, minItems = 4, maxItems = 4 } }),
        Declare("cage_window_view", "查看窗口几何/前台/遮挡状态（BetterUGC 风格）。window 为 cage_windows 返回的标识。", true, new { window = TextField }, "window"),
        Declare("cage_window_capture", "窗口捕获（BetterUGC/WGC）：截取指定窗口自己的内容，不要求窗口在前台，也能处理被遮挡窗口。返回窗口级坐标与 backend/occluded 字段；失败回退 WM_PRINT/桌面。", true, new { window = TextField, save = FlagField }, "window"),
        Declare("cage_tool_catalog", "工具目录：返回全部 MCP 工具的规范名 cage_*、中文标题、分类、别名与用途。可用 category（如 页面状态与流程/原神（千星奇域）/窗口与画面）或 query 过滤。", true, new { category = TextField, query = TextField }),
        Declare("cage_anchor_save", "保存页面锚点：把 window 的 region=[x,y,w,h]（相对 0..1）存为 name；用于约 6–15ms 像素级页面识别（不依赖 OCR/模型）。可选 threshold 默认 0.88。", false, new { window = TextField, name = TextField, region = new { type = "array", items = new { type = "number" }, minItems = 4, maxItems = 4 }, threshold = new { type = "number" } }, "window", "name", "region"),
        Declare("cage_anchor_list", "列出已保存的页面锚点（名称、窗口标题、相对区域、阈值、创建时间）。", true),
        Declare("cage_anchor_delete", "删除一个已保存的页面锚点。", false, new { name = TextField }, "name"),
        Declare("cage_page_state", "快速页面状态识别：以锚点匹配 window（或按 process/title 找窗口），返回 page、score、matched 与全部锚点分数。无锚点时 anchorCount=0。", true, new { window = TextField, process = TextField, title = TextField }),
        Declare("cage_page_wait", "等待页面：轮询锚点直到 anchors 中任意一个命中（或任意锚点）并返回 waitedMs/state；超时返回 ok=false, timedOut=true。", true, new { window = TextField, process = TextField, title = TextField, anchors = new { type = "array", items = TextField }, timeoutMs = NumberField }),
        Declare("cage_flow_run", "运行步骤流程。支持 focus/focusWindow/key/text/click(point)/clickAnchor/ocrClick/scroll/sleep/waitAnchor/waitPage/assertPage/capture/pageState/ui。ui 步骤用 {action:'ui',ui:{action:'invoke',name:'…',role:'Button'}}，等待可用 action:'wait'。每步回执含耗时；失败返回 failedAt 和复查工具。", false, new { window = TextField, process = TextField, title = TextField, steps = new { type = "array", items = new { type = "object" }, minItems = 1, maxItems = 100 } }, "steps"),
        Declare("cage_workflow_list", "列出内置与 Data/Workflows/*.json 的自定义工作流（名称、标题、说明、步骤数、目标窗口）。", true),
        Declare("cage_workflow_run", "运行命名工作流（cage_workflow_list）。可传 window 覆盖目标窗口。genshin.editor 支持 archiveName。", false, new { name = TextField, window = TextField, process = TextField, title = TextField, archiveName = TextField }, "name"),
        Declare("cage_genshin_state", "按随包及本地锚点识别原神当前页面，返回候选、置信度和抓图后端。", true, new { window = TextField }),
        Declare("cage_genshin_open", "从已识别的原神页面继续导航并验证终点。进入本地列表首张存档前可用 archiveName 核对标题。save_exit 明确保存并退出回世界。失败返回当前页、已提交步骤和复查工具。", false,
            new { page = new { type = "string", @enum = GenshinNavigation.Pages }, window = TextField, archiveName = TextField }, "page"),
        Declare("cage_miliastra_state", "千星奇域离线编辑器页面状态：按锚点识别 BetterUGC 窗口当前页面。", true, new { window = TextField }),
        Declare("cage_miliastra_open", "离线编辑器页面导航：page = focus | classic_archives | main_editor | sandbox | resources。", false, new { page = new { type = "string", @enum = new[] { "focus", "classic_archives", "main_editor", "sandbox", "resources" } }, window = TextField }, "page"),
        Declare("cage_history", "操作历史与回退。list 查看最近动作；undo 回退最近一步可逆 cage_ui 编辑；redo 重做；clear 清空。只对 set_value/toggle/expand/collapse 提供自动回退，其余请用应用内撤销。", false, new { action = TextField, limit = NumberField }),
        Declare("cage_record", "操作录制与学习。start/stop 录制成功调用为可复用脚本；learn 从最近历史学习；list、delete、cancel、status。cage_record/cage_history/cage_script 自身不录入。", false, new { action = TextField, name = TextField, description = TextField, last = NumberField, overwrite = FlagField }),
        Declare("cage_script", "list 查看基础操作、千星奇域研究和录制脚本及参数；run 传 name；delete 删除录制脚本。", false,
            new { action = TextField, name = TextField, title = TextField, text = TextField, mode = TextField, timeoutMs = NumberField,
                window = TextField, save = FlagField, archiveName = TextField, gil = TextField, expected = TextField,
                region = new { type = "array", items = new { type = "number" }, minItems = 4, maxItems = 4 } }),
        Declare("cage_input", "向当前聚焦的分身窗口发送按键、文本、移动、单击或滚轮。key 支持 Ctrl+Shift+S 等组合键。坐标为分身物理像素。", false,
            new { window = TextField, action = new { type = "string", @enum = new[] { "key", "text", "click", "move", "scroll" } },
                value = TextField, x = NumberField, y = NumberField, delta = NumberField }, "window", "action"),
        Declare("cage_ugc_assets", "枚举 CageUGC 项目目录内的 GIL、GIA、Lua、JSON 或 TypeScript 资产。", true),
        Declare("cage_ugc_inspect", "只读查看项目文件元数据，小型 JSON 同时返回顶层键。", true,
            new { path = TextField }, "path"),
        Declare("cage_connection", "检查或控制 CageUGC 连接。prepare 复用或启动分身工作台，等候真实 MCP 回执，并返回输入许可状态。", false,
            new { action = new { type = "string", @enum = new[] { "status", "prepare", "connect", "disconnect", "workspace", "migrate", "watch", "control" } } }, "action"),
        Declare("cage_settings", "读取 CageUGC 设置。", true),
        Declare("cage_settings_set", "更新分辨率、声音、性能采样、OCR、专用浏览器代理、抓包过滤或自动最小化开关。", false,
            new { displayWidth = NumberField, audio = FlagField, sampleSeconds = NumberField, pressurePercent = NumberField,
                ocrWidth = NumberField, ocrLanguage = TextField, browserProxy = TextField, captureFilter = TextField,
                autoMinimizeOnOperation = FlagField }),
        Declare("cage_repair_settings", "恢复损坏的 CageUGC 设置并保留原文件。", false),
        Declare("cage_input_mode", "切换 MCP 键鼠开关。开启取决于工作台预授权。", false, new { enabled = FlagField }, "enabled"),
        Declare("cage_diagnostics", "检查 CageUGC 配置、组件与运行状态。", true),
        Declare("cage_logs", "读取最近的 CageUGC 结构化日志。", true),
        Declare("cage_runtimes", "检测已安装的运行库与常用工具。", true),
        Declare("cage_transfer_list", "列出主桌面与分身专用收件箱。", true),
        Declare("cage_transfer", "将分身收件箱里的文件复制进 UGC 项目，或将项目根目录中的文件发给主桌面。保留同名文件。", false,
            new { direction = new { type = "string", @enum = new[] { "receive", "send" } }, file = TextField }, "direction", "file"),
        Declare("cage_network", "查看当前会话的 TCP/UDP 套接字与本机网卡、网关、DNS。", true),
        Declare("cage_network_interfaces", "枚举已安装 Npcap 可用的网卡。", true),
        Declare("cage_capture_start", "在用户预设的专用测试网卡上启动有时长和大小上限的抓包。", false,
            new { seconds = NumberField }, "seconds"),
        Declare("cage_capture_status", "查看正在进行的抓包和已保存记录。", true),
        Declare("cage_capture_analyze", "分析抓包目录或分身收件箱中的文件。支持 TShark 显示过滤。", true,
            new { file = TextField, filter = TextField, inbox = FlagField }, "file"),
        Declare("cage_capture_open", "在分身内用 Wireshark 打开指定抓包记录。", false,
            new { file = TextField, inbox = FlagField }, "file"),
        Declare("cage_team", "查看在线角色和租期规则，选择规则申请租约。调度者可审定租约或保存规则。", false,
            new { action = new { type = "string", @enum = new[] { "status", "request", "grant", "deny", "release", "revoke", "renew", "cancel", "save_rule" } },
                request = TextField, seconds = NumberField, reason = TextField, rule = TextField, priority = NumberField,
                defaultSeconds = NumberField, maxSeconds = NumberField, maxTotalSeconds = NumberField }),
        Declare("cage_shared", "使用独立共享工作区。write 需要上次读取的 revision，新文档用 0；poll 使用 after 游标。", false,
            new { action = new { type = "string", @enum = new[] { "list", "read", "write", "post", "poll" } },
                key = TextField, revision = NumberField, text = TextField, to = TextField, kind = TextField, after = NumberField }, "action"),
        Declare("cage_shared_file", "在独立共享区的 Files 和配置的 UGC 项目根目录之间复制文件，或查看小型文本材料。", false,
            new { action = new { type = "string", @enum = new[] { "publish", "receive", "inspect" } }, file = TextField }, "action", "file"),
        Declare("cage_guard", "查看会话保护与暂停状态。", true),
        Declare("cage_startup", "查看分身启动保护清单、登记匹配及本次启动处理结果。", true),
        Declare("cage_window_layout", "把当前分身前台窗口整理到工作区以内。可传 cage_windows 的 window 标识。", false,
            new { action = TextField, window = TextField }),
        Declare("cage_window_switch", "请求 Windows 激活分身中的指定窗口，并返回焦点是否切换成功。", false,
            new { window = TextField }, "window"),
        Declare("cage_assistant", "程序内置任务执行器。用‘然后’连接最多三个受支持任务，例如‘检查会话然后查找 UGC’。", false,
            new { task = TextField }, "task")
    ];

    private static Tool Declare(string name, string description, bool readOnly, object? fields = null, params string[] required)
        => new(name, description, new { type = "object", properties = fields ?? new { }, required, additionalProperties = false },
            new { readOnlyHint = readOnly, destructiveHint = false, openWorldHint = name is "cage_launch" or "cage_input", title = McpCatalog.TitleOf(name), cageCategory = McpCatalog.CategoryOf(name) });

    internal static string? Str(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    internal static int? Num(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var field) &&
        field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out int value) ? value : null;

    internal static bool? Flag(JsonElement node, string name) =>
        Member(node, name).ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    internal static double? Dbl(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number ? field.GetDouble() : null;

    internal static string[] StringArray(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Array
            ? field.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToArray() : [];

    internal static double[]? DoubleArray(JsonElement node, string name)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.Array) return null;
        var values = field.EnumerateArray().Select(v => v.GetDouble()).ToArray();
        return values.Length is 4 or 2 ? values : null;
    }

    internal static JsonElement Arguments(JsonElement node) => Member(node, "arguments");

    private static JsonElement Member(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var field) ? field : default;

    internal static async Task<int> Run(int? session)
    {
        using var read = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var write = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        using var stop = new CancellationTokenSource();
        using var outbound = new SemaphoreSlim(1);
        using var orderedTools = new SemaphoreSlim(1);
        CageActor actor = CageActor.FromEnvironment();
        var running = new Dictionary<string, CancellationTokenSource>();
        var jobs = new List<Task>();
        Task? presence = null;
        bool initialized = false;

        async Task Send(object packet)
        {
            await outbound.WaitAsync();
            try { await write.WriteLineAsync(JsonSerializer.Serialize(packet, Store.Wire)); }
            finally { outbound.Release(); }
        }

        async Task Execute(string name, JsonElement parameters, JsonElement callId, CancellationTokenSource lifetime)
        {
            bool ordered = name != "cage_desktop_watch";
            bool acquired = false;
            CancellationToken token = lifetime.Token;
            try
            {
                if (ordered)
                {
                    await orderedTools.WaitAsync(token);
                    acquired = true;
                }
                ToolResult result;
                try
                {
                    result = name == "cage_assistant"
                        ? await BuiltInAssistant.Run(Str(Arguments(parameters), "task"), call => Route(session, actor, call, token))
                        : await Route(session, actor, parameters, token);
                }
                catch (Exception error) when (error is not OperationCanceledException) { result = ToolResult.Error(error); }
                if (acquired) { orderedTools.Release(); acquired = false; }
                token.ThrowIfCancellationRequested();
                List<object> content = [new { type = "text", text = result.Text }];
                if (result.Image is { Length: > 0 } image)
                    content.Add(new { type = "image", data = image, mimeType = "image/jpeg" });
                await Send(Reply(callId, new { content, result.IsError }));
            }
            catch (OperationCanceledException)
            {
                if (!stop.IsCancellationRequested) await Send(Error(callId, -32800, "Request cancelled"));
            }
            catch (IOException) { await stop.CancelAsync(); }
            finally
            {
                if (acquired) orderedTools.Release();
                lock (running) running.Remove(callId.GetRawText());
                lifetime.Dispose();
            }
        }

        while (await read.ReadLineAsync() is { } line)
        {
            object packet;
            object? id = null;
            try
            {
                if (line.Length > DeskProtocol.RequestLimit - 2048) throw new JsonException("Request too large");
                using var request = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 20 });
                var root = request.RootElement;
                string? method = Str(root, "method");
                var requestId = Member(root, "id");
                if (requestId.ValueKind is JsonValueKind.String or JsonValueKind.Number) id = requestId.Clone();
                if (Str(root, "jsonrpc") != "2.0" || method is null)
                    packet = Error(id, -32600, "Invalid request");
                else if (requestId.ValueKind == JsonValueKind.Undefined)
                {
                    if (method == "notifications/cancelled")
                    {
                        var cancelled = Member(Member(root, "params"), "requestId");
                        lock (running)
                            if (cancelled.ValueKind is JsonValueKind.Number or JsonValueKind.String &&
                                running.TryGetValue(cancelled.GetRawText(), out var lifetime)) lifetime.Cancel();
                    }
                    continue;
                }
                else if (id is null) packet = Error(null, -32600, "Invalid request id");
                else
                {
                    var parameters = Member(root, "params");
                    switch (method)
                    {
                        case "initialize":
                            var version = Str(parameters, "protocolVersion");
                            if (version is null) { packet = Error(id, -32602, "Missing protocolVersion"); break; }
                            initialized = true;
                            if (actor.Role is "worker" or "coordinator") presence ??= KeepPresence(session, actor, stop.Token);
                            packet = Reply(id, new { protocolVersion = Versions.Contains(version) ? version : CurrentProtocol,
                                capabilities = new { tools = new { } },
                                serverInfo = new { name = "CageUGC", version = Program.Version } });
                            break;
                        case "ping": packet = Reply(id, new { }); break;
                        case "tools/list" when initialized: packet = Reply(id, new { tools = Tools }); break;
                        case "tools/call" when initialized:
                            string? name = Str(parameters, "name");
                            name = McpCatalog.ResolveAlias(name);
                            if (!Tools.Any(tool => tool.Name == name))
                            { packet = Error(id, -32602, "Unknown tool"); break; }
                            CancellationTokenSource scope;
                            lock (running)
                            {
                                if (running.Count >= 16 || running.ContainsKey(requestId.GetRawText()))
                                { packet = Error(id, -32000, "Too many requests or duplicate request id"); break; }
                                scope = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                                running.Add(requestId.GetRawText(), scope);
                            }
                            jobs.RemoveAll(job => job.IsCompletedSuccessfully);
                            jobs.Add(Execute(name, parameters.Clone(), requestId.Clone(), scope));
                            continue;
                        default: packet = Error(id, -32601, "Method unavailable"); break;
                    }
                }
            }
            catch (JsonException) { packet = Error(id, -32700, "Parse error"); }
            await Send(packet);
        }
        await stop.CancelAsync();
        await Task.WhenAll(jobs);
        if (presence is not null) await presence;
        return 0;
    }

    internal static Task<ToolResult> Route(int? session, CageActor actor, JsonElement parameters, CancellationToken stop = default)
    {
        string name = McpCatalog.ResolveAlias(Str(parameters, "name"));
        if (name == "cage_tool_catalog")
            return Task.FromResult(ToolResult.From(McpCatalog.Describe(Arguments(parameters), Tools.Cast<object>().ToArray())));
        if (name == "cage_workflow_list") return Task.FromResult(ToolResult.From(Flows.ListWorkflows()));
        bool hostAction = name is "cage_settings" or "cage_settings_set" or "cage_repair_settings" or
            "cage_logs" or "cage_diagnostics" or "cage_runtimes" or "cage_transfer_list" or "cage_shared" or "cage_shared_file" or "cage_guard" ||
            name == "cage_script" && (Str(Arguments(parameters), "action") is null or "list" ||
                ResearchScripts.Find(Str(Arguments(parameters), "name")) is not null);
        if (name == "cage_connection" || (hostAction && session is null && !Sessions.IsWorkSession(Sessions.Current)))
            return SessionPipe.Request(Sessions.Current, parameters, viewer: true, actor, stop);
        int target = session ?? (Sessions.IsWorkSession(Sessions.Current) ? Sessions.Current :
            Sessions.Child() ?? throw new CageException("CG112", "尚无可用的本机分身。请打开 CageUGC。"));
        return SessionPipe.Request(target, parameters, actor: actor, cancellation: stop);
    }

    private static async Task KeepPresence(int? session, CageActor actor, CancellationToken stop)
    {
        try
        {
            using var tick = new PeriodicTimer(TimeSpan.FromSeconds(4));
            var request = BuiltInAssistant.Tool("cage_team", new { action = "status" });
            do
            {
                try { await Route(session, actor, request, stop).ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or JsonException or CageException) { }
            } while (await tick.WaitForNextTickAsync(stop).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private static object Reply(object id, object result) => new { jsonrpc = "2.0", id, result };
    private static object Error(object? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };

    internal static async Task<ToolResult> Call(JsonElement request, Settings settings, bool inputAllowed,
        Sample? sample, CancellationToken stop)
    {
        string observedName = McpCatalog.ResolveAlias(Str(request, "name"));
        var observedArgs = Member(request, "arguments");
        bool previous = AutomationJournal.DirectUiCall.Value;
        AutomationJournal.DirectUiCall.Value = observedName == "cage_ui";
        try
        {
            var outcome = await CallCore(request, settings, inputAllowed, sample, stop).ConfigureAwait(false);
            AutomationJournal.Observe(observedName, observedArgs, outcome.Succeeded);
            return outcome;
        }
        catch
        {
            AutomationJournal.Observe(observedName, observedArgs, false);
            throw;
        }
        finally { AutomationJournal.DirectUiCall.Value = previous; }
    }

    internal static async Task<ToolResult> CallCore(JsonElement request, Settings settings, bool inputAllowed,
        Sample? sample, CancellationToken stop)
    {
        string? name = Str(request, "name");
        name = McpCatalog.ResolveAlias(name);
        var args = Member(request, "arguments");
        if (args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined))
            throw new CageException("CG113", "MCP arguments 必须是对象。");
        string? window = Str(args, "window");
        bool pressure = sample?.Pressure == true;
        switch (name)
        {
            case "cage_status":
                CageException? desktopError = null;
                try { Sessions.RequireInteractive(); }
                catch (CageException error) { desktopError = error; }
                return ToolResult.From(new { session = Sessions.Current, active = Sessions.IsActive(Sessions.Current),
                    desktopReady = desktopError is null,
                    desktopError = desktopError is null ? null : new { desktopError.Code, desktopError.Message },
                    inputAllowed = inputAllowed && !DesktopProtection.Paused, screen = DesktopTools.ScreenSize(), sample, version = Program.Version });
            case "cage_windows": return ToolResult.From(DesktopTools.Windows(Flag(args, "includeMinimized") == true));
            case "cage_desktop_watch": return await DesktopFrames.Watch(args, stop);
            case "cage_desktop_action": return await DesktopFrames.Act(args, inputAllowed, stop);
            case "cage_window_switch": return ToolResult.From(await DesktopTools.SwitchWindow(window, stop));
            case "cage_startup": return ToolResult.From(StartupGuard.Status(settings));
            case "cage_window_layout": return ToolResult.From(await DesktopTools.FitWindow(window, Str(args, "action"), stop));
            case "cage_apps":
                return ToolResult.From(new { apps = new[] { "game", "browser", "files", "resources", "notepad" },
                    projects = settings.Apps.Select((app, index) => new { app = "project", index, app.Name }) });
            case "cage_launch": return ToolResult.From(Workspace.Launch(settings, Str(args, "app") ?? "", Num(args, "index") ?? -1));
            case "cage_screenshot":
                var (frame, image) = await DesktopTools.Capture(window, pressure ? 960 : settings.OcrWidth, pressure,
                    true, Flag(args, "save") == true, stop);
                return ToolResult.From(frame, image);
            case "cage_ocr": return ToolResult.From(await DesktopTools.Recognize(window, settings, pressure, stop, DoubleArray(args, "region")));
            case "cage_window_view": return ToolResult.From(await WindowCapture.View(window));
            case "cage_window_capture":
                var (windowData, windowImage) = await WindowCapture.Capture(window, settings.OcrWidth, true, Flag(args, "save") == true, stop);
                return ToolResult.From(windowData, windowImage);
            case "cage_input":
                if (!inputAllowed) throw new CageException("CG309", "分身工作台的 MCP 键鼠权限为关闭。");
                return ToolResult.From(DesktopTools.Input(window ?? "", Str(args, "action") ?? "", Str(args, "value"),
                    Num(args, "x"), Num(args, "y"), Num(args, "delta")));
            case "cage_ui": return ToolResult.From(await Task.Run(() => ComputerUse.Handle(args, inputAllowed, stop), stop));
            case "cage_history": return await AutomationJournal.History(args, inputAllowed, stop);
            case "cage_record": return await AutomationJournal.Record(args, settings, stop);
            case "cage_script": return await AutomationJournal.Script(args, settings, inputAllowed, sample, stop);
            case "cage_tool_catalog": return ToolResult.From(McpCatalog.Describe(args, Tools.Cast<object>().ToArray()));
            case "cage_anchor_save":
            {
                string anchorWindow = Flows.ResolveWindow(args);
                string anchorName = Str(args, "name") ?? throw new CageException("CG350", "cage_anchor_save 需要 name。");
                double[] region = DoubleArray(args, "region") ?? throw new CageException("CG350", "cage_anchor_save 需要 region=[x,y,w,h]（相对 0..1）。");
                return ToolResult.From(await Anchors.Save(anchorWindow, anchorName, region, Dbl(args, "threshold"), stop));
            }
            case "cage_anchor_list": return ToolResult.From(Anchors.List());
            case "cage_anchor_delete": return ToolResult.From(new { ok = Anchors.Delete(Str(args, "name") ?? ""), name = Str(args, "name") });
            case "cage_page_state": return ToolResult.From(await Anchors.PageState(Flows.ResolveWindow(args), stop));
            case "cage_page_wait":
            {
                string[] names = StringArray(args, "anchors");
                return ToolResult.From(await Anchors.Wait(Flows.ResolveWindow(args), names, Num(args, "timeoutMs") ?? 8000, stop));
            }
            case "cage_flow_run": return await Flows.RunFlow(args, settings, inputAllowed, stop);
            case "cage_workflow_list": return ToolResult.From(Flows.ListWorkflows());
            case "cage_workflow_run":
                return await Flows.RunWorkflow(Str(args, "name") ?? throw new CageException("CG351", "cage_workflow_run 需要 name。"), args, settings, inputAllowed, stop);
            case "cage_genshin_state": return await Flows.GameState("genshin", args, stop);
            case "cage_genshin_open": return await Flows.GameOpen("genshin", args, settings, inputAllowed, stop);
            case "cage_miliastra_state": return await Flows.GameState("miliastra", args, stop);
            case "cage_miliastra_open": return await Flows.GameOpen("miliastra", args, settings, inputAllowed, stop);
            case "cage_ugc_assets": return ToolResult.From(Workspace.ListAssets(settings));
            case "cage_ugc_inspect": return ToolResult.From(Workspace.InspectAsset(settings, Str(args, "path") ?? ""));
            case "cage_settings": return ToolResult.From(settings);
            case "cage_diagnostics": return ToolResult.From(new { session = Sessions.Current,
                active = Sessions.IsActive(Sessions.Current), settings = Store.Load().Problem ?? "ok",
                ocrAvailable = File.Exists(Path.Combine(AppContext.BaseDirectory, "CageUGC.Ocr.exe")),
                browser = Workspace.Browser(settings), dumpcap = NetworkTools.Find(settings, "dumpcap"),
                tshark = NetworkTools.Find(settings, "tshark"), game = Workspace.Game(settings),
                version = Program.Version, data = Store.Root, research = ResearchScripts.Status(settings) });
            case "cage_logs": return ToolResult.From(Store.RecentLogs());
            case "cage_runtimes": return ToolResult.From(RuntimeInventory.Read(settings));
            case "cage_transfer_list": return ToolResult.From(Exchange.Inventory());
            case "cage_transfer":
                return ToolResult.From(await Exchange.ForMcp(settings, Str(args, "direction") ?? "", Str(args, "file") ?? "", stop));
            case "cage_network": return ToolResult.From(NetworkTools.Snapshot());
            case "cage_network_interfaces": return ToolResult.From(await NetworkTools.Interfaces(settings, stop));
            case "cage_capture_start": return ToolResult.From(await NetworkTools.StartCapture(settings, Num(args, "seconds") ?? 0, stop));
            case "cage_capture_status": return ToolResult.From(NetworkTools.Status());
            case "cage_capture_analyze":
                return ToolResult.From(await NetworkTools.Analyze(settings, CapturePath(args), Str(args, "filter") ?? "", stop));
            case "cage_capture_open": return ToolResult.From(NetworkTools.OpenAnalyzer(settings, CapturePath(args)));
            default: throw new CageException("CG113", "不支持的 MCP 工具。");
        }
    }

    private static string CapturePath(JsonElement args) => Exchange.FileIn(
        Flag(args, "inbox") == true ? Exchange.Box(true) : NetworkTools.Folder, Str(args, "file") ?? "");
}
