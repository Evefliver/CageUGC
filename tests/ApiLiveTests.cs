using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CageUGC;

internal static class ApiLiveTests
{
    internal static async Task Run(int session,int pid,string fixtureLog,string output)
    {
        if(Sessions.Child()!=session || !File.Exists(fixtureLog) || Path.GetFileName(fixtureLog)!=$"fixture-{pid}.txt" ||
            TeamOptions.Load().Enabled || DesktopProtection.Paused)throw new Exception("test fixture not ready");
        Directory.CreateDirectory(output);
        var checks=new List<string>();
        void Check(bool passed,string name){if(!passed)throw new Exception("failed: "+name);checks.Add(name);}
        void Save(string name,object obj)
        {
            using var fs=new FileStream(Path.Combine(output,name+".json"),FileMode.CreateNew);
            JsonSerializer.Serialize(fs,obj,Store.Json);
        }
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var stop=deadline.Token;
        var (read,key)=ClientGrant.Issue("Reader",ApiScope.Screen);
        var (drive,control)=ClientGrant.Issue("Driver",ApiScope.Control|ApiScope.Simulator);
        int port;
        using(var socket=new TcpListener(IPAddress.Loopback,0))
        {socket.Start();port=((IPEndPoint)socket.LocalEndpoint).Port;}
        await using var api=await LocalApi.Start(new(port,false,[read,drive]),stop);
        using var client=new HttpClient(new HttpClientHandler{UseProxy=false}){BaseAddress=new Uri(api.Address)};
        async Task<JsonElement> Call(string name,object args,bool user=true,int expected=200)
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,"/v1/tools/cage_"+name);
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",user?control:key);
            request.Content=new StringContent(JsonSerializer.Serialize(args,Store.Wire),Encoding.UTF8,"application/json");
            using var reply=await client.SendAsync(request,stop);
            var data=JsonSerializer.Deserialize<JsonElement>(await reply.Content.ReadAsByteArrayAsync(stop));
            if((int)reply.StatusCode!=expected)
            {
                var error=data.TryGetProperty("error",out var e)?e:data;
                throw new Exception($"{name} HTTP {(int)reply.StatusCode} {error.GetRawText()[..Math.Min(error.GetRawText().Length,220)]}");
            }
            return data;
        }
        async Task<JsonElement> Data(string name,object args,bool user=true)=>(await Call(name,args,user)).GetProperty("data");
        int Count(string entry)=>File.ReadAllLines(fixtureLog).Count(line=>line.EndsWith(" "+entry,StringComparison.Ordinal));
        async Task Wait(Func<bool> hit,int ms=3500)
        {
            var clock=Stopwatch.StartNew();
            while(!hit()&&clock.ElapsedMilliseconds<ms)await Task.Delay(20,stop);
            if(!hit())throw new Exception("No expected fixture signal");
        }
        var status=await Data("status",new{},false);
        Check(Mcp.Num(status,"session")==session&&Mcp.Flag(status,"inputAllowed")==true,"authorized QA child session only");
        var target=(await Data("windows",new{},false)).EnumerateArray().Single(w=>Mcp.Flag(w,"foreground")==true);
        string window=target.GetProperty("window").GetString()!;
        Check(Mcp.Num(target,"pid")==pid&&Mcp.Str(target,"title")=="CageUGC Control Fixture","dedicated foreground fixture");
        var picture=await Call("window_capture",new{window},false);
        var image=picture.GetProperty("image");
        Check(Mcp.Str(image,"base64")?.Length>2000&&Mcp.Num(picture.GetProperty("data"),"pid")==pid,"external API captures target");
        var ocr=await Data("ocr",new{window,region=new[]{.48,.38,.40,.25},zoom=2},false);
        Check(ocr.GetRawText().Contains("MANGO",StringComparison.OrdinalIgnoreCase),"external API reads cropped letters");
        int baseline=Count("increment");
        var press=new{window,view="none",steps=new[]{new {action="click",point=new[]{.25,.2}}}};
        _=await Call("operate",press,false,403);
        Check(Count("increment")==baseline,"read-only key cannot click");
        var click=await Data("operate",press);
        await Wait(()=>Count("increment")==baseline+1);
        Check(Mcp.Flag(click,"ok")==true,"authorized click increments once");

        object[] steps=[new{action="click",point=new[]{.25,.20}},new{action="sleep",ms=2300},new{action="click",point=new[]{.25,.20}}];
        var preview=await Data("checkpoint",new{action="validate",steps});
        var approval=preview.GetProperty("approval").GetString();
        var running=Data("checkpoint",new{action="run",window,steps,approval});
        await Wait(()=>Count("increment")==baseline+2);
        await Task.Delay(150,stop);
        var progress=await Data("checkpoint",new{action="status"});
        Check(Mcp.Num(progress,"completed")==1&&Mcp.Flag(progress,"running")==true,"checkpoint reports partial progress");
        await Data("checkpoint",new{action="stop",run=Mcp.Str(progress,"run")});
        var partial=(await running).GetProperty("receipt");
        Check(Mcp.Num(partial,"completed")==1&&Mcp.Flag(partial,"retryRequired")==false,"stop between clicks keeps first result");
        var run=Mcp.Str(partial,"run");
        var done=await Data("checkpoint",new{action="resume",window,steps,approval,run});
        await Wait(()=>Count("increment")==baseline+3);
        Check(Mcp.Flag(done,"ok")==true&&Count("increment")==baseline+3,"resume does not replay earlier click");
        await Call("checkpoint",new{action="resume",window,steps,approval,run},true,422);
        Check(Count("increment")==baseline+3,"duplicate resume blocked");
        Save("checkpoint",new{partial,done});
        var state=await Data("checkpoint",new{action="timeline",group="model"});
        var trace=state.Deserialize<ActivityTrace.Snapshot>(Store.Wire)!;
        Check(trace.Groups.Any(t=>t.Label=="Driver")&&trace.Groups.Any(t=>t.Label=="Reader")&&
            trace.Recent.Any(t=>t.Tool=="cage_operate"),"cross-client workbench measurements");
        ActivityTrace.Export(Path.Combine(output,"receipt.zip"),trace,done.GetProperty("receipt").Deserialize<Checkpoint.Receipt>(Store.Wire));
        Save("metrics",trace);
        var start=await Data("live",new{action="start",window,profile="playtest",fps=16,
            steps=new[]{new{action="keyhold",value="W",durationMs=4800}}});
        string stream=Mcp.Str(start,"stream")!;
        int up=Count("up-W");
        await Wait(()=>Count("down-W")==up+1);
        var observed=await Call("live",new{action="next",stream,after=0,waitMs=800});
        Check(observed.GetProperty("image").ValueKind==JsonValueKind.Object&&Count("up-W")==up,"image delivered before W released");
        var changed=await Data("live",new{action="addKeys",stream,value="D",revision=0});
        await Wait(()=>Count("down-D")>Count("up-D"));
        Check(Mcp.Num(changed,"revision")==1,"live steering through HTTP");
        var now=await Data("checkpoint",new {action="timeline",limit=32});
        Check(now.GetProperty("now").GetArrayLength()>0,"operator sees active gesture");
        var clockDown=Stopwatch.StartNew();
        await api.ChangeGrants([read]);
        await Wait(()=>Count("up-W")==up+1&&Count("down-D")==Count("up-D"));
        double release=clockDown.Elapsed.TotalMilliseconds;
        Check(release<1700,"revoking client terminates live drive and releases keys");
        _=await Call("operate",press,true,401);
        Check(Count("increment")==baseline+3,"revoked key cannot replay input");
        var allowed=await Data("status",new{},false);
        Check(Mcp.Num(allowed,"session")==session&&Mcp.Flag(allowed,"inputAllowed")==true,"other client still connected");
        var summary=new{passed=true,version=Mcp.Str(status,"version"),count=checks.Count,checks,releaseMs=release,requests=api.Served};
        Save("report",summary);
        Console.WriteLine(JsonSerializer.Serialize(summary,Store.Json));
    }
}
