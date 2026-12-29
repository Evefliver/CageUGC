using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;

namespace CageUGC;

public partial class MainWindow
{
    internal Popup? TourPopup=>tourPopup;
    private Popup? tourPopup;
    private FrameworkElement? highlighted;
    private void EndTour()
    {
        if(tourPopup!=null){tourPopup.IsOpen=false;tourPopup=null;}
        if(highlighted is Button button)
        {
            button.ClearValue(Control.BorderBrushProperty);
            button.ClearValue(Control.BorderThicknessProperty);
        }
        highlighted=null;
    }
    private void StartTour(object sender,RoutedEventArgs e)
    {
        if(tourPopup?.IsOpen==true){EndTour();return;}
        AnnouncementPopup.IsOpen=false;
        if(focusedPreview)FocusPreview(false);
        if(PageHost.IsVisible)ClosePage();
        SelectView(HomeView.Desktop);
        ShowLesson(0);
    }
    private void ShowLesson(int index)
    {
        EndTour();
        var steps=new (Button At,string Name,string Body,string Task,Action? Open)[]{
            (ConnectButton,"连接分身","分身是本机的另一个 Windows 会话。AI 在里面操作原神，你可以继续用主桌面。只做 2D 项目时可跳过连接。","点「连接本机分身」，就绪后再打开工作台。注销前先保存工作。",null),
            (McpButton,"接入 AI","复制当前安装的 MCP 配置，粘贴到 AI 客户端并重连。让 AI 先用 cage_doctor 检查连接。","在分身内打开键鼠许可。需要停止时，点「暂停 AI」。",null),
            (SimulatorViewButton,"打开 2D 模拟器","在组件页安装模拟器。点「独立预览与圈点」，单击指点，拖动圈选，按住 Ctrl 滚动滚轮放大。","用「回到编辑器」修改工程。圈点只用于说明，不会写入作品。",()=>OpenSimulator(this,new RoutedEventArgs())),
            (SimulatorViewButton,"让 AI 做一个界面","先保存手上的工程。让 AI 用 cage_studio 发起本机创作，核对请求再允许。蓝框表示 AI 正在操作，点「立即接管」可随时停止。","试试告诉 AI「新建一张计分面板，完成后留在 2D 编辑器里给我试玩」。",()=>OpenSimulator(this,new RoutedEventArgs())),
            (ExtensionsNavButton,"生成独立测试关","在「扩展」绑定可信的离线编辑器。回到 2D 编辑器，点「生成试玩包」。程序用工程副本生成新关卡。","检查转换提示和脚本引用。原工程保留，生成包放在本机。",()=>OpenIntegrations(this,new RoutedEventArgs())),
            (ConnectButton,"在千星奇域试玩","打开原神的「我的奇域 → 本地存档」，点「导入存档」选择生成的 .gil。也可授权 AI 根据生成记录导入。","核对新卡片名称后进入编辑器。试玩可能需要临时上传，请单独确认并检查画面。",null),
            (CollaborationNavButton,"安排分工","在「多 AI 协作」选择「让 AI 帮我配置」。可以安排一个成员做界面，另一个成员验收试玩。","同一时间只让一个成员操作分身。任务看板用于交接进度。",()=>OpenCollaboration(this,new RoutedEventArgs())),
            (MaintenanceNavButton,"排查问题","若游戏无法启动，先检查主程序路径和已有进程。需要管理员权限时，在这里核对路径并授权。","导出诊断包后先看内容，再决定是否分享。版本更新在「设置 → 关于软件」。",()=>Diagnose(this,new RoutedEventArgs()))
        };
        var lesson=steps[index];
        var target=lesson.At.IsVisible?lesson.At:TourButton;
        highlighted=target;
        target.SetResourceReference(Control.BorderBrushProperty,"Accent");
        target.BorderThickness=new Thickness(2);
        var stack=new StackPanel();
        var heading=new DockPanel();
        var done=Ui.DialogButton("跳过",false);
        done.Click+=(_,_)=>EndTour();
        DockPanel.SetDock(done,Dock.Right);heading.Children.Add(done);
        var counter=StudioUi.Note($"新手引导     {index+1} / {steps.Length}");
        counter.Margin=new(0,6,0,0);counter.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
        heading.Children.Add(counter);stack.Children.Add(heading);
        var progress=new UniformGrid{Rows=1,Margin=new(0,10,0,14)};
        for(int i=0;i<steps.Length;i++)
        {
            var bar=new Border{Height=4,CornerRadius=new(2),Margin=new(0,0,4,0)};
            bar.SetResourceReference(Border.BackgroundProperty,i<=index?"Accent":"Line");progress.Children.Add(bar);
        }
        stack.Children.Add(progress);stack.Children.Add(StudioUi.Title(lesson.Name));
        var intro=StudioUi.Note(lesson.Body);intro.Margin=new(0,6,0,9);
        intro.SetResourceReference(TextBlock.ForegroundProperty,"Ink");stack.Children.Add(intro);
        var note=StudioUi.Note(lesson.Task);note.Margin=new(10);
        var tip=new Border{CornerRadius=new(8),Child=note,Margin=new(0,0,0,14)};
        tip.SetResourceReference(Border.BackgroundProperty,"Tint");stack.Children.Add(tip);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        if(lesson.Open!=null)actions.Children.Add(StudioUi.Button("打开此页",()=>{EndTour();lesson.Open();}));
        if(index>0)actions.Children.Add(StudioUi.Button("上一步",()=>ShowLesson(index-1)));
        actions.Children.Add(StudioUi.Button(index+1==steps.Length?"完成":"下一步",()=>{
            if(index+1==steps.Length)EndTour();else ShowLesson(index+1);
        },true));
        stack.Children.Add(actions);
        var frame=new Border{Width=386,Padding=new(18,14,15,10),BorderThickness=new(1.5),CornerRadius=new(13),Child=stack};
        frame.SetResourceReference(Border.BackgroundProperty,"Surface");frame.SetResourceReference(Border.BorderBrushProperty,"Accent");
        var popup=new Popup{PlacementTarget=target,Placement=index is 4 or 6 or 7?PlacementMode.Right:PlacementMode.Bottom,
            AllowsTransparency=true,PopupAnimation=PopupAnimation.Fade,HorizontalOffset=6,VerticalOffset=6,
            StaysOpen=false,Child=frame};
        popup.Closed+=(_,_)=>{if(tourPopup==popup)EndTour();};
        frame.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;EndTour();}};
        tourPopup=popup;popup.IsOpen=true;
    }
}
