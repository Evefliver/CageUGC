using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CageUGC;

// Pure visual analysis of the editor canvas. IDs are scoped to a measured
// layout revision; never persist an ID as the identity of a game entity.
internal static class NodeCanvas
{
    internal sealed record Port(string Id,string Side,int X,int Y,bool Filled,string Color);
    internal sealed record Node(string Id,Rectangle Header,int Bottom,Port[] Ports)
    {
        internal int TitleX => Header.X+Header.Width/2;
        internal int TitleY => Header.Y+Header.Height/2;
        internal Rectangle Bounds => Rectangle.FromLTRB(Header.Left,Header.Top,Header.Right,Bottom);
    }
    internal sealed record Layout(string Revision,int Width,int Height,Node[] Nodes)
    {
        internal Node Get(string key) => Nodes.SingleOrDefault(n=>n.Id==key)??throw QxScene.Invalid("节点不在当前画布内。");
        internal (Node Node,Port Port) Pin(string key)
        {
            var node=Get(key.Split('.')[0]);
            var pin=node.Ports.SingleOrDefault(p=>p.Id==key)??throw QxScene.Invalid("找不到端口，请重新 inspect。");
            return (node,pin);
        }
        internal double[] Point(int x,int y)=>[x/(double)Width,y/(double)Height];
        internal int Scale => Nodes.Length==0?0:(int)Math.Round(Nodes.Select(n=>n.Header.Height).Order().ElementAt(Nodes.Length/2)*2.5);
    }
    internal sealed record Move(string Id, double[] From,double[] To,Rectangle Bounds);

    private static int Max(int c)=>Math.Max(c&255,Math.Max(c>>8&255,c>>16&255));
    private static int Min(int c)=>Math.Min(c&255,Math.Min(c>>8&255,c>>16&255));
    private static bool Colored(int c,bool trim)
    {
        if(Max(c)<100 || Max(c)-Min(c)<51)return false;
        int r=c>>16&255,g=c>>8&255,b=c&255;
        // Exclude the editor's narrow gold selection stroke. Its hue is
        // close enough to lime titles to form a single tall outline at 100%.
        return !trim || !(r>=224 && g is >=160 and <=226 && r-g is >=24 and <=95 && g-b>=66);
    }
    private static bool Close(int a,int b,int tolerance) =>
        Math.Abs((a&255)-(b&255))<=tolerance && Math.Abs((a>>8&255)-(b>>8&255))<=tolerance &&
        Math.Abs((a>>16&255)-(b>>16&255))<=tolerance;

    private static bool SameHue(int a,int b)
    {
        int dr=(a>>16&255)-(b>>16&255), dg=(a>>8&255)-(b>>8&255), db=(a&255)-(b&255);
        return Math.Max(dr,Math.Max(dg,db))-Math.Min(dr,Math.Min(dg,db))<=99;
    }

    internal static unsafe Layout Read(Bitmap frame, FrameRegion? region=null)
    {
        int width=frame.Width,height=frame.Height;
        var area=region?.Map(width,height) ?? new Rectangle(1,(int)(height*.112),width-2,(int)(height*.823));
        if(width<160 || height<120 || (long)width*height>10_000_000 || area.Width<60 || area.Height<30)
            throw QxScene.Invalid("画布区域太小或画面超过 1000 万像素。");
        var pixels=new int[width*height];
        var bits=frame.LockBits(new Rectangle(Point.Empty,frame.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try
        {
            for(int y=0;y<height;y++)
                new ReadOnlySpan<int>((byte*)bits.Scan0+y*bits.Stride,width).CopyTo(pixels.AsSpan(y*width));
        }
        finally {frame.UnlockBits(bits);}
        var used=new bool[pixels.Length];
        int[] queue=new int[pixels.Length];
        var headers=new List<Rectangle>();
        for(int pass=0;pass<2;pass++)
        {
        if(pass==1)Array.Clear(used);
        bool trim=pass==1;
        for(int y=area.Top;y<area.Bottom;y++)
        for(int x=area.Left;x<area.Right;x++)
        {
            int at=y*width+x;
            if(used[at] || !Colored(pixels[at],trim)) continue;
            int left=x,right=x,bottom=y,count=1;
            queue[0]=at;
            used[at]=true;
            for(int i=0;i<count;i++)
            {
                int p=queue[i], u=p%width, v=p/width;
                left=Math.Min(left,u); right=Math.Max(right,u); bottom=Math.Max(bottom,v);
                void Visit(int next)
                {
                    if (!used[next] && Colored(pixels[next],trim) && Close(pixels[next],pixels[p],45) && (trim || SameHue(pixels[next],pixels[at])))
                    {
                        used[next]=true;
                        queue[count++]=next;
                    }
                }
                if(u>area.Left)Visit(p-1);
                if(u+1<area.Right)Visit(p+1);
                if(v>area.Top)Visit(p-width);
                if(v+1<area.Bottom)Visit(p+width);
            }
            var r=Rectangle.FromLTRB(left,y,right+1,bottom+1);
            if(r.Width<46 || r.Height is < 12 or > 108 || r.Width<2.55*r.Height || r.Width>19*r.Height ||
                count<.52*r.Width*r.Height || r.Bottom+r.Height>area.Bottom ||
                r.Left<=area.Left+1 || r.Right>=area.Right-1) continue;
            // A genuine node has dark side rails under the title bar.
            int rail=0;
            for (int j=2;j<r.Height;j+=2)
            {
                int a=pixels[(r.Bottom+j)*width+r.Left+4],b=pixels[(r.Bottom+j)*width+r.Right-5];
                if (Max(a)<122 && Max(b)<122 && (Math.Abs(SceneMotion.Luma(a)-SceneMotion.Luma(b))<32 ||
                    Max(a)-Min(a)<32 && Max(b)-Min(b)<32))rail++;
            }
            if(rail>=r.Height*.29 && headers.Count<120 && !headers.Any(n=>n.IntersectsWith(r)))headers.Add(r);
        }
        }

        var nodes=new List<Node>();
        foreach (var r in headers.OrderBy(r=>r.Top/10).ThenBy(r=>r.Left))
        {
            double unit=r.Height/40d;
            string id="n"+(nodes.Count+1);
            int atLeft=r.Left+(int)Math.Round(5*unit),atRight=r.Right-(int)Math.Round(5*unit);
            int row=(r.Bottom+Math.Max(2,r.Height/5))*width;
            int baseline=pixels[row+atLeft], second=pixels[row+atRight];
            int end=Math.Min(area.Bottom,r.Bottom+14*r.Height);
            int bottom=end, different=0;
            for(int y=r.Bottom+r.Height;y<end;y++)
            {
                int offset=y*width;
                bool same=Close(pixels[offset+atLeft],baseline,8) || Close(pixels[offset+atRight],second,8);
                if(same)different=0;else different++;
                if(different>=Math.Max(4,r.Height/6)){bottom=y-different+1;break;}
            }
            foreach(var next in headers)
                if(next.Top>r.Bottom && next.Left<r.Right && next.Right>r.Left)bottom=Math.Min(bottom,next.Top);

            var pins=new List<Port>();
            foreach(bool left in new[]{true,false})
            {
                int cx=left?r.Left+(int)Math.Round(r.Height*.50):r.Right-(int)Math.Round(r.Height*.49);
                int radius=Math.Max(3,(int)Math.Round(r.Height*.23));
                int start=-1, index=0;
                bool Ink(int color) => Max(color)>=129 && (Min(color)>94 || Max(color)-Min(color)>52);
                for(int y=r.Bottom+r.Height/4;y<=bottom;y++)
                {
                    int light=0;
                    if(y<bottom)
                        for(int x=cx-radius;x<=cx+radius;x++)if(Ink(pixels[y*width+x]))light++;
                    if(light>=Math.Max(1,r.Height/19))
                    {
                        if(start<0)start=y;
                        continue;
                    }
                    if (start<0)continue;
                    int length=y-start,cy=(y+start-1)/2;
                    // A mouse pointer over a filled port can extend the run
                    // with a thin white tail. Require a broad core on both sides.
                    if (length>.6*r.Height)
                    {
                        int denseStart=-1, longest=0;
                        for(int line=start;line<=y;line++)
                        {
                            int leftInk=0,rightInk=0;
                            if(line<y)
                            for(int off=1;off<=radius;off++)
                            {
                                if(Ink(pixels[line*width+cx-off]))leftInk++;
                                if(Ink(pixels[line*width+cx+off]))rightInk++;
                            }
                            if (leftInk>=radius*.5 && rightInk>=radius*.45)
                            {
                                if(denseStart<0)denseStart=line;
                            }
                            else if(denseStart>=0)
                            {
                                if(line-denseStart>longest)
                                {
                                    cy=(denseStart+line-1)/2;
                                    longest=line-denseStart;
                                }
                                denseStart=-1;
                            }
                        }
                        length=longest;
                    }
                    start=-1;
                    if(length<.22*r.Height || length>.6*r.Height)continue;
                    int lit=0, sampled=0,peak=0;
                    int inner=Math.Max(1,r.Height/12);
                    for(int v=cy-inner;v<=cy+inner;v++)
                    for(int u=cx-inner;u<=cx+inner;u++)
                    {
                        int color=pixels[v*width+u];
                        if(Ink(color))lit++;
                        if(Max(color)>Max(peak))peak=color;
                        sampled++;
                    }
                    for(int u=cx-radius;u<=cx+radius;u++)
                        if(Max(pixels[cy*width+u])>Max(peak))peak=pixels[cy*width+u];
                    string side=left?"in":"out";
                    pins.Add(new($"{id}.{side}{++index}",side,cx,cy,lit*2>sampled,$"#{peak&0xffffff:X6}"));
                }
            }
            if(pins.Count>0)nodes.Add(new(id,r,Math.Max(r.Bottom+r.Height,bottom),pins.ToArray()));
        }
        // Bind IDs to the actual title ink, so a different tab with the same
        // layout cannot silently inherit a previous inspection's targets.
        string HeaderStamp(Node node)
        {
            var r=node.Header;
            int pad=Math.Max(2,r.Height/6);
            var signature=new byte[(r.Width-2*pad)*(r.Height-2*pad)];
            int i=0;
            for(int y=r.Y+pad;y<r.Bottom-pad;y++)
            for(int x=r.X+pad;x<r.Right-pad;x++)
                signature[i++]=(byte)(SceneMotion.Luma(pixels[y*width+x])/24);
            return Convert.ToHexString(SHA256.HashData(signature))[..12];
        }
        string revision=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{width},{height},{area.X},{area.Y},{area.Width},{area.Height}|"+string.Join("|",nodes.Select(n=>$"{n.Id},{HeaderStamp(n)},{n.Header.X},{n.Header.Y},{n.Header.Width},{n.Header.Height},"+
            string.Join('/',n.Ports.Select(p=>$"{p.X}:{p.Y}:{p.Filled}")))))))[..16];
        return new(revision,width,height,[..nodes]);
    }

    internal static Move[] Arrange(Layout layout,FrameRegion region,string[] ids,int columns,int gap)
    {
        if(ids.Length is <1 or >24 || ids.Distinct().Count()!=ids.Length || columns is <1 or >12 || gap is <8 or >180)
            throw QxScene.Invalid("排列需要 1–24 个不重复的节点、1–12 列和 8–180 px 间距。");
        var chosen=ids.Select(layout.Get).ToArray();
        var zone=region.Map(layout.Width,layout.Height);
        int cellW=chosen.Max(n=>n.Bounds.Width)+gap, cellH=chosen.Max(n=>n.Bounds.Height)+gap;
        List<Move> plan=[];
        for(int i=0;i<ids.Length;i++)
        {
            var n=chosen[i];
            var dest=new Rectangle(zone.Left+gap/2+i%columns*cellW,zone.Top+gap/2+i/columns*cellH,
                n.Bounds.Width,n.Bounds.Height);
            if (!zone.Contains(dest) || layout.Nodes.Any(other=> !ids.Contains(other.Id) && other.Bounds.IntersectsWith(dest)))
                throw QxScene.Invalid("空间不足或会遮挡其他节点，请缩小画布或改选空白区域。");
            plan.Add(new(n.Id,layout.Point(n.TitleX,n.TitleY),
                layout.Point(dest.X+n.Header.Width/2,dest.Y+n.Header.Height/2),dest));
        }
        return [..plan];
    }

    // Crossing a third card can make A→B and B→C look like A→C. Require
    // an uninterrupted path between the source and destination for pairing.
    internal static bool WireObscured(Layout layout,Node source,Port output,Node dest,Port input)
    {
        double x1=source.Header.Right,x2=dest.Header.Left;
        if(x2<=x1+5)return true;
        foreach(var other in layout.Nodes)
        {
            if(other==source || other==dest || other.Bounds.Right<=x1 || other.Bounds.Left>=x2 ||
                other.Bounds.Bottom<Math.Min(output.Y,input.Y)||other.Bounds.Top>Math.Max(output.Y,input.Y))continue;
            var rect=other.Bounds;
            rect.Inflate(-2,-2);
            for(int i=1;i<80;i++)
            {
                double t=i/80d,s=1-t;
                int x=(int)Math.Round(x1+(x2-x1)*(1.5*t-1.5*t*t+t*t*t));
                int y=(int)Math.Round(output.Y*s*s*(s+3*t)+input.Y*t*t*(3*s+t));
                if(rect.Contains(x,y))return true;
            }
        }
        return false;
    }

    // Measure contrast around a family of candidate cubic curves. A readback is
    // evidence of a visible wire; exported graph data remains authoritative.
    internal static double WireScore(Bitmap bitmap,Node source,Port output,Node dest,Port input)
    {
        if (output.Side!="out" || input.Side!="in" || input.X-output.X<12) return 0;
        double x1=source.Header.Right, x2=dest.Header.Left;
        if(x2<=x1+5)return 0;
        double best=0;
        foreach(var d in new[]{(x2-x1)*.4,(x2-x1)*.6,(x2-x1)*.85,Math.Abs(input.Y-output.Y)*.4,36,65,95})
        {
            int lit=0, tested=0;
            for(int i=1;i<40;i++)
            {
                double t=i/40d, s=1-t;
                int x=(int)Math.Round(x1*s*s*s+3*(x1+d)*s*s*t+3*(x2-d)*s*t*t+x2*t*t*t);
                int y=(int)Math.Round(output.Y*s*s*(s+3*t)+input.Y*t*t*(3*s+t));
                if(x<x1 || x>=x2 || y<7 || y>=bitmap.Height-7) continue;
                tested++;
                int background=Math.Min(SceneMotion.Luma(bitmap.GetPixel(x,y-6).ToArgb()),SceneMotion.Luma(bitmap.GetPixel(x,y+6).ToArgb()));
                if(Enumerable.Range(-3,7).Any(dy=>SceneMotion.Luma(bitmap.GetPixel(x,y+dy).ToArgb())>background+21))lit++;
            }
            if(tested>14)best=Math.Max(best,lit/(double)tested);
        }
        return Math.Round(best,3);
    }
}
