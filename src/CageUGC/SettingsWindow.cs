using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace CageUGC;

internal sealed class SettingsWindow : Window
{
    internal Action? PageSaved;
    internal Action? PageCancelled;

    private readonly Settings initial;
    private readonly TextBox game, browser, root, miliastraTools, locale, seconds, pressure, pixels, proxy, analyzer, networkDevice, captureFilter;
    private readonly ComboBox display, gameSize;
    private readonly ComboBox mainTheme, workerTheme;
    private readonly CheckBox audio, audioMonitor, mcpInput, autoConnect, startupProtection;
    private readonly CheckBox followTheme;
    private readonly CheckBox autoMinimize;
    private readonly TextBox startupEntries;
    private readonly ObservableCollection<LaunchEntry> entries;
    private readonly DataGrid apps;
    private readonly TextBlock notice = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 9, 0, 0) };

    internal SettingsWindow(Settings settings, SoftwareAbout? about = null)
    {
        initial = settings;
        Title = "设置 · CageUGC";
        Ui.Style(this, "WindowChrome");
        Width = 805;
        Height = 716;
        MinWidth = 620;
        MinHeight = 480;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowSizing.Attach(this);
        var page = Ui.Page("设置");
        Content = page;
        var footer = new DockPanel { Margin = new(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        page.Children.Add(footer);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(actions, Dock.Right);
        footer.Children.Add(actions);
        Action(actions, "取消", () => { if (PageCancelled is not null) PageCancelled(); else DialogResult = false; }).IsCancel = true;
        var save = Ui.Style(Action(actions, "保存设置", Save), "Primary");
        save.IsDefault = true;
        notice.Foreground = Ui.Brush("Danger");
        footer.Children.Add(notice);
        var tabs = new TabControl();
        page.Children.Add(tabs);

        var general = Tab(tabs, "应用与项目");
        var (paths, launchers) = Ui.ResponsiveColumns(general, 780, 1, 1.08);
        game = Field(paths, "原神或官方启动器", settings.Game, choose: "原神主程序或快捷方式|*.exe;*.lnk", hint: "留空可自动检测。建议选 YuanShen.exe 或 GenshinImpact.exe。");
        GamePathHint(paths);
        browser = Field(paths, "Edge 或 Chrome", settings.Browser, choose: "浏览器程序|*.exe", hint: "留空时自动查找已安装的浏览器。");
        root = Field(paths, "UGC 项目目录", settings.Projects, folder: true);
        miliastraTools = Field(paths, "Miliastra-Tools 目录", settings.MiliastraTools, folder: true,
            hint: "GIL 核验使用该目录下的解析器。留空时查找应用目录下的 Tools/Miliastra-Tools。");
        Label(launchers, "项目启动项");
        entries = new(settings.Apps);
        apps = Ui.Grid(("名称", "Name", 90), ("程序或文件夹", "Program", 0), ("工作目录", "Directory", 103));
        apps.ItemsSource = entries;
        apps.MinHeight = 135;
        apps.MaxHeight = 225;
        launchers.Children.Add(apps);
        var editButtons = Row(launchers);
        Action(editButtons, "添加程序", () => AddEntry(false));
        Action(editButtons, "添加文件夹", () => AddEntry(true));
        var edit = Action(editButtons, "编辑", EditEntry);
        var remove = Action(editButtons, "移除启动项", () => { if (apps.SelectedItem is LaunchEntry item) entries.Remove(item); });
        edit.IsEnabled = remove.IsEnabled = false;
        apps.SelectionChanged += (_, _) => edit.IsEnabled = remove.IsEnabled = apps.SelectedItem is LaunchEntry;
        apps.MouseDoubleClick += (_, _) => EditEntry();

        var appearance = Tab(tabs, "外观");
        Label(appearance, "主桌面外观");
        mainTheme = ThemeChoice(appearance, settings.Appearance);
        appearance.Children.Add(Ui.Info("主桌面窗口、工具栏、提示窗和设置面板使用这一外观。"));
        Label(appearance, "分身桌面外观");
        followTheme = Ui.Style(new CheckBox { Content = "分身桌面跟随主桌面（同时管理）",
            IsChecked = settings.FollowMainAppearance, Margin = new(0, 6, 0, 6) }, "Switch");
        appearance.Children.Add(followTheme);
        workerTheme = ThemeChoice(appearance, settings.WorkerAppearance);
        var appearanceNote = Ui.Info("默认开启跟随：在主桌面切换浅色或深色，分身工作台会同步切换。关闭跟随，可以分别为两个窗口选择外观；正在运行的分身工作台会在下一次刷新时应用。");
        appearanceNote.TextWrapping = TextWrapping.Wrap;
        appearance.Children.Add(appearanceNote);
        void SyncThemeControls() => workerTheme.IsEnabled = followTheme.IsChecked != true;
        followTheme.Checked += (_, _) => SyncThemeControls();
        followTheme.Unchecked += (_, _) => SyncThemeControls();
        SyncThemeControls();

        var desktop = Tab(tabs, "桌面与视觉");
        Label(desktop, "分身桌面");
        display = new() { SelectedValuePath = nameof(DisplayPreset.Width), DisplayMemberPath = nameof(DisplayPreset.Label),
            ItemsSource = new[] { 1280, 1600, 1920, 2560, 3200, 3840 }.Select(width => new DisplayPreset(width)).ToArray(),
            SelectedValue = settings.DisplayWidth, Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
        desktop.Children.Add(display);
        Label(desktop,"原神窗口");
        gameSize = new() { SelectedValuePath=nameof(DisplayPreset.Width),DisplayMemberPath=nameof(DisplayPreset.Label),
            ItemsSource=GameDisplay.Widths.Select(w=>new DisplayPreset(w)).ToArray(),SelectedValue=settings.GameWidth,
            Width=220,HorizontalAlignment=HorizontalAlignment.Left };
        desktop.Children.Add(gameSize);
        var presetActions=Row(desktop);
        Action(presetActions,"省资源",()=>Choose(1600,1280,1280));
        Action(presetActions,"日常试玩",()=>Choose(1920,0,1600));
        Action(presetActions,"千星小字",()=>Choose(2560,0,2560));
        Action(presetActions,"浏览器",()=>Choose(1920,(int)gameSize.SelectedValue,1920));
        var hint=Ui.Info();
        hint.TextWrapping=TextWrapping.Wrap;
        desktop.Children.Add(hint);
        void Explain()
        {
            if(display.SelectedValue is not int w || gameSize.SelectedValue is not int g)return;
            var screen=new System.Drawing.Rectangle(0,0,w,w*9/16);
            var plan=GameDisplay.Fit(g,screen,screen with { Height=screen.Height-48 });
            hint.Text=$"预计游戏画面 {GameDisplay.Caption(plan.Width)}。"+
                (plan.Limited?"选定尺寸放不下，会自动缩小。":"")+
                "桌面分辨率和声音在下次连接时生效。直接启动原神时按实际工作区适配，已打开的游戏保持原样。";
        }
        display.SelectionChanged+=(_,_)=>Explain();
        gameSize.SelectionChanged+=(_,_)=>Explain();
        Explain();
        void Choose(int screen,int client,int ocr)
        {
            display.SelectedValue=screen;
            gameSize.SelectedValue=client;
            pixels!.Text=ocr.ToString();
        }
        audio = Ui.Style(new CheckBox { Content = "将分身声音播放到本机", IsChecked = settings.Audio, Margin = new(0, 3, 0, 2) }, "Switch");
        autoConnect = Ui.Style(new CheckBox { Content = "打开 CageUGC 时自动连接本机分身", IsChecked = settings.AutoConnectOnStart,
            Margin = new(0, 3, 0, 12) }, "Switch");
        desktop.Children.Add(audio);
        audioMonitor = Ui.Style(new CheckBox { Content = "允许 AI 监听分身播放声音（不使用麦克风）",
            IsChecked = settings.AudioMonitor, Margin = new(0, 3, 0, 2) }, "Switch");
        desktop.Children.Add(audioMonitor);
        desktop.Children.Add(Ui.Info("只开监听时静音查看器，保留分身音频设备。重连后生效，工作台可随时停止监听。"));
        desktop.Children.Add(autoConnect);
        var columns = new Grid();
        for (int i = 0; i < 3; i++) columns.ColumnDefinitions.Add(new());
        desktop.Children.Add(columns);
        seconds = Field(Column(columns, 0, null), "采样间隔（秒）", settings.SampleSeconds.ToString());
        pressure = Field(Column(columns, 1, null), "CPU 高负载阈值（%）", settings.PressurePercent.ToString());
        pixels = Field(Column(columns, 2, null), "识别图最大边（像素）", settings.OcrWidth.ToString());
        locale = Field(desktop, "OCR 语言", settings.OcrLanguage, hint: "留空或 zh-CN 时优先本地中文模型。其他语言使用 Windows 识别。");
        startupProtection = Ui.Style(new CheckBox { Content = "抑制新分身里选中的 Windows 自启动项",
            IsChecked = settings.StartupProtection, Margin = new(0, 8, 0, 5) }, "Switch");
        desktop.Children.Add(startupProtection);
        startupEntries = Field(desktop, "自启动项名称", string.Join(Environment.NewLine, settings.StartupEntries),
            hint: "每行一个注册表启动项名称，可加末尾 * 匹配前缀。程序仅处理新分身中的匹配进程。");
        startupEntries.AcceptsReturn = true;
        startupEntries.MinHeight = 75;
        startupEntries.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

        var network = Tab(tabs, "网络");
        proxy = Field(network, "分身浏览器代理", settings.BrowserProxy, hint: "只应用到 CageUGC 浏览器。示例为 http://127.0.0.1:7890。");
        analyzer = Field(network, "Wireshark 安装目录", settings.Wireshark, folder: true, hint: "留空时自动查找 Wireshark。");
        networkDevice = Field(network, "专用 Npcap 网卡", settings.CaptureInterface, hint: "从网络面板复制专用网卡标识。留空时关闭实时抓包。");
        captureFilter = Field(network, "BPF 抓包过滤器", settings.CaptureFilter, hint: "过滤器仅用于抓包，TShark 显示过滤在分析面板中设置。");

        var automation = Tab(tabs, "MCP");
        Label(automation, "前台输入");
        mcpInput = Ui.Style(new CheckBox { Content = "工作台启动时允许 AI 向分身发送键鼠",
            IsChecked = settings.AllowMcpInputOnStart, Margin = new(0, 3, 0, 9) }, "Switch");
        automation.Children.Add(mcpInput);
        automation.Children.Add(Ui.Info("AI 输入只发送到已确认的分身前台窗口。也可在工作台临时打开或关闭键鼠权限。"));
        autoMinimize = Ui.Style(new CheckBox { Content = "普通预览时，AI 操作自动最小化分身画面",
            IsChecked = settings.AutoMinimizeOnOperation, Margin = new(0, 9, 0, 4) }, "Switch");
        automation.Children.Add(autoMinimize);
        var minimizeConsequences = Ui.Info("普通预览会在 MCP 键鼠或窗口操作时暂时收起，结束后恢复。首次收起或操作中手动还原时，可在弹窗选择保持最小化或进入专注模式。专注预览置顶，手动最小化后由你恢复。只读截图和 OCR 不触发最小化。");
        minimizeConsequences.TextWrapping = TextWrapping.Wrap;
        automation.Children.Add(minimizeConsequences);

        if (about != null)
        {
            tabs.Items.Add(about.Tab);
            tabs.SelectionChanged += (_, e) =>
            {
                if (e.OriginalSource == tabs)
                    footer.Visibility = tabs.SelectedItem == about.Tab ? Visibility.Collapsed : Visibility.Visible;
            };
        }
    }

    private sealed record DisplayPreset(int Width)
    {
        public string Label => GameDisplay.Caption(Width);
    }

    private static StackPanel Tab(TabControl control, string title)
    {
        var fields = new StackPanel { Margin = new(17, 16, 17, 11) };
        control.Items.Add(new TabItem { Header = title, Content = new ScrollViewer { Content = fields,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        return fields;
    }

    private void AddEntry(bool folder)
    {
        string? path = Pick(this, folder, "应用程序|*.exe");
        if (path is null) return;
        if (entries.Count == 24) { notice.Text = "最多可添加 24 个项目启动项。"; return; }
        var item = new LaunchEntry(Path.GetFileNameWithoutExtension(Path.TrimEndingDirectorySeparator(path)), path, []);
        entries.Add(item);
        apps.SelectedItem = item;
    }

    private sealed class ArgumentField
    {
        public string Value { get; set; } = "";
    }

    private void EditEntry()
    {
        int index = apps.SelectedIndex;
        if (index < 0) return;
        var old = entries[index];
        var editor = Ui.Dialog(this, "编辑启动项", 665, 560);
        var page = Ui.Page("编辑启动项");
        var footer = new DockPanel { Margin = new(0, 9, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(actions, Dock.Right);
        footer.Children.Add(actions);
        var feedback = Ui.Info();
        feedback.Foreground = Ui.Brush("Danger");
        footer.Children.Add(feedback);
        page.Children.Add(footer);
        editor.Content = page;
        var form = new StackPanel { Margin = new(0, 0, 5, 0) };
        page.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var name = Field(form, "显示名称", old.Name);
        var program = Field(form, "程序或文件夹", old.Program, choose: "应用程序|*.exe");
        Action(Row(form), "选择项目文件夹", () =>
        {
            if (Pick(editor, true, "") is string folder) program.Text = folder;
        });
        var directory = Field(form, "工作目录（可选）", old.Directory, folder: true);
        Label(form, "启动参数");
        var arguments = new ObservableCollection<ArgumentField>(old.Arguments.Select(value => new ArgumentField { Value = value }));
        var table = Ui.Grid(("每行一个参数", "Value", 0));
        table.IsReadOnly = false;
        table.Height = 118;
        table.ItemsSource = arguments;
        form.Children.Add(table);
        var controls = Row(form);
        Action(controls, "添加参数", () =>
        {
            if (arguments.Count >= 32) { feedback.Text = "最多可添加 32 个参数。"; return; }
            var added = new ArgumentField();
            arguments.Add(added);
            table.SelectedItem = added;
            table.CurrentCell = new DataGridCellInfo(added, table.Columns[0]);
            table.Focus();
            table.BeginEdit();
        });
        var remove = Action(controls, "移除参数", () => { if (table.SelectedItem is ArgumentField item) arguments.Remove(item); });
        remove.IsEnabled = false;
        table.SelectionChanged += (_, _) => remove.IsEnabled = table.SelectedItem is ArgumentField;
        Action(actions, "取消", () => editor.DialogResult = false).IsCancel = true;
        Ui.Style(Action(actions, "保存启动项", () =>
        {
            try
            {
                table.CommitEdit(DataGridEditingUnit.Cell, true);
                table.CommitEdit(DataGridEditingUnit.Row, true);
                var edited = new LaunchEntry(name.Text.Trim(), program.Text.Trim(), arguments.Select(item => item.Value).ToArray(), directory.Text.Trim());
                (initial with { Apps = [edited] }).Validate();
                entries[index] = edited;
                apps.SelectedIndex = index;
                editor.DialogResult = true;
            }
            catch (Exception ex) { feedback.Text = CageException.From(ex, "CG401").Display; }
        }), "Primary").IsDefault = true;
        editor.ShowDialog();
    }

    private void GamePathHint(Panel paths)
    {
        var details = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new(0, 0, 0, 5) };
        paths.Children.Add(details);
        var row = new WrapPanel();
        paths.Children.Add(row);
        var apply = Action(row, "使用检测到的主程序", () =>
        {
            if (details.Tag is string target) game.Text = target;
        });
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        int revision = 0;
        async void Refresh(object? sender, EventArgs e)
        {
            timer.Stop();
            int stamp = revision;
            var value = game.Text;
            var plan = await Task.Run(() => GameLocation.Resolve(value));
            if (stamp != revision) return;
            details.Tag = plan.Game;
            details.SetResourceReference(TextBlock.ForegroundProperty, plan.Warning == null ? "Muted" : "Warning");
            details.Text = plan.Warning == null
                ? (string.IsNullOrWhiteSpace(value) ? "自动检测到 " : "游戏主程序 ") + plan.Game
                : plan.Warning + (plan.Game == null ? " " + GameLocation.Help : "\n建议使用 " + plan.Game);
            apply.Visibility = plan.Game != null && plan.Warning != null ? Visibility.Visible : Visibility.Collapsed;
        }
        timer.Tick += Refresh;
        game.TextChanged += (_, _) =>
        {
            revision++;
            timer.Stop();
            apply.Visibility = Visibility.Collapsed;
            details.Text = "正在检查游戏路径…";
            timer.Start();
        };
        game.Unloaded += (_, _) => timer.Stop();
        game.Loaded += Refresh;
        apply.Visibility = Visibility.Collapsed;
    }

    private void Save()
    {
        try
        {
            if (!int.TryParse(seconds.Text, out var sampling) || !int.TryParse(pressure.Text, out var threshold) ||
                !int.TryParse(pixels.Text, out var size) || display.SelectedValue is not int width)
                throw new CageException("CG401", "分辨率、采样间隔、阈值和识别宽度需要整数。");
            string selected = game.Text.Trim();
            if (selected.Length != 0 && !selected.Equals(initial.Game, StringComparison.OrdinalIgnoreCase))
            {
                var location = GameLocation.Resolve(selected);
                if (location.Warning != null)
                {
                    if (location.Game == null && location.Launcher == null)
                    {
                        notice.Text = location.Warning + " " + GameLocation.Help;
                        return;
                    }
                    string body = location.Warning + (location.Game != null
                        ? "\n\n建议使用\n" + location.Game + "\n\n返回后可点“使用检测到的主程序”。"
                        : "\n\n" + GameLocation.Help);
                    if (!Ui.Confirm(GetWindow(game), "是否保留所选路径？", body, "仍保存所选路径", "返回设置",
                        destructive: true)) return;
                }
            }
            Store.Save(initial with
            {
                Game = selected, Browser = browser.Text.Trim(), Projects = root.Text.Trim(), MiliastraTools = miliastraTools.Text.Trim(),
                DisplayWidth = width, GameWidth = (int)gameSize.SelectedValue, Audio = audio.IsChecked == true, AudioMonitor = audioMonitor.IsChecked == true, SampleSeconds = sampling,
                PressurePercent = threshold, OcrWidth = size, OcrLanguage = locale.Text.Trim(),
                Apps = entries.ToArray(), BrowserProxy = proxy.Text.Trim(), Wireshark = analyzer.Text.Trim(),
                CaptureInterface = networkDevice.Text.Trim(), CaptureFilter = captureFilter.Text.Trim(),
                AllowMcpInputOnStart = mcpInput.IsChecked == true, AutoMinimizeOnOperation = autoMinimize.IsChecked == true, AutoConnectOnStart = autoConnect.IsChecked == true,
                StartupProtection = startupProtection.IsChecked == true,
                Appearance = mainTheme.SelectedValue as string ?? AppearanceMode.Light,
                FollowMainAppearance = followTheme.IsChecked == true,
                WorkerAppearance = workerTheme.SelectedValue as string ?? AppearanceMode.Light,
                StartupEntries = startupEntries.Text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            });
            if (PageSaved is not null) { PageSaved(); return; }
            DialogResult = true;
        }
        catch (Exception error) { notice.Text = CageException.From(error, "CG401").Display; }
    }

    internal static TextBox Field(Panel panel, string title, string value, string? choose = null, bool folder = false, string? hint = null)
    {
        Label(panel, title);
        if (hint is not null) panel.Children.Add(Ui.Style(new TextBlock { Text = hint, FontSize = 11, Margin = new(0, 0, 0, 4) }, "Secondary"));
        var row = new DockPanel { Margin = new(0, 0, 0, 8) };
        var field = new TextBox { Text = value, MinHeight = 28, Padding = new(5) };
        if (choose is not null || folder)
        {
            var button = new Button { Content = "浏览", Margin = new(7, 0, 0, 0), Padding = new(8, 2, 8, 2) };
            DockPanel.SetDock(button, Dock.Right);
            button.Click += (_, _) =>
            {
                string? path = Pick(GetWindow(panel), folder, choose ?? "");
                if (path is not null) field.Text = Path.IsPathFullyQualified(path) &&
                    path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) ?
                    Path.GetRelativePath(AppContext.BaseDirectory, path) : path;
            };
            row.Children.Add(button);
        }
        System.Windows.Automation.AutomationProperties.SetName(field, title);
        row.Children.Add(field);
        panel.Children.Add(row);
        return field;
    }

    private static ComboBox ThemeChoice(Panel panel, string value)
    {
        var box = new ComboBox { Width = 170, HorizontalAlignment = HorizontalAlignment.Left,
            SelectedValuePath = "Tag", Margin = new(0, 0, 0, 8) };
        box.Items.Add(new ComboBoxItem { Content = "浅色（日间）", Tag = AppearanceMode.Light });
        box.Items.Add(new ComboBoxItem { Content = "深色（夜间）", Tag = AppearanceMode.Dark });
        box.SelectedValue = AppearanceMode.Normalize(value);
        System.Windows.Automation.AutomationProperties.SetName(box, "外观主题");
        panel.Children.Add(box);
        return box;
    }

    internal static string? Pick(Window owner, bool folder, string filter)
    {
        if (folder)
        {
            using var picker = new Forms.FolderBrowserDialog { UseDescriptionForTitle = true, Description = "选择文件夹" };
            return picker.ShowDialog() == Forms.DialogResult.OK ? picker.SelectedPath : null;
        }
        var file = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        return file.ShowDialog(owner) == true ? file.FileName : null;
    }

    internal static WrapPanel Row(Panel panel)
    {
        var row = new WrapPanel { Margin = new(0, 4, 0, 5) };
        panel.Children.Add(row);
        return row;
    }

    internal static Button Action(Panel row, string label, Action click)
    {
        var button = new Button { Content = label, Padding = new(10, 5, 10, 5), Margin = new(0, 0, 7, 3) };
        button.Click += (_, _) => click();
        row.Children.Add(button);
        return button;
    }

    internal static void Label(Panel panel, string title) => panel.Children.Add(
        new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 4) });

    private static StackPanel Column(Grid grid, int index, string? title)
    {
        var column = new StackPanel { Margin = new(0, 0, 10, 0) };
        Grid.SetColumn(column, index);
        grid.Children.Add(column);
        if (title is not null) Label(column, title);
        return column;
    }
}
