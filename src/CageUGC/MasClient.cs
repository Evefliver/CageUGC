using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace CageUGC;

// AUTO-MAS remains a separate local application. No credentials, scripts,
// task output or account list are imported into the Cage workspace.
internal sealed class MasClient : IDisposable
{
    internal sealed record Queue(string Id,string Name,bool Scheduled,bool Cycle,string? Blocked,string? TaskId,bool Stopping)
    {
        public string Title=>Name;
        public string Type=>Cycle?"循环":Scheduled?"定时":"普通";
        public string Status=>Stopping?"停止中":TaskId!=null?"运行中":"空闲";
        public string Hint=>Blocked??"可手动启动";
    }
    internal sealed record Overview(string Version,int Tasks,Queue[] Queues);
    private readonly HttpClient http;
    internal MasClient(int port=36163,HttpMessageHandler? transport=null)
    {
        if(port is <1024 or >65535)throw Error("端口应在 1024 到 65535 之间。");
        http=new HttpClient(transport??new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false})
        {
            BaseAddress=new Uri($"http://127.0.0.1:{port}/api/"),Timeout=TimeSpan.FromSeconds(4),
            MaxResponseContentBufferSize=6*1024*1024
        };
    }
    private static CageException Error(string reason)=>new("CG595",reason);
    private async Task<JsonElement> Fetch(string route,object? body,CancellationToken stop)
    {
        using var request=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,route);
        if(body!=null)request.Content=new StringContent(JsonSerializer.Serialize(body,Store.Wire),Encoding.UTF8,"application/json");
        using var response=await http.SendAsync(request,stop);
        if(!response.IsSuccessStatusCode)throw Error($"本机接口返回 {(int)response.StatusCode}，请检查版本和端口。");
        var data=JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsByteArrayAsync(stop));
        if(data.ValueKind!=JsonValueKind.Object)throw Error("未知的接口格式。");
        if(body!=null&&(Mcp.Num(data,"code")!=200||Mcp.Str(data,"status")!="success"))
            throw Error("操作未被接受，请在 AUTO-MAS 窗口中检查。");
        return data;
    }
    private static bool Valid(string? s)=>s is {Length:>0 and <=128}&&!s.Any(char.IsControl);
    internal async Task<Overview> Read(CancellationToken stop)
    {
        var health=await Fetch("core/health",null,stop);
        if(Mcp.Flag(health,"ready")!=true||Mcp.Num(health,"protocol")!=1||
           Mcp.Str(health,"backgroundStatus")!="ready")throw Error("本机服务尚未就绪或协议不兼容。");
        var reply=await Fetch("queue/get",new {},stop);
        var runtime=await Fetch("dispatch/runtime-snapshot",null,stop);
        var tasks=runtime.GetProperty("tasks").EnumerateArray().ToArray();
        var data=reply.GetProperty("data");
        List<Queue> rows=[];
        foreach(var entry in reply.GetProperty("index").EnumerateArray())
        {
            var id=Mcp.Str(entry,"uid");
            if(!Valid(id)||Mcp.Str(entry,"type")!="QueueConfig"||!data.TryGetProperty(id!,out var q)||
                !q.TryGetProperty("Info",out var info)||!Valid(Mcp.Str(info,"Name")))continue;
            var matching=tasks.Where(t=>Mcp.Str(t,"queueId")==id && Mcp.Str(t,"mode")=="AutoProxy").ToArray();
            string? task=matching.Length==1?Mcp.Str(matching[0],"taskId"):null;
            bool cycle=Mcp.Flag(info,"CycleEnabled")==true,scheduled=Mcp.Flag(info,"TimeEnabled")==true;
            string? block=Mcp.Str(info,"AfterAccomplish")!="NoAction"?"包含收尾操作，请用原程序运行":
                Mcp.Flag(info,"IfScriptBeforeTask")==true||Mcp.Flag(info,"IfScriptAfterTask")==true?"含外部脚本，请用原程序运行":
                cycle?"循环队列仅查看":matching.Length>1?"有多个实例，请用原程序管理":null;
            rows.Add(new(id!,Mcp.Str(info,"Name")!,scheduled,cycle,block,Valid(task)?task:null,
                matching.Any(t=>Mcp.Flag(t,"stopping")==true)));
        }
        return new(Mcp.Str(health,"version")??"本机",tasks.Length,[..rows]);
    }
    internal async Task<string> Dispatch(Queue selected,bool start,CancellationToken stop)
    {
        var current=(await Read(stop)).Queues.SingleOrDefault(q=>q.Id==selected.Id);
        if(current==null||current!=selected)throw Error("队列状态已变化，请刷新后重新选择。");
        if(!start)
        {
            if(current.TaskId==null||current.Stopping)throw Error("没有可停止的实例。");
            await Fetch("dispatch/stop",new{taskId=current.TaskId},stop);
            return "已请求停止，等待原程序确认。";
        }
        if(current.TaskId!=null||current.Blocked!=null||current.Stopping)throw Error("请检查队列设置和运行状态。");
        var reply=await Fetch("dispatch/start",new{mode="AutoProxy",taskId=current.Id},stop);
        if(!Valid(Mcp.Str(reply,"taskId")))throw Error("未取得任务编号，请先刷新，不要重复启动。");
        return "已提交一次运行请求。";
    }
    public void Dispose()=>http.Dispose();
}
