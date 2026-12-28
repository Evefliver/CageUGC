using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed class DispatchPage
{
    private readonly Window owner;
    private readonly CodeDeskPage sessions;
    private readonly Action toSessions;
    private readonly CancellationToken stop;
    private readonly TextBlock note=Note(),detail=Note(),reason=Note();
    private readonly CheckBox archived=new(){Content="显示已归档",VerticalAlignment=VerticalAlignment.Center,Margin=new(4,0,10,6)};
    private readonly ComboBox routes=new(){MinWidth=235,MaxWidth=450,Margin=new(0,0,8,7)};
    private readonly TextBox memo=new(){MaxLength=1000,TextWrapping=TextWrapping.Wrap,Height=68,AcceptsReturn=true,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new(0,0,0,6)};
    private readonly TextBox progress=new(){Width=63,Text="0",MaxLength=3,Margin=new(0,0,7,7)};
    private readonly ComboBox state=Pick(DispatchBoard.States);
    private readonly DataGrid grid=Ui.Grid(("任务","Title",0),("类别","Category",90),("状态","Status",78),("进度","Progress",65),
        ("工作 AI","Worker",105),("模型","Model",140),("分身","Lease",78));
    private readonly Button save,assign,open;
    private DispatchBoard.State board=new([],[]);
    private DispatchBoard.Suggestion[] suggestions=[];
    private JsonElement lease;
    private long revision;
    private sealed record RowData(DispatchBoard.Card Item,string Lease)
    {
        public string Title=>Item.Title;
        public string Category=>Item.Category;
        public string Status=>Item.Status;
        public string Progress=>Item.Progress;
        public string Worker=>Item.Worker;
        public string Model=>Item.Model;
    }
    internal FrameworkElement Root{get;}
    private DispatchBoard.Card? Selected=>(grid.SelectedItem as RowData)?.Item;
    private sealed record PickItem(string Key,string Value){public override string ToString()=>Value;}
    private static ComboBox Pick(Dictionary<string,string> options)=>new()
    {
        ItemsSource=options.Select(k=>new PickItem(k.Key,k.Value)).ToArray(),DisplayMemberPath="Value",SelectedValuePath="Key",SelectedIndex=0,MinWidth=125,Margin=new(0,0,7,7)
    };
    internal DispatchPage(Window owner,CodeDeskPage sessions,Action toSessions,CancellationToken stop)
    {
        this.owner=owner;this.sessions=sessions;this.toSessions=toSessions;this.stop=stop;
        var panel=new StackPanel{Margin=new(14,10,14,12)};
        Root=Scroll(panel);
        panel.Children.Add(Row(Button("新建任务",()=>Try(NewTask),true),Button("设置分工",()=>Try(Configure)),
            Button("刷新",()=>_=Refresh()),archived));
        panel.Children.Add(note);
        grid.Height=185;
        grid.SelectionMode=DataGridSelectionMode.Single;
        grid.IsReadOnly=true;
        grid.SelectionChanged+=(_,_)=>Try(Select);
        archived.Click+=(_,_)=>_=Refresh();
        panel.Children.Add(grid);
        detail.Margin=new(0,9,0,8);panel.Children.Add(detail);
        var (left,right)=Ui.ResponsiveColumns(panel,725,1,1);
        left.Children.Add(Title("进度与交接"));
        left.Children.Add(Row(state,progress,Note("%")));
        left.Children.Add(memo);
        save=Button("记录进度",()=>Try(Update));
        left.Children.Add(Row(save,Button("查看记录",()=>Try(History))));
        right.Children.Add(Title("分配建议"));
        routes.SelectionChanged+=(_,_)=>Choice();
        right.Children.Add(routes);
        right.Children.Add(reason);
        assign=Button("分配并交接",()=>Try(Assign),true);
        open=Button("带到 AI 会话",()=>Try(Activate));
        right.Children.Add(Row(assign,open));
        right.Children.Add(Note("按分工、负载、租约和同类结果排序。分配只写入本机看板，发送任务需在会话中确认。"));
        Root.Loaded+=(_,_)=>_=Refresh();
        Enable();
    }
    private void Try(Action work)
    {
        try{work();}
        catch(Exception e){Color(note,CageException.From(e,"CG822").Display,"Warning");}
    }
    private static object Run(object request)=>DispatchBoard.Run(TeamOptions.Load().LocalOperator(),JsonSerializer.SerializeToElement(request,Store.Wire));
    private async Task Refresh(string? pick=null)
    {
        long current=++revision;
        var previous=pick??Selected?.Key;
        try
        {
            var options=TeamOptions.Load();
            JsonElement status=default;
            if(options.Enabled&&Sessions.Child()!=null)
            {
                try
                {
                    var reply=await Mcp.Route(null,options.LocalOperator(),BuiltInAssistant.Tool("cage_team",new{action="status"}),stop);
                    if(reply.Succeeded)status=JsonSerializer.Deserialize<JsonElement>(reply.Text);
                }
                catch(CageException){}
            }
            if(stop.IsCancellationRequested||revision!=current)return;
            lease=status;
            board=DispatchBoard.Read();
            var visible=board.Tasks.Where(c=>archived.IsChecked==true||c.Current.State!="archived")
                .OrderByDescending(c=>c.Current.At).Select(c=>new RowData(c,CodeDeskPage.LeaseStatus(status,c.Worker))).ToArray();
            grid.ItemsSource=visible;
            grid.SelectedItem=visible.FirstOrDefault(x=>x.Item.Key==previous)??visible.FirstOrDefault();
            Color(note,visible.Length==0?"用当前会话草稿或手动填写任务。先设置分工，再查看推荐的接入实例与模型。":
                $"共 {visible.Length} 项    ·    进行中 {visible.Count(v=>v.Item.Current.State=="working")}    ·    待处理或交接 {visible.Count(v=>v.Item.Current.State is "queued" or "handoff")}    ·    已配置 {board.Routes.Length} 条分工");
            Select();
        }
        catch(Exception ex){if(!stop.IsCancellationRequested)Color(note,CageException.From(ex,"CG822").Display,"Warning");}
    }
    private void Enable()
    {
        bool ready=Selected is { } task&&task.Current.State!="archived";
        memo.IsEnabled=progress.IsEnabled=state.IsEnabled=save.IsEnabled=ready;
        assign.IsEnabled=ready&&Selected?.Current.State!="done"&&routes.SelectedItem is DispatchBoard.Route;
        open.IsEnabled=ready&&Selected?.Current.State!="done";
    }
    private void Select()
    {
        if(Selected is not { } item)
        {
            detail.Text=memo.Text=reason.Text="";progress.Text="0";routes.ItemsSource=null;Enable();return;
        }
        string summary=item.Text.Length>320?item.Text[..320]+"…":item.Text;
        string author=item.Current.Author switch{"operator"=>"本机用户","local"=>"本机 AI",_=>item.Current.Author};
        detail.Text=$"{item.Title}   ·   第 {item.Revision} 版   ·   {author}   {item.Current.At.LocalDateTime:MM-dd HH:mm}\n{summary}";
        memo.Text=item.Current.Note;
        state.SelectedValue=item.Current.State;
        progress.Text=item.Current.Progress.ToString();
        suggestions=DispatchBoard.Rank(board,item,TeamOptions.Load(),lease,sessions.Candidates);
        routes.ItemsSource=suggestions.Select(s=>s.Choice).ToArray();
        routes.SelectedIndex=suggestions.Length>0?0:-1;
        Choice();
    }
    private void Choice()
    {
        var choice=routes.SelectedItem as DispatchBoard.Route;
        reason.Text=suggestions.FirstOrDefault(r=>r.Choice==choice)?.Reason??
            (Selected==null?"":"没有符合条件的候选。可补充该类别或通用任务的分工。");
        Enable();
    }
    private void Update()
    {
        if(Selected is not { } card)return;
        if(!int.TryParse(progress.Text,out int amount)||amount is <0 or >100)throw new CageException("CG822","进度应为 0–100。");
        if(state.SelectedValue as string=="archived"&&!Ui.Confirm(owner,"归档任务","归档后保留交接记录，任务将变为只读。","归档","取消"))return;
        Run(new{action="task_update",key=card.Key,revision=card.Revision,state=state.SelectedValue as string,progress=amount,note=memo.Text});
        _=Refresh(card.Key);
    }
    private void Assign()
    {
        if(Selected is not { } card||routes.SelectedItem is not DispatchBoard.Route candidate)return;
        if(!Ui.Confirm(owner,"确认分配",$"将「{card.Title}」的任务内容、进度和交接记录分给 {candidate.Label}？当前桌面租约不会改变。","确认分配","取消"))return;
        Run(new{action="task_assign",key=card.Key,revision=card.Revision,to=candidate.Worker,
            provider=candidate.Provider,model=candidate.Model,note=memo.Text});
        _=Refresh(card.Key);
    }
    private void Activate()
    {
        if(Selected is not { } item)return;
        var fresh=(DispatchBoard.Card)Run(new{action="task_read",key=item.Key});
        if(fresh.Revision!=item.Revision)throw new CageException("CG821","任务已变动，请先刷新看板。");
        if(sessions.LoadTask(fresh))toSessions();
    }
    private void History()
    {
        if(Selected is not { } item)return;
        var dialog=Ui.Dialog(owner,item.Title,640,500);
        var body=Ui.Report(item.Text+"\n\n"+string.Join("\n\n",item.History.Append(item.Current).Reverse().Select(h=>
            $"{h.At.LocalDateTime:MM-dd HH:mm}   {h.Author}   {DispatchBoard.States[h.State]} {h.Progress}%   {h.Assignment?.Label}\n{h.Note}")));
        body.Margin=new(16);body.TextWrapping=TextWrapping.Wrap;
        dialog.Content=body;dialog.ShowDialog();
    }
    private void NewTask()
    {
        var dialog=Ui.Dialog(owner,"新建任务",595,480);
        var form=new StackPanel{Margin=new(19)};
        var name=SettingsWindow.Field(form,"任务名","");
        var category=Pick(DispatchBoard.Areas);
        form.Children.Add(Row(category));
        SettingsWindow.Label(form,"任务内容");
        var body=new TextBox{Height=145,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MaxLength=6500,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        form.Children.Add(body);
        form.Children.Add(Note("仅保存在本机共享工作区。不要填写账号、令牌或不应交给协作者的内容。"));
        var issue=Note();form.Children.Add(issue);
        form.Children.Add(Row(Button("添加到看板",()=>
        {
            try
            {
                var item=(DispatchBoard.Card)Run(new{action="task_create",title=name.Text,text=body.Text,area=category.SelectedValue});
                dialog.Close();_=Refresh(item.Key);
            }
            catch(Exception error){Color(issue,error.Message,"Warning");}
        },true),Button("使用会话草稿",()=>body.Text=sessions.Draft),Button("取消",dialog.Close)));
        dialog.Content=Scroll(form);dialog.ShowDialog();
    }
    private void Configure()
    {
        var dialog=Ui.Dialog(owner,"设置分工",605,506);
        var form=new StackPanel{Margin=new(19)};
        var category=Pick(DispatchBoard.Areas.Where(x=>x.Key!="auto").ToDictionary());
        var team=TeamOptions.Load();
        var people=new ComboBox{ItemsSource=new[]{""}.Concat(team.Enabled?team.Workers.Keys.Order():Enumerable.Empty<string>()).ToArray(),
            SelectedIndex=0,MinWidth=154,Margin=new(0,0,8,7)};
        SettingsWindow.Label(form,"任务类别与工作 AI（可选）");form.Children.Add(Row(category,people));
        var preset=sessions.Preferred;
        var provider=SettingsWindow.Field(form,"接入实例",preset.Provider);
        var model=SettingsWindow.Field(form,"模型名称",preset.Model);
        if(preset.Worker!="")people.SelectedItem=preset.Worker;
        form.Children.Add(Note("填写在 AI 会话中已接入的实例和模型，或只选工作 AI。这里只记录名称，不连接模型。"));
        var registered=new ComboBox{Margin=new(0,3,0,8),ItemsSource=board.Routes,SelectedIndex=board.Routes.Length>0?0:-1};
        SettingsWindow.Label(form,"当前分工");form.Children.Add(registered);
        var issue=Note();form.Children.Add(issue);
        void Save(bool remove)
        {
            try
            {
                var choice=remove?registered.SelectedItem as DispatchBoard.Route:
                    DispatchBoard.NewRoute((string)category.SelectedValue,provider.Text,model.Text,people.SelectedItem as string??"");
                if(choice==null||remove&&!Ui.Confirm(dialog,"移除分工",choice.Label,"移除","取消"))return;
                DispatchBoard.Configure(choice,remove);
                dialog.Close();_=Refresh();
            }
            catch(Exception error){Color(issue,error.Message,"Warning");}
        }
        form.Children.Add(Row(Button("添加分工",()=>Save(false),true),Button("移除选中分工",()=>Save(true)),Button("关闭",dialog.Close)));
        dialog.Content=Scroll(form);dialog.ShowDialog();
    }
}
