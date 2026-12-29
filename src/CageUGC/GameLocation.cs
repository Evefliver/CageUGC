using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CageUGC;

// A suggestion is never a persisted setting. Both the UI and MCP must resolve
// the saved value again before launching and must acknowledge a fallback.
internal sealed record GameLocation(string? Game, string? Launcher, string? Warning, string Source)
{
    private static readonly string[] Names = ["YuanShen.exe", "GenshinImpact.exe"];
    private static readonly string[] Layouts = ["", "Genshin Impact Game", @"games\Genshin Impact Game"];
    internal string WarningCode => Game == null && Launcher == null ? "CG202" : "CG210";
    internal const string Help = "请在主窗口“设置 → 应用与项目”选择游戏目录中的 YuanShen.exe 或 GenshinImpact.exe。";
    internal static bool IsGame(string file) => Names.Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase);
    private static bool IsLauncher(string file) =>
        Path.GetFileName(file).ToLowerInvariant() is "launcher.exe" or "hyp.exe" or "hoyoplay.exe";
    internal static bool Valid(string file) => IsGame(file) && File.Exists(file) &&
        File.Exists(Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file) + "_Data", "globalgamemanagers"));

    private static IEnumerable<string> GamesIn(string root)
    {
        foreach (var layout in Layouts)
        foreach (var name in Names)
        {
            var file = Path.Combine(root, layout, name);
            if (Valid(file)) yield return file;
        }
    }

    private static string? LocalPath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith(@"\\") || value.StartsWith("//")) return null;
        string path = Store.Resolve(value);
        return path.StartsWith(@"\\") ? null : path;
    }

    // Use the Unicode shell API even when the system ANSI code page cannot represent 原神.lnk.
    // Only GetPath is used here. Do not invoke Resolve, run arguments, or save a user's link.
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    internal class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder text,
            int size, IntPtr findData, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription(IntPtr text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory(IntPtr text, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetArguments(IntPtr text, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out ushort key);
        void SetHotkey(ushort key);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation(IntPtr text, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    private static string? Shortcut(string path)
    {
        if (!File.Exists(path)) return null;
        ShellLink? link = null;
        try
        {
            link = new ShellLink();
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(path, 0);
            var file = new System.Text.StringBuilder(32768);
            if (((IShellLinkW)link).GetPath(file, file.Capacity, IntPtr.Zero, 0) != 0) return null;
            string target = file.ToString();
            return Path.IsPathFullyQualified(target) ? LocalPath(target) : null;
        }
        catch (COMException) { return null; }
        finally { if (link != null) Marshal.ReleaseComObject(link); }
    }

    internal static GameLocation Resolve(string value, Func<IEnumerable<string>>? installations = null)
    {
        string? warning = null, launcher = null;
        bool configured = !string.IsNullOrWhiteSpace(value);
        if (configured)
        {
            try
            {
                string? path = LocalPath(value.Trim().Trim('"'));
                bool shortcut = path?.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) == true;
                if (shortcut) path = Shortcut(path!);
                if (path != null && Valid(path))
                    return new(path, null, shortcut ? "所选文件是快捷方式。请确认它指向的游戏主程序。" : null,
                        shortcut ? "shortcut" : "configured");
                bool isLauncher = path != null && IsLauncher(path);
                if (isLauncher && File.Exists(path)) launcher = path;
                warning = launcher != null
                    ? $"所选路径指向启动器 {Path.GetFileName(path)}，在分身中可能无法启动原神。"
                    : path == null || !File.Exists(path) ? "原神路径已失效或快捷方式不可用。"
                    : IsGame(path) ? "找不到配套的游戏数据。请检查游戏安装是否完整。"
                    : "所选文件不是原神主程序，无法直接启动。";
                if (path != null && (isLauncher || IsGame(path) || Directory.Exists(path)))
                {
                    string? folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
                    if (folder != null)
                    {
                        var local = GamesIn(folder).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
                        if (local.Length == 1) return new(local[0], launcher, warning, "nearby");
                        if (local.Length > 1) return new(null, launcher, warning + "发现多个游戏版本，请手动选择。", "multiple");
                    }
                }
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
            { warning = "无法读取原神路径，请重新选择。"; }
        }

        var found = (installations ?? Registered)().SelectMany(GamesIn)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return found.Length switch
        {
            1 => new(found[0], launcher, warning, "registry"),
            0 => new(null, launcher, warning ?? "未检测到原神。", "missing"),
            _ => new(null, launcher, warning + "检测到多个游戏版本，请手动选择。", "multiple")
        };
    }

    private static IEnumerable<string> Registered()
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var taps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var registry = RegistryKey.OpenBaseKey(hive, view);
                using var entries = registry.OpenSubKey(uninstall);
                if (entries == null) continue;
                foreach (string name in entries.GetSubKeyNames())
                {
                    try
                    {
                        using var entry = entries.OpenSubKey(name);
                        if (entry?.GetValue("DisplayName") is not ("原神" or "Genshin Impact") ||
                            entry.GetValue("InstallLocation") is not string install || !Path.IsPathFullyQualified(install) ||
                            LocalPath(install) is not string dir) continue;
                        roots.Add(dir);
                        var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(dir));
                        if (parent?.Name == "PC Games" && parent.Parent?.Name.Equals("TapTap", StringComparison.OrdinalIgnoreCase) == true)
                            taps.Add(Path.Combine(parent.FullName, "197826-原神"));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
                        or ArgumentException or NotSupportedException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return roots.Concat(taps);
    }
}
