using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CageUGC;

// FFmpeg is never allowed to outlive its owning workbench.
internal static class MediaProcess
{
    [StructLayout(LayoutKind.Sequential)]
    struct Limits {
        public long PerProcess,PerJob;public uint Flags;public nuint Min,Max;
        public uint Processes;public nuint Affinity;public uint Priority,Schedule;
        public ulong A,B,C,D,E,F;
        public nuint PeakA,PeakB,PeakC,PeakD;
    }
    [DllImport("kernel32.dll",SetLastError=true)]static extern SafeFileHandle CreateJobObjectW(nint attrs,nint name);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref Limits info,int size);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool AssignProcessToJobObject(SafeFileHandle job,SafeProcessHandle process);
    [StructLayout(LayoutKind.Sequential)]
    struct CpuLimit { public uint Flags, Rate; }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref CpuLimit info,int size);
    static readonly Lazy<SafeFileHandle> recordings=new(NewGroup);
    static readonly Lazy<SafeFileHandle> streams=new(NewGroup);
    static readonly object sync=new();
    static int applied;
    static int? failed;
    internal static SafeFileHandle NewGroup(){
        var h=CreateJobObjectW(0,0);var limits=new Limits{Flags=0x2000};
        if(h.IsInvalid||!SetInformationJobObject(h,9,ref limits,Marshal.SizeOf<Limits>()))throw new IOException("无法建立媒体进程保护。");
        return h;
    }
    // JobObjectCpuRateControlInformation, ENABLE | HARD_CAP. A rate of zero clears the policy.
    internal static bool SetCpuLimit(SafeFileHandle group,int percent){
        if(percent is <0 or >100)throw new ArgumentOutOfRangeException(nameof(percent));
        var limit=new CpuLimit{Flags=percent==0?0u:5u,Rate=(uint)percent*100};
        return SetInformationJobObject(group,15,ref limit,Marshal.SizeOf<CpuLimit>());
    }
    public static void UpdateStreamLimit(){
        if(!streams.IsValueCreated||!MediaCenter.Worker)return;
        lock(sync){
            int percent=GameGuard.StreamCpu(GameGuard.Active,MediaCenter.High);
            if(percent==applied){failed=null;return;}
            if(SetCpuLimit(streams.Value,percent)){applied=percent;failed=null;return;}
            if(failed!=percent){
                int error=Marshal.GetLastPInvokeError();
                Store.Log("warning","CG506",$"分身远控 CPU 上限调整失败（{error}），继续按帧率调度。");
                failed=percent;
            }
        }
    }
    public static void Launch(Process p,bool live)
    {
        var job=(live?streams:recordings).Value;
        if(live)UpdateStreamLimit();
        p.Start();
        if(!AssignProcessToJobObject(job,p.SafeHandle)){
            if(!p.HasExited)p.Kill();
            throw new IOException("无法约束录制进程，已取消。");
        }
        try{
            bool important=MediaCenter.Config.Priority==(live?"remote":"record");
            if(!important||MediaCenter.Worker&&GameGuard.Active)p.PriorityClass=ProcessPriorityClass.BelowNormal;
        }catch(System.ComponentModel.Win32Exception){}
    }
}
