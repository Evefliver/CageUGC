using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using CageUGC;

internal static class AutomationEvidence
{
    internal static async Task CheckPipeDeadline()
    {
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new SessionPipe(async (call, stop) =>
        {
            bool cancel = Mcp.Str(Mcp.Arguments(call), "mode") == "cancel";
            if (cancel) began.TrySetResult();
            try { await Task.Delay(cancel ? 30000 : 19000, stop); }
            catch (OperationCanceledException) { stopped.TrySetResult(); throw; }
            return ToolResult.From(new { ok = true });
        }, viewer: true);
        server.Start();
        var slow = BuiltInAssistant.Tool("cage_script", new { action = "run", name = "ugc.check-round-setup" });
        var timer = Stopwatch.StartNew();
        var reply = await SessionPipe.Request(Sessions.Current, slow, viewer: true);
        if (!reply.Succeeded || timer.ElapsedMilliseconds < 18500) throw new InvalidOperationException(reply.Text);
        Console.WriteLine($"Pipe delivered a long result after {timer.ElapsedMilliseconds} ms.");
        using var cancel = new CancellationTokenSource();
        var longCall = SessionPipe.Request(Sessions.Current, BuiltInAssistant.Tool("cage_script",
            new { action = "run", name = "ugc.check-round-setup", mode = "cancel" }), viewer: true, cancellation: cancel.Token);
        await began.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cancel.CancelAsync();
        try { await longCall; throw new InvalidOperationException("Client call did not cancel."); }
        catch (OperationCanceledException) { }
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Console.WriteLine("Closing the client pipe cancelled the in-flight server operation.");
    }

    internal static async Task Run(string cageRoot)
    {
        string root = Path.GetFullPath(cageRoot);
        var defs = Anchors.Load().Where(def => def.WindowTitle == "原神" && Path.GetDirectoryName(def.ImagePath) ==
            Path.Combine(AppContext.BaseDirectory, "Anchors")).ToArray();
        (string File, Rectangle View, string? Expected)[] cases =
        [
            ("0.6.0/genshin-03-world.jpg", Rectangle.Empty, "yx.world"),
            ("0.6.0/genshin-04-paimon-menu.jpg", Rectangle.Empty, "genshin.paimon"),
            ("0.4.1/genshin-13-paimon-scrolled2.jpg", new Rectangle(8, 0, 1280, 752), "genshin.qianxing_collapsed"),
            ("0.6.0/genshin-05-qianxing-expanded.jpg", Rectangle.Empty, "genshin.qianxing_expanded"),
            ("0.6.0/genshin-06-my-qiyu.jpg", Rectangle.Empty, "yx.local_archives"),
            ("0.6.0/genshin-07-editor-loading.jpg", Rectangle.Empty, "genshin.editor_loading"),
            ("0.6.0/genshin-08-editor-loaded.jpg", Rectangle.Empty, "yx.editor")
        ];
        bool passed = true;
        foreach (var item in cases)
        {
            using var source = new Bitmap(Path.Combine(root, "evidence", item.File));
            Rectangle view = item.View.IsEmpty ? new Rectangle(0, 0, source.Width, source.Height) : item.View;
            using var frame = new Bitmap(960, (int)Math.Round(960d * view.Height / view.Width), PixelFormat.Format32bppRgb);
            using (var graphics = Graphics.FromImage(frame))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(source, new Rectangle(0, 0, frame.Width, frame.Height), view, GraphicsUnit.Pixel);
            }
            var timer = Stopwatch.StartNew();
            List<Anchors.Hit> scores = [];
            for (int i = 0; i < 21; i++) scores = Anchors.Score(frame, defs);
            var best = Anchors.Best(scores);
            string? detected = best?.Matched == true ? best.Name : null;
            Console.WriteLine($"{item.File} -> {detected ?? "unknown"} (expect {item.Expected ?? "unknown"}, {timer.Elapsed.TotalMilliseconds / 21:F2} ms) " +
                string.Join(", ", scores.OrderByDescending(score => score.Score).Take(4).Select(score => $"{score.Name}={score.Score:F4}")));
            passed &= detected == item.Expected;
        }

        string workspace = Directory.GetParent(root)!.FullName;
        string evidence = Path.Combine(workspace, "classic-editor-study", "evidence", "sandbox-20261205");
        Environment.SetEnvironmentVariable("CAGEUGC_MILIASTRA_TOOLS", Path.Combine(workspace, "BetterUGC", "开发者版", "Tools", "Miliastra-Tools"));
        var request = BuiltInAssistant.Tool("cage_script", new
        {
            action = "run", name = "ugc.check-round-setup", gil = "farm-413-flow-20261207/qubian-41-handoff-20261207.gil",
            expected = "farm-413-flow-20261207/expected-round-setup.json"
        });
        var result = await Mcp.CallCore(request, new Settings { Projects = evidence }, false, null, CancellationToken.None);
        using var json = JsonDocument.Parse(result.Text);
        Console.WriteLine($"Round setup published sample: {result.Succeeded}; {json.RootElement.GetProperty("evidence")}");
        if (!passed || !result.Succeeded) throw new InvalidOperationException("Evidence replay failed.");
    }
}
