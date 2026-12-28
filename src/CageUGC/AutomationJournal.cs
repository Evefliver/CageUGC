using System.Diagnostics;
using System.Text.Json;

namespace CageUGC;

internal sealed class JournalEvent
{
    public long Id { get; set; }
    public string At { get; set; } = "";
    public string Tool { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Arguments { get; set; } = "{}";
    public bool Undoable { get; set; }
    public bool Undone { get; set; }
    public string? UndoArguments { get; set; }
    public string? RedoArguments { get; set; }
}

internal sealed class RecordedStep
{
    public string Tool { get; set; } = "";
    public string Arguments { get; set; } = "{}";
    public string Summary { get; set; } = "";
}

internal sealed class LearnedScript
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string LearnedAt { get; set; } = "";
    public List<RecordedStep> Steps { get; set; } = [];
}

internal sealed class RecordingState
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public DateTime StartedAt { get; set; } = DateTime.Now;
    public List<RecordedStep> Steps { get; set; } = [];
}

// CageUGC's action journal: records mutating MCP calls for audit, undo/redo of reversible
// structured edits, and learning reusable scripts from either a live recording or recent history.
internal static class AutomationJournal
{
    private static readonly object Gate = new();
    private static readonly List<JournalEvent> Events = [];
    private static readonly List<JournalEvent> RedoStack = [];
    private static readonly Dictionary<string, LearnedScript> Learned = new(StringComparer.OrdinalIgnoreCase);
    private static RecordingState? recording;
    internal static readonly AsyncLocal<bool> DirectUiCall = new();
    private static long nextId;
    private static DateTime? learnedStamp;
    private static bool restoring;

    internal static string? RecordingName { get { lock (Gate) return recording?.Name; } }
    internal static bool IsRecording { get { lock (Gate) return recording is not null; } }
    internal static bool IsManagement(string? name) => name is "cage_history" or "cage_record" or "cage_script";

    private static string ScriptsPath => Path.Combine(Store.Root, "Automation", "scripts.json");

    private static void EnsureLearnedLocked()
    {
        try
        {
            var stamp = File.GetLastWriteTimeUtc(ScriptsPath);
            if (stamp == learnedStamp) return;
            if (!File.Exists(ScriptsPath)) { Learned.Clear(); learnedStamp = stamp; return; }
            var entries = JsonSerializer.Deserialize<List<LearnedScript>>(File.ReadAllText(ScriptsPath), Store.Wire);
            if (entries is null) return;
            Learned.Clear();
            foreach (var entry in entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Name))) Learned[entry.Name] = entry;
            learnedStamp = stamp;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private static void SaveLearnedLocked()
    {
        string temporary = ScriptsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ScriptsPath)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(Learned.Values.OrderBy(entry => entry.Name).ToList(), Store.Wire));
            File.Move(temporary, ScriptsPath, overwrite: true);
            learnedStamp = File.GetLastWriteTimeUtc(ScriptsPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            learnedStamp = null;
            throw new CageException("CG343", "录制脚本写入失败。请检查 Data/Automation 的写入权限。", error);
        }
        finally { if (File.Exists(temporary)) try { File.Delete(temporary); } catch (IOException) { } }
    }

    internal static void Observe(string? name, JsonElement arguments, bool success)
    {
        if (string.IsNullOrWhiteSpace(name) || IsManagement(name) || name is Checkpoint.Name or "cage_simulator" or "cage_browser" or "cage_operate" or "cage_qx" or "cage_desktop_watch" or "cage_desktop_action" or "cage_key_list") return;
        string raw = arguments.ValueKind == JsonValueKind.Object ? arguments.GetRawText() : "{}";
        lock (Gate)
        {
            if (!success) return;
            if (recording is not null && !(name == "cage_ui" &&
                Mcp.Str(arguments, "action")?.Trim().ToLowerInvariant() is not (null or "observe" or "snapshot" or "diff" or "wait")))
                recording.Steps.Add(new RecordedStep { Tool = name, Arguments = raw, Summary = Summarize(name, arguments) });
            if (name != "cage_ui" && IsActionTool(name, arguments))
                AddEventLocked(name, Summarize(name, arguments), raw, null);
        }
    }

    internal static void RecordUi(string action, string window, string name, string role, string argumentsJson,
        bool changed, string? undoArguments, string? redoArguments)
    {
        lock (Gate)
        {
            if (restoring) return;
            string summary = $"cage_ui {action} {name}".Trim();
            if (recording is not null && DirectUiCall.Value)
                recording.Steps.Add(new RecordedStep { Tool = "cage_ui", Arguments = argumentsJson, Summary = summary });
            AddEventLocked("cage_ui", summary, argumentsJson,
                undoArguments is null ? null : (undoArguments, redoArguments));
        }
    }

    private static JournalEvent AddEventLocked(string tool, string summary, string arguments,
        (string Undo, string? Redo)? undo = null)
    {
        lock (Gate)
        {
            if (Events.Any(e => e.Undone)) Events.RemoveAll(e => e.Undone);
            if (RedoStack.Count > 0) RedoStack.Clear();
            var entry = new JournalEvent
            {
                Id = ++nextId, At = DateTime.Now.ToString("HH:mm:ss"), Tool = tool, Summary = summary,
                Arguments = arguments, Undoable = undo is not null, UndoArguments = undo?.Undo, RedoArguments = undo?.Redo
            };
            Events.Add(entry);
            if (Events.Count > 240) Events.RemoveRange(0, Events.Count - 240);
            return entry;
        }
    }

    internal static bool PreviewWorthy(string name, JsonElement args) =>
        name==Checkpoint.Name && Checkpoint.Executes(args) ||
        name=="cage_simulator" && Mcp.Str(args,"action") is "open" or "preview" or "focus" ||
        name == "cage_qx" && QxCommand.Mutates(args) || name=="cage_browser" && WorkbenchBrowser.Mutates(args) ||
        name == "cage_operate" && DesktopOperation.HasSteps(args) ||
        InputGesture.ToolAction(name) != null || name is "cage_input" or "cage_window_switch" or "cage_launch" or "cage_desktop_action"
        || name == "cage_window_layout" && Mcp.Str(args, "action") != "status"
        || name == "cage_ui" && Mcp.Str(args, "action") is not (null or "observe" or "snapshot" or "diff" or "wait")
        || name == "cage_history" && Mcp.Str(args, "action") is "undo" or "redo"
        || name is "cage_flow_run" or "cage_workflow_run" or "cage_genshin_open" or "cage_miliastra_open";

    private static bool IsActionTool(string name, JsonElement args) => InputGesture.ToolAction(name) != null || name switch
    {
        "cage_input" or "cage_window_switch" or "cage_launch" or "cage_input_mode" => true,
        "cage_window_layout" => Mcp.Str(args, "action") != "status",
        "cage_settings_set" or "cage_repair_settings" or "cage_transfer" => true,
        _ => false
    };

    private static string Summarize(string name, JsonElement args)
    {
        string part = name switch
        {
            "cage_input" => $"{Mcp.Str(args, "action")} {Mcp.Str(args, "value") ?? ""}",
            _ when InputGesture.ToolAction(name) is { } gesture => $"{gesture} {Mcp.Str(args, "value") ?? Mcp.Str(args, "button") ?? "left"}",
            "cage_window_switch" => Mcp.Str(args, "window") ?? "",
            "cage_window_layout" => $"{Mcp.Str(args, "action") ?? "fit"} {Mcp.Str(args, "window") ?? ""}",
            "cage_launch" => $"{Mcp.Str(args, "app") ?? ""} {Mcp.Str(args, "path") ?? ""}",
            "cage_ui" => $"{Mcp.Str(args, "action") ?? "observe"} {Mcp.Str(args, "name") ?? Mcp.Str(args, "ref") ?? ""}",
            _ => Mcp.Str(args, "name") ?? Mcp.Str(args, "action") ?? ""
        };
        string text = (name + " " + part).Trim();
        return text.Length <= 140 ? text : text[..137] + "…";
    }

    private static object EventView(JournalEvent e) => new
    {
        id = e.Id, at = e.At, tool = e.Tool, summary = e.Summary,
        undoable = e.Undoable && !e.Undone, undone = e.Undone
    };

    internal static async Task<ToolResult> History(JsonElement args, bool inputAllowed, CancellationToken stop)
    {
        string action = Mcp.Str(args, "action") ?? "list";
        if (action == "list")
        {
            int limit = Math.Clamp(Mcp.Num(args, "limit") ?? 30, 1, 100);
            JsonElement[] values;
            bool lastUndoable; int undoDepth, redoDepth, total;
            lock (Gate)
            {
                var chosen = Events.Skip(Math.Max(0, Events.Count - limit));
                values = chosen.Select(e => JsonSerializer.SerializeToElement(EventView(e), Store.Wire)).ToArray();
                lastUndoable = Events.LastOrDefault(e => !e.Undone) is { Undoable: true };
                undoDepth = Events.Count(e => !e.Undone && e.Undoable);
                redoDepth = RedoStack.Count;
                total = Events.Count;
            }
            return ToolResult.From(new { events = values, count = values.Length, total, lastUndoable, undoDepth, redoDepth,
                hint = "cage_history {action:'undo'} 只回退最近一步可逆结构化编辑（set_value/toggle/expand/collapse）；点击、键入与游戏内操作不会自动反转。" });
        }
        if (action == "clear")
        {
            lock (Gate) { Events.Clear(); RedoStack.Clear(); }
            return ToolResult.From(new { ok = true, cleared = true });
        }
        if (action is "undo" or "redo")
        {
            if (!inputAllowed) throw new CageException("CG309", "分身工作台的 MCP 键鼠权限为关闭。");
            JournalEvent target;
            lock (Gate)
            {
                Events.RemoveAll(e => e.Undone && !RedoStack.Contains(e));
                if (action == "undo")
                {
                    target = Events.LastOrDefault(e => !e.Undone) ?? throw new CageException("CG340", "操作历史为空，没有可回退的操作。");
                    if (!target.Undoable || target.UndoArguments is null)
                        throw new CageException("CG340", $"最近一步「{target.Summary}」不能自动回退。可以尝试应用内撤销（Ctrl+Z），或用 cage_record 重新演练。");
                }
                else
                {
                    target = RedoStack.Count > 0 ? RedoStack[^1] : throw new CageException("CG340", "没有可重做的操作。");
                }
            }
            string argsJson = action == "undo" ? target.UndoArguments! : target.RedoArguments ?? target.UndoArguments!;
            object result;
            restoring = true;
            try { result = ComputerUse.Handle(JsonDocument.Parse(argsJson).RootElement.Clone(), inputAllowed); }
            finally { restoring = false; }
            lock (Gate)
            {
                if (action == "undo") { target.Undone = true; RedoStack.Add(target); }
                else { RedoStack.Remove(target); target.Undone = false; }
            }
            return ToolResult.From(new { ok = true, action, id = target.Id, summary = target.Summary,
                result = JsonSerializer.SerializeToElement(result, Store.Wire) });
        }
        throw new CageException("CG340", "cage_history action 只支持 list、undo、redo、clear。");
    }

    internal static async Task<ToolResult> Record(JsonElement args, Settings settings, CancellationToken stop)
    {
        string action = Mcp.Str(args, "action") ?? "status";
        if (action == "start")
        {
            string name = (Mcp.Str(args, "name") ?? "").Trim();
            if (name.Length == 0) name = "record-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            ValidateScriptName(name);
            lock (Gate)
            {
                EnsureLearnedLocked();
                if (recording is not null) throw new CageException("CG341", $"正在录制「{recording.Name}」，先 cage_record stop 或 cancel。");
                recording = new RecordingState { Name = name, Description = Mcp.Str(args, "description") ?? "" };
            }
            return ToolResult.From(new { ok = true, recording = true, name, steps = 0,
                note = "录制分身内支持的操作及参数，可能包含输入的原文。cage_live、cage_operate、cage_qx、按帧操作、检查点、模拟器、独立网页、音频和扩展不在录制范围。用 status 核对实际步数。" });
        }
        if (action == "stop")
        {
            RecordingState captured;
            lock (Gate)
            {
                captured = recording ?? throw new CageException("CG341", "当前没有正在进行的录制。");
                string requested = (Mcp.Str(args, "name") ?? captured.Name).Trim();
                ValidateScriptName(requested);
                EnsureLearnedLocked();
                if (Learned.ContainsKey(requested) && Mcp.Flag(args, "overwrite") != true)
                    throw new CageException("CG341", $"已存在脚本「{requested}」。传入 overwrite:true 覆盖，或换一个 name。");
                captured.Name = requested;
                if (Mcp.Str(args, "description") is { } description) captured.Description = description;
                if (captured.Steps.Count == 0)
                {
                    recording = null;
                    return ToolResult.From(new { ok = true, recorded = false, steps = 0,
                        message = "录制没有步骤，未保存。可先 start 再执行操作。" });
                }
                var script = new LearnedScript { Name = requested, Description = captured.Description, LearnedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Steps = captured.Steps.ToList() };
                Learned[requested] = script;
                SaveLearnedLocked();
                recording = null;
            }
            return ToolResult.From(new { ok = true, recorded = true, name = captured.Name, steps = captured.Steps.Count,
                description = captured.Description, hint = "用 cage_script {action:'run', name:'" + captured.Name + "'} 回放；cage_script {action:'list'} 查看全部。" });
        }
        if (action == "cancel")
        {
            lock (Gate) { var name = recording?.Name; recording = null; return ToolResult.From(new { ok = true, cancelled = true, name }); }
        }
        if (action == "status")
        {
            lock (Gate) return ToolResult.From(new { recording = recording is not null, name = recording?.Name,
                steps = recording?.Steps.Count ?? 0, startedAt = recording?.StartedAt.ToString("HH:mm:ss") });
        }
        if (action == "list")
        {
            lock (Gate) { EnsureLearnedLocked(); return ToolResult.From(new { scripts = Learned.Values.OrderBy(s => s.Name).Select(s => new { s.Name, s.Description, s.LearnedAt, steps = s.Steps.Count }).ToArray() }); }
        }
        if (action == "delete")
        {
            string name = Mcp.Str(args, "name") ?? throw new CageException("CG341", "delete 需要 name。");
            lock (Gate) { EnsureLearnedLocked(); bool removed = Learned.Remove(name); if (removed) SaveLearnedLocked();
                return ToolResult.From(new { ok = removed, name }); }
        }
        if (action == "learn")
        {
            string name = (Mcp.Str(args, "name") ?? "").Trim();
            ValidateScriptName(name);
            int take = Math.Clamp(Mcp.Num(args, "last") ?? 20, 1, 50);
            lock (Gate)
            {
                EnsureLearnedLocked();
                if (recording is not null) throw new CageException("CG341", "正在录制中，先 stop 再 learn 历史。");
                if (Learned.ContainsKey(name) && Mcp.Flag(args, "overwrite") != true)
                    throw new CageException("CG341", $"已存在脚本「{name}」。传入 overwrite:true 覆盖。");
                var chosen = Events.Where(e => !e.Undone).TakeLast(take).ToList();
                if (chosen.Count == 0) throw new CageException("CG341", "操作历史为空，先做几步可录制操作。");
                var script = new LearnedScript { Name = name, Description = Mcp.Str(args, "description") ?? "从操作历史学习",
                    LearnedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Steps = chosen.Select(e => new RecordedStep { Tool = e.Tool, Arguments = e.Arguments, Summary = e.Summary }).ToList() };
                Learned[name] = script; SaveLearnedLocked();
                return ToolResult.From(new { ok = true, learned = true, name, steps = script.Steps.Count,
                    hint = "只学习近期可回放的操作历史；cage_ui 的原始参数已保存。" });
            }
        }
        throw new CageException("CG341", "cage_record action 支持 start、stop、cancel、status、list、delete、learn。");
    }

    private static void ValidateScriptName(string name)
    {
        if (name.Length is < 1 or > 48 || name.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_' or ' ')))
            throw new CageException("CG341", "脚本名须为 1–48 个字母/数字/中文/空格/-/_ 字符。");
        if (name.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase)) throw new CageException("CG341", "builtin: 前缀留给内置脚本。");
    }

    internal static async Task<ToolResult> Script(JsonElement args, Settings settings, bool inputAllowed, Sample? sample, CancellationToken stop)
    {
        string action = Mcp.Str(args, "action") ?? "list";
        if (action == "list")
        {
            lock (Gate) EnsureLearnedLocked();
            var builtins = BuiltInInfo().Concat(GenshinNavigation.Scripts.Select(script => (object)new
            {
                name = script.Name, description = script.Description,
                parameters = script.Page == "editor" ? new { window = "handle?", archiveName = "string?" } : (object)new { window = "handle?" }
            })).Concat(ResearchScripts.Checks.Select(check => (object)new
            {
                name = check.Name, description = check.Description, expectedKeys = check.ExpectedKeys,
                parameters = new { gil = "relative .gil path", expected = "relative .json path" }
            })).ToArray();
            LearnedScript[] learned;
            lock (Gate) learned = Learned.Values.OrderBy(s => s.Name).ToArray();
            return ToolResult.From(new { builtins, learned = learned.Select(s => new { s.Name, s.Description, s.LearnedAt, steps = s.Steps.Count }).ToArray() });
        }
        if (action == "delete")
        {
            string name = Mcp.Str(args, "name") ?? throw new CageException("CG343", "delete 需要 name。");
            lock (Gate) { EnsureLearnedLocked(); bool removed = Learned.Remove(name); if (removed) SaveLearnedLocked(); return ToolResult.From(new { ok = removed, name }); }
        }
        if (action != "run") throw new CageException("CG343", "cage_script action 支持 list、run、delete。");
        string scriptName = Mcp.Str(args, "name") ?? throw new CageException("CG343", "run 需要 name。");
        if (scriptName.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase)) scriptName = scriptName["builtin:".Length..];
        if (ResearchScripts.Find(scriptName) is { } check) return await ResearchScripts.Run(check, args, settings, stop);
        var genshin = GenshinNavigation.Scripts.FirstOrDefault(script => script.Name.Equals(scriptName, StringComparison.OrdinalIgnoreCase));
        if (genshin is not null)
        {
            Flows.RequireInput(inputAllowed);
            await using var preview = await PreviewSignal.EnterAsync(stop);
            return await GenshinNavigation.Open(genshin.Page, args, settings, inputAllowed, stop);
        }
        if (scriptName is "wait-window" or "focus-window" or "capture-window" or "wait-text" or "click-text")
            return await RunBuiltIn(scriptName, args, settings, inputAllowed, stop);
        LearnedScript? script;
        lock (Gate) { EnsureLearnedLocked(); Learned.TryGetValue(scriptName, out script); }
        if (script is null) throw new CageException("CG343", $"找不到脚本「{scriptName}」。cage_script list 可查看内置与已学习脚本。");
        if (IsRecording) throw new CageException("CG343", "正在录制时不能回放；请先 cage_record stop/cancel。");
        return await Replay(script, args, settings, inputAllowed, sample, stop);
    }

    private static async Task<ToolResult> RunBuiltIn(string name, JsonElement args, Settings settings, bool inputAllowed, CancellationToken stop)
    {
        if (name == "wait-window")
        {
            string title = Mcp.Str(args, "title") ?? throw new CageException("CG343", "wait-window 需要 title（标题包含文本）。");
            string mode = Mcp.Str(args, "mode") ?? "appear";
            int timeout = Math.Clamp(Mcp.Num(args, "timeoutMs") ?? 15000, 100, 60000);
            var watch = Stopwatch.StartNew();
            while (true)
            {
                var windows = DesktopTools.Windows(false);
                var match = windows.FirstOrDefault(w => w.Title.Contains(title, StringComparison.OrdinalIgnoreCase));
                bool done = mode == "disappear" ? match is null : match is not null;
                if (done || watch.ElapsedMilliseconds >= timeout)
                    return ToolResult.From(new { ok = done, script = name, title, mode, waitedMs = watch.ElapsedMilliseconds, window = match });
                await Task.Delay(200, stop);
            }
        }
        if (name == "focus-window")
        {
            string title = Mcp.Str(args, "title") ?? throw new CageException("CG343", "focus-window 需要 title。");
            var match = DesktopTools.Windows(false).FirstOrDefault(w => w.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
                ?? throw new CageException("CG343", $"找不到标题包含「{title}」的窗口。");
            await using var focusPreview = await PreviewSignal.EnterAsync(stop);
            var result = await DesktopTools.SwitchWindow(match.Window, stop);
            return ToolResult.From(new { ok = true, script = name, window = match.Window, switchResult = result });
        }
        if (name == "capture-window")
        {
            string title = Mcp.Str(args, "title") ?? throw new CageException("CG343", "capture-window 需要 title。");
            var match = DesktopTools.Windows(false).FirstOrDefault(w => w.Title.Contains(title, StringComparison.OrdinalIgnoreCase))
                ?? throw new CageException("CG343", $"找不到标题包含「{title}」的窗口。");
            var (data, image) = await WindowCapture.Capture(match.Window, settings.OcrWidth, true, Mcp.Flag(args, "save") == true, stop);
            return ToolResult.From(new { ok = true, script = name, window = match, capture = data }, image);
        }
        if (name == "click-text")
        {
            Flows.RequireInput(inputAllowed);
            string wanted = Mcp.Str(args, "text") ?? throw new CageException("CG343", "click-text 需要 text。");
            var step = new Dictionary<string, object?> { ["action"] = "ocrClick", ["text"] = wanted,
                ["timeoutMs"] = Mcp.Num(args, "timeoutMs") ?? 12000 };
            if (args.TryGetProperty("region", out var region)) step["region"] = region;
            await using var preview = await PreviewSignal.EnterAsync(stop);
            var outcome = await Flows.RunSteps(Flows.ResolveWindow(args), JsonSerializer.SerializeToElement(new[] { step }, Store.Wire),
                settings, inputAllowed, stop);
            using var doc = JsonDocument.Parse(outcome.Text);
            var data = doc.RootElement;
            if (!outcome.Succeeded) return outcome;
            var hit = data.GetProperty("steps")[0].GetProperty("extra");
            return ToolResult.From(new { ok = true, script = name, text = wanted, word = Mcp.Str(hit, "word"),
                clicked = new { x = Mcp.Num(hit, "x"), y = Mcp.Num(hit, "y") }, waitedMs = hit.GetProperty("waitedMs").GetInt64() });
        }
        if (name == "wait-text")
        {
            string wanted = Mcp.Str(args, "text") ?? throw new CageException("CG343", $"{name} 需要 text。");
            int timeout = Math.Clamp(Mcp.Num(args, "timeoutMs") ?? 12000, 100, 60000);
            string? window = Mcp.Str(args, "window");
            var watch = Stopwatch.StartNew();
            string recognized = "";
            while (watch.ElapsedMilliseconds < timeout)
            {
                try
                {
                    var recognition = await DesktopTools.Recognize(window, settings, false, stop, Mcp.DoubleArray(args, "region"));
                    var data = JsonSerializer.SerializeToElement(recognition, Store.Wire);
                    recognized = OcrTargets.Normalize(Mcp.Str(data.GetProperty("recognition"), "text") ?? "");
                    if (recognized.Contains(OcrTargets.Normalize(wanted), StringComparison.OrdinalIgnoreCase))
                        return ToolResult.From(new { ok = true, script = name, text = wanted, waitedMs = watch.ElapsedMilliseconds, recognized });
                }
                catch (CageException error) when (error.Code == "CG301") { }
                await Task.Delay(Math.Clamp(timeout - (int)watch.ElapsedMilliseconds, 1, 240), stop);
            }
            return ToolResult.From(new { ok = false, script = name, text = wanted, timedOut = true, waitedMs = watch.ElapsedMilliseconds, lastRecognized = recognized });
        }
        throw new CageException("CG343", "未知内置脚本。");
    }

    private static object[] BuiltInInfo() =>
    [
        new { name = "wait-window", description = "等待标题包含 title 的窗口出现（或 mode:disappear 消失），返回首个匹配窗口。", parameters = new { title = "string", mode = "appear|disappear", timeoutMs = "integer" } },
        new { name = "focus-window", description = "按标题包含文本查找窗口并用 cage_window_switch 切到前台。", parameters = new { title = "string" } },
        new { name = "capture-window", description = "按标题查找窗口并做后台窗口捕获（WGC，可被遮挡）。不会切前台。", parameters = new { title = "string", save = "boolean" } },
        new { name = "wait-text", description = "轮询前台截图 OCR，直到出现 text（折叠空白后包含，大小写不敏感）。仅前台窗口。", parameters = new { text = "string", window = "handle?", timeoutMs = "integer" } },
        new { name = "click-text", description = "轮询前台截图 OCR，找到 text 对应单词后点击其中心。用于无法用 UIA 自绘界面。", parameters = new { text = "string", window = "handle?", timeoutMs = "integer" } }
    ];

    private static async Task<ToolResult> Replay(LearnedScript script, JsonElement args, Settings settings, bool inputAllowed,
        Sample? sample, CancellationToken stop)
    {
        var report = new List<object>();
        string? lastImage = null;
        for (int i = 0; i < script.Steps.Count; i++)
        {
            stop.ThrowIfCancellationRequested();
            if (DesktopProtection.Paused) throw new CageException("CG310", "分身保护正在暂停自动操作。");
            var step = script.Steps[i];
            if (IsManagement(step.Tool)) continue;
            JsonElement arguments;
            try { arguments = JsonDocument.Parse(string.IsNullOrWhiteSpace(step.Arguments) ? "{}" : step.Arguments).RootElement.Clone(); }
            catch (JsonException) { throw new CageException("CG343", $"脚本第 {i + 1} 步参数损坏。"); }
            var request = JsonSerializer.SerializeToElement(new { name = step.Tool, arguments }, Store.Wire);
            await using var replayPreview = PreviewWorthy(step.Tool, arguments) ? await PreviewSignal.EnterAsync(stop) : null;
            ToolResult result;
            try { result = await Mcp.CallCore(request, settings, inputAllowed, sample, stop); }
            catch (Exception error) when (error is not OperationCanceledException) { report.Add(new { index = i + 1, tool = step.Tool, ok = false, error = CageException.From(error).Display });
                return new ToolResult(JsonSerializer.Serialize(new { ok = false, script = script.Name, failedAt = i + 1, steps = report }, Store.Wire), lastImage); }
            if (result.Image is not null) lastImage = result.Image;
            string snippet = result.Text.Length > 1200 ? result.Text[..1200] + "…" : result.Text;
            report.Add(new { index = i + 1, tool = step.Tool, ok = result.Succeeded, text = snippet });
            if (!result.Succeeded)
                return new ToolResult(JsonSerializer.Serialize(new { ok = false, script = script.Name, failedAt = i + 1, steps = report }, Store.Wire), lastImage);
        }
        return ToolResult.From(new { ok = true, script = script.Name, steps = report }, lastImage);
    }
}
