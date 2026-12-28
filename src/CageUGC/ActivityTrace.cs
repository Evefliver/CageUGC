using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CageUGC;

// Only canonical identifiers, timing, numeric location and an opt-in display
// label enter the in-memory monitor. Parameters and responses never do.
internal static class ActivityTrace
{
    internal sealed record Trace(long Id,DateTimeOffset At,string Actor,string Model,string Tool,string Action,
        int Step,bool? Ok,string? Code,OperationTiming.Stages Timing,double? X=null,double? Y=null,string? Held=null,
        string? Next=null,string? Waiting=null,int Images=0,long ImageBytes=0,int Samples=0,bool Changed=false);
    internal sealed record Group(string Label,int Count,int Failed,double P50,double P95,double P99,
        int Images=0,long ImageBytes=0,int Samples=0)
    {
        public double SuccessPercent=>Count==0?0:Math.Round(100d*(Count-Failed)/Count,1);
    }
    internal sealed record Snapshot(long Sequence,bool Paused,Trace[] Now,Trace[] Recent,Group[] Groups);
    private static readonly object Sync=new();
    private static readonly Queue<Trace> Past=new();
    private static readonly Dictionary<long,Trace> Active=[];
    private static long sequence;
    private static readonly HashSet<string> Actions=new(StringComparer.Ordinal)
    {
        "status","inspect","open","close","capture","wait","waitSignal","key","keyhold","click","scroll","input","text",
        "move","doubleclick","rightclick","middleclick","combo","drag","longdrag","longpress","look","stage","start",
        "stop","load","save","patch","play","shot","fit","setup","preview","run","resume","graph","add","arrange",
        "batchPlan","batch","verifyVisible","connect","plan","readback","scenario","verify","search","set","place",
        "playtest","finish","invoke","press","focus","step","select","find","pause","advance","switch","observe","delta",
        "slide","pan","zoom","review","change","drive","record","assertpage","waitpage","waitanchor","sleep","ui",
        "focuswindow","pagestate","note","clickanchor","ocrclick","diff","toggle","set_value","expand","collapse",
        "scroll_into_view","select","fill","schema","logic","testLogic","configure","import","export","list","preview","new",
        "shot","inspect","operate","qx","waitsignal","update","addKeys","releaseKeys","extend","steer","replace"
    };
    private static string ActionName(string? text)=>text!=null&&Actions.Contains(text)?text:"";
    internal static string DisplayAction(string? action)=>action switch
    {
        null or ""=>"", "status"=>"状态","inspect"=>"检查","observe"=>"观察","open"=>"打开","close"=>"关闭",
        "capture"=>"截图","wait"=>"等待","waitSignal" or "waitsignal"=>"等待信号","key"=>"按键","keyhold"=>"按住按键",
        "click"=>"点击","scroll"=>"滚动","text"=>"输入文字","move"=>"移动","longpress"=>"长按","look"=>"转向",
        "drag"=>"拖动","longdrag"=>"长按拖动","combo"=>"组合输入","doubleclick"=>"双击","rightclick"=>"右键",
        "middleclick"=>"中键","start"=>"开始","stop"=>"停止","load"=>"载入","save"=>"保存","patch"=>"编辑",
        "play"=>"试玩","shot"=>"画面","fit"=>"适配","preview"=>"预览","run"=>"执行","resume"=>"继续",
        "graph"=>"节点图","connect"=>"连接","add"=>"添加","arrange"=>"排列","scenario"=>"测试分段","verify"=>"核验",
        "search"=>"搜索","place"=>"放置","playtest"=>"进入试玩","finish"=>"结束试玩","focus" or "focuswindow"=>"聚焦",
        "invoke"=>"调用控件","select"=>"选择","find"=>"查找","diff"=>"差异","pagestate" or "pageState"=>"识别页面",
        "assertpage" or "assertPage"=>"核对页面","waitpage" or "waitPage"=>"等待页面","waitanchor" or "waitAnchor"=>"等待锚点",
        "sleep"=>"延时","fill"=>"填写","import"=>"导入","export"=>"导出","schema"=>"查询参数","list"=>"列表",
        "logic"=>"服务端配置","testLogic"=>"逻辑测试","operate"=>"操作队列","qx"=>"千星检查","ui"=>"控件",
        "ocrclick"=>"识别点击","clickanchor"=>"锚点点击","toggle"=>"切换","set_value"=>"设置值","expand"=>"展开",
        "collapse"=>"收起","scroll_into_view"=>"滚到可见区域","configure"=>"配置","new"=>"新建","readback"=>"回读",
        "batchPlan"=>"批次预检","batch"=>"批量执行","verifyVisible"=>"画面核验","plan"=>"方案","review"=>"复核",
        "pan"=>"平移","zoom"=>"缩放","set"=>"设置","pause"=>"暂停","step"=>"推进","note"=>"备注",_=>action
    };
    internal static string Model(string? label)=>label is {Length:>0 and <=40}&&
        Regex.IsMatch(label,@"^[a-zA-Z0-9][a-zA-Z0-9._-]*\z")&&!label.StartsWith("sk-",StringComparison.OrdinalIgnoreCase) ? label:"";

    internal static void Begin(CageActor actor,string name,JsonElement args)
    {
        if(OperationTiming.Current.Value is not { } timer||actor.Role=="operator" && name!=Checkpoint.Name||
            name is "cage_status" or "cage_guard" or "cage_timings" or "cage_preview" or "cage_team" or LiveFeed.ReadTool or LiveDrive.ChangeTool or
                "cage_connection" or "cage_audio_read" ||
            name==Checkpoint.Name && !Checkpoint.Executes(args) ||
            name==SimulatorTool.Name&&Mcp.Str(args,"action")=="frame")return;
        if(!McpCatalog.Entries.Any(t=>t.Name==name))return;
        lock(Sync)
        {
            if(name=="cage_operate"&&Mcp.Str(args,"feedId")!=null)name="cage_live";
            timer.ActivityId=++sequence;
            var action=ActionName(Mcp.Str(args,"operation"));
            if(action=="")action=ActionName(Mcp.Str(args,"action"));
            Active[timer.ActivityId]=new(timer.ActivityId,DateTimeOffset.Now,
                TeamOptions.ValidName(actor.Id)?actor.Id:"local",Model(actor.ModelLabel),name,action,0,null,null,new(0,0,0,0));
        }
    }

    internal static void Step(string action,JsonElement step,int index=0,string? next=null)
    {
        if(OperationTiming.Current.Value is not {ActivityId:>0} t)return;
        lock(Sync)
        {
            if(!Active.TryGetValue(t.ActivityId,out var prior))return;
            double? x=null,y=null;
            if(Mcp.DoubleArray(step,"point") is [>=0 and <=1,>=0 and <=1] xy){x=xy[0];y=xy[1];}
            string? held=null;
            if(action is "combo" or "keyhold" && Mcp.Str(step,"value") is {Length:>0 and <=48} keys)
            {
                var parts=keys.Split('+',StringSplitOptions.TrimEntries);
                if(parts.All(k=>k.ToUpperInvariant() is "W" or "A" or "S" or "D" or "SPACE" or "SHIFT" or "CTRL" or
                    "LEFT" or "RIGHT" or "UP" or "DOWN"))held=string.Join(" + ",parts);
            }
            string? waiting=step.TryGetProperty("stopWhen",out _)?"信号":
                Mcp.Flag(step,"waitChange")==true||Mcp.Flag(step,"releaseOnChange")==true?"画面变化":
                Mcp.Str(step,"untilPage")!=null||Mcp.Str(step,"releaseOnPage")!=null?"页面":
                Mcp.Str(step,"releaseOnAnchor")!=null?"锚点":null;
            Active[t.ActivityId]=prior with{Step=index>0?index:prior.Step+1,Action=ActionName(action),X=x,Y=y,Held=held,
                Next=ActionName(next),Waiting=waiting};
            sequence++;
        }
    }

    internal static void Held(IEnumerable<System.Windows.Forms.Keys> keys)
    {
        if(OperationTiming.Current.Value is not {ActivityId:>0} t)return;
        lock(Sync)
        {
            if(!Active.TryGetValue(t.ActivityId,out var prior))return;
            var labels=keys.Select(k=>k.ToString().ToUpperInvariant()).ToArray();
            Active[t.ActivityId]=prior with {Held=labels.Length>0&&labels.All(k=>k is "W" or "A" or "S" or "D" or
                "SPACE" or "SHIFTKEY" or "CONTROLKEY" or "LEFT" or "RIGHT" or "UP" or "DOWN")?string.Join(" + ",labels):null};
            sequence++;
        }
    }
    internal static void End(OperationTiming timing,ToolResult? result)
    {
        if(timing.ActivityId==0)return;
        lock(Sync)
        {
            if(!Active.Remove(timing.ActivityId,out var trace))return;
            bool ok=false;
            string? code=result==null?"cancelled":null;
            if(result!=null)
            {
                try
                {
                    ok=result.Succeeded;
                    if(!ok)
                    {
                        using var doc=JsonDocument.Parse(result.Text);
                        var root=doc.RootElement;
                        var c=Mcp.Str(root,"code")??(root.TryGetProperty("data",out var data)?Mcp.Str(data,"code"):null);
                        code=c!=null&&Regex.IsMatch(c,@"^CG[0-9]{3}\z")?c:"unverified";
                    }
                }
                catch(Exception e) when(e is JsonException or InvalidOperationException){code="unverified";}
            }
            if(Past.Count>=512)Past.Dequeue();
            bool changed=false;
            int samples=timing.Samples,images=result?.Image==null?0:1;
            long bytes=result?.Image is {Length:>0} b64?b64.Length/4L*3-(b64.EndsWith("==")?2:b64.EndsWith('=')?1:0):0;
            if(result!=null && trace.Tool is "cage_live" or "cage_operate" or "cage_desktop_action" or "cage_desktop_watch" or "cage_ui")
            {
                try
                {
                    using var content=JsonDocument.Parse(result.Text);
                    var data=content.RootElement;
                    if(trace.Tool=="cage_live")
                    {
                        samples=Mcp.Num(data,"captures")??samples;
                        images=Mcp.Num(data,"encoded")??images;
                        if(data.TryGetProperty("imageBytes",out var measured)&&measured.TryGetInt64(out long actual))bytes=actual;
                    }
                    changed=Mcp.Flag(data,"changed")==true||data.TryGetProperty("observation",out var obs)&&Mcp.Flag(obs,"changed")==true;
                }
                catch(Exception e) when(e is JsonException or InvalidOperationException){}
            }
            Past.Enqueue(trace with{Ok=ok,Code=code,Timing=timing.Finish(),Held=null,X=null,Y=null,Next=null,Waiting=null,
                Images=images,ImageBytes=bytes,Samples=samples,Changed=changed});
            sequence++;
        }
    }
    internal static Group Stats(string label,IEnumerable<Trace> records)
    {
        var all=records.ToArray();
        var sorted=all.Select(x=>x.Timing.WorkerMs).Order().ToArray();
        double P(double p)=>sorted.Length==0?0:sorted[(int)Math.Ceiling(p*sorted.Length)-1];
        return new(label,all.Length,all.Count(x=>x.Ok==false),P(.5),P(.95),P(.99),all.Sum(x=>x.Images),all.Sum(x=>x.ImageBytes),all.Sum(x=>x.Samples));
    }
    internal static Snapshot Read(int count,string? group,string? tool=null)
    {
        Trace[] recent,now;
        long id;
        lock(Sync)
        {
            recent=Past.Where(x=>string.IsNullOrWhiteSpace(tool)||x.Tool==tool).TakeLast(Math.Clamp(count,1,512)).Reverse().ToArray();
            now=Active.Values.OrderByDescending(t=>t.Id).ToArray();
            id=sequence;
        }
        var groups=recent.GroupBy(t=>group switch
        {
            "actor"=>t.Actor,"model"=>string.IsNullOrEmpty(t.Model)?"未标记":t.Model,
            "action"=>t.Tool+" "+t.Action,_=>t.Tool
        }).Select(g=>Stats(g.Key,g)).OrderByDescending(g=>g.Count).ToArray();
        return new(id,DesktopProtection.Paused,now,recent,groups);
    }

    internal static void Export(string output,Snapshot data,Checkpoint.Receipt? check=null)
    {
        var names=new Dictionary<string,string>();
        string Alias(string id)
        {
            if(!names.TryGetValue(id,out var alias)){alias="A"+(names.Count+1);names[id]=alias;}
            return alias;
        }
        var redacted=data.Recent.Select(t=>new
        {
            t.Id,offsetMs=(long)(t.At-data.Recent[^1].At).TotalMilliseconds,actor=Alias(t.Actor),
            t.Tool,t.Action,t.Step,t.Ok,t.Code,t.Timing,t.Samples,t.Images,t.ImageBytes,t.Changed
        }).ToArray();
        var groups=data.Recent.GroupBy(x=>x.Tool).Select(g=>Stats(g.Key,g)).ToArray();
        using var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var zip=new ZipArchive(stream,ZipArchiveMode.Create);
        var hashes=new StringBuilder();
        void Add(string name,string text)
        {
            using var part=zip.CreateEntry(name).Open();
            byte[] bytes=Encoding.UTF8.GetBytes(text);
            part.Write(bytes);
            hashes.Append(Convert.ToHexString(SHA256.HashData(bytes))).Append("  ").AppendLine(name);
        }
        Add("measurements.json",JsonSerializer.Serialize(new{build=Program.Version,scope="workbench",recent=redacted,groups,check},Store.Json));
        Add("timings.csv","tool,count,failed,p50_ms,p95_ms,p99_ms\n"+
            string.Join("\n",groups.Select(g=>FormattableString.Invariant($"{g.Label},{g.Count},{g.Failed},{g.P50},{g.P95},{g.P99}"))));
        Add("SHA256SUMS",hashes.ToString());
    }
}
