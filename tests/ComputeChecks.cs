using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using CageUGC;

internal static class ComputeChecks
{
    internal static object Run()
    {
        var results=new List<object>();
        foreach(var (w,h) in new[]{(1,1),(7,5),(321,181),(640,360),(960,540),(1280,720)})
        {
            using var src=new Bitmap(2*w+3,2*h+3,PixelFormat.Format32bppRgb);
            using var first=new Bitmap(w+3,h+2,PixelFormat.Format32bppRgb);
            using var second=new Bitmap(w+3,h+2,PixelFormat.Format32bppRgb);
            var data=src.LockBits(new Rectangle(Point.Empty,src.Size),ImageLockMode.WriteOnly,src.PixelFormat);
            var bytes=new byte[src.Height*data.Stride];new Random(413).NextBytes(bytes);
            System.Runtime.InteropServices.Marshal.Copy(bytes,0,data.Scan0,bytes.Length);src.UnlockBits(data);
            var crop=new Rectangle(1,2,2*w,2*h);var target=new Rectangle(2,1,w,h);
            void Managed()=>FrameReducer.Draw(src,crop,first,target,true);
            void Native(){if(!FrameReducer.Half(src,crop,second,target))throw new Exception("Rust kernel unavailable");}
            Managed();Native();
            static byte[] Pixels(Bitmap image)
            {
                var area=image.LockBits(new Rectangle(Point.Empty,image.Size),ImageLockMode.ReadOnly,image.PixelFormat);
                var copy=new byte[area.Stride*area.Height];
                System.Runtime.InteropServices.Marshal.Copy(area.Scan0,copy,0,copy.Length);image.UnlockBits(area);
                return copy;
            }
            if(!Pixels(first).SequenceEqual(Pixels(second)))throw new Exception($"pixels {w}x{h}");
            double Time(Action draw)
            {
                for(int i=0;i<8;i++)draw();
                var samples=new double[31];
                for(int i=0;i<samples.Length;i++){var stamp=Stopwatch.GetTimestamp();draw();samples[i]=Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;}
                return samples.Order().ElementAt(15);
            }
            var cs=Time(Managed);var rust=Time(Native);
            results.Add(new{w,h,pixelsEqual=true,medianManagedMs=cs,medianRustMs=rust,speedup=cs/rust});
        }
        return results;
    }
}
