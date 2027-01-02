using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CageUGC;

// Only the interactive viewer can query the console shell. Share a single bit with the
// workbench, never titles, process lists, credentials, or a handle to another app.
internal enum GameState { Clear, Disabled, Listed, Fullscreen, Unknown }

internal static class GameGuard
{
    internal const string DefaultNames = "HTGame.exe, YuanShen.exe, GenshinImpact.exe";
    internal const string Code = "CG504";
    internal static volatile GameState State;
    static EventWaitHandle? signal;
    static System.Threading.Timer? expiry;
    static long validUntil;
    static readonly ReleaseDelay delay = new();
    static readonly object sync = new();
    static string SignalName(string install) => @"Global\CageUGC.GameClear." + install;

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHQueryUserNotificationState(out int state);

    internal static bool Protected(GameState state) => state is not (GameState.Clear or GameState.Disabled);
    internal static bool Active => Protected(State);
    internal static string Describe(GameState state) => state switch
    {
        GameState.Clear => "游戏保护已开启，未检测到受保护游戏",
        GameState.Disabled => "主桌面游戏保护已关闭",
        GameState.Listed => "主桌面正在运行受保护游戏",
        GameState.Fullscreen => "主桌面正在运行全屏 Direct3D 应用",
        _ => "暂时无法确认主桌面游戏状态"
    };

    internal static HashSet<string> Names(string value)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in value.Split([',','，',';','；','\n'],StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var name = raw.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ? raw[..^4] : raw;
            if (name.Length is 0 or > 240 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
                throw new ArgumentException("请填写游戏进程名，不含路径或通配符。");
            names.Add(name);
            if (names.Count > 64) throw new ArgumentException("最多填写 64 个游戏进程名。");
        }
        return names;
    }

    internal static GameState Decide(bool enabled, bool listed, int? shell) =>
        !enabled ? GameState.Disabled : listed ? GameState.Listed : shell switch
        {
            3 => GameState.Fullscreen, // QUNS_RUNNING_D3D_FULL_SCREEN
            null => GameState.Unknown,
            _ => GameState.Clear
        };

    // Keep the block across short task switches. Explicit local opt-out takes effect at once.
    internal sealed class ReleaseDelay
    {
        long until;
        GameState last;
        public GameState Update(GameState observed, long now)
        {
            if (Protected(observed)) until = now + 5000;
            else if (observed == GameState.Disabled) until = 0;
            else if (now < until) return last;
            return last = observed;
        }
    }

    internal static bool Listed(IEnumerable<(int Session,string Name)> entries, uint console, HashSet<string> names) =>
        entries.Any(e => e.Session == console && names.Contains(e.Name));

    static IEnumerable<(int,string)> Processes()
    {
        var snapshot = Process.GetProcesses();
        try
        {
            foreach (var p in snapshot)
            {
                int session;
                string name;
                try { session = p.SessionId; name = p.ProcessName; }
                catch (InvalidOperationException) { continue; } // exited after snapshot
                yield return (session,name);
            }
        }
        finally { foreach (var p in snapshot) p.Dispose(); }
    }

    internal static GameState Probe(MediaSettings options)
    {
        if (!options.ProtectGames) return GameState.Disabled;
        try
        {
            uint console = Sessions.Console;
            if (console is 0 or uint.MaxValue) return GameState.Unknown;
            if (Listed(Processes(),console,Names(options.GameProcesses))) return GameState.Listed;
            if (Sessions.Current != console) return GameState.Unknown;
            return Decide(true,false,SHQueryUserNotificationState(out int state) == 0 ? state : null);
        }
        catch (Exception) { return GameState.Unknown; }
    }

    // A reader never creates a clear signal. If a viewer exits, the kernel releases it.
    internal static bool? ViewerClear(string install)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(SignalName(install),out var h)) return null;
            using (h) return h.WaitOne(0);
        }
        catch (Exception) { return null; }
    }

    static void Expire(object? _)
    {
        // Don't leave a stale green light when the viewer stops polling.
        lock (sync)
            if (Environment.TickCount64 >= validUntil) signal?.Reset();
    }

    internal static GameState Refresh()
    {
        lock (sync)
        {
            var options = MediaCenter.Config;
            GameState next;
            if (MediaCenter.Worker)
            {
                next = !options.ProtectGames ? GameState.Disabled : ViewerClear(Store.InstallId) switch
                {
                    true => GameState.Clear,
                    false => GameState.Unknown,
                    _ => Probe(options)
                };
            }
            else
            {
                next = delay.Update(Probe(options), Environment.TickCount64);
                try
                {
                    signal ??= new EventWaitHandle(false,EventResetMode.ManualReset,SignalName(Store.InstallId));
                    // Benchmarks also require protection to be enabled.
                    if (next == GameState.Clear)
                    {
                        expiry ??= new System.Threading.Timer(Expire);
                        validUntil = Environment.TickCount64 + 5000;
                        expiry.Change(5000,Timeout.Infinite);
                        signal.Set();
                    }
                    else signal.Reset();
                }
                catch (Exception) { /* Worker falls back to its own conservative check. */ }
            }
            if (next != State)
            {
                State = next;
                Store.Log("info",Code,Describe(next) + "。" + LoadMonitor.Snapshot());
            }
            return next;
        }
    }

    internal static void RequireClear(GameState state)
    {
        if (Protected(state))
            throw new CageException(Code,Describe(state) + "。已阻止新建或重连分身，请稍后重试。可在「远控与录制 → 性能与控制」管理保护。");
    }

    internal static void BeforeConnect() => RequireClear(Refresh());
    internal static bool CanBenchmark(bool? clear, bool high) => clear == true && !high;
    internal static bool IsStart(string? action) => action is "connect" or "migrate" or "workspace";
    internal static bool SilentAudio(bool background, bool protect, bool monitor, bool retain) =>
        retain || monitor && !(background && protect);
    internal static int LiveRate(int fps, bool protect, bool critical) =>
        protect ? Math.Min(fps,critical ? 2 : 4) : fps;
    internal static int RemoteRate(int fps, bool protect, bool critical) =>
        protect ? Math.Min(fps,critical ? 10 : 20) : fps;
    internal static int StreamCpu(bool protect, bool critical) => protect ? critical ? 8 : 15 : 0;
}
