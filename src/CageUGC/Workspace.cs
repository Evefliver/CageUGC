using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace CageUGC;

internal static class Workspace
{
    private static readonly HashSet<string> UgcExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".gil", ".gia", ".lua", ".json", ".ts" };

    internal static string Projects(Settings settings)
    {
        string path = Store.Resolve(settings.Projects);
        Directory.CreateDirectory(path);
        return path;
    }

    internal static string? Browser(Settings settings)
    {
        if (settings.Browser.Length != 0) return Store.Resolve(settings.Browser);
        string[] places = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)];
        string[] browsers = [@"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe"];
        return (from place in places where place.Length != 0 from browser in browsers
                let path = Path.Combine(place, browser) where File.Exists(path) select path).FirstOrDefault();
    }

    internal static string? Game(Settings settings)
    {
        if (settings.Game.Length != 0) return Store.Resolve(settings.Game);
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        string[] layouts = ["", @"Genshin Impact Game", @"games\Genshin Impact Game"];
        var libraries=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var registry = RegistryKey.OpenBaseKey(hive, view);
                using var entries = registry.OpenSubKey(uninstall);
                if (entries is null) continue;
                foreach (string name in entries.GetSubKeyNames())
                {
                    using var entry = entries.OpenSubKey(name);
                    if (entry?.GetValue("DisplayName") is not string label || label is not ("原神" or "Genshin Impact") ||
                        entry.GetValue("InstallLocation") is not string install || !Path.IsPathFullyQualified(install))
                        continue;
                    // Some multi-game launchers point the uninstall entry to
                    // another game in the same library. Probe the registered
                    // library's official Genshin slot only, never scan drives.
                    var parent=Directory.GetParent(Path.TrimEndingDirectorySeparator(install));
                    if(parent?.Name=="PC Games" && parent.Parent?.Name.Equals("TapTap",StringComparison.OrdinalIgnoreCase)==true)
                        libraries.Add(parent.FullName);
                    foreach (string layout in layouts)
                    foreach (string executable in new[] { "YuanShen.exe", "GenshinImpact.exe" })
                    {
                        string candidate = Path.Combine(install, layout, executable);
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            { }
        }
        foreach(var library in libraries)
        {
            var dir=Path.Combine(library,"197826-原神","games","Genshin Impact Game");
            var candidate=Path.Combine(dir,"YuanShen.exe");
            if(File.Exists(candidate) && File.Exists(Path.Combine(dir,"YuanShen_Data","globalgamemanagers")))return candidate;
        }
        return null;
    }

    internal static object Launch(Settings settings, string app, int index = -1)
    {
        Sessions.RequireInteractive();
        return app switch
        {
            "game" => LaunchGame(settings),
            "browser" => LaunchBrowser(settings),
            "files" => LaunchExplorer(Projects(settings)),
            "resources" => Run(Path.Combine(Environment.SystemDirectory, "taskmgr.exe"), [], shell: false),
            "notepad" => Run(Path.Combine(Environment.SystemDirectory, "notepad.exe"), [], shell: true),
            "project" when index >= 0 && index < settings.Apps.Length => LaunchEntry(settings.Apps[index]),
            _ => throw new CageException("CG201", "启动项不存在。请检查项目启动清单。")
        };
    }

    private static object LaunchGame(Settings settings)
    {
        string path = Game(settings) ??
            throw new CageException("CG202", "未检测到原神。请在设置中选择原神主程序或官方启动器。");
        // Check all visible sessions before using the official single-instance game executable.
        var games = Process.GetProcessesByName("YuanShen").Concat(Process.GetProcessesByName("GenshinImpact")).ToArray();
        int? runningHere = null;
        try
        {
            foreach (var game in games)
            {
                int session;
                try { session = game.SessionId; }
                catch (InvalidOperationException) { continue; }
                if (session != Sessions.Current)
                    throw new CageException("CG203", "另一个会话已有原神进程。请保留该进程，待其退出后再从 CageUGC 启动。");
                runningHere = game.Id;
            }
        }
        finally { foreach (var game in games) game.Dispose(); }
        if (runningHere is int pid) return new { pid, session = Sessions.Current, existing = true };
        var executable = Path.GetFileName(path);
        if (!executable.Equals("YuanShen.exe", StringComparison.OrdinalIgnoreCase) &&
            !executable.Equals("GenshinImpact.exe", StringComparison.OrdinalIgnoreCase))
        {
            var launchers = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
            try
            {
                foreach (var launcher in launchers)
                    if (launcher.SessionId != Sessions.Current)
                        throw new CageException("CG203", "另一个会话正在使用同名启动器。");
            }
            finally { foreach (var launcher in launchers) launcher.Dispose(); }
            // The MiHoYo launcher starts HYP.exe (requireAdministrator) which fails with Win32 50
            // in a Windows child session unless it inherits the same RUNASINVOKER layer.
            var launcherArguments = new List<string>();
            if (executable.Equals("launcher.exe", StringComparison.OrdinalIgnoreCase)) launcherArguments.Add("--game=hk4e_cn");
            return Run(path, launcherArguments, shell: false, runAsInvoker: true);
        }
        var display=GameDisplay.Current(settings.GameWidth);
        int width=display.Width;
        return Run(path, ["-screen-fullscreen", "0", "-screen-width", width.ToString(),
            "-screen-height", display.Height.ToString()], shell: false, runAsInvoker: true, display: display);
    }

    private static object LaunchBrowser(Settings settings)
    {
        string browser = Browser(settings) ?? throw new CageException("CG204", "找不到 Edge 或 Chrome。请在设置中选择浏览器。");
        string file = Path.GetFileName(browser);
        if (file is not ("msedge.exe" or "chrome.exe") &&
            !file.Equals("msedge.exe", StringComparison.OrdinalIgnoreCase) &&
            !file.Equals("chrome.exe", StringComparison.OrdinalIgnoreCase))
            throw new CageException("CG204", "独立浏览器配置支持 Edge 或 Chrome。");
        string profile = Path.Combine(Store.Root, "Browser", $"session-{Sessions.Current}");
        Directory.CreateDirectory(profile);
        var args = new List<string> { $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check" };
        if (settings.BrowserProxy.Length != 0) args.Add("--proxy-server=" + settings.BrowserProxy);
        args.Add("about:blank");
        return Run(browser, args, shell: false, allowHandoff: true);
    }

    private static object LaunchExplorer(string path)
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        return Run(explorer, [path], shell: false, allowHandoff: true);
    }

    internal static void OpenFolder(string path)
    {
        Sessions.RequireInteractive();
        Directory.CreateDirectory(path);
        _ = LaunchExplorer(path);
    }

    private static object LaunchEntry(LaunchEntry entry)
    {
        string path = Store.Resolve(entry.Program);
        return Directory.Exists(path) ? LaunchExplorer(path) :
            Run(path, entry.Arguments, shell: false,
                directory: entry.Directory.Length == 0 ? null : Store.Resolve(entry.Directory));
    }

    private static object Run(string program, IEnumerable<string> arguments, bool shell, string? directory = null,
        bool allowHandoff = false, bool runAsInvoker = false, GameDisplay.Plan? display = null)
    {
        if (!File.Exists(program) || !Path.GetExtension(program).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new CageException("CG205", "可执行文件不存在，或路径没有指向 .exe。");
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = shell,
            WorkingDirectory = directory ?? Path.GetDirectoryName(program)!
        };
        // Windows child sessions cannot show a UAC consent prompt: ShellExecute of the
        // requireAdministrator YuanShen.exe fails with Win32 50, and CreateProcess with no
        // elevation gives 740. The standard app-compat RUNASINVOKER layer starts the game as
        // the current user; Genshin 7.3 runs its full UI/editor in this mode in a child session.
        if (runAsInvoker)
        {
            start.UseShellExecute = false;
            start.Environment["__COMPAT_LAYER"] = "RunAsInvoker";
        }
        foreach (string arg in arguments) start.ArgumentList.Add(arg);
        try
        {
            Sessions.RequireInteractive();
            using var process = Process.Start(start);
            if (process is null && !allowHandoff)
                throw new CageException("CG206", "Windows 未返回启动进程。请检查该应用是否将请求转发给已有实例。");
            if (process is not null && !process.HasExited && process.SessionId != Sessions.Current)
                throw new CageException("CG206", "Windows 将启动请求转发给了其他会话。");
            Store.Log("info", "CG200", runAsInvoker ? $"启动请求已提交：{Path.GetFileName(program)}（RUNASINVOKER 兼容层）" : $"启动请求已提交：{Path.GetFileName(program)}");
            return new { pid = process?.Id, session = Sessions.Current, requested = true, display };
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        { throw new CageException("CG207", "已取消 Windows 授权。", error); }
        catch (Win32Exception error) when (error.NativeErrorCode == 740)
        { throw new CageException("CG207", "该程序需要管理员权限。请在分身内使用官方启动入口。", error); }
        catch (Win32Exception error) { throw CageException.From(error, "CG206"); }
    }

    internal static object ListAssets(Settings settings)
    {
        string root = Projects(settings);
        var result = new List<object>();
        var directories = new Queue<(string Path, int Depth)>();
        directories.Enqueue((root, 0));
        int inspected = 0;
        while (directories.TryDequeue(out var directory) && inspected < 4000 && result.Count < 100)
        {
            foreach (var item in new DirectoryInfo(directory.Path).EnumerateFileSystemInfos())
            {
                if (++inspected > 4000 || result.Count == 100) break;
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (item is DirectoryInfo subdirectory && directory.Depth < 3 && subdirectory.Name is not (".git" or "node_modules" or "Library"))
                    directories.Enqueue((subdirectory.FullName, directory.Depth + 1));
                if (item is FileInfo asset && UgcExtensions.Contains(asset.Extension))
                    result.Add(new { path = Path.GetRelativePath(root, asset.FullName), bytes = asset.Length, updated = asset.LastWriteTimeUtc });
            }
        }
        return new { root, assets = result, maxDepth = 3, truncated = inspected >= 4000 || result.Count == 100 };
    }

    internal static string ResolveAsset(Settings settings, string asset)
    {
        string root = Projects(settings);
        if (string.IsNullOrWhiteSpace(asset) || Path.IsPathRooted(asset) || asset.Contains(':'))
            throw new CageException("CG208", "请输入项目目录内的相对文件路径。");
        string path = Path.GetFullPath(asset, root);
        string relative = Path.GetRelativePath(root, path);
        if (relative is "." or ".." || Path.IsPathRooted(relative) ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            !UgcExtensions.Contains(Path.GetExtension(path)))
            throw new CageException("CG208", "路径超出项目目录，或扩展名不是 GIL、GIA、Lua、JSON、TypeScript。");
        string current = root;
        foreach (string segment in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            if (!File.Exists(current) && !Directory.Exists(current))
                throw new CageException("CG208", "未找到项目文件。");
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new CageException("CG208", "项目文件路径经过链接或联接。");
        }
        if (!File.Exists(path)) throw new CageException("CG208", "该项目路径须指向文件。");
        return path;
    }

    internal static object InspectAsset(Settings settings, string asset)
    {
        string path = ResolveAsset(settings, asset);
        var file = new FileInfo(path);
        var info = new Dictionary<string, object?>
        {
            ["path"] = Path.GetRelativePath(Projects(settings), file.FullName), ["type"] = file.Extension,
            ["bytes"] = file.Length, ["updated"] = file.LastWriteTimeUtc
        };
        if (file.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase) && file.Length <= 1024 * 1024)
        {
            using var stream = file.OpenRead();
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 64 });
            var value = json.RootElement;
            info["jsonType"] = value.ValueKind.ToString();
            if (value.ValueKind == JsonValueKind.Object)
                info["keys"] = value.EnumerateObject().Take(40).Select(property => property.Name).ToArray();
        }
        return info;
    }
}
