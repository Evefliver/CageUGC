using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CageUGC;
internal static partial class GameReplay
{
    private static void Graphs(string root)
    {
        var folder=Path.Combine(root,"..","classic-editor-study","evidence","sandbox-20261205");
        var records=new List<object>();
        int failed=0;
        foreach(var (file,count,linked) in new (string File,int Count,bool? Wired)[]{
            ("003-sandbox-collect-graph.png",0,null),
            // The ninth, selected print node is at (800,515) below the wire.
            ("018-sandbox-delivery-graph.png",9,null),
            ("137-native-wires-canvas-before.png",5,false),
            ("139-native-wires-connected.png",5,true),
            // Six complete title bars. A seventh node is clipped on the left and must never be a drag target.
            ("219-reflow-final-wire-ports.png",6,null),
            ("dps-arranged-raw.jpg",5,null),("pair-before.jpg",7,false),("pair-after.jpg",7,true),("pair-idle.jpg",7,true),("timer-new-gold.jpg",8,null),("graph-placed-full.jpg",9,null)})
        {
            var source=Path.Combine(file.EndsWith(".jpg")?Path.Combine(root,"artifacts","qa-120-studio",
                file is "timer-new-gold.jpg" or "graph-placed-full.jpg"?"b10":"b08"):folder,file);
            using var image=new Bitmap(source);
            var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
            var result=NodeCanvas.Read(image);
            string[] nodes=result.Nodes.Select(n=>$"{n.Id}@{n.Header.X},{n.Header.Y}({n.Header.Width}x{n.Header.Height} end{n.Bottom}) "+
                string.Join(',',n.Ports.Select(p=>$"{p.Id}={p.X}/{p.Y}"+(p.Filled?"+":"-")))).ToArray();
            bool passed=result.Nodes.Length==count;
            double? score=null,branch=null;
            if(linked!=null && passed && file.EndsWith(".png"))
            {
                var a=result.Nodes.Single(n=>Math.Abs(n.Header.X-320)<4 && n.Header.Top<300);
                var b=result.Nodes.Single(n=>Math.Abs(n.Header.X-640)<4);
                var c=result.Nodes.Single(n=>Math.Abs(n.Header.X-960)<4 && n.Header.Top>300);
                var output=a.Ports.FirstOrDefault(p=>p.Side=="out");
                var input=b.Ports.FirstOrDefault(p=>p.Side=="in");
                var branchOut=b.Ports.LastOrDefault(p=>p.Side=="out");
                var branchIn=c.Ports.FirstOrDefault(p=>p.Side=="in");
                if(output==null||input==null||branchOut==null||branchIn==null)passed=false;
                else
                {
                    score=NodeCanvas.WireScore(image,a,output,b,input);
                    branch=NodeCanvas.WireScore(image,b,branchOut,c,branchIn);
                    passed &= input.Filled == linked && Math.Abs(output.X-440)<=3 && Math.Abs(input.Y-271)<=3
                        && Math.Abs(branchOut.Y-311)<=3 && (score>.55)==linked && (branch>.55)==linked;
                }
            }
            if(file.StartsWith("pair-"))
            {
                var a=result.Nodes.FirstOrDefault(n=>Math.Abs(n.Header.X-538)<5);
                var b=result.Nodes.FirstOrDefault(n=>Math.Abs(n.Header.X-956)<5);
                var output=a?.Ports.FirstOrDefault(p=>p.Side=="out");
                var input=b?.Ports.FirstOrDefault(p=>p.Side=="in");
                if(output==null||input==null)passed=false;
                else
                {
                    score=NodeCanvas.WireScore(image,a!,output,b!,input);
                    passed &= input.Filled==linked && (score>.55)==linked;
                }
            }
            if(!passed)failed++;
            records.Add(new{file,hash,passed,nodes,count=result.Nodes.Length,expected=count,score,branch,result.Revision,result.Scale});
        }
        Console.WriteLine(JsonSerializer.Serialize(new {preset="graphs",failed,count=records.Count,records},Store.Wire));
        if(failed>0)Environment.ExitCode=2;
    }
}
