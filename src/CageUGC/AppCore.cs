using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace CageUGC;

internal static class Program
{
    internal static string Version { get; } =
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            AppPaths.BindNative();
            if(args is ["--admin-game",var gameSession] && int.TryParse(gameSession,out int child))
                return AdminGame.Helper(child);
            if(args is ["--mcp-consent",var id,var pid] && Guid.TryParseExact(id,"N",out _) && int.TryParse(pid,out var parentPid))
                return SessionPipe.ConsentHost(id,parentPid).GetAwaiter().GetResult();
            SessionPipe.CanRelay=args.FirstOrDefault()=="mcp" && Sessions.Current == Sessions.Console;
            if (args is ["--install-update" or "--restore-update", var root, var existingPid] && int.TryParse(existingPid, out int parentId) && parentId > 0)
                return InstallerWindow.Run(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),parentId,args[0]=="--restore-update");
            if(args is ["--update-probe",var build])return InstallerWindow.Probe(build);
            if (args is ["mcp", "--session", var target] && int.TryParse(target, out int session) && session > 0)
                return Mcp.Run(session).GetAwaiter().GetResult();
            if (args is ["mcp", "--auto"]) return Mcp.Run(null).GetAwaiter().GetResult();
            int? migrate = args is ["--migrate", var value] && int.TryParse(value, out int existing) && existing > 0
                ? existing : null;
            if (args is ["--check-install", var destination])
            {
                File.WriteAllText(destination, JsonSerializer.Serialize(new
                {
                    version = Version,
                    session = Sessions.Current,
                    console = Sessions.Console,
                    isRemote = Sessions.IsWorkSession(Sessions.Current),
                    settings = Store.Load().Settings,
                    ocr = File.Exists(AppPaths.Ocr)
                }, Store.Json));
                return 0;
            }

            bool minimized = args is ["--start-minimized"];
            bool oneClick = minimized || args is ["--start"];
            bool quiet = args is ["--workspace", _, _, "--quiet-startup"];
            bool worker = args is ["--workspace"] || (oneClick && Sessions.IsWorkSession(Sessions.Current)) ||
                ((args.Length == 3 || quiet) && args[0] == "--workspace" && int.TryParse(args[1], out var expected) &&
                 int.TryParse(args[2], out var parent) && Sessions.Current == expected && Sessions.Current != parent);
            if (args.Length != 0 && !worker && !oneClick && migrate is null)
                throw new CageException("CG101", "工作台启动参数与当前会话不一致。");
            if (worker) Sessions.RequireWorkSession();

            using var instance = new Mutex(true, $@"Local\CageUGC.{Store.InstallId}.{(worker ? "Workspace" : "View")}", out var first);
            if (!first)
            {
                if (worker && !quiet) SessionPipe.SignalExisting();
                return 0;
            }
            if (!worker)
            {
                var options = MediaCenter.ReadSettings();
                var game = GameGuard.Probe(options);
                // A minimized HWND can already attract a graphics overlay. Refuse before WPF starts.
                if (minimized) GameGuard.RequireClear(game);
                if (options.ProtectGames && (minimized || GameGuard.Protected(game)))
                    System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Ui.Install(app);
            Ui.ApplyTheme(AppearanceMode.Resolve(Store.Load().Settings, worker));
            app.DispatcherUnhandledException += (_, e) =>
            {
                var error = CageException.From(e.Exception);
                Store.Log("error", error.Code, error.Message + Environment.NewLine + e.Exception.StackTrace);
                if (!minimized) ShowAlert("运行错误", error.Display);
                e.Handled = true;
            };
            bool returningUser=UsageNotice.Acknowledged;
            if (minimized && !worker && !returningUser) return 2;
            if (!worker && !UsageNotice.ConfirmFirstUse()) return 0;
            var main = new MainWindow(worker, oneClick, migrate, quiet || minimized,
                announce:!worker&&ReleaseBulletin.NeedsPopup(returningUser));
            app.MainWindow = main;
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            int exit = app.Run(main);
            if (main.UpdatePayload is { } payload) ReleaseUpdate.LaunchInstaller(payload,main.RestoringUpdate);
            return exit;
        }
        catch (Exception exception)
        {
            var error = CageException.From(exception);
            Store.Log("error", error.Code, error.Message + Environment.NewLine + exception.StackTrace);
            if (args.FirstOrDefault() is "mcp" or "--mcp-consent" or "--update-probe" or "--check-install" or "--start-minimized")
                System.Console.Error.WriteLine(error.Display);
            else
                ShowAlert("启动失败", error.Display);
            return 1;
        }
    }

    // CageUGC alerts use the themed window. Keep a native fallback only for the rare case where
    // the theme itself cannot be loaded (for example a broken installation).
    private static void ShowAlert(string title, string message)
    {
        try { Ui.Alert(Application.Current?.MainWindow, title, message, AlertKind.Danger); }
        catch { MessageBox.Show(message, "CageUGC", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
}

internal sealed class CageException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    internal string Code { get; } = code;
    internal bool InputStarted { get; set; }
    internal string Display => $"{Code} · {Message}";

    internal static CageException From(Exception error, string code = "CG900") => error switch
    {
        CageException known => known,
        System.ComponentModel.Win32Exception win32 => new(code, $"{win32.Message}（Win32 {win32.NativeErrorCode}）", win32),
        System.Reflection.TargetInvocationException { InnerException: { } cause } => From(cause, code),
        System.Runtime.InteropServices.COMException com => new(code, $"{com.Message}（0x{com.HResult:X8}）", com),
        _ => new(code, error.Message, error)
    };
}

internal sealed record LaunchEntry(string Name, string Program, string[] Arguments, string Directory = "");

internal sealed record Settings
{
    public string Game { get; init; } = "";
    public string Browser { get; init; } = "";
    public string Projects { get; init; } = "Data/Projects";
    public string MiliastraTools { get; init; } = "";
    public int DisplayWidth { get; init; } = 1920;
    public int GameWidth { get; init; }
    public bool AutoConnectOnStart { get; init; }
    public bool Audio { get; init; }
    public bool AudioMonitor { get; init; }
    public int SampleSeconds { get; init; } = 3;
    public int PressurePercent { get; init; } = 80;
    public int OcrWidth { get; init; } = 1600;
    public string OcrLanguage { get; init; } = "";
    public string BrowserProxy { get; init; } = "";
    public string Wireshark { get; init; } = "";
    public string CaptureInterface { get; init; } = "";
    public string CaptureFilter { get; init; } = "";
    public bool AllowMcpInputOnStart { get; init; }
    public bool AutoMinimizeOnOperation { get; init; }
    public bool StartupProtection { get; init; } = true;
    public string Appearance { get; init; } = AppearanceMode.Light;
    public bool FollowMainAppearance { get; init; } = true;
    public string WorkerAppearance { get; init; } = AppearanceMode.Light;
    public string[] StartupEntries { get; init; } = [..StartupGuard.Defaults];
    public LaunchEntry[] Apps { get; init; } = [];

    internal void Validate()
    {
        if (!GameDisplay.Widths.Contains(GameWidth) || DisplayWidth is not (1280 or 1600 or 1920 or 2560 or 3200 or 3840) || SampleSeconds is < 2 or > 30 ||
            PressurePercent is < 25 or > 95 || OcrWidth is < 640 or > 2560 ||
            string.IsNullOrWhiteSpace(Projects) || Game is null || Browser is null || OcrLanguage is null || MiliastraTools is null ||
            BrowserProxy is null || Wireshark is null || CaptureInterface is null || CaptureFilter is null || Apps is null ||
            Appearance is not (AppearanceMode.Light or AppearanceMode.Dark) ||
            WorkerAppearance is not (AppearanceMode.Light or AppearanceMode.Dark) ||
            StartupEntries is null || StartupEntries.Length > 32 || StartupEntries.Any(rule => string.IsNullOrWhiteSpace(rule) ||
                rule.Length > 100 || rule == "*" || rule.TrimEnd('*').Contains('*') || rule.Count(c => c == '*') > 1) ||
            Apps.Length > 24 || Apps.Any(app => app is null || string.IsNullOrWhiteSpace(app.Name) ||
                string.IsNullOrWhiteSpace(app.Program) || app.Arguments is null || app.Arguments.Length > 32 ||
                app.Arguments.Any(arg => arg is null) || app.Directory is null))
            throw new CageException("CG401", "设置超出允许范围。请检查分辨率、采样间隔和项目启动项。");
        _ = Store.Resolve(Projects);
        foreach (string path in new[] { Game, Browser, Wireshark, MiliastraTools }.Where(path => path.Length != 0)) _ = Store.Resolve(path);
        if (BrowserProxy.Length != 0 && (!Uri.TryCreate(BrowserProxy, UriKind.Absolute, out var proxy) ||
            proxy.Scheme is not ("http" or "https" or "socks4" or "socks5") || proxy.Host.Length == 0 ||
            proxy.Port is < 1 or > 65535 || proxy.UserInfo.Length != 0 || proxy.AbsolutePath != "/" ||
            proxy.Query.Length != 0 || proxy.Fragment.Length != 0))
            throw new CageException("CG401", "浏览器代理需要一条 http、https、socks4 或 socks5 地址。请填写端口，地址中不要填写凭据。");
        if ((CaptureInterface.Length != 0 && !NetworkTools.ValidInterface(CaptureInterface)) ||
            CaptureFilter.Length > 400 || CaptureFilter.Any(char.IsControl))
            throw new CageException("CG401", "抓包适配器需使用 Npcap 网卡标识，过滤规则最多 400 个字符。");
        foreach (LaunchEntry app in Apps)
        {
            _ = Store.Resolve(app.Program);
            if (app.Directory.Length != 0) _ = Store.Resolve(app.Directory);
        }
    }
}

internal static class Store
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    internal static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web) { MaxDepth = 24 };
    internal static string Root => Path.Combine(AppPaths.Root, "Data");
    internal static string InstallId { get; } = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(AppPaths.Root).ToUpperInvariant())))[..20];
    internal static string SettingsPath => Path.Combine(Root, "settings.json");
    internal static string LogRoot => Path.Combine(Root, "Logs");
    private static readonly object LogLock = new();
    private static readonly string RunId = Guid.NewGuid().ToString("N")[..6];

    internal static string Resolve(string path) => Path.GetFullPath(path, AppPaths.Root);

    internal static (Settings Settings, string? Problem) Load()
    {
        if (!File.Exists(SettingsPath)) return (new(), null);
        try { return (Read(SettingsPath), null); }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or ArgumentException or CageException)
        {
            return (new(), $"CG401 · 设置读取失败，当前使用默认值。{error.Message}");
        }
    }

    private static Settings Read(string file)
    {
        if (new FileInfo(file).Length > 128 * 1024) throw new CageException("CG401", "设置文件过大。");
        var data = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(file), Json) ??
            throw new CageException("CG401", "设置文件没有内容。");
        data.Validate();
        return data;
    }

    internal static void Save(Settings settings)
    {
        settings.Validate();
        Directory.CreateDirectory(Root);
        string pending = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(pending, JsonSerializer.Serialize(settings, Json));
            if (File.Exists(SettingsPath))
            {
                if (Load().Problem is null)
                    File.Replace(pending, SettingsPath, SettingsPath + ".bak");
                else
                    File.Replace(pending, SettingsPath, SettingsPath + ".invalid-" + Guid.NewGuid().ToString("N")[..8]);
            }
            else File.Move(pending, SettingsPath);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    internal static Settings RepairSettings()
    {
        try { return Read(SettingsPath + ".bak"); }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or ArgumentException or CageException)
        { return new(); }
    }

    internal static void Log(string level, string code, string message)
    {
        lock (LogLock)
        {
            try
            {
                Directory.CreateDirectory(LogRoot);
                string day = DateTime.Now.ToString("yyyy-MM-dd");
                string path = Path.Combine(LogRoot, $"{day}-{Environment.ProcessId}-{RunId}.jsonl");
                if (!File.Exists(path))
                {
                    foreach (var log in new DirectoryInfo(LogRoot).EnumerateFiles("*.jsonl")
                                 .Where(file => file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-7)))
                        try { log.Delete(); } catch (IOException) { }
                }
                if (new FileInfo(path) is { Exists: true, Length: >= 1024 * 1024 })
                    File.Move(path, path + ".1.jsonl", true);
                File.AppendAllText(path, JsonSerializer.Serialize(new
                {
                    time = DateTimeOffset.Now, level, code, session = Sessions.Current,
                    version = Program.Version, message = message.Length <= 1000 ? message : message[..1000]
                }, Wire) + "\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Trace.TraceError(ex.Message); }
        }
    }

    internal static string[] RecentLogs()
    {
        Directory.CreateDirectory(LogRoot);
        return new DirectoryInfo(LogRoot).EnumerateFiles("*.jsonl")
            .OrderByDescending(file => file.LastWriteTimeUtc).Take(6)
            .SelectMany(file => File.ReadLines(file.FullName).TakeLast(40).Reverse()).ToArray();
    }
}
