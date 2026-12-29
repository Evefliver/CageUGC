using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using static CageUGC.SetupCoach;

namespace CageUGC;

// The desktop manifest only resolves the installed player. No hooks into the
// desktop, no player launch, and no pass-through of arbitrary MCP commands.
internal static class BetterBridge
{
    internal sealed record Binding(string Folder,string Revision,string NodeHash,string ServerHash);
    internal static readonly string[] Queries=["get_capabilities","list_maps","editor_local_assets","editor_course_catalog",
        "scene_block_catalog","search_node_docs","editor_command_catalog","scene_list_entities","editor_list_project_assets"];
    private static string Config=>Path.Combine(Store.Root,"Extensions","editor.json");
    private static string Node(string folder)=>Path.Combine(folder,"Runtime","Node","node.exe");
    private static string Server(string folder)=>Path.Combine(folder,"Mcp","server.mjs");
    private static string Digest(string file)
    {
        using var input=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    private static string Local(string file)
    {
        if(!Path.IsPathFullyQualified(file)||file.StartsWith(@"\\")||file.StartsWith("//")||file.Contains('\0'))
            throw Bad("请选择本机完整路径。");
        string full=Path.GetFullPath(file);
        if(full.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(full)!).DriveType!=DriveType.Fixed)
            throw Bad("请选择本机固定磁盘中的编辑器。");
        for(string? p=full;p!=null;p=Path.GetDirectoryName(p))
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw Bad("不支持通过目录链接绑定程序。");
        return full;
    }
    internal static Binding Resolve(string file)
    {
        file=Local(file);
        if(Directory.Exists(file))file=File.Exists(Path.Combine(file,"BetterUGC.exe"))?
            Path.Combine(file,"BetterUGC.exe"):Path.Combine(file,"OfflineEditor","unity-player.json");
        if(Path.GetFileName(file).Equals("EditorInputDesk.exe",StringComparison.OrdinalIgnoreCase))
            file=Path.Combine(Path.GetDirectoryName(file)!,"OfflineEditor","unity-player.json");
        string revision="";
        if(Path.GetFileName(file).Equals("unity-player.json",StringComparison.OrdinalIgnoreCase))
        {
            if(new FileInfo(Local(file)).Length>32768)throw Bad("编辑器配置过大。");
            var config=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(file));
            revision=Mcp.Str(config,"Revision")??"";
            if(!Version.TryParse(revision,out _))revision="";
            // OfflineEditorLaunch resolves the link from the desk executable directory.
            var configDir=Path.GetDirectoryName(file)!;
            var appRoot=Path.GetFileName(configDir).Equals("OfflineEditor",StringComparison.OrdinalIgnoreCase)?
                Path.GetDirectoryName(configDir)!:configDir;
            file=Local(Path.GetFullPath(Mcp.Str(config,"Executable")??"",appRoot));
        }
        if(!Path.GetFileName(file).Equals("BetterUGC.exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(file))
            throw Bad("请选择 BetterUGC.exe 或关联离线编辑器的 EditorInputDesk.exe。");
        string folder=Path.GetDirectoryName(Local(file))!;
        return new(folder,revision,Digest(Local(Node(folder))),Digest(Local(Server(folder))));
    }

    internal static void Select(Window owner)
    {
        var picker=new OpenFileDialog{Title="选择可信的离线编辑器或操控台",
            Filter="BetterUGC|BetterUGC.exe;EditorInputDesk.exe;unity-player.json"};
        if(picker.ShowDialog(owner)!=true)return;
        var value=Resolve(picker.FileName);
        if(Ui.Confirm(owner,"绑定离线编辑器",Prompt(value),"绑定","取消"))
            AtomicJson.Write(Config,value);
    }
    private static string Prompt(Binding target)=>$"将按需运行此目录内的 Node 和 Mcp/server.mjs。只绑定你信任的本地程序。\n\n{target.Folder}\n{target.Revision}\n\n已获离线编辑器授权的客户端可以查询工程和资源。";
    internal static Binding? Current()=>File.Exists(Config)&&new FileInfo(Config).Length<32768?
        JsonSerializer.Deserialize<Binding>(File.ReadAllBytes(Config),Store.Wire):null;

    internal static async Task<ExtensionConnection> ConnectProject(Binding value,string workspace,CancellationToken stop)
    {
        if(Privileges.Elevated)throw Bad("请使用普通权限打开 CageUGC 生成测试关。");
        if(Resolve(Path.Combine(value.Folder,"BetterUGC.exe")) with {Revision=value.Revision}!=value)
            throw Bad("离线编辑器文件已改变，请在扩展页重新绑定。");
        var spec=new ExtensionSpec("betterugc","BetterUGC","stdio",Node(value.Folder),[Server(value.Folder)],value.Folder);
        return await ExtensionConnection.Connect(spec,stop,workspace);
    }

    internal static bool ReadOnly(string? action)=>action is "status" or "tools" or "schema" or "query";
    internal static async Task<ToolResult> Execute(CageActor actor,JsonElement args,SetupReview review,CancellationToken stop)
    {
        var action=Need(args,"action");
        if(action=="bind")
        {
            Fields(args,"path");
            var value=Resolve(Need(args,"path",500));
            return ToolResult.From(review.Ask(actor,"绑定离线编辑器",Prompt(value),"绑定",token=>{
                if(Resolve(Path.Combine(value.Folder,"BetterUGC.exe")) with {Revision=value.Revision}!=value)throw Bad("程序文件已变更。");
                AtomicJson.Write(Config,value);return Task.FromResult("已绑定。请用 tools 核对可用工具。");
            }));
        }
        if(action=="unbind")
        {
            Fields(args);
            return ToolResult.From(review.Ask(actor,"解除离线编辑器绑定","不会改动编辑器和工程。","解除",token=>{
                AtomicJson.Write(Config,new Binding("","","",""));return Task.FromResult("已解除绑定。");
            }));
        }
        var saved=Current();
        if(action=="status")
        {
            Fields(args);
            bool bound=!string.IsNullOrEmpty(saved?.Folder);
            bool matches=false;
            if(bound)try{matches=Resolve(Path.Combine(saved!.Folder,"BetterUGC.exe")) with {Revision=saved.Revision}==saved;}catch(Exception){}
            return ToolResult.From(new{ok=true,bound,revision=saved?.Revision,verified=matches,elevated=Privileges.Elevated,
                next=!bound?"在扩展页绑定本机离线编辑器。":!matches?"请重新绑定并核对新构建。":Privileges.Elevated?"请用普通权限打开主程序。":"tools 可验证连接。"});
        }
        if(!ReadOnly(action)||saved==null||string.IsNullOrEmpty(saved.Folder))throw Bad("请先绑定本机离线编辑器。");
        return await Query(saved,args,stop);
    }
    internal static async Task<ToolResult> Query(Binding value,JsonElement args,CancellationToken stop)
    {
        if(Privileges.Elevated)throw Bad("请用普通权限运行 CageUGC，再连接外部离线编辑器。");
        string action=Need(args,"action");
        Fields(args,"tool","options");
        if(Resolve(Path.Combine(value.Folder,"BetterUGC.exe")) with {Revision=value.Revision}!=value)
            throw Bad("编辑器组件已变更，请重新核对并绑定。");
        var spec=new ExtensionSpec("betterugc","BetterUGC","stdio",Node(value.Folder),[Server(value.Folder)],value.Folder);
        await using var connection=await ExtensionConnection.Connect(spec.Validate(),stop);
        var tools=connection.Methods.Where(m=>Queries.Contains(m.Name)).ToArray();
        if(action=="tools")return ToolResult.From(new{ok=true,revision=value.Revision,available=tools.Select(m=>m.Name),total=connection.Methods.Length});
        string name=Need(args,"tool");
        var found=tools.SingleOrDefault(m=>m.Name==name)??throw Bad("只允许 tools 中的只读查询。");
        if(action=="schema")return ToolResult.From(new{ok=true,tool=name,schema=found.InputSchema,description=found.Description});
        if(action!="query")throw Bad("未知编辑器操作。");
        JsonElement options=args.TryGetProperty("options",out var o)?o:JsonSerializer.SerializeToElement(new{});
        var props=found.InputSchema.GetProperty("properties");
        var names=new HashSet<string>();
        foreach(var field in options.EnumerateObject())
            if(!props.TryGetProperty(field.Name,out _)||!names.Add(field.Name))throw Bad("不支持或重复的参数。");
        if(name is "scene_list_entities" or "editor_list_project_assets")
        {
            string map=Local(Need(options,"mapPath",512));
            if(!File.Exists(map)||!(map.EndsWith(".bugc",StringComparison.OrdinalIgnoreCase)||map.EndsWith(".gil",StringComparison.OrdinalIgnoreCase)))
                throw Bad("请选择 list_maps 返回的本机 .bugc 或 .gil 工程。");
            bool valid=false;
            for(int offset=0;offset<2000&&!valid;offset+=200)
            {
                var listed=await connection.Call("list_maps",JsonSerializer.SerializeToElement(new{offset,limit=200}),stop);
                if(listed.IsError)throw Bad("无法核对工程列表。");
                using var doc=JsonDocument.Parse(listed.Text);
                var r=doc.RootElement.GetProperty("result");
                var data=r.TryGetProperty("structuredContent",out var sc)?sc:
                    JsonSerializer.Deserialize<JsonElement>(r.GetProperty("content")[0].GetProperty("text").GetString()!);
                var maps=data.GetProperty("maps");
                valid=maps.EnumerateArray().Any(m=>string.Equals(Mcp.Str(m,"mapPath"),map,StringComparison.OrdinalIgnoreCase));
                if(maps.GetArrayLength()<200)break;
            }
            if(!valid)throw Bad("工程不在当前工作区前 2000 条记录内。");
        }
        return await connection.Call(name,options,stop);
    }
}
