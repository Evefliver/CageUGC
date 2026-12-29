using System.IO;
using System.Text.Json;
using System.IO.Compression;
using CageUGC;

internal static class ModernChecks
{
    internal static void Run(Action<bool,string> check)
    {
        check(AdminGame.CanRetry("CG212",false,false) && AdminGame.CanRetry("CG207",false,false)
            && !AdminGame.CanRetry("CG212",true,false) && !AdminGame.CanRetry("CG207",false,true)
            && !AdminGame.CanRetry("CG213",false,false),"only retry failed direct launches");
        var sample=JsonSerializer.Serialize(new{time=DateTimeOffset.Now,session=4,level="error",code="CG111",message="sensitive-value",token="secret"});
        string clean=JsonSerializer.Serialize(ErrorReport.SafeLog(sample));
        check(clean.Contains("CG111") && !clean.Contains("sensitive-value") && !clean.Contains("secret") &&
            ErrorReport.SafeLog(sample.Replace("CG111","private"))==null && ErrorReport.SafeLog("{")==null,
            "error timeline excludes raw messages and invalid input");
        var report=Path.Combine(Path.GetTempPath(),"cage-report-"+Guid.NewGuid().ToString("N")+".zip");
        try
        {
            ErrorReport.Write(report);
            using var zip=ZipFile.OpenRead(report);
            using var input=new StreamReader(zip.GetEntry("Diagnostics.json")!.Open());
            string contents=input.ReadToEnd();
            using var parsed=JsonDocument.Parse(contents);
            check(zip.Entries.Count==2 && !contents.Contains(":\\") && !contents.Contains("message\"") &&
                 parsed.RootElement.GetProperty("version").GetString()==CageUGC.Program.Version,"diagnostic ZIP schema and path privacy");
        }
        finally{if(File.Exists(report))File.Delete(report);}
        string package="CageUGC-1.3.0-win-x64";
        string[] files=[package+".zip",package+".zip.sha256",package+".modules.json",package+".modules.json.sha256",
            ..ModuleUpdate.Ids.Select(x=>package+"."+x+".zip")];
        ReleaseUpdate.Release? Parse(IEnumerable<string> list)=>ReleaseUpdate.Parse(JsonSerializer.SerializeToElement(new{
            tag_name="v1.3.0",draft=false,prerelease=false,assets=list.Select(name=>new{name,browser_download_url=
                "https://github.com/Evefliver/CageUGC/releases/download/v1.3.0/"+name})}),"1.2.1");
        check(Parse(files)?.Modular==true && Parse(files.SkipLast(1))?.Modular==false && Parse(files.Take(2))?.Modular==false,
            "only complete module releases offer a choice");
        var bad=new ModuleUpdate.Manifest(1,package,ModuleUpdate.Ids.Select(id=>new ModuleUpdate.Part(id,new string('0',64),4,
            [new("Data/settings.json",3,new string('0',64))])).ToArray());
        try{ModuleUpdate.Validate(bad,package);throw new Exception("settings accepted");}
        catch(IOException){check(true,"module cannot overwrite user data");}
    }
}
