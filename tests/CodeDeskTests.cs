using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CageUGC;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class CodeDeskTests
{
    private static IEnumerable<T> All<T>(DependencyObject node)
    {
        if (node is T value) yield return value;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var child in All<T>(VisualTreeHelper.GetChild(node, i))) yield return child;
    }

    internal static void Click(DependencyObject root, string label)
    {
        var button = All<Button>(root).FirstOrDefault(b => b.Content as string == label)
            ?? throw new Exception("Missing button " + label);
        if (!button.IsEnabled) throw new Exception("Disabled button " + label);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    internal static void Capture(FrameworkElement view, string file)
    {
        view.UpdateLayout();
        var image = new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
        image.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Open(file,FileMode.CreateNew);
        encoder.Save(output);
    }

    internal static async Task Run(MainWindow viewer, string output)
    {
        if (File.Exists(Path.Combine(Store.Root, "team.json"))) throw new Exception("Use a clean test output directory.");
        var team = TeamOptions.Update(current => current with { Enabled = true, BuiltIn = true, Key = TeamOptions.Token(),
            Workers = new() { ["test-worker"] = TeamOptions.Token() } });
        var local = team.LocalOperator();
        SharedWork.Run(local, JsonSerializer.SerializeToElement(new {action="write",key="review",revision=0,text="Check the sample project."}));
        viewer.CollaborationNavButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(280);
        var page = All<CodeDeskPage>(viewer).Single();
        try
        {
            Click(page, "从共享资料选择");
            await Task.Delay(180);
            var grid = All<DataGrid>(viewer).First(g=>g.IsVisible && g.Items.Count>0);
            grid.SelectedIndex=0;
            Click(viewer, "用于 AI 任务");
            await Task.Delay(200);
            if (!All<TextBox>(page).Any(b => b.Text == "Check the sample project.")) throw new Exception("Draft import");
            Capture(viewer,Path.Combine(output, "project.png"));
            Ui.ApplyTheme(AppearanceMode.Dark);
            viewer.Width=790;
            await Task.Delay(150);
            Capture(viewer,Path.Combine(output,"project-dark.png"));
            viewer.Width=1260;
            Ui.ApplyTheme(AppearanceMode.Light);
            await Task.Delay(180);
            Click(page,"连接 AI");
            var timer=System.Diagnostics.Stopwatch.StartNew();
            while (timer.Elapsed.TotalSeconds < 55 && !All<Button>(page).Any(b=>b.Content as string is "停止" or "连接 AI" && b.IsEnabled && b.IsVisible))
                await Task.Delay(250);
            if (!page.Running || !All<WebView2>(page).Any())
                throw new Exception("Server start: " + string.Join(" ", All<TextBlock>(page).Where(t=>t.Text.Contains("CG")||t.Text.Contains("失败")).Select(t=>t.Text)));
            var web=All<WebView2>(page).Single();
            for (int i=0;i<100;i++)
            {
                await Task.Delay(150);
                if (web.Source is { IsLoopback:true } src && src.AbsolutePath!="/pair" && src.Fragment.Length==0) break;
            }
            await Task.Delay(2000);
            if (web.Source is not { IsLoopback:true } url || url.Fragment.Length!=0 || url.AbsolutePath=="/pair")
                throw new Exception("Pairing incomplete");
            Console.WriteLine($"Local client loaded on loopback. Server + pairing took {timer.ElapsedMilliseconds} ms.");
            using (var file=File.Open(Path.Combine(output,"client.png"),FileMode.CreateNew))
                await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
            Click(page, "返回调度");
            await Task.Delay(1600);
            var first = All<DataGrid>(page).First().Items.OfType<CodeDesk.Conversation>().First();
            if (first.Route == null) throw new Exception("Missing local conversation route");
            var roster = All<ComboBox>(page).Single(b=>b.Items.Contains("test-worker"));
            roster.SelectedItem="test-worker";
            Click(page,"关联会话");
            await Task.Delay(1250);
            if (All<DataGrid>(page).First().Items.OfType<CodeDesk.Conversation>().First().Worker!="test-worker")
                throw new Exception("Session association not persisted");
            async Task SwitchTo(string instance, string target)
            {
                var pickers = All<ComboBox>(page).Where(c=>c.IsEditable).ToArray();
                if (pickers.Length != 2 || string.IsNullOrWhiteSpace(pickers[0].Text) ||
                    pickers.Any(c=> c.Template.FindName("PART_EditableTextBox",c) is not TextBox {IsVisible:true}))
                    throw new Exception("Provider fields not editable");
                pickers[0].Text = instance;
                pickers[1].Text = target;
                _ = viewer.Dispatcher.BeginInvoke(() =>
                {
                    var dialog = Application.Current.Windows.OfType<Window>().Single(w=>w.IsVisible && w != viewer);
                    Click(dialog,"切换");
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Click(page,"切换当前会话模型");
                for (int i=0;i<90;i++)
                {
                    await Task.Delay(120);
                    if (All<DataGrid>(page).First().Items.OfType<CodeDesk.Conversation>().Any(t=>t.Id==first.Id && t.Provider==instance && t.Model==target))
                    {
                        Console.WriteLine("PASS switch + readback " + instance + " / " + target);
                        return;
                    }
                }
                throw new Exception("Model switch not confirmed");
            }
            string alternate = first.Model=="gpt-5.4" ? "gpt-5.3-codex" : "gpt-5.4";
            await SwitchTo(Environment.GetEnvironmentVariable("CAGE_TEST_PROVIDER") ?? first.Provider,
                Environment.GetEnvironmentVariable("CAGE_TEST_MODEL") ?? alternate);
            await SwitchTo(first.Provider,first.Model);
            await Task.Delay(250);
            Capture(viewer,Path.Combine(output, "handoff.png"));
            CodeDeskPage.SendHandoff("test-worker", first, "test summary");
            var receiver=CageActor.Configured("test-worker","worker",team.Workers["test-worker"]);
            var mail=JsonSerializer.Serialize(SharedWork.Run(receiver,JsonSerializer.SerializeToElement(new {action="poll"})),Store.Wire);
            if (!mail.Contains("test summary") || !mail.Contains(first.Id) || mail.Contains("credential") || mail.Contains("http"))
                throw new Exception("Local handoff not scoped");
            Console.WriteLine("PASS T3 project, draft, thread listing and shared handoff. No model message sent.");
            Click(page,"身份与许可");
            await Task.Delay(250);
            var rosterGrid = All<DataGrid>(viewer).First(t=>t.IsVisible);
            rosterGrid.SelectedIndex = 0;
            Click(viewer,"查看会话");
            await Task.Delay(1800);
            if (All<DataGrid>(page).First().SelectedItem is not CodeDesk.Conversation { Worker: "test-worker" })
                throw new Exception("No return to worker session.");
            Console.WriteLine("PASS roster to current AI session");
            Click(page, "进入选中对话");
            await Task.Delay(1800);
            if (web.Source is not { IsLoopback:true } || !web.IsVisible) throw new Exception("Local chat inaccessible");
            Console.WriteLine("Chat navigation " + (web.Source.AbsolutePath == first.Route ? "matching thread" :
                web.Source.AbsolutePath == "/welcome" ? "onboarding" : "local route"));
            Click(page, "接入管理");
            await Task.Delay(1800);
            if (!web.Source.IsLoopback) throw new Exception("Provider view not local");
            Console.WriteLine("Provider navigation " + (web.Source.AbsolutePath == "/settings/providers" ? "providers" :
                web.Source.AbsolutePath == "/welcome" ? "onboarding" : "local route"));
            using (var file=File.Open(Path.Combine(output,"providers.png"),FileMode.CreateNew))
                await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);
        }
        finally { page.Dispose(); }
        if (page.Running) throw new Exception("service still running");
    }
}
