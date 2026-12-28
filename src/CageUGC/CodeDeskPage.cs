using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace CageUGC;

internal sealed partial class CodeDeskPage : DockPanel, IDisposable
{
    private readonly CodeDesk desk = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Grid clientPanel = new() { Visibility = Visibility.Collapsed };
    private readonly ScrollViewer overview = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBlock status = Ui.Info();
    private readonly TextBlock hint = Ui.Info();
    private readonly TextBox path, draft;
    private readonly StackPanel pathPicker = new();
    private readonly StackPanel management=new();
    private readonly TextBlock gettingStarted=Description("选择任务目录后连接 AI，即可管理会话和切换模型。通过 MCP 自动配置会话仍属实验性功能。只用看板和共享工作区时无需连接。");
    private readonly TextBlock usage=Description("发送给模型可能产生用量。共享交接只写入本机收件箱。");
    private readonly ComboBox workers = new();
    private readonly ComboBox provider = new() { IsEditable = true };
    private readonly ComboBox model = new() { IsEditable = true };
    private readonly Dictionary<string, HashSet<string>> knownModels = new(StringComparer.Ordinal);
    private readonly DataGrid threads = Ui.Grid(("会话", "Title", 0), ("工作 AI", "Worker", 105), ("接入实例", "Provider", 108),
        ("模型", "Model", 142), ("状态", "Status", 74), ("分身", "Desktop", 82));
    private readonly TextBlock empty = Description("连接 AI 后，可在这里切换会话、分派任务和查看分身租约。");
    private readonly Button launch, stop, chat, submit, handoff, assign, change, open, refresh, providers, newThread;
    private readonly Window owner;
    private WebView2? browser;
    private bool busy;
    private string? pendingWorker;
    private readonly Border assistantHost=new() {Visibility=Visibility.Collapsed,Margin=new(0,0,0,8)};
    private readonly Button assistantToggle;
    internal void ShowAssistant(FrameworkElement? commands)
    {
        assistantHost.Child=commands;
        assistantHost.Visibility=Visibility.Collapsed;
        assistantToggle.Content="本机指令";
    }
    internal bool Running => desk.Running;
    private CodeDesk.Conversation? Selected => threads.SelectedItem as CodeDesk.Conversation;
    internal CodeDeskPage(Window owner)
    {
        this.owner = owner;
        Margin = new Thickness(12, 7, 12, 8);
        var header = new DockPanel { Margin = new(0, 0, 0, 7) };
        var buttons = new WrapPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        header.Children.Add(status);
        SetDock(header, Dock.Top);
        Children.Add(header);
        hint.TextWrapping = TextWrapping.Wrap;
        SetDock(hint, Dock.Bottom);
        Children.Add(hint);
        var body = new Grid();
        body.Children.Add(overview);
        body.Children.Add(clientPanel);
        Children.Add(body);
        var content = new StackPanel { Margin = new(2, 0, 8, 8) };
        overview.Content = content;
        launch = Ui.Style(SettingsWindow.Action(buttons, "连接 AI", () => Run(Start)), "Primary");
        providers = SettingsWindow.Action(buttons, "接入管理", () => Run(() => Navigate("/settings/providers")));
        chat = SettingsWindow.Action(buttons, "AI 对话", () => Run(async () =>
        {
            if (overview.IsVisible) await Navigate(null);
            else { ShowClient(false); await Refresh(); }
        }));
        stop = SettingsWindow.Action(buttons, "停止", () => Run(Stop));
        content.Children.Add(gettingStarted);
        content.Children.Add(pathPicker);
        path = SettingsWindow.Field(pathPicker, "任务目录", desk.LastPath(), folder: true);
        var row = SettingsWindow.Row(content);
        refresh = SettingsWindow.Action(row, "刷新会话", () => Run(Refresh));
        open = SettingsWindow.Action(row, "进入选中对话", () => Run(OpenSelected));
        assistantToggle=SettingsWindow.Action(row, "本机指令", () =>
        {
            bool show=assistantHost.Visibility!=Visibility.Visible;
            assistantHost.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            assistantToggle!.Content=show?"收起指令":"本机指令";
        });
        assistantHost.SetResourceReference(Border.BackgroundProperty,"Canvas");
        assistantHost.CornerRadius=new(8);
        content.Children.Add(assistantHost);
        threads.Height = 144;
        threads.IsReadOnly = true;
        threads.SelectionMode = DataGridSelectionMode.Single;
        threads.SelectionChanged += (_, _) => SelectThread();
        workers.SelectionChanged += (_, _) => Update();
        threads.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(threads, source) is DataGridRow)
                Run(OpenSelected);
        };
        var list = new Grid();
        list.Children.Add(threads);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        empty.Margin = new(12, 22, 12, 0);
        empty.IsHitTestVisible = false;
        list.Children.Add(empty);
        content.Children.Add(management);
        management.Children.Add(list);
        var (left, right) = Ui.ResponsiveColumns(management, 660, 1, 1.12);
        left.Children.Add(Title("切换 AI"));
        var fields = new Grid();
        fields.ColumnDefinitions.Add(new ColumnDefinition());
        fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35,GridUnitType.Star) });
        var a = new StackPanel { Margin = new Thickness(0,0,6,0) };
        var b = new StackPanel();
        Grid.SetColumn(b,1);
        fields.Children.Add(a);
        fields.Children.Add(b);
        SettingsWindow.Label(a, "接入实例");
        SettingsWindow.Label(b, "模型");
        a.Children.Add(provider);
        b.Children.Add(model);
        provider.SelectionChanged += (_, _) =>
        {
            if (provider.SelectedItem is not string id || !knownModels.TryGetValue(id, out var names)) return;
            model.ItemsSource = names.ToArray();
            if (!names.Contains(model.Text)) model.Text = names.FirstOrDefault() ?? "";
        };
        left.Children.Add(fields);
        change = SettingsWindow.Action(SettingsWindow.Row(left), "切换当前会话模型", () => Run(ChangeModel));
        left.Children.Add(Description("选用最近的实例与模型，或输入已接入的名称。也可在「AI 对话」中选择。"));
        right.Children.Add(Title("分派与交接"));
        SettingsWindow.Label(right, "关联工作 AI");
        right.Children.Add(workers);
        var actions = SettingsWindow.Row(right);
        assign = SettingsWindow.Action(actions, "关联会话", () => Run(BindWorker));
        handoff = SettingsWindow.Action(actions, "交接给工作 AI", () => Run(Handoff));
        right.Children.Add(Description("关联不授予权限。交接仅发送会话标题、编号和下方摘要。"));
        draft = Editor(content, "任务或交接摘要", 94, 18000);
        var send = SettingsWindow.Row(content);
        submit = Ui.Style(SettingsWindow.Action(send, "发送到选中会话", () => Run(() => Submit(false))), "Primary");
        newThread = SettingsWindow.Action(send, "用默认模型新建", () => Run(() => Submit(true)));
        SettingsWindow.Action(send, "从共享资料选择", () => OpenDocuments?.Invoke());
        content.Children.Add(usage);
        Loaded += (_, _) => Run(async () =>
        {
            LoadTeam();
            if (Running) await Refresh();
            else MatchTask();
        });
        Update();
    }

    internal string Draft => draft.Text;
    internal (string Provider,string Model,string Worker) Preferred =>
        (provider.Text, model.Text, workers.SelectedItem as string ?? "");
    internal CodeDesk.Conversation[] Candidates => threads.Items.OfType<CodeDesk.Conversation>().ToArray();
    private DispatchBoard.Route? pendingRoute;
    private string? taskNote;
    private bool MatchTask()
    {
        if (pendingRoute is not { } route || taskNote == null || draft.Text!=taskNote) return false;
        var candidate = Candidates.Where(t=>DispatchBoard.Matches(t,route) && t.Status is not ("已归档" or "运行中"))
            .OrderBy(t=>t.Status is "出错" or "已中断" ? 1 : 0).FirstOrDefault();
        if (candidate != null) threads.SelectedItem = candidate;
        if (route.Worker.Length > 0) workers.SelectedItem = route.Worker;
        if (route.Provider.Length > 0)
        {
            provider.Text = route.Provider;
            model.Text = route.Model;
        }
        Tell(candidate!=null?"已选中匹配的会话。请先核对草稿，尚未发送。":
            "没有匹配的空闲会话。已填入分工信息，请先确认接入和当前会话，再切换模型。");
        return true;
    }
    private static string TaskText(DispatchBoard.Card item)=>item.Title+"\n"+item.Text+"\n\n当前进度 "+item.Current.Progress+"%"+
            (item.Current.Note.Length==0?"":"\n交接备注\n"+item.Current.Note);

    internal bool LoadTask(DispatchBoard.Card item)
    {
        if (draft.Text.Length>0 && !Ui.Confirm(owner,"替换任务草稿","将用看板中的任务和最新交接备注替换当前草稿，尚不会发送。","替换","取消"))return false;
        taskNote=TaskText(item);
        draft.Text=taskNote;
        pendingRoute=item.Current.Assignment;
        ShowClient(false);
        if(!MatchTask())Tell("已载入任务，尚未发送。请确认接收会话和任务内容。");
        return true;
    }

    internal Action? OpenDocuments;
    internal void SelectWorker(string? worker)
    {
        pendingWorker = worker;
        ShowClient(false);
    }

    internal void LoadNote(string key)
    {
        var note = (SharedWork.Note)Share(TeamOptions.Load(), new { action = "read", key });
        if (draft.Text.Length > 0 && !Ui.Confirm(owner, "替换任务草稿", "用共享资料替换当前草稿？", "替换", "取消")) return;
        draft.Text = note.Text;
        ShowClient(false);
        Tell($"已载入 {key} 第 {note.Revision} 版，请核对后再派发。");
    }

    private void ShowClient(bool visible)
    {
        clientPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        overview.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        chat.Content = visible ? "返回调度" : "AI 对话";
    }

    private async Task Navigate(string? route)
    {
        if (browser?.CoreWebView2 == null) await Connect();
        if(route!=null)
        {
            var wait=Stopwatch.StartNew();
            while(browser?.CoreWebView2 is not { } page||!Uri.TryCreate(page.Source,UriKind.Absolute,out var here)||
                !desk.LocalAddress(here)||here.AbsolutePath=="/pair")
            {
                if(wait.Elapsed>TimeSpan.FromSeconds(16))throw new CageException("CG840","连接尚未完成，请在配对后重新打开此页。");
                await Task.Delay(120,lifetime.Token);
            }
        }
        ShowClient(true);
        if (route != null && desk.Origin != null)
        {
            var url = new Uri(desk.Origin, route);
            if (!desk.LocalAddress(url)) throw new CageException("CG840","会话地址无效。");
            browser?.CoreWebView2?.Navigate(url.AbsoluteUri);
        }
    }

    private Task OpenSelected() => Selected?.Route is string route ? Navigate(route) : Navigate(null);

    private void SelectThread()
    {
        if (Selected is { } thread)
        {
            provider.Text = thread.Provider;
            model.Text = thread.Model;
            workers.SelectedItem = thread.Worker.Length > 0 ? thread.Worker : null;
        }
        Update();
    }

    private async Task BindWorker()
    {
        if (Selected is not { } current) return;
        var id = workers.SelectedItem as string;
        bool unbind = current.Worker.Length > 0 && current.Worker == id;
        if (!unbind && id == null) throw new CageException("CG802", "请先在「连接与调度」中添加并选择工作 AI。");
        desk.Assign(current.Id, unbind ? null : id);
        await Refresh();
        Tell(unbind ? "已解除会话关联。" : $"已关联 {id}。桌面权限仍需有效的 MCP 身份和租约。");
    }

    private async Task ChangeModel()
    {
        if (Selected is not { } thread) return;
        string instance = provider.Text.Trim(), selectedModel = model.Text.Trim();
        if (!Ui.Confirm(owner, "切换会话模型", $"将「{thread.Title}」切换到 {instance} / {selectedModel}。后续消息将交给这个模型。", "切换", "取消")) return;
        await desk.Switch(thread, instance, selectedModel, lifetime.Token);
        await Refresh();
        Tell("模型切换已回读确认。");
    }

    private static TextBlock Title(string title) => new() { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 17, Margin = new(0, 8, 0, 8) };
    private static TextBlock Description(string text) => Ui.Style(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Margin = new(0, 5, 0, 8) }, "Secondary");
    private static TextBox Editor(Panel parent, string label, int height, int length)
    {
        SettingsWindow.Label(parent, label);
        var editor = new TextBox { Height = height, MaxLength = length, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Margin = new(0, 0, 0, 10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        System.Windows.Automation.AutomationProperties.SetName(editor, label);
        parent.Children.Add(editor);
        return editor;
    }

    private void Tell(string message, bool error = false)
    {
        hint.Text = message;
        hint.SetResourceReference(TextBlock.ForegroundProperty, error ? "Danger" : "Muted");
    }

    private void Update()
    {
        gettingStarted.Visibility=launch.Visibility=Running?Visibility.Collapsed:Visibility.Visible;
        var linked=Running?Visibility.Visible:Visibility.Collapsed;
        management.Visibility=providers.Visibility=chat.Visibility=stop.Visibility=refresh.Visibility=open.Visibility=linked;
        submit.Visibility=newThread.Visibility=usage.Visibility=linked;
        empty.Visibility = threads.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        pathPicker.Visibility = Running ? Visibility.Collapsed : Visibility.Visible;
        launch.IsEnabled = !busy;
        if (path.Parent is DockPanel row) row.IsEnabled = !Running && !busy;
        stop.IsEnabled = chat.IsEnabled = providers.IsEnabled = refresh.IsEnabled = newThread.IsEnabled = Running && !busy;
        submit.IsEnabled = change.IsEnabled = open.IsEnabled = Running && !busy && Selected != null;
        assign.IsEnabled = handoff.IsEnabled = Running && !busy && Selected != null && workers.Items.Count > 0;
        assign.Content = Selected?.Worker.Length > 0 && workers.SelectedItem as string == Selected.Worker ? "解除关联" : "关联会话";
        status.Text = busy ? "正在处理…" : Running ? $"T3 Code  ·  {threads.Items.Count} 个会话  ·  {Path.GetFileName(desk.Project)}" : "T3 Code  ·  尚未连接";
        status.ToolTip = Running ? desk.Project : "启动本机会话服务，随后可接入多个 AI";
    }

    private async void Run(Func<Task> job)
    {
        if (busy || lifetime.IsCancellationRequested) return;
        busy = true;
        Update();
        try { await job(); }
        catch (OperationCanceledException) { Tell("操作取消或超时，请刷新会话后再试。", true); }
        catch (CageException e) { Tell(e.Display, true); }
        catch (WebView2RuntimeNotFoundException) { Tell("缺少 Microsoft Edge WebView2 运行时。安装后请重新连接。", true); }
        catch (Exception e) { Tell($"AI 对话操作失败（{e.GetType().Name}）。请检查目录、运行时与服务状态。", true); }
        finally { busy = false; Update(); }
    }

    private static object Share(TeamOptions options, object action) =>
        SharedWork.Run(options.LocalOperator(), JsonSerializer.SerializeToElement(action, Store.Wire));

    private void LoadTeam()
    {
        var options = TeamOptions.Load();
        workers.ItemsSource = options.Enabled ? options.Workers.Keys.Order().ToArray() : Array.Empty<string>();
        workers.SelectedItem = pendingWorker;
        if (draft.Text.Length == 0)
            Tell(options.Enabled ? $"已登记 {options.Workers.Count} 个工作 AI。连接后可切换会话、模型和交接对象。" :
                "选择可信目录并连接 AI。要交接分身任务，请在「连接与调度」启用多 AI 并登记工作 AI。");
    }

    private async Task Start()
    {
        Tell("正在校验并启动本机组件。首次解压可能需要几十秒。");
        await desk.Start(path.Text, lifetime.Token);
        await Refresh();
        await Connect();
    }

    private async Task Connect()
    {
        Disconnect();
        ShowClient(true);
        Tell("正在连接本机 AI 对话…");
        var view = browser = new WebView2();
        clientPanel.Children.Add(view);
        var environment = await CoreWebView2Environment.CreateAsync(null, desk.Profile,
            new CoreWebView2EnvironmentOptions { Language = "zh-CN" });
        await view.EnsureCoreWebView2Async(environment);
        lifetime.Token.ThrowIfCancellationRequested();
        var core = view.CoreWebView2;
        // T3 0.1.18 ships its own Simplified Chinese catalog but defaults to English.
        // Seed only our local top-level client, leaving user-selected languages intact.
        string origin = JsonSerializer.Serialize(desk.Origin!.GetLeftPart(UriPartial.Authority));
        await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
            if (window === window.top && location.origin === {{origin}}) {
                try {
                    const key = "t3code:client-settings:v1";
                    const prefs = JSON.parse(localStorage.getItem(key) || "{}");
                    if (!prefs.language) {
                        prefs.language = "zh";
                        localStorage.setItem(key, JSON.stringify(prefs));
                    }
                    // A few provider status messages arrive as English strings from the server.
                    // Limit replacements to status copy on the two setup screens.
                    if (!prefs.language || prefs.language === "zh") {
                        const render = node => {
                            if (!node.parentElement || node.parentElement.closest('input,textarea,pre,code,[contenteditable]')) return;
                            const original = node.data;
                            const display = original
                                .replace(/^Custom API endpoint$/, '自定义 API 端点')
                                .replace(/^(ChatGPT .+) Subscription$/, '$1 订阅')
                                .replace(/^Version ([\w.+-]+) is out\. T3 Code runs /, '版本 $1 已发布。T3 Code 当前运行的是 ')
                                .replace(/^Version ([\w.+-]+) is out\.$/, '版本 $1 已发布。');
                            if (display !== original) node.data = display;
                        };
                        new MutationObserver(changes => {
                            if (!/^\/(?:settings\/providers|welcome)\/?$/.test(location.pathname)) return;
                            for (const change of changes) {
                                if (change.type === "characterData") render(change.target);
                                for (const n of change.addedNodes) {
                                    if (n.nodeType === 3) render(n);
                                    else if (n.nodeType === 1) {
                                        const text = document.createTreeWalker(n, NodeFilter.SHOW_TEXT);
                                        while (text.nextNode()) render(text.currentNode);
                                    }
                                }
                            }
                        }).observe(document, {subtree:true,childList:true,characterData:true});
                    }
                } catch {}
            }
            """);
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Profile.PreferredColorScheme = Ui.Theme == AppearanceMode.Dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var url) || !desk.LocalAddress(url)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps && e.IsUserInitiated)
                Dispatcher.BeginInvoke(() =>
                {
                    if (Ui.Confirm(owner, "打开外部网站", $"在默认浏览器中打开 {link.Host}？", "打开", "取消"))
                        try { Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
                        catch (Exception) { Tell("无法启动默认浏览器。", true); }
                });
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (browser != view) return;
            Tell(e.IsSuccess ? "已连接本机。点击「返回调度」切换模型或交接任务。" : "AI 对话页面未加载，请重新连接。", !e.IsSuccess);
        };
        core.Navigate((await desk.Pair(lifetime.Token)).AbsoluteUri);
    }

    private async Task Refresh()
    {
        var prior = Selected?.Id;
        var list = await desk.Threads(lifetime.Token);
        if (list.Any(t => t.Worker.Length != 0))
        {
            JsonElement state = default;
            try
            {
                var snapshot = await Mcp.Route(null, TeamOptions.Load().LocalOperator(),
                    BuiltInAssistant.Tool("cage_team", new { action = "status" }), lifetime.Token);
                if (snapshot.Succeeded) state = JsonSerializer.Deserialize<JsonElement>(snapshot.Text);
            }
            catch (Exception e) when (e is CageException or IOException or System.ComponentModel.Win32Exception) { }
            list = list.Select(t => t with { Desktop = LeaseStatus(state, t.Worker) }).ToArray();
        }
        foreach (var item in list.Where(t => t.Provider.Length > 0 && t.Model.Length > 0))
        {
            if (!knownModels.TryGetValue(item.Provider, out var models))
                knownModels[item.Provider] = models = new(StringComparer.Ordinal);
            models.Add(item.Model);
        }
        provider.ItemsSource = knownModels.Keys.ToArray();
        threads.ItemsSource = list;
        var match = pendingWorker != null ? list.FirstOrDefault(t=>t.Worker == pendingWorker) : list.FirstOrDefault(t=>t.Id == prior);
        threads.SelectedItem = match ?? (pendingWorker == null ? list.FirstOrDefault() : null);
        if (pendingWorker != null) workers.SelectedItem = pendingWorker;
        string? unmatched = match == null ? pendingWorker : null;
        pendingWorker = null;
        if(MatchTask()) return;
        Tell(unmatched == null ? $"共 {list.Length} 个会话。双击进入对话，接入管理可添加或登录其他 AI。" :
            $"{unmatched} 暂无关联会话。选中目标会话和工作 AI 后点击「关联会话」。");
    }

    internal static string LeaseStatus(JsonElement state, string worker)
    {
        if (worker.Length == 0) return "—";
        if (Mcp.Flag(state, "active") != true) return "未连接";
        if (state.TryGetProperty("lease", out var lease) && Mcp.Str(lease, "worker") == worker) return "持有中";
        if (state.TryGetProperty("pending", out var pending) && pending.EnumerateArray().Any(p=>Mcp.Str(p,"worker")==worker)) return "排队中";
        return state.TryGetProperty("actors", out var actors) && actors.EnumerateArray().Any(a=>Mcp.Str(a,"id")==worker) ? "在线" : "离线";
    }

    private async Task Submit(bool create)
    {
        string message = draft.Text.Trim();
        if (message.Length == 0) throw new CageException("CG840", "请先填写任务说明。");
        var thread = create ? null : Selected ?? throw new CageException("CG840", "请先选择会话。");
        if (taskNote==draft.Text && pendingRoute is { } expected &&
            (thread==null || !DispatchBoard.Matches(thread,expected)))
            throw new CageException("CG840","当前会话与看板分工不符。请先切换到指定模型并核对关联的工作 AI，或在看板重新分配。");
        string target = thread == null ? "默认模型的新会话" : $"「{thread.Title}」的 {thread.Provider} / {thread.Model}";
        if (!Ui.Confirm(owner, "向 AI 发送任务", $"将草稿的全部 {message.Length} 个字符发送给{target}。模型可能操作目录 {desk.Project} 下的文件，确认不含敏感信息后再发送。",
            "发送任务", "取消", destructive: true)) return;
        await desk.Submit(message, thread, lifetime.Token);
        if (draft.Text.Trim() == message) draft.Clear();
        await Refresh();
        Tell("任务已提交，可进入对话查看进展。");
    }

    private Task Handoff()
    {
        if (threads.SelectedItem is not CodeDesk.Conversation thread || workers.SelectedItem is not string to || string.IsNullOrWhiteSpace(draft.Text))
            throw new CageException("CG822", "请选择会话、接收人并填写交接摘要。");
        string summary = draft.Text.Trim();
        if (Ui.Confirm(owner, "发送本机交接", $"将「{thread.Title}」的标题、编号和摘要交给 {to}？", "发送", "取消", destructive: true))
        {
            SendHandoff(to, thread, summary);
            draft.Clear();
            Tell($"交接已发给 {to}，未更改桌面租约。");
        }
        return Task.CompletedTask;
    }

    internal static void SendHandoff(string to, CodeDesk.Conversation thread, string summary)
    {
        var options = TeamOptions.Load();
        if (!options.Enabled || !options.Workers.ContainsKey(to)) throw new CageException("CG802", "接收人已变化，请刷新多 AI 配置。");
        Share(options, new { action = "post", to, kind = "handoff", text = $"AI 会话 · {thread.Title}\n{thread.Id}\n{summary}" });
    }

    private Task Stop()
    {
        if (Ui.Confirm(owner, "停止 AI 会话服务", "运行中的任务和终端将中断。项目与本机会话记录保留。", "停止", "继续运行", destructive: true))
        {
            EndService();
        }
        return Task.CompletedTask;
    }

    private void EndService()
    {
        Disconnect();
        desk.Stop();
        knownModels.Clear();
        provider.ItemsSource = model.ItemsSource = null;
        provider.Text = model.Text = "";
        threads.ItemsSource = null;
        ShowClient(false);
        Tell("AI 会话服务已停止。");
    }
    private void Disconnect()
    {
        clientPanel.Children.Clear();
        browser?.Dispose();
        browser = null;
    }

    public void Dispose()
    {
        if (lifetime.IsCancellationRequested) return;
        lifetime.Cancel();
        Disconnect();
        desk.Dispose();
    }
}
