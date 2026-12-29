using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CageUGC;

internal static class StudioTransfer
{
    internal sealed record Receipt(string Job,string Name,string Sha256,int Revision,string SaveHash,
        string Editor,bool AddedRootScript,int Controls,int Warnings,bool HasGraph);
    private static readonly JsonSerializerOptions Deep=new(JsonSerializerDefaults.Web){MaxDepth=128};
    internal static string Root=>Path.Combine(SimulatorPackages.Root,"Playtests");
    internal static string PathOf(Receipt r)=>Path.Combine(Root,r.Job,r.Name+".gil");
    private static CageException Bad(string hint)=>new("CG588",hint);
    private static string Digest(string path)
    {
        using var file=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }
    private static string Checked(string home,string path)
    {
        string absolute=Path.GetFullPath(path);
        if(!absolute.StartsWith(home+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw Bad("导出结果不在独立工作目录。");
        for(string? p=absolute;p!=null;p=Path.GetDirectoryName(p))
        {
            if(File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))throw Bad("测试关路径含链接。");
            if(p.Equals(home,StringComparison.OrdinalIgnoreCase))break;
        }
        return absolute;
    }
    internal static Receipt Verify(string job,string sha)
    {
        if(!Guid.TryParseExact(job,"N",out _))throw Bad("请提供生成测试关时返回的 job。");
        var filename=Checked(Root,Path.Combine(Root,job,"receipt.json"));
        if(new FileInfo(filename).Length>4096)throw Bad("测试关记录无效。");
        var r=JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(filename),Store.Wire);
        if(r==null||r.Job!=job||!Regex.IsMatch(r.Name,@"\ACage[A-Z2-9]{6}\z")||
            !string.Equals(r.Sha256,sha,StringComparison.OrdinalIgnoreCase)||Digest(Checked(Root,PathOf(r)))!=r.Sha256)
            throw Bad("测试关或文件摘要已变化，未导入。");
        return r;
    }
    // Official 7.3 discarded both children of an unmounted, script-free root on import.
    // Add a harmless lifecycle entry only to the staging copy, never to the source save.
    internal static bool Prepare(JsonObject data)
    {
        if(data["format"]?.ToString()!="qxqy-simulator-save" || data["assets"] is not JsonObject assets)
            throw Bad("需要模拟器完整工程。");
        if(assets["scripts"] is not JsonArray scripts)throw Bad("缺少脚本列表。");
        foreach(var script in scripts)
            if(string.IsNullOrWhiteSpace(script?["source"]?.GetValue<string>()) && !string.IsNullOrEmpty(script?["path"]?.GetValue<string>()))
                throw Bad("存在未内嵌的 Lua 脚本，请先在编辑器载入脚本内容。");
        if(scripts.Count!=0)return false;
        var container=assets["server"]?["root"]?["children"]?.AsArray().FirstOrDefault(x=>x?["kind"]?.ToString()=="container");
        if(container?["id"]?.GetValue<string>() is not {Length:>0} id || container["children"] is not JsonArray {Count:>0})
            throw Bad("当前没有可显示的服务端界面。请先将控件放入客户端控件容器。");
        long guid=1073741825;
        void Scan(JsonNode? n)
        {
            if(n is JsonObject obj)
            {
                if(long.TryParse(obj["guid"]?.ToString(),out long g))guid=Math.Max(guid,g+1);
                foreach(var pair in obj)Scan(pair.Value);
            }
            if(n is JsonArray arr)foreach(var item in arr)Scan(item);
        }
        Scan(assets);
        if(guid>=int.MaxValue)throw Bad("无法为测试关分配脚本编号。");
        scripts.Add(new JsonObject{["id"]=guid.ToString(),["guid"]=guid,["path"]="CageEntry.lua",
            ["source"]="function OnStart()\nend\n",["controlId"]=id,["controlAsset"]="server-control-template"});
        return true;
    }
    internal static async Task<ToolResult> Package(SimulatorWindow editor,int revision,CancellationToken stop)
    {
        var config=BetterBridge.Current();
        if(string.IsNullOrEmpty(config?.Folder))throw Bad("请在「扩展 → 绑定离线编辑器」选择可信的 BetterUGC 安装。");
        var reply=await editor.Invoke("studio_export",new{action="export",args=new{format="save"}},stop);
        if(Mcp.Str(reply,"encoding")!="base64"||Mcp.Str(reply,"data") is not {Length:>0 and <=33554432} encoded)
            throw Bad("模拟器没有返回完整存档。");
        if(Mcp.Num(await editor.State(stop),"version")!=revision)throw Bad("打包时工程已变化，请核对版本。");
        var bytes=Convert.FromBase64String(encoded);
        return await Task.Run(()=>Build(config,bytes,revision,stop),stop);
    }
    internal static async Task<ToolResult> Build(BetterBridge.Binding config,byte[] bytes,int revision,CancellationToken stop)
    {
        string job=Guid.NewGuid().ToString("N");
        const string alphabet="ABCDEFGHJKMNPQRTUVWXY346789";
        string name="Cage"+new string(Enumerable.Range(0,6).Select(_=>alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
        var dir=Directory.CreateDirectory(Path.Combine(Root,job)).FullName;
        var workspace=Directory.CreateDirectory(Path.Combine(dir,"Build")).FullName;
        string save=Path.Combine(dir,name+".save.json");
        await File.WriteAllBytesAsync(save,bytes,stop);
        var data=JsonNode.Parse(bytes,documentOptions:new(){MaxDepth=128})!.AsObject();
        bool added=Prepare(data);
        string stage=Path.Combine(dir,"Staged.save.json");
        await File.WriteAllTextAsync(stage,data.ToJsonString(Deep),stop);
        await using var client=await BetterBridge.ConnectProject(config,workspace,stop);
        async Task<JsonElement> Call(string tool,object args)
        {
            stop.ThrowIfCancellationRequested();
            if(DesktopProtection.Paused)throw Bad("AI 已暂停，转换终止。");
            var result=await client.Call(tool,JsonSerializer.SerializeToElement(args),stop);
            if(result.IsError)throw Bad(tool+" 未完成。请检查当前版本是否支持该工程，未提交到游戏。");
            var json=JsonSerializer.Deserialize<JsonElement>(result.Text,Deep).GetProperty("result");
            return json.TryGetProperty("structuredContent",out var value)?value:
                JsonSerializer.Deserialize<JsonElement>(json.GetProperty("content")[0].GetProperty("text").GetString()!,Deep);
        }
        string FileOf(JsonElement obj)=>Checked(workspace,obj.GetProperty("mapPath").GetString()!);
        var level=await Call("editor_create_level",new{name,mode="overlimit"});
        var imported=await Call("scene_import_simulator",new{mapPath=FileOf(level),save=stage,outputName="studio"});
        string mapPath=FileOf(imported);
        var written=imported.GetProperty("written");
        var graph=written.GetProperty("graph");
        bool graphPresent=graph.ValueKind==JsonValueKind.Object;
        if(graphPresent&&Mcp.Flag(graph,"written")!=true)throw Bad("服务端节点图未写入，停止生成。");
        var check=await Call("scene_check_client",new{mapPath});
        if(Mcp.Flag(check,"ok")!=true||Mcp.Num(check,"errors")!=0)throw Bad("脚本静态检查未通过，请核对控件和信号引用。");
        var inspected=await Call("inspect_map",new{mapPath});
        string sha=inspected.GetProperty("sha256").GetString()!;
        var exported=await Call("editor_export",new{mapPath,sourceSha256=sha,name});
        var file=FileOf(exported);
        if(!file.EndsWith(".gil",StringComparison.OrdinalIgnoreCase)||Mcp.Str(exported,"sha256")!=sha||
            !Digest(file).Equals(sha,StringComparison.OrdinalIgnoreCase))throw Bad("GIL 独立回读不匹配。");
        var notes=imported.GetProperty("notes");
        int controls=written.GetProperty("interface") is {ValueKind:JsonValueKind.Object} ui?Mcp.Num(ui,"controls")??0:0;
        if(controls==0 && !graphPresent)throw Bad("未转换出可用的界面控件或服务端图，未提供空白测试关。");
        var receipt=new Receipt(job,name,sha.ToUpperInvariant(),revision,Digest(save),config.Revision,added,controls,
            notes.GetArrayLength()+(Mcp.Num(check,"warnings")??0),graphPresent);
        stop.ThrowIfCancellationRequested();
        File.Copy(file,PathOf(receipt));
        AtomicJson.Write(Path.Combine(dir,"conversion.json"),new{receipt,notes,check});
        AtomicJson.Write(Path.Combine(dir,"receipt.json"),receipt);
        Verify(job,sha);
        return ToolResult.From(new{ok=true,receipt,notes,check,exported=true,imported=false,played=false,
            next="核对转换说明后，进入原神「我的奇域 → 本地存档」，调用 cage_qx 的 importLevel，传 window、job、sha256、allowImport=true。导入后核对名称，再单独确认是否临时上传试玩。"});
    }
}
