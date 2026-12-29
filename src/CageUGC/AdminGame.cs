using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;

namespace CageUGC;

internal static class AdminGame
{
    internal const string Hint="部分电脑需要管理员权限。确认游戏已退出后，在主窗口「诊断与维护 → 管理员启动原神」重试。";
    internal static bool CanRetry(string code,bool existing,bool launcher) =>
        !existing && !launcher && code is "CG207" or "CG212";

    // Notification only. Never accept a path, arguments or elevation approval from the workspace.
    private static string Signal(int session)=>Path.Combine(Store.Root,$"retry-game-{session}.txt");
    internal static void Notify(int session)=>File.WriteAllText(Signal(session),"retry");
    private static DateTime observed=DateTime.UtcNow;
    internal static bool Pending(int session)
    {
        DateTime time;
        try{time=File.GetLastWriteTimeUtc(Signal(session));}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
        if(time<=observed || time>DateTime.UtcNow || DateTime.UtcNow-time>TimeSpan.FromSeconds(60))return false;
        observed=time;
        return true;
    }

    internal static async Task Start(Window owner,int session)
    {
        RequireSession(session);
        if(Privileges.Elevated){await Confirm(owner,session);return;}
        if(!Ui.Confirm(owner,"管理员启动原神","部分设备在普通权限下无法初始化游戏组件。Windows 将请求授权，随后请在主桌面核对游戏路径。仅本次启动使用管理员权限。","继续","取消"))return;
        var info=new ProcessStartInfo(Path.Combine(AppPaths.Root,"CageUGC.exe")){
            UseShellExecute=true,Verb="runas",WorkingDirectory=AppPaths.Root};
        info.ArgumentList.Add("--admin-game");
        info.ArgumentList.Add(session.ToString());
        try
        {
            using var process=Process.Start(info)??throw new IOException("未能打开管理员确认窗口。");
            await process.WaitForExitAsync();
            if(process.ExitCode is not (0 or 2 or 3))throw new CageException("CG217","管理员进程未完成，请检查账户权限和活动日志。");
        }
        catch(Win32Exception e) when(e.NativeErrorCode==1223){Store.Log("info","CG207","用户已取消管理员启动。");}
    }

    internal static int Helper(int session)
    {
        if(!Privileges.Elevated)return 1;
        RequireSession(session);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        Ui.Install(app);
        Ui.ApplyTheme(AppearanceMode.Resolve(Store.Load().Settings,false));
        app.Startup+=async (_,_)=>{
            try{app.Shutdown(await Confirm(null,session));}
            catch(Exception e){Ui.Alert(null,"管理员启动失败",e.Message,AlertKind.Warning);app.Shutdown(3);}
        };
        return app.Run();
    }

    private static void RequireSession(int session)
    {
        if(Sessions.Current!=Sessions.Console || Sessions.Child()!=session || !Sessions.IsWorkSession(session) || !Sessions.IsActive(session))
            throw new CageException("CG103","请在主桌面连接本机分身并打开工作台。");
    }

    private static async Task<int> Confirm(Window? owner,int session)
    {
        var plan=GameLocation.Resolve(Store.Load().Settings.Game);
        if(plan.Game is not string path || !GameLocation.Valid(path) || !Path.IsPathFullyQualified(path) ||
           path.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
            throw new CageException("CG205",GameLocation.Help);
        if(!Ui.Confirm(owner,"核对管理员启动路径",$"仅在信任下方游戏文件和所在目录时授权。本次将在分身 {session} 运行，管理员窗口可能无法由普通权限 AI 操作。\n\n{path}\n\n{plan.Warning}","确认启动","取消"))return 2;
        try
        {
            string message=await Task.Run(()=>Launch(session,path));
            Store.Log("info","CG216",message);
            Ui.Alert(owner,"管理员权限已确认",message);
            return 0;
        }
        catch(Exception error)
        {
            Store.Log("warning","CG217",error.Message);
            Ui.Alert(owner,"未确认管理员启动",error.Message,AlertKind.Warning);
            return 3;
        }
    }

    private static async Task<GameLaunch.Observation> Inspect(int session)
    {
        var status=await SessionPipe.Request(session,BuiltInAssistant.Tool("internal_game_window",new{}),
            actor:TeamOptions.Load().LocalOperator());
        if(status.IsError)throw new CageException("CG217","分身未能检查游戏窗口，请打开工作台。");
        return JsonSerializer.Deserialize<GameLaunch.Observation>(status.Text,Store.Wire)??throw new IOException("游戏窗口状态无效。");
    }

    private static async Task<string> Launch(int session,string path)
    {
        RequireSession(session);
        using var single=DesktopProtection.Lock(Path.Combine(Store.Root,"game-admin.lock"),"CG214","已在请求管理员启动。");
        var first=await Inspect(session);
        if(first.Pid!=null || first.OtherSession)throw new CageException("CG203","已有原神进程，请勿重复启动。");
        using var identity=WindowsIdentity.GetCurrent();
        dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true)!)!;
        scheduler.Connect();
        dynamic folder=scheduler.GetFolder("\\");
        dynamic task=scheduler.NewTask(0);
        task.Principal.UserId=identity.Name;
        task.Principal.LogonType=3;
        task.Principal.RunLevel=1;
        task.Settings.DisallowStartIfOnBatteries=false;
        task.Settings.StopIfGoingOnBatteries=false;
        task.Settings.ExecutionTimeLimit="PT0S";
        dynamic action=task.Actions.Create(0);
        action.Path=path;
        action.WorkingDirectory=Path.GetDirectoryName(path)!;
        action.Arguments="-screen-fullscreen 0";
        string name="CageUGC-Game-"+Guid.NewGuid().ToString("N");
        dynamic registered=folder.RegisterTaskDefinition(name,task,2,identity.Name,null,3,null);
        try
        {
            RequireSession(session);
            if(!GameLocation.Valid(path)||registered.RunEx(null,4,session,null)==null)
                throw new CageException("CG217","系统未接受启动请求。");
            var watch=Stopwatch.StartNew();
            GameLaunch.Observation? previous=null;
            while(watch.Elapsed<TimeSpan.FromSeconds(35))
            {
                await Task.Delay(700);
                RequireSession(session);
                var state=await Inspect(session);
                if(state.OtherSession)throw new CageException("CG203","游戏出现在其他会话，本次未确认。");
                if(state==previous && state.Pid is int pid && state.Window!=null)
                {
                    using var game=Process.GetProcessById(pid);
                    if(game.SessionId!=session || !path.Equals(game.MainModule?.FileName,StringComparison.OrdinalIgnoreCase)
                        || Privileges.IsElevated(game)!=true || game.HasExited)
                        throw new CageException("CG217","发现游戏窗口，但无法确认路径、会话或管理员权限。");
                    return $"已确认分身 {session} 中的游戏窗口和管理员权限（PID {pid}）。";
                }
                previous=state;
            }
            throw new CageException("CG217","35 秒内未确认稳定的游戏窗口。请查看分身，仍有进程时不要重复启动。");
        }
        finally
        {
            try{folder.DeleteTask(name,0);}
            catch(Exception){Store.Log("error","CG107","未能清理管理员启动任务 "+name);}
        }
    }
}
