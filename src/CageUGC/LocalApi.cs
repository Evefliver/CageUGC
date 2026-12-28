using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace CageUGC;

internal sealed class LocalApi : IAsyncDisposable
{
    private readonly object gate=new();
    private readonly Dictionary<string,ApiConnection> peers=[];
    private readonly Dictionary<(string Client,string Request),long> used=[];
    private readonly CancellationTokenSource lifetime=new();
    private readonly WebApplication app;
    private readonly int port;
    private ClientGrant[] grants;
    private long served;
    internal string Address=>"http://127.0.0.1:"+port;
    internal long Served=>Interlocked.Read(ref served);

    private LocalApi(ApiPreferences settings)
    {
        port=settings.Port;
        grants=settings.Clients??[];
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory,
            ApplicationName=typeof(LocalApi).Assembly.GetName().Name});
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().UseSockets().ConfigureKestrel(options=>
        {
            options.AddServerHeader=false;
            options.Limits.MaxRequestBodySize=55*1024;
            options.Limits.MaxRequestHeaderCount=28;
            options.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(8);
            options.Limits.MaxConcurrentConnections=48;
            options.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(35);
            options.Listen(IPAddress.Loopback,port,listen=>listen.Protocols=HttpProtocols.Http1);
        });
        builder.Services.AddRoutingCore();
        app=builder.Build();
        app.Run(Handle);
    }
    internal static async Task<LocalApi> Start(ApiPreferences settings,CancellationToken stop)
    {
        if(settings.Port is <1024 or >65535||settings.Clients is not {Length:>0})
            throw ClientGrant.Problem("请先创建客户端密钥，再选择 1024–65535 范围内的端口。");
        var api=new LocalApi(settings);
        try {await api.app.StartAsync(stop).ConfigureAwait(false);return api;}
        catch{await api.DisposeAsync();throw;}
    }
    internal async Task ChangeGrants(ClientGrant[] allowed)
    {
        List<ApiConnection> closing=[];
        lock(gate)
        {
            grants=allowed;
            foreach(var (name,peer) in peers.ToArray())
                if(!grants.Contains(peer.Grant)){closing.Add(peer);peers.Remove(name);}
        }
        foreach(var peer in closing)await peer.DisposeAsync();
    }
    private ApiConnection? Authorize(HttpContext ctx)
    {
        var request=ctx.Request;
        string credential=request.Headers.Authorization.ToString();
        if(credential.Length!=75||!credential.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase))return null;
        lock(gate)
        {
            var grant=grants.SingleOrDefault(g=>g.Accepts(credential[7..]));
            if(grant==null)return null;
            if(!peers.TryGetValue(grant.Name,out var peer))
                peers[grant.Name]=peer=new ApiConnection(grant);
            peer.CheckIdentity();
            return peer;
        }
    }

    private async Task Handle(HttpContext ctx)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted,lifetime.Token);
        var token=stop.Token;
        var request=ctx.Request;
        var response=ctx.Response;
        response.Headers.CacheControl="no-store";
        response.Headers["X-Content-Type-Options"]="nosniff";
        response.Headers["Content-Security-Policy"]="default-src 'none'";
        Task Send(object obj,int status=200)
        {
            response.StatusCode=status;
            return response.WriteAsJsonAsync(obj,cancellationToken:token);
        }
        Task Fail(int status,string code,string hint)=>Send(new{ok=false,error=new{code,message=hint}},status);
        try
        {
            if(ctx.Connection.RemoteIpAddress?.Equals(IPAddress.Loopback)!=true||
                request.Host.Value!="127.0.0.1:"+port||request.Headers.ContainsKey("Origin")||
                request.Headers.ContainsKey("Sec-Fetch-Site")||request.QueryString.HasValue)
            {await Fail(403,"CG590","仅允许直连本机客户端，不接受网页来源或 URL 参数。");return;}
            var client=Authorize(ctx);
            if(client==null){await Fail(401,"CG590","请提供有效的客户端密钥。");return;}
            string path=request.Path.Value??"";
            var schemas=Mcp.Schemas.Where(t=>client.Grant.Allows(t.Name)).ToArray();
            if(request.Method=="GET")
            {
                switch(path)
                {
                    case "/v1/info":
                        await Send(new{version=Program.Version,api="v1",client=client.Grant.Name,
                            permissions=client.Grant.Scopes.ToString(),tools=schemas.Length});return;
                    case "/v1/tools":await Send(new{tools=schemas});return;
                    case "/v1/openapi.json":await Send(OpenApi(schemas,Address));return;
                    case "/v1/extensions" when client.Grant.Allows(ExtensionHub.Name):
                        await Send(ExtensionHub.ListShared());return;
                    default:await Fail(404,"CG590","没有这个资源。");return;
                }
            }
            const string prefix="/v1/tools/";
            if(request.Method!="POST"||!path.StartsWith(prefix,StringComparison.Ordinal))
            {await Fail(404,"CG590","请使用 /v1/tools/{name}。");return;}
            if(!request.HasJsonContentType()||request.Headers.ContainsKey("Content-Encoding"))
            {await Fail(415,"CG590","只接受 UTF-8 JSON。");return;}
            string name=path[prefix.Length..];
            var schema=schemas.SingleOrDefault(t=>t.Name==name);
            if(schema==null){await Fail(403,"CG590","未开放此工具。");return;}
            stop.CancelAfter(TimeSpan.FromSeconds(10));
            using var doc=await JsonDocument.ParseAsync(request.Body,new JsonDocumentOptions{MaxDepth=18},token);
            var input=doc.RootElement;
            if(input.ValueKind!=JsonValueKind.Object||!ValidArguments(schema,input))
            {await Fail(400,"CG590","请检查必填项、参数名和重复字段，工具定义见 /v1/tools。");return;}
            string id=request.Headers["X-Cage-Request-Id"].ToString();
            if(id.Length==0)id=Guid.NewGuid().ToString("N");
            else if(!Guid.TryParse(id,out _)){await Fail(400,"CG590","请求编号需要 UUID。");return;}
            if(!Reserve(client.Grant.Name,id))
            {await Fail(409,"CG592","重复请求编号，本次未执行。");return;}
            stop.CancelAfter(TimeSpan.FromSeconds(name==SimulatorTool.Name?490:140));
            response.Headers["X-Cage-Request-Id"]=id;
            Interlocked.Increment(ref served);
            var result=await client.Call(name,input,token).ConfigureAwait(false);
            var data=JsonSerializer.Deserialize<JsonElement>(result.Text,new JsonSerializerOptions{MaxDepth=96});
            var image=result.Image==null?null:new{mimeType=result.Image.StartsWith("iVBOR",StringComparison.Ordinal)?"image/png":"image/jpeg",base64=result.Image};
            var audio=result.Audio==null?null:new{mimeType="audio/wav",base64=result.Audio};
            await Send(new{id,ok=result.Succeeded,data,image,audio,timing=result.Timing},result.IsError?422:200);
        }
        catch(Exception) when(token.IsCancellationRequested||response.HasStarted){ctx.Abort();}
        catch(JsonException){await Fail(400,"CG590","JSON 无效或嵌套过深。");}
        catch(Microsoft.AspNetCore.Http.BadHttpRequestException ex){await Fail(ex.StatusCode,"CG590","请求格式或大小超出限制。");}
        catch(CageException ex){await Fail(ex.Code switch {"CG591"=>429,"CG802" or "CG803" or "CG804" or "CG590"=>403,
            "CG112" or "CG101"=>503,_=>422},ex.Code,ex.Message);}
        catch(Exception){await Fail(503,"CG590","服务暂时不可用，请检查分身连接。");}
    }
    private bool Reserve(string client,string request)
    {
        lock(gate)
        {
            long now=Environment.TickCount64;
            if(used.Count>1024)
            {
                foreach(var old in used.Where(x=>now-x.Value>600_000).Select(x=>x.Key).ToArray())used.Remove(old);
                if(used.Count>24000)throw new CageException("CG591","请求记录达到上限，请稍后再试。");
            }
            return used.TryAdd((client,Guid.Parse(request).ToString("N")),now);
        }
    }
    internal static bool ValidArguments(Mcp.Tool schema,JsonElement input)
    {
        static bool Unique(JsonElement node)
        {
            if(node.ValueKind==JsonValueKind.Array)return node.EnumerateArray().All(Unique);
            if(node.ValueKind!=JsonValueKind.Object)return true;
            var seen=new HashSet<string>(StringComparer.Ordinal);
            return node.EnumerateObject().All(p=>seen.Add(p.Name)&&Unique(p.Value));
        }
        if(input.ValueKind!=JsonValueKind.Object||!Unique(input))return false;
        var spec=JsonSerializer.SerializeToElement(schema.InputSchema,Store.Wire);
        var fields=spec.GetProperty("properties");
        return spec.GetProperty("required").EnumerateArray().All(x=>input.TryGetProperty(x.GetString()!,out _))&&
            input.EnumerateObject().All(x=>fields.TryGetProperty(x.Name,out _));
    }
    internal static object OpenApi(IEnumerable<Mcp.Tool> schemas,string origin)
    {
        var paths=new Dictionary<string,object>();
        foreach(var t in schemas)
            paths["/v1/tools/"+t.Name]=new {post=new
            {
                operationId=t.Name,summary=McpCatalog.TitleOf(t.Name),description=t.Description,
                parameters=new[]{new{name="X-Cage-Request-Id",@in="header",required=false,schema=new{type="string",format="uuid"}}},
                requestBody=new{required=true,content=new Dictionary<string,object>{{"application/json",new{schema=t.InputSchema}}}},
                responses=new Dictionary<string,object>{{"200",new{description="查看 ok 和 data，图像和音频以 base64 返回。"}},
                    {"default",new{description="请求未完成，检查错误和当前状态。"}}}
            }};
        foreach(string path in new[]{"/v1/info","/v1/tools","/v1/openapi.json"})
            paths[path]=new{get=new{responses=new Dictionary<string,object>{{"200",new{description="当前客户端可见的接口信息"}}}}};
        return new{openapi="3.1.0",info=new{title="CageUGC 本机接口",version="1.0.0"},servers=new[]{new{url=origin}},
            components=new{securitySchemes=new{bearer=new{type="http",scheme="bearer"}}},security=new[]{new{bearer=Array.Empty<string>()}},paths};
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync();
        using var limit=new CancellationTokenSource(3500);
        try {await app.StopAsync(limit.Token).ConfigureAwait(false);}catch(OperationCanceledException){}
        await ChangeGrants([]).ConfigureAwait(false);
        await app.DisposeAsync().ConfigureAwait(false);
        lifetime.Dispose();
    }
}
