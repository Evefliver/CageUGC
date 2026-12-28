using Microsoft.ML.OnnxRuntime;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;

namespace CageUGC;

// CPU-only PP-OCRv5. Detection and text recognition run locally with one shared
// pair of sessions. Narrow known labels bypass the detector completely.
internal static class LocalOcr
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory,"OcrModels");
    private static string FileFor(string role) => Path.Combine(Root,$"ch_PP-OCRv5_{role}_mobile.onnx");
    internal static bool Available => File.Exists(FileFor("rec")) && File.Exists(FileFor("det"));
    private static InferenceSession? recognition,detection;
    private static string[]? dictionary;
    private static readonly Timer Idle = new(_=>
    {
        if(!Gate.Wait(0))return;
        try { recognition?.Dispose(); detection?.Dispose(); recognition=detection=null; dictionary=null; }
        finally { Gate.Release(); }
    });
    internal sealed record Word(string Text,double Confidence);
    internal sealed record Result(VisualText.Row Row,double Confidence);
    private static InferenceSession Session(string role)
    {
        if (role=="rec" && recognition!=null)return recognition;
        if (role=="det" && detection!=null)return detection;
        var path=FileFor(role);
        var bytes=File.ReadAllBytes(path);
        var hash=Convert.ToHexString(SHA256.HashData(bytes));
        if(hash!=(role=="rec" ? "5825FC7EBF84AE7A412BE049820B4D86D77620F204A041697B0494669B1742C5"
                              : "4D97C44A20D30A81AAD087D6A396B08F786C4635742AFC391F6621F5C6AE78AE"))
            throw new CageException("CG307","本地识别模型与发行包不一致。");
        OrtEnv.Instance().DisableTelemetryEvents();
        using var options = new SessionOptions
        {
            IntraOpNumThreads=Math.Min(Environment.ProcessorCount,3),InterOpNumThreads=1,
            ExecutionMode=ExecutionMode.ORT_SEQUENTIAL, GraphOptimizationLevel=GraphOptimizationLevel.ORT_ENABLE_ALL,
            LogSeverityLevel=OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR, EnableMemoryPattern=false
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning","0");
        var session=new InferenceSession(bytes,options);
        if (role=="det") return detection=session;
        if(!session.ModelMetadata.CustomMetadataMap.TryGetValue("character",out string? chars))
        {
            session.Dispose();
            throw new CageException("CG307","本地模型缺少文字表。");
        }
        dictionary=["",..chars.Split('\n')," "];
        return recognition=session;
    }

    private static async Task<T> Use<T>(Func<T> work,CancellationToken stop)
    {
        await Gate.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            Idle.Change(Timeout.Infinite, Timeout.Infinite);
            using var measured=new OperationTiming.Measurement(OperationTiming.Phase.Recognition);
            return await Task.Run(work,stop).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or DllNotFoundException or BadImageFormatException or
            TypeInitializationException or IOException or EntryPointNotFoundException)
        {
            stop.ThrowIfCancellationRequested();
            throw new CageException("CG307","本地中文识别组件不可用，请检查发行包和运行库。",ex);
        }
        finally { Idle.Change(90000,Timeout.Infinite);Gate.Release(); }
    }

    internal static async Task Warm(CancellationToken stop)
    {
        if(!Available)return;
        try { await Use(()=>{Session("rec");Session("det");return true;},stop); }
        catch(Exception ex) when(ex is CageException or OperationCanceledException) { }
    }

    private static unsafe OrtValue Tensor(Bitmap image, Rectangle crop, int w, int h, int contentWidth,bool detector)
    {
        using var line=new Bitmap(contentWidth,h,PixelFormat.Format32bppRgb);
        using (var draw=Graphics.FromImage(line))
        using (var extent=new ImageAttributes())
        {
            extent.SetWrapMode(WrapMode.TileFlipXY);
            draw.InterpolationMode = InterpolationMode.HighQualityBicubic;
            draw.PixelOffsetMode = PixelOffsetMode.Half;
            draw.DrawImage(image,new Rectangle(0,0,contentWidth,h),crop.X,crop.Y,crop.Width,crop.Height,GraphicsUnit.Pixel,extent);
        }
        int size=w*h;
        var data=new float[3*size];
        var bits=line.LockBits(new Rectangle(0,0,contentWidth,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        try
        {
            for(int y=0;y<h;y++)
            {
                byte* row=(byte*)bits.Scan0+y*bits.Stride;
                for(int x=0;x<contentWidth;x++)
                {
                    int i=y*w+x;
                    float b=row[x*4]/255f, g=row[x*4+1]/255f, r=row[x*4+2]/255f;
                    data[i]=detector?(b-.485f)/.229f:b*2-1;
                    data[i+size]=detector?(g-.456f)/.224f:g*2-1;
                    data[i+size*2]=detector?(r-.406f)/.225f:r*2-1;
                }
            }
        }
        finally {line.UnlockBits(bits);}
        return OrtValue.CreateTensorValueFromMemory(data,[1,3,h,w]);
    }

    private static Word Recognize(Bitmap image, Rectangle rect,CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var session=Session("rec");
        int width=Math.Clamp((int)Math.Ceiling(48d*rect.Width/rect.Height),12,1024);
        int padded=Math.Max(64,(width+15)/16*16);
        using var input=Tensor(image,rect,padded,48,width,false);
        using var options=new RunOptions();
        using var registered=stop.Register(()=>options.Terminate=true);
        using var results=session.Run(options,session.InputNames,[input],session.OutputNames);
        var output=results.First();
        var dims=output.GetTensorTypeAndShape().Shape;
        int stride=(int)dims[^1];
        if(stride!=dictionary!.Length && stride!=dictionary.Length-1)
            throw new CageException("CG307",$"中文识别维度错误 {stride}/{dictionary.Length}。");
        ReadOnlySpan<float> data=output.GetTensorDataAsSpan<float>();
        var builder=new StringBuilder();
        double score=0;
        int prior=-1,count=0;
        for(int i=0;i<data.Length;i+=stride)
        {
            int index=0;
            float best=data[i];
            for(int j=1;j<stride;j++)if(data[i+j]>best){ index=j;best=data[i+j]; }
            if(index!=prior && index>0)
            {
                builder.Append(dictionary[index]);
                score+=best;
                count++;
            }
            prior=index;
        }
        return new(builder.ToString().Trim(),count==0?0:Math.Round(score/count,4));
    }

    internal static Task<Word> Line(Bitmap image, Rectangle rect, CancellationToken stop) =>
        Use(()=>Recognize(image,rect,stop),stop);
    internal static Task<Result[]> Read(Bitmap image,FrameRegion? region,CancellationToken stop,int zoom=2,int limit=72,bool refine=false) =>
        Use(()=>RecognizeRows(image,region,zoom,limit,stop,refine),stop);

    private static Result[] RecognizeRows(Bitmap image, FrameRegion? region, int zoom, int limit, CancellationToken stop,bool refine)
    {
        var roi=region?.Map(image.Width,image.Height)??new Rectangle(Point.Empty,image.Size);
        bool strip=roi.Width>=540 && roi.Height<=110 && roi.Width>roi.Height*7;
        if(zoom==0)zoom=AutoScale(roi);
        if (refine && strip && TabLabels(image,roi) is { Count:>=2 } tabs)
        {
            var labels=new List<Result>();
            foreach(var box in tabs.Take(limit))
            {
                var word=Recognize(image,box,stop);
                if(word.Confidence<.92)
                {
                    var rect=Rectangle.Intersect(roi,Rectangle.Inflate(box,2,1));
                    using var tile=VisualText.Scale(image,rect,3,false);
                    var alt=Recognize(tile,new Rectangle(Point.Empty,tile.Size),stop);
                    if(alt.Text.Length>=word.Text.Length && alt.Confidence>word.Confidence)word=alt;
                }
                if(word.Confidence>=.55 && word.Text.Length>0)
                    labels.Add(new(new(word.Text,box.X/(double)image.Width,box.Y/(double)image.Height,
                        box.Width/(double)image.Width,box.Height/(double)image.Height),word.Confidence));
            }
            if(labels.Count>0)return [..labels];
        }
        if (refine && strip && roi.Width*zoom>1500)
        {
            // Long menus need their own detector scale. Process overlapping
            // bands, partition by centers, and suppress duplicate detections.
            int preferred=Math.Min(zoom,roi.Height>43?1:2);
            int part=roi.Height>43?790:435;
            int padding=Math.Min(185,Math.Max(95,roi.Height*3));
            var results=new List<Result>();
            for(int x=roi.Left;x<roi.Right && results.Count<limit;x+=part)
            {
                int left=Math.Max(x-padding,roi.Left),right=Math.Min(roi.Right,x+part+padding);
                Rectangle band=Rectangle.FromLTRB(left,roi.Top,right,roi.Bottom);
                var batch=DetectRows(image,band,preferred,limit-results.Count,stop,refine);
                foreach(var word in batch)
                {
                    double cx=word.Row.Cx*image.Width;
                    if(cx<x || cx>=x+part)continue;
                    if(results.Any(v=>Math.Abs(v.Row.Cx-word.Row.Cx)<.4*Math.Min(v.Row.W,word.Row.W) &&
                        Math.Abs(v.Row.Cy-word.Row.Cy)<.4*Math.Min(v.Row.H,word.Row.H)))continue;
                    results.Add(word);
                }
            }
            return [..results];
        }
        return DetectRows(image,roi,zoom,limit,stop,refine);
    }

    // A row of tabs has repeated icon / caption / smaller close-glyph groups.
    // Segment using the real column gaps before recognition. Never strip a
    // trailing X from ordinary text or from the typed value of an input field.
    internal static List<Rectangle> TabLabels(Bitmap image,Rectangle strip)
    {
        var groups=new List<Rectangle>();
        var labels=new List<Rectangle>();
        int h=strip.Height;
        if(h<18||h>110||strip.Width<h*7)return labels;
        int gap=Math.Max(3,(int)Math.Round(h*.12));
        int start=-1,last=-1,top=strip.Bottom,bottom=-1;
        int low=strip.Top+(int)(h*.17),high=strip.Top+(int)(h*.75);
        int light=0;
        void Flush()
        {
            if(start<0)return;
            if(bottom-top>=2 && last-start>=2)groups.Add(Rectangle.FromLTRB(start,top,last+1,bottom+1));
            start=-1;top=strip.Bottom;bottom=-1;
        }
        for(int x=strip.Left;x<strip.Right;x++)
        {
            bool ink=false;
            for(int y=low;y<=high;y++)
            {
                if(SceneMotion.Luma(image.GetPixel(x,y).ToArgb())<103)continue;
                light++;ink=true;top=Math.Min(y,top);bottom=Math.Max(y,bottom);
            }
            if(ink)
            {
                if(start<0)start=x;
                last=x;
            }
            else if(x-last>=gap) Flush();
        }
        Flush();
        if(light>strip.Width*(high-low+1)*.6)return [];
        for(int i=1;i<groups.Count-1;i++)
        {
            var a=groups[i-1];var b=groups[i];var c=groups[i+1];
            if(a.Width<h*.22||a.Width>h*.62||c.Width<h*.09||c.Width>h*.28||b.Width<h*.70||
                b.Height<h*.16 || b.Height>h*.54 || b.Left-a.Right>h*.50 || c.Left-b.Right>h*.5 ||
                c.Height>=a.Height || Math.Abs(b.Top+b.Bottom-c.Top-c.Bottom)>h*.40)continue;
            int pad=Math.Max(2,b.Height/4);
            labels.Add(Rectangle.Intersect(strip,Rectangle.Inflate(b,pad,pad)));
            i++;
        }
        return labels;
    }

    private static Result[] DetectRows(Bitmap image,Rectangle roi,int zoom,int limit,CancellationToken stop,bool refine)
    {
        stop.ThrowIfCancellationRequested();
        var session=Session("det");
        double factor=Math.Min(Math.Clamp(zoom,1,6),1280d/Math.Max(roi.Width,roi.Height));
        int w=32*Math.Max(1,(int)Math.Round(roi.Width*factor/32)),h=32*Math.Max(1,(int)Math.Round(roi.Height*factor/32));
        using var input=Tensor(image,roi,w,h,w,true);
        using var options=new RunOptions();
        using var registered=stop.Register(()=>options.Terminate=true);
        using var results=session.Run(options,session.InputNames,[input],session.OutputNames);
        var result=results.First();
        var dims=result.GetTensorTypeAndShape().Shape;
        w=(int)dims[^1];h=(int)dims[^2];
        var boxes=Regions(result.GetTensorDataAsSpan<float>(),w,h,roi);
        var output=new List<Result>();
        int retries=Math.Min(limit,18);
        foreach(var raw in boxes.Take(limit))
        {
            stop.ThrowIfCancellationRequested();
            Rectangle box=refine?IsolateLabel(image,raw):raw;
            var word=Recognize(image,box,stop);
            if(refine && retries>0 && box.Height<24 && box.Width>=14 && word.Confidence<.965)
            {
                // Re-sample the original pixels with a little context. Never
                // invent a word from a dictionary or a requested target.
                var padded=Rectangle.Intersect(roi,Rectangle.Inflate(box,2,Math.Max(1,box.Height/10)));
                using var detail=VisualText.Scale(image,padded,3,false,1536);
                var retry=Recognize(detail,new Rectangle(Point.Empty,detail.Size),stop);
                if(retry.Text.Length>=word.Text.Length && retry.Confidence>word.Confidence+.003)word=retry;
                retries--;
            }
            if(word.Confidence<.45 || word.Text.Length==0)continue;
            output.Add(new(new VisualText.Row(word.Text,box.Left/(double)image.Width,box.Top/(double)image.Height,
                box.Width/(double)image.Width,box.Height/(double)image.Height),word.Confidence));
        }
        return [..output];
    }

    // UI glyphs are often only 7 to 10 native pixels high. A narrow
    // toolbar needs extra sampling even when it spans the entire window.
    internal static int AutoScale(Rectangle area)
    {
        int longEdge=Math.Max(area.Width,area.Height);
        if (area.Height<=110 && area.Width>=area.Height*7) return area.Height>43?2:3;
        if (longEdge<=275)return 3;
        return longEdge<=480?2:1;
    }

    // In a compact tab the icon and close button can be merged into
    // the same detection. Split off isolated marks only when the gap
    // is large compared with the label height and background is flat.
    private static Rectangle IsolateLabel(Bitmap image,Rectangle box)
    {
        if(box.Height>55 || box.Height<7 || box.Width<box.Height*2.4 || box.Width>490)return box;
        int top=box.Top,bottom=box.Bottom-1;
        int L(int x,int y)=>SceneMotion.Luma(image.GetPixel(x,y).ToArgb());
        var background=new int[box.Width*2];
        for(int i=0;i<box.Width;i++){background[2*i]=L(i+box.Left,top);background[2*i+1]=L(i+box.Left,bottom);}
        Array.Sort(background);
        if(background[background.Length*4/5]-background[background.Length/5]>24)return box;
        int bg=background[background.Length/2];
        if(bg>135)return box;
        int first=-1,end=-1,bestStart=0,bestEnd=-1;
        void Segment()
        {
            if(end-first>bestEnd-bestStart) {bestStart=first;bestEnd=end;}
        }
        for(int x=box.Left;x<box.Right;x++)
        {
            bool ink=false;
            for(int y=top;y<=bottom;y++)
            {
                if(Math.Abs(L(x,y)-bg)<47)continue;
                ink=true;break;
            }
            if(!ink)continue;
            if(first<0) first=x;
            else if(x-end>Math.Max(3,(int)Math.Round(box.Height*.23))) {Segment();first=x;}
            end=x;
        }
        if(first<0)return box;
        Segment();
        if (bestEnd-bestStart<box.Height*1.45 || bestEnd-bestStart<box.Width*.42 ||
            bestStart<=box.Left+2 && bestEnd>=box.Right-3) return box;
        return Rectangle.FromLTRB(Math.Max(box.Left,bestStart-2),top,Math.Min(box.Right,bestEnd+3),bottom+1);
    }

    internal static List<Rectangle> Regions(ReadOnlySpan<float> heat,int width,int height, Rectangle roi)
    {
        int size=checked(width*height);
        if (size>4_000_000 || heat.Length!=size) throw new CageException("CG307","文字检测输出大小异常。");
        var seen=new bool[size];
        var wave=new int[size];
        var boxes=new List<Rectangle>();
        for(int i=0;i<size;i++)
        {
            if(seen[i] || heat[i]<.30f)continue;
            wave[0]=i;
            int count=1,x1=width,x2=0,y1=height,y2=0;
            seen[i]=true;
            double sum=0;
            for(int j=0;j<count;j++)
            {
                int pos=wave[j],y=pos/width,x=pos%width;
                x1=Math.Min(x,x1);x2=Math.Max(x,x2);
                y1=Math.Min(y,y1);y2=Math.Max(y,y2);
                sum+=heat[pos];
                for(int v=Math.Max(0,y-1);v<=Math.Min(height-1,y+1);v++)
                for(int u=Math.Max(0,x-1);u<=Math.Min(width-1,x+1);u++)
                {
                    int next=v*width+u;
                    if(!seen[next] && heat[next]>=.30f)
                    {
                        seen[next]=true;
                        wave[count++]=next;
                    }
                }
            }
            int w=x2-x1+1,h=y2-y1+1;
            if(count<9 || sum/count<.50 || count<.25*w*h || h<2 || w<3)continue;
            int border=Math.Max(2,(int)Math.Round(1.68*w*h/(2*(w+h))));
            int X(int x)=>(int)Math.Round(roi.Left+x*roi.Width/(double)width);
            int Y(int y)=>(int)Math.Round(roi.Top+y*roi.Height/(double)height);
            var rect=Rectangle.Intersect(roi,Rectangle.FromLTRB(X(x1-border-1),Y(y1-border),X(x2+2+border),Y(y2+1+border)));
            if (rect.Width>=4 && rect.Height>=4)boxes.Add(rect);
        }
        return [..boxes.OrderBy(b=>b.Top/6).ThenBy(b=>b.X)];
    }
}
