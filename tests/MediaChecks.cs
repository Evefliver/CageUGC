using System.IO;
using System.Text.Json;
using System.IO.Pipes;
using CageUGC;
internal static class MediaChecks
{
 public static async Task Run(string ff,string dir)
 {
    int passed=0;
    void Verify(bool success,string key){if(!success)throw new Exception(key);Console.WriteLine($"PASS {key}");passed++;}
    Directory.CreateDirectory(dir);
    var request=new CaptureRequest("clone","video","desktop",Quality:"hd",Fps:60,DurationSeconds:14400);
    var size=MediaCenter.Size(request,2560,1600);
    Verify(size.W==1728&&size.H==1080,"aspect ratio");
    Verify(MediaCenter.Size(request,800,600).W==800,"no upscale");
    foreach(var mode in new[]{"original","ultra","hd","sd"})
      Verify(MediaCenter.Size(request with{Quality=mode},3840,2160).H is 2160 or 1440 or 1080 or 720,mode);
    foreach(int n in new[]{-1,0,14401}){try{MediaCenter.Size(request with{DurationSeconds=n},720,480);throw new Exception();}catch(ArgumentException){Verify(true,"duration "+n);}}
    try{MediaCenter.Size(request with{Source="region",X=900,Y=0,Width=int.MaxValue,Height=40},1280,720);throw new Exception();}catch(ArgumentException){Verify(true,"region overflow");}
    Verify(MediaCenter.Check(28,18,10,[]).Allowed,"threshold equal");
    Verify(MediaCenter.Check(25,18,10,[]).MissingBytes==3,"short by three");
    Verify(MediaCenter.Check(242,4,10,[(140,100)]).MissingBytes==2,"concurrent peak reserve");
    Verify(MediaCenter.Floor(request)==10000000000 && MediaCenter.Floor(request with{Kind="audio"})==1000000000,"default floors");
    Verify(MediaCenter.Estimate(request,size)>int.MaxValue,"large file budget");
    var spec=new RunSpec("test",request with{DurationSeconds=3},Path.Combine(dir,"pattern.mp4"),size,0,"",0,"auto",ff);
    using(var p=CaptureEngine.Create(ff,CaptureEngine.Arguments(spec,"",CaptureEngine.Encoder(ff,"auto"),"testsrc2=size=640x360:rate=60"))){
        p.Start();var e=await p.StandardError.ReadToEndAsync();await p.WaitForExitAsync();Verify(p.ExitCode==0,"H264 "+e);
    }
    foreach(var q in new[]{"economy","standard","high"}){
        var a=spec with{R=request with{Kind="audio",AudioQuality=q,Sound="system",DurationSeconds=2},File=Path.Combine(dir,q+".m4a")};
        string name="media-test-"+MediaCenter.Id();
        using var pipe=new NamedPipeServerStream(name,PipeDirection.Out,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
        using var proc=CaptureEngine.Create(ff,CaptureEngine.Arguments(a,name,""));
        proc.Start();using var timeout=new CancellationTokenSource(10000);
        var connected=pipe.WaitForConnectionAsync(timeout.Token);if(await Task.WhenAny(connected,proc.WaitForExitAsync())!=connected)throw new Exception(await proc.StandardError.ReadToEndAsync());await connected;
        await pipe.WriteAsync(new byte[384000],timeout.Token);pipe.Close();
        await proc.WaitForExitAsync(timeout.Token);Verify(proc.ExitCode==0,"audio "+q+" "+await proc.StandardError.ReadToEndAsync());
    }
    var mix=spec with{R=request with{DurationSeconds=2,AudioQuality="standard",Sound="system",Mic=true,MicGain=80},File=Path.Combine(dir,"mixed.mp4"),MicPipe=MediaCenter.Id()};
    string mixPipe=MediaCenter.Id();
    using(var output=CaptureEngine.Create(ff,CaptureEngine.Arguments(mix,mixPipe,"libopenh264","testsrc2=size=640x360:rate=60"))){
        using var l=new NamedPipeServerStream(mixPipe,PipeDirection.Out,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
        using var r=new NamedPipeServerStream(mix.MicPipe,PipeDirection.Out,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
        using var expiry=new CancellationTokenSource(15000);
        async Task Push(NamedPipeServerStream stream){
            await stream.WaitForConnectionAsync(expiry.Token);
            await stream.WriteAsync(new byte[384000],expiry.Token);stream.Close();
        }
        output.Start();
        await Task.WhenAll(Push(l),Push(r));
        await output.WaitForExitAsync(expiry.Token);
        Verify(output.ExitCode==0,"video + two audio inputs "+await output.StandardError.ReadToEndAsync());
    }
    Console.WriteLine("Checks: "+passed);
    RemotePeer.TestPattern=true;
    MediaCenter.Config=new(Ffmpeg:ff);
    string pw=await Console.In.ReadLineAsync()??throw new InvalidDataException();
    await RemoteHost.Open(new(49887,"","",false,pw,false,false,false,true,false,false,false,"","",""));
    Console.WriteLine("Ready");
    await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(75));
    RemoteHost.Close();
 }
}
