using System.Runtime.InteropServices;
namespace CageUGC;

// PDH's English names are resolved by Windows even on a localized system.
internal static class LoadMonitor
{
    [DllImport("pdh.dll")]static extern uint PdhOpenQueryW(nint source,nint data,out nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]static extern uint PdhAddEnglishCounterW(nint query,string name,nint data,out nint counter);
    [DllImport("pdh.dll")]static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")]static extern uint PdhGetFormattedCounterArrayW(nint counter,uint flags,ref uint size,out uint count,nint buffer);
    [DllImport("pdh.dll")]static extern uint PdhCloseQuery(nint query);
    [StructLayout(LayoutKind.Sequential)]struct Item{public IntPtr Name;public uint Status;public double Value;}
    static nint query,gpu,memory,cpu;
    static int active;
    static long retryAt;
    static readonly PressureWindow pressure=new();
    static readonly Queue<string> history=new();
    public static volatile bool Limited;
    public static volatile string Detail="正在采样 CPU 和显卡…";
    internal sealed class PressureWindow
    {
        int busy, clear;
        bool limited;
        public bool Update(double render,double encode,double load,double ram=-1)
        {
            if(render>=90||encode>=88||load>=80||ram>=92){
                clear=0;
                if(++busy>=2)limited=true;
            }else{
                busy=0;
                if(render<82&&encode<80&&load<72&&ram<86){
                    if(++clear>=4)limited=false;
                }else clear=0;
            }
            return limited;
        }
    }
    internal static string Snapshot()
    {
        lock(history)return history.Count==0?Detail:string.Join(" | ",history);
    }
    internal static void SaveSnapshot()
    {
        Store.Log("info","CG507",GameGuard.Describe(GameGuard.State)+"。"+Snapshot());
    }
    static IEnumerable<(string Name,double Value)> Read(nint h)
    {
        if(h==0)yield break;
        uint bytes=0;
        PdhGetFormattedCounterArrayW(h,0x200|0x8000,ref bytes,out _,0);
        if(bytes==0||bytes>32000000)yield break;
        nint block=Marshal.AllocHGlobal((int)bytes);
        try{
            if(PdhGetFormattedCounterArrayW(h,0x200|0x8000,ref bytes,out var count,block)!=0)yield break;
            for(int i=0;i<count;i++){
                var item=Marshal.PtrToStructure<Item>(block+i*Marshal.SizeOf<Item>());
                if(item.Status<=1&&double.IsFinite(item.Value))yield return (Marshal.PtrToStringUni(item.Name)??"",item.Value);
            }
        }finally{Marshal.FreeHGlobal(block);}
    }
    internal static Task Sample()
    {
        if(Environment.TickCount64<Interlocked.Read(ref retryAt)||Interlocked.Exchange(ref active,1)==1)return Task.CompletedTask;
        return Task.Run(()=>{
            try{
                if(query==0){
                    if(PdhOpenQueryW(0,0,out query)!=0)throw new IOException();
                    PdhAddEnglishCounterW(query,@"\GPU Engine(*)\Utilization Percentage",0,out gpu);
                    PdhAddEnglishCounterW(query,@"\GPU Adapter Memory(*)\Dedicated Usage",0,out memory);
                    PdhAddEnglishCounterW(query,@"\Processor(_Total)\% Processor Time",0,out cpu);
                }
                if(PdhCollectQueryData(query)!=0)throw new IOException();
                var rows=Read(gpu).ToArray();
                double Value(string part)=>rows.Where(v=>v.Name.Contains(part,StringComparison.OrdinalIgnoreCase))
                    .GroupBy(v=>v.Name[(v.Name.IndexOf("_luid_",StringComparison.OrdinalIgnoreCase)+1)..])
                    .Select(g=>g.Sum(i=>i.Value)).DefaultIfEmpty(-1).Max();
                var render=Value("engtype_3D");var encode=Value("engtype_VideoEncode");
                double ram=Read(memory).Select(x=>x.Value).DefaultIfEmpty(-1).Max(),load=Read(cpu).Select(x=>x.Value).DefaultIfEmpty(-1).Max();
                string Percent(double n)=>n<0?"—":Math.Min(n,100).ToString("F0")+"%";
                double systemRam=Performance.SystemMemoryLoad()??-1;
                Detail=$"CPU {Percent(load)}　内存 {Percent(systemRam)}　GPU 3D {Percent(render)}　编码 {Percent(encode)}　显存 "+(ram<0?"—":$"{ram/1073741824:F1} GiB");
                lock(history){
                    history.Enqueue($"{DateTime.Now:HH:mm:ss} {Detail} {GameGuard.State}");
                    while(history.Count>20)history.Dequeue();
                }
                bool next=pressure.Update(render,encode,load,systemRam);
                if(next!=Limited){
                    Limited=next;
                    Store.Log("info","CG507",(next?"持续高负载。":"负载已恢复。")+Snapshot());
                }
            }catch{
                if(query!=0)PdhCloseQuery(query);
                query=gpu=memory=cpu=0;
                Interlocked.Exchange(ref retryAt,Environment.TickCount64+15000);
                Detail="部分硬件计数器不可用，稍后自动重试。";
            }
            finally{Interlocked.Exchange(ref active,0);}
        });
    }
}
