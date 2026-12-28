using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CageUGC;

// Checkpoints keep progress, never the action arguments. A resumed call must
// supply the same expanded plan, same actor and same foreground process.
internal static class Checkpoint
{
    internal const string Name="cage_checkpoint";
    internal static readonly string[] Actions=["validate","run","resume","status","stop","timeline","stats","export","history","report","compare"];
    internal sealed record Item(int Index,string Action,bool Ok,double Ms,string? Code);
    internal sealed record Receipt(string Run,int Completed,int Count,bool Running,bool Passed,bool RetryRequired,
        string? Failure,Item[] Steps);
    private sealed record Entry(string Owner,string Window,uint Pid,string Digest,Receipt State);
    private static readonly Dictionary<string,Entry> Records=new();
    private static readonly object Sync=new();
    private static CancellationTokenSource? pending;
    private static string? current;
    private static CageException Invalid(string message)=>new("CG360",message);
    internal static bool Executes(JsonElement args)=>Mcp.Str(args,"action") is "run" or "resume";

    internal static JsonElement Expand(JsonElement steps,JsonElement parameters)
    {
        if(steps.ValueKind!=JsonValueKind.Array||steps.GetArrayLength() is <1 or >100)
            throw Invalid("需要 1–100 个步骤。");
        if(parameters.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))throw Invalid("parameters 必须是键值对象。");
        int count=0;
        JsonNode? Walk(JsonElement value,int depth=0)
        {
            if(++count>8000||depth>12)throw Invalid("参数展开后的结构过大。");
            if(value.ValueKind==JsonValueKind.Object)
            {
                var obj=new JsonObject();
                foreach(var property in value.EnumerateObject())
                {
                    if(property.Name=="$param")
                    {
                        if(value.EnumerateObject().Count()!=1||property.Value.ValueKind!=JsonValueKind.String ||
                            parameters.ValueKind!=JsonValueKind.Object || !parameters.TryGetProperty(property.Value.GetString()!,out var input) ||
                            input.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)||
                            input.GetRawText().Length>1024)
                            throw Invalid("占位符只支持一个已提供的文本、数字或布尔值。");
                        return JsonNode.Parse(input.GetRawText());
                    }
                    if(property.Name=="action"&&property.Value.ValueKind!=JsonValueKind.String)
                        throw Invalid("动作名称不能用参数替换。");
                    if(obj.ContainsKey(property.Name))throw Invalid("步骤含重复字段。");
                    obj.Add(property.Name,Walk(property.Value,depth+1));
                }
                return obj;
            }
            if(value.ValueKind==JsonValueKind.Array)
            {
                var items=new JsonArray();
                foreach(var item in value.EnumerateArray())items.Add(Walk(item,depth+1));
                return items;
            }
            return JsonNode.Parse(value.GetRawText());
        }
        var json=JsonSerializer.SerializeToElement(Walk(steps),Store.Wire);
        if(json.GetRawText().Length>64000)throw Invalid("展开后的方案超过大小限制。");
        return json;
    }
    internal static (JsonElement Steps,string Digest) Prepare(JsonElement args,bool allowed)
    {
        JsonElement steps;
        if(Mcp.Str(args,"workflow") is { } name)
        {
            if(args.TryGetProperty("steps",out _))throw Invalid("workflow 和 steps 只能指定一个。");
            var options=Flows.LoadWorkflows().Where(w=>w.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(options.Length!=1)throw Invalid("需要一个明确的工作流名称。");
            steps=options[0].Steps;
        }
        else if(!args.TryGetProperty("steps",out steps))throw Invalid("请指定步骤或工作流。");
        args.TryGetProperty("parameters",out var parameters);
        var prepared=Expand(steps,parameters);
        foreach(var step in prepared.EnumerateArray())
        {
            if(step.ValueKind!=JsonValueKind.Object)throw Invalid("每个步骤应为对象。");
            string action=(Mcp.Str(step,"action")??"").ToLowerInvariant();
            if(action is "focus" or "focuswindow")throw Invalid("断点任务绑定一个前台窗口，请先切到目标窗口。");
            if(action=="operate")
                _=DesktopOperation.Preview(Operation(step,"1"));
            else if(action=="qx")
            {
                if(Mcp.Str(step,"operation") is not ("inspect" or "wait" or "find" or "search") || Mcp.Num(step,"scrolls")>0)
                    throw Invalid("分段任务的 qx 步骤支持 inspect、wait、find、search。");
                if(Mcp.Str(step,"operation")=="search")Flows.RequireInput(allowed);
            }
            else Flows.ValidateSteps(JsonSerializer.SerializeToElement(new[]{step},Store.Wire),allowed);
        }
        var digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prepared.GetRawText())));
        return(prepared,digest);
    }
    private static JsonElement Operation(JsonElement step,string window)
    {
        if(!step.TryGetProperty("steps",out var steps)||steps.ValueKind!=JsonValueKind.Array)throw Invalid("operate 需要 steps。");
        return JsonSerializer.SerializeToElement(new {window,steps,profile=Mcp.Str(step,"profile")??"editor",view="none"},Store.Wire);
    }
    internal static async Task<ToolResult> Frame(JsonElement args,CancellationToken stop)
    {
        string target=Mcp.Str(args,"window")??throw Invalid("请选择分身窗口。");
        bool compact=Mcp.Flag(args,"compact")==true;
        using var grab=await WindowCapture.GrabAsync(target,compact?800:2560,stop,preferVisible:true);
        if(grab.Frame!=grab.Area || !grab.Foreground || grab.Occluded)
            throw Invalid("请让目标窗口在分身前台完整显示。");
        if(compact)return ToolResult.From(new {window=target,pid=grab.Pid},VisualText.Encode(grab.Image));
        using var buffer=new MemoryStream();
        grab.Image.Save(buffer,System.Drawing.Imaging.ImageFormat.Png);
        if(buffer.Length>9*1024*1024)throw Invalid("所选窗口截图过大。");
        return ToolResult.From(new {window=target,pid=grab.Pid,width=grab.Image.Width,height=grab.Image.Height},
            Convert.ToBase64String(buffer.GetBuffer(),0,(int)buffer.Length));
    }
    private static string Owner()=>OperationTiming.Current.Value?.ActorInstance??"ui";
    private static Entry Get(string? key,bool admin=false)
    {
        if(string.IsNullOrEmpty(key)||!Records.TryGetValue(key,out var item)||!admin&&item.Owner!=Owner())
            throw Invalid("检查点不属于此连接或已过期。");
        return item;
    }
    internal static async Task<ToolResult> Call(JsonElement args,Settings settings,bool allowed,CancellationToken stop,bool manual=false)
    {
        string action=Mcp.Str(args,"action")??"status";
        if(action is "history" or "report" or "compare")return ToolResult.From(RunArchive.Query(action,args,manual));
        string caseName=RunArchive.Label(args);
        if(action is "timeline" or "stats" or "export")
        {
            var trace=ActivityTrace.Read(Mcp.Num(args,"limit")??96,Mcp.Str(args,"group"),Mcp.Str(args,"tool"));
            if(action!="export")return ToolResult.From(action=="stats"?trace with{Recent=[]}:trace);
            Receipt? check=null;
            if(Mcp.Str(args,"run") is { } exportId)
            {
                lock(Sync)check=Get(exportId,manual).State;
                if(check.Running)throw Invalid("请等该任务结束后再导出回执。");
            }
            string folder=Path.Combine(Store.Root,"Automation","Reports");
            string name=$"CageUGC-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip";
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,name);
            stop.ThrowIfCancellationRequested();
            ActivityTrace.Export(path,trace,check);
            using var stream=File.OpenRead(path);
            return ToolResult.From(new{file="Automation/Reports/"+name,bytes=stream.Length,
                sha256=Convert.ToHexString(SHA256.HashData(stream)),count=trace.Recent.Length,receipt=check!=null});
        }
        if(action is "stop" or "status")
        {
            lock(Sync)
            {
                var key=Mcp.Str(args,"run")??current;
                if(key==null)return ToolResult.From(new{running=false});
                var item=Get(key,manual);
                if(action=="stop" && key==current && item.State.Running)pending?.Cancel();
                return ToolResult.From(item.State);
            }
        }
        if(action=="validate")
        {
            var plan=Prepare(args,true);
            return ToolResult.From(new{ok=true,count=plan.Steps.GetArrayLength(),approval=plan.Digest,
                actions=plan.Steps.EnumerateArray().Select(s=>Mcp.Str(s,"action")),applied=false});
        }
        if(!Executes(args))throw Invalid("未知检查点操作。");
        var (steps,digest)=Prepare(args,allowed);
        string window=Mcp.Str(args,"window")??throw Invalid("必须提供前台窗口标识。");
        if(Mcp.Str(args,"approval")!=digest)throw Invalid("请先 validate，确认最新步骤和参数后传回 approval。");
        var target=DesktopTools.ForegroundTarget();
        if(!target.Window.Equals(window,StringComparison.OrdinalIgnoreCase))throw Invalid("窗口已离开前台，请先确认当前页面。");
        using var token=CancellationTokenSource.CreateLinkedTokenSource(stop);
        Receipt state;
        string id;
        int count=steps.GetArrayLength();
        lock(Sync)
        {
            if(pending!=null)throw Invalid("另一个断点任务尚未停止。");
            if(action=="resume")
            {
                var old=Get(Mcp.Str(args,"run"));
                if(old.Window!=target.Window||old.Pid!=target.Pid||old.Digest!=digest||old.State.Passed)
                    throw Invalid("目标、方案已发生变化或任务已经完成。");
                if(old.State.RetryRequired&&Mcp.Flag(args,"retryUncertain")!=true)
                    throw Invalid("上一步可能已经输入，请先查看结果。确认需要重试才传 retryUncertain=true。");
                id=old.State.Run;
                state=old.State with {Running=true,RetryRequired=false,Failure=null,Steps=old.State.Steps.Take(old.State.Completed).ToArray()};
            }
            else
            {
                id=Guid.NewGuid().ToString("N");
                state=new(id,0,count,true,false,false,null,[]);
            }
            if(Records.Count>=32&&!Records.ContainsKey(id))Records.Remove(Records.Keys.First());
            Records[id]=new(Owner(),target.Window,target.Pid,digest,state);
            current=id;pending=token;
        }
        void Save(){lock(Sync)Records[id]=Records[id] with {State=state};}
        try
        {
            for(int n=state.Completed;n<count;n++)
            {
                var step=steps[n];
                string cmd=Mcp.Str(step,"action")!.Trim().ToLowerInvariant();
                var clock=Stopwatch.StartNew();
                bool possible=false;
                try
                {
                    token.Token.ThrowIfCancellationRequested();
                    DesktopProtection.Recheck.Value?.Invoke();
                    if(DesktopProtection.Paused || !DesktopTools.SameForeground(target.Window,target.Pid))
                        throw Invalid("目标已变化或自动化已暂停。");
                    ActivityTrace.Step(cmd,step,n+1,n+1<count?Mcp.Str(steps[n+1],"action")?.ToLowerInvariant():null);
                    possible=cmd is not ("pagestate" or "assertpage" or "waitanchor" or "waitpage" or "note" or "sleep" or "capture" or "page");
                    if(cmd=="operate")
                    {
                        var outcome=await DesktopOperation.Run(Operation(step,window),settings,allowed,token.Token);
                        if(!outcome.Succeeded)
                        {
                            var failed=JsonSerializer.Deserialize<JsonElement>(outcome.Text);
                            // Retrying the parent step also replays earlier actions in this sub-batch.
                            possible=Mcp.Flag(failed,"anySubmitted")??(Mcp.Flag(failed,"submitted")!=false);
                            throw new CageException(Mcp.Str(failed,"code")??"CG360","操作未通过检查。");
                        }
                    }
                    else if(cmd=="qx")
                    {
                        var op=JsonNode.Parse(step.GetRawText())!.AsObject();
                        var kind=Mcp.Str(step,"operation");op["action"]=kind;op["window"]=window;
                        possible=kind=="search";
                        var result=await QxCommand.Run(JsonSerializer.SerializeToElement(op,Store.Wire),settings,allowed,token.Token);
                        if(!result.Succeeded)throw Invalid("未通过千星场景检查。");
                    }
                    else await Flows.Execute(cmd,step,target.Window,settings,allowed,token.Token);
                    state=state with {Completed=n+1,Steps=[..state.Steps,new(n+1,cmd,true,clock.ElapsedMilliseconds,null)]};
                    Save();
                }
                catch(Exception ex)
                {
                    string code=ex is OperationCanceledException?"cancelled":CageException.From(ex).Code;
                    state=state with {Failure=code,RetryRequired=possible,Steps=[..state.Steps,new(n+1,cmd,false,clock.ElapsedMilliseconds,code)]};
                    break;
                }
            }
        }
        finally
        {
            lock(Sync)
            {
                state=state with {Running=false,Passed=state.Completed==count};
                Save();
                pending=null;current=null;
            }
        }
        var archive=Mcp.Flag(args,"history")==false ? null :
            await RunArchive.StoreRun(args,caseName,digest,state,target.Window,target.Pid,manual,stop);
        return ToolResult.From(new{ok=state.Passed,receipt=state,failedAt=state.Passed?(int?)null:state.Completed+1,archive});
    }
}
