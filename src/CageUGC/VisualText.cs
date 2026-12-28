using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;

namespace CageUGC;

// Every hit is mapped back to the whole source bitmap. Coordinates remain
// comparable across crops, zoom levels, DPI and retries with another language.
internal static class VisualText
{
    internal sealed record Row(string Text, double X, double Y, double W, double H)
    {
        public double? Confidence { get; init; }
        public string Engine { get; init; }="system";
        internal double Cx => X + W/2;
        internal double Cy => Y + H/2;
        internal string Key => OcrTargets.Normalize(Text);
    }

    internal static Bitmap Scale(Bitmap source, Rectangle rect, int zoom, bool contrast, int cap = 2560)
    {
        if (rect.Width < 1 || rect.Height < 1 || zoom is < 1 or > 6)
            throw new CageException("CG305", "区域不能为空，放大倍数应为 1–6。");
        double scale = Math.Min(zoom, cap / (double)Math.Max(rect.Width, rect.Height));
        var output = new Bitmap(Math.Max(1,(int)Math.Round(rect.Width*scale)),
            Math.Max(1,(int)Math.Round(rect.Height*scale)), PixelFormat.Format32bppRgb);
        try
        {
            using (var draw = Graphics.FromImage(output))
            using (var wrap = new ImageAttributes())
            {
                wrap.SetWrapMode(WrapMode.TileFlipXY);
                draw.InterpolationMode = InterpolationMode.HighQualityBicubic;
                draw.PixelOffsetMode = PixelOffsetMode.Half;
                draw.DrawImage(source, new Rectangle(Point.Empty,output.Size),
                    rect.X,rect.Y,rect.Width,rect.Height,GraphicsUnit.Pixel,wrap);
            }
            if (contrast) Enhance(output);
            return output;
        }
        catch { output.Dispose(); throw; }
    }

    private static unsafe void Enhance(Bitmap image)
    {
        var bits = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.ReadWrite, image.PixelFormat);
        try
        {
            long sum = 0;
            for (int y = 0; y < image.Height; y++)
            {
                int* row = (int*)((byte*)bits.Scan0 + y * bits.Stride);
                for (int x = 0; x < image.Width; x++) sum += SceneMotion.Luma(row[x]);
            }
            int mean = (int)(sum / (image.Width * image.Height));
            int pivot = mean < 128 ? Math.Min(mean+48,148) : Math.Max(110,mean-48);
            for (int y = 0; y < image.Height; y++)
            {
                int* row = (int*)((byte*)bits.Scan0 + y * bits.Stride);
                for (int x = 0; x < image.Width; x++)
                {
                    int g = Math.Clamp(127 + (SceneMotion.Luma(row[x])-pivot)*3,0,255);
                    row[x] = (mean < 128 ? 255-g : g) * 0x10101;
                }
            }
        }
        finally { image.UnlockBits(bits); }
    }

    // Isolate bright labels on game cards. Padding is independent of the
    // original length so even short mixed-case names receive a readable margin.
    internal static unsafe Bitmap? Label(Bitmap source, FrameRegion rect, int target, int floor, double aspect = 1)
    {
        using var tile = source.Clone(rect.Map(source.Width,source.Height), PixelFormat.Format32bppRgb);
        int w=tile.Width,h=tile.Height;
        int minX=w,minY=h,maxX=-1,maxY=-1,ink=0;
        var bits=tile.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadWrite,PixelFormat.Format32bppRgb);
        try
        {
            for(int y=0;y<h;y++)
            {
                int* row=(int*)((byte*)bits.Scan0+y*bits.Stride);
                for(int x=0;x<w;x++)
                {
                    int lum=SceneMotion.Luma(row[x]);
                    if(lum>=150)
                    {
                        minX=Math.Min(x,minX);minY=Math.Min(y,minY);
                        maxX=Math.Max(x,maxX);maxY=Math.Max(y,maxY);ink++;
                    }
                    row[x]=(255-Math.Clamp((lum-floor)*255/Math.Max(1,215-floor),0,255))*0x10101;
                }
            }
        }
        finally{tile.UnlockBits(bits);}
        if(ink<5 || maxX-minX<3 || maxY-minY<3)return null;
        var box=Rectangle.FromLTRB(Math.Max(0,minX-2),Math.Max(0,minY-2),Math.Min(w,maxX+3),Math.Min(h,maxY+3));
        double scale=Math.Clamp((double)target/(maxY-minY+1),1,7);
        var dest=new Rectangle(16,14,Math.Max(5,(int)Math.Round(box.Width*scale*aspect)),Math.Max(5,(int)Math.Round(box.Height*scale)));
        if (dest.Width>2300 || dest.Height>2300) return null;
        var result=new Bitmap(dest.Width+32,dest.Height+28,PixelFormat.Format32bppRgb);
        using var draw=Graphics.FromImage(result);
        draw.Clear(Color.White);
        draw.InterpolationMode=InterpolationMode.HighQualityBicubic;
        draw.PixelOffsetMode=PixelOffsetMode.Half;
        draw.DrawImage(tile,dest,box,GraphicsUnit.Pixel);
        return result;
    }

    internal static async Task<string> ReadLabel(Bitmap source, FrameRegion region,string? language,
        CancellationToken stop,int target=32,int floor=90,double aspect=1)
    {
        using var label=Label(source,region,target,floor,aspect);
        if(label==null)return "";
        using var measured = new OperationTiming.Measurement(OperationTiming.Phase.Recognition);
        var result=await OcrWorker.Read(Encode(label,true),language,stop);
        return (Mcp.Str(result,"text")??"").Trim();
    }

    internal static string Preview(Bitmap bitmap) => Encode(bitmap, (long)bitmap.Width*bitmap.Height<=900000);
    internal static string Encode(Bitmap bitmap, bool lossless = false)
    {
        using var buffer = new MemoryStream();
        bitmap.Save(buffer, lossless ? ImageFormat.Png : ImageFormat.Jpeg);
        return Convert.ToBase64String(buffer.GetBuffer(),0,(int)buffer.Length);
    }

    internal static bool PreferLocal(string? language) => LocalOcr.Available &&
        (string.IsNullOrEmpty(language)||language.StartsWith("zh",StringComparison.OrdinalIgnoreCase));

    internal static async Task<Row[]> Detect(Bitmap source,FrameRegion? area,string? language,CancellationToken stop,
        int zoom=0,bool contrast=false,string engine="auto")
    {
        if(engine is not ("auto" or "local" or "system"))throw new CageException("CG305","未知识别引擎。");
        if(engine=="local" || engine=="auto" && PreferLocal(language))
        {
            try
            {
                LocalOcr.Result[] found;
                if(contrast)
                {
                    var roi=area?.Map(source.Width,source.Height)??new Rectangle(Point.Empty,source.Size);
                    using var prepared=Scale(source,roi,zoom==0?LocalOcr.AutoScale(roi):zoom,true);
                    var rows=await LocalOcr.Read(prepared,null,stop,1,96,true);
                    found=rows.Select(r=>new LocalOcr.Result(new Row(r.Row.Text,
                        (roi.X+r.Row.X*roi.Width)/source.Width,(roi.Y+r.Row.Y*roi.Height)/source.Height,
                        r.Row.W*roi.Width/source.Width,r.Row.H*roi.Height/source.Height),r.Confidence)).ToArray();
                }
                else found=await LocalOcr.Read(source,area,stop,zoom,96,true);
                if(found.Length>0 || engine=="local")return found.Select(r=>r.Row with {Confidence=r.Confidence,Engine="local"}).ToArray();
            }
            catch(CageException ex) when(engine=="auto" && ex.Code=="CG307") { }
        }
        return await Read(source,area,language,stop,zoom==0?2:zoom,contrast);
    }

    internal static async Task<Row[]> Read(Bitmap source, FrameRegion? area, string? language, CancellationToken stop,
        int zoom = 2, bool contrast = false)
    {
        using var measured = new OperationTiming.Measurement(OperationTiming.Phase.Recognition);
        var crop = area?.Map(source.Width,source.Height) ?? new Rectangle(Point.Empty,source.Size);
        using var focus = Scale(source,crop,zoom,contrast,2200);
        var response = await OcrWorker.Read(Encode(focus, true), language, stop);
        return Rows(response, focus.Size, crop, source.Size);
    }

    internal static Row[] Rows(JsonElement result, Size size, Rectangle crop, Size source)
    {
        var rows = new List<Row>();
        foreach (var row in result.GetProperty("words").EnumerateArray().GroupBy(word=>Mcp.Num(word,"line")))
        {
            string text = "";
            double left = 0, top = 0, right = 0, bottom = 0;
            void Emit()
            {
                if (text.Length == 0) return;
                double MapX(double x) => (crop.X + x*crop.Width / size.Width)/source.Width;
                double MapY(double y) => (crop.Y + y*crop.Height / size.Height)/source.Height;
                rows.Add(new(text.Trim(), MapX(left),MapY(top),MapX(right)-MapX(left),MapY(bottom)-MapY(top)));
                text = "";
            }
            foreach (var word in row.OrderBy(w=>Mcp.Dbl(w,"x")))
            {
                string token = Mcp.Str(word,"text") ?? "";
                if (string.IsNullOrWhiteSpace(token)) continue;
                double x = Mcp.Dbl(word,"x") ?? 0, y = Mcp.Dbl(word,"y") ?? 0;
                double w = Mcp.Dbl(word,"width") ?? 0, h = Mcp.Dbl(word,"height") ?? 0;
                if (w <= 0 || h <= 0) continue;
                if (text.Length != 0 && x-right > 1.4 * Math.Max(bottom-top,h)) Emit();
                if (text.Length == 0) { left = x; top = y; right = x+w; bottom = y+h; }
                else { top = Math.Min(top,y); right = Math.Max(right,x+w); bottom = Math.Max(bottom,y+h); }
                if (text.Length != 0 && char.IsAsciiLetterOrDigit(text[^1]) && char.IsAsciiLetterOrDigit(token[0])) text += " ";
                text += token;
            }
            Emit();
        }
        return rows.ToArray();
    }
}
