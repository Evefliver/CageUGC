using System.Buffers;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;

namespace CageUGC;

// Exactly one producer belongs to a granted operation. Readers borrow immutable
// pixels, never a live GDI object. The pool never backs a public frame token.
internal sealed class LiveFeed
{
    internal const string ReadTool = "live.read", StopTool = "live.stop";
    internal static readonly AsyncLocal<LiveFeed?> Current = new();
    private static LiveFeed? active;
    private readonly string stream, owner, window;
    private readonly CaptureBurst collector;
    private readonly int clientPid, targetPid, fps;
    private readonly FrameRegion? region, trackRegion, motionRegion;
    private SceneMotion.Tracker? tracker;
    private readonly bool sendImages;
    private readonly object gate = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource halt = new();
    private TaskCompletionSource pulse = NewPulse();
    private volatile bool finished;
    private string? failure;
    private volatile bool requested;
    private int captures, changes, encoded;
    private Frame? current, latest;
    private long imageBytes;
    private readonly Queue<(int Sequence, long Timestamp)> history = new();
    private static TaskCompletionSource NewPulse() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal sealed class Frame
    {
        private int references = 1;
        internal readonly DesktopFrames.Snapshot Sample;
        internal readonly string Backend, Process;
        internal readonly Rectangle Client;
        internal readonly long Begin, Ms;
        internal readonly int Number;
        internal SceneMotion.Reading? Motion;
        internal SceneMotion.Track? Target;
        internal Frame(WindowCapture.NativeGrab grab, int number, long begin, long ms)
        {
            Number = number;
            Begin = grab.SampleTimestamp>0?Math.Min(begin,grab.SampleTimestamp):begin;
            Ms = ms;
            Backend = grab.Backend;
            Process = grab.Process;
            Client = grab.Client;
            var pixels = ArrayPool<int>.Shared.Rent(grab.Image.Width * grab.Image.Height);
            try { Sample = DesktopFrames.Read(grab, pixels); }
            catch { ArrayPool<int>.Shared.Return(pixels); throw; }
        }
        internal Frame Retain() { Interlocked.Increment(ref references); return this; }
        internal void Release()
        {
            if (Interlocked.Decrement(ref references) == 0)
                ArrayPool<int>.Shared.Return(Sample.Pixels, clearArray: true);
        }
        internal DesktopFrames.Snapshot Copy() => Sample with
        {
            Id = Guid.NewGuid().ToString("N"),
            Pixels = Sample.Pixels.AsSpan(0, Sample.Width * Sample.Height).ToArray()
        };
        internal Bitmap Bitmap(Rectangle? crop = null) => BitmapOf(Sample, crop);
        internal static unsafe Bitmap BitmapOf(DesktopFrames.Snapshot sample, Rectangle? crop = null)
        {
            var r = crop ?? new Rectangle(0,0,sample.Width,sample.Height);
            var image = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
            try
            {
                var bits = image.LockBits(new Rectangle(0,0,r.Width,r.Height), ImageLockMode.WriteOnly, image.PixelFormat);
                try
                {
                    for (int y = 0; y < r.Height; y++)
                        sample.Pixels.AsSpan((r.Y + y) * sample.Width + r.X, r.Width)
                            .CopyTo(new Span<int>((byte*)bits.Scan0 + y * bits.Stride, r.Width));
                }
                finally { image.UnlockBits(bits); }
                return image;
            }
            catch { image.Dispose(); throw; }
        }
    }
    internal sealed class Lease(Frame frame) : IDisposable
    {
        internal Frame Value { get; } = frame.Retain();
        public void Dispose() => Value.Release();
    }

    private LiveFeed(string id, string instance, int caller, JsonElement args)
    {
        stream = id;
        owner = instance;
        clientPid = caller;
        window = Mcp.Str(args, "window") ?? throw Lost();
        targetPid = Mcp.Num(args, "expectedPid") ?? throw Lost();
        region = FrameRegion.Parse(args);
        trackRegion = FrameRegion.Parse(args, "trackRegion");
        motionRegion = FrameRegion.Parse(args, "motionRegion") ??
            (Mcp.Str(args, "profile") == "playtest" ? SceneMotion.Center : null);
        sendImages = Mcp.Flag(args, "includeImage") != false;
        fps = FrameRate(args);
        collector=new CaptureBurst(CaptureBurst.Mode(args),targetPid);
    }

    internal static int FrameRate(JsonElement args)
    {
        int rate = args.TryGetProperty("fps", out _) ? Mcp.Num(args, "fps") ?? 0 :
            Mcp.Str(args, "profile") switch { "playtest" => 24, "editor" => 14, _ => 18 };
        if (rate is < 1 or > 45) throw new CageException("CG304", "fps 范围为 1–45。");
        return rate;
    }

    private static CageException Lost() => new("CG333", "实时画面任务已结束或不属于本连接。");
    private static LiveFeed? Get(JsonElement args, string instance, int caller)
    {
        var feed = Volatile.Read(ref active);
        if (feed != null && (feed.owner != instance || feed.clientPid != caller || feed.stream != Mcp.Str(args, "stream")))
            throw Lost();
        return feed;
    }
    internal static async Task<ToolResult> Control(string tool, JsonElement args, string instance, int caller, CancellationToken stop)
    {
        var feed = Get(args, instance, caller);
        if (feed == null) return ToolResult.From(new { pending = true });
        if (tool == StopTool)
        {
            lock (feed.gate)
            {
                if (!feed.finished)
                {
                    feed.requested = true;
                    feed.halt.Cancel();
                }
            }
            return ToolResult.From(new { stopping = true });
        }
        if (tool != ReadTool) throw Lost();
        int after = Mcp.Num(args, "after") ?? 0;
        int wait = Math.Clamp(Mcp.Num(args, "waitMs") ?? 0, 0, 3000);
        var readClock = Stopwatch.StartNew();
        while (true)
        {
            Task signal;
            lock (feed.gate)
            {
                if (feed.changes > after || feed.finished || readClock.ElapsedMilliseconds >= wait) break;
                signal = feed.pulse.Task;
            }
            try { await signal.WaitAsync(TimeSpan.FromMilliseconds(Math.Max(1, wait - readClock.ElapsedMilliseconds)), stop); }
            catch (TimeoutException) { break; }
        }
        stop.ThrowIfCancellationRequested();
        return feed.Report(after, Mcp.Flag(args, "includeImage") != false, null);
    }

    internal static async Task<ToolResult> Change(JsonElement args, string instance, int caller, CancellationToken stop)
    {
        var feed = Get(args, instance, caller) ?? throw Lost();
        lock (feed.gate)
        {
            if (feed.finished || feed.requested) throw Lost();
            if (args.TryGetProperty("basedOn", out _) || args.TryGetProperty("maxAgeMs", out _))
            {
                int? seq = Mcp.Num(args, "basedOn");
                int age = args.TryGetProperty("maxAgeMs", out _) ? Mcp.Num(args, "maxAgeMs") ?? -1 : 800;
                if (age is < 1 or > 10000 || !feed.history.Any(f => f.Sequence == seq &&
                        Stopwatch.GetElapsedTime(f.Timestamp).TotalMilliseconds <= age))
                    throw new CageException("CG332", "依据的画面已过期，请读取新画面。");
            }
        }
        return await LiveDrive.Send(args, instance, caller, stop);
    }

    internal static async Task<ToolResult> Execute(string id, string instance, int caller, JsonElement args,
        Func<CancellationToken, Task<ToolResult>> run, CancellationToken stop)
    {
        if (caller <= 0 || !Guid.TryParseExact(id, "N", out _) || !DesktopOperation.HasSteps(args)) throw Lost();
        var feed = new LiveFeed(id, instance, caller, args);
        using var halt = feed.halt;
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(halt.Token, stop);
        if (Interlocked.CompareExchange(ref active, feed, null) != null) throw Lost();
        Current.Value = feed;
        using var activeCollector=feed.collector;
        var pump = feed.Pump(overall.Token);
        try
        {
            ToolResult? result = null;
            try { result = await run(overall.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested && halt.IsCancellationRequested) { }
            lock (feed.gate) feed.finished = true;
            await overall.CancelAsync();
            await pump;
            return feed.Report(-1, true, result);
        }
        finally
        {
            lock (feed.gate) { feed.finished = true; feed.pulse.TrySetResult(); }
            await overall.CancelAsync();
            await pump;
            Interlocked.CompareExchange(ref active, null, feed);
            Current.Value = null;
            lock (feed.gate)
            {
                feed.current?.Release();
                feed.latest?.Release();
                feed.current = feed.latest = null;
            }
        }
    }

    // Condition checks must never consume a frame taken before the action.
    internal async Task<Lease> Next(long minBegin, CancellationToken stop)
    {
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            Task signal;
            lock (gate)
            {
                if (finished || failure != null) throw Lost();
                if (current != null && current.Begin >= minBegin) return new Lease(current);
                signal = pulse.Task;
            }
            await signal.WaitAsync(stop).ConfigureAwait(false);
        }
    }

    internal static async Task<Lease> Capture(string window, long minBegin, CancellationToken stop)
    {
        DesktopProtection.Recheck.Value?.Invoke();
        if (Current.Value is { } feed && feed.window == window) return await feed.Next(minBegin, stop);
        long begin = Stopwatch.GetTimestamp();
        using var grab = await WindowCapture.GrabAsync(window, 960, stop, preferVisible: true);
        var frame = new Frame(grab, 0, begin, 0);
        var lease = new Lease(frame);
        frame.Release();
        return lease;
    }

    private async Task Pump(CancellationToken stop)
    {
        try
        {
            int idle = 0;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                DesktopProtection.Recheck.Value?.Invoke();
                var begin = Stopwatch.GetTimestamp();
                using var grab = await WindowCapture.GrabAsync(window, 960, stop, preferVisible: true,stream:collector).ConfigureAwait(false);
                if (!grab.Foreground || grab.Occluded || grab.Area != grab.Frame || grab.Pid != targetPid ||
                    !DesktopTools.SameForeground(window, (uint)targetPid) || DesktopProtection.Paused)
                    throw new CageException("CG332", "观察目标失去前台、被遮挡或已暂停。");
                var frame = new Frame(grab, captures + 1, begin, clock.ElapsedMilliseconds);
                var sample = frame.Sample;
                try
                {
                    if (motionRegion is { } area && current != null)
                        frame.Motion = SceneMotion.Compare(current.Sample, sample, area);
                    if (trackRegion is { } target)
                    {
                        tracker ??= new(sample, target);
                        frame.Target = tracker.Locate(sample);
                    }
                }
                catch { frame.Release(); throw; }
                lock (gate)
                {
                    current?.Release();
                    current = frame;
                    captures++;
                    if (latest == null || !DesktopFrames.SameView(latest.Sample, sample) ||
                        DesktopFrames.Different(latest.Sample.Pixels, sample.Pixels, sample.Width, sample.Height,
                            watchArea: region?.Map(sample.Width, sample.Height)))
                    {
                        latest?.Release();
                        latest = frame.Retain();
                        idle = 0;
                        history.Enqueue((++changes, frame.Begin));
                        if (history.Count > 128) history.Dequeue();
                    }
                    else idle++;
                    pulse.TrySetResult();
                    pulse = NewPulse();
                }
                int rate = (OperationTiming.Current.Value?.Pressure == true || MediaCenter.High || MediaCenter.RecordingFirst) && MediaCenter.Config.Priority!="ai" ? Math.Min(fps, MediaCenter.Config.Priority=="program" ? 6 : 8) :
                    idle > 18 ? Math.Min(fps, 8) : idle > 8 ? Math.Min(fps, 14) : fps;
                rate = GameGuard.LiveRate(rate, MediaCenter.Worker && GameGuard.Active, MediaCenter.High);
                int remaining = 1000 / rate - (int)Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
                await Task.Delay(Math.Max(1, remaining), stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (!stop.IsCancellationRequested)
            {
                lock (gate) failure = CageException.From(e, "CG330").Code;
                await halt.CancelAsync().ConfigureAwait(false);
            }
        }
    }

    private ToolResult Report(int after, bool withImage, ToolResult? result)
    {
        int seq, total, images;
        long? observed;
        SceneMotion.Reading? motion;
        SceneMotion.Track? track;
        Lease? copy;
        lock (gate)
        {
            seq = changes;
            total = captures;
            var shown=latest!=null && seq>after && withImage && sendImages?latest:current;
            observed = shown?.Ms;
            motion = shown?.Motion;
            track = shown?.Target;
            copy = latest != null && seq > after && withImage && failure == null ? new(latest) : null;
            images = encoded;
        }
        object? observation = null;
        string? image = null;
        using (copy)
        {
            if (copy != null)
            {
                var frame = copy.Value;
                var sample = frame.Copy();
                var crop = region?.Map(sample.Width, sample.Height);
                if (sendImages)
                {
                    using var pixels = frame.Bitmap(crop);
                    using var bytes = new MemoryStream();
                    pixels.Save(bytes, ImageFormat.Jpeg);
                    image = Convert.ToBase64String(bytes.GetBuffer(), 0, (int)bytes.Length);
                    images = Interlocked.Increment(ref encoded);
                    Interlocked.Add(ref imageBytes,bytes.Length);
                }
                DesktopFrames.Register(sample);
                observation = new
                {
                    ok = true, frame = sample.Id, sample.Window, sample.Pid, sample.Title, sample.Width, sample.Height,
                    sample.Foreground, sample.Occluded, sample.Clipped, frame.Backend, changed = true,
                    bounds = new { sample.Area.X, sample.Area.Y, sample.Area.Width, sample.Area.Height },
                    patch = crop is { } r ? new { after = (string?)null, r.X, r.Y, r.Width, r.Height } : null
                };
            }
        }
        JsonElement? outcome = result == null ? null : JsonSerializer.Deserialize<JsonElement>(result.Text);
        return ToolResult.From(new
        {
            ok = failure == null && (result?.Succeeded != false || requested && outcome is { } obj && Mcp.Str(obj,"code") == "CG334"),
            stopped = requested, motion, track, motionScope="background", targetMoving=track?.Found==true?track.Moving:(bool?)null, code = failure, sequence = seq, captures = total, encoded = images, imageBytes=Interlocked.Read(ref imageBytes), observedMs = observed,
            capture=new { graphicsFrames=collector.GraphicsFrames,synchronousFrames=collector.DesktopFrames,
                fallbacks=collector.Fallbacks, collector.Reason,collector.FirstGraphicsMs,collector.GraphicsClockOffsetMs }, observation, result = outcome
        }, image);
    }
}
