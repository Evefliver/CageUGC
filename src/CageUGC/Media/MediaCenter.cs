using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Collections.Concurrent;
using System.Windows;

namespace CageUGC;

internal sealed record MediaSettings(bool Allow=false,bool Mic=false,bool StopOffline=false,double VideoFloor=10,
 double AudioFloor=1,string Folder="",string Encoder="auto",string Priority="program",int ReturnDelay=-1,
 string Ffmpeg="",bool AudioOutput=false,bool DirectPreview=false,
 bool ProtectGames=true,string GameProcesses=GameGuard.DefaultNames);
internal sealed record CaptureRequest(string Desktop="",string Kind="",string Source="",long Hwnd=0,
 int X=0,int Y=0,int Width=0,int Height=0,string Quality="",int Fps=30,string Sound="none",
 int Pid=0,bool Mic=false,string AudioQuality="",int DurationSeconds=0,int PlaybackGain=100,int MicGain=100);
internal sealed record Budget(long Available,long Estimated,long Reserved,long Other)
{
    public long MissingBytes=>Math.Max(0,Estimated+Reserved+Other-Available);
    public bool Allowed=>MissingBytes==0;
}
internal sealed record VideoSize(int W,int H,int Rate);
internal sealed record RunSpec(string Id,CaptureRequest R,string File,VideoSize Size,long Floor,string MicPipe,
    int HostPid,string Encoder,string FF);
internal sealed record MediaReply(string State,string Detail="",string[]? Items=null,int Width=0,int Height=0,long Bytes=0);
internal static class MediaCenter
{
    internal const string Tool="cage_media_record";
    public static volatile MediaSettings Config=new();
    public static MainWindow Owner=null!;
    static string SettingsFile=>Path.Combine(Store.Root,"Media","media.json");
    public static string Folder=>string.IsNullOrWhiteSpace(Config.Folder)?Path.Combine(Store.Root,"Recordings"):Path.GetFullPath(Config.Folder,AppPaths.Root);
    public static string FF=>string.IsNullOrWhiteSpace(Config.Ffmpeg)?Path.Combine(AppContext.BaseDirectory,"Media","ffmpeg.exe"):Path.GetFullPath(Config.Ffmpeg,AppPaths.Root);
    public static string Message="尚未开始录制";
    public static bool Worker;
    static volatile bool sessionPressure;
    public static bool High{get=>sessionPressure||LoadMonitor.Limited;set=>sessionPressure=value;}
    internal static volatile bool RecordingFirst;
    internal static async Task SampleLoad(CancellationToken ct)
    {
        DateTime stamp=default;
        while(!ct.IsCancellationRequested){
            if(Worker)try{
                DateTime current=File.GetLastWriteTimeUtc(SettingsFile);
                if(current!=stamp){
                    Config=JsonSerializer.Deserialize<MediaSettings>(File.ReadAllBytes(SettingsFile),Store.Wire)??Config;
                    stamp=current;
                }
            }catch(IOException){}catch(JsonException){}catch(UnauthorizedAccessException){}
            await Task.Run(GameGuard.Refresh).ConfigureAwait(false);
            if(ct.IsCancellationRequested)return;
            if(Worker||RemoteHost.Enabled||Busy||MediaWindow.Opened||ViewerConnected) _=LoadMonitor.Sample();
            if(Worker)MediaProcess.UpdateStreamLimit();
            RecordingFirst=Config.Priority=="record"&&CaptureEngine.Active;
            await Task.Delay(1500,ct).ConfigureAwait(false);
        }
    }
    internal static volatile bool ViewerConnected;
    public static string Id()=>Guid.NewGuid().ToString("N");
    public static string Key(CageActor actor)=>actor.Role+"."+actor.Id;
    public static long Floor(CaptureRequest r)=>checked((long)Math.Ceiling(1e9*(r.Kind=="video"?Config.VideoFloor:Config.AudioFloor)));
    public static int AudioRate(string q)=>q switch{"economy"=>96,"high"=>256,"standard"=>160,_=>throw new ArgumentException("请指定音质。")};
    public static string Volume(string folder)
    {
        var buf=new System.Text.StringBuilder(1024);
        if(!GetVolumePathName(folder,buf,buf.Capacity))throw new IOException("无法确认保存卷。");
        return buf.ToString();
    }
    [DllImport("kernel32",CharSet=CharSet.Unicode)]static extern bool GetVolumePathName(string path,System.Text.StringBuilder output,int size);
    [DllImport("kernel32",CharSet=CharSet.Unicode)]static extern bool GetDiskFreeSpaceEx(string dir,out ulong avail,out ulong total,out ulong free);
    public static long Free(string folder)=>GetDiskFreeSpaceEx(folder,out var available,out _,out _)?checked((long)available):throw new IOException("无法检查可用空间。");
    public static VideoSize Size(CaptureRequest r,int width,int height)
    {
        if(r.Desktop is not ("main" or "clone")|| r.Kind is not("video" or "audio")|| r.DurationSeconds is <1 or >14400)
            throw new ArgumentException("必须指定桌面、录制类型和时长（1–14400 秒）。");
        if(r.Sound is not ("system" or "process" or "none" or "both") || (r.Sound is "process" or "both" && r.Pid<=0))
            throw new ArgumentException("请指定有效音源及进程。");
        if(r.PlaybackGain is <0 or >200||r.MicGain is <0 or >200)throw new ArgumentException("音量须为 0–200%。");
        if(r.Mic||r.Sound!="none") AudioRate(r.AudioQuality);
        if(r.Kind=="audio")return r.Mic||r.Sound!="none"?new(0,0,0):throw new ArgumentException("请至少选择一个音源。");
        if(r.Source is not("window" or "desktop" or "region")|| r.Fps is not(30 or 60))throw new ArgumentException("录像范围或帧率无效。");
        if(r.Source=="region"){
            if(r.X<0||r.Y<0||r.Width<2||r.Height<2||r.Width>width-r.X||r.Height>height-r.Y)
                throw new ArgumentException("选区超出屏幕。");
            width=r.Width;height=r.Height;
        }
        if(width<2||height<2)throw new ArgumentException("没有可录制的画面。");
        int edge=r.Quality switch{"original"=>int.MaxValue,"ultra"=>1440,"hd"=>1080,"sd"=>720,_=>throw new ArgumentException("请指定画质。")};
        double k=Math.Min(1,Math.Min(edge/(double)Math.Min(width,height),edge*16d/9/Math.Max(width,height)));
        int w=(int)(width*k)&~1,h=(int)(height*k)&~1;
        if(w<2||h<2)throw new ArgumentException("选区过小。");
        return new(w,h,(int)Math.Clamp(w*(double)h*r.Fps*(r.Quality=="original"?0.24:0.15)/1000,1500,120000));
    }
    public static long Estimate(CaptureRequest r,VideoSize size)
    {
        long kbps=size.Rate+(r.Mic||r.Sound!="none"?AudioRate(r.AudioQuality):0);
        return checked(kbps*125*r.DurationSeconds*108/100+4_194_304);
    }
    public static Budget Check(long available,long need,long floor,IEnumerable<(long Left,long Floor)> same)
    {
        long other=0;
        foreach(var a in same){other=checked(other+Math.Max(0,a.Left));floor=Math.Max(floor,a.Floor);}
        return new(available,need,floor,other);
    }
    internal static MediaSettings ReadSettings()
    {
        try{return File.Exists(SettingsFile)?JsonSerializer.Deserialize<MediaSettings>(File.ReadAllBytes(SettingsFile),Store.Wire)??new():new();}
        catch{return new();}
    }
    public static void Attach(MainWindow window,bool worker,CancellationToken lifetime)
    {
        Owner=window; Worker=worker;
        Config=ReadSettings();
        GameGuard.Refresh();
        _=SampleLoad(lifetime);
        if(!worker) _=Watch(lifetime);
        lifetime.Register(()=>{CaptureEngine.StopAll();RemotePeer.End();RemoteHost.Close();});
    }
    public static void Save(MediaSettings value)
    {
        if(Worker)throw new InvalidOperationException("请在主机设置权限。");
        if(!double.IsFinite(value.VideoFloor+value.AudioFloor)||Math.Min(value.VideoFloor,value.AudioFloor)<0||Math.Max(value.VideoFloor,value.AudioFloor)>100000)
            throw new ArgumentException("保留空间应在 0–100000 GB 之间。");
        _=GameGuard.Names(value.GameProcesses);
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        AtomicJson.Write(SettingsFile,value);Config=value;
        GameGuard.Refresh();
        foreach(var job in Jobs.Values.Where(j=>j.Active&&((!value.Allow&&j.Actor!="ui")||(!value.Mic&&j.Spec.R.Mic))))_=Finish(job,"授权已撤销");
    }
    public static bool Busy=>Jobs.Values.Any(x=>x.Active)||CaptureEngine.Active;
    internal sealed record Ticket(CaptureRequest R,int Session,string Actor,VideoSize Size,string Folder,DateTime Expires);
    internal sealed class Job(RunSpec spec,int session,string actor,string volume,long estimate,Process? client,bool stopOffline)
    {
        public readonly RunSpec Spec=spec;public readonly int Session=session;public readonly string Actor=actor;
        public readonly string Disk=volume;public readonly long Estimate=estimate;
        public readonly DateTime Started=DateTime.UtcNow;public readonly Process? Client=client;
        public readonly bool StopOffline=stopOffline;public CancellationTokenSource Lifetime=new();
        public volatile string Status="starting",Detail="";public int Closing;
        public bool Active=>Status is "starting" or "recording" or "saving";
        public long Bytes{get{try{return new FileInfo(Spec.File).Length;}catch(IOException){return 0;}catch(UnauthorizedAccessException){return 0;}}}
        public DateTime? Ended;
        public object Report()=>new{jobId=Spec.Id,status=Status,detail=Detail,elapsedSeconds=(int)((Ended??DateTime.UtcNow)-Started).TotalSeconds,
            writtenBytes=Bytes,file=Path.GetFileName(Spec.File),desktop=Spec.R.Desktop,kind=Spec.R.Kind,durationSeconds=Spec.R.DurationSeconds};
    }
    internal static readonly ConcurrentDictionary<string,Job> Jobs=new();
    static readonly Dictionary<string,Ticket> tickets=new();
    static readonly Dictionary<string,(string Ticket,Job Job)> requests=new();
    static readonly SemaphoreSlim gate=new(1,1);
    internal static async Task<MediaReply> Send(int session,string op,object arg)
    {
        var call=JsonSerializer.SerializeToElement(new{name="internal_media",arguments=new{op,data=arg}},Store.Wire);
        if(session==Sessions.Current)return await Local(Mcp.Arguments(call));
        using var timeout=new CancellationTokenSource(15_000);
        var ret=await SessionPipe.Request(session,call,false,TeamOptions.Load().LocalOperator(),timeout.Token);
        if(ret.IsError)throw new InvalidOperationException(ret.Text);
        return JsonSerializer.Deserialize<MediaReply>(ret.Text,Store.Wire)!;
    }
    public static async Task<MediaReply> Local(JsonElement a)
    {
        var v=a.GetProperty("data");
        return Mcp.Str(a,"op") switch{
            "pick"=>await Owner.Dispatcher.InvokeAsync(RegionPicker.Pick),
            "probe"=>CaptureEngine.Probe(v.Deserialize<CaptureRequest>(Store.Wire)!),
            "start"=>await CaptureEngine.Start(v.Deserialize<RunSpec>(Store.Wire)!),
            "status"=>CaptureEngine.Status(v.GetString()!),
            "stop"=>await CaptureEngine.Stop(v.GetString()!),
            "offer"=>await RemotePeer.Offer(v.Deserialize<OfferSpec>(Store.Wire)!),
            "cancelReturn"=>RemotePeer.CancelAuto(), "bye"=>RemotePeer.End(), "peer"=>RemotePeer.State(),
            _=>throw new InvalidOperationException()};
    }
    public static int Target(string desktop)=>desktop switch{"main"=>checked((int)Sessions.Console),"clone"=>Sessions.Child()??throw new InvalidOperationException("请先连接分身。"),_=>throw new ArgumentException("请选择目标桌面。")};
    public static async Task<ToolResult> McpCall(CageActor actor,JsonElement args,int caller)
    {
        if(!Config.Allow||Worker)throw new CageException("CG850","主机未授权 MCP 录制。");
        if(Mcp.Str(args,"action")=="prepare" && (!args.TryGetProperty("durationSeconds",out _)||
            Mcp.Str(args,"kind")=="audio"&&string.IsNullOrWhiteSpace(Mcp.Str(args,"audioQuality"))))
            throw new ArgumentException("录制必须提交质量和时长。");
        return await Call(Key(actor),args,caller);
    }
    public static async Task<ToolResult> Call(string actor,JsonElement a,int caller=0)
    {
        await gate.WaitAsync();
        try{
            if(actor!="ui"&&!Config.Allow)throw new InvalidOperationException("录制未授权。");
            var action=Mcp.Str(a,"action");
            if(action is "stop" or "status"){
                string? id=Mcp.Str(a,"jobId");
                if(action=="status"&&string.IsNullOrEmpty(id))return ToolResult.From(new{jobs=Jobs.Values.Where(j=>j.Actor==actor).OrderByDescending(j=>j.Started).Take(30).Select(j=>j.Report())});
                if(!Jobs.TryGetValue(id??"",out var item)||actor!=item.Actor)throw new ArgumentException("任务不存在。");
                if(action=="stop")await Finish(item,"手动停止");return ToolResult.From(item.Report());
            }
            if(action=="capabilities"){
                var target=Target(Mcp.Str(a,"desktop")??"main");
                var sources=await Send(target,"probe",new CaptureRequest());
                return ToolResult.From(new{sources,Config.VideoFloor,Config.AudioFloor,Config.Mic,Config.StopOffline,maxSeconds=14400,
                    video=new[]{"original","ultra","hd","sd"},audio=new[]{"economy","standard","high"},ffmpeg=File.Exists(FF)});
            }
            if(!File.Exists(FF))throw new InvalidOperationException("未找到 FFmpeg，请在录制设置中指定路径。");
            var now=DateTime.UtcNow;
            foreach(var stale in tickets.Where(k=>k.Value.Expires<=now).ToArray())tickets.Remove(stale.Key);
            string plan=Mcp.Str(a,"planId")??"",request=actor+"/"+Mcp.Str(a,"requestId");
            CaptureRequest r;
            if(action=="start"){
                if(string.IsNullOrWhiteSpace(Mcp.Str(a,"requestId")))throw new ArgumentException("缺少 requestId。");
                if(requests.TryGetValue(request,out var prior))return prior.Ticket==plan?ToolResult.From(prior.Job.Report()):throw new ArgumentException("请求编号已使用。");
                if(!tickets.TryGetValue(plan,out var ticket)||ticket.Actor!=actor)throw new ArgumentException("申请不存在或已过期。");
                r=ticket.R;
            }else if(action=="prepare")r=a.Deserialize<CaptureRequest>(Store.Wire)!;
            else throw new ArgumentException("无效操作。");
            if(r.Kind=="audio")r=r with{Source="",Hwnd=0};
            if(r.Mic&&!Config.Mic)throw new UnauthorizedAccessException("请在主机上单独授权麦克风。");
            if(actor!="ui" && r.Desktop=="clone" && r.Kind=="video" && GameGuard.Protected(GameGuard.Refresh()))
                throw new CageException(GameGuard.Code,"主桌面保护中，暂不接受新的分身自动录像。已开始的录制继续。");
            int session=Target(r.Desktop);
            MediaReply probe=await Send(session,"probe",r);
            var size=Size(r,probe.Width,probe.Height);
            string folder=Folder;Directory.CreateDirectory(folder);
            string disk=Volume(folder);long need=Estimate(r,size),floor=Floor(r);
            var b=Check(Free(folder),need,floor,Jobs.Values.Where(j=>j.Active&&j.Disk==disk).Select(j=>(j.Estimate-j.Bytes,j.Spec.Floor)));
            if(!b.Allowed){
                Warn($"空间不足，还差 {b.MissingBytes/1e9:F3} GB，已拒绝录制。");
                return new ToolResult(JsonSerializer.Serialize(new{status="rejected",reason="insufficient_space",availableBytes=b.Available,
                    estimatedBytes=need,reserveBytes=b.Reserved,otherBytes=b.Other,missingBytes=b.MissingBytes,started=false},Store.Wire),IsError:true);
            }
            if(new DriveInfo(disk).DriveFormat=="FAT32"&&need>=4294967296L)throw new IOException("预计超过 FAT32 单文件上限。");
            if(action=="prepare"){
                if(tickets.Count>=128)throw new InvalidOperationException("等待处理的申请过多。");
                plan=Id();tickets[plan]=new(r,session,actor,size,folder,now.AddMinutes(2));
                return ToolResult.From(new{status="ready",planId=plan,estimatedBytes=need,reserveBytes=b.Reserved,availableBytes=b.Available,otherBytes=b.Other,size});
            }
            var t=tickets[plan];
            if(t.Session!=session||t.Size!=size||t.Folder!=folder)throw new InvalidOperationException("来源或目录已变化，请重新申请。");
            tickets.Remove(plan);
            string jid=Id(),path=Path.Combine(folder,$"Cage-{DateTime.Now:yyyyMMdd-HHmmss}-{jid[..10]}."+(r.Kind=="video"?"mp4":"m4a"));
            var spec=new RunSpec(jid,r,path,size,floor,r.Mic?"CageMic-"+Id():"",Environment.ProcessId,Config.Encoder,FF);
            var job=new Job(spec,session,actor,disk,need,caller>0?Process.GetProcessById(caller):null,Config.StopOffline);
            if(actor!="ui"&&!Config.Allow||r.Mic&&!Config.Mic)throw new UnauthorizedAccessException();
            Jobs[jid]=job;
            try{
                if(r.Mic)AudioFeed.Start(spec.MicPipe,null,true,job.Lifetime.Token,ex=>_=Finish(job,"麦克风不可用 "+ex.Message));
                var started=await Send(session,"start",spec);
                if(started.State!="recording")throw new IOException(started.Detail);
                if(job.Closing!=0||actor!="ui"&&!Config.Allow||r.Mic&&!Config.Mic)
                    throw new InvalidOperationException("录制已取消。");
                job.Status="recording";
                requests[request]=(plan,job);
                Message="录制中 · "+Path.GetFileName(path);
                return ToolResult.From(job.Report());
            }catch{job.Status="failed";job.Ended=DateTime.UtcNow;job.Lifetime.Cancel();job.Client?.Dispose();try{await Send(session,"stop",jid);}catch{}throw;}
        }finally{gate.Release();}
    }
    public static void Warn(string msg){
        Message=msg;
        if(Owner!=null)Owner.Dispatcher.InvokeAsync(()=>Owner.MediaWarning(msg));
    }
    public static async Task Finish(Job job,string why)
    {
        if(!job.Active||Interlocked.Exchange(ref job.Closing,1)!=0)return;
        job.Status="saving";
        try{
            var response=await Send(job.Session,"stop",job.Spec.Id);
            job.Detail=why+" "+response.Detail;
            job.Status=response.State;
        }catch(Exception ex){job.Detail=why+" "+ex.Message;job.Status="failed";}
        finally{job.Lifetime.Cancel();job.Client?.Dispose();job.Ended=DateTime.UtcNow;}
        Message=job.Detail+(job.Status=="saved"?" · 已保存":" · 请检查文件");
        if(job.Status!="saved"||job.Detail.Contains("空间")||why.Contains("失败"))Warn(Message);
    }
    internal static async Task Watch(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested){
            await Task.Delay(600,ct);
            foreach(var j in Jobs.Values.Where(j=>j.Status=="recording").ToArray()){
                if(j.Status!="recording")continue;
                try{
                    string? reason=Free(Path.GetDirectoryName(j.Spec.File)!)<j.Spec.Floor?"空间不足":
                        j.Client!=null&&j.StopOffline&&j.Client.HasExited?"MCP 已断开":
                        (DateTime.UtcNow-j.Started).TotalSeconds>=j.Spec.R.DurationSeconds+3?"已到时":
                        (await Send(j.Session,"status",j.Spec.Id)).State!="recording"?"采集结束":null;
                    if(reason!=null)await Finish(j,reason);
                }catch(Exception ex){await Finish(j,"检查失败 "+ex.Message);}
            }
        }
    }
}
