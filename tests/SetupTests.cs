using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CageUGC;

internal static class SetupTests
{
    internal static Task Run(string repo,string dest)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>
        {
            try
            {
                if(!AppContext.BaseDirectory.Contains("qa-120-studio",StringComparison.OrdinalIgnoreCase)||
                    Directory.Exists(Store.Root)||Directory.Exists(dest))throw new Exception("Use a fresh isolated QA install");
                Directory.CreateDirectory(dest);
                var sample=Path.Combine(AppContext.BaseDirectory,"examples");
                Directory.CreateDirectory(sample);
                foreach(var f in new[]{"canvas-stdio.json","canvas-helper.cjs"})
                {
                    string source=Path.Combine(repo,"tools","extensions",f),target=Path.Combine(sample,f);
                    if(!File.Exists(target))File.Copy(source,target);
                    if(!File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(target)))throw new Exception("unexpected example");
                }
                var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
                Ui.Install(app);
                var viewer=new MainWindow(false,false){ShowActivated=false,ShowInTaskbar=false,Left=-20000,Top=-20000,
                    WindowStartupLocation=WindowStartupLocation.Manual,Width=1150,Height=755};
                EventManager.RegisterClassHandler(typeof(Window),FrameworkElement.LoadedEvent,new RoutedEventHandler((source,_)=>
                {
                    if(source is Window w&&w!=viewer){w.WindowStartupLocation=WindowStartupLocation.Manual;w.ShowActivated=false;w.Left=-20000;w.Top=-20000;}
                }));
                app.DispatcherUnhandledException+=(_,e)=>{e.Handled=true;done.TrySetException(e.Exception);app.Shutdown(2);};
                var handled=new HashSet<Window>();
                int step=0;
                // Only local, generated fixtures. Never copy a credential to the desktop.
                (string title,string click)[] expected=
                [
                    ("复制 MCP 配置","取消"),("生成本机接入授权","取消"),
                    ("生成本机接入授权","生成密钥"),("保存接入密钥","完成"),("撤销本机授权","撤销"),
                    ("导入外部工具","导入"),("连接外部工具","连接"),("开放外部功能","仅本次连接")
                ];
                var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(110)};
                timer.Tick+=(_,_)=>
                {
                    foreach(var w in app.Windows.OfType<Window>().Where(w=>w!=viewer&&w.IsVisible&&w.Owner==viewer).ToArray())
                    {
                        if(!handled.Add(w))continue;
                        if(step>=expected.Length||!w.Title.StartsWith(expected[step].title+" · "))
                            throw new Exception("Unexpected fixture dialog "+w.Title+" at "+step);
                        w.Left=-20000;w.Top=-20000;
                        w.UpdateLayout();
                        if(step==0||step==2||step==7)
                            CodeDeskTests.Capture(w,Path.Combine(dest,"confirmation-"+step+".png"));
                        string label=expected[step++].click;
                        _=app.Dispatcher.InvokeAsync(()=>CodeDeskTests.Click(w,label));
                    }
                };
                viewer.Loaded+=async (_,_)=>
                {
                    try
                    {
                        timer.Start();
                        var info=new ProcessStartInfo("node.exe"){UseShellExecute=false,CreateNoWindow=true,
                            RedirectStandardError=true,RedirectStandardOutput=true};
                        info.ArgumentList.Add(Path.Combine(repo,"tests","setup-check.cjs"));
                        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory,"CageUGC.exe"));
                        using var child=Process.Start(info)!;
                        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(86));
                        var stdout=child.StandardOutput.ReadToEndAsync(budget.Token);
                        var stderr=child.StandardError.ReadToEndAsync(budget.Token);
                        try{await child.WaitForExitAsync(budget.Token);}
                        catch(OperationCanceledException){child.Kill(true);throw;}
                        string output=await stdout;
                        if(child.ExitCode!=0)throw new Exception(await stderr);
                        if(step!=expected.Length)throw new Exception("Not all decisions were checked");
                        File.WriteAllText(Path.Combine(dest,"setup.json"),output);
                        Console.WriteLine(output);
                        CodeDeskTests.Capture(viewer,Path.Combine(dest,"completed.png"));
                    }
                    catch(Exception e){done.TrySetException(e);}
                    finally{timer.Stop();viewer.Close();}
                };
                app.Run(viewer);done.TrySetResult();
            }
            catch(Exception e){done.TrySetException(e);}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        return done.Task;
    }
}
