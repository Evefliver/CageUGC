using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace CageUGC;

internal static class Sessions
{
    internal static int Current { get; } = Process.GetCurrentProcess().SessionId;
    internal static uint Console => WTSGetActiveConsoleSessionId();

    internal static bool Enabled()
    {
        if (!WTSIsChildSessionsEnabled(out bool enabled))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        return enabled;
    }

    internal static int? Child()
    {
        if (!WTSGetChildSessionId(out uint id))
        {
            int error = Marshal.GetLastPInvokeError();
            if (error is 1168 or 7022) return null;
            throw new Win32Exception(error, $"读取 Windows 子会话失败（{error}）。");
        }
        return id == 0 || id == uint.MaxValue || id == Current ? null : checked((int)id);
    }

    internal static bool IsWorkSession(int session) => session > 0 && session != Console &&
        QueryNumber(session, 16, 2) == 2;

    internal static bool IsActive(int session) => QueryNumber(session, 8, 4) == 0;
    internal static bool IsDisconnected(int session) => QueryNumber(session, 8, 4) == 4;
    internal static bool InUse(int session) => session > 0 && (IsActive(session) || IsDisconnected(session));

    // Close protection: log off the clone desktop before CageUGC exits, so it cannot be orphaned in the background.
    internal static void Logoff(int session)
    {
        if (session <= 0 || session == Console || session == Current)
            throw new CageException("CG114", $"会话 {session} 不是可注销的本机分身桌面。");
        if (!InUse(session)) return;
        if (!WTSLogoffSession(IntPtr.Zero, checked((uint)session), false))
        {
            int error = Marshal.GetLastPInvokeError();
            if (InUse(session)) throw new Win32Exception(error, $"Windows 没有接受会话 {session} 的注销请求（{error}）。");
            return;
        }
        for (int attempt = 0; attempt < 600; attempt++)
        {
            if (!InUse(session)) return;
            Thread.Sleep(100);
        }
        throw new CageException("CG114", $"Windows 尚未完成会话 {session} 的注销。分身桌面可能仍在关闭应用，请稍后重试。");
    }

    private static int QueryNumber(int session, int info, int size)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, session, info, out var result, out var bytes)) return -1;
        try
        {
            if (bytes < size) return -1;
            return size == 2 ? Marshal.ReadInt16(result) : Marshal.ReadInt32(result);
        }
        finally { WTSFreeMemory(result); }
    }

    internal static void RequireWorkSession()
    {
        if (!IsWorkSession(Current))
            throw new CageException("CG101", "当前是控制台会话，或 Windows 无法确认远程会话。请在分身内打开 CageUGC 工作台。");
    }

    internal static void RequireInteractive()
    {
        RequireWorkSession();
        RequireOrdinaryDesktop();
    }
    internal static void RequireOrdinaryDesktop()
    {
        if (!IsActive(Current)) throw new CageException("CG103", "分身画面未连接。请连接后再操作。");
        IntPtr desktop = OpenInputDesktop(0, false, 0x0001);
        if (desktop == IntPtr.Zero)
            throw new CageException("CG104", "当前输入桌面不可用。请返回分身的普通桌面。");
        try
        {
            var name = new StringBuilder(80);
            if (!GetUserObjectInformation(desktop, 2, name, name.Capacity * 2, out _) ||
                !name.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase))
                throw new CageException("CG104", "分身正在显示登录、锁屏或系统授权窗口。");
        }
        finally { CloseDesktop(desktop); }
    }

    internal static void StartWorkspace(int session, bool quietStartup = false)
    {
        GameGuard.BeforeConnect();
        if (Child() != session || !IsWorkSession(session) || !IsActive(session))
            throw new CageException("CG103", "分身会话已变更。请重新检查连接。");
        bool shellReady = HasProcess("explorer", session);
        if (!shellReady || quietStartup)
        {
            for (int attempt = 0; attempt < 28 && !HasProcess("explorer", session); attempt++)
            {
                if (!IsActive(session)) throw new CageException("CG103", "分身登录过程已中断。");
                Thread.Sleep(250);
            }
            if (!HasProcess("explorer", session))
                throw new CageException("CG106", "Windows 尚未启动分身桌面，可在界面中重试打开工作台。");
            Thread.Sleep(700);
        }

        var type = Type.GetTypeFromProgID("Schedule.Service") ??
            throw new CageException("CG106", "Windows 任务计划程序不可用。可在分身内直接打开工作台。");
        using var identity = WindowsIdentity.GetCurrent();
        dynamic scheduler = Activator.CreateInstance(type)!;
        scheduler.Connect();
        dynamic folder = scheduler.GetFolder("\\");
        dynamic task = scheduler.NewTask(0);
        task.Principal.UserId = identity.Name;
        task.Principal.LogonType = 3; // TASK_LOGON_INTERACTIVE_TOKEN
        task.Principal.RunLevel = 0;
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = "PT0S";
        dynamic action = task.Actions.Create(0);
        action.Path = Path.Combine(AppPaths.Root, "CageUGC.exe");
        action.Arguments = $"--workspace {session} {Current}" + (quietStartup ? " --quiet-startup" : "");
        action.WorkingDirectory = AppPaths.Root;
        string name = "CageUGC-Workspace-" + Guid.NewGuid().ToString("N");
        dynamic registered = folder.RegisterTaskDefinition(name, task, 2, identity.Name, null, 3, null);
        try
        {
            if (Child() != session || !IsWorkSession(session) || !IsActive(session))
                throw new CageException("CG103", "分身会话已变更，已取消打开工作台。");
            GameGuard.BeforeConnect(); // Explorer startup above can have taken several seconds.
            if (registered.RunEx(null, 4, session, null) is null) // TASK_RUN_USE_SESSION_ID
                throw new CageException("CG106", "Windows 没有接受工作台启动请求。");
            // RunEx queues the action. Deleting the registration immediately can cancel a pending login launch.
            Thread.Sleep(300);
            for (int attempt = 0; attempt < 30 && !HasProcess("CageUGC", session, (string)action.Path); attempt++)
            {
                if (!IsActive(session)) throw new CageException("CG103", "分身已断开。");
                Thread.Sleep(150);
            }
        }
        finally
        {
            try { folder.DeleteTask(name, 0); }
            catch (COMException error) { Store.Log("error", "CG107", $"临时任务清理失败，任务名 {name}。{error.Message}"); }
        }
    }

    private static bool HasProcess(string name, int session, string? path = null)
    {
        bool found = false;
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                if (found) continue;
                try
                {
                    found = process.SessionId == session && (path is null ||
                        string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
            }
        }
        return found;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSIsChildSessionsEnabled(out bool enabled);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSGetChildSessionId(out uint id);
    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int info, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSLogoffSession(IntPtr server, uint session, bool wait);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr buffer);
    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int length, out int needed);
}
