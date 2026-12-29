using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CageUGC;

internal sealed record ExtensionMethod(string Name,string Description,JsonElement InputSchema,string? Path=null,string Method="POST")
{
    public override string ToString()=>Name;
}
internal sealed record ExtensionSpec(string Id,string Title,string Transport,string? Command=null,string[]? Args=null,string? Directory=null,
    string? Url=null,string? TokenEnv=null,ExtensionMethod[]? Tools=null,int Version=1)
{
    internal static string Root=>Path.Combine(Store.Root,"Extensions","Sources");
    internal static CageException Bad(string text)=>new("CG593",text);
    internal static bool ToolName(string? value)=>value is {Length:>0 and <=128}&&Regex.IsMatch(value,@"^[a-zA-Z0-9_./:-]+\z");
    internal static Uri Endpoint(string? url)
    {
        if(url is not {Length:>0 and <=2000}||!Uri.TryCreate(url,UriKind.Absolute,out var uri)||
           uri.UserInfo!=""||uri.Fragment!=""||uri.Query!=""||uri.Scheme!=Uri.UriSchemeHttps&&
           !(uri.Scheme==Uri.UriSchemeHttp&&uri.Host is "127.0.0.1" or "localhost" or "[::1]"))
            throw Bad("仅支持本机 HTTP 或 HTTPS 地址，不能在网址里放密钥或参数。");
        return uri;
    }
    internal string ProgramPath()
    {
        if(string.IsNullOrWhiteSpace(Command))throw Bad("需要可执行程序路径。");
        var name=Command;
        if(Path.GetExtension(name)=="")name+=".exe";
        if(name.StartsWith(@"\\",StringComparison.Ordinal)||!name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            throw Bad("标准输入输出服务请直接指定本机可执行文件。");
        string? exe;
        if(Path.IsPathFullyQualified(name))exe=Path.GetFullPath(name);
        else if(Path.GetFileName(name)!=name)exe=Path.GetFullPath(name,Directory??AppPaths.Root);
        else exe=(Environment.GetEnvironmentVariable("PATH")??"").Split(';',StringSplitOptions.RemoveEmptyEntries)
            .Select(x=>x.Trim().Trim('"')).Where(x=>Path.IsPathFullyQualified(x)&&!x.StartsWith(@"\\",StringComparison.Ordinal))
            .Select(x=>Path.Combine(x,name)).FirstOrDefault(File.Exists);
        if(!File.Exists(exe)||Path.GetFileName(exe).Equals("CageUGC.Mcp.exe",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(exe).Equals("CageUGC.exe",StringComparison.OrdinalIgnoreCase))
            throw Bad("找不到外部程序，或目标是 CageUGC 自身。");
        return Path.GetFullPath(exe);
    }
    internal ExtensionSpec Validate()
    {
        if(Version!=1||!TeamOptions.ValidName(Id)||Title is not {Length:>0 and <=64}||Title.Any(char.IsControl))
            throw Bad("扩展版本应为 1，编号用字母、数字、短横线或下划线，标题不超过 64 字。");
        if(TokenEnv!=null&&!Regex.IsMatch(TokenEnv,@"^CAGE_EXT_[A-Z0-9_]{1,64}\z"))
            throw Bad("密钥只支持引用 CAGE_EXT_ 开头的环境变量。");
        if(Transport=="stdio")
        {
            if(Url!=null||Tools!=null || TokenEnv!=null || Args is {Length:>80} ||
               Args?.Any(a=>a==null||a.Length>4096||a.Any(char.IsControl))==true||
               Directory!=null && (!Path.IsPathFullyQualified(Directory)||Directory.StartsWith(@"\\",StringComparison.Ordinal)||
               !System.IO.Directory.Exists(Directory)))throw Bad("请检查程序、工作目录和启动参数。");
            return this with {Command=ProgramPath(),Args=Args??[]};
        }
        if((Transport is not ("mcp-http" or "rest"))||Command!=null||Args!=null||Directory!=null)
            throw Bad("接入方式支持 stdio、mcp-http、rest。");
        var origin=Endpoint(Url);
        if(Transport=="rest")
        {
            if(Tools is not {Length:>0 and <=96}||Tools.Select(t=>t.Name).Distinct().Count()!=Tools.Length)
                throw Bad("REST 接口需要 1–96 个不重名的操作。");
            foreach(var t in Tools)
            {
                if(!ToolName(t.Name)||t.Method is not ("GET" or "POST")||t.Path is not {Length:>0 and <=512}||
                   t.Path.Contains("..")||!Regex.IsMatch(t.Path,@"^/[a-zA-Z0-9._/-]*\z")||t.Path.StartsWith("//")||
                   new Uri(origin,t.Path).GetLeftPart(UriPartial.Authority)!=origin.GetLeftPart(UriPartial.Authority)||
                   t.InputSchema.ValueKind!=JsonValueKind.Object||Mcp.Str(t.InputSchema,"type")!="object"||
                   t.Description is not {Length:>0 and <=1500})throw Bad("REST 接口需要固定的同站路径、GET/POST、说明和参数定义。");
            }
        }
        else if(Tools!=null)throw Bad("MCP 接口通过服务发现工具。");
        return this with {Url=origin.AbsoluteUri};
    }
    internal static ExtensionSpec[] Parse(string json,string? baseFolder=null)
    {
        if(json.Length>512*1024)throw Bad("配置超过 512 KiB。");
        var data=JsonSerializer.Deserialize<JsonElement>(json,Store.Wire);
        if(data.TryGetProperty("mcpServers",out var servers))
        {
            var result=new List<ExtensionSpec>();
            foreach(var item in servers.EnumerateObject())
            {
                var v=item.Value;
                if(v.EnumerateObject().Any(p=>p.Name is not ("type" or "command" or "args" or "cwd" or "url" or "tokenEnv")))
                    throw Bad("请去掉配置中的环境变量、请求头和其他私有字段，避免将凭据复制到扩展目录。");
                if(v.TryGetProperty("args",out var args)&&(args.ValueKind!=JsonValueKind.Array||args.EnumerateArray().Any(a=>a.ValueKind!=JsonValueKind.String)))
                    throw Bad("启动参数需要字符串数组。");
                string? endpoint=Mcp.Str(v,"url");
                string? work=Mcp.Str(v,"cwd");
                if(work!=null&&baseFolder!=null)work=Path.GetFullPath(work,baseFolder);
                if(result.Count>=24||result.Any(s=>s.Id.Equals(item.Name,StringComparison.OrdinalIgnoreCase)))throw Bad("服务过多或存在重复名称。");
                result.Add(new ExtensionSpec(item.Name,item.Name,endpoint==null?"stdio":"mcp-http",Mcp.Str(v,"command"),
                    endpoint==null?Mcp.StringArray(v,"args"):null,endpoint==null?work??baseFolder:null,endpoint,Mcp.Str(v,"tokenEnv")).Validate());
            }
            if(result.Count==0)throw Bad("未找到 MCP 服务。");
            return [..result];
        }
        var config=data.Deserialize<ExtensionSpec>(new JsonSerializerOptions(Store.Wire){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow})
            ??throw Bad("配置没有内容。");
        if(config.Transport=="stdio"&&baseFolder!=null)
            config=config with {Directory=config.Directory==null?baseFolder:Path.GetFullPath(config.Directory,baseFolder)};
        return [config.Validate()];
    }
    internal static ExtensionSpec[] Installed()
    {
        if(!System.IO.Directory.Exists(Root))return [];
        var results=new List<ExtensionSpec>();
        foreach(var file in System.IO.Directory.EnumerateFiles(Root,"*.json").Take(128))
        {
            if(new FileInfo(file).Length>524288||File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))continue;
            try
            {
                var s=Parse(File.ReadAllText(file)).Single();
                if(Path.GetFileNameWithoutExtension(file).Equals(s.Id,StringComparison.OrdinalIgnoreCase))results.Add(s);
            }
            catch(Exception){ /* Keep other extensions usable if an executable has moved. */ }
        }
        return [..results.OrderBy(s=>s.Title)];
    }
    public override string ToString()=>Title+"   ·   "+Transport;
}
