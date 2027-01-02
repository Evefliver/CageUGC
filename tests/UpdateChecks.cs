using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using CageUGC;

internal static class UpdateChecks
{
    private sealed class Meter(Action<UpdateStep> on):IProgress<UpdateStep>
    {
        public void Report(UpdateStep value)=>on(value);
    }
    private sealed class Net(Func<HttpRequestMessage,HttpResponseMessage> response):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>Task.FromResult(response(request));
    }
    private static readonly List<string> checks=[];
    internal static async Task EditorPreloadChecks(Action<bool,string> check)
    {
        var real=EditorPreload.Load();
        EditorPreload.Validate(real);
        check(real.Parts.Length==56 && real.Bytes==5541348394,"preload embedded parts and total");
        bool blocked=false;
        try{EditorPreload.Validate(real with{Parts=[real.Parts[0] with{Name="../outside"}]});}
        catch(InvalidDataException){blocked=true;}
        check(blocked,"preload refuses unexpected paths");
        string root=Path.Combine(Store.Root,"preload-test",Guid.NewGuid().ToString("N"));
        byte[] data=[3,5,8,13];
        var part=new EditorPreload.Part("BetterUGC-639.age.001",data.Length,Convert.ToHexString(SHA256.HashData(data)));
        var index=new EditorPreload.Catalog(real.Revision,8,[part,part with{Name="BetterUGC-639.age.002"}]);
        int hits=0;
        using var http=new HttpClient(new Net(request=>{
            hits++;
            return new(HttpStatusCode.OK){Content=new ByteArrayContent(hits==2?[3,5,8,14]:data)};
        }));
        Task Run(long free=long.MaxValue,CancellationToken token=default)=>
            EditorPreload.Download(index,root,http,_=>free,null,token);
        try{await Run(1_000_000_007);throw new Exception("insufficient reserve");}
        catch(IOException){check(hits==0,"preload budget before transfer");}
        try{await Run();throw new Exception("accepted corrupt data");}
        catch(InvalidDataException){check(hits==2,"preload digest rejects corrupt part");}
        try{await Run(token:new CancellationToken(true));throw new Exception("ignored cancel");}
        catch(OperationCanceledException){check(hits==2,"preload respects cancellation");}
        await Run(1_000_000_004);
        check(hits==3,"preload retains completed parts");
        await Run(0);
        var all=Directory.GetFiles(Path.Combine(root,"BetterUGC-639"));
        check(hits==3 && all.Length==3 && all.Count(f=>f.Contains(".age."))==2,"preload cache hit, no unpacking");
    }
    private static void Check(bool ok,string title)
    {
        if(!ok)throw new Exception(title);
        checks.Add(title);
    }
    private static string Hash(string file)
    {
        using var input=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    private static void Verify(string root)
    {
        if(!root.Contains("qa-120-studio")||Directory.Exists(root))throw new Exception("use new isolated test directory");
        Directory.CreateDirectory(root);
    }
    internal static async Task Faults(string root)
    {
        Verify(root);
        var url=new Uri("https://example.invalid/sample");
        var list=new List<UpdateStep>();
        var meter=new Meter(list.Add);
        string file=Path.Combine(root,"sample");
        int attempt=0;
        using var client=new HttpClient(new Net(q=>{
            if(attempt++==0)
            {
                var shortRead=new ByteArrayContent([1,2,3]);
                shortRead.Headers.ContentLength=6;
                return new(HttpStatusCode.OK){Content=shortRead};
            }
            Check(q.Headers.Range?.Ranges.Single().From==3,"resume at exact offset");
            var bytes=new ByteArrayContent([4,5,6]);
            bytes.Headers.ContentRange=new ContentRangeHeaderValue(3,5,6);
            return new(HttpStatusCode.PartialContent){Content=bytes};
        }));
        await UpdateDownload.FileTo(client,url,file,10,"bytes",meter,default);
        Check(File.ReadAllBytes(file).SequenceEqual(new byte[]{1,2,3,4,5,6})&&list.Last().Ratio==1,"truncated download recovered");
        Check(list.Any(v=>v.Stage.Contains("重试"))&&list.All(v=>v.Ratio is >=0 and <=1),"phase progress and retry");
        attempt=0;
        using var transient=new HttpClient(new Net(_=>attempt++==0?new(HttpStatusCode.ServiceUnavailable):
            new(HttpStatusCode.OK){Content=new ByteArrayContent([9])}));
        Check((await UpdateDownload.Small(transient,url,16,default)).Single()==9&&attempt==2,"temporary server failure retry");
        attempt=0;
        using var missing=new HttpClient(new Net(_=>{attempt++;return new(HttpStatusCode.NotFound);}));
        Check((await UpdateDownload.Small(missing,url,16,default,true)).Length==0&&attempt==1,"missing release is not retried");
        using var cancel=new CancellationTokenSource();
        using var body=new HttpClient(new Net(_=>new(HttpStatusCode.OK){Content=new ByteArrayContent([1,2,3,4])}));
        try{await UpdateDownload.FileTo(body,url,file+"2",100,"cancel",new Meter(_=>cancel.Cancel()),cancel.Token);throw new Exception();}
        catch(OperationCanceledException){checks.Add("cancelled download");}
        try{await UpdateDownload.FileTo(body,url,file+"3",2,"cap",null,default);throw new Exception();}
        catch(InvalidDataException){checks.Add("size cap");}
        Check(new UpdateStep("x",250,null,Bytes:true).Ratio==null,"unknown length indeterminate");
        string src=Path.Combine(root,"payload"),target=Path.Combine(root,"installed");
        Directory.CreateDirectory(src);Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(src,"a.dll"),"new");
        File.WriteAllText(Path.Combine(src,"added.dll"),"new");
        File.WriteAllText(Path.Combine(src,"CageUGC.exe"),"new");
        File.WriteAllText(Path.Combine(target,"CageUGC.exe"),"prior");
        File.WriteAllText(Path.Combine(target,"a.dll"),"prior");
        string main=Path.Combine(target,"CageUGC.exe");
        bool Original()=>File.ReadAllText(main)=="prior"&&File.ReadAllText(Path.Combine(target,"a.dll"))=="prior"&&!File.Exists(Path.Combine(target,"added.dll"));
        var plan=UpdateTransaction.Plan(src,target);
        using(var held=File.Open(main,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            try{UpdateTransaction.Apply(plan,src,target,Path.Combine(root,"locked"),false,meter);throw new Exception("lock ignored");}
            catch(IOException){Check(Original(),"locked last file restores partial writes");}
        }
        try{UpdateTransaction.Apply(plan,src,target,Path.Combine(root,"bad-probe"),false,meter,()=>throw new IOException("test"));}
        catch(IOException){Check(Original(),"failed startup probe restores previous app");}
        Check(list.Any(x=>x.Stage.Contains("还原")),"rollback progress");
        var state=new StudioInstall(new("123","1.0.0","1.0.0",false),Automatic:true,Checked:DateTimeOffset.UtcNow.AddMinutes(-35));
        Check(!SimulatorPackages.Due(state)&&SimulatorPackages.Due(state with{Failed=true})&&!SimulatorPackages.Due(state with{Automatic=false,Failed=true}),"separate retry interval for failed checks");
        var release=new ReleaseUpdate.Release(new Version(1,4,0),"CageUGC-1.4.0-win-x64",url,new Uri("https://example.invalid/hash"));
        using var mismatch=new HttpClient(new Net(req=>new(HttpStatusCode.OK){Content=req.RequestUri==url?new ByteArrayContent([0,1,2]):
            new StringContent(new string('0',64)+"  "+release.Package+".zip")}));
        try{await ReleaseUpdate.Stage(release,default,meter,mismatch);throw new Exception("hash not checked");}
        catch(IOException e){Check(e.Message.Contains("SHA-256"),"bad checksum rejected before unpack");}
        foreach(var bad in new[]{"../x","Data/abc","tools/settings.json",Path.GetPathRoot(root)!.Replace((char)92,'/')+"tmp","aux.txt"})
        {
            try{ReleaseUpdate.ValidateRelative(bad);throw new Exception("accepted "+bad);}
            catch(IOException){checks.Add("refuse "+bad);}
        }
        Output(root,list);
    }

    internal static async Task Modules(string root,string folder)
    {
        Verify(root);
        var list=new List<UpdateStep>();
        var meter=new Meter(list.Add);
        string package="CageUGC-1.4.0-win-x64";
        var release=new ReleaseUpdate.Release(new Version(1,4,0),package,new Uri("https://example.invalid/"+package+".zip"),
            new Uri("https://example.invalid/hash"),true);
        var requested=new List<string>();
        bool bad=false;
        using var http=new HttpClient(new Net(req=>{
            string file=Path.GetFileName(req.RequestUri!.AbsolutePath);
            requested.Add(file);
            return new(HttpStatusCode.OK){Content=bad&&file.EndsWith(".zip")?new ByteArrayContent([0,1,2]):
                new StreamContent(File.OpenRead(Path.Combine(folder,file)))};
        }));
        var dir=Path.Combine(root,package);
        Directory.CreateDirectory(Path.Combine(dir,"Data"));
        string settings=Path.Combine(dir,"Data","settings.json");
        File.WriteAllText(settings,"unchanged");
        var first=await ModuleUpdate.Stage(http,release,dir,meter,default);
        Check(requested.Count(s=>s.EndsWith(".zip"))==5,"all five modules assemble from scratch");
        ReleaseUpdate.Probe(first,CageUGC.Program.Version);
        Check(true,"module payload starts");
        foreach(var item in Directory.EnumerateFiles(first,"*",SearchOption.AllDirectories))
        {
            string dest=Path.Combine(dir,Path.GetRelativePath(first,item));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(item,dest);
        }
        var changed=Path.Combine(dir,"Modules","Compute","CageUGC.Compute.dll");
        var expected=Hash(changed);
        File.WriteAllText(changed,"old");
        bad=true;
        try{await ModuleUpdate.Stage(http,release,dir,meter,default);throw new Exception("bad archive accepted");}
        catch(IOException){Check(File.ReadAllText(changed)=="old","corrupt module rejected before live changes");}
        bad=false;requested.Clear();
        var payload=await ModuleUpdate.Stage(http,release,dir,meter,default);
        Check(requested.Where(f=>f.EndsWith(".zip")).SequenceEqual(new[]{package+".Core.zip"}),"reuse four, fetch only Core");
        var job=Path.GetDirectoryName(payload)!;
        var plan=UpdateTransaction.Plan(payload,dir);
        Check(plan.Count(x=>x.Before!=x.After)==1,"replace only one changed file");
        UpdateTransaction.Apply(plan,payload,dir,Path.Combine(job,"backup"),false,meter,()=>ReleaseUpdate.Probe(dir,CageUGC.Program.Version));
        Check(Hash(changed)==expected && File.ReadAllText(settings)=="unchanged","verified result and preserved Data");
        UpdateTransaction.Apply(plan,Path.Combine(job,"backup"),dir,Path.Combine(job,"undo"),true,meter);
        Check(File.ReadAllText(changed)=="old","module rollback");
        Output(root,list);
    }

    internal static async Task Package(string root,string old,string archive)
    {
        Verify(root);
        var list=new List<UpdateStep>();
        var meter=new Meter(list.Add);
        var priorPackage=Path.GetFileNameWithoutExtension(old);
        if(priorPackage is not ("CageUGC-1.1.0-win-x64" or "CageUGC-1.2.0-win-x64" or "CageUGC-1.2.1-win-x64" or "CageUGC-1.3.0-win-x64"))
            throw new ArgumentException("Expected a supported prior official package.");
        string app=Path.Combine(root,priorPackage);
        Check(Hash(old)==File.ReadAllText(old+".sha256").Split(' ')[0].Trim(),"original checksum");
        Check(Hash(archive)==File.ReadAllText(archive+".sha256").Split(' ')[0].Trim(),"new checksum");
        ZipFile.ExtractToDirectory(old,root);
        var original=Directory.EnumerateFiles(app,"*",SearchOption.AllDirectories).ToDictionary(f=>Path.GetRelativePath(app,f),Hash);
        string from=UpdateTransaction.Build(app);
        Check(priorPackage=="CageUGC-"+from.Split('+')[0]+"-win-x64","actual prior install "+from);
        var release=new ReleaseUpdate.Release(new Version(1,4,0),"CageUGC-1.4.0-win-x64",new Uri("https://example.invalid/package"),new Uri("https://example.invalid/hash"));
        using var transport=new HttpClient(new Net(req=>new(HttpStatusCode.OK){Content=new StreamContent(File.OpenRead(
            req.RequestUri==release.Zip?archive:archive+".sha256"))}));
        var payload=await ReleaseUpdate.Stage(release,default,meter,transport);
        string expected=CageUGC.Program.Version;
        Check(UpdateTransaction.Build(payload)==expected,"version paired with package");
        var job=Path.Combine(app,"Data","Updates",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(job);
        string staging=Path.Combine(job,"app");
        Directory.Move(payload,staging);
        string settings=Path.Combine(app,"Data","settings.json");
        string project=Path.Combine(app,"Data","Simulator","Projects","QA.save.json");
        Directory.CreateDirectory(Path.GetDirectoryName(project)!);
        var library=Path.Combine(app,"Data","sample");
        var player=Path.Combine(library,"games","Genshin Impact Game");
        Directory.CreateDirectory(Path.Combine(player,"YuanShen_Data"));
        string launcher=Path.Combine(library,"launcher.exe");
        File.WriteAllText(launcher,"fixture");
        File.WriteAllText(Path.Combine(player,"YuanShen.exe"),"fixture");
        File.WriteAllText(Path.Combine(player,"YuanShen_Data","globalgamemanagers"),"fixture");
        File.WriteAllText(settings,JsonSerializer.Serialize(new{appearance="dark",displayWidth=1920,game=launcher}));
        File.WriteAllText(project,"{\"test\":true}");
        string settingsHash=Hash(settings),projectHash=Hash(project);
        string info=ReleaseUpdate.Install(app,staging,0,false,meter);
        Check(UpdateTransaction.Build(app)==expected&&info.Contains(expected),"real self-contained install and startup probe");
        Check(Hash(settings)==settingsHash&&Hash(project)==projectHash,"settings and project unchanged on install");
        var upgraded=JsonSerializer.Deserialize<Settings>(File.ReadAllText(settings),Store.Json)!;
        var suggestion=GameLocation.Resolve(upgraded.Game);
        Check(suggestion.Warning!=null&&suggestion.Game==Path.Combine(player,"YuanShen.exe"),"inherited launcher prompts before game start");
        var backup=UpdateTransaction.Read(app,expected)??throw new Exception("no recovery");
        if(from.StartsWith("1.2.1+"))
        {
            Check(!File.Exists(Path.Combine(app,"hostfxr.dll")) && File.Exists(Path.Combine(app,"Runtime","hostfxr.dll")),
                "old runtime retired");
            string restoredPath=Path.Combine(app,"hostfxr.dll");
            File.WriteAllText(restoredPath,"local");
            try{UpdateTransaction.CheckRestore(backup,app,meter,default);throw new Exception("occupied target ignored");}
            catch(IOException){checks.Add("protect files created after migration");}
            File.Delete(restoredPath);
        }
        string readme=Path.Combine(app,"README.md");
        byte[] prior=File.ReadAllBytes(readme);
        File.AppendAllText(readme,"local edit");
        try{UpdateTransaction.CheckRestore(backup,app,meter,default);throw new Exception("local change ignored");}
        catch(IOException){checks.Add("protect modified local files");}
        File.WriteAllBytes(readme,prior);
        string restored=ReleaseUpdate.Install(app,staging,0,true,meter);
        Check(UpdateTransaction.Build(app)==from&&restored.Contains(from),"previous program version restored");
        Check(Hash(settings)==settingsHash&&Hash(project)==projectHash,"settings and project unchanged on restore");
        Check(original.All(p=>Hash(Path.Combine(app,p.Key))==p.Value),"all "+original.Count+" original files match");
        Check(Directory.EnumerateFiles(app,"*",SearchOption.AllDirectories).Select(f=>Path.GetRelativePath(app,f))
            .Where(f=>!f.StartsWith("Data"+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)).All(original.ContainsKey)
            && UpdateTransaction.Read(app,expected)==null,"new-only files retired");
        Check(list.Any(p=>p.Bytes&&p.Ratio==1)&&list.Any(p=>p.Stage.Contains("解压")&&p.Ratio==1)&&list.Any(p=>p.Stage.Contains("安装")&&p.Ratio==1),"real package progress");
        Output(root,list);
    }
    private static void Output(string root,List<UpdateStep> list)
    {
        string summary=JsonSerializer.Serialize(new{version=CageUGC.Program.Version,count=checks.Count,checks,
            phases=list.GroupBy(t=>t.Stage).Select(x=>new{x.Key,events=x.Count(),last=x.Last().Label})},Store.Json);
        File.WriteAllText(Path.Combine(root,"verified.json"),summary);
        Console.WriteLine(summary);
    }
}
