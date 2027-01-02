using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace CageUGC;
internal static class AudioFeed
{
    public static void Start(string name,int? pid,bool mic,CancellationToken ct,Action<Exception> fail)
    {
        var pipe=new NamedPipeServerStream(name,PipeDirection.Out,1,PipeTransmissionMode.Byte,
            PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous,0,192000);
        _=Task.Run(async ()=>{
            using(pipe)
            using(ct.Register(pipe.Dispose))
            try{
                await pipe.WaitForConnectionAsync(ct);
                Wasapi.Record(14400000,false,pid,()=>{},(samples,count,flags)=>{
                    pipe.Write(MemoryMarshal.AsBytes(samples.AsSpan(0,count*2)));
                },Sessions.RequireOrdinaryDesktop,ct,true,mic);
            }catch(Exception e){if(!ct.IsCancellationRequested)fail(e);}
        });
    }
}

internal static class CaptureEngine
{
    internal static readonly ConcurrentDictionary<string,Recording> Runs=new();
    internal static bool Active=>Runs.Values.Any(r=>!r.Done.Task.IsCompleted);
    [DllImport("user32.dll")]static extern bool IsIconic(nint h);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")]static extern bool GetWindowRect(nint h,out Rect r);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(nint h,out int pid);
    [DllImport("user32.dll")]static extern nint MonitorFromPoint(long point,uint flags);
    [StructLayout(LayoutKind.Sequential)]struct Rect{public int L,T,R,B;}
    internal static int Verify(long h)
    {
        if(h<=0||!IsWindowVisible((nint)h)||IsIconic((nint)h)||GetWindowThreadProcessId((nint)h,out int id)==0)
            throw new InvalidOperationException("指定窗口已关闭或最小化。");
        using var p=Process.GetProcessById(id);
        if(p.SessionId!=Sessions.Current)throw new UnauthorizedAccessException("窗口不在本会话。");
        return id;
    }
    internal static MediaReply Probe(CaptureRequest r)
    {
        Sessions.RequireOrdinaryDesktop();
        var bounds=Screen.PrimaryScreen!.Bounds;
        int w=bounds.Width,h=bounds.Height;
        if(r.Kind=="video"&&r.Source=="window"){
            Verify(r.Hwnd);if(!GetWindowRect((nint)r.Hwnd,out var rect))throw new IOException("无法读取窗口范围。");
            w=rect.R-rect.L;h=rect.B-rect.T;
        }
        if(r.Sound is "process" or "both"){
            using var proc=Process.GetProcessById(r.Pid);
            if(proc.SessionId!=Sessions.Current||proc.HasExited)throw new ArgumentException("请选择本桌面运行中的进程。");
        }
        List<string> windows=[];
        if(r.Kind=="")foreach(var proc in Process.GetProcesses()){
            using(proc)try{
                if(proc.SessionId==Sessions.Current&&proc.MainWindowHandle!=0&&proc.MainWindowTitle.Length>0)
                    windows.Add($"{proc.MainWindowHandle.ToInt64()}|{proc.Id}|{proc.ProcessName}");
            }catch{}
        }
        return new("ready",Items:windows.Take(128).ToArray(),Width:w,Height:h);
    }
    internal static string Source(CaptureRequest r,VideoSize s)
    {
        if(r.Source=="region")MediaCenter.Size(r,Screen.PrimaryScreen!.Bounds.Width,Screen.PrimaryScreen.Bounds.Height);
        string target=r.Source=="window"?"hwnd="+r.Hwnd:"hmonitor="+MonitorFromPoint(0,1).ToInt64();
        if(r.Source=="region")target+=$":crop_left={r.X}:crop_top={r.Y}:crop_right={Screen.PrimaryScreen!.Bounds.Width-r.X-r.Width}:crop_bottom={Screen.PrimaryScreen!.Bounds.Height-r.Y-r.Height}";
        return $"gfxcapture={target}:display_border=1:width={s.W}:height={s.H}:scale_mode=bicubic:resize_mode=scale_aspect:max_framerate={r.Fps}";
    }
    internal static Process Create(string ff,params string[] args)
    {
        var p=new Process{StartInfo=new(ff){RedirectStandardError=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            CreateNoWindow=true,UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(ff)!}};
        foreach(var a in new[]{"-hide_banner","-loglevel","error","-nostats","-n"}.Concat(args))p.StartInfo.ArgumentList.Add(a);
        return p;
    }
    static readonly ConcurrentDictionary<string,string> Preferred=new();
    public static string Encoder(string ff,string wanted)
    {
        if(wanted=="software")return "libopenh264";
        if(wanted is "h264_nvenc" or "h264_qsv" or "h264_amf")return wanted;
        return Preferred.GetOrAdd(ff,_=>{
            foreach(var enc in new[]{"h264_nvenc","h264_qsv","h264_amf"}){
                using var p=Create(ff,"-f","lavfi","-i","color=s=640x360","-frames:v","1","-c:v",enc,"-f","null","-");
                p.Start();if(!p.WaitForExit(1800)){p.Kill();continue;}if(p.ExitCode==0)return enc;
            }
            return "libopenh264";
        });
    }
    internal static string[] Arguments(RunSpec job,string pipe,string enc,string? testSource=null)
    {
        var r=job.R;
        List<string> a=[];
        int audio=0;
        foreach(var name in new[]{pipe,job.MicPipe}.Where(s=>s.Length>0)){
            a.AddRange(["-probesize","4096","-analyzeduration","0","-f","s16le","-ar","48000","-ac","2","-i",@"\\.\pipe\"+name]);audio++;
        }
        if(r.Kind=="video"){
            string path=testSource??(Source(r,job.Size)+(enc=="h264_nvenc"?"":",hwdownload,format=bgra,format=yuv420p"));
            a.AddRange(["-filter_complex",path+"[v]","-map","[v]","-c:v",enc,"-b:v",job.Size.Rate+"k",
                "-maxrate",job.Size.Rate+"k","-bufsize",job.Size.Rate*2+"k","-g",(2*r.Fps).ToString(),"-r",r.Fps.ToString()]);
        }
        if(audio>0){
            if(audio==2)a.AddRange(["-filter_complex",$"[0:a]volume={r.PlaybackGain}/100[play];[1:a]volume={r.MicGain}/100[mic];[play][mic]amix=inputs=2:duration=shortest:normalize=1[mix]","-map","[mix]"]);
            else a.AddRange(["-map","0:a","-af",$"volume={(r.Mic?r.MicGain:r.PlaybackGain)}/100"]);
            a.AddRange(["-c:a","aac","-b:a",MediaCenter.AudioRate(r.AudioQuality)+"k"]);
        }
        a.AddRange(["-t",r.DurationSeconds.ToString(),"-movflags","+frag_keyframe+empty_moov+default_base_moof",
            "-frag_duration","2000000","-flush_packets","1","-f","mp4",job.File]);
        return a.ToArray();
    }
    internal sealed class Recording(RunSpec spec)
    {
        public readonly TaskCompletionSource<MediaReply> Done=new(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly CancellationTokenSource stop=new();
        public string Reason="";
        public void Halt(string reason=""){if(reason!="")Reason=reason;stop.Cancel();}
        public async Task Run(TaskCompletionSource<bool> ready)
        {
            try{
                var r=spec.R;
                using var parent=Process.GetProcessById(spec.HostPid);
                var original=Screen.PrimaryScreen!.Bounds;
                int window=r.Source=="window"?Verify(r.Hwnd):0;
                string pipe=r.Sound=="none"?"":"CageSound-"+MediaCenter.Id();
                var enc=r.Kind=="video"?Encoder(spec.FF,spec.Encoder):"";
                if(pipe!="")AudioFeed.Start(pipe,r.Sound=="process"?r.Pid:null,false,stop.Token,e=>Halt("音源中断 "+e.Message));
                using var p=Create(spec.FF,Arguments(spec,pipe,enc));
                stop.Token.ThrowIfCancellationRequested();
                MediaProcess.Launch(p,false);
                var errors=p.StandardError.ReadToEndAsync();
                var clock=Stopwatch.StartNew();
                try{
                    while(!p.HasExited&&!stop.IsCancellationRequested){
                        if(clock.ElapsedMilliseconds>=450)ready.TrySetResult(true);
                        if(parent.HasExited){Reason="主机退出";break;}
                        if(clock.Elapsed.TotalSeconds>r.DurationSeconds+3)break;
                        try{
                            Sessions.RequireOrdinaryDesktop();
                            if(r.Source=="region" && Screen.PrimaryScreen!.Bounds!=original)throw new IOException("桌面分辨率已更改");
                            if(window!=0&&Verify(r.Hwnd)!=window)throw new IOException("窗口已变更");
                            if(MediaCenter.Free(Path.GetDirectoryName(spec.File)!)<spec.Floor){Reason="磁盘空间不足";break;}
                        }catch(Exception ex){Reason=ex.Message;break;}
                        await Task.Delay(180);
                    }
                }finally{await Quit(p);}
                string error=(await errors).Trim();
                bool valid=p.ExitCode==0&&File.Exists(spec.File)&&new FileInfo(spec.File).Length>1024;
                if(!valid)Reason+=" 未能完整保存 "+error[..Math.Min(220,error.Length)];
                Done.TrySetResult(new(valid?"saved":"failed",Reason));
                ready.TrySetResult(valid);
            }catch(Exception e){Done.TrySetResult(new("failed",e.Message));ready.TrySetResult(false);}
            finally{stop.Cancel();}
        }
    }
    public static async Task Quit(Process p)
    {
        if(p.HasExited)return;
        try{await p.StandardInput.WriteLineAsync("q");await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));}
        catch{if(!p.HasExited)p.Kill();}
    }
    internal static async Task<MediaReply> Start(RunSpec spec)
    {
        var task=new Recording(spec);if(!Runs.TryAdd(spec.Id,task))throw new InvalidOperationException("任务已存在。");
        var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _=Task.Run(()=>task.Run(ready));
        if(!await ready.Task)return await task.Done.Task;
        return new("recording");
    }
    internal static MediaReply Status(string id)=>!Runs.TryGetValue(id,out var run)?new("failed","任务不存在"):
        run.Done.Task.IsCompleted?run.Done.Task.Result:new("recording");
    internal static async Task<MediaReply> Stop(string id)
    {
        if(!Runs.TryGetValue(id,out var run))return new("failed","任务不存在");
        run.Halt();return await run.Done.Task;
    }
    internal static void StopAll(){foreach(var task in Runs.Values)task.Halt();}
}
