using System.Drawing;
using Snapshot = CageUGC.DesktopFrames.Snapshot;

namespace CageUGC;

// Screen-space measurements only. No assumption about the camera, map or world units.
internal static class SceneMotion
{
    internal sealed record Reading(string Kind, int Dx, int Dy, double Changed, int Features,
        int Matched, double Agreement, int IntervalMs);
    internal sealed record Track(bool Found, double X, double Y, double Score, double Margin,
        int Dx=0,int Dy=0,int IntervalMs=0,double Vx=0,double Vy=0,int TravelSamples=0)
    {
        public bool Moving=>Found && IntervalMs>0 && Math.Abs(Dx)+Math.Abs(Dy)>=2;
        public double? ForecastX {get;init;}
        public double? ForecastY {get;init;}
        public bool Projected {get;init;}
    }
    internal static readonly FrameRegion Center = new(.14, .16, .72, .63);
    internal static int Luma(int pixel) =>
        ((pixel >> 16 & 255) * 77 + (pixel >> 8 & 255) * 150 + (pixel & 255) * 29) >> 8;

    // Estimate translation from textured patches spread across the viewport.
    // A moving corner icon, blinking cursor, or flat loading screen is not a pan.
    internal static Reading Compare(Snapshot a, Snapshot b, FrameRegion region)
    {
        int dt = (int)Math.Max(0, System.Diagnostics.Stopwatch.GetElapsedTime(a.Timestamp, b.Timestamp).TotalMilliseconds);
        if (!DesktopFrames.SameView(a,b)) return new("reset",0,0,1,0,0,0,dt);
        var bounds = region.Map(a.Width, a.Height);
        var vectors = new List<Point>(60);
        int textured = 0, samples = 0, changed = 0, width = a.Width;
        int radius = Math.Min(24, Math.Min(bounds.Width, bounds.Height) / 6);
        for (int y = bounds.Y; y < bounds.Bottom; y += 4)
        for (int x = bounds.X; x < bounds.Right; x += 4)
        {
            int i = y * width + x;
            if (Math.Abs(Luma(a.Pixels[i]) - Luma(b.Pixels[i])) > 15) changed++;
            samples++;
        }
        double difference = Math.Round(changed / (double)Math.Max(1, samples), 4);
        if (radius < 4) return new("uncertain",0,0,difference,0,0,0,dt);
        Span<int> template = stackalloc int[25];
        for (int gy = 0; gy < 6; gy++)
        for (int gx = 0; gx < 10; gx++)
        {
            int x = bounds.Left + (gx * 2 + 1) * bounds.Width / 20;
            int y = bounds.Top + (gy * 2 + 1) * bounds.Height / 12;
            if (x - radius < 4 || y - radius < 4 || x + radius >= a.Width - 4 || y + radius >= a.Height - 4) continue;
            int i = y * width + x;
            int min = 255, max = 0, pos = 0;
            for (int v = -4; v <= 4; v += 2)
            for (int u = -4; u <= 4; u += 2)
            {
                int value = Luma(a.Pixels[i + v * width + u]);
                template[pos++] = value;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
            if (max - min < 24) continue;
            textured++;
            int best = Cost(template, b.Pixels, width, i, 25 * 22);
            int dx = 0, dy = 0;
            if (best > 25 * 5)
            {
                for (int v = -radius; v <= radius; v += 2)
                for (int u = -radius; u <= radius; u += 2)
                {
                    int c = Cost(template, b.Pixels, width, i + v * width + u, best);
                    if (c < best) { best = c; dx = u; dy = v; }
                }
                int sx = dx, sy = dy;
                for (int v = Math.Max(-radius, sy - 1); v <= Math.Min(radius, sy + 1); v++)
                for (int u = Math.Max(-radius, sx - 1); u <= Math.Min(radius, sx + 1); u++)
                {
                    int c = Cost(template, b.Pixels, width, i + v * width + u, best);
                    if (c < best) { best = c; dx = u; dy = v; }
                }
            }
            if (best <= 25 * 18) vectors.Add(new(dx,dy));
        }

        int n = vectors.Count;
        int mx = n == 0 ? 0 : vectors.Select(v => v.X).Order().ElementAt(n/2);
        int my = n == 0 ? 0 : vectors.Select(v => v.Y).Order().ElementAt(n/2);
        double agreement = Math.Round(vectors.Count(v => Math.Abs(v.X - mx) <= 2 && Math.Abs(v.Y - my) <= 2)
            / (double)Math.Max(1, textured), 3);
        string kind = textured < 4 ? "uncertain" :
            difference < .012 && agreement >= .55 && Math.Abs(mx) + Math.Abs(my) <= 1 ? "still" :
            difference > .55 && agreement < .13 ? "cut" :
            agreement >= .48 && Math.Abs(mx) + Math.Abs(my) >= 2 ? "pan" :
            difference >= .025 ? "moving" : "uncertain";
        return new(kind, mx, my, difference, textured, n, agreement, dt);
    }

    private static int Cost(ReadOnlySpan<int> patch, int[] pixels, int stride, int at, int limit)
    {
        int sum = 0, j = 0;
        for (int y = -4; y <= 4; y += 2)
        {
            for (int x = -4; x <= 4; x += 2)
                sum += Math.Abs(patch[j++] - Luma(pixels[at + stride*y + x]));
            if (sum >= limit) break;
        }
        return sum;
    }

    internal sealed class Tracker
    {
        private readonly record struct Probe(int Offset,int Pixel,int Weight);
        private readonly Probe[] patch;
        private readonly int width,height,imageWidth,imageHeight,total;
        private Point last;
        private readonly bool textured;
        private long timestamp;
        private double vx,vy;
        private int travel,quietMs;
        internal Tracker(Snapshot first,FrameRegion area)
        {
            var r=area.Map(first.Width,first.Height);
            width=r.Width;height=r.Height;
            imageWidth=first.Width;imageHeight=first.Height;
            last=r.Location;
            timestamp=first.Timestamp;
            var probes=new List<Probe>(144);
            for(int y=0;y<12;y++)
            for(int x=0;x<12;x++)
            {
                int offset=Map(y,height)*imageWidth+Map(x,width);
                int weight=x is >=2 and <=9 && y is >=2 and <=9?3:1;
                probes.Add(new(offset,first.Pixels[r.Y*imageWidth+r.X+offset],weight));
                total+=weight;
            }
            patch=[..probes.OrderByDescending(v=>v.Weight).ThenBy(v=>v.Offset*37%97)];
            bool Contrast(int shift)=>patch.Max(p=>p.Pixel>>shift&255)-patch.Min(p=>p.Pixel>>shift&255)>=35;
            textured=width>=10 && height>=10 && (Contrast(0)||Contrast(8)||Contrast(16));
        }
        private static int Map(int v,int size)=>(2*v+1)*size/24;
        private int Loss(int[] pixels,int at,int limit)
        {
            int cost=0;
            foreach(var p in patch)
            {
                int a=p.Pixel,b=pixels[at+p.Offset];
                int error=Math.Abs((a&255)-(b&255))+Math.Abs((a>>8&255)-(b>>8&255))+Math.Abs((a>>16&255)-(b>>16&255));
                // An edge can cross a platform or a title without changing the
                // tracked subject. A robust, center-weighted RGB loss limits it.
                cost+=Math.Min(error,215)*p.Weight;
                if(cost>limit)return cost;
            }
            return cost;
        }

        internal Track Locate(Snapshot frame)
        {
            if(!textured||frame.Width!=imageWidth||frame.Height!=imageHeight)return new(false,0,0,0,0);
            int dt=(int)Math.Max(0,System.Diagnostics.Stopwatch.GetElapsedTime(timestamp,frame.Timestamp).TotalMilliseconds);
            int radius=Math.Clamp(imageWidth/12,20,92);
            int left=Math.Max(0,last.X-radius),right=Math.Min(imageWidth-width,last.X+radius);
            int top=Math.Max(0,last.Y-radius),bottom=Math.Min(imageHeight-height,last.Y+radius);
            int exclusion=Math.Max(4,Math.Min(width,height)/3);
            int cost=Loss(frame.Pixels,last.Y*imageWidth+last.X,int.MaxValue);
            int unit=total*765,slack=unit/21;
            Point hit=last;
            int size=(right-left+1)*(bottom-top+1);
            var costs=System.Buffers.ArrayPool<int>.Shared.Rent(size);
            double margin;
            try
            {
                int k=0;
                for(int y=top;y<=bottom;y++)
                for(int x=left;x<=right;x++)
                {
                    int c=Loss(frame.Pixels,y*imageWidth+x,cost+slack);
                    costs[k++]=c;
                    if(c<cost){cost=c;hit=new(x,y);}
                }
                // Compute ambiguity relative to the final best position, not
                // earlier provisional hits in the raster scan.
                int second=cost+slack;
                k=0;
                for(int y=top;y<=bottom;y++)
                for(int x=left;x<=right;x++,k++)
                    if(Math.Abs(x-hit.X)+Math.Abs(y-hit.Y)>=exclusion)second=Math.Min(second,costs[k]);
                margin=Math.Round((second-cost)/(double)unit,4);
            }
            finally{System.Buffers.ArrayPool<int>.Shared.Return(costs);}
            double score=Math.Round(1-cost/(double)unit,4);
            // A partly occluded target must be much more distinctive.
            bool found=score>=.91 && margin>=.013 || score>=.90 && margin>=.036;
            int dx=hit.X-last.X,dy=hit.Y-last.Y;
            if(!found)
            {
                travel=0;vx=vy=0;
                return new(false,0,0,score,margin);
            }
            if(dt is >=8 and <=400 && Math.Abs(dx)+Math.Abs(dy)>=2)
            {
                quietMs=0;
                double x=1000d*dx/imageWidth/dt,y=1000d*dy/imageHeight/dt;
                if(x*vx+y*vy<=0 || Math.Abs(x*vy-y*vx)>.55*(x*vx+y*vy))
                { travel=1;vx=x;vy=y; }
                else {travel++;vx=.60*vx+.40*x;vy=.60*vy+.40*y;}
            }
            else if((quietMs+=dt)>=90 || dt==0){travel=0;vx=vy=0;}
            last=hit;timestamp=frame.Timestamp;
            return new(true,(hit.X+width/2d)/imageWidth,(hit.Y+height/2d)/imageHeight,score,margin,
                dx,dy,dt,Math.Round(vx,5),Math.Round(vy,5),travel);
        }
    }
}
