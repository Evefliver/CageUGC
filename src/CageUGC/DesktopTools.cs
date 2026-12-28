using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Forms = System.Windows.Forms;

namespace CageUGC;

internal static class DesktopTools
{
    internal sealed record Target(string Window, string Title, uint Pid, string Process, bool Foreground, bool Minimized, object? Bounds);
    internal sealed record Frame(string File, int X, int Y, int SourceWidth, int SourceHeight, int Width, int Height, long Milliseconds);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly VisionPace Pace = new();
    internal static int InputEpoch;
    // Only a validated batch owns the desktop continuously between these inputs.
    private static int InputSpacingMs => Flows.RequireExistingFocus.Value &&
        OperationTiming.Current.Value?.Pressure != true ? 16 : 35;
    private static long lastInput;
    internal static Func<bool>? LiveInputAllowed { get; set; }

    internal static (string Window, uint Pid, string Process) ForegroundTarget()
    {
        Sessions.RequireInteractive();
        IntPtr handle = GetForegroundWindow();
        if (handle == IntPtr.Zero || !WindowSession(handle, out uint pid))
            throw new CageException("CG302", "找不到分身前台窗口。");
        using var process = Process.GetProcessById((int)pid);
        return (handle.ToInt64().ToString("X"), pid, process.ProcessName);
    }

    internal static Target[] Windows(bool includeMinimized = false)
    {
        Sessions.RequireInteractive();
        IntPtr foreground = GetForegroundWindow();
        var result = new List<Target>();
        EnumWindows((window, _) =>
        {
            bool minimized = IsIconic(window);
            if (!IsWindowVisible(window) || minimized && !includeMinimized || result.Count >= 100) return true;
            var title = new StringBuilder(260);
            if (GetWindowText(window, title, title.Capacity) == 0 || !WindowSession(window, out uint pid)) return true;
            string name;
            try { using var process = Process.GetProcessById((int)pid); name = process.ProcessName; }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return true; }
            object? bounds = GetWindowRect(window, out var rect) ? RectPayload(rect) : null;
            result.Add(new(window.ToInt64().ToString("X"), title.ToString(), pid, name, window == foreground, minimized, bounds));
            return true;
        }, IntPtr.Zero);
        return result.OrderByDescending(target => target.Foreground).ToArray();
    }

    internal static async Task<object> SwitchWindow(string? target, CancellationToken stop)
    {
        DesktopProtection.Recheck.Value?.Invoke();
        Sessions.RequireInteractive();
        if (!long.TryParse(target, System.Globalization.NumberStyles.HexNumber, null, out long handle) || handle == 0 ||
            !IsWindowVisible(new IntPtr(handle)) || !WindowSession(new IntPtr(handle), out uint pid))
            throw new CageException("CG313", "目标窗口已退出或不属于当前分身。");
        var window = new IntPtr(handle);
        if (IsIconic(window)) _ = ShowWindowAsync(window, 9); // SW_RESTORE
        if (!WindowSession(window, out uint verify) || verify != pid)
            throw new CageException("CG313", "窗口身份已变化。请刷新窗口列表。");
        bool nativeAccepted = ActivateWindow(window);
        var watch = Stopwatch.StartNew();
        while (GetForegroundWindow() != window && watch.ElapsedMilliseconds < 180)
            await Task.Delay(25, stop).ConfigureAwait(false);
        return new { window = target, pid, switched = GetForegroundWindow() == window, nativeAccepted };
    }

    internal static bool SameForeground(string window, uint pid) =>
        long.TryParse(window, System.Globalization.NumberStyles.HexNumber, null, out long handle) &&
        handle != 0 && GetForegroundWindow() == new IntPtr(handle) &&
        WindowSession(new IntPtr(handle), out uint owner) && pid == owner;

    internal static bool IsForeground(string window) =>
        long.TryParse(window, System.Globalization.NumberStyles.HexNumber, null, out long handle) &&
        handle != 0 && GetForegroundWindow() == new IntPtr(handle) && WindowSession(new IntPtr(handle), out _);

    internal static async Task<object> FlowInput(string window, string action, string? value, int? x, int? y, int? delta,
        CancellationToken stop, Rectangle? expectedArea = null)
    {
        await WaitForInput(stop);
        if (DesktopProtection.Paused) throw new CageException("CG310", "分身保护正在暂停自动操作。");
        if (expectedArea is { } area && WindowCapture.InputArea(window) != area)
            throw new CageException("CG302", "目标窗口位置已变化，当前坐标已失效。");
        return Input(window, action, value, x, y, delta);
    }

    internal static async Task WaitForInput(CancellationToken stop)
    {
        // A Windows timer can wake before its requested deadline. Check the
        // same monotonic clock as Input before admitting the next event.
        stop.ThrowIfCancellationRequested();
        while (lastInput != 0)
        {
            double remaining = InputSpacingMs - Stopwatch.GetElapsedTime(lastInput).TotalMilliseconds;
            if (remaining <= 0) break;
            await Task.Delay((int)Math.Ceiling(remaining), stop).ConfigureAwait(false);
        }
    }

    private static bool ActivateWindow(IntPtr window)
    {
        IntPtr foreground = GetForegroundWindow();
        uint foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        uint targetThread = GetWindowThreadProcessId(window, out _);
        uint self = GetCurrentThreadId();
        bool attachedForeground = foregroundThread != 0 && foregroundThread != self && AttachThreadInput(self, foregroundThread, true);
        bool attachedTarget = targetThread != 0 && targetThread != self && AttachThreadInput(self, targetThread, true);
        try
        {
            _ = BringWindowToTop(window);
            bool accepted = SetForegroundWindow(window);
            SwitchToThisWindow(window, true);
            return accepted || GetForegroundWindow() == window;
        }
        finally
        {
            if (attachedTarget) AttachThreadInput(self, targetThread, false);
            if (attachedForeground) AttachThreadInput(self, foregroundThread, false);
        }
    }

    internal static object ScreenSize()
    {
        var bounds = Forms.Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
        return new { bounds.Width, bounds.Height };
    }

    internal static async Task<object> FitWindow(string? target, string? action, CancellationToken stop)
    {
        Sessions.RequireInteractive();
        string id = target ?? GetForegroundWindow().ToInt64().ToString("X");
        IntPtr window = RequireForeground(id);
        if (!GetWindowRect(window, out var before))
            throw new CageException("CG312", "找不到前台窗口范围。");
        var area = Forms.Screen.FromHandle(window).WorkingArea;
        if (action == "status") return new { window = id, bounds = RectPayload(before), area, clipped = !Contains(area, before) };
        if (action is not (null or "fit")) throw new CageException("CG113", "窗口布局支持 status 和 fit。");
        bool needsMove = !Contains(area, before);
        if (needsMove)
        {
            int width = Math.Min(area.Width, before.Right - before.Left), height = Math.Min(area.Height, before.Bottom - before.Top);
            if (width < 1 || height < 1) throw new CageException("CG312", "窗口或屏幕工作区大小无效。");
            int x = Math.Clamp(before.Left, area.Left, area.Right - width);
            int y = Math.Clamp(before.Top, area.Top, area.Bottom - height);
            if (!SetWindowPos(window, IntPtr.Zero, x, y, width, height, 0x4014)) // ASYNCWINDOWPOS | NOACTIVATE | NOZORDER
                throw new CageException("CG312", "Windows 没有接受此次窗口整理。");
            await Task.Delay(160, stop).ConfigureAwait(false);
        }
        if (!GetWindowRect(window, out var after)) throw new CageException("CG312", "目标窗口已关闭。");
        return new { window = id, before = RectPayload(before), bounds = RectPayload(after),
            area, changed = !before.Equals(after), clipped = !Contains(area, after) };
    }

    private static object RectPayload(Rect rect) => new { x = rect.Left, y = rect.Top,
        width = rect.Right - rect.Left, height = rect.Bottom - rect.Top };

    private static bool Contains(Rectangle area, Rect rect) => rect.Left >= area.Left && rect.Top >= area.Top &&
        rect.Right <= area.Right && rect.Bottom <= area.Bottom;

    internal static async Task<(Frame Frame, string Base64)> Capture(string? window, int cap, bool pressure,
        bool includeImage, bool keepFile, CancellationToken stop)
    {
        if (!await Gate.WaitAsync(0, stop)) throw new CageException("CG301", "正在处理上一次截图或识别。");
        try
        {
            await Pace.Begin(pressure, stop);
            return await Task.Run(() => Grab(window, cap, includeImage, keepFile), stop);
        }
        finally { Gate.Release(); }
    }

    internal static async Task<object> Recognize(string? window, Settings options, bool pressure, CancellationToken stop,
        double[]? region = null, int zoom = 0, bool contrast = false)
        => JsonSerializer.Deserialize<JsonElement>((await Ocr(window,options,pressure,stop,region,zoom,contrast,"auto",false)).Text);

    internal static async Task<ToolResult> Ocr(string? window,Settings options,bool pressure,CancellationToken stop,
        double[]? region,int zoom,bool contrast,string engine,bool includeImage)
    {
        if(engine is not ("auto" or "system" or "local")) throw new CageException("CG305","识别引擎支持 auto、system 或 local。");
        if(region!=null && (region.Length!=4 || region.Any(n=>!double.IsFinite(n)||n<0||n>1) ||
            region[2]<=0 || region[3]<=0 || region[0]+region[2]>1.000001 || region[1]+region[3]>1.000001))
            throw new CageException("CG305","region 必须落在完整窗口内。");
        if (!await Gate.WaitAsync(0,stop)) throw new CageException("CG301","正在处理上一次截图或识别。");
        try
        {
            await Pace.Begin(pressure || OperationTiming.Current.Value?.Pressure==true,stop);
            var watch=Stopwatch.StartNew();
            var bounds=window==null ? Forms.Screen.PrimaryScreen?.Bounds??throw new CageException("CG305","找不到分身主屏幕。")
                :WindowCapture.VisibleArea(window);
            var rect=region==null ? new Rectangle(Point.Empty,bounds.Size)
                :new FrameRegion(region[0],region[1],region[2],region[3]).Map(bounds.Width,bounds.Height);
            rect.Offset(bounds.Location);
            if(rect.Width<=0 || rect.Height<=0 || (long)rect.Width*rect.Height>36_000_000)
                throw new CageException("CG305","区域无效。");
            using var native=new Bitmap(rect.Width,rect.Height,PixelFormat.Format32bppRgb);
            using(new OperationTiming.Measurement(OperationTiming.Phase.Capture))
            {
                await Task.Run(()=>
                {
                    Sessions.RequireInteractive();
                    using var g=Graphics.FromImage(native);
                    g.CopyFromScreen(rect.Location,Point.Empty,rect.Size,CopyPixelOperation.SourceCopy);
                    Sessions.RequireInteractive();
                    if(window!=null && WindowCapture.VisibleArea(window)!=bounds)
                        throw new CageException("CG302","截图中途窗口位置或焦点变化。");
                },stop);
            }
            if(zoom==0)zoom=LocalOcr.AutoScale(new Rectangle(Point.Empty,native.Size));
            using var view=VisualText.Scale(native,new Rectangle(Point.Empty,native.Size),zoom,contrast,options.OcrWidth);
            Pace.Complete(view);
            var frame=new Frame("",rect.Left,rect.Top,rect.Width,rect.Height,view.Width,view.Height,watch.ElapsedMilliseconds);
            bool useLocal=engine=="local" || engine=="auto" && VisualText.PreferLocal(options.OcrLanguage);
            string? fallback=null;
            object? recognition=null;
            if(useLocal)
            {
                try
                {
                    var rows=await LocalOcr.Read(contrast?view:native,null,stop,contrast?1:zoom,96,true);
                    if(rows.Length>0 || engine=="local")
                        recognition=new { language="zh-CN",text=string.Join(Environment.NewLine,rows.Select(r=>r.Row.Text)),
                            words=rows.Select((r,n)=>new {text=r.Row.Text,line=n,x=r.Row.X*frame.Width,y=r.Row.Y*frame.Height,
                                width=r.Row.W*frame.Width,height=r.Row.H*frame.Height,r.Confidence}) };
                    else fallback="noText";
                }
                catch(CageException ex) when(engine=="auto" && ex.Code=="CG307"){fallback=ex.Code;}
            }
            if(recognition==null)
            {
                using var measured=new OperationTiming.Measurement(OperationTiming.Phase.Recognition);
                recognition=await OcrWorker.Read(VisualText.Encode(view,true),options.OcrLanguage,stop);
            }
            return ToolResult.From(new { frame,recognition,engine=useLocal && fallback==null?"local":"system",fallback,
                source=new{x=bounds.X,y=bounds.Y,bounds.Width,bounds.Height}, scale=frame.Width/(double)frame.SourceWidth },
                includeImage?VisualText.Preview(view):null);
        }
        finally { Gate.Release(); }
    }

    private static (Frame Frame, string Base64) Grab(string? window, int cap, bool includeImage, bool keepFile, double[]? region = null, int zoom = 1, bool contrast = false)
    {
        Sessions.RequireInteractive();
        using var measured = new OperationTiming.Measurement(OperationTiming.Phase.Capture);
        var timer = Stopwatch.StartNew();
        var screen = Forms.Screen.PrimaryScreen?.Bounds ?? throw new CageException("CG305", "找不到分身主屏幕。");
        var bounds = screen;
        IntPtr hwnd = IntPtr.Zero;
        if (window is not null)
        {
            hwnd = RequireForeground(window);
            if (!GetWindowRect(hwnd, out var rect)) throw new CageException("CG302", "无法取得窗口位置。");
            bounds = Rectangle.Intersect(screen, Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
        }
        if (region is { Length: 4 })
        {
            if (region.Any(v => double.IsNaN(v) || v < 0 || v > 1) || region[2] <= 0 || region[3] <= 0 ||
                region[0] + region[2] > 1.0001 || region[1] + region[3] > 1.0001)
                throw new CageException("CG305", "OCR region 必须是相对坐标 [x,y,w,h] (0..1)。");
            bounds = Rectangle.Intersect(bounds, new Rectangle(bounds.X + (int)Math.Floor(bounds.Width * region[0]),
                bounds.Y + (int)Math.Floor(bounds.Height * region[1]),
                Math.Max(1, (int)Math.Ceiling(bounds.Width * region[2])), Math.Max(1, (int)Math.Ceiling(bounds.Height * region[3]))));
        }
        if (bounds.Width <= 0 || bounds.Height <= 0 || (long)bounds.Width * bounds.Height > 36_000_000)
            throw new CageException("CG305", "截图区域为空或像素过多。");
        int width = Math.Min(cap, bounds.Width);
        int height = Math.Max(1, (int)Math.Round((double)bounds.Height * width / bounds.Width));
        if (height > cap)
        {
            width = Math.Max(1, width * cap / height);
            height = cap;
        }
        using var frame = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(frame))
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
        Sessions.RequireInteractive();
        if (hwnd != IntPtr.Zero && GetForegroundWindow() != hwnd)
            throw new CageException("CG302", "截图中途窗口焦点已变化。");
        bool enhance = zoom > 1 || contrast;
        using var scaled = enhance ? VisualText.Scale(frame,new Rectangle(Point.Empty,frame.Size),zoom,contrast,cap)
            : new Bitmap(width, height, PixelFormat.Format24bppRgb);
        width = scaled.Width;
        height = scaled.Height;
        if (!enhance)
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            graphics.DrawImage(frame, 0, 0, width, height);
        }
        using var memory = new MemoryStream();
        scaled.Save(memory, enhance ? ImageFormat.Png : ImageFormat.Jpeg);
        Pace.Complete(scaled);
        string filename = "";
        if (keepFile || !includeImage)
        {
            string folder = Path.Combine(Store.Root, keepFile ? "Captures" : "Scratch");
            Directory.CreateDirectory(folder);
            var files = new DirectoryInfo(folder).EnumerateFiles("cage-*.jpg").OrderByDescending(file => file.LastWriteTimeUtc);
            foreach (var stale in files.Skip(keepFile ? 29 : 4))
                try { stale.Delete(); } catch (IOException) { }
            filename = Path.Combine(folder, $"cage-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jpg");
            File.WriteAllBytes(filename, memory.ToArray());
        }
        return (new(filename, bounds.X, bounds.Y, bounds.Width, bounds.Height, width, height, timer.ElapsedMilliseconds),
            includeImage ? Convert.ToBase64String(memory.GetBuffer(), 0, (int)memory.Length) : "");
    }

    internal static bool WindowSession(IntPtr window, out uint pid)
    {
        _ = GetWindowThreadProcessId(window, out pid);
        return pid != 0 && ProcessIdToSessionId(pid, out uint session) && session == Sessions.Current;
    }

    private static IntPtr RequireForeground(string window)
    {
        Sessions.RequireInteractive();
        if (!long.TryParse(window, System.Globalization.NumberStyles.HexNumber, null, out long handle) ||
            handle == 0 || (IntPtr)handle != GetForegroundWindow() || !WindowSession((IntPtr)handle, out _))
            throw new CageException("CG302", "目标窗口已变化，或当前没有焦点。请在分身内切到目标并刷新窗口清单。");
        return (IntPtr)handle;
    }

    private static IntPtr CheckInput(string window)
    {
        DesktopProtection.Recheck.Value?.Invoke();
        if (LiveInputAllowed?.Invoke() == false) throw new CageException("CG309", "分身工作台的 MCP 键鼠权限已关闭。");
        if (DesktopProtection.Paused) throw new CageException("CG310", "分身保护正在暂停自动操作。");
        return RequireForeground(window);
    }

    private static InputEvent Pointer(IntPtr hwnd, Point p)
    {
        var screen = Forms.SystemInformation.VirtualScreen;
        if (!screen.Contains(p) || GetAncestor(WindowFromPoint(new(p.X, p.Y)), 2) != hwnd)
            throw new CageException("CG303", "输入位置不在当前目标窗口可见区域。");
        int dx = (int)Math.Round((p.X - screen.Left) * 65535d / Math.Max(1, screen.Width - 1));
        int dy = (int)Math.Round((p.Y - screen.Top) * 65535d / Math.Max(1, screen.Height - 1));
        return new() { Data = new() { Mouse = new() { X = dx, Y = dy, Flags = 0xC001 } } };
    }

    internal static async Task<object> Gesture(string window, InputGesture gesture, CancellationToken stop, Rectangle? expectedArea = null)
    {
        using var measured = new OperationTiming.Measurement(OperationTiming.Phase.Input);
        await WaitForInput(stop);
        IntPtr hwnd = CheckInput(window);
        if ((gesture.Start != null || gesture.Relative != null || LiveDrive.Current.Value != null) && (IsDown(Forms.Keys.LButton) || IsDown(Forms.Keys.RButton) || IsDown(Forms.Keys.MButton)))
            throw new CageException("CG304", "鼠标键已按下，无法安全移动到起点。");
        static bool IsDown(Forms.Keys key) => (GetAsyncKeyState(KeyboardKeys.VirtualKey(key)) & 0x8000) != 0;
        if (gesture.KeysToHold.Any(IsDown) || gesture.Pulses.Any(p => p.Keys.Any(IsDown)))
            throw new CageException("CG304", "手势所需的按键已处于按下状态，请先释放。");
        static void Send(InputEvent item)
        {
            if (SendInput(1, [item], Marshal.SizeOf<InputEvent>()) != 1)
                throw new CageException("CG306", $"Windows 拒绝键鼠事件（{Marshal.GetLastPInvokeError()}）。请核对按键状态和窗口权限。");
            if (OperationTiming.Current.Value is { } timing) timing.StepDispatched = true;
        }
        void Verify(Point? point)
        {
            CheckInput(window);
            if (expectedArea is { } area && WindowCapture.InputArea(window) != area)
                throw new CageException("CG302", "目标窗口位置已变化，手势已中断。");
            if (point is { } p) _ = Pointer(hwnd, p);
            if (gesture.Relative != null && (!GetCursorPos(out var cursor) || GetAncestor(WindowFromPoint(cursor), 2) != hwnd))
                throw new CageException("CG303", "相对移动时指针不在目标窗口内。");
        }
        static void SetKey(Forms.Keys key, bool down)
        {
            if (down && IsDown(key))
                throw new CageException("CG304", $"按键 {key} 已处于按下状态，请先释放。");
            uint mouse = key switch
            {
                Forms.Keys.LButton => 2u,
                Forms.Keys.RButton => 8u,
                Forms.Keys.MButton => 32u,
                _ => 0u
            };
            if (mouse == 0) Send(PhysicalKey(key, down));
            else Send(new() { Data = new() { Mouse = new() { Flags = down ? mouse : mouse << 1 } } });
        }
        void Relative(Point d)
        {
            if (!GetCursorPos(out var cursor) || GetAncestor(WindowFromPoint(cursor), 2) != hwnd)
                throw new CageException("CG303", "相对移动时指针不在目标窗口内。");
            Send(new() { Data = new() { Mouse = new() { X = d.X, Y = d.Y, Flags = 1 } } });
        }
        try { return await gesture.Run(window, Verify, p => Send(Pointer(hwnd, p)), SetKey, stop, Relative); }
        finally { lastInput = Stopwatch.GetTimestamp(); }
    }

    internal static object Input(string window, string action, string? value, int? x, int? y, int? delta)
    {
        using var measured = new OperationTiming.Measurement(OperationTiming.Phase.Input);
        IntPtr hwnd = CheckInput(window);
        if (lastInput != 0 && Stopwatch.GetElapsedTime(lastInput).TotalMilliseconds < InputSpacingMs)
            throw new CageException("CG301", "输入请求过密。");
        List<InputEvent> events = [];
        switch (action)
        {
            case "click" or "rightclick" or "move" or "scroll":
                if (x is null || y is null) throw new CageException("CG303", "鼠标动作需要 x 和 y。");
                events.Add(Pointer(hwnd, new(x.Value, y.Value)));
                if (action == "click")
                {
                    events.Add(new() { Data = new() { Mouse = new() { Flags = 2 } } });
                    events.Add(new() { Data = new() { Mouse = new() { Flags = 4 } } });
                }
                if (action == "rightclick")
                {
                    events.Add(new() { Data = new() { Mouse = new() { Flags = 8 } } });
                    events.Add(new() { Data = new() { Mouse = new() { Flags = 16 } } });
                }
                if (action == "scroll")
                {
                    if (delta is null or 0 or < -1200 or > 1200)
                        throw new CageException("CG304", "滚轮 delta 需在 -1200 至 1200 之间，且不为 0。");
                    events.Add(new() { Data = new() { Mouse = new() { Flags = 0x0800, Data = unchecked((uint)delta.Value) } } });
                }
                break;
            case "text" when value is { Length: > 0 and <= 256 } && value.All(c => !char.IsControl(c)):
                foreach (char character in value)
                {
                    events.Add(Key(0, character, 4));
                    events.Add(Key(0, character, 6));
                }
                break;
            case "key" when value is not null:
                var chord = ParseChord(value);
                foreach (var button in chord) events.Add(PhysicalKey(button, true));
                foreach (var button in chord.Reverse()) events.Add(PhysicalKey(button, false));
                break;
            case "keydown" or "keyup" when value is not null:
                var held = ParseChord(value);
                if (held.Length != 1) throw new CageException("CG304", "keydown/keyup 需单个键。");
                events.Add(PhysicalKey(held[0], action == "keydown"));
                break;
            default: throw new CageException("CG304", "输入参数无效。");
        }
        RequireForeground(window);
        if (action is "click" or "rightclick" or "move" or "scroll" && GetAncestor(WindowFromPoint(new(x!.Value, y!.Value)), 2) != hwnd)
            throw new CageException("CG303", "目标已移出点击区域。");
        lastInput = Stopwatch.GetTimestamp();
        int size = Marshal.SizeOf<InputEvent>();
        var inputs = events.ToArray();
        uint sent = SendInput((uint)inputs.Length, inputs, size);
        if (sent != inputs.Length)
        {
            int error = Marshal.GetLastPInvokeError();
            // Release all keys still held after a partial chord, and the pending button/character release.
            if (sent > 0)
            {
                var releases = action == "key"
                    ? inputs.Skip(Math.Max((int)sent, inputs.Length - Math.Min((int)sent, inputs.Length / 2))).ToArray()
                    : IsRelease(inputs[sent]) ? [inputs[sent]] : [];
                if (releases.Length > 0) _ = SendInput((uint)releases.Length, releases, size);
            }
            throw new CageException("CG306", $"Windows 仅接受 {sent}/{events.Count} 个输入事件（{error}）。请检查窗口权限。");
        }
        return new { window, action, sent };
    }

    internal static Forms.Keys[] ParseChord(string value) => KeyboardKeys.Parse(value);

    private static InputEvent PhysicalKey(Forms.Keys key, bool down)
    {
        uint flags = KeyboardKeys.Extended(key) | (down ? 0u : 2u);
        // Right Shift uses its own scan code, not an E0 prefix.
        if (key is Forms.Keys.LShiftKey or Forms.Keys.RShiftKey)
            return Key(0, (ushort)(key == Forms.Keys.RShiftKey ? 0x36 : 0x2A), flags | 8u);
        ushort vk = KeyboardKeys.VirtualKey(key);
        ushort scan = (ushort)(MapVirtualKeyW(vk, 4) & 0xff); // MAPVK_VK_TO_VSC_EX; E0 is represented by flags.
        return Key(vk, scan, flags);
    }

    private static bool IsRelease(InputEvent item) =>
        item.Type == 1 ? (item.Data.Keyboard.Flags & 2) != 0 : item.Data.Mouse.Flags is 4 or 16 or 64;

    private static InputEvent Key(ushort vk, ushort scan, uint flags) =>
        new() { Type = 1, Data = new() { Keyboard = new() { Key = vk, Scan = scan, Flags = flags } } };

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] private struct InputEvent { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)] private struct InputData
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput
    { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardInput
    { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
    private delegate bool EnumWindow(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, IntPtr state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr window, bool altTab);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint mapType);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, InputEvent[] events, int size);
}
