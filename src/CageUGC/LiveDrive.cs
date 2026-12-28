using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using Keys = System.Windows.Forms.Keys;

namespace CageUGC;

// A second pipe can send a proposal to the foreground gesture. Only its original
// loop touches the keyboard; it keeps the desktop lease and owns the key-up list.
internal sealed class LiveDrive : IDisposable
{
    internal const string ChangeTool = "live.change";
    internal static readonly AsyncLocal<LiveDrive?> Current = new();
    private static LiveDrive? active;
    private readonly string stream;
    private readonly string owner;
    private readonly int clientPid;
    private readonly object gate = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private Pending? proposal;
    private bool closed;
    private sealed record Pending(JsonElement Args, CancellationToken Stop)
    {
        internal TaskCompletionSource<ToolResult> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    internal static bool IsEdit(string? action) => action is "update" or "addKeys" or "releaseKeys" or "extend" or "replace" or "steer";
    internal static bool Editable(JsonElement args) =>
        args.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array &&
        steps.GetArrayLength() == 1 && Mcp.Str(steps[0], "action") is "keyhold" or "look" or "combo" &&
        !steps[0].EnumerateObject().Any(p => p.Name is "point" or "toPoint" or "x" or "y" or "toX" or "toY");

    private LiveDrive(string id, string instance, int pid) => (stream, owner, clientPid) = (id, instance, pid);
    internal static LiveDrive? Open(string? stream, string instance, int clientPid, JsonElement args)
    {
        if (stream == null) return null;
        if (!Guid.TryParseExact(stream, "N", out _) || clientPid <= 0 || !Editable(args)) throw Lost();
        var drive = new LiveDrive(stream, instance, clientPid);
        if (Interlocked.CompareExchange(ref active, drive, null) != null)
            throw new CageException("CG333", "已有动态操作，请先停止。");
        return drive;
    }

    private static CageException Lost() => new("CG333", "动态操作已结束、身份不符或当前动作不可调整。");
    internal static async Task<ToolResult> Send(JsonElement args, string instance, int pid, CancellationToken stop)
    {
        var drive = Volatile.Read(ref active);
        if (drive == null || drive.owner != instance || pid != drive.clientPid || drive.stream != Mcp.Str(args, "stream")) throw Lost();
        var request = new Pending(args.Clone(), stop);
        lock (drive.gate)
        {
            if (drive.closed) throw Lost();
            if (drive.proposal != null) throw new CageException("CG333", "上一条调整正在等待执行，请按顺序提交。");
            drive.proposal = request;
            drive.wake.Release();
        }
        return await request.Done.Task.WaitAsync(stop).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            proposal?.Done.TrySetException(Lost());
            proposal = null;
            Interlocked.CompareExchange(ref active, null, this);
            wake.Dispose();
        }
    }

    private sealed record Turn(Point Distance, int Begin, int Duration)
    {
        internal Point At(int elapsed)
        {
            double t = Math.Clamp((elapsed - Begin) / (double)Duration, 0, 1);
            return new((int)Math.Round(Distance.X * t), (int)Math.Round(Distance.Y * t));
        }
    }

    // Time is relative to the first key-down. Even repeated extensions cannot
    // extend a held key beyond the ten second hard deadline.
    internal sealed record State(Keys[] Held, int Until, int Revision, InputGesture.Pulse[] Pulses)
    {
        internal State Edit(JsonElement args, int now, out Point? steer, out int moveMs)
        {
            var action = Mcp.Str(args, "action");
            static CageException Invalid(string message) => new("CG304", message);
            bool Has(string key) => args.TryGetProperty(key, out _);
            int Number(string key) => Mcp.Num(args, key) ?? throw Invalid($"{key} 必须是整数。");
            Keys[] Chord(string key) => KeyboardKeys.Parse(Mcp.Str(args, key) ?? "");
            if (!IsEdit(action)) throw Invalid("无效的动态调整。");
            if (Has("revision") && Number("revision") != Revision)
                throw new CageException("CG333", "动作已更新，请按新 revision 调整。");
            if (now >= Until) throw Lost();
            foreach (var field in args.EnumerateObject())
            {
                bool valid = field.Name switch
                {
                    "action" or "stream" or "revision" or "basedOn" or "maxAgeMs" => true,
                    "value" => action is "replace" or "addKeys" or "releaseKeys" or "update",
                    "addKeys" or "releaseKeys" or "tap" or "tapDurationMs" => action == "update",
                    "dx" or "dy" or "moveMs" => action is "update" or "steer" or "replace",
                    "durationMs" => action is "extend" or "replace" or "update",
                    _ => false
                };
                if (!valid) throw Invalid($"操作 {action} 不接受参数 {field.Name}。");
            }
            if ((action is "replace" or "addKeys" or "releaseKeys") && !Has("value")) throw Invalid("请指定 value 键名。");
            if (Has("value") && (Has("addKeys") || Has("releaseKeys"))) throw Invalid("请指定目标按键或增减按键，不可同时指定。");
            int until = Until;
            if (action == "extend" || Has("durationMs"))
            {
                int length = Number("durationMs");
                if (length is < 1 or > 10000) throw Invalid("durationMs 范围 1–10000 ms。");
                until = (action == "extend" ? Until : now) + length;
                if (until > 10000) throw Invalid("从最初按下起最多保持 10000 ms。");
            }
            Keys[] held = Held;
            if (Has("value") && action is "update" or "replace") held = Chord("value");
            var remove = action == "releaseKeys" ? Chord("value") : Has("releaseKeys") ? Chord("releaseKeys") : [];
            var add = action == "addKeys" ? Chord("value") : Has("addKeys") ? Chord("addKeys") : [];
            if (remove.Except(held).Any() || add.Intersect(remove).Any()) throw Invalid("只能释放当前保持的按键，增减项不得重复。");
            held = [..held.Except(remove), ..add];
            if (held.Length > 0) KeyboardKeys.Validate(held);
            var pulses = Pulses.Where(p => p.UntilMs > now).ToList();
            if (Has("tap"))
            {
                int length = Has("tapDurationMs") ? Number("tapDurationMs") : 70;
                if (length is < 1 or > 10000 || length > until - now) throw Invalid("短按须在剩余动作时间内完成。");
                pulses.Add(new(Chord("tap"), now, now + length));
            }
            else if (Has("tapDurationMs")) throw Invalid("需要指定 tap。");
            if (pulses.Any(p => p.UntilMs > until)) throw Invalid("不能截断已排定的短按，请等待短按结束。");
            if (pulses.Count > 0) KeyboardKeys.Validate([..held, ..pulses.SelectMany(p => p.Keys)]);
            steer = null;
            moveMs = 0;
            if (action == "steer" || Has("dx") || Has("dy"))
            {
                int dx = Has("dx") ? Number("dx") : 0;
                int dy = Has("dy") ? Number("dy") : 0;
                if (dx is < -4096 or > 4096 || dy is < -4096 or > 4096 || dx == 0 && dy == 0)
                    throw Invalid("dx、dy 范围 -4096 到 4096，不能同时为零。");
                moveMs = Has("moveMs") ? Number("moveMs") : Math.Min(120, until - now);
                if (moveMs < 1 || moveMs > until - now) throw Invalid("moveMs 须在剩余动作时间内完成。");
                steer = new Point(dx, dy);
            }
            else if (Has("moveMs")) throw Invalid("moveMs 需要 dx 或 dy。");
            if (!Has("value") && remove.Length == 0 && add.Length == 0 && !Has("tap") && !Has("durationMs") && steer == null)
                throw Invalid("没有指定调整内容。");
            return new(held, until, Revision + 1, [..pulses]);
        }
    }

    internal async Task Run(InputGesture gesture, Action verify, Action<Keys> press, Action<Keys> release,
        Action<Point> relative, CancellationToken stop)
    {
        var state = new State(gesture.KeysToHold, gesture.HoldMs, 0, gesture.Pulses);
        var clock = Stopwatch.StartNew();
        var turn = gesture.Relative is { } delta ? new Turn(delta, 0, gesture.DurationMs) : null;
        Point previous = Point.Empty;
        List<Keys> held = [..state.Held];
        void Apply(int now)
        {
            verify();
            Keys[] requested = [..state.Held, ..state.Pulses.Where(p => p.StartMs <= now && p.UntilMs > now).SelectMany(p => p.Keys)];
            foreach (var key in held.Except(requested).Reverse().ToArray()) { release(key); held.Remove(key); }
            foreach (var key in requested.Except(held).ToArray()) { press(key); held.Add(key); }
            if (turn == null) return;
            var position = turn.At(now);
            if (position != previous)
            {
                relative(new(position.X - previous.X, position.Y - previous.Y));
                previous = position;
            }
            if (now >= turn.Begin + turn.Duration) turn = null;
        }
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            int now = (int)clock.ElapsedMilliseconds;
            Apply(Math.Min(now, state.Until));
            if (now >= state.Until) break;
            int next = state.Pulses.SelectMany(p => new[] { p.StartMs, p.UntilMs })
                .Where(at => at > now).DefaultIfEmpty(state.Until).Min();
            int delay = Math.Clamp(next - (int)clock.ElapsedMilliseconds, 1, turn == null ? 32 : 12);
            if (!await wake.WaitAsync(delay, stop).ConfigureAwait(false)) continue;
            Pending? update;
            lock (gate) { update = proposal; proposal = null; }
            if (update == null) continue;
            if (update.Stop.IsCancellationRequested) { update.Done.TrySetCanceled(); continue; }
            now = (int)clock.ElapsedMilliseconds;
            Point? steer;
            int moveMs;
            try { state = state.Edit(update.Args, now, out steer, out moveMs); }
            catch (CageException error) { update.Done.TrySetException(error); continue; }
            if (steer != null || Mcp.Str(update.Args, "action") == "replace")
            {
                turn = steer is { } distance ? new Turn(distance, now, moveMs) : null;
                previous = Point.Empty;
            }
            try
            {
                Apply(now);
                ActivityTrace.Held(state.Held);
                update.Done.TrySetResult(ToolResult.From(new
                {
                    ok = true, stream, revision = state.Revision, running = true,
                    keys = state.Held.Select(k => k == KeyboardKeys.PadEnter ? "NumPadEnter" : k.ToString()),
                    remainingMs = state.Until - now, turnMs = moveMs
                }));
            }
            catch (Exception error) { update.Done.TrySetException(error); throw; }
        }
    }
}
