using System.Text.Encodings.Web;
using System.Text.Json;

namespace CageUGC;

// The same catalog powers stdio tools, resources and the local guide. Never
// read a topic from a client-supplied file or resolve a URI over the network.
internal static class AgentGuide
{
    private const string Prefix = "cage://guide/";
    private const string Mime = "application/json";
    private const string Use = "先核实权限和目标。示例中的 $名称、坐标、版本号、文件名和控件内容要用实际观察值替换。按步骤检查 expect，再决定是否继续。effect 标明可能影响，示例不授予操作权限。";
    private const string Result = "先检查 isError 和首个文本块的 JSON。对动作检查 ok 及工具特有的完成字段。收到回执、提交输入或超时都不代表目标达成。结果不明先观察，禁止直接重发。图片和音频在独立内容块。";
    private sealed record Step(string Name, JsonElement Arguments, string Expect, string Effect);
    private sealed record Topic(string Id, string Title, string Summary, string Requires, Step[] Steps);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = 96 };
    private static readonly Lazy<Topic[]> Recipes = new(() =>
    {
        using var input = typeof(AgentGuide).Assembly.GetManifestResourceStream("CageUGC.AgentGuide.json")
            ?? throw new InvalidDataException("缺少内置 MCP 指南。");
        return JsonSerializer.Deserialize<Topic[]>(input, Options) ?? [];
    });

    private static IEnumerable<Topic> Available(Mcp.Tool[] tools)
    {
        var names = tools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        return Recipes.Value.Where(r => r.Steps.All(s => names.Contains(s.Name)));
    }

    private static object TopicIndex(Mcp.Tool[] tools) => new
    {
        use = Use, result = Result,
        topics = Available(tools).Select(t => new { t.Id, t.Title, t.Summary, uri = Prefix + t.Id }),
        hint = "传 topic 取步骤，tool 取当前工具定义，code 取错误恢复建议。"
    };

    private static object? ByTopic(string id, Mcp.Tool[] tools)
    {
        if (id == "index") return TopicIndex(tools);
        var recipe = Available(tools).SingleOrDefault(r => r.Id == id);
        return recipe == null ? null : new { recipe.Id, recipe.Title, recipe.Summary, recipe.Requires, use = Use, recipe.Steps };
    }

    internal static object? Lookup(JsonElement args, Mcp.Tool[] tools)
    {
        var id = Mcp.Str(args, "topic")?.Trim().ToLowerInvariant();
        var tool = Mcp.Str(args, "tool")?.Trim();
        var code = Mcp.Str(args, "code")?.Trim().ToUpperInvariant();
        if (id == null && tool == null && code == null) return null;
        if (new[]{id, tool, code, Mcp.Str(args,"query"), Mcp.Str(args,"category")}.Count(x => x != null) != 1)
            throw Bad("topic、tool 和 code 请单独使用。");
        if (id != null) return ByTopic(id, tools) ?? throw Bad("当前工具集没有这个主题，请查 topic=index。");
        if (code != null)
        {
            if (code.Length != 5 || !code.StartsWith("CG", StringComparison.Ordinal) || !code[2..].All(char.IsAsciiDigit))
                throw Bad("错误编号格式应为 CG 加三位数字。");
            return new { code, recovery = Recovery(code), result = Result };
        }
        var name = McpCatalog.ResolveAlias(tool);
        var declared = tools.SingleOrDefault(t => t.Name == name)
            ?? throw Bad("当前工具集没有这个工具，请按 query 查找。");
        var meta = McpCatalog.ByName[name];
        return new
        {
            declared.Name, meta.Title, meta.Category, meta.Purpose, meta.Aliases, declared.Description,
            declared.InputSchema, declared.Annotations, result = Result,
            topics = Available(tools).Where(t => t.Steps.Any(s => s.Name == name)).Select(t => t.Id)
        };
    }

    internal static object Resources(Mcp.Tool[] tools)
    {
        static object Item(string id, string title, string summary) =>
            new { uri = Prefix + id, name = id, title, description = summary, mimeType = Mime };
        return new { resources = Available(tools).Select(t => Item(t.Id, t.Title, t.Summary))
            .Prepend(Item("index", "CageUGC 操作指南", "当前工具集可用的任务示例与结果判读。")) };
    }

    internal static object? Read(string? uri, Mcp.Tool[] tools)
    {
        if (uri == null || !uri.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var data = ByTopic(uri[Prefix.Length..], tools);
        return data == null ? null : new
        {
            contents = new[] { new { uri, mimeType = Mime, text = JsonSerializer.Serialize(data, Options) } }
        };
    }

    private static CageException Bad(string text) => new("CG113", text);

    // A CG code can cover several causes. Never infer submission or that
    // replay is safe from the code alone. The original message is retained.
    internal static string Recovery(string code) => code switch
    {
        "CG101" or "CG102" or "CG103" or "CG106" or "CG108" or "CG112" =>
            "核对连接、分身会话和工作台。重新连接后重新获取窗口和画面，旧标识不可沿用。",
        "CG104" or "CG105" or "CG111" or "CG207" =>
            "请用户检查 Windows 桌面、权限或系统组件。不要代替用户处理锁屏与系统授权。",
        "CG110" or "CG306" or "CG331" or "CG334" =>
            "可能已有部分操作生效。先检查前台、当前画面和动作回执，避免重复点击或输入。",
        "CG113" or "CG304" or "CG305" or "CG351" =>
            "核对工具定义和错误原文，检查参数类型、范围和动作组合。可试排的队列先用 dryRun。",
        "CG201" or "CG202" or "CG203" or "CG204" or "CG205" or "CG206" =>
            "核对启动项、应用路径和已有窗口。不要重复启动或结束其他会话的进程。",
        "CG210" => "先告知用户原神路径可能不可用。确认后传 gamePathChoice=detected 使用建议主程序，或经用户指定传 launcher。请勿自动重试。",
        "CG212" or "CG213" or "CG214" or "CG215" => "先检查分身窗口和活动日志。仍在启动时请勿重复提交。",
        "CG208" or "CG353" or "CG358" => "检查项目根目录、文件格式和核验依赖。写入前核对目标，保留原文件。",
        "CG301" or "CG311" or "CG330" => "核对观察设置和占用状态。等待在途请求结束或用户交还控制，再重新观察。",
        "CG302" or "CG303" or "CG312" or "CG313" or "CG332" =>
            "重新列出窗口，确认前台、进程、遮挡和完整坐标范围，取得新画面。丢弃旧帧和过期定位。",
        "CG307" or "CG308" => "检查 OCR 组件和语言。先缩小识别区域，再按可用情况选择本地或系统引擎。",
        "CG309" or "CG310" => "停止输入，检查暂停开关和工作台授权。等待用户允许后重新确认前台。",
        "CG320" or "CG321" or "CG322" or "CG323" or "CG324" or "CG325" =>
            "重新观察控件，核对唯一名称、角色、可用状态、rev 和 ref。密码或只读控件不要尝试写入。",
        "CG333" => "用同一连接查实时任务 status。核对 running、editable、stream 和 revision，再决定是否调整。",
        "CG335" or "CG350" or "CG352" or "CG355" =>
            "检查实际页面、条件、区域和已提交步骤。条件未命中时先重新观察，不要重复输入或擅自跳过确认。",
        "CG340" or "CG341" or "CG343" => "核对历史、脚本名和录制状态。不可逆操作不能依赖自动撤销。",
        "CG356" => "关卡校验未通过。查看错误列表并处理问题，禁止重复提交试玩。",
        "CG357" => "检查独立网页状态、网址、page、rev 和可见控件。页面更新后重新观察再操作。",
        "CG360" => "检查断点回执、目标窗口和原计划。若 retryRequired=true，确认上一步能安全重试后再恢复。",
        "CG361" or "CG362" or "CG363" or "CG364" =>
            "检查分身输出设备、授权、协作模式、进程归属和音频流。只读取同一连接的有效 stream。",
        "CG401" or "CG402" => "检查配置内容及允许范围。备份或修复设置前先确认用户意图。",
        "CG580" or "CG581" or "CG582" or "CG583" or "CG584" or "CG585" or "CG586" =>
            "检查组件状态、工程目录和当前编辑器。先读取版本与未保存状态，保留修改，再决定是否继续。",
        "CG587" => "预览取图中断，请点「回到编辑器」恢复源窗口。画面恢复前不要按旧帧标记。",
        "CG588" => "请检查绑定的离线编辑器、完整存档、脚本及转换日志。生成包不等于已导入。提交过的关卡先核实名称，不自动重传。",
        "CG590" or "CG591" or "CG592" or "CG593" =>
            "核对接口授权、请求编号和实际执行结果。外部调用超时或重复时先确认副作用，不要换编号盲目重试。",
        "CG601" or "CG602" or "CG603" => "检查传输范围、源文件大小和正在进行的任务。确认收件箱再决定是否重传。",
        "CG701" or "CG702" or "CG703" or "CG704" or "CG705" =>
            "检查分析组件、用户指定的测试网卡、记录状态和可用容量。不得自行改用其他网卡。",
        "CG801" or "CG802" or "CG803" or "CG804" or "CG805" or "CG806" or "CG807" or "CG810" =>
            "查看协作状态、角色和租约，按当前规则等待或申请授权。不可绕过队列。",
        "CG815" => "先用 cage_doctor 检查相关范围。重读角色、revision 或 ticket；保留用户草稿，别重发申请或未知结果的操作。",
        "CG821" or "CG822" or "CG823" => "重读共享区条目和修订号。合并变更后再提交，保留其他成员的更新。",
        _ => "请按原始消息核实当前状态。仅凭编号无法判断是否已执行，不要自动重试。"
    };
}
