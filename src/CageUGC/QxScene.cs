using System.Diagnostics;
using System.Drawing;
using System.Text.Json;

namespace CageUGC;

// Page names identify visible surfaces. Neither gameplay state nor editor data is
// obtained from the game process. All positions are relative to the full grab.
internal sealed class QxScene : IDisposable
{
    internal sealed record Target(string Name, double[] Point, string Via);
    internal const string Options="qx.options", Bake="qx.bake", Validation="qx.validation", Pause="qx.pause",
        Playing="qx.playing", Result="qx.result", Pending="qx.preparing", Editor="yx.editor", Drawer="yx.drawer",
        Rules="qx.instructions",EmptyTeam="qx.team_empty",ReadyTeam="qx.team_ready",Party="qx.party",UiEditor="qx.ui",
        Unknown="unknown", Archive="yx.local_archives", Workbench="qx.sandbox", Panel="qx.panel", Progress="qx.progress";
    internal readonly WindowCapture.NativeGrab Raw;
    internal readonly GameViewport? Layout;
    internal readonly string Window, Page;
    internal readonly List<Target> Targets=[];
    internal readonly Anchors.State? State;
    internal readonly Bitmap? Canvas;
    internal bool Sandbox => Raw.Process.Equals("BeyondEditor", StringComparison.OrdinalIgnoreCase);
    internal string Process => Raw.Process;
    internal QxScene(WindowCapture.NativeGrab raw)
    {
        Raw = raw;
        Window = raw.Hwnd.ToInt64().ToString("X");
        if (Sandbox)
        {
            Page=Workbench;
            return;
        }

        Layout = GameViewport.From(raw);
        if (!Layout.Supported) throw Invalid("游戏可见区域比例暂不可校准。");
        Canvas = Layout.Normalize(raw.Image);
        try
        {
            State = Anchors.Identify(raw,null,Stopwatch.StartNew(),Canvas);
            Page = Classify(Canvas,State.Page);
        }
        catch{Canvas.Dispose();throw;}
        void Add(string name,int x,int y) => Targets.Add(new(name,Layout.Point(x/960d,y/563d),"layout"));
        switch(Page)
        {
            case Editor: Add("抽屉",15,33); Add("预放",46,33); break;
            case Drawer:
                Add("抽屉",15,33); Add("试玩",65,151); Add("多人试玩",121,151);
                Add("外围系统管理",177,151);
                break;
            case Rules: Add("关闭规则",694,241);break;
            case EmptyTeam: Add("快速编队",722,537); break;
            case ReadyTeam: Add("开始挑战",864,537);break;
            case Party: Add("保存配置",156,537);break;
            case Validation: Add("关闭",480,455);break;
            case Options: Add("开始游戏",480,418);Add("关闭",669,158);break;
            case Bake: Add("直接上传",541,328);Add("前往烘焙",418,328);break;
            case Pause: Add("继续挑战",480,233);Add("重新挑战",480,292);Add("中断挑战",480,353);break;
            case Result: Add("离开",687,533);break;
        }
    }

    internal static CageException Invalid(string message) => new("CG355",message);
    internal static bool Game(string name) => name is "YuanShen" or "GenshinImpact";
    internal static async Task<QxScene> Read(string window, CancellationToken stop, int width=3840)
    {
        DesktopProtection.Recheck.Value?.Invoke();
        var raw=await WindowCapture.GrabAsync(window,width,stop,preferVisible:true);
        try
        {
            if ((!Game(raw.Process) && !raw.Process.Equals("BeyondEditor",StringComparison.OrdinalIgnoreCase)) ||
                !raw.Foreground || raw.Occluded || raw.Frame!=raw.Area || !DesktopTools.SameForeground(window,(uint)raw.Pid))
                throw Invalid("需要原神或独立千星沙箱窗口完整显示在分身前台。");
            return new QxScene(raw);
        }
        catch { raw.Dispose(); throw; }
    }

    internal static string Classify(Bitmap frame,string? matched)
    {
        int Gray(int x,int y) => SceneMotion.Luma(frame.GetPixel(x,y).ToArgb());
        bool Sample(int left,int top,int w,int h,Func<Color,bool> test,double ratio)
        {
            int count=0,ok=0;
            for(int y=top;y<top+h;y+=Math.Max(1,h/8))
            for(int x=left;x<left+w;x+=Math.Max(1,w/20))
            {
                count++;
                if(test(frame.GetPixel(x,y))) ok++;
            }
            return ok>=ratio*count;
        }
        static bool Surface(Color c) => c.R is >= 33 and <= 59 && c.B-c.R is >= 9 and <= 38 && Math.Abs(c.G-c.R)<=12;
        static bool Header(Color c) => c.R is >= 19 and <= 46 && c.B-c.R is >= 4 and <= 30 && Math.Abs(c.G-c.R)<=10;
        static bool Blue(Color c) => c.B>189 && c.B-c.R>=98 && c.G>82;
        static bool Pale(Color c) => c.R>=200 && c.G>=195 && c.B>=180 && c.R-c.B<55;
        bool Strip(int y)=>Sample(370,y-8,220,15,Pale,.78);
        // In-game instructions have four gold corner pieces, a dark body
        // and a gold X. The title is read separately before any dismissal.
        static bool Gold(Color c)=>c.R>=133 && c.R-c.B>=22 && c.G>105 && c.R>=c.G;
        static bool Body(Color c)=>c.R is >43 and <83 && c.G-c.R is >0 and <17 && c.B-c.G is >9 and <28;
        if(Sample(263,223,405,29,Body,.83) && Sample(260,334,452,47,Body,.78) &&
            Sample(246,216,13,13,Gold,.32) && Sample(718,216,13,13,Gold,.32) &&
            Sample(246,381,13,13,Gold,.32) && Sample(718,381,13,13,Gold,.32) &&
            Sample(684,231,19,20,Gold,.20)&&Sample(475,234,28,14,Gold,.09)) return Rules;
        if (Strip(233)&&Strip(292)&&Strip(353)&&!Strip(257)&&!Strip(324)) return Pause;
        if (Sample(633,520,113,8,Pale,.67)&&Sample(813,520,43,8,Pale,.55)&&
            Sample(352,439,176,60,c=>c.B-c.R>55,.9)) return Result;
        // Check the whole team footer and starfield, not a single blue plus.
        static bool Sky(Color c)=>c.B-c.R>=38 && c.B>c.G+23;
        if (Sample(459,189,290,66,Sky,.68))
        {
            if(Sample(680,526,92,6,Pale,.67) && Sample(825,526,94,6,Pale,.65) &&
                Sample(286,435,407,60,Sky,.65))
            {
                int plus=0;
                foreach(int x in new[]{231,397,566,731})
                {
                    bool Cyan(Color c)=>c.B>=202 && c.G>143 && c.B-c.R>=60;
                    if(Sample(x-8,292,17,3,Cyan,.6)&&Sample(x-1,285,3,17,Cyan,.57) &&
                        !Sample(x-10,284,6,5,Cyan,.74))plus++;
                }
                if(plus==4)return EmptyTeam;
                if(plus>=1 || Sample(188,198,100,176,c=>c.R>150&&c.G>110,.08))return ReadyTeam;
            }
            if(Sample(50,36,232,13,Pale,.61) && Sample(30,124,278,11,c=>c.R>156&&c.G>138,.40) &&
                Sample(31,200,287,11,c=>c.R>156&&c.G>138,.40))return Party;
        }
        if (matched=="yx.ext_system")return matched;
        if (Sample(181,65,600,68,c=>c.R>=50&&c.R<=85&&Math.Abs(c.G-c.R)<9&&c.B>c.R,.94)&&
            Sample(9,88,102,10,c=>c.B>110&&c.B-c.R>55,.72) &&
            Sample(15,111,96,100,Surface,.85) && Sample(810,134,108,282,Surface,.75))return UiEditor;
        bool PanelInk(Color c) => c.B>=c.R+5 && c.R is >=19 and <=85 && Math.Abs(c.G-c.R)<14;
        if (Sample(285,150,380,17,c=>c.R<90 && c.B<106,.88)&&Sample(291,359,350,43,PanelInk,.7) &&
            Sample(426,413,107,10,Blue,.65) && Sample(655,168,18,206,PanelInk,.59)) return Options;
        if (Sample(192,115,575,17,Header,.8)&&Sample(205,230,544,182,Surface,.95) &&
            Sample(197,136,35,19,c=>c.R>150 && c.R-c.B>49,.007)) return Validation;
        if (Sample(355,240,244,15,Header,.88)&&Sample(359,284,242,25,Surface,.86) &&
            Sample(499,323,83,10,Blue,.65)) return Bake;
        if(Sample(285,202,380,168,Surface,.80) &&
            new[]{114,148,158}.Any(y=>Sample(303,y+2,315,14,Header,.85) &&
                !Sample(310,y-16,310,8,Header,.7) && Sample(496,y+25,165,28,Surface,.81))) return Panel;
        if (Sample(356,233,236,18,Header,.84)&&Sample(359,261,242,20,Surface,.75) &&
            Sample(358,304,240,36,Surface,.7)) return Progress;
        if (Sample(260,281,432,24,Blue,.8) && !Sample(260,253,432,20,Blue,.8)) return Pending;
        if (matched is "yx.local_archives" or "yx.drawer" or "yx.ext_system" or "yx.ach_dialog" or "yx.save_prompt" ||
            matched?.StartsWith("genshin.",StringComparison.Ordinal)==true) return matched;
        if (IsExitGlyph(Gray)) return Playing;
        if (matched is Editor or "yx.world") return matched;
        if (Sample(48,80,142,82,Pale,.44) && Sample(48,145,142,55,Pale,.42) &&
            Sample(48,78,141,98,c=>c.B>140 && c.B-c.R>50,.08)) return Drawer;
        if (Sample(16,25,880,14,c=>c.R is > 15 and < 90 && c.B>c.R,.62) &&
            Sample(160,120,620,320,Surface,.55)) return Panel;
        return Unknown;
    }

    internal static bool SearchShown(Bitmap frame)
    {
        int lens=0,bg=0,fold=0,bar=0;
        for(int y=75;y<=87;y++)for(int x=10;x<=23;x++)
        {
            var pixel=frame.GetPixel(x,y);
            if(Math.Min(pixel.R,Math.Min(pixel.G,pixel.B))>130)lens++;
            if(pixel.R<82&&pixel.B<128)bg++;
        }
        for(int y=50;y<=60;y++)for(int x=157;x<=170;x++)
            if(SceneMotion.Luma(frame.GetPixel(x,y).ToArgb())>140)fold++;
        for(int y=76;y<87;y+=2)for(int x=24;x<162;x+=5)
        {
            var c=frame.GetPixel(x,y);
            if(c.R<78 && c.B<125 && c.B>=c.R-5)bar++;
        }
        return lens>=13&&bg>=70&&fold>=8&&bar>=103;
    }
    internal async Task<bool> ConfirmRules(CancellationToken stop)
    {
        if(Page!=Rules || Layout==null)return false;
        var region=Layout.Region(452,228,74,26);
        var rows=await Text(region,stop,0,false,"auto");
        return rows.Any(t=>t.Key=="规则" && t.Confidence is null or >=.8);
    }

    internal static (int X,int Y) SlotCenter(int index)
    {
        if(index<1 || index>30)throw Invalid("编队位置只支持当前列表前六行的 1–30。");
        return (43+(index-1)%5*64,98+(index-1)/5*76);
    }
    internal static int[] SelectedSlots(Bitmap canvas)
    {
        var selected=new List<int>();
        for(int index=1;index<=30;index++)
        {
            var (x,y)=SlotCenter(index);
            int pixels=0;
            for(int v=y-33;v<y-19;v++)for(int u=x+15;u<x+29;u++)
            {
                var c=canvas.GetPixel(u,v);
                if(c.G>184 && c.R>125 && c.G-c.B>76 && c.G>c.R+14)pixels++;
            }
            if(pixels>21)selected.Add(index);
        }
        return [..selected];
    }

    private static bool IsExitGlyph(Func<int,int,int> gray)
    {
        // White door + arrow, on a dark circular button. Search small offsets
        // for scaling and antialiasing differences. Exclude the dim pause scene.
        for(int y=-3;y<=3;y++)
        for(int x=-3;x<=3;x++)
        {
            int stroke=0,back=0,edge=0;
            for(int i=-5;i<=5;i++)
            {
                stroke+=gray(25+x,45+y+i)+gray(32+x+i/2,45+y);
                back+=gray(22+x,45+y+i)+gray(39+x,45+y+i);
                if(gray(25+x,45+y+i)-gray(22+x,45+y+i)>45)edge++;
            }
            if(stroke>22*184 && stroke-back>22*56 && edge>=8 &&
                gray(28+x,39+y)>155 && gray(28+x,51+y)>155 && gray(28+x,42+y)<192) return true;
        }
        return false;
    }

    internal FrameRegion Zone(string name)
    {
        if (Layout==null) return name switch
        {
            "tree"=>new(0,.08,.27,.88), "list"=>new(.27,.1,.72,.82), "toolbar"=>new(0,0,1,.15),
            "canvas"=>new(.12,.12,.86,.84), "all"=>new(0,0,1,1),
            _=>throw Invalid("独立沙箱分区为 tree、list、toolbar、canvas 或 all。")
        };
        return name switch
        {
            "tree"=>Layout.Region(0,80,115,471), "palette"=>Layout.Region(115,85,65,470),
            "toolbar"=>Layout.Region(1,23,958,27), "properties"=>Layout.Region(690,45,269,510),
            "drawer"=>Layout.Region(29,53,182,475), "search"=>Layout.Region(22,69,128,21),
            "canvas"=>Layout.Region(184,74,505,453), "dialog"=>Layout.Region(165,95,630,385),
            "hud"=>Layout.Region(5,26,940,82), "interaction"=>Layout.Region(525,172,372,233),
            "tabs"=>Layout.Region(91,23,755,22),"menu"=>Layout.Region(2,43,178,450),
            "panelTitle"=>Layout.Region(154,90,276,105), "roster"=>Layout.Region(12,64,319,452),
            "all"=>Layout.Region(1,23,958,539),_=>throw Invalid("未知分区，请指定 region 或查看 inspect 返回的分区。")
        };
    }
    internal async Task<VisualText.Row[]> Text(FrameRegion region, CancellationToken stop, int zoom=0, bool contrast=false, string engine="auto")
    {
        var rows=await VisualText.Detect(Raw.Image,region,"zh-CN",stop,zoom,contrast,engine);
        if(Page!=Drawer || Layout==null)return rows;
        // The drawer's small round icons are occasionally read as single
        // letters. Ignore only the icon areas, preserving actual text labels.
        bool Icon(VisualText.Row row)
        {
            double x=(row.Cx*Layout.ImageWidth-Layout.Left)*GameViewport.Content.Width/Layout.Width+1;
            double y=(row.Cy*Layout.ImageHeight-Layout.Top)*GameViewport.Content.Height/Layout.Height+23;
            return x is >34 and <204 && (y>=235 && x<60 ||
                y is >=75 and <=109 or >=127 and <=161 or >=179 and <=212 && row.Key.Length<=3);
        }
        return rows.Where(r=>!Icon(r)).ToArray();
    }
    internal object Summary() => new
    {
        page=Page, window=Window, process=Process, view=Layout, display=GameDisplay.Diagnostic(Raw.Client,Raw.Frame), anchor=State?.Page, score=State?.Score,
        targets=Targets, searchVisible=Page==Editor&&SearchShown(Canvas!), selectedSlots=Page==Party?SelectedSlots(Canvas!):null, zones=Sandbox ? new[]{"tree","list","toolbar","canvas","all"} :
            ["tree","palette","toolbar","properties","drawer","search","canvas","dialog","hud","interaction","tabs","menu","panelTitle","roster","all"]
    };

    public void Dispose() { Raw.Dispose(); Canvas?.Dispose(); }
}
