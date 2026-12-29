using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CageUGC;

internal static class StudioTransferTests
{
    internal static Task Run(string projectFile,string editorFile)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            Ui.Install(app);
            app.Startup+=async (_,_)=>{
                try
                {
                    if(!File.Exists(Path.Combine(Store.Root,"studio-test.flag")))throw new Exception("isolated test only");
                    var binding=BetterBridge.Resolve(editorFile);
                    var config=Path.Combine(Store.Root,"Extensions","editor.json");
                    if(!File.Exists(config))AtomicJson.Write(config,binding);
                    if(BetterBridge.Current()!=binding)throw new Exception("isolated binding mismatch");
                    var name=Guid.NewGuid().ToString("N")+".save.json";
                    File.Copy(projectFile,SimulatorFiles.Project(name,true));
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    var token=timeout.Token;
                    var editor=await SimulatorWindow.Open(token);
                    var actor=CageActor.Local;
                    StudioGuard.Begin(editor,actor,Environment.ProcessId);
                    await Task.Delay(500,token);
                    if(!StudioGuard.Owns(actor)||((FrameworkElement)editor.Shell.Content).IsEnabled)throw new Exception("no guard");
                    var cover=app.Windows.OfType<Window>().Single(w=>w.Title.StartsWith("AI 正在编辑"));
                    var pixels=new RenderTargetBitmap((int)cover.ActualWidth,(int)cover.ActualHeight,96,96,PixelFormats.Pbgra32);
                    pixels.Render((Visual)cover.Content);
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(pixels));
                    using(var output=File.Create(Path.Combine(Store.Root,"shield.png")))encoder.Save(output);
                    Console.WriteLine(JsonSerializer.Serialize(new{guarded=true,cover.ActualWidth,cover.ActualHeight}));
                    static JsonElement J(object o)=>JsonSerializer.SerializeToElement(o);
                    async Task<JsonElement> Step(object options)
                    {
                        var r=await StudioGuard.Step(actor,J(new{action="step",options}),token);
                        if(!r.Succeeded)throw new Exception(r.Text);
                        return JsonSerializer.Deserialize<JsonElement>(r.Text);
                    }
                    var info=await Step(new{action="inspect"});
                    int revision=info.GetProperty("revision").GetInt32();
                    try{await Step(new{action="load",path=name,revision=-1});throw new Exception("Stale revision accepted");}
                    catch(CageException e)when(e.Code=="CG585"){}
                    var loaded=await Step(new{action="load",path=name,revision});
                    revision=loaded.GetProperty("revision").GetInt32();
                    try{await StudioGuard.Step(actor with{Instance="not-owner"},J(new{action="handoff"}),token);throw new Exception("wrong owner accepted");}
                    catch(CageException e)when(e.Code=="CG815"){}
                    var packaged=await Step(new{action="package",revision});
                    Console.WriteLine(packaged);
                    var handoff=await StudioGuard.Step(actor,J(new{action="handoff",play=true}),token);
                    if(!handoff.Succeeded||StudioGuard.Active||!((FrameworkElement)editor.Shell.Content).IsEnabled)
                        throw new Exception("handoff");
                    Console.WriteLine(handoff.Text);
                    await Task.Delay(700,token);
                    File.WriteAllBytes(Path.Combine(Store.Root,"shown.png"),Convert.FromBase64String((await editor.Frame(true,token)).Image!));
                    StudioGuard.Begin(editor,actor,Environment.ProcessId);
                    DesktopProtection.SetPaused(true);
                    await Task.Delay(700,token);
                    DesktopProtection.SetPaused(false);
                    if(StudioGuard.Active)throw new Exception("pause not releasing");
                    Console.WriteLine("PASS");
                    done.SetResult();
                }
                catch(Exception ex){done.SetException(ex);}
                finally{StudioGuard.Stop();SimulatorWindow.Current?.Close();app.Shutdown();}
            };
            app.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();return done.Task;
    }
}
