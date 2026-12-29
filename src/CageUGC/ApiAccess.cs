using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CageUGC;

[Flags]
internal enum ApiScope { Status=1, Screen=2, Control=4, Audio=8, Simulator=16, Extensions=32, Editor=64 }

internal sealed record ClientGrant(string Name,string Digest,ApiScope Scopes,string? Worker)
{
    internal static string Hash(string key)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    internal static (ClientGrant Grant,string Key) Issue(string name,ApiScope scopes,string? worker=null)
    {
        if(!TeamOptions.ValidName(name))throw Problem("接入名称用 1–30 个字母、数字、下划线或短横线。");
        if(worker!=null&&!TeamOptions.Load().Workers.ContainsKey(worker))throw Problem("协作成员不存在。");
        string key="cg1_"+Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        if(scopes.HasFlag(ApiScope.Control))scopes|=ApiScope.Screen;
        return(new(name,Hash(key),scopes|ApiScope.Status,worker),key);
    }
    internal bool Accepts(string value)=>value.Length==68&&value.StartsWith("cg1_",StringComparison.Ordinal)&&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Digest),Encoding.ASCII.GetBytes(Hash(value)));
    internal static CageException Problem(string text)=>new("CG590",text);
    internal bool Allows(string name)=>name switch
    {
        "cage_status" or "cage_key_list" or "cage_guard" =>true,
        "cage_team"=>Worker!=null,
        "cage_screenshot" or "cage_window_capture" or "cage_ocr" or "cage_windows" or "cage_window_view" or "cage_desktop_watch" or
            "cage_anchor_list" or "cage_page_state" or "cage_page_wait" or "cage_genshin_state" or "cage_miliastra_state"=>
            Scopes.HasFlag(ApiScope.Screen),
        "cage_live" or "cage_operate" or "cage_desktop_action" or "cage_window_switch" or "cage_input" or "cage_key_hold" or
            "cage_input_combo" or "cage_mouse_hold" or "cage_drag" or "cage_long_drag" or "cage_ui" or "cage_browser" or
            "cage_qx" or "cage_flow_run" or "cage_workflow_run" or "cage_workflow_list" or Checkpoint.Name=>
            Scopes.HasFlag(ApiScope.Control),
        "cage_audio_listen" or "cage_audio_status" or "cage_audio_start" or "cage_audio_read" or "cage_audio_stop"=>
            Scopes.HasFlag(ApiScope.Audio),
        SetupCoach.Editor=>Scopes.HasFlag(ApiScope.Editor),
        SimulatorTool.Name=>Scopes.HasFlag(ApiScope.Simulator),
        "cage_extension"=>Scopes.HasFlag(ApiScope.Extensions),
        _=>false
    };
}

internal sealed record ApiPreferences(int Port=46281,bool AutoStart=false,ClientGrant[]? Clients=null)
{
    private static string FileName=>Path.Combine(Store.Root,"Extensions","local-api.json");
    internal static ApiPreferences Load()
    {
        if(!File.Exists(FileName))return new();
        if(new FileInfo(FileName).Length>32768)throw ClientGrant.Problem("接入设置过大。");
        var stored=JsonSerializer.Deserialize<ApiPreferences>(File.ReadAllBytes(FileName),Store.Wire)
            ??throw ClientGrant.Problem("接入设置损坏。");
        stored.Check();return stored;
    }
    private void Check()
    {
        var clients=Clients??[];
        if(Port is <1024 or >65535||clients.Length>24||clients.Any(c=>!TeamOptions.ValidName(c.Name)||c.Digest is not {Length:64}||
            !c.Digest.All(Uri.IsHexDigit)||(int)c.Scopes is <1 or >127 || c.Worker!=null&&!TeamOptions.ValidName(c.Worker))||
            clients.Select(c=>c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=clients.Length)
            throw ClientGrant.Problem("端口或授权配置无效。最多支持 24 个接入程序。");
    }
    internal void Save(){Check();AtomicJson.Write(FileName,this);}
}

internal sealed class ApiConnection : IAsyncDisposable
{
    private readonly CancellationTokenSource closed=new();
    private readonly SemaphoreSlim calls=new(6,6);
    private readonly SemaphoreSlim actions=new(1,1);
    private readonly LiveControl live;
    private readonly CageActor actor;
    private bool audio;
    internal ClientGrant Grant {get;}
    internal ApiConnection(ClientGrant grant)
    {
        Grant=grant;
        var group=TeamOptions.Load();
        string id=Guid.NewGuid().ToString("N");
        if(group.Enabled)
        {
            if(grant.Worker==null||!group.Workers.TryGetValue(grant.Worker,out string? credential))
                throw ClientGrant.Problem("多 AI 模式下，请在「扩展」中将此接入绑定到一位协作成员。");
            actor=new(grant.Worker,"worker",id,credential);
        }
        else actor=new("local","single",id,null);
        actor=actor with {ModelLabel=grant.Name};
        live=new(null,actor,closed.Token);
    }
    internal void CheckIdentity()=>TeamOptions.Load().Authenticate(actor);

    internal async Task<ToolResult> Call(string tool,JsonElement args,CancellationToken stop)
    {
        if(!Grant.Allows(tool)||args.ValueKind!=JsonValueKind.Object)
            throw ClientGrant.Problem("没有授予当前能力，或参数不是对象。");
        CheckIdentity();
        if(tool==SimulatorTool.Name && Mcp.Str(args,"action")=="package" && !Grant.Scopes.HasFlag(ApiScope.Editor))
            throw ClientGrant.Problem("生成独立关卡还需要离线编辑器权限。");
        if(tool=="cage_qx" && Mcp.Str(args,"action")=="importLevel" && !Grant.Scopes.HasFlag(ApiScope.Simulator))
            throw ClientGrant.Problem("导入测试关还需要模拟器授权。");
        if(tool==SetupCoach.Editor && !BetterBridge.ReadOnly(Mcp.Str(args,"action")))
            throw ClientGrant.Problem("外部 API 只能读取已绑定的离线编辑器。");
        if(tool is "cage_screenshot" or "cage_window_capture" && Mcp.Flag(args,"save")==true)
            throw ClientGrant.Problem("外部截图请从返回值读取，不直接写入分身磁盘。");
        if(tool=="cage_team"&&Mcp.Str(args,"action") is not ("status" or "request" or "cancel" or "renew" or "release"))
            throw ClientGrant.Problem("外部客户端只能管理自己的租约。");
        bool concurrent=tool is "cage_status" or "cage_guard" or "cage_live" or "cage_desktop_watch" or "cage_team" ||
            tool==Checkpoint.Name&&!Checkpoint.Executes(args)||CloneAudio.IsTool(tool);
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(stop,closed.Token);
        operation.CancelAfter(TimeSpan.FromSeconds(tool==SimulatorTool.Name?480:133));
        if(!await calls.WaitAsync(0,operation.Token))throw new CageException("CG591","当前客户端的请求过多。");
        bool acquired=false;
        try
        {
            if(!concurrent)
            {
                if(!await actions.WaitAsync(0,operation.Token))throw new CageException("CG591","同一客户端还有一条操作在执行。");
                acquired=true;
            }
            var request=BuiltInAssistant.Tool(tool,args);
            var response=tool=="cage_live"?await live.Handle(args,operation.Token).ConfigureAwait(false):
                await Mcp.Route(null,actor,request,operation.Token).ConfigureAwait(false);
            if(tool=="cage_audio_start"&&response.Succeeded)audio=true;
            if(tool=="cage_audio_stop"&&response.Succeeded)audio=false;
            return response;
        }
        finally{if(acquired)actions.Release();calls.Release();}
    }
    public async ValueTask DisposeAsync()
    {
        await closed.CancelAsync();
        for(int i=0;i<6;i++)await calls.WaitAsync().ConfigureAwait(false);
        await live.DisposeAsync();
        async Task Try(string name,object? args=null)
        {
            using var limit=new CancellationTokenSource(1200);
            try { await Mcp.Route(null,actor,BuiltInAssistant.Tool(name,args),limit.Token); } catch { }
        }
        if(audio)await Try("cage_audio_stop");
        if(actor.Role=="worker"){await Try("cage_team",new{action="cancel"});await Try("cage_team",new{action="release"});}
        closed.Dispose();calls.Dispose();actions.Dispose();
    }
}
