using System.Text.Json;
using static CageUGC.SetupCoach;

namespace CageUGC;

internal static class SetupEndpoint
{
    internal static async Task<ToolResult> Route(CageActor actor,JsonElement request,CancellationToken stop)
    {
        string name=Mcp.Str(request,"name")??"";
        var args=Mcp.Arguments(request);
        Validate(name,args);
        if(name==Doctor && Mcp.Str(args,"action")=="guide")
        {
            Fields(args,"scope");
            string scope=Mcp.Str(args,"scope")??"all";
            return ToolResult.From(new{ok=true,scope,advice=Advice(scope),guidance=ManualSteps});
        }
        try
        {
            return await SessionPipe.Request(checked((int)Sessions.Console),request,true,actor,stop).ConfigureAwait(false);
        }
        catch(CageException e) when(e.Code is "CG112" or "CG111"&&name==Doctor&&Mcp.Str(args,"action")=="check")
        {
            Fields(args,"scope");
            return ToolResult.From(new{ok=true,ready=false,viewer=false,version=Program.Version,
                findings=new[]{new{code=e.Code,state="unavailable",issue="未能连接同一安装目录的主工作台。"}},
                next="请先打开与此 MCP 配置相同目录的 CageUGC，核对 Windows 用户与权限，再检查一次。未对分身或组件下结论。"});
        }
    }

    internal static bool Inspect(string name,string action)=>name==Studio&&action is "status" or "release" || name==Lens&&action is "frame" or "status" ||
        name==Maintenance&&action is "status" or "check_update" || name==Editor&&BetterBridge.ReadOnly(action) ||
        name==Mas&&action is "status" or "queues" || name==Doctor||name==Team&&action is "status" or "plan"||
        name==Extensions&&action is "status" or "tools"||name==Ai&&action is "status" or "threads";
    internal static async Task<ToolResult> Dispatch(CageActor actor,JsonElement request,
        Func<CageActor,JsonElement,CancellationToken,Task<ToolResult>> handler,CancellationToken stop)
    {
        string name=Mcp.Str(request,"name")??"";
        JsonElement a=Mcp.Arguments(request);
        if(!Handles(name))throw Bad("未找到配置工具。");
        Validate(name,a);
        string action=Need(a,"action");
        if(actor.Role is not ("single" or "coordinator" or "worker"))throw Bad("请使用本机 MCP 连接。");
        try{TeamOptions.Load().Authenticate(actor);}
        catch(CageException e) when(name==Doctor&&action=="check"&&e.Code is "CG801" or "CG802")
        {
            return ToolResult.From(new{ok=true,ready=false,viewer=true,findings=new[]{new{code=e.Code,state="blocked",issue=e.Message}},
                next="请用户在「多 AI 协作 › 连接与调度」核对当前角色与客户端配置。不要清空数据。"});
        }
        if(actor.Role=="worker"&&!(name==Editor&&BetterBridge.ReadOnly(action)||name==Doctor||name==Team&&action is "status" or "plan"))
            throw new CageException("CG803","此操作需要单 AI 或已认证的外部调度者。工作 AI 只能查协作状态、预演和诊断。");
        if(DesktopProtection.Paused&&!Inspect(name,action))throw new CageException("CG310","AI 已暂停，配置未改变。");
        stop.ThrowIfCancellationRequested();
        return await handler(actor,request,stop).ConfigureAwait(false);
    }
}
