using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Runtime.InteropServices;

namespace CageUGC;

internal sealed record OfferSpec(string Sdp,string Quality,bool Control,bool Sound,int Delay,int Parent,string FF,
    string Ice,string User,string Secret,string Priority);
internal sealed class RemotePeer
{
    static RemotePeer? current;
    internal static bool TestPattern;
    readonly CancellationTokenSource life=new();
    readonly OfferSpec offer;
    readonly bool nvenc;
    readonly RTCPeerConnection pc;
    readonly HashSet<int> keys=[];
    readonly HashSet<int> buttons=[];
    readonly object sync=new();
    readonly Process parent;
    readonly Stopwatch timer=Stopwatch.StartNew();
    long last;
    volatile string quality;
    volatile int networkLevel=2;
    volatile bool connected,taken;
    bool pausedHere;
    long pauseVersion;
    static int generation;
    FileStream? guard;
    string detail="等待媒体连接";
    public static string Description=>current==null?"未连接":current.detail+(current.taken?" · 正在控制":" · 观看");
    public static MediaReply State()=>new(current==null?"closed":"online",Description);
    public static MediaReply End()
    {
        var peer=Interlocked.Exchange(ref current,null);
        if(peer!=null){peer.life.Cancel();peer.Release(false);_=Task.Run(()=>peer.pc.close());}
        return new("closed");
    }
    RemotePeer(OfferSpec o){
        offer=o;parent=Process.GetProcessById(o.Parent);
        quality=o.Quality;
        var cfg=new RTCConfiguration{X_ICEIncludeAllInterfaceAddresses=true,X_GatherTimeoutMs=3000};
        if(o.Ice.Length>0)cfg.iceServers=[new RTCIceServer{urls=o.Ice,username=o.User,credential=o.Secret}];
        pc=new RTCPeerConnection(cfg);
        nvenc=o.Sdp.Contains("H264/90000",StringComparison.OrdinalIgnoreCase)&&o.Sdp.Contains("packetization-mode=1")&&
            CaptureEngine.Encoder(o.FF,"auto")=="h264_nvenc";
        var video=nvenc?new VideoFormat(102,"H264",90000,"level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f"):
            new VideoFormat(96,"VP8",90000,null);
        pc.addTrack(new MediaStreamTrack(video,MediaStreamStatusEnum.SendOnly));
        if(o.Sound)pc.addTrack(new MediaStreamTrack(new AudioFormat(111,"opus",48000,2,"minptime=10;useinbandfec=1;stereo=1"),MediaStreamStatusEnum.SendOnly));
        pc.ondatachannel+=ch=>ch.onmessage+=(_,_,data)=>{
            if(data.Length>1500||life.IsCancellationRequested)return;
            try{using var d=JsonDocument.Parse(data);Handle(d.RootElement,ch);}
            catch{Release(false);}
        };
        pc.onconnectionstatechange+=s=>{
            if(s==RTCPeerConnectionState.connected&&!connected){
                connected=true;
                _=Task.Run(StreamVideo);
                if(o.Sound)_=Task.Run(StreamAudio);
            }
            if(s is RTCPeerConnectionState.failed or RTCPeerConnectionState.closed or RTCPeerConnectionState.disconnected)Disconnect();
        };
    }
    public static async Task<MediaReply> Offer(OfferSpec o)
    {
        Sessions.RequireOrdinaryDesktop();
        if(!File.Exists(o.FF))throw new IOException("请配置 FFmpeg。");
        var peer=new RemotePeer(o);
        if(Interlocked.CompareExchange(ref current,peer,null)!=null){peer.pc.close();throw new InvalidOperationException("已有远程连接。");}
        try{
            var p=peer.pc;
            if(p.setRemoteDescription(new RTCSessionDescriptionInit{type=RTCSdpType.offer,sdp=o.Sdp})!=SetDescriptionResultEnum.OK)
                throw new InvalidOperationException("媒体格式不兼容。");
            var answer=p.createAnswer(null);
            await p.setLocalDescription(answer);
            for(int n=0;n<50&&p.iceGatheringState!=RTCIceGatheringState.complete;n++)await Task.Delay(90);
            _=Task.Run(peer.Check);
            return new("answer",p.localDescription.sdp.ToString());
        }catch{peer.Disconnect();throw;}
    }
    void Disconnect(){
        if(Interlocked.CompareExchange(ref current,null,this)!=this)return;
        life.Cancel();Release(false);_=Task.Run(()=>pc.close());
    }
    async Task Check(){
        try{
            while(!life.IsCancellationRequested){
                Sessions.RequireOrdinaryDesktop();
                if(parent.HasExited||timer.ElapsedMilliseconds-Interlocked.Read(ref last)>25000)break;
                await Task.Delay(300);
            }
        }catch{}finally{Disconnect();parent.Dispose();}
    }
    async Task StreamVideo(){
        try{
            var ct=life.Token;
            while(!ct.IsCancellationRequested){
                string mode=quality;
                int level=Level();
                var rect=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                var r=new CaptureRequest("main","video","desktop",Quality:new[]{"sd","hd","ultra","original"}[level],Fps:30,DurationSeconds:1);
                var size=TestPattern?new VideoSize(640,360,1000):MediaCenter.Size(r,rect.Width,rect.Height);
                var fps=Rate(level);r=r with{Fps=fps};
                bool Changed(double seconds){
                    if(seconds<1)return false;
                    int desired=Level();
                    // Shed load promptly. Delay upgrades to avoid repeated encoder restarts.
                    return mode!=quality || desired<level || Rate(desired)<fps ||
                        seconds>=8 && (desired!=level || Rate(desired)!=fps);
                }
                using var proc=nvenc?CaptureEngine.Create(offer.FF,"-filter_complex",
                    TestPattern?"testsrc2=size=640x360:rate=60,realtime[v]":CaptureEngine.Source(r,size)+"[v]",
                    "-map","[v]","-c:v","h264_nvenc","-preset","p2","-tune","ull","-profile:v","baseline",
                    "-bf","0","-aud","1","-g",fps.ToString(),"-b:v",new[]{"2400k","7500k","16000k","30000k"}[level],
                    "-r",fps.ToString(),"-f","h264","pipe:1"):
                    CaptureEngine.Create(offer.FF,"-filter_complex",TestPattern?"testsrc2=size=640x360:rate=30,realtime[v]":CaptureEngine.Source(r,size)+",hwdownload,format=bgra,format=yuv420p[v]",
                    "-map","[v]","-c:v","libvpx","-deadline","realtime","-cpu-used","8","-threads","4","-lag-in-frames","0",
                    "-b:v",new[]{"1800k","4500k","8000k","14000k"}[level],"-r",fps.ToString(),"-g",fps.ToString(),"-f","ivf","pipe:1");
                MediaProcess.Launch(proc,true);_=proc.StandardError.ReadToEndAsync();
                try{
                    var pipe=proc.StandardOutput.BaseStream;
                    if(nvenc){
                        detail=$"{size.W} × {size.H} · NVENC · 目标 {fps} fps";
                        var running=Stopwatch.StartNew();
                        await PumpAvc(pipe,(uint)(90000/fps),()=>Changed(running.Elapsed.TotalSeconds),ct);
                        continue;
                    }
                    var header=new byte[32];await pipe.ReadExactlyAsync(header,ct);
                    if(Encoding.ASCII.GetString(header,0,4)!="DKIF")throw new IOException();
                    detail=$"{size.W} × {size.H} · {fps} fps";
                    var stable=Stopwatch.StartNew();
                    while(!ct.IsCancellationRequested){
                        await pipe.ReadExactlyAsync(header.AsMemory(0,12),ct);
                        int bytes=BitConverter.ToInt32(header);
                        if(bytes is <=0 or >16777216)throw new IOException();
                        byte[] frame=new byte[bytes];await pipe.ReadExactlyAsync(frame,ct);
                        pc.SendVideo((uint)(90000/fps),frame);
                        if(Changed(stable.Elapsed.TotalSeconds))break;
                    }
                }finally{await CaptureEngine.Quit(proc);}
            }
        }catch(Exception e){if(!life.IsCancellationRequested)MediaCenter.Warn("远控视频中断 "+e.Message);}
        finally{Disconnect();}
    }
    static bool Protect=>MediaCenter.Worker && GameGuard.Active;
    int Rate(int level)=>GameGuard.RemoteRate(level==0?20:nvenc?60:30,Protect,MediaCenter.High);
    int Level()=>quality switch{"original"=>3,"ultra"=>2,"hd"=>1,"smooth"=>0,_=>Protect?0:Math.Min(networkLevel,
        MediaCenter.High&&offer.Priority!="remote"?0:MediaCenter.RecordingFirst?1:2)};
    async Task PumpAvc(Stream source,uint step,Func<bool> changed,CancellationToken ct)
    {
        // Annex B. NVENC inserts an access unit delimiter at every frame boundary.
        byte[] bytes=new byte[262144];int filled=0,scan=0;
        while(!ct.IsCancellationRequested){
            if(filled==bytes.Length){
                if(filled>=16777216)throw new IOException("编码帧过大");
                Array.Resize(ref bytes,bytes.Length*2);
            }
            int n=await source.ReadAsync(bytes.AsMemory(filled),ct);
            if(n==0)throw new EndOfStreamException();
            filled+=n;
            for(;scan+4<filled;scan++){
                if(bytes[scan]!=0||bytes[scan+1]!=0||bytes[scan+2]!=0||bytes[scan+3]!=1||(bytes[scan+4]&31)!=9||scan==0)continue;
                pc.SendVideo(step,bytes.AsSpan(0,scan));
                if(changed())return;
                Buffer.BlockCopy(bytes,scan,bytes,0,filled-scan);filled-=scan;scan=0;
            }
        }
    }
    void StreamAudio(){
        try{
            using var opus=Concentus.OpusCodecFactory.CreateEncoder(48000,2,Concentus.Enums.OpusApplication.OPUS_APPLICATION_AUDIO);
            opus.Bitrate=128000;
            var packet=new short[1920];int n=0;var output=new byte[4000];
            Wasapi.Record(14400000,false,null,()=>{},(samples,count,_)=>{
                for(int i=0;i<count*2;){
                    int take=Math.Min(count*2-i,packet.Length-n);
                    Array.Copy(samples,i,packet,n,take);n+=take;i+=take;
                    if(n==packet.Length){
                        int bytes=opus.Encode(packet,960,output,output.Length);
                        pc.SendAudio(960,output[..bytes]);n=0;
                    }
                }
            },Sessions.RequireOrdinaryDesktop,life.Token,true);
        }catch{if(!life.IsCancellationRequested)MediaCenter.Warn("远程声音不可用，请检查输出设备。");}
    }
    [DllImport("user32.dll")]static extern void keybd_event(byte key,byte scan,uint flags,nuint extra);
    [DllImport("user32.dll")]static extern void mouse_event(uint flags,int x,int y,int data,nuint extra);
    [DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);
    static void Key(int k,bool down)=>keybd_event((byte)k,0,down?0u:2u,0);
    static void Button(int b,bool down)=>mouse_event((uint)((b==2?8:2)*(down?1:2)),0,0,0,0);
    void Release(bool handback){
        lock(sync){
            if(!taken)return;
            foreach(var k in keys)Key(k,false);foreach(var b in buttons)Button(b,false);
            keys.Clear();buttons.Clear();guard?.Dispose();guard=null;taken=false;
            if(MediaCenter.Worker&&pausedHere){
                int version=Interlocked.Increment(ref generation);
                if(handback){if(DesktopProtection.PauseVersion==pauseVersion)DesktopProtection.SetPaused(false);}
                else if(offer.Delay>=0)_=Task.Run(async()=>{
                    await Task.Delay(TimeSpan.FromSeconds(offer.Delay));
                    if(generation!=version||!DesktopProtection.Paused||DesktopProtection.PauseVersion!=pauseVersion)return;
                    try{
                        using var check=DesktopProtection.Acquire(Sessions.Current,false);
                        if(generation==version&&DesktopProtection.PauseVersion==pauseVersion)DesktopProtection.SetPaused(false);
                    }catch(CageException){}
                });
            }
        }
    }
    public static MediaReply CancelAuto(){CancelReturn();return new("cleared");}
    public static void CancelReturn()=>Interlocked.Increment(ref generation);
    void Handle(JsonElement m,RTCDataChannel ch){
        Interlocked.Exchange(ref last,timer.ElapsedMilliseconds);
        string type=m.GetProperty("type").GetString()!;
        if(type=="ping")return;
        if(type=="bye"){Disconnect();return;}
        if(type=="quality"){string? value=m.GetProperty("value").GetString();if(value is "original" or "ultra" or "hd" or "smooth" or "auto")quality=value;return;}
        if(type=="network"){networkLevel=Math.Clamp(m.GetProperty("value").GetInt32(),0,2);return;}
        lock(sync){
            if(current!=this||life.IsCancellationRequested||!offer.Control)return;
            Sessions.RequireOrdinaryDesktop();
            if(type=="release"||type=="give"){Release(type=="give");ch.send("view");return;}
            if(type=="take"&&!taken){
                if(MediaCenter.Worker){
                    CancelReturn();pausedHere=!DesktopProtection.Paused;
                    if(pausedHere){DesktopProtection.SetPaused(true);pauseVersion=DesktopProtection.PauseVersion;}
                    try{
                        for(int retry=0;retry<15;retry++){
                            try{guard=DesktopProtection.Acquire(Sessions.Current,false);break;}
                            catch(CageException e)when(e.Code=="CG311"&&retry<14){Thread.Sleep(55);}
                        }
                    }
                    catch{if(pausedHere&&DesktopProtection.PauseVersion==pauseVersion)DesktopProtection.SetPaused(false);ch.send("busy");return;}
                }
                taken=true;ch.send("control");return;
            }
            if(!taken)return;
            int Num(string k)=>m.GetProperty(k).GetInt32();
            if(type=="move"){
                var rect=System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
                SetCursorPos((int)(Math.Clamp(m.GetProperty("x").GetDouble(),0,1)*(rect.Width-1)),
                    (int)(Math.Clamp(m.GetProperty("y").GetDouble(),0,1)*(rect.Height-1)));
            }
            if(type=="relative")mouse_event(1,Math.Clamp(Num("x"),-2048,2048),Math.Clamp(Num("y"),-2048,2048),0,0);
            if(type=="wheel")mouse_event(0x800,0,0,Math.Clamp(Num("delta"),-1200,1200),0);
            if(type=="key"||type=="button"){
                int k=Num("code");bool down=m.GetProperty("down").GetBoolean();
                if(type=="key"&&k is >=8 and <=254){if(down)keys.Add(k);else if(!keys.Remove(k))return;Key(k,down);}
                if(type=="button"&&k is 0 or 2){if(down)buttons.Add(k);else if(!buttons.Remove(k))return;Button(k,down);}
            }
        }
    }
}
