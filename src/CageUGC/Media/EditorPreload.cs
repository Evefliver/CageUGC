using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace CageUGC;

// The beta ships only the public index. No entry point, decryption, extraction or activation.
internal static class EditorPreload
{
    internal sealed record Part(string Name,long Bytes,string Sha256);
    internal sealed record Catalog(string Revision,long Bytes,Part[] Parts);
    static readonly HttpClient Client=new(){Timeout=Timeout.InfiniteTimeSpan};
    const string Origin="https://github.com/Evefliver/CageUGC/releases/download/v1.5.0-beta.1/";
    const long Reserve=1_000_000_000;
    internal static Catalog Load()
    {
        using var stream=typeof(EditorPreload).Assembly.GetManifestResourceStream("CageUGC.EditorPreload.json")!;
        return JsonSerializer.Deserialize<Catalog>(stream,Store.Wire)??throw new InvalidDataException("缺少分卷清单。");
    }
    internal static void Validate(Catalog index)
    {
        if(index.Revision!="47.1.20261231.639" || index.Parts.Length is <1 or >999 ||
            index.Parts.Where((p,i)=>p.Name!=$"BetterUGC-639.age.{i+1:000}" || p.Bytes is <=0 or >104857600 ||
                p.Sha256.Length!=64 || !p.Sha256.All(Uri.IsHexDigit)).Any() || index.Parts.Sum(p=>p.Bytes)!=index.Bytes)
            throw new InvalidDataException("离线编辑器分卷清单不完整。");
    }
    static bool Valid(string path,Part p)
    {
        if(!File.Exists(path))return false;
        var info=new FileInfo(path);
        if(info.Length!=p.Bytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
        using var file=info.OpenRead();
        return Convert.ToHexString(SHA256.HashData(file)).Equals(p.Sha256,StringComparison.OrdinalIgnoreCase);
    }
    internal static Task Fetch(string root,IProgress<UpdateStep> progress,CancellationToken stop)=>
        Download(Load(),root,Client,MediaCenter.Free,progress,stop);

    internal static async Task Download(Catalog index,string root,HttpClient http,Func<string,long> free,
        IProgress<UpdateStep>? progress,CancellationToken stop)
    {
        Validate(index);
        string dir=Directory.CreateDirectory(Path.Combine(root,"BetterUGC-639")).FullName;
        using var gate=DesktopProtection.Lock(Path.Combine(dir,"download.lock"),"CG855","已有下载任务。");
        List<Part> missing=[];
        long done=0;
        foreach(var part in index.Parts)
        {
            stop.ThrowIfCancellationRequested();
            var path=Path.Combine(dir,part.Name);
            if(Valid(path,part))done+=part.Bytes;
            else if(File.Exists(path))throw new InvalidDataException($"现有分卷 {part.Name} 校验失败。请移走损坏分卷再继续。");
            else missing.Add(part);
            progress?.Report(new("正在校验 "+part.Name,done,index.Bytes,Bytes:true));
        }
        foreach(var part in missing)
        {
            stop.ThrowIfCancellationRequested();
            if(free(dir)<index.Bytes-done+Reserve)throw new IOException($"磁盘空间不足，需保留至少 {(index.Bytes-done+Reserve)/1e9:F2} GB 可用空间。");
            var path=Path.Combine(dir,part.Name);
            var temp=path+"."+Guid.NewGuid().ToString("N")+".partial";
            try
            {
                var meter=new Meter(progress,done,index.Bytes);
                await UpdateDownload.FileTo(http,new Uri(Origin+part.Name),temp,part.Bytes,
                    "正在下载 "+part.Name,meter,stop).ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                if(!Valid(temp,part))throw new InvalidDataException($"分卷 {part.Name} 校验失败，请重试。");
                File.Move(temp,path);
                done+=part.Bytes;
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
        progress?.Report(new("校验完成",done,index.Bytes,Bytes:true));
    }
    sealed class Meter(IProgress<UpdateStep>? target,long prefix,long size):IProgress<UpdateStep>
    {
        public void Report(UpdateStep step)=>target?.Report(new(step.Stage,step.Done+prefix,size,Bytes:true));
    }
}
