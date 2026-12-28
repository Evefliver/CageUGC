using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using CageUGC;
using Snapshot = CageUGC.DesktopFrames.Snapshot;

internal static partial class StudioTests
{
    private static async Task Perception(Action<bool,string> check, Action<Action,string,string> reject)
    {
        var rect = new Rectangle(0,0,400,240);
        Snapshot Frame(int[] pixels) => new("A", Stopwatch.GetTimestamp(), (IntPtr)22,3,"fixture",rect,
            true,false,false,rect.Width,rect.Height,pixels);
        var random = new Random(989);
        int[] source = Enumerable.Range(0,rect.Width*rect.Height).Select(_=>random.Next(20,231)*0x10101).ToArray();
        int[] shifted = new int[source.Length];
        for (int y=0;y<rect.Height-4;y++)
            Array.Copy(source,y*400,shifted,(y+4)*400+6,394);
        var a = Frame(source);
        var b = Frame(shifted);
        var blank = Frame(new int[source.Length]);
        check(SceneMotion.Compare(a,a,SceneMotion.Center).Kind=="still","stationary textured scene");
        check(SceneMotion.Compare(a,b,SceneMotion.Center) is {Kind:"pan",Dx:6,Dy:4}, "known camera translation");
        check(SceneMotion.Compare(blank,blank,SceneMotion.Center).Kind=="uncertain","featureless scene cannot indicate a stall");
        check(new FrameRegion(.2,.1,.1,.1).Map(400,240).Width==40, "crop rounded at exact integral edge");
        var tracker = new SceneMotion.Tracker(a,new(.2,.25,.1,.1));
        var found = tracker.Locate(b);
        check(found.Found && Math.Abs(found.X-.265)<.003 && Math.Abs(found.Y-.317)<.005, "patch follows translation");
        check(!tracker.Locate(blank).Found, "lost patch has no valid coordinate");
        check(!new SceneMotion.Tracker(blank,SceneMotion.Center).Locate(blank).Found, "ambiguous flat target refused");
        check(SceneReaction.ColorFraction(blank,SceneMotion.Center,0,0)==1, "color coverage");
        var sample=new SceneMotion.Track(true,.35,.6,.97,.04,5,0,50,.2,0,3);
        var area=new FrameRegion(.38,.58,.04,.04);
        check(SceneReaction.Arrival(sample,area,200) is {Hit:true,Point.Projected:true},"arrival may compensate a measured coast");
        check(!SceneReaction.Arrival(sample,area,0).Hit && !SceneReaction.Arrival(sample with {TravelSamples=2},area,200).Hit &&
            !SceneReaction.Arrival(sample with {Found=false},area,200).Hit,"ambiguous/lost/no-lead travel cannot forecast");
        check(SceneReaction.Arrival(sample,area,0,35) is {Hit:true,Point.Projected:true},"fixed pixel coast from stable motion");
        var black = new[] { .1,.1,.25,.3 };
        reject(()=> SceneReaction.Parse(J(new { action="combo",stopWhen=new[]{new {kind="color",region=black,color="zzzzzz"}}})), "CG351","invalid color");
        reject(()=> SceneReaction.Parse(J(new { action="combo",stopWhen=new[]{new {kind="motion"},new {kind="motion"}}})), "CG351","duplicate cue IDs");
        reject(()=> SceneReaction.Parse(J(new { action="keyhold",stopWhen=new[]{new {kind="sound"}}})), "CG351","sound requires explicit stream");
        reject(()=> LiveFeed.FrameRate(J(new {fps=90})),"CG304","limit frame budget");
        using var grab = new WindowCapture.NativeGrab{Image=LiveFeed.Frame.BitmapOf(blank),Area=rect,Frame=rect,
            Hwnd=blank.Hwnd,Pid=blank.Pid,Title=blank.Title,Foreground=true};
        var live = new LiveFeed.Frame(grab,1,1,10);
        try
        {
            check(live.Copy().Pixels.SequenceEqual(blank.Pixels),"borrowed frame makes an exact independent copy");
            var scene = new SceneReaction(J(new{action="waitSignal",match="all",stopWhen=new object[]
            {
                new {kind="color",color="#000000",region=black,coverage=.95,forMs=80},
                new {kind="change",region=black}
            }}),a,null);
            check(await scene.Evaluate(live,a,20,default)==null &&
                await scene.Evaluate(live,blank,120,default) is {Id:"all", Frames:2},"signal debounce and all match");
        }
        finally {live.Release();}

        long clock = Stopwatch.GetTimestamp();
        var pcm = new short[48000];
        var pulse = new short[7680];
        for(int i=0;i<pulse.Length;i++)pulse[i]=(short)(11000*Math.Sin(i*2*Math.PI*(i<3840?740:2230)/48000));
        pulse.CopyTo(pcm,0);
        pulse.Select(s=>(short)(-s/2)).ToArray().CopyTo(pcm,24000);
        var analysis = AudioCues.Detect(pcm,0,pulse,AudioCues.Parse(J(new{sampleOffset=0,similarity=.98})),clock);
        check(analysis.Events.Count==1 && analysis.Events[0].Offset==24000, "audio sample match independent of level and polarity");
        var peaks = AudioCues.Detect(pcm,0,null,AudioCues.Parse(J(new{db=-30})),clock);
        check(peaks.Events.Count==2 && peaks.Events[1].Ms==500,"audio attack and rearm");
        check(AudioCues.Detect(new short[48000],0,null,AudioCues.Parse(J(new{})),clock).Events.Count==0,"silence has no event");
        reject(()=>AudioCues.Parse(J(new{sampleMs=79})),"CG113","unaligned sound sample rejected");
        var ocr = J(new {words=new object[]{
            new {line=1,text="QA",x=0,y=0,width=25,height=20},
            new {line=1,text="51",x=26,y=0,width=24,height=20},
            new {line=1,text="22",x=95,y=0,width=5,height=20}
        }});
        var rows=VisualText.Rows(ocr,new(100,30),new(200,100,100,30),new(400,240));
        check(rows.Length==2 && rows[0].Key=="QA51" && rows[0].Cx==.5625,"OCR row splitting and crop mapping");
    }
}
