using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CageUGC;

// Expose the WebMCP definition from this editor version, alongside the
// narrower Cage request. Only Cage reads/writes these files. No script sync.
internal static class SimulatorExchange
{
    internal static readonly string[] Patches=[
        "selectAsset","select","pick","add","addTemplate","set","setRects","reparent","moveSibling","remove",
        "addScript","updateScript","removeScript","setCanvas","setKeyHintDevice","patchServerLogic","setServerLogic",
        "setControlGuid","acknowledgeControlGuidChanges","previewControlGuidSync","syncControlGuidReferences",
        "renameSave","newAsset"
    ];
    private static readonly string[] Formats=["gia-partial","gia-combined","gia-server","gia-changes","gia",
        "scripts-gia","json","scripts","lua","save"];
    private static readonly Dictionary<string,string> Map=new(StringComparer.Ordinal)
    {
        ["studio_get"]="inspect。detail=true 返回上游完整快照，version 对应简要结果的 revision。",
        ["studio_patch"]="patch。op 放在 change 中，revision 用 inspect 的当前值。禁止设置实机脚本同步和整体替换。",
        ["studio_load"]="load。path 为 .save.json 相对路径，需要当前 revision。切换前先保存当前工程。",
        ["project_open"]="new。传当前 revision，创建空白工程。已有文件用 load。",
        ["project_save"]="save。传当前 revision。path 可用新的 .save.json 文件名，不能覆盖其他存档。",
        ["studio_play"]="play。上游 action 填入 operation，args 放入 options，仅支持 allowed 列出的动作。dt 单位为秒。",
        ["studio_play_screenshot"]="shot。返回当前试玩 PNG。请先启动试玩。",
        ["studio_ui_screenshot"]="shot，operation=ui。返回编辑舞台 PNG。",
        ["studio_import"]="import。传 path 和当前 revision。从工程目录读取 GIA、JSON、Lua，最大 5 MiB。文件类型由后缀确定。导入会结束试玩并解除存档关联，需要另存。",
        ["studio_export"]="export。operation 为 list、preview 或 export，args 放入 options，不得指定 options.path。局部导出需将 list 的 revision 填入 options.expectedRevision。写文件还需顶层 path 和 inspect 的数字 revision，仅写入新文件。",
        ["server_logic_get"]="logic。查看当前工程已提交的服务端配置。",
        ["server_logic_patch"]="configure。changes 放入 change，传当前 revision。数组整组替换。",
        ["server_logic_test"]="testLogic。传当前 revision，测试当前工程的服务端逻辑。"
    };
    private static CageException Invalid(string text)=>new("CG585",text);

    internal static async Task<ToolResult> Schema(SimulatorWindow editor,string? name,CancellationToken stop)
    {
        if(name==null)return ToolResult.From(new {editor.Version,operations=Map.Select(p=>new {operation=p.Key,usage=p.Value})});
        if(!Map.TryGetValue(name,out var usage))throw Invalid("请先用 action=schema 查询当前支持的 operation。");
        var upstream=await editor.Definition(name,stop);
        string[]? allowed=name switch
        {
            "studio_play"=>SimulatorTool.Plays,"studio_patch"=>Patches,"studio_export"=>Formats,_=>null
        };
        // Advertise only actions present on both sides, even if a new
        // upstream version adds features before Cage has an adapter.
        if(name is "studio_play" or "studio_patch")
        {
            var schema=upstream.GetProperty("inputSchema").GetProperty("properties");
            var field=name=="studio_play"?schema.GetProperty("action"):schema.GetProperty("op").GetProperty("properties").GetProperty("op");
            if(field.TryGetProperty("enum",out var values))
                allowed=allowed!.Where(a=>values.EnumerateArray().Any(x=>x.GetString()==a)).ToArray();
        }
        return ToolResult.From(new {editor.Version,usage,allowed,
            note="upstream 是本机编辑器注册的参考定义。实际调用使用上面的 Cage 参数映射和允许范围，不直接提交上游参数，也不调用其中列出的其他服务。",
            upstream});
    }

    internal static async Task Import(SimulatorWindow editor,string? path,int revision,Action check,CancellationToken stop)
    {
        string file=SimulatorFiles.Project(path,exchange:true);
        string fmt=file.EndsWith(".save.json",StringComparison.OrdinalIgnoreCase)?"archive":Path.GetExtension(file)[1..].ToLowerInvariant();
        using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length is <=0 or >5*1024*1024)throw Invalid("导入文件大小须在 1 字节至 5 MiB 之间。");
        byte[] content=new byte[input.Length];
        await input.ReadExactlyAsync(content,stop);
        check();
        await editor.Invoke("studio_import",new {expectedRevision=revision,format=fmt,data=Convert.ToBase64String(content),
            filename=Path.GetFileName(file)},stop);
    }

    internal static async Task<ToolResult> Export(SimulatorWindow editor,JsonElement args,int revision,Action check,CancellationToken stop)
    {
        string operation=Mcp.Str(args,"operation")??"list";
        if(operation is not ("list" or "preview" or "export"))throw Invalid("导出 operation 支持 list、preview 或 export。");
        var options=new JsonObject();
        if(args.TryGetProperty("options",out var opt))
        {
            if(opt.ValueKind!=JsonValueKind.Object)throw Invalid("导出 options 应为对象。");
            foreach(var p in opt.EnumerateObject())
            {
                if(p.Name is not ("format" or "assetType" or "entityType" or "graphId" or "levelGuid" or
                    "entityBindings" or "notificationBindings" or "referenceGias" or "controlIds" or "changeIds" or
                    "includeScripts" or "expectedRevision" or "canvasId")||options.ContainsKey(p.Name))
                    throw Invalid("请检查导出选项，文件名只可填写在顶层 path。");
                options.Add(p.Name,JsonNode.Parse(p.Value.GetRawText()));
            }
        }
        string format=options["format"]?.ToString()??"gia-partial";
        if(!Formats.Contains(format))throw Invalid("请用 schema 查看 studio_export 支持的格式。");
        bool subset=format is "gia-partial" or "gia-changes" or "gia-server";
        if(operation!="export"&&!subset)throw Invalid("list 和 preview 仅适用于 gia-partial、gia-changes、gia-server。");
        if(operation!="list"&&subset&&options["expectedRevision"]==null)
            throw Invalid("请先用 export 的 list 查询候选，把返回的 revision 填入 options.expectedRevision。");
        if(operation!="export")
        {
            if(args.TryGetProperty("path",out _))throw Invalid("只有 operation=export 可传 path。");
            return SimulatorTool.Detail(await editor.Invoke("studio_export",new {action=operation,args=options},stop));
        }
        if(Mcp.Num(args,"revision")!=revision)throw Invalid("请核实工程版本，传入 inspect 的最新 revision。");
        var file=SimulatorFiles.Project(Mcp.Str(args,"path"),create:true,exchange:true);
        string extension=format switch {"lua"=>".lua","save"=>".save.json","scripts" or "json"=>".json",_=>".gia"};
        if(!file.EndsWith(extension,StringComparison.OrdinalIgnoreCase)||
           (format!="save"&&file.EndsWith(".save.json",StringComparison.OrdinalIgnoreCase)))
            throw Invalid($"此格式需要新的 {extension} 文件。完整存档才可以使用 .save.json。");
        if(File.Exists(file)||!Directory.Exists(Path.GetDirectoryName(file)))throw Invalid("导出需要在现有目录使用新文件名。");
        check();
        var result=await editor.Invoke("studio_export",new {action=operation,args=options},stop);
        if(Mcp.Str(result,"data") is not {Length:>0 and <=32*1024*1024} encoded||Mcp.Str(result,"encoding")!="base64")
            throw Invalid("未得到可用的单文件结果或文件过大。");
        var bytes=Convert.FromBase64String(encoded);
        if(Mcp.Num(await editor.State(stop),"version")!=revision)throw Invalid("导出期间工程版本有变化，请先核实。");
        check();
        using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            output.Write(bytes);
        return ToolResult.From(new {format,revision,path=SimulatorFiles.Relative(file),bytes=bytes.Length,
            sha256=Convert.ToHexString(SHA256.HashData(bytes)),
            warnings=result.TryGetProperty("warnings",out var warnings)?warnings:(JsonElement?)null});
    }
}
