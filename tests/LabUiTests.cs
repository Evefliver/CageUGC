using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CageUGC;

internal static class LabUiTests
{
    private static T Child<T>(DependencyObject root) where T:DependencyObject
    {
        T? Find(DependencyObject obj)
        {
            if(obj is T found)return found;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
                if(Find(VisualTreeHelper.GetChild(obj,i)) is T v)return v;
            return null;
        }
        return Find(root)??throw new Exception(typeof(T).Name);
    }
    internal static Task Run(string repository,string destination)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try
            {
                if(Sessions.Child()!=null||!AppContext.BaseDirectory.Contains("CageUGC.Tests",StringComparison.OrdinalIgnoreCase))
                    throw new Exception("use an idle development test root");
                Directory.CreateDirectory(destination);
                var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
                Ui.Install(app);
                var viewer=new MainWindow(false,false){ShowActivated=false,ShowInTaskbar=false,Left=-20000,Top=-20000,
                    WindowStartupLocation=WindowStartupLocation.Manual,Width=1240,Height=800};
                var root=Workspace.Projects(Store.Load().Settings);
                string folder="review-"+Guid.NewGuid().ToString("N")[..8];
                Directory.CreateDirectory(Path.Combine(root,folder));
                foreach(var file in new[]{"timing-wire-plan.json","classic-ui-wiring-timing-draft.gia","classic-ui-timing-readback.gia"})
                    File.Copy(Path.Combine(repository,"..","classic-editor-study","evidence","sandbox-20261205",file),Path.Combine(root,folder,file));
                async Task Snap(string name)
                {
                    await Task.Delay(150);
                    CodeDeskTests.Capture(viewer,Path.Combine(destination,name+".png"));
                    Console.WriteLine("PASS "+name);
                }
                void Nav(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); viewer.UpdateLayout(); }
                app.DispatcherUnhandledException+=(_,e)=>{done.TrySetException(e.Exception);e.Handled=true;app.Shutdown(2);};
                viewer.Loaded+=async (_,_)=>
                {
                    try
                    {
                        await Snap("home");
                        Nav(viewer.AnnouncementButton);
                        await Task.Delay(260);
                        if(!viewer.AnnouncementPopup.IsOpen||!viewer.AnnouncementTitle.Text.Contains(CageUGC.Program.Version.Split('+')[0]))throw new Exception("No version notes");
                        CodeDeskTests.Capture(viewer.AnnouncementBody,Path.Combine(destination,"announcement.png"));
                        viewer.AnnouncementPopup.IsOpen=false;
                        Nav(viewer.FilesViewButton);await Snap("files");
                        var transfer=viewer.FilesHost.Content??throw new Exception("File view did not open");
                        Nav(viewer.MaintenanceNavButton);await Snap("diagnostics");
                        Nav(viewer.LogsViewButton);await Snap("logs");
                        Nav(viewer.PageBackButton);
                        if(!viewer.FilesHost.IsVisible||viewer.FilesHost.Content!=transfer)throw new Exception("Lost the active workspace when leaving maintenance");
                        Nav(viewer.DesktopViewButton);
                        Nav(viewer.SettingsNavButton);
                        var settings=Child<TabControl>(viewer.PageContent);
                        settings.SelectedItem=settings.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"关于软件"));
                        await Snap("about");
                        if(viewer.AppUpdates.Busy)viewer.AppUpdates.Cancel();
                        for(int i=0;i<100&&viewer.AppUpdates.Busy;i++)await Task.Delay(40);
                        using(var appProgress=viewer.AppUpdates.Begin("测试更新显示",default))
                        using(var simProgress=viewer.StudioUpdates.Begin("测试更新显示",default))
                        {
                            appProgress.Report(new("下载 CageUGC",46L<<20,100L<<20,Bytes:true));
                            simProgress.Report(new("下载模拟器组件 8/11",7L<<20,10L<<20,Bytes:true));
                            await Snap("app-progress");
                            if(viewer.UpdateIndicators.Children.OfType<UpdateMeter>().Count(c=>c.IsVisible)!=2)throw new Exception("Missing title progress");
                            CodeDeskTests.Click(Child<UpdateMeter>(settings),"取消");
                            if(!appProgress.Token.IsCancellationRequested||simProgress.Token.IsCancellationRequested)throw new Exception("Crossed cancel");
                        }
                        Nav(viewer.PageBackButton);
                        var actor=TeamOptions.Load().LocalOperator();
                        DispatchBoard.Configure(DispatchBoard.NewRoute("playtest","local","sample",""),false);
                        var item=(DispatchBoard.Card)DispatchBoard.Run(actor,JsonSerializer.SerializeToElement(new
                            {action="task_create",title="横版跳跃验收",text="在独立测试关中核对试玩入口、横版跳跃和退出。"}));
                        DispatchBoard.Run(actor,JsonSerializer.SerializeToElement(new
                            {action="task_update",key=item.Key,revision=1,state="blocked",progress=40,note="已到试玩入口，等待确认测试副本。"}));
                        Nav(viewer.CollaborationNavButton);
                        var hub=Child<TabControl>(viewer.PageContent);
                        hub.SelectedItem=hub.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"任务看板"));
                        await Snap("task-board");
                        if(hub.Items.Count!=4)throw new Exception("Collaboration navigation not grouped");
                        hub.SelectedItem=hub.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"连接与调度"));
                        await Snap("team-controls");
                        hub.SelectedItem=hub.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"任务看板"));
                        viewer.UpdateLayout();
                        CodeDeskTests.Click(hub,"带到 AI 会话");
                        await Task.Delay(75);
                        if(!viewer.SessionsPage.Draft.Contains("已到试玩入口")) throw new Exception("handoff missing");
                        await Snap("ai-draft");
                        Nav(viewer.LabNavButton);
                        await Snap("monitor");
                        viewer.Lab.Select(1);
                        await Task.Delay(100);
                        CodeDeskTests.Click(viewer,"预检");await Snap("steps");
                        viewer.Lab.Select(2);await Snap("anchors");
                        viewer.Lab.Select(3);await Task.Delay(100);
                        viewer.Lab.Graph.Open("plan",folder+"/timing-wire-plan.json");
                        viewer.Lab.Graph.Open("reference",folder+"/classic-ui-wiring-timing-draft.gia");
                        await Snap("graph-draft");
                        viewer.Lab.Graph.Open("compare",folder+"/classic-ui-timing-readback.gia");await Snap("graph-check");
                        viewer.Lab.Select(4);await Snap("stats");
                        Nav(viewer.ExtensionsNavButton);await Snap("api");
                        Child<TabControl>(viewer.PageContent).SelectedIndex=1;await Snap("providers");
                        Child<TabControl>(viewer.PageContent).SelectedIndex=2;await Snap("integration-quick");
                        Ui.ApplyTheme(AppearanceMode.Dark);
                        viewer.Width=875;viewer.Height=640;await Snap("integration-dark");
                        Nav(viewer.HomeNavButton);
                        Nav(viewer.SimulatorViewButton);await Task.Delay(100);
                        var tabs=Child<TabControl>(viewer.SimulatorHost);tabs.SelectedIndex=1;await Snap("splat-dark");
                        Nav(viewer.DesktopViewButton);
                        viewer.Width=740;viewer.Height=490;
                        await Snap("home-min-dark");
                        Nav(viewer.SettingsNavButton);
                        var about=Child<TabControl>(viewer.PageContent);
                        about.SelectedItem=about.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"关于软件"));
                        await Snap("about-min-dark");
                        Nav(viewer.PageBackButton);Nav(viewer.SimulatorViewButton);
                        if(!viewer.SimulatorHost.IsVisible||tabs!=Child<TabControl>(viewer.SimulatorHost)||tabs.SelectedIndex!=1)
                            throw new Exception("Lost simulator state");
                        viewer.Width=875;viewer.Height=640;
                        tabs.SelectedIndex=2;await Snap("update-dark");
                        using(var operation=viewer.StudioUpdates.Begin("模拟器下载",default))
                        {
                            operation.Report(new("下载模拟器组件 8/11",7L<<20,10L<<20,Bytes:true));
                            await Snap("sim-progress");
                            CodeDeskTests.Click(Child<UpdateMeter>(tabs),"取消");
                            if(!operation.Token.IsCancellationRequested)throw new Exception("Cancel missing");
                        }
                        var channel=new UpdateChannel("CageUGC");
                        using(var install=channel.Begin("安装",default))
                        {
                            var panel=InstallerWindow.Panel(channel,false);
                            panel.WindowStartupLocation=WindowStartupLocation.Manual;panel.Left=panel.Top=-20000;
                            panel.ShowActivated=false;panel.ShowInTaskbar=false;
                            panel.Show();install.Report(new("备份并安装",120,400,"个文件"));await Task.Delay(90);
                            CodeDeskTests.Capture(panel,Path.Combine(destination,"installer.png"));
                            panel.Close();
                        }
                        viewer.Width=1240;viewer.Height=800;
                        Ui.ApplyTheme(AppearanceMode.Light);
                        tabs.SelectedIndex=0;await Snap("editor");
                        tabs.SelectedIndex=1;await Snap("splat");
                        Nav(viewer.LabNavButton);
                        var shell=new MasPage(viewer);
                        viewer.PageContent.Content=shell.Root;await Snap("mas-local");
                    }
                    catch(Exception ex){done.TrySetException(ex);}
                    finally{viewer.Close();}
                };
                app.Run(viewer);
                done.TrySetResult();
            }
            catch(Exception e){done.TrySetException(e);}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        return done.Task;
    }
}
