using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using Forms = System.Windows.Forms;

namespace CageUGC;

// Window capture ported from BetterUGC's QxWindowCapture.cpp (Windows.Graphics.Capture) with
// its WM_PRINT/desktop fallbacks, obstruction sampling and image-content guard.
internal static class WindowCapture
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private const int DwmwaExtendedFrameBounds = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    internal static async Task<object> View(string? window)
    {
        if (!await Gate.WaitAsync(0)) throw new CageException("CG330", "还有窗口捕获正在进行，请稍后再看窗口信息。");
        try { return await Task.Run(() => ViewCore(window)); }
        finally { Gate.Release(); }
    }

    internal static object ViewCore(string? window)
    {
        Sessions.RequireInteractive();
        IntPtr hwnd = ResolveWindow(window);
        (Rectangle frame, Rectangle area, Rectangle client, bool foreground, bool occluded) = Geometry(hwnd);
        return new
        {
            window = Hex(hwnd), title = Title(hwnd), pid = Pid(hwnd), process = ProcessName(Pid(hwnd)),
            foreground, minimized = IsIconic(hwnd),
            frame = RectView(frame), area = RectView(area), client = RectView(client),
            occluded, display=GameDisplay.Diagnostic(client,frame), captureBackend = "windows-graphics-capture"
        };
    }

    internal static async Task<(object Data, string Base64)> Capture(string? window, int cap, bool includeImage, bool save, CancellationToken stop)
    {
        if (await Gate.WaitAsync(0, stop) == false) throw new CageException("CG330", "还有窗口捕获正在进行，请稍后再试。");
        try { return await Task.Run(() => CaptureCore(window, cap, includeImage, save), stop); }
        finally { Gate.Release(); }
    }

    internal sealed class NativeGrab : IDisposable
    {
        public Bitmap Image = null!;
        public Rectangle Frame, Area, Client;
        public bool Foreground, Occluded;
        public string Backend = "";
        public IntPtr Hwnd;
        public string Title = "", Process = "";
        public int Pid;
        public long SampleTimestamp;
        public Bitmap? Detail;
        public void Dispose() { Image?.Dispose(); Detail?.Dispose(); }
    }

    // Shared native grab for window capture and anchored page recognition. Caller does not hold Gate.
    internal static async Task<NativeGrab> GrabAsync(string? windowSpec, int cap, CancellationToken stop, bool preferVisible = false, bool detail = false, CaptureBurst? stream=null)
    {
        if (!await Gate.WaitAsync(220, stop)) throw new CageException("CG330", "还有窗口捕获正在进行，请稍后再试。");
        try { return await Task.Run(() => GrabNativeCore(windowSpec, cap, preferVisible, detail,stream), stop); }
        finally { Gate.Release(); }
    }

    internal static Rectangle VisibleArea(string window)
    {
        Sessions.RequireInteractive();
        var view = Geometry(ResolveWindow(window));
        if (!view.Foreground || view.Occluded || view.Frame != view.Area)
            throw new CageException("CG332", "操作目标需要完整显示在前台。");
        return view.Area;
    }

    internal static Rectangle InputArea(string window)
    {
        IntPtr hwnd = ResolveWindow(window);
        Rectangle area = Rectangle.Intersect(FrameBounds(hwnd), Forms.SystemInformation.VirtualScreen);
        if (area.IsEmpty || GetForegroundWindow() != hwnd)
            throw new CageException("CG302", "无法定位目标窗口的前台可见区域。");
        return area;
    }

    internal static Point MapPoint(Rectangle area, double x, double y) => new(
        area.Left + Math.Clamp((int)Math.Round(x * area.Width), 0, area.Width - 1),
        area.Top + Math.Clamp((int)Math.Round(y * area.Height), 0, area.Height - 1));

    private static NativeGrab GrabNativeCore(string? windowSpec, int cap, bool preferVisible = false, bool detail = false, CaptureBurst? stream=null)
    {
        using var measured = new OperationTiming.Measurement(OperationTiming.Phase.Capture);
        Sessions.RequireInteractive();
        IntPtr hwnd = ResolveWindow(windowSpec);
        (Rectangle frame, Rectangle area, Rectangle client, bool foreground, bool occluded) = Geometry(hwnd);
        if (area.Width <= 0 || area.Height <= 0 || (long)area.Width * area.Height > 36_000_000)
            throw new CageException("CG330", "窗口捕获区域为空或像素过多。");
        int width = Math.Min(Math.Clamp(cap, 320, 3840), area.Width);
        int height = Math.Max(1, (int)Math.Round((double)area.Height * width / area.Width));
        if (height > cap) { width = Math.Max(1, width * cap / height); height = cap; }

        stream?.Check(hwnd,Pid(hwnd),frame,foreground && !occluded && area==frame);
        long stamp=0;
        var native = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
        string backend = "";
        try
        {
            if(stream!=null && stream.TryRead(native,out stamp))
            {
                if(!HasImageContent(native,client,area))stamp=0;
                else {backend="graphics-live";stream.GraphicsFrames++;}
            }
            if (backend.Length==0 && preferVisible && foreground && !occluded && area == frame &&
                TryDesktop(area, native) && HasImageContent(native, client, area) &&
                GetForegroundWindow() == hwnd && FrameBounds(hwnd) == frame)
                backend = "desktop";
            if (backend.Length == 0 && TryWgc(hwnd, area, native) && HasImageContent(native, client, area)) backend = "windows-graphics-capture";
            if (backend.Length == 0 && !occluded && TryDesktop(area, native) && HasImageContent(native, client, area)) backend = "desktop";
            if (backend.Length == 0 && TryPrintWindow(hwnd, area, native) && HasImageContent(native, client, area)) backend = "wm-print";
            if (backend.Length == 0)
                throw new CageException("CG330", "窗口捕获没有拿到有效画面。窗口可能已最小化、被遮挡，或该应用禁止捕获；可尝试置前窗口后 cage_screenshot。");
            if(stream!=null)
            {
                stream.Check(hwnd,Pid(hwnd),FrameBounds(hwnd),GetForegroundWindow()==hwnd);
                if(stamp==0)stream.DesktopFrames++;
            }
            Bitmap output;
            if (width == area.Width && height == area.Height) output = native;
            else
            {
                output = new Bitmap(width, height, PixelFormat.Format32bppRgb);
                try{ FrameReducer.Draw(native,new Rectangle(Point.Empty,native.Size),output,new Rectangle(Point.Empty,output.Size)); }
                catch { output.Dispose();throw; }
                if(!detail) native.Dispose();
            }
            return new NativeGrab { Image = output, SampleTimestamp=stamp, Detail = detail && output!=native ? native : null, Frame = frame, Area = area, Client = client, Foreground = foreground,
                Occluded = occluded, Backend = backend, Hwnd = hwnd, Title = Title(hwnd), Pid = Pid(hwnd), Process = ProcessName(Pid(hwnd)) };
        }
        catch { native.Dispose(); throw; }
    }

    private static (object Data, string Base64) CaptureCore(string? window, int cap, bool includeImage, bool save)
    {
        Sessions.RequireInteractive();
        var timer = Stopwatch.StartNew();
        using var grab = GrabNativeCore(window, cap);
        var area = grab.Area;
        int width = grab.Image.Width, height = grab.Image.Height;
        using var memory = new MemoryStream();
        grab.Image.Save(memory, ImageFormat.Jpeg);
        string filename = "";
        if (save || !includeImage)
        {
            string folder = Path.Combine(Store.Root, save ? "Captures" : "Scratch");
            Directory.CreateDirectory(folder);
            var files = new DirectoryInfo(folder).EnumerateFiles("cage-*.jpg").OrderByDescending(file => file.LastWriteTimeUtc);
            foreach (var stale in files.Skip(save ? 29 : 4)) try { stale.Delete(); } catch (IOException) { }
            filename = Path.Combine(folder, $"cage-window-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jpg");
            File.WriteAllBytes(filename, memory.ToArray());
        }
        var result = new
        {
            file = filename, x = area.X, y = area.Y, sourceWidth = area.Width, sourceHeight = area.Height,
            width, height, milliseconds = timer.ElapsedMilliseconds,
            window = Hex(grab.Hwnd), title = grab.Title, pid = grab.Pid, process = grab.Process,
            foreground = grab.Foreground, occluded = grab.Occluded, backend = grab.Backend,
            frame = RectView(grab.Frame), client = RectView(grab.Client)
        };
        return (result, includeImage ? Convert.ToBase64String(memory.GetBuffer(), 0, (int)memory.Length) : "");
    }

    private static IntPtr ResolveWindow(string? spec)
    {
        string text = (spec ?? "").Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (text.Length == 0) text = Hex(GetForegroundWindow());
        if (!long.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out long raw) || raw == 0 ||
            !IsWindow(new IntPtr(raw)) || !IsWindowVisible(new IntPtr(raw)) || IsIconic(new IntPtr(raw)) ||
            !DesktopTools.WindowSession(new IntPtr(raw), out _))
            throw new CageException("CG330", "窗口标识无效、已最小化或不属于当前分身。请用 cage_windows 重新获取可见窗口。");
        return new IntPtr(raw);
    }

    private static Rectangle FrameBounds(IntPtr hwnd) =>
        DwmGetWindowAttribute(hwnd, DwmwaExtendedFrameBounds, out NativeRect dwm, Marshal.SizeOf<NativeRect>()) == 0 &&
            dwm.Right > dwm.Left && dwm.Bottom > dwm.Top
            ? Rectangle.FromLTRB(dwm.Left, dwm.Top, dwm.Right, dwm.Bottom)
            : (GetWindowRect(hwnd, out NativeRect native) ? Rectangle.FromLTRB(native.Left, native.Top, native.Right, native.Bottom) : Rectangle.Empty);

    private static (Rectangle Frame, Rectangle Area, Rectangle Client, bool Foreground, bool Occluded) Geometry(IntPtr hwnd)
    {
        Rectangle frame = FrameBounds(hwnd);
        var virtualScreen = Forms.SystemInformation.VirtualScreen;
        Rectangle area = Rectangle.Intersect(frame, virtualScreen);
        Rectangle client = Rectangle.Empty;
        if (GetClientRect(hwnd, out NativeRect cr))
        {
            var origin = new NativePoint();
            if (ClientToScreen(hwnd, ref origin))
                client = new Rectangle(origin.X, origin.Y, cr.Right - cr.Left, cr.Bottom - cr.Top);
        }
        bool foreground = GetForegroundWindow() == hwnd;
        bool occluded = IsObstructed(area, hwnd, Pid(hwnd));
        return (frame, area, client, foreground, occluded);
    }

    private static bool IsObstructed(Rectangle area, IntPtr hwnd, int pid)
    {
        if (area.Width <= 0 || area.Height <= 0) return true;
        for (int y = 1; y <= 11; y++)
        for (int x = 1; x <= 17; x++)
        {
            var point = new NativePoint { X = area.Left + area.Width * x / 18, Y = area.Top + area.Height * y / 12 };
            IntPtr hit = WindowFromPoint(point);
            if (hit == IntPtr.Zero) continue;
            IntPtr root = GetAncestor(hit, 2); // GA_ROOT
            if (root == hwnd) continue;
            _ = GetWindowThreadProcessId(root, out uint rootPid);
            if (rootPid != pid) return true;
        }
        return false;
    }

    // Release cached textures after a burst, including when the target was closed.
    private static readonly Timer GpuIdle = new(_ =>
    {
        try { ReleaseCaptureResources(); }
        catch (EntryPointNotFoundException) { } // Older development DLL.
    });

    [DllImport("QxWindowCapture.dll", ExactSpelling = true)]
    private static extern void ReleaseCaptureResources();

    private static bool TryWgc(IntPtr hwnd, Rectangle area, Bitmap destination)
    {
        var bits = destination.LockBits(new Rectangle(0, 0, destination.Width, destination.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            bool captured = CaptureEditorWindow(hwnd, area.Left, area.Top, destination.Width, destination.Height, bits.Scan0, bits.Stride) == 0;
            GpuIdle.Change(15000, Timeout.Infinite);
            return captured;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
        finally { destination.UnlockBits(bits); }
    }

    private static bool TryDesktop(Rectangle area, Bitmap destination)
    {
        try
        {
            using var graphics = Graphics.FromImage(destination);
            graphics.CopyFromScreen(area.Left, area.Top, 0, 0, destination.Size, CopyPixelOperation.SourceCopy);
            return true;
        }
        catch (Exception error) when (error is ExternalException or Win32Exception) { return false; }
    }

    private static bool TryPrintWindow(IntPtr hwnd, Rectangle area, Bitmap destination)
    {
        if (!GetWindowRect(hwnd, out NativeRect outer) || outer.Right <= outer.Left || outer.Bottom <= outer.Top) return false;
        using var surface = new Bitmap(outer.Right - outer.Left, outer.Bottom - outer.Top, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(surface))
        {
            IntPtr hdc = graphics.GetHdc();
            try
            {
                if (SendMessageTimeout(hwnd, 0x0317, hdc, new IntPtr(0x1f), 0x03, 400, out _) == IntPtr.Zero) return false;
            }
            finally { graphics.ReleaseHdc(hdc); }
        }
        using var destinationGraphics = Graphics.FromImage(destination);
        destinationGraphics.DrawImage(surface, new Rectangle(0, 0, destination.Width, destination.Height),
            new Rectangle(area.Left - outer.Left, area.Top - outer.Top, area.Width, area.Height), GraphicsUnit.Pixel);
        return true;
    }

    private static bool HasImageContent(Bitmap image, Rectangle client, Rectangle origin)
    {
        Rectangle box = client.IsEmpty ? new Rectangle(0, 0, image.Width, image.Height) : client;
        box.Intersect(origin); box.Offset(-origin.X, -origin.Y); box.Intersect(new Rectangle(0, 0, image.Width, image.Height));
        if (box.Width < 2 || box.Height < 2) return false;
        int Luma(int x, int y) { var c = image.GetPixel(x, y); return (c.R * 3 + c.G * 6 + c.B) / 10; }
        int min = 255, max = 0;
        for (int y = 1; y <= 11; y++)
        for (int x = 1; x <= 17; x++)
        {
            int luma = Luma(box.Left + box.Width * x / 18, box.Top + box.Height * y / 12);
            min = Math.Min(min, luma); max = Math.Max(max, luma);
        }
        if (max - min >= 9) return true;
        int xStep = Math.Max(2, box.Width / 240), yStep = Math.Max(2, box.Height / 160), rows = 0;
        for (int y = box.Top + yStep; y < box.Top + box.Height / 3; y += yStep)
        {
            int distinct = 0;
            for (int x = box.Left + xStep; x < box.Left + box.Width / 2; x += xStep)
                if ((Luma(x, y) > max + 16 || Luma(x, y) < min - 16) && ++distinct >= 3) break;
            if (distinct >= 3 && ++rows >= 4) return true;
        }
        return false;
    }

    private static object RectView(Rectangle r) => new { x = r.X, y = r.Y, width = r.Width, height = r.Height };
    private static string Hex(IntPtr hwnd) => hwnd.ToInt64().ToString("X");
    private static string Title(IntPtr hwnd) { var text = new StringBuilder(512); _ = GetWindowText(hwnd, text, text.Capacity); return text.ToString(); }
    private static int Pid(IntPtr hwnd) { _ = GetWindowThreadProcessId(hwnd, out uint pid); return unchecked((int)pid); }
    private static string ProcessName(int pid) { try { using var process = Process.GetProcessById(pid); return process.ProcessName; } catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return ""; } }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out NativeRect rect, int size);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint milliseconds, out IntPtr result);
    [DllImport("QxWindowCapture.dll", ExactSpelling = true)]
    private static extern int CaptureEditorWindow(IntPtr hwnd, int x, int y, int width, int height, IntPtr pixels, int stride);
}
