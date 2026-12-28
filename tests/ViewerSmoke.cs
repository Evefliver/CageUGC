using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using CageUGC;

internal static class ViewerSmoke
{
    internal static Task Run(string nodeScript)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                Ui.Install(app);
                var window = new MainWindow(worker: false, oneClick: false)
                {
                    ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000, Top = -20000, Width = 1160, Height = 730
                };
                window.Loaded += async (_, _) =>
                {
                    try
                    {
                        if (window.Icon is not BitmapSource { PixelWidth: 256, PixelHeight: 256 })
                            throw new Exception("Window icon did not resolve to the packaged CageUGC artwork.");
                        var start = new ProcessStartInfo("node.exe") { UseShellExecute = false, CreateNoWindow = true,
                            RedirectStandardOutput = true, RedirectStandardError = true };
                        start.ArgumentList.Add(nodeScript);
                        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "CageUGC.exe"));
                        using var child = Process.Start(start)!;
                        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                        var stdout = child.StandardOutput.ReadToEndAsync(stop.Token);
                        var stderr = child.StandardError.ReadToEndAsync(stop.Token);
                        try { await child.WaitForExitAsync(stop.Token); }
                        catch (OperationCanceledException) { child.Kill(); throw; }
                        if (child.ExitCode != 0) throw new Exception($"Viewer MCP integration exited {child.ExitCode}\n{await stderr}");
                        Console.Write(await stdout);
                        Capture(window, "viewer");
                        await CaptureTool(window, "设置", "settings-wide");
                        window.Width = 910;
                        window.Height = 620;
                        window.UpdateLayout();
                        Capture(window, "viewer-compact");
                        foreach (var (label, file) in new[] { ("设置", "settings"), ("文件传输", "exchange"),
                                     ("网络与抓包", "network"), ("活动日志", "logs"), ("运行库", "runtimes"),
                                     ("诊断与修复", "diagnostics"), ("多 AI 协作", "collaboration"), ("共享工作区", "shared"), ("使用声明", "usage-notice") })
                        await CaptureTool(window, label, file);
                        await CaptureTool(window, "设置", "settings-appearance", "外观");
                        CaptureAlert(window);
                        var manager = new ProcessManagerWindow(window) { ShowActivated = false };
                        manager.Show();
                        await Task.Delay(140);
                        manager.UpdateLayout();
                        if (FindGrids(manager).Sum(grid => grid.Items.Count) == 0)
                            throw new Exception("The in-app Task Manager did not list session processes.");
                        Capture(manager, "task-manager");
                        manager.Close();
                        Console.WriteLine("Workspace, maintenance, collaboration and settings views returned correctly.");
                        Ui.ApplyTheme(AppearanceMode.Dark);
                        window.UpdateLayout();
                        await Task.Delay(120);
                        Capture(window, "viewer-dark");
                        CaptureAlert(window, "alert-close-protection-dark");
                        await CaptureTool(window, "设置", "settings-appearance-dark", "外观");
                        await CaptureTool(window, "设置", "settings-dark");
                        var managerDark = new ProcessManagerWindow(window) { ShowActivated = false };
                        managerDark.Show();
                        await Task.Delay(140);
                        managerDark.UpdateLayout();
                        var darkGrid = FindGrids(managerDark).First();
                        var darkSurface = ((SolidColorBrush)Application.Current.FindResource("Surface")).Color;
                        if (darkGrid.RowBackground is not SolidColorBrush rowBrush || rowBrush.Color != darkSurface)
                            throw new Exception("Dark Task Manager row background did not follow the theme.");
                        if (darkGrid.AlternatingRowBackground is not SolidColorBrush altBrush || altBrush.Color == Colors.White)
                            throw new Exception("Dark Task Manager alternating row background leaked a light brush.");
                        Capture(managerDark, "task-manager-dark");
                        managerDark.Close();
                        foreach (var (label, file) in new[] { ("设置", "settings"), ("文件传输", "exchange"),
                                     ("网络与抓包", "network"), ("活动日志", "logs"), ("运行库", "runtimes"),
                                     ("诊断与修复", "diagnostics"), ("多 AI 协作", "collaboration"), ("共享工作区", "shared") })
                            await CaptureTool(window, label, file + "-dark");
                        Ui.ApplyTheme(AppearanceMode.Light);
                        window.UpdateLayout();
                        await Task.Delay(120);
                        Capture(window, "viewer-restored");
                    }
                    catch (Exception error) { completion.TrySetException(error); }
                    finally { window.Close(); }
                };
                app.Run(window);
                completion.TrySetResult();
            }
            catch (Exception error) { completion.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static async Task CaptureTool(Window owner, string label, string filename, string? tab = null)
    {
        async Task Navigate(string name)
        {
            var button = FindButton(owner, name) ?? throw new Exception($"No navigation item {name}");
            if (!button.IsVisible) throw new Exception("Not visible: " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            owner.UpdateLayout();
        }
        if (label=="文件传输")
        {
            await Navigate(label);
            if (owner.FindName("FilesHost") is not FrameworkElement { IsVisible:true }) throw new Exception("No transfer view");
            Capture(owner,filename);
            await Navigate("分身桌面");
            return;
        }
        if (label is "诊断与修复" or "运行库" or "活动日志" or "网络与抓包") await Navigate("诊断与维护");
        if (label=="共享工作区") { label="多 AI 协作";tab="共享工作区"; }
        if (label=="使用声明") { label="设置";tab="关于软件"; }
        if (label!="诊断与修复") await Navigate(label);
        await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        owner.UpdateLayout();
        var page = owner.FindName("PageHost") as FrameworkElement;
        if (page is null || page.Visibility != Visibility.Visible) throw new Exception($"No in-app page for {label}");
        if (((FrameworkElement)owner.FindName("MainHeader")).Visibility != Visibility.Collapsed ||
            ((FrameworkElement)owner.FindName("ViewerControls")).Visibility != Visibility.Collapsed)
            throw new Exception($"The desktop header or toolbar still takes space in {label}");
        if (tab is not null)
        {
            var tabs = FindTabs(page);
            var selected = tabs.SelectMany(t => t.Items.OfType<TabItem>()).FirstOrDefault(t => Equals(t.Header, tab))
                ?? throw new Exception("No tab " + tab);
            tabs.Single(t => t.Items.Contains(selected)).SelectedItem = selected;
            owner.UpdateLayout();
        }
        Capture(owner, filename);
        var back = FindButton(owner, "返回") ?? throw new Exception("No page 返回 button");
        back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        owner.UpdateLayout();
        if (page.Visibility == Visibility.Visible) throw new Exception("PageHost still visible after 返回");
        if (((FrameworkElement)owner.FindName("ViewerControls")).Visibility != Visibility.Visible)
            throw new Exception("Returning from a tool page did not restore the viewer toolbar.");
    }

    private static List<TabControl> FindTabs(DependencyObject node)
    {
        var found = new List<TabControl>();
        if (node is TabControl tab) found.Add(tab);
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) found.AddRange(FindTabs(VisualTreeHelper.GetChild(node, i)));
        return found;
    }

    private static List<DataGrid> FindGrids(DependencyObject node)
    {
        var found = new List<DataGrid>();
        if (node is DataGrid grid) found.Add(grid);
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) found.AddRange(FindGrids(VisualTreeHelper.GetChild(node, i)));
        return found;
    }

    private static void CaptureAlert(Window owner, string filename = "alert-close-protection")
    {
        Exception? failure = null;
        bool captured = false;
        _ = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var dialog = owner.OwnedWindows.Cast<Window>().FirstOrDefault(item => item.IsVisible && item.Title == "关闭保护 · CageUGC");
            if (dialog is null) return;
            try
            {
                dialog.UpdateLayout();
                Capture(dialog, filename);
                captured = true;
            }
            catch (Exception error) { failure = error; }
            finally { dialog.Close(); }
        });
        bool accepted = Ui.Confirm(owner, "关闭保护",
            "分身桌面（Windows 会话 13）仍在运行。\n\n退出 CageUGC 前需要先注销这个分身桌面，其中的应用和未保存内容会被关闭。\n\n是否注销分身桌面并退出？",
            "注销并退出", "保留分身", AlertKind.Warning, destructive: true);
        if (failure is not null) throw failure;
        if (!captured) throw new Exception("No visible themed confirmation dialog for 关闭保护");
        if (accepted) throw new Exception("Closing a confirmation dialog must cancel the action");
    }

    private static Button? FindButton(DependencyObject start, string label)
    {
        if (start is Button button && AutomationProperties.GetName(button) == label) return button;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(start); index++)
        {
            Button? found = FindButton(VisualTreeHelper.GetChild(start, index), label);
            if (found is not null) return found;
        }
        return null;
    }

    private static void Capture(Window window, string filename)
    {
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(Store.Root, filename + ".png"));
        encoder.Save(output);
    }
}
