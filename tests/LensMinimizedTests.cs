using System.IO;
using System.Windows;
using CageUGC;
using System.Security.Cryptography;
using System.Text.Json;

internal static class LensMinimizedTests
{
    // Only run from a separate test build with a copy of the installed simulator
    // and a fresh, empty project folder. Never load a user's saved project.
    internal static Task Run()
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            Ui.Install(app);
            app.Startup+=async (_,_)=>{
                try
                {
                    if(!File.Exists(Path.Combine(Store.Root,"lens-test.flag")) || SimulatorFiles.List().Length!=0)
                        throw new InvalidOperationException("Use a new test installation with no saved projects");
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    var token=timeout.Token;
                    var editor=await SimulatorWindow.Open(token);
                    var shell=app.Windows.OfType<Window>().Single(w=>w.Title=="2D 模拟器 · CageUGC");
                    var frame=await editor.Frame(true,token);
                    var source=JsonSerializer.Deserialize<JsonElement>(frame.Text).GetProperty("source").GetString();
                    shell.WindowState=WindowState.Minimized;
                    await Task.Delay(450,token);
                    async Task<(string hash,JsonElement meta)> Snap(string label)
                    {
                        var got=await editor.Frame(true,token);
                        var meta=JsonSerializer.Deserialize<JsonElement>(got.Text);
                        var hash=Convert.ToHexString(SHA256.HashData(Convert.FromBase64String(got.Image!)));
                        Console.WriteLine(JsonSerializer.Serialize(new{label,hash,meta}));
                        if(!meta.GetProperty("minimized").GetBoolean() || source!=meta.GetProperty("source").GetString())
                            throw new Exception("Wrong window state or wrong editor");
                        return (hash,meta);
                    }
                    var first=await Snap("minimized");
                    async Task Mark(string kind)
                    {
                        var mark=JsonSerializer.SerializeToElement(new{kind,x=70,y=60,endX=150,endY=120,
                            width=first.meta.GetProperty("width").GetInt32(),height=first.meta.GetProperty("height").GetInt32(),source});
                        await editor.Ink(mark,token);
                        await Task.Delay(700,token);
                    }
                    await Mark("circle");
                    var marked=await Snap("new circle");
                    await Mark("clear");
                    var cleared=await Snap("clear");
                    if(first.hash==marked.hash||cleared.hash!=first.hash)throw new Exception("source did not update");
                    Console.WriteLine("PASS");
                    done.SetResult();
                }catch(Exception e){done.SetException(e);}
                finally{SimulatorWindow.Current?.Close();app.Shutdown();}
            };
            app.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
