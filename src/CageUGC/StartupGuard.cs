using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CageUGC;

internal static class StartupGuard
{
    internal static readonly string[] Defaults = ["Tuanjie Cowork", "BaiduYunDetect", "BaiduYunGuanjia", "QuarkUpdaterTaskUser*"];
    internal sealed record Item(string Name, string Executable, string Registry);
    private static readonly Regex Command = new("^\"?(?<path>[^\"]+?\\.exe)(?:\"|\\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static int examined;
    private static int suppressed;
    private static int watching;
    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> outcomes = new();

    internal static object Status(Settings settings) => new
    {
        session = Sessions.Current, enabled = settings.StartupProtection, watching = Volatile.Read(ref watching) != 0,
        examined = Volatile.Read(ref examined), suppressed = Volatile.Read(ref suppressed),
        rules = settings.StartupEntries, matched = ReadEntries(settings.StartupEntries).ToArray(),
        recent = outcomes.TakeLast(20).ToArray(), inputMethod = InputMethodGuard.Status()
    };

    internal static bool Matches(string entry, string rule) => rule.EndsWith('*') ?
        rule.Length > 1 && entry.StartsWith(rule[..^1], StringComparison.OrdinalIgnoreCase) :
        entry.Equals(rule, StringComparison.OrdinalIgnoreCase);

    internal static string? Executable(string command)
    {
        var match = Command.Match(Environment.ExpandEnvironmentVariables(command.TrimStart()));
        if (!match.Success || !Path.IsPathFullyQualified(match.Groups["path"].Value)) return null;
        var executable = Path.GetFullPath(match.Groups["path"].Value);
        string system = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return executable.StartsWith(Path.TrimEndingDirectorySeparator(system) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !executable.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) ? null : executable;
    }

    private static IEnumerable<Item> ReadEntries(string[] rules)
    {
        const string root = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (var folder in new[] { "Run", "RunOnce" })
        {
            List<Item> entries = [];
            try
            {
                using var registry = RegistryKey.OpenBaseKey(hive, view);
                using var key = registry.OpenSubKey($"{root}\\{folder}");
                if (key is null) continue;
                foreach (string label in key.GetValueNames())
                {
                    if (!rules.Any(rule => Matches(label, rule)) ||
                        key.GetValue(label, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string command)
                        continue;
                    string? executable = Executable(command);
                    if (executable is not null) entries.Add(new(label, executable, $"{hive}\\{folder}"));
                }
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            { }
            foreach (var entry in entries) yield return entry;
        }
    }

    internal static async Task Watch(Settings settings, CancellationToken stop)
    {
        if (!settings.StartupProtection || !Sessions.IsWorkSession(Sessions.Current)) return;
        Volatile.Write(ref watching, 1);
        try
        {
            var matches = ReadEntries(settings.StartupEntries).DistinctBy(item => item.Executable, StringComparer.OrdinalIgnoreCase)
                .GroupBy(item => Path.GetFileNameWithoutExtension(item.Executable), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
            if (matches.Count == 0) return;
            DateTime armed = DateTime.UtcNow;
            DateTime? shell = null;
            var seen = new HashSet<int>();
            while (!stop.IsCancellationRequested && DateTime.UtcNow - armed < TimeSpan.FromSeconds(34))
            {
                if (!Sessions.IsWorkSession(Sessions.Current) || !Sessions.IsActive(Sessions.Current)) return;
                shell ??= ShellStart();
                if (shell is DateTime start && start >= armed.AddSeconds(-75))
                {
                    // One process snapshot per pass. The previous version called GetProcessesByName
                    // once per rule (four full enumerations every 1.45 s), which adds measurable
                    // startup overhead in a freshly logged-in child session.
                    foreach (var process in Process.GetProcesses())
                    {
                        using (process)
                        {
                            try
                            {
                                if (!matches.TryGetValue(process.ProcessName, out var candidates) ||
                                    process.SessionId != Sessions.Current || process.StartTime.ToUniversalTime() < start.AddSeconds(-6) ||
                                    process.StartTime.ToUniversalTime() > start.AddSeconds(40) ||
                                    process.MainModule?.FileName is not string executable ||
                                    candidates.FirstOrDefault(item => item.Executable.Equals(executable, StringComparison.OrdinalIgnoreCase)) is not Item item ||
                                    !seen.Add(process.Id)) continue;
                                Interlocked.Increment(ref examined);
                                if (process.SessionId != Sessions.Current || !Sessions.IsActive(Sessions.Current)) continue;
                                if (!process.CloseMainWindow()) process.Kill();
                                Interlocked.Increment(ref suppressed);
                                Note("CG830", $"会话 {Sessions.Current} 屏蔽启动项 {item.Name}（PID {process.Id}）。");
                            }
                            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                            {
                                if (seen.Contains(process.Id))
                                    Note("CG831", $"启动项 {process.ProcessName} 无法关闭：{error.Message}");
                            }
                        }
                    }
                }
                await Task.Delay(1800, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) { Note("CG831", $"启动保护停止：{error.Message}"); }
        finally { Volatile.Write(ref watching, 0); }
    }

    private static DateTime? ShellStart()
    {
        DateTime? time = null;
        foreach (var process in Process.GetProcessesByName("explorer"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != Sessions.Current) continue;
                    var started = process.StartTime.ToUniversalTime();
                    if (time is null || started < time) time = started;
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return time;
    }

    private static void Note(string code, string message)
    {
        outcomes.Enqueue(message);
        Store.Log(code == "CG830" ? "info" : "warning", code, message);
    }
}
