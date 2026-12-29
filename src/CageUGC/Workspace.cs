using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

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

    internal static string? Game(Settings settings) => GameLocation.Resolve(settings.Game).Game;

    internal sealed record LaunchRequest(int? Pid, int Session, bool Requested, GameDisplay.Plan? Display);

    internal static object Launch(Settings settings, string app, int index = -1)
    {
        Sessions.RequireInteractive();
        return app switch
        {
            "browser" => LaunchBrowser(settings),
            "files" => LaunchExplorer(Projects(settings)),
            "resources" => Run(Path.Combine(Environment.SystemDirectory, "taskmgr.exe"), [], shell: false),
            "notepad" => Run(Path.Combine(Environment.SystemDirectory, "notepad.exe"), [], shell: true),
            "project" when index >= 0 && index < settings.Apps.Length => LaunchEntry(settings.Apps[index]),
            _ => throw new CageException("CG201", "启动项不存在。请检查项目启动清单。")
        };
    }

    internal static LaunchRequest SubmitGame(Settings settings, string path)
    {
        Sessions.RequireInteractive();
        var executable = Path.GetFileName(path);
        if (!GameLocation.IsGame(executable))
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
            "-screen-height", display.Height.ToString()], shell: false, runAsInvoker: !Privileges.Elevated, display: display);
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

    private static LaunchRequest Run(string program, IEnumerable<string> arguments, bool shell, string? directory = null,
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
        if (display!=null && !runAsInvoker)start.Environment.Remove("__COMPAT_LAYER");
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
            return new(process?.Id, Sessions.Current, true, display);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        { throw new CageException("CG207", "已取消 Windows 授权。", error); }
        catch (Win32Exception error) when (error.NativeErrorCode == 740)
        { throw new CageException("CG207", "该程序需要管理员权限。"+(display==null?"请在分身内使用官方启动入口。":AdminGame.Hint), error); }
        catch (Win32Exception error) when (display!=null && error.NativeErrorCode is 5 or 50)
        { throw new CageException("CG207",error.Message+" "+AdminGame.Hint,error); }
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
