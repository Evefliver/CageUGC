using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CageUGC;

internal static class InstallerWindow
{
    // Run in a new process in the installation directory before the backup
    // becomes the recovery point. No viewer, network, settings write or model.
    internal static int Probe(string build)
    {
        if(Program.Version!=build)return 2;
        var app=new Application();
        Ui.Install(app);
        bool ok=app.TryFindResource("CageIcon")!=null&&ReleaseBulletin.Current.Version==build.Split('+')[0]&&
            Mcp.Schemas.All(t=>McpCatalog.ByName.ContainsKey(t.Name))&&
            AgentGuide.Read("cage://guide/index",Mcp.Schemas.ToArray())!=null&&
            File.Exists(AppPaths.Ocr) && File.Exists(AppPaths.Mcp) &&
            File.Exists(AppPaths.Compute) && File.Exists(AppPaths.Capture) && File.Exists(AppPaths.Voice) &&
            File.Exists(Path.Combine(AppPaths.Resources,"Workflows.json"));
        app.Shutdown();
        return ok?0:3;
    }

    internal static Window Panel(UpdateChannel channel,bool restore)
    {
        var window=Ui.Style(new Window{Width=490,Height=202,WindowStartupLocation=WindowStartupLocation.CenterScreen,
            ResizeMode=ResizeMode.NoResize,WindowStyle=WindowStyle.None,Title=restore?"恢复 CageUGC":"更新 CageUGC"},"WindowChrome");
        var content=new StackPanel{Margin=new(22,19,22,16)};
        var title=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,0,15)};
        title.Children.Add(new Image{Source=(ImageSource)Application.Current.FindResource("CageIcon"),Width=30,Height=30,Margin=new(0,0,12,0)});
        title.Children.Add(new TextBlock{Text=window.Title,FontWeight=FontWeights.SemiBold,FontSize=18,VerticalAlignment=VerticalAlignment.Center});
        content.Children.Add(title);
        content.Children.Add(new UpdateMeter(channel,allowCancel:false));
        content.Children.Add(Ui.Style(new TextBlock{Text="设置与项目保留在本机。完成后会自动打开工作台。",TextWrapping=TextWrapping.Wrap},"Secondary"));
        var frame=new Border{BorderThickness=new(1),Child=content};
        frame.SetResourceReference(Border.BorderBrushProperty,"Line");
        frame.SetResourceReference(Border.BackgroundProperty,"Surface");
        window.Content=frame;
        window.MouseLeftButtonDown+=(_,_)=>{if(System.Windows.Input.Mouse.LeftButton==System.Windows.Input.MouseButtonState.Pressed)window.DragMove();};
        return window;
    }
    internal static int Run(string root,int parentId,bool restore)
    {
        string payload=Path.TrimEndingDirectorySeparator(AppPaths.Root);
        ReleaseUpdate.Job(root,payload);
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        Ui.Install(app);
        try
        {
            var file=Path.Combine(root,"Data","settings.json");
            if(File.Exists(file)&&new FileInfo(file).Length<=262144)
                Ui.ApplyTheme(AppearanceMode.Normalize(Mcp.Str(JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(file)),"appearance")));
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){}
        var channel=new UpdateChannel("CageUGC");
        var window=Panel(channel,restore);
        int code=1;
        bool complete=false;
        window.Closing+=(_,e)=>e.Cancel=!complete;
        window.ContentRendered+=async (_,_)=>
        {
            if(channel.Busy||complete)return;
            using var updates=channel.Begin("正在准备",default);
            string result;
            try
            {
                result=await Task.Run(()=>ReleaseUpdate.Install(root,payload,parentId,restore,updates));
                updates.Report(new(result,1,1));
                code=0;
            }
            catch(Exception e)
            {
                result="未完成。"+e.Message;
                updates.Report(new("操作中断"));
                Ui.Alert(window,"未能完成更新",result+"\n请关闭占用本安装目录的程序，核对备份后重试。",AlertKind.Warning);
            }
            try{File.WriteAllText(Path.Combine(root,"Data","Updates","last-install.txt"),result);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            string exe=Path.Combine(root,"CageUGC.exe");
            try
            {
                if(!ReleaseUpdate.OtherProcesses(root,0)&&File.Exists(exe))
                    Process.Start(new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=root})?.Dispose();
            }
            catch(Exception){Ui.Alert(window,"自动启动失败","请从原目录打开 CageUGC，核对版本和设置。",AlertKind.Warning);}
            complete=true;
            window.Close();
        };
        app.Run(window);
        return code;
    }
}
