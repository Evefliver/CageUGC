using System.Diagnostics;
using System.Drawing;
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
        new("yx.open-editor", "editor", "进入编辑器并验证完成加载。可用 archiveName 在可见卡片和后续页中精确查找并复核名称。"),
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

    internal static void Refine(Bitmap frame, IEnumerable<AnchorDef> definitions, List<Anchors.Hit> hits)
    {
        if (frame.Width != 960 || frame.Height is < 561 or > 565) return;
        // A dark sky or snow can depress the world-template score. Require
        // independent HUD features before accepting a borderline match.
        int world = hits.FindIndex(h => h.Name == World && !h.Matched && h.Score >= .82);
        if (world >= 0 && !hits.Any(h => h.Matched) && WorldHud(frame))
            hits[world] = hits[world] with { Matched = true };
        int system=hits.FindIndex(h=>h.Name==Systems && h.Matched);
        if(system>=0)
        {
            // Settings and external systems have the same blue sidebar pill.
            // The longer title and the otherwise empty left list distinguish them.
            int title=0,otherItems=0;
            for(int y=152;y<166;y++)for(int x=265;x<278;x++)
                if(SceneMotion.Luma(frame.GetPixel(x,y).ToArgb())>110)title++;
            for(int y=194;y<265;y+=2)for(int x=225;x<292;x+=2)
                if(SceneMotion.Luma(frame.GetPixel(x,y).ToArgb())>145)otherItems++;
            if(title<7 || otherItems>24)hits[system]=hits[system] with{Matched=false};
        }
        int tile = hits.FindIndex(item => item.Name == Expanded);
        if (tile >= 0 && hits.Any(item => item.Name == Paimon && item.Matched))
        {
            var def = definitions.FirstOrDefault(item => item.Name == Expanded);
            if (def != null && Anchors.LocateRow(frame, def) is { } location)
                hits[tile] = hits[tile] with { Score = Math.Round(location.Score, 4), Matched = true, CenterY = location.CenterY };
        }

        // Level-specific assets change the left pane. Verify the fixed nine
        // dots and folder icon as additional evidence at the calibrated size.
        int editor = hits.FindIndex(hit => hit.Name == Editor && !hit.Matched);
        if (editor < 0 || hits.Any(hit => hit.Matched)) return;
        bool controls=EditorButtons(frame);
        if(controls && hits[editor].Score>=.89 ||
            EditorToolbar(frame) && (controls || EditorButtons(frame,true)))
            hits[editor]=hits[editor] with{Matched=true};
    }

    // Background terrain is visible through the semi-transparent left panel.
    // A second, independent check uses the active blue tool in the centered
    // toolbar, a dark rounded strip and at least two bright glyphs.
    internal static bool EditorToolbar(Bitmap frame)
    {
        int blue=0,dark=0,lit=0;
        for(int x=411;x<550;x+=2)
        for(int y=45;y<59;y+=2)
        {
            var c=frame.GetPixel(x,y);
            if(c.B>179 && c.B-c.R>85 && c.G>=80)blue++;
            if(c.R is >=19 and <87 && c.B-c.R is >=4 and <=49)dark++;
            if(c.R>150 && c.G>150 && c.B>150)lit++;
        }
        return blue is >=36 and <=165 && dark>=184 && lit>=12;
    }

    internal static bool EditorButtons(Bitmap frame,bool interpolated=false)
    {
        int Light(int x,int y)=>SceneMotion.Luma(frame.GetPixel(x,y).ToArgb());
        int lit=0,contrast=0;
        foreach(int y in new[]{29,33,36})
        foreach(int x in new[]{12,15,19})
        {
            int value=Light(x,y);
            if(value>(interpolated?132:155))lit++;
            contrast+=value-Light(x,31);
        }
        return lit>=8 && contrast>=9*(interpolated?39:64) && Light(45,33)>177 &&
            Light(39,33)<138 && Light(53,33)<138 && Light(15,27)<124;
    }

    private static bool WorldHud(Bitmap image)
    {
        int light = 0,health = 0,icons = 0;
        for(int y=34;y<=60;y+=2)
        for(int x=14;x<=47;x+=2)
            if (SceneMotion.Luma(image.GetPixel(x,y).ToArgb()) > 221) light++;
        for(int y=522;y<535;y++)
        for(int x=410;x<490;x+=2)
        {
            var p=image.GetPixel(x,y);
            if(p.G>150 && p.G-p.B>80 && p.R>80) health++;
        }
        for(int j=0;j<6;j++)
        {
            int pixels=0;
            for(int y=34;y<60;y+=2)
            for(int x=705+41*j;x<735+41*j;x+=2)
                if (SceneMotion.Luma(image.GetPixel(x,y).ToArgb())>214) pixels++;
            if (pixels is >= 18 and <= 170) icons++;
        }
        return light is >= 35 and <= 190 && icons>=4 && health>=40;
    }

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
            // The official node editor can take focus while the selected
            // level opens. Only restore this specific game after our own open.
            bool loading=pages.Length==1 && pages[0]==Editor && timeout>=30000;
            long end=started.ElapsedMilliseconds+timeout;
            int attempts=0;
            Anchors.WaitResult result;
            do
            {
                int left=Math.Max(100,(int)(end-started.ElapsedMilliseconds));
                result=await Anchors.Wait(window,pages,loading?Math.Min(1250,left):left,stop,requireBest:true,definitions:defs);
                state=result.State;
                if(!loading)break;
                if(!DesktopTools.IsForeground(window))
                {
                    var active=DesktopTools.ForegroundTarget();
                    if(active.Process!="BeyondEditor" || ++attempts>2)
                        throw new CageException("CG352","打开存档后前台已更换。请先查看窗口，勿重复打开。");
                    DesktopProtection.Recheck.Value?.Invoke();
                    await Flows.EnsureForeground(window,stop);
                    steps.Add(new {action="returnFromSandbox",atMs=started.ElapsedMilliseconds});
                    continue;
                }
                if(result.Reached && state is {Foreground:true,Occluded:false})break;
            }while(started.ElapsedMilliseconds<end);
            if(loading && state is not {Foreground:true,Occluded:false})
                throw new CageException("CG352","存档已请求打开，前台仍未回到原神。");
            if (!result.Reached)
                throw new CageException("CG352", $"等待 {(pages.Length==0?"可识别页面":string.Join(" / ", pages))} 超时，最后识别为 {state?.Page ?? "未知"}。{result.CaptureError}");
        }

        async Task Send(string action, double x = 0, double y = 0)
        {
            string? before = state?.Page;
            await Flows.EnsureForeground(window, stop);
            var area = WindowCapture.InputArea(window);
            if (state is not { Foreground:true, Occluded:false, Viewport: { Supported:true } viewport })
                throw new CageException("CG352", "需要原神前台及已校准的渲染区域。");
            if (action != "key")
            {
                var mapped = viewport.Point(x,y);
                x = mapped[0]; y = mapped[1];
            }
            var point = WindowCapture.MapPoint(area, x, y);
            await DesktopTools.FlowInput(window, action, action == "key" ? "Escape" : null, point.X, point.Y,
                action == "scroll" ? -1200 : null, stop, area);
            steps.Add(new { page = before, action, x, y, atMs = started.ElapsedMilliseconds });
        }

        async Task ScrollMenu()
        {
            var area = WindowCapture.VisibleArea(window);
            if (state is not { Foreground:true, Occluded:false, Viewport: { Supported:true } viewport } ||
                state.Page is not (Paimon or Collapsed))
                throw new CageException("CG352","请先确认派蒙菜单和滚动区域。");
            var drag = JsonSerializer.SerializeToElement(new { point = viewport.Point(376d/960, 250d/563),
                toPoint = viewport.Point(376d/960, 544d/563), holdMs = 70, durationMs = 225, releaseDelayMs = 40 });
            await DesktopTools.Gesture(window, InputGesture.Parse("drag", drag, area), stop, area);
            steps.Add(new { page = state?.Page, action = "scrollbar", atMs = started.ElapsedMilliseconds });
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
                            if (scroll == 0) await ScrollMenu();
                            else await Send("scroll", 0.2315, 0.659);
                            var next = await Anchors.Wait(window, [Collapsed, Expanded], 320, stop, requireBest: true, definitions: defs);
                            state = next.State ?? state;
                            if (next.Reached) break;
                            if (state?.Page is null) await WaitFor(2000, Paimon, Collapsed, Expanded);
                        }
                        if (state?.Page == Paimon) throw new CageException("CG352", "滚动后仍无法识别千星奇域分区。");
                        break;
                    case Collapsed when page is not ("save_exit" or "close_paimon"):
                        await Send("click", 0.0926, 0.947);
                        var opened = await Anchors.Wait(window, [Expanded], 650, stop, requireBest: true, definitions: defs);
                        state = opened.State;
                        if (!opened.Reached)
                        {
                            if (state?.Page is not (Paimon or Collapsed))
                                throw new CageException("CG352", "派蒙菜单已改变，请重新观察。");
                            await ScrollMenu();
                            await WaitFor(2500, Expanded);
                        }
                        break;
                    case Expanded when page is not ("save_exit" or "close_paimon"):
                        double TileY(Anchors.State screen) => screen.Pages.First(p => p.Name == Expanded).CenterY ?? .928;
                        double y = TileY(state!);
                        await Task.Delay(85, stop);
                        state = await Anchors.PageState(window, stop, defs);
                        if (state.Page != Expanded || !state.Foreground || state.Occluded || Math.Abs(TileY(state) - y) > .008)
                            throw new CageException("CG352", "我的奇域入口仍在滚动或已被遮挡，请重新观察。");
                        await Send("click", .3465, TileY(state));
                        await WaitFor(18000, Archives);
                        break;
                    case Archives when target is Editor or Drawer or Systems or Achievement:
                        var chosen = await ArchiveGrid.Find(window,archiveName,CloneAudio.Number(args,"maxPages",4,1,12),settings,stop);
                        if (WindowCapture.VisibleArea(window)!=chosen.Area) throw new CageException("CG352","存档页面已变化。");
                        var hit = WindowCapture.MapPoint(chosen.Area,chosen.Card.Edit[0],chosen.Card.Edit[1]);
                        await DesktopTools.FlowInput(window,"click",null,hit.X,hit.Y,null,stop,chosen.Area);
                        verifiedArchive = archiveName;
                        steps.Add(new { page = Archives, action = "edit", index = chosen.Page, chosen.Card.Row, chosen.Card.Column,
                            atMs=started.ElapsedMilliseconds });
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
