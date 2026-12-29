using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CageUGC;

// Always assemble a complete, checked tree. Both update modes use the same
// installer, transaction, startup probe and rollback receipt.
internal static class ModuleUpdate
{
    internal static readonly string[] Ids=["Core","Runtime","Resources","Graphics","Studio"];
    internal sealed record Item(string Path,long Bytes,string Hash);
    internal sealed record Part(string Id,string Hash,long Bytes,Item[] Files);
    internal sealed record Manifest(int Schema,string Package,Part[] Parts);
    private static bool Digest(string? value)=>value is {Length:64} && value.All(Uri.IsHexDigit);
    private static IOException Invalid()=>new("模块清单或文件校验失败，当前版本未改变。请改用全量更新。");
    internal static string Group(string path)=>path switch
    {
        _ when path.StartsWith("Modules/Graphics/",StringComparison.Ordinal)=>"Graphics",
        _ when path.StartsWith("Modules/Studio/",StringComparison.Ordinal)=>"Studio",
        _ when path.StartsWith("Resources/",StringComparison.Ordinal)=>"Resources",
        _ when path.StartsWith("Runtime/",StringComparison.Ordinal) && !path.StartsWith("Runtime/CageUGC.",StringComparison.Ordinal)=>"Runtime",
        _=>"Core"
    };
    internal static long Validate(Manifest m,string package)
    {
        if(m.Schema!=1 || m.Package!=package || m.Parts?.Length!=Ids.Length)throw Invalid();
        var ids=new HashSet<string>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var part in m.Parts)
        {
            if(part==null || !Ids.Contains(part.Id) || !ids.Add(part.Id) || !Digest(part.Hash) ||
                part.Bytes is <1 or >1073741824 || part.Files is not {Length:>0})throw Invalid();
            foreach(var file in part.Files)
            {
                if(file==null || string.IsNullOrEmpty(file.Path) || file.Path.Length>300 || !Digest(file.Hash) ||
                    file.Bytes<0 || file.Bytes>3221225472L-total || !names.Add(file.Path) ||
                    names.Count>4000 || Group(file.Path)!=part.Id)throw Invalid();
                ReleaseUpdate.ValidateRelative(file.Path);
                total+=file.Bytes;
            }
        }
        foreach(var file in new[]{"CageUGC.exe","CageUGC.Mcp.exe","Runtime/CageUGC.dll","Runtime/CageUGC.runtimeconfig.json",
                    "Runtime/CageUGC.deps.json","Runtime/hostfxr.dll","Modules/Compute/CageUGC.Compute.dll",
                    "Modules/Capture/CageUGC.Capture.dll","Modules/Vision/CageUGC.Ocr.exe"})
            if(!names.Contains(file))throw Invalid();
        return total;
    }
    private static async Task<bool> Matches(string path,long bytes,string digest,CancellationToken token)
    {
        if(!File.Exists(path) || new FileInfo(path).Length!=bytes)return false;
        using var stream=File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream,token)).Equals(digest,StringComparison.OrdinalIgnoreCase);
    }
    internal static async Task<string> Stage(HttpClient client,ReleaseUpdate.Release release,string root,
        IProgress<UpdateStep>? progress,CancellationToken stop)
    {
        if(!release.Modular)throw Invalid();
        using var clock=CancellationTokenSource.CreateLinkedTokenSource(stop);
        clock.CancelAfter(TimeSpan.FromMinutes(15));
        var token=clock.Token;
        string package=release.Package;
        Uri Asset(string suffix)=>new(release.Zip,package+suffix);
        progress?.Report(new("读取模块清单"));
        var sha=ReleaseUpdate.ReadChecksum(Encoding.UTF8.GetString(await UpdateDownload.Small(client,
            Asset(".modules.json.sha256"),4096,token)),package+".modules.json");
        var raw=await UpdateDownload.Small(client,Asset(".modules.json"),2097152,token);
        if(!Convert.ToHexString(SHA256.HashData(raw)).Equals(sha,StringComparison.OrdinalIgnoreCase))throw Invalid();
        var manifest=JsonSerializer.Deserialize<Manifest>(raw,Store.Wire)??throw Invalid();
        long total=Validate(manifest,package);
        if(Path.GetPathRoot(root) is {Length:3} drive && new DriveInfo(drive).AvailableFreeSpace<total*3+33554432)
            throw new IOException("空间不足，无法组装更新及备份。");
        string folder=Path.Combine(root,"Data","Updates",Guid.NewGuid().ToString("N"));
        string payload=Path.Combine(folder,"app");
        if(!Path.GetFullPath(folder).StartsWith(Path.GetFullPath(Path.Combine(root,"Data","Updates"))+
            Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw Invalid();
        Directory.CreateDirectory(payload);
        try
        {
            ReleaseUpdate.Job(Path.TrimEndingDirectorySeparator(root),payload);
            int count=0;
            foreach(var part in manifest.Parts)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report(new("核对本机模块 · "+part.Id,count,Ids.Length,"项"));
                bool reuse=true;
                foreach(var file in part.Files)
                    if(!await Matches(UpdateTransaction.Checked(root,file.Path),file.Bytes,file.Hash,token)){reuse=false;break;}
                if(reuse)
                {
                    foreach(var file in part.Files)
                    {
                        token.ThrowIfCancellationRequested();
                        var dest=UpdateTransaction.Checked(payload,file.Path);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        File.Copy(UpdateTransaction.Checked(root,file.Path),dest);
                    }
                }
                else
                {
                    string archive=Path.Combine(folder,part.Id+".zip");
                    await UpdateDownload.FileTo(client,Asset("."+part.Id+".zip"),archive,part.Bytes,
                        "下载模块 · "+part.Id,progress,token);
                    if(!await Matches(archive,part.Bytes,part.Hash,token))throw Invalid();
                    ReleaseUpdate.Extract(archive,payload,package,token,progress,part:true);
                    File.Delete(archive);
                }
                foreach(var file in part.Files)
                    if(!await Matches(UpdateTransaction.Checked(payload,file.Path),file.Bytes,file.Hash,token))throw Invalid();
                progress?.Report(new((reuse?"复用模块 · ":"已下载并校验 · ")+part.Id,++count,Ids.Length,"项"));
            }
            if(Directory.EnumerateFiles(payload,"*",SearchOption.AllDirectories).Count()!=manifest.Parts.Sum(p=>p.Files.Length)
                || UpdateTransaction.Build(payload).Split('+')[0]!=release.Version.ToString())throw Invalid();
            token.ThrowIfCancellationRequested();
            return payload;
        }
        catch
        {
            try{ReleaseUpdate.Job(Path.TrimEndingDirectorySeparator(root),payload);Directory.Delete(folder,true);}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){ }
            throw;
        }
    }
}
