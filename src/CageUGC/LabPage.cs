using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed class LabPage : IDisposable
{
    internal sealed record Target(string Window,string Title,int Pid,string Process,bool Foreground);
    private sealed record RowEntry(string Time,string Actor,string Action,string Result,string Ms,string Capture,string Ocr,string Input);
    private readonly Window owner;
    private readonly Func<int?> current;
    private readonly TabControl tabs=new();
    private readonly Button show;
    private readonly HistoryPage history;
    private readonly ContentControl workItems=new(){Focusable=false};
    private readonly TextBlock state=Note(),summary=Note(),status=Note();
    private readonly TargetCanvas preview=new();
    private readonly DataGrid timeline=Ui.Grid(("时间","Time",81),("操作者","Actor",100),("工具 / 动作","Action",0),("结果","Result",78),
        ("总耗时","Ms",73),("取图","Capture",65),("识别","Ocr",65),("输入","Input",65));
    private readonly DataGrid stats=Ui.Grid(("分组","Label",0),("次数","Count",56),("未通过","Failed",67),("通过 %","SuccessPercent",75),
        ("取图","Samples",65),("编码图","Images",68),("图片 KiB","KiB",85),("P50","P50",68),("P95","P95",68),("P99","P99",68));
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(360)};
    private readonly ComboBox grouping=new(){ItemsSource=new[]{"按工具","按动作","按成员","按模型标签"},MinWidth=125,SelectedIndex=0,Margin=new(0,0,10,8)};
    private readonly CancellationTokenSource stop=new();
    private readonly TaskPage tasks;
    private ActivityTrace.Snapshot? latest;
    private bool polling,stream;
    private int? lastSession;
    private string? lastGroup;
    internal readonly GraphPage Graph;
    internal DockPanel Root{get;}=Ui.Page("测试中心");

    internal LabPage(Window owner,Func<int?> current)
    {
        this.owner=owner;this.current=current;
        show=Button("显示画面",ToggleStream);
        var monitor=new DockPanel{Margin=new(12)};
        Dock(monitor,Row(show,Button("刷新",()=>_=Tick()),Button("导出记录",Export)));
        Dock(monitor,state);
        var split=new Grid();
        split.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        split.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star)});
        preview.Visibility=Visibility.Collapsed;preview.Height=225;preview.Margin=new(0,0,0,8);
        Grid.SetRow(timeline,1);split.Children.Add(preview);split.Children.Add(timeline);
        monitor.SizeChanged+=(_,e)=>preview.Height=Math.Clamp(e.NewSize.Height*.50,120,430);
        monitor.Children.Add(split);
        var metrics=new DockPanel{Margin=new(12)};
        Dock(metrics,Row(grouping,Button("导出记录",Export)));
        Dock(metrics,summary);
        Dock(metrics,Note("P50、P95、P99 为分身处理耗时（毫秒）。取图按捕获阶段或实时采样计，图片大小为编码后体积。模型标签由接入方提供。"),System.Windows.Controls.Dock.Bottom);
        metrics.Children.Add(stats);grouping.SelectionChanged+=(_,_)=>_=Tick();
        history=new(owner,this);
        tasks=new(owner,this);
        workItems.Content=tasks.Root;
        Graph=new(owner);
        var anchors=new AnchorPage(this);
        tabs.Items.Add(new TabItem{Header="运行监视",Content=monitor});
        tabs.Items.Add(new TabItem{Header="测试步骤",Content=workItems});
        tabs.Items.Add(new TabItem{Header="锚点标注",Content=anchors.Root});
        tabs.Items.Add(new TabItem{Header="节点图",Content=Graph.Root});
        tabs.Items.Add(new TabItem{Header="性能",Content=metrics});
        tabs.SelectionChanged+=(_,e)=>
        {
            if(e.OriginalSource!=tabs)return;
            if(tabs.SelectedIndex!=0&&stream)ToggleStream();
            status.Text="";_=Tick();
        };
        Dock(Root,status,System.Windows.Controls.Dock.Bottom);
        Root.Children.Add(tabs);
        timer.Tick+=(_,_)=>_=Tick();
        Root.Loaded+=(_,_)=>{timer.Start();_=Tick();};
        Root.Unloaded+=(_,_)=>{timer.Stop();if(stream)ToggleStream();};
    }
    private void ToggleStream()
    {
        stream=!stream;
        preview.Visibility=stream?Visibility.Visible:Visibility.Collapsed;
        if(!stream)preview.Show(null);
        show.Content=stream?"隐藏画面":"显示画面";_=Tick();
    }
    internal void History()=>workItems.Content=history.Root;
    internal void Editor()=>workItems.Content=tasks.Root;
    internal void UseSteps(object steps){tasks.SetSteps(steps);tabs.SelectedIndex=1;Editor();}
    internal void Select(int tab)=>tabs.SelectedIndex=tab;
    private async Task<ToolResult> Send(string tool,object args)
    {
        int selected=current()??throw new CageException("CG112","尚未连接分身。");
        var reply=await SessionPipe.Request(selected,BuiltInAssistant.Tool(tool,args),actor:TeamOptions.Load().LocalOperator(),cancellation:stop.Token);
        if(current()!=selected)throw new CageException("CG101","分身已切换，请重新观察。");
        if(reply.IsError)
        {
            var error=JsonSerializer.Deserialize<JsonElement>(reply.Text);
            throw new CageException(Mcp.Str(error,"code")??"CG360",Mcp.Str(error,"message")??"请求失败。");
        }
        return reply;
    }
    internal Task<ToolResult> Call(object args)=>Send(Checkpoint.Name,args);
    internal async Task<Target> Foreground()
    {
        var reply=await Send("cage_windows",new {});
        var all=JsonSerializer.Deserialize<Target[]>(reply.Text,Store.Wire)!;
        return all.FirstOrDefault(x=>x.Foreground)??throw new CageException("CG302","分身前台窗口暂不可用。");
    }
    internal async Task<byte[]> Frame(Target target,bool compact)
    {
        var result=await Call(new{action="frame",window=target.Window,compact});
        if(result.Image==null||Mcp.Num(JsonSerializer.Deserialize<JsonElement>(result.Text),"pid")!=target.Pid)
            throw new CageException("CG302","画面来源已更换。");
        return Convert.FromBase64String(result.Image);
    }
    private async Task Tick()
    {
        if(polling||stop.IsCancellationRequested||!Root.IsVisible||owner.WindowState==WindowState.Minimized||tabs.SelectedIndex is not (0 or 4))return;
        polling=true;
        try
        {
            var selected=current();
            if(selected==null)
            {
                preview.Show(null);state.Text="连接分身后即可查看正在执行的动作和最近请求。";
                summary.Text="需要连接分身后采样。";latest=null;timeline.ItemsSource=stats.ItemsSource=null;
                return;
            }
            string group=grouping.SelectedIndex switch{1=>"action",2=>"actor",3=>"model",_=>"tool"};
            var result=await Call(new{action="timeline",limit=512,group});
            var data=JsonSerializer.Deserialize<ActivityTrace.Snapshot>(result.Text,Store.Wire)!;
            bool changed=lastSession!=selected||latest?.Sequence!=data.Sequence||lastGroup!=group;
            lastSession=selected;lastGroup=group;latest=data;
            var currentAction=data.Now.OrderByDescending(n=>n.Step>0).FirstOrDefault();
            Color(state,currentAction!=null?$"执行中   {currentAction.Actor}  ·  {McpCatalog.TitleOf(currentAction.Tool)}  {ActivityTrace.DisplayAction(currentAction.Action)}"+
                (currentAction.Step==0?"":"   第 "+currentAction.Step+" 步")+(currentAction.Held==null?"":"   按住 "+currentAction.Held):
                data.Paused?"AI 已暂停":"空闲   ·   仅记录操作类型和计时，不记录输入的文字与画面。",currentAction==null?"Muted":"Accent");
            if(changed)
            {
                timeline.ItemsSource=data.Recent.Select(t=>new RowEntry(t.At.LocalDateTime.ToString("HH:mm:ss"),
                    t.Actor,McpCatalog.TitleOf(t.Tool)+"  "+ActivityTrace.DisplayAction(t.Action),t.Ok==true?"通过":t.Code??"未核实",
                    t.Timing.WorkerMs.ToString("0.0"),t.Timing.CaptureMs.ToString("0.0"),t.Timing.RecognitionMs.ToString("0.0"),t.Timing.InputMs.ToString("0.0"))).ToArray();
                stats.ItemsSource=data.Groups.Select(g=>new{Label=g.Label.StartsWith("cage_",StringComparison.Ordinal)?
                    McpCatalog.TitleOf(g.Label.Split(' ')[0])+" "+ActivityTrace.DisplayAction(g.Label.Split(' ').ElementAtOrDefault(1)):g.Label,
                    g.Count,g.Failed,g.SuccessPercent,g.Samples,g.Images,KiB=Math.Round(g.ImageBytes/1024.0,1),g.P50,g.P95,g.P99}).ToArray();
                var totals=ActivityTrace.Stats("",data.Recent);
                summary.Text=$"最近 {totals.Count} 次    ·    未通过 {totals.Failed}    ·    P50 {totals.P50:0.0}    P95 {totals.P95:0.0}    P99 {totals.P99:0.0}";
            }
            status.Text="";timer.Interval=TimeSpan.FromMilliseconds(stream?230:currentAction==null?850:330);
            if(stream&&Root.IsVisible&&tabs.SelectedIndex==0)
            {
                var bytes=await Frame(await Foreground(),true);
                if(stream&&Root.IsVisible&&tabs.SelectedIndex==0)preview.Show(StudioUi.Image(bytes),currentAction);
            }
        }
        catch(Exception ex)
        {
            preview.Show(null);
            if(!stop.IsCancellationRequested)Color(status,CageException.From(ex).Display,"Warning");
            timer.Interval=TimeSpan.FromMilliseconds(1600);
        }
        finally{polling=false;}
    }
    internal async void Export()
    {
        try
        {
            var data=latest;
            if(current()!=null)
                data=JsonSerializer.Deserialize<ActivityTrace.Snapshot>((await Call(new{action="timeline",limit=512})).Text,Store.Wire);
            if(data==null)throw new CageException("CG360","还没有可导出的记录。");
            var dialog=new SaveFileDialog{Title="另存脱敏验收记录",FileName="CageUGC-验收-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".zip",Filter="ZIP|*.zip",OverwritePrompt=false};
            if(dialog.ShowDialog(owner)!=true)return;
            ActivityTrace.Export(dialog.FileName,data,tasks.Last);
            Color(status,"已导出计时表、操作结果和散列清单。未导出输入内容、画面、窗口名或账号信息。","Success");
        }
        catch(Exception ex){Color(status,CageException.From(ex).Display,"Warning");}
    }
    public void Dispose(){timer.Stop();stop.Cancel();}
}
