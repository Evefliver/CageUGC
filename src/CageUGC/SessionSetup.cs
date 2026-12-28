using System.Text.Json;
using static CageUGC.SetupCoach;

namespace CageUGC;

internal sealed partial class CodeDeskPage
{
    private string? assistedDraft;
    private string? assistedText;
    private string? assistedTask;
    private int assistedRevision;
    private string? assistedOwner;
    private object SessionState()=>new{ok=true,running=Running,busy,version=CodeDesk.Version,
        project=Path.GetFileName(Path.TrimEndingDirectorySeparator(Running?desk.Project:path.Text)),
        cachedThreads=Candidates.Length,hasDraft=draft.Text.Length>0,modelTested=false,
        next=Running?"用 threads 核对会话，providers 打开接入管理。服务运行不代表供应商已登录。":Advice("ai"),guidance=ManualSteps};

    private static DispatchBoard.Card TaskCard(string key,int version)
    {
        var card=DispatchBoard.Read().Tasks.SingleOrDefault(c=>c.Key==key);
        return card!=null&&card.Revision==version?card:throw Bad("请先用 cage_shared 的 task_read 核对任务与 revision。");
    }
    private void CheckAvailable()
    {
        if(busy||lifetime.IsCancellationRequested)throw Bad("会话正在处理其他请求，请稍后再查。");
    }
    private void VerifyDraft(string id,CageActor actor)
    {
        if(assistedDraft!=id||actor.Instance!=assistedOwner||assistedText==null||draft.Text!=assistedText)
            throw Bad("草稿来自另一连接或已更改，不会代发或覆盖。请先在界面核对草稿。");
        if(assistedTask!=null)TaskCard(assistedTask,assistedRevision);
    }

    internal async Task<object> Configure(CageActor actor,JsonElement a,SetupReview review,Action show,CancellationToken token)
    {
        string action=Need(a,"action");
        if(action=="status"){Fields(a);return SessionState();}
        CheckAvailable();
        if(review.Busy&&action!="threads")throw Bad("请先完成正在等待的本机确认。");
        if(action=="draft")
        {
            string message;
            DispatchBoard.Route? route=null;
            string? task=Mcp.Str(a,"key");
            int rev=0;
            if(task!=null)
            {
                Fields(a,"key","revision","draftId");
                var item=TaskCard(task,rev=Number(a,"revision"));
                message=TaskText(item);
                route=item.Current.Assignment;
            }
            else
            {
                Fields(a,"text","draftId");
                message=Mcp.Str(a,"text")?.Trim()??"";
            }
            if(message.Length<1||message.Length>draft.MaxLength||message.Contains('\0'))throw Bad("草稿长度需为 1–18000 字。");
            if(draft.Text.Length>0)VerifyDraft(Mcp.Str(a,"draftId")??"",actor);
            show();
            taskNote=task==null?null:message;pendingRoute=route;
            draft.Text=message;
            assistedText=draft.Text;assistedTask=task;assistedRevision=rev;assistedOwner=actor.Instance;
            assistedDraft=Guid.NewGuid().ToString("N");
            ShowClient(false);MatchTask();
            Tell("AI 已准备草稿，尚未发送。");
            return new{ok=true,draftId=assistedDraft,characters=message.Length,sent=false,assignment=route,
                next="核对草稿。只有用户要求发送时才用 submit，传 draftId 和 thread 申请确认。"};
        }
        if(action=="start")
        {
            Fields(a,"folder");
            string folder=Mcp.Str(a,"folder")??path.Text;
            if(string.IsNullOrWhiteSpace(folder)||folder.Any(char.IsControl)||folder.Length>1024)throw Bad("请指定有效的本机项目目录。");
            if(Running)
            {
                if(!string.Equals(Path.TrimEndingDirectorySeparator(Store.Resolve(folder)),desk.Project,StringComparison.OrdinalIgnoreCase))
                    throw Bad("服务已在其他目录运行。不会自动中断当前任务。");
                return SessionState();
            }
            busy=true;Update();
            try
            {
                await desk.Start(folder,token);
                path.Text=desk.Project;
                await Refresh();
                return new{ok=true,running=Running,project=Path.GetFileName(desk.Project),threads=Candidates.Length,modelTested=false,
                    next="用 providers 打开本机接入管理，用户登录后再核对可用模型。"};
            }
            finally{busy=false;Update();}
        }
        if(!Running)throw Bad("会话服务未运行。先用 start，或仅用 draft 准备草稿。");
        if(action=="stop")
        {
            Fields(a);
            var origin=desk.Origin;
            return review.Ask(actor,"停止 AI 会话服务","运行中的任务和终端将中断。项目和会话记录保留。","停止",_=>
            {
                CheckAvailable();
                if(!Running||desk.Origin!=origin)throw Bad("服务已变化。");
                EndService();Update();
                return Task.FromResult("会话服务已停止，记录保留。");
            });
        }
        busy=true;Update();
        try
        {
            if(action=="providers")
            {
                Fields(a);show();await Navigate("/settings/providers");
                return new{ok=true,navigationRequested=true,
                    next="在「接入管理」核对供应商。可以说明后代为切换页面或选择实例，登录、验证码和账户授权由用户完成。未验证模型可用性。"};
            }
            await Refresh();
            if(action=="threads")
            {
                Fields(a);
                return new{ok=true,threads=Candidates.Select(t=>new{thread=t.Id,t.Title,t.Worker,t.Provider,t.Model,t.Status,t.Desktop}),
                    next="只使用返回的编号。bind 是会话分工，不会向客户端授予 MCP 凭据。"};
            }
            bool create=action=="submit"&&Mcp.Flag(a,"create")==true;
            if(create&&Mcp.Str(a,"thread")!=null)throw Bad("新会话不能同时指定已有 thread。");
            var thread=create?null:Candidates.SingleOrDefault(t=>t.Id==Mcp.Str(a,"thread"))??throw Bad("请从 threads 中选择当前会话编号。");
            if(action=="submit")
            {
                Fields(a,"thread","draftId","create");
                string id=Need(a,"draftId");
                VerifyDraft(id,actor);
                string text=draft.Text;
                if(pendingRoute!=null&&(thread==null||!DispatchBoard.Matches(thread,pendingRoute)))
                    throw Bad("目标与看板分工不一致，请核对关联成员和模型。");
                string target=thread==null?"默认模型的新会话":thread.Title+" · "+thread.Provider+" / "+thread.Model;
                var origin=desk.Origin;
                return review.Ask(actor,"向 AI 发送任务",$"目标  {target}\n目录  {desk.Project}\n模型可能使用额度并操作项目文件。请核对完整草稿。\n\n{text}","发送任务",async stop=>
                {
                    CheckAvailable();
                    if(!Running||desk.Origin!=origin)throw Bad("服务已变化。");
                    busy=true;Update();
                    try
                    {
                        if(thread!=null)
                        {
                            var now=(await desk.Threads(stop)).SingleOrDefault(t=>t.Id==thread.Id);
                            if(now==null||now.Model!=thread.Model||now.Worker!=thread.Worker||now.Provider!=thread.Provider)
                                throw Bad("会话的模型或工作成员已变化，请核对后重新发送。");
                        }
                        VerifyDraft(id,actor);
                        assistedDraft=null;
                        await desk.Submit(text,thread,stop);
                        if(draft.Text==text)draft.Clear();
                        Tell("任务已提交，可进入对话查看进展。");
                        return "任务已提交。请用 threads 查看进展，不要重复发送。";
                    }
                    finally{busy=false;Update();}
                });
            }
            if(thread==null)throw Bad("未选择会话。");
            threads.SelectedItem=thread;
            if(action=="open")
            {
                Fields(a,"thread");
                if(thread.Route==null)throw Bad("当前会话没有可打开的本机路径。");
                show();await Navigate(thread.Route);
                return new{ok=true,navigationRequested=true,thread=thread.Id};
            }
            if(action is "bind" or "unbind")
            {
                if(action=="bind")Fields(a,"worker","thread");else Fields(a,"thread");
                desk.Assign(thread.Id,action=="bind"?Need(a,"worker",30):null);
            }
            else if(action=="switch")
            {
                Fields(a,"thread","provider","model");
                if(thread.Status=="运行中")throw Bad("会话正在运行，请等到空闲后切换。");
                await desk.Switch(thread,Need(a,"provider",120),Need(a,"model"),token);
            }
            else throw Bad("未识别的会话操作。");
            await Refresh();
            var result=Candidates.SingleOrDefault(t=>t.Id==thread.Id)??throw Bad("未能回读会话，请检查后再决定是否重试。");
            bool matched=action=="switch"?result.Provider==Mcp.Str(a,"provider")&&result.Model==Mcp.Str(a,"model"):
                result.Worker==(action=="bind"?Mcp.Str(a,"worker"):"");
            return new{ok=matched,verified=matched,thread=result.Id,result.Provider,result.Model,result.Worker};
        }
        finally{busy=false;Update();}
    }
}
