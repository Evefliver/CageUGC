using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using CageUGC;

internal static class StudioFeatureTests
{
    private sealed class LocalHandler:HttpMessageHandler
    {
        internal readonly List<string> Actions=[];
        internal bool Running,Power,Extensions,Disposed;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken token)
        {
            if(r.RequestUri?.Host!="127.0.0.1"||r.RequestUri.Port!=36163)throw new Exception("not loopback");
            string endpoint=r.RequestUri.AbsolutePath;
            var args=JsonSerializer.Deserialize<JsonElement>(r.Content!=null?await r.Content.ReadAsStringAsync(token):"{}");
            object data;
            switch(endpoint)
            {
                case "/api/core/health":data=new{ready=true,backgroundStatus="ready",protocol=1,version="5.9.0"};break;
                case "/api/dispatch/runtime-snapshot":
                    data=new{tasks=Running?new[]{new{taskId="job",mode="AutoProxy",queueId="id",stopping=false,log="sensitive-data"}}:[]};break;
                case "/api/queue/get":
                    data=new {code=200,status="success",index=new[]{new{uid="id",type="QueueConfig"}},
                        data=new {id=new{Info=new{Name="Sample",AfterAccomplish=Power?"Shutdown":"NoAction",
                            IfScriptBeforeTask=Extensions,IfScriptAfterTask=false,CycleEnabled=false,TimeEnabled=false}}}};break;
                case "/api/dispatch/start":
                    if(Mcp.Str(args,"mode")!="AutoProxy"||Mcp.Str(args,"taskId")!="id")throw new Exception("start");
                    Running=true;
                    Actions.Add("start");
                    data=new{code=200,status="success",taskId="job"};break;
                case "/api/dispatch/stop":
                    if(Mcp.Str(args,"taskId")!="job")throw new Exception("stop");
                    Running=false;
                    Actions.Add("stop");data=new{code=200,status="success"};break;
                default:throw new Exception(endpoint);
            }
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(data),Encoding.UTF8,"application/json")};
        }
        protected override void Dispose(bool disposing){Disposed=true;base.Dispose(disposing);}
    }
    internal static async Task Run(Action<bool,string> check, Action<Action,string,string> reject)
    {
        JsonElement J(object value)=>JsonSerializer.SerializeToElement(value);
        var server=new LocalHandler();
        using(var client=new MasClient(36163,server))
        {
            var q=(await client.Read(default)).Queues.Single();
            check(q.Id=="id"&&q.Blocked==null&&q.TaskId==null,"hidden queue reads official port and schema");
            async Task Refuse(MasClient.Queue queue)
            {
                try{await client.Dispatch(queue,true,default);throw new Exception("unprotected queue");}
                catch(CageException ce)when(ce.Code=="CG595"){}
            }
            server.Power=true;await Refuse(q);await Refuse((await client.Read(default)).Queues.Single());
            server.Power=false;server.Extensions=true;await Refuse((await client.Read(default)).Queues.Single());
            check(server.Actions.Count==0,"hidden queue rechecks policy changes and refuses power actions and hooks");
            server.Extensions=false;
            _=await client.Dispatch(q,true,default);
            var snapshot=await client.Read(default);
            check(snapshot.Tasks==1&&!JsonSerializer.Serialize(snapshot).Contains("sensitive-data"),"hidden queue excludes logs and profiles");
            await Refuse(q);
            _=await client.Dispatch(snapshot.Queues.Single(),false,default);
            check(!server.Running&&server.Actions.SequenceEqual(new[]{"start","stop"}),"hidden queue uses distinct queue and task ids");
        }
        check(server.Disposed,"hidden queue leaves no client");
        reject(()=>new MasClient(80),"CG595","loopback port guard");
        var source=JsonSerializer.Deserialize<JsonElement>("""[{"action":"keyhold","value":{"$param":"direction"},"durationMs":{"$param":"duration"}}]""");
        var (expanded,signature)=Checkpoint.Prepare(J(new {steps=source,parameters=new{direction="W+D",duration=200}}),true);
        check(Mcp.Str(expanded[0],"value")=="W+D"&&Mcp.Num(expanded[0],"durationMs")==200,"typed workflow expansion");
        check(signature!=Checkpoint.Prepare(J(new {steps=source,parameters=new{direction="W",duration=200}}),true).Digest,"changed parameter invalidates approval");
        reject(()=>Checkpoint.Prepare(J(new {steps=source,parameters=new{direction="W"}}),true),"CG360","missing parameter rejected");
        reject(()=>Checkpoint.Prepare(J(new {steps=source,parameters=new{direction=new {bad=0},duration=3}}),true),"CG360","no object interpolation");
        reject(()=>Checkpoint.Prepare(J(new {steps=new[]{new{action="focus"}}}),true),"CG360","checkpoints bind one foreground window");
        var meter=new OperationTiming();
        OperationTiming.Current.Value=meter;
        try
        {
            ActivityTrace.Begin(new CageActor("redaction","single","fixture",null){ModelLabel="model-local"},"cage_operate",J(new{value="never-log"}));
            ActivityTrace.Step("keyhold",J(new {value="W+D"}),2);
            check(ActivityTrace.Read(10,null).Now.Single() is {Step:2,Held:"W + D"},"live indicator has current held input");
            ActivityTrace.End(meter,ToolResult.From(new {ok=true,secret="never-log"}));
            var data=ActivityTrace.Read(12,"actor");
            check(data.Now.Length==0&&data.Recent[0].Held==null&&data.Groups.Length==1&&
                data.Groups.First().P99>=data.Groups.First().P50,"bounded trace and monotonic percentiles");
            string file=Path.Combine(Path.GetTempPath(),"Cage-stats-test-"+Guid.NewGuid().ToString("N")+".zip");
            try
            {
                ActivityTrace.Export(file,data);
                using var pack=ZipFile.OpenRead(file);
                using var stream=pack.GetEntry("measurements.json")!.Open();
                var text=await new StreamReader(stream).ReadToEndAsync();
                check(pack.Entries.Count==3&&!text.Contains("never-log")&&!text.Contains("redaction")&&!text.Contains("model-local")&&
                   text.Contains("cage_operate"),"export excludes arguments, payload, account, model, held keys");
            }
            finally{if(File.Exists(file))File.Delete(file);}
        }
        finally{OperationTiming.Current.Value=null;}
        reject(()=>SimulatorFiles.Project("../blocked.save.json",true),"CG586","no relative traversal");
        reject(()=>SimulatorFiles.Project("x:one.save.json",true),"CG586","no alternate stream");
    }
}
