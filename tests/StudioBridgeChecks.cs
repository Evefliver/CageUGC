using System.Text.Json;
using CageUGC;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

internal static class StudioBridgeChecks
{
    internal static void Core(Action<bool,string> check)
    {
        static JsonElement Dialog(string id,int pid,bool foreground)=>JsonSerializer.SerializeToElement(new{
            title="导入存档",window="abc",pid,foreground,elements=new[]{new{id,role="Edit",enabled=true,focused=true,name="文件名(N):"}}});
        check(Mcp.Str(QxCommand.FilenameBox(Dialog("1148",101,true),101,"abc"),"id")=="1148","verified native import dialog");
        foreach(var wrong in new[]{Dialog("1001",101,true),Dialog("1148",102,true),Dialog("1148",101,false)})
        {
            try{QxCommand.FilenameBox(wrong,101,"abc");throw new Exception("wrong dialog accepted");}
            catch(CageException e){check(e.Code=="CG355","unverified native dialog refused");}
        }
        var data=System.Text.Json.Nodes.JsonNode.Parse("""{"format":"qxqy-simulator-save","assets":{"server":{"root":{"children":[{"kind":"container","id":"a","children":[{"guid":1073741900}]}]}},"scripts":[]}}""")!.AsObject();
        check(StudioTransfer.Prepare(data)&&!StudioTransfer.Prepare(data)&&data["assets"]!["scripts"]!.AsArray().Count==1,
            "script-free export adds exactly one compatibility entry");
        check(StudioLens.Pixel(250,500,1920)==960&&StudioLens.Pixel(-1,500,1920)==0&&
            StudioLens.Pixel(500,500,1920)==1919,"lens pixel mapping at scaled boundaries");
        var coords=SimulatorWindow.Coordinates(1920,1080,959,539,1919,1079);
        check(coords[0]<.5 && coords[0]>.499 && coords[3]<1,"studio relative annotation coordinates");
        try{SimulatorWindow.Coordinates(10,10,10,0,0,0);throw new Exception("accepted out of range");}
        catch(CageException e){check(e.Code=="CG585","reject out of frame marks");}
        check(!ClientGrant.Issue("qa",ApiScope.Extensions).Grant.Allows(SetupCoach.Editor)&&
            ClientGrant.Issue("qa",ApiScope.Editor).Grant.Allows(SetupCoach.Editor)&&
            !BetterBridge.ReadOnly("bind")&&!BetterBridge.Queries.Contains("editor_import"),
            "independent editor scope, no import or remote binding");
        check(!SetupEndpoint.Inspect(SetupCoach.Mas,"start")&&!SetupEndpoint.Inspect(SetupCoach.Lens,"arrow")&&
            !SetupEndpoint.Inspect(SetupCoach.Maintenance,"export"),"pause gates new operations");
        check(!ToolProfiles.Allows("core",SetupCoach.Mas)&&!ToolProfiles.Allows("qx",SetupCoach.Mas)
              &&ToolProfiles.Allows("qx",SetupCoach.Lens),"hidden queue tool only on full MCP");
    }
    internal static async Task Read(string file)
    {
        static JsonElement J(object o)=>JsonSerializer.SerializeToElement(o);
        var binding=BetterBridge.Resolve(file);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var tools=await BetterBridge.Query(binding,J(new{action="tools"}),timeout.Token);
        Console.WriteLine(tools.Text);
        using var service=new SessionPipe((_,_)=>throw new Exception("wrong route"),viewer:true,setup:
            (actor,request,stop)=>BetterBridge.Query(binding,Mcp.Arguments(request),stop));
        service.Start();
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var (read,key)=ClientGrant.Issue("editor-check",ApiScope.Editor);
        var (other,noAccess)=ClientGrant.Issue("other-check",ApiScope.Status);
        await using var api=await LocalApi.Start(new ApiPreferences(port,false,[read,other]),timeout.Token);
        using var client=new HttpClient(new HttpClientHandler{UseProxy=false});
        async Task Probe(string token,object args,bool allowed)
        {
            using var req=new HttpRequestMessage(HttpMethod.Post,api.Address+"/v1/tools/cage_betterugc");
            req.Headers.Authorization=new("Bearer",token);
            req.Content=new StringContent(JsonSerializer.Serialize(args),Encoding.UTF8,"application/json");
            using var response=await client.SendAsync(req,timeout.Token);
            var body=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if(allowed?(!response.IsSuccessStatusCode||Mcp.Flag(body.RootElement,"ok")!=true):response.IsSuccessStatusCode)
                throw new Exception("API scope "+response.StatusCode);
            Console.WriteLine(JsonSerializer.Serialize(new{api=true,status=(int)response.StatusCode,allowed}));
        }
        await Probe(key,new{action="tools"},true);
        await Probe(key,new{action="query",tool="search_node_docs",options=new{query="定时器",limit=1}},true);
        await Probe(noAccess,new{action="tools"},false);
        await Probe(key,new{action="unbind"},false);
        foreach(string tool in new[]{"get_capabilities","search_node_docs","list_maps","editor_course_catalog"})
        {
            var args=tool switch{"search_node_docs"=>J(new{query="事件",limit=2}),"list_maps"=>J(new{limit=1}),_=>J(new{})};
            var result=await BetterBridge.Query(binding,J(new{action="query",tool,options=args}),timeout.Token);
            if(result.IsError)throw new Exception(tool+" failed");
            Console.WriteLine(JsonSerializer.Serialize(new{tool,ok=true,chars=result.Text.Length}));
        }
        try{await BetterBridge.Query(binding,J(new{action="query",tool="editor_import"}),timeout.Token);
            throw new Exception("mutable tool accepted");}
        catch(CageException e){Console.WriteLine(JsonSerializer.Serialize(new{blocked="editor_import",code=e.Code}));}
    }
}
