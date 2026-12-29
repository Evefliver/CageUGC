using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed class SimulatorPage : IDisposable
{
    private readonly Window owner;
    private readonly bool worker;
    private readonly Func<int?> session;
    private readonly Action back;
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? live;
    private readonly UpdateChannel updates;
    private bool updating;
    private readonly TabControl tabs=new();
    private readonly ComboBox projects=new(){MinWidth=190,MaxWidth=320,Margin=new(0,0,7,7),ToolTip="选择模拟器工程"};
    private readonly TextBlock status=Note(),version=Note(),hint=Note(),center=Title("连接分身后启动模拟器，或选择已保存的工程。");
    private readonly Button prepare,repair,rollback,refresh,follow;
    private readonly CheckBox automatic=new(){Content="跟随原项目自动更新",Margin=new(0,5,0,8)};
    private readonly Grid screen=new(){ClipToBounds=true};
    private readonly Image view=new(){Stretch=Stretch.Uniform};
    private SimulatorServer? reader;
    private WebView2? archive;
    private bool synchronized,disposed,localSource;
    private StudioLens? lens;
    private string? source;
    private int pixelWidth,pixelHeight;
    private long sequence;
    private bool minimized;
    private int? boundSession;
    private readonly SemaphoreSlim lensGate=new(1,1);
    private bool Local => worker || (localSource && SimulatorWindow.Running);
    private readonly SplatPage splats;
    internal DockPanel Root {get;}=Ui.Page("2D 模拟器");
    internal bool Busy=>updates.Busy||splats.Busy;

    internal SimulatorPage(Window owner,bool worker,Func<int?> session,Action back,UpdateChannel? channel=null)
    {
        this.owner=owner;this.worker=worker;this.session=session;this.back=back;
        updates=channel??new UpdateChannel("模拟器");
        splats=new(owner,project=>{Refresh(project);tabs.SelectedIndex=0;_=Open(project,true,true);},()=>tabs.SelectedIndex=2);
        prepare=Button("安装模拟器",()=>_=Update("install"),true);
        repair=Button("重新安装",()=>_=Update("repair"));
        rollback=Button("回退上次版本",()=>Try(Rollback));
        refresh=Button("检查版本",()=>_=Update("check"));
        automatic.Click+=(_,_)=>Try(()=>{SimulatorPackages.SetAutomatic(automatic.IsChecked==true);Refresh();});
        center.VerticalAlignment=VerticalAlignment.Center;center.HorizontalAlignment=HorizontalAlignment.Center;
        center.TextAlignment=TextAlignment.Center;center.Margin=new(18);
        center.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        RenderOptions.SetBitmapScalingMode(view,BitmapScalingMode.HighQuality);
        screen.Children.Add(center);screen.Children.Add(view);
        var livePage=new DockPanel {Margin=new(12)};
        follow=Button("跟随分身",ToggleFollow);
        var manage=new Button{Content="工程管理 ▾",Padding=new(12,6,12,6),Margin=new(0,0,7,7),MinHeight=31,
            ToolTip="导入副本、刷新列表、打开工程目录"};
        manage.Click+=(_,_)=>ProjectMenu(manage);
        var edit=Button("编辑选中工程",()=>_=Open(Selected(),true));
        var play=Button("分身试玩",()=>_=Open(Selected(),true,true));
        var saved=Button("预览存档",()=>_=Saved());
        edit.IsEnabled=play.IsEnabled=saved.IsEnabled=false;
        projects.SelectionChanged+=(_,_)=>edit.IsEnabled=play.IsEnabled=saved.IsEnabled=Selected()!=null;
        Dock(livePage,Row(Button(worker?"打开模拟器":"在分身打开",()=>_=Open(null),true),
            Button("独立预览与圈点",()=>_=ShowLens(),true),follow,Button("返回编辑器",()=>_=ActivateEditor()),manage));
        Dock(livePage,Row(projects,edit,play,saved));
        Dock(livePage,hint,System.Windows.Controls.Dock.Bottom);
        var matte=new Border {Child=screen,BorderThickness=new(1),CornerRadius=new(8),Padding=new(4),Margin=new(0,2,0,6)};
        matte.SetResourceReference(Border.BackgroundProperty,"Canvas");matte.SetResourceReference(Border.BorderBrushProperty,"Line");
        livePage.Children.Add(matte);
        var components=Scroll(Stack(
            Card(Title("千星沙箱模拟器"),version,new UpdateMeter(updates),Row(prepare,refresh,repair,rollback,Button("独立预览与圈点",()=>_=ShowLens())),automatic,
                Note("跨版本更新为实验性功能。新组件在独立目录中安装，检查通过后下次启动生效。回退后会暂停自动更新。")),
            Card(Title("本地组件与数据"),
                Note("首次安装从原项目核对版本并从 npm 下载。需要 Node.js 22 或更高版本，缺少时会在 Cage 数据目录内单独准备，不改系统配置。"),
                Note("网页只监听本机。工程、拟合结果和组件分别存放。仅打开可信存档，试玩会执行工程中的 Lua。"),
                Row(Button("打开数据目录",()=>Try(()=>OpenFolder(SimulatorPackages.Root))),
                    Button("模拟器原项目",()=>Visit(SimulatorPackages.Repo)),Button("图元工具原项目",()=>Visit("BillGoldenWater/mw_splat")))),
            Card(Title("两种预览"),
                Note("「独立预览与圈点」使用当前分身的编辑器，未连接时在本机启动。标记同步到编辑器，不写入存档。独立窗口打开时切换页面仍可查看。"),
                Note("「预览存档」在本页打开独立只读视图，跟随磁盘变化，可从页面单独试玩。"))));
        components.Margin=new(12);
        tabs.Items.Add(new TabItem{Header="编辑与预览",Content=livePage});
        tabs.Items.Add(new TabItem{Header="图元拼图",Content=splats.Content});
        tabs.Items.Add(new TabItem{Header="组件与更新",Content=components});
        tabs.SelectionChanged+=(_,e)=>
        {
            if(e.OriginalSource!=tabs)return;
            if(tabs.SelectedIndex==0&&synchronized&&Root.IsVisible&&live==null)Mirror();
            if(tabs.SelectedIndex==2)Try(()=>Refresh());
        };
        Dock(Root,status,System.Windows.Controls.Dock.Bottom);
        Root.Children.Add(tabs);
        Root.Loaded+=(_,_)=>Try(()=>
        {
            Refresh();
            if(!automatic.IsEnabled&&!updates.Busy)
            {
                if(tabs.SelectedIndex==0)tabs.SelectedIndex=2;
                Color(status,"安装一次即可从分身打开。图元拟合也可单独使用。");
            }
            else if(tabs.SelectedIndex==0&&(synchronized||worker&&SimulatorWindow.Running||!worker&&session()!=null))Mirror();
        });
        Root.IsVisibleChanged+=(_,_)=>{if(Root.IsVisible&&Root.IsLoaded&&!disposed)Try(()=>Refresh());};
        updates.Changed+=UpdateChanged;
        Root.Unloaded+=(_,_)=>{if(lens==null)StopPreview(keep:true);};
    }
    private void ProjectMenu(Button button)
    {
        var menu=new ContextMenu { PlacementTarget=button, Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
            Padding=new(4),MinWidth=144, Background=Ui.Brush("Surface"), BorderBrush=Ui.Brush("Line"), Foreground=Ui.Brush("Ink") };
        void Add(string name,Action action)
        {
            var item=new MenuItem{Header=name};
            item.Click+=(_,_)=>Try(action);
            menu.Items.Add(item);
        }
        Add("导入副本",Import);
        Add("刷新列表",()=>Refresh());
        Add("打开工程目录",()=>OpenFolder(SimulatorPackages.Projects));
        if(archive!=null)Add("关闭存档预览",()=>StopPreview());
        menu.IsOpen=true;
    }
    private void ToggleFollow()
    {
        if(lens!=null){lens.Shell.Activate();return;}
        if(synchronized && live!=null)StopPreview();
        else Mirror();
    }
    private string? Selected()=>projects.SelectedItem as string;
    private void Visit(string repo)=>Try(()=>{using var link=Process.Start(new ProcessStartInfo("https://github.com/"+repo){UseShellExecute=true});});
    private void Error(Exception e)=>Color(status,e is OperationCanceledException?"本次操作已取消。":CageException.From(e).Display,"Warning");
    private void Try(Action work){try{work();}catch(Exception ex){Error(ex);}}
    private void UpdateChanged()
    {
        if(disposed||updating==updates.Busy)return;
        updating=updates.Busy;
        Try(()=>Refresh());
    }
    private void Refresh(string? selected=null)
    {
        StudioInstall info;
        try{info=SimulatorPackages.Read();}
        catch(CageException e)
        {
            version.Text=e.Message;
            repair.IsEnabled=!updates.Busy;
            automatic.IsEnabled=prepare.IsEnabled=rollback.IsEnabled=refresh.IsEnabled=false;
            return;
        }
        bool ready=info.Active?.Ready==true;
        version.Text=(ready?$"已安装   {info.Active!.Label}":"尚未安装")+
            (info.Checked is { } at?$"    ·    {at.LocalDateTime:MM-dd HH:mm}  {info.LastResult}":"")+
            (info.Previous is {Ready:true} prev?$"\n可回退版本   {prev.Label}":"");
        prepare.Content=ready?"检查并更新":"安装模拟器";
        prepare.IsEnabled=refresh.IsEnabled=!updates.Busy;
        repair.IsEnabled=info.Active!=null&&!updates.Busy;automatic.IsEnabled=ready&&!updates.Busy;
        rollback.IsEnabled=info.Previous is {Ready:true}&&!updates.Busy;
        automatic.IsChecked=info.Automatic;
        selected??=Selected();
        projects.ItemsSource=SimulatorFiles.List();
        projects.SelectedItem=selected;
        if(Selected()==null&&projects.Items.Count>0)projects.SelectedIndex=0;
        splats.SyncSetup(ready);
    }
    private async Task Update(string action)
    {
        if(updates.Busy)return;
        try
        {
            if(action=="install" && SimulatorPackages.Read().Active==null &&
                !Ui.Confirm(owner,"安装 2D 模拟器","将下载原项目的网页编辑器和 MCP，缺少 Node.js 时单独安装其运行环境。完成后默认跟随上游更新，可随时关闭。",
                    "安装","取消"))return;
            using var progress=updates.Begin("查询模拟器版本",lifetime.Token);
            Refresh();
            var token=progress.Token;
            if(action=="check")
            {
                Color(status,"正在核对上游…");
                var latest=await SimulatorPackages.Check(token);
                Color(status,"上游 "+latest.Label+(latest.Matches(SimulatorPackages.Read().Active)?"   ·   已是最新版":"   ·   可安装"),"Success");
            }
            else Color(status,await Task.Run(()=>SimulatorPackages.Update(false,token,progress,action=="repair"),token),"Success");
        }
        catch(Exception ex){Error(ex);}
        finally{if(!disposed)Try(()=>Refresh());}
    }
    private void Rollback()
    {
        if(!Ui.Confirm(owner,"回退模拟器","切回上次的组件并暂停自动更新，已打开的工程不受影响。","回退","取消"))return;
        var change=SimulatorPackages.Rollback();
        Refresh();Color(status,$"下次启动使用 {change.Active!.Label}。","Success");
    }
    private void Import()
    {
        var dialog=new OpenFileDialog {Title="导入 2D 模拟器完整存档",Filter="模拟器存档|*.save.json;*.json",CheckFileExists=true};
        if(dialog.ShowDialog(owner)!=true)return;
        Refresh(SimulatorFiles.Import(dialog.FileName));Color(status,"已导入副本，原文件保持不变。","Success");
    }

    private async Task<ToolResult> Request(string action,CancellationToken stop,string? path=null)
    {
        var call=BuiltInAssistant.Tool(SimulatorTool.Name,new{action,path,png=true});
        var result=Local?await SimulatorTool.Run(Mcp.Arguments(call),true,stop,manual:true):
            await SessionPipe.Request(session()??throw new CageException("CG585","请先从主桌面连接分身，或选择「预览存档」。"),
                call,actor:TeamOptions.Load().LocalOperator(),cancellation:stop);
        if(result.IsError)
        {
            var problem=JsonSerializer.Deserialize<JsonElement>(result.Text);
            throw new CageException(Mcp.Str(problem,"code")??"CG585",Mcp.Str(problem,"message")??"分身连接失败。");
        }
        return result;
    }
    private async Task Open(string? project,bool require=false,bool preview=false)
    {
        try
        {
            if(SimulatorPackages.Read().Active?.Ready!=true){tabs.SelectedIndex=2;return;}
            if(require&&project==null)throw new CageException("CG586","请先选择一个工程。");
            if(!worker&&localSource&&SimulatorWindow.Running && session()!=null)
                throw new CageException("CG585","请先保存并关闭本机编辑器，再切换到分身。");
            localSource=!worker && session()==null;
            Color(status,"正在准备编辑器…","Accent");
            await Request(preview?"preview":"open",lifetime.Token,project);
            if(disposed||!Root.IsVisible||tabs.SelectedIndex!=0)return;
            Color(status,"编辑器已就绪。保存到工程目录后，可在本页查看独立存档。","Success");Mirror();
        }
        catch(Exception ex){Error(ex);}
    }
    private async Task ShowLens()
    {
        try{await OpenLens(lifetime.Token);}
        catch(Exception ex){Error(ex);if(!disposed)Ui.Alert(owner,"独立预览",ex.Message,AlertKind.Warning);}
    }
    private async Task OpenLens(CancellationToken stop)
    {
        if(!await lensGate.WaitAsync(0,stop))throw new CageException("CG585","预览正在打开。");
        try
        {
            if(SimulatorPackages.Read().Active?.Ready!=true){tabs.SelectedIndex=2;throw new CageException("CG585","请先安装 2D 模拟器。");}
            if(lens!=null && source!=null){
                if(lens.Shell.WindowState==WindowState.Minimized)lens.Shell.WindowState=WindowState.Normal;
                lens.Shell.Activate();return;
            }
            localSource=!worker && (session()==null || SimulatorWindow.Running);
            if(localSource && !SimulatorWindow.Running)await SimulatorWindow.Open(stop);
            else await Request("open",stop);
            stop.ThrowIfCancellationRequested();
            if(disposed)return;
            if(lens==null)
            {
                lens=new StudioLens(async (kind,x,y,u,v)=>{await Mark(kind,x,y,u,v,lifetime.Token);},()=>_=ActivateEditor());
                lens.Shell.Closed+=(_,_)=>{lens=null;follow.Content="停止跟随";if(!disposed&&!Root.IsVisible)StopPreview(keep:true);};
            }
            lens.Shell.WindowState=WindowState.Maximized;lens.Shell.Show();lens.Shell.Activate();Mirror();
        }
        finally{lensGate.Release();}
    }
    private async Task<ToolResult> Mark(string kind,int x,int y,int endX,int endY,CancellationToken stop)
    {
        if(source==null || boundSession!=(Local?Sessions.Current:session()))throw new CageException("CG585","请等当前画面刷新。");
        var call=BuiltInAssistant.Tool(SimulatorTool.Name,new{action="ink",kind,x,y,endX,endY,width=pixelWidth,height=pixelHeight,source});
        var result=Local?await SimulatorTool.Run(Mcp.Arguments(call),true,stop,manual:true):
            await SessionPipe.Request(boundSession!.Value,call,actor:TeamOptions.Load().LocalOperator(),cancellation:stop);
        if(result.IsError)throw new CageException("CG585",Mcp.Str(JsonSerializer.Deserialize<JsonElement>(result.Text),"message")??"标记失败。");
        return result;
    }
    internal async Task<ToolResult> LensCommand(JsonElement a,CancellationToken stop)
    {
        string action=SetupCoach.Need(a,"action");
        if(action=="open")await OpenLens(stop);
        if(action=="close")lens?.Shell.Close();
        if(action=="zoom")
        {
            int percent=SetupCoach.Number(a,"percent");
            if(lens==null||percent is >0 and <25)throw new CageException("CG585","先打开独立预览。缩放为 0（适应）或 25 至 400。");
            lens.Zoom(percent);
        }
        if(action=="frame")
        {
            if(lens==null||source==null)throw new CageException("CG585","请先打开预览并等待画面就绪。");
            return await Request("frame",stop);
        }
        if(action is "point" or "circle" or "arrow" or "clear" or "undo")
        {
            if(lens==null||source==null||source!=Mcp.Str(a,"source")||pixelWidth!=Mcp.Num(a,"width")||pixelHeight!=Mcp.Num(a,"height"))
                throw new CageException("CG585","请先打开预览，使用最新 frame 的 source、width、height。");
            int x=action is "undo" or "clear"?0:SetupCoach.Number(a,"x");
            int y=action is "undo" or "clear"?0:SetupCoach.Number(a,"y");
            return await Mark(action,x,y,action is "circle" or "arrow"?SetupCoach.Number(a,"endX"):x,
                action is "circle" or "arrow"?SetupCoach.Number(a,"endY"):y,stop);
        }
        return ToolResult.From(new{ok=true,opened=lens!=null,ready=source!=null,source,width=pixelWidth,height=pixelHeight,sequence,
            session=boundSession,local=Local,minimized,format="png",installed=SimulatorPackages.Read().Active?.Ready==true});
    }

    private async Task ActivateEditor()
    {
        try {await Request("focus",lifetime.Token);if(!Local)back();}
        catch(Exception ex){Error(ex);lens?.Interrupted(ex.Message,false);}
    }
    private void StopPreview(bool keep=false)
    {
        live?.Cancel();live?.Dispose();live=null;
        if(archive!=null){screen.Children.Remove(archive);archive.Dispose();archive=null;}
        reader?.Dispose();reader=null;
        follow.Content="跟随分身";
        DisplayHint(keep?"连接分身后启动模拟器，或选择已保存的工程。":"预览已停止。分身中的模拟器会继续运行。");
        if(!keep){synchronized=false;hint.Text="";}
    }
    private void DisplayHint(string text)
    {
        minimized=false;source=null;boundSession=null;pixelWidth=pixelHeight=0;sequence=0;lens?.Update(null,text);view.Source=null;center.Visibility=Visibility.Visible;center.Text=text;
    }
    private async void Mirror()
    {
        if(disposed)return;
        StopPreview();synchronized=true;follow.Content=lens==null?"停止跟随":"查看独立窗口";
        live=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var stop=live.Token;
        center.Text="等待分身中的 2D 模拟器…";
        hint.Text="同步当前编辑与试玩画面，操作请返回分身。";
        try
        {
            long last=-2000;
            var clock=Stopwatch.StartNew();
            bool polling=false;
            while(!stop.IsCancellationRequested)
            {
                if(lens?.Visible!=true && (!Root.IsVisible || tabs.SelectedIndex!=0 || owner.WindowState==WindowState.Minimized)){await Task.Delay(600,stop);continue;}
                try
                {
                    if(!Local&&session()==null)
                    {
                        DisplayHint("连接分身后可实时查看编辑器。也可以预览本地存档。");
                        await Task.Delay(1700,stop);continue;
                    }
                    if(!polling)
                    {
                        var details=JsonSerializer.Deserialize<JsonElement>((await Request("status",stop)).Text);
                        stop.ThrowIfCancellationRequested();
                        if(Mcp.Flag(details,"running")!=true)
                        {
                            DisplayHint("点击「"+(worker?"打开模拟器":"在分身打开")+"」开始编辑，或选择已有工程。");
                            await Task.Delay(1350,stop);continue;
                        }
                        polling=true;
                    }
                    var start=clock.ElapsedMilliseconds;
                    var targetSession=Local?Sessions.Current:session();
                    var result=await Request("frame",stop);
                    if(result.Image==null)throw new CageException("CG585","没有可显示的画面。");
                    var bitmap=await Task.Run(()=>StudioUi.Image(Convert.FromBase64String(result.Image)),stop);
                    stop.ThrowIfCancellationRequested();
                    if(targetSession!=(Local?Sessions.Current:session()))continue;
                    var meta=JsonSerializer.Deserialize<JsonElement>(result.Text);
                    boundSession=targetSession;
                    source=Mcp.Str(meta,"source");pixelWidth=bitmap.PixelWidth;pixelHeight=bitmap.PixelHeight;
                    sequence=meta.GetProperty("sequence").GetInt64();
                    minimized=Mcp.Flag(meta,"minimized")==true;
                    center.Visibility=Visibility.Collapsed;view.Source=bitmap;
                    lens?.Update(bitmap,(Local?"本机":"分身")+(minimized?"后台同步":"同步")+" · PNG 无损   拖动圈选或画箭头，单击指点，Ctrl + 滚轮缩放，编辑器中按 Alt 拖动也可圈选");
                    if(clock.ElapsedMilliseconds-last>=1800)
                    {
                        hint.Text=$"{(Local?"本机":"分身")}同步中   ·   {bitmap.PixelWidth} × {bitmap.PixelHeight}   ·   {DateTime.Now:HH:mm:ss}    编辑请返回源窗口";
                        last=clock.ElapsedMilliseconds;
                    }
                    int interval=lens?.Visible==true ? 90 : 150;
                    await Task.Delay(Math.Max(16,interval-(int)(clock.ElapsedMilliseconds-start)),stop);
                }
                catch(Exception ex) when(!stop.IsCancellationRequested)
                {
                    var problem=CageException.From(ex);
                    if(problem.Code=="CG587" && boundSession==(Local?Sessions.Current:session()))
                    {
                        source=null;minimized=true;
                        lens?.Interrupted(problem.Message,true);
                        hint.Text=problem.Message;
                    }
                    else DisplayHint(problem.Message);
                    polling=false;
                    await Task.Delay(1550,stop);
                }
            }
        }
        catch(Exception ex){if(!stop.IsCancellationRequested)Error(ex);}
    }
    private async Task Saved()
    {
        if(lens!=null){Color(status,"请先关闭独立同步窗口，再预览磁盘存档。","Warning");return;}
        StopPreview();
        live=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var stop=live.Token;
        try
        {
            var current=SimulatorPackages.Current();
            string project=SimulatorFiles.Relative(SimulatorFiles.Project(Selected()));
            center.Text="正在载入只读存档…";
            var server=await SimulatorServer.Start(current,SimulatorPackages.Projects,project,stop);
            if(stop.IsCancellationRequested){server.Dispose();return;}
            reader=server;
            var web=new WebView2 {CreationProperties=SimulatorWindow.Properties("archive")};
            archive=web;screen.Children.Add(web);
            await web.EnsureCoreWebView2Async().WaitAsync(stop);
            stop.ThrowIfCancellationRequested();
            await SimulatorWindow.Protect(web.CoreWebView2,server.Origin).WaitAsync(stop);
            web.CoreWebView2.Navigate(server.Origin+"/");
            center.Visibility=Visibility.Collapsed;
            hint.Text="磁盘存档   ·   "+project+"   ·   保存后自动更新";
            status.Text="";
        }
        catch(Exception ex){if(!stop.IsCancellationRequested){StopPreview();Error(ex);}}
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        lens?.Shell.Close();updates.Changed-=UpdateChanged;lifetime.Cancel();StopPreview();splats.Dispose();lifetime.Dispose();
    }
}
