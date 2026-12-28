using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.Json;
using System.Text;
using CageUGC;

internal static class ExtensionTests
{
    private static int FreePort()
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
    private static JsonElement J(object body)=>JsonSerializer.SerializeToElement(body);
    internal static async Task Run(string root,string? liveGameWindow=null)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var stop=deadline.Token;
        var results=new List<string>();
        void Ok(bool ok,string what)
        {
            if(!ok)throw new Exception(what);
            results.Add(what);
        }
        string folder=Path.Combine(root,"tools","extensions");
        ExtensionSpec Read(string name)=>ExtensionSpec.Parse(File.ReadAllText(Path.Combine(folder,name+".json")),folder).Single();
        var stdio=Read("canvas-stdio");
        using var provider=new StudioProcess(stdio.ProgramPath(),folder,["canvas-helper.cjs","--http","0"]);
        provider.Child.BeginErrorReadLine();
        var ready=JsonSerializer.Deserialize<JsonElement>((await provider.Child.StandardOutput.ReadLineAsync(stop))!);
        int chosen=ready.GetProperty("port").GetInt32();
        var input=J(new{width=1080,height=1080});
        async Task Invoke(ExtensionConnection conn,bool rest=false)
        {
            var reply=await conn.Call("fit_canvas",input,stop);
            var data=JsonSerializer.Deserialize<JsonElement>(reply.Text).GetProperty("result");
            var fit=rest?data:data.GetProperty("structuredContent");
            Ok(reply.Succeeded&&Mcp.Num(fit,"width")==900&&Mcp.Num(fit,"x")==350,conn.Spec.Transport+" typed call");
            try{await conn.Call("fit_canvas",J(new {width=2}),stop);throw new Exception("parameter check");}
            catch(CageException){results.Add(conn.Spec.Transport+" missing input rejected");}
        }
        var mcpHttp=Read("canvas-mcp-http");
        await using(var http=await ExtensionConnection.Connect(mcpHttp with {Url=mcpHttp.Url!.Replace("46282",chosen.ToString())},stop))
            await Invoke(http);
        var config=Read("canvas-rest");
        await using(var rest=await ExtensionConnection.Connect(config with {Url=config.Url!.Replace("46282",chosen.ToString())},stop))
        {
            await Invoke(rest,true);
            var info=await rest.Call("info",J(new{}),stop);
            Ok(info.Text.Contains("canvas-helper"),"REST GET");
        }
        var view=new SessionPipe((request,cancel)=>ExtensionHub.Dispatch(Mcp.Arguments(request),cancel),viewer:true);
        using(view)
        {
            view.Start();
            var source=await ExtensionHub.Connect(stdio,stop);
            try
            {
                await Invoke(source);
                var ext=J(new{action="call",provider=stdio.Id,tool="fit_canvas",input});
                try{await ExtensionHub.Dispatch(ext,stop);throw new Exception("private extension");}
                catch(CageException){results.Add("provider is private until explicit grant");}
                ExtensionHub.Share(stdio.Id,"fit_canvas",true);
                var mcp=await Mcp.Route(null,CageActor.Local,BuiltInAssistant.Tool(ExtensionHub.Name,ext),stop);
                Ok(mcp.Succeeded&&mcp.Text.Contains("350"),"MCP -> main viewer -> external stdio");
                var script=Path.Combine(root,"tests","agent-from-guide.cjs");
                var program=Path.Combine(AppContext.BaseDirectory,"CageUGC.exe");
                using(var guide=Process.Start(new ProcessStartInfo("node")
                {
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                    ArgumentList={script,program,"extension"}
                })!)
                {
                    await guide.WaitForExitAsync(stop);
                    if(guide.ExitCode!=0)throw new Exception("Extension guide: "+await guide.StandardError.ReadToEndAsync(stop));
                    var reply=JsonSerializer.Deserialize<JsonElement>(await guide.StandardOutput.ReadToEndAsync(stop));
                    Ok(Mcp.Flag(reply,"passed")==true&&Mcp.Num(reply,"checks")==3,"new stdio client discovers, describes and calls example without UI");
                }
                var (observe,key)=ClientGrant.Issue("demo",ApiScope.Status|ApiScope.Extensions);
                var (admin,adminKey)=ClientGrant.Issue("inspector",ApiScope.Screen|ApiScope.Control|ApiScope.Audio|ApiScope.Extensions|ApiScope.Simulator);
                int port=FreePort();
                var configApi=new ApiPreferences(port,false,[observe,admin]);
                Ok(!JsonSerializer.Serialize(configApi).Contains(key),"no cleartext key in settings");
                await using var api=await LocalApi.Start(configApi,stop);
                using var client=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri(api.Address)};
                async Task<(int,JsonElement)> Request(string path,object? payload=null,string? secret=null,string? id=null,bool origin=false,string? host=null)
                {
                    using var req=new HttpRequestMessage(payload==null?HttpMethod.Get:HttpMethod.Post,"/v1/"+path);
                    if(secret!=null)req.Headers.Authorization=new("Bearer",secret);
                    if(id!=null)req.Headers.Add("X-Cage-Request-Id",id);
                    if(origin)req.Headers.Add("Origin","https://example.invalid");
                    if(host!=null)req.Headers.Host=host;
                    if(payload!=null)req.Content=new StringContent(JsonSerializer.Serialize(payload),Encoding.UTF8,"application/json");
                    using var response=await client.SendAsync(req,stop);
                    return ((int)response.StatusCode,JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsByteArrayAsync(stop)));
                }
                Ok((await Request("info")).Item1==401,"API requires client key");
                Ok((await Request("info",secret:key,origin:true)).Item1==403,"no browser origins");
                Ok((await Request("info",secret:key,host:"example.invalid")).Item1==403,"fixed Host");
                var schemas=await Request("tools",secret:key);
                var names=schemas.Item2.GetProperty("tools").EnumerateArray().Select(t=>Mcp.Str(t,"name")).ToList();
                Ok(names.Contains("cage_extension")&&!names.Contains("cage_operate")&&!names.Contains("cage_settings"),"scoped discovery");
                var definition=(await Request("openapi.json",secret:adminKey)).Item2;
                Ok(definition.GetProperty("paths").TryGetProperty("/v1/tools/cage_live",out _),"OpenAPI spec includes authorized tools");
                Ok((await Request("tools/cage_operate",new{},key)).Item1==403,"ungranted input rejected");
                Ok((await Request("tools/cage_settings_set",new {},adminKey)).Item1==403,"no admin surface");
                Ok((await Request("tools/cage_extension",new {action="call",unknown=true},key)).Item1==400,"reject undeclared fields");
                var once=Guid.NewGuid().ToString();
                var fit=await Request("tools/cage_extension",ext,key,once);
                Ok(fit.Item1==200&&fit.Item2.GetProperty("data").GetProperty("result").GetProperty("structuredContent").GetProperty("x").GetInt32()==350,"HTTP -> viewer -> external stdio");
                Ok((await Request("tools/cage_extension",ext,key,once)).Item1==409,"duplicate request rejected");
                Ok((await Request("tools/cage_key_list",new{},key)).Item1==200,"external client reads Cage keys without child");
                await CheckSdk(folder,key,port,stop);
                results.Add("Python and Node clients connect without dependencies");
                await api.ChangeGrants([admin]);
                Ok((await Request("info",secret:key)).Item1==401,"revocation takes effect live");
                ExtensionHub.Share(stdio.Id,"fit_canvas",false);
                Ok((await Request("tools/cage_extension",ext,adminKey)).Item1==422,"unshared external tool blocked");
                if(liveGameWindow!=null)
                {
                    var response=await Request("tools/cage_window_capture",new {window=liveGameWindow},adminKey);
                    Ok(response.Item1==200&&Mcp.Str(response.Item2.GetProperty("image"),"base64")?.Length>100,"real window image via API");
                }
                Console.WriteLine(JsonSerializer.Serialize(new{passed=true,version=typeof(LocalApi).Assembly.GetName().Version?.ToString(),
                    count=results.Count,results,requests=api.Served},Store.Json));
            }
            finally{await ExtensionHub.CloseAll();}
        }
    }
    private static async Task CheckSdk(string dir,string key,int port,CancellationToken stop)
    {
        foreach(string runtime in new[]{"node","python"})
        {
            string input=runtime=="node"?
                "const {Cage}=require('./cage-client.cjs');new Cage().invoke('canvas-stdio','fit_canvas',{width:1200,height:1200}).then(r=>{if(r.data.result.structuredContent.x!==350)process.exitCode=2;})":
                "from cage_client import Cage; assert Cage().invoke('canvas-stdio','fit_canvas',{'width':1200,'height':1200})['data']['result']['structuredContent']['x']==350";
            var psi=new ProcessStartInfo(runtime){WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardError=true,RedirectStandardOutput=true,ArgumentList={runtime=="node"?"-e":"-c",input}};
            psi.Environment["CAGE_API_TOKEN"]=key;psi.Environment["CAGE_API_PORT"]=port.ToString();
            psi.Environment["PYTHONDONTWRITEBYTECODE"]="1";
            using var child=Process.Start(psi)!;
            try
            {
                await child.WaitForExitAsync(stop);
                if(child.ExitCode!=0)throw new Exception(runtime+" SDK did not return a validated result: "+
                    (await child.StandardError.ReadToEndAsync()).Replace(key,"[redacted]"));
            }
            finally{if(!child.HasExited)child.Kill(true);}
        }
    }
}
