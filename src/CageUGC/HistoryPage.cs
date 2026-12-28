using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed class HistoryPage
{
    private sealed record Row(RunArchive.Entry Record)
    {
        public string Time=>Record.At.LocalDateTime.ToString("MM-dd HH:mm:ss");
        public string Build=>Record.Build;
        public string Title=>string.IsNullOrEmpty(Record.CaseName)?"方案 "+Record.Plan[..6]:Record.CaseName;
        public string Progress=>$"{Record.Receipt.Completed}/{Record.Receipt.Count}";
        public string Ms=>Record.Ms.ToString("0.#");
        public string Result=>(Record.Resumed?"续跑 · ":"")+(Record.Receipt.Passed?"通过":Record.Receipt.Failure??"停止");
        public string Local=>string.Join("、",new[]{Record.TemplateHash!=null?"步骤":"",Record.PictureHash!=null?"截图":""}.Where(x=>x!=""));
        public override string ToString()=>$"{Time}  {Build}  {Result}";
    }
    private readonly Window owner;
    private readonly LabPage lab;
    private readonly DataGrid grid=Ui.Grid(("时间","Time",120),("用例","Title",0),("版本","Build",164),("步骤","Progress",68),
        ("结果","Result",110),("耗时 (ms)","Ms",92),("附件","Local",88));
    private readonly ComboBox earlier=new(){MinWidth=218,MaxWidth=345,Margin=new(0,0,10,6)};
    private readonly TextBox filter=new(){MinWidth=147,MaxWidth=208,Margin=new(0,0,8,6),ToolTip="查找用例或构建号"};
    private readonly TextBox output=Ui.Report();
    private readonly Button reload,show;
    private readonly TextBlock summary=Note();
    private Row[] records=[];
    internal DockPanel Root{get;}=new(){Margin=new(12)};
    private Row? Selected=>grid.SelectedItem as Row;
    internal HistoryPage(Window owner,LabPage lab)
    {
        this.owner=owner;this.lab=lab;
        reload=Button("载入为草稿",()=>Try(Replay));
        show=Button("查看截图",()=>Try(ShowFrame));
        Dock(Root,Row(Button("返回步骤",lab.Editor),Note("筛选   "),filter,Button("刷新",()=>Try(Refresh)),reload,show,Button("转为协作任务",()=>Try(Handoff))));
        Dock(Root,summary);
        var content=new Grid();
        content.RowDefinitions.Add(new(){Height=new GridLength(1.2,GridUnitType.Star)});
        content.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
        var comparison=new DockPanel{Margin=new(0,9,0,0)};
        Dock(comparison,Row(Note("与同方案的记录比较   "),earlier));
        comparison.Children.Add(output);
        Grid.SetRow(comparison,1);
        content.Children.Add(grid);content.Children.Add(comparison);
        Root.Children.Add(content);
        grid.SelectionMode=DataGridSelectionMode.Single;
        grid.IsReadOnly=true;
        grid.SelectionChanged+=(_,_)=>Try(Select);
        earlier.SelectionChanged+=(_,_)=>Try(Describe);
        filter.TextChanged+=(_,_)=>Try(Apply);
        Root.Loaded+=(_,_)=>Try(Refresh);
    }
    private void Try(Action call)
    {
        try{call();}
        catch(Exception e){Color(summary,CageException.From(e,"CG360").Display,"Warning");}
    }
    private void Refresh()
    {
        records=RunArchive.Recent(512,all:true).Select(t=>new Row(t)).ToArray();
        Apply();
    }
    private void Apply()
    {
        var match=filter.Text.Trim();
        var filtered=records.Where(r=>r.Title.Contains(match,StringComparison.OrdinalIgnoreCase)||
            r.Build.Contains(match,StringComparison.OrdinalIgnoreCase)).ToArray();
        string? id=Selected?.Record.Id;
        grid.ItemsSource=filtered;
        grid.SelectedItem=filtered.FirstOrDefault(r=>r.Record.Id==id)??filtered.FirstOrDefault();
        Select();
    }
    private void Select()
    {
        var item=Selected?.Record;
        reload.IsEnabled=item?.TemplateHash!=null;
        show.IsEnabled=item?.PictureHash!=null;
        var same=records.Where(r=>r.Record.Plan==item?.Plan).ToArray();
        var full=same.Where(r=>!r.Record.Resumed).ToArray();
        int passed=full.Count(r=>r.Record.Receipt.Passed);
        Color(summary,item==null?"暂无匹配的记录。执行测试后，近期步骤结果与耗时会出现在这里。":
            $"最近 {records.Length} 条中，同方案从头执行 {full.Length} 次，通过 {passed} 次"+
            (full.Length>0?$"（{(double)passed/full.Length:P0}）":"")+$"    ·    续跑 {same.Length-full.Length} 次");
        var matches=same.Where(r=>r.Record.At<item!.At).ToArray();
        earlier.ItemsSource=matches;
        earlier.IsEnabled=matches.Length>0;
        earlier.SelectedItem=matches.FirstOrDefault(r=>r.Record.Receipt.Passed&&!r.Record.Resumed)??matches.FirstOrDefault();
        Describe();
    }
    private void Describe()
    {
        if(Selected is not { } row){output.Text="";return;}
        var item=row.Record;
        var lines=new List<string>();
        if(earlier.SelectedItem is Row baseline&&baseline.Record.Plan==item.Plan)
        {
            var diff=RunArchive.Compare(baseline.Record,item);
            lines.Add(diff.DeltaMs is { } change?$"步骤总耗时变化 {change:+0.##;-0.##;0} ms"+
                (diff.DeltaPercent is { } p?$"（{p:+0.#;-0.#;0}%）":""):
                "只有两次都从头运行并通过，才比较步骤总耗时。");
        }
        else lines.Add("还没有可对比的同方案记录。");
        lines.Add($"记录 {item.Id}    ·    {row.Build}    ·    {row.Result}");
        foreach(var step in item.Receipt.Steps)
        {
            var prior=(earlier.SelectedItem as Row)?.Record.Receipt.Steps.FirstOrDefault(x=>x.Index==step.Index);
            string reference=prior==null?"":$"    上次 {(prior.Ok?"通过":"停止")} {prior.Ms:0.#} ms";
            lines.Add($"{step.Index:00}   {ActivityTrace.DisplayAction(step.Action)}    {(step.Ok?"通过":"停止")}  {step.Ms:0.#} ms {step.Code}{reference}");
        }
        if(item.Receipt.Failure is { } code)lines.Add(AgentGuide.Recovery(code));
        output.Text=string.Join(Environment.NewLine,lines);
    }
    private void Replay()
    {
        if(Selected is not { } row)return;
        var file=RunArchive.FileFor(row.Record,".steps");
        if(!Ui.Confirm(owner,"载入步骤","替换当前测试草稿。原有参数值不会填入，下一次执行前需要重新预检。","载入","取消"))return;
        lab.UseSteps(JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(file),Store.Wire));
    }
    private void ShowFrame()
    {
        if(Selected is not { } row)return;
        var dialog=Ui.Dialog(owner,"测试结束截图",1024,658);
        var bytes=File.ReadAllBytes(RunArchive.FileFor(row.Record,".png"));
        dialog.Content=new Image{Source=StudioUi.Image(bytes),Stretch=Stretch.Uniform};
        dialog.ShowDialog();
    }
    private void Handoff()
    {
        if(Selected is not { } row)return;
        var item=row.Record;
        string text=$"{row.Title}  {row.Build}\n{row.Result}，完成 {row.Progress} 步，总计 {row.Ms} ms。\n记录 {item.Id}。"+
            (item.Receipt.RetryRequired?"上一步可能已经提交，请先观察，不要直接重试。":"");
        if(!Ui.Confirm(owner,"添加协作任务",text+"\n\n只把上述摘要添加到本机看板，不附截图或输入内容。","添加到看板","取消"))return;
        DispatchBoard.Run(TeamOptions.Load().LocalOperator(),JsonSerializer.SerializeToElement(new{action="task_create",
            title="复核 · "+row.Title,text,area="playtest"}));
        Color(summary,"已添加到「多 AI 协作 › 任务看板」。","Success");
    }
}
