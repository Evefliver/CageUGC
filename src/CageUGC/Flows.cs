using System.Diagnostics;
using System.Text.Json;

namespace CageUGC;

// "SkyDive"-style state machine for CageUGC: anchored page state -> verified action -> verified next
// state. Steps are small JSON objects. Workflows are named step lists loaded from Workflows.json
// (builtin) and Data/Workflows/*.json (user). No skill file is needed: the same data is available
// through cage_workflow_list / cage_workflow_run and cage_page_state.
internal static class Flows
{
    internal sealed record Workflow(string Name, string Title, string Description, JsonElement Window, JsonElement Steps);

    internal static string WorkflowDir => Path.Combine(Store.Root, "Workflows");

    internal static Workflow[] LoadWorkflows()
    {
        var result = new List<Workflow>();
        foreach (var path in new[] { Path.Combine(AppContext.BaseDirectory, "Workflows.json") })
        {
            try
            {
                if (!File.Exists(path)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    string? name = Mcp.Str(item, "name");
                    if (name is null || !item.TryGetProperty("steps", out var steps)) continue;
                    result.Add(new Workflow(name, Mcp.Str(item, "title") ?? name, Mcp.Str(item, "description") ?? "",
                        item.TryGetProperty("window", out var w) ? w.Clone() : default, steps.Clone()));
                }
            }
            catch (Exception error) when (error is IOException or JsonException) { }
        }
        try
        {
            if (Directory.Exists(WorkflowDir))
                foreach (var path in Directory.EnumerateFiles(WorkflowDir, "*.json").OrderBy(x => x))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(path));
                        var item = doc.RootElement;
                        string name = Mcp.Str(item, "name") ?? Path.GetFileNameWithoutExtension(path);
                        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("steps", out var steps) ||
                            steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() == 0) continue;
                        result.RemoveAll(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase));
                        result.Add(new Workflow(name, Mcp.Str(item, "title") ?? name, Mcp.Str(item, "description") ?? "",
                            item.TryGetProperty("window", out var w) ? w.Clone() : default, steps.Clone()));
                    }
                    catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { }
                }
        }
        catch (Exception error) when (error is IOException or JsonException) { }
        return result.ToArray();
    }

    internal static object ListWorkflows() => new
    {
        workflows = LoadWorkflows().Where(w => !GenshinNavigation.Workflows.Any(item => item.Name.Equals(w.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(w => (object)new { w.Name, w.Title, w.Description, steps = w.Steps.GetArrayLength(),
                window = w.Window.ValueKind == JsonValueKind.Object ? new { process = Mcp.Str(w.Window, "process"), title = Mcp.Str(w.Window, "title") } : null })
            .Concat(GenshinNavigation.Workflows.Select(operation => (object)new { operation.Name, title = operation.Description,
                operation.Description, steps = 0, stateDriven = true, window = new { process = "YuanShen" } })).ToArray(),
        hint = "cage_workflow_run {name, window?} 运行；cage_page_state {window} 看当前锚点页；cage_anchor_save 保存页面锚点；Data/Workflows/*.json 可加自定义流程。"
    };

    internal static string ResolveWindow(JsonElement args)
    {
        if (Mcp.Str(args, "window") is { Length: > 0 } explicitWindow) return explicitWindow;
        string? process = Mcp.Str(args, "process"), title = Mcp.Str(args, "title");
        if (process is null && title is null)
        {
            var foreground = DesktopTools.Windows(false).FirstOrDefault(w => w.Foreground);
            if (foreground is not null) return foreground.Window;
        }
        return FindWindow(process, title) is { } hex
            ? hex : throw new CageException("CG351", "找不到目标窗口。请传 window 句柄，或 process / title 过滤条件。");
    }

    internal static string? FindWindow(string? process, string? title)
    {
        var windows = DesktopTools.Windows(false);
        return windows.Where(w => (string.IsNullOrWhiteSpace(process) || w.Process.Equals(process, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(title) || w.Title.Contains(title, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(w => w.Foreground).FirstOrDefault()?.Window;
    }

    internal static async Task<ToolResult> RunFlow(JsonElement args, Settings settings, bool inputAllowed, CancellationToken stop)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("steps", out var steps) ||
            steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() == 0)
            throw new CageException("CG351", "cage_flow_run 需要非空 steps 数组。");
        string window = ResolveWindow(args);
        return await RunSteps(window, steps, settings, inputAllowed, stop);
    }

    internal static async Task<ToolResult> RunWorkflow(string name, JsonElement windowArgs, Settings settings, bool inputAllowed, CancellationToken stop)
    {
        string? gamePage = GenshinNavigation.Workflows.FirstOrDefault(operation => operation.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Page;
        if (gamePage is not null) return await GenshinNavigation.Open(gamePage, windowArgs, settings, inputAllowed, stop);
        var workflow = LoadWorkflows().FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new CageException("CG351", $"找不到工作流「{name}」。cage_workflow_list 查看内置流程。");
        string window;
        if (Mcp.Str(windowArgs, "window") is { Length: > 0 } explicitWindow) window = explicitWindow;
        else
        {
            string? process = Mcp.Str(windowArgs, "process") ?? Mcp.Str(workflow.Window, "process");
            string? title = Mcp.Str(windowArgs, "title") ?? Mcp.Str(workflow.Window, "title");
            window = FindWindow(process, title) ?? throw new CageException("CG351", $"找不到工作流 {name} 的目标窗口（process={process}, title={title}）。");
        }
        if (name.Equals("miliastra.classic_archives", StringComparison.OrdinalIgnoreCase))
        {
            var state = await Anchors.PageState(window, stop);
            if (state.Page == "miliastra.classic_archives") return ToolResult.From(new { ok = true, window, state, steps = Array.Empty<object>() });
        }
        return await RunSteps(window, workflow.Steps, settings, inputAllowed, stop);
    }

    internal static async Task<ToolResult> RunSteps(string window, JsonElement steps, Settings settings, bool inputAllowed, CancellationToken stop)
    {
        ValidateSteps(steps, inputAllowed);
        window = window.Trim();
        if (window.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) window = window[2..];
        var clock = Stopwatch.StartNew();
        var receipts = new List<Dictionary<string, object?>>();
        for (int i = 0; i < steps.GetArrayLength(); i++)
        {
            JsonElement step = steps[i];
            var stepClock = Stopwatch.StartNew();
            string action = (Mcp.Str(step, "action") ?? "").Trim().ToLowerInvariant();
            Dictionary<string, object?> receipt = new() { ["index"] = i + 1, ["action"] = action };
            try
            {
                stop.ThrowIfCancellationRequested();
                if (DesktopProtection.Paused) throw new CageException("CG310", "分身保护正在暂停自动操作。");
                ActivityTrace.Step(action,step,i+1);
                (string detail, object? extra) = await Execute(action, step, window, settings, inputAllowed, stop);
                receipt["ok"] = true; receipt["detail"] = detail; receipt["ms"] = stepClock.ElapsedMilliseconds;
                if (extra is not null) receipt["extra"] = extra;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                var cage = CageException.From(error, "CG351");
                receipt["ok"] = false; receipt["code"] = cage.Code; receipt["error"] = cage.Message; receipt["ms"] = stepClock.ElapsedMilliseconds;
                receipts.Add(receipt);
                return ToolResult.From(new { ok = false, window, failedAt = i + 1, cage.Code, message = cage.Message,
                    recovery = new { tool = "cage_page_state", arguments = new { window } }, steps = receipts, tookMs = clock.ElapsedMilliseconds });
            }
            receipts.Add(receipt);
        }
        return ToolResult.From(new { ok = true, window, steps = receipts, tookMs = clock.ElapsedMilliseconds });
    }

    internal static void ValidateSteps(JsonElement steps, bool inputAllowed)
    {
        if (steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() is < 1 or > 100)
            throw new CageException("CG351", "流程需要 1–100 个步骤。");
        int index = 0;
        foreach (var step in steps.EnumerateArray())
        {
            index++;
            string action = (Mcp.Str(step, "action") ?? "").Trim().ToLowerInvariant();
            if (InputGesture.Supports(action))
            {
                RequireInput(inputAllowed);
                _ = InputGesture.Parse(action, step, new System.Drawing.Rectangle(0, 0, 1, 1));
                continue;
            }
            bool valid = action switch
            {
                "focus" or "sleep" or "note" or "capture" or "page" or "pagestate" or "assertpage" or "waitpage" or "waitanchor" => true,
                "focuswindow" => !string.IsNullOrWhiteSpace(Mcp.Str(step, "process")) || !string.IsNullOrWhiteSpace(Mcp.Str(step, "title")),
                "key" => Mcp.Str(step, "value") is { } key && DesktopTools.ParseChord(key).Length > 0,
                "text" => Mcp.Str(step, "value") is { Length: > 0 and <= 256 } text && text.All(c => !char.IsControl(c)),
                "click" => NumberArray(step, "point", 2) is not null,
                "scroll" => !step.TryGetProperty("point", out _) || NumberArray(step, "point", 2) is not null,
                "clickanchor" => !string.IsNullOrWhiteSpace(Mcp.Str(step, "anchor")),
                "ocrclick" => !string.IsNullOrWhiteSpace(Mcp.Str(step, "text")) &&
                    (!step.TryGetProperty("region", out _) || NumberArray(step, "region", 4) is not null),
                "ui" => step.TryGetProperty("ui", out var ui) && Mcp.Str(ui, "action") is
                    "wait" or "invoke" or "toggle" or "set_value" or "focus" or "select" or "expand" or "collapse" or "scroll_into_view" or "click",
                _ => false
            };
            if (!valid) throw new CageException("CG351", $"流程第 {index} 步 action 或参数无效（{action}）。");
            if (action is "key" or "text" or "click" or "clickanchor" or "scroll" or "ocrclick" ||
                action == "ui" && Mcp.Str(step.GetProperty("ui"), "action") != "wait")
                RequireInput(inputAllowed);
        }
    }

    internal static async Task<(string Detail, object? Extra)> Execute(string action, JsonElement step, string window,
        Settings settings, bool inputAllowed, CancellationToken stop)
    {
        if (InputGesture.Supports(action))
        {
            RequireInput(inputAllowed);
            await EnsureForeground(window, stop);
            var bounds = WindowCapture.InputArea(window);
            var gesture = InputGesture.Parse(action, step, bounds);
            return ($"已执行 {action}", await DesktopTools.Gesture(window, gesture, stop, bounds));
        }
        switch (action)
        {
            case "focus":
                await EnsureForeground(window, stop);
                return ("窗口已前台", null);
            case "focuswindow":
            {
                string? process = Mcp.Str(step, "process"); string? title = Mcp.Str(step, "title");
                string hex = FindWindow(process, title) ?? throw new CageException("CG351", $"找不到窗口 process={process} title={title}。");
                await EnsureForeground(hex, stop);
                return ("已切到指定窗口", new { window = hex });
            }
            case "sleep":
            {
                int ms = Math.Clamp(Mcp.Num(step, "ms") ?? 300, 0, 30000);
                await Task.Delay(ms, stop);
                return ($"等待 {ms} ms", null);
            }
            case "note":
                return (Mcp.Str(step, "text") ?? "", null);
            case "key":
            case "text":
            {
                RequireInput(inputAllowed);
                string? value = Mcp.Str(step, "value") ?? throw new CageException("CG351", $"{action} 需要 value。");
                await EnsureForeground(window, stop);
                await DesktopTools.FlowInput(window, action, value, null, null, null, stop);
                return ($"已发送 {action}", null);
            }
            case "click":
            case "scroll":
            {
                RequireInput(inputAllowed);
                int? delta = action == "scroll" ? Mcp.Num(step, "delta") ?? -1200 : null;
                var point = NumberArray(step, "point", 2) ?? new[] { 0.5, 0.5 };
                await EnsureForeground(window, stop);
                var area = WindowCapture.InputArea(window);
                var hit = WindowCapture.MapPoint(area, point[0], point[1]);
                await DesktopTools.FlowInput(window, action, null, hit.X, hit.Y, delta, stop, area);
                return ($"{action} ({hit.X},{hit.Y})", new { x = hit.X, y = hit.Y, delta });
            }
            case "clickanchor":
            {
                RequireInput(inputAllowed);
                string name = Mcp.Str(step, "anchor") ?? throw new CageException("CG351", "clickAnchor 需要 anchor 名。");
                var def = Anchors.Load().FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (def is null)
                {
                    if (Mcp.Flag(step, "optional") == true) return ($"锚点 {name} 尚未保存，跳过（optional）", new { skipped = true });
                    throw new CageException("CG351", $"锚点 {name} 不存在。cage_anchor_list 查看，cage_anchor_save 保存。");
                }
                await EnsureForeground(window, stop);
                using var grab = await WindowCapture.GrabAsync(window, 960, stop, preferVisible: true);
                if (grab.Occluded || !grab.Foreground || grab.Frame != grab.Area ||
                    !string.IsNullOrEmpty(def.WindowTitle) && !grab.Title.Contains(def.WindowTitle, StringComparison.OrdinalIgnoreCase))
                    throw new CageException("CG351", "锚点目标窗口与当前可见画面不一致。");
                double score = Anchors.Match(grab.Image, def);
                if (score < def.Threshold) throw new CageException("CG351", $"锚点 {name} 不匹配（{score:F3} < {def.Threshold:F2}），未点击。");
                var point = WindowCapture.MapPoint(grab.Area, def.X + def.W / 2, def.Y + def.H / 2);
                await DesktopTools.FlowInput(window, "click", null, point.X, point.Y, null, stop, grab.Area);
                return ($"锚点 {name} 命中（{score:F3}）", new { score, x = point.X, y = point.Y });
            }
            case "ocrclick":
            {
                RequireInput(inputAllowed);
                string text = Mcp.Str(step, "text") ?? throw new CageException("CG351", "ocrClick 需要 text。");
                int timeoutMs = Math.Clamp(Mcp.Num(step, "timeoutMs") ?? 4000, 200, 20000);
                double[]? region = NumberArray(step, "region", 4);
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < timeoutMs)
                {
                    try
                    {
                        await EnsureForeground(window, stop);
                        var area = WindowCapture.InputArea(window);
                        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stop);
                        budget.CancelAfter(Math.Max(1, timeoutMs - (int)clock.ElapsedMilliseconds));
                        var recognition = await DesktopTools.Recognize(window, settings, false, budget.Token, region);
                        if (OcrTargets.Unique(JsonSerializer.SerializeToElement(recognition, Store.Wire), text) is { } hit)
                        {
                            await DesktopTools.FlowInput(window, "click", null, hit.X, hit.Y, null, budget.Token, area);
                            return ($"OCR 唯一命中「{hit.Text}」", new { word = hit.Text, x = hit.X, y = hit.Y, waitedMs = clock.ElapsedMilliseconds });
                        }
                    }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested) { break; }
                    catch (CageException error) when (error.Code is "CG301" or "CG302") { }
                    await Task.Delay(Math.Clamp(timeoutMs - (int)clock.ElapsedMilliseconds, 1, 180), stop);
                }
                throw new CageException("CG351", $"等待唯一文字「{text}」超时（{timeoutMs} ms）。");
            }
            case "ui":
            {
                var specification = step.GetProperty("ui");
                if (Mcp.Str(specification, "action") == "click") await DesktopTools.WaitForInput(stop);
                var fields = specification.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
                fields["window"] = window;
                fields["returnState"] = Mcp.Flag(specification, "returnState") ?? false;
                var result = await Task.Run(() => ComputerUse.Handle(JsonSerializer.SerializeToElement(fields, Store.Wire), inputAllowed, stop), stop);
                var data = JsonSerializer.SerializeToElement(result, Store.Wire);
                if (Mcp.Flag(data, "ok") == false || Mcp.Flag(data, "reached") == false)
                    throw new CageException("CG351", "UIA 步骤未达到预期状态。");
                return ("UIA 步骤完成", result);
            }
            case "waitanchor":
            case "waitpage":
            {
                string[] wanted = Names(step, "anchors");
                if (wanted.Length == 0 && Mcp.Str(step, "anchor") is { Length: > 0 } one) wanted = [one];
                int timeoutMs = Math.Clamp(Mcp.Num(step, "timeoutMs") ?? 8000, 100, 60000);
                var result = await Anchors.Wait(window, wanted, timeoutMs, stop, requireBest: action == "waitpage");
                if (!result.Reached) throw new CageException("CG351", $"等待页面 {string.Join("/", wanted)} 超时，最后识别为 {result.State?.Page ?? "未知"}。{result.CaptureError}");
                return ($"页面就绪：{result.State?.Page}", new { result.WaitedMs, page = result.State?.Page });
            }
            case "assertpage":
            {
                string[] wanted = Names(step, "anchors");
                if (wanted.Length == 0 && Mcp.Str(step, "anchor") is { Length: > 0 } one) wanted = [one];
                var state = await Anchors.PageState(window, stop);
                if (!state.Matched || wanted.Length > 0 && !wanted.Contains(state.Page, StringComparer.OrdinalIgnoreCase))
                    throw new CageException("CG351", $"页面断言失败：当前 {state.Page ?? "未知"}，预期 {string.Join("/", wanted)}。");
                return ($"页面断言通过：{state.Page}", new { state.Score });
            }
            case "capture":
            {
                var (data, _) = await WindowCapture.Capture(window, 1280, false, Mcp.Flag(step, "save") == true, stop);
                var json = JsonSerializer.SerializeToElement(data, Store.Wire);
                return ("已捕获窗口画面", new { file = json.GetProperty("file").GetString(), width = json.GetProperty("width").GetInt32(), height = json.GetProperty("height").GetInt32(), occluded = json.GetProperty("occluded").GetBoolean(), backend = json.GetProperty("backend").GetString() });
            }
            case "pagestate":
            case "page":
                return ("当前页面状态", await Anchors.PageState(window, stop));
            default:
                throw new CageException("CG351", $"未知 flow action「{action}」。支持 focus、focusWindow、key、text、click、clickAnchor、ocrClick、scroll、sleep、waitAnchor、waitPage、assertPage、capture、pageState。");
        }
    }

    internal static void RequireInput(bool allowed)
    {
        if (!allowed || DesktopTools.LiveInputAllowed?.Invoke() == false)
            throw new CageException("CG309", "分身工作台的 MCP 键鼠权限为关闭。");
    }

    private static double[]? NumberArray(JsonElement step, string name, int count)
    {
        if (!step.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != count)
            return null;
        var array = value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN).ToArray();
        if (array.Any(n => !double.IsFinite(n) || n < 0 || n > 1)) return null;
        if (count == 4 && (array[2] <= 0 || array[3] <= 0 || array[0] + array[2] > 1.0001 || array[1] + array[3] > 1.0001))
            return null;
        return array;
    }

    private static string[] Names(JsonElement step, string name)
    {
        if (step.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).Where(v => v.Length > 0).ToArray();
        return [];
    }

    // Guarded batches must never refocus a window after an unexpected switch.
    internal static readonly AsyncLocal<bool> RequireExistingFocus = new();
    internal static async Task EnsureForeground(string window, CancellationToken stop)
    {
        if (DesktopTools.IsForeground(window)) return;
        if (RequireExistingFocus.Value) throw new CageException("CG302", "前台窗口已变化，队列已停止。");
        await DesktopTools.SwitchWindow(window, stop);
        if (!DesktopTools.IsForeground(window))
            throw new CageException("CG351", $"无法把窗口 {window} 切到前台。");
    }

    internal static async Task<ToolResult> GameState(string game, JsonElement args, CancellationToken stop)
    {
        if (game == "genshin") return ToolResult.From(await GenshinNavigation.State(args, stop));
        string? window = Mcp.Str(args, "window") ?? FindWindow("BetterUGC", null);
        if (window is null) throw new CageException("CG352", game == "genshin" ? "找不到原神窗口。请先 cage_launch {app:'game'}。" : "找不到千星奇域/离线编辑器窗口。");
        return ToolResult.From(await Anchors.PageState(window, stop));
    }

    internal static async Task<ToolResult> GameOpen(string game, JsonElement args, Settings settings, bool inputAllowed, CancellationToken stop)
    {
        string page = (Mcp.Str(args, "page") ?? "").Trim().ToLowerInvariant();
        if (game == "genshin") return await GenshinNavigation.Open(page, args, settings, inputAllowed, stop);
        string workflow = page switch
        {
            "focus" => "miliastra.focus", "classic_archives" => "miliastra.classic_archives", "sandbox" => "miliastra.sandbox",
            "resources" => "miliastra.resources", "main_editor" => "miliastra.main_editor",
            _ => ""
        };
        if (workflow.Length == 0) throw new CageException("CG352", $"未知页面「{page}」/game「{game}」。见 docs/MCP-TOOLS.md 的页面列表。");
        return await RunWorkflow(workflow, args, settings, inputAllowed, stop);
    }
}
