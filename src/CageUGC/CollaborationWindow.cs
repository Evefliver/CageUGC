using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace CageUGC;

internal static class CollaborationWindow
{
    internal static Action<Window>? PageHost;

    private sealed record WorkerRow(string Ai);
    private sealed record RequestRow(string Id, string Worker, string Reason, int Priority, string Rule, int Seconds);
    private sealed record DocumentRow(string Key, int Revision, string Author);
    private static readonly string[] Modes = ["单 AI", "多 AI · 外部调度者", "多 AI · 内置调度"];

    internal static void Show(Window owner, int initialTab = 0)
    {
        var dialog = Ui.Dialog(owner, initialTab == 2 ? "共享工作区" : "多 AI 协作", 900, 630);
        var page = Ui.Page("协作工作区");
        dialog.Content = page;
        var message = Ui.Info();
        DockPanel.SetDock(message, Dock.Bottom);
        page.Children.Add(message);
        var tabs = new TabControl();
        page.Children.Add(tabs);
        var stop = ToolWindows.BindLifetime(dialog);
        var sessions = (owner as MainWindow)?.SessionsPage;
        var hub = new TabItem { Header = "AI 会话" };

        TeamOptions options = TeamOptions.Load();
        var workers = Ui.Grid(("工作 AI", "Ai", 0));
        var requests = Ui.Grid(("工作 AI", "Worker", 100), ("执行理由", "Reason", 0), ("规则", "Rule", 100),
            ("优先级", "Priority", 70), ("秒数", "Seconds", 66));
        var notes = Ui.Grid(("文档", "Key", 0), ("版本", "Revision", 58), ("最后修改者", "Author", 92));
        var note = Ui.Report();
        var rules = Ui.Grid(("规则名", "Name", 0), ("优先级", "Priority", 76), ("默认秒数", "DefaultSeconds", 90),
            ("单次上限", "MaxSeconds", 90), ("累计上限", "MaxTotalSeconds", 90));
        Button? copyLead = null, copyWorker = null, remove = null, grant = null, deny = null, revoke = null;
        var (setup, roster) = Ui.ResponsiveColumns(Tab(tabs, "连接与保护"), 660, 1, 1);
        SettingsWindow.Label(setup, "MCP 模式");
        var mode = new ComboBox { ItemsSource = Modes, SelectedIndex = options.Enabled ? (options.BuiltIn ? 2 : 1) : 0, Width = 234,
            HorizontalAlignment = HorizontalAlignment.Left };
        setup.Children.Add(mode);
        setup.Children.Add(Ui.Info("多 AI 模式每次只授予一个工作 AI 桌面租约。共享文档与消息可并行使用。"));
        var modeActions = SettingsWindow.Row(setup);
        Ui.Style(SettingsWindow.Action(modeActions, "应用模式", () => Try(() =>
        {
            int index = mode.SelectedIndex;
            options = TeamOptions.Update(previous => previous with
            {
                Enabled = index != 0, BuiltIn = index == 2,
                Key = previous.Key.Length == 0 ? TeamOptions.Token() : previous.Key
            });
            RefreshWorkers();
            ShowMessage("模式已应用。原有租约已清空。");
        })), "Primary");
        copyLead = SettingsWindow.Action(modeActions, "复制调度者配置", () => Try(() =>
        {
            options = TeamOptions.Load();
            if (!options.Enabled || options.BuiltIn) throw new CageException("CG803", "只有外部调度模式需要调度者配置。");
            Copy(TeamOptions.Leader, "coordinator", options.Key);
        }));
        SettingsWindow.Action(modeActions, "复制单 AI 配置", () => Copy(null, null, null));
        var pause = Ui.Style(new CheckBox { Content = "暂停所有分身自动操作", IsChecked = DesktopProtection.Paused,
            Margin = new(0, 6, 0, 12) }, "Switch");
        pause.Checked += (_, _) => Try(() => { DesktopProtection.SetPaused(true); ShowMessage("已暂停 AI 分身操作。"); });
        pause.Unchecked += (_, _) => Try(() => { DesktopProtection.SetPaused(false); ShowMessage("分身保护已恢复。"); });
        setup.Children.Add(pause);
        SettingsWindow.Label(roster, "工作 AI");
        workers.Height = 140;
        roster.Children.Add(workers);
        var workerName = SettingsWindow.Field(roster, "新工作 AI 名称", "", hint: "可用 1–30 个字母、数字、短横线或下划线。");
        var workerActions = SettingsWindow.Row(roster);
        SettingsWindow.Action(workerActions, "添加工作 AI", () => Try(() =>
        {
            string id = workerName.Text.Trim();
            if (!TeamOptions.ValidName(id) || id is TeamOptions.Leader or TeamOptions.BuiltInId or "local" or "operator")
                throw new CageException("CG802", "名称不可用。");
            options = TeamOptions.Update(previous =>
            {
                var entries = new Dictionary<string, string>(previous.Workers, StringComparer.Ordinal);
                if (entries.Count >= 12) throw new CageException("CG806", "最多支持 12 个工作 AI。");
                if (!entries.TryAdd(id, TeamOptions.Token())) throw new CageException("CG802", "该工作 AI 已存在。");
                return previous with { Workers = entries, Key = previous.Key.Length == 0 ? TeamOptions.Token() : previous.Key };
            });
            workerName.Clear();
            RefreshWorkers();
            ShowMessage($"已添加 {id}。");
        }));
        copyWorker = SettingsWindow.Action(workerActions, "复制工作 AI 配置", () => Try(() =>
        {
            if (workers.SelectedItem is WorkerRow selected && TeamOptions.Load().Workers.TryGetValue(selected.Ai, out var key))
                Copy(selected.Ai, "worker", key);
        }));
        remove = SettingsWindow.Action(workerActions, "撤销工作 AI", () => Try(() =>
        {
            if (workers.SelectedItem is not WorkerRow selected) return;
            options = TeamOptions.Update(previous =>
            {
                var items = new Dictionary<string, string>(previous.Workers, StringComparer.Ordinal);
                items.Remove(selected.Ai);
                return previous with { Workers = items };
            });
            RefreshWorkers();
            ShowMessage($"已撤销 {selected.Ai}。");
        }));
        workers.SelectionChanged += (_, _) => UpdateActions();
        if (sessions != null)
            SettingsWindow.Action(workerActions, "查看会话", () =>
            {
                sessions.SelectWorker((workers.SelectedItem as WorkerRow)?.Ai);
                tabs.SelectedItem = hub;
            });

        var dispatch = Tab(tabs, "租约调度");
        var stateLine = Ui.Info("刷新后可查看当前分身的状态。");
        dispatch.Children.Add(stateLine);
        requests.Height = 180;
        dispatch.Children.Add(requests);
        var decisions = SettingsWindow.Row(dispatch);
        SettingsWindow.Action(decisions, "刷新状态", async () => await Execute(() => RefreshTeam()));
        grant = Ui.Style(SettingsWindow.Action(decisions, "批准选中", async () => await Decide("grant")), "Primary");
        deny = SettingsWindow.Action(decisions, "拒绝选中", async () => await Decide("deny"));
        revoke = SettingsWindow.Action(decisions, "收回当前租约", async () => await Decide("revoke"));
        requests.SelectionChanged += (_, _) => UpdateActions();
        if (sessions != null)
            SettingsWindow.Action(decisions, "查看申请人会话", () =>
            {
                sessions.SelectWorker((requests.SelectedItem as RequestRow)?.Worker);
                tabs.SelectedItem = hub;
            });
        dispatch.Children.Add(Ui.Info("外部调度模式由调度者的 MCP 工具处理申请；内置调度模式可以在这里批准。"));

        var share = Tab(tabs, "共享资料");
        var sharedPath = Ui.Info(SharedWork.Root);
        share.Children.Add(sharedPath);
        var sharedActions = SettingsWindow.Row(share);
        SettingsWindow.Action(sharedActions, "发布文件", async () => await Execute(async () =>
        {
            if (SettingsWindow.Pick(Window.GetWindow(page) ?? owner, false, "所有文件|*.*") is not string file) return;
            await Exchange.Copy(file, SharedWork.Files, stop.Token);
            ShowMessage("已复制到共享文件目录。");
        }));
        SettingsWindow.Action(sharedActions, "打开文件目录", () => Try(() =>
        {
            var path = SharedWork.Files;
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var launch = new ProcessStartInfo(explorer) { UseShellExecute = false };
            launch.ArgumentList.Add(path);
            using var process = Process.Start(launch);
        }));
        SettingsWindow.Action(sharedActions, "复制共享路径", () => Try(() =>
        {
            Clipboard.SetText(SharedWork.Files);
            ShowMessage("已复制共享文件路径。");
        }));
        SettingsWindow.Action(sharedActions, "刷新文档", () => Try(RefreshDocs));
        var (documents, documentBody) = Ui.ResponsiveColumns(share, 640, 2, 3);
        SettingsWindow.Label(documents, "文档列表");
        notes.Height = 218;
        documents.Children.Add(notes);
        SettingsWindow.Label(documentBody, "文档内容");
        note.Height = 218;
        notes.SelectionChanged += (_, _) => Try(() =>
        {
            if (notes.SelectedItem is not DocumentRow row) { note.Clear(); return; }
            var read = SharedWork.Run(options.LocalOperator(), JsonSerializer.SerializeToElement(new { action = "read", key = row.Key }, Store.Wire));
            note.Text = ((SharedWork.Note)read).Text;
        });
        documentBody.Children.Add(note);

        var rulePage = Tab(tabs, "租期规则");
        rulePage.Children.Add(Ui.Info("优先级高的任务排在前面。长租期须由调度者批准，并在暂停、断线或累计到期时收回。"));
        rules.Height = 154;
        rulePage.Children.Add(rules);
        var ruleName = SettingsWindow.Field(rulePage, "规则名", "standard");
        var ruleFields = new UniformGrid { Columns = 2 };
        rulePage.Children.Add(ruleFields);
        StackPanel RuleCell()
        {
            var cell = new StackPanel { Margin = new(0, 0, 9, 0) };
            ruleFields.Children.Add(cell);
            return cell;
        }
        var priority = SettingsWindow.Field(RuleCell(), "优先级（1–9）", "4");
        var requested = SettingsWindow.Field(RuleCell(), "默认租期（秒）", "25");
        var limit = SettingsWindow.Field(RuleCell(), "单次上限（秒）", "90");
        var total = SettingsWindow.Field(RuleCell(), "累计上限（秒）", "180");
        rules.SelectionChanged += (_, _) =>
        {
            if (rules.SelectedItem is not LeaseRule item) return;
            ruleName.Text = item.Name;
            priority.Text = item.Priority.ToString();
            requested.Text = item.DefaultSeconds.ToString();
            limit.Text = item.MaxSeconds.ToString();
            total.Text = item.MaxTotalSeconds.ToString();
        };
        var ruleActions = SettingsWindow.Row(rulePage);
        Ui.Style(SettingsWindow.Action(ruleActions, "保存规则", () => Try(() =>
        {
            if (!int.TryParse(priority.Text, out int rank) || !int.TryParse(requested.Text, out int initial) ||
                !int.TryParse(limit.Text, out int ceiling) || !int.TryParse(total.Text, out int max))
                throw new CageException("CG807", "优先级和租期请填写整数。");
            options = TeamOptions.SaveRule(new(ruleName.Text.Trim(), rank, initial, ceiling, max));
            RefreshRules();
            ShowMessage("规则已保存。既有租约已收回，请按新规则重新申请。");
        })), "Primary");
        SettingsWindow.Action(ruleActions, "移除自定义规则", () => Try(() =>
        {
            if (rules.SelectedItem is not LeaseRule selected || options.Rules?.Any(rule => rule.Name == selected.Name) != true) return;
            options = TeamOptions.RemoveRule(selected.Name);
            RefreshRules();
            ShowMessage("已移除选中的自定义规则。");
        }));

        var assistant = Tab(tabs, "内置助手");
        assistant.Children.Add(Ui.Info("用程序工具完成常见任务。可使用“然后”组合最多三步。"));
        var examples = new ComboBox { ItemsSource = BuiltInAssistant.Examples, SelectedIndex = -1, Width = 248,
            HorizontalAlignment = HorizontalAlignment.Left };
        assistant.Children.Add(examples);
        var task = SettingsWindow.Field(assistant, "任务", "", hint: "例如“检查会话然后查找 UGC”。");
        examples.SelectionChanged += (_, _) => { if (examples.SelectedItem is string value) task.Text = value; };
        var output = Ui.Report();
        output.Height = 165;
        var taskActions = SettingsWindow.Row(assistant);
        SettingsWindow.Action(taskActions, "预览步骤", () => Try(() =>
            output.Text = string.Join(Environment.NewLine, BuiltInAssistant.Plan(task.Text).Select((step, index) => $"{index + 1}. {step.Title} · {step.Tool}"))));
        Ui.Style(SettingsWindow.Action(taskActions, "执行任务", async () => await Execute(async () =>
        {
            options = TeamOptions.Load();
            if (options.Enabled && !options.BuiltIn)
                throw new CageException("CG803", "当前使用外部调度者，请从该 AI 客户端调用 cage_assistant。");
            var actor = options.LocalAssistant();
            var result = await BuiltInAssistant.Run(task.Text, call => Mcp.Route(null, actor, call, stop.Token));
            using var parsed = JsonDocument.Parse(result.Text);
            output.Text = JsonSerializer.Serialize(parsed.RootElement, Store.Json);
            ShowMessage(result.IsError ? "执行已停止，详情见回执。" : "任务已完成。", result.IsError);
        })), "Primary");
        assistant.Children.Add(output);

        var accessTab = tabs.Items[0];
        var leaseTab = tabs.Items[1];
        var documentsTab = tabs.Items[2];
        var initial = tabs.Items[initialTab];
        if (sessions != null)
        {
            if (sessions.Parent is TabItem previous) previous.Content = null;
            hub.Content = sessions;
            tabs.Items.Insert(0, hub);
            sessions.OpenAccess = () => tabs.SelectedItem = accessTab;
            sessions.OpenDocuments = () => tabs.SelectedItem = documentsTab;
            sessions.OpenLease = async id =>
            {
                tabs.SelectedItem = leaseTab;
                await Execute(async () =>
                {
                    await RefreshTeam();
                    requests.SelectedItem = requests.Items.OfType<RequestRow>().FirstOrDefault(item => item.Worker == id);
                });
            };
            SettingsWindow.Action(sharedActions, "用于 AI 任务", () => Try(() =>
            {
                if (notes.SelectedItem is not DocumentRow row) throw new CageException("CG822", "请先选择共享文档。");
                sessions.LoadNote(row.Key);
                tabs.SelectedItem = hub;
            }));
            dialog.Closed += (_, _) => hub.Content = null;
        }
        tabs.SelectedItem = initialTab == 0 && sessions != null ? hub : initial;
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.Source != tabs) return;
            message.Text = "";
            if (tabs.SelectedItem == documentsTab) Try(RefreshDocs);
        };
        RefreshWorkers();
        RefreshRules();
        if (initialTab == 2) Try(RefreshDocs);
        if (PageHost is { } host) { PageHost = null; host(dialog); return; }
        dialog.ShowDialog();

        static StackPanel Tab(TabControl host, string label)
        {
            var panel = new StackPanel { Margin = new(15, 13, 15, 10) };
            host.Items.Add(new TabItem { Header = label, Content = new ScrollViewer { Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
            return panel;
        }

        void ShowMessage(string text, bool failure = false)
        {
            message.Text = text;
            message.Foreground = Ui.Brush(failure ? "Danger" : "Muted");
        }

        void Try(Action action)
        {
            try { action(); }
            catch (Exception error) { ShowMessage(CageException.From(error, "CG800").Display, true); }
        }

        async Task Execute(Func<Task> action)
        {
            if (!tabs.IsEnabled) return;
            tabs.IsEnabled = false;
            try { await action(); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) { ShowMessage(CageException.From(error, "CG800").Display, true); }
            finally { tabs.IsEnabled = true; }
        }

        void RefreshWorkers()
        {
            workers.ItemsSource = options.Workers.Keys.Order().Select(id => new WorkerRow(id)).ToArray();
            UpdateActions();
        }

        void RefreshRules() => rules.ItemsSource = options.DisplayRules().ToArray();

        void UpdateActions()
        {
            if (copyLead is not null) copyLead.IsEnabled = options.Enabled && !options.BuiltIn;
            if (copyWorker is not null) copyWorker.IsEnabled = options.Enabled && workers.SelectedItem is WorkerRow;
            if (remove is not null) remove.IsEnabled = workers.SelectedItem is WorkerRow;
            if (grant is not null && deny is not null) grant.IsEnabled = deny.IsEnabled =
                options.Enabled && options.BuiltIn && requests.SelectedItem is RequestRow;
            if (revoke is not null) revoke.IsEnabled = options.Enabled && options.BuiltIn;
        }

        void Copy(string? id, string? role, string? key)
        {
            var entry = new Dictionary<string, object>
            {
                ["command"] = Path.Combine(AppContext.BaseDirectory, "CageUGC.exe"),
                ["args"] = new[] { "mcp", "--auto" }
            };
            if (id is not null && role is not null && key is not null)
                entry["env"] = new Dictionary<string, string> { ["CAGE_AI_ID"] = id, ["CAGE_AI_ROLE"] = role, ["CAGE_AI_TOKEN"] = key };
            Clipboard.SetText(JsonSerializer.Serialize(new { mcpServers = new { cageugc = entry } }, Store.Json));
            ShowMessage(id is null ? "已复制单 AI MCP 配置。" : $"已复制 {id} 的配置，包含该角色的本地凭据。");
        }

        async Task RefreshTeam()
        {
            options = TeamOptions.Load();
            var result = await Mcp.Route(null, options.LocalOperator(), BuiltInAssistant.Tool("cage_team", new { action = "status" }), stop.Token);
            using var parsed = Require(result);
            var root = parsed.RootElement;
            var current = root.GetProperty("lease");
            string holder = Mcp.Str(current, "worker") ?? "空闲";
            bool online = Mcp.Flag(root, "coordinatorOnline") == true;
            stateLine.Text = $"分身操作权 · {holder}    调度者 · {(online ? "在线" : "未连接")}";
            requests.ItemsSource = root.GetProperty("pending").EnumerateArray().Select(item => new RequestRow(
                Mcp.Str(item, "id") ?? "", Mcp.Str(item, "worker") ?? "", Mcp.Str(item, "reason") ?? "",
                Mcp.Num(item, "priority") ?? 0, item.TryGetProperty("rule", out var rule) ? Mcp.Str(rule, "name") ?? "" : "",
                Mcp.Num(item, "seconds") ?? 0)).ToArray();
            UpdateActions();
        }

        async Task Decide(string operation) => await Execute(async () =>
        {
            options = TeamOptions.Load();
            if (!options.Enabled || !options.BuiltIn) throw new CageException("CG803", "此按钮适用于内置调度模式。");
            string? id = (requests.SelectedItem as RequestRow)?.Id;
            var result = await Mcp.Route(null, options.LocalAssistant(), BuiltInAssistant.Tool("cage_team", new { action = operation, request = id }), stop.Token);
            using var response = Require(result);
            await RefreshTeam();
            ShowMessage("租约状态已更新。");
        });

        void RefreshDocs()
        {
            var result = SharedWork.Run(options.LocalOperator(), JsonSerializer.SerializeToElement(new { action = "list" }, Store.Wire));
            using var json = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(result, Store.Wire));
            notes.ItemsSource = json.RootElement.GetProperty("notes").EnumerateArray().Select(item => new DocumentRow(
                Mcp.Str(item, "key") ?? "", Mcp.Num(item, "revision") ?? 0, Mcp.Str(item, "author") ?? "")).ToArray();
            note.Clear();
        }

        static JsonDocument Require(ToolResult result)
        {
            var parsed = JsonDocument.Parse(result.Text);
            if (!result.IsError) return parsed;
            string error = Mcp.Str(parsed.RootElement, "message") ?? "协作请求失败。";
            string code = Mcp.Str(parsed.RootElement, "code") ?? "CG800";
            parsed.Dispose();
            throw new CageException(code, error);
        }
    }
}
