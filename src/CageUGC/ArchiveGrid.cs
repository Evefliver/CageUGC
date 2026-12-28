using System.Drawing;
using System.Diagnostics;
using System.Text.Json;

namespace CageUGC;

// Archive rows move while the list scrolls. The edit strip and the two
// separate bright glyphs inside it must be present before a card is offered.
internal static class ArchiveGrid
{
    internal sealed record Cell(int Row, int Column, int Left, int Strip)
    {
        internal FrameRegion Title(GameViewport map) => map.Region(Left+80,Strip-73,155,18);
        internal double[] Edit(GameViewport map) => map.Point((Left+200d)/960,(Strip+13d)/563);
    }
    internal sealed record Card(int Row, int Column, string Name, double[] Edit, FrameRegion Title);
    internal sealed record Selection(Card Card, int Page, Rectangle Area);

    internal static List<Cell> Detect(Bitmap image)
    {
        List<Cell> cards = [];
        if (image.Size != new Size(GameViewport.W,GameViewport.H)) return cards;
        for (int col=0;col<3;col++)
        {
            int x = 194 + 250*col;
            int Gray(int u,int v) => SceneMotion.Luma(image.GetPixel(x+u,v).ToArgb());
            int Bright(int u,int w,int y,int h)
            {
                int count=0;
                for(int r=y;r<y+h;r++)
                for(int i=u;i<u+w;i++) if (Gray(i,r)>118) count++;
                return count;
            }
            // A dark footer follows the thumbnail. Sample only the card body,
            // avoiding the checkbox, timestamp and category sidebar.
            for (int y=144; y<=484; y++)
            {
                int edge=0;
                for(int i=12;i<156;i+=8)
                {
                    int top = Gray(i,y-4), bottom = Gray(i,y+4);
                    if (bottom <= 46 && top > 43 && top-bottom>=10 && Gray(i,y+18)<=52) edge++;
                }
                if (edge<12) continue;
                int strip=y;
                for(int yy=y;yy<=y+5;yy++)
                {
                    int count=0;
                    for(int u=82;u<=151;u+=6) if(Gray(u,yy)<42) count++;
                    if(count>=8) { strip=yy;break; }
                }
                int pencil=Bright(172,17,strip+6,15), label=Bright(194,30,strip+6,15);
                if (pencil<3 || pencil>120 || label<4 || label>216 || Bright(80,155,strip-74,19)<6) continue;
                cards.Add(new(0,col+1,x,strip));
                y+=88;
            }
        }
        var ordered = new List<Cell>();
        int row=0,last=-100;
        foreach (var card in cards.OrderBy(c=>c.Strip))
        {
            if (card.Strip-last>12) { row++; last=card.Strip; }
            ordered.Add(card with { Row=row });
        }
        return ordered.OrderBy(c=>c.Row).ThenBy(c=>c.Column).ToList();
    }

    internal static async Task<string> ReadTitle(Bitmap image,FrameRegion rect,string? language,CancellationToken stop,
        string? wanted=null, bool verify=false)
    {
        string? locale = wanted is {Length:>0} && wanted.All(char.IsAscii) ? "en-US" : language;
        bool small = rect.Height * image.Height < 16;
        var labels = new List<string>();
        // Short bright text tends to be merged with the time underneath. Try
        // independent text-height and contrast normalizations on this field only.
        (int Height,int Floor,double Aspect)[] variants = small
            ? [(26,118,1),(38,127,1),(26,127,1),(32,127,.85),(38,134,1)]
            : [(38,122,1),(30,122,1),(38,92,1),(26,94,1)];
        foreach (var (height,floor,aspect) in variants)
        {
            var reading = await VisualText.ReadLabel(image,rect,locale,stop,height,floor,aspect);
            if (reading.Length>0) labels.Add(reading);
            if (wanted == null && labels.Count>0) break;
            if (wanted != null && labels.Count(s=>Same(s,wanted)) >= (verify?2:1)) return reading;
            if (!verify && labels.Count>=2 && !small && Same(labels[0],labels[1])) break;
        }
        if (labels.Count==0 || wanted!=null)
        {
            var rows = await VisualText.Read(image,rect,locale,stop,3);
            var text = string.Join(" ",rows.OrderBy(row=>row.X).Select(row=>row.Text)).Trim();
            if (text.Length>0) labels.Add(text);
        }
        if (wanted!=null && verify)
            return labels.Count(t=>Same(t,wanted))>=2 ? labels.First(t=>Same(t,wanted)) : "";
        return labels.FirstOrDefault()??"";
    }

    internal static bool Same(string a,string b) => OcrTargets.Normalize(a).Equals(OcrTargets.Normalize(b),StringComparison.Ordinal);

    internal static async Task<Card[]> Read(WindowCapture.NativeGrab raw, string? language, CancellationToken stop, string? wanted=null)
    {
        var layout = GameViewport.From(raw);
        using var view = layout.Normalize(raw.Image);
        var cells = Detect(view);
        var output = new List<Card>();
        foreach(var cell in cells)
        {
            stop.ThrowIfCancellationRequested();
            var region = cell.Title(layout);
            string name = await ReadTitle(raw.Image,region,language,stop,wanted);
            output.Add(new(cell.Row,cell.Column,name,cell.Edit(layout),region));
        }
        return output.ToArray();
    }

    private static async Task<WindowCapture.NativeGrab> Capture(string window, CancellationToken stop)
    {
        var image = await WindowCapture.GrabAsync(window,3840,stop,preferVisible:true);
        try
        {
            Check(image);
            var state = Anchors.Identify(image,null,Stopwatch.StartNew());
            if (state.Page != "yx.local_archives") throw new CageException("CG352","当前未确认本地存档页面。");
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    private static void Check(WindowCapture.NativeGrab image)
    {
        if (!image.Foreground || image.Occluded || image.Area!=image.Frame ||
            image.Process is not ("YuanShen" or "GenshinImpact") || !GameViewport.From(image).Supported)
            throw new CageException("CG352","请先确认未被遮挡的原神存档列表和游戏渲染区。");
    }

    internal static async Task<ToolResult> List(string window, string? locale, CancellationToken stop)
    {
        using var grab=await Capture(window,stop);
        var cards=await Read(grab,locale,stop);
        return ToolResult.From(new {ok=true,window,page="yx.local_archives",visible=cards, count=cards.Length,
            hint="仅完整可见且有编辑按钮的卡片。自动进入须使用 archiveName 复核。"});
    }

    internal static Card Choose(Card[] cards, string? wanted)
    {
        if (wanted == null)
            return cards.FirstOrDefault(c=>c.Row==1 && c.Column==1) ?? throw new CageException("CG352","首张存档卡片不完整。");
        var matches = cards.Where(c=>Same(c.Name,wanted)).ToArray();
        if (matches.Length!=1)
            throw new CageException("CG352",matches.Length==0?"没有精确匹配的可见存档。":"有多张同名存档，请先缩小分类再试。");
        return matches[0];
    }

    internal static async Task<Selection> Find(string window,string? wanted, int maxPages,Settings settings,CancellationToken stop)
    {
        string? prior=null;
        for(int page=1;page<=maxPages;page++)
        {
            using var initial=await Capture(window,stop);
            var cards=await Read(initial,settings.OcrLanguage,stop,wanted);
            string fingerprint=string.Join("|",cards.Select(c=>$"{c.Row},{c.Column},{c.Name}"));
            if (wanted==null || cards.Any(c=>Same(c.Name,wanted)))
            {
                var hit=Choose(cards,wanted);
                await Task.Delay(95,stop);
                using var check=await Capture(window,stop);
                if (check.Area!=initial.Area || check.Pid!=initial.Pid)
                    throw new CageException("CG352","核对过程中窗口已变更。");
                var map=GameViewport.From(check);
                using var normalized=map.Normalize(check.Image);
                var found=Detect(normalized).SingleOrDefault(c=>c.Row==hit.Row && c.Column==hit.Column);
                if(found==null || Math.Abs(found.Edit(map)[1]-hit.Edit[1])>.006)
                    throw new CageException("CG352","列表仍在移动，请重新查询。");
                if(wanted!=null)
                {
                    var rect=found.Title(map);
                    if(!Same(await ReadTitle(check.Image,rect,settings.OcrLanguage,stop,wanted,verify:true),wanted))
                        throw new CageException("CG352","存档名二次核对失败，已停止。");
                }
                return new(hit,page,check.Area);
            }
            if (page==maxPages || prior==fingerprint || cards.Length==0) break;
            prior=fingerprint;
            var scroll=GameViewport.From(initial).Point(.82,.72);
            var point=WindowCapture.MapPoint(initial.Area,scroll[0],scroll[1]);
            await DesktopTools.FlowInput(window,"scroll",null,point.X,point.Y,-240,stop,initial.Area);
            await Task.Delay(360,stop);
        }
        throw new CageException("CG352","可见存档中没有唯一、完整匹配的标题。请检查分类、滚动位置或名称。");
    }
}
