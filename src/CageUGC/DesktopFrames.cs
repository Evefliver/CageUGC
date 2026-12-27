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

    private sealed record Snapshot(string Id, long Timestamp, IntPtr Hwnd, int Pid, string Title, Rectangle Area,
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
        var previous = Find(after);
        if (after is not null && previous is null && requested is null)
            return Stale(null, "上一帧已过期，请传 window 重新开始观察。");
        var watch = Stopwatch.StartNew();
        int waitMs = Math.Clamp(Mcp.Num(args, "waitMs") ?? 0, 0, 20000);
        string? target = requested ?? previous?.Window;
        bool observed = false;
        int[] pixels = [];
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            DesktopProtection.Recheck.Value?.Invoke();
            try
            {
                using var grab = await WindowCapture.GrabAsync(target, CaptureWidth, stop, preferVisible: true);
                observed = true;
                int length = grab.Image.Width * grab.Image.Height;
                if (pixels.Length < length) pixels = new int[length];
                var probe = Read(grab, pixels);
                bool changed = previous is null || !SameView(previous, probe) || Different(previous.Pixels, probe.Pixels, probe.Width, probe.Height);
                if (changed)
                {
                    Register(probe);
                    string? image = null;
                    if (Mcp.Flag(args, "includeImage") != false)
                    {
                        using var bytes = new MemoryStream();
                        grab.Image.Save(bytes, ImageFormat.Jpeg);
                        image = Convert.ToBase64String(bytes.GetBuffer(), 0, (int)bytes.Length);
                    }
                    return ToolResult.From(new { ok = true, changed = true, frame = probe.Id, window = probe.Window, probe.Pid,
                        probe.Title, probe.Width, probe.Height, probe.Foreground, probe.Occluded, probe.Clipped,
                        bounds = new { x = probe.Area.X, y = probe.Area.Y, width = probe.Area.Width, height = probe.Area.Height },
                        grab.Backend, expiresInMs = (int)Lifetime.TotalMilliseconds, waitedMs = watch.ElapsedMilliseconds }, image);
                }
                target = probe.Window;
            }
            catch (CageException error) when (error.Code == "CG330" && watch.ElapsedMilliseconds < waitMs) { }
            if (watch.ElapsedMilliseconds >= waitMs)
            {
                if (!observed) throw new CageException("CG330", "等待期间未能捕获目标窗口。");
                return ToolResult.From(new { ok = true, changed = false, frame = previous?.Id, window = previous?.Window, waitedMs = watch.ElapsedMilliseconds });
            }
            await Task.Delay(Math.Clamp(waitMs - (int)watch.ElapsedMilliseconds, 1, 120), stop);
        }
    }

    internal static async Task<ToolResult> Act(JsonElement args, bool inputAllowed, CancellationToken stop)
    {
        Flows.RequireInput(inputAllowed);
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

        var frame = Find(Mcp.Str(args, "frame"));
        if (frame is null) return Stale(null, "画面已过期，或该帧已经执行过动作。");
        var plan = gesture ? InputGesture.Parse(action, args, frame.Area) : null;
        if (!frame.Foreground || frame.Occluded || frame.Clipped || !DesktopTools.IsForeground(frame.Window))
            return Stale(frame.Window, "该帧对应的窗口需要完整显示在前台。");
        await DesktopTools.WaitForInput(stop);
        WindowCapture.NativeGrab grab;
        try { grab = await WindowCapture.GrabAsync(frame.Window, CaptureWidth, stop, preferVisible: true); }
        catch (CageException error) when (error.Code == "CG330") { return Stale(frame.Window, error.Message); }
        using (grab)
        {
            var current = Read(grab, new int[grab.Image.Width * grab.Image.Height]);
            if (!SameView(frame, current)) return Stale(frame.Window, "窗口焦点、身份或位置已改变。");
            var image = new Rectangle(0, 0, frame.Width, frame.Height);
            var targets = gesture ? InputGesture.Parse(action, args, image) : null;
            Point? pixel = point is null ? targets?.Start : WindowCapture.MapPoint(image, point[0], point[1]);
            if (Different(frame.Pixels, current.Pixels, frame.Width, frame.Height, pixel))
                return Stale(frame.Window, pixel is null ? "窗口内容已改变。" : "鼠标目标附近的画面已改变。");
            if (targets?.End is { } end && Different(frame.Pixels, current.Pixels, frame.Width, frame.Height, end))
                return Stale(frame.Window, "拖动终点附近的画面已改变。");
            Point? screenPoint = point is null ? plan?.Start : WindowCapture.MapPoint(frame.Area, point[0], point[1]);
            // A cancelled drag may already have changed the UI. Never reuse its frame.
            lock (Gate)
                foreach (var id in Frames.Where(entry => entry.Value.Hwnd == frame.Hwnd).Select(entry => entry.Key).ToArray())
                    Frames.Remove(id);
            if (plan != null) await DesktopTools.Gesture(frame.Window, plan, stop, frame.Area);
            else await DesktopTools.FlowInput(frame.Window, action, value, screenPoint?.X, screenPoint?.Y, delta, stop, frame.Area);
            Store.Log("info", "CG332", $"按帧执行 {action} · 窗口 {frame.Window}");
            return ToolResult.From(new { ok = true, frame = frame.Id, window = frame.Window, action,
                sent = new { x = screenPoint?.X, y = screenPoint?.Y, toX = plan?.End?.X, toY = plan?.End?.Y },
                next = new { tool = "cage_desktop_watch", arguments = new { window = frame.Window } } });
        }
    }

    private static Snapshot Read(WindowCapture.NativeGrab grab, int[] pixels)
    {
        ReadPixels(grab.Image, pixels);
        return new(Guid.NewGuid().ToString("N"), Stopwatch.GetTimestamp(), grab.Hwnd, grab.Pid, grab.Title, grab.Area,
            grab.Foreground, grab.Occluded, grab.Area != grab.Frame, grab.Image.Width, grab.Image.Height, pixels);
    }

    private static bool SameView(Snapshot a, Snapshot b) => a.Hwnd == b.Hwnd && a.Pid == b.Pid && a.Title == b.Title &&
        a.Area == b.Area && a.Width == b.Width && a.Height == b.Height &&
        a.Foreground == b.Foreground && a.Occluded == b.Occluded && a.Clipped == b.Clipped;

    private static ToolResult Stale(string? window, string message) => ToolResult.From(new
    {
        ok = false, code = "CG332", message, recovery = new { tool = "cage_desktop_watch", arguments = new { window } }
    });

    private static Snapshot? Find(string? id)
    {
        if (id is null) return null;
        lock (Gate)
            return Frames.TryGetValue(id, out var frame) && Stopwatch.GetElapsedTime(frame.Timestamp) <= Lifetime ? frame : null;
    }

    private static void Register(Snapshot frame)
    {
        lock (Gate)
        {
            foreach (var id in Frames.Where(entry => Stopwatch.GetElapsedTime(entry.Value.Timestamp) > Lifetime).Select(entry => entry.Key).ToArray())
                Frames.Remove(id);
            if (Frames.Count >= Capacity) Frames.Remove(Frames.MinBy(entry => entry.Value.Timestamp).Key);
            Frames.Add(frame.Id, frame);
        }
    }

    internal static bool Different(int[] before, int[] after, int width, int height, Point? center = null)
    {
        int step = center.HasValue ? 2 : 4;
        var region = center is { } p
            ? Rectangle.Intersect(new Rectangle(p.X - 14, p.Y - 14, 29, 29), new Rectangle(0, 0, width, height))
            : new Rectangle(0, 0, width, height);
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
        return changed >= 4 && changed * 100 >= samples * 2;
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
