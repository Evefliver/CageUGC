using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using System.Windows.Threading;

namespace CageUGC;

public partial class MainWindow : Window
{
    private readonly bool worker;
    private readonly bool oneClick;
    private readonly int? migrate;
    private readonly DispatcherTimer timer = new();
    private readonly DispatcherTimer logoutReset = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer layoutSettle = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly CancellationTokenSource close = new();
    private readonly Performance performance = new();
    private volatile Sample? sample;
    private volatile Settings settings;
    private volatile bool inputAllowed;
    private Wasapi.QuietViewer? quietViewer;
    private SessionPipe? service;
    private CloneRdpHost? rdp;
    private WindowsFormsHost? host;
    private EventWaitHandle? show;
    private RegisteredWaitHandle? showWait;
    private int? viewing;
    private int? owned;
    private bool launching;
    private bool closing;
    private bool loggingOff;
    private bool closeConfirmed;
    private bool logoutArmed;
    private bool busyVision;
    private bool autoWorkspace;
    private bool freshSession;
    private readonly bool quietStartup;
    private long started;
    private long sampled;
    private int remoteWidth;
    private int remoteHeight;
    private FileStream? manualGuard;
    private int previewAutomationDepth;
    private WindowState previewRestoreState = WindowState.Normal;
    private bool previewAutoMinimized;
    private DateTime lastPreviewEnd;
    private Window? previewChoice;
    private readonly DispatcherTimer choiceTimeout = new() { Interval = TimeSpan.FromSeconds(7) };
    private DateTime previewAutomationAt;
    private DateTime settingsStamp;
    private ProcessManagerWindow? processManager;
    private Window? pageWindow;
    private bool focusedPreview;
    private ReleaseUpdate.Release? availableRelease;
    internal string? UpdatePayload { get; private set; }
    private CodeDeskPage? codePage;
    private bool takingControl;

    public MainWindow(bool worker, bool oneClick, int? migrate = null, bool quietStartup = false)
    {
        InitializeComponent();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            if (PageHost.Visibility == Visibility.Visible) { ClosePage(); e.Handled = true; }
            else if (focusedPreview) { FocusPreview(false); e.Handled = true; }
        };
        WindowSizing.Attach(this);
        this.worker = worker;
        this.oneClick = oneClick;
        this.migrate = migrate;
        this.quietStartup = quietStartup;
        (settings, string? problem) = Store.Load();
        settingsStamp = SettingsStamp();
        Ui.ApplyTheme(AppearanceMode.Resolve(settings, worker));
        VersionText.Text = string.Join(".", Program.Version.Split('.').Take(4));
        VersionText.ToolTip = Program.Version;
        Title = worker ? $"CageUGC 工作台 · 会话 {Sessions.Current}" : "CageUGC · 分身画面";
        if (quietStartup) { ShowActivated = false; WindowState = WindowState.Minimized; }
        timer.Interval = TimeSpan.FromMilliseconds(worker ? 1000 : 500);
        timer.Tick += Tick;
        logoutReset.Tick += (_, _) => DisarmLogout(notice: "已取消注销，分身桌面保持运行。");
        layoutSettle.Tick += (_, _) =>
        {
            layoutSettle.Stop();
            LayoutPreview();
        };
        Loaded += OnLoaded;
        choiceTimeout.Tick += (_, _) => DismissPreviewChoice();
        StateChanged += (_, _) =>
        {
            if (worker || closing || WindowState == WindowState.Minimized) return;
            previewAutoMinimized = false;
            if (previewAutomationDepth > 0 && !focusedPreview && settings.AutoMinimizeOnOperation)
                Dispatcher.BeginInvoke(() =>
                {
                    if (previewAutomationDepth > 0 && !closing && !focusedPreview &&
                        settings.AutoMinimizeOnOperation && WindowState != WindowState.Minimized)
                        MinimizeForAutomation(true);
                }, DispatcherPriority.Input);
        };
        DpiChanged += (_, _) => QueuePreviewLayout();
        SizeChanged += (_, _) =>
        {
            SetRailWidth();
            QueuePreviewLayout();
        };
        Notice(problem ?? (worker ? "工作台已就绪。" : "等待连接。连接前会检查当前 Windows 子会话。"));
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (worker)
        {
            UpdateButton.Visibility = Visibility.Collapsed;
            FocusPreviewButton.Visibility = Visibility.Collapsed;
            ModeTitle.Text = "分身工作台";
            HomeLabel.Text = "工作台";
            ModeHelp.Text = "在此启动应用与项目、授予 AI 键鼠权限；配置在主桌面完成。";
            ViewerControls.Visibility = Visibility.Collapsed;
            PreviewCard.Visibility = Visibility.Collapsed;
            Workbench.Visibility = Visibility.Visible;
            // The clone is a runtime workbench, not a second settings console. Appearance,
            // network, runtimes, collaboration documents, settings and repair stay on the main desktop.
            NetworkNavButton.Visibility = RuntimesNavButton.Visibility = CollaborationNavButton.Visibility =
                SharedNavButton.Visibility = SettingsNavButton.Visibility = DiagnoseNavButton.Visibility =
                    Visibility.Collapsed;
            NavSeparator.Visibility = Visibility.Collapsed;
            ManageProjectsButton.Visibility = Visibility.Collapsed;
            WorkerNotice.Visibility = Visibility.Visible;
            RailStateText.Text = $"分身 {Sessions.Current} · 工作台在线";
            RailStateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Success");
            McpButton.IsEnabled = true;
            BuildProjects();
            if (settings.AllowMcpInputOnStart) McpInput.IsChecked = true;
            MonitorAudio.IsChecked = settings.AudioMonitor;
            CloneAudio.Allowed = settings.AudioMonitor;
            DesktopTools.LiveInputAllowed = () => inputAllowed;
            service = new SessionPipe(HandleMcp);
            service.Start();
            InputMethodGuard.Start(Sessions.Current, close.Token);
            if (quietStartup) _ = Task.Run(() => StartupGuard.Watch(settings, close.Token));
            show = new(false, EventResetMode.AutoReset, SessionPipe.ShowEvent);
            showWait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (closing) return;
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
            }), null, Timeout.Infinite, false);
        }
        else
        {
            McpButton.IsEnabled = true;
            service = new SessionPipe(HandleViewerMcp, viewer: true);
            service.Start();
            _ = CheckUpdate(false);
            if (migrate is int existing)
            {
                _ = Dispatcher.BeginInvoke(() => MigrateWorkspace(existing));
            }
            else if (oneClick && (settings.AutoConnectOnStart || quietStartup))
            {
                autoWorkspace = true;
                _ = Dispatcher.BeginInvoke(() => Connect(this, new RoutedEventArgs()));
            }
        }
        timer.Start();
        RefreshPauseButton();
        Store.Log("info", "CG001", worker ? "工作台已启动。" : "连接管理器已启动。");
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || closing) return;
        if (loggingOff) { e.Cancel = true; return; }
        if (!closeConfirmed && codePage?.Running == true &&
            !Ui.Confirm(this, "AI 会话服务仍在运行", "退出会停止本次启动的 AI 服务、任务和终端。请先保存工作。", "停止并退出", "取消", destructive: true))
        { e.Cancel = true; return; }
        if (!closeConfirmed && !worker && LogoutTarget() is int session)
        {
            e.Cancel = true;
            bool confirmed = Ui.Confirm(this, "关闭保护",
                $"分身桌面（Windows 会话 {session}）仍在运行。\n\n退出 CageUGC 前需要先注销这个分身桌面，其中的应用和未保存内容会被关闭。\n\n是否注销分身桌面并退出？",
                "注销并退出", "保留分身", AlertKind.Warning, destructive: true);
            if (confirmed)
            {
                DisarmLogout(silent: true);
                _ = LogoffAndCloseAsync(session);
            }
            else Notice($"已取消退出；分身会话 {session} 保持运行。可随时点击「注销分身」单独注销。");
            return;
        }
        closeConfirmed = true;
        closing = true;
        DismissPreviewChoice();
        codePage?.Dispose();
        inputAllowed = false;
        logoutReset.Stop();
        layoutSettle.Stop();
        logoutArmed = false;
        try { timer.Stop(); } catch (Exception error) { Store.Log("warning", "CG108", error.Message); }
        if (worker) { CloneAudio.Allowed = false; CloneAudio.Reset(); }
        try { close.Cancel(); } catch (Exception error) { Store.Log("warning", "CG108", error.Message); }
        // Detach the RDP child while its WPF and WinForms handles are still valid. Keep every
        // cleanup step isolated so a teardown race can never turn into a blocking CG900 dialog.
        try { DisconnectView(); } catch (Exception error) { Store.Log("warning", "CG108", error.Message); }
        try { service?.Dispose(); } catch (Exception error) { Store.Log("warning", "CG108", error.Message); }
        try { showWait?.Unregister(null); } catch (Exception error) { Store.Log("warning", "CG108", error.Message); }
        try { show?.Dispose(); } catch (Exception error) { Store.Log("warning", "CG108", error.Message); }
    }

    // The clone desktop owned by this viewer. Detaching the preview does not clear owned, so exiting
    // while the clone is only disconnected is protected as well.
    private int? LogoutTarget()
    {
        if (worker) return null;
        if ((viewing ?? owned) is not int session || session == Sessions.Console) return null;
        return Sessions.IsWorkSession(session) && Sessions.InUse(session) ? session : null;
    }

    private void UpdateLogoffButton()
    {
        if (worker) return;
        bool available = LogoutTarget() is not null && !loggingOff && !closing;
        LogoffButton.IsEnabled = available;
        if (!available && logoutArmed) DisarmLogout(silent: true);
    }

    private void DisarmLogout(bool silent = false, string? notice = null)
    {
        logoutReset.Stop();
        bool changed = logoutArmed || !Equals(LogoffButton.Content, "注销分身");
        logoutArmed = false;
        if (changed)
        {
            LogoffButton.Content = "注销分身";
            LogoffButton.Style = (Style)FindResource("ToolbarLogoff");
        }
        if (!silent && notice is not null) Notice(notice);
    }

    private async void LogoffSession(object sender, RoutedEventArgs e)
    {
        if (worker || loggingOff) return;
        if (LogoutTarget() is not int session)
        {
            DisarmLogout(silent: true);
            UpdateLogoffButton();
            Notice("当前没有可注销的分身桌面。");
            return;
        }
        if (!logoutArmed)
        {
            logoutArmed = true;
            LogoffButton.Content = "再次点击确认注销";
            LogoffButton.Style = (Style)FindResource("ToolbarLogoffArmed");
            logoutReset.Stop();
            logoutReset.Start();
            Notice($"将注销分身会话 {session} 并结束其中运行的应用；4 秒内再次点击「注销分身」确认。");
            return;
        }
        DisarmLogout(silent: true);
        await PerformLogoffAsync(session);
    }

    private async Task<bool> PerformLogoffAsync(int session)
    {
        if (loggingOff) return false;
        loggingOff = true;
        logoutReset.Stop();
        logoutArmed = false;
        LogoffButton.Content = "注销分身";
        LogoffButton.Style = (Style)FindResource("ToolbarLogoff");
        LogoffButton.IsEnabled = false;
        try
        {
            Notice($"正在注销分身会话 {session}，并关闭其中的应用…");
            // Release the RDP preview first. Its ActiveX host and event handlers are gone before
            // Windows tears down the session, avoiding teardown callbacks against a closed window.
            try { DisconnectView(); } catch (Exception error) { Store.Log("warning", "CG108", error.Message); }
            await Task.Run(() => Sessions.Logoff(session));
            owned = null;
            viewing = null;
            Store.Log("info", "CG115", $"已注销分身会话 {session}。");
            Notice($"分身会话 {session} 已注销，分身桌面已关闭。");
            return true;
        }
        catch (Exception error)
        {
            var problem = CageException.From(error, "CG114");
            Store.Log("warning", problem.Code, problem.Message);
            Notice(problem.Display);
            return false;
        }
        finally
        {
            loggingOff = false;
            UpdateLogoffButton();
        }
    }

    private async Task LogoffAndCloseAsync(int session)
    {
        if (await PerformLogoffAsync(session))
        {
            closeConfirmed = true;
            Close();
            return;
        }
        // The clone is still running: keep the window open and explain why exit was cancelled.
        Ui.Alert(this, "注销未完成", $"分身会话 {session} 没有注销，CageUGC 将保持打开。\n{Status.Text}", AlertKind.Warning);
    }

    private void Connect(object sender, RoutedEventArgs e)
    {
        if (rdp is not null) return;
        try
        {
            if (Sessions.Child() is int session && Sessions.IsActive(session)) MigrateWorkspace(session);
            else if (Sessions.Child() is int existing && Sessions.IsDisconnected(existing)) ConnectView(existing);
            else ConnectView(null);
        }
        catch (Exception error) { Report(error, "CG108"); }
    }

    private void FocusHome(object sender, RoutedEventArgs e)
    {
        if (PageHost.Visibility == Visibility.Visible) ClosePage();
        if (worker) Workbench.ScrollToTop();
        else if (ConnectButton.IsEnabled) ConnectButton.Focus();
        else if (OpenWorkspaceButton.IsEnabled) OpenWorkspaceButton.Focus();
    }

    private void MigrateExisting(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Sessions.Child() is int current) MigrateWorkspace(current);
            else Notice("目前没有可迁入的本机分身会话。");
        }
        catch (Exception error) { Report(error, "CG103"); }
    }

    private void ConnectView(int? expectedMigration)
    {
        if (rdp is not null) return;
        try
        {
            if (!Sessions.Enabled())
                throw new CageException("CG105", "此 Windows 尚未启用本机 RDP 子会话。可在已启用的分身或独立远程 Windows 会话里打开工作台。");
            int? existing = Sessions.Child();
            freshSession = !existing.HasValue;
            bool adopting = expectedMigration.HasValue;
            if (expectedMigration is int requested &&
                (existing != requested || requested == Sessions.Console || !Sessions.IsDisconnected(requested)))
                throw new CageException("CG102", "待迁移会话已变化，或其画面已由其他窗口连接。");
            // An active child could be controlled by BetterUGC or another viewer even if CageUGC created it.
            if (!adopting && existing is not null && (existing != owned || !Sessions.IsDisconnected(existing.Value)))
                throw new CageException("CG102", $"已存在 Windows 子会话 {existing}。请保留现有连接，或在独立远程会话内运行 CageUGC 工作台。");
            settings = Store.Load().Settings;
            int width = settings.DisplayWidth;
            remoteWidth = width;
            remoteHeight = width * 9 / 16;
            var fresh = new CloneRdpHost { Dock = System.Windows.Forms.DockStyle.Fill,
                BackColor = System.Drawing.Color.FromArgb(24, 37, 53) };
            fresh.ConnectionFailed += detail => Dispatcher.BeginInvoke(() =>
            {
                if (rdp == fresh) FailConnect(new CageException("CG108", detail));
            });
            fresh.DisplayChanged += (actualWidth, actualHeight) => Dispatcher.BeginInvoke(() =>
            {
                if (rdp != fresh || actualWidth <= 0 || actualHeight <= 0) return;
                remoteWidth = actualWidth;
                remoteHeight = actualHeight;
                LayoutPreview();
            });
            rdp = fresh;
            host = new WindowsFormsHost { Child = fresh, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Background = new SolidColorBrush(Color.FromRgb(24, 37, 53)) };
            LayoutPreview();
            PreviewDock.Children.Add(host);
            EmptyView.Visibility = Visibility.Collapsed;
            ConnectButton.IsEnabled = false;
            ConnectButton.Content = "正在连接…";
            MigrationButton.IsEnabled = false;
            DetachButton.IsEnabled = true;
            RailStateText.Text = "正在连接";
            RailStateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
            started = Stopwatch.GetTimestamp();
            sampled = 0;
            if (Sessions.Child() != existing || (existing.HasValue && !Sessions.IsDisconnected(existing.Value)))
                throw new CageException("CG102", "其他软件刚刚连接子会话。");
            if (!settings.Audio && settings.AudioMonitor)
                quietViewer = new Wasapi.QuietViewer();
            fresh.Connect(width, width * 9 / 16, settings.Audio || quietViewer != null);
            LayoutPreview();
            Notice("正在连接分身画面。");
        }
        catch (Exception error) { FailConnect(CageException.From(error, "CG108")); }
    }

    private void PreviewSizeChanged(object sender, SizeChangedEventArgs e) => QueuePreviewLayout();

    // A window drag emits many size notifications; coalesce the RDP host resize so the ActiveX
    // surface is not re-rendered for every intermediate pixel.
    private void QueuePreviewLayout()
    {
        if (host is null || rdp is null || closing) return;
        layoutSettle.Stop();
        layoutSettle.Start();
    }

    private void LayoutPreview()
    {
        if (host is null || rdp is null) return;
        var dpi = VisualTreeHelper.GetDpi(PreviewDock);
        var size = PreviewLayout.Fit((int)Math.Floor(PreviewDock.ActualWidth * dpi.DpiScaleX),
            (int)Math.Floor(PreviewDock.ActualHeight * dpi.DpiScaleY), remoteWidth, remoteHeight, rdp.UpscaleAvailable);
        if (size.Width == 0 || size.Height == 0) return;
        double width = size.Width / dpi.DpiScaleX, height = size.Height / dpi.DpiScaleY;
        if (Math.Abs(host.Width - width) < .5 && Math.Abs(host.Height - height) < .5) return;
        host.Width = width;
        host.Height = height;
    }

    private async void MigrateWorkspace(int session)
    {
        try
        {
            if (Sessions.Child() != session || session == Sessions.Console)
                throw new CageException("CG103", "指定会话已变化，迁移已取消。");
            if (Sessions.IsActive(session))
            {
                if (await EnsureWorkspace(session) && !closing && !viewing.HasValue)
                {
                    EmptyTitle.Text = "工作台已加入现有分身";
                    EmptyHelp.Text = $"会话 {session} 继续使用原有画面。请从原预览窗口查看工作台。";
                    RailStateText.Text = $"工作台 · 会话 {session}";
                    RailStateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Success");
                }
                return;
            }
            if (Sessions.IsDisconnected(session))
            {
                autoWorkspace = true;
                ConnectView(session);
                return;
            }
            throw new CageException("CG103", "当前 Windows 会话状态无法迁入工作台。");
        }
        catch (Exception error) { Report(error, "CG106"); }
    }

    private void FailConnect(CageException error)
    {
        DisconnectView();
        Report(error);
    }

    private void Detach(object sender, RoutedEventArgs e)
    {
        DisconnectView();
        Notice("画面已断开。分身会话和其中的应用保持运行。");
        Store.Log("info", "CG100", "用户断开 CageUGC 预览。");
    }

    private void DisconnectView()
    {
        var client = rdp;
        rdp = null;
        layoutSettle.Stop();
        var attached = host;
        host = null;
        if (client is not null)
            try { client.Disconnect(); } catch (Exception error) { Store.Log("warning", "CG108", error.Message); }
        if (attached is not null)
        {
            try { PreviewDock.Children.Remove(attached); }
            finally
            {
                try { attached.Dispose(); } catch (Exception error) { Store.Log("warning", "CG108", error.Message); }
            }
        }
        manualGuard?.Dispose();
        manualGuard = null;
        viewing = null;
        quietViewer?.Dispose();
        quietViewer = null;
        if (worker || closing) return;
        timer.Interval = TimeSpan.FromMilliseconds(500);
        EmptyView.Visibility = Visibility.Visible;
        EmptyTitle.Text = "分身桌面未连接";
        EmptyHelp.Text = "连接本机分身后，实时桌面会显示在这里。";
        ConnectButton.IsEnabled = true;
        ConnectButton.Content = "连接本机分身";
        ModeTitle.Text = HomeLabel.Text = "主桌面";
        MigrationButton.IsEnabled = true;
        DetachButton.IsEnabled = OpenWorkspaceButton.IsEnabled = FitWindowButton.IsEnabled =
            SwitchWindowButton.IsEnabled = ControlMode.IsEnabled = RelativeMouse.IsEnabled = false;
        ControlMode.IsChecked = RelativeMouse.IsChecked = false;
        RailStateText.Text = "等待连接";
        RailStateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Muted");
        CpuMetric.Text = RamMetric.Text = "—";
        LoadMetric.Text = "待连接";
        UpdateLogoffButton();
    }

    private async void Tick(object? sender, EventArgs e)
    {
        timer.Stop();
        try
        {
            SyncAppearance();
            RefreshPauseButton();
            if (!worker && previewAutomationDepth > 0 && DateTime.UtcNow - previewAutomationAt > TimeSpan.FromSeconds(130))
            {
                Store.Log("warning", "CG331", "AI 操作已超过执行时限，已恢复预览窗口。");
                RestorePreviewWindow();
                previewAutomationDepth = 0;
            }
            int? target = worker ? Sessions.Current : TickView();
            if (worker)
            {
                bool connected = Sessions.IsActive(Sessions.Current);
                service?.ObserveConnection(connected && !DesktopProtection.Paused);
                if (inputAllowed && !connected) McpInput.IsChecked = false;
                if (!connected || DesktopProtection.Paused || !settings.AudioMonitor) CloneAudio.Reset();
                if (!settings.AudioMonitor) MonitorAudio.IsChecked = false;
                AudioActivity.Text = CloneAudio.Listening ? "● 正在监听分身声音" :
                    CloneAudio.Allowed ? "空闲 · 仅在 MCP 请求时采集" : "分身音频监听已关闭";
            }
            int interval = settings.SampleSeconds * (sample?.Pressure == true ? 2 : 1);
            if (target is int id && (sampled == 0 || Stopwatch.GetElapsedTime(sampled).TotalSeconds >= interval))
            {
                sampled = Stopwatch.GetTimestamp();
                var next = await Task.Run(() => performance.Read(id, settings.PressurePercent), close.Token);
                if (!closing && (worker || viewing == id))
                {
                    sample = next;
                    CpuMetric.Text = next.Cpu is double ratio ? $"{ratio:F1}%" : "采样中";
                    RamMetric.Text = next.RamMb >= 1024 ? $"{next.RamMb / 1024d:F1} GB" : $"{next.RamMb} MB";
                    LoadMetric.Text = next.Pressure ? "已降频" : "正常";
                    LoadMetric.SetResourceReference(TextBlock.ForegroundProperty, next.Pressure ? "Warning" : "Ink");
                    LoadMetric.ToolTip = $"{next.Processes} 个进程  ·  系统内存 {next.MemoryLoad?.ToString("F0") ?? "–"}%";
                }
            }
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception ex)
        {
            if (worker) Report(ex, "CG503");
            else FailConnect(CageException.From(ex, "CG108"));
        }
        finally { if (!closing) timer.Start(); }
    }

    private int? TickView()
    {
        if (rdp is null) return null;
        int state = rdp.ConnectionState;
        if (state == 1 && viewing.HasValue) return viewing;
        if (state == 1 && Sessions.Child() is int id && Sessions.IsWorkSession(id))
        {
            viewing = owned = id;
            rdp.Enabled = false;
            ModeTitle.Text = "分身桌面";
            LayoutPreview();
            ControlMode.IsEnabled = OpenWorkspaceButton.IsEnabled = FitWindowButton.IsEnabled =
                SwitchWindowButton.IsEnabled = McpButton.IsEnabled = true;
            ConnectButton.Content = "已连接";
            RailStateText.Text = $"会话 {id} · 观看";
            RailStateDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Success");
            Notice($"已连接 Windows 分身会话 {id}。可打开工作台，或直接在预览中操作。");
            Store.Log("info", "CG100", $"连接 Windows 子会话 {id}。");
            timer.Interval = TimeSpan.FromMilliseconds(900);
            UpdateLogoffButton();
            if (autoWorkspace || freshSession && settings.StartupProtection)
            {
                bool showWorkspace = autoWorkspace;
                bool startQuietly = freshSession && settings.StartupProtection;
                autoWorkspace = false;
                freshSession = false;
                _ = Dispatcher.BeginInvoke(async () =>
                {
                    if (await EnsureWorkspace(id, startQuietly) && startQuietly && showWorkspace)
                        await EnsureWorkspace(id);
                });
            }
            return id;
        }
        if (rdp.AuthenticationPending) started = Stopwatch.GetTimestamp();
        if (viewing.HasValue || Stopwatch.GetElapsedTime(started).TotalSeconds > 55)
            FailConnect(new CageException("CG108", "画面未连接或已超时。请在诊断中查看子会话状态。"));
        return null;
    }

    private async void ApplyMode(object sender, RoutedEventArgs e)
    {
        if (rdp is null || viewing is not int session) return;
        if (takingControl) return;
        bool enabled = ControlMode.IsChecked == true;
        if (enabled && manualGuard is null)
        {
            try { manualGuard = DesktopProtection.Acquire(session, automated: false); }
            catch (CageException error) when (error.Code == "CG311")
            {
                takingControl = true;
                try
                {
                    DesktopProtection.SetPaused(true);
                    RefreshPauseButton();
                    for (int attempt = 0; attempt < 15 && manualGuard is null; attempt++)
                    {
                        await Task.Delay(70, close.Token);
                        if (viewing != session || rdp is null || ControlMode.IsChecked != true) return;
                        try { manualGuard = DesktopProtection.Acquire(session, automated: false); }
                        catch (CageException pending) when (pending.Code == "CG311") { }
                    }
                    if (manualGuard is null) throw new CageException("CG311", error.Message, error);
                    Notice("已暂停 AI，可手动操控分身。");
                }
                catch (OperationCanceledException) when (closing) { return; }
                catch (Exception failure)
                {
                    ControlMode.IsChecked = false;
                    Report(failure, "CG311");
                    return;
                }
                finally { takingControl = false; }
            }
            catch (Exception error)
            {
                ControlMode.IsChecked = false;
                Report(error, "CG311");
                return;
            }
        }
        rdp.Enabled = enabled;
        if (!enabled)
        {
            manualGuard?.Dispose();
            manualGuard = null;
        }
        bool relative = enabled && RelativeMouse.IsChecked == true;
        if (!rdp.TryRelativeMouse(relative))
        {
            RelativeMouse.IsChecked = false;
            if (relative) Notice("相对鼠标在当前 RDP 客户端不可用，普通手动控制可继续使用。");
        }
        RelativeMouse.IsEnabled = enabled && rdp.RelativeMouseAvailable;
        RailStateText.Text = $"会话 {viewing} · {(enabled ? "可控制" : "观看")}";
    }

    private void ToggleAiPause(object sender, RoutedEventArgs e)
    {
        try
        {
            bool pause = !DesktopProtection.Paused;
            DesktopProtection.SetPaused(pause);
            RefreshPauseButton();
            Notice(pause ? "已暂停分身自动操作。" : "已恢复分身自动操作。");
        }
        catch (Exception error) { Report(error, "CG310"); }
    }

    private void RefreshPauseButton()
    {
        bool paused = DesktopProtection.Paused;
        PauseAiLabel.Text = paused ? "恢复 AI" : "暂停 AI";
        PauseAiLabel.SetResourceReference(TextBlock.ForegroundProperty, paused ? "Warning" : "Ink");
        FocusPauseButton.Content = PauseAiLabel.Text;
    }

    private void ToggleFocusPreview(object sender, RoutedEventArgs e) => FocusPreview(!focusedPreview);

    private void FocusPreview(bool enabled)
    {
        if (worker || focusedPreview == enabled) return;
        focusedPreview = enabled;
        if (enabled)
        {
            DismissPreviewChoice();
            RestorePreviewWindow();
        }
        else lastPreviewEnd = default;
        Topmost = enabled;
        RailPanel.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        FocusPauseButton.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        FocusPreviewButton.Content = enabled ? "退出专注" : "专注预览";
        FocusPreviewButton.ToolTip = enabled ? "已置顶，AI 操作时保持可见。点击或按 Esc 退出专注。" : "隐藏导航栏并置顶，AI 操作时不自动最小化";
        SetRailWidth();
        QueuePreviewLayout();
    }

    private void SetRailWidth()
    {
        double width = focusedPreview ? 0 : ActualWidth < 930 ? 155 : 178;
        if (RailColumn.Width.Value != width) RailColumn.Width = new GridLength(width);
    }

    private void ArrangeWorkbench(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        bool wide = e.NewSize.Width >= 810;
        WorkspaceControls.ColumnDefinitions[0].Width = new GridLength(wide ? 3 : 1, GridUnitType.Star);
        WorkspaceControls.ColumnDefinitions[1].Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(VisionCard, wide ? 1 : 0);
        Grid.SetRow(VisionCard, wide ? 1 : 3);
        Grid.SetRowSpan(VisionCard, wide ? 2 : 1);
        VisionCard.Margin = new Thickness(wide ? 12 : 0, 0, 0, 0);
    }

    private async void FitRemoteWindow(object sender, RoutedEventArgs e)
    {
        if (viewing is not int session) return;
        bool wasManual = ControlMode.IsChecked == true;
        FitWindowButton.IsEnabled = false;
        if (wasManual) ControlMode.IsChecked = false;
        try
        {
            var result = await SessionPipe.Request(session, BuiltInAssistant.Tool("cage_window_layout", new { action = "fit" }),
                actor: TeamOptions.Load().LocalOperator(), cancellation: close.Token);
            using var json = JsonDocument.Parse(result.Text);
            if (result.IsError)
                throw new CageException(Mcp.Str(json.RootElement, "code") ?? "CG312", Mcp.Str(json.RootElement, "message") ?? "窗口整理失败。");
            Notice(Mcp.Flag(json.RootElement, "clipped") == true ? "前台应用保留了原始大小，窗口仍超出工作区。" :
                (Mcp.Flag(json.RootElement, "changed") == true ? "分身窗口已整理到可见工作区。" : "分身前台窗口已完整位于工作区。"));
        }
        catch (Exception error) { if (!closing) Report(error, "CG312"); }
        finally
        {
            if (viewing == session)
            {
                FitWindowButton.IsEnabled = true;
                if (wasManual) ControlMode.IsChecked = true;
            }
        }
    }

    private async void ShowWindowSwitcher(object sender, RoutedEventArgs e)
    {
        if (viewing is not int session || rdp is null) return;
        var menu = new ContextMenu { PlacementTarget = SwitchWindowButton, Padding = new(4), MinWidth = 225,
            Background = Ui.Brush("Surface"), BorderBrush = Ui.Brush("Line"), Foreground = Ui.Brush("Ink") };
        var previous = new MenuItem { Header = "切到上一个窗口  ·  Alt+Tab" };
        previous.Click += (_, _) =>
        {
            try
            {
                if (viewing != session || rdp is null) return;
                using var gate = manualGuard is null ? DesktopProtection.Acquire(session, automated: false) : null;
                rdp.SwitchPreviousWindow();
                Notice("已向分身发送 Alt+Tab。");
            }
            catch (Exception error) { Report(error, "CG313"); }
        };
        menu.Items.Add(previous);
        menu.Items.Add(new Separator());
        var loading = new MenuItem { Header = "正在读取分身窗口…", IsEnabled = false };
        menu.Items.Add(loading);
        menu.IsOpen = true;
        try
        {
            var response = await SessionPipe.Request(session, BuiltInAssistant.Tool("cage_windows", new { includeMinimized = true }),
                actor: TeamOptions.Load().LocalOperator(), cancellation: close.Token);
            using var json = JsonDocument.Parse(response.Text);
            if (response.IsError)
            {
                loading.Header = "工作台窗口列表暂不可用";
                return;
            }
            menu.Items.Remove(loading);
            foreach (var item in json.RootElement.EnumerateArray().Take(16))
            {
                string? id = Mcp.Str(item, "window");
                string title = Mcp.Str(item, "title") ?? "窗口";
                var choice = new MenuItem
                {
                    Header = (title.Length <= 32 ? title : title[..31] + "…") +
                        (Mcp.Flag(item, "minimized") == true ? " · 最小化" : ""),
                    IsEnabled = id is not null, IsCheckable = true, IsChecked = Mcp.Flag(item, "foreground") == true
                };
                choice.Click += async (_, _) => await SwitchRemoteWindow(session, id);
                menu.Items.Add(choice);
            }
        }
        catch (Exception error) { if (!closing) loading.Header = CageException.From(error, "CG313").Display; }
    }

    private async Task SwitchRemoteWindow(int session, string? id)
    {
        if (viewing != session || id is null) return;
        bool wasManual = ControlMode.IsChecked == true;
        if (wasManual) ControlMode.IsChecked = false;
        try
        {
            var result = await SessionPipe.Request(session, BuiltInAssistant.Tool("cage_window_switch", new { window = id }),
                actor: TeamOptions.Load().LocalOperator(), cancellation: close.Token);
            using var json = JsonDocument.Parse(result.Text);
            if (result.IsError)
                throw new CageException(Mcp.Str(json.RootElement, "code") ?? "CG313", Mcp.Str(json.RootElement, "message") ?? "无法切换窗口。");
            Notice(Mcp.Flag(json.RootElement, "switched") == true ? "已切换分身窗口。" :
                "Windows 未把焦点交给目标窗口。可使用「切到上一个窗口 · Alt+Tab」。");
        }
        catch (Exception error) { if (!closing) Report(error, "CG313"); }
        finally { if (wasManual && viewing == session) ControlMode.IsChecked = true; }
    }

    private async void OpenWorkspace(object sender, RoutedEventArgs e)
    {
        if (viewing is int session) await EnsureWorkspace(session);
    }

    private async Task<bool> EnsureWorkspace(int session, bool quietStartup = false)
    {
        if (launching) return false;
        launching = true;
        OpenWorkspaceButton.IsEnabled = false;
        MigrationButton.IsEnabled = false;
        OpenWorkspaceButton.Content = "正在启动…";
        try
        {
            Notice("正在请求 Windows 在分身内打开工作台。");
            // Keep the scheduler call single-flight even if the UI's deadline expires.
            Task launch = Task.Run(() => Sessions.StartWorkspace(session, quietStartup));
            if (await Task.WhenAny(launch, Task.Delay(TimeSpan.FromSeconds(12), close.Token)) != launch && !closing)
                Notice("CG106 · Windows 仍在处理请求。可在分身内直接运行 CageUGC-工作台.cmd。");
            await launch;
            if (closing) return false;
            using var request = JsonDocument.Parse("""{"name":"cage_status","arguments":{}}""");
            ToolResult? result = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    result = await SessionPipe.Request(session, request.RootElement, actor: TeamOptions.Load().LocalOperator());
                    break;
                }
                catch (CageException error) when (error.Code == "CG112" && attempt < 3)
                { await Task.Delay(200, close.Token); }
            }
            if (result is null) throw new CageException("CG112", "分身内未检测到工作台。");
            if (result.IsError) throw new CageException("CG106", "工作台已返回错误，详情见 CageUGC 日志。");
            if (viewing == session)
            {
                using var state = JsonDocument.Parse(result.Text);
                if (state.RootElement.TryGetProperty("screen", out var screen) &&
                    Mcp.Num(screen, "width") is int w && w > 0 && Mcp.Num(screen, "height") is int h && h > 0)
                {
                    remoteWidth = w;
                    remoteHeight = h;
                    LayoutPreview();
                }
            }
            Notice($"会话 {session} 的 CageUGC 工作台和 MCP 已在线。");
            return true;
        }
        catch (Exception error) { if (!closing) Report(error, "CG106"); return false; }
        finally
        {
            launching = false;
            OpenWorkspaceButton.Content = "打开工作台";
            OpenWorkspaceButton.IsEnabled = viewing.HasValue;
            MigrationButton.IsEnabled = rdp is null;
        }
    }

    private void BuildProjects()
    {
        ProjectApps.Children.Clear();
        for (int i = 0; i < settings.Apps.Length; i++)
        {
            var button = new Button { Content = settings.Apps[i].Name, Tag = i, Margin = new(0, 0, 8, 8), ToolTip = settings.Apps[i].Program };
            AutomationProperties.SetName(button, "启动项目 " + settings.Apps[i].Name);
            button.Click += Launch;
            ProjectApps.Children.Add(button);
        }
        ProjectHint.Text = settings.Apps.Length == 0
            ? (worker ? "尚无启动项。请在主桌面「设置 → 应用与项目」中添加，分身会自动使用。" : "在设置中添加程序或项目文件夹。")
            : (worker ? "来自主桌面设置 · " : "") + Store.Resolve(settings.Projects);
    }

    private async void Launch(object sender, RoutedEventArgs e)
    {
        if (!worker || sender is not Button button) return;
        if (button.Tag is "resources")
        {
            ShowProcessManager();
            return;
        }
        button.IsEnabled = false;
        try
        {
            settings = Store.Load().Settings;
            if (button.Tag is int index)
                await Task.Run(() => Workspace.Launch(settings, "project", index));
            else if (button.Tag is string app)
                await Task.Run(() => Workspace.Launch(settings, app));
            Notice("已向 Windows 提交启动请求。");
        }
        catch (Exception error) { Report(error, "CG206"); }
        finally { button.IsEnabled = true; }
    }

    private bool ShowProcessManager()
    {
        try
        {
            if (processManager is { IsVisible: true })
            {
                processManager.Activate();
                return true;
            }
            processManager = new ProcessManagerWindow(this);
            processManager.Closed += (_, _) => processManager = null;
            processManager.Show();
            Notice("已打开 CageUGC 任务管理器，可查看当前分身进程并结束任务。");
            return true;
        }
        catch (Exception error)
        {
            Report(error, "CG209");
            return false;
        }
    }

    private void ChangeAudioMonitor(object sender, RoutedEventArgs e)
    {
        if (!worker) return;
        CloneAudio.Allowed = MonitorAudio.IsChecked == true && Store.Load().Settings.AudioMonitor;
        if (!CloneAudio.Allowed)
        {
            CloneAudio.Reset();
            if (MonitorAudio.IsChecked == true)
            {
                MonitorAudio.IsChecked = false;
                Notice("请先在连接设置里允许 AI 监听分身声音，再重新连接。");
            }
        }
    }

    private void StopAudio(object sender, RoutedEventArgs e)
    {
        MonitorAudio.IsChecked = false;
        CloneAudio.Reset();
        Notice("已停止监听并清空暂存音频。");
    }

    private void SetMcpInput(object sender, RoutedEventArgs e)
    {
        inputAllowed = worker && McpInput.IsChecked == true && Sessions.IsActive(Sessions.Current);
        Notice(inputAllowed ? "已允许 MCP 向分身前台窗口输入。" : "MCP 键鼠权限已关闭。");
        Store.Log("info", "CG309", inputAllowed ? "用户启用 MCP 键鼠。" : "MCP 键鼠关闭。");
    }

    private void CopyMcp(object sender, RoutedEventArgs e)
    {
        if (TeamOptions.Load().Enabled) { OpenCollaboration(sender, e); return; }
        var config = new { mcpServers = new { cageugc = new { command = Path.Combine(AppContext.BaseDirectory, "CageUGC.exe"),
            args = new[] { "mcp", "--auto" } } } };
        Clipboard.SetText(JsonSerializer.Serialize(config, Store.Json));
        Notice("已复制 CageUGC MCP 配置。AI 会连接本机 CageUGC 工作台。");
    }

    private Task<ToolResult> HandleMcp(JsonElement request, CancellationToken stop)
    {
        if (Mcp.Str(request, "name") == "cage_launch" && Mcp.Str(Mcp.Arguments(request), "app") == "resources")
            return Dispatcher.InvokeAsync(() =>
            {
                if (!ShowProcessManager()) throw new CageException("CG209", "CageUGC 任务管理器未能打开。");
                return ToolResult.From(new { opened = true, manager = "CageUGC 任务管理器", session = Sessions.Current });
            }, DispatcherPriority.Normal, stop).Task;
        if (Mcp.Str(request, "name") is "cage_settings_set" or "cage_repair_settings" or "cage_input_mode")
            return Dispatcher.InvokeAsync(() =>
            {
                if (Mcp.Str(request, "name") == "cage_input_mode")
                {
                    Sessions.RequireWorkSession();
                    bool allowed = settings.AllowMcpInputOnStart;
                    bool enable = Mcp.Flag(Mcp.Arguments(request), "enabled") ??
                        throw new CageException("CG113", "enabled 必须是布尔值。");
                    if (enable && !allowed)
                        throw new CageException("CG309", "工作台设置未授权 MCP 开启键鼠。");
                    McpInput.IsChecked = enable;
                    return ToolResult.From(new { inputAllowed });
                }
                var loaded = Store.Load();
                if (Mcp.Str(request, "name") == "cage_repair_settings")
                {
                    if (loaded.Problem is null) return ToolResult.From(new { repaired = false, info = "设置可读。" });
                    settings = Store.RepairSettings();
                    Store.Save(settings);
                    BuildProjects();
                    return ToolResult.From(new { repaired = true });
                }
                if (loaded.Problem is not null) throw new CageException("CG401", loaded.Problem);
                JsonElement args = Mcp.Arguments(request);
                var previous = loaded.Settings;
                var updated = previous with
                {
                    DisplayWidth = Mcp.Num(args, "displayWidth") ?? previous.DisplayWidth,
                    SampleSeconds = Mcp.Num(args, "sampleSeconds") ?? previous.SampleSeconds,
                    PressurePercent = Mcp.Num(args, "pressurePercent") ?? previous.PressurePercent,
                    OcrWidth = Mcp.Num(args, "ocrWidth") ?? previous.OcrWidth,
                    OcrLanguage = Mcp.Str(args, "ocrLanguage") ?? previous.OcrLanguage,
                    Audio = Mcp.Flag(args, "audio") ?? previous.Audio,
                    BrowserProxy = Mcp.Str(args, "browserProxy") ?? previous.BrowserProxy,
                    CaptureFilter = Mcp.Str(args, "captureFilter") ?? previous.CaptureFilter,
                    AutoMinimizeOnOperation = Mcp.Flag(args, "autoMinimizeOnOperation") ?? previous.AutoMinimizeOnOperation
                };
                updated.Validate();
                Store.Save(updated);
                settings = updated;
                Store.Log("info", "CG400", "MCP 更新 CageUGC 设置。");
                return ToolResult.From(new { saved = true, settings = updated });
            }, DispatcherPriority.Normal, stop).Task;
        settings = Store.Load().Settings;
        return Mcp.Call(request, settings, inputAllowed, sample, stop);
    }

    private Task<ToolResult> HandleViewerMcp(JsonElement request, CancellationToken stop)
    {
        string? method = Mcp.Str(request, "name");
        if (method == "cage_preview") return Dispatcher.InvokeAsync(() => ApplyPreviewSignal(Mcp.Str(Mcp.Arguments(request), "action"))).Task;
        if (method is "cage_settings" or "cage_settings_set" or "cage_repair_settings" or
            "cage_logs" or "cage_diagnostics" or "cage_runtimes" or "cage_transfer_list" || method == "cage_script" &&
            (Mcp.Str(Mcp.Arguments(request), "action") is null or "list" ||
             Mcp.Str(Mcp.Arguments(request), "action") == "run" && ResearchScripts.Find(Mcp.Str(Mcp.Arguments(request), "name")) is not null))
            return HandleMcp(request, stop);
        if (method != "cage_connection") throw new CageException("CG113", "该操作需要分身工作台。");
        if (Mcp.Str(Mcp.Arguments(request), "action") == "prepare")
            return Dispatcher.InvokeAsync(() => PrepareClone(stop), DispatcherPriority.Normal, stop).Task.Unwrap();
        return Dispatcher.InvokeAsync(() =>
        {
            string? action = Mcp.Str(Mcp.Arguments(request), "action");
            switch (action)
            {
                case "status": break;
                case "connect": Connect(this, new RoutedEventArgs()); break;
                case "disconnect": Detach(this, new RoutedEventArgs()); break;
                case "workspace": OpenWorkspace(this, new RoutedEventArgs()); break;
                case "migrate": MigrateExisting(this, new RoutedEventArgs()); break;
                case "watch" or "control" when viewing.HasValue: ControlMode.IsChecked = action == "control"; break;
                default: throw new CageException("CG113", "操作无效或当前画面未连接。");
            }
            return ToolResult.From(new { session = viewing, connecting = rdp is not null && !viewing.HasValue,
                control = ControlMode.IsChecked == true, busy = launching, notice = Status.Text,
                viewerPid = Environment.ProcessId, minimized = WindowState == WindowState.Minimized,
                focusedPreview, topmost = Topmost, autoMinimize = settings.AutoMinimizeOnOperation && !focusedPreview,
                audioGuard = quietViewer?.Muted, audioRoute = quietViewer!=null ? "monitor" : rdp==null ? "disconnected" : settings.Audio ? "playback" : "off" });
        }, DispatcherPriority.Normal, stop).Task;
    }

    private async Task<ToolResult> PrepareClone(CancellationToken stop)
    {
        var clock = Stopwatch.StartNew();
        var statusRequest = BuiltInAssistant.Tool("cage_status");
        async Task<JsonElement?> Probe()
        {
            if (Sessions.Child() is not int session || !Sessions.IsActive(session)) return null;
            try
            {
                using var probe = CancellationTokenSource.CreateLinkedTokenSource(stop);
                probe.CancelAfter(450);
                var response = await SessionPipe.Request(session, statusRequest, actor: TeamOptions.Load().LocalOperator(), cancellation: probe.Token);
                if (!response.Succeeded) return null;
                using var status = JsonDocument.Parse(response.Text);
                return status.RootElement.Clone();
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return null; }
            catch (CageException error) when (error.Code is "CG101" or "CG112") { return null; }
        }
        var last = await Probe();
        if (last is { } existing && Mcp.Flag(existing, "desktopReady") == true)
            return ToolResult.From(new { ok = true, ready = true, reused = true, state = existing });
        stop.ThrowIfCancellationRequested();
        if (last is null && Sessions.Child() is int active && Sessions.IsActive(active) && !launching) _ = EnsureWorkspace(active);
        else if (last is null && rdp is null && !launching)
        {
            autoWorkspace = true;
            Connect(this, new RoutedEventArgs());
        }
        bool retried = false;
        while (clock.Elapsed.TotalSeconds < 42 && (rdp is not null || launching || last is not null))
        {
            stop.ThrowIfCancellationRequested();
            last = await Probe() ?? last;
            if (last is { } ready && Mcp.Flag(ready, "desktopReady") == true)
                return ToolResult.From(new { ok = true, ready = true, reused = false, state = ready, tookMs = clock.ElapsedMilliseconds });
            if (rdp?.AuthenticationPending == true) break;
            if (last is null && !launching && !retried && clock.Elapsed.TotalSeconds > 4 &&
                Sessions.Child() is int retrySession && Sessions.IsActive(retrySession))
            {
                retried = true;
                _ = EnsureWorkspace(retrySession);
            }
            await Task.Delay(350, stop);
        }
        last = await Probe() ?? last;
        if (last is { } final && Mcp.Flag(final, "desktopReady") == true)
            return ToolResult.From(new { ok = true, ready = true, reused = false, state = final, tookMs = clock.ElapsedMilliseconds });
        return ToolResult.From(new { ok = false, ready = false, session = Sessions.Child(), busy = launching,
            authenticationPending = rdp?.AuthenticationPending == true, workspaceOnline = last is not null, state = last, message = Status.Text,
            recovery = new { tool = "cage_connection", arguments = new { action = "status" } }, tookMs = clock.ElapsedMilliseconds });
    }

    private void DismissPreviewChoice()
    {
        choiceTimeout.Stop();
        previewChoice?.Close();
        previewChoice = null;
    }

    private void MinimizeForAutomation(bool restoredByUser)
    {
        previewRestoreState = WindowState;
        previewAutoMinimized = true;
        WindowState = WindowState.Minimized;
        // The viewer is minimized, so an owned dialog would be minimized with it.
        // Modeless and non-activating: never hold the worker's IPC call waiting for a choice.
        if (!restoredByUser && DateTime.UtcNow - lastPreviewEnd < TimeSpan.FromSeconds(12)) return;
        DismissPreviewChoice();
        var choice = Ui.AlertWindow(null, restoredByUser ? "操作期间已还原窗口" : "选择 AI 操作时的预览方式",
            "普通预览会在操作期间暂时最小化，结束后自动恢复。想一直看到分身画面，可以进入专注模式并置顶。\n\n不选择时沿用自动最小化，提示会在 7 秒后关闭。",
            AlertKind.Info, out var actions);
        choice.ShowActivated = false;
        choice.Topmost = true;
        if (!RestoreBounds.IsEmpty && RestoreBounds.Width > choice.Width)
        {
            choice.WindowStartupLocation = WindowStartupLocation.Manual;
            choice.Left = RestoreBounds.Left + (RestoreBounds.Width - choice.Width) / 2;
            choice.Top = RestoreBounds.Top + Math.Max(0, (RestoreBounds.Height - 280) / 2);
        }
        var keep = Ui.DialogButton("保持最小化", false);
        var focus = Ui.DialogButton("进入专注模式", true);
        keep.Click += (_, _) => DismissPreviewChoice();
        focus.Click += (_, _) =>
        {
            DismissPreviewChoice();
            if (PageHost.Visibility == Visibility.Visible) ClosePage();
            FocusPreview(true);
            if (WindowState == WindowState.Minimized) WindowState = previewRestoreState;
        };
        actions.Children.Add(keep);
        actions.Children.Add(focus);
        choice.Closed += (_, _) => { choiceTimeout.Stop(); previewChoice = null; };
        previewChoice = choice;
        choice.Show();
        choiceTimeout.Start();
    }

    internal ToolResult ApplyPreviewSignal(string? action)
    {
        if (action == "begin")
        {
            previewAutomationDepth++;
            previewAutomationAt = DateTime.UtcNow;
            if (!focusedPreview && settings.AutoMinimizeOnOperation && previewAutomationDepth == 1 && WindowState != WindowState.Minimized)
            {
                MinimizeForAutomation(false);
            }
            return ToolResult.From(new { ok = true, active = true, minimized = WindowState == WindowState.Minimized,
                focusedPreview, autoMinimize = settings.AutoMinimizeOnOperation && !focusedPreview });
        }
        if (action == "end")
        {
            previewAutomationDepth = Math.Max(0, previewAutomationDepth - 1);
            if (previewAutomationDepth == 0)
            {
                lastPreviewEnd = DateTime.UtcNow;
                RestorePreviewWindow();
            }
            return ToolResult.From(new { ok = true, active = previewAutomationDepth > 0, minimized = WindowState == WindowState.Minimized });
        }
        throw new CageException("CG113", "预览控制请求无效。");
    }

    private void RestorePreviewWindow()
    {
        if (!previewAutoMinimized) return;
        previewAutoMinimized = false;
        if (WindowState == WindowState.Minimized) WindowState = previewRestoreState;
        Store.Log("info", "CG331", "AI 操作结束，已恢复主桌面预览窗口。");
    }

    private async void Screenshot(object sender, RoutedEventArgs e) => await Vision(recognize: false);
    private async void Ocr(object sender, RoutedEventArgs e) => await Vision(recognize: true);

    private async Task Vision(bool recognize)
    {
        if (!worker || busyVision) return;
        busyVision = true;
        ScreenshotButton.IsEnabled = OcrButton.IsEnabled = false;
        try
        {
            settings = Store.Load().Settings;
            for (int left = 3; left > 0; left--)
            {
                VisionOutput.Text = $"{left} 秒后采集。可切到目标应用。";
                await Task.Delay(1000, close.Token);
            }
            VisionOutput.Text = recognize ? "正在识别文字…" : "正在保存截图…";
            bool pressure = sample?.Pressure == true;
            if (recognize)
            {
                object result = await DesktopTools.Recognize(null, settings, pressure, close.Token);
                using var json = JsonDocument.Parse(JsonSerializer.Serialize(result, Store.Wire));
                string? text = Mcp.Str(json.RootElement.GetProperty("recognition"), "text");
                VisionOutput.Text = string.IsNullOrWhiteSpace(text) ? "画面中未识别到文字。" : text[..Math.Min(text.Length, 2500)];
            }
            else
            {
                var (frame, _) = await DesktopTools.Capture(null, pressure ? 960 : settings.OcrWidth, pressure, false, true, close.Token);
                VisionOutput.Text = $"已保存 {frame.Width} × {frame.Height} · {frame.Milliseconds} ms\n{Path.GetFileName(frame.File)}";
            }
            Notice("画面采集完成。");
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error) { Report(error, "CG305"); VisionOutput.Text = ""; }
        finally { busyVision = false; ScreenshotButton.IsEnabled = OcrButton.IsEnabled = true; }
    }

    private void OpenCaptures(object sender, RoutedEventArgs e)
    {
        try { Workspace.OpenFolder(Path.Combine(Store.Root, "Captures")); }
        catch (Exception error) { Report(error, "CG205"); }
    }

    // In-app pages: dialogs become pages without a modal window. The PageHost overlays the
    // content row; the left nav stays visible; clicking the same nav replaces the current page.
    private void ShowPageContent(string title, FrameworkElement content, Window? carrier, Button? nav)
    {
        if (PageHost.Visibility == Visibility.Visible) ClosePage();
        pageWindow = carrier;
        FocusPreview(false);
        PageTitleText.Text = title.Replace(" · CageUGC", "", StringComparison.Ordinal);
        Ui.EmbedPage(content);
        PageContent.Content = content;
        // WindowsFormsHost (RDP preview) is an airspace child and always renders above WPF content.
        // Collapse the preview / workbench while a page is open so the page is actually visible.
        PreviewCard.Visibility = Visibility.Collapsed;
        Workbench.Visibility = Visibility.Collapsed;
        MainHeader.Visibility = ViewerControls.Visibility = Visibility.Collapsed;
        PageHost.Visibility = Visibility.Visible;
        HighlightNav(nav);
    }

    private void ClosePage()
    {
        PageContent.Content = null;
        PageHost.Visibility = Visibility.Collapsed;
        MainHeader.Visibility = Visibility.Visible;
        ViewerControls.Visibility = worker ? Visibility.Collapsed : Visibility.Visible;
        if (worker) { PreviewCard.Visibility = Visibility.Collapsed; Workbench.Visibility = Visibility.Visible; }
        else { PreviewCard.Visibility = Visibility.Visible; Workbench.Visibility = Visibility.Collapsed; }
        var carrier = pageWindow;
        pageWindow = null;
        if (carrier is not null)
        {
            try { carrier.Close(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        HighlightNav(HomeNavButton);
    }

    private void ClosePage(object sender, RoutedEventArgs e) => ClosePage();

    private void HighlightNav(Button? active)
    {
        foreach (var button in new[] { HomeNavButton, ExchangeNavButton, NetworkNavButton, RuntimesNavButton, LogsNavButton,
            CollaborationNavButton, SharedNavButton, SettingsNavButton, DiagnoseNavButton, NoticeNavButton })
            button.Style = (Style)FindResource(button == active ? "NavCurrent" : "Nav");
    }

    private void OpenUsageNotice(object sender, RoutedEventArgs e) =>
        ShowPageContent(UsageNotice.Title, UsageNotice.Page(), null, NoticeNavButton);

    private void ShowDialogAsPage(Window dialog, Button? nav)
    {
        if (dialog.Content is not FrameworkElement content) return;
        dialog.Content = null;
        ShowPageContent(dialog.Title, content, dialog, nav);
    }

    private async void CheckUpdateClicked(object sender, RoutedEventArgs e) => await CheckUpdate(true);

    private async Task CheckUpdate(bool interactive)
    {
        if (!UpdateButton.IsEnabled || closing) return;
        UpdateButton.IsEnabled = false;
        try
        {
            if (interactive || availableRelease == null)
                availableRelease = await ReleaseUpdate.Check(close.Token);
            if (closing) return;
            UpdateLabel.Text = availableRelease is { } update ? $"更新至 {update.Version}" : "软件更新";
            if (!interactive) return;
            if (availableRelease is not { } release)
            {
                Ui.Alert(this, "软件更新", $"当前版本为 {Program.Version}，没有更新的稳定版。");
                return;
            }
            if (codePage?.Running == true || LogoutTarget() != null || ReleaseUpdate.OtherProcesses(AppContext.BaseDirectory, Environment.ProcessId))
            {
                Ui.Alert(this, "软件更新", "请先保存工作并退出分身、AI 会话和同一安装目录里的 MCP 连接，然后更新。");
                return;
            }
            if (!Ui.Confirm(this, "安装软件更新", $"从 GitHub 下载 CageUGC {release.Version}。校验成功后关闭并重新打开工作台，本机数据保留。", "下载并安装", "稍后")) return;
            UpdateLabel.Text = "正在下载…";
            string payload = await ReleaseUpdate.Stage(release, close.Token);
            if (closing) return;
            if (codePage?.Running == true || LogoutTarget() != null || ReleaseUpdate.OtherProcesses(AppContext.BaseDirectory, Environment.ProcessId))
                throw new IOException("有会话在下载期间启动。请保存并关闭占用后重试。");
            UpdatePayload = payload;
            Close();
            if (!closing) UpdatePayload = null;
        }
        catch (OperationCanceledException) when (close.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (interactive && !closing) Ui.Alert(this, "软件更新失败", error.Message, AlertKind.Warning);
        }
        finally
        {
            UpdateButton.IsEnabled = true;
            UpdateLabel.Text = availableRelease is { } release ? $"更新至 {release.Version}" : "软件更新";
        }
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new SettingsWindow(Store.Load().Settings) { Owner = this };
            dialog.PageCancelled = ClosePage;
            dialog.PageSaved = () =>
            {
                settings = Store.Load().Settings;
                settingsStamp = SettingsStamp();
                Ui.ApplyTheme(AppearanceMode.Resolve(settings, worker));
                if (worker) BuildProjects();
                Notice("设置已保存。分辨率与声音设置将在下一次连接时应用。");
                Store.Log("info", "CG400", "已保存设置。");
                ClosePage();
            };
            ShowDialogAsPage(dialog, SettingsNavButton);
        }
        catch (Exception error) { Report(error, "CG401"); }
    }

    private static DateTime SettingsStamp()
    {
        try { return File.Exists(Store.SettingsPath) ? File.GetLastWriteTimeUtc(Store.SettingsPath) : DateTime.MinValue; }
        catch (Exception) { return DateTime.MinValue; }
    }

    // Main and clone read the same settings.json. Poll only its timestamp so an appearance change
    // made in the main window reaches a running clone without restarting its workbench.
    private void SyncAppearance()
    {
        DateTime stamp = SettingsStamp();
        if (stamp == settingsStamp) return;
        settingsStamp = stamp;
        try
        {
            var loaded = Store.Load();
            if (loaded.Problem is not null) return;
            settings = loaded.Settings;
            if (worker) BuildProjects();
            string previous = Ui.Theme;
            Ui.ApplyTheme(AppearanceMode.Resolve(settings, worker));
            if (previous != Ui.Theme)
                Store.Log("info", "CG400", $"{(worker ? "分身工作台" : "主桌面")}外观已切换为{AppearanceMode.Label(Ui.Theme)}。");
        }
        catch (Exception error) { Store.Log("warning", "CG401", error.Message); }
    }

    private void Diagnose(object sender, RoutedEventArgs e)
    {
        var options = Store.Load();
        var lines = new List<string> { $"CageUGC {Program.Version}", $"当前会话 {Sessions.Current}",
            $"当前控制台会话 {Sessions.Console}", $"当前工作台 {(worker ? "在线" : "未在此窗口运行")}",
            options.Problem ?? "设置可读。", $"数据目录 {Store.Root}" };
        try
        {
            lines.Add($"Windows 子会话功能 {(Sessions.Enabled() ? "已启用" : "未启用")}");
            lines.Add($"Windows 子会话 {Sessions.Child()?.ToString() ?? "当前调用方无子会话"}");
        }
        catch (Exception error) { lines.Add(CageException.From(error, "CG108").Display); }
        lines.Add($"浏览器 {Workspace.Browser(options.Settings) ?? "未找到"}");
        string? game = Workspace.Game(options.Settings);
        lines.Add(game is not null && File.Exists(game) ? $"原神 {game}" : "CG202 · 未找到原神启动路径。");
        lines.Add(File.Exists(Path.Combine(AppContext.BaseDirectory, "CageUGC.Ocr.exe")) ? "Windows OCR 组件已安装。" : "CG307 · OCR 组件缺失。");
        string report = string.Join(Environment.NewLine, lines);
        try
        {
            Directory.CreateDirectory(Store.Root);
            File.WriteAllText(Path.Combine(Store.Root, "diagnostics.txt"), report);
        }
        catch (Exception error) { Report(error, "CG402"); }
        var panel = Ui.Page("诊断与修复", "检查当前 Windows 会话、CageUGC 设置和运行组件。");
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new(0, 10, 0, 0) };
        DockPanel.SetDock(tools, Dock.Bottom);
        panel.Children.Add(tools);
        SettingsWindow.Action(tools, "复制报告", () => Clipboard.SetText(report));
        if (options.Problem is not null)
            Ui.Style(SettingsWindow.Action(tools, "恢复备份或默认设置", () =>
            {
                try
                {
                    settings = Store.RepairSettings();
                    Store.Save(settings);
                    if (worker) BuildProjects();
                    Notice("已恢复设置。损坏的设置文件保留在 Data 目录。");
                    Store.Log("info", "CG403", "已恢复 CageUGC 设置。");
                    ClosePage();
                }
                catch (Exception error) { Report(error, "CG402"); }
            }), "Primary");
        panel.Children.Add(Ui.Report(report));
        ShowPageContent("诊断与修复", panel, null, DiagnoseNavButton);
    }

    private void ViewLogs(object sender, RoutedEventArgs e)
    {
        ToolWindows.PageHost = dialog => ShowDialogAsPage(dialog, LogsNavButton);
        try { ToolWindows.Logs(this); } finally { ToolWindows.PageHost = null; }
    }

    private void OpenExchange(object sender, RoutedEventArgs e)
    {
        ToolWindows.PageHost = dialog => ShowDialogAsPage(dialog, ExchangeNavButton);
        try { ToolWindows.ExchangeFiles(this, worker); } finally { ToolWindows.PageHost = null; }
    }

    private void OpenNetwork(object sender, RoutedEventArgs e)
    {
        ToolWindows.PageHost = dialog => ShowDialogAsPage(dialog, NetworkNavButton);
        try { ToolWindows.Network(this, worker); } finally { ToolWindows.PageHost = null; }
    }

    private void OpenRuntimes(object sender, RoutedEventArgs e)
    {
        ToolWindows.PageHost = dialog => ShowDialogAsPage(dialog, RuntimesNavButton);
        try { ToolWindows.Runtimes(this); } finally { ToolWindows.PageHost = null; }
    }

    internal CodeDeskPage SessionsPage => codePage ??= new CodeDeskPage(this);

    private void OpenCollaboration(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PageHost.Visibility == Visibility.Visible) ClosePage();
            CollaborationWindow.PageHost = dialog => ShowDialogAsPage(dialog, CollaborationNavButton);
            try { CollaborationWindow.Show(this); } finally { CollaborationWindow.PageHost = null; }
        }
        catch (Exception error) { Report(error, "CG800"); }
    }

    private void OpenSharedWorkspace(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PageHost.Visibility == Visibility.Visible) ClosePage();
            CollaborationWindow.PageHost = dialog => ShowDialogAsPage(dialog, SharedNavButton);
            try { CollaborationWindow.Show(this, initialTab: 2); } finally { CollaborationWindow.PageHost = null; }
        }
        catch (Exception error) { Report(error, "CG822"); }
    }

    private void Notice(string message)
    {
        Status.Text = message;
        Status.ToolTip = message;
        Status.SetResourceReference(TextBlock.ForegroundProperty, message.StartsWith("CG", StringComparison.Ordinal) ? "Danger" : "Muted");
    }

    private void Report(Exception error, string fallback = "CG900")
    {
        var problem = CageException.From(error, fallback);
        Notice(problem.Display);
        Store.Log("warning", problem.Code, problem.Message);
    }
}
