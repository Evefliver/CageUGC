using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CageUGC;

// Legacy monitoring stays in the clone. Long recording uses a separately authorized endpoint.
internal static class Wasapi
{
    private const int Loopback = 0x20000, NoPersist = 0x80000;
    private const int ConvertPcm = unchecked((int)0x88000000);
    private static readonly Guid Empty = Guid.Empty;
    private static readonly Guid EnumeratorId = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Key Form = new(new("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
    private static readonly Key Friendly = new(new("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Key(Guid Set, int Id);
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct Value
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public int Number;
        [FieldOffset(8)] public IntPtr String;
        [FieldOffset(16)] public IntPtr Blob;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct Format
    {
        internal ushort Tag, Channels;
        internal int Rate, Bytes;
        internal ushort Align, Bits, Extra;
    }
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Value value);
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Enumerator
    {
        void EnumAudioEndpoints(int flow,int state,out Devices devices);
        void GetDefaultAudioEndpoint(int flow,int role,out Device result);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Devices
    {
        void GetCount(out uint count);
        void Item(uint n, out Device device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Device
    {
        void Activate(in Guid id, uint context, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        void OpenPropertyStore(int mode, out Properties properties);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Properties
    {
        void GetCount(); void GetAt();
        void GetValue(in Key key, out Value value);
    }
    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Client
    {
        void Initialize(int mode, int flags, long duration, long period, IntPtr format, IntPtr session);
        void GetBufferSize(out int size);
        void GetStreamLatency(); void GetCurrentPadding(out int frames); void IsFormatSupported();
        void GetMixFormat(out IntPtr format);
        void GetDevicePeriod(); void Start(); void Stop(); void Reset(); void SetEventHandle();
        void GetService(in Guid guid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    }
    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Capture
    {
        void GetBuffer(out IntPtr data,out int frames,out int flags,out ulong pos,out ulong time);
        void ReleaseBuffer(int frames);
        void GetNextPacketSize(out int frames);
    }
    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Render
    {
        void GetBuffer(int frames, out IntPtr data);
        void ReleaseBuffer(int frames, int flags);
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Volume
    {
        void SetMasterVolume(); void GetMasterVolume();
        void SetMute(int value, in Guid context);
        void GetMute(out int value);
    }

    // Keep COM resources on the creating thread. In particular release the service before its client.
    private sealed class Scope : IDisposable
    {
        private readonly Stack<object> all = new();
        internal T Own<T>(T value) where T : class { all.Push(value); return value; }
        internal Enumerator Enumerator() => Own((Enumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(EnumeratorId,true)!)!);
        internal Client Open(Device device)
        {
            device.Activate(typeof(Client).GUID, 23, IntPtr.Zero, out object client);
            return Own((Client)client);
        }
        internal T Service<T>(Client client) where T : class
        {
            client.GetService(typeof(T).GUID,out object service);
            return Own((T)service);
        }
        public void Dispose()
        {
            while (all.TryPop(out object? obj)) Marshal.ReleaseComObject(obj);
        }
    }
    internal sealed record Endpoint(string Name, int Form, bool Remote);
    private static Device RemoteDevice(Scope scope, out Endpoint info)
    {
        Sessions.RequireInteractive();
        var enumerator = scope.Enumerator();
        enumerator.GetDefaultAudioEndpoint(0, 0, out Device dev);
        scope.Own(dev);
        dev.OpenPropertyStore(0, out Properties properties);
        scope.Own(properties);
        properties.GetValue(Form,out var form);
        int type = form.Type is 19 or 3 ? form.Number : -1;
        PropVariantClear(ref form);
        properties.GetValue(Friendly,out var name);
        string label = name.Type == 31 ? Marshal.PtrToStringUni(name.String) ?? "" : "";
        PropVariantClear(ref name);
        info = new(label,type,type == 0);
        return dev;
    }

    internal static object Status()
    {
        using var scope = new Scope();
        try
        {
            var device = RemoteDevice(scope, out var info);
            var client = scope.Open(device);
            client.GetMixFormat(out var p);
            try
            {
                Format f = Marshal.PtrToStructure<Format>(p);
                return new { available = info.Remote, endpoint = info, rate=f.Rate, channels=f.Channels,
                    bits=f.Bits, note = info.Remote ? "" : "未确认远程输出设备，拒绝采集。请检查声音设置后重连分身。" };
            }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        catch (COMException e)
        {
            return new { available=false, hresult=$"0x{e.HResult:X8}", note="请启用分身音频并重连，随后重开使用静音后端的应用。" };
        }
    }

    // A silent client establishes the viewer's own process-private default session *before*
    // RDP connects. This never touches the endpoint master, another application's session or the mic.
    internal sealed class QuietViewer : IDisposable
    {
        private readonly Scope scope = new();
        private readonly List<Volume> changed = new();
        private readonly List<Volume> sessions = new();
        internal bool Muted
        {
            get
            {
                if (sessions.Count == 0) return false;
                foreach (var volume in sessions)
                {
                    try { volume.GetMute(out int mute); if (mute == 0) return false; }
                    catch (COMException) { return false; }
                }
                return true;
            }
        }
        internal QuietViewer()
        {
            try
            {
                var en = scope.Enumerator();
                en.EnumAudioEndpoints(0,1,out var devices);
                scope.Own(devices);
                devices.GetCount(out uint count);
                if (count == 0) throw new CageException("CG360","本机没有可用于分身声音的输出设备。");
                for (uint i=0;i<count;i++)
                {
                    devices.Item(i,out var dev);
                    scope.Own(dev);
                    Client c = scope.Open(dev);
                    c.GetMixFormat(out var f);
                    try { c.Initialize(0,NoPersist,0,0,f,IntPtr.Zero); }
                    finally { Marshal.FreeCoTaskMem(f); }
                    var volume = scope.Service<Volume>(c);
                    sessions.Add(volume);
                    volume.GetMute(out int muted);
                    if (muted == 0)
                    {
                        volume.SetMute(1,Empty);
                        changed.Add(volume);
                    }
                    volume.GetMute(out muted);
                    if (muted == 0) throw new CageException("CG360","无法确认查看器独立静音。");
                }
            }
            catch { Dispose(); throw; }
        }
        public void Dispose()
        {
            foreach (Volume v in changed)
            {
                try { v.SetMute(0,Empty); } catch (COMException) { }
            }
            changed.Clear();
            scope.Dispose();
        }
    }

    private static unsafe void Init(Client c, int flags, long ticks)
    {
        var f = new Format {Tag=1, Channels=2, Rate=48000, Bytes=192000, Align=4, Bits=16};
        c.Initialize(0,flags,ticks,0,(IntPtr)(&f),IntPtr.Zero);
    }

    // Endpoint loopback may stop producing packets during idle periods. Keep the
    // remote engine clock ticking with AUDCLNT_BUFFERFLAGS_SILENT, not invented capture data.
    private sealed class IdleClock
    {
        private readonly Client client;
        private readonly Render render;
        private readonly int frames;
        internal IdleClock(Scope scope,Device device)
        {
            client=scope.Open(device);
            client.GetMixFormat(out var format);
            try { client.Initialize(0,NoPersist,1_000_000,0,format,IntPtr.Zero); }
            finally { Marshal.FreeCoTaskMem(format); }
            client.GetBufferSize(out frames);
            render=scope.Service<Render>(client);
            Fill();
            client.Start();
        }
        internal void Fill()
        {
            client.GetCurrentPadding(out int used);
            if(used>=frames)return;
            render.GetBuffer(frames-used,out _);
            render.ReleaseBuffer(frames-used,2);
        }
        internal void Stop() => client.Stop();
    }

    // A tapered test pulse on the verified clone endpoint. No imported media or external player.
    private static Client Pulse(Scope scope, Device dev)
    {
        var c = scope.Open(dev);
        Init(c,ConvertPcm|NoPersist,4_000_000);
        var render = scope.Service<Render>(c);
        c.GetBufferSize(out int size);
        int frames = Math.Min(14400,size);
        var samples = new short[frames*2];
        for (int i=0;i<frames;i++)
        {
            double env=Math.Min(1,Math.Min(i,frames-1-i)/480d);
            samples[i*2]=samples[i*2+1]=(short)(Math.Sin(2*Math.PI*823*i/48000)*3000*env);
        }
        render.GetBuffer(frames,out var data);
        Marshal.Copy(samples,0,data,samples.Length);
        render.ReleaseBuffer(frames,0);
        c.Start();
        return c;
    }

    internal static void Record(int duration, bool test, int? pid, Action ready,
        Action<short[],int,int> write, Action guard,CancellationToken token,bool stereo=false,bool microphone=false)
    {
        using var scope = new Scope();
        Device dev;
        if(microphone && !stereo)throw new InvalidOperationException();
        if(stereo && Sessions.Current==Sessions.Console){
            Sessions.RequireOrdinaryDesktop();
            scope.Enumerator().GetDefaultAudioEndpoint(microphone?1:0,0,out dev);
            scope.Own(dev);
        }else{
            dev=RemoteDevice(scope,out var info);
            if (microphone || !info.Remote) throw new CageException("CG361","无法确认当前设备为分身远程输出，已拒绝采集。");
        }
        using var target = pid.HasValue ? VerifyProcess(pid.Value) : null;
        var client = target is null ? scope.Open(dev) : scope.Own(ProcessClient(target.Id));
        Init(client,(microphone?0:Loopback) | (target is null ? ConvertPcm : 0),2_000_000);
        var reader = scope.Service<Capture>(client);
        var scratch = new short[2*48000];
        var mono = new short[48000];
        IdleClock? idle = !microphone && target is null ? new IdleClock(scope,dev) : null;
        var timer = Stopwatch.StartNew();
        int total=0;
        Client? pulse=null;
        client.Start();
        try
        {
            ready();
            long next=0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                long ms=timer.ElapsedMilliseconds;
                if (ms>=next)
                {
                    guard();
                    if (target?.HasExited==true) throw new CageException("CG363","目标进程已退出。");
                    next=ms+100;
                }
                idle?.Fill();
                if (test && pulse is null && ms>=120) pulse=Pulse(scope,dev);
                reader.GetNextPacketSize(out int packet);
                while (packet>0 && total<duration*48)
                {
                    token.ThrowIfCancellationRequested();
                    reader.GetBuffer(out var src,out int frames,out int flags,out _,out _);
                    try
                    {
                        if (frames>mono.Length) throw new CageException("CG361","音频包超出预期范围。");
                        if ((flags&2)!=0 || src==IntPtr.Zero) Array.Clear(stereo?scratch:mono,0,stereo?frames*2:frames);
                        else
                        {
                            Marshal.Copy(src,scratch,0,frames*2);
                            if(!stereo)for(int i=0;i<frames;i++) mono[i]=(short)((scratch[2*i]+scratch[2*i+1])/2);
                        }
                    }
                    finally { reader.ReleaseBuffer(frames); }
                    int take=Math.Min(frames,duration*48-total);
                    if (take>0) write(stereo?scratch:mono,take,total==0 ? flags & ~1 : flags);
                    total+=take;
                    reader.GetNextPacketSize(out packet);
                }
                // Wait for the final converted packet. RDP can deliver 44.1 -> 48 kHz
                // data in bursts, leaving a 34-frame tail beyond the first engine period.
                // Never return more than the requested frames or pad missing data.
                if (total>=duration*48 || ms>=duration+300) break;
                if (token.WaitHandle.WaitOne(6)) token.ThrowIfCancellationRequested();
            }
            guard();
        }
        finally
        {
            try { pulse?.Stop(); } finally { try { client.Stop(); } finally { idle?.Stop(); } }
        }
    }

    private static Process VerifyProcess(int id)
    {
        Process? p=null;
        try
        {
            p=Process.GetProcessById(id);
            if (p.SessionId==Sessions.Current && !p.HasExited) return p;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {}
        p?.Dispose();
        throw new CageException("CG363","只能监听当前分身内仍在运行的进程。");
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Operation
    {
        void GetActivateResult(out int hr,[MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }
    [ComVisible(true), Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface Completion { void ActivateCompleted(IntPtr operation); }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    private sealed class Callback : Completion
    {
        internal readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void ActivateCompleted(IntPtr op) => Ready.TrySetResult();
    }
    [DllImport("Mmdevapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
    private static extern void ActivateAudioInterfaceAsync(string path, in Guid iid, ref Value options,
        [MarshalAs(UnmanagedType.Interface)] Completion callback, out Operation operation);
    private static unsafe Client ProcessClient(int pid)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,20348)) throw new CageException("CG363","此系统不支持进程音频。");
        int* p = stackalloc int[] {1,pid,0};
        var prop = new Value {Type=65, Number=12, Blob=(IntPtr)p};
        var cb = new Callback();
        ActivateAudioInterfaceAsync(@"VAD\Process_Loopback",typeof(Client).GUID,ref prop,cb,out var op);
        try
        {
            if(!cb.Ready.Task.Wait(3000)) throw new CageException("CG363","进程音频初始化超时。");
            op.GetActivateResult(out int hr,out object instance);
            Marshal.ThrowExceptionForHR(hr);
            return (Client)instance;
        }
        finally { Marshal.ReleaseComObject(op); GC.KeepAlive(cb); }
    }
}
