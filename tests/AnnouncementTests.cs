using System.IO;
using System.Text.Json;
using System.Windows;
using CageUGC;

internal static class AnnouncementTests
{
    internal static Task Run(string output)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try
            {
                if(Directory.Exists(Store.Root)||Directory.Exists(output)||Sessions.Child()!=null)
                    throw new InvalidOperationException("Run in a fresh test copy with no connected desktop.");
                Directory.CreateDirectory(output);
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                Ui.Install(app);
                var tests=new List<string>();
                void Check(bool ok,string name)
                {
                    if(!ok)throw new Exception(name);
                    tests.Add(name);
                }
                app.Startup+=async (_,_)=>{
                    try
                    {
                        var notes=ReleaseBulletin.Current;
                        Check(notes.Version==CageUGC.Program.Version.Split('+')[0]&&notes.Items.Length>=4,"current build notes");
                        Check(notes.Items.Any(x=>x.Title.Contains("实验性")&&x.Text.Contains("扩展")&&x.Text.Contains("语音")),"experimental features disclosed");
                        Check(ReleaseBulletin.NeedsPopup(true),"legacy installation has no receipt");
                        Check(!ReleaseBulletin.NeedsPopup(false)&&ReleaseBulletin.Unread,"fresh install leaves a dot");
                        Check(!ReleaseBulletin.NeedsPopup(true),"no second startup pop-up on clean install");
                        string file=Path.Combine(Store.Root,"announcement.json");
                        File.WriteAllText(file,"{\"version\":\"1.1.0\"}");
                        bool upgrade=ReleaseBulletin.NeedsPopup(true);
                        Check(upgrade,"older receipt requests popup");
                        var viewer=new MainWindow(false,false,announce:upgrade)
                        {
                            WindowStartupLocation=WindowStartupLocation.Manual,Width=1160,Height=735,Left=-20000,Top=-20000,
                            WindowState=WindowState.Minimized,ShowActivated=false,ShowInTaskbar=false
                        };
                        viewer.Show();
                        await Task.Delay(280);
                        Check(!viewer.AnnouncementPopup.IsOpen&&ReleaseBulletin.Unread,"minimized startup defers announcement");
                        viewer.WindowState=WindowState.Normal;
                        for(int i=0;i<70&&!viewer.AnnouncementPopup.IsOpen;i++)await Task.Delay(70);
                        await Task.Delay(270);
                        Check(viewer.AnnouncementPopup.IsOpen&&viewer.AnnouncementTitle.Text.Contains(notes.Version),"visible automatic announcement");
                        Check(!ReleaseBulletin.Unread&&!ReleaseBulletin.NeedsPopup(true),"marked only on open");
                        CodeDeskTests.Capture(viewer.AnnouncementBody,Path.Combine(output,"announcement.png"));
                        viewer.AnnouncementPopup.IsOpen=false;
                        viewer.WindowState=WindowState.Minimized;
                        viewer.WindowState=WindowState.Normal;
                        await Task.Delay(320);
                        Check(!viewer.AnnouncementPopup.IsOpen,"restore does not repeat");
                        viewer.AnnouncementButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        await Task.Delay(270);
                        Check(viewer.AnnouncementPopup.IsOpen,"manual reopening");
                        viewer.AnnouncementPopup.IsOpen=false;
                        viewer.TourButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        for(int step=1;step<=8;step++)
                        {
                            await Task.Delay(230);
                            var tour=viewer.TourPopup;
                            Check(tour?.IsOpen==true,"lesson "+step);
                            var root=(System.Windows.Controls.Border)tour!.Child;
                            if(step==1)CodeDeskTests.Capture(root,Path.Combine(output,"lesson.png"));
                            var children=((System.Windows.Controls.StackPanel)root.Child).Children;
                            var actions=(System.Windows.Controls.WrapPanel)children[children.Count-1];
                            var next=(System.Windows.Controls.Button)actions.Children[actions.Children.Count-1];
                            next.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        }
                        Check(viewer.TourPopup==null,"tour closed");
                        viewer.Close();
                        string result=JsonSerializer.Serialize(new{version=CageUGC.Program.Version,count=tests.Count,checks=tests},Store.Json);
                        File.WriteAllText(Path.Combine(output,"result.json"),result);
                        Console.WriteLine(result);
                    }
                    catch(Exception e){done.TrySetException(e);}
                    finally{app.Shutdown();}
                };
                app.Run();
                done.TrySetResult();
            }
            catch(Exception e){done.TrySetException(e);}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
