using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using static CageUGC.QxScene;

namespace CageUGC;

// One foreground, one actor and one input lock for a whole subtask.
internal sealed partial class QxCommand
{
    internal static readonly string[] Actions = ["inspect","archives","importLevel","find","click","set","search","place","drag","wait",
        "playtest","finish","resume","verify","graph","scenario"];
    internal static bool Mutates(JsonElement args) => Mcp.Str(args,"action") is "importLevel" or "click" or "set" or "search" or "place" or
        "drag" or "playtest" or "finish" or "resume" or "scenario" ||
        Mcp.Str(args,"action")=="find" && Mcp.Num(args,"scrolls")>0 ||
        Mcp.Str(args,"action")=="graph" && Mcp.Str(args,"operation") is not (null or "inspect" or "plan" or "review" or "readback" or "batchPlan" or "verifyVisible");
    private readonly string window;
    private readonly int pid;
    private readonly JsonElement args;
    private readonly Settings settings;
    private readonly CancellationToken stop;
    private readonly Stopwatch time=Stopwatch.StartNew();
    private readonly List<object> log=[];
    private readonly bool allowed;
    private string page=Unknown;
    private bool sent;
    private QxCommand(string handle,int processId,JsonElement request,Settings config,bool permission,CancellationToken token)
        => (window,pid,args,settings,allowed,stop)=(handle,processId,request,config,permission,token);

    internal static async Task<ToolResult> Run(JsonElement args, Settings settings, bool allowed, CancellationToken stop)
    {
        string action=Mcp.Str(args,"action")??"inspect";
        if (!Actions.Contains(action)) throw Invalid("未知千星操作。");
        if(GraphFiles.IsLocal(args))return await Task.Run(()=>GraphFiles.Execute(settings,args,allowed,stop),stop);
        if (action=="verify") return await VerifyGil(args,settings,stop);
        var foreground=DesktopTools.ForegroundTarget();
        bool returned=false;
        if(Mcp.Flag(args,"returnToGame")==true && foreground.Process=="BeyondEditor" &&
           Mcp.Str(args,"window") is string selected && !foreground.Window.Equals(selected,StringComparison.OrdinalIgnoreCase))
        {
            if(!Mutates(args)||action=="graph")throw Invalid("回到原神只用于明确指定游戏目标的输入操作。");
            Flows.RequireInput(allowed);
            var target=DesktopTools.Windows().SingleOrDefault(w=>w.Window.Equals(selected,StringComparison.OrdinalIgnoreCase)&&Game(w.Process));
            if(target==null)throw Invalid("指定的原神窗口不在当前分身。");
            await Flows.EnsureForeground(target.Window,stop);
            foreground=DesktopTools.ForegroundTarget();
            if(foreground.Pid!=target.Pid||foreground.Window!=target.Window)throw Invalid("切换后目标进程发生变化。");
            returned=true;
        }
        if (Mcp.Str(args,"window") is string requested &&
            !requested.Equals(foreground.Window,StringComparison.OrdinalIgnoreCase)) throw Invalid("请先核对前台窗口。");
        if (Mutates(args))
        {
            Flows.RequireInput(allowed);
            if(Mcp.Str(args,"window")==null)throw Invalid("输入操作须提供前台 window。");
        }
        if (!Game(foreground.Process) && !foreground.Process.Equals("BeyondEditor",StringComparison.OrdinalIgnoreCase))
            throw Invalid("请先打开原神或独立千星沙箱窗口。");
        var task=new QxCommand(foreground.Window,(int)foreground.Pid,args,settings,allowed,stop);
        if(returned)task.log.Add(new{action="returnFromSandbox"});
        try
        {
            if (action=="importLevel") return await task.ImportLevel();
            if (action=="archives") return await ArchiveGrid.List(task.window,settings.OcrLanguage,stop);
            if (action=="graph") return await task.Graph();
            if (action=="scenario") return await task.Scenario();
            if (action is "playtest" or "finish" or "resume") return await task.Trial(action);
            if (action=="wait")
            {
                var until=Required(args,"untilPage");
                using var arrived = await task.Await(task.Timeout(5000),until);
                return task.Report(true,arrived.Summary());
            }
            return await task.Edit(action);
        }
        catch (CageException ex)
        {
            return task.Report(false, new { ex.Code, ex.Message, recheck = task.sent || ex.InputStarted,
                recovery = new {tool="cage_qx",action="inspect",window=task.window} });
        }
    }

    private static async Task<ToolResult> VerifyGil(JsonElement args,Settings settings,CancellationToken stop)
    {
        if (!args.TryGetProperty("checks",out var list)||list.ValueKind!=JsonValueKind.Array||list.GetArrayLength() is <1 or >12)
            throw Invalid("verify 需要 1–12 组文件核验参数。");
        var requests=list.EnumerateArray().Select(item=>
        {
            var check=ResearchScripts.Find(Mcp.Str(item,"name")) ?? throw Invalid("核验须指定内置 ugc.check-* 名称。");
            return (check,item);
        }).ToArray();
        var outcomes=new List<object>();
        int bad=0;
        foreach(var (check,item) in requests)
        {
            try
            {
                var result=await ResearchScripts.Run(check,item,settings,stop);
                if(!result.Succeeded)bad++;
                outcomes.Add(new{check.Name,ok=result.Succeeded,data=JsonSerializer.Deserialize<JsonElement>(result.Text)});
            }
            catch(CageException ex) { bad++; outcomes.Add(new{check.Name,ok=false,ex.Code,ex.Message}); }
        }
        return ToolResult.From(new{ok=bad==0,failed=bad,outcomes});
    }

    private static string Required(JsonElement item,string key)
    {
        string? value=Mcp.Str(item,key);
        if(string.IsNullOrWhiteSpace(value)||value.Length>256||value.Any(char.IsControl))
            throw Invalid($"请提供 1–256 字符的 {key}。");
        return value;
    }
    private int Timeout(int fallback) => CloneAudio.Number(args,"timeoutMs",fallback,100,90000);
    private ToolResult Report(bool ok,object? data=null,string? image=null) =>
        ToolResult.From(new { ok,window,pid,page,submitted=sent,steps=log,elapsedMs=time.ElapsedMilliseconds,data },image);
    private async Task<QxScene> Scene()
    {
        var s=await Read(window,stop);
        if(s.Raw.Pid!=pid) { s.Dispose();throw Invalid("目标进程已更换。"); }
        page=s.Page;
        return s;
    }

    private Task<QxScene> Await(int duration,params string[] accepted)=>AwaitPage(duration,accepted,false);
    private async Task<QxScene> AwaitPage(int duration,string[] accepted,bool uploading)
    {
        long deadline=time.ElapsedMilliseconds+duration,editorSince=-1;
        string? prior=null;
        while(true)
        {
            stop.ThrowIfCancellationRequested();
            var s=await Scene();
            if(accepted.Contains(s.Page) && s.Page==prior) return s;
            if(uploading && s.Page==Editor)
            {
                if(editorSince<0)editorSince=time.ElapsedMilliseconds;
                else if(time.ElapsedMilliseconds-editorSince>=5500)
                {
                    s.Dispose();
                    throw Invalid("上传后已返回编辑器，未进入试玩。请查看游戏提示，未重复上传。");
                }
            }
            else editorSince=-1;
            prior=s.Page;
            s.Dispose();
            if(time.ElapsedMilliseconds>=deadline) throw Invalid($"等待 {string.Join("、",accepted)} 超时，最后画面为 {prior}。");
            await Task.Delay(110,stop);
        }
    }

    private static void MatchPage(QxScene s,string? wanted)
    {
        if(wanted!=null && wanted!=s.Page) throw Invalid($"当前页为 {s.Page}，需要 {wanted}，已停止。");
    }

    private async Task Send(QxScene scene, object input,string description, bool checkPoint=true)
    {
        Flows.RequireInput(allowed);
        var step=JsonSerializer.SerializeToElement(input,Store.Wire);
        string action=Required(step,"action");
        ActivityTrace.Step(action,step);
        DesktopProtection.Recheck.Value?.Invoke();
        if (!DesktopTools.SameForeground(window,(uint)pid) || WindowCapture.VisibleArea(window)!=scene.Raw.Area)
            throw Invalid("界面位置、前台或遮挡已变化。");
        if (checkPoint && Mcp.DoubleArray(step,"point") is { } point)
        {
            using var current=await Scene();
            if (current.Page!=scene.Page || current.Raw.Area!=scene.Raw.Area || current.Raw.Image.Size!=scene.Raw.Image.Size)
                throw Invalid("页面或布局改变，停止旧定位。");
            var size=current.Raw.Image.Size;
            foreach (var candidate in new[] { point,Mcp.DoubleArray(step,"toPoint") })
            {
                if (candidate==null) continue;
                var at=WindowCapture.MapPoint(new(Point.Empty,size),candidate[0],candidate[1]);
                if (DesktopFrames.ChangedAt(scene.Raw.Image,current.Raw.Image,at))
                    throw Invalid("目标位置画面变化，请重新定位。");
            }
        }
        DesktopFrames.Invalidate(window);
        if (action is "scroll" or "text")
        {
            var xy=Mcp.DoubleArray(step,"point");
            var at=xy!=null ? WindowCapture.MapPoint(scene.Raw.Area,xy[0],xy[1]) : Point.Empty;
            await DesktopTools.FlowInput(window,action,Mcp.Str(step,"value"),at.X,at.Y,Mcp.Num(step,"delta"),stop,scene.Raw.Area);
        }
        else
        {
            var gesture=InputGesture.Parse(action,step,scene.Raw.Area);
            await DesktopTools.Gesture(window,gesture,stop,scene.Raw.Area);
        }
        sent=true;
        log.Add(new {page=scene.Page,action,description,ms=time.ElapsedMilliseconds});
    }
    private Task Click(QxScene scene,Target dest) => Send(scene,new { action="longpress", point=dest.Point, durationMs=51 },dest.Name);
    private Task Key(QxScene scene,string value)=>Send(scene,new{action="keyhold",value,durationMs=62},value);
    private static Target Known(QxScene scene,string name) =>
        scene.Targets.SingleOrDefault(t=>t.Name==name) ?? throw Invalid($"当前页面无法确认「{name}」。");
    private static double[] Pair(JsonElement step,string key)
    {
        if (!step.TryGetProperty(key,out var x)||x.ValueKind!=JsonValueKind.Array||x.GetArrayLength()!=2||
            x.EnumerateArray().Any(n=>n.ValueKind!=JsonValueKind.Number||!n.TryGetDouble(out var d)||!double.IsFinite(d)||d is <0 or >1))
            throw Invalid($"{key} 应为整图内的两个相对坐标。");
        return Mcp.DoubleArray(step,key)!;
    }

    internal static Target? ResolveText(IEnumerable<VisualText.Row> rows, string name, string? near, string? side)
    {
        var list=rows.ToArray();
        var matches=list.Where(row=>ArchiveGrid.Same(row.Text,name)).ToArray();
        if(near!=null)
        {
            var labels=list.Where(row=>ArchiveGrid.Same(row.Text,near)).ToArray();
            if(labels.Length!=1)throw Invalid("相邻文字不唯一或不存在，请缩小范围。");
            var label=labels.Single();
            matches=matches.Where(r=>side switch
            {
                "left"=>r.Cx<label.Cx && Math.Abs(r.Cy-label.Cy)<Math.Max(.016,label.H),
                "above"=>r.Cy<label.Cy && Math.Abs(r.Cx-label.Cx)<Math.Max(.04,label.W),
                "below"=>r.Cy>label.Cy && Math.Abs(r.Cx-label.Cx)<Math.Max(.04,label.W),
                null or "right"=>r.Cx>label.Cx && Math.Abs(r.Cy-label.Cy)<Math.Max(.016,label.H),
                _=>throw Invalid("side 应为 left、right、above 或 below。")
            }).ToArray();
        }
        if(matches.Length>1)throw Invalid("文字目标不唯一，请指定 zone、region 或 near。");
        if(matches.Length==0)return null;
        return new(name,[matches[0].Cx,matches[0].Cy],"text");
    }

    private static bool Contains(FrameRegion r,double[] xy) => xy[0]>=r.X && xy[1]>=r.Y &&
        xy[0]<r.X+r.Width && xy[1]<r.Y+r.Height;
    private async Task<Target?> Locate(QxScene s,string name,FrameRegion region)
    {
        if (Mcp.Str(args,"near")==null)
        {
            var known=s.Targets.SingleOrDefault(t=>t.Name==name && Contains(region,t.Point));
            if(known!=null)return known;
            var icon=Anchors.Load().SingleOrDefault(a=>a.Name.Equals(name,StringComparison.OrdinalIgnoreCase) &&
                (a.WindowTitle==null || s.Raw.Title.Contains(a.WindowTitle,StringComparison.OrdinalIgnoreCase)));
            if (icon!=null && Anchors.Match(s.Raw.Image,icon)>=icon.Threshold)
            {
                var xy=new[]{icon.X+icon.W/2,icon.Y+icon.H/2};
                if (Contains(region,xy))return new(name,xy,"anchor");
            }
        }
        var rows=await s.Text(region,stop,CloneAudio.Number(args,"zoom",0,1,6),Mcp.Flag(args,"contrast")==true,Mcp.Str(args,"engine")??"auto");
        var match=ResolveText(rows,name,Mcp.Str(args,"near"),Mcp.Str(args,"side"));
        if(match==null && !args.TryGetProperty("zoom",out _) && region.Width*region.Height<=.1 &&
            !args.TryGetProperty("near",out _))
        {
            var retry=await s.Text(region,stop,3,false,Mcp.Str(args,"engine")??"auto");
            match=ResolveText(retry,name,null,null);
        }
        return match;
    }

    private async Task<ToolResult> Edit(string action)
    {
        int scrolls=CloneAudio.Number(args,"scrolls",0,0,12);
        var desired=Mcp.Str(args,"whenPage");
        var text=action is "find" or "click" or "set" or "place"? Required(args,"target"):null;
        if (action is "click" or "place" or "set" &&
            text is "试玩" or "多人试玩" or "直接上传" or "开始游戏" or "开始挑战" &&
            Mcp.Flag(args,"allowTrialUpload")!=true) throw Invalid("试玩或上传前须显式授权 allowTrialUpload。");
        var value=action is "set" or "search"?Required(args,"value"):null;
        if(action is "place" or "drag") _=Pair(args,"toPoint");
        if(action=="drag")_=Pair(args,"point");
        if (action=="set" && Mcp.Str(args,"zone")==null && !args.TryGetProperty("region",out _))
            throw Invalid("修改前请用 zone 或 region 限定输入字段所在区域。");
        if (action is "set" or "search" && scrolls>0)throw Invalid("请先定位到待编辑字段。");
        string? previous=null;
        for(int attempt=0;attempt<=scrolls;attempt++)
        {
            using var scene=await Scene();
            MatchPage(scene,desired);
            var region=FrameRegion.Parse(args)??scene.Zone(Mcp.Str(args,"zone")??(action=="place"?"palette":"all"));
            int zoom=CloneAudio.Number(args,"zoom",0,1,6);
            if(action=="inspect")
            {
                var rows = Mcp.Flag(args,"readText")==true ? await scene.Text(region,stop,zoom,Mcp.Flag(args,"contrast")==true,Mcp.Str(args,"engine")??"auto") : [];
                var focused=region.Map(scene.Raw.Image.Width,scene.Raw.Image.Height);
                string? preview=null;
                object? detail=null;
                if(Mcp.Flag(args,"includeImage")==true)
                {
                    using var patch=VisualText.Scale(scene.Raw.Image,focused,zoom==0?LocalOcr.AutoScale(focused):zoom,false);
                    preview=VisualText.Preview(patch);
                    detail=new{nativeWidth=focused.Width,nativeHeight=focused.Height,imageWidth=patch.Width,imageHeight=patch.Height};
                }
                return Report(true,new {scene=scene.Summary(),region,labels=rows.Take(120),truncated=rows.Length>120,
                    panels=QxPanels.Identify(rows), detail, imageRegion=preview!=null?region:(FrameRegion?)null},preview);
            }
            if(scene.Page==Rules && action!="find")throw Invalid("规则弹窗请用 playtest 和 dismissRules 明确处理。");
            if(action=="set"&&!scene.Sandbox&&scene.Page is Playing or Unknown or Result)
                throw Invalid("请先进入编辑器并核对字段。");
            if(scene.Page is Archive && action!="find")throw Invalid("请用 archiveName 核对存档，不能按列表位置修改。");
            Target? target = action switch
            {
                "drag"=>new("拖动起点",Pair(args,"point"),"point"),
                "search" when scene.Page==Editor && SearchShown(scene.Canvas!) =>new("预放搜索",scene.Layout!.Point(90d/960,81d/563),"layout"),
                "search" when scene.Sandbox && args.TryGetProperty("point",out _) =>new("沙箱搜索",Pair(args,"point"),"point"),
                "search"=>throw Invalid("请打开预放列表，独立沙箱请指定搜索框 point。"),
                _=>await Locate(scene,text!,region)
            };
            if(target==null)
            {
                if(attempt==scrolls)break;
                var stamp=string.Join('|',(await scene.Text(region,stop)).Select(r=>r.Key));
                if(stamp.Length!=0 && stamp==previous)break;
                previous=stamp;
                desired??=page;
                await Send(scene,new{action="scroll",point=new[]{region.X+region.Width/2,region.Y+region.Height/2},
                    delta=Mcp.Str(args,"direction")=="up"?240:-240},"查找下一组");
                await Task.Delay(320,stop);
                continue;
            }
            if(action=="find") return Report(true,target);
            if(action is "place" or "drag")
            {
                await Send(scene,new { action="longdrag",point=target.Point,toPoint=Pair(args,"toPoint"),
                    holdMs=CloneAudio.Number(args,"holdMs",200,1,5000),durationMs=CloneAudio.Number(args,"durationMs",380,60,5000),
                    releaseDelayMs=75 },target.Name);
            }
            else
            {
                await Click(scene,target);
                if (value!=null)
                {
                    await Task.Delay(95,stop);
                    using var focus=await Scene();
                    MatchPage(focus,scene.Page);
                    if(focus.Raw.Area!=scene.Raw.Area || action=="search"&&!focus.Sandbox&&!SearchShown(focus.Canvas!))
                        throw Invalid("搜索栏或窗口位置已经变化，未发送全选和输入。");
                    if(action=="set" && !focus.Sandbox && focus.Page is Playing or Rules or Unknown or Result)
                        throw Invalid("未能确认可输入的编辑字段。");
                    await Key(focus,"Ctrl+A");
                    await Send(focus,new { action="text",value },"输入字段");
                    if (Mcp.Flag(args,"commit")!=false)await Key(focus,"Enter");
                }
            }
            string? goal=Mcp.Str(args,"untilPage");
            if (goal==null)await Task.Delay(180,stop);
            using var after=goal!=null?await Await(Timeout(3500),goal):await Scene();
            string? expected=Mcp.Str(args,"verifyText")??value;
            if (expected!=null)
            {
                var verifyRegion=FrameRegion.Parse(args,"verifyRegion")??(action=="search"&&!after.Sandbox?after.Zone("search"):region);
                string engine=Mcp.Str(args,"engine")??"auto";
                var labels=await after.Text(verifyRegion,stop,0,false,engine);
                bool Verified(IEnumerable<VisualText.Row> rows)=>rows.Any(l=>ArchiveGrid.Same(l.Text,expected) &&
                    (l.Confidence==null || l.Confidence>=.6));
                if(!Verified(labels))
                {
                    // Retry observation only. A delayed field update must never
                    // replay Ctrl+A, text, commits, billing or upload actions.
                    await Task.Delay(160,stop);
                    using var fresh=await Scene();
                    MatchPage(fresh,after.Page);
                    if(fresh.Raw.Area!=after.Raw.Area || !Verified(await fresh.Text(verifyRegion,stop,3,false,engine)))
                        throw Invalid("已提交输入，结果文字尚未核实。请检查当前画面，不要重复提交。");
                    log.Add(new{action="recheck",zoom=3,ms=time.ElapsedMilliseconds});
                }
            }
            return Report(true,new {target,after=after.Summary(),verified=goal!=null||expected!=null});
        }
        throw Invalid("未找到唯一目标，请检查页面和定位范围。");
    }
}
