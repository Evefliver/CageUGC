using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace CageUGC;

internal static class ReleaseUpdate
{
    private const string Repository = "Evefliver/CageUGC";
    private const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private const long MaxArchiveBytes = 1024L * 1024 * 1024;

    internal sealed record Release(Version Version, string Package, Uri Zip, Uri Checksum, bool Modular=false);

    internal static async Task<Release?> Check(CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var raw = await UpdateDownload.Small(Http,new Uri(Latest),2*1024*1024,timeout.Token,missingIsEmpty:true);
        if(raw.Length==0)return null;
        using var release = JsonDocument.Parse(raw);
        return Parse(release.RootElement, Program.Version);
    }

    internal static bool NewerStable(Version available, string installed)
    {
        var parts=installed.Split('+')[0].Split("-beta.",StringSplitOptions.None);
        bool beta=parts.Length==2 && int.TryParse(parts[1],out int n) && n>0 && n.ToString()==parts[1];
        return (parts.Length==1 || beta) && Version.TryParse(parts[0],out var current) &&
            (available>current || beta && available==current);
    }

    internal static Release? Parse(JsonElement json, string installed)
    {
        string? tag = Mcp.Str(json, "tag_name");
        if (Mcp.Flag(json, "draft") != false || Mcp.Flag(json, "prerelease") != false ||
            tag == null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var available) ||
            available.Build < 0 || available.Revision >= 0 || tag != $"v{available}" ||
            !NewerStable(available,installed))
            return null;
        string package = $"CageUGC-{available}-win-x64";
        Uri Asset(string name)
        {
            string url = $"https://github.com/{Repository}/releases/download/{tag}/{name}";
            if (!json.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array ||
                assets.EnumerateArray().Count(a => Mcp.Str(a, "name") == name && Mcp.Str(a, "browser_download_url") == url) != 1)
                throw new CageException("CG850", $"GitHub 发行版缺少可验证的 {name}。");
            return new Uri(url);
        }
        var zip=Asset(package+".zip");
        var sha=Asset(package+".zip.sha256");
        bool modular=true;
        try
        {
            Asset(package+".modules.json");Asset(package+".modules.json.sha256");
            foreach(string id in ModuleUpdate.Ids)Asset(package+"."+id+".zip");
        }
        catch(CageException){modular=false;}
        return new(available, package, zip, sha, modular);
    }

    internal static string ReadChecksum(string value, string file)
    {
        var tokens = value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length != 2 || tokens[0].Length != 64 || tokens[0].Any(c => !Uri.IsHexDigit(c)) ||
            tokens[1].TrimStart('*') != file)
            throw new CageException("CG850", "发布包 SHA-256 清单无效。");
        return tokens[0];
    }

    internal static async Task<string> Stage(Release release, CancellationToken stop, IProgress<UpdateStep>? progress=null, HttpClient? transport=null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var token = timeout.Token;
        string folder = Path.Combine(Store.Root, "Updates", Guid.NewGuid().ToString("N"));
        string archive = Path.Combine(folder, release.Package + ".zip");
        string payload = Path.Combine(folder, "app");
        Directory.CreateDirectory(folder);
        try
        {
            var client=transport??Http;
            progress?.Report(new("读取官方校验清单"));
            byte[] checksum=await UpdateDownload.Small(client,release.Checksum,4096,token);
            string expected = ReadChecksum(System.Text.Encoding.UTF8.GetString(checksum),release.Package+".zip");
            await UpdateDownload.FileTo(client,release.Zip,archive,MaxArchiveBytes,"下载 CageUGC "+release.Version,progress,token);
            progress?.Report(new("核对安装包 SHA-256"));
            await Task.Run(async () =>
            {
                using (var input = File.OpenRead(archive))
                    if (!Convert.ToHexString(await SHA256.HashDataAsync(input,token)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("更新包 SHA-256 与发布清单不匹配。");
                Extract(archive, payload, release.Package, token,progress);
                progress?.Report(new("检查程序版本和必需组件"));
                var executable = FileVersionInfo.GetVersionInfo(Path.Combine(payload, "CageUGC.exe"));
                if (executable.ProductVersion?.Split('+')[0] != release.Version.ToString())
                    throw new IOException("更新包内的程序版本与标签不匹配。");
            }, token);
            token.ThrowIfCancellationRequested();
            progress?.Report(new("校验通过，准备安装",1,1));
            return payload;
        }
        catch
        {
            if(Directory.Exists(payload)&&Guid.TryParseExact(Path.GetFileName(folder),"N",out _))
                try{Directory.Delete(payload,true);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            throw;
        }
        finally
        {
            try { if(File.Exists(archive))File.Delete(archive); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){ }
        }
    }

    internal static void Extract(string archive, string payload, string package, CancellationToken stop, IProgress<UpdateStep>? progress=null, bool part=false)
    {
        using var zip = ZipFile.OpenRead(archive);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        var entries=zip.Entries;
        if(entries.Count>5000)throw new IOException("更新包文件过多。");
        long requiredBytes=entries.Sum(e=>e.Length);
        if(requiredBytes>3*MaxArchiveBytes)throw new IOException("更新包解压大小超限。");
        if(Path.GetPathRoot(Path.GetFullPath(payload)) is string root && root.Length==3 &&
            new DriveInfo(root).AvailableFreeSpace<requiredBytes*2+32L*1024*1024)
            throw new IOException("空间不足，无法安全解压并备份当前版本。");
        int extracted=0;
        progress?.Report(new("解压并检查文件",0,entries.Count,"项"));
        foreach (var entry in entries)
        {
            extracted++;
            stop.ThrowIfCancellationRequested();
            if (!entry.FullName.StartsWith(package + "/", StringComparison.Ordinal) ||
                (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                throw new IOException("更新包内含无效路径。");
            string relative = entry.FullName[(package.Length + 1)..];
            if(relative.Length==0)continue;
            if(relative.EndsWith('/'))
            {
                ValidateRelative(relative[..^1]);
                continue;
            }
            ValidateRelative(relative);
            if (!seen.Add(relative) || seen.Count > 4000 || entry.Length > 3L * MaxArchiveBytes - total)
                throw new IOException("更新包内含重复路径或内容超限。");
            total += entry.Length;
            string target = Path.Combine(payload, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target);
            if(extracted%12==0 || extracted==entries.Count)
                progress?.Report(new("解压并检查文件",extracted,entries.Count,"项"));
        }
        if(entries.Count>0)progress?.Report(new("解压并检查文件",entries.Count,entries.Count,"项"));
        if(part)return;
        foreach (string required in new[] { "CageUGC.exe", "CageUGC.dll", "CageUGC.deps.json", "CageUGC.runtimeconfig.json" })
            if (!seen.Contains(required)) throw new IOException($"更新包缺少 {required}。");
    }

    internal static Task<string> StageModules(Release release,CancellationToken stop,IProgress<UpdateStep>? progress=null)=>
        Task.Run(()=>ModuleUpdate.Stage(Http,release,AppPaths.Root,progress,stop),stop);

    internal static void ValidateRelative(string relative)
    {
        string[] parts = relative.Split('/');
        foreach (string part in parts)
        {
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                System.Text.RegularExpressions.Regex.IsMatch(part,@"^(?i:con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)") ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Equals("Data", StringComparison.OrdinalIgnoreCase) ||
                part.StartsWith("settings.json", StringComparison.OrdinalIgnoreCase) || part.Equals(".git", StringComparison.OrdinalIgnoreCase))
                throw new IOException("更新包试图写入无效路径或本机数据。");
        }
    }

    internal static void LaunchInstaller(string payload,bool restore=false)
    {
        var start = new ProcessStartInfo(Path.Combine(payload, "CageUGC.exe"))
        {
            UseShellExecute = false, WorkingDirectory = payload, CreateNoWindow = true
        };
        start.ArgumentList.Add(restore?"--restore-update":"--install-update");
        start.ArgumentList.Add(Path.TrimEndingDirectorySeparator(AppPaths.Root));
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        using var process = Process.Start(start) ?? throw new IOException("无法启动更新程序。");
    }

    internal static bool OtherProcesses(string root, int ignore)
    {
        foreach (var name in new[] { "CageUGC", "CageUGC.Mcp" })
        foreach (var running in Process.GetProcessesByName(name))
        {
            string executable = Path.Combine(root, name+".exe");
            using (running)
            {
                try
                {
                    if (running.Id != ignore && !running.HasExited &&
                        string.Equals(running.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (System.ComponentModel.Win32Exception) { return true; }
                catch (InvalidOperationException) { }
            }
        }
        return false;
    }

    internal static string Job(string root,string payload)
    {
        string? job=Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(payload));
        if(job==null||!Guid.TryParseExact(Path.GetFileName(job),"N",out _)||
            !string.Equals(Path.GetDirectoryName(job),Path.Combine(root,"Data","Updates"),StringComparison.OrdinalIgnoreCase)||
            Path.GetFileName(Path.TrimEndingDirectorySeparator(payload))!="app")
            throw new IOException("请从「设置 › 关于软件」启动更新。");
        foreach(string p in new[]{root,Path.Combine(root,"Data"),Path.Combine(root,"Data","Updates"),job,payload})
            if(!Directory.Exists(p)||File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("安装位置或更新目录无效。");
        return job;
    }

    internal static void Probe(string root,string build)
    {
        var info=new ProcessStartInfo(Path.Combine(root,"CageUGC.exe"))
            {UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root};
        info.ArgumentList.Add("--update-probe");info.ArgumentList.Add(build);
        using var process=Process.Start(info)??throw new IOException("无法启动新版自检。");
        if(!process.WaitForExit(30000))
        {
            try{process.Kill(true);process.WaitForExit(3000);}catch(InvalidOperationException){}
            throw new IOException("新版自检超时。");
        }
        if(process.ExitCode!=0)throw new IOException("新版程序启动检查未通过。");
    }

    internal static string Install(string root,string payload,int parentId,bool restore,IProgress<UpdateStep> progress)
    {
        string job=Job(root,payload);
        progress.Report(new("等待工作台退出"));
        if(parentId>0)
        {
            Process? parent=null;
            try{parent=Process.GetProcessById(parentId);}catch(ArgumentException){}
            using(parent)
                if(parent!=null&&!parent.WaitForExit(25000))throw new IOException("等待旧版退出超时。");
        }
        using var guard=DesktopProtection.Lock(Path.Combine(root,"Data","Updates","install.lock"),"CG850","已有更新正在安装。");
        if(OtherProcesses(root,0))throw new IOException("仍有查看器、分身或 MCP 进程占用安装目录。");
        string current=UpdateTransaction.Build(root);
        if(restore)
        {
            var record=UpdateTransaction.Read(root,current);
            if(record==null||current!=Program.Version||!string.Equals(record.Payload,payload,StringComparison.OrdinalIgnoreCase))
                throw new IOException("上一版的备份不可用。");
            UpdateTransaction.Restore(record,root,progress);
            return "已恢复至 "+record.Info.From;
        }
        if(!Version.TryParse(Program.Version.Split('+')[0],out var available)||!NewerStable(available,current))
            throw new IOException("无法确认当前版本，或安装目录已经是相同或更高版本。");
        UpdateTransaction.Install(root,job,current,Program.Version,progress,()=>Probe(root,Program.Version));
        return "已安装 "+Program.Version;
    }

    internal static void ReplaceFiles(string payload,string root,string backup)
    {
        var plan=UpdateTransaction.Plan(payload,root);
        UpdateTransaction.Apply(plan,payload,root,backup,false,null);
    }
}
