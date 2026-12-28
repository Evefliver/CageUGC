using System.Collections;
using System.Diagnostics;
using System.Resources;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace CageUGC;

internal static class UsageNotice
{
    internal const string Title = "使用风险与免责声明";
    private static string Record => Path.Combine(Store.Root, "usage-notice-v1.accepted");
    internal static bool Acknowledged => File.Exists(Record);
    private const string Terms = "https://fastcdn.mihoyo.com/static-resource-v2/2026/11/06/af30530fba8d0e718fec7630aacccfc6_5312280646659390797.pdf";

    internal static string LoadText(string? baseDirectory = null)
    {
        // WPF Application.GetResourceStream returns null for .md parts because WPF's ResourceContainer
        // only exposes PackageParts with known resource MIME types. Read the published sibling file or
        // the embedded .g.resources entry directly instead.
        string dir = baseDirectory ?? AppContext.BaseDirectory;
        foreach (string name in new[] { "使用声明.md", "USAGE-NOTICE.md" })
        {
            string path = Path.Combine(dir, name);
            if (File.Exists(path)) return File.ReadAllText(path, Encoding.UTF8);
        }

        var assembly = typeof(UsageNotice).Assembly;
        using Stream? manifest = assembly.GetManifestResourceStream(assembly.GetName().Name + ".g.resources");
        if (manifest is not null)
        {
            using var resources = new ResourceReader(manifest);
            foreach (DictionaryEntry entry in resources)
            {
                if (entry.Key is not string key ||
                    !string.Equals(key, "assets/usage-notice.md", StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.Value is Stream stream)
                {
                    using (stream)
                    using (var text = new StreamReader(stream, Encoding.UTF8, true))
                        return text.ReadToEnd();
                }
                if (entry.Value is byte[] bytes) return Encoding.UTF8.GetString(bytes);
            }
        }
        throw new InvalidOperationException("使用声明内容缺失：未找到随附的 使用声明.md 或内置资源 assets/usage-notice.md。");
    }

    internal static StackPanel Body()
    {
        var body = new StackPanel { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(4, 0, 14, 12) };
        using var reader = new StringReader(LoadText());
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line.StartsWith("# ", StringComparison.Ordinal)) continue;
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                body.Children.Add(Ui.Style(new TextBlock { Text = line[3..], Margin = new(0, 16, 0, 5) }, "SectionTitle"));
                continue;
            }
            body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 23 });
        }
        var link = new Hyperlink(new Run("查看《原神游戏使用许可及服务协议》")) { NavigateUri = new Uri(Terms) };
        link.RequestNavigate += (_, e) =>
        {
            e.Handled = true;
            try { Process.Start(new ProcessStartInfo(Terms) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { Clipboard.SetText(Terms); }
        };
        var linkLine = new TextBlock { Margin = new(0, 18, 0, 0) };
        linkLine.Inlines.Add(link);
        body.Children.Add(linkLine);
        return body;
    }

    internal static DockPanel Page()
    {
        var page = Ui.Page(Title);
        var body = Body();
        page.Children.Add(Ui.Style(new Border { Padding = new(17, 13, 16, 6), Child = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body
        } }, "PaddedCard"));
        return page;
    }

    internal static bool ConfirmFirstUse()
    {
        if (Acknowledged) return true;
        var page = Page();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        page.Children.Insert(page.Children.Count - 1, buttons);
        var exit = new Button { Content = "退出", IsCancel = true, Margin = new(0, 0, 8, 0) };
        var accept = Ui.Style(new Button { Content = "我已阅读，继续使用" }, "Primary");
        buttons.Children.Add(exit);
        buttons.Children.Add(accept);
        var window = Ui.Style(new Window
        {
            Title = Title, Width = 740, Height = 650, MinWidth = 440, MinHeight = 350, Content = page,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        }, "WindowChrome");
        WindowSizing.Attach(window);
        window.Loaded += (_, _) => exit.Focus();
        accept.Click += (_, _) =>
        {
            Directory.CreateDirectory(Store.Root);
            File.WriteAllText(Record, DateTimeOffset.UtcNow.ToString("O"));
            window.DialogResult = true;
        };
        return window.ShowDialog() == true;
    }
}
