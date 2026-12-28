using System.Drawing;
using Forms = System.Windows.Forms;

namespace CageUGC;

// Physical client pixels, not the remote viewer size or a model's thumbnail.
internal static class GameDisplay
{
    internal static readonly int[] Widths=[0,1024,1120,1280,1360,1440,1536,1600,1728,1920,2048,2176,2304,2560,2880,3200,3456];
    internal sealed record Plan(int Width,int Height,int DesktopWidth,int DesktopHeight,int AvailableWidth,int AvailableHeight,
        int RequestedWidth,bool Limited);
    internal static Plan Fit(int requested,Rectangle desktop,Rectangle available,int borderX=20,int borderY=42)
    {
        if(!Widths.Contains(requested))throw new CageException("CG401","原神分辨率不在可选范围内。");
        var work=Rectangle.Intersect(desktop,available);
        int limit=Math.Min(work.Width-borderX,(work.Height-borderY)*16/9);
        int width=Widths.LastOrDefault(n=>n<=limit && (requested==0 || n<=requested));
        if(width==0)throw new CageException("CG205","分身可用区域过小，请先提高桌面分辨率。");
        return new(width,width*9/16,desktop.Width,desktop.Height,work.Width,work.Height,requested,requested>width);
    }
    internal static Plan Current(int requested)
    {
        var display=Forms.Screen.PrimaryScreen??throw new CageException("CG205","分身屏幕未就绪。");
        var frame=Forms.SystemInformation.FrameBorderSize;
        return Fit(requested,display.Bounds,display.WorkingArea,Math.Max(20,frame.Width*2+6),
            Math.Max(42,Forms.SystemInformation.CaptionHeight+frame.Height*2+8));
    }
    internal static string Caption(int width) => width==0?"自动适配分身工作区":$"{width} × {width*9/16}";
    internal static object Diagnostic(Rectangle client,Rectangle frame)
    {
        var display=Forms.Screen.FromRectangle(frame);
        int width=client.Width,height=client.Height;
        return new { desktopWidth=display.Bounds.Width,desktopHeight=display.Bounds.Height,
            availableWidth=display.WorkingArea.Width,availableHeight=display.WorkingArea.Height,
            clientWidth=width,clientHeight=height, fits=display.WorkingArea.Contains(frame),
            coverage=Math.Round(width*(double)height/Math.Max(1,display.Bounds.Width*display.Bounds.Height),3) };
    }
}
