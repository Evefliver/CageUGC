using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CageUGC;

// Windows 11 Task Manager exits with HRESULT 0x80070032 (ERROR_NOT_SUPPORTED) inside child
// sessions even when launched through Explorer, so CageUGC provides a small session-local
// process manager with the essentials instead of handing the user a dead button.
internal sealed class ProcessManagerWindow : Window
{
    private sealed record ProcessRow(string Name, int Id, string Memory, int Threads, long Bytes);
    private readonly DataGrid table;
    private readonly TextBlock summary;
    private readonly TextBlock notice;
    private readonly Button endButton;
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private readonly int session = Sessions.Current;
    private bool refreshing;

    internal ProcessManagerWindow(Window owner)
    {
        Owner = owner;
        Title = "任务管理器 · CageUGC";
        Ui.Style(this, "WindowChrome");
        Width = 760;
        Height = 580;
        MinWidth = 580;
        MinHeight = 390;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowSizing.Attach(this);

        var page = Ui.Page("任务管理器");
        Content = page;
        var body = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.Children.Add(body);

        var intro = new TextBlock
        {
            Text = "分身运行在 Windows 子会话中，系统任务管理器不支持在这里启动。此处只列出当前分身的进程，可查看内存占用并结束任务。",
            Foreground = Ui.Brush("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4)
        };
        summary = new TextBlock { Foreground = Ui.Brush("Ink"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 9) };
        var top = new StackPanel();
        top.Children.Add(intro);
        top.Children.Add(summary);
        Grid.SetRow(top, 0);
        body.Children.Add(top);

        table = Ui.Grid(("进程", "Name", 0), ("PID", "Id", 82), ("内存", "Memory", 112), ("线程", "Threads", 70));
        table.IsReadOnly = true;
        table.SelectionMode = DataGridSelectionMode.Single;
        table.SelectionUnit = DataGridSelectionUnit.FullRow;
        table.CanUserAddRows = table.CanUserDeleteRows = false;
        table.IsSynchronizedWithCurrentItem = false;
        AutomationProperties.SetName(table, "分身进程列表");
        table.SelectionChanged += (_, _) => UpdateSelection();
        Grid.SetRow(table, 1);
        body.Children.Add(table);

        notice = new TextBlock { Foreground = Ui.Brush("Danger"), TextWrapping = TextWrapping.Wrap, MinHeight = 22,
            Margin = new Thickness(0, 7, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(notice, 2);
        body.Children.Add(notice);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 9, 0, 0) };
        endButton = Ui.Style(new Button { Content = "结束任务", MinWidth = 96, Margin = new Thickness(0, 0, 8, 0) }, "DialogDanger");
        AutomationProperties.SetName(endButton, "结束任务");
        endButton.IsEnabled = false;
        endButton.Click += (_, _) => EndSelected();
        var refreshButton = new Button { Content = "刷新", MinWidth = 82, Margin = new Thickness(0, 0, 8, 0) };
        refreshButton.Click += (_, _) => Refresh(true);
        var closeButton = new Button { Content = "关闭", MinWidth = 82, IsCancel = true };
        closeButton.Click += (_, _) => Close();
        actions.Children.Add(endButton);
        actions.Children.Add(refreshButton);
        actions.Children.Add(closeButton);
        Grid.SetRow(actions, 3);
        body.Children.Add(actions);

        Loaded += (_, _) => { Refresh(true); refreshTimer.Start(); };
        Activated += (_, _) => Refresh(false);
        Closed += (_, _) => refreshTimer.Stop();
        refreshTimer.Tick += (_, _) => Refresh(false);
    }

    private void UpdateSelection()
    {
        if (table.SelectedItem is not ProcessRow row)
        {
            endButton.IsEnabled = false;
            return;
        }
        bool own = row.Id == Environment.ProcessId;
        endButton.IsEnabled = !own;
        if (own) notice.Text = "不能结束正在管理分身的 CageUGC 工作台自身。";
    }

    private void Refresh(bool full)
    {
        if (refreshing) return;
        refreshing = true;
        try
        {
            var rows = new List<ProcessRow>();
            long total = 0;
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId != session) continue;
                        long bytes = 0;
                        try { bytes = process.WorkingSet64; } catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
                        int threads = 0;
                        try { threads = process.Threads.Count; } catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { }
                        rows.Add(new ProcessRow(process.ProcessName, process.Id, MemoryText(bytes), threads, bytes));
                        total += bytes;
                    }
                    catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException or ArgumentException) { }
                }
            }
            var selected = (table.SelectedItem as ProcessRow)?.Id;
            var ordered = rows.OrderByDescending(row => row.Bytes).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            table.ItemsSource = ordered;
            summary.Text = $"会话 {session} · {ordered.Length} 个进程 · 总内存 {total / 1048576d:F0} MB";
            if (selected is int id)
                table.SelectedItem = ordered.FirstOrDefault(row => row.Id == id);
            if (full) notice.Text = "";
        }
        catch (Exception error)
        {
            var problem = CageException.From(error, "CG209");
            notice.Text = problem.Display;
            Store.Log("warning", problem.Code, problem.Message);
        }
        finally { refreshing = false; UpdateSelection(); }
    }

    private void EndSelected()
    {
        if (table.SelectedItem is not ProcessRow row || row.Id == Environment.ProcessId) return;
        bool confirmed = Ui.Confirm(this, "结束进程",
            $"将结束 {row.Name}（PID {row.Id}）。该进程及其未保存的数据会丢失，是否继续？",
            "结束进程", "取消", AlertKind.Warning, destructive: true);
        if (!confirmed) return;
        try
        {
            using var process = Process.GetProcessById(row.Id);
            if (process.SessionId != session) throw new CageException("CG209", "该进程不属于当前分身会话，结束操作已取消。");
            process.Kill();
            Store.Log("info", "CG209", $"结束分身进程 {row.Name}（PID {row.Id}）。");
            notice.Text = $"已结束 {row.Name}（PID {row.Id}）。";
            Refresh(true);
        }
        catch (Exception error)
        {
            var problem = CageException.From(error, "CG209");
            notice.Text = problem.Display;
            Store.Log("warning", problem.Code, problem.Message);
        }
    }

    private static string MemoryText(long bytes) => bytes >= 1073741824L ? $"{bytes / 1073741824d:F1} GB" : $"{bytes / 1048576d:F0} MB";
}
