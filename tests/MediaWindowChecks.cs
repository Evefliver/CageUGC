using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;
using CageUGC;

internal static class MediaWindowChecks
{
    internal static int Run(string ff,string dir)
    {
        var result=1;
        var thread=new Thread(()=>{
            var window=new Window{ShowActivated=false,ShowInTaskbar=false,Topmost=false,WindowStyle=WindowStyle.None,
                Background=Brushes.DarkSlateBlue,Width=480,Height=270,Left=0,Top=0};
            var sample=new TextBlock{Text="CageUGC 1.5 · 独立采集检查",Foreground=Brushes.White,Margin=new Thickness(12),FontSize=20};
            window.Content=sample;
            window.Loaded+=async(_,_)=>{
                try{
                    using var life=new CancellationTokenSource();
                    _=MediaCenter.Watch(life.Token);
                    var hwnd=new WindowInteropHelper(window).Handle.ToInt64();
                    MediaCenter.Config=new(Allow:true,Folder:dir,Ffmpeg:ff);
                    async Task<JsonElement> Run(object arg)
                    {
                        var response=await MediaCenter.Call("local-test",JsonSerializer.SerializeToElement(arg,Store.Wire));
                        if(response.IsError)throw new Exception(response.Text);
                        return JsonSerializer.Deserialize<JsonElement>(response.Text);
                    }
                    var plan=await Run(new{action="prepare",kind="video",desktop="main",source="window",hwnd,quality="original",fps=30,durationSeconds=4});
                    var request=new{action="start",planId=plan.GetProperty("planId").GetString(),requestId="check"};
                    var response=await Run(request);
                    var id=response.GetProperty("jobId").GetString()!;
                    var repeat=await Run(request);
                    if(repeat.GetProperty("jobId").GetString()!=id)throw new Exception("duplicate");
                    for(int i=0;i<100;i++){
                        sample.Text="CageUGC 1.5 · 独立采集检查\n"+i;await Task.Delay(50);
                    }
                    var status=await Run(new{action="stop",jobId=id});Console.WriteLine(status);
                    if(status.GetProperty("status").GetString()!="saved")throw new Exception("file not saved");
                    foreach(var end in new[]{true,false}){
                        MediaCenter.Config=MediaCenter.Config with{StopOffline=end};
                        using var client=Process.Start(new ProcessStartInfo("ping.exe","-n 3 127.0.0.1"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true})!;
                        var cfg=JsonSerializer.SerializeToElement(new{action="prepare",kind="video",desktop="main",source="window",hwnd,quality="hd",fps=30,durationSeconds=7},Store.Wire);
                        var prepared=await MediaCenter.McpCall(CageActor.Local,cfg,client.Id);
                        using var planData=JsonDocument.Parse(prepared.Text);
                        var begin=JsonSerializer.SerializeToElement(new{action="start",planId=planData.RootElement.GetProperty("planId").GetString(),requestId=MediaCenter.Id()},Store.Wire);
                        var started=await MediaCenter.McpCall(CageActor.Local,begin,client.Id);
                        using var doc=JsonDocument.Parse(started.Text);
                        var item=MediaCenter.Jobs[doc.RootElement.GetProperty("jobId").GetString()!];
                        await client.WaitForExitAsync();
                        await Task.Delay(2500);
                        Console.WriteLine($"disconnect stop={end} status={item.Status} detail={item.Detail}");
                        if(end!=(!item.Active))throw new Exception("disconnect policy");
                        if(!end)await MediaCenter.Finish(item,"test end");
                    }
                    life.Cancel();result=0;
                }catch(Exception e){Console.Error.WriteLine(e);}
                finally{window.Close();window.Dispatcher.InvokeShutdown();}
            };
            window.Show();System.Windows.Threading.Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();return result;
    }
}
