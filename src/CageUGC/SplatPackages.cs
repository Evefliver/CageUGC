using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace CageUGC;

// Catalog ships inside the verified Graphics module. Only a user action in the
// desktop UI can install. Downloads, optional imports and launches share pins.
internal static class SplatPackages
{
    internal sealed record Entry(string Engine,string Build,string Archive,long Bytes,string Digest,
        Dictionary<string,string> Executables);
    private static readonly HttpClient Client=new(){Timeout=Timeout.InfiniteTimeSpan};
    private static readonly string[] Payload=["learn.exe","mw_splat.exe","component.json","source.zip","MPL-2.0.txt","third-party.zip"];
    private static string[] Files(string id)=>id=="opt1-flash"?[..Payload,"opt1-plus-learn.exe","opt1-plus-mw_splat.exe","opt1-plus-source.zip"]:Payload;
    private static readonly SemaphoreSlim Gate=new(1,1);
    private static string Version=>Program.Version.Split('+')[0];
    private static string Root=>Path.Combine(SimulatorPackages.Root,"Fitters");
    private static CageException Bad(string text)=>new("CG584",text);
    internal static string Name(string id)=>id switch
    {
        "opt1-flash"=>"opt1-flash","opt1-plus"=>"opt1-plus","opt1-pro"=>"opt1-pro（实验性）",_=>throw Bad("请选择 opt1-flash、opt1-plus 或 opt1-pro（实验性）。")
    };
    internal static Entry Lookup(string id)
    {
        _=Name(id);
        if(id=="opt1-plus")id="opt1-flash";
        string path=Path.Combine(AppPaths.Modules,"Graphics","catalog.json");
        if(!File.Exists(path))throw Bad("缺少图元组件清单，请从当前 CageUGC 安装包恢复 Graphics 模块。");
        var e=JsonSerializer.Deserialize<Entry[]>(File.ReadAllBytes(path),Store.Wire)?.SingleOrDefault(x=>x.Engine==id);
        static bool Pin(string? value)=>value?.Length==64 && value.All(Uri.IsHexDigit);
        if(e==null||e.Archive!=$"CageUGC-{Version}-win-x64.{(id=="opt1-flash"?"opt1-flash-opt1-plus":id)}.zip"||
           e.Bytes is <=0 or >128*1024*1024||!Pin(e.Digest)||e.Executables==null||
           Files(e.Engine).Where(f=>f.EndsWith(".exe")).Any(f=>!Pin(e.Executables.GetValueOrDefault(f))))
            throw Bad("图元工具清单与本版不匹配。");
        return e;
    }
    private static string Folder(Entry e)=>Path.Combine(Root,e.Engine+"-"+e.Digest);
    private static bool Matches(string path,string expected)
    {
        using var input=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)).Equals(expected,StringComparison.OrdinalIgnoreCase);
    }
    internal static string Engine(string id,string file)
    {
        if(file is not ("learn.exe" or "mw_splat.exe"))throw Bad("不支持的图元程序。");
        var e=Lookup(id);
        if(id=="opt1-plus")file="opt1-plus-"+file;
        string path=Path.Combine(Folder(e),file);
        if(!File.Exists(path)||!Matches(path,e.Executables[file]))
            throw Bad($"请到「2D 模拟器 → 图元拼图」安装或修复 {Name(id)}。");
        return path;
    }
    internal static bool Ready(string id,bool verify=false)
    {
        try
        {
            var e=Lookup(id);
            return Files(e.Engine).All(f=>File.Exists(Path.Combine(Folder(e),f)))&&
                (!verify||Files(e.Engine).Where(f=>f.EndsWith(".exe")).All(f=>Matches(Path.Combine(Folder(e),f),e.Executables[f])));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or CageException or InvalidOperationException){return false;}
    }
    private static string? Build(string id)
    {
        try{return Lookup(id).Build.Replace("opt1-flash",id);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or CageException or InvalidOperationException){return null;}
    }
    internal static object[] Status()=>new[]{"opt1-flash","opt1-plus","opt1-pro"}.Select(id=>new
    {
        engine=id,experimental=id=="opt1-pro",installed=Ready(id,true),focus=id=="opt1-pro",
        build=Build(id)
    }).ToArray();

    internal static async Task Install(string id,string? local,IProgress<UpdateStep>? progress,CancellationToken stop)
    {
        var e=Lookup(id);
        if(!await Gate.WaitAsync(0,stop))throw Bad("已有安装任务，请稍后再试。");
        string scratch=Path.Combine(Root,".incoming-"+Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(scratch);
            string file=Path.Combine(scratch,e.Archive);
            if(local==null)
            {
                var uri=new Uri($"https://github.com/Evefliver/CageUGC/releases/download/v{Version}/{e.Archive}");
                await UpdateDownload.FileTo(Client,uri,file,e.Bytes,"下载 "+Name(id),progress,stop);
            }
            else
            {
                if(new FileInfo(local).Length!=e.Bytes)throw Bad($"请选用当前发布页的 {e.Archive}。");
                File.Copy(local,file);
            }
            progress?.Report(new("正在校验 "+Name(id)));
            string stage=Path.Combine(scratch,"payload");
            Extract(e,file,stage,stop);
            stop.ThrowIfCancellationRequested();
            string target=Folder(e);
            string backup=Path.Combine(scratch,"old");
            if(Directory.Exists(target))Directory.Move(target,backup);
            try{Directory.Move(stage,target);}
            catch
            {
                if(Directory.Exists(backup)&&!Directory.Exists(target))Directory.Move(backup,target);
                throw;
            }
        }
        finally
        {
            Gate.Release();
            try{if(Directory.Exists(scratch)&&(!Directory.Exists(Path.Combine(scratch,"old"))||Directory.Exists(Folder(e))))Directory.Delete(scratch,true);}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    internal static void Extract(Entry e,string file,string stage,CancellationToken token)
    {
        if(new FileInfo(file).Length!=e.Bytes||!Matches(file,e.Digest))throw Bad("图元工具下载校验失败，原组件保持不变。");
        using var archive=ZipFile.OpenRead(file);
        string[] files=Files(e.Engine);
        if(archive.Entries.Count!=files.Length||files.Any(name=>archive.GetEntry(name)==null)
            ||archive.Entries.Sum(x=>x.Length)>256L*1024*1024)throw Bad("图元工具包内容不完整。");
        Directory.CreateDirectory(stage);
        foreach(string name in files)
        {
            token.ThrowIfCancellationRequested();
            string output=Path.Combine(stage,name);
            archive.GetEntry(name)!.ExtractToFile(output);
            if(name.EndsWith(".exe")&&!Matches(output,e.Executables[name]))throw Bad("图元程序校验失败。");
        }
        var meta=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(stage,"component.json")));
        if(Mcp.Str(meta,"commit")!=SplatJob.Commit||Mcp.Str(meta,"engine")!=e.Engine||Mcp.Str(meta,"build")!=e.Build)
            throw Bad("图元版本不匹配。");
    }
}
