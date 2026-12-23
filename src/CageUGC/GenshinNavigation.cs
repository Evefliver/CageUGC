using System.Diagnostics;
using System.Text.Json;

namespace CageUGC;

internal static class GenshinNavigation
{
    private const string World = "yx.world", Paimon = "genshin.paimon", Collapsed = "genshin.qianxing_collapsed",
        Expanded = "genshin.qianxing_expanded", Archives = "yx.local_archives", Editor = "yx.editor",
        Drawer = "yx.drawer", Systems = "yx.ext_system", Achievement = "yx.ach_dialog", SavePrompt = "yx.save_prompt",
        Loading = "genshin.editor_loading";

    internal static readonly string[] Pages =
        ["focus", "paimon", "qianxing", "my_qiyu", "editor", "drawer", "external_system", "achievement", "close_paimon", "save_exit"];

    internal sealed record Operation(string Name, string Page, string Description);
    internal static readonly Operation[] Workflows =
    [
        new("genshin.focus", "focus", "切到原神窗口。"),
        new("genshin.paimon", "paimon", "从游戏世界打开派蒙菜单，菜单已打开时直接返回。"),
        new("genshin.close_paimon", "close_paimon", "关闭派蒙菜单并确认返回游戏世界。"),
        new("genshin.qianxing", "my_qiyu", "通过派蒙菜单导航到我的奇域并验证本地存档列表。"),
        new("genshin.editor", "editor", "在已识别的页面继续导航并等待千星编辑器加载。")
    ];
    internal static readonly Operation[] Scripts =
    [
        new("yx.open-local-archives", "my_qiyu", "识别原神当前页面并打开本地存档列表。需要离开正在编辑的存档时，使用 yx.save-exit。"),
        new("yx.open-editor", "editor", "进入编辑器并验证完成加载。可用 archiveName 核对本地列表首张卡片的完整名称。"),
        new("yx.open-system-menu", "drawer", "从编辑器进入系统菜单。"),
        new("yx.open-external-system", "external_system", "从编辑器进入外部系统管理。"),
        new("yx.open-achievement", "achievement", "进入外部系统管理后打开默认成就编辑框。"),
        new("yx.save-exit", "save_exit", "从原神编辑器界面保存并退出到游戏世界，按实际确认框决定是否点击保存。")
    ];

    internal static string Window(JsonElement args)
    {
        string? window = Mcp.Str(args, "window") ?? Flows.FindWindow("YuanShen", null) ?? Flows.FindWindow("GenshinImpact", null);
        if (string.IsNullOrWhiteSpace(window)) throw new CageException("CG352", "找不到原神窗口。可先调用 cage_launch {app:'game'}。");
        window = window.Trim();
        return window.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? window[2..] : window;
    }

    private static AnchorDef[] Definitions() => Anchors.Load().Where(d => d.Name.StartsWith("yx.", StringComparison.OrdinalIgnoreCase) ||
        d.Name.StartsWith("genshin.", StringComparison.OrdinalIgnoreCase)).ToArray();

    internal static Task<Anchors.State> State(JsonElement args, CancellationToken stop) => Anchors.PageState(Window(args), stop, Definitions());

    internal static async Task<ToolResult> Open(string page, JsonElement args, Settings settings, bool inputAllowed, CancellationToken stop)
    {
        if (!Pages.Contains(page, StringComparer.Ordinal))
            throw new CageException("CG352", $"未知原神页面「{page}」。可用页面：{string.Join("、", Pages)}。");
        string window = Window(args);
        if (page == "focus")
        {
            await Flows.EnsureForeground(window, stop);
            return ToolResult.From(new { ok = true, window, page, switched = true });
        }

        Flows.RequireInput(inputAllowed);
        string target = page switch
        {
            "paimon" => Paimon, "close_paimon" or "save_exit" => World, "qianxing" or "my_qiyu" => Archives,
            "editor" => Editor, "drawer" => Drawer, "external_system" => Systems, "achievement" => Achievement,
            _ => throw new CageException("CG352", "未知原神页面。")
        };
        string? archiveName = Mcp.Str(args, "archiveName")?.Trim();
        if (archiveName is { Length: 0 or > 128 }) throw new CageException("CG352", "archiveName 需要 1–128 个字符。");
        var defs = Definitions();
        var started = Stopwatch.StartNew();
        var steps = new List<object>();
        Anchors.State? state = null;
        string? verifiedArchive = null;

        ToolResult Report(bool ok, string? message = null, string? code = null) => ToolResult.From(new
        {
            ok, window, requested = page, page = state?.Page, verifiedArchive, state, steps, code, message,
            tookMs = started.ElapsedMilliseconds, recovery = ok ? null : new { tool = "cage_genshin_state", arguments = new { window } }
        });

        async Task WaitFor(int timeout, params string[] pages)
        {
            var result = await Anchors.Wait(window, pages, timeout, stop, requireBest: true, definitions: defs);
            state = result.State;
            if (!result.Reached)
                throw new CageException("CG352", $"等待 {string.Join(" / ", pages)} 超时，最后识别为 {state?.Page ?? "未知"}。{result.CaptureError}");
        }

        async Task Send(string action, double x = 0, double y = 0)
        {
            string? before = state?.Page;
            await Flows.EnsureForeground(window, stop);
            var area = WindowCapture.InputArea(window);
            if ((double)area.Width / area.Height is < 1.64 or > 1.80)
                throw new CageException("CG352", "当前窗口比例超出已校准范围。请用 cage_window_view 检查窗口几何。");
            var point = WindowCapture.MapPoint(area, x, y);
            await DesktopTools.FlowInput(window, action, action == "key" ? "Escape" : null, point.X, point.Y,
                action == "scroll" ? -1200 : null, stop, area);
            steps.Add(new { page = before, action, x, y, atMs = started.ElapsedMilliseconds });
        }

        async Task VerifyFirstArchive()
        {
            if (archiveName is null) return;
            await Flows.EnsureForeground(window, stop);
            var area = WindowCapture.InputArea(window);
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(stop);
            budget.CancelAfter(3500);
            object recognition;
            try
            {
                while (true)
                {
                    try
                    {
                        recognition = await DesktopTools.Recognize(window, settings, false, budget.Token,
                            [0.28, 0.16, 0.169, 0.043], flow: true);
                        break;
                    }
                    catch (CageException error) when (error.Code == "CG301") { await Task.Delay(200, budget.Token); }
                }
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            { throw new CageException("CG352", "核对第一张存档名称超时。"); }
            var data = JsonSerializer.SerializeToElement(recognition, Store.Wire);
            var text = Mcp.Str(data.GetProperty("recognition"), "text") ?? "";
            if (!OcrTargets.Normalize(text).Equals(OcrTargets.Normalize(archiveName), StringComparison.Ordinal) ||
                WindowCapture.InputArea(window) != area)
                throw new CageException("CG352", $"首张存档的识别名称「{text}」与指定名称不符。");
            verifiedArchive = archiveName;
        }

        try
        {
            await Flows.EnsureForeground(window, stop);
            state = await Anchors.PageState(window, stop, defs);
            if (!state.Matched) await WaitFor(4500);
            if (archiveName is not null && state?.Page is Editor or Drawer or Systems or Achievement)
                throw new CageException("CG352", "编辑器已打开，无法从该页面核对存档名称。可先从本地存档列表选档。");
            for (int transition = 0; transition < 12; transition++)
            {
                stop.ThrowIfCancellationRequested();
                string? current = state?.Page;
                if (current == target || target == Paimon && current is Collapsed or Expanded)
                    return Report(true);
                switch (current)
                {
                    case World when page is not ("save_exit" or "close_paimon"):
                        await Send("key");
                        await WaitFor(6000, Paimon, Collapsed, Expanded);
                        break;
                    case Paimon or Collapsed or Expanded when page == "close_paimon":
                        await Send("key");
                        await WaitFor(6000, World);
                        break;
                    case Paimon when page is not ("save_exit" or "close_paimon"):
                        for (int scroll = 0; scroll < 8 && state?.Page == Paimon; scroll++)
                        {
                            await Send("scroll", 0.2315, 0.659);
                            var next = await Anchors.Wait(window, [Collapsed, Expanded], 320, stop, requireBest: true, definitions: defs);
                            state = next.State ?? state;
                            if (next.Reached) break;
                            if (state?.Page is null) await WaitFor(2000, Paimon, Collapsed, Expanded);
                        }
                        if (state?.Page == Paimon) throw new CageException("CG352", "滚动后仍无法识别千星奇域分区。");
                        break;
                    case Collapsed when page is not ("save_exit" or "close_paimon"):
                        await Send("click", 0.0926, 0.947);
                        await WaitFor(5500, Expanded);
                        break;
                    case Expanded when page is not ("save_exit" or "close_paimon"):
                        await Send("click", 0.3465, 0.928);
                        await WaitFor(18000, Archives);
                        break;
                    case Archives when target is Editor or Drawer or Systems or Achievement:
                        await VerifyFirstArchive();
                        await Send("click", 0.41186, 0.32447);
                        await WaitFor(50000, Editor);
                        break;
                    case Loading when archiveName is null && target is Editor or Drawer or Systems or Achievement:
                        await WaitFor(50000, Editor);
                        break;
                    case Editor when target is Drawer or Systems or Achievement || page == "save_exit":
                        await Send("click", 0.01248, 0.05585);
                        await WaitFor(6500, Drawer);
                        break;
                    case Drawer when target is Systems or Achievement:
                        await Send("click", 0.18175, 0.27394);
                        await WaitFor(9000, Systems);
                        break;
                    case Systems when target == Achievement:
                        await Send("click", 0.75429, 0.63697);
                        await WaitFor(7500, Achievement);
                        break;
                    case Drawer when page == "save_exit":
                        await Send("click", 0.0195, 0.96676);
                        await WaitFor(18000, World, SavePrompt);
                        break;
                    case SavePrompt when page == "save_exit":
                        await Send("click", 0.5624, 0.57846);
                        await WaitFor(30000, World);
                        break;
                    case Achievement or Systems or Drawer when target == Editor || page == "save_exit":
                        await Send("key");
                        await WaitFor(5500, current switch { Achievement => [Systems, Editor], Systems => [Editor, Drawer], _ => [Editor] });
                        break;
                    default:
                        return Report(false, $"当前页 {current ?? "未知"} 没有通往 {target} 的已验证路径。", "CG352");
                }
            }
            return Report(false, "导航达到最大步骤数。", "CG352");
        }
        catch (CageException error)
        {
            return Report(false, error.Message, error.Code);
        }
    }
}
