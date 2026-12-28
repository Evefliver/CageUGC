using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text.Json;

namespace CageUGC;

// Opt-in conversion of high-confidence text sitting on a flat background.
// Every derivative is new. Re-export accepts a matching sidecar from a Cage job.
internal sealed record SplatText(string Text,double X,double Y,double Width,double Height,uint Ink,double Confidence)
{
    private sealed record Sheet(string Fingerprint,SplatText[] Lines);
    internal static SplatText[] Restore(string splats)
    {
        string? dir=Path.GetDirectoryName(splats);
        if(dir==null||Path.GetDirectoryName(dir)!=SimulatorPackages.Jobs||Path.GetFileName(splats)!="splats.json")return [];
        string path=Path.Combine(dir,"text-layers.json");
        if(!File.Exists(path)||new FileInfo(path).Length>65536||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return [];
        var sheet=JsonSerializer.Deserialize<Sheet>(File.ReadAllBytes(path),Store.Wire);
        return sheet is {Lines.Length:<=24}&&sheet.Fingerprint==Hash(splats)&&
            sheet.Lines.All(l=>l is {Text.Length:>0 and <=80} && !l.Text.Any(char.IsControl)&&l.X is >=0 and <=1 &&
                l.Y is >=0 and <=1&&l.Width is >0 and <=1&&l.Height is >0 and <=1)?sheet.Lines:[];
    }
    private static string Hash(string f)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));
    internal static void Save(string folder,SplatText[] lines)
    {
        if(lines.Length==0)return;
        string signature=Hash(Path.Combine(folder,"splats.json"));
        File.WriteAllBytes(Path.Combine(folder,"text-layers.json"),JsonSerializer.SerializeToUtf8Bytes(new Sheet(signature,lines),Store.Json));
    }

    internal static async Task<(string File,SplatText[] Labels)> Separate(string source,CancellationToken stop,
        Func<string,SplatText[],Task<string[]>>? review=null)
    {
        if(!LocalOcr.Available)throw new CageException("CG584","未找到本地文字识别模型。");
        using var original=new Bitmap(source);
        using var bitmap=original.Clone(new Rectangle(0,0,original.Width,original.Height),PixelFormat.Format32bppArgb);
        var words=await LocalOcr.Read(bitmap,null,stop,zoom:0,limit:60,refine:true);
        List<Rectangle> occupied=[];
        List<SplatText> lines=[];
        List<Color> fills=[];
        int w=bitmap.Width,h=bitmap.Height;
        foreach(var result in words.OrderByDescending(x=>x.Confidence))
        {
            stop.ThrowIfCancellationRequested();
            if(lines.Count==24)break;
            var row=result.Row;
            if(result.Confidence<.93 || row.Key.Length<2 || row.Text.Length>80 || row.Text.Any(char.IsControl))continue;
            var box=Rectangle.FromLTRB((int)Math.Floor(row.X*w),(int)Math.Floor(row.Y*h),
                (int)Math.Ceiling((row.X+row.W)*w),(int)Math.Ceiling((row.Y+row.H)*h));
            if(box.Height<8||box.Width<box.Height||box.Height>.45*h||box.Width*box.Height>.25*w*h)continue;
            var outer=Rectangle.Inflate(box,2,2);
            if(outer.Left<1||outer.Right>=w||outer.Top<1||outer.Bottom>=h||occupied.Any(x=>x.IntersectsWith(outer)))continue;
            var border=new List<Color>();
            for(int x=outer.Left;x<outer.Right;x++)
            {
                border.Add(bitmap.GetPixel(x,outer.Top));border.Add(bitmap.GetPixel(x,outer.Bottom-1));
            }
            for(int y=outer.Top+1;y<outer.Bottom-1;y++)
            {
                border.Add(bitmap.GetPixel(outer.Left,y));border.Add(bitmap.GetPixel(outer.Right-1,y));
            }
            var bg=Median(border);
            if(bg.A<240||border.Count(c=>Distance(c,bg)<=18)<border.Count*.97)continue;
            List<Color> paint=[];
            var area=Rectangle.Empty;
            for(int y=box.Top;y<box.Bottom;y++)
            for(int x=box.Left;x<box.Right;x++)
            {
                var c=bitmap.GetPixel(x,y);
                if(c.A<200||Distance(c,bg)<55)continue;
                paint.Add(c);
                var dot=new Rectangle(x,y,1,1);
                area=area.IsEmpty?dot:Rectangle.Union(area,dot);
            }
            if(paint.Count<box.Width*box.Height*.045 ||paint.Count>box.Width*box.Height*.68||area.Height<7)continue;
            var ink=Median(paint.OrderByDescending(c=>Distance(c,bg)).Take(Math.Max(1,paint.Count/3)).ToList());
            if(Distance(bg,ink)<74||paint.Count(c=>Distance(c,ink)<26)<paint.Count*.32)continue;
            lines.Add(new(RecoverGap(row.Text,area,bitmap,bg),(area.Left+.5*area.Width)/w,(area.Top+.5*area.Height)/h,area.Width/(double)w,
                area.Height/(double)h,unchecked((uint)ink.ToArgb()),Math.Round(result.Confidence,4)));
            occupied.Add(outer);fills.Add(bg);
        }
        if(lines.Count==0)return (source,[]);
        string[] names=review!=null?await review(source,[..lines]):lines.Select(t=>t.Text).ToArray();
        if(names.Length!=lines.Count)throw new CageException("CG584","文字校对结果与图片不符。");
        for(int i=lines.Count-1;i>=0;i--)
        {
            if(string.IsNullOrWhiteSpace(names[i])){lines.RemoveAt(i);continue;}
            if(names[i].Length>80||names[i].Any(char.IsControl))throw new CageException("CG584","每行限 80 个可见字符。");
            lines[i]=lines[i] with {Text=names[i]};
            using var graphics=Graphics.FromImage(bitmap);
            using var brush=new SolidBrush(fills[i]);
            graphics.FillRectangle(brush,occupied[i]);
        }
        if(lines.Count==0)return (source,[]);
        string target=Path.Combine(Path.GetDirectoryName(source)!,"without-text.png");
        bitmap.Save(target,ImageFormat.Png);
        return(target,[..lines]);
    }

    // A conspicuous blank column between CJK and Latin characters is
    // sometimes dropped by the recognizer. Only restore a single clear gap.
    private static string RecoverGap(string value,Rectangle area,Bitmap bitmap,Color background)
    {
        if(value.Any(char.IsWhiteSpace)||value.Length>=80||value.Any(char.IsSurrogate))return value;
        int width=0,start=0,longest=0,mid=0;
        for(int x=area.Left;x<area.Right;x++)
        {
            bool blank=true;
            for(int y=area.Top;y<area.Bottom&&blank;y++)blank=Distance(background,bitmap.GetPixel(x,y))<54;
            if(!blank){width=0;continue;}
            if(width++==0)start=x;
            if(width>longest){longest=width;mid=start+width/2;}
        }
        if(longest<Math.Max(3,area.Height*.28))return value;
        double advance=0;
        for(int i=1;i<value.Length;i++)
        {
            bool cjk=value[i-1]>=0x2e80;
            advance+=area.Height*(cjk?1:.6);
            if(cjk!=(value[i]>=0x2e80)&&Math.Abs(mid-area.Left-advance)<area.Height*.4)
                return value.Insert(i," ");
        }
        return value;
    }

    internal Dictionary<string,object> Fields(double aspect,SplatOptions options)
    {
        double h=options.FitCanvas?Math.Min(options.Height,1600/aspect):options.Height,w=h*aspect;
        double em=Text.EnumerateRunes().Sum(c=>c.Value>=0x2e80?1: c.Value==32 ? .32 : .59);
        int size=(int)Math.Clamp(Math.Round(Math.Min(Height*h*1.01,Width*w/Math.Max(.65,em)*1.03)),8,300);
        return new()
        {
            ["width"]=Math.Round(Width*w*1.19+10,2),["height"]=Math.Round(Math.Max(size*1.6,Height*h*1.35)+6,2),
            ["posX"]=Math.Round(800+(X-.5)*w,2),["posY"]=Math.Round(450+(.5-Y)*h,2),
            ["fontSize"]=size,["fontColor"]=Ink,["enableOutline"]=false,
            ["horizontalAlignment"]="Middle",["verticalAlignment"]="Middle",["text"]=Text
        };
    }
    private static int Distance(Color x,Color y)=>Math.Max(Math.Max(Math.Abs(x.R-y.R),Math.Abs(x.G-y.G)),
        Math.Max(Math.Abs(x.B-y.B),Math.Abs(x.A-y.A)));
    private static Color Median(List<Color> items)
    {
        int Channel(Func<Color,int> part)=>items.Select(part).Order().ElementAt(items.Count/2);
        return Color.FromArgb(Channel(c=>c.A),Channel(c=>c.R),Channel(c=>c.G),Channel(c=>c.B));
    }
}
