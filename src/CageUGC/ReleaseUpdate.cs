using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace CageUGC;

internal static class ReleaseUpdate
{
    private const string Repository = "Evefliver/CageUGC";
    private const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private const long MaxArchiveBytes = 1024L * 1024 * 1024;

    internal sealed record Release(Version Version, string Package, Uri Zip, Uri Checksum);

    internal static async Task<Release?> Check(CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, Latest);
        request.Headers.UserAgent.ParseAdd("CageUGC-Updater/1.1");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var reply = await Http.SendAsync(request, timeout.Token);
        if (reply.StatusCode == HttpStatusCode.NotFound) return null;
        reply.EnsureSuccessStatusCode();
        using var release = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(timeout.Token));
        return Parse(release.RootElement, Program.Version);
    }

    internal static Release? Parse(JsonElement json, string installed)
    {
        string? tag = Mcp.Str(json, "tag_name");
        if (Mcp.Flag(json, "draft") != false || Mcp.Flag(json, "prerelease") != false ||
            tag == null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var available) ||
            available.Build < 0 || available.Revision >= 0 || tag != $"v{available}" ||
            !Version.TryParse(installed.Split('+')[0], out var current) || available <= current)
            return null;
        string package = $"CageUGC-{available}-win-x64";
        Uri Asset(string name)
        {
            string url = $"https://github.com/{Repository}/releases/download/{tag}/{name}";
            if (!json.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array ||
                assets.EnumerateArray().Count(a => Mcp.Str(a, "name") == name && Mcp.Str(a, "browser_download_url") == url) != 1)
                throw new CageException("CG850", $"GitHub 发行版缺少可验证的 {name}。");
            return new Uri(url);
        }
        return new(available, package, Asset(package + ".zip"), Asset(package + ".zip.sha256"));
    }

    internal static string ReadChecksum(string value, string file)
    {
        var tokens = value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length != 2 || tokens[0].Length != 64 || tokens[0].Any(c => !Uri.IsHexDigit(c)) ||
            tokens[1].TrimStart('*') != file)
            throw new CageException("CG850", "发布包 SHA-256 清单无效。");
        return tokens[0];
    }

    internal static async Task<string> Stage(Release release, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var token = timeout.Token;
        string folder = Path.Combine(Store.Root, "Updates", Guid.NewGuid().ToString("N"));
        string archive = Path.Combine(folder, release.Package + ".zip");
        string payload = Path.Combine(folder, "app");
        Directory.CreateDirectory(folder);
        try
        {
            using var checksum = await Http.GetAsync(release.Checksum, HttpCompletionOption.ResponseHeadersRead, token);
            checksum.EnsureSuccessStatusCode();
            await checksum.Content.LoadIntoBufferAsync(4096, token);
            string expected = ReadChecksum(await checksum.Content.ReadAsStringAsync(token), release.Package + ".zip");
            using var reply = await Http.GetAsync(release.Zip, HttpCompletionOption.ResponseHeadersRead, token);
            reply.EnsureSuccessStatusCode();
            if (reply.Content.Headers.ContentLength > MaxArchiveBytes) throw new IOException("更新包体积超出限制。");
            using var body = await reply.Content.ReadAsStreamAsync(token);
            using (var saved = File.Open(archive, FileMode.CreateNew))
            {
                var bytes = new byte[256 * 1024];
                int count;
                while ((count = await body.ReadAsync(bytes, token)) != 0)
                {
                    if (saved.Length + count > MaxArchiveBytes) throw new IOException("更新包体积超出限制。");
                    await saved.WriteAsync(bytes.AsMemory(0, count), token);
                }
            }
            await Task.Run(() =>
            {
                using (var input = File.OpenRead(archive))
                    if (!Convert.ToHexString(SHA256.HashData(input)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("更新包 SHA-256 与发布清单不匹配。");
                Extract(archive, payload, release.Package, token);
                var executable = FileVersionInfo.GetVersionInfo(Path.Combine(payload, "CageUGC.exe"));
                if (executable.ProductVersion?.Split('+')[0] != release.Version.ToString())
                    throw new IOException("更新包内的程序版本与标签不匹配。");
            }, token);
            return payload;
        }
        finally { if (File.Exists(archive)) File.Delete(archive); }
    }

    internal static void Extract(string archive, string payload, string package, CancellationToken stop)
    {
        using var zip = ZipFile.OpenRead(archive);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            stop.ThrowIfCancellationRequested();
            if (!entry.FullName.StartsWith(package + "/", StringComparison.Ordinal) ||
                (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                throw new IOException("更新包内含无效路径。");
            string relative = entry.FullName[(package.Length + 1)..];
            if (relative.EndsWith('/') || relative.Length == 0) continue;
            ValidateRelative(relative);
            if (!seen.Add(relative) || seen.Count > 4000 || entry.Length > 3L * MaxArchiveBytes - total)
                throw new IOException("更新包内含重复路径或内容超限。");
            total += entry.Length;
            string target = Path.Combine(payload, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target);
        }
        foreach (string required in new[] { "CageUGC.exe", "CageUGC.dll", "CageUGC.deps.json", "CageUGC.runtimeconfig.json" })
            if (!seen.Contains(required)) throw new IOException($"更新包缺少 {required}。");
    }

    private static void ValidateRelative(string relative)
    {
        string[] parts = relative.Split('/');
        foreach (string part in parts)
        {
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Equals("Data", StringComparison.OrdinalIgnoreCase) ||
                part.StartsWith("settings.json", StringComparison.OrdinalIgnoreCase) || part.Equals(".git", StringComparison.OrdinalIgnoreCase))
                throw new IOException("更新包试图写入无效路径或本机数据。");
        }
    }

    internal static void LaunchInstaller(string payload)
    {
        var start = new ProcessStartInfo(Path.Combine(payload, "CageUGC.exe"))
        {
            UseShellExecute = false, WorkingDirectory = payload, CreateNoWindow = true
        };
        start.ArgumentList.Add("--install-update");
        start.ArgumentList.Add(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        start.ArgumentList.Add(Environment.ProcessId.ToString());
        using var process = Process.Start(start) ?? throw new IOException("无法启动更新程序。");
    }

    internal static bool OtherProcesses(string root, int ignore)
    {
        string executable = Path.Combine(root, "CageUGC.exe");
        foreach (var running in Process.GetProcessesByName("CageUGC"))
        {
            using (running)
            {
                try
                {
                    if (running.Id != ignore && !running.HasExited &&
                        string.Equals(running.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (System.ComponentModel.Win32Exception) { return true; }
                catch (InvalidOperationException) { }
            }
        }
        return false;
    }

    internal static int Install(string root, int parentId)
    {
        string payload = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string? job = Path.GetDirectoryName(payload);
        string updates = Path.Combine(root, "Data", "Updates");
        if (job == null || !Guid.TryParseExact(Path.GetFileName(job), "N", out _) ||
            !string.Equals(Path.GetDirectoryName(job), updates, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(payload) != "app") return 1;
        string exe = Path.Combine(root, "CageUGC.exe");
        try
        {
            Process? parent = null;
            try { parent = Process.GetProcessById(parentId); }
            catch (ArgumentException) { }
            using (parent)
                if (parent != null && !parent.WaitForExit(25000)) throw new IOException("等待旧版退出超时。");
            using (DesktopProtection.Lock(Path.Combine(updates, "install.lock"), "CG850", "已有更新正在安装。"))
            {
                if (OtherProcesses(root, 0)) throw new IOException("仍有查看器、分身或 MCP 进程占用安装目录。");
                if (Version.TryParse(FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0], out var current) &&
                    Version.Parse(Program.Version.Split('+')[0]) <= current)
                    throw new IOException("此安装目录已经是相同或更高版本。");
                ReplaceFiles(payload, root, Path.Combine(job, "backup"));
            }
            File.WriteAllText(Path.Combine(updates, "last-install.txt"), $"已安装 {Program.Version}");
            using var viewer = Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = root, UseShellExecute = false });
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(updates, "last-install.txt"), $"更新未完成。{error.Message}");
            if (!OtherProcesses(root, 0) && File.Exists(exe))
                using (Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = root, UseShellExecute = false })) { }
            return 1;
        }
    }

    internal static void ReplaceFiles(string payload, string root, string backup)
    {
        var written = new Stack<(string Target, string? Previous)>();
        var sources = Directory.EnumerateFiles(payload, "*", SearchOption.AllDirectories).ToArray();
        foreach (string source in sources)
        {
            var relative = Path.GetRelativePath(payload, source).Replace('\\', '/');
            ValidateRelative(relative);
            for (string? target = Path.Combine(root, relative); target != null; target = Path.GetDirectoryName(target))
            {
                if ((File.Exists(target) || Directory.Exists(target)) &&
                    File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("安装目录含链接，无法安全覆盖。");
                if (target == root) break;
            }
        }
        try
        {
            foreach (string source in sources)
            {
                string relative = Path.GetRelativePath(payload, source);
                string target = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(source, temporary);
                    if (File.Exists(target))
                    {
                        string previous = Path.Combine(backup, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                        File.Replace(temporary, target, previous);
                        written.Push((target, previous));
                    }
                    else
                    {
                        File.Move(temporary, target);
                        written.Push((target, null));
                    }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }
        catch
        {
            var failed = new List<Exception>();
            foreach (var (target, previous) in written)
                try
                {
                    if (previous == null) File.Delete(target);
                    else File.Copy(previous, target, overwrite: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed.Add(error); }
            if (failed.Count > 0) throw new IOException("回滚未全部完成。原文件保存在更新备份目录。", new AggregateException(failed));
            throw;
        }
    }
}
