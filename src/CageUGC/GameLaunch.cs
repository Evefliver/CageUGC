using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CageUGC;

internal static class GameLaunch
{
    // Never start a second copy while a previous click or tool call is waiting.
    private static readonly SemaphoreSlim Gate = new(1, 1);
    internal sealed record Result(bool Ok, string Code, string Message, int Session, int? Pid, string? Window,
        bool Existing, bool Requested, int? RequestedPid, GameDisplay.Plan? Display);
    internal sealed record Observation(int? Pid, string? Window, bool OtherSession = false);
    internal sealed record Outcome(bool Ok, string Code, string Message, Observation State);
    internal const int TimeoutSeconds = 35;

    internal static string Select(GameLocation plan, string? choice)
    {
        if (choice == "launcher" && plan.Launcher != null) return plan.Launcher;
        if (plan.Game != null && (choice == "detected" || (choice == null && plan.Warning == null))) return plan.Game;
        string message = plan.Warning + (plan.Game != null ? "\n建议使用 " + plan.Game : "") + "\n" + GameLocation.Help;
        throw new CageException(plan.WarningCode, message);
    }

    internal static async Task<Result> Start(Settings settings, GameLocation plan, string? choice, CancellationToken stop)
    {
        Sessions.RequireInteractive();
        if (!Gate.Wait(0, stop)) throw new CageException("CG214", "原神正在启动，请等待检测结果，不要重复点击。");
        try
        {
            var before = Inspect();
            if (before.OtherSession) throw OtherSession();
            var existing = before.Pid != null;
            Workspace.LaunchRequest? request = null;
            bool launcher = false;
            if (!existing)
            {
                var path = Select(plan, choice);
                stop.ThrowIfCancellationRequested();
                launcher = !GameLocation.IsGame(path);
                if (!launcher && !GameLocation.Valid(path))
                    throw new CageException("CG205", "原神路径或游戏数据已变化，请重新选择主程序。");
                request = Workspace.SubmitGame(settings, path);
            }

            var watch = Stopwatch.StartNew();
            var outcome = await WaitForWindow(Inspect, launcher, () => watch.Elapsed,
                token => Task.Delay(300, token), stop).ConfigureAwait(false);
            if(!launcher && !existing && outcome.Code=="CG212")
                outcome=outcome with { Message=outcome.Message+" "+AdminGame.Hint };
            Store.Log(outcome.Ok ? "info" : "warning", outcome.Code, outcome.Message);
            return new(outcome.Ok, outcome.Code, outcome.Message, Sessions.Current, outcome.State.Pid,
                outcome.State.Window, existing, request != null, request?.Pid, request?.Display);
        }
        finally { Gate.Release(); }
    }

    internal static async Task<Outcome> WaitForWindow(Func<Observation> inspect, bool launcher, Func<TimeSpan> elapsed,
        Func<CancellationToken, Task> pause, CancellationToken stop)
    {
        Observation? previous = null;
        TimeSpan stableSince = default;
        bool sawGame = false;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            var state = inspect();
            var now = elapsed();
            if (state.OtherSession) throw OtherSession();
            sawGame |= state.Pid != null;
            if (state.Pid != null && state.Window != null)
            {
                if (previous != state) stableSince = now;
                if (now - stableSince >= TimeSpan.FromMilliseconds(600))
                    return new(true, "CG211", $"已确认当前分身的原神窗口（PID {state.Pid}）。", state);
            }
            if (state.Pid == null && !launcher && now.TotalSeconds >= 4)
                return new(false, "CG212", "原神进程已退出，未确认游戏窗口。请在主桌面检查更新或修复游戏文件。", state);
            if (now.TotalSeconds >= TimeoutSeconds)
            {
                if (state.Pid == null && !sawGame)
                    return new(false, "CG215", "已请求打开启动器，35 秒内未检测到原神。请查看启动器或改选游戏主程序。", state);
                return state.Pid == null
                    ? new(false, "CG212", "原神进程已退出，未确认游戏窗口。请检查启动器提示。", state)
                    : new(false, "CG213", "原神进程仍在运行，35 秒内未确认游戏窗口。请查看分身画面，勿重复启动。", state);
            }
            previous = state;
            await pause(stop).ConfigureAwait(false);
        }
    }

    private static CageException OtherSession() => new("CG203", "另一个会话已有原神进程。请保留该进程，待其退出后再从 CageUGC 启动。");

    internal static Observation Inspect()
    {
        int session = Sessions.Current;
        var local = new HashSet<int>();
        foreach (string name in new[] { "YuanShen", "GenshinImpact" })
        {
            var games = Process.GetProcessesByName(name);
            try
            {
                foreach (var game in games)
                {
                    try
                    {
                        if (game.SessionId != session) return new(null, null, true);
                        local.Add(game.Id);
                    }
                    catch (InvalidOperationException) { }
                }
            }
            finally { foreach (var game in games) game.Dispose(); }
        }
        if (local.Count == 0) return new(null, null);
        foreach (var w in DesktopTools.Windows(includeMinimized: true))
        {
            if (!local.Contains((int)w.Pid) || !long.TryParse(w.Window, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var hwnd)) continue;
            var handle = new IntPtr(hwnd);
            var cls = new StringBuilder(128);
            if (GetClassName(handle, cls, cls.Capacity) == 0 || IsHungAppWindow(handle)) continue;
            if (IsGameWindow(w.Process, w.Title, cls.ToString()))
                return new((int)w.Pid, w.Window);
        }
        return new(local.Min(), null);
    }

    internal static bool IsGameWindow(string process, string title, string cls) =>
        GameLocation.IsGame(process + ".exe") && cls != "#32770" &&
        (cls == "UnityWndClass" || title is "原神" or "Genshin Impact");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int count);
    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hwnd);
}
