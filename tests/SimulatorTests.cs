using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CageUGC;

internal static class SimulatorTests
{
    internal static void Run(Action<bool,string> check,Action<Action,string,string> reject)
    {
        check(SimulatorPackages.ValidVersion("1.1.1")&&!SimulatorPackages.ValidVersion("v1.1.1;test")&&
              !SimulatorPackages.ValidVersion("1.1.1-beta"),"simulator accepts only compatible release identifiers");
        reject(()=>SimulatorPackages.VersionPath("../demo"),"CG582","simulator prevents component traversal");
        string hash="sha512-"+Convert.ToBase64String(new byte[64]);
        check(SimulatorPackages.ValidHash(hash)&&!SimulatorPackages.ValidHash("sha512-DEMO"),"simulator requires full sha512");
        StudioRelease release=new(new("beyond-simulator-web","1.1.1",hash),new("beyond-simulator-mcp","1.1.1",hash));
        var locks=new Dictionary<string,object>();
        foreach(var item in new[]{release.Web,release.Mcp})
            locks["node_modules/"+item.Name]=new {version=item.Version,integrity=hash,
                resolved=$"https://registry.npmjs.org/{item.Name}/-/{item.Name}-1.1.1.tgz"};
        SimulatorPackages.VerifyLock(JsonSerializer.SerializeToElement(locks),release);
        reject(()=>SimulatorPackages.VerifyLock(JsonSerializer.SerializeToElement(locks),release with {
            Web=release.Web with {Integrity="bad"}}),"CG582","simulator rejects altered npm package");
        locks["node_modules/other"]=new{version="1.1.1",integrity=hash,resolved="https://outside.invalid/a.tgz"};
        reject(()=>SimulatorPackages.VerifyLock(JsonSerializer.SerializeToElement(locks),release),
            "CG582","simulator rejects third party registries");
        SplatUnit item1=new([.75,.25],[.5,.25],Math.PI/2,[.1,.2,.3,.5],[.5,2]);
        SplatPicture picture=new(16d/9,[0,0,0,1],[item1,item1]);
        string lua=picture.Lua(1073742107,new(Batch:1,Bleed:0));
        check(lua.Contains("{400,-225,800,225,90,51,102,153,127,0.5,2}"),"splat UV y-up, radians and premultiplied alpha");
        check(lua.Contains("nextIndex = last + 1")&&lua.Contains("nextIndex + 0")&&
            lua.Contains("InstantiateClientUIControl(1073742107, root)"),"splat batches advance with no duplicate boundary");
        check(SplatPicture.Color([.2,.3,.4,0]).SequenceEqual(new[]{0,0,0,0}),"splat zero alpha");
        check((picture with {Aspect=4}).Lua(17,new()).Contains("draw({0,0,1600,400"),"wide composition fits PC canvas");
        check((picture with {Splats=Enumerable.Repeat(item1,4096).ToArray()}).Lua(14,new()).Contains("rows[4096]"),
            "large composition splits constant tables");
        check((picture with {Splats=[item1 with {Size=[.3270609,138.88885],Scale=[.20676214,.00095067034]}]}).Lua(14,new()).Contains("0.0009506703"),
            "thin shape with large unscaled extent survives conversion");
        reject(()=>(picture with {Splats=[item1 with {Size=[1,138.88]}]}).Validate(),"CG584","extreme effective extent rejected");
        reject(()=>picture.Lua(0,new()),"CG584","splat requires a valid image template");
        reject(()=>(picture with {Splats=[item1 with {Rot=double.NaN}]}).Validate(),"CG584","splat rejects invalid rotation");
        reject(()=>(picture with {Splats=[item1 with {Color=null!}]}).Validate(),"CG584","splat rejects missing color");
        reject(()=>new SplatOptions(Batch:0).Validate(),"CG584","splat rejects non-advancing frame");
    }

    internal static async Task Fit(string source,int batch,double bleed,bool capture=true,bool text=false)
    {
        source=Path.GetFullPath(source);
        byte[] before=SHA256.HashData(File.ReadAllBytes(source));
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var report=await SplatJob.Run(source,new(96,300,170,batch,73,900,bleed,Capture:capture,KeepText:text),true,
            new Progress<string>(s=>Console.Error.WriteLine(s)),limit.Token);
        Console.WriteLine(JsonSerializer.Serialize(report,Store.Json));
        if(text&&report.TextLayers<1)throw new Exception("No labels extracted");
        if(report.Warning!=null||report.Project==null||report.VerifiedCount!=report.Count||capture&&!File.Exists(Path.Combine(report.Folder(),"simulator.png"))||
            !before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))))
            throw new Exception(report.Warning??"source changed or picture missing");
        var save=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(SimulatorPackages.Projects,report.Project)));
        var assets=save.GetProperty("assets");
        if(assets.GetProperty("client").GetProperty("root").GetProperty("children")[0].GetProperty("guid").GetInt64()!=report.Template||
            assets.GetProperty("scripts")[0].GetProperty("source").GetString()!=File.ReadAllText(Path.Combine(report.Folder(),"Splat.lua")))
            throw new Exception("archive template or script mismatch");
    }
}
