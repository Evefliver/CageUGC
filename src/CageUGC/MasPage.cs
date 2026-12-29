using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed class MasPage
{
    private readonly Window owner;
    private readonly TextBox port=new(){Text="36163",Width=84,MaxLength=5,Margin=new(0,0,8,7)};
    private readonly DataGrid list=Ui.Grid(("队列","Title",0),("类型","Type",92),("运行状态","Status",106),("说明","Hint",224));
    private readonly TextBlock state=Note("实验性功能。先在本机打开 AUTO-MAS，再连接本地服务。"),feedback=Note();
    private readonly Button start,stop,connect;
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(4)};
    private readonly CancellationTokenSource lifetime=new();
    private MasClient? api;
    private bool busy;
    internal DockPanel Root {get;}=Ui.Page("AUTO-MAS","仅连接本机。这里不保存账号、脚本或任务日志。");
    internal MasPage(Window owner)
    {
        this.owner=owner;
        start=Button("运行一次",()=>_=Dispatch(true),true);
        stop=Button("停止所选任务",()=>_=Dispatch(false));
        connect=Button("连接",Toggle,true);
        var top=Row(Button("启动本机程序",Launch),Button("原项目",()=>Try(()=>Process.Start(
            new ProcessStartInfo("https://github.com/AUTO-MAS-Project/AUTO-MAS/releases"){UseShellExecute=true}))),
            new TextBlock{Text="本机端口",Margin=new(10,7,9,0)},port,connect,Button("刷新",()=>_=Refresh()));
        Dock(Root,top);Dock(Root,state);
        Dock(Root,Stack(feedback,Row(start,stop),Note("运行前会重新检查队列。循环队列、含外部脚本或收尾操作的队列请在原程序中启动。离开此页不会中止任务。")),
            System.Windows.Controls.Dock.Bottom);
        Root.Children.Add(list);
        list.SelectionChanged+=(_,_)=>Buttons();
        timer.Tick+=(_,_)=>_=Refresh();
        Root.Unloaded+=(_,_)=>{lifetime.Cancel();Disconnect();lifetime.Dispose();};
        Buttons();
    }
    private void Try(Action task){try{task();}catch(Exception e){Color(feedback,CageException.From(e).Display,"Warning");}}
    private void Launch()=>Try(()=>{if(LaunchSelected(owner))Color(feedback,"等待 AUTO-MAS 启动后点击连接。");});
    internal static bool LaunchSelected(Window owner)
    {
        var dialog=new OpenFileDialog{Title="选择已安装的 AUTO-MAS",Filter="AUTO-MAS|AUTO-MAS.exe;AUTO-MAS-Runtime.exe",CheckFileExists=true};
        if(dialog.ShowDialog(owner)!=true)return false;
        var file=dialog.FileName;
        if(!new[]{"AUTO-MAS.exe","AUTO-MAS-Runtime.exe"}.Contains(Path.GetFileName(file),StringComparer.OrdinalIgnoreCase)||
            file.StartsWith(@"\\",StringComparison.Ordinal))throw new CageException("CG595","请选择本机的 AUTO-MAS 程序。");
        if(!Ui.Confirm(owner,"启动 AUTO-MAS","原程序将按已有配置启动，可能触发原程序的定时或启动队列。","启动","取消"))return false;
        using var instance=Process.Start(new ProcessStartInfo(file){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(file)!});
        return instance!=null;
    }
    private void Toggle()=>Try(()=>
    {
        if(api!=null){Disconnect();return;}
        api=new MasClient(int.TryParse(port.Text,out var n)?n:0);
        port.IsEnabled=false;connect.Content="断开";_=Refresh();timer.Start();
    });
    private void Disconnect()
    {
        timer.Stop();api?.Dispose();api=null;
        port.IsEnabled=true;connect.Content="连接";list.ItemsSource=null;
        Color(state,"本机连接已关闭。");Buttons();
    }
    private void Buttons()
    {
        var item=list.SelectedItem as MasClient.Queue;
        start.IsEnabled=!busy&&api!=null&&item is {Blocked:null,TaskId:null,Stopping:false};
        stop.IsEnabled=!busy&&api!=null&&item is {TaskId:not null,Stopping:false};
    }
    private async Task Refresh()
    {
        var client=api;
        if(busy||client==null)return;
        busy=true;Buttons();
        try
        {
            var data=await client.Read(lifetime.Token);
            if(client!=api)return;
            var key=(list.SelectedItem as MasClient.Queue)?.Id;
            list.ItemsSource=data.Queues;list.SelectedItem=data.Queues.FirstOrDefault(q=>q.Id==key);
            Color(state,$"已连接   ·   AUTO-MAS {data.Version}   ·   {data.Queues.Length} 个队列   ·   {data.Tasks} 个任务运行中","Success");
            timer.Interval=TimeSpan.FromSeconds(data.Tasks>0?3:9);
        }
        catch(Exception)when(client!=api||lifetime.IsCancellationRequested){}
        catch
        {
            list.ItemsSource=null;
            Color(state,"本机服务未就绪或版本不兼容。请检查端口与 AUTO-MAS 后台。","Warning");
            timer.Interval=TimeSpan.FromSeconds(12);
        }
        finally{busy=false;Buttons();}
    }
    private async Task Dispatch(bool begin)
    {
        if(busy||api==null||list.SelectedItem is not MasClient.Queue queue)return;
        var client=api;
        busy=true;Buttons();
        try
        {
            if(!Ui.Confirm(owner,begin?"运行一次":"停止任务",$"确认{(begin?"运行":"停止")}「{queue.Name}」？将使用 AUTO-MAS 中现有的队列配置。",
                begin?"运行":"停止","取消"))return;
            string message=await client.Dispatch(queue,begin,lifetime.Token);
            if(client==api)Color(feedback,message,"Success");
        }
        catch(Exception ex){if(client==api)Color(feedback,ex is CageException ce?ce.Message:"本机服务没有确认操作。请先刷新，避免重复提交。","Warning");}
        finally{busy=false;Buttons();if(client==api)await Refresh();}
    }
}
