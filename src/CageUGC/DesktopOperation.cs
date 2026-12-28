using System.Diagnostics;
using System.Text.Json;

namespace CageUGC;

// A short foreground-only plan. Never retry a dispatched action, including
// when its postcondition fails. A frame supplied by the caller stays immutable.
internal static class DesktopOperation
{
    internal static bool UsesPixels(string process) =>
        process.ToLowerInvariant() is "yuanshen" or "genshinimpact" or "betterugc" or "beyondeditor" or "unity";

    internal static bool HasSteps(JsonElement args) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty("steps", out _);

    internal static JsonElement Plan(JsonElement args)
    {
        _ = FrameRegion.Parse(args);
        _ = DesktopFrames.DetailZoom(args);
        string? profile = Mcp.Str(args, "profile");
        if (profile is not (null or "playtest" or "editor"))
            throw new CageException("CG351", "profile 支持 playtest 或 editor。");
        if (!HasSteps(args)) return default;
        var steps = args.GetProperty("steps");
        if (steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() is < 1 or > 16)
            throw new CageException("CG351", "操作队列需要 1–16 步。");
        if (profile == null) return steps;
        // A down/up pair in the same Windows message batch can fall between
        // two game ticks. Keep both edges distinct on explicitly profiled input.
        return JsonSerializer.SerializeToElement(steps.EnumerateArray().Select(step =>
        {
            if (step.ValueKind != JsonValueKind.Object) throw new CageException("CG351", "步骤必须为对象。");
            string? action = Mcp.Str(step, "action");
            if (action is not ("key" or "click" or "rightclick") || step.TryGetProperty("target", out _))
                return step;
            var fields = step.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
            fields["action"] = action == "key" ? "keyhold" : "longpress";
            if (action != "key") fields["button"] = action == "rightclick" ? "right" : "left";
            fields.TryAdd("durationMs", profile == "playtest" ? 60 : 42);
            return JsonSerializer.SerializeToElement(fields);
        }).ToArray());
    }

    internal static void Validate(JsonElement steps, bool allowed)
    {
        if (steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() is < 1 or > 16)
            throw new CageException("CG351", "操作队列需要 1–16 步。");
        if (!allowed) throw new CageException("CG309", "工作台未授权输入。");
        foreach (var step in steps.EnumerateArray())
        {
            if (step.ValueKind != JsonValueKind.Object) throw new CageException("CG351", "步骤必须为对象。");
            string action = Mcp.Str(step, "action") ?? "";
            var region = FrameRegion.Parse(step);
            _ = SceneReaction.Parse(step);
            if (step.TryGetProperty("releaseOnChange", out _) && Mcp.Flag(step, "releaseOnChange") == null)
                throw new CageException("CG351", "releaseOnChange 应为布尔值。");
            if (Mcp.Flag(step, "releaseOnChange") == true &&
                (region == null || action is not ("keyhold" or "longpress" or "combo" or "look") ||
                 step.TryGetProperty("releaseOnPage", out _)))
                throw new CageException("CG351", "区域松键需要长按、组合或转向和 region，不能同时指定 releaseOnPage。");
            if ((step.TryGetProperty("dx", out _) || step.TryGetProperty("dy", out _)) && action is not ("look" or "combo"))
                throw new CageException("CG351", "相对移动请使用 look 或 combo。");
            bool named = step.TryGetProperty("target", out _);
            if (named && (action != "click" || string.IsNullOrWhiteSpace(Mcp.Str(step, "target")) ||
                step.TryGetProperty("point", out _)))
                throw new CageException("CG351", "按名称点击请只传 target。");
            foreach (var name in new[] { "whenPage", "untilPage", "releaseOnPage", "releaseOnAnchor" })
                if (step.TryGetProperty(name, out _) && string.IsNullOrWhiteSpace(Mcp.Str(step, name)))
                    throw new CageException("CG351", "页面条件需要非空锚点名。");
            if (step.TryGetProperty("releaseOnAnchor", out _) &&
                (step.TryGetProperty("releaseOnPage", out _) || Mcp.Flag(step, "releaseOnChange") == true))
                throw new CageException("CG351", "只能设置一种提前释放条件。");
            if ((step.TryGetProperty("releaseOnPage", out _) || step.TryGetProperty("releaseOnAnchor", out _)) && action is not ("keyhold" or "combo" or "longpress" or "look"))
                throw new CageException("CG351", "releaseOnPage 仅支持长按与键鼠同步。");
            if (step.TryGetProperty("timeoutMs", out _) && Mcp.Num(step, "timeoutMs") is not (>= 100 and <= 10000))
                throw new CageException("CG351", "条件超时应为 100–10000 ms。");
            if (step.TryGetProperty("waitChange", out _) && Mcp.Flag(step, "waitChange") == null)
                throw new CageException("CG351", "waitChange 应为布尔值。");
            if (step.TryGetProperty("returnFrame", out _) || step.TryGetProperty("frame", out _) || step.TryGetProperty("window", out _))
                throw new CageException("CG351", "请在队列外指定目标帧和窗口。");
            if (named || action == "waitSignal") continue;
            if (action is "click" or "move" or "rightclick" or "scroll")
            {
                if (!step.TryGetProperty("point", out var raw) || raw.ValueKind != JsonValueKind.Array ||
                    raw.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.Number))
                    throw new CageException("CG351", "point 需要两个数字。");
                var point = Mcp.DoubleArray(step, "point");
                if (point?.Length != 2 || point.Any(n => !double.IsFinite(n) || n < 0 || n > 1))
                    throw new CageException("CG351", "鼠标步骤需要 point:[x,y]，每项 0–1。");
                if (action == "scroll" && Mcp.Num(step, "delta") is not (>= -1200 and <= 1200 and not 0))
                    throw new CageException("CG351", "滚轮需要非零 delta，范围 -1200 至 1200。");
                continue;
            }
            if (action is not ("key" or "text" or "ui" or "ocrclick") && !InputGesture.Supports(action))
                throw new CageException("CG351", $"不支持的队列动作 {action}。");
            if (action == "ui" && (!step.TryGetProperty("ui", out var ui) || ui.ValueKind != JsonValueKind.Object ||
                Mcp.Str(ui, "action") is not "wait" && string.IsNullOrWhiteSpace(Mcp.Str(ui, "name")) &&
                (Mcp.Num(ui, "rev") == null || string.IsNullOrWhiteSpace(Mcp.Str(ui, "ref")))))
                throw new CageException("CG351", "UI 操作需要 name 或 rev + ref。");
            Flows.ValidateSteps(JsonSerializer.SerializeToElement(new[] { step }), allowed);
        }
    }

    internal static ToolResult Preview(JsonElement args)
    {
        if (!HasSteps(args)) throw new CageException("CG351", "试排需要 steps。");
        var steps = Plan(args);
        Validate(steps, true);
        return ToolResult.From(new { ok = true, dryRun = true, count = steps.GetArrayLength(),
            actions = steps.EnumerateArray().Select(step => Mcp.Str(step, "action")).ToArray() });
    }

    private static async Task<JsonElement> ResolveClick(string window, bool pixels, JsonElement step, CancellationToken stop)
    {
        string name = Mcp.Str(step, "target")!.Trim();
        string? role = Mcp.Str(step, "role");
        if (!pixels || role != null)
        {
            try
            {
                var control = await Task.Run(() => ComputerUse.NamedClick(window, name, role), stop);
                if (control.HasValue) return control.Value;
            }
            catch (CageException e) when (role == null && e.Code == "CG320") { }
            if (role != null) throw new CageException("CG322", "指定角色的控件不存在。");
        }
        if (Anchors.Load().Any(def => def.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return JsonSerializer.SerializeToElement(new { action = "clickanchor", anchor = name });
        return JsonSerializer.SerializeToElement(new { action = "ocrclick", text = name,
            timeoutMs = Mcp.Num(step, "timeoutMs") ?? 1500 });
    }

    private static async Task<ToolResult> Inspect(string window, bool pixels, JsonElement args, CancellationToken stop)
    {
        string mode = Mcp.Str(args, "view") ?? "auto";
        if(mode=="diff")
        {
            var delta=await Task.Run(()=>ComputerUse.Diff(window,Mcp.Num(args,"afterRev"),ComputerUse.Scope(args)),stop);
            return ToolResult.From(new{ok=true,window,route="diff",state=delta});
        }
        if (mode == "ui" || mode == "auto" && !pixels && FrameRegion.Parse(args)==null)
        {
            try
            {
                var ui = await Task.Run(() => ComputerUse.AccessibleView(window,ComputerUse.Scope(args)), stop);
                if (ui != null) return ToolResult.From(new { ok = true, route = "ui", window, state = ui });
            }
            catch (CageException e) when (mode == "auto" && e.Code == "CG320") { }
            if (mode == "ui") throw new CageException("CG320", "未发现可操作控件，可用 view=frame。");
        }
        var previous = DesktopFrames.Find(Mcp.Str(args, "after"));
        return await DesktopFrames.Observe(window, previous, Mcp.Num(args, "waitMs") ?? 0,
            Mcp.Flag(args, "includeImage") != false, Mcp.Flag(args, "deltaImage") == true, false, stop, Mcp.Num(args, "settleMs") ?? 0, FrameRegion.Parse(args), DesktopFrames.DetailZoom(args));
    }

    internal static async Task<ToolResult> Run(JsonElement args, Settings settings, bool allowed, CancellationToken stop)
    {
        if (Mcp.Flag(args, "dryRun") == true) return Preview(args);
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("dryRun", out _) && Mcp.Flag(args, "dryRun") == null)
            throw new CageException("CG351", "dryRun 需要布尔值。");
        bool hasSteps = HasSteps(args);
        if (hasSteps && string.IsNullOrWhiteSpace(Mcp.Str(args, "window")) && string.IsNullOrWhiteSpace(Mcp.Str(args, "frame")))
            throw new CageException("CG302", "执行队列必须传 window 或 frame。");
        JsonElement steps = Plan(args);
        if (hasSteps)
        {
            Flows.RequireInput(allowed);
            Validate(steps, allowed);
        }
        if (Mcp.Str(args, "view") is not (null or "auto" or "frame" or "ui" or "diff" or "none"))
            throw new CageException("CG351", "未知的观察模式。");
        if (!hasSteps && Mcp.Str(args,"view")=="none")
            throw new CageException("CG351", "view=none 只用于执行后省略观察。仅观察请选 auto、frame、ui 或 diff。");
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("zoom",out _))
        {
            _ = DesktopFrames.DetailZoom(args);
            if (Mcp.Str(args,"view") is "none" or "ui" or "diff")
                throw new CageException("CG351","局部截图的 zoom 需要 view=frame 或 auto。");
        }
        var original = DesktopFrames.Find(Mcp.Str(args, "frame"));
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("frame", out _) && original == null)
            throw new CageException("CG332", "指定帧已失效，请重新观察。");
        var target = DesktopTools.ForegroundTarget();
        string window = target.Window;
        if (Mcp.Num(args, "expectedPid") is int expected && target.Pid != expected)
            throw new CageException("CG302", "实时任务的目标进程已变化。");
        if (Mcp.Str(args, "window") is string requested && !window.Equals(requested, StringComparison.OrdinalIgnoreCase)
            || original != null && (original.Window != window || original.Pid != target.Pid))
            throw new CageException("CG302", "当前前台窗口与指定目标不一致。");
        bool pixels = UsesPixels(target.Process) || Mcp.Str(args, "profile") != null || FrameRegion.Parse(args) != null;
        _=ComputerUse.Scope(args);
        if (!hasSteps) return await Inspect(window, pixels, args, stop);
        int? deltaBase=Mcp.Str(args,"view")=="diff"?await Task.Run(()=>ComputerUse.Baseline(window,Mcp.Num(args,"afterRev")),stop):null;

        var receipts = new List<object>();
        var clock = Stopwatch.StartNew();
        var before = original;
        // Reserve time to return a partial receipt before the outer pipe deadline.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stop);
        budget.CancelAfter(TimeSpan.FromSeconds(110));
        var caller = stop;
        stop = budget.Token;
        bool oldFocus = Flows.RequireExistingFocus.Value;
        Flows.RequireExistingFocus.Value = true;
        int index = 0;
        bool submitted = false, anySubmitted = false;
        string? signal = null;
        SceneReaction.Trigger? trigger = null;
        try
        {
            foreach (var step in steps.EnumerateArray())
            {
                index++;
                submitted = false;
                if (OperationTiming.Current.Value is { } timing) timing.StepDispatched = false;
                long started = Stopwatch.GetTimestamp();
                stop.ThrowIfCancellationRequested();
                DesktopProtection.Recheck.Value?.Invoke();
                Flows.RequireInput(allowed);
                if (!DesktopTools.SameForeground(window, target.Pid)) throw new CageException("CG302", "窗口身份已变化。");
                string action = Mcp.Str(step, "action")!;
                ActivityTrace.Step(action,step,index,index<steps.GetArrayLength()?Mcp.Str(steps[index],"action"):null);
                int timeout = Mcp.Num(step, "timeoutMs") ?? 1500;
                bool waitChange = Mcp.Flag(step, "waitChange") == true;
                FrameRegion? stepRegion = FrameRegion.Parse(step) ?? FrameRegion.Parse(args);
                if (Mcp.Str(step, "whenSignal") is string expectedSignal && signal != expectedSignal)
                    throw new CageException("CG335", $"第 {index} 步未命中要求的条件 {expectedSignal}。");
                signal = null;
                trigger = null;
                var when = Mcp.Str(step, "whenPage");
                var until = Mcp.Str(step, "untilPage");
                if (when != null)
                {
                    var state = await Anchors.PageState(window, stop);
                    if (!when.Equals(state.Page, StringComparison.OrdinalIgnoreCase) || !state.Foreground || state.Occluded)
                        throw new CageException("CG351", $"第 {index} 步未命中前置页面 {when}。");
                }
                JsonElement resolved = Mcp.Str(step, "target") != null
                    ? await ResolveClick(window, pixels, step, stop) : step;
                string route = Mcp.Str(resolved, "action")!;
                bool semantic = route is "ui" or "ocrclick" or "clickanchor";
                bool useOriginal = original != null && (index == 1 || when == null);
                DesktopFrames.Snapshot? baseline = index == 1 ? original : null;
                // With an explicit window and no reference frame there are no
                // client pixels to compare. Keep geometry and hit tests live.
                bool simple = !semantic && !useOriginal &&
                    action is ("key" or "text" or "move" or "scroll" or "click" or "rightclick");
                bool needBefore = index == 1 && Mcp.Str(args, "view") != "none" && (pixels || Mcp.Str(args, "view") == "frame");
                bool timed = !semantic && !useOriginal && InputGesture.Supports(action) &&
                    !step.TryGetProperty("stopWhen", out _) &&
                    Mcp.Str(step, "releaseOnPage") == null && Mcp.Str(step, "releaseOnAnchor") == null && Mcp.Flag(step, "releaseOnChange") != true;
                bool sampleBefore = waitChange || (!semantic && !useOriginal && ((!simple && !timed) || needBefore));
                if (baseline == null && sampleBefore)
                {
                    baseline = await DesktopFrames.Sample(window, stop);
                }
                if (baseline != null && baseline.Pid != target.Pid) throw new CageException("CG302", "目标进程已变化。");
                if (index == 1) before ??= baseline;
                DesktopFrames.Invalidate(window);
                if (route == "waitSignal")
                {
                    baseline ??= await DesktopFrames.Sample(window, stop);
                    trigger = await new SceneReaction(step, baseline, settings.OcrLanguage).Watch(timeout,stop);
                    if (trigger == null) throw new CageException("CG335", "未在时限内等到指定条件。");
                }
                else if (semantic)
                {
                    await Flows.Execute(route, resolved, window, settings, allowed, stop);
                }
                else if (timed)
                {
                    var area = WindowCapture.VisibleArea(window);
                    var plan = InputGesture.Parse(action, step, area);
                    await DesktopTools.Gesture(window, plan, stop, area);
                }
                else if (simple)
                {
                    await DesktopTools.WaitForInput(stop);
                    var area = WindowCapture.VisibleArea(window);
                    System.Drawing.Point? point = Mcp.DoubleArray(step, "point") is { Length: 2 } xy
                        ? WindowCapture.MapPoint(area, xy[0], xy[1]) : null;
                    await DesktopTools.FlowInput(window, action, Mcp.Str(step, "value"), point?.X, point?.Y,
                        Mcp.Num(step, "delta"), stop, area);
                }
                else
                {
                    // Coordinates from one frame may be reused only while their
                    // local pixels are still valid. A page guard can rebase them.
                    var guard = useOriginal ? original! : baseline!;
                    if (Stopwatch.GetElapsedTime(guard.Timestamp).TotalSeconds > 30)
                        throw new CageException("CG332", "队列基准帧已过期。");
                    var sent = await DesktopFrames.Apply(guard, step, stop, sampledNow: !useOriginal,
                        onSignal: hit => trigger = hit, language: settings.OcrLanguage);
                    if (!sent.Succeeded) throw new CageException("CG332", "画面已变化，停止剩余动作。");
                }
                submitted = route != "waitSignal";
                anySubmitted |= submitted;
                signal = trigger?.Id;
                if (Mcp.Flag(step,"requireSignal") == true && signal == null)
                    throw new CageException("CG335", "动作已结束，未检测到指定信号。");
                if (until != null)
                {
                    var result = await Anchors.Wait(window, [until], timeout, stop, requireBest: true);
                    if (!result.Reached) throw new CageException("CG351", $"未等到页面 {until}。");
                }
                if (waitChange && stepRegion is { } local)
                {
                    if (!await DesktopFrames.RegionChanged(baseline!, local, timeout, stop))
                        throw new CageException("CG351", "未观察到指定区域的变化。");
                }
                else if (waitChange)
                {
                    var changed = await DesktopFrames.Observe(window, baseline, timeout, false, false, false, stop);
                    using var data = JsonDocument.Parse(changed.Text);
                    if (Mcp.Flag(data.RootElement, "changed") != true || !DesktopTools.SameForeground(window, target.Pid))
                        throw new CageException("CG351", "未观察到目标窗口的有效变化。");
                }
                receipts.Add(new { index, action = Mcp.Str(args.GetProperty("steps")[index - 1], "action"), route, trigger, ms = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds });
            }
        }
        catch (Exception error) when (error is not OperationCanceledException || !caller.IsCancellationRequested || LiveFeed.Current.Value != null)
        {
            var problem = error is OperationCanceledException && LiveFeed.Current.Value != null && caller.IsCancellationRequested
                ? new CageException("CG334", "实时动作已中断，请核对最后一步的效果。")
                : error is OperationCanceledException
                ? new CageException("CG110", "队列达到时间上限，请核对最后一步效果。")
                : CageException.From(error, "CG351");
            submitted |= problem.InputStarted || OperationTiming.Current.Value?.StepDispatched == true;
            return ToolResult.From(new { ok = false, failedAt = index, submitted, anySubmitted = anySubmitted || submitted, trigger, problem.Code, problem.Message,
                steps = receipts, tookMs = clock.ElapsedMilliseconds, recovery = new { tool = "cage_operate", window } });
        }
        finally { Flows.RequireExistingFocus.Value = oldFocus; }

        stop = caller;
        var receipt = new { steps = receipts, anySubmitted, tookMs = clock.ElapsedMilliseconds };
        if (Mcp.Str(args, "view") == "none") return ToolResult.From(new { ok = true, applied = true, receipt });
        if (Mcp.Str(args, "view") is "ui" or "diff" || !pixels && original == null && Mcp.Str(args, "view") != "frame")
        {
            try
            {
                var view = await Inspect(window,pixels,deltaBase==null?args:JsonSerializer.SerializeToElement(new{
                    view="diff",afterRev=deltaBase,scope=ComputerUse.Scope(args)}),stop);
                return ToolResult.From(new { ok = true, applied = true, receipt,
                    observation = JsonSerializer.Deserialize<JsonElement>(view.Text) }, view.Image);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return ToolResult.From(new { ok = true, applied = true, receipt, observation = new { ok = false, error.Message } });
            }
        }
        // A client cannot reconstruct a patch from a private, unsent baseline.
        if (original == null && FrameRegion.Parse(args) == null && Mcp.Flag(args, "deltaImage") == true) before = null;
        return await DesktopFrames.AfterInput(window, before, args, receipt, stop);
    }
}
