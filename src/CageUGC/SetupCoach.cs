using System.Text.Json;

namespace CageUGC;

// Plain-language instructions are available over prompts/get, guide resources
// and in the result of a setup call. No client-side prompt support is required.
internal static class SetupCoach
{
    internal const string Team="cage_team_setup",Ai="cage_ai_sessions",Extensions="cage_extension_setup",Doctor="cage_doctor";
    internal const string Studio="cage_studio";
    internal const string Lens="cage_simulator_view",Maintenance="cage_maintenance",Mas="cage_auto_mas",Editor="cage_betterugc";
    internal static bool Handles(string name)=>name is Studio or Team or Ai or Extensions or Doctor or Lens or Maintenance or Mas or Editor;
    internal const string ManualSteps="能直接用工具完成的步骤由你执行，完成后回读核实。遇到界面步骤，先说清要操作哪个窗口、会发生什么。已有电脑操作授权时可代为导航、填非敏感内容、粘贴本机配置。没有此能力就只教用户眼前这一步。登录、验证码、信任决定和授权确认交给用户本人，不向聊天索取凭据，不读取或回显密钥。";
    internal const string Help="用户要配置协作、会话或扩展时，先调 cage_doctor 按 scope 查现状，再用对应 setup 工具或 cage_ai_sessions。需要示例用 cage_tool_catalog 查 team_setup、ai_sessions、extension_setup、doctor。";
    internal const string Profiles="在目标 AI 客户端的 MCP 设置中粘贴本机复制的配置，每个角色使用独立连接。重新连接后查 cage_team 的 status 验证在线成员。多 AI 成员还要申请租约。不要把配置粘到聊天。";
    internal const string Access="请用户在 CageUGC 窗口核对程序和权限。生成后只在本机显示一次密钥，填入目标程序的 CAGE_API_TOKEN，勿写入对话。再启动 API，用该程序查询 /v1/tools 验证。";
    internal const string Approval="已提交本机确认，请简短说明用途，等用户决定。用 cage_doctor 的 approval 操作带 ticket 核对状态，看到 pending 或 running 时不要重复提交。";
    internal static string Advice(string topic)=>topic switch
    {
        "team"=>"先看 cage_team_setup 的 status 和 plan。需要你调度时选 external 并添加分工明确的成员，拿最新 revision 调 apply。分别复制配置给对应客户端，回读成员和租约，建任务后再分配。只想并用多个会话时不用打开多 AI 租约。",
        "ai"=>"先查 cage_ai_sessions 的 status。按需求启动本地会话服务，打开接入管理，由用户完成供应商登录。按 threads 回读的会话编号绑定成员、选择模型。先形成草稿，核对收件会话，只有明确要求时才提交。绑定不会更改 MCP 身份。",
        "extensions"=>"先用 cage_extension_setup 的 status 分清方向。外部程序使用 Cage 时只开放需要的权限，创建授权后启动本机 API。Cage 使用外部程序时先检查或导入配置，再连接，最后逐项开放。用 cage_extension 的 list 和 describe 验证，不调用有实际影响的工具做测试。",
        "simulator"=>"先在 cage_doctor 里查 simulator。组件缺失或校验不通过时，打开「工作台 › 2D 模拟器 › 组件与更新」。若已打开工程，先另存，升级后下次启动才切换。只在确实需要时回退。",
        _=>"用 cage_doctor 检查对应范围，先看 findings 和 next。区分未安装的可选功能、未连接和故障。修复前说明影响，完成后只复查相应范围；不要自动清空数据、注销分身或重复提交未知结果的命令。"
    };
    private static readonly (string Name,string Kind,string Label)[] Coaching=
    [
        ("cage_setup_team","team","按任务分工配置多 AI 协作"),
        ("cage_setup_sessions","ai","接入和切换本机 AI 会话"),
        ("cage_setup_extensions","extensions","配置本机 API 或接入外部工具"),
        ("cage_troubleshoot","desktop","检查并解释 CageUGC 的运行问题")
    ];
    internal static object Prompts()=>new{prompts=Coaching.Select(x=>new{name=x.Name,description=x.Label,
        arguments=new[]{new{name="goal",description="你的目标或遇到的现象，不填密钥。",required=false}}})};
    internal static object? Prompt(JsonElement request)
    {
        var entry=Coaching.FirstOrDefault(x=>x.Name==Mcp.Str(request,"name"));
        if(entry.Name==null)return null;
        var goal=Mcp.Str(Mcp.Arguments(request),"goal");
        if(goal is {Length:>1500})return null;
        string text=entry.Label+"。\n"+Advice(entry.Kind)+"\n"+ManualSteps+
            (string.IsNullOrWhiteSpace(goal)?"":"\n用户需求\n"+goal);
        return new{description=entry.Label,messages=new[]{new{role="user",content=new{type="text",text}}}};
    }

    internal static CageException Bad(string message)=>new("CG815",message);
    internal static string Need(JsonElement a,string field,int max=180)
    {
        string? value=Mcp.Str(a,field)?.Trim();
        if(string.IsNullOrEmpty(value)||value.Length>max||value.Any(char.IsControl))throw Bad($"请提供有效的 {field}。");
        return value;
    }
    internal static int Number(JsonElement a,string field)=>Mcp.Num(a,field)??throw Bad("缺少整数 "+field+"。");
    internal static void Validate(string name,JsonElement args)
    {
        var schema=Mcp.Schemas.Single(t=>t.Name==name);
        if(!LocalApi.ValidArguments(schema,args))throw Bad("参数缺失、重复或含不支持的字段，请查 cage_tool_catalog。");
        var fields=JsonSerializer.SerializeToElement(schema.InputSchema,Store.Wire).GetProperty("properties");
        static bool Matches(JsonElement rule,JsonElement value)
        {
            if(rule.TryGetProperty("enum",out var choices)&&
                !choices.EnumerateArray().Any(v=>JsonElement.DeepEquals(v,value)))return false;
            return Mcp.Str(rule,"type") switch
            {
                "string"=>value.ValueKind==JsonValueKind.String&&value.GetString()!.Length<=(Mcp.Num(rule,"maxLength")??18000),
                "integer"=>value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out int i)&&
                    i>=(Mcp.Num(rule,"minimum")??int.MinValue)&&i<=(Mcp.Num(rule,"maximum")??int.MaxValue),
                "boolean"=>value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "object"=>value.ValueKind==JsonValueKind.Object,
                "array"=>value.ValueKind==JsonValueKind.Array&&value.GetArrayLength()<=(Mcp.Num(rule,"maxItems")??32)&&
                    value.EnumerateArray().All(e=>Matches(rule.GetProperty("items"),e)),
                _=>false
            };
        }
        foreach(var prop in args.EnumerateObject())
            if(!Matches(fields.GetProperty(prop.Name),prop.Value))throw Bad("参数类型或取值不正确 · "+prop.Name);
    }
    internal static void Fields(JsonElement a,params string[] allowed)
    {
        foreach(var field in a.EnumerateObject())
            if(field.Name!="action"&&!allowed.Contains(field.Name))throw Bad("本操作不接受参数 "+field.Name+"。");
    }
}
