using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace CageUGC;

internal static class ToolWindows
{
    internal static Action<Window>? PageHost;
    private static void Present(Window dialog)
    {
        if (PageHost is { } host) { PageHost = null; host(dialog); return; }
        dialog.ShowDialog();
    }

    private sealed record Received(string Name, string Size, DateTime Updated, string Path);
    private sealed record Activity(string Time, string Level, string Code, int Session, string Message);
    private sealed record Component(string Name, string Kind, string Version, string Status, string Location);
    private sealed record Device(string Id, string Label);

    internal static void ExchangeFiles(Window owner, bool worker)
    {
        var dialog = Ui.Dialog(owner, "文件传输", 820, 555);
        var page = Ui.Page("文件传输",
            worker ? "发送到主桌面，或保存主桌面发来的文件。" : "发送到分身，或保存分身发来的文件。");
        dialog.Content = page;
        var tools = HeaderTools(page);
        var info = Footer(page);
        var table = Ui.Grid(("文件名", "Name", 0), ("大小", "Size", 100), ("收到时间", "Updated", 155));
        page.Children.Add(table);
        var stop = BindLifetime(dialog);
        Button? save = null;
        List<Button> actions = [];
        bool busy = false;
        void Refresh()
        {
            try
            {
                var folder = Exchange.Box(worker);
                var rows = new DirectoryInfo(folder).EnumerateFiles()
                    .Where(file => !file.Name.StartsWith(".cage-", StringComparison.Ordinal) && !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .OrderByDescending(file => file.LastWriteTimeUtc).Take(300)
                    .Select(file => new Received(file.Name, SizeText(file.Length), file.LastWriteTime, file.FullName)).ToArray();
                table.ItemsSource = rows;
                Info(info, rows.Length == 0 ? "收件箱为空。" : $"共 {rows.Length} 个文件。", false);
            }
            catch (Exception error) { Info(info, CageException.From(error, "CG602").Display, true); }
        }
        async Task Transfer(string source, string target, string activity)
        {
            if (busy) return;
            busy = true;
            foreach (var action in actions) action.IsEnabled = false;
            Info(info, "正在复制文件…", false);
            try
            {
                var result = await Exchange.Copy(source, target, stop.Token);
                using var json = JsonDocument.Parse(JsonSerializer.Serialize(result, Store.Wire));
                Info(info, $"{activity} · {Mcp.Str(json.RootElement, "file")}", false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) { Info(info, CageException.From(error, "CG602").Display, true); }
            finally
            {
                busy = false;
                foreach (var action in actions) action.IsEnabled = true;
                if (save is not null) save.IsEnabled = table.SelectedItem is Received;
            }
        }
        var send = Ui.Style(SettingsWindow.Action(tools, worker ? "发送到主桌面" : "发送到分身", async () =>
        {
            try
            {
                if (SettingsWindow.Pick(Window.GetWindow(page) ?? owner, false, "所有文件|*.*") is string file)
                    await Transfer(file, Exchange.Box(!worker), "已发送");
            }
            catch (Exception error) { Info(info, CageException.From(error, "CG602").Display, true); }
        }), "Primary");
        save = SettingsWindow.Action(tools, "保存选中项", async () =>
        {
            if (table.SelectedItem is Received item && SettingsWindow.Pick(Window.GetWindow(page) ?? owner, true, "") is string folder)
                await Transfer(item.Path, folder, "已保存");
        });
        actions.AddRange([send, save, SettingsWindow.Action(tools, "刷新", Refresh)]);
        table.SelectionChanged += (_, _) => save.IsEnabled = !busy && table.SelectedItem is Received;
        save.IsEnabled = false;
        page.IsVisibleChanged += (_, _) => { if (page.IsVisible && !busy) Refresh(); };
        Present(dialog);
    }

    internal static void Network(Window owner, bool worker)
    {
        var dialog = Ui.Dialog(owner, "网络与抓包", 990, 676);
        var page = Ui.Page("网络与抓包", "当前会话的套接字和本机网卡。实时抓包由专用网卡设置控制。");
        dialog.Content = page;
        var footer = Footer(page);
        var tabs = new TabControl();
        page.Children.Add(tabs);
        var stop = BindLifetime(dialog);
        bool busy = false;

        async Task Run(string activity, Func<Task<string>> run)
        {
            if (busy) return;
            busy = true;
            tabs.IsEnabled = false;
            Info(footer, activity, false);
            try { Info(footer, await run(), false); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) { Info(footer, CageException.From(error, "CG700").Display, true); }
            finally { busy = false; tabs.IsEnabled = true; }
        }

        var sockets = Ui.Grid(("进程", "Process", 135), ("PID", "Pid", 56), ("协议", "Protocol", 55),
            ("本地地址", "Local", 0), ("远端地址", "Remote", 0), ("状态", "State", 80));
        var adapters = Ui.Grid(("网卡", "Name", 150), ("状态", "State", 70), ("地址", "Addresses", 0), ("DNS", "DnsServers", 0), ("网关", "Gateways", 0));
        async Task Refresh()
        {
            await Run("正在读取当前会话网络…", async () =>
            {
                var net = await Task.Run(NetworkTools.Snapshot, stop.Token);
                sockets.ItemsSource = net.Endpoints;
                adapters.ItemsSource = net.Adapters.Select(card => new
                {
                    card.Name, card.State, Addresses = string.Join(" / ", card.Ip),
                    DnsServers = string.Join(" / ", card.Dns), Gateways = string.Join(" / ", card.Gateway)
                }).ToArray();
                return $"会话 {net.Session} 有 {net.Endpoints.Count} 个可见端点，本机有 {net.Adapters.Length} 张网卡。";
            });
        }
        foreach (var (title, grid) in new[] { ("会话连接", sockets), ("本机网卡", adapters) })
        {
            var body = Tab(tabs, title);
            SettingsWindow.Action(HeaderTools(body), "刷新", async () => await Refresh());
            body.Children.Add(grid);
        }

        var capturePage = Tab(tabs, "实时抓包");
        var captureBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 0, 8) };
        DockPanel.SetDock(captureBar, Dock.Top);
        capturePage.Children.Add(captureBar);
        var captureActions = new WrapPanel { Margin = new(0, 0, 0, 9) };
        DockPanel.SetDock(captureActions, Dock.Top);
        capturePage.Children.Add(captureActions);
        var label = new TextBlock { Text = "抓包时长（秒）", VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
        var duration = new TextBox { Text = "15", Width = 80 };
        captureBar.Children.Add(label);
        captureBar.Children.Add(duration);
        var devices = Ui.Grid(("Npcap 网卡", "Label", 0), ("适配器标识", "Id", 0));
        SettingsWindow.Action(captureActions, "查找 Npcap 网卡", async () => await Run("正在读取 Npcap 网卡…", async () =>
        {
            var lines = await NetworkTools.Interfaces(Store.Load().Settings, stop.Token);
            devices.ItemsSource = lines.Select(line => new Device(DeviceId(line), line)).ToArray();
            return $"找到 {lines.Length} 条网卡记录。可复制专用适配器标识到设置。";
        }));
        var copyAdapter = SettingsWindow.Action(captureActions, "复制选中标识", () =>
        {
            if (devices.SelectedItem is Device { Id.Length: > 0 } device)
            {
                Clipboard.SetText(device.Id);
                Info(footer, "已复制选中网卡标识。", false);
            }
        });
        copyAdapter.IsEnabled = false;
        devices.SelectionChanged += (_, _) => copyAdapter.IsEnabled = devices.SelectedItem is Device { Id.Length: > 0 };
        var start = Ui.Style(SettingsWindow.Action(captureActions, "开始抓包", async () => await Run("正在提交抓包…", async () =>
        {
            var result = await NetworkTools.StartCapture(Store.Load().Settings, int.TryParse(duration.Text, out int value) ? value : 0, stop.Token);
            using var data = JsonDocument.Parse(JsonSerializer.Serialize(result, Store.Wire));
            return $"抓包已开始 · {Mcp.Str(data.RootElement, "file")}";
        })), "Primary");
        start.IsEnabled = worker;
        start.ToolTip = worker ? "在设置指定的专用网卡上抓包" : "在分身工作台使用实时抓包";
        capturePage.Children.Add(devices);

        var analysis = Tab(tabs, "文件分析");
        var filterPanel = new StackPanel();
        DockPanel.SetDock(filterPanel, Dock.Top);
        analysis.Children.Add(filterPanel);
        var filter = SettingsWindow.Field(filterPanel, "TShark 显示过滤器", "", hint: "可选。例如 dns 或 tcp。");
        var analysisTools = SettingsWindow.Row(filterPanel);
        var selectedFile = Ui.Info("请选择 PCAP 或 PCAPNG 文件。");
        filterPanel.Children.Add(selectedFile);
        var output = Ui.Report();
        analysis.Children.Add(output);
        string? selection = null;
        Button? analyzer = null;
        SettingsWindow.Action(analysisTools, "选择抓包文件", async () =>
        {
            string? path = SettingsWindow.Pick(Window.GetWindow(page) ?? owner, false, "抓包记录|*.pcap;*.pcapng");
            if (path is null) return;
            selection = path;
            if (analyzer is not null) analyzer.IsEnabled = worker;
            selectedFile.Text = Path.GetFileName(path);
            await Analyze();
        });
        async Task Analyze()
        {
            if (selection is not string path) { Info(footer, "请先选择抓包文件。", false); return; }
            await Run("正在分析抓包文件…", async () =>
            {
                output.Text = JsonSerializer.Serialize(await NetworkTools.Analyze(Store.Load().Settings, path, filter.Text, stop.Token), Store.Json);
                return "分析完成。";
            });
        }
        SettingsWindow.Action(analysisTools, "应用过滤", async () => await Analyze());
        SettingsWindow.Action(analysisTools, "查看抓包记录", () =>
        {
            output.Text = JsonSerializer.Serialize(NetworkTools.Status(), Store.Json);
            Info(footer, "抓包状态与最近记录已更新。", false);
        });
        analyzer = SettingsWindow.Action(analysisTools, "Wireshark 打开", () =>
        {
            if (selection is null) return;
            try
            {
                _ = NetworkTools.OpenAnalyzer(Store.Load().Settings, selection);
                Info(footer, "已请求在分身内打开 Wireshark。", false);
            }
            catch (Exception error) { Info(footer, CageException.From(error, "CG703").Display, true); }
        });
        analyzer.IsEnabled = false;
        page.Loaded += async (_, _) => await Refresh();
        Present(dialog);
    }

    internal static void Logs(Window owner)
    {
        var dialog = Ui.Dialog(owner, "活动日志", 950, 610);
        var page = Ui.Page("活动日志", "筛选错误、检查会话与复制选中的记录。");
        dialog.Content = page;
        var actions = HeaderTools(page);
        var filter = new ComboBox { Width = 140, ItemsSource = new[] { "全部级别", "错误与警告", "错误" }, SelectedIndex = 0, Margin = new(0, 0, 8, 0) };
        actions.Children.Add(filter);
        var info = Footer(page);
        var grid = Ui.Grid(("时间", "Time", 158), ("级别", "Level", 68), ("代码", "Code", 72), ("会话", "Session", 61), ("详情", "Message", 0));
        page.Children.Add(grid);
        string[] raw = [];
        void Refresh()
        {
            try
            {
                raw = Store.RecentLogs();
                var items = raw.Select(ParseActivity).Where(item => filter.SelectedIndex switch
                {
                    1 => item.Level is "error" or "warning",
                    2 => item.Level == "error",
                    _ => true
                }).ToArray();
                grid.ItemsSource = items;
                Info(info, items.Length == 0 ? "没有符合条件的日志。" : $"显示 {items.Length} 条记录。", false);
            }
            catch (Exception error) { Info(info, CageException.From(error, "CG402").Display, true); }
        }
        SettingsWindow.Action(actions, "刷新", Refresh);
        var copy = SettingsWindow.Action(actions, "复制选中项", () =>
        {
            if (grid.SelectedItem is Activity row)
            {
                Clipboard.SetText($"{row.Time}  {row.Level}  {row.Code}  S{row.Session}  {row.Message}");
                Info(info, "已复制选中日志。", false);
            }
        });
        copy.IsEnabled = false;
        grid.SelectionChanged += (_, _) => copy.IsEnabled = grid.SelectedItem is Activity;
        SettingsWindow.Action(actions, "复制原始日志", () =>
        {
            Clipboard.SetText(string.Join(Environment.NewLine, raw));
            Info(info, "已复制 JSON Lines 日志。", false);
        });
        filter.SelectionChanged += (_, _) => Refresh();
        Refresh();
        Present(dialog);
    }

    internal static void Runtimes(Window owner)
    {
        var dialog = Ui.Dialog(owner, "运行库", 970, 610);
        var page = Ui.Page("运行库与工具", "检查本机组件，查看可以用于分身的软件。");
        dialog.Content = page;
        var actions = HeaderTools(page);
        var info = Footer(page);
        var grid = Ui.Grid(("组件", "Name", 180), ("类型", "Kind", 105), ("版本", "Version", 125),
            ("检测结果", "Status", 92), ("位置", "Location", 0));
        page.Children.Add(grid);
        var stop = BindLifetime(dialog);
        string? report = null;
        Button? refresh = null;
        async Task Read()
        {
            if (refresh is not null) refresh.IsEnabled = false;
            Info(info, "正在检查本机组件…", false);
            try
            {
                object result = await Task.Run(() => RuntimeInventory.Read(Store.Load().Settings), stop.Token);
                if (stop.IsCancellationRequested) return;
                report = JsonSerializer.Serialize(result, Store.Json);
                using var json = JsonDocument.Parse(report);
                var rows = ReadComponents(json.RootElement).ToArray();
                grid.ItemsSource = rows;
                Info(info, $"检测到 {rows.Count(row => row.Status == "已安装")} 个已安装组件。", false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) { Info(info, CageException.From(error, "CG402").Display, true); }
            finally { if (refresh is not null) refresh.IsEnabled = true; }
        }
        refresh = SettingsWindow.Action(actions, "重新检测", async () => await Read());
        SettingsWindow.Action(actions, "复制报告", () =>
        {
            if (report is null) return;
            Clipboard.SetText(report);
            Info(info, "已复制运行库报告。", false);
        });
        page.Loaded += async (_, _) => await Read();
        Present(dialog);
    }

    private static IEnumerable<Component> ReadComponents(JsonElement root)
    {
        foreach (var item in root.GetProperty("dotnet").EnumerateArray())
            yield return new(Mcp.Str(item, "framework") ?? ".NET", ".NET", Mcp.Str(item, "version") ?? "—", "已安装", Mcp.Str(item, "path") ?? "—");
        string? framework = Mcp.Str(root, "netFramework");
        yield return new(".NET Framework", ".NET", framework ?? "—", framework is null ? "未检测到" : "已安装", "Windows");
        foreach (string group in new[] { "native", "commands" })
        foreach (var item in root.GetProperty(group).EnumerateArray())
            yield return new(Mcp.Str(item, "name") ?? "—", group == "native" ? "本机运行库" : "工具",
                Mcp.Str(item, "version") ?? "—", Mcp.Flag(item, "detected") == true ? "已安装" : "未检测到", Mcp.Str(item, "path") ?? "—");
        foreach (var version in root.GetProperty("webview2").EnumerateArray())
            yield return new("WebView2", "浏览器运行库", version.GetString() ?? "—", "已安装", "Edge WebView");
    }

    private static Activity ParseActivity(string line)
    {
        try
        {
            using var json = JsonDocument.Parse(line);
            var row = json.RootElement;
            string? time = Mcp.Str(row, "time");
            return new(DateTimeOffset.TryParse(time, out var parsed) ? parsed.ToLocalTime().ToString("MM-dd HH:mm:ss") : "—",
                Mcp.Str(row, "level") ?? "—", Mcp.Str(row, "code") ?? "—", Mcp.Num(row, "session") ?? 0, Mcp.Str(row, "message") ?? "");
        }
        catch (JsonException) { return new("—", "—", "—", 0, line); }
    }

    private static string DeviceId(string label)
    {
        var match = System.Text.RegularExpressions.Regex.Match(label, @"\\Device\\NPF_\{[a-fA-F0-9-]{36}\}");
        return match.Success ? match.Value : "";
    }

    private static string SizeText(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1048576d:F1} MB" :
        bytes >= 1024 ? $"{bytes / 1024d:F1} KB" : $"{bytes} B";

    private static DockPanel Tab(TabControl tabs, string title)
    {
        var panel = new DockPanel { Margin = new(11) };
        tabs.Items.Add(new TabItem { Header = title, Content = panel });
        return panel;
    }

    private static WrapPanel HeaderTools(DockPanel page)
    {
        var line = new WrapPanel { Margin = new(0, 0, 0, 8) };
        DockPanel.SetDock(line, Dock.Top);
        page.Children.Add(line);
        return line;
    }

    internal static CancellationTokenSource BindLifetime(Window dialog)
    {
        var lifetime = new CancellationTokenSource();
        dialog.Closed += (_, _) => lifetime.Cancel();
        return lifetime;
    }

    private static TextBlock Footer(DockPanel page)
    {
        var info = Ui.Info();
        DockPanel.SetDock(info, Dock.Bottom);
        page.Children.Add(info);
        return info;
    }

    private static void Info(TextBlock target, string text, bool error)
    {
        target.Text = text;
        target.Foreground = Ui.Brush(error ? "Danger" : "Muted");
    }
}
