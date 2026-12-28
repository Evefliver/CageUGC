using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CageUGC;

// Opt-in only. Private game inputs are never included in the product.
internal static partial class GameReplay
{
    internal static async Task Run(string root, string[] options)
    {
        string preset = options.FirstOrDefault() ?? "navigation";
        if(preset=="clarity"){await Clarity(root);return;}
        if(preset=="wire"){await WireCheck(root);return;}
        if(preset=="gia"){GiaCheck(root);return;}
        if(preset=="tracking"){ Tracking(root);return; }
        if(preset=="chinese"){ await Chinese(root);return; }
        if(preset=="graphs"){ Graphs(root);return; }
        if(preset=="phases"){ await Phases(root);return; }
        var records = new List<object>();
        int failed = 0;
        (string File, string? Expected)[] sources =
        [
            ("evidence/0.6.0/genshin-03-world.jpg","yx.world"),
            ("evidence/0.6.0/genshin-04-paimon-menu.jpg","genshin.paimon"),
            ("evidence/0.6.0/genshin-05-qianxing-expanded.jpg","genshin.qianxing_expanded"),
            ("evidence/0.6.0/genshin-06-my-qiyu.jpg","yx.local_archives"),
            ("evidence/0.6.0/genshin-07-editor-loading.jpg","genshin.editor_loading"),
            ("evidence/0.6.0/genshin-08-editor-loaded.jpg","yx.editor"),
            ("artifacts/qa-120-game/nearWorld-desktop_watch.jpg","yx.world"),
            ("artifacts/qa-120-game/paimonFull.jpg","genshin.paimon"),
            ("artifacts/qa-120-game/expandedFull.jpg","genshin.qianxing_expanded"),
            ("artifacts/qa-120-game/btList-desktop_watch.jpg","yx.local_archives"),
            ("artifacts/qa-120-game/edit51.jpg","yx.editor"),
            ("artifacts/qa-120-studio/b09/paimon-full.jpg","genshin.paimon"),
            ("artifacts/qa-120-studio/b09/expanded-full.jpg","genshin.qianxing_expanded"),
            ("artifacts/qa-120-studio/b09/archive-full.jpg","yx.local_archives"),
            ("artifacts/qa-120-studio/b10/view-full.jpg","yx.editor"),
            ("artifacts/qa-120-studio/b10/view-drawer-raw.jpg","yx.drawer"),
            ("artifacts/qa-120-studio/b09/world-full.jpg","yx.world"),
            ("evidence/0.6.0/genshin-02-checkin-popup.jpg",null)
        ];
        foreach(var (file,expected) in sources)
        {
            if (preset=="archives" && expected!="yx.local_archives") continue;
            var path=Path.Combine(root,file);
            using var raw=new Bitmap(path);
            var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            var body=raw.Width==960 ? GameViewport.Content : new Rectangle(1,31,raw.Width-2,raw.Height-32);
            foreach (var variant in new[]{"original","borderless","small","letterbox","dpi"})
            {
                var size=variant switch { "original"=>raw.Size,"small"=>new Size(800,450),
                    "letterbox"=>new Size(1440,900),"dpi"=>new Size(1602,948),_=>new Size(1280,720)};
                var client=variant switch{"original"=>body,"dpi"=>new Rectangle(1,47,1600,900),
                    _=>new Rectangle(Point.Empty,size)};
                using var grab=new WindowCapture.NativeGrab{
                    Image=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb),
                    Frame=new Rectangle(Point.Empty,size), Area=new Rectangle(Point.Empty,size),
                    Client=client,Foreground=true,Process="YuanShen",Title="原神",Hwnd=(IntPtr)433,Pid=1,Backend="fixture"
                };
                using(var g=Graphics.FromImage(grab.Image))
                {
                    g.Clear(Color.Black);
                    g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                    if(variant=="original") g.DrawImage(raw,new Rectangle(Point.Empty,size),new Rectangle(Point.Empty,raw.Size),GraphicsUnit.Pixel);
                    else g.DrawImage(raw,variant=="letterbox"?new Rectangle(0,45,1440,810):client,body,GraphicsUnit.Pixel);
                }
                var result=Anchors.Identify(grab,null,Stopwatch.StartNew());
                bool passed=result.Page==expected;
                string[]? names=null;
                if(preset=="archives")
                {
                    var expectedNames=(Environment.GetEnvironmentVariable("CAGE_ARCHIVE_FIXTURES")??"").Split('|',StringSplitOptions.RemoveEmptyEntries);
                    var cards=await ArchiveGrid.Read(grab,"zh-CN",default,expectedNames.FirstOrDefault());
                    names=cards.Select(c=>c.Name).ToArray();
                    if(file.Contains("btList"))
                    {
                        passed &= names.Length==9;
                        var titles=new List<string>();
                        foreach(var (wanted,index) in expectedNames.Zip(new[]{0,1,4}))
                        {
                            if(index>=cards.Length){passed=false;break;}
                            var name=await ArchiveGrid.ReadTitle(grab.Image,cards[index].Title,"zh-CN",default,wanted,true);
                            titles.Add(name);
                            passed &= ArchiveGrid.Same(name,wanted);
                        }
                        names=[..titles,"listing",..names];
                    }
                }
                if (!passed) failed++;
                using var normalized=result.Viewport!.Normalize(grab.Image);
                records.Add(new {file,hash,variant,expected,result.Page,result.Score,passed,names,
                    toolbar=GenshinNavigation.EditorToolbar(normalized),buttons=GenshinNavigation.EditorButtons(normalized,true),
                    center=new[]{normalized.GetPixel(45,33).R,normalized.GetPixel(39,33).R,normalized.GetPixel(53,33).R,normalized.GetPixel(15,27).R},
                    top=result.Pages.OrderByDescending(p=>p.Score).Take(3).Select(p=>$"{p.Name}={p.Score}")});
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new{preset,count=records.Count,failed,records},Store.Wire));
        if(failed>0) Environment.ExitCode=2;
    }
}
