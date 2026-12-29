using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;

namespace CageUGC;

// Integer area coverage for downsampling. Every contributing source pixel is
// included, avoiding shimmer of thin outlines and missing one-pixel markers.
internal static class FrameReducer
{
    private readonly record struct SpanInfo(int First,int End,int W0,int Step,int W1);
    private static SpanInfo[] Build(int source,int target)
    {
        var map=new SpanInfo[target];
        for(int i=0;i<target;i++)
        {
            int first=i*source/target,end=((i+1)*source-1)/target;
            int w0=Math.Min(256,((first+1)*target-i*source)*256/source);
            int step=(256*target+source/2)/source;
            if(end>first+1)step=Math.Min(step,(256-w0)/(end-first-1));
            int w1=end==first?0:256-w0-(end-first-1)*step;
            map[i]=new(first,end,w0,step,w1);
        }
        return map;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Combine(uint p,uint q,uint a,uint b) =>
        ((((p&0xff00ffu)*a+(q&0xff00ffu)*b+0x800080u)>>8)&0xff00ffu) |
        ((((p&0x00ff00u)*a+(q&0x00ff00u)*b+0x008000u)>>8)&0x00ff00u);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe uint Blend(uint* start,int stride,SpanInfo span)
    {
        uint p=start[span.First*stride],q=start[span.End*stride];
        if(span.End<=span.First+1)return Combine(p,q,(uint)span.W0,(uint)span.W1);
        uint rb=(p&0xff00ffu)*(uint)span.W0+(q&0xff00ffu)*(uint)span.W1+0x800080u;
        uint green=(p&0xff00u)*(uint)span.W0+(q&0xff00u)*(uint)span.W1+0x8000u;
        for(int i=span.First+1;i<span.End;i++)
        {
            uint z=start[i*stride];
            rb+=(z&0xff00ffu)*(uint)span.Step;
            green+=(z&0xff00u)*(uint)span.Step;
        }
        return (rb>>8 & 0xff00ffu)|(green>>8 & 0xff00u);
    }

    [System.Runtime.InteropServices.DllImport("CageUGC.Compute.dll", ExactSpelling=true)]
    private static extern int cage_half_bgra_v1(IntPtr src,int ss,IntPtr dst,int ds,int width,int height);

    private static int unavailable;
    internal static bool Half(Bitmap source, Rectangle crop, Bitmap destination, Rectangle target)
    {
        if(target.Width<1 || target.Height<1 || Volatile.Read(ref unavailable)!=0 || crop.Width!=target.Width*2 || crop.Height!=target.Height*2 ||
           ReferenceEquals(source,destination)) return false;
        try
        {
            var src=source.LockBits(crop,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
            try
            {
                var dst=destination.LockBits(target,ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                try{return cage_half_bgra_v1(src.Scan0,src.Stride,dst.Scan0,dst.Stride,target.Width,target.Height)==1;}
                finally{ destination.UnlockBits(dst); }
            }
            finally{ source.UnlockBits(src); }
        }
        catch(Exception e) when(e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            Interlocked.Exchange(ref unavailable,1);
            Store.Log("warning","CG871","计算组件不可用，已改用托管缩放。");
            return false;
        }
    }

    internal static unsafe void Draw(Bitmap source,Rectangle crop,Bitmap destination,Rectangle target,bool managedOnly=false)
    {
        if(crop.Width<target.Width || crop.Height<target.Height || target.Width<1 || target.Height<1 ||
            !new Rectangle(Point.Empty,source.Size).Contains(crop) || !new Rectangle(Point.Empty,destination.Size).Contains(target))
            throw new ArgumentException("缩略图区域无效。");
        if(!managedOnly && Half(source,crop,destination,target))return;
        int w=target.Width,h=target.Height;
        var cols=Build(crop.Width,w);
        var rows=Build(crop.Height,h);
        int count=checked(w*crop.Height);
        var pool=ArrayPool<uint>.Shared;
        uint[] scratch=pool.Rent(count);
        try
        {
            fixed(uint* cache=scratch)
            {
                var src=source.LockBits(crop,ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
                try
                {
                    for(int y=0;y<crop.Height;y++)
                    {
                        uint* line=(uint*)((byte*)src.Scan0+y*src.Stride);
                        uint* buffer=cache+w*y;
                        for(int x=0;x<w;x++)buffer[x]=Blend(line,1,cols[x]);
                    }
                }
                finally{source.UnlockBits(src);}
                var dest=destination.LockBits(target,ImageLockMode.WriteOnly,PixelFormat.Format32bppRgb);
                try
                {
                    for(int y=0;y<h;y++)
                    {
                        uint* line=(uint*)((byte*)dest.Scan0+y*dest.Stride);
                        var row=rows[y];
                        for(int x=0;x<w;x++)line[x]=0xff000000u|Blend(cache+x,w,row);
                    }
                }
                finally{destination.UnlockBits(dest);}
            }
        }
        finally{pool.Return(scratch,clearArray:true);}
    }
}
