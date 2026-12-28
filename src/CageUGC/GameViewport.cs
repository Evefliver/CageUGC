using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace CageUGC;

// Original built-in anchors include a Windows caption in their coordinate system.
// The actual render surface is obtained from the window, then checked for paired
// letterbox bars. Never subtract a guessed title bar from a borderless render.
internal sealed record GameViewport(int Left, int Top, int Width, int Height, int ImageWidth, int ImageHeight,
    bool Letterboxed)
{
    internal const int W = 960, H = 563;
    internal static readonly Rectangle Content = new(1,23,958,539);
    internal bool Supported => Width >= 400 && Height >= 225 && Width / (double)Height is > 1.53 and < 2.12;
    internal static GameViewport From(WindowCapture.NativeGrab grab) => From(grab.Image, grab.Area, grab.Client);
    internal static GameViewport From(Bitmap image, Rectangle area, Rectangle client)
    {
        var full = new Rectangle(System.Drawing.Point.Empty, image.Size);
        Rectangle render = full;
        if (area.Width > 0 && area.Height > 0 && !client.IsEmpty)
        {
            int X(int x) => (int)Math.Round((x-area.X)*image.Width/(double)area.Width);
            int Y(int y) => (int)Math.Round((y-area.Y)*image.Height/(double)area.Height);
            render = Rectangle.Intersect(full,Rectangle.FromLTRB(X(client.Left),Y(client.Top),X(client.Right),Y(client.Bottom)));
            if (render.Width < 10 || render.Height < 10) throw new CageException("CG352","游戏渲染区域不可见。");
        }
        var original = render;
        int extraX = (int)Math.Round((render.Width - render.Height*16d/9)/2);
        int extraY = (int)Math.Round((render.Height - render.Width*9d/16)/2);
        bool BlackBars(bool vertical, int size)
        {
            if (size < 4) return false;
            int dark=0, total=0, visible=0;
            int length=vertical?render.Height:render.Width;
            int span=vertical?render.Width:render.Height;
            for (int i=1;i<=40;i++)
            for (int side=0;side<2;side++)
            {
                int along = i*length/41;
                int Value(int d)
                {
                    int depth=side==0?d:span-1-d;
                    return SceneMotion.Luma(image.GetPixel(render.Left+(vertical?depth:along),
                        render.Top+(vertical?along:depth)).ToArgb());
                }
                for(int j=1;j<=4;j++) { if (Value(j*size/5) < 12) dark++; total++; }
                if (Value(size+Math.Min(8, span/10)) > 26) visible++;
            }
            return dark>=.98*total && visible>=20;
        }
        if (BlackBars(true,extraX)) render.Inflate(-extraX,0);
        else if (BlackBars(false,extraY)) render.Inflate(0,-extraY);
        return new(render.X,render.Y,render.Width,render.Height,full.Width,full.Height,render!=original);
    }

    internal double X(double reference) => (Left + (reference*W-Content.X)*Width/Content.Width)/ImageWidth;
    internal double Y(double reference) => (Top + (reference*H-Content.Y)*Height/Content.Height)/ImageHeight;
    internal double[] Point(double x, double y)
    {
        double px=X(x), py=Y(y);
        if (px is < 0 or > 1 || py is < 0 or > 1 || !Supported)
            throw new CageException("CG352","当前游戏渲染范围未校准。请检查分辨率、黑边或遮挡。");
        return [px,py];
    }
    internal FrameRegion Region(double x, double y, double w, double h)
    {
        double left=Math.Clamp(X(x/W),0,1), top=Math.Clamp(Y(y/H),0,1);
        return new(left, top, Math.Clamp(X((x+w)/W),0,1)-left, Math.Clamp(Y((y+h)/H),0,1)-top);
    }

    internal Bitmap Normalize(Bitmap source)
    {
        if (source.Width!=ImageWidth || source.Height!=ImageHeight) throw new CageException("CG352","游戏图像尺寸已改变。");
        var result = new Bitmap(W,H,PixelFormat.Format32bppRgb);
        using(var background=Graphics.FromImage(result)) background.Clear(Color.FromArgb(242,243,247));
        if (Width>Content.Width && Height>Content.Height)
        {
            try{FrameReducer.Draw(source,new Rectangle(Left,Top,Width,Height),result,Content);}
            catch{ result.Dispose();throw; }
            return result;
        }
        using var draw = Graphics.FromImage(result);
        if (Width==Content.Width && Height==Content.Height)
        {
            draw.SetClip(Content);
            draw.DrawImage(source,Content,new Rectangle(Left,Top,Width,Height),GraphicsUnit.Pixel);
        }
        else
        {
            draw.InterpolationMode = InterpolationMode.HighQualityBicubic;
            draw.PixelOffsetMode = PixelOffsetMode.Half;
            draw.DrawImage(source,Content,new Rectangle(Left,Top,Width,Height),GraphicsUnit.Pixel);
        }
        return result;
    }
}
