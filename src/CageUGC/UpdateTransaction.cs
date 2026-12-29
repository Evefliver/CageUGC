using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace CageUGC;

// Only package files and digest-matched files from the published flat layout
// participate. A null After retires the old file into the rollback backup.
internal static class UpdateTransaction
{
    internal sealed record Entry(string Path,string? Before,string? After);
    internal sealed record Receipt(string Job,string From,string To,string Manifest);
    internal sealed record Recovery(Receipt Info,string Payload,Entry[] Entries);
    private static string Index(string root)=>Path.Combine(root,"Data","Updates","rollback.json");
    internal static string Build(string root)=>FileVersionInfo.GetVersionInfo(Path.Combine(root,"CageUGC.exe")).ProductVersion??"";
    private static string Digest(string file)
    {
        using var input=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    private static void Retry(Action operation)
    {
        for(int attempt=0;;attempt++)
        {
            try{operation();return;}
            catch(Exception e) when(attempt<5&&e is IOException or UnauthorizedAccessException&&(e.HResult&0xffff) is 5 or 32 or 33)
            {Thread.Sleep((attempt+1)*110);}
        }
    }
    internal static string Checked(string folder,string name)
    {
        ReleaseUpdate.ValidateRelative(name);
        string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string file=Path.GetFullPath(Path.Combine(root,name));
        if(!file.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException("更新文件位置不正确。");
        for(string? p=file;p!=null;p=Path.GetDirectoryName(p))
        {
            if((File.Exists(p)||Directory.Exists(p))&&File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("更新文件或目录包含链接，无法安全替换。");
            if(string.Equals(p,root,StringComparison.OrdinalIgnoreCase))break;
        }
        return file;
    }
    private static string[] Files(string payload)
    {
        var files=Directory.EnumerateFiles(payload,"*",new EnumerationOptions
        {
            RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false,MaxRecursionDepth=36
        }).Select(f=>Path.GetRelativePath(payload,f).Replace('\\','/')).Take(4001).ToArray();
        if(files.Length is 0 or >4000)throw new IOException("程序文件数量不正确。");
        // Keep the original executable accessible until the other files pass.
        return files.OrderBy(p=>p.Equals("CageUGC.exe",StringComparison.OrdinalIgnoreCase)?1:0)
            .ThenBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static void Report(IProgress<UpdateStep>? p,string phase,int count,int total)
    {
        if(count==0||count%8==0||count==total)p?.Report(new(phase,count,total,"个文件"));
    }
    internal static Entry[] Plan(string payload,string root,IProgress<UpdateStep>? progress=null,CancellationToken stop=default)
    {
        string[] files=Files(payload);
        var entries=new List<Entry>(files.Length);
        Report(progress,"核对现有安装",0,files.Length);
        long need=0;
        foreach(string file in files)
        {
            stop.ThrowIfCancellationRequested();
            string from=Checked(payload,file),to=Checked(root,file);
            if(Directory.Exists(to))throw new IOException("同名目录占用了更新文件位置。");
            string? before=File.Exists(to)?Digest(to):null;
            string after=Digest(from);
            if(before!=after)need+=new FileInfo(from).Length;
            entries.Add(new(file,before,after));
            Report(progress,"核对现有安装",entries.Count,files.Length);
        }
        if(Path.GetPathRoot(root) is {Length:3} drive&&new DriveInfo(drive).AvailableFreeSpace<need+16L*1024*1024)
            throw new IOException("空间不足，不能安全备份并安装。");
        return [..entries];
    }

    internal static void Apply(Entry[] plan,string source,string root,string saveTo,bool restore,
        IProgress<UpdateStep>? progress,Action? verify=null)
    {
        var written=new Stack<(string Target,string? Previous)>();
        var updates=plan.Where(x=>x.Before!=x.After).ToArray();
        if(Directory.Exists(saveTo))throw new IOException("本次备份目录已存在，请重新准备更新。");
        Directory.CreateDirectory(saveTo);
        try
        {
            string label=restore?"恢复上一版本":"备份并安装";
            Report(progress,label,0,updates.Length);
            foreach(var item in updates)
            {
                string target=Checked(root,item.Path);
                string? prior=restore?item.After:item.Before,wanted=restore?item.Before:item.After;
                if((File.Exists(target)?Digest(target):null)!=prior)
                    throw new IOException("本机文件在检查后发生变化，已中止。");
                string previous=Checked(saveTo,item.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if(wanted==null)
                {
                    // Retire a verified legacy file or undo a newly installed file.
                    Retry(()=>File.Move(target,previous));
                    written.Push((target,previous));
                }
                else
                {
                    string from=Checked(source,item.Path);
                    string temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try
                    {
                        File.Copy(from,temp);
                        if(Digest(temp)!=wanted)throw new IOException("安装文件复制校验失败。");
                        if(prior!=null)
                        {
                            Retry(()=>File.Replace(temp,target,previous));
                            written.Push((target,previous));
                        }
                        else
                        {
                            Retry(()=>File.Move(temp,target));
                            written.Push((target,null));
                        }
                    }
                    finally{try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
                }
                Report(progress,label,written.Count,updates.Length);
            }
            int i=0;
            foreach(var item in plan)
            {
                string file=Checked(root,item.Path);
                if((File.Exists(file)?Digest(file):null)!=(restore?item.Before:item.After))
                    throw new IOException("安装后文件校验失败。");
                Report(progress,"回读安装结果",++i,plan.Length);
            }
            verify?.Invoke();
        }
        catch
        {
            var failed=new List<Exception>();
            int restored=0;
            foreach(var item in written)
            {
                try
                {
                    if(item.Previous==null)Retry(()=>File.Delete(item.Target));
                    else Retry(()=>File.Copy(item.Previous,item.Target,true));
                }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){failed.Add(e);}
                Report(progress,"安装中断，正在还原",++restored,written.Count);
            }
            if(failed.Count>0)throw new IOException("未能完全恢复，原文件已保留在更新备份目录。",new AggregateException(failed));
            throw;
        }
    }

    private static readonly Lazy<Dictionary<string,string>> Legacy = new(() =>
    {
        using var stream=typeof(UpdateTransaction).Assembly.GetManifestResourceStream("CageUGC.Legacy.json")!;
        return JsonSerializer.Deserialize<Dictionary<string,string>>(stream,Store.Wire)!;
    });
    private static Entry[] Migrate(string root,string from,Entry[] plan)
    {
        if(!from.StartsWith("1.2.1+",StringComparison.Ordinal) || !plan.Any(x=>x.Path=="Runtime/CageUGC.dll"))return plan;
        var paths=plan.Select(x=>x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retired=new List<Entry>();
        foreach(var (file,hash) in Legacy.Value)
        {
            if(paths.Contains(file))continue;
            var source=Checked(root,file);
            if(File.Exists(source) && Digest(source)==hash)retired.Add(new(file,hash,null));
        }
        return [..retired,..plan];
    }

    internal static void Install(string root,string job,string from,string to,IProgress<UpdateStep>? progress,Action verify)
    {
        string payload=Path.Combine(job,"app");
        var plan=Migrate(root,from,Plan(payload,root,progress));
        var manifest=Path.Combine(job,"files.json");
        using(var stream=File.Open(manifest,FileMode.CreateNew,FileAccess.Write,FileShare.None))JsonSerializer.Serialize(stream,plan,Store.Wire);
        var record=new Receipt(Path.GetFileName(job),from,to,Digest(manifest));
        Apply(plan,payload,root,Path.Combine(job,"backup"),false,progress,()=>
        {
            progress?.Report(new("检查新版能否启动"));
            verify();
            AtomicJson.Write(Index(root),record);
        });
    }
    internal static Recovery? Read(string root,string current)
    {
        try
        {
            string index=Index(root);
            if(!File.Exists(index)||new FileInfo(index).Length>8192)return null;
            var value=JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(index),Store.Wire);
            if(value==null||value.To!=current||value.From==null||value.From.Length>100||
                !Version.TryParse(value.From.Split('+')[0],out var old)||!Version.TryParse(current.Split('+')[0],out var active)||
                old>=active||!Guid.TryParseExact(value.Job,"N",out _))return null;
            string job=Path.Combine(Path.GetDirectoryName(index)!,value.Job);
            string file=Checked(job,"files.json");
            if(!File.Exists(file)||new FileInfo(file).Length>6L*1024*1024||Digest(file)!=value.Manifest)return null;
            var entries=JsonSerializer.Deserialize<Entry[]>(File.ReadAllBytes(file),Store.Wire);
            if(entries is not {Length:>0 and <=4000}||entries.Any(x=>x==null||string.IsNullOrEmpty(x.Path)||x.After is {Length:not 64}||
                (x.After==null && (!Legacy.Value.TryGetValue(x.Path,out var hash)||x.Before!=hash))||
                x.Before is {Length:not 64})||!entries.Any(x=>x.Path=="CageUGC.exe"&&x.Before!=null)||
                entries.Select(x=>x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=entries.Length)return null;
            return new(value,Path.Combine(job,"app"),entries);
        }
        catch(Exception e) when(e is JsonException or IOException or UnauthorizedAccessException or ArgumentException){return null;}
    }
    internal static void CheckRestore(Recovery recovery,string root,IProgress<UpdateStep>? progress,CancellationToken stop)
    {
        string backup=Path.Combine(Path.GetDirectoryName(recovery.Payload)!,"backup");
        var installed=Plan(recovery.Payload,root,progress,stop);
        var remaining=recovery.Entries.Where(x=>x.After!=null).ToArray();
        foreach(var item in recovery.Entries.Where(x=>x.After==null))
        {
            stop.ThrowIfCancellationRequested();
            var path=Checked(root,item.Path);
            if(File.Exists(path)||Directory.Exists(path)||Digest(Checked(backup,item.Path))!=item.Before)
                throw new IOException("旧版文件位置已占用或备份发生变化，无法安全回退。");
        }
        if(installed.Length!=remaining.Length)throw new IOException("更新程序目录已变化，不能直接回退。");
        int n=0;
        foreach(var (old,now) in remaining.Zip(installed))
        {
            stop.ThrowIfCancellationRequested();
            if(old.Path!=now.Path||old.After!=now.After||old.After!=now.Before)
                throw new IOException("已安装文件或更新程序发生变化，回退会覆盖本机修改。");
            if(old.Before!=null&&old.Before!=old.After&&Digest(Checked(backup,old.Path))!=old.Before)
                throw new IOException("旧版备份校验未通过。");
            Report(progress,"核对旧版备份",++n,installed.Length);
        }
    }
    internal static void Restore(Recovery recovery,string root,IProgress<UpdateStep>? progress)
    {
        CheckRestore(recovery,root,progress,default);
        string job=Path.GetDirectoryName(recovery.Payload)!;
        Apply(recovery.Entries,Path.Combine(job,"backup"),root,Path.Combine(job,"undo-"+Guid.NewGuid().ToString("N")),true,progress,()=>
        {
            if(Build(root)!=recovery.Info.From)throw new IOException("回退后的版本号不匹配。");
            File.Move(Index(root),Path.Combine(job,"restored.json"));
        });
    }
}
