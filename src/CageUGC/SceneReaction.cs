using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text.Json;
using Snapshot = CageUGC.DesktopFrames.Snapshot;

namespace CageUGC;

// Trigger logic is local to the workbench, before images enter the MCP response.
// A condition may stop a gesture. A follow-up still needs its own checked step.
internal sealed class SceneReaction
{
    internal sealed record StopPoint(string Id,int WaitedMs,bool Inside,SceneMotion.Track Track);
    internal sealed record Trigger(string Id, string Kind, long ElapsedMs, int Frames, object? Evidence)
    {
        public StopPoint[]? Settled {get;init;}
    }
    internal sealed record Rule(string Id, string Kind, FrameRegion? Region, string? Target,
        int Delay, int Confirm, bool Edge, int Color, int Tolerance, double Coverage, JsonElement Spec);
    private sealed class State
    {
        internal long Since = -1, LastRead = -10000;
        internal bool Negative, Moving, Visible;
        internal int AudioCursor;
        internal SceneMotion.Tracker? Tracker;
        internal object? Detail;
    }

    private readonly Rule[] rules;
    private readonly State[] states;
    private readonly bool all;
    private readonly AnchorDef[]? anchors;
    private readonly Snapshot baseline;
    private readonly string? language;
    private readonly Stopwatch clock = new();
    private int frames;

    internal static double Fraction(JsonElement spec, string name, double fallback)
    {
        if (!spec.TryGetProperty(name,out _)) return fallback;
        return Mcp.Dbl(spec,name) is double value and >= 0 and <= 1 ? value
            : throw new CageException("CG351",$"{name} 须为 0 到 1 之间的数值。");
    }
    internal static Rule[] Parse(JsonElement step)
    {
        static CageException Bad(string text) => new("CG351", text);
        if (step.TryGetProperty("whenSignal",out _) && string.IsNullOrWhiteSpace(Mcp.Str(step,"whenSignal")))
            throw Bad("whenSignal 需要上一步的条件标识。");
        if (!step.TryGetProperty("stopWhen",out var values))
        {
            if (step.TryGetProperty("match",out _) || step.TryGetProperty("requireSignal",out _) || Mcp.Str(step,"action") == "waitSignal")
                throw Bad("需要声明 stopWhen 条件。");
            return [];
        }
        if (Mcp.Str(step,"action") is not ("combo" or "look" or "keyhold" or "longpress" or "waitSignal") ||
            Mcp.Flag(step,"releaseOnChange") == true || step.TryGetProperty("releaseOnAnchor",out _) || step.TryGetProperty("releaseOnPage",out _))
            throw Bad("stopWhen 用于长按、组合、转向或 waitSignal，不要混用其他松键条件。");
        if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() is < 1 or > 8)
            throw Bad("stopWhen 需要 1–8 个条件。");
        if (step.TryGetProperty("match",out _) && Mcp.Str(step,"match") is not ("all" or "any") ||
            step.TryGetProperty("requireSignal",out _) && Mcp.Flag(step,"requireSignal") == null)
            throw Bad("match 仅支持 all、any。requireSignal 需要布尔值。");
        List<Rule> rules = [];
        foreach (var r in values.EnumerateArray())
        {
            var kind = Mcp.Str(r,"kind") ?? throw Bad("条件需要 kind。");
            var id = Mcp.Str(r,"id") ?? kind;
            if (string.IsNullOrWhiteSpace(id) || id.Length > 64 || rules.Any(x=>x.Id==id))
                throw Bad("条件 id 不能为空或重复，最长 64 字。");
            var region = FrameRegion.Parse(r);
            string? label = Mcp.Str(r,"name");
            int color = 0;
            if(r.TryGetProperty("leadPx",out _) || r.TryGetProperty("leadMs",out _) || r.TryGetProperty("settleMs",out _) || r.TryGetProperty("verifyStop",out _))
            {
                if(kind!="arrived" || Mcp.Str(step,"action")=="waitSignal")throw Bad("提前量和停止复核用于按住动作的 arrived 条件。");
                if(r.TryGetProperty("verifyStop",out _) && Mcp.Flag(r,"verifyStop")==null)throw Bad("verifyStop 需要布尔值。");
                if(r.TryGetProperty("leadMs",out _) && r.TryGetProperty("leadPx",out _))
                    throw Bad("滑行量只选 leadMs 或 leadPx 一种。");
                _=CloneAudio.Number(r,"leadPx",0,0,160);
                _=CloneAudio.Number(r,"leadMs",0,0,450);
                _=CloneAudio.Number(r,"settleMs",0,20,1500);
            }
            switch (kind)
            {
                case "anchor": case "page": case "gone":
                    if (string.IsNullOrWhiteSpace(label)) throw Bad("锚点条件缺少 name。");
                    break;
                case "text":
                    TextCondition.Validate(r);
                    label = Mcp.Str(r,"text");
                    if (string.IsNullOrWhiteSpace(label) || label.Length > 120 || region == null) throw Bad("提示文字需要 text 及 region。");
                    break;
                case "color":
                    string rgb = (Mcp.Str(r,"color")??"").TrimStart('#');
                    if (region == null || rgb.Length != 6 || !int.TryParse(rgb,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out color))
                        throw Bad("颜色条件需要 #RRGGBB 和 region。");
                    break;
                case "change": case "lost": case "arrived": case "targetMoving": case "targetStill": case "targetStuck":
                    if (region == null) throw Bad("变化或追踪条件需要 region。");
                    if (kind == "arrived" && FrameRegion.Parse(r,"destination") == null) throw Bad("追踪到达需要 destination 目标范围。");
                    break;
                case "sound":
                    label = Mcp.Str(r,"audioStream");
                    if (!Guid.TryParseExact(label,"N",out _)) throw Bad("声音条件需要当前连接的 audioStream。");
                    AudioCues.Parse(r);
                    break;
                case "still": case "motion": case "stuck": case "pan": case "cut": break;
                default: throw Bad($"不支持的条件 {kind}。");
            }
            if (r.TryGetProperty("edge",out _) && Mcp.Flag(r,"edge") == null) throw Bad("edge 应为布尔值。");
            int confirm = kind switch { "stuck" or "targetStuck" => 650, "still" or "targetStill" => 240, "lost" => 180, _ => 0 };
            rules.Add(new(id,kind,region,label,CloneAudio.Number(r,"delayMs",0,0,10000),
                CloneAudio.Number(r,"forMs",confirm,0,10000),Mcp.Flag(r,"edge")??kind=="gone",
                color,CloneAudio.Number(r,"tolerance",24,0,100),Fraction(r,"coverage",.15),r));
        }
        return rules.ToArray();
    }

    internal SceneReaction(JsonElement args, Snapshot sample, string? language)
    {
        rules = Parse(args);
        if (rules.Length == 0) throw new CageException("CG351","未设置停止条件。");
        states = rules.Select(_=>new State()).ToArray();
        baseline = sample;
        this.language = language;
        all = Mcp.Str(args,"match")=="all";
        var tracking=new Dictionary<FrameRegion,SceneMotion.Tracker>();
        for (int i=0;i<rules.Length;i++)
        {
            var rule = rules[i];
            if (rule.Kind is "anchor" or "page" or "gone")
            {
                anchors ??= Anchors.Load();
                if (!anchors.Any(def => def.Name.Equals(rule.Target,StringComparison.OrdinalIgnoreCase) && File.Exists(def.ImagePath)))
                    throw new CageException("CG350","停止条件指定的锚点不存在。");
            }
            if (rule.Kind=="sound") states[i].AudioCursor = CloneAudio.Events(rule.Target!,AudioCues.Parse(rule.Spec)).To;
            if (rule.Kind is "lost" or "arrived" or "targetMoving" or "targetStill" or "targetStuck")
            {
                var region=rule.Region!.Value;
                if(!tracking.TryGetValue(region,out var tracker))tracking[region]=tracker=new SceneMotion.Tracker(sample,region);
                states[i].Tracker=tracker;
            }
        }
    }

    internal static double ColorFraction(Snapshot frame, FrameRegion region, int color, int tolerance)
    {
        Rectangle r = region.Map(frame.Width,frame.Height);
        int count=0,hit=0;
        int step = Math.Max(1, Math.Min(r.Width,r.Height)/80);
        for (int y=r.Top;y<r.Bottom;y+=step)
        for (int x=r.Left;x<r.Right;x+=step)
        {
            int c = frame.Pixels[y*frame.Width+x];
            count++;
            if (Math.Abs((color>>16 & 255)-(c>>16 & 255))<=tolerance &&
                Math.Abs((color>>8 & 255)-(c>>8 & 255))<=tolerance &&
                Math.Abs((color & 255)-(c & 255))<=tolerance) hit++;
        }
        return Math.Round(hit/(double)Math.Max(1,count),4);
    }

    internal async Task<Trigger?> Watch(int timeoutMs, CancellationToken stop)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stop);
        budget.CancelAfter(timeoutMs);
        var token = budget.Token;
        LiveFeed.Lease? previous = null;
        clock.Restart();
        try
        {
            long from = Stopwatch.GetTimestamp();
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                using var frame = await LiveFeed.Capture(baseline.Window,from,token);
                from = frame.Value.Begin + 1;
                var snap = frame.Value.Sample;
                if (!DesktopFrames.SameView(baseline,snap) || !snap.Foreground || snap.Occluded || snap.Clipped)
                    throw new CageException("CG332","等待条件时目标窗口已改变。");
                var found = await Evaluate(frame.Value,previous?.Value.Sample ?? baseline,clock.ElapsedMilliseconds,token);
                if (found != null) return found;
                previous?.Dispose();
                previous = new(frame.Value);
                if (LiveFeed.Current.Value == null) await Task.Delay(OperationTiming.Current.Value?.Pressure == true ? 85 : 20,token);
            }
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested) { stop.ThrowIfCancellationRequested(); }
        finally { previous?.Dispose(); }
        return null;
    }

    internal static bool Inside(FrameRegion d, double x,double y) =>
        x>=d.X && y>=d.Y && x<d.X+d.Width && y<d.Y+d.Height;

    internal static (bool Hit,SceneMotion.Track Point) Arrival(SceneMotion.Track pos,FrameRegion dest,int leadMs,int leadPx=0,int width=960,int height=540)
    {
        if(!pos.Found)return(false,pos);
        if(Inside(dest,pos.X,pos.Y))return(true,pos);
        if(leadMs==0 && leadPx==0 || pos.TravelSamples<3 || !pos.Moving || pos.Margin<.018 || pos.IntervalMs>180)return(false,pos);
        double speed=Math.Sqrt(Math.Pow(pos.Vx*width,2)+Math.Pow(pos.Vy*height,2));
        if(speed<.001)return(false,pos);
        double seconds=leadPx>0?leadPx/speed:leadMs/1000d;
        double x=pos.X+pos.Vx*seconds,y=pos.Y+pos.Vy*seconds;
        bool predicted=Inside(dest,x,y);
        return(predicted,pos with{ForecastX=x,ForecastY=y,Projected=predicted});
    }

    // The gesture has already returned, including its key-up finally block.
    // Never issue a second movement to correct an undershoot or overshoot.
    internal async Task<Trigger> AfterRelease(Trigger trigger,CancellationToken stop)
    {
        var points=new List<StopPoint>();
        long released=Stopwatch.GetTimestamp();
        for(int i=0;i<rules.Length;i++)
        {
            var r=rules[i];
            if(r.Kind!="arrived" || !all && r.Id!=trigger.Id)continue;
            int delay=Mcp.Num(r.Spec,"settleMs")??(Mcp.Flag(r.Spec,"verifyStop")==true||Mcp.Num(r.Spec,"leadMs")>0||Mcp.Num(r.Spec,"leadPx")>0?280:0);
            if(delay==0)continue;
            int remaining=delay-(int)Stopwatch.GetElapsedTime(released).TotalMilliseconds;
            if(remaining>0)await Task.Delay(remaining,stop);
            using var lease=await LiveFeed.Capture(baseline.Window,Stopwatch.GetTimestamp(),stop);
            var now=lease.Value.Sample;
            if(!DesktopFrames.SameView(now,baseline))throw new CageException("CG332","停止后目标窗口发生变化。");
            var position=states[i].Tracker!.Locate(now);
            var destination=FrameRegion.Parse(r.Spec,"destination")!.Value;
            points.Add(new(r.Id,(int)Stopwatch.GetElapsedTime(released).TotalMilliseconds,
                position.Found && Inside(destination,position.X,position.Y),position));
        }
        return points.Count==0?trigger:trigger with {Settled=points.ToArray()};
    }
    internal bool StopFailed(Trigger trigger) => trigger.Settled?.Any(point=>!point.Inside &&
        rules.Any(r=>r.Id==point.Id && Mcp.Flag(r.Spec,"verifyStop")==true))==true;

    internal async Task<Trigger?> Evaluate(LiveFeed.Frame live, Snapshot previous, long ms, CancellationToken stop)
    {
        var now = live.Sample;
        frames++;
        Anchors.State? recognized = null;
        var motion = new Dictionary<FrameRegion, SceneMotion.Reading>();
        var tracked = new Dictionary<FrameRegion,SceneMotion.Track>();
        var met = new List<Trigger>();
        // Cheap, local conditions have priority over OCR in 'any' mode.
        foreach (var i in Enumerable.Range(0,rules.Length).OrderBy(i => rules[i].Kind == "text"))
        {
            stop.ThrowIfCancellationRequested();
            var r = rules[i];
            var state = states[i];
            var area = r.Region ?? SceneMotion.Center;
            bool hit;
            switch (r.Kind)
            {
                case "change":
                    hit = DesktopFrames.Different(baseline.Pixels,now.Pixels,now.Width,now.Height,watchArea:area.Map(now.Width,now.Height));
                    break;
                case "anchor": case "page": case "gone":
                    recognized ??= Anchors.Identify(live,anchors);
                    var anchor = recognized.Pages.FirstOrDefault(h => h.Name.Equals(r.Target,StringComparison.OrdinalIgnoreCase));
                    hit = r.Kind switch
                    {
                        "gone" => anchor?.Matched == false,
                        "page" => recognized.Page?.Equals(r.Target,StringComparison.OrdinalIgnoreCase)==true,
                        _ => anchor?.Matched == true
                    };
                    state.Detail = new { anchor?.Name, anchor?.Score, recognized.Page };
                    break;
                case "text":
                    if (ms - state.LastRead < 130) continue;
                    state.LastRead = ms;
                    using (var image = live.Bitmap())
                    {
                        var rows = await VisualText.Detect(image,area,language,stop,0,Mcp.Flag(r.Spec,"contrast")==true);
                        var read=TextCondition.Find(rows,r.Spec,r.Target!);
                        hit=read!=null;
                        state.Detail=read;
                    }
                    break;
                case "color":
                    var ratio = ColorFraction(now,area,r.Color,r.Tolerance);
                    hit = ratio >= r.Coverage && ratio > 0;
                    state.Detail = new { coverage = ratio };
                    break;
                case "sound":
                    var report = CloneAudio.Events(r.Target!,AudioCues.Parse(r.Spec));
                    var cue = report.Events.FirstOrDefault(evt=>evt.Offset>=state.AudioCursor);
                    hit = cue != null;
                    if (cue != null)
                    {
                        state.AudioCursor = cue.Offset+960;
                        state.Detail = cue;
                    }
                    break;
                case "lost": case "arrived": case "targetStill": case "targetMoving": case "targetStuck":
                    if(!tracked.TryGetValue(area,out var pos))tracked[area]=pos=state.Tracker!.Locate(now);
                    state.Visible |= pos.Found;
                    state.Moving |= pos.Moving;
                    if (r.Kind=="lost") hit = state.Visible && !pos.Found;
                    else if(r.Kind=="arrived")
                        (hit,pos)=Arrival(pos,FrameRegion.Parse(r.Spec,"destination")!.Value,Mcp.Num(r.Spec,"leadMs")??0,
                            Mcp.Num(r.Spec,"leadPx")??0,now.Width,now.Height);
                    else hit=pos.Found && (r.Kind=="targetMoving"?pos.Moving:
                        !pos.Moving && (r.Kind=="targetStill" || state.Moving));
                    state.Detail=pos;
                    break;
                default:
                    if (!motion.TryGetValue(area,out var reading))
                        motion[area] = reading = SceneMotion.Compare(previous, now, area);
                    bool moving = reading.Kind is "moving" or "pan";
                    state.Moving |= moving;
                    hit = r.Kind switch
                    {
                        "stuck" => state.Moving && reading.Kind == "still",
                        "motion" => moving,
                        _ => reading.Kind==r.Kind
                    };
                    state.Detail=reading;
                    break;
            }
            if (!hit) state.Negative = true;
            if (!hit || ms < r.Delay || r.Edge && !state.Negative) { state.Since = -1; continue; }
            if (state.Since < 0) state.Since = ms;
            if (ms-state.Since < r.Confirm) continue;
            var result = new Trigger(r.Id,r.Kind,ms,frames,state.Detail);
            if (!all) return result;
            met.Add(result);
        }
        return met.Count == rules.Length ? new Trigger("all","all",ms,frames,met) : null;
    }
}
