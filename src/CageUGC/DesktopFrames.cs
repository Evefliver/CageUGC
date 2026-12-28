using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;

namespace CageUGC;

internal static class DesktopFrames
{
    private const int Capacity = 12;
    private const int CaptureWidth = 960;
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);
    private static readonly object Gate = new();
    private static readonly SemaphoreSlim Watchers = new(2);
    private static readonly Dictionary<string, Snapshot> Frames = new();

    internal sealed record Snapshot(string Id, long Timestamp, IntPtr Hwnd, int Pid, string Title, Rectangle Area,
        bool Foreground, bool Occluded, bool Clipped, int Width, int Height, int[] Pixels)
    {
        internal string Window => Hwnd.ToInt64().ToString("X");
    }

    internal static async Task<ToolResult> Watch(JsonElement args, CancellationToken stop)
    {
        if (!await Watchers.WaitAsync(0, stop))
            throw new CageException("CG330", "已有两个桌面观察请求，可等待它们返回后再观察。");
        try { return await WatchCore(args, stop); }
        finally { Watchers.Release(); }
    }

    private static async Task<ToolResult> WatchCore(JsonElement args, CancellationToken stop)
    {
        string? requested = Mcp.Str(args, "window");
        string? after = Mcp.Str(args, "after");
        if (Mcp.Num(args, "expectedPid") is int pid &&
            (requested == null || !DesktopTools.SameForeground(requested, (uint)pid) || DesktopProtection.Paused))
            throw new CageException("CG332", "实时任务已暂停或失去焦点。");
        var previous = Find(after);
        if (after is not null && previous is null && requested is null)
            return Stale(null, "上一帧已过期，请传 window 重新开始观察。");
        return await Observe(requested ?? previous?.Window, previous, Mcp.Num(args, "waitMs") ?? 0,
            Mcp.Flag(args, "includeImage") != false, Mcp.Flag(args, "deltaImage") == true, false, stop, Mcp.Num(args, "settleMs") ?? 0, FrameRegion.Parse(args), DetailZoom(args));
    }

    internal static int DetailZoom(JsonElement args)
    {
        int zoom=CloneAudio.Number(args,"zoom",0,1,6);
        if(zoom>0 && FrameRegion.Parse(args)==null)
            throw new CageException("CG304","放大局部截图时请同时传入 region。");
        return zoom;
    }

    // Return a fresh frame token after input even when no pixels changed.
    internal static Task<ToolResult> Observe(string? target, Snapshot? previous, int waitMs,
        bool includeImage, bool deltaImage, bool renew, CancellationToken stop, int settleMs = 0, FrameRegion? region = null, int zoom = 0)
        => ObserveCore(target, previous, waitMs, includeImage, deltaImage, renew, stop, settleMs,
            (window, token) => WindowCapture.GrabAsync(window, CaptureWidth, token, preferVisible: true, detail: zoom>0 && includeImage), region, zoom);

    internal static async Task<ToolResult> ObserveCore(string? target, Snapshot? previous, int waitMs,
        bool includeImage, bool deltaImage, bool renew, CancellationToken stop, int settleMs,
        Func<string?, CancellationToken, Task<WindowCapture.NativeGrab>> capture, FrameRegion? region = null, int zoom = 0)
    {
        var watch = Stopwatch.StartNew();
        waitMs = Math.Clamp(waitMs, 0, 20000);
        int polls = 0;
        settleMs = Math.Clamp(settleMs, 0, Math.Min(waitMs, 1000));
        Snapshot? candidate = null;
        long quietSince = 0;
        int[] pixels = [];
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            DesktopProtection.Recheck.Value?.Invoke();
            long started = Stopwatch.GetTimestamp();
            try
            {
                using var grab = await capture(target, stop);
                int length = grab.Image.Width * grab.Image.Height;
                if (pixels.Length != length) pixels = new int[length];
                var probe = Read(grab, pixels);
                Rectangle? watchArea = region?.Map(probe.Width, probe.Height);
                bool same = previous != null && SameView(previous, probe);
                bool changed = !same || Different(previous!.Pixels, probe.Pixels, probe.Width, probe.Height, watchArea: watchArea);
                bool settled = settleMs == 0;
                if (!settled)
                {
                    if (candidate == null || !SameView(candidate, probe) ||
                        Different(candidate.Pixels, probe.Pixels, probe.Width, probe.Height, watchArea: watchArea))
                    {
                        candidate = probe;
                        pixels = [];
                        quietSince = watch.ElapsedMilliseconds;
                        polls = 0;
                    }
                    settled = watch.ElapsedMilliseconds - quietSince >= settleMs;
                }
                if (changed && settled || watch.ElapsedMilliseconds >= waitMs)
                {
                    if (!changed && !renew && Stopwatch.GetElapsedTime(previous!.Timestamp) <= Lifetime)
                        return ToolResult.From(new { ok = true, changed, settled, frame = previous!.Id, window = previous.Window, waitedMs = watch.ElapsedMilliseconds });
                    Rectangle full = new(0, 0, probe.Width, probe.Height);
                    Rectangle crop = watchArea ?? full;
                    string? image = null;
                    object? detail=null;
                    if (includeImage && (changed || !deltaImage || !renew))
                    {
                        if (deltaImage && same && watchArea == null)
                            crop = ChangedBounds(previous!.Pixels, probe.Pixels, probe.Width, probe.Height);
                        if(zoom>0 && region is { } focus)
                        {
                            // The token still refers to a 960-wide comparison frame.
                            // The detail is from the very same capture, before scaling.
                            var raw=grab.Detail??grab.Image;
                            Rectangle native=focus.Map(raw.Width,raw.Height);
                            using var patch=VisualText.Scale(raw,native,zoom,false);
                            image=VisualText.Preview(patch);
                            detail=new { x=native.X,y=native.Y,width=native.Width,height=native.Height,
                                sourceWidth=raw.Width,sourceHeight=raw.Height,imageWidth=patch.Width,imageHeight=patch.Height,
                                scale=patch.Width/(double)native.Width,region=focus };
                        }
                        else
                        {
                        using var bytes = new MemoryStream();
                        if (crop == full) grab.Image.Save(bytes, ImageFormat.Jpeg);
                        else
                        {
                            using var tile = grab.Image.Clone(crop, PixelFormat.Format32bppRgb);
                            tile.Save(bytes, ImageFormat.Jpeg);
                        }
                        image = Convert.ToBase64String(bytes.GetBuffer(), 0, (int)bytes.Length);
                        }
                    }
                    Register(probe);
                    return ToolResult.From(new { ok = true, changed, settled, frame = probe.Id, window = probe.Window, probe.Pid,
                        probe.Title, probe.Width, probe.Height, probe.Foreground, probe.Occluded, probe.Clipped,
                        bounds = new { x = probe.Area.X, y = probe.Area.Y, width = probe.Area.Width, height = probe.Area.Height },
                        patch = crop == full ? null : new { after = watchArea == null ? previous?.Id : null, x = crop.X, y = crop.Y, crop.Width, crop.Height },
                        detail, grab.Backend, expiresInMs = (int)Lifetime.TotalMilliseconds, waitedMs = watch.ElapsedMilliseconds }, image);
                }
                target = probe.Window;
            }
            catch (CageException error) when (error.Code == "CG330" && watch.ElapsedMilliseconds < waitMs) { }
            int cost = (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            int interval = VisionPace.Interval(cost, polls++ / 2, OperationTiming.Current.Value?.Pressure == true);
            int remaining = waitMs - (int)watch.ElapsedMilliseconds;
            if (remaining > 0) await Task.Delay(Math.Min(remaining, Math.Max(1, interval - cost)), stop);
        }
    }

    internal static Rectangle ChangedBounds(int[] before, int[] after, int width, int height)
    {
        int left = width, right = -1, top = height, bottom = -1;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            int first = 0;
            while (first < width && before[row + first] == after[row + first]) first++;
            if (first == width) continue;
            int last = width - 1;
            while (last > first && before[row + last] == after[row + last]) last--;
            left = Math.Min(first, left);
            right = Math.Max(last, right);
            top = Math.Min(y, top);
            bottom = y;
        }
        Rectangle full = new(0, 0, width, height);
        if (right < left) return full;
        var region = Rectangle.Intersect(full, Rectangle.FromLTRB(left - 8, top - 8, right + 9, bottom + 9));
        return region.Width * region.Height < width * height * 0.7 ? region : full;
    }

    internal static async Task<ToolResult> Act(JsonElement args, bool inputAllowed, CancellationToken stop)
    {
        Flows.RequireInput(inputAllowed);
        _ = FrameRegion.Parse(args);
        _ = DetailZoom(args);
        var frame = Find(Mcp.Str(args, "frame"));
        if (frame is null) return Stale(null, "画面已过期，或该帧已经执行过动作。");
        return await Apply(frame, args, stop);
    }

    internal static async Task<ToolResult> Apply(Snapshot frame, JsonElement args, CancellationToken stop, bool sampledNow = false,
        Action<SceneReaction.Trigger>? onSignal = null, string? language = null)
    {
        string action = Mcp.Str(args, "action") ?? "";
        bool gesture = InputGesture.Supports(action);
        if (!gesture && action is not ("key" or "text" or "click" or "rightclick" or "scroll" or "move"))
            throw new CageException("CG304", "不支持该按帧输入动作。");
        string? value = Mcp.Str(args, "value");
        if (action == "key") _ = DesktopTools.ParseChord(value ?? "");
        if (action == "text" && (value is not { Length: > 0 and <= 256 } || value.Any(char.IsControl)))
            throw new CageException("CG304", "text 需要 1–256 个可输入字符。");
        int? delta = Mcp.Num(args, "delta");
        if (action == "scroll" && delta is (null or 0 or < -1200 or > 1200))
            throw new CageException("CG304", "scroll 需要 -1200 至 1200 之间的非零 delta。");
        double[]? point = null;
        if (action is "click" or "rightclick" or "scroll" or "move")
        {
            point = Mcp.DoubleArray(args, "point");
            if (point is not { Length: 2 } || point.Any(n => !double.IsFinite(n) || n < 0 || n > 1))
                throw new CageException("CG304", "鼠标动作需要归一化窗口坐标 point:[x,y]，每项 0–1。");
        }

        var plan = gesture ? InputGesture.Parse(action, args, frame.Area) : null;
        if (!frame.Foreground || frame.Occluded || frame.Clipped || !DesktopTools.IsForeground(frame.Window))
            return Stale(frame.Window, "该帧对应的窗口需要完整显示在前台。");
        await DesktopTools.WaitForInput(stop);
        if (!sampledNow || Stopwatch.GetElapsedTime(frame.Timestamp).TotalMilliseconds > 50)
        {
            Snapshot current;
            try { current = await Sample(frame.Window, stop); }
            catch (CageException error) when (error.Code == "CG330") { return Stale(frame.Window, error.Message); }
            if (!SameView(frame, current)) return Stale(frame.Window, "窗口焦点、身份或位置已改变。");
            var image = new Rectangle(0, 0, frame.Width, frame.Height);
            var targets = gesture ? InputGesture.Parse(action, args, image) : null;
            Point? pixel = point is null ? targets?.Start : WindowCapture.MapPoint(image, point[0], point[1]);
            if (Different(frame.Pixels, current.Pixels, frame.Width, frame.Height, pixel))
                return Stale(frame.Window, pixel is null ? "窗口内容已改变。" : "鼠标目标附近的画面已改变。");
            if (targets?.End is { } end && Different(frame.Pixels, current.Pixels, frame.Width, frame.Height, end))
                return Stale(frame.Window, "拖动终点附近的画面已改变。");
        }
        Point? screenPoint = point is null ? plan?.Start : WindowCapture.MapPoint(frame.Area, point[0], point[1]);
        // A cancelled drag may already have changed the UI. Never reuse its frame.
        Invalidate(frame.Window);
        int watchMs = LiveDrive.Current.Value != null ? 10000 : plan?.HoldMs ?? 0;
        if (plan != null && args.TryGetProperty("stopWhen",out _))
        {
            var start = sampledNow ? frame : await Sample(frame.Window, stop);
            if (!SameView(frame,start)) return Stale(frame.Window,"前台窗口已变化。");
            var reaction = new SceneReaction(args,start,language);
            SceneReaction.Trigger? cause=null;
            await ReleaseOnSignal(
                token => DesktopTools.Gesture(frame.Window,plan,token,frame.Area),
                async token =>
                {
                    var trigger = await reaction.Watch(watchMs,token);
                    if (trigger is null) return false;
                    cause=trigger;
                    return true;
                },stop);
            if(cause!=null)
            {
                var result=await reaction.AfterRelease(cause,stop);
                onSignal?.Invoke(result);
                if(reaction.StopFailed(result))throw new CageException("CG335","松键后目标未停在指定范围，请先查看落点。");
            }
        }
        else if (plan != null && Mcp.Flag(args, "releaseOnChange") == true)
        {
            var region = FrameRegion.Parse(args) ?? throw new CageException("CG304", "提前释放需要指定观察区域。");
            var start = sampledNow ? frame : await Sample(frame.Window, stop);
            if (!SameView(frame, start)) return Stale(frame.Window, "前台窗口已变化。");
            await ReleaseOnSignal(
                token => DesktopTools.Gesture(frame.Window, plan, token, frame.Area),
                token => RegionChanged(start, region, watchMs, token), stop);
        }
        else if (plan != null && Mcp.Str(args, "releaseOnAnchor") is { } marker)
        {
            var anchor = Anchors.Load().FirstOrDefault(def => def.Name.Equals(marker, StringComparison.OrdinalIgnoreCase))
                ?? throw new CageException("CG350", "未找到提前松键所需的锚点。");
            await ReleaseOnSignal(
                token => DesktopTools.Gesture(frame.Window, plan, token, frame.Area),
                async token => (await Anchors.Wait(frame.Window, [marker], watchMs, token, definitions: [anchor])).Reached,
                stop);
        }
        else if (plan != null && Mcp.Str(args, "releaseOnPage") is { } page)
        {
            await ReleaseOnSignal(
                token => DesktopTools.Gesture(frame.Window, plan, token, frame.Area),
                async token => (await Anchors.Wait(frame.Window, [page], watchMs, token, requireBest: true)).Reached,
                stop);
        }
        else if (plan != null) await DesktopTools.Gesture(frame.Window, plan, stop, frame.Area);
        else await DesktopTools.FlowInput(frame.Window, action, value, screenPoint?.X, screenPoint?.Y, delta, stop, frame.Area);
        Store.Log("info", "CG332", $"按帧执行 {action} · 窗口 {frame.Window}");
        if (Mcp.Flag(args, "returnFrame") == true)
            return await AfterInput(frame.Window, frame, args, new { action, consumed = frame.Id }, stop);
        return ToolResult.From(new { ok = true, frame = frame.Id, window = frame.Window, action,
            sent = new { x = screenPoint?.X, y = screenPoint?.Y, toX = plan?.End?.X, toY = plan?.End?.Y },
            next = new { tool = "cage_desktop_watch", arguments = new { window = frame.Window } } });
    }

    internal static async Task<bool> RegionChanged(Snapshot start, FrameRegion region, int timeoutMs, CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        var bounds = region.Map(start.Width, start.Height);
        do
        {
            var current = await Sample(start.Window, stop);
            if (!SameView(start, current)) throw new CageException("CG332", "等待区域变化时窗口已切换或被遮挡。");
            if (Different(start.Pixels, current.Pixels, start.Width, start.Height, watchArea: bounds)) return true;
            int remaining = timeoutMs - (int)clock.ElapsedMilliseconds;
            if (remaining <= 0) break;
            await Task.Delay(Math.Min(remaining, OperationTiming.Current.Value?.Pressure == true ? 65 : 12), stop);
        } while (clock.ElapsedMilliseconds < timeoutMs);
        return false;
    }

    // A key hold and its visual stop condition run on separate clocks.
    // Always join the key-release path before returning, including on pause.
    internal static async Task ReleaseOnSignal(Func<CancellationToken, Task> hold,
        Func<CancellationToken, Task<bool>> observe, CancellationToken stop)
    {
        using var local = CancellationTokenSource.CreateLinkedTokenSource(stop);
        async Task Send()
        {
            try { await hold(local.Token); }
            catch (OperationCanceledException) when (local.IsCancellationRequested) { }
            finally { await local.CancelAsync(); }
        }

        async Task Watch()
        {
            if (local.IsCancellationRequested) return;
            try
            {
                if (await observe(local.Token)) await local.CancelAsync();
            }
            catch (OperationCanceledException) when (local.IsCancellationRequested) { }
            catch
            {
                await local.CancelAsync();
                throw;
            }
        }

        await Task.WhenAll(Send(), Watch());
        stop.ThrowIfCancellationRequested();
    }

    internal static async Task<ToolResult> AfterInput(string window, Snapshot? before, JsonElement args, object receipt, CancellationToken stop)
    {
        try
        {
            int settle = Math.Clamp(Mcp.Num(args, "settleMs") ?? 0, 0, 1000);
            int wait = Math.Clamp(Mcp.Num(args, "waitMs") ?? Math.Max(before == null ? 0 : 160, settle * 2), 0, 2000);
            var result = await Observe(window, before, wait, Mcp.Flag(args, "includeImage") != false,
                Mcp.Flag(args, "deltaImage") == true, true, stop, settle, FrameRegion.Parse(args), DetailZoom(args));
            return ToolResult.From(new { ok = true, applied = true, receipt,
                observation = JsonSerializer.Deserialize<JsonElement>(result.Text) }, result.Image);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var problem = CageException.From(error, "CG330");
            return ToolResult.From(new { ok = true, applied = true, receipt,
                observation = new { ok = false, problem.Code, problem.Message }, next = "cage_desktop_watch" });
        }
    }

    internal static Snapshot Read(WindowCapture.NativeGrab grab, int[] pixels)
    {
        ReadPixels(grab.Image, pixels);
        return new(Guid.NewGuid().ToString("N"), Stopwatch.GetTimestamp(), grab.Hwnd, grab.Pid, grab.Title, grab.Area,
            grab.Foreground, grab.Occluded, grab.Area != grab.Frame, grab.Image.Width, grab.Image.Height, pixels);
    }

    internal static bool SameView(Snapshot a, Snapshot b) => a.Hwnd == b.Hwnd && a.Pid == b.Pid && a.Title == b.Title &&
        a.Area == b.Area && a.Width == b.Width && a.Height == b.Height &&
        a.Foreground == b.Foreground && a.Occluded == b.Occluded && a.Clipped == b.Clipped;

    private static ToolResult Stale(string? window, string message) => ToolResult.From(new
    {
        ok = false, code = "CG332", message, recovery = new { tool = "cage_desktop_watch", arguments = new { window } }
    });

    internal static void Invalidate(string window)
    {
        lock (Gate)
            foreach (var id in Frames.Where(e => e.Value.Window.Equals(window, StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Key).ToArray())
                Frames.Remove(id);
    }

    internal static async Task<Snapshot> Sample(string window, CancellationToken stop)
    {
        DesktopProtection.Recheck.Value?.Invoke();
        if (LiveFeed.Current.Value != null)
        {
            using var fresh = await LiveFeed.Capture(window, Stopwatch.GetTimestamp(), stop);
            return fresh.Value.Copy();
        }
        using var grab = await WindowCapture.GrabAsync(window, CaptureWidth, stop, preferVisible: true);
        return Read(grab, new int[grab.Image.Width * grab.Image.Height]);
    }

    internal static Snapshot? Find(string? id)
    {
        if (id is null) return null;
        lock (Gate)
            return Frames.TryGetValue(id, out var frame) && Stopwatch.GetElapsedTime(frame.Timestamp) <= Lifetime ? frame : null;
    }

    internal static void Register(Snapshot frame)
    {
        lock (Gate)
        {
            foreach (var id in Frames.Where(entry => Stopwatch.GetElapsedTime(entry.Value.Timestamp) > Lifetime).Select(entry => entry.Key).ToArray())
                Frames.Remove(id);
            if (Frames.Count >= Capacity) Frames.Remove(Frames.MinBy(entry => entry.Value.Timestamp).Key);
            Frames.Add(frame.Id, frame);
        }
    }

    // Read two small neighbourhoods rather than copying 2 x 4K frames into
    // the managed large object heap just to validate a click or drag endpoint.
    internal static bool ChangedAt(Bitmap before,Bitmap after,Point at)
    {
        if(before.Size!=after.Size)return true;
        var region=Rectangle.Intersect(new Rectangle(at.X-14,at.Y-14,29,29),new(Point.Empty,before.Size));
        if(region.Width<1||region.Height<1)return true;
        var a=new int[region.Width*region.Height];
        var b=new int[a.Length];
        using var one=before.Clone(region,PixelFormat.Format32bppRgb);
        using var two=after.Clone(region,PixelFormat.Format32bppRgb);
        ReadPixels(one,a);
        ReadPixels(two,b);
        return Different(a,b,region.Width,region.Height,new Point(at.X-region.X,at.Y-region.Y));
    }

    internal static bool Different(int[] before, int[] after, int width, int height, Point? center = null, Rectangle? watchArea = null)
    {
        int step = center.HasValue ? 2 : 4;
        var region = center is { } p
            ? Rectangle.Intersect(new Rectangle(p.X - 14, p.Y - 14, 29, 29), new Rectangle(0, 0, width, height))
            : watchArea ?? new Rectangle(0, 0, width, height);
        if (watchArea.HasValue) step = Math.Clamp(Math.Min(region.Width, region.Height) / 24, 1, 4);
        int samples = 0, changed = 0;
        int blockSize = center.HasValue ? 29 : 36;
        for (int top = region.Top; top < region.Bottom; top += blockSize)
        for (int left = region.Left; left < region.Right; left += blockSize)
        {
            int blockSamples = 0, blockChanged = 0;
            for (int y = top; y < Math.Min(top + blockSize, region.Bottom); y += step)
            for (int x = left; x < Math.Min(left + blockSize, region.Right); x += step)
            {
                int a = before[y * width + x], b = after[y * width + x];
                if (Math.Abs((a & 255) - (b & 255)) > 22 || Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)) > 22 ||
                    Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255)) > 22)
                    blockChanged++;
                blockSamples++;
            }
            if (blockChanged >= (center.HasValue ? 4 : 3) && blockChanged * 100 >= blockSamples * 12) return true;
            samples += blockSamples;
            changed += blockChanged;
        }
        return samples > 0 && changed >= Math.Min(4, samples) && changed * 100 >= samples * 2;
    }

    private static unsafe void ReadPixels(Bitmap image, int[] output)
    {
        var bits = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < image.Height; y++)
                new ReadOnlySpan<int>((byte*)bits.Scan0 + y * bits.Stride, image.Width).CopyTo(output.AsSpan(y * image.Width, image.Width));
        }
        finally { image.UnlockBits(bits); }
    }
}
