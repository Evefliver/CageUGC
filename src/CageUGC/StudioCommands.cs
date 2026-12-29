using System.Text.Json;
using System.Windows;
using static CageUGC.SetupCoach;

namespace CageUGC;

public partial class MainWindow
{
    private void EnsureSimulatorPage()
    {
        if(simulatorPage!=null)return;
        simulatorPage=new SimulatorPage(this,worker,()=>viewing,()=>SelectView(HomeView.Desktop),StudioUpdates);
        Ui.EmbedPage(simulatorPage.Root);
        SimulatorHost.Content=simulatorPage.Root;
    }
    private async Task<ToolResult> Maintain(CageActor actor,JsonElement a,string action,CancellationToken stop)
    {
        Fields(a);
        if(action=="export")
        {
            return ToolResult.From(Reviews.Ask(actor,"导出本机诊断包","包含硬件概况、权限和组件状态、近期错误码。只在 Data/Reports 生成 ZIP，不自动上传。","导出",async token=>{
                var folder=Path.Combine(Store.Root,"Reports");
                Directory.CreateDirectory(folder);
                string name=$"CageUGC-Report-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip";
                await Task.Run(()=>ErrorReport.Write(Path.Combine(folder,name)),token);
                return "已保存在 Data/Reports/"+name+"。由用户检查并决定是否分享。";
            }));
        }
        if(action is "open" or "admin_game")
        {
            Diagnose(this,new RoutedEventArgs());
            return ToolResult.From(new{ok=true,opened="diagnostics",started=false,next=AdminGame.Hint});
        }
        if(action=="update")
        {
            if(checkingUpdate)throw Bad("正在检查或安装更新。");
            _=CheckUpdate(true);
            return ToolResult.From(new{ok=true,requested=true,installed=false,next="请在主窗口核对更新提示，安装前须先断开 MCP。"});
        }
        var release=action=="check_update"?await ReleaseUpdate.Check(stop):availableRelease;
        return ToolResult.From(new{ok=true,version=Program.Version,elevated=Privileges.Elevated,
            checkedNow=action=="check_update",available=release?.Version.ToString(),full=release!=null,modules=release?.Modular==true,
            busy=checkingUpdate,simulator=SimulatorPackages.Read().Active?.Label,adminRetry=AdminGame.Hint});
    }
    private async Task<ToolResult> MasTool(CageActor actor,JsonElement a,string action,CancellationToken stop)
    {
        if(action=="open")
        {
            Fields(a);ShowPageContent("AUTO-MAS",new MasPage(this).Root,null,null);
            return ToolResult.From(new{ok=true,opened=true});
        }
        if(action=="launch")
        {
            Fields(a);
            return ToolResult.From(Reviews.Ask(actor,"选择 AUTO-MAS","请由用户在本机选择程序，核对后再启动。原程序可能自动执行任务。","选择程序",token=>{
                if(!MasPage.LaunchSelected(this))throw Bad("未启动 AUTO-MAS。");
                return Task.FromResult("已提交启动请求。请用 status 确认本机服务。");
            }));
        }
        int port=Mcp.Num(a,"port")??36163;
        using var client=new MasClient(port);
        MasClient.Overview overview;
        try{overview=await client.Read(stop);}
        catch(Exception e) when(!stop.IsCancellationRequested && e is System.Net.Http.HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {throw new CageException("CG595","本机服务未就绪或响应格式不兼容。请先确认程序和端口。",e);}
        if(action is "status" or "queues")
        {
            Fields(a,"port");
            return ToolResult.From(new{ok=true,port,overview.Version,overview.Tasks,count=overview.Queues.Length,
                queues=action=="queues"?overview.Queues:null});
        }
        Fields(a,"port","queue");
        string id=Need(a,"queue",128);
        var queue=overview.Queues.SingleOrDefault(q=>q.Id==id)??throw Bad("找不到所选队列，请先查询 queues。");
        bool start=action=="start";
        if(queue.Blocked!=null || queue.Stopping || (queue.TaskId!=null)==start)
            throw Bad(queue.Blocked??"队列状态不允许当前操作，请刷新。");
        return ToolResult.From(Reviews.Ask(actor,start?"运行一次":"停止任务",
            $"本机 AUTO-MAS · 端口 {port}\n队列 {queue.Name}\n编号 {queue.Id}\n按原程序配置执行，请核对。",
            start?"运行一次":"停止",async token=>{
                using var current=new MasClient(port);
                return await current.Dispatch(queue,start,token);
            }));
    }
}
