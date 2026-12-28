using System.Diagnostics;
using System.Text.Json;
using static CageUGC.QxScene;

namespace CageUGC;

internal static class QxPanels
{
    private static readonly (string Panel,string[] Words)[] Panels =
    [
        ("实体管理",["实体管理","实体列表","元件管理","实体属性","实体配置"]),
        ("节点图",["节点图","节点库","节点详情","节点图资源管理器","复合节点"]),
        ("主镜头",["主镜头管理","镜头配置","跟随目标","镜头模板"]),
        ("界面控件",["界面控件组管理","界面控件管理","控件组","控件列表","控件模板","界面布局"]),
        ("变量",["变量管理","自定义变量","变量类型","变量名称","默认值"]),
        ("元件库",["元件库","元件组","预放","自定义元件"]),
        ("关卡",["关卡设置","关卡配置","阵营管理","关卡校验"]),
        ("规则",["规则"]),
        ("试玩",["试玩选项","试玩关卡","试玩数据","中断挑战","重新挑战","开始游戏"]),
        ("货币与背包",["货币与背包","装备栏","货币模板"]),
        ("计时器",["计时器管理","全局计时器类型"]),
        ("外围系统",["外围系统管理","成就设置"]),
        ("实体布设",["实体布设组管理","初始组"]),
        ("编队",["快速编队","保存配置","开始挑战","队伍加成"]),
        ("校验",["校验失败","未选择结构体","校验错误","校验提示"]),
        ("烘焙",["烘焙","直接上传","网格体"]),
        ("存档",["本地存档","导入存档","新建存档","已上传"])
    ];

    internal static object[] Identify(IEnumerable<VisualText.Row> labels)
    {
        var texts=labels.Select(row=>row.Key).ToArray();
        return Panels.Select(p=>new{panel=p.Panel,hits=p.Words.Where(word=>texts.Any(s=>s.Contains(word,StringComparison.Ordinal))).ToArray()})
            .Where(p=>p.hits.Length>0).OrderByDescending(p=>p.hits.Length).Cast<object>().ToArray();
    }
}

internal sealed partial class QxCommand
{
    internal static (string? Target,string[] Wait) Transition(string page,string task,bool upload)
    {
        if (task=="playtest")
        {
            return page switch
            {
                Editor=>("抽屉",[Drawer]),
                Drawer=>("试玩",[Options,Bake,Validation,Progress,Playing]),
                Bake when upload=>("直接上传",[Options,Validation,Progress,Playing]),
                Bake=>throw Invalid("试玩需要官方临时上传。请核实当前测试副本并显式授权 allowTrialUpload。"),
                Options=>("开始游戏",[Playing,Pause,Result,Validation,Bake,EmptyTeam,ReadyTeam]),
                EmptyTeam=>("快速编队",[Party]),
                ReadyTeam=>("开始挑战",[Playing,Pause,Result,Validation]),
                Playing=>(null,[]),
                Pause=>throw Invalid("当前试玩已暂停。请明确选择 resume 或 finish。"),
                Result=>throw Invalid("当前停在结算页。请先 finish。"),
                _=>throw Invalid("尚未确认可继续的试玩入口。")
            };
        }
        if (task=="resume" && page==Pause) return ("继续挑战",[Playing]);
        if (task=="finish")
        {
            return page switch
            {
                Playing=>("Escape",[Pause,Result,Editor]),
                Pause=>("中断挑战",[Result,Editor]),
                Result=>("离开",[Editor,Drawer]),
                Editor or Drawer=>(null,[]),
                _=>throw Invalid("无法确认当前试玩界面，未发送退出操作。")
            };
        }
        throw Invalid("当前不在暂停页。");
    }

    internal static int[] PartySlots(JsonElement args)
    {
        if(!args.TryGetProperty("partySlots",out var requested))return [];
        if(requested.ValueKind!=JsonValueKind.Array || requested.GetArrayLength() is <1 or >4 ||
            requested.EnumerateArray().Any(s=>s.ValueKind!=JsonValueKind.Number || !s.TryGetInt32(out int v) || v<1 || v>30))
            throw Invalid("partySlots 应为 1–4 个 1 到 30 的列表位置。");
        var indices=requested.EnumerateArray().Select(s=>s.GetInt32()).ToArray();
        if(indices.Distinct().Count()!=indices.Length)throw Invalid("编队位置不可重复。");
        return indices;
    }

    private async Task ChooseParty(int[] slots)
    {
        var selected=new List<int>();
        foreach(int slot in slots)
        {
            using var roster=await Scene();
            MatchPage(roster,Party);
            if(!SelectedSlots(roster.Canvas!).SequenceEqual(selected.Order()))
                throw Invalid("当前选人标识和预期不符，未继续修改。");
            var (x,y)=SlotCenter(slot);
            await Click(roster,new Target($"列表位置 {slot}",roster.Layout!.Point(x/960d,y/563d),"roster"));
            selected.Add(slot);
            await Task.Delay(375,stop);
        }
        using var last=await Scene();
        MatchPage(last,Party);
        if(!SelectedSlots(last.Canvas!).SequenceEqual(selected.Order())) throw Invalid("未能核实选人序号，未保存配置。");
        await Click(last,Known(last,"保存配置"));
    }

    private async Task<ToolResult> Trial(string task)
    {
        bool upload = Mcp.Flag(args,"allowTrialUpload")==true;
        string? expected=Mcp.Str(args,"whenPage");
        int[] slots=PartySlots(args);
        int limit=Timeout(85000)+(int)time.ElapsedMilliseconds;
        var visited=new HashSet<string>();
        string[] next=[];
        for (int i=0;i<12;i++)
        {
            stop.ThrowIfCancellationRequested();
            int remaining=limit-(int)time.ElapsedMilliseconds;
            if(remaining<0)throw Invalid("试玩导航到达超时限制。请先读当前页。");
            using var s=next.Length>0?await AwaitPage(remaining,next,task=="playtest" && visited.Contains(Bake) && !visited.Contains(Options)):await Scene();
            if(i==0)MatchPage(s,expected);
            if(s.Sandbox)throw Invalid("试玩须在原神内的千星奇域编辑器执行。");
            if(s.Page==Validation)
            {
                var messages=await s.Text(s.Layout!.Region(192,133,570,262),stop);
                return Report(false,new {code="CG356",message="关卡校验失败。已停在错误列表。",
                    diagnostics=messages.Take(32).Select(t=>t.Text),recovery="检查关卡数据后重新校验"});
            }
            if(s.Page is Progress or Pending)
            {
                next=task=="finish"?[Editor,Drawer,Result]:[Options,Bake,Validation,Playing,Pause,Result,EmptyTeam,ReadyTeam,Rules];
                continue;
            }
            if(s.Page==Rules)
            {
                if(!visited.Add(Rules))throw Invalid("规则窗口仍未关闭，请确认当前画面。");
                var rules=await s.Text(s.Layout!.Region(275,230,429,147),stop);
                var recognized=await s.ConfirmRules(stop);
                if(!recognized || Mcp.Flag(args,"dismissRules")!=true)
                    return Report(false,new {code="CG355",reached=Rules,recognized,
                        instructions=rules.Take(12).Select(t=>t.Text),
                        message=recognized?"已停在关卡规则页。传 dismissRules=true 可关闭并继续。":"未核实规则标题，保留弹窗。"});
                await Click(s,Known(s,"关闭规则"));
                next=[Playing,Pause,Result];
                await Task.Delay(220,stop);
                continue;
            }
            if(task=="resume" && i>0 && s.Page==Playing) return Report(true,new{reached=Playing});
            if(!visited.Add(s.Page))throw Invalid("同一页面第二次出现，避免重复触发。");
            if(s.Page==Party && task=="playtest" && visited.Contains(EmptyTeam) && slots.Length>0 && upload)
            {
                await ChooseParty(slots);
                next=[ReadyTeam];
                continue;
            }
            if(s.Page==EmptyTeam && (slots.Length==0||!upload))
                throw Invalid("当前试玩需要选人。未修改阵容。可在空队页传 partySlots 指定当前列表位置。");
            var transition=Transition(s.Page,task,upload);
            if(transition.Target==null)return Report(true,new{reached=s.Page,verified=true});
            if(transition.Target=="试玩" && !upload)
                throw Invalid("试玩入口可能自动上传测试副本。请核实存档后传 allowTrialUpload=true。");
            if(transition.Target is "开始游戏" or "开始挑战" && !upload)
                throw Invalid("启动测试前须传 allowTrialUpload=true 允许必要的临时上传。");
            if (s.Page is Bake or Result)
            {
                // The buttons appear during a short disabled / fade transition.
                // Re-read before any input. Never retry an already sent click.
                await Task.Delay(s.Page==Bake?480:395,stop);
                using var ready=await Scene();
                MatchPage(ready,s.Page);
                await Click(ready,Known(ready,transition.Target));
            }
            else if (transition.Target=="Escape") await Key(s,"Escape");
            else await Click(s,Known(s,transition.Target));
            next=transition.Wait.Contains(Playing)?[..transition.Wait,Rules]:transition.Wait;
            await Task.Delay(160,stop);
        }
        throw Invalid("试玩流程超出预期步骤。");
    }

    private async Task<ToolResult> Scenario()
    {
        if (!args.TryGetProperty("segments",out var plan) || plan.ValueKind!=JsonValueKind.Array ||
            plan.GetArrayLength() is <1 or >12) throw Invalid("请提供 1–12 个独立验证段。");
        var segments=plan.EnumerateArray().Select(s=>
        {
            string name=Required(s,"name");
            if (!s.TryGetProperty("steps",out var steps))throw Invalid("每个段都必须含 steps。");
            var fields=new Dictionary<string,object?>
            {
                ["window"]=window, ["expectedPid"]=pid, ["profile"]="playtest", ["steps"]=steps, ["view"]="none"
            };
            var request=JsonSerializer.SerializeToElement(fields,Store.Wire);
            DesktopOperation.Preview(request);
            var until=Mcp.Str(s,"untilPage");
            string? cue=Mcp.Str(s,"expectSignal");
            if (until==null && cue==null)throw Invalid("每个段需要 untilPage 或 expectSignal 验收依据。");
            return (name,request,until,cue,timeout:CloneAudio.Number(s,"timeoutMs",3000,100,10000));
        }).ToArray();
        if(Mcp.Flag(args,"start")==true)
        {
            if(Mcp.Flag(args,"allowTrialUpload")!=true)throw Invalid("自动进入试玩须明确允许临时上传。");
            var begin=await Trial("playtest");
            if (!begin.Succeeded)return begin;
        }
        int index=0;
        foreach (var segment in segments)
        {
            using var current=await Scene();
            MatchPage(current,Playing);
            var outcome=await DesktopOperation.Run(segment.request,settings,allowed,stop);
            var data=JsonSerializer.Deserialize<JsonElement>(outcome.Text);
            sent|=outcome.Succeeded || Mcp.Flag(data,"submitted")==true ||
                data.TryGetProperty("steps",out var prior)&&prior.GetArrayLength()>0;
            bool hit=outcome.Succeeded && (segment.cue==null || data.GetProperty("receipt").GetProperty("steps")
                .EnumerateArray().Any(s=>s.TryGetProperty("trigger",out var t)&&Mcp.Str(t,"id")==segment.cue));
            log.Add(new{segment=++index,segment.name,hit,data,elapsedMs=time.ElapsedMilliseconds});
            if (!hit)return Report(false,new {failedSegment=index,expected=segment.cue,recheck=true});
            if (segment.until!=null)
            {
                using var verified=await Await(segment.timeout,segment.until);
            }
        }
        if (Mcp.Flag(args,"finish")==true)
        {
            var end=await Trial("finish");
            if (!end.Succeeded)return end;
        }
        return Report(true,new{verifiedSegments=index});
    }
}
