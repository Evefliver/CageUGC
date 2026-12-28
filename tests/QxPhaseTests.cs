using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CageUGC;

internal static partial class GameReplay
{
    internal static async Task Phases(string root)
    {
        string folder=Path.Combine(root,"artifacts","qa-120-game");
        (string File,string Page)[] cases=[
            ("btList-desktop_watch",QxScene.Archive),("edit51",QxScene.Editor),("drawer51",QxScene.Drawer),
            ("trial1",QxScene.Options),("upload5",QxScene.Options),("play51",QxScene.Bake),("startC",QxScene.Bake),
            ("upload51",QxScene.Validation),("startC2",QxScene.Progress),("escTrial",QxScene.Pause),
            ("trial4",QxScene.Playing),("move1",QxScene.Playing),("viewQ",QxScene.Playing),("stepD",QxScene.Playing),
            ("exitTrial3",QxScene.Result),("arena-end",QxScene.Result),("exitBack",QxScene.Pending),
            ("nearWorld-desktop_watch","yx.world"),("entry",QxScene.Unknown),
            ("b08/jump-trial",QxScene.Playing),("b08/jump-pause",QxScene.Pause),
            ("b08/dps-play-field",QxScene.Playing),("b08/dps-trial","qx.team_empty"),
            ("b08/dps-party","qx.party"),("b08/dps-party-one2","qx.party"),("b08/dps-party-ready","qx.team_ready"),
            ("b08/dps-editor-raw",QxScene.Editor),("b08/dps-drawer-raw",QxScene.Drawer),
            ("b09/dps-editor-raw",QxScene.Editor),("b09/dps-drawer-raw",QxScene.Drawer),
            ("b09/groups-full",QxScene.Editor),("b09/settings-full",QxScene.Panel),("b09/qc-ui-show-full","qx.ui"),
            ("b09/money-full",QxScene.Panel),("b09/timers-full",QxScene.Panel),("b09/ext-full","yx.ext_system"),
            ("b10/view-stage-raw",QxScene.Playing),("b10/view-full",QxScene.Editor),
            ("b10/view-drawer-raw",QxScene.Drawer),
            ("b12/maze-stage-raw",QxScene.Rules),("b12/maze-entered",QxScene.Playing)];
        var records=new List<object>();
        int failed=0;
        foreach(var (key,expected) in cases)
        {
            var f=Path.Combine(key.Contains('/')?Path.Combine(root,"artifacts","qa-120-studio"):folder,key+".jpg");
            string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));
            using var input=new Bitmap(f);
            int x=0,y=0;
            if(File.Exists(Path.ChangeExtension(f,"json")))
            {
                using var meta=JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(f,"json")));
                if(meta.RootElement.TryGetProperty("patch",out var crop) && crop.ValueKind==JsonValueKind.Object)
                {
                    x=Mcp.Num(crop,"x")??0;
                    y=Mcp.Num(crop,"y")??0;
                }
            }
            bool native=input.Width>960;
            var size=native? input.Size:new Size(960,563);
            var client=native ? new Rectangle(1,31,size.Width-2,size.Height-32):GameViewport.Content;
            using var grab=new WindowCapture.NativeGrab{ Image=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb),
                Client=client,Area=new Rectangle(Point.Empty,size),Frame=new Rectangle(Point.Empty,size),
                Process="YuanShen",Title="原神",Backend="fixture",Hwnd=(IntPtr)321,Pid=2,Foreground=true };
            using(var g=Graphics.FromImage(grab.Image))
            {
                g.Clear(Color.Black);
                g.DrawImage(input,new Rectangle(x,y,input.Width,input.Height),new Rectangle(Point.Empty,input.Size),GraphicsUnit.Pixel);
            }
            using var scene=new QxScene(grab);
            var page=scene.Page;
            bool passed=expected==page;
            if(!passed)failed++;
            string[]? names=null;
            if(key is "drawer51" or "upload5" or "play51" or "escTrial" or "upload51")
            {
                var zone=scene.Zone(key=="drawer51"?"drawer":"dialog");
                names=(await scene.Text(zone,default,4)).Select(row=>row.Key).ToArray();
            }
            int[]? samples=page==QxScene.Party?QxScene.SelectedSlots(scene.Canvas!):null;
            if(page==QxScene.Party && !samples!.SequenceEqual(key.EndsWith("one2")?new[]{1}:Array.Empty<int>()))
            {if(passed)failed++;passed=false;}
            bool search=QxScene.SearchShown(scene.Canvas!);
            bool rules=await scene.ConfirmRules(default);
            if((expected==QxScene.Rules)!=rules||key=="edit51"&&!search||page is QxScene.Drawer or QxScene.Playing && search)
            {if(passed)failed++;passed=false;}
            records.Add(new{file=key,expected,page,passed,search,rules,hash,samples,anchor=scene.State?.Page,top=scene.State?.Pages.OrderByDescending(t=>t.Score).Take(3).Select(t=>$"{t.Name}={t.Score}"),names});
        }
        Console.WriteLine(JsonSerializer.Serialize(new{preset="phases",count=records.Count,failed,records},Store.Wire));
        if(failed>0)Environment.ExitCode=2;
    }
}
