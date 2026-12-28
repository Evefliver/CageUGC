using System.Diagnostics;
using System.Text.Json;

namespace CageUGC;

// A single stdio connection owns one bounded burst. Only the newest changed
// image is retained. Slow readers never delay key release or replay old frames.
internal sealed class LiveControl(int? session, CageActor actor, CancellationToken lifetime) : IAsyncDisposable
{
    private readonly SemaphoreSlim management = new(1, 1);
    private volatile Burst? current;

    internal async Task<ToolResult> Handoff(Func<Task<(CageActor Next,ToolResult Result)>> change,CancellationToken stop)
    {
        if(!await management.WaitAsync(0,stop))throw SetupCoach.Bad("实时操作正在切换，请稍后再试。");
        try
        {
            if(current is {Running:true})throw SetupCoach.Bad("请先结束当前实时操作，再切换协作模式。");
            var outcome=await change();
            if(outcome.Next!=actor)
            {
                current?.Dispose();current=null;
                actor=outcome.Next;
            }
            return outcome.Result;
        }
        finally{management.Release();}
    }

    internal async Task<ToolResult> Handle(JsonElement args, CancellationToken stop)
    {
        var action = Mcp.Str(args, "action");
        if (action == "start")
        {
            if (!await management.WaitAsync(0, stop)) throw new CageException("CG333", "另一条实时操作正在切换。");
            try
            {
                if (current is { Running: true }) throw new CageException("CG333", "已有实时操作，请先停止或等待结束。");
                var window = Mcp.Str(args, "window");
                if (string.IsNullOrWhiteSpace(window)) throw new CageException("CG333", "实时操作需要 window。");
                if (args.TryGetProperty("dryRun", out _)) throw new CageException("CG333", "请用 cage_operate 试排。");
                DesktopOperation.Preview(args);
                _ = LiveFeed.FrameRate(args);
                _ = CaptureBurst.Mode(args);
                _ = FrameRegion.Parse(args, "trackRegion");
                _ = FrameRegion.Parse(args, "motionRegion");
                int target = session ?? (Sessions.IsWorkSession(Sessions.Current) ? Sessions.Current :
                    Sessions.Child() ?? throw new CageException("CG112", "分身未连接。"));
                var windows = await Mcp.Route(target, actor, BuiltInAssistant.Tool("cage_windows"), stop);
                if (!windows.Succeeded) return windows;
                using var list = JsonDocument.Parse(windows.Text);
                var active = list.RootElement.EnumerateArray().FirstOrDefault(item =>
                    Mcp.Flag(item, "foreground") == true && Mcp.Str(item, "window") == window);
                if (Mcp.Num(active, "pid") is not int pid) throw new CageException("CG302", "请先核对前台窗口。");
                stop.ThrowIfCancellationRequested();
                var job = new Burst(target, actor, window, pid, args, lifetime);
                current?.Dispose();
                current = job;
                job.Start();
                return job.Report(false);
            }
            finally { management.Release(); }
        }
        var run = current;
        if (run == null && action == "status") return ToolResult.From(new { ok = true, running = false, sequence = 0 });
        if (run == null || (action != "status" || args.TryGetProperty("stream", out _)) && Mcp.Str(args, "stream") != run.Id)
            throw new CageException("CG333", "实时操作标识不存在或已经替换。");
        if (LiveDrive.IsEdit(action)) return await run.Change(args, stop);
        switch (action)
        {
            case "next":
                return await run.Read(true, Mcp.Num(args, "after") ?? 0, Math.Clamp(Mcp.Num(args, "waitMs") ?? 500, 0, 3000), stop);
            case "status": return await run.Read(false, 0, 0, stop);
            case "stop":
                await management.WaitAsync(stop);
                try
                {
                    if (run != current) throw new CageException("CG333", "操作已切换。");
                    await run.Stop();
                    return run.Report(false);
                }
                finally { management.Release(); }
            default: throw new CageException("CG333", "实时操作支持 start、next、status、stop、update、addKeys、releaseKeys、steer、extend、replace。");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (current is { } run)
        {
            await run.Stop();
            run.Dispose();
        }
        management.Dispose();
    }

    private sealed class Burst(int sessionId, CageActor actor, string window, int pid, JsonElement args, CancellationToken lifetime) : IDisposable
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        private readonly object gate = new();
        private readonly bool editable = LiveDrive.Editable(args);
        private Task completion = Task.CompletedTask;
        private JsonElement latest;
        private string? image, problem, problemMessage;
        private long finished;
        private int revision;
        private volatile bool stopping;
        internal string Id { get; } = Guid.NewGuid().ToString("N");
        internal bool Running => !completion.IsCompleted;

        internal async Task<ToolResult> Change(JsonElement command, CancellationToken stop)
        {
            if (!editable || !Running || stopping)
                throw new CageException("CG333", "实时调整需要正在执行的单步 keyhold、相对 combo 或 look。");
            var answer = await Mcp.Route(sessionId, actor, BuiltInAssistant.Tool(LiveDrive.ChangeTool, command), stop);
            if (answer.Succeeded)
            {
                using var data = JsonDocument.Parse(answer.Text);
                lock (gate) revision = Math.Max(revision, Mcp.Num(data.RootElement, "revision") ?? 0);
            }
            return answer;
        }

        internal void Start()
        {
            cancel.CancelAfter(TimeSpan.FromSeconds(30));
            completion = Run();
        }

        private async Task Run()
        {
            var fields = args.EnumerateObject().Where(p => p.Name is "window" or "profile" or "frame" or "steps"
                or "region" or "fps" or "includeImage" or "trackRegion" or "motionRegion" or "backend")
                .ToDictionary(p => p.Name, p => (object)p.Value);
            fields["view"] = "none";
            fields["expectedPid"] = pid;
            fields["feedId"] = Id;
            if (editable) fields["liveId"] = Id;
            try
            {
                var receipt = await Mcp.Route(sessionId, actor, BuiltInAssistant.Tool("cage_operate", fields), cancel.Token);
                var data = JsonSerializer.Deserialize<JsonElement>(receipt.Text);
                lock (gate)
                {
                    if (receipt.IsError || !data.TryGetProperty("sequence", out _))
                    {
                        problem = Mcp.Str(data, "code") ?? "CG333";
                        problemMessage = Mcp.Str(data,"message");
                    }
                    else
                    {
                        latest = data;
                        image = receipt.Image;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (!stopping) problem = "CG110";
                if (!lifetime.IsCancellationRequested) await WaitForRelease();
            }
            catch (Exception error)
            {
                var cause=CageException.From(error);
                problem=cause.Code;
                problemMessage=cause.Message;
            }
            finally { lock (gate) finished = clock.ElapsedMilliseconds; }
        }

        // The disconnect fallback also waits for worker-side key-up.
        private async Task WaitForRelease()
        {
            using var timeout = new CancellationTokenSource(1500);
            try
            {
                while (true)
                {
                    var state = await Mcp.Route(sessionId, actor, BuiltInAssistant.Tool("cage_windows"), timeout.Token);
                    if (state.Succeeded) return;
                    using var doc = JsonDocument.Parse(state.Text);
                    if (Mcp.Str(doc.RootElement, "code") != "CG311")
                    {
                        problem = Mcp.Str(doc.RootElement, "code") ?? "CG311";
                        return;
                    }
                    await Task.Delay(12, timeout.Token);
                }
            }
            catch (Exception) { problem = "CG311"; }
        }

        internal async Task<ToolResult> Read(bool includeImage, int after, int waitMs, CancellationToken stop)
        {
            var budget = Stopwatch.StartNew();
            do
            {
                if (!Running) break;
                int ms = Math.Max(0, waitMs - (int)budget.ElapsedMilliseconds);
                var request = BuiltInAssistant.Tool(LiveFeed.ReadTool, new { stream = Id, after, waitMs = ms, includeImage });
                var answer = await Mcp.Route(sessionId, actor, request, stop);
                if (answer.IsError) return answer;
                var data = JsonSerializer.Deserialize<JsonElement>(answer.Text);
                if (Mcp.Flag(data, "pending") != true)
                {
                    lock (gate)
                    {
                        if (!Running || finished > 0) break;
                        return Report(includeImage, after, data, answer.Image);
                    }
                }
                if (ms > 0) await Task.WhenAny(completion, Task.Delay(Math.Min(ms, 10), stop));
                stop.ThrowIfCancellationRequested();
            } while (budget.ElapsedMilliseconds < waitMs);
            return Report(includeImage, after);
        }

        internal ToolResult Report(bool read, int after = 0, JsonElement? snapshot = null, string? suppliedImage = null)
        {
            lock (gate)
            {
                var data = snapshot ?? latest;
                bool running = Running && finished == 0;
                int seq = Mcp.Num(data, "sequence") ?? 0;
                bool changed = read && seq > after;
                var outcome = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("result", out var result)
                    && result.ValueKind == JsonValueKind.Object ? (JsonElement?)result : null;
                JsonElement? Metadata(string name) => data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty(name, out var field) ? field : null;
                var code = problem ?? Mcp.Str(data, "code");
                bool stopped = Mcp.Flag(data, "stopped") ?? (!running && stopping);
                var reported = code ?? (stopped || outcome == null ? null : Mcp.Str(outcome.Value, "code"));
                return ToolResult.From(new
                {
                    ok = code == null && Mcp.Flag(data, "ok") != false, stream = Id,
                    running, stopped, window, pid, editable, revision, elapsedMs = running ? clock.ElapsedMilliseconds : finished,
                    sequence = seq, changed, observedMs = Mcp.Num(data, "observedMs"), captures = Mcp.Num(data, "captures"),
                    encoded = Mcp.Num(data, "encoded"), imageBytes=Metadata("imageBytes"), capture=Metadata("capture"), motion = Metadata("motion"), motionScope=Metadata("motionScope"), track = Metadata("track"), targetMoving=Metadata("targetMoving"),
                    observation = changed && data.TryGetProperty("observation", out var info) ? (JsonElement?)info : null,
                    result = outcome, code = reported,
                    message = reported == null ? null : problemMessage ?? Mcp.Str(data, "message") ??
                        (outcome is { } body ? Mcp.Str(body,"message") : null),
                    recovery = reported == null ? null : AgentGuide.Recovery(reported)
                }, changed ? (snapshot.HasValue ? suppliedImage : image) : null);
            }
        }

        internal async Task Stop()
        {
            if (Running)
            {
                stopping = true;
                try
                {
                    using var deadline = new CancellationTokenSource(500);
                    var signal = BuiltInAssistant.Tool(LiveFeed.StopTool, new { stream = Id });
                    var ack = await Mcp.Route(sessionId, actor, signal, deadline.Token);
                    using var reply = JsonDocument.Parse(ack.Text);
                    if (!ack.Succeeded || Mcp.Flag(reply.RootElement, "stopping") != true)
                        await cancel.CancelAsync();
                    else await completion.WaitAsync(TimeSpan.FromMilliseconds(1100));
                }
                catch (Exception) { await cancel.CancelAsync(); }
            }
            await completion;
        }
        public void Dispose() => cancel.Dispose();
    }
}
