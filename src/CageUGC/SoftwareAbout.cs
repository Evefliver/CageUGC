using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace CageUGC;

internal sealed class SoftwareAbout
{
    private readonly Button update = Ui.Style(new Button { Content = "检查更新", MinWidth = 102, Margin = new(12,0,0,0),
        VerticalAlignment = VerticalAlignment.Center }, "Primary");
    private readonly TextBlock status = Ui.Info();
    internal TabItem Tab { get; }

    internal SoftwareAbout(Func<Task>? check,UpdateChannel? channel=null,Func<Task>? restore=null)
    {
        var content = new StackPanel { Margin = new(21,18,21,22) };
        Tab = new TabItem { Header = "关于软件", Content = new ScrollViewer
            { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } };
        var top = new DockPanel();
        if (check != null)
        {
            AutomationProperties.SetName(update, "检查更新");
            update.Click += async (_, _) => await check();
            DockPanel.SetDock(update, Dock.Right);
            top.Children.Add(update);
        }
        else status.Text = "软件更新由主桌面的「设置 › 关于软件」管理。";
        var icon = new Image { Width = 48, Height = 48, Source = (ImageSource)Application.Current.FindResource("CageIcon"),
            Margin = new(0,0,13,0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        var labels = new StackPanel();
        labels.Children.Add(new TextBlock { Text = "CageUGC", FontSize = 21, FontWeight = FontWeights.SemiBold });
        labels.Children.Add(Ui.Style(new TextBlock { Text = "版本 " + Program.Version + "   ·   Windows x64",
            TextWrapping = TextWrapping.Wrap, Margin = new(0,3,0,0) }, "Secondary"));
        top.Children.Add(labels);
        content.Children.Add(top);
        content.Children.Add(status);
        if(channel!=null)content.Children.Add(new UpdateMeter(channel));
        if(restore!=null&&UpdateTransaction.Read(AppContext.BaseDirectory,Program.Version) is { } prior)
        {
            var rollback=Ui.Style(new Button{Content="回退至 "+prior.Info.From.Split('+')[0],HorizontalAlignment=HorizontalAlignment.Left,
                Margin=new(0,5,0,3),ToolTip="核对上次更新备份，保留本机数据"},"Quiet");
            rollback.Click+=async (_,_)=>await restore();
            content.Children.Add(rollback);
        }
        void Section(string title)
        {
            var divider = new Border { Height = 1, Margin = new(0,16,0,14) };
            divider.SetResourceReference(Border.BackgroundProperty, "Line");
            content.Children.Add(divider);
            content.Children.Add(Ui.Style(new TextBlock { Text = title, Margin = new(0,0,0,9) }, "SectionTitle"));
        }
        void Line(string label, string details)
        {
            var row = new DockPanel { Margin = new(0,4,0,5) };
            row.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Width = 99, LineHeight = 22 });
            row.Children.Add(new TextBlock { Text = details, TextWrapping = TextWrapping.Wrap, LineHeight = 22 });
            content.Children.Add(row);
        }
        Section("使用说明");
        Line("连接分身", "在工作台选择「分身桌面」，连接后打开分身里的工作台。文件在「文件传输」中收发。");
        Line("让 AI 操作", "复制 MCP 配置并接入客户端。在分身工作台单独授权键鼠或声音。要接手时先点「暂停 AI」，再开启手动控制。");
        Line("2D 模拟器", "在工作台切换到「2D 模拟器」。首次使用在「组件与更新」中安装。跟随分身可看当前编辑，预览存档只读已保存的内容。");
        Line("测试与协作", "在测试中心查看过程、预检步骤和导出记录。多 AI 协作中可切换会话、管理租约和共享资料。");
        Line("连接其他工具", "在「扩展」给本机程序分配权限，或接入外部工具。只向受信任的程序开放所需功能。");
        Section("使用声明");
        content.Children.Add(UsageNotice.Body());
    }

    internal void SetStatus(bool busy, bool installing, string? version, string message)
    {
        update.IsEnabled = !busy;
        update.Content = installing ? "正在下载…" : busy ? "正在检查…" : version == null ? "检查更新" : $"更新至 {version}";
        status.Text = message;
    }
}
