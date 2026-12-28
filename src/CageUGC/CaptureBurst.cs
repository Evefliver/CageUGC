using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CageUGC;

// Exists only for a cage_live request. A stale GPU frame is never returned
// as a fresh observation. A still desktop can fall back to a synchronous grab.
internal sealed class CaptureBurst : IDisposable
{
    private readonly string mode;
    private readonly int expectedPid;
    private IntPtr bound;
    private Rectangle bounds;
    private bool opened, disabled;
    private int misses;
    internal int GraphicsFrames, DesktopFrames, Fallbacks;
    internal string? Reason;
    internal double? GraphicsClockOffsetMs;
    internal double? FirstGraphicsMs;

    internal CaptureBurst(string mode,int expectedPid)
    {
        this.mode=mode;
        this.expectedPid=expectedPid;
    }
    internal static string Mode(JsonElement args)
    {
        string s=Mcp.Str(args,"backend")??"auto";
        return s is "auto" or "graphics" or "desktop"?s:throw new CageException("CG330","backend 支持 auto、graphics 或 desktop。");
    }
    internal void Check(IntPtr hwnd,int pid,Rectangle frame,bool visible)
    {
        if(!visible || pid!=expectedPid || bound!=IntPtr.Zero && (hwnd!=bound || frame!=bounds))
            throw new CageException("CG332","连续采集期间窗口、位置或可见性发生变化。");
        if(bound==IntPtr.Zero){bound=hwnd;bounds=frame;}
    }
    internal bool TryRead(Bitmap image,out long timestamp)
    {
        timestamp=0;
        if(disabled || mode=="desktop" || mode=="auto" && bounds.Width*bounds.Height<1800000)return false;
        var bits=image.LockBits(new Rectangle(Point.Empty,image.Size),ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
        try
        {
            long now=Stopwatch.GetTimestamp();
            long minimum=(long)(now*(10000000d/Stopwatch.Frequency))-500000L;
            int rc=CaptureLiveWindow(bound,bounds.X,bounds.Y,image.Width,image.Height,bits.Scan0,bits.Stride,
                opened?22:155,minimum,out var stamp);
            opened=true;
            timestamp=(long)(stamp*(Stopwatch.Frequency/10000000d));
            long completed=Stopwatch.GetTimestamp();
            if(rc==0)
            {
                GraphicsClockOffsetMs=Math.Round((timestamp-completed)*1000d/Stopwatch.Frequency,2);
                FirstGraphicsMs??=Math.Round((completed-now)*1000d/Stopwatch.Frequency,2);
            }
            // On a composited display the presentation time can be scheduled
            // just ahead of readback. Bound it by the actual grab start.
            if(rc==0 && stamp>=minimum && GraphicsClockOffsetMs is <=100)
            {
                timestamp=Math.Min(timestamp,now);
                misses=0;
                return true;
            }
            Fallbacks++;
            timestamp=0;
            Reason=rc==1?"frame-timeout":rc!=0?$"graphics-{rc:X8}":"timestamp";
            if(rc<0 || ++misses>=3)Disable();
            return false;
        }
        catch(Exception ex) when(ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Fallbacks++;Reason="unavailable";Disable();return false;
        }
        finally {image.UnlockBits(bits);}
    }
    private void Disable()
    {
        disabled=true;
        if(!opened)return;
        opened=false;
        try { CloseLiveWindow(); }
        catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
    }
    public void Dispose()=>Disable();
    [DllImport("QxWindowCapture.dll",ExactSpelling=true)]
    private static extern int CaptureLiveWindow(IntPtr hwnd,int x,int y,int width,int height,IntPtr pixels,int stride,
        int milliseconds,long minimum,out long stamp);
    [DllImport("QxWindowCapture.dll",ExactSpelling=true)]
    private static extern void CloseLiveWindow();
}
