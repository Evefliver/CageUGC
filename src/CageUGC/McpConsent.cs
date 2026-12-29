using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace CageUGC;

internal static class Privileges
{
    internal static bool Elevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool OpenProcessToken(SafeProcessHandle process,uint access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll",SetLastError=true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token,int kind,out int value,int length,out int returned);

    internal static bool? IsElevated(Process process)
    {
        if(!OpenProcessToken(process.SafeHandle,8,out var token))return null;
        using(token)return GetTokenInformation(token,20,out int elevated,4,out _) ? elevated!=0 : null;
    }

    // Called in the elevated host, on the kernel-reported peer, before reading any payload.
    internal static bool SameInstallation(Process peer, int? expectedSession=null)
    {
        if(peer.SessionId!=(expectedSession??Sessions.Current) || peer.HasExited || !OpenProcessToken(peer.SafeHandle,8,out var token))return false;
        using(token)
        using(var other=new WindowsIdentity(token.DangerousGetHandle()))
        using(var self=WindowsIdentity.GetCurrent())
        {
            if(self.User==null || other.User==null || !self.User.Equals(other.User))return false;
            string? path=peer.MainModule?.FileName;
            return new[]{AppPaths.Mcp,Path.Combine(AppPaths.Root,"CageUGC.exe")}
                .Any(p=>string.Equals(p,path,StringComparison.OrdinalIgnoreCase));
        }
    }
}

internal sealed partial class SessionPipe
{
    internal static bool CanRelay { get; set; }
    private sealed record Forward(int Session,bool Viewer,DeskRequest Request);
    private static readonly SemaphoreSlim Serial=new(1,1);
    private static NamedPipeServerStream? relay;
    private static Process? helper;
    private static bool declined;
    private static string Link(string id)=>"CageUGC.Consent."+id;

    // A single, user-approved relay per stdio process. It cannot listen for any other client.
    private static async Task<ToolResult> ViaConsent(int session,bool viewer,JsonElement payload,CageActor actor,CancellationToken stop)
    {
        await Serial.WaitAsync(stop);
        try
        {
            if(declined)throw new CageException("CG111","本次连接已取消管理员授权。请重连 MCP 或改用普通权限运行 CageUGC。");
            if(relay==null)
            {
                string id=Guid.NewGuid().ToString("N");
                relay=new NamedPipeServerStream(Link(id),PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly|PipeOptions.FirstPipeInstance);
                var start=new ProcessStartInfo(Path.Combine(AppPaths.Root,"CageUGC.exe"))
                    {UseShellExecute=true,Verb="runas",WorkingDirectory=AppPaths.Root};
                start.ArgumentList.Add("--mcp-consent");
                start.ArgumentList.Add(id);
                start.ArgumentList.Add(Environment.ProcessId.ToString());
                helper=await Task.Run(()=>Process.Start(start),stop).ConfigureAwait(false)
                    ??throw new CageException("CG111","无法启动管理员连接。");
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await relay.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
                if(!GetNamedPipeClientProcessId(relay.SafePipeHandle,out var pid)||pid!=helper.Id||helper.HasExited)
                    throw new CageException("CG111","管理员连接身份核实失败。");
            }
            using var clock=CancellationTokenSource.CreateLinkedTokenSource(stop);
            clock.CancelAfter(TimeSpan.FromSeconds(ExecutionSeconds(payload)+10));
            var req=new DeskRequest(DeskProtocol.Version,Guid.NewGuid().ToString("N"),actor,payload);
            await DeskProtocol.Write(relay,new Forward(session,viewer,req),DeskProtocol.RequestLimit+256,clock.Token);
            var reply=await DeskProtocol.Read<DeskResponse>(relay,DeskProtocol.ResponseLimit,clock.Token);
            if(reply.Id!=req.Id || reply.Version!=req.Version)throw new CageException("CG810","管理员回执不匹配。");
            return reply.Result;
        }
        catch(Exception error)
        {
            relay?.Dispose();relay=null;helper?.Dispose();helper=null;
            if(error is Win32Exception {NativeErrorCode:1223})
            {
                declined=true;
                throw new CageException("CG111","已取消管理员连接。请以普通权限打开 CageUGC，或重连 MCP 并确认 Windows 授权。",error);
            }
            if(error is IOException or UnauthorizedAccessException or Win32Exception)
                throw new CageException("CG111","管理员连接已断开。请先确认上一次操作的结果，再重连 MCP。",error);
            throw;
        }
        finally{Serial.Release();}
    }

    internal static async Task<int> ConsentHost(string id,int parentPid)
    {
        if(!Privileges.Elevated || Sessions.Current!=Sessions.Console)return 2;
        using var parent=Process.GetProcessById(parentPid);
        if(!Privileges.SameInstallation(parent))return 2;
        using var pipe=new NamedPipeClientStream(".",Link(id),PipeDirection.InOut,PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(6000);
        if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var pid)||pid!=parentPid||parent.HasExited)return 2;
        using var life=new CancellationTokenSource();
        parent.EnableRaisingEvents=true;
        parent.Exited+=(_,_)=>{try{life.Cancel();}catch(ObjectDisposedException){}};
        try
        {
            while(!parent.HasExited)
            {
                var frame=await DeskProtocol.Read<Forward>(pipe,DeskProtocol.RequestLimit+256,life.Token);
                var r=frame.Request;
                if(r.Version!=DeskProtocol.Version || !Guid.TryParseExact(r.Id,"N",out _) || r.Actor==null ||
                    r.Actor.Role=="operator" || (frame.Viewer ? frame.Session!=Sessions.Current : frame.Session!=Sessions.Child()))
                    return 2;
                ToolResult result;
                try{result=await Request(frame.Session,r.Call,frame.Viewer,r.Actor,life.Token);}
                catch(Exception e) when(e is not OperationCanceledException){result=ToolResult.Error(e);}
                await DeskProtocol.Write(pipe,new DeskResponse(r.Version,r.Id,result),DeskProtocol.ResponseLimit,life.Token);
            }
        }
        catch(Exception e) when(e is IOException or OperationCanceledException){ }
        return 0;
    }
}
