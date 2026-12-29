using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;

namespace CageUGC;

internal static class ErrorReport
{
    private static int active;
    private const string Issues="https://github.com/Evefliver/CageUGC/issues/new";
    internal static async Task Export(Window window)
    {
        if(Interlocked.Exchange(ref active,1)!=0)return;
        try
        {
            var save=new SaveFileDialog{FileName=$"CageUGC-Report-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                Filter="诊断压缩包|*.zip",Title="导出脱敏诊断包 · 仅保存在本机",DefaultExt=".zip"};
            if(save.ShowDialog(window)!=true)return;
            await Task.Run(()=>Write(save.FileName));
            if(Ui.Confirm(window,"诊断包已保存",$"{save.FileName}\n\n包含系统和硬件概况、组件及权限状态、游戏故障码和近期错误时间线。未包含截图、原始日志、设置内容或完整路径。\n\nGitHub 问题公开可见。请先检查压缩包，再按需手动附上。","打开上报页","完成"))
                Process.Start(new ProcessStartInfo(Issues){UseShellExecute=true})?.Dispose();
        }
        catch(Exception e){Ui.Alert(window,"错误上报",e.Message,AlertKind.Warning);}
        finally{Volatile.Write(ref active,0);}
    }
    private static object? Try(Func<object?> get)
    {
        try{return get();}
        catch(Exception e){return new{unavailable=true,hresult=e.HResult};}
    }
    private static string? Model(string key,string field)
    {
        if(Registry.GetValue(@"HKEY_LOCAL_MACHINE\"+key,field,null) is not string text)return null;
        text=text.Trim();
        return text.Length<=100 && !text.Contains(Environment.UserName,StringComparison.OrdinalIgnoreCase)
            && Regex.IsMatch(text,@"^[\p{L}\d\s@().+_\-®™]+$") ? text : null;
    }
    [DllImport("kernel32.dll")]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong kb);

    internal static object? SafeLog(string raw)
    {
        try
        {
            using var doc=JsonDocument.Parse(raw);
            var item=doc.RootElement;
            if(item.ValueKind!=JsonValueKind.Object || Mcp.Str(item,"code") is not string code ||
                !Regex.IsMatch(code,@"\ACG\d{3,4}\z") || Mcp.Str(item,"level") is not ("error" or "warning" or "info")
                || !DateTimeOffset.TryParse(Mcp.Str(item,"time"),out var time))return null;
            var level=Mcp.Str(item,"level");
            if(level=="info" && code is not ("CG001" or "CG200" or "CG211" or "CG216"))return null;
            return new{time,level,code,session=Mcp.Num(item,"session")};
        }
        catch(JsonException){return null;}
    }
    private static object[] Crashes()
    {
        var items=new List<object>();
        var query=new EventLogQuery("Application",PathType.LogName,
            "*[System[EventID=1000 and TimeCreated[timediff(@SystemTime) <= 604800000]]]")
            {ReverseDirection=true};
        using var reader=new EventLogReader(query);
        for(int i=0;i<128 && items.Count<12;i++)
        {
            using var entry=reader.ReadEvent(TimeSpan.FromMilliseconds(200));
            if(entry==null)break;
            var values=entry.Properties;
            if(values.Count<7 || values[0].Value is not string app ||
               app is not ("YuanShen.exe" or "GenshinImpact.exe" or "CageUGC.exe" or "CageUGC.Mcp.exe"))continue;
            var module=values[3].Value as string;
            var code=values[6].Value as string;
            items.Add(new{time=entry.TimeCreated,app,module=module is "ntdll.dll" or "KERNELBASE.dll" or "UnityPlayer.dll" or "MHYPBase.dll"?module:"other",
                code=code!=null && Regex.IsMatch(code,@"\A[0-9a-fA-F]{8}\z")?code:null});
        }
        return items.ToArray();
    }

    private static object Game()
    {
        var location=GameLocation.Resolve(Store.Load().Settings.Game);
        var file=location.Game;
        object? driver=null;
        if(file!=null)
        {
            var log=new FileInfo(Path.Combine(Path.GetDirectoryName(file)!,"driverError.log"));
            if(log.Exists && log.Length<=65536 && !log.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                var match=Regex.Match(File.ReadAllText(log.FullName),@"initDriver Failed:\s*Error\s*\[(\d{1,8},\d{1,8},\d{1,8})\]");
                if(match.Success)driver=new{time=log.LastWriteTimeUtc,code=match.Groups[1].Value};
            }
        }
        return new{gameFound=file!=null,launcherFound=location.Launcher!=null,warning=location.Warning!=null,driver};
    }

    private static object[] Processes()
    {
        var items=new List<object>();
        foreach(var name in new[]{"CageUGC","CageUGC.Mcp","YuanShen","GenshinImpact"})
        foreach(var process in Process.GetProcessesByName(name))
        using(process)items.Add(new{name,session=Try(()=>process.SessionId),elevated=Try(()=>Privileges.IsElevated(process))});
        return items.ToArray();
    }

    internal static void Write(string target)
    {
        object system=new{
            time=DateTimeOffset.Now,version=Program.Version,os=Environment.OSVersion.Version.ToString(),
            architecture=RuntimeInformation.OSArchitecture.ToString(),cores=Environment.ProcessorCount,
            cpu=Try(()=>Model(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString")),
            gpu=Try(()=>Model(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000","DriverDesc")),
            memoryMiB=Try(()=>GetPhysicallyInstalledSystemMemory(out ulong kb)?kb/1024:null),
            freeMiB=Try(()=>new DriveInfo(Path.GetPathRoot(AppPaths.Root)!).AvailableFreeSpace/1048576),
            session=Sessions.Current,console=Sessions.Console,child=Try(()=>Sessions.Child()),childEnabled=Try(()=>Sessions.Enabled()),
            elevated=Privileges.Elevated,processes=Try(Processes),settingsReadable=Try(()=>Store.Load().Problem==null),
            components=new{ocr=File.Exists(AppPaths.Ocr),speech=File.Exists(AppPaths.Voice),capture=File.Exists(AppPaths.Capture),
                compute=File.Exists(AppPaths.Compute),mcp=File.Exists(AppPaths.Mcp)},
            game=Try(Game),crashes=Try(Crashes),
            logs=Try(()=>Store.RecentLogs().Select(SafeLog).OfType<object>().Take(120).ToArray())
        };
        var pending=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var zip=ZipFile.Open(pending,ZipArchiveMode.Create))
            {
                using(var output=zip.CreateEntry("Diagnostics.json").Open())JsonSerializer.Serialize(output,system,Store.Json);
                using var note=new StreamWriter(zip.CreateEntry("README.txt").Open());
                note.WriteLine("请补充故障时间、操作步骤和预期结果。null 或 unavailable 表示未得到信息。历史故障码不能单独确定本次故障原因。请在分享前核对内容。");
            }
            File.Move(pending,target,true);
        }
        finally{if(File.Exists(pending))File.Delete(pending);}
    }
}
