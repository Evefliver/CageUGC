using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Runtime.InteropServices;

namespace CageUGC;

internal enum AlertKind { Info, Success, Warning, Danger }

internal static class Ui
{
    internal static void Install(Application app)
    {
        app.Resources.MergedDictionaries.Add(
            new ResourceDictionary { Source = new Uri("/CageUGC;component/UiTheme.xaml", UriKind.Relative) });
        if (!windowThemeHooked)
        {
            windowThemeHooked = true;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) => { if (sender is Window window) ApplyWindowTheme(window); }), true);
        }
    }

    private static bool windowThemeHooked;
    private static Dictionary<string, Color>? lightPalette;
    internal static string Theme { get; private set; } = AppearanceMode.Light;

    // Dark palette: same semantic roles as the light theme, re-toned for a dark desktop.
    private static readonly Dictionary<string, string> DarkColors = new()
    {
        ["Canvas"] = "#0E1621", ["Rail"] = "#111C2A", ["Surface"] = "#162333", ["Ink"] = "#DDE8F5",
        ["Muted"] = "#92A5BA", ["Line"] = "#2B3A4E", ["Accent"] = "#5EA8FF", ["PrimaryBg"] = "#2864AC", ["Tint"] = "#1B3552",
        ["Success"] = "#6CD2A4", ["Warning"] = "#E8B464", ["Danger"] = "#F58E97",
        ["SuccessTint"] = "#17382D", ["WarningTint"] = "#3A2C18", ["DangerTint"] = "#3D2027",
        ["WashBrush"] = "#DCEAFF", ["DialogDangerBorder"] = "#7D2A33", ["DialogDangerBg"] = "#AC3640",
        ["ToolbarBg"] = "#1B293A", ["ToolbarInk"] = "#C6D5E5", ["ToolbarStroke"] = "#304256",
        ["ConnectBg"] = "#245FAF", ["ConnectStroke"] = "#367BD6",
        ["WorkspaceBg"] = "#163A30", ["WorkspaceStroke"] = "#2C5848", ["WorkspaceInk"] = "#9AD7BE",
        ["DetachBg"] = "#3B301F", ["DetachStroke"] = "#5A4A30", ["DetachInk"] = "#E7C88D",
        ["MigrateBg"] = "#1B293A", ["MigrateStroke"] = "#304256", ["MigrateInk"] = "#C6D5E5",
        ["FitBg"] = "#183446", ["FitStroke"] = "#2C5068", ["FitInk"] = "#8FC2DD",
        ["SwitchWindowBg"] = "#202B42", ["SwitchWindowStroke"] = "#3B4865", ["SwitchWindowInk"] = "#B4C3E5",
        ["LogoffBg"] = "#3B2228", ["LogoffStroke"] = "#5B343D", ["LogoffInk"] = "#F2A5AD",
        ["LogoffArmedBg"] = "#A93440", ["LogoffArmedStroke"] = "#C45C67",
        ["ToggleStroke"] = "#34495F", ["ToggleInk"] = "#B8C9DE", ["ToggleRootBg"] = "#142030",
        ["ToggleTrackBg"] = "#4F6378", ["ToggleTrackStroke"] = "#62768A",
        ["ToggleControlBg"] = "#2D6CAE", ["TogglePointerBg"] = "#2F7774",
        ["ComboHoverBg"] = "#22435F", ["SwitchTrackBg"] = "#5C6D82", ["DisabledInk"] = "#7D8EA4",
        ["TabHoverBg"] = "#26374B", ["GridLine"] = "#26364A", ["GridAlt"] = "#142130", ["GridHeader"] = "#1A2B3F",
        ["RailStateBg"] = "#132131", ["RailStateDot"] = "#6F8398",
        ["PreviewBg"] = "#182535", ["PreviewBorder"] = "#344558", ["PreviewBadgeBg"] = "#263A51",
        ["PreviewBadgeInk"] = "#BED9FF", ["PreviewMuted"] = "#B9C9DD",
        ["ScrollThumbBrush"] = "#405269", ["ScrollThumbHoverBrush"] = "#5A708B"
    };

    internal static void ApplyTheme(string theme)
    {
        if (Application.Current is not { } app) return;
        Theme = AppearanceMode.Normalize(theme);
        lightPalette ??= new Dictionary<string, Color>();
        foreach (var entry in DarkColors)
        {
            if (app.TryFindResource(entry.Key) is SolidColorBrush brush && !lightPalette.ContainsKey(entry.Key))
                lightPalette[entry.Key] = brush.Color;
        }
        bool dark = Theme == AppearanceMode.Dark;
        foreach (var entry in DarkColors)
        {
            if (!lightPalette.TryGetValue(entry.Key, out var light)) continue;
            Color color = dark ? (Color)ColorConverter.ConvertFromString(entry.Value) : light;
            // The brushes loaded from the XAML resource dictionary are frozen. DynamicResource
            // consumers listen to the dictionary, so install a fresh brush as a local resource.
            app.Resources[entry.Key] = new SolidColorBrush(color);
        }
        foreach (Window window in app.Windows) ApplyWindowTheme(window);
        ThemeChanged?.Invoke();
    }

    internal static event Action? ThemeChanged;

    private static void ApplyWindowTheme(Window window)
    {
        try
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int dark = Theme == AppearanceMode.Dark ? 1 : 0;
            if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
        }
        catch (Exception) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int bytes);

    internal static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    internal static T Style<T>(T element, string key) where T : FrameworkElement
    {
        element.SetResourceReference(FrameworkElement.StyleProperty, key);
        return element;
    }

    internal static Window Dialog(Window owner, string title, double width, double height)
    {
        var dialog = Style(new Window
        {
            Owner = owner, Title = $"{title} · CageUGC", Width = width, Height = height, MinWidth = 530, MinHeight = 345,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        }, "WindowChrome");
        WindowSizing.Attach(dialog);
        return dialog;
    }

    // In-app themed alerts and confirmations. Every CageUGC message dialog uses this instead of the
    // native Win32 MessageBox, so type, spacing, icon colours and action buttons follow UiTheme.
    internal static void Alert(Window? owner, string title, string message, AlertKind kind = AlertKind.Info, string close = "知道了")
    {
        var dialog = AlertWindow(owner, title, message, kind, out var actions);
        var accept = DialogButton(close, primary: true);
        accept.IsDefault = true;
        accept.IsCancel = true;
        actions.Children.Add(accept);
        dialog.ShowDialog();
    }

    internal static bool Confirm(Window? owner, string title, string message, string confirm, string cancel,
        AlertKind kind = AlertKind.Warning, bool destructive = false)
    {
        var dialog = AlertWindow(owner, title, message, kind, out var actions);
        var decline = DialogButton(cancel, primary: false);
        decline.IsCancel = true;
        decline.Click += (_, _) => dialog.DialogResult = false;
        var accept = DialogButton(confirm, primary: true, danger: destructive);
        // Destructive confirmations never default to the destructive choice: Enter / Space keeps the clone.
        if (destructive) decline.IsDefault = true; else accept.IsDefault = true;
        accept.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(decline);
        actions.Children.Add(accept);
        return dialog.ShowDialog() == true;
    }

    internal static Button DialogButton(string label, bool primary, bool danger = false)
    {
        var button = new Button { Content = label, MinWidth = 96, Padding = new Thickness(18, 7, 18, 7), Margin = new Thickness(8, 0, 0, 0) };
        if (danger) return Style(button, "DialogDanger");
        return primary ? Style(button, "Primary") : button;
    }

    private static void EnsureTheme()
    {
        if (Application.Current is null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Install(app);
        }
        else if (Application.Current.TryFindResource("WindowChrome") is null) Install(Application.Current);
    }

    internal static Window AlertWindow(Window? owner, string title, string message, AlertKind kind, out StackPanel actions)
    {
        EnsureTheme();
        Window? activeOwner = owner is { IsVisible: true } ? owner : null;
        var dialog = Style(new Window
        {
            Title = $"{title} · CageUGC", Width = 560, SizeToContent = SizeToContent.Height,
            MinHeight = 220, MaxHeight = SystemParameters.WorkArea.Height * 0.86, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Owner = activeOwner,
            WindowStartupLocation = activeOwner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            UseLayoutRounding = true, SnapsToDevicePixels = true
        }, "WindowChrome");
        (string Glyph, string Tint, string Ink) tone = kind switch
        {
            AlertKind.Success => ("✓", "SuccessTint", "Success"),
            AlertKind.Warning => ("!", "WarningTint", "Warning"),
            AlertKind.Danger => ("×", "DangerTint", "Danger"),
            _ => ("i", "Tint", "Accent")
        };
        var badge = new Border
        {
            Width = 42, Height = 42, CornerRadius = new CornerRadius(13), Background = Brush(tone.Tint),
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 14, 0),
            Child = new TextBlock
            {
                Text = tone.Glyph, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brush(tone.Ink),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        DockPanel.SetDock(badge, Dock.Left);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = "CageUGC", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brush("Muted") });
        words.Children.Add(new TextBlock
        {
            Text = title, FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = Brush("Ink"),
            Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap
        });
        var header = new DockPanel();
        header.Children.Add(badge);
        header.Children.Add(words);

        var body = new TextBlock
        {
            Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 21, FontSize = 13, Foreground = Brush("Ink")
        };
        var scroll = new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false, MaxHeight = Math.Max(120, SystemParameters.WorkArea.Height * 0.86 - 250)
        };
        var card = new Border
        {
            Background = Brush("Surface"), BorderBrush = Brush("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 15, 18, 15), Margin = new Thickness(0, 18, 0, 0),
            Child = scroll
        };
        actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };

        var root = new System.Windows.Controls.Grid { Margin = new Thickness(24, 20, 24, 20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        System.Windows.Controls.Grid.SetRow(header, 0);
        System.Windows.Controls.Grid.SetRow(card, 1);
        System.Windows.Controls.Grid.SetRow(actions, 2);
        root.Children.Add(header);
        root.Children.Add(card);
        root.Children.Add(actions);
        dialog.Content = root;
        return dialog;
    }

    internal static DockPanel Page(string title, string? subtitle = null)
    {
        var root = new DockPanel { Margin = new(20) };
        var header = new StackPanel { Margin = new(0, 0, 0, 14), Tag = "PageHeader" };
        header.Children.Add(Style(new TextBlock { Text = title }, "PageTitle"));
        if (!string.IsNullOrWhiteSpace(subtitle))
            header.Children.Add(Style(new TextBlock { Text = subtitle, Margin = new(0, 4, 0, 0) }, "Secondary"));
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        return root;
    }

    internal static void EmbedPage(FrameworkElement content)
    {
        if (content is not DockPanel page || page.Children.Count == 0 ||
            page.Children[0] is not StackPanel { Tag: "PageHeader" } header) return;
        page.Margin = new Thickness(0);
        header.Children[0].Visibility = Visibility.Collapsed;
        header.Margin = new Thickness(1, 0, 0, 9);
        if (header.Children.Count == 1) header.Visibility = Visibility.Collapsed;
    }

    internal static (StackPanel Left, StackPanel Right) ResponsiveColumns(Panel host, double breakpoint, double leftWeight = 1,
        double rightWeight = 1)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var left = new StackPanel();
        var right = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        System.Windows.Controls.Grid.SetRow(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        grid.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged) return;
            bool wide = e.NewSize.Width >= breakpoint;
            grid.ColumnDefinitions[0].Width = new GridLength(wide ? leftWeight : 1, GridUnitType.Star);
            grid.ColumnDefinitions[1].Width = wide ? new GridLength(rightWeight, GridUnitType.Star) : new GridLength(0);
            System.Windows.Controls.Grid.SetColumn(right, wide ? 1 : 0);
            System.Windows.Controls.Grid.SetRow(right, wide ? 0 : 1);
            right.Margin = wide ? new Thickness(17, 0, 0, 0) : new Thickness(0, 10, 0, 0);
        };
        host.Children.Add(grid);
        return (left, right);
    }

    internal static TextBlock Info(string text = "") => Style(new TextBlock { Text = text, Margin = new(1, 8, 1, 3),
        VerticalAlignment = VerticalAlignment.Center }, "Secondary");

    internal static TextBox Report(string text = "") => new()
    {
        Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(12)
    };

    internal static DataGrid Grid(params (string Title, string Path, double Width)[] fields)
    {
        var table = new DataGrid();
        foreach (var (title, path, width) in fields)
        {
            var binding = new Binding(path);
            if (path == "Updated") binding.StringFormat = "yyyy-MM-dd HH:mm";
            table.Columns.Add(new DataGridTextColumn { Header = title, Binding = binding,
                Width = width > 0 ? new DataGridLength(width) : new DataGridLength(1, DataGridLengthUnitType.Star) });
        }
        return table;
    }
}
