using System.Text.Json;
using CageUGC;

internal static partial class StudioTests
{
    private static void Dispatch(Action<bool,string> check,Action<Action,string,string> reject)
    {
        var team=new TeamOptions(true,false,"",new(){{"east",""},{"west",""}},"");
        var manager=CageActor.Configured("coordinator","coordinator",null);
        var user=CageActor.Configured("east","worker",null);
        var other=CageActor.Configured("west","worker",null);
        var primary=DispatchBoard.NewRoute("playtest","offline-A","first","east");
        var fallback=DispatchBoard.NewRoute("playtest","offline-B","second","west");
        var legacy=DispatchBoard.NewRoute("playtest","retired","none","removed");
        var board=new DispatchBoard.State([primary,fallback,legacy],[]);
        object Run(CageActor actor,object input)
        {
            var result=DispatchBoard.Apply(board,team,actor,J(input));
            board=result.Next;
            return result.Result;
        }
        var made=(DispatchBoard.Card)Run(manager,new{action="task_create",title="横版试玩",text="核对跳跃提示"});
        var key=made.Key;
        check(made.Area=="playtest"&&made.Current.State=="queued","local task classified; no execution");
        check(DispatchBoard.Classify("用 OCR 识别截图",null)=="vision"&&
            DispatchBoard.Classify("用 OCR 识别截图","edit")=="edit","explicit area wins");
        var lease=J(new{active=true,lease=new{worker="west"},actors=new[]{new{id="east"}}});
        var choices=DispatchBoard.Rank(board,made,team,lease);
        check(choices.Length==2&&choices[0].Choice==fallback,"lease influences routing and stale workers excluded");
        reject(()=>Run(user,new{action="task_create",title="test",text="test"}),"CG822","worker cannot assign");
        Run(manager,new{action="task_assign",key,revision=1,provider="offline-A",model="first",to="east"});
        reject(()=>Run(other,new{action="task_read",key}),"CG822","other worker cannot read assignment");
        reject(()=>Run(user,new{action="task_update",key,revision=1,state="working"}),"CG821","task compare-and-swap");
        var ready=(DispatchBoard.Card)Run(user,new{action="task_update",key,revision=2,state="failed",progress=60,note="已进测试页"});
        var ranked=DispatchBoard.Rank(board,ready,team);
        check(ranked.Length==1&&ranked[0].Choice==fallback,"do not suggest failed pair again");
        check(DispatchBoard.Rank(board,ready,team,default,[new CodeDesk.Conversation("1","sample","出错",
            "offline-B","second",null,"west")]).Length==0,"withhold failed conversation when choosing replacement");
        var moved=(DispatchBoard.Card)Run(manager,new{action="task_assign",key,revision=3,provider="offline-B",model="second",to="west"});
        check(moved.Current is {Progress:60,State:"handoff",Note:"已进测试页"}&&moved.Worker=="west","handoff retains progress and reason");
        reject(()=>Run(user,new{action="task_update",key,revision=4,state="done"}),"CG822","previous worker cannot complete the task");
        var finished=(DispatchBoard.Card)Run(other,new{action="task_update",key,revision=4,state="done"});
        check(finished.Current.Progress==100&&finished.History.Length==4,"completion and visible history");
        reject(()=>Run(other,new{action="task_update",key,revision=5,state="archived"}),"CG822","archive requires manager");
        Run(manager,new{action="task_update",key,revision=5,state="archived"});
        check(J(Run(manager,new{action="tasks"})).GetProperty("tasks").GetArrayLength()==0,"closed task hidden by default");
        reject(()=>DispatchBoard.NewRoute("edit","untrusted","sk-placeholder",""),"CG822","no credential in route fields");
        check(!ToolResult.From(new{testPassed=false}).Succeeded&&!ToolResult.From(new{switched=false}).Succeeded&&
            !ToolResult.From(new{completed=false}).Succeeded&&ToolResult.From(new{completed=0}).Succeeded,
            "tool verdict flags distinguish false from numeric progress");
    }
}
