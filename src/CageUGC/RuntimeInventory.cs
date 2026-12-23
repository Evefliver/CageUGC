using System.Diagnostics;
using Microsoft.Win32;

namespace CageUGC;

internal static class RuntimeInventory
{
    internal static object Read(Settings settings)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var dotnet = new[] { programFiles, programFilesX86 }.SelectMany(folder =>
        {
            string shared = Path.Combine(folder, "dotnet", "shared");
            return Directory.Exists(shared) ? Directory.EnumerateDirectories(shared).SelectMany(Directory.EnumerateDirectories) : [];
        }).Select(path => new { framework = Directory.GetParent(path)?.Name, version = Path.GetFileName(path), path }).ToArray();
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var native = new[] { Path.Combine(windows, "System32"), Path.Combine(windows, "SysWOW64") }
            .SelectMany(directory => new[] { "vcruntime140.dll", "msvcp140.dll", "ucrtbase.dll", "msvcr120.dll",
                "msvcr110.dll", "msvcr100.dll", "d3d11.dll", "d3d12.dll", "d3dx9_43.dll", "wpcap.dll" }
                .Select(name => Probe(name, Path.Combine(directory, name)))).ToArray();
        string? edge = Workspace.Browser(settings);
        var commands = new[] { Probe("Node.js", Find("node.exe", Path.Combine(programFiles, @"nodejs\node.exe"))),
            Probe("Python", Find("python.exe")), Probe("Java", Find("java.exe")),
            Probe("Git", Find("git.exe", Path.Combine(programFiles, @"Git\cmd\git.exe"))),
            Probe("PowerShell", Find("pwsh.exe", Path.Combine(programFiles, @"PowerShell\7\pwsh.exe"))),
            Probe("Windows PowerShell", Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")),
            Probe("Browser", edge), Probe("Wireshark", NetworkTools.Find(settings, "Wireshark")),
            Probe("TShark", NetworkTools.Find(settings, "tshark")), Probe("Dumpcap", NetworkTools.Find(settings, "dumpcap")),
            Probe("原神", Workspace.Game(settings)) };
        string webview = Path.Combine(programFilesX86, @"Microsoft\EdgeWebView\Application");
        var webview2 = Directory.Exists(webview) ? Directory.EnumerateDirectories(webview).Select(Path.GetFileName)
            .Where(name => Version.TryParse(name, out _)).ToArray() : [];
        using var framework = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full");
        return new { dotnet, netFramework = framework?.GetValue("Version"), native, webview2, commands,
            architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString() };
    }

    private static object Probe(string name, string? path) => new
    {
        name, detected = path is not null && File.Exists(path),
        version = path is not null && File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).FileVersion : null,
        path
    };

    internal static string? Find(string name, string? fallback = null)
    {
        if (fallback is not null && File.Exists(fallback)) return fallback;
        string[] folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        return folders.Select(directory => Path.Combine(directory.Trim('"'), name))
            .FirstOrDefault(path => Path.IsPathFullyQualified(path) &&
                !path.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase) && File.Exists(path));
    }
}
