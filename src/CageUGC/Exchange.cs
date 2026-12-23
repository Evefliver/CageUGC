namespace CageUGC;

internal static class Exchange
{
    private const long FileLimit = 4L * 1024 * 1024 * 1024;
    private static readonly SemaphoreSlim CopyGate = new(1, 1);
    internal static string Box(bool toWorkspace)
    {
        string basePath = Path.Combine(Store.Root, "Exchange");
        Directory.CreateDirectory(basePath);
        RejectLink(basePath);
        string path = Path.Combine(basePath, toWorkspace ? "ToWorkspace" : "ToHost");
        Directory.CreateDirectory(path);
        RejectLink(path);
        return path;
    }

    internal static object Inventory() => new { toWorkspace = Scan(true), toHost = Scan(false) };

    private static object Scan(bool toWorkspace) => new DirectoryInfo(Box(toWorkspace)).EnumerateFiles()
        .Where(file => !file.Name.StartsWith(".cage-", StringComparison.Ordinal) && !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
        .Take(300).Select(file => new { file.Name, bytes = file.Length, updated = file.LastWriteTimeUtc }).ToArray();

    internal static string FileIn(string directory, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 220 || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.TrimEnd('.', ' ') != name ||
            name.StartsWith(".cage-", StringComparison.Ordinal) || Path.GetFileName(name) != name)
            throw new CageException("CG601", "请输入当前目录内的文件名。");
        return Path.Combine(directory, name);
    }

    internal static async Task<object> ForMcp(Settings settings, string direction, string name, CancellationToken stop)
    {
        string project = Workspace.Projects(settings);
        RejectLink(project);
        return direction switch
        {
            "receive" => await Copy(FileIn(Box(true), name), project, stop),
            "send" => await Copy(FileIn(project, name), Box(false), stop),
            _ => throw new CageException("CG601", "文件传输方向应为 receive 或 send。")
        };
    }

    internal static async Task<object> Copy(string source, string destination, CancellationToken stop)
    {
        if (!await CopyGate.WaitAsync(0, stop)) throw new CageException("CG602", "当前窗口正在传输文件。");
        string? pending = null;
        try
        {
            RejectLink(source);
            RejectLink(destination);
            var info = new FileInfo(source);
            if (!info.Exists || info.Length > FileLimit)
                throw new CageException("CG603", "文件不存在，或超过 4 GiB 单文件上限。");
            string filename = Path.GetFileName(source);
            string target = FileIn(destination, filename);
            if (File.Exists(target)) target = UniqueName(destination, filename);
            pending = Path.Combine(destination, ".cage-" + Guid.NewGuid().ToString("N"));
            long length;
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                length = input.Length;
                if (length > FileLimit) throw new CageException("CG603", "文件超过 4 GiB 单文件上限。");
                await input.CopyToAsync(output, 131072, stop);
                await output.FlushAsync(stop);
            }
            stop.ThrowIfCancellationRequested();
            try { File.Move(pending, target); }
            catch (IOException) when (File.Exists(target))
            {
                target = UniqueName(destination, filename);
                File.Move(pending, target);
            }
            Store.Log("info", "CG600", $"已传输 {length} 字节。");
            return new { file = Path.GetFileName(target), bytes = length };
        }
        finally
        {
            if (pending is not null)
                try { File.Delete(pending); } catch (IOException ex) { Store.Log("warning", "CG602", ex.Message); }
            CopyGate.Release();
        }
    }

    private static string UniqueName(string folder, string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        return FileIn(folder, $"{stem[..Math.Min(stem.Length, 150)]}-{Guid.NewGuid():N}{Path.GetExtension(name)}");
    }

    private static void RejectLink(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new CageException("CG601", "传输路径指向文件链接或目录联接。");
    }
}
