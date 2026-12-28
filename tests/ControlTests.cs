using System.Drawing;
using System.IO;
using System.Text.Json;
using CageUGC;

internal static class ControlTests
{
    internal static async Task Run(Action<bool, string> check, Action<Action, string, string> reject)
    {
        static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
        check(Mcp.RevokesInput("cage_input_mode", Json(new { enabled = false })) &&
            !Mcp.RevokesInput("cage_input_mode", Json(new { enabled = true })) &&
            !Mcp.RevokesInput("cage_input_mode", Json(new { enabled = "false" })) &&
            !Mcp.RevokesInput("cage_input", Json(new { enabled = false })), "only explicit permission revocation can interrupt the queue");
        var play = DesktopOperation.Plan(Json(new { profile = "playtest", steps = new object[]
        {
            new { action = "key", value = "Q" },
            new { action = "look", dx = 23, dy = -10 },
            new { action = "combo", value = "W+D", dx = 38, tap = "Space", releaseOnAnchor = "prompt" }
        }}));
        DesktopOperation.Validate(play, true);
        check(Mcp.Num(play[0], "durationMs") == 60 && Mcp.Str(play[0], "action") == "keyhold",
            "timed key edges and queued relative camera movement");
        reject(() => DesktopOperation.Validate(Json(new[] { new { action = "look", dx = 5, releaseOnChange = true } }), true),
            "CG351", "visual stop requires a region");
        reject(() => FrameRegion.Parse(Json(new {region = new[] {.1,.2,1,.4}})), "CG304", "region cannot exceed the frame");
        var point = new[] { .2, .6 };
        var steps = Json(new object[]
        {
            new { action = "click", target = "确定", whenPage = "confirm", untilPage = "done" },
            new { action = "keyhold", value = "W+D", durationMs = 900, releaseOnPage = "arrival" },
            new { action = "drag", point, toPoint = new[] { .6, .8 } },
            new { action = "click", point, waitChange = true }
        });
        DesktopOperation.Validate(steps, true);
        check(AutomationJournal.PreviewWorthy("cage_operate", Json(new { steps })) &&
            !AutomationJournal.PreviewWorthy("cage_operate", Json(new { window = "A" })), "preview only for action batches");
        check(DesktopOperation.UsesPixels("YuanShen") && DesktopOperation.UsesPixels("BetterUGC") &&
            !DesktopOperation.UsesPixels("notepad"), "auto route selection");
        reject(() => DesktopOperation.Validate(steps, false), "CG309", "batch respects input authorization");
        reject(() => DesktopOperation.Validate(Json(new object[] { new { action = "click", point },
            new { action = "click", point, target = "确定" } }), true), "CG351", "ambiguous later target rejected before dispatch");
        reject(() => DesktopOperation.Validate(Json(new[] { new { action = "click", point, releaseOnPage = "p" } }), true),
            "CG351", "reject nonsensical stop condition");
        reject(() => DesktopOperation.Validate(Json(Enumerable.Repeat(new { action = "click", point }, 17)), true),
            "CG351", "bounded queue");
        reject(() => DesktopOperation.Validate(Json(new[] { new { action = "click", point, untilPage = "" } }), true),
            "CG351", "empty condition rejected");
        reject(() => DesktopOperation.Validate(Json(new[] { new { action = "click", point = new[] { 1.1, .2 } } }), true),
            "CG351", "out of view coordinates refused");
        var oldPixels = new int[8000];
        var nextPixels = new int[8000];
        nextPixels[73 * 100 + 98] = 0xffffff;
        var patch = DesktopFrames.ChangedBounds(oldPixels, nextPixels, 100, 80);
        check(patch.Contains(98, 73) && patch.Right == 100 && patch.Bottom == 80 && patch.Width < 20,
            "small changes are padded and clipped to image");
        nextPixels[0] = 1;
        check(DesktopFrames.ChangedBounds(oldPixels, nextPixels, 100, 80) == new Rectangle(0, 0, 100, 80),
            "widely separated changes produce a full frame");
        check(VisionPace.Interval(8, 0, false) < VisionPace.Interval(8, 3, false) &&
            VisionPace.Interval(60, 0, true) > VisionPace.Interval(60, 0, false) &&
            VisionPace.Interval(900, 30, true) <= 750, "adaptive capture pacing and bounded pressure backoff");
        var keys = new List<bool>();
        var plan = InputGesture.Parse("keyhold", Json(new { value = "W", durationMs = 2000 }));
        Task Hold(CancellationToken stop) => plan.Run("test", _ => { }, _ => { }, (_, down) => keys.Add(down), stop);
        await DesktopFrames.ReleaseOnSignal(Hold, _ => Task.FromResult(true), CancellationToken.None);
        check(keys.SequenceEqual(new[] { true, false }), "local visual signal releases held key before return");
        keys.Clear();
        using var pause = new CancellationTokenSource();
        try
        {
            await DesktopFrames.ReleaseOnSignal(Hold, _ => { pause.Cancel(); return Task.FromResult(false); }, pause.Token);
            throw new Exception("pause ignored");
        }
        catch (OperationCanceledException) { check(keys.SequenceEqual(new[] { true, false }), "pause releases input during observation"); }
        keys.Clear();
        try
        {
            await DesktopFrames.ReleaseOnSignal(Hold, _ => Task.FromException<bool>(new CageException("CG330", "fixture")), default);
            throw new Exception("failure ignored");
        }
        catch (CageException e) { check(e.Code == "CG330" && keys.SequenceEqual(new[] { true, false }), "capture failure releases keys"); }
        int grabs = 0;
        bool drawChange = false;
        Task<WindowCapture.NativeGrab> Synthetic(string? window, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            grabs++;
            var image = new Bitmap(160, 100, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using var painter = Graphics.FromImage(image);
            painter.Clear(Color.Black);
            if (drawChange) painter.FillRectangle(Brushes.White, 48, 32, 25, 18);
            return Task.FromResult(new WindowCapture.NativeGrab { Image = image, Hwnd = (IntPtr)123, Pid = 10,
                Foreground = true, Frame = new Rectangle(0, 0, 160, 100), Area = new Rectangle(0, 0, 160, 100) });
        }
        var first = await DesktopFrames.ObserveCore("7B", null, 0, true, true, false, default, 0, Synthetic);
        string firstId = JsonSerializer.Deserialize<JsonElement>(first.Text).GetProperty("frame").GetString()!;
        var reference = DesktopFrames.Find(firstId)!;
        var same = await DesktopFrames.ObserveCore("7B", reference, 0, true, true, false, default, 0, Synthetic);
        check(same.Image == null && same.Text.Contains(firstId), "unchanged observation sends no duplicate image");
        DesktopFrames.Invalidate("7B");
        var renewed = await DesktopFrames.ObserveCore("7B", reference, 0, true, true, true, default, 0, Synthetic);
        check(renewed.Image == null && !renewed.Text.Contains(firstId) && DesktopFrames.Find(firstId) == null,
            "consumed frame is replaced after an unchanged action");
        drawChange = true;
        grabs = 0;
        var changed = await DesktopFrames.ObserveCore("7B", reference, 500, true, true, true, default, 25, Synthetic);
        var result = JsonSerializer.Deserialize<JsonElement>(changed.Text);
        var area = result.GetProperty("patch");
        using var buffer = new MemoryStream(Convert.FromBase64String(changed.Image!));
        using var tile = new Bitmap(buffer);
        check(result.GetProperty("settled").GetBoolean() && grabs >= 2 && area.GetProperty("after").GetString() == firstId &&
            tile.Width == area.GetProperty("width").GetInt32() && tile.Width < 160 && area.GetProperty("x").GetInt32() == 40 &&
            result.GetProperty("width").GetInt32() == 160, "stable patch has a base frame and full-image coordinates");
        DesktopFrames.Invalidate("7B");
        var left = new FrameRegion(0, 0, .2, .6);
        var right = new FrameRegion(.25, .25, .5, .6);
        var quiet = await DesktopFrames.ObserveCore("7B", reference, 0, true, false, false, default, 0, Synthetic, left);
        check(quiet.Image == null && quiet.Text.Contains(firstId), "outside animation ignored");
        var local = await DesktopFrames.ObserveCore("7B", reference, 0, true, false, false, default, 0, Synthetic, right);
        using var localBytes = new MemoryStream(Convert.FromBase64String(local.Image!));
        using var localTile = new Bitmap(localBytes);
        check(localTile.Width == 80 && localTile.Height == 60, "local response sizes and motion");
        var def = Anchors.Load().Single(x => x.Name == "genshin.qianxing_expanded");
        using var menu = new Bitmap(960, 563);
        using var tileIcon = new Bitmap(def.ImagePath);
        using (var g = Graphics.FromImage(menu))
        {
            g.Clear(Color.White);
            g.DrawImage(tileIcon, 299, 254, 63, 45);
        }
        var located = Anchors.LocateRow(menu, def);
        check(located != null && Math.Abs(located.Value.CenterY - .491) < .006, "menu tile tracks shifted row");
        using (var g = Graphics.FromImage(menu)) g.DrawImage(tileIcon, 299, 420, 63, 45);
        check(Anchors.LocateRow(menu, def) == null, "duplicate menu rows fail closed");
        var timing = new OperationTiming();
        var sample = ToolResult.From(new { ok = true, privateText = "private-data" }) with { Timing = timing.Finish() };
        var transport = JsonSerializer.Deserialize<ToolResult>(JsonSerializer.Serialize(sample, Store.Wire), Store.Wire)!;
        check(transport.Timing != null && transport.Timing.WorkerMs >= 0, "worker stage timings survive pipe serialization");
        for (int n = 0; n < 130; n++) OperationTiming.Record("test", transport, 0, 0, 0);
        var report = OperationTiming.Report(Json(new { limit = 128 }));
        check(JsonDocument.Parse(report.Text).RootElement.GetProperty("count").GetInt32() == 128 &&
            !report.Text.Contains("private-data"), "timing history bounded and payload-free");
    }
}
