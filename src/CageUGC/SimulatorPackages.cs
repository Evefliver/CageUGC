using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CageUGC;

internal sealed record StudioVersion(string Id,string WebVersion,string McpVersion,bool Portable,string? Fingerprint=null,bool PrivateRuntime=false)
{
    [JsonIgnore] internal string DirectoryPath=>SimulatorPackages.VersionPath(Id);
    [JsonIgnore] internal string Node=>SimulatorPackages.NodePath(Portable,PrivateRuntime?DirectoryPath:null);
    [JsonIgnore] internal string Web=>Path.Combine(DirectoryPath,"node_modules","beyond-simulator-web","dist","server.js");
    [JsonIgnore] internal string Mcp=>Path.Combine(DirectoryPath,"node_modules","beyond-simulator-mcp","dist","index.js");
    [JsonIgnore] internal string Label=>WebVersion==McpVersion?WebVersion:$"Web {WebVersion} · MCP {McpVersion}";
    [JsonIgnore] internal bool Ready=>File.Exists(Web)&&File.Exists(Mcp)&&File.Exists(Node);
}

internal sealed record StudioInstall(StudioVersion? Active=null,StudioVersion? Previous=null,bool Automatic=false,
    DateTimeOffset? Checked=null,string? LastResult=null,bool Failed=false);
internal sealed record StudioPackage(string Name,string Version,string Integrity);
internal sealed record StudioRelease(StudioPackage Web,StudioPackage Mcp)
{
    internal bool Matches(StudioVersion? v)=>v?.WebVersion==Web.Version && v.McpVersion==Mcp.Version;
    internal string Label=>Web.Version==Mcp.Version?Web.Version:$"Web {Web.Version} · MCP {Mcp.Version}";
}

internal static class SimulatorPackages
{
    internal const string Repo="duduk233/miliastra-beyond-simulator";
    private const string Registry="https://registry.npmjs.org/";
    private const string Runtime="node-v24.19.0-win-x64";
    private const string RuntimeHash="57F71AB3652E797D84ACDDC79C81CC9FF1C6DDB2A1974CDB83F00FEE9BFF4C73";
    internal static string Root=>Path.Combine(Store.Root,"Simulator");
    internal static string Projects=>Path.Combine(Root,"Projects");
    internal static string Jobs=>Path.Combine(Root,"Artwork");
    private static string Index=>Path.Combine(Root,"components.json");
    private static readonly HttpClient Http=new(new HttpClientHandler{AllowAutoRedirect=false})
        {Timeout=TimeSpan.FromSeconds(60),MaxResponseContentBufferSize=64*1024*1024};
    private static CageException Error(string message)=>new("CG582",message);

    internal static string VersionPath(string id)=>Guid.TryParseExact(id,"N",out _)
        ?Path.Combine(Root,"Versions",id):throw Error("组件编号无效。");
    internal static string NodePath(bool portable,string? local=null)=>portable?Path.Combine(local??Root,Runtime,"node.exe"):
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"nodejs","node.exe");
    private static string Npm(string node)=>Path.Combine(Path.GetDirectoryName(node)!,"node_modules","npm","bin","npm-cli.js");
    internal static bool ValidVersion(string? s)=>s is {Length:>0 and <=32} && Regex.IsMatch(s,@"^\d{1,6}\.\d{1,6}\.\d{1,6}\z");
    internal static bool ValidHash(string? text)=>text is {Length:95} && text.StartsWith("sha512-",StringComparison.Ordinal)
        && Convert.TryFromBase64String(text[7..],stackalloc byte[64],out int n)&&n==64;
    internal static bool Due(StudioInstall state)=>state.Automatic&&state.Active!=null&&
        (state.Checked is not { } at||at>DateTimeOffset.UtcNow.AddMinutes(2)||
        at<=DateTimeOffset.UtcNow.AddMinutes(state.Failed?-30:-1200));
    private static StudioInstall? ParseIndex(string path)
    {
        if(!File.Exists(path))return null;
        try
        {
            if(new FileInfo(path).Length>32768)return null;
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            var info=JsonSerializer.Deserialize<StudioInstall>(stream,Store.Json);
            if(info==null||info.Active==null&&info.Previous!=null)return null;
            foreach(var v in new[]{info.Active,info.Previous})
                if(v!=null && (!ValidVersion(v.WebVersion)||!ValidVersion(v.McpVersion)||!Guid.TryParseExact(v.Id,"N",out _)||
                    v.PrivateRuntime&&!v.Portable||v.Fingerprint is { } hash&&(hash.Length!=64||!hash.All(Uri.IsHexDigit))))
                    return null;
            return info;
        }
        catch(Exception ex) when(ex is JsonException or FileNotFoundException or DirectoryNotFoundException){return null;}
    }
    internal static StudioInstall Read()
    {
        if(ParseIndex(Index) is { } info)return info;
        if(ParseIndex(Index+".bak") is { } old)
            return old with {Automatic=false,LastResult="已读取备用组件记录，自动更新已暂停",Failed=true};
        if(!File.Exists(Index)&&!File.Exists(Index+".bak"))return new();
        throw Error("组件记录损坏。请在组件与更新中重新安装，工程目录不受影响。");
    }
    private static string Fingerprint(StudioVersion v)
    {
        var dist=Path.GetDirectoryName(v.Web)!;
        string[] files=[v.Web,v.Mcp,Path.Combine(dist,"lua53.wasm"),Path.Combine(dist,"public","editor.html"),
            Path.Combine(dist,"public","editor.js"),Path.Combine(dist,"public","play.html"),Path.Combine(dist,"public","play.js"),
            Path.Combine(v.DirectoryPath,"package-lock.json")];
        using var combined=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(string file in files)
        {
            using var content=File.OpenRead(file);
            combined.AppendData(SHA256.HashData(content));
        }
        return Convert.ToHexString(combined.GetHashAndReset());
    }
    internal static bool Usable(StudioVersion? v)
    {
        try{return v is {Ready:true}&&(v.Fingerprint==null||v.Fingerprint==Fingerprint(v));}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
    }
    internal static StudioVersion Current()
    {
        var state=Read();
        if(Usable(state.Active))return state.Active!;
        if(state.Active!=null && Recover(state.Active.Id) is { } previous)return previous;
        throw Error(state.Active==null?"请先在「2D 模拟器」安装组件。":"当前组件不完整，请在「组件与更新」中重新安装。");
    }
    internal static StudioVersion? Recover(string failedId)
    {
        using var guard=Lock();
        var s=Read();
        if(s.Active?.Id!=failedId)return Usable(s.Active)?s.Active:null;
        if(!Usable(s.Previous)||s.Previous!.Id==failedId)return null;
        Write(s with {Active=s.Previous,Previous=null,Automatic=false,Failed=true,Checked=DateTimeOffset.UtcNow,
            LastResult="新版本启动检查未通过，已恢复上次组件并暂停自动更新"});
        return s.Previous;
    }
    private static FileStream Lock()
    {
        Directory.CreateDirectory(Root);
        try { return new(Path.Combine(Root,"install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch(IOException) { throw Error("另一窗口正在更新模拟器，请稍后再试。"); }
    }
    private static void Write(StudioInstall state)
    {
        string pending=Index+"."+Guid.NewGuid().ToString("N")+".tmp";
        File.WriteAllBytes(pending,JsonSerializer.SerializeToUtf8Bytes(state,Store.Json));
        try
        {
            if(ParseIndex(Index)!=null)File.Replace(pending,Index,Index+".bak");
            else File.Move(pending,Index,true);
            if(ParseIndex(Index)?.Active?.Id!=state.Active?.Id)throw Error("组件记录写入后核验失败。");
        }
        finally{try{File.Delete(pending);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    internal static void SetAutomatic(bool auto)
    {
        using var guard=Lock();
        var s=Read();
        if(auto&&!Usable(s.Active))throw Error("安装后才能启用自动更新。");
        Write(s with {Automatic=auto});
    }
    internal static StudioInstall Rollback()
    {
        using var guard=Lock();
        var s=Read();
        if(s.Previous is not { } back||!Usable(back))throw Error("还没有可回退的版本。");
        var result=s with {Active=back,Previous=Usable(s.Active)?s.Active:null,Automatic=false,Failed=false,LastResult="已回退，自动更新已暂停"};
        Write(result);
        return result;
    }

    private static async Task<JsonElement> Metadata(string url,CancellationToken stop)
    {
        byte[] bytes=await UpdateDownload.Small(Http,new Uri(url),2*1024*1024,stop).ConfigureAwait(false);
        return JsonSerializer.Deserialize<JsonElement>(bytes);
    }
    private static async Task<StudioPackage> Lookup(string key,CancellationToken stop)
    {
        var git=await Metadata($"https://raw.githubusercontent.com/{Repo}/master/{key}/package.json",stop).ConfigureAwait(false);
        string name="beyond-simulator-"+key;
        string? version=Mcp.Str(git,"version");
        if(Mcp.Str(git,"name")!=name||!ValidVersion(version))throw Error("仓库版本尚未正式发布。");
        var npm=await Metadata(Registry+name+"/"+version,stop).ConfigureAwait(false);
        var repo=npm.GetProperty("repository");
        var dist=npm.GetProperty("dist");
        string? hash=Mcp.Str(dist,"integrity");
        if(Mcp.Str(npm,"version")!=version || Mcp.Str(npm,"name")!=name ||
            Mcp.Str(repo,"url")!="git+https://github.com/"+Repo+".git" || Mcp.Str(repo,"directory")!=key ||
            Mcp.Str(dist,"tarball")!=$"{Registry}{name}/-/{name}-{version}.tgz" || !ValidHash(hash))
            throw Error("官方仓库、发布包或完整性信息不匹配，已取消更新。");
        return new(name,version!,hash!);
    }
    internal static async Task<StudioRelease> Check(CancellationToken stop)
    {
        var components=await Task.WhenAll(Lookup("web",stop),Lookup("mcp",stop)).ConfigureAwait(false);
        return new(components[0],components[1]);
    }

    internal static void VerifyLock(JsonElement packages,StudioRelease release)
    {
        int count=0;
        foreach(var item in packages.EnumerateObject())
        {
            if(item.Name=="")continue;
            if(++count>300 || item.Name.Length>280 || !Regex.IsMatch(item.Name,@"^(?:node_modules/(?:@[\w.-]+/)?[\w.-]+/)*node_modules/(?:@[\w.-]+/)?[\w.-]+\z",RegexOptions.NonBacktracking) || item.Name.Contains("..") ||
               !Uri.TryCreate(Mcp.Str(item.Value,"resolved"),UriKind.Absolute,out var uri)||
               uri.Scheme!="https"||uri.Host!="registry.npmjs.org"||!uri.IsDefaultPort||uri.UserInfo!=""||
               !ValidHash(Mcp.Str(item.Value,"integrity"))||Mcp.Flag(item.Value,"link")==true)
                throw Error("依赖项来源或校验值不符合要求。");
        }
        foreach(var pkg in new[]{release.Web,release.Mcp})
            if(!packages.TryGetProperty("node_modules/"+pkg.Name,out var entry) ||
               Mcp.Str(entry,"version")!=pkg.Version||Mcp.Str(entry,"integrity")!=pkg.Integrity ||
               Mcp.Str(entry,"resolved")!=$"{Registry}{pkg.Name}/-/{pkg.Name}-{pkg.Version}.tgz")
                throw Error("组件版本或 SHA-512 校验不一致。");
    }

    private static async Task<bool> EnsureNode(string folder,StudioCache cache,CancellationToken stop)
    {
        if(File.Exists(NodePath(false)) && File.Exists(Npm(NodePath(false))) &&
            FileVersionInfo.GetVersionInfo(NodePath(false)).FileMajorPart>=22)return false;
        await cache.Node(folder,Runtime,RuntimeHash,stop).ConfigureAwait(false);
        if(!File.Exists(NodePath(true,folder))||!File.Exists(Npm(NodePath(true,folder))))throw Error("独立运行环境不完整。");
        return true;
    }

    private static async Task Install(StudioVersion version,StudioRelease release,StudioCache cache,CancellationToken stop)
    {
        string dir=version.DirectoryPath;
        var entries=new Dictionary<string,string>{{release.Web.Name,release.Web.Version},{release.Mcp.Name,release.Mcp.Version}};
        File.WriteAllBytes(Path.Combine(dir,"package.json"),JsonSerializer.SerializeToUtf8Bytes(new { @private=true,dependencies=entries }));
        string config=Path.Combine(dir,"empty.npmrc");
        File.WriteAllText(config,"");
        string[] args=["--prefix",dir,"--userconfig",config,"--globalconfig",Path.Combine(dir,"global.npmrc"),
            "--registry="+Registry,"--ignore-scripts","--no-audit","--no-fund","--no-progress","--no-bin-links",
            "--fetch-retries=2","--fetch-timeout=24000","--fetch-retry-mintimeout=1200","--prefer-offline","--cache",Path.Combine(Root,"Registry")];
        await StudioProcess.Execute(version.Node,dir,[Npm(version.Node),"install","--package-lock-only",..args],stop,120).ConfigureAwait(false);
        string file=Path.Combine(dir,"package-lock.json");
        if(new FileInfo(file).Length>1024*1024)throw Error("组件依赖过多。");
        await cache.Install(file,release,()=>StudioProcess.Execute(version.Node,dir,
            [Npm(version.Node),"ci","--offline",..args],stop,120),stop).ConfigureAwait(false);
        if(!version.Ready)throw Error("安装包缺少编辑器或 MCP 入口。");
        foreach(var pkg in new[]{release.Web,release.Mcp})
        {
            string f=Path.Combine(dir,"node_modules",pkg.Name,"package.json");
            var meta=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(f));
            if(Mcp.Str(meta,"version")!=pkg.Version||Mcp.Str(meta,"name")!=pkg.Name)
                throw Error("安装后的版本不匹配。");
        }
    }

    internal static async Task<string> Update(bool automatic,CancellationToken stop,IProgress<UpdateStep>? progress=null,bool repair=false)
    {
        stop.ThrowIfCancellationRequested();
        using var guard=Lock();
        StudioInstall state;
        try{state=Read();}
        catch(CageException) when(repair&&!automatic){state=new();}
        if(automatic&&!Due(state))return "";
        string? candidate=null;
        bool committing=false;
        try
        {
            progress?.Report(new("核对原仓库和 npm 发布版本"));
            var release=await Check(stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            if(!repair&&release.Matches(state.Active)&&Usable(state.Active))
            {
                string status="当前已是最新版 "+release.Label;
                Write(state with {Checked=DateTimeOffset.UtcNow,LastResult=status,Failed=false});
                return status;
            }
            if(state.Active is { } old && (Version.Parse(old.WebVersion)>Version.Parse(release.Web.Version) ||
                Version.Parse(old.McpVersion)>Version.Parse(release.Mcp.Version)))
                throw Error("上游版本低于已安装版本，不自动降级。");
            string id=Guid.NewGuid().ToString("N");
            string dir=VersionPath(id);
            Directory.CreateDirectory(dir);
            candidate=dir;
            var cache=new StudioCache(Http,progress);
            progress?.Report(new("准备独立运行环境"));
            bool portable=await EnsureNode(dir,cache,stop).ConfigureAwait(false);
            var version=new StudioVersion(id,release.Web.Version,release.Mcp.Version,portable,PrivateRuntime:portable);
            progress?.Report(new($"确认模拟器 {version.Label} 的依赖清单"));
            await Install(version,release,cache,stop).ConfigureAwait(false);
            version=version with {Fingerprint=Fingerprint(version)};
            progress?.Report(new("检查网页编辑器",0,3,"项"));
            string probe=Path.Combine(dir,"probe");
            using(var server=await SimulatorServer.Start(version,probe,null,stop).ConfigureAwait(false))
            {
                await server.Probe(stop).ConfigureAwait(false);
                progress?.Report(new("检查模拟器 MCP",1,3,"项"));
                using var agent=await SimulatorAgent.Start(version,probe,stop).ConfigureAwait(false);
                await agent.Probe(stop).ConfigureAwait(false);
                progress?.Report(new("核对安装文件",2,3,"项"));
                if(!server.Alive||!Usable(version))throw Error("模拟器启动后未能通过检查，已保留原版本。");
            }
            string result=$"已准备 {version.Label}，下次启动模拟器生效";
            progress?.Report(new("组件检查完成",3,3,"项"));
            var back=Usable(state.Active)?state.Active:Usable(state.Previous)?state.Previous:null;
            stop.ThrowIfCancellationRequested();
            committing=true;
            Write(new(version,back,state.Active==null||state.Automatic,DateTimeOffset.UtcNow,result));
            return result;
        }
        catch(Exception ex) when(!stop.IsCancellationRequested&&!committing)
        {
            string cause=ex switch
            {
                HttpRequestException h=>h.StatusCode==null?"网络连接中断":$"上游暂时不可用（HTTP {(int)h.StatusCode}）",
                OperationCanceledException=>"更新等待超时",
                JsonException or KeyNotFoundException=>"上游版本信息不完整",
                _=>"安装或启动校验未通过"
            };
            if(state.Active!=null)
            {
                try{Write(state with {Checked=DateTimeOffset.UtcNow,LastResult=cause+"，保留原版本",Failed=true});}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or CageException){}
            }
            if(ex is CageException or InvalidDataException)throw;
            throw Error(cause+"。当前组件和工程未改动，请稍后重试。");
        }
        finally
        {
            // Only the unique, never activated candidate belongs to this call.
            if(!committing&&candidate!=null)
            {
                try{Directory.Delete(candidate,true);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
