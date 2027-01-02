using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Identity;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text;
using System.Net;
using System.Windows;

namespace CageUGC;
internal sealed record RemoteOptions(int Port,string Certificate,string CertPass,bool Lan,string Password,
    bool Pair,bool Temp,bool Ask,bool Main,bool AllowClone,bool Control,bool Audio,string Ice,string User,string Secret);
internal sealed record Login(string Mode,string Credential,string Desktop,string Offer,string Quality,string Device);
internal static class RemoteHost
{
    static WebApplication? app;
    static readonly SemaphoreSlim auth=new(1,1);
    static readonly PasswordHasher<string> Hasher=new();
    static readonly Queue<DateTime> attempts=new();
    static readonly object sync=new();
    static Dictionary<string,string> devices=new();
    static string file=>Path.Combine(Store.Root,"Media","devices.json");
    public static string Invite="",OneTime="",Status="未开启",Peer="";
    static DateTime expires;
    static int target=-1,revision;
    public static bool Enabled=>app!=null;
    public static void Codes()
    {
        lock(sync){
            Invite=RandomNumberGenerator.GetInt32(10000000,100000000).ToString();
            OneTime=RandomNumberGenerator.GetInt32(10000000,100000000).ToString();
            expires=DateTime.UtcNow.AddMinutes(5);
        }
    }
    public static string[] Trusted(){lock(sync)return devices.Select(d=>d.Value+" · "+d.Key[..8]).ToArray();}
    public static void Forget(){
        lock(sync){devices.Clear();Directory.CreateDirectory(Path.GetDirectoryName(file)!);AtomicJson.Write(file,devices);}
        _=Kick();
    }
    public static async Task Kick(){
        int old=Interlocked.Exchange(ref target,-1);Interlocked.Increment(ref revision);Peer="";
        if(old>=0)try{await MediaCenter.Send(old,"bye","");await MediaCenter.Send(old,"cancelReturn","");}catch{}
    }
    public static void Close(){
        var old=Interlocked.Exchange(ref app,null);
        if(old==null)return;
        _=Kick();_=old.DisposeAsync().AsTask();Status="未开启";Invite=OneTime="";
    }
    static string Hash(string key)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    static async Task<bool> Consent(string address,string name,bool control)
    {
        var op=MediaCenter.Owner.Dispatcher.InvokeAsync(()=>MessageBox.Show(MediaCenter.Owner,
            $"来源 {address}\n请求访问{name}，权限为{(control?"观看和控制":"仅观看")}。是否允许本次连接？",
            "CageUGC · 远程请求",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes);
        return await op.Task.WaitAsync(TimeSpan.FromSeconds(35));
    }
    static async Task<object> Accept(HttpContext ctx,RemoteOptions o,string saved,WebApplication server)
    {
        var input=await ctx.Request.ReadFromJsonAsync<Login>(ctx.RequestAborted)??throw new InvalidDataException();
        if(input.Credential==null||input.Credential.Length>256||input.Offer==null||input.Offer.Length>48000||
           !(input.Desktop=="main"&&o.Main||input.Desktop=="clone"&&o.AllowClone))throw new UnauthorizedAccessException();
        if(!await auth.WaitAsync(0))throw new InvalidOperationException("主机忙，请稍后再试。");
        try{
            var now=DateTime.UtcNow;int rev=revision;
            while(attempts.TryPeek(out var first)&&(now-first).TotalSeconds>60)attempts.Dequeue();
            if(attempts.Count>=8)throw new UnauthorizedAccessException();
            attempts.Enqueue(now);
            bool ok=false;string token="";
            if(input.Mode=="manual"&&o.Ask)
                ok=await Consent(ctx.Connection.RemoteIpAddress?.ToString()??"",input.Desktop=="main"?"主桌面":"分身桌面",o.Control);
            else if(input.Mode=="password"&&saved!="")
                ok=Hasher.VerifyHashedPassword("remote",saved,input.Credential)!=PasswordVerificationResult.Failed;
            else lock(sync){
                if(input.Mode=="trusted"&&o.Pair)ok=devices.ContainsKey(Hash(input.Credential));
                if(input.Mode=="pair"&&o.Pair&&now<expires&&Invite!=""&&Invite==input.Credential&&devices.Count<32){
                    Invite="";token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));ok=true;
                    devices[Hash(token)]=input.Device is "Android" or "Windows"?input.Device:"浏览器";
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);AtomicJson.Write(file,devices);
                }
                if(input.Mode=="temp"&&o.Temp&&now<expires&&OneTime!=""&&OneTime==input.Credential){OneTime="";ok=true;}
            }
            if(!ok||app!=server||rev!=revision)throw new UnauthorizedAccessException();
            attempts.Clear();
            int session=MediaCenter.Target(input.Desktop);
            if(target>=0){
                try{if((await MediaCenter.Send(target,"peer","")).State=="online")
                    throw new InvalidOperationException("已有设备在线，请先断开。");}catch(IOException){}
            }
            var spec=new OfferSpec(input.Offer,input.Quality,o.Control,o.Audio,MediaCenter.Config.ReturnDelay,Environment.ProcessId,
                MediaCenter.FF,o.Ice,o.User,o.Secret,MediaCenter.Config.Priority);
            var answer=await MediaCenter.Send(session,"offer",spec);
            if(app!=server||rev!=revision){await MediaCenter.Send(session,"bye","");throw new UnauthorizedAccessException();}
            Interlocked.Increment(ref revision);rev=revision;
            target=session;
            Peer=(input.Desktop=="main"?"主桌面":"分身桌面")+" · "+(o.Control?"允许控制":"仅观看");
            MediaCenter.Warn("远程设备已接入 · "+Peer);
            _=Observe(session,rev);
            return new{sdp=answer.Detail,token,control=o.Control};
        }finally{auth.Release();}
    }
    static async Task Observe(int session,int rev){
        while(target==session&&revision==rev){
            await Task.Delay(2000);
            try{var state=await MediaCenter.Send(session,"peer","");
                if(revision!=rev)return;
                if(state.State=="closed")break;
                Peer=(session==Sessions.Console?"主桌面":"分身桌面")+" · "+state.Detail;
            }catch{break;}
        }
        if(rev==revision&&target==session){Peer="";target=-1;}
    }
    public static async Task Open(RemoteOptions o)
    {
        if(Enabled||MediaCenter.Worker)throw new InvalidOperationException("请先停止原服务。");
        if(o.Port<1024||o.Port>65535)throw new ArgumentException("端口范围 1024–65535。");
        if(!o.Main&&!o.AllowClone||!o.Pair&&!o.Temp&&!o.Ask&&o.Password=="")throw new ArgumentException("至少选择一种验证方式和一个桌面。");
        if(o.Password.Length is >0 and <12)throw new ArgumentException("固定密码至少 12 位。");
        if(o.Lan&&o.Certificate=="")throw new ArgumentException("局域网监听需要带私钥的 PFX 证书。也可使用本机端口和自建 HTTPS 反向代理。");
        if(!File.Exists(MediaCenter.FF))throw new IOException("请先配置 FFmpeg。");
        var saved=o.Password==""?"":Hasher.HashPassword("remote",o.Password);
        o=o with{Password=""};
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppPaths.Root});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>{
            k.Limits.MaxRequestBodySize=60000;k.Limits.MaxConcurrentConnections=32;
            k.Listen(o.Lan?IPAddress.Any:IPAddress.Loopback,o.Port,lo=>{
                if(o.Lan)lo.UseHttps(X509CertificateLoader.LoadPkcs12FromFile(o.Certificate,o.CertPass,X509KeyStorageFlags.EphemeralKeySet));
            });
        });
        var server=builder.Build();
        using var reader=new StreamReader(typeof(RemoteHost).Assembly.GetManifestResourceStream("CageUGC.Remote.html")!);
        var html=reader.ReadToEnd().Replace("{{CAGE_VERSION}}",System.Net.WebUtility.HtmlEncode(Program.Version.Split('+')[0]));
        server.MapGet("/favicon.ico",()=>Results.NoContent());
        server.MapGet("/",(HttpContext c)=>{
            c.Response.Headers["Content-Security-Policy"]="default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; object-src 'none'";
            return Results.Content(html,"text/html; charset=utf-8");
        });
        server.MapPost("/connect",async (HttpContext c)=>{
            c.Response.Headers.CacheControl="no-store";
            if(!c.Request.HasJsonContentType()||c.Request.Headers["X-Cage-Client"]!="1")return Results.BadRequest();
            if(c.Request.Headers.TryGetValue("Origin",out var v)&&(!Uri.TryCreate(v.ToString(),UriKind.Absolute,out var origin)
                ||!string.Equals(origin.Authority,c.Request.Host.Value,StringComparison.OrdinalIgnoreCase)
                ||origin.Scheme!="https"&&!origin.IsLoopback))return Results.BadRequest();
            try{return Results.Json(await Accept(c,o,saved,server));}
            catch(UnauthorizedAccessException){return Results.Json(new{error="未获授权、验证过期或请求过于频繁。"},statusCode:403);}
            catch(Exception e){MediaCenter.Message="接入失败 · "+e.GetType().Name;return Results.Json(new{error="连接失败，请核对桌面状态、编码组件和媒体通道。"},statusCode:409);}
        });
        if(File.Exists(file))devices=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(file))??new();
        Codes();try{await server.StartAsync();}catch{await server.DisposeAsync();throw;}
        app=server;Status=(o.Lan?"HTTPS 局域网":"本机代理入口")+" · "+o.Port;
    }
}
