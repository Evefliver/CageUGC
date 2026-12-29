using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using static CageUGC.SetupCoach;

namespace CageUGC;

public partial class MainWindow
{
    private SetupReview? reviewQueue;
    private SetupReview Reviews=>reviewQueue??=new SetupReview(this,close.Token);

    internal Task<ToolResult> HandleSetup(CageActor actor,JsonElement request,CancellationToken stop)=>
        Dispatcher.InvokeAsync(()=>SetupOnMain(actor,request,stop),DispatcherPriority.Normal,stop).Task.Unwrap();

    private void OpenTeamPage(int tab)
    {
        if(pageWindow?.Tag is Action<int> select&&PageHost.IsVisible)select(tab);
        else
        {
            CollaborationWindow.PageHost=dialog=>ShowDialogAsPage(dialog,CollaborationNavButton);
            try{CollaborationWindow.Show(this,tab);}finally{CollaborationWindow.PageHost=null;}
        }
    }

    private async Task<ToolResult> SetupOnMain(CageActor actor,JsonElement request,CancellationToken stop)
    {
        if(worker||closing||endingIntegrations)throw Bad("请先打开主工作台。");
        string name=Mcp.Str(request,"name")!;
        JsonElement a=Mcp.Arguments(request);
        string action=Need(a,"action");
        var o=TeamOptions.Load();
        o.Authenticate(actor);
        if(name==Doctor)
        {
            if(action=="approval")return ToolResult.From(Reviews.Status(actor,a));
            Fields(a,"scope");
            return ToolResult.From(await DiagnoseSetup(Mcp.Str(a,"scope")??"all",o,actor,stop));
        }
        if(!SetupEndpoint.Inspect(name,action))
        {
            if(DesktopProtection.Paused)throw Bad("AI 已暂停，配置未改变。");
            if(checkingUpdate&&downloadingUpdate)throw Bad("软件正在更新，请稍后再试。");
            if(Reviews.Busy)throw Bad("请先完成主工作台中正在等待的确认。");
        }
        if(name==Studio)
        {
            if(action=="status")return ToolResult.From(new{ok=true,protectedEditor=StudioGuard.Active,mine=StudioGuard.Owns(actor),
                running=SimulatorWindow.Running,installed=SimulatorPackages.Read().Active?.Ready==true});
            if(action=="begin")
            {
                Fields(a);
                if(StudioGuard.Active||Privileges.Elevated)throw Bad("请使用普通权限并等待上次编辑结束。");
                if(SimulatorPackages.Read().Active?.Ready!=true)throw Bad("请先在「工作台 → 2D 模拟器」安装模拟器。");
                int requester=StudioGuard.Caller.Value;
                if(requester<=0)throw Bad("无法核对编辑请求来源。");
                return ToolResult.From(Reviews.Ask(actor,"让 AI 使用本机 2D 编辑器",
                    "AI 将在本机编辑器中查看、编辑、保存或试玩当前工程。请先保存重要修改。蓝边期间可点「立即接管」，本次授权不包含原神导入或上传。","允许本轮编辑",async token=>{
                    using var peer=System.Diagnostics.Process.GetProcessById(requester);
                    if(peer.HasExited)throw Bad("连接已结束。");
                    var editor=await SimulatorWindow.Open(token);
                    if(peer.HasExited)throw Bad("连接已结束。");
                    StudioGuard.Begin(editor,actor,requester);
                    return "已保护本机编辑器。用 step 传 options，完成后 handoff。";
                }));
            }
            if(action=="release")
            {
                if(!StudioGuard.Owns(actor))throw Bad("本连接未持有编辑权。");
                StudioGuard.Stop();return ToolResult.From(new{ok=true,released=true});
            }
            return await StudioGuard.Step(actor,a,stop);
        }
        if(name==Editor)return await BetterBridge.Execute(actor,a,Reviews,stop);
        if(name==Mas)return await MasTool(actor,a,action,stop);
        if(name==Maintenance)return await Maintain(actor,a,action,stop);
        if(name==Lens)
        {
            EnsureSimulatorPage();
            return await simulatorPage!.LensCommand(a,stop);
        }
        if(name==Team)
        {
            if(action=="open"){Fields(a);OpenTeamPage(3);return ToolResult.From(new{ok=true,opened=true});}
            if(action=="copy_profile")
            {
                Fields(a,"member","revision");TeamSetup.Check(o,actor,a);
                string id=Need(a,"member",30);
                if(id!="local"&&!(id==TeamOptions.Leader&&o.Enabled&&!o.BuiltIn)&&!o.Workers.ContainsKey(id))throw Bad("未找到该成员的连接配置。");
                return ToolResult.From(Reviews.Ask(actor,"复制 MCP 配置",
                    $"角色  {id}\n\n将覆盖剪贴板。多 AI 配置含此角色的凭据，只能粘贴到可信客户端的 MCP 设置里。不会返回给发起请求的 AI。","复制到本机",_=>
                    {
                        var current=TeamOptions.Load();TeamSetup.Check(current,actor,a);
                        Clipboard.SetText(TeamSetup.LocalProfile(current,id));
                        return Task.FromResult(Profiles);
                    }));
            }
            if(action is "apply" or "remove_worker" or "rule" or "remove_rule" && o.Enabled&&Sessions.Child() is int session)
            {
                TeamSetup.Check(o,actor,a);
                var status=await SessionPipe.Request(session,BuiltInAssistant.Tool("cage_team",new{action="status"}),
                    actor:o.LocalOperator(),cancellation:stop);
                if(!status.Succeeded)throw Bad("无法核对分身租约，未更改协作配置。");
                var snapshot=JsonSerializer.Deserialize<JsonElement>(status.Text);
                if(snapshot.TryGetProperty("lease",out var lease)&&lease.ValueKind==JsonValueKind.Object||
                    snapshot.GetProperty("pending").GetArrayLength()!=0)
                    throw Bad("当前还有租约或排队请求。请先用 cage_team 核对并处理，避免中断任务。");
            }
            stop.ThrowIfCancellationRequested();
            var response=ToolResult.From(TeamSetup.Run(actor,a));
            if(!SetupEndpoint.Inspect(name,action)&&pageWindow?.Tag is Action<int> refresh)
            {
                try{refresh(-1);}
                catch(Exception){Store.Log("warning","CG815","配置已写入，请重新打开协作页核对。");}
            }
            return response;
        }
        if(name==Ai)return ToolResult.From(await SessionsPage.Configure(actor,a,Reviews,()=>OpenTeamPage(0),stop));
        if(name==Extensions)
        {
            integrations??=new IntegrationsPage(this);
            return ToolResult.From(await integrations.Configure(actor,a,Reviews,
                ()=>ShowPageContent("扩展",integrations.Root,null,ExtensionsNavButton),stop));
        }
        throw Bad("未知的配置工具。");
    }

    private sealed record Finding(string Scope,string State,string Issue,string Next);
    private async Task<object> DiagnoseSetup(string scope,TeamOptions team,CageActor actor,CancellationToken stop)
    {
        var findings=new List<Finding>();
        bool In(string topic)=>scope=="all"||scope==topic;
        void Add(string topic,string state,string issue,string next)=>findings.Add(new(topic,state,issue,next));
        var facts=new Dictionary<string,object>();
        if(In("desktop"))
        {
            var config=Store.Load();
            if(config.Problem!=null)Add("desktop","blocked","设置文件无法读取。","先说明影响，经用户同意后用 cage_repair_settings，核对 repaired。");
            bool paused=DesktopProtection.Paused;
            if(paused)Add("desktop","blocked","用户已暂停 AI。","保留暂停状态，等待用户恢复。");
            try
            {
                bool enabled=Sessions.Enabled();
                var child=Sessions.Child();
                if(!enabled)Add("desktop","blocked","Windows 子会话尚未启用。","在工作台连接本机分身时核对系统提示，管理员授权由用户完成。");
                else if(child==null||viewing!=child)Add("desktop","idle","主窗口未连接分身画面。","需要分身时再用 cage_connection 的 prepare，检查 ready。");
                facts["desktop"]=new{enabled,paused,connected=viewing.HasValue,control=ControlMode.IsChecked==true,
                    focusedPreview,settingsReadable=config.Problem==null,
                    ocrHelper=File.Exists(AppPaths.Ocr),
                    browser=Workspace.Browser(config.Settings)!=null,game=File.Exists(Workspace.Game(config.Settings))};
            }
            catch(Exception){Add("desktop","unknown","尚未确认 Windows 会话状态。","请在「诊断与维护」核对系统会话和权限。");}
        }
        if(In("team"))
        {
            facts["team"]=new{mode=TeamSetup.Mode(team),workerCount=team.Workers.Count,role=actor.Role,canConfigure=actor.Role!="worker"};
            if(team.Enabled&&team.Workers.Count==0)Add("team","idle","已开启协作，尚无工作成员。","用 cage_team_setup 的 plan 预演添加成员。");
            try
            {
                var routes=DispatchBoard.Read().Routes;
                if(team.Enabled&&routes.Any(r=>r.Worker.Length>0&&!team.Workers.ContainsKey(r.Worker)))
                    Add("team","blocked","有分工引用已移除的成员。","先用 cage_team_setup 的 status 核对，再用 remove_route 移除过期分工。");
            }
            catch(CageException){Add("team","unknown","暂时无法读取任务分工。","请在任务看板查看提示，保留现有文件。");}
        }
        if(In("ai"))
        {
            facts["ai"]=new{componentPresent=CodeDesk.Available,running=codePage?.Running==true,modelTested=false};
            if(!CodeDesk.Available)Add("ai","optional","没有找到本机会话组件。","如需 AI 会话，使用带 components 的完整安装包。");
        }
        if(In("extensions"))
        {
            try
            {
                var settings=ApiPreferences.Load();
                var clients=settings.Clients??[];
                var list=ExtensionSpec.Installed();
                int connected=list.Count(x=>ExtensionHub.Find(x.Id)?.Ready==true);
                var incompatible=team.Enabled?clients.Count(c=>c.Worker==null||!team.Workers.ContainsKey(c.Worker)):0;
                facts["extensions"]=new{apiRunning=integrations?.Serving==true,clients=clients.Length,incompatible,
                    installed=list.Length,connected};
                if(incompatible>0)Add("extensions","blocked","部分本机 API 授权没有对应的工作成员。","用 cage_extension_setup 的 status 核对后按需重新授权。");
                if(settings.AutoStart&&integrations?.Serving!=true)Add("extensions","unknown","已设置自动启动，但本机 API 当前没有运行。","先检查授权和端口，再用 api_start。");
                if(list.Any(x=>ExtensionHub.Find(x.Id) is {Ready:false}))Add("extensions","blocked","存在断开的外部工具。","核对 provider，断开后重新连接并按需开放。");
            }
            catch(Exception){Add("extensions","blocked","无法读取扩展配置。","打开「扩展」查看提示，保留配置并检查程序位置。");}
        }
        if(In("simulator"))
        {
            try
            {
                var studio=SimulatorPackages.Read();
                bool valid=await Task.Run(()=>SimulatorPackages.Usable(studio.Active),stop);
                facts["simulator"]=new{installed=studio.Active?.Label,usable=valid,studio.Automatic,updating=StudioUpdates.Busy,
                    rollback=studio.Previous?.Ready==true};
                if(studio.Active==null)Add("simulator","optional","尚未安装 2D 模拟器。","需要时从工作台的 2D 模拟器页安装。");
                else if(!valid)Add("simulator","blocked","模拟器组件缺失或校验失败。","在组件与更新页回退或重新安装，保留工程目录。");
                else if(studio.Failed)Add("simulator","warning","上次更新未完成，现有组件可用。","查看组件与更新页中的提示，检查网络后重试。");
            }
            catch(CageException){Add("simulator","blocked","组件记录损坏。","在「组件与更新」中重新安装，工程和组件分开保存。");}
        }
        var problem=findings.FirstOrDefault(x=>x.State is "blocked" or "unknown");
        return new{ok=true,scope,ready=problem==null,viewer=true,version=Program.Version,facts,findings,
            next=problem?.Next??findings.FirstOrDefault()?.Next??"所检查的配置未发现异常。请按实际任务验证，不代表所有服务都已启动。",
            guidance=ManualSteps};
    }
}
