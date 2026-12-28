using System.Text.Json;
using static CageUGC.SetupCoach;

namespace CageUGC;

internal static class TeamSetup
{
    internal static string Mode(TeamOptions o)=>!o.Enabled?"single":o.BuiltIn?"builtin":"external";
    internal static string Revision(TeamOptions o)=>o.Revision.Length==0?"new":o.Revision;
    internal static void Check(TeamOptions o,CageActor actor,JsonElement args)
    {
        o.Authenticate(actor);
        if(actor.Role=="worker")throw Bad("工作 AI 不能修改协作配置，请联系调度者。");
        if(Mcp.Str(args,"revision")!=Revision(o))throw Bad("请先用 status 读取配置，传回最新的 revision 再修改。");
    }

    internal static object Status(TeamOptions o,CageActor actor)
    {
        o.Authenticate(actor);
        var board=DispatchBoard.Read();
        return new{ok=true,mode=Mode(o),revision=Revision(o),caller=new{actor.Id,actor.Role},
            canConfigure=actor.Role!="worker",members=o.Workers.Keys.Order().ToArray(),
            rules=o.DisplayRules().ToArray(),routes=board.Routes,tasks=board.Tasks.Length,
            areas=DispatchBoard.Areas.Keys.Where(n=>n!="auto"),
            next=o.Enabled?"用 cage_team 的 status 检查租约和在线成员。配置成员不等于客户端已经上线。":Advice("team"),
            guidance=ManualSteps};
    }
    private static void ValidateId(string id)
    {
        if(!TeamOptions.ValidName(id)||id.ToLowerInvariant() is "local" or "operator" or "builtin" or "coordinator")
            throw Bad("成员编号使用 1–30 个英文字母、数字、短横线和下划线，以字母或数字开头，不能使用内置角色名。");
    }
    private sealed record Plan(string Mode,string Self,string[] Additions);
    private static Plan Preview(TeamOptions o,JsonElement args)
    {
        Fields(args,"mode","members","self","revision");
        string mode=Mcp.Str(args,"mode")??Mode(o);
        if(mode is not ("single" or "builtin" or "external"))throw Bad("模式无效。");
        var members=Mcp.StringArray(args,"members");
        var all=new HashSet<string>(o.Workers.Keys,StringComparer.OrdinalIgnoreCase);
        var additions=new List<string>();
        foreach(string id in members)
        {
            ValidateId(id);
            if(o.Workers.ContainsKey(id))continue;
            if(!all.Add(id))throw Bad("请使用不重复的成员编号，区分大小写也不要重名。");
            additions.Add(id);
        }
        if(all.Count>12)throw Bad("最多 12 位工作 AI。");
        string? self=Mcp.Str(args,"self");
        if(mode=="builtin")
        {
            if(self==null||(!o.Workers.ContainsKey(self)&&!additions.Contains(self)))
                throw Bad("内置调度请用 self 指定当前 AI 要担任的工作成员。切换后由用户管理调度与授权。");
        }
        else if(self!=null)throw Bad("仅内置调度使用 self。");
        return new(mode,self??(mode=="single"?"local":"coordinator"),[..additions]);
    }

    internal static object Run(CageActor actor,JsonElement args)
    {
        var o=TeamOptions.Load();
        o.Authenticate(actor);
        string action=Need(args,"action");
        if(action=="status"){Fields(args);return Status(o,actor);}
        if(action=="plan")
        {
            var p=Preview(o,args);
            return new{ok=true,preview=true,revision=Revision(o),from=Mode(o),mode=p.Mode,self=p.Self,add=p.Additions,
                existing=o.Workers.Keys.Order(),canApply=actor.Role!="worker",
                impact="保留已有成员和凭据。模式或成员改变后将清空旧租约和排队申请；不自动启动客户端。",
                next=p.Mode=="builtin"?"先准备所需成员和外部授权。应用后当前连接改为工作成员，用户在「连接与调度」中审批。":
                    "只在需要变更时按计划传入相同字段和 revision 执行 apply。"+Profiles};
        }
        Check(o,actor,args);
        if(action is "route" or "remove_route")
        {
            Fields(args,"revision","area","provider","model","worker");
            var route=DispatchBoard.NewRoute(Need(args,"area"),Mcp.Str(args,"provider")??"",Mcp.Str(args,"model")??"",Mcp.Str(args,"worker")??"");
            DispatchBoard.Configure(route,action=="remove_route",o.Revision,actor);
            return new{ok=true,revision=Revision(o),routes=DispatchBoard.Read().Routes,
                next="分工仅提供任务匹配建议。用 cage_shared 的 task_suggest 和 task_assign 查看并实际指派。"};
        }
        var plan=action=="apply"?Preview(o,args):null;
        if(plan!=null && plan.Mode==Mode(o)&&plan.Additions.Length==0)
            return new{ok=true,changed=false,revision=Revision(o),mode=Mode(o),self=actor.Id,next="配置已相同，现有租约保留。"};
        var updated=TeamOptions.Update(current=>
        {
            Check(current,actor,args);
            var workers=new Dictionary<string,string>(current.Workers,StringComparer.Ordinal);
            string key=current.Key.Length==0?TeamOptions.Token():current.Key;
            if(plan!=null)
            {
                foreach(string id in plan.Additions)workers.Add(id,TeamOptions.Token());
                return current with{Key=key,Workers=workers,Enabled=plan.Mode!="single",BuiltIn=plan.Mode=="builtin"};
            }
            if(action=="remove_worker")
            {
                Fields(args,"revision","worker");
                string worker=Need(args,"worker");
                if(!workers.Remove(worker))throw Bad("成员不存在。");
                if((ApiPreferences.Load().Clients??[]).Any(c=>c.Worker==worker)||
                    DispatchBoard.Read().Routes.Any(r=>r.Worker==worker))
                    throw Bad("该成员仍绑定了 API 或分工，请先撤销或重新分配。");
                return current with {Workers=workers};
            }
            if(action is not ("rule" or "remove_rule"))throw Bad("未知协作操作。");
            if(action=="rule")Fields(args,"revision","rule","priority","defaultSeconds","maxSeconds","maxTotalSeconds");
            else Fields(args,"rule","revision");
            string name=Need(args,"rule");
            var rules=(current.Rules??[]).Where(r=>!r.Name.Equals(name,StringComparison.OrdinalIgnoreCase)).ToList();
            if(action=="rule")
            {
                var rule=new LeaseRule(name,Number(args,"priority"),Number(args,"defaultSeconds"),Number(args,"maxSeconds"),Number(args,"maxTotalSeconds"));
                LeaseRule.Validate(rule);
                if(rules.Count>=12)throw Bad("最多 12 条自定义规则。");
                rules.Add(rule);
            }
            else if(rules.Count==(current.Rules?.Length??0))throw Bad("找不到自定义规则。默认 standard 规则始终可用。");
            return current with {Key=key,Rules=[..rules]};
        });
        return new{ok=true,changed=true,mode=Mode(updated),self=plan?.Self??actor.Id,revision=Revision(updated),
            members=updated.Workers.Keys.Order(),rules=updated.DisplayRules().ToArray(),
            leasesReset=true,canConfigure=!updated.BuiltIn,
            next=updated.BuiltIn?"当前连接将作为工作 AI。请用户在「多 AI 协作 › 连接与调度」复制每位成员的配置并审批租约。":
                !updated.Enabled?"当前为单 AI 模式。原多 AI 客户端需改回单 AI 配置。":
                "本连接担任外部调度者。用 copy_profile 准备 coordinator 和各成员的下次连接配置。"+Profiles};
    }

    // Transition only this live stdio connection, only on its own successful
    // apply. Other processes have to reconnect with a credential of their own.
    internal static CageActor Handoff(CageActor prior,JsonElement args,ToolResult result)
    {
        if(!result.Succeeded||Mcp.Str(args,"action")!="apply"||prior.Role is not ("single" or "coordinator"))return prior;
        var reply=JsonSerializer.Deserialize<JsonElement>(result.Text);
        if(Mcp.Flag(reply,"changed")!=true)return prior;
        var state=TeamOptions.Load();
        if(Revision(state)!=Mcp.Str(reply,"revision")||Mode(state)!=Mcp.Str(reply,"mode"))return prior;
        string self=Need(reply,"self");
        var actor=!state.Enabled?prior with {Id="local",Role="single",Token=null}:
            !state.BuiltIn?prior with {Id=TeamOptions.Leader,Role="coordinator",Token=state.Key}:
            prior with {Id=self,Role="worker",Token=state.Workers[self]};
        state.Authenticate(actor);
        return actor;
    }

    internal static string LocalProfile(TeamOptions o,string id)
    {
        var entry=new Dictionary<string,object>
        {
            ["command"]=Path.Combine(AppContext.BaseDirectory,"CageUGC.exe"),["args"]=new[]{"mcp","--auto"}
        };
        if(id!="local")
        {
            bool leader=id==TeamOptions.Leader;
            string token=leader&&!o.BuiltIn&&o.Enabled?o.Key:
                o.Workers.TryGetValue(id,out var t)?t:throw Bad("成员或调度者配置不存在。");
            entry["env"]=new Dictionary<string,string>{{"CAGE_AI_ID",id},{"CAGE_AI_ROLE",leader?"coordinator":"worker"},{"CAGE_AI_TOKEN",token}};
        }
        return JsonSerializer.Serialize(new{mcpServers=new{cageugc=entry}},Store.Json);
    }
}
