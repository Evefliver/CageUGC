using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CageUGC;

internal static class WorkspaceLiveTests
{
    // Only attach to the separately staged application the caller started.
    // Read through the same operator pipe used by the viewer. No second host.
    internal static Task Run(int session,int workerPid,string output)
    {
        using var process=Process.GetProcessById(workerPid);
        if(session==Sessions.Console||session!=Sessions.Child()||session!=process.SessionId||
            !File.Exists(Path.Combine(SimulatorPackages.Projects,"Poster.save.json"))||
            !string.Equals(process.MainModule?.FileName,Path.Combine(AppContext.BaseDirectory,"CageUGC.exe"),StringComparison.OrdinalIgnoreCase)||
            Directory.Exists(output)||TeamOptions.Load().Enabled||DesktopProtection.Paused)
            throw new InvalidOperationException("Idle dedicated workbench and staged simulator fixtures required.");
        Directory.CreateDirectory(output);
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try
            {
                var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
                Ui.Install(app);
                var owner=Ui.Style(new Window{Width=1220,Height=780,WindowStartupLocation=WindowStartupLocation.Manual,
                    Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false},"WindowChrome");
                var host=new Grid{Margin=new(18)};
                owner.Content=host;
                using var sim=new SimulatorPage(owner,false,()=>session,()=>{});
                using var lab=new LabPage(owner,()=>session);
                host.Children.Add(sim.Root);
                host.Children.Add(lab.Root);
                lab.Root.Visibility=Visibility.Collapsed;
                var checks=new List<string>();
                void Match(bool ok,string name){if(!ok)throw new Exception("Failed: "+name);checks.Add(name);}
                static IEnumerable<T> Children<T>(DependencyObject p) where T:DependencyObject
                {
                    if(p is T match)yield return match;
                    for(int n=0;n<VisualTreeHelper.GetChildrenCount(p);n++)
                        foreach(var item in Children<T>(VisualTreeHelper.GetChild(p,n)))yield return item;
                }
                async Task Wait(Func<bool> ready)
                {
                    var timer=Stopwatch.StartNew();
                    do
                    {
                        if(ready())return;
                        await Task.Delay(75);
                    }while(timer.ElapsedMilliseconds<10000);
                    var notes=Children<TextBlock>(host).Where(t=>t.IsVisible&&t.Text.Contains("CG")).Select(t=>t.Text);
                    throw new TimeoutException("Expected a live view. "+string.Join(" ",notes));
                }
                async Task<JsonElement> Inspect()
                {
                    using var deadline=new CancellationTokenSource(4000);
                    var reply=await SessionPipe.Request(session,BuiltInAssistant.Tool(SimulatorTool.Name,new{action="inspect"}),
                        actor:TeamOptions.Load().LocalOperator(),cancellation:deadline.Token);
                    if(reply.IsError)throw new InvalidOperationException("Cannot inspect the committed QA session.");
                    return JsonSerializer.Deserialize<JsonElement>(reply.Text);
                }
                void Capture(string name)=>CodeDeskTests.Capture(owner,Path.Combine(output,name+".png"));
                app.DispatcherUnhandledException+=(_,e)=>{e.Handled=true;done.TrySetException(e.Exception);app.Shutdown(2);};
                owner.Loaded+=async (_,_)=>{
                    try
                    {
                        var target=await lab.Foreground();
                        Match(target.Pid==workerPid&&target.Title.Contains("2D 模拟器"),"only the QA simulator is in front");
                        var snapshot=await Inspect();
                        Match(Mcp.Str(snapshot,"window")==target.Window&&Mcp.Num(snapshot,"nodeCount")>0,"visible editor agrees with MCP");
                        Image? Mirror()=>Children<Image>(sim.Root).FirstOrDefault(i=>i.IsVisible&&i.Source is BitmapSource{PixelWidth:>700});
                        await Wait(()=>Mirror()!=null);
                        var image=Mirror()!.Source;
                        await Wait(()=>Mirror()?.Source!=image&&Mirror()!=null);
                        Match(Mirror()!.Source is BitmapSource{PixelHeight:>360},"two successive editor images from the real child pipe");
                        Capture("workspace-simulator");
                        sim.Root.Visibility=Visibility.Collapsed;
                        lab.Root.Visibility=Visibility.Visible;owner.UpdateLayout();
                        await Wait(()=>Children<DataGrid>(lab.Root).Any(g=>g.Items.Count>0));
                        CodeDeskTests.Click(lab.Root,"显示画面");
                        var bytes=await lab.Frame(target,true);
                        Match(StudioUi.Image(bytes).PixelWidth<=800,"test center receives the same foreground window");
                        await Task.Delay(1200);
                        Capture("workspace-monitor");
                        lab.Select(4);
                        await Task.Delay(250);
                        Match(Children<DataGrid>(lab.Root).Any(g=>g.IsVisible&&g.Items.Count>0),"workbench telemetry populated");
                        Capture("workspace-stats");
                        lab.Root.Visibility=Visibility.Collapsed;
                        sim.Root.Visibility=Visibility.Visible;
                        await Wait(()=>Mirror()!=null&&Mirror()?.Source!=image);
                        var after=await Inspect();
                        Match(new[]{"window","path","revision","dirty","nodeCount"}.All(k=>
                            snapshot.GetProperty(k).GetRawText()==after.GetProperty(k).GetRawText()),"window, project, version and unsaved state retained");
                        using(var file=new FileStream(Path.Combine(output,"report.json"),FileMode.CreateNew))
                            JsonSerializer.Serialize(file,new{session,workerPid,checks,snapshot,after},Store.Json);
                        Console.WriteLine(JsonSerializer.Serialize(checks));
                    }
                    catch(Exception e){done.TrySetException(e);}
                    finally{owner.Close();}
                };
                app.Run(owner);
                done.TrySetResult();
            }
            catch(Exception error){done.TrySetException(error);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
