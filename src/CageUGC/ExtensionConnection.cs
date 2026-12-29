using System.Text.Json.Nodes;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace CageUGC;

// A separate client connection per user-approved provider. Only tool discovery
// and invocation are implemented. No sampling, host files, prompts or shell.
internal sealed class ExtensionConnection : IAsyncDisposable
{
    private const int MaxResponse=8*1024*1024;
    private static readonly string[] Versions=["2025-11-25","2025-06-18","2025-03-26","2024-11-05"];
    private readonly SemaphoreSlim gate=new(1,1);
    private readonly CancellationTokenSource closed=new();
    private readonly StudioProcess? process;
    private readonly HttpClient? client;
    private string? sessionId,version;
    private int lastId;
    internal readonly ExtensionSpec Spec;
    internal ExtensionMethod[] Methods {get;private set;}=[];
    internal bool Ready=>!closed.IsCancellationRequested&&(process==null||!process.Child.HasExited);
    private static CageException Bad(string text)=>ExtensionSpec.Bad(text);
    private ExtensionConnection(ExtensionSpec spec,string? editorWorkspace)
    {
        Spec=spec;
        if(spec.Transport=="stdio")
        {
            string exe=spec.ProgramPath();
            process=new StudioProcess(exe,spec.Directory??Path.GetDirectoryName(exe)!,spec.Args??[],true,editorWorkspace);
            process.Child.BeginErrorReadLine();
        }
        else
        {
            var endpoint=ExtensionSpec.Endpoint(spec.Url);
            var handler=new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false,UseProxy=!endpoint.IsLoopback};
            client=new(handler){BaseAddress=endpoint,MaxResponseContentBufferSize=MaxResponse,Timeout=Timeout.InfiniteTimeSpan};
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            if(spec.Transport=="mcp-http")client.DefaultRequestHeaders.Accept.ParseAdd("text/event-stream");
            if(spec.TokenEnv!=null)
            {
                string? secret=Environment.GetEnvironmentVariable(spec.TokenEnv);
                if(string.IsNullOrWhiteSpace(secret)||secret.Any(char.IsControl))
                    throw Bad("找不到配置指向的环境变量。请确认后重新启动 CageUGC。");
                client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",secret);
            }
        }
    }
    internal static async Task<ExtensionConnection> Connect(ExtensionSpec spec,CancellationToken stop,string? editorWorkspace=null)
    {
        var connection=new ExtensionConnection(spec.Validate(),editorWorkspace);
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(23));
            await connection.Initialize(limit.Token).ConfigureAwait(false);
            return connection;
        }
        catch {await connection.DisposeAsync().ConfigureAwait(false);throw;}
    }
    private async Task Initialize(CancellationToken stop)
    {
        if(Spec.Transport=="rest"){Methods=Spec.Tools!;return;}
        var init=await Rpc("initialize",new {protocolVersion=Versions[0],capabilities=new {},
            clientInfo=new{name="CageUGC",version=Program.Version}},stop);
        version=Mcp.Str(init,"protocolVersion");
        if(!Versions.Contains(version))throw Bad("服务使用了尚不兼容的 MCP 协议。");
        if(init.TryGetProperty("serverInfo",out var server)&&Mcp.Str(server,"name")?.Equals("cageugc",StringComparison.OrdinalIgnoreCase)==true)
            throw Bad("不支持把 CageUGC 自己接回扩展列表。");
        await Rpc("notifications/initialized",new {},stop,true);
        List<ExtensionMethod> found=[];
        HashSet<string> cursors=[];
        string? page=null;
        do
        {
            var result=await Rpc("tools/list",page==null?new {}:(object)new{cursor=page},stop);
            foreach(var tool in result.GetProperty("tools").EnumerateArray())
            {
                var name=Mcp.Str(tool,"name");
                if(!ExtensionSpec.ToolName(name)||found.Any(t=>t.Name==name)||found.Count>=512||
                    !tool.TryGetProperty("inputSchema",out var schema)||schema.ValueKind!=JsonValueKind.Object)
                    throw Bad("工具定义无效，重名或超过数量限制。");
                var desc=Mcp.Str(tool,"description")??Mcp.Str(tool,"title")??name!;
                found.Add(new(name!,desc[..Math.Min(4000,desc.Length)],schema.Clone()));
            }
            page=Mcp.Str(result,"nextCursor");
            if(page!=null&&(!cursors.Add(page)||cursors.Count>32))throw Bad("工具列表无法完成分页。");
        }while(page!=null);
        Methods=[..found];
    }
    private HttpRequestMessage Http(HttpMethod method,string? path,string? body)
    {
        var request=new HttpRequestMessage(method,path??Spec.Url);
        if(body!=null)request.Content=new StringContent(body,Encoding.UTF8,"application/json");
        if(sessionId!=null)request.Headers.Add("Mcp-Session-Id",sessionId);
        if(version!=null)request.Headers.Add("MCP-Protocol-Version",version);
        return request;
    }
    private static JsonElement Decode(string text)
    {
        if(text.Length>MaxResponse)throw Bad("扩展结果超过 8 MiB。");
        return JsonSerializer.Deserialize<JsonElement>(text,new JsonSerializerOptions{MaxDepth=64});
    }
    private static bool Belongs(JsonElement packet,int target)=>Mcp.Num(packet,"id")==target&&!packet.TryGetProperty("method",out _);
    private async Task<JsonElement> Rpc(string method,object parameters,CancellationToken stop,bool notify=false)
    {
        int id=++lastId;
        string body=notify?JsonSerializer.Serialize(new{jsonrpc="2.0",method,@params=parameters},Store.Wire):
            JsonSerializer.Serialize(new{jsonrpc="2.0",id,method,@params=parameters},Store.Wire);
        JsonElement reply;
        if(process!=null)
        {
            var input=process.Child.StandardInput;
            await input.WriteLineAsync(body.AsMemory(),stop);
            await input.FlushAsync(stop);
            if(notify)return default;
            while(true)
            {
                var line=await process.Child.StandardOutput.ReadLineAsync(stop)??throw Bad("扩展程序已退出。");
                if(string.IsNullOrWhiteSpace(line))continue;
                reply=Decode(line);
                if(Belongs(reply,id))break;
                if(reply.TryGetProperty("method",out _)&&reply.TryGetProperty("id",out var callId))
                {
                    await input.WriteLineAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id=callId,
                        error=new{code=-32601,message="Client method unavailable"}}).AsMemory(),stop);
                    await input.FlushAsync(stop);
                }
            }
        }
        else
        {
            using var request=Http(HttpMethod.Post,null,body);
            using var response=await client!.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,stop);
            if(!response.IsSuccessStatusCode)throw Bad($"MCP 服务返回 {(int)response.StatusCode}。");
            if(method=="initialize"&&response.Headers.TryGetValues("Mcp-Session-Id",out var values))
            {
                sessionId=values.Single();
                if(sessionId is not {Length:>0 and <=512}||sessionId.Any(c=>c<'!'||c>'~'))throw Bad("服务的会话编号无效。");
            }
            if(notify)return default;
            if(response.Content.Headers.ContentType?.MediaType=="text/event-stream")
            {
                using var lines=new StreamReader(await response.Content.ReadAsStreamAsync(stop),Encoding.UTF8);
                reply=await EventReply(lines,id,stop);
            }
            else
            {
                await response.Content.LoadIntoBufferAsync(MaxResponse,stop);
                reply=Decode(await response.Content.ReadAsStringAsync(stop));
            }
        }
        if(!Belongs(reply,id)||Mcp.Str(reply,"jsonrpc")!="2.0")throw Bad("扩展回执编号或协议不匹配。");
        if(reply.TryGetProperty("error",out var error))
            throw Bad($"扩展调用失败（{Mcp.Num(error,"code")}）。请检查参数或服务状态。");
        return reply.GetProperty("result");
    }
    internal static async Task<JsonElement> EventReply(TextReader reader,int id,CancellationToken stop)
    {
        var data=new StringBuilder();
        int total=0;
        while(await reader.ReadLineAsync(stop) is { } line)
        {
            if((total+=line.Length+1)>MaxResponse)throw Bad("事件流数据量过大。");
            if(line.StartsWith("data:",StringComparison.Ordinal))data.AppendLine(line[5..].TrimStart());
            else if(line.Length==0&&data.Length>0)
            {
                var reply=Decode(data.ToString());data.Clear();
                if(Belongs(reply,id))return reply;
            }
        }
        throw Bad("服务断开时未返回本次请求的结果。");
    }
    private async Task<JsonElement> Rest(ExtensionMethod method,JsonElement args,CancellationToken stop)
    {
        bool get=method.Method=="GET";
        string path=method.Path!;
        if(get)
        {
            var query=args.EnumerateObject().Select(p=>
            {
                if(p.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)throw Bad("GET 操作只接受简单参数。");
                return Uri.EscapeDataString(p.Name)+"="+Uri.EscapeDataString(p.Value.ToString());
            }).ToArray();
            if(query.Length>0)path+="?"+string.Join('&',query);
            if(path.Length>4096)throw Bad("GET 地址过长。");
        }
        using var request=Http(get?HttpMethod.Get:HttpMethod.Post,path,get?null:args.GetRawText());
        using var response=await client!.SendAsync(request,stop);
        if(!response.IsSuccessStatusCode)throw Bad($"外部服务返回 {(int)response.StatusCode}，未自动重试。");
        var media=response.Content.Headers.ContentType?.MediaType??"";
        if(media is "image/png" or "image/jpeg" or "audio/wav")
        {
            var encoded=Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync(stop));
            return JsonSerializer.SerializeToElement(new{content=new[]{new{type=media=="audio/wav"?"audio":"image",mimeType=media,data=encoded}}});
        }
        var text=await response.Content.ReadAsStringAsync(stop);
        if(media=="application/json"||media.EndsWith("+json",StringComparison.OrdinalIgnoreCase))
            return Decode(text);
        return JsonSerializer.SerializeToElement(new{content=new[]{new{type="text",text}}});
    }
    internal async Task<ToolResult> Call(string tool,JsonElement args,CancellationToken stop)
    {
        var method=Methods.SingleOrDefault(t=>t.Name==tool)??throw Bad("请先选择一个已发现的工具。");
        if(args.ValueKind!=JsonValueKind.Object||args.GetRawText().Length>50000)
            throw Bad("参数需为不超过 50000 字符的 JSON 对象。");
        if(method.InputSchema.TryGetProperty("required",out var required)&&required.ValueKind==JsonValueKind.Array)
            foreach(var name in required.EnumerateArray())
                if(!args.TryGetProperty(name.GetString()!,out _))throw Bad("请填写必填项 "+name.GetString());
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop,closed.Token);
        linked.CancelAfter(TimeSpan.FromSeconds(90));
        var token=linked.Token;
        if(!await gate.WaitAsync(0,token))throw Bad("扩展正在处理另一个请求。");
        try
        {
            if(!Ready)throw Bad("扩展已断开。");
            var result=Spec.Transport=="rest"?await Rest(method,args,token):
                await Rpc("tools/call",new{name=tool,arguments=args},token);
            string? image=null,audio=null;
            var data=JsonNode.Parse(result.GetRawText());
            if(data is JsonObject obj&&obj["content"] is JsonArray content)
                foreach(var block in content.OfType<JsonObject>())
                {
                    if(block["data"] is not JsonValue value||!value.TryGetValue<string>(out var b64)||b64.Length>9_000_000)continue;
                    string? mime=block["mimeType"]?.ToString();
                    if(image==null&&mime is "image/png" or "image/jpeg"&&
                        (b64.StartsWith("iVBOR",StringComparison.Ordinal)||b64.StartsWith("/9j/",StringComparison.Ordinal)))
                    {image=b64;block.Remove("data");}
                    else if(audio==null&&mime=="audio/wav"&&b64.StartsWith("UklG",StringComparison.Ordinal))
                    {audio=b64;block.Remove("data");}
                }
            bool failed=Mcp.Flag(result,"isError")==true;
            var summary=JsonSerializer.Serialize(new{ok=!failed,external=true,provider=Spec.Id,tool,result=data,
                code=failed?"CG593":null,message=failed?"扩展报告调用失败。请核对 result 中的外部结果。":null,
                recovery=failed?AgentGuide.Recovery("CG593"):null});
            if(Encoding.UTF8.GetByteCount(summary)+(image?.Length??0)+(audio?.Length??0)>10*1024*1024)
                throw Bad("回执过大。");
            return new(summary,image,failed,audio);
        }
        catch(JsonException){throw Bad("服务没有返回有效的 JSON。");}
        catch(OperationCanceledException) when(!stop.IsCancellationRequested){throw Bad("扩展操作中断或超时，请先确认结果，未自动重试。");}
        finally{gate.Release();}
    }
    public async ValueTask DisposeAsync()
    {
        await closed.CancelAsync();
        await gate.WaitAsync();
        try
        {
            if(process!=null)
            {
                try
                {
                    process.Child.StandardInput.Close();
                    using var wait=new CancellationTokenSource(550);
                    await process.Child.WaitForExitAsync(wait.Token);
                }
                catch(Exception e) when(e is OperationCanceledException or IOException or InvalidOperationException){}
                process.Dispose();
            }
            if(sessionId!=null&&client!=null)
            {
                using var limit=new CancellationTokenSource(1000);
                try{using var request=Http(HttpMethod.Delete,null,null);using var release=await client.SendAsync(request,limit.Token);}
                catch(Exception e)when(e is HttpRequestException or OperationCanceledException){}
            }
        }
        finally{client?.Dispose();gate.Dispose();closed.Dispose();}
    }
}
