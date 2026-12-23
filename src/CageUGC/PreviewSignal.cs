using System.IO;

namespace CageUGC;

// Mirrors BetterUGC's preview input guard: when an MCP input/window operation starts, the worker
// pings the console viewer to minimize its "分身画面" window (if the setting is on), and pings
// again when the operation ends so the viewer can restore the previous window state.
internal sealed class PreviewSignal : IAsyncDisposable
{
    private bool ended;
    private PreviewSignal() { }

    internal static async Task<PreviewSignal?> EnterAsync(CancellationToken stop)
    {
        if (!Store.Load().Settings.AutoMinimizeOnOperation) return null;
        try
        {
            int console = unchecked((int)Sessions.Console);
            if (console <= 0) return null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(450);
            var response = await SessionPipe.Request(console, BuiltInAssistant.Tool("cage_preview", new { action = "begin" }),
                viewer: true, cancellation: deadline.Token).ConfigureAwait(false);
            if (response.IsError) return null;
            return new PreviewSignal();
        }
        catch (Exception error) when (error is CageException or IOException or OperationCanceledException or TimeoutException) { return null; }
    }

    public async ValueTask DisposeAsync()
    {
        if (ended) return;
        ended = true;
        try
        {
            using var deadline = new CancellationTokenSource(450);
            await SessionPipe.Request(unchecked((int)Sessions.Console),
                BuiltInAssistant.Tool("cage_preview", new { action = "end" }), viewer: true, cancellation: deadline.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is CageException or IOException or OperationCanceledException or TimeoutException) { }
    }
}
