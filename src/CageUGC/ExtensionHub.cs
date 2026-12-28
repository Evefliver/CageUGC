using System.Text.Json;

namespace CageUGC;

internal static class ExtensionHub
{
    internal const string Name="cage_extension";
    private static readonly object Gate=new();
    private static readonly Dictionary<string,ExtensionConnection> Online=new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<(string Provider,string Tool)> Shared=[];
    internal static async Task<ExtensionConnection> Connect(ExtensionSpec spec,CancellationToken stop)
    {
        var client=await ExtensionConnection.Connect(spec,stop).ConfigureAwait(false);
        bool added;
        lock(Gate)added=Online.TryAdd(spec.Id,client);
        if(added)return client;
        await client.DisposeAsync().ConfigureAwait(false);
        throw ExtensionSpec.Bad("该扩展已连接。");
    }
    internal static ExtensionConnection? Find(string id)
    {lock(Gate)return Online.GetValueOrDefault(id);}
    internal static bool IsShared(string provider,string tool)
    {lock(Gate)return Shared.Contains((provider,tool));}
    internal static void Share(string provider,string tool,bool enabled)
    {
        lock(Gate)
        {
            if(!Online.TryGetValue(provider,out var client)||!client.Ready||!client.Methods.Any(x=>x.Name==tool))
                throw ExtensionSpec.Bad("工具或连接已失效。");
            if(enabled)Shared.Add((client.Spec.Id,tool));else Shared.Remove((client.Spec.Id,tool));
        }
    }
    internal static async Task Disconnect(string id)
    {
        ExtensionConnection? client;
        lock(Gate)
        {
            if(!Online.Remove(id,out client))return;
            Shared.RemoveWhere(x=>x.Provider==client.Spec.Id);
        }
        await client.DisposeAsync().ConfigureAwait(false);
    }
    internal static async Task CloseAll()
    {
        string[] providers;lock(Gate)providers=[..Online.Keys];
        await Task.WhenAll(providers.Select(Disconnect)).ConfigureAwait(false);
    }
    internal static object ListShared()
    {
        lock(Gate)
        {
            var tools=Online.Values.Where(p=>p.Ready)
                .SelectMany(p=>p.Methods.Where(t=>Shared.Contains((p.Spec.Id,t.Name))).Select(t=>
                    new{provider=p.Spec.Id,tool=t.Name,description=t.Description[..Math.Min(512,t.Description.Length)]})).ToArray();
            return new{tools,external=true};
        }
    }
    internal static async Task<ToolResult> Dispatch(JsonElement args,CancellationToken stop)
    {
        string action=Mcp.Str(args,"action")??"list";
        if(action=="list")return ToolResult.From(ListShared());
        string? provider=Mcp.Str(args,"provider"),tool=Mcp.Str(args,"tool");
        ExtensionConnection? connection;
        lock(Gate)
        {
            if(provider==null||tool==null||!Shared.Contains((provider,tool))||
                !Online.TryGetValue(provider,out connection)||!connection.Ready)
                throw ExtensionSpec.Bad("此工具没有开放，或扩展未连接。");
        }
        if(action=="describe")
        {
            var t=connection.Methods.Single(x=>x.Name==tool);
            return new ToolResult(JsonSerializer.Serialize(new{external=true,provider,tool,t.Description,t.InputSchema},Store.Wire));
        }
        if(action!="call")throw ExtensionSpec.Bad("扩展支持 list、describe、call。");
        if(DesktopProtection.Paused)throw new CageException("CG310","AI 已暂停。");
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(stop);
        var watch=DesktopProtection.WatchPause(operation);
        try
        {
            var input=args.TryGetProperty("input",out var values)?values:JsonSerializer.SerializeToElement(new{});
            return await connection.Call(tool,input,operation.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(!stop.IsCancellationRequested){throw new CageException("CG310","扩展已停止等待，请核实外部程序状态。");}
        catch(Exception e) when(e is IOException or System.Net.Http.HttpRequestException or JsonException)
        {throw ExtensionSpec.Bad("扩展通讯中断，请先核实结果。");}
        finally{await operation.CancelAsync();await watch.ConfigureAwait(false);}
    }
}
