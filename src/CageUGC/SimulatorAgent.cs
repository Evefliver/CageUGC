using System.Text.Json;
using System.Text.Json.Nodes;

namespace CageUGC;

// Private MCP worker for generating and checking a fresh project. It never opens
// the user's active editor and its workspace is a single new job folder.
internal sealed class SimulatorAgent : IDisposable
{
    private readonly StudioProcess process;
    private int lastId;
    private static readonly JsonSerializerOptions Protocol=new(JsonSerializerDefaults.Web){MaxDepth=96};
    private static CageException Bad(string hint)=>new("CG583",hint);
    private SimulatorAgent(StudioVersion version,string folder)
    {
        process=new StudioProcess(version.Node,version.DirectoryPath,[version.Mcp,"--workspace",folder],true);
        process.Child.BeginErrorReadLine();
    }

    internal static async Task<SimulatorAgent> Start(StudioVersion version,string folder,CancellationToken stop)
    {
        Directory.CreateDirectory(folder);
        var agent=new SimulatorAgent(version,folder);
        try
        {
            await agent.Send("initialize",new
            {
                protocolVersion="2025-11-25",capabilities=new {},clientInfo=new {name="CageUGC",version=Program.Version.Split('+')[0]}
            },stop);
            await agent.Write(new {jsonrpc="2.0",method="notifications/initialized"},stop);
            return agent;
        }
        catch{agent.Dispose();throw;}
    }
    private async Task Write(object payload,CancellationToken stop)
    {
        var writer=process.Child.StandardInput;
        await writer.WriteLineAsync(JsonSerializer.Serialize(payload,Protocol).AsMemory(),stop);
        await writer.FlushAsync(stop);
    }
    private async Task<JsonElement> Send(string method,object parameters,CancellationToken stop)
    {
        using var clock=CancellationTokenSource.CreateLinkedTokenSource(stop);
        clock.CancelAfter(TimeSpan.FromSeconds(45));
        int id=++lastId;
        await Write(new {jsonrpc="2.0",id,method,@params=parameters},clock.Token);
        while(await process.Child.StandardOutput.ReadLineAsync(clock.Token) is { } line)
        {
            if(line.Length>48*1024*1024)throw Bad("模拟器回执过大。");
            var response=JsonSerializer.Deserialize<JsonElement>(line,Protocol);
            if(Mcp.Num(response,"id")!=id)continue;
            if(response.TryGetProperty("error",out var error))throw Bad(Mcp.Str(error,"message")??"模拟器调用失败。");
            return response.GetProperty("result");
        }
        throw Bad("模拟器进程已退出，请检查已安装的版本。");
    }

    internal async Task Probe(CancellationToken stop)
    {
        var tools=(await Send("tools/list",new {},stop)).GetProperty("tools").EnumerateArray()
            .Select(t=>Mcp.Str(t,"name")).ToHashSet();
        foreach(var n in new[]{"project_open","project_save","studio_get","studio_patch","studio_play","studio_play_screenshot"})
            if(!tools.Contains("qxqy_"+n))throw Bad("缺少必需的模拟器接口 "+n);
        var result=await Call("project_open",new {},stop);
        if(Mcp.Str(result,"handle") is not {Length:>0} handle)throw Bad("模拟器未能创建空工程。");
        var state=await Call("studio_get",new{handle},stop);
        if(Mcp.Num(state,"version")==null)throw Bad("无法读取测试工程的版本信息。");
    }
    private async Task<JsonElement> Call(string name,object args,CancellationToken stop,Action<byte[]>? image=null)
    {
        var reply=await Send("tools/call",new {name="qxqy_"+name,arguments=args},stop);
        string? text=null;
        foreach(var part in reply.GetProperty("content").EnumerateArray())
        {
            if(Mcp.Str(part,"type")=="text")text??=Mcp.Str(part,"text");
            if(Mcp.Str(part,"type")=="image"&&Mcp.Str(part,"mimeType")=="image/png"&&Mcp.Str(part,"data") is { } png)
                image?.Invoke(Convert.FromBase64String(png));
        }
        if(Mcp.Flag(reply,"isError")==true)throw Bad(name+" · "+(text is {Length:>300}?text[..300]:text??"模拟器返回错误"));
        return reply.TryGetProperty("structuredContent",out var structured)?structured:
            JsonSerializer.Deserialize<JsonElement>(text??"{}",Protocol);
    }

    internal async Task<(long Template,string Lua)> Create(string filename,Func<long,string> build,CancellationToken stop,
        SplatText[] labels,double aspect,SplatOptions options)
    {
        var handle=(await Call("project_open",new {},stop)).GetProperty("handle").GetString();
        var s=await Call("studio_get",new {handle},stop);
        async Task Patch(object change)
        {
            var op=JsonSerializer.SerializeToNode(change)!.AsObject();
            op["expectedRevision"]=s.GetProperty("version").GetInt32();
            s=await Call("studio_patch",new {handle,op},stop);
        }
        const string client="client-control-template",server="server-control-template";
        foreach(var assetType in new[]{client,server})
        {
            await Patch(new {op="selectAsset",assetType});
            await Patch(new {op="newAsset",assetType});
        }
        // Some versions of upstream newAsset include a starter UI. Remove it
        // only from this new in-memory project. Never assume a template GUID.
        JsonElement[] Tree()=>s.GetProperty("tree").EnumerateArray().ToArray();
        var root=Tree().SingleOrDefault(x=>Mcp.Num(x,"depth")==1&&Mcp.Str(x,"kind")=="container");
        if(root.ValueKind!=JsonValueKind.Object)throw Bad("新工程未提供唯一的控件容器。");
        string host=root.GetProperty("id").GetString()!;
        foreach(var n in Tree().Where(x=>Mcp.Str(x,"parentId")==host))
            await Patch(new {op="remove",id=Mcp.Str(n,"id")});
        await Patch(new {op="selectAsset",assetType=client});
        var demo=Tree().Where(x=>Mcp.Num(x,"depth")==0).Select(x=>Mcp.Str(x,"id")).ToArray();
        await Patch(new {op="addTemplate",kind="image",name="拼图 · 图元"});
        var selected=Mcp.Str(s,"selectedId");
        var template=Tree().Single(x=>Mcp.Str(x,"id")==selected&&Mcp.Str(x,"kind")=="image");
        long guid=template.GetProperty("guid").GetInt64();
        if(guid<=0)throw Bad("模拟器未返回图元模板编号。");
        foreach(var id in demo)if(id!=selected)await Patch(new {op="remove",id});
        await Patch(new {op="selectAsset",assetType=server});
        string mount=host;
        if(labels.Length>0)
        {
            async Task Set(string id,string key,object value)=>await Patch(new {op="set",id,key,value});
            // Earlier siblings are drawn in front of later ones.
            int number=0;
            foreach(var layer in labels)
            {
                await Patch(new {op="add",kind="textbox",name="可编辑文字 "+(++number),parentId=host});
                string id=s.GetProperty("selectedId").GetString()!;
                foreach(var (key,value) in layer.Fields(aspect,options))await Set(id,key,value);
            }
            await Patch(new {op="add",kind="container",name="拼图底层",parentId=host});
            mount=s.GetProperty("selectedId").GetString()!;
            await Set(mount,"width",1600);await Set(mount,"height",900);
            var order=Tree().Where(n=>Mcp.Str(n,"parentId")==host).Select(n=>Mcp.Str(n,"id")).ToArray();
            if(order.Length!=labels.Length+1 || order[^1]!=mount)throw Bad("未能确认底图层级，文字有被遮住的风险。");
        }
        var lua=build(guid);
        await Patch(new {op="addScript",path="Splat.lua",controlId=mount,controlAsset=server,source=lua});
        await Call("project_save",new {handle,path=filename,expectedRevision=Mcp.Num(s,"version")},stop);
        return (guid,lua);
    }
    internal async Task<(byte[]? Image,int Count)> CheckPicture(string filename,int steps,bool capture,CancellationToken stop)
    {
        var handle=(await Call("project_open",new {path=filename},stop)).GetProperty("handle").GetString();
        Task<JsonElement> Play(string action,object args)=>Call("studio_play",new {handle,action,args},stop);
        var run=await Play("start",new {clockMode="manual",muteAudio=true});
        for(int i=0;i<steps;i++)
        {
            if(Mcp.Str(run,"mountError") is {Length:>0} problem)throw Bad(problem);
            run=await Play("step",new {dt=1.0/30});
        }
        byte[]? png=null;
        var shot=await Play("get",new {inspect=true});
        static int Count(JsonElement nodes)
        {
            int count=0;
            foreach(var item in nodes.EnumerateArray())
            {
                if(item.TryGetProperty("imageId",out var v)&&v.ValueKind==JsonValueKind.Number&&v.GetInt64()==106057)count++;
                if(item.TryGetProperty("children",out var children)&&children.ValueKind==JsonValueKind.Array)count+=Count(children);
            }
            return count;
        }
        int total=Count(shot.GetProperty("tree"));
        if(capture)
        {
            await Call("studio_play_screenshot",new {handle,inspect=false},stop,image=>png=image);
            if(png==null)throw Bad("模拟器没有返回试玩图。");
        }
        return (png,total);
    }
    public void Dispose()=>process.Dispose();
}
