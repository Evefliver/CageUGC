using System.Drawing;
using System.IO;
using System.Text.Json;
using CageUGC;

internal static partial class GameReplay
{
    internal static async Task WireCheck(string root)
    {
        var folder=Path.Combine(root,"..","classic-editor-study","evidence","sandbox-20261205");
        var records=new List<object>();
        int failed=0;
        var plan=GraphPlan.Parse(File.ReadAllBytes(Path.Combine(folder,"timing-wire-plan.json")));
        var args=JsonSerializer.SerializeToElement(new{anchor=new{id="created",node="n1",scale=1.0}});
        foreach(var (file,expected) in new[]{("137-native-wires-canvas-before.png","pending"),
            ("139-native-wires-connected.png","connected"),("142-timing-wire-canvas-before.png","pending"),
            ("144-timing-wire-saved.png","connected")})
        {
            using var image=new Bitmap(Path.Combine(folder,file));
            var layout=NodeCanvas.Read(image);
            var names=new List<string>();
            foreach(var n in layout.Nodes)names.Add(await QxCommand.NodeTitle(image,n,default));
            try
            {
                var edges=WireBatch.Prepare(layout,plan,args);
                foreach(var edge in edges)
                {
                    var report=await WireBatch.Inspect(image,layout,edge,default);
                    var passed=report.State==expected;
                    if(!passed)failed++;
                    records.Add(new {file,expected,page=report.State,top=report.CurveScore,label=report.LabelMatched,
                        names,passed,report});
                }
            }
            catch(CageException ex){failed++;records.Add(new{file,expected,passed=false,page=ex.Message,names});}
        }
        var picture=Path.Combine(root,"artifacts","qa-120-studio","b14","three-proof.jpg");
        if(File.Exists(picture))
        {
            using var bitmap=new Bitmap(picture);
            var map=NodeCanvas.Read(bitmap);
            var ordered=map.Nodes.Where(n=>n.Header.Top<400).OrderBy(n=>n.Header.Left).ToArray();
            if(ordered.Length!=3)throw new Exception("Three-node sample no longer readable");
            foreach(var (a,b,expected) in new[]{(0,1,"connected"),(1,2,"connected"),(0,2,"obscured")})
            {
                var request=JsonSerializer.SerializeToElement(new{wires=new[]{new{from=ordered[a].Id+".out1",to=ordered[b].Id+".in1"}}});
                var edge=WireBatch.Prepare(map,null,request).Single();
                var status=await WireBatch.Inspect(bitmap,map,edge,default);
                bool passed=status.State==expected;
                if(!passed)failed++;
                records.Add(new{file="three-proof.jpg",expected,passed,page=status.State,status});
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new{preset="wire",count=records.Count,failed,records},Store.Wire));
        if(failed>0)Environment.ExitCode=2;
    }
}
