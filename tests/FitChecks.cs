using System.IO;
using System.Text.Json;
using CageUGC;

internal static class FitChecks
{
    internal static void Run(Action<bool,string> check,Action<Action,string,string> reject)
    {
        var combo=new VersionCombo();
        check(new[]{0,500,1000,1500,2000,2001,2002,2003,2004,2005}
            .Select(combo.Click).SequenceEqual(new[]{false,false,false,false,true,false,false,false,false,true}),
            "five clicks inclusive at each 500ms gap, then reset");
        var gap=new VersionCombo();
        check(new[]{0,200,300,400,901,902,903,904,905}.Select(gap.Click).SequenceEqual(
            new[]{false,false,false,false,false,false,false,false,true}),"501ms starts a fresh combo on that click");
        var wrap=new VersionCombo();
        check(new[]{int.MaxValue-1,int.MaxValue,int.MinValue,int.MinValue+1,int.MinValue+2}.Select(wrap.Click)
            .SequenceEqual(new[]{false,false,false,false,true}),"timestamp wrap during 5 clicks");
        SplatOptions Fit(object json)=>SimulatorTool.FitOptions(JsonSerializer.SerializeToElement(json));
        var first=Fit(new{action="fit",count=10000,refine=6000});
        check(first.Engine=="opt1-flash"&&first.OriginalSize&&first.Count==10000&&first.Redistribute==50&&first.Lr==1,
            "opt1-flash default and 10k full-resolution fit");
        check(Fit(new{engine="opt1-plus"}).Engine=="opt1-plus","upstream opt1-flash stays selectable");
        reject(()=>Fit(new{engine="opt1-plus",focus="auto"}),"CG584","no mode mixing");
        var second=Fit(new{engine="opt1-pro",focus="auto",count=5000,redistribute=33,lr=0.75,lrRefineTo=0.2});
        var args=SplatJob.Arguments("file","work",second);
        check(args.Contains("auto")&&args.Contains("33")&&args.Contains("0.75")&&args.Contains("0.2"),"opt1-pro focus and invariant arguments");
        reject(()=>Fit(new{engine="unknown"}),"CG584","reject unknown fitters");
        reject(()=>Fit(new{engine="opt1-flash",focus="auto"}),"CG584","no silent focus downgrade");
        reject(()=>Fit(new{engine="opt1-pro",focus="../evil.json"}),"CG586","scope profiles to Projects");
        reject(()=>Fit(new{count=10001}),"CG584","splat count guard");
        reject(()=>Fit(new{engine="opt1-pro",originalSize=false,focusMap=new{mode="manual"}}),"CG584","manual ROI preserves pixel space");
        var unit=new SplatUnit([0.2,0.3],[0.1,0.1],0,[0,0,0,1],[1,1]);
        var pic=new SplatPicture(1,[0,0,0,1],Enumerable.Repeat(unit,10000).ToArray());
        check(pic.Lua(1,first).Contains("rows[10000]"),"10000th item exported");
        var schema=Mcp.Schemas.Single(x=>x.Name==SimulatorTool.Name);
        check(LocalApi.ValidArguments(schema,JsonSerializer.SerializeToElement(new{action="fit",path="src.png",
            engine="opt1-pro",count=8000,focusMap=new{mode="auto"},createProject=false,redistribute=50,lr=1,lrRefineTo=0.01})),
            "focus options in simulator schema");
    }

    // Explicit, isolated Windows/GPU integration check. Never point it at a user's installation.
    internal static async Task Installed(string packages,string photo,string profile)
    {
        if(!File.Exists(Path.Combine(AppPaths.Root,"fit-test.flag")))throw new Exception("Use a disposable test install.");
        var list=new List<object>();
        Directory.CreateDirectory(SimulatorPackages.Projects);
        string sample=Guid.NewGuid().ToString("N");
        File.Copy(photo,SimulatorFiles.Project(sample+".png",create:true,image:true));
        File.Copy(profile,SimulatorFiles.Project(sample+".focus.json",create:true,image:true));
        async Task<JsonElement> Invoke(object args)
        {
            var r=await SimulatorTool.Run(JsonSerializer.SerializeToElement(args),true,CancellationToken.None);
            return JsonSerializer.Deserialize<JsonElement>(r.Text);
        }
        list.Add(await Invoke(new{action="status"}));
        foreach(string id in new[]{"opt1-flash","opt1-pro"})
        {
            var entry=SplatPackages.Lookup(id);
            string? file=packages=="online"?null:Path.Combine(packages,entry.Archive);
            await SplatPackages.Install(id,file,null,CancellationToken.None);
            if(!SplatPackages.Ready(id,true))throw new Exception("not installed");
            var t=await Invoke(new{action="fit",engine=id,path=sample+".png",focus=id=="opt1-pro"?sample+".focus.json":"off",
                count=5000,iterations=2000,refine=6000,redistribute=50,lr=1.0,seed=0,createProject=false});
            if(Mcp.Str(t,"engine")!=id||Mcp.Num(t,"count")!=5000)throw new Exception("unexpected output");
            string dir=Path.Combine(SimulatorPackages.Jobs,Mcp.Str(t,"id")!);
            foreach(string name in new[]{"render.png","render_outlined.png","Splat.lua","splats.json","result.json"})
                if(!File.Exists(Path.Combine(dir,name)))throw new Exception("missing "+name);
            if(!File.ReadAllText(Path.Combine(dir,"Splat.lua")).Contains("rows[5000]"))throw new Exception("truncated Lua");
            list.Add(t);
            if(id=="opt1-flash")
            {
                var baseline=await Invoke(new{action="fit",path=sample+".png",engine="opt1-plus",count=5000,
                    iterations=2000,refine=6000,redistribute=50,lr=1,seed=0,createProject=false});
                if(Mcp.Str(baseline,"engine")!="opt1-plus"||Mcp.Num(baseline,"count")!=5000)throw new Exception("wrong original");
                list.Add(baseline);
            }
        }
        list.Add(await Invoke(new{action="status"}));
        Console.WriteLine(JsonSerializer.Serialize(list,Store.Json));
    }
}
