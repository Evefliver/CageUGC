using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CageUGC;

internal static partial class GameReplay
{
    internal static async Task Chinese(string root)
    {
        string folder=Path.Combine(root,"artifacts","qa-120-studio","b08");
        var records=new List<object>();
        (string File,FrameRegion Region,string[] Expected)[] samples=[
            ("dps-drawer-raw",new(.033,.118,.182,.30),["关卡设置","界面控件组管理","主镜头管理","试玩","多人试玩","外围系统管理","货币与背包"]),
            ("dps-drawer-raw",new(.04,.4,.17,.53),["角色预览管理","计时器管理","关卡变量管理","背景音乐管理","路径管理"]),
            ("dps-editor-raw",new(.09,.04,.5,.05),["关卡设置","界面控件组管理","计时器管理","货币与背包"]),
            ("jump-searched",new(.085,.13,.64,.15),["角色"]),
            ("dps-nodes-raw",new(.45,.28,.434,.2),["多分支","获取自身实体"]),
            ("dps-list-print",new(.1,.51,.78,.27),["打印字符串"]),
            ("jump-pause",new(.16,.14,.67,.64),["继续挑战","重新挑战","中断挑战"])
        ];
        await LocalOcr.Warm(default);
        var clock=Stopwatch.StartNew();
        foreach(var (key,area,expected) in samples)
        {
            using var shot=new Bitmap(Path.Combine(folder,key+".jpg"));
            var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder,key+".jpg"))));
            foreach(string engine in new[]{"system","local","adaptive"})
            foreach(int zoom in engine=="adaptive"?new[]{0}:new[]{1,3,5})
            {
                clock.Restart();
                var rows=engine=="system"
                    ?await VisualText.Read(shot,area,"zh-CN",default,zoom)
                    :(await LocalOcr.Read(shot,area,default,zoom,refine:engine=="adaptive")).Select(r=>r.Row).ToArray();
                double ms=clock.Elapsed.TotalMilliseconds;
                var labels=rows.Select(r=>r.Key).ToArray();
                var hits=expected.Where(x=>labels.Contains(x)).ToArray();
                var variants=new List<object>();
                if(Environment.GetEnvironmentVariable("CAGE_TEST_OCR_VARIANTS")=="1"&&engine=="local"&&(zoom==1||zoom==3))
                {
                    foreach(var v in await LocalOcr.Read(shot,area,default,zoom,refine:engine=="adaptive"))
                    {
                        var r=v.Row;
                        int X(double n)=>(int)Math.Round(shot.Width*n);
                        int Y(double n)=>(int)Math.Round(shot.Height*n);
                        var box=new Rectangle(X(r.X),Y(r.Y),X(r.W),Y(r.H));
                        if(box.Height>25||box.Width<14||r.Text.Length<2)continue;
                        var lines=new List<object>();
                        foreach(var pad in new[]{0,1,2,-1})
                        foreach(bool contrast in new[]{true,false})
                        {
                            var rect=Rectangle.Intersect(new Rectangle(Point.Empty,shot.Size),Rectangle.Inflate(box,2,pad));
                            using var tile=VisualText.Scale(shot,rect,3,contrast);
                            var t=await LocalOcr.Line(tile,new Rectangle(Point.Empty,tile.Size),default);
                            lines.Add(new{pad,contrast,t.Text,t.Confidence});
                        }
                        variants.Add(new{box,r.Text,v.Confidence,lines});
                    }
                }
                records.Add(new{file=key,hash,area,expected,hits,engine,zoom,ms,labels,variants});
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new{preset="chinese",count=records.Count,records},Store.Wire));
    }
}
