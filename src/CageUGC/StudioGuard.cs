using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CageUGC;

// One owner, scoped to this editor. No hooks or desktop-wide input filters.
// The overlay is a separate owned HWND so it also covers WebView2's native surface.
internal sealed class StudioGuard
{
    private static StudioGuard? current;
    private readonly Window host,shield;
    private readonly FrameworkElement page;
    private readonly IntPtr browser;
    private readonly string owner;
    private readonly int pid;
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(350)};
    private readonly Stopwatch idle=Stopwatch.StartNew();
    private readonly CancellationTokenSource stopped=new();
    private readonly TextBlock label=new(){Foreground=Brushes.White,FontSize=14,FontWeight=FontWeights.SemiBold,
        VerticalAlignment=VerticalAlignment.Center,Margin=new(10,0,18,0)};
    private bool busy,ended,closed;
    internal static readonly AsyncLocal<int> Caller=new();
    internal static bool Active=>current!=null;
    internal static bool Owns(CageActor actor)=>current?.owner==actor.Instance;
    internal static void Stop()=>current?.End();

    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hwnd,bool enable);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    private readonly bool wasEnabled;
    private StudioGuard(SimulatorWindow editor,string actor,int process)
    {
        owner=actor;pid=process;host=editor.Shell;page=(FrameworkElement)host.Content;browser=editor.BrowserHandle;
        wasEnabled=browser!=IntPtr.Zero && IsWindowEnabled(browser);
        var gradient=new LinearGradientBrush();
        gradient.GradientStops.Add(new(Color.FromRgb(16,86,250),0));
        gradient.GradientStops.Add(new(Color.FromRgb(62,213,255),.36));
        gradient.GradientStops.Add(new(Color.FromRgb(48,128,255),.68));
        gradient.GradientStops.Add(new(Color.FromRgb(66,77,248),1));
        gradient.StartPoint=new(0,0);gradient.EndPoint=new(1,1);
        var frame=new Border{BorderBrush=gradient,BorderThickness=new(5),CornerRadius=new(7),
            Background=new SolidColorBrush(Color.FromArgb(2,12,61,128))};
        var banner=new Border{Background=new SolidColorBrush(Color.FromRgb(14,48,101)),CornerRadius=new(22),
            BorderBrush=gradient,BorderThickness=new(2),Padding=new(10,5,5,5),
            VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Center,Margin=new(0,12,0,0)};
        var controls=new StackPanel{Orientation=Orientation.Horizontal};
        var take=new Button{Content="立即接管",Padding=new(14,6,14,6),ToolTip="停止本轮 AI 操作，保留当前画面"};
        take.Click+=(_,_)=>End();
        controls.Children.Add(label);controls.Children.Add(take);banner.Child=controls;frame.Child=banner;
        shield=new Window{WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,
            ShowInTaskbar=false,Owner=host,ResizeMode=ResizeMode.NoResize,Content=frame,ShowActivated=true,
            Title="AI 正在编辑 · 立即接管",WindowStartupLocation=WindowStartupLocation.Manual};
        shield.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;End();}};
        shield.Closed+=(_,_)=>{closed=true;End();};
        timer.Tick+=(_,_)=>{
            bool gone=false;
            if(pid>0)try{using var peer=Process.GetProcessById(pid);gone=peer.HasExited;}catch(ArgumentException){gone=true;}catch(System.ComponentModel.Win32Exception){}
            if(gone || DesktopProtection.Paused || (!busy&&idle.Elapsed.TotalSeconds>=90)){End();return;}
            Status();
        };
    }
    private void Status()=>label.Text=busy?"●  AI 正在编辑 · 请稍候":"●  AI 编辑中 · "+Math.Max(0,90-(int)idle.Elapsed.TotalSeconds)+" 秒无操作后交还";
    private void Position(object? sender=null,EventArgs? e=null)
    {
        if(ended||host.WindowState==WindowState.Minimized)return;
        var dpi=VisualTreeHelper.GetDpi(host);
        var p=page.PointToScreen(new Point());
        shield.Left=p.X/dpi.DpiScaleX;shield.Top=p.Y/dpi.DpiScaleY;
        shield.Width=Math.Max(1,page.ActualWidth);shield.Height=Math.Max(1,page.ActualHeight);
    }
    internal static void Begin(SimulatorWindow editor,CageActor actor,int parent)
    {
        if(Active)throw SetupCoach.Bad("编辑器已被占用，请等待交还。");
        if(DesktopProtection.Paused)throw SetupCoach.Bad("AI 已暂停。");
        editor.Focus();
        var lease=new StudioGuard(editor,actor.Instance,parent);
        current=lease;
        try
        {
            lease.host.LocationChanged+=lease.Position;
            lease.host.SizeChanged+=lease.Position;
            lease.host.StateChanged+=lease.Position;
            lease.page.IsEnabled=false;
            if(lease.wasEnabled)EnableWindow(lease.browser,false);
            lease.Position();lease.Status();lease.shield.Show();lease.timer.Start();
        }
        catch{lease.End();throw;}
    }
    private void End()
    {
        if(ended)return;
        ended=true;timer.Stop();
        host.LocationChanged-=Position;host.SizeChanged-=Position;host.StateChanged-=Position;
        stopped.Cancel();
        if(current==this)current=null;
        page.IsEnabled=true;
        if(wasEnabled)EnableWindow(browser,true);
        if(!closed)shield.Close();
    }
    internal static async Task<ToolResult> Step(CageActor actor,JsonElement args,CancellationToken stop)
    {
        var lease=current;
        if(lease==null||lease.owner!=actor.Instance||lease.busy)throw SetupCoach.Bad("当前连接没有编辑权或上一步尚未结束。");
        if(SimulatorWindow.Current is not {} editor)throw SetupCoach.Bad("源编辑器已关闭。");
        lease.busy=true;lease.Status();
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(stop,lease.stopped.Token);
        try
        {
            string action=SetupCoach.Need(args,"action");
            if(action=="handoff")
            {
                bool play=Mcp.Flag(args,"play")==true;
                if(play)await editor.StartVisiblePlay(operation.Token);
                var state=await editor.State(operation.Token);
                lease.End();editor.Focus();
                return ToolResult.From(new{ok=true,handedOff=true,playing=play,revision=Mcp.Num(state,"version"),dirty=SimulatorWindow.Dirty(state)});
            }
            if(!args.TryGetProperty("options",out var input)||input.ValueKind!=JsonValueKind.Object)
                throw SetupCoach.Bad("step 需要 options 对象。");
            var command=SetupCoach.Need(input,"action");
            if(command is "close" or "fit" or "focus" || !SimulatorTool.Actions.Contains(command))
                throw SetupCoach.Bad("请使用编辑操作，完成后调用 handoff 交还窗口。");
            if(!LocalApi.ValidArguments(Mcp.Schemas.Single(t=>t.Name==SimulatorTool.Name),input))
                throw SetupCoach.Bad("options 应与 cage_simulator 的参数一致。");
            return await SimulatorTool.Run(input,true,operation.Token,main:true);
        }
        catch(OperationCanceledException){lease.End();throw;}
        finally{lease.busy=false;lease.idle.Restart();}
    }
}
