using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CageUGC;

// Only an artifact whose digest matches the independently verified metadata
// can be reused. Keep downloads separate from both npm's cache and projects.
internal sealed class StudioCache(HttpClient client,IProgress<UpdateStep>? progress)
{
    private static bool Matches(string file,HashAlgorithmName kind,byte[] expected)
    {
        if(!File.Exists(file))return false;
        try
        {
            using var stream=File.OpenRead(file);
            byte[] actual=kind==HashAlgorithmName.SHA512?SHA512.HashData(stream):SHA256.HashData(stream);
            return expected.AsSpan().SequenceEqual(actual);
        }
        catch(IOException){return false;}
    }

    private async Task<string> Fetch(Uri url,byte[] hash,string extension,long max,string label,CancellationToken stop)
    {
        string folder=Path.Combine(SimulatorPackages.Root,"Registry","packs");
        Directory.CreateDirectory(folder);
        var kind=hash.Length==64?HashAlgorithmName.SHA512:HashAlgorithmName.SHA256;
        string target=Path.Combine(folder,Convert.ToHexString(hash)+extension);
        stop.ThrowIfCancellationRequested();
        if(Matches(target,kind,hash))return target;
        string pending=Path.Combine(folder,Guid.NewGuid().ToString("N")+".part");
        try
        {
            await UpdateDownload.FileTo(client,url,pending,max,label,progress,stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            if(!Matches(pending,kind,hash))throw new CageException("CG582",label+" · 文件校验失败，未安装。");
            File.Move(pending,target,true);
            return target;
        }
        finally
        {
            try{File.Delete(pending);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    internal async Task Node(string folder,string runtime,string hash,CancellationToken stop)
    {
        string zip=await Fetch(new Uri($"https://nodejs.org/dist/v24.19.0/{runtime}.zip"),
            Convert.FromHexString(hash),".zip",80L<<20,"下载独立 Node.js",stop).ConfigureAwait(false);
        using var archive=ZipFile.OpenRead(zip);
        int i=0;
        string root=Path.GetFullPath(Path.Combine(folder,runtime))+Path.DirectorySeparatorChar;
        foreach(var file in archive.Entries)
        {
            stop.ThrowIfCancellationRequested();
            string path=Path.GetFullPath(Path.Combine(folder,file.FullName));
            if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Node.js 文件位置异常。");
            if(file.Name.Length>0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                file.ExtractToFile(path);
            }
            i++;
            if(i%80==0||i==archive.Entries.Count)
                progress?.Report(new("解压独立 Node.js",i,archive.Entries.Count,"个文件"));
        }
    }

    private static bool Supports(JsonElement pkg,string kind,string target)
    {
        if(!pkg.TryGetProperty(kind,out var supported))return true;
        if(supported.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("依赖平台说明不正确。");
        var names=supported.EnumerateArray().Select(n=>n.GetString()??"").ToArray();
        return !names.Contains("!"+target)&&(names.Contains(target)||names.Contains("any")||names.All(n=>n.StartsWith('!')));
    }

    internal async Task Install(string file,StudioRelease release,Func<Task> offlineInstall,CancellationToken stop)
    {
        byte[] bytes=await File.ReadAllBytesAsync(file,stop).ConfigureAwait(false);
        var packages=JsonSerializer.Deserialize<JsonElement>(bytes).GetProperty("packages");
        SimulatorPackages.VerifyLock(packages,release);
        var plan=packages.EnumerateObject().Where(p=>p.Name!=""&&Supports(p.Value,"os","win32")&&Supports(p.Value,"cpu","x64")).ToArray();
        JsonNode local=JsonNode.Parse(bytes)!;
        int index=0;
        foreach(var (name,pkg) in plan.Select(p=>(p.Name,p.Value)))
        {
            string label=$"下载模拟器组件 {index+1}/{plan.Length}";
            var hash=Convert.FromBase64String(pkg.GetProperty("integrity").GetString()![7..]);
            var url=new Uri(pkg.GetProperty("resolved").GetString()!);
            var cached=await Fetch(url,hash,".tgz",96L<<20,label,stop).ConfigureAwait(false);
            local["packages"]![name]!["resolved"]=new Uri(cached).AbsoluteUri;
            progress?.Report(new("核对组件完整性",++index,plan.Length,"个包"));
        }
        // npm still verifies package-lock integrity and extracts the packages.
        // Restore the canonical URLs before calculating the installed fingerprint.
        stop.ThrowIfCancellationRequested();
        progress?.Report(new("正在本地安装已校验的组件"));
        try
        {
            File.WriteAllBytes(file,JsonSerializer.SerializeToUtf8Bytes(local));
            await offlineInstall().ConfigureAwait(false);
        }
        finally {File.WriteAllBytes(file,bytes);}
    }
}
