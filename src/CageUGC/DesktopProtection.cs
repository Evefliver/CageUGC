namespace CageUGC;

internal static class DesktopProtection
{
    internal static readonly AsyncLocal<Action?> Recheck = new();
    private static string DirectoryPath => Path.Combine(Store.Root, "Guard");
    internal static long PauseVersion => File.GetLastWriteTimeUtc(Path.Combine(DirectoryPath,"paused")).Ticks;
    internal static bool Paused => File.Exists(Path.Combine(DirectoryPath, "paused"));

    internal static void SetPaused(bool paused)
    {
        Directory.CreateDirectory(DirectoryPath);
        string path = Path.Combine(DirectoryPath, "paused");
        if (paused)
        {
            using var marker = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            marker.WriteByte(1);
        }
        else File.Delete(path);
        Store.Log("info", "CG310", paused ? "用户暂停分身自动操作。" : "用户恢复分身自动操作。");
    }

    internal static async Task WatchPause(CancellationTokenSource operation)
    {
        try
        {
            while (!operation.IsCancellationRequested)
            {
                if (Paused) { await operation.CancelAsync().ConfigureAwait(false); return; }
                await Task.Delay(60, operation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
    }

    internal static FileStream Acquire(int session, bool automated)
    {
        if (session <= 0 || session == Sessions.Console || !Sessions.IsWorkSession(session) || !Sessions.IsActive(session))
            throw new CageException("CG103", "目标分身会话已变化。");
        if (automated && Paused) throw new CageException("CG310", "分身保护正在暂停自动操作。");
        Directory.CreateDirectory(DirectoryPath);
        return Lock(Path.Combine(DirectoryPath, $"S{session}.lock"), "CG311", "分身由手动控制或另一条操作占用。");
    }

    internal static FileStream Lock(string path, string code, string notice)
    {
        try { return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new CageException(code, notice, error); }
    }
}
