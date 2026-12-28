using System.Diagnostics;
using System.Text.Json;

namespace CageUGC;

internal static class CloneAudio
{
    private static readonly object Gate = new();
    private static Job? active;
    internal static volatile bool Allowed;
    internal static bool Listening { get { lock(Gate) return active?.Running==true; } }
    internal static bool IsTool(string name) => name is "cage_audio_status" or "cage_audio_listen"
        or "cage_audio_start" or "cage_audio_read" or "cage_audio_stop" or "cage_audio_test";
    private static CageException Invalid(string s) => new("CG113",s);
    internal static int Number(JsonElement args,string field,int fallback,int min,int max)
    {
        if (args.ValueKind!=JsonValueKind.Object || !args.TryGetProperty(field,out _)) return fallback;
        if (Mcp.Num(args,field) is int value && value>=min && value<=max) return value;
        throw Invalid($"{field} 应为 {min} 到 {max} 的整数。");
    }

    internal sealed class Samples(int milliseconds)
    {
        private readonly short[] pcm = new short[checked(milliseconds*48)];
        private int count, packets, breaks;
        internal void Write(short[] data,int length,int flags)
        {
            lock(pcm)
            {
                if(length<0 || length>pcm.Length-count) throw Invalid("采样越界。");
                Array.Copy(data,0,pcm,count,length);
                count+=length;
                packets++;
                if ((flags&1)!=0) breaks++;
            }
        }
        internal int Count { get { lock(pcm) return count; } }
        internal short[] Part(int offset, int length)
        {
            lock (pcm)
                return offset >= count ? [] : pcm.AsSpan(offset, Math.Min(count-offset,length)).ToArray();
        }
        internal void Clear() { lock(pcm) { Array.Clear(pcm); count=packets=breaks=0; } }
        internal ToolResult Slice(int offset,int length,bool audio,bool running,bool test,int? pid,string? id)
        {
            short[] copy;
            int total, packetsNow, discontinuities;
            lock(pcm)
            {
                if(offset<0 || offset>pcm.Length || length<0 || length>480000) throw Invalid("读取位置或长度不正确。");
                total=count;
                packetsNow=packets;
                discontinuities=breaks;
                copy=offset>=count?[]:pcm.AsSpan(offset,Math.Min(length,count-offset)).ToArray();
            }
            int peak=0;
            double sum=0;
            var levels=new List<int>();
            for(int i=0;i<copy.Length;i+=4800)
            {
                int local=0;
                for(int j=i;j<Math.Min(i+4800,copy.Length);j++)
                {
                    int x=copy[j];
                    local=Math.Max(local,Math.Abs(x));
                    sum+=(double)x*x;
                }
                levels.Add(local);
                peak=Math.Max(peak,local);
            }
            double rms=copy.Length==0?0:Math.Sqrt(sum/copy.Length);
            double? dbfs=rms==0?null:Math.Round(20*Math.Log10(rms/32768),2);
            var data=new { session=Sessions.Current, stream=id, pid, running, offset, next=offset+copy.Length,
                available=total, frames=copy.Length, rate=48000, channels=1, bits=16,
                durationMs=copy.Length/48d, peak, rmsDbfs=dbfs, packets=packetsNow, discontinuities,
                source=pid.HasValue?"processTree":"remoteRender", peak100ms=levels,
                signal=copy.Length==0?"noPackets":peak<=2?"silent":"sound",
                testPassed=test?(bool?)(peak>20 && TonePresent(copy)):null };
            return ToolResult.From(data) with { Audio=audio && copy.Length>0?Convert.ToBase64String(Wave(copy)):null };
        }
    }

    internal static bool TonePresent(ReadOnlySpan<short> samples)
    {
        // 100 ms analysis windows. Reject broadband noise and unrelated playback.
        for(int pos=0;pos+4800<=samples.Length;pos+=2400)
        {
            double a=0,b=0,energy=0;
            double coef=2*Math.Cos(2*Math.PI*823/48000);
            for(int i=pos;i<pos+4800;i++)
            {
                double s=samples[i], v=s+coef*a-b;
                b=a;a=v;energy+=s*s;
            }
            if(energy>4800*100 && (a*a+b*b-coef*a*b)*2>0.32*4800*energy) return true;
        }
        return false;
    }

    internal static byte[] Wave(short[] pcm)
    {
        int size=checked(pcm.Length*2);
        using var bytes=new MemoryStream(size+44);
        using var w=new BinaryWriter(bytes);
        w.Write("RIFF"u8); w.Write(size+36); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(48000); w.Write(96000);
        w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(size);
        w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm.AsSpan()));
        return bytes.ToArray();
    }

    private sealed class Job(string owner,int duration,int? pid,bool background)
    {
        internal readonly string Id=Guid.NewGuid().ToString("N");
        internal long Started;
        internal readonly string Owner=owner;
        internal readonly bool Background=background;
        internal readonly int? Pid=pid;
        internal readonly Samples Buffer=new(duration);
        internal readonly CancellationTokenSource Stop=new();
        internal readonly TaskCompletionSource Ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal volatile bool Running=true;
        internal Exception? Problem;
    }
    internal static AudioCues.Report Events(string stream, AudioCues.Settings settings, int offset = -1, int length = 0)
    {
        Guard(true);
        var owner = OperationTiming.Current.Value?.ActorInstance;
        Job job;
        short[] samples;
        short[]? reference;
        lock (Gate)
        {
            if (active is not { Background:true } found || found.Owner != owner || found.Id != stream || found.Problem != null)
                throw new CageException("CG364","请使用同一连接已开启的分身音频监听。");
            job = found;
            if (offset < 0)
            {
                length = Math.Max(240, settings.SampleMs + 80)*48;
                offset = Math.Max(0, (job.Buffer.Count-length)/960*960);
            }
            samples = job.Buffer.Part(offset, length);
            reference = settings.Offset.HasValue ? job.Buffer.Part(settings.Offset.Value, settings.SampleMs*48) : null;
        }
        var report = AudioCues.Detect(samples, offset, reference, settings, job.Started);
        Guard(true);
        lock (Gate) if (job != active) throw new CageException("CG364", "音频任务已结束。");
        return report;
    }

    private static void Drop(Job job)
    {
        lock(Gate)
        {
            if(active==job) active=null;
            job.Stop.Cancel();
            job.Buffer.Clear();
        }
    }
    internal static void Reset()
    {
        lock(Gate) { if(active is Job j) Drop(j); }
    }
    private static void Require()
    {
        Sessions.RequireInteractive();
        if(!Allowed || !Store.Load().Settings.AudioMonitor || DesktopProtection.Paused)
            throw new CageException("CG362","请在设置中允许分身音频，确认分身工作台的监听开关已打开且未暂停。");
    }
    private static void Guard(bool background)
    {
        Require();
        if(background && TeamOptions.Load().Enabled)
            throw new CageException("CG362","多 AI 模式请在持有租约时用 cage_audio_listen。");
        if(!background) DesktopProtection.Recheck.Value?.Invoke();
    }
    private static async Task Expire(Job job)
    {
        try
        {
            for(int i=0;i<120;i++)
            {
                await Task.Delay(500,job.Stop.Token).ConfigureAwait(false);
                Guard(true);
            }
        }
        catch (Exception) { /* expire on disconnection or loss of authorization */ }
        finally { Drop(job); }
    }

    // audio_start and read are separate calls. Correlate them to one stdio actor
    // without granting access to another client that discovers a stream identifier.
    internal static async Task<ToolResult> Run(string name,JsonElement args,string owner,int callerPid,CancellationToken stop)
    {
        Sessions.RequireInteractive();
        if(name=="cage_audio_status")
        {
            var s=Store.Load().Settings;
            var endpoint=Wasapi.Status();
            lock(Gate) return ToolResult.From(new {session=Sessions.Current,workerPid=Environment.ProcessId,
                enabled=s.AudioMonitor, allowed=Allowed, externalPlaybackRequested=s.Audio,
                recording=active?.Running==true, retained=active?.Background==true,
                endpoint, sampleRate=48000, maxReadMs=10000, maxStreamMs=120000});
        }
        if(name=="cage_audio_stop")
        {
            lock(Gate)
            {
                if(active is null) return ToolResult.From(new {stopped=false});
                if(args.ValueKind==JsonValueKind.Object && args.TryGetProperty("stream",out _) && Mcp.Str(args,"stream")==null)
                    throw Invalid("stream 必须是监听标识。");
                if(active.Owner!=owner || (Mcp.Str(args,"stream") is string stream && stream!=active.Id))
                    throw new CageException("CG364","不是本连接的音频任务。");
                Drop(active);
                return ToolResult.From(new {stopped=true});
            }
        }
        bool background=name=="cage_audio_start";
        Guard(background);
        bool include=Mcp.Flag(args,"includeAudio")??true;
        if(args.ValueKind==JsonValueKind.Object && args.TryGetProperty("includeAudio",out _) && Mcp.Flag(args,"includeAudio")==null)
            throw Invalid("includeAudio 必须为布尔值。");
        if(name=="cage_audio_read")
        {
            int waitMs=Number(args,"waitMs",0,0,10000);
            int offset=Number(args,"offset",0,0,120000*48);
            int length=Number(args,"durationMs",3000,1,10000);
            if (waitMs>0)
            {
                Job waiting;
                lock(Gate)
                {
                    if(active is not Job w || !w.Background || w.Owner!=owner || Mcp.Str(args,"stream")!=w.Id)
                        throw new CageException("CG364","监听任务不可用。");
                    waiting=w;
                }
                var started=Stopwatch.GetTimestamp();
                while (waiting.Running && waiting.Buffer.Count<offset+length*48 &&
                       Stopwatch.GetElapsedTime(started).TotalMilliseconds<waitMs)
                    await Task.Delay(20,stop).ConfigureAwait(false);
                Require();
            }
            if (args.TryGetProperty("detect", out var detect))
            {
                var options = AudioCues.Parse(detect);
                var report = Events(Mcp.Str(args,"stream") ?? "", options, offset, length*48);
                var answer = ToolResult.From(report);
                if (include && report.Events.FirstOrDefault() is { } first)
                {
                    int at = Math.Max(0, first.Offset - options.LeadMs*48);
                    lock (Gate)
                    {
                        if (active is not Job match || match.Owner != owner || match.Id != Mcp.Str(args,"stream"))
                            throw new CageException("CG364","监听任务已结束。");
                        var segment = match.Buffer.Part(at, (options.LeadMs + options.SampleMs + options.TailMs)*48);
                        answer = ToolResult.From(new { report, clipOffset = at, clipFrames = segment.Length }) with
                            { Audio = Convert.ToBase64String(Wave(segment)) };
                    }
                }
                return answer;
            }
            lock(Gate)
            {
                if(active is not Job j || !j.Background || j.Owner!=owner || Mcp.Str(args,"stream")!=j.Id)
                    throw new CageException("CG364","监听标识不属于本连接或已过期。");
                if(j.Problem!=null) throw j.Problem;
                return j.Buffer.Slice(offset,length*48,include,j.Running,false,j.Pid,j.Id);
            }
        }
        bool test=name=="cage_audio_test";
        if(!background && !test && name!="cage_audio_listen") throw Invalid("未知音频操作。");
        int duration=test?1200:Number(args,"durationMs",background?30000:2000,100,background?120000:10000);
        int target=Number(args,"pid",0,1,int.MaxValue);
        int? pid=target>0?target:null;
        Job job;
        lock(Gate)
        {
            if(active!=null) throw new CageException("CG364","已有音频任务，请先读取或停止。");
            active=job=new Job(owner,duration,pid,background);
        }
        using var cancel = stop.Register(()=>Drop(job));
        Task work=Task.Run(()=>
        {
            try
            {
                using var caller=background ? Process.GetProcessById(callerPid) : null;
                void CheckAccess()
                {
                    Guard(background);
                    if(caller?.HasExited==true) throw new CageException("CG362","MCP 客户端已退出。");
                }
                CheckAccess();
                Wasapi.Record(duration,test,pid,()=> { job.Started=Stopwatch.GetTimestamp(); job.Ready.TrySetResult(); },(data,count,flags)=>
                {
                    lock(Gate)
                    {
                        job.Stop.Token.ThrowIfCancellationRequested();
                        job.Buffer.Write(data,count,flags);
                    }
                },CheckAccess,job.Stop.Token);
            }
            catch(Exception e)
            {
                job.Problem=e is OperationCanceledException ? new CageException("CG362","音频监听已停止。") : CageException.From(e,"CG361");
                job.Buffer.Clear();
                if(background) Drop(job);
                job.Ready.TrySetException(job.Problem);
            }
            finally { job.Running=false; }
        });
        bool retain=false;
        try
        {
            await job.Ready.Task.WaitAsync(stop).ConfigureAwait(false);
            if(background)
            {
                _=work.ContinueWith(_=>Expire(job),TaskScheduler.Default).Unwrap();
                retain=true;
                return ToolResult.From(new {stream=job.Id,session=Sessions.Current,pid,durationMs=duration,rate=48000,offset=0,retentionSeconds=60});
            }
            await work.WaitAsync(stop).ConfigureAwait(false);
            if(job.Problem!=null) throw job.Problem;
            Require();
            return job.Buffer.Slice(0,duration*48,include,false,test,pid,null);
        }
        finally { if(!retain) Drop(job); }
    }
}
