using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CageUGC;

// The history index never contains screen contents, window titles or input
// parameters. A separately requested picture stays outside report exports.
internal static class RunArchive
{
    internal sealed record Entry(string Id, DateTimeOffset At, string Build, string CaseName, string Plan,
        bool Resumed, Checkpoint.Receipt Receipt, double Ms, string? PictureHash, string? TemplateHash);
    internal sealed record Diff(string Previous,string Current,string PreviousBuild,string CurrentBuild,
        bool PreviouslyPassed,bool Passed,int CompletedChange,double? DeltaMs,double? DeltaPercent,object[] Steps);
    private static string Home=>Path.Combine(Store.Root,"Automation","History");
    private static readonly Regex Key=new("^[0-9a-f]{32}\\z",RegexOptions.CultureInvariant);
    private static CageException Bad(string message)=>new("CG360",message);
    internal static string Label(JsonElement args)
    {
        string name=Mcp.Str(args,"caseName")?.Trim()??"";
        if(name.Length>48||name.Any(c=>!(char.IsLetterOrDigit(c)||c is '-' or '_' or '.' or ' '))||
           name.StartsWith("sk-",StringComparison.OrdinalIgnoreCase))throw Bad("用例名最多 48 个字母、数字、汉字、空格或 -_.。请勿填写隐私内容。");
        return name;
    }
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Scope()
    {
        var id=OperationTiming.Current.Value?.ArchiveOwner??"operator";
        // Names are never used as path components. Stable across reconnects
        // for the same local identity, independent of secret rotation.
        return Hash("scope|"+id)[..24];
    }
    private static void DirectoryReady(string path)
    {
        Directory.CreateDirectory(path);
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw Bad("验收目录不接受链接。");
    }
    private static string Folder(bool visibleToUser=false)
    {
        DirectoryReady(Path.Combine(Store.Root,"Automation"));
        DirectoryReady(Home);
        if(visibleToUser)return Home;
        string folder=Path.Combine(Home,Scope());
        DirectoryReady(folder);
        return folder;
    }
    private static string Checked(string path)
    {
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw Bad("验收记录不能是链接。");
        return path;
    }
    internal static string FileFor(Entry item,string extension)
    {
        if(!Key.IsMatch(item.Id)||extension is not (".png" or ".steps"))throw Bad("记录标识无效。");
        string path=Find(item.Id,true);
        string file=Checked(Path.ChangeExtension(path,extension));
        string? hash=extension==".png"?item.PictureHash:item.TemplateHash;
        using var input=File.OpenRead(file);
        if(hash==null||input.Length>(extension==".png"?12*1024*1024:65536)||
            Convert.ToHexString(SHA256.HashData(input))!=hash)throw Bad("文件内容已变化，请先核对原始记录。");
        return file;
    }
    private static IEnumerable<string> Directories(bool all)
    {
        if(!all){yield return Folder();yield break;}
        foreach(string path in Directory.EnumerateDirectories(Folder(true)))
        {
            string name=Path.GetFileName(path);
            if(name.Length==24&&name.All(char.IsAsciiHexDigit)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                yield return path;
        }
    }
    private static string Find(string? id,bool all)
    {
        if(id==null||!Key.IsMatch(id))throw Bad("请使用 history 返回的记录 id。");
        foreach(string folder in Directories(all))
        {
            string file=Path.Combine(folder,id+".json");
            if(File.Exists(file))return Checked(file);
        }
        throw Bad("找不到此身份可见的验收记录。");
    }
    private static Entry Read(string file)
    {
        if(new FileInfo(Checked(file)).Length>128*1024)throw Bad("验收记录过大。");
        var result=JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(file),Store.Wire);
        if(result?.Receipt?.Steps==null||result.Id!=Path.GetFileNameWithoutExtension(file)||!Key.IsMatch(result.Id)||
            result.Receipt.Steps.Length>100||result.Plan is not {Length:24}||!result.Plan.All(char.IsAsciiHexDigit))
            throw Bad("验收记录不完整。");
        return result;
    }
    internal static Entry[] Recent(int limit,string? name=null,bool all=false)
    {
        var list=new List<Entry>();
        foreach(string path in Directories(all).SelectMany(d=>new DirectoryInfo(d).EnumerateFiles("*.json",
            new EnumerationOptions{AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true}))
            .OrderByDescending(f=>f.LastWriteTimeUtc).Take(2048).Select(f=>f.FullName))
        {
            try
            {
                var entry=Read(path);
                if(string.IsNullOrEmpty(name)||entry.CaseName==name)list.Add(entry);
                if(list.Count>=Math.Clamp(limit,1,512))break;
            }
            catch(Exception error) when(error is JsonException or IOException or UnauthorizedAccessException or CageException)
            { /* Leave a damaged report intact. Other runs remain usable. */ }
        }
        return list.ToArray();
    }
    internal static object Summary(Entry entry)=>new
    {
        entry.Id,entry.At,entry.Build,entry.CaseName,entry.Plan,entry.Resumed,entry.Ms,entry.Receipt.Run,
        entry.Receipt.Count,entry.Receipt.Completed,entry.Receipt.Passed,entry.Receipt.RetryRequired,entry.Receipt.Failure,
        picture=entry.PictureHash!=null,template=entry.TemplateHash!=null
    };
    internal static object Query(string action,JsonElement args,bool manual)
    {
        if(action=="history")
        {
            var rows=Recent(Mcp.Num(args,"limit")??40,Label(args),manual);
            return new{count=rows.Length,records=rows.Select(Summary)};
        }
        var selected=Read(Find(Mcp.Str(args,"record"),manual));
        if(action=="report")return selected;
        var baseline=Read(Find(Mcp.Str(args,"baseline"),manual));
        return Compare(baseline,selected);
    }
    internal static Diff Compare(Entry previous,Entry current)
    {
        if(previous.Id==current.Id||previous.Plan!=current.Plan)throw Bad("请选择同一展开方案的两次不同记录。");
        bool both=previous.Receipt.Passed&&current.Receipt.Passed&&!previous.Resumed&&!current.Resumed;
        var steps=current.Receipt.Steps.Join(previous.Receipt.Steps,a=>a.Index,b=>b.Index,(a,b)=>(object)new
        {
            a.Index,a.Action,previous=b.Ok,current=a.Ok,previousCode=b.Code,currentCode=a.Code,
            deltaMs=both&&a.Ok&&b.Ok?(double?)Math.Round(a.Ms-b.Ms,2):null
        }).ToArray();
        return new(previous.Id,current.Id,previous.Build,current.Build,previous.Receipt.Passed,current.Receipt.Passed,
            current.Receipt.Completed-previous.Receipt.Completed,both?Math.Round(current.Ms-previous.Ms,2):null,
            both&&previous.Ms>0?Math.Round((current.Ms/previous.Ms-1)*100,2):null,steps);
    }
    private static string Write(string path,byte[] bytes)
    {
        using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))file.Write(bytes);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
    internal static async Task<object> StoreRun(JsonElement args,string name,string digest,Checkpoint.Receipt receipt,
        string window,uint pid,bool manual,CancellationToken stop)
    {
        string id=Guid.NewGuid().ToString("N");
        var at=DateTimeOffset.UtcNow;
        try
        {
            string folder=Folder();
            string prefix=Path.Combine(folder,id);
            var warnings=new List<string>();
            string? picture=null,template=null;
            if(manual&&Mcp.Flag(args,"keepSteps")==true&&args.TryGetProperty("steps",out var original))
            {
                byte[] bytes=Encoding.UTF8.GetBytes(original.GetRawText());
                if(bytes.Length>65536)warnings.Add("原始方案过大，未保存步骤。");
                else template=Write(prefix+".steps",bytes);
            }
            if(Mcp.Flag(args,"keepImage")==true)
            {
                try
                {
                    if(stop.IsCancellationRequested||DesktopProtection.Paused||!DesktopTools.SameForeground(window,pid))
                        throw Bad("目标已切换或任务已中断。");
                    DesktopProtection.Recheck.Value?.Invoke();
                    if(new DirectoryInfo(folder).EnumerateFiles("*.png").Sum(f=>f.Length)>=256L*1024*1024)
                        throw Bad("验收截图达到 256 MiB，暂停新增截图。");
                    using var grab=await WindowCapture.GrabAsync(window,1800,stop,preferVisible:true);
                    if(!grab.Foreground||grab.Occluded||grab.Pid!=pid||grab.Frame!=grab.Area||
                        !DesktopTools.SameForeground(window,pid))throw Bad("目标已变化或被遮挡。");
                    using var buffer=new MemoryStream();
                    grab.Image.Save(buffer,ImageFormat.Png);
                    if(buffer.Length>12*1024*1024)throw Bad("验收截图过大。");
                    DesktopProtection.Recheck.Value?.Invoke();
                    stop.ThrowIfCancellationRequested();
                    picture=Write(prefix+".png",buffer.ToArray());
                }
                catch(Exception e) when(e is not OutOfMemoryException)
                {warnings.Add("未保存截图。"+(e is CageException problem?problem.Message:"请核对窗口和写入状态。"));}
            }
            var item=new Entry(id,at,Program.Version,name,Hash("plan|"+digest)[..24],Mcp.Str(args,"action")=="resume",
                receipt,Math.Round(receipt.Steps.Sum(s=>s.Ms),2),picture,template);
            Write(prefix+".json",JsonSerializer.SerializeToUtf8Bytes(item,Store.Wire));
            return new{saved=true,record=Summary(item),warnings};
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or CageException or JsonException)
        {
            return new{saved=false,message="未能保存验收记录，操作结果仍以 receipt 为准。请检查磁盘与目录权限，不要自动重跑。"};
        }
    }
}
