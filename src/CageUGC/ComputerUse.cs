using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;

namespace CageUGC;

// Skylark-style fast path: UI Automation controls are addressed by refs, every snapshot has a
// revision, actions are checked against the live element before they run, and verification uses
// local UIA state instead of another screenshot + model round trip.
internal static partial class ComputerUse
{
    private const int NodeLimit = 170;
    private const int RawLimit = 1400;
    private static readonly object Sync = new();
    private static readonly Dictionary<long, Snapshot> Snapshots = [];
    private static readonly Queue<long> SnapshotOrder = new();
    private static long nextRev;
    private static Snapshot? latest;

    private static readonly AutomationProperty[] CachedProperties =
    [
        AutomationElement.NameProperty, AutomationElement.ControlTypeProperty, AutomationElement.AutomationIdProperty,
        AutomationElement.IsPasswordProperty, AutomationElement.IsKeyboardFocusableProperty,
        AutomationElement.IsEnabledProperty, AutomationElement.IsOffscreenProperty,
        AutomationElement.BoundingRectangleProperty, AutomationElement.HasKeyboardFocusProperty
    ];

    private sealed class Node
    {
        public string Ref = "";
        public AutomationElement Element = null!;
        public string Role = "";
        public string Name = "";
        public string AutomationId = "";
        public string? Value;
        public string[] Actions = [];
        public bool Enabled = true;
        public bool Focused;
        public bool Focusable,Protected;
        public bool Offscreen;
        public void SetState(string value) => State = value;
        public string? State;
        public double X, Y, W, H;
    }

    private sealed class Snapshot
    {
        public string? Owner=OperationTiming.Current.Value?.ActorInstance;
        public long Rev;
        public IntPtr Hwnd;
        public string WindowHex = "";
        public string Title = "";
        public string ProcessName = "";
        public int Pid;
        public bool Foreground;
        public IntPtr ForegroundHwnd;
        public bool Truncated;
        public Node[] Nodes = [];
        public double TookMs;
        public int Signature;
    }

    internal static JsonElement? NamedClick(string window, string target, string? role)
    {
        lock (Sync)
        {
            var snapshot = SnapshotByName(window, target, role);
            if (!snapshot.Nodes.Any(n => n.Name.Equals(target, StringComparison.OrdinalIgnoreCase)
                && (role == null || n.Role.Equals(role, StringComparison.OrdinalIgnoreCase)))) return null;
            var node = FindNode(snapshot, null, target, role);
            string action = node.Actions.Contains("invoke") ? "invoke" : "click";
            return JsonSerializer.SerializeToElement(new { action = "ui", ui = new
                { action, rev = snapshot.Rev, @ref = node.Ref, name = node.Name, role = node.Role } });
        }
    }

    internal static object? AccessibleView(string window,string scope="all")
    {
        lock (Sync)
        {
            var state = CaptureLocked(window);
            return state.Nodes.Any(n => !n.Offscreen && n.Actions.Length > 0 && n.Role != "Window")
                ? View(state,scope) : null;
        }
    }

    internal static object Handle(JsonElement args, bool inputAllowed, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        string action = (Mcp.Str(args, "action") ?? "observe").Trim().ToLowerInvariant();
        string scope=Scope(args);
        if(action=="diff")return Diff(Mcp.Str(args,"window"),Mcp.Num(args,"rev"),scope);
        if (action is "observe" or "snapshot")
        {
            lock (Sync) return View(CaptureLocked(Mcp.Str(args, "window")),scope);
        }
        if (action == "wait") return Wait(args, stop);
        if (!inputAllowed || DesktopTools.LiveInputAllowed?.Invoke() == false)
            throw new CageException("CG309", "cage_ui 控件操作需工作台授予 MCP 键鼠权限。只读时可用 observe、diff 或 wait。");
        if (DesktopProtection.Paused) throw new CageException("CG310", "分身保护正在暂停自动操作。");
        DesktopProtection.Recheck.Value?.Invoke();
        return Act(args, action);
    }

    private static CageException Stale(string detail) =>
        new("CG321", $"界面状态已变化：{detail}。请重新 cage_ui action=observe。");

    private static IntPtr ResolveWindow(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec))
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) throw new CageException("CG320", "当前没有可读取的前台窗口。");
            if (WindowTitle(foreground).Length == 0 && latest is { } last && IsWindow(last.Hwnd) && last.Title.Length > 0)
                return last.Hwnd;
            return foreground;
        }
        string text = spec.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (!long.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long raw) ||
            raw == 0 || !IsWindow(new IntPtr(raw)) || !IsWindowVisible(new IntPtr(raw)) ||
            !DesktopTools.WindowSession(new IntPtr(raw), out _))
            throw new CageException("CG302", "窗口标识无效，或不属于当前分身会话。请用 cage_windows 重新获取。");
        return new IntPtr(raw);
    }

    private static string WindowHex(IntPtr hwnd) => hwnd.ToInt64().ToString("X");

    private static string WindowTitle(IntPtr hwnd)
    {
        var text = new StringBuilder(512);
        _ = GetWindowText(hwnd, text, text.Capacity);
        return text.ToString();
    }

    private static string ProcessName(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return process.ProcessName; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return ""; }
    }

    private static Snapshot CaptureLocked(string? windowSpec)
    {
        using var measured = new OperationTiming.Measurement(OperationTiming.Phase.Recognition);
        var timer = Stopwatch.StartNew();
        IntPtr hwnd = ResolveWindow(windowSpec);
        _ = GetWindowThreadProcessId(hwnd, out uint rawPid);
        int pid = unchecked((int)rawPid);
        var snapshot = new Snapshot
        {
            Rev = ++nextRev,
            Hwnd = hwnd,
            WindowHex = WindowHex(hwnd),
            Title = WindowTitle(hwnd),
            Pid = pid,
            ProcessName = ProcessName(pid),
            Foreground = hwnd == GetForegroundWindow(),
            ForegroundHwnd = GetForegroundWindow()
        };
        snapshot.Nodes = ReadNodes(hwnd, out bool truncated);
        snapshot.Truncated = truncated;
        snapshot.Signature = ComputeSignature(snapshot);
        snapshot.TookMs = Math.Round(timer.Elapsed.TotalMilliseconds, 1);
        StoreSnapshot(snapshot);
        return snapshot;
    }

    private static void StoreSnapshot(Snapshot snapshot)
    {
        latest = snapshot;
        Snapshots[snapshot.Rev] = snapshot;
        SnapshotOrder.Enqueue(snapshot.Rev);
        while (SnapshotOrder.Count > 8) Snapshots.Remove(SnapshotOrder.Dequeue());
    }

    private static Node? ReadNodeLive(AutomationElement element)
    {
        try
        {
            var current = element.Current;
            var type = current.ControlType;
            if (type is null) return null;
            string role = type.ProgrammaticName;
            if (role.StartsWith("ControlType.", StringComparison.Ordinal)) role = role["ControlType.".Length..];
            var node = new Node
            {
                Element = element, Role = role, Name = Clean(current.Name), Enabled = current.IsEnabled,
                Protected=current.IsPassword, AutomationId=current.AutomationId??"",Focusable=current.IsKeyboardFocusable,
                Focused = current.HasKeyboardFocus, Offscreen = current.IsOffscreen
            };
            var rect = current.BoundingRectangle;
            if (!rect.IsEmpty && !double.IsInfinity(rect.Width) && !double.IsInfinity(rect.Height))
            { node.X = rect.X; node.Y = rect.Y; node.W = rect.Width; node.H = rect.Height; }
            node.Actions = HintActions(role);
            EnrichState(node, role);
            return node;
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or NotSupportedException)
        { return null; }
    }

    // Single-step fast path: locate a uniquely-named control directly with a UIA Name condition. On
    // dense WPF windows this is ~2 ms versus ~100 ms for a full subtree snapshot. If nothing is found
    // we fall back to a full snapshot so case-insensitive matching and diagnostics stay the same.
    private static Snapshot SnapshotByName(string? windowSpec, string name, string? role)
    {
        using var measured = new OperationTiming.Measurement(OperationTiming.Phase.Recognition);
        var timer = Stopwatch.StartNew();
        IntPtr hwnd = ResolveWindow(windowSpec);
        AutomationElementCollection found;
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            found = root.FindAll(TreeScope.Subtree, new PropertyCondition(AutomationElement.NameProperty, name.Trim()));
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException)
        { throw new CageException("CG320", $"按名称查找控件失败：{error.Message}。可改用 observe 或 cage_screenshot。", error); }
        var nodes = new List<Node>();
        foreach (AutomationElement element in found)
        {
            var node = ReadNodeLive(element);
            if (node is null || node.Offscreen) continue;
            if (!string.IsNullOrWhiteSpace(role) && !string.Equals(node.Role, role.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            nodes.Add(node);
        }
        // WPF often exposes the button caption as a second matching Text node.
        // Collapse only direct children whose matching parent owns the action.
        if (nodes.Count > 1 && string.IsNullOrWhiteSpace(role))
        {
            var controls = nodes.Where(n => n.Actions.Length > 0).ToArray();
            if (controls.Length > 0)
                nodes.RemoveAll(n => n.Role == "Text" && IsControlCaption(n.Element, controls));
        }
        if (nodes.Count == 0) return CaptureLocked(windowSpec);
        for (int i = 0; i < nodes.Count; i++) nodes[i].Ref = "e" + i;
        _ = GetWindowThreadProcessId(hwnd, out uint rawPid);
        int pid = unchecked((int)rawPid);
        var snapshot = new Snapshot
        {
            Rev = ++nextRev, Hwnd = hwnd, WindowHex = WindowHex(hwnd), Title = WindowTitle(hwnd), Pid = pid,
            ProcessName = ProcessName(pid), Foreground = hwnd == GetForegroundWindow(), ForegroundHwnd = GetForegroundWindow(),
            Truncated = true, Nodes = nodes.ToArray(), TookMs = Math.Round(timer.Elapsed.TotalMilliseconds, 1)
        };
        snapshot.Signature = ComputeSignature(snapshot);
        snapshot.TookMs = Math.Round(timer.Elapsed.TotalMilliseconds, 1);
        StoreSnapshot(snapshot);
        if (nodes.Count > 1)
            throw new CageException("CG322", $"「{name}」匹配到 {nodes.Count} 个控件；请提供 role 或改用 rev+ref。候选：" +
                string.Join("；", nodes.Take(6).Select(n => $"{n.Ref} {n.Role}")) + $"；rev={snapshot.Rev}");
        return snapshot;
    }

    private static bool IsControlCaption(AutomationElement label, Node[] controls)
    {
        try
        {
            var parent = TreeWalker.ControlViewWalker.GetParent(label);
            return parent != null && controls.Any(n => Automation.Compare(n.Element, parent));
        }
        catch (Exception e) when (e is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return false;
        }
    }

    private static Node[] ReadNodes(IntPtr hwnd, out bool truncated)
    {
        truncated = false;
        try
        {
            var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.Full };
            foreach (var property in CachedProperties) cache.Add(property);
            using (cache.Activate())
            {
                var root = AutomationElement.FromHandle(hwnd);
                if (root is null) throw new CageException("CG320", "Windows 没有返回该窗口的界面结构。可回退到 cage_screenshot。");
                AutomationElementCollection all;
                try
                {
                    all = root.FindAll(TreeScope.Subtree,
                        new PropertyCondition(AutomationElement.IsControlElementProperty, true));
                }
                catch (InvalidOperationException)
                {
                    all = root.FindAll(TreeScope.Subtree, Condition.TrueCondition);
                }
                var nodes = new List<Node>();
                int rawCount = 0;
                foreach (AutomationElement element in all)
                {
                    rawCount++;
                    if (rawCount > RawLimit) { truncated = true; break; }
                    try
                    {
                        var node = ReadNode(element);
                        if (node is not null && !node.Offscreen) nodes.Add(node);
                    }
                    catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or NotSupportedException) { }
                }
                if (nodes.Count > NodeLimit)
                {
                    truncated = true;
                    var keep = new HashSet<int> { 0 };
                    for (int i = 0; i < nodes.Count && keep.Count < NodeLimit; i++)
                        if (nodes[i].Actions.Length > 0 || nodes[i].Focused) keep.Add(i);
                    for (int i = 0; i < nodes.Count && keep.Count < NodeLimit; i++) keep.Add(i);
                    nodes = nodes.Where((_, index) => keep.Contains(index)).ToList();
                }
                for (int i = 0; i < nodes.Count; i++) nodes[i].Ref = "e" + i;
                return nodes.ToArray();
            }
        }
        catch (CageException) { throw; }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
        {
            throw new CageException("CG320", $"无法读取窗口界面结构：{error.Message}。可回退到 cage_screenshot。", error);
        }
    }

    private static Node? ReadNode(AutomationElement element)
    {
        var current = element.Cached;
        var type = current.ControlType;
        if (type is null) return null;
        string role = type.ProgrammaticName;
        if (role.StartsWith("ControlType.", StringComparison.Ordinal)) role = role["ControlType.".Length..];
        string name = Clean(current.Name);
        var node = new Node
        {
            Element = element,
            Role = role,
            Name = name,
            Enabled = current.IsEnabled,
            Focused = current.HasKeyboardFocus,
            Focusable = current.IsKeyboardFocusable, Protected=current.IsPassword, AutomationId=current.AutomationId??"",
            Offscreen = current.IsOffscreen
        };
        var rect = current.BoundingRectangle;
        if (!rect.IsEmpty && !double.IsInfinity(rect.Width) && !double.IsInfinity(rect.Height))
        {
            node.X = rect.X; node.Y = rect.Y; node.W = rect.Width; node.H = rect.Height;
        }
        node.Actions = HintActions(role);
        EnrichState(node, role);
        return node;
    }

    private static void EnrichState(Node node, string role)
    {
        if(node.Protected){node.State="protected";return;}
        if (role == "CheckBox")
        {
            if (TryPattern<TogglePattern>(node, TogglePattern.Pattern, out var toggle))
            {
                try { node.State = "toggle=" + toggle.Current.ToggleState.ToString().ToLowerInvariant(); } catch { }
            }
            else node.Actions = node.Actions.Where(action => action != "toggle").ToArray();
        }
        else if (role == "Edit")
        {
            if (TryPattern<ValuePattern>(node, ValuePattern.Pattern, out var value))
            {
                try { node.Value = Clip(value.Current.Value, 200); if (value.Current.IsReadOnly) node.State = AppendState(node.State, "readonly"); } catch { }
            }
        }
        else if (role is "Slider" or "Spinner")
        {
            if (TryPattern<RangeValuePattern>(node, RangeValuePattern.Pattern, out var range))
            {
                try { node.Value = range.Current.Value.ToString(CultureInfo.InvariantCulture); } catch { }
            }
        }
    }

    private static string[] HintActions(string role) => role switch
    {
        "Button" or "Hyperlink" or "MenuItem" or "SplitButton" => ["invoke"],
        "CheckBox" => ["toggle"],
        "RadioButton" or "ListItem" or "TabItem" or "DataItem" => ["select"],
        "TreeItem" => ["select", "expand", "collapse"],
        "ComboBox" => ["expand", "collapse", "set_value"],
        "Edit" or "Document" or "Slider" or "Spinner" => ["set_value"],
        _ => []
    };

    private static string AppendState(string? current, string value) => string.IsNullOrEmpty(current) ? value : current + "," + value;

    private static T? CachedPattern<T>(AutomationElement element, AutomationPattern pattern) where T : class
    {
        try { return element.GetCachedPattern(pattern) as T; }
        catch (Exception error) when (error is InvalidOperationException or ElementNotAvailableException or COMException) { return null; }
    }

    private static bool TryPattern<T>(Node node, AutomationPattern pattern, out T value) where T : class
    {
        value = null!;
        try
        {
            object? raw;
            if (!node.Element.TryGetCurrentPattern(pattern, out raw) || raw is not T typed) return false;
            value = typed;
            return true;
        }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException) { return false; }
    }

    private static string Clean(string? text) => (text ?? "").Replace((char)13, ' ').Replace((char)10, ' ').Trim();
    private static string Clip(string? text, int length) => (text ?? "").Length <= length ? (text ?? "") : text![..length];

    private static int ComputeSignature(Snapshot snapshot)
    {
        var hash = new HashCode();
        hash.Add(snapshot.Hwnd);
        hash.Add(snapshot.Title);
        foreach (var node in snapshot.Nodes)
        {
            hash.Add(node.Ref); hash.Add(node.Role); hash.Add(node.Name); hash.Add(node.Value);
            hash.Add(node.Enabled); hash.Add(node.Focused); hash.Add(node.State);
            hash.Add(Math.Round(node.X)); hash.Add(Math.Round(node.Y)); hash.Add(Math.Round(node.W)); hash.Add(Math.Round(node.H));
        }
        return hash.ToHashCode();
    }

    private static Dictionary<string, object?> NodeView(Node node)
    {
        var view = new Dictionary<string, object?> { ["ref"] = node.Ref, ["role"] = node.Role, ["name"] = node.Name, ["enabled"] = node.Enabled };
        if (node.Focused) view["focused"] = true;
        if (node.Focusable) view["focusable"] = true;
        if (node.Actions.Length > 0) view["actions"] = node.Actions;
        if (node.State is { Length: > 0 }) view["state"] = node.State;
        if (node.Value is { Length: > 0 }) view["value"] = node.Value;
        if (node.AutomationId.Length > 0) view["id"] = node.AutomationId;
        view["bounds"] = new[] { (int)Math.Round(node.X), (int)Math.Round(node.Y), (int)Math.Round(node.W), (int)Math.Round(node.H) };
        return view;
    }

    private static object SnapshotView(Snapshot snapshot) => new
    {
        rev = snapshot.Rev,
        window = snapshot.WindowHex,
        title = snapshot.Title,
        process = snapshot.ProcessName,
        pid = snapshot.Pid,
        foreground = snapshot.Foreground,
        count = snapshot.Nodes.Length,
        truncated = snapshot.Truncated,
        tookMs = snapshot.TookMs,
        elements = snapshot.Nodes.Select(NodeView).ToArray()
    };

    private static Snapshot? SnapshotByRev(int? rev)
    {
        if (rev is not int value) return null;
        Snapshots.TryGetValue(value, out var snapshot);
        return snapshot;
    }

    private static Node FindNode(Snapshot snapshot, string? reference, string? name, string? role)
    {
        if (!string.IsNullOrWhiteSpace(reference))
        {
            var node = snapshot.Nodes.FirstOrDefault(n => string.Equals(n.Ref, reference.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw Stale($"快照 rev {snapshot.Rev} 中不存在 {reference}");
            if (!string.IsNullOrWhiteSpace(name) && !string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
                throw new CageException("CG325", $"ref {reference} 的名称是「{node.Name}」，与 name 参数不一致。");
            if (!string.IsNullOrWhiteSpace(role) && !string.Equals(node.Role, role, StringComparison.OrdinalIgnoreCase))
                throw new CageException("CG325", $"ref {reference} 的角色是 {node.Role}，与 role 参数不一致。");
            return node;
        }
        if (string.IsNullOrWhiteSpace(name))
            throw new CageException("CG325", "需要一个 ref，或一个 name（可加 role 限定）。");
        var matches = snapshot.Nodes.Where(n =>
            string.Equals(n.Name, name.Trim(), StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(role) || string.Equals(n.Role, role.Trim(), StringComparison.OrdinalIgnoreCase))).ToArray();
        if (matches.Length == 0)
            throw new CageException("CG322", $"快照 rev {snapshot.Rev} 中没有找到 {(string.IsNullOrWhiteSpace(role) ? "控件" : role)}「{name}」。可 action=observe 查看状态。");
        if (matches.Length > 1)
            throw new CageException("CG322", $"「{name}」匹配到 {matches.Length} 个控件；请提供 role 或改用 rev+ref。候选：" +
                string.Join("；", matches.Take(6).Select(n => $"{n.Ref} {n.Role}")));
        return matches[0];
    }

    private static void VerifyLive(Snapshot snapshot, Node node)
    {
        if (!IsWindow(snapshot.Hwnd) || !IsWindowVisible(snapshot.Hwnd))
            throw Stale("目标窗口已经关闭或隐藏");
        try
        {
            var now = node.Element.Current;
            if (now.IsOffscreen) throw Stale("控件已不在屏幕上");
            if (!now.IsEnabled) throw Stale("控件已禁用");
            string role = now.ControlType?.ProgrammaticName ?? "";
            if (role.StartsWith("ControlType.", StringComparison.Ordinal)) role = role["ControlType.".Length..];
            if (role != node.Role || Clean(now.Name) != node.Name || now.IsPassword!=node.Protected || node.AutomationId.Length>0 && now.AutomationId!=node.AutomationId) throw Stale("控件名称或角色已变化");
            var rect = now.BoundingRectangle;
            if (rect.IsEmpty || Math.Abs(rect.X - node.X) > 1.5 || Math.Abs(rect.Y - node.Y) > 1.5 ||
                Math.Abs(rect.Width - node.W) > 1.5 || Math.Abs(rect.Height - node.H) > 1.5)
                throw Stale("控件的位置或尺寸已变化");
        }
        catch (CageException) { throw; }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or NotSupportedException)
        {
            throw Stale("控件已不可用");
        }
    }

    private static Snapshot AfterAction(Snapshot before, string action)
    {
        IntPtr foreground = GetForegroundWindow();
        bool mayOpenWindow = action is "invoke" or "click" or "expand" or "collapse";
        if (mayOpenWindow && before.Foreground && foreground == before.ForegroundHwnd)
        {
            // UIA Invoke can return before the UI thread has finished opening its dialog. Give the
            // window a few milliseconds to become foreground; no fixed app-stabilisation sleep.
            for (int i = 0; i < 4; i++)
            {
                Thread.Sleep(8);
                foreground = GetForegroundWindow();
                if (foreground != before.ForegroundHwnd) break;
            }
        }
        if (foreground != IntPtr.Zero && foreground != before.ForegroundHwnd && WindowTitle(foreground).Length > 0)
            return CaptureLocked(WindowHex(foreground));
        if (IsWindow(before.Hwnd)) return CaptureLocked(before.WindowHex);
        if (foreground != IntPtr.Zero) return CaptureLocked(WindowHex(foreground));
        throw new CageException("CG320", "操作后没有可读取的窗口。");
    }

    private static object Act(JsonElement args, string action)
    {
        if (action is not ("invoke" or "toggle" or "set_value" or "focus" or "select" or "expand" or "collapse" or "scroll_into_view" or "click"))
            throw new CageException("CG325", $"未知的 cage_ui action「{action}」。可用：observe、invoke、toggle、set_value、focus、select、expand、collapse、scroll_into_view、click、wait。");
        var timer = Stopwatch.StartNew();
        lock (Sync)
        {
            int? requestedRev = Mcp.Num(args, "rev");
            string? refArg = Mcp.Str(args, "ref");
            string? nameArg = Mcp.Str(args, "name");
            string? roleArg = Mcp.Str(args, "role");
            Snapshot snapshot = requestedRev is int rev
                ? (SnapshotByRev(rev) ?? throw Stale($"rev {rev} 已被更晚的快照取代或不存在"))
                : (Mcp.Flag(args,"delta")!=true && string.IsNullOrWhiteSpace(refArg) && !string.IsNullOrWhiteSpace(nameArg)
                    ? SnapshotByName(Mcp.Str(args, "window"), nameArg, roleArg)
                    : CaptureLocked(Mcp.Str(args, "window")));
            if (requestedRev is not null && Mcp.Str(args, "window") is { Length: > 0 } wanted &&
                !string.Equals(wanted.TrimStart('0', 'x', 'X'), snapshot.WindowHex, StringComparison.OrdinalIgnoreCase)) 
                throw new CageException("CG325", $"rev {requestedRev} 属于窗口 {snapshot.WindowHex}，与 window 参数不一致。");
            Node node = FindNode(snapshot, refArg, nameArg, roleArg);
            if (Mcp.Str(args, "process") is { } process &&
                !process.Equals(snapshot.ProcessName, StringComparison.OrdinalIgnoreCase))
                throw Stale("目标窗口已由其他应用占用");
            VerifyLive(snapshot, node);
            string? value = ValueArg(args);
            string? beforeValue = action == "set_value" && !node.Protected ? ReadUndoValue(node) : null;
            DesktopProtection.Recheck.Value?.Invoke();
            if (DesktopProtection.Paused || DesktopTools.LiveInputAllowed?.Invoke() == false)
                throw new CageException("CG309", "输入授权已撤回。");
            if (Flows.RequireExistingFocus.Value && !DesktopTools.IsForeground(snapshot.WindowHex))
                throw Stale("前台窗口已变化");
            string detail;
            using (new OperationTiming.Measurement(OperationTiming.Phase.Input))
                detail = Perform(snapshot, node, action, value);
            string? undoAction = action switch
            {
                "set_value" => beforeValue is null ? null : "set_value",
                "toggle" => "toggle", "expand" => "collapse", "collapse" => "expand", _ => null
            };
            string? undoJson = null, redoJson = null;
            if (undoAction is not null)
            {
                undoJson = JsonSerializer.Serialize(new { action = undoAction, window = snapshot.WindowHex, name = node.Name, role = node.Role,
                    value = action == "set_value" ? beforeValue : null }, Store.Wire);
                redoJson = JsonSerializer.Serialize(new { action, window = snapshot.WindowHex, name = node.Name, role = node.Role,
                    value = action == "set_value" ? value : null }, Store.Wire);
            }
            string recorded = node.Name.Length == 0 ? args.GetRawText() : JsonSerializer.Serialize(new
            {
                action, window = snapshot.WindowHex, process = snapshot.ProcessName, name = node.Name, role = node.Role, value, returnState = false
            }, Store.Wire);
            if(!node.Protected)AutomationJournal.RecordUi(action, snapshot.WindowHex, node.Name, node.Role, recorded, false, undoJson, redoJson);
            var target = new Dictionary<string, object?> { ["ref"] = node.Ref, ["role"] = node.Role, ["name"] = node.Name };
            if (Mcp.Flag(args, "returnState") == false)
                return new { ok = true, action, target, detail, ms = Math.Round(timer.Elapsed.TotalMilliseconds, 2) };
            Snapshot after;
            try { after = AfterAction(snapshot, action); }
            catch (Exception error) when (error is CageException or ElementNotAvailableException or COMException)
            { after = snapshot; }
            return new
            {
                ok = true, action, target, detail, ms = Math.Round(timer.Elapsed.TotalMilliseconds, 2),
                changed = after.Signature != snapshot.Signature, state = Mcp.Flag(args,"delta")==true &&
                    snapshot.Hwnd==after.Hwnd && snapshot.Pid==after.Pid && snapshot.Owner==after.Owner
                    ? Difference(snapshot,after,Scope(args)):View(after,Scope(args))
            };
        }
    }

    private static string Perform(Snapshot snapshot, Node node, string action, string? value)
    {
        try
        {
            switch (action)
            {
                case "invoke":
                    if (!TryPattern<InvokePattern>(node, InvokePattern.Pattern, out var invoke))
                        throw Unsupported(node, "invoke");
                    invoke.Invoke(); return "InvokePattern";
                case "toggle":
                    if (!TryPattern<TogglePattern>(node, TogglePattern.Pattern, out var toggle)) throw Unsupported(node, "toggle");
                    toggle.Toggle(); return "TogglePattern";
                case "set_value":
                    if (value is null) throw new CageException("CG325", "set_value 需要 value。");
                    if (TryPattern<ValuePattern>(node, ValuePattern.Pattern, out var valuePattern))
                    {
                        if (valuePattern.Current.IsReadOnly) throw new CageException("CG323", $"控件「{node.Name}」是只读的，不能 set_value。");
                        valuePattern.SetValue(value); return "ValuePattern";
                    }
                    if (TryPattern<RangeValuePattern>(node, RangeValuePattern.Pattern, out var range))
                    {
                        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
                            throw new CageException("CG325", "range 控件需要数值型 value。");
                        range.SetValue(number); return "RangeValuePattern";
                    }
                    throw Unsupported(node, "set_value");
                case "focus":
                    node.Element.SetFocus(); return "SetFocus";
                case "select":
                    if (!TryPattern<SelectionItemPattern>(node, SelectionItemPattern.Pattern, out var selection)) throw Unsupported(node, "select");
                    selection.Select(); return "SelectionItemPattern";
                case "expand":
                    if (!TryPattern<ExpandCollapsePattern>(node, ExpandCollapsePattern.Pattern, out var expand)) throw Unsupported(node, "expand");
                    expand.Expand(); return "ExpandCollapsePattern.Expand";
                case "collapse":
                    if (!TryPattern<ExpandCollapsePattern>(node, ExpandCollapsePattern.Pattern, out var collapse)) throw Unsupported(node, "collapse");
                    collapse.Collapse(); return "ExpandCollapsePattern.Collapse";
                case "scroll_into_view":
                    if (!TryPattern<ScrollItemPattern>(node, ScrollItemPattern.Pattern, out var scrollItem)) throw Unsupported(node, "scroll_into_view");
                    scrollItem.ScrollIntoView(); return "ScrollItemPattern";
                case "click":
                    if (GetForegroundWindow() != snapshot.Hwnd)
                        throw new CageException("CG321", "click 需要目标窗口在前台；后台窗口请用 invoke/toggle/select 等结构化动作。");
                    if (!node.Element.TryGetClickablePoint(out System.Windows.Point point))
                        point = new System.Windows.Point(node.X + node.W / 2, node.Y + node.H / 2);
                    DesktopTools.Input(snapshot.WindowHex, "click", null, (int)Math.Round(point.X), (int)Math.Round(point.Y), null);
                    return "UI Automation + SendInput click";
                default: throw new CageException("CG325", "未知的结构化动作。");
            }
        }
        catch (CageException) { throw; }
        catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            throw new CageException("CG324", $"结构化动作失败：{error.Message}。当前快照 rev={snapshot.Rev}，可重新 observe 或回退截图。", error);
        }
    }

    private static CageException Unsupported(Node node, string action) =>
        new("CG323", $"控件「{node.Name}」({node.Role} {node.Ref}) 不支持 {action}。可用动作：{(node.Actions.Length == 0 ? "无（可尝试 click）" : string.Join(",", node.Actions))}。");

    private static string? ReadUndoValue(Node node)
    {
        try
        {
            if (TryPattern<ValuePattern>(node, ValuePattern.Pattern, out var value)) return Clip(value.Current.Value, 400);
            if (TryPattern<RangeValuePattern>(node, RangeValuePattern.Pattern, out var range))
                return range.Current.Value.ToString(CultureInfo.InvariantCulture);
        }
        catch { }
        return null;
    }

    private static string? ReadLiveValue(Node node)
    {
        try
        {
            if (!TryPattern<ValuePattern>(node, ValuePattern.Pattern, out var value)) return null;
            return Clip(value.Current.Value, 400);
        }
        catch { return null; }
    }

    private static string? ValueArg(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("value", out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static object Wait(JsonElement args, CancellationToken stop)
    {
        string condition = (Mcp.Str(args, "until") ?? "exists").Trim().ToLowerInvariant();
        if (condition is not ("exists" or "gone" or "enabled" or "disabled" or "focused" or "value_equals" or
            "value_contains" or "title_contains" or "changed"))
            throw new CageException("CG325", $"未知的 wait 条件「{condition}」。");
        int timeout = Math.Clamp(Mcp.Num(args, "timeoutMs") ?? 1200, 0, 8000);
        string? name = Mcp.Str(args, "name");
        string? role = Mcp.Str(args, "role");
        string? reference = Mcp.Str(args, "ref");
        if (!string.IsNullOrWhiteSpace(reference) && string.IsNullOrWhiteSpace(name))
        {
            Snapshot? source = SnapshotByRev(Mcp.Num(args, "rev")) ?? latest;
            var node = source?.Nodes.FirstOrDefault(n => string.Equals(n.Ref, reference.Trim(), StringComparison.OrdinalIgnoreCase));
            if (node is null) throw Stale($"找不到 {reference} 对应的控件");
            name = node.Name; role ??= node.Role;
        }
        string? wanted = ValueArg(args);
        if ((condition is "value_equals" or "value_contains" or "title_contains") && wanted is null)
            throw new CageException("CG325", "此 wait 条件需要 value。");
        if (condition is not ("changed" or "title_contains") && string.IsNullOrWhiteSpace(name))
            throw new CageException("CG325", "此 wait 条件需要 name（或 ref）。");
        var timer = Stopwatch.StartNew();
        int baseline = 0;
        if (condition == "changed")
        {
            lock (Sync) { baseline = CaptureLocked(Mcp.Str(args, "window")).Signature; }
        }
        Snapshot? snapshot = null;
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            lock (Sync) snapshot = CaptureLocked(Mcp.Str(args, "window"));
            var matches = snapshot.Nodes.Where(n =>
                (name is null || string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)) &&
                (role is null || string.Equals(n.Role, role, StringComparison.OrdinalIgnoreCase))).ToArray();
            string?[] live = [];
            if (condition is "value_equals" or "value_contains") live = matches.Select(n => n.Value ?? ReadLiveValue(n)).ToArray();
            bool reached = condition switch
            {
                "exists" => matches.Length > 0,
                "gone" => matches.Length == 0,
                "enabled" => matches.Any(n => n.Enabled),
                "disabled" => matches.Length > 0 && matches.All(n => !n.Enabled),
                "focused" => matches.Any(n => n.Focused),
                "value_equals" => live.Any(v => string.Equals(v ?? "", wanted, StringComparison.Ordinal)),
                "value_contains" => live.Any(v => (v ?? "").Contains(wanted ?? "", StringComparison.OrdinalIgnoreCase)),
                "title_contains" => snapshot.Title.Contains(wanted ?? "", StringComparison.OrdinalIgnoreCase),
                "changed" => snapshot.Signature != baseline,
                _ => false
            };
            if (reached)
                return new { reached = true, condition, waitedMs = timer.ElapsedMilliseconds,
                    state = Mcp.Flag(args, "returnState") == false ? null : SnapshotView(snapshot) };
            if (timer.ElapsedMilliseconds >= timeout)
                return new { reached = false, condition, waitedMs = timer.ElapsedMilliseconds, state = SnapshotView(snapshot),
                    hint = "wait 超时；可查看 state 调整选择器，或用 cage_screenshot 看像素。" };
            Thread.Sleep(25);
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
}
