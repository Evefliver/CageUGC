using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace CageUGC;

// One serial pipe per workbench. Idle teardown and cancellation cannot take
// ownership of a process while a request is reading its reply.
internal static class OcrWorker
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Process? worker;
    private static string? language;
    private static readonly Timer Idle = new(_ =>
    {
        if (!Gate.Wait(0)) return;
        try { Close(); }
        finally { Gate.Release(); }
    });

    private static void Close()
    {
        using var previous = worker;
        worker = null;
        if (previous == null) return;
        try
        {
            previous.StandardInput.Close();
            if (!previous.HasExited && !previous.WaitForExit(100)) previous.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception) { }
    }

    private static Process Connect(string? locale)
    {
        if (worker is { HasExited: false } && language == locale) return worker;
        Close();
        var helper = Path.Combine(AppContext.BaseDirectory, "CageUGC.Ocr.exe");
        if (!File.Exists(helper)) throw new CageException("CG307", "缺少 CageUGC.Ocr.exe。");
        var start = new ProcessStartInfo(helper)
        {
            CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("--stdio");
        if (!string.IsNullOrWhiteSpace(locale)) start.ArgumentList.Add(locale);
        language = locale;
        worker = Process.Start(start) ?? throw new CageException("CG307", "无法启动 Windows OCR。");
        worker.BeginErrorReadLine();
        return worker;
    }

    // Initialize Windows OCR on a blank local bitmap. Never capture or save a
    // window for warmup. First real request is also safe if warmup is skipped.
    internal static async Task Warm(string? language, CancellationToken stop)
    {
        try
        {
            using var image = new System.Drawing.Bitmap(128,48);
            using (var g = System.Drawing.Graphics.FromImage(image)) g.Clear(System.Drawing.Color.White);
            await Read(VisualText.Encode(image),language,stop);
        }
        catch (Exception e) when (e is CageException or OperationCanceledException or InvalidOperationException) { }
    }

    internal static async Task<JsonElement> Read(string jpeg, string? locale, CancellationToken stop)
    {
        await Gate.WaitAsync(stop);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            Idle.Change(Timeout.Infinite, Timeout.Infinite);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    Process process = Connect(locale);
                    using var cancel = deadline.Token.Register(() =>
                    {
                        try { if (!process.HasExited) process.Kill(); }
                        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    });
                    await process.StandardInput.WriteLineAsync(jpeg.AsMemory(), deadline.Token);
                    string reply = await process.StandardOutput.ReadLineAsync(deadline.Token)
                        ?? throw new EndOfStreamException("识别进程已退出。");
                    using var json = JsonDocument.Parse(reply);
                    return json.RootElement.Clone();
                }
                catch (IOException) when (deadline.IsCancellationRequested)
                { throw new OperationCanceledException(deadline.Token); }
                catch (IOException) when (attempt == 0 && !deadline.IsCancellationRequested) { Close(); }
            }
        }
        catch (OperationCanceledException)
        {
            Close();
            stop.ThrowIfCancellationRequested();
            throw new CageException("CG308", "OCR 八秒内未完成。可调低识别宽度，或等分身负载下降后重试。");
        }
        catch (Exception error) when (error is IOException or JsonException or System.ComponentModel.Win32Exception)
        {
            Close();
            throw new CageException("CG307", "Windows OCR 失败，请检查识别语言和组件。", error);
        }
        finally
        {
            Idle.Change(60000, Timeout.Infinite);
            Gate.Release();
        }
    }
}
