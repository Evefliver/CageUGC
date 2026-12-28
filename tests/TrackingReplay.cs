using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CageUGC;

internal static partial class GameReplay
{
    internal static void Tracking(string root)
    {
        var folder=Path.Combine(root,"artifacts","qa-120-studio","b08");
        var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"jump-drive.json")));
        var data=json.RootElement;
        var area=FrameRegion.Parse(data.GetProperty("params"))!.Value.Map(960,563);
        var target=FrameRegion.Parse(data.GetProperty("params"),"trackRegion")!.Value;
        var records=new List<object>();
        SceneMotion.Tracker? tracker=null;
        int failed=0;
        foreach(var item in data.GetProperty("frames").EnumerateArray())
        {
            var key="jump-drive-"+item.GetProperty("idx").GetInt32();
            string path=Path.Combine(folder,key+".jpg");
            using var image=new Bitmap(path);
            using var grab=new WindowCapture.NativeGrab{Image=image,Area=new(0,0,960,563),
                Frame=new(0,0,960,563),Client=GameViewport.Content,Foreground=true};
            if(image.Size!=area.Size)throw new Exception("replay crop size mismatch");
            var pixels=new int[960*563];
            var tile=DesktopFrames.Read(grab,new int[image.Width*image.Height]);
            for(int y=0;y<image.Height;y++)Array.Copy(tile.Pixels,y*image.Width,pixels,(area.Top+y)*960+area.X,image.Width);
            var snap=tile with {Width=960,Height=563,Pixels=pixels,Timestamp=Stopwatch.Frequency*item.GetProperty("at").GetInt64()/1000};
            // Independent color centroid of the blue sprite in the lower corridor.
            int n=0;
            double sx=0,sy=0;
            for(int y=362;y<428;y++)for(int x=302;x<529;x++)
            {
                int c=snap.Pixels[960*y+x],r=c>>16&255,g=c>>8&255,b=c&255;
                if(b-r>38 && g-r>18 && g>57 && b>85) { sx+=x+.5;sy+=y+.5;n++; }
            }
            tracker??=new(snap,target);
            long tick=Stopwatch.GetTimestamp();
            var t=tracker.Locate(snap);
            var ms=Stopwatch.GetElapsedTime(tick).TotalMilliseconds;
            int actualX=(int)Math.Round(sx/Math.Max(n,1)),actualY=(int)Math.Round(sy/Math.Max(n,1));
            double distance=Math.Round(Math.Sqrt(Math.Pow(t.X*960-actualX,2)+Math.Pow(t.Y*563-actualY,2)),2);
            var passed=n>=40 && t.Found && distance<=3;
            if(!passed)failed++;
            records.Add(new{file=key,hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),ms,
                page=$"{t.X*960:F1},{t.Y*563:F1}({t.Score}/{t.Margin})",expected=$"{actualX},{actualY} {n}px",distance,
                previous=item.GetProperty("track"),track=t,passed});
        }
        Console.WriteLine(JsonSerializer.Serialize(new{preset="tracking",count=records.Count,failed,records},Store.Wire));
        if(failed>0)Environment.ExitCode=2;
    }
}
