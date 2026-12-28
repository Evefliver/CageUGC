using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using Keys = System.Windows.Forms.Keys;

namespace CageUGC;

// A single guarded request owns the entire down → wait → move → up sequence.
internal sealed record InputGesture(string Action, Keys[] KeysToHold, Keys Button, Point? Start, Point? End,
    int HoldMs, int DurationMs, int ReleaseDelayMs)
{
    internal sealed record Pulse(Keys[] Keys, int StartMs, int UntilMs);
    internal Pulse[] Pulses { get; init; } = [];
    internal Point? Relative { get; init; }

    internal static string? ToolAction(string name) => name switch
    {
        "cage_input_combo" => "combo",
        "cage_key_hold" => "keyhold",
        "cage_mouse_hold" => "longpress",
        "cage_drag" => "drag",
        "cage_long_drag" => "longdrag",
        _ => null
    };

    internal static bool Supports(string action) =>
        action is "keyhold" or "combo" or "look" or "longpress" or "drag" or "longdrag" or "doubleclick" or "middleclick";

    internal static InputGesture Parse(string action, JsonElement args, Rectangle? area = null)
    {
        static CageException Invalid(string message) => new("CG304", message);
        bool Has(string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out _);
        int Number(string name) => Mcp.Num(args, name) ?? throw Invalid($"{name} 必须为整数。");
        int Time(string name, int fallback, int min)
        {
            int ms = Has(name) ? Number(name) : fallback;
            return ms >= min && ms <= 10000 ? ms : throw Invalid($"{name} 范围为 {min}–10000 毫秒。");
        }
        Point ReadPoint(bool end)
        {
            if (area is not { } rect)
                return end ? new(Number("toX"), Number("toY")) : new(Number("x"), Number("y"));
            string field = end ? "toPoint" : "point";
            if (!Has(field) || args.GetProperty(field) is not { ValueKind: JsonValueKind.Array } pair ||
                pair.GetArrayLength() != 2 || pair.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.Number ||
                    !v.TryGetDouble(out double n) || !double.IsFinite(n) || n < 0 || n > 1))
                throw Invalid($"{field} 需要两个 0–1 的窗口相对坐标。");
            return WindowCapture.MapPoint(rect, pair[0].GetDouble(), pair[1].GetDouble());
        }

        if (!Supports(action)) throw Invalid("不支持的手势。");
        bool drag = action is "drag" or "longdrag";
        bool click = action is "doubleclick" or "middleclick";
        bool combo = action is "combo" or "look";
        if (action == "look" && (!(Has("dx") || Has("dy")) || Has("value") || Has("tap") || Has("button")))
            throw Invalid("look 仅使用 dx、dy 和可选的 durationMs。");
        if ((!drag && (Has("holdMs") || Has("releaseDelayMs"))) ||
            (!drag && !combo && (Has("toX") || Has("toY") || Has("toPoint"))) ||
            (!combo && (Has("tap") || Has("tapDelayMs") || Has("tapDurationMs") || Has("mouseDelayMs") || Has("mouseDurationMs") || Has("dx") || Has("dy"))) ||
            (click && Has("durationMs"))) throw Invalid("该动作不支持这些时长或终点参数。");
        int duration = click ? 0 : Time("durationMs", drag ? 350 : action == "look" ? 120 : 600, 1);
        if (action == "keyhold")
        {
            Keys[] chord = KeyboardKeys.Parse(Mcp.Str(args, "value") ?? "");
            return new(action, chord, Keys.None, null, null, duration, 0, 0);
        }

        Keys button = (Has("button") ? Mcp.Str(args, "button") : action == "middleclick" ? "middle" : "left") switch
        {
            "left" => Keys.LButton,
            "right" => Keys.RButton,
            "middle" => Keys.MButton,
            _ => throw Invalid("button 支持 left、right 或 middle。")
        };
        if (combo)
        {
            if (Has("keys") || Has("modifiers")) throw Invalid("combo 的全部持续按键请写入 value。");
            var held = action == "look" ? Array.Empty<Keys>() : KeyboardKeys.Parse(Mcp.Str(args, "value") ?? "");
            var pulses = new List<Pulse>();
            void Schedule(string prefix, Keys[] keys)
            {
                int at = Time(prefix + "DelayMs", 0, 0);
                int length = Time(prefix + "DurationMs", Math.Min(80, duration - at), 1);
                if (at + length > duration) throw Invalid($"{prefix} 的按下和释放必须位于 durationMs 内。");
                pulses.Add(new(keys, at, at + length));
            }
            if (Has("tap"))
            {
                Keys[] tap = KeyboardKeys.Parse(Mcp.Str(args, "tap") ?? "");
                KeyboardKeys.Validate([..held, ..tap]);
                Schedule("tap", tap);
            }
            else if (Has("tapDelayMs") || Has("tapDurationMs")) throw Invalid("短按需要 tap 键名。");

            Point? start = Has("x") || Has("y") || Has("point") ? ReadPoint(false) : null;
            Point? end = Has("toX") || Has("toY") || Has("toPoint") ? ReadPoint(true) : null;
            Point? relative = null;
            if (Has("dx") || Has("dy"))
            {
                if (start != null || end != null || Has("x") || Has("y") || Has("toX") || Has("toY")) throw Invalid("相对移动不能与绝对坐标混用。");
                int dx = Has("dx") ? Number("dx") : 0, dy = Has("dy") ? Number("dy") : 0;
                if (dx is < -4096 or > 4096 || dy is < -4096 or > 4096 || (dx == 0 && dy == 0))
                    throw Invalid("dx、dy 须为 -4096 至 4096 的整数，不能同时为零。");
                relative = new(dx, dy);
            }
            if (start == null && end != null) throw Invalid("移动需要起点。");
            if (Has("button"))
            {
                if (start == null && relative == null) throw Invalid("鼠标按键需要起点或相对移动。");
                Schedule("mouse", [button]);
            }
            else if (Has("mouseDelayMs") || Has("mouseDurationMs")) throw Invalid("鼠标按压需要 button。");
            return new InputGesture(action, held, Keys.None, start, end, duration, end != null || relative != null ? duration : 0, 0)
                { Pulses = pulses.ToArray(), Relative = relative };
        }
        if (action == "middleclick" && button != Keys.MButton) throw Invalid("middleclick 只能使用中键。");
        Keys[] modifiers = Has("modifiers") ? KeyboardKeys.Parse(Mcp.Str(args, "modifiers") ?? "") : [];
        if (modifiers.Any(k => !KeyboardKeys.Modifier(k))) throw Invalid("modifiers 只接受修饰键，普通键请放入 keys。");
        if (Has("keys")) modifiers = KeyboardKeys.Validate([..modifiers, ..KeyboardKeys.Parse(Mcp.Str(args, "keys") ?? "")]);
        int hold = drag ? Time("holdMs", action == "longdrag" ? 600 : 0, action == "longdrag" ? 1 : 0) : duration;
        int settle = drag ? Time("releaseDelayMs", 0, 0) : 0;
        if (drag && hold + duration + settle > 10000) throw Invalid("拖动总时长不能超过 10000 毫秒。");
        return new(action, modifiers, button, ReadPoint(false), drag ? ReadPoint(true) : null,
            hold, drag ? duration : 0, settle);
    }

    internal async Task<object> Run(string window, Action<Point?> verify, Action<Point> move,
        Action<Keys, bool> send, CancellationToken stop, Action<Point>? moveRelative = null)
    {
        var clock = Stopwatch.StartNew();
        var down = new List<Keys>();
        int sent = 0, moves = 0;
        void Check(Point? point)
        {
            stop.ThrowIfCancellationRequested();
            verify(point);
        }
        void Press(Keys key)
        {
            stop.ThrowIfCancellationRequested();
            send(key, true);
            down.Add(key);
            sent++;
        }
        void Release(Keys? requested = null)
        {
            var key = requested ?? down[^1];
            send(key, false);
            down.Remove(key);
            sent++;
        }
        async Task RunCombo()
        {
            long begin = clock.ElapsedMilliseconds;
            var boundaries = Pulses.SelectMany(p => new[] { (At: p.StartMs, Down: true, p.Keys), (At: p.UntilMs, Down: false, p.Keys) })
                .OrderBy(e => e.At).ThenBy(e => e.Down).ToArray();
            int next = 0;
            Point previous = Start ?? Point.Empty;
            while (true)
            {
                int elapsed = (int)Math.Min(HoldMs, clock.ElapsedMilliseconds - begin);
                Point? current = Start;
                if (DurationMs > 0)
                {
                    var a = Start ?? Point.Empty;
                    var b = End ?? Relative!.Value;
                    double fraction = elapsed / (double)DurationMs;
                    var p = new Point((int)Math.Round(a.X + ((double)b.X - a.X) * fraction),
                                      (int)Math.Round(a.Y + ((double)b.Y - a.Y) * fraction));
                    if (Relative == null) current = p;
                    Check(current);
                    if (previous != p)
                    {
                        if (Relative != null) moveRelative!(new(p.X - previous.X, p.Y - previous.Y));
                        else move(p);
                        previous = p;
                        sent++;
                        moves++;
                    }
                }
                else Check(current);
                while (next < boundaries.Length && boundaries[next].At <= elapsed)
                {
                    var edge = boundaries[next++];
                    if (edge.Down) foreach (var k in edge.Keys) Press(k);
                    else foreach (var k in edge.Keys.Reverse()) Release(k);
                }
                if (elapsed == HoldMs) break;
                int deadline = next < boundaries.Length ? boundaries[next].At : HoldMs;
                int delay = Math.Clamp(deadline - (int)(clock.ElapsedMilliseconds - begin), 1, DurationMs > 0 ? 16 : 40);
                await Task.Delay(delay, stop).ConfigureAwait(false);
            }
        }
        async Task Wait(int ms, Point? at)
        {
            long until = clock.ElapsedMilliseconds + ms;
            while (until > clock.ElapsedMilliseconds)
            {
                await Task.Delay((int)Math.Clamp(until - clock.ElapsedMilliseconds, 1, 40), stop).ConfigureAwait(false);
                Check(at);
            }
        }

        if (Relative != null && moveRelative == null) throw new CageException("CG304", "缺少相对移动支持。");
        Check(Start);
        if (End is { } target) Check(target);
        try
        {
            if (Start is { } start) { move(start); sent++; }
            Check(Start);
            foreach (var key in KeysToHold) Press(key);
            if (Button != Keys.None) Press(Button);
            if (LiveDrive.Current.Value is { } drive && Action is "keyhold" or "combo" or "look")
            {
                await drive.Run(this, () => Check(null), Press, key => Release(key), d =>
                {
                    moveRelative!(d);
                    sent++;
                    moves++;
                }, stop).ConfigureAwait(false);
            }
            else if (Action is "combo" or "look") await RunCombo().ConfigureAwait(false);
            else await Wait(HoldMs, Start).ConfigureAwait(false);
            if (Action == "doubleclick")
            {
                Release();
                await Wait(60, Start).ConfigureAwait(false);
                Press(Button);
            }
            if (Action != "combo" && Start is { } from && End is { } to)
            {
                long begin = clock.ElapsedMilliseconds;
                double t = 0;
                while (t < 1)
                {
                    int remaining = DurationMs - (int)(clock.ElapsedMilliseconds - begin);
                    if (remaining > 0) await Task.Delay(Math.Min(16, remaining), stop).ConfigureAwait(false);
                    t = Math.Min(1, (clock.ElapsedMilliseconds - begin) / (double)DurationMs);
                    var p = new Point((int)Math.Round(from.X + ((double)to.X - from.X) * t),
                                      (int)Math.Round(from.Y + ((double)to.Y - from.Y) * t));
                    Check(p);
                    move(p);
                    moves++;
                    sent++;
                }
                await Wait(ReleaseDelayMs, to).ConfigureAwait(false);
            }
        }
        catch (CageException error) when (sent > 0)
        {
            // For example, Enter can close a file dialog before key-up.
            error.InputStarted = true;
            throw;
        }
        finally
        {
            // Do not use the cancelled token, lost focus or revoked permission to gate cleanup.
            CageException? failure = null;
            while (down.Count > 0)
            {
                try { Release(); }
                catch (CageException)
                {
                    try { Release(); }
                    catch (CageException error) { failure = error; down.RemoveAt(down.Count - 1); }
                }
            }
            if (failure != null)
            {
                failure.InputStarted = true;
                throw failure;
            }
        }
        return new { window, action = Action, sent, moves, x = Start?.X, y = Start?.Y, toX = End?.X, toY = End?.Y,
            dx = Relative?.X, dy = Relative?.Y, holdMs = HoldMs, moveMs = DurationMs, releaseDelayMs = ReleaseDelayMs, tookMs = clock.ElapsedMilliseconds };
    }
}
