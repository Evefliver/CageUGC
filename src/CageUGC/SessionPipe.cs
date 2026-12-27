using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace CageUGC;

internal sealed record DeskRequest(int Version, string Id, CageActor Actor, JsonElement Call);
internal sealed record DeskResponse(int Version, string Id, ToolResult Result);

internal static class DeskProtocol
{
    internal const int Version = 1;
    internal const int RequestLimit = 64 * 1024;
    internal const int ResponseLimit = 16 * 1024 * 1024;

    internal static async Task<T> Read<T>(Stream stream, int limit, CancellationToken stop)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, stop).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > limit) throw new CageException("CG810", "协作协议帧长度超出范围。");
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body, stop).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(body, Store.Wire) ?? throw new CageException("CG810", "协作协议帧为空。");
    }

    internal static async Task Write<T>(Stream stream, T value, int limit, CancellationToken stop)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(value, Store.Wire);
        if (body.Length > limit) throw new CageException("CG810", "协作协议帧长度超出范围。");
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, stop).ConfigureAwait(false);
        await stream.WriteAsync(body, stop).ConfigureAwait(false);
        await stream.FlushAsync(stop).ConfigureAwait(false);
    }
}

internal sealed class SessionPipe(Func<JsonElement, CancellationToken, Task<ToolResult>> call, bool viewer = false) : IDisposable
{
    private const int Slots = 8;
    private readonly CancellationTokenSource stop = new();
    private readonly TeamCoordinator team = new();
    private Task? service;
    private static string Name(int session, bool viewer) => $"CageUGC.{Store.InstallId}.v1.{(viewer ? "View" : "Work")}.S{session}";
    internal static string ShowEvent => $@"Local\CageUGC.{Store.InstallId}.Show";

    internal static void SignalExisting()
    {
        if (EventWaitHandle.TryOpenExisting(ShowEvent, out var handle))
            using (handle) handle.Set();
    }

    internal void Start()
    {
        if (!viewer) Sessions.RequireWorkSession();
        service = Task.WhenAll(Enumerable.Range(0, Slots).Select(_ => Listen(stop.Token)));
    }

    internal void ObserveConnection(bool connected) => team.SetConnected(connected);

    internal static int ExecutionSeconds(JsonElement call) => McpCatalog.ResolveAlias(Mcp.Str(call, "name")) switch
    {
        "cage_flow_run" or "cage_workflow_run" or "cage_genshin_open" or "cage_miliastra_open" or "cage_script" => 120,
        "cage_page_wait" => 65,
        "cage_desktop_watch" => 24,
        "cage_connection" when Mcp.Str(Mcp.Arguments(call), "action") == "prepare" => 50,
        _ => 16
    };

    private async Task Listen(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Name(Sessions.Current, viewer), PipeDirection.InOut, Slots,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(16));
                var request = await DeskProtocol.Read<DeskRequest>(pipe, DeskProtocol.RequestLimit, deadline.Token).ConfigureAwait(false);
                using var disconnected = CancellationTokenSource.CreateLinkedTokenSource(token);
                using var execution = CancellationTokenSource.CreateLinkedTokenSource(disconnected.Token);
                var monitor = WatchClient(pipe, disconnected);
                execution.CancelAfter(TimeSpan.FromSeconds(ExecutionSeconds(request.Call)));
                ToolResult result;
                try
                {
                    if (request.Version != DeskProtocol.Version || !Guid.TryParseExact(request.Id, "N", out _) ||
                        request.Actor is null || request.Call.ValueKind != JsonValueKind.Object)
                        throw new CageException("CG810", "协作协议版本、请求编号或请求体无效。");
                    int callerPid = 0;
                    if (Mcp.Str(request.Call,"name") == "cage_audio_start" &&
                        (!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out callerPid) || callerPid<=0))
                        throw new CageException("CG362","无法核实音频客户端。");
                    result = await Dispatch(request, callerPid, execution.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!disconnected.IsCancellationRequested)
                { result = ToolResult.Error(new CageException("CG110", "分身操作达到执行时限。请先查看当前页面，再决定是否继续。")); }
                catch (Exception error) when (error is not OperationCanceledException)
                { result = ToolResult.Error(error); }
                finally
                {
                    await disconnected.CancelAsync().ConfigureAwait(false);
                    await monitor.ConfigureAwait(false);
                }
                // The request reader's deadline can have elapsed during execution.
                using var reply = CancellationTokenSource.CreateLinkedTokenSource(token);
                reply.CancelAfter(TimeSpan.FromSeconds(4));
                await DeskProtocol.Write(pipe, new DeskResponse(DeskProtocol.Version, request.Id, result),
                    DeskProtocol.ResponseLimit, reply.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { Store.Log("warning", "CG110", "本地协作请求超时。"); }
            catch (IOException) { }
            catch (Exception error) when (error is JsonException or CageException)
            { Store.Log("warning", "CG810", "已丢弃格式错误的协作帧。"); }
            catch (UnauthorizedAccessException ex)
            {
                Store.Log("error", "CG111", ex.Message);
                await Task.Delay(1000, token).ConfigureAwait(false);
            }
        }
    }

    private static async Task WatchClient(NamedPipeServerStream pipe, CancellationTokenSource lifetime)
    {
        try
        {
            // Each connection carries one request. EOF or an unsolicited byte ends the operation.
            _ = await pipe.ReadAsync(new byte[1], lifetime.Token).ConfigureAwait(false);
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (IOException) { await lifetime.CancelAsync().ConfigureAwait(false); }
    }

    private async Task<ToolResult> Dispatch(DeskRequest request, int callerPid, CancellationToken token)
    {
        if (!viewer)
        {
            team.SetConnected(Sessions.IsActive(Sessions.Current) && !DesktopProtection.Paused);
            Sessions.RequireWorkSession();
        }
        string name = McpCatalog.ResolveAlias(Mcp.Str(request.Call, "name"));
        if (name.Length == 0) throw new CageException("CG113", "工具名称无效。");
        JsonElement args = Mcp.Arguments(request.Call);
        // Internal preview signal from the clone workbench: handled directly by the console viewer
        // without team/operator authorization, like the viewer's own connection controls.
        if (viewer && name == "cage_preview") return await call(request.Call, token).ConfigureAwait(false);
        TeamOptions options = TeamOptions.Load();
        if (request.Actor.Role == "operator" && name is not ("cage_shared" or "cage_status" or "cage_team" or
                "cage_window_layout" or "cage_window_switch" or "cage_windows"))
            throw new CageException("CG803", "此本地窗口身份没有该工具的权限。");
        if (request.Actor.Role == "operator" && name == "cage_team" && Mcp.Str(args, "action") is not (null or "status"))
            throw new CageException("CG803", "此本地窗口身份只可查询协作状态。");

        if (name == "cage_team")
        {
            if (viewer) throw new CageException("CG112", "请在目标分身打开工作台，再进行多 AI 调度。");
            return ToolResult.From(team.Execute(options, request.Actor, args));
        }

        bool audio = CloneAudio.IsTool(name);
        bool observing = audio || name == "cage_desktop_watch";
        bool desktop = audio || InputGesture.ToolAction(name) != null || name is "cage_desktop_watch" or "cage_desktop_action" or "cage_ui" or "cage_windows" or "cage_window_view" or "cage_window_capture" or "cage_screenshot" or "cage_ocr" or "cage_input" or
            "cage_launch" or "cage_window_layout" or "cage_window_switch" or "cage_capture_start" or "cage_capture_open" or "cage_input_mode" or
            "cage_anchor_save" or "cage_anchor_list" or "cage_anchor_delete" or "cage_page_state" or "cage_page_wait" or
            "cage_flow_run" or "cage_workflow_list" or "cage_workflow_run" or "cage_genshin_state" or "cage_genshin_open" or
            "cage_miliastra_state" or "cage_miliastra_open" ||
            name == "cage_script" && Mcp.Str(args, "action") == "run" && ResearchScripts.Find(Mcp.Str(args, "name")) is null ||
            name == "cage_history" && Mcp.Str(args, "action") is "undo" or "redo";
        bool administrative = name is "cage_settings_set" or "cage_repair_settings" ||
            name == "cage_connection" && Mcp.Str(args, "action") != "status";
        if (desktop && viewer) throw new CageException("CG103", "此工具只在分身工作台运行。");

        bool manualObservation = request.Actor.Role == "operator" && name == "cage_windows";
        using var guard = desktop && !observing && !manualObservation ? DesktopProtection.Acquire(Sessions.Current, request.Actor.Role != "operator") : null;
        team.Authorize(options, request.Actor, desktop, administrative);
        bool previewWorthy = !viewer && request.Actor.Role != "operator" && AutomationJournal.PreviewWorthy(name, args);
        await using var preview = previewWorthy ? await PreviewSignal.EnterAsync(token).ConfigureAwait(false) : null;
        Action? previous = DesktopProtection.Recheck.Value;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        bool automated = desktop && !manualObservation && request.Actor.Role != "operator";
        Task? pauseWatch = automated && !observing ? DesktopProtection.WatchPause(operation) : null;
        if (automated)
            DesktopProtection.Recheck.Value = () =>
            {
                operation.Token.ThrowIfCancellationRequested();
                if (!observing && DesktopProtection.Paused) throw new CageException("CG310", "分身操作已暂停。");
                team.Authorize(TeamOptions.Load(), request.Actor, desktop: true, administrative);
            };
        try
        {
            if (audio)
                return await CloneAudio.Run(name,args,request.Actor.Instance,callerPid,operation.Token).ConfigureAwait(false);
            return name switch
            {
                "cage_shared" => ToolResult.From(SharedWork.Run(request.Actor, args)),
                "cage_shared_file" => ToolResult.From(await SharedWork.Material(args, Store.Load().Settings, token).ConfigureAwait(false)),
                "cage_guard" => ToolResult.From(new { session = Sessions.Current, viewer,
                    connected = Sessions.IsActive(Sessions.Current), paused = DesktopProtection.Paused,
                    coordinated = options.Enabled }),
                _ => await call(request.Call, operation.Token).ConfigureAwait(false)
            };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && operation.IsCancellationRequested)
        {
            throw new CageException("CG310", "分身操作已暂停。请复查当前界面再继续。");
        }
        finally
        {
            DesktopProtection.Recheck.Value = previous;
            if (pauseWatch is not null)
            {
                await operation.CancelAsync().ConfigureAwait(false);
                await pauseWatch.ConfigureAwait(false);
            }
        }
    }

    internal static async Task<ToolResult> Request(int session, JsonElement payload, bool viewer = false,
        CageActor? actor = null, CancellationToken cancellation = default)
    {
        if (!viewer && !Sessions.IsWorkSession(session))
            throw new CageException("CG101", "MCP 目标未通过 Windows 分身/远程会话校验。");
        using var pipe = new NamedPipeClientStream(".", Name(session, viewer), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(1350, cancellation); }
        catch (TimeoutException error)
        { throw new CageException("CG112", viewer ? "CageUGC 连接窗口未在线。" :
            "CageUGC 工作台未在线或正在处理请求。请在目标分身打开工作台。", error); }
        catch (UnauthorizedAccessException error)
        { throw new CageException("CG111", "Windows 拒绝连接本地 CageUGC 管道。请使用相同的 Windows 用户和权限。", error); }
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) ||
            !ProcessIdToSessionId(pid, out uint verified) || verified != session)
            throw new CageException("CG101", "MCP 服务器进程与目标 Windows 会话不一致。");
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        clock.CancelAfter(TimeSpan.FromSeconds(ExecutionSeconds(payload) + 5));
        try
        {
            string id = Guid.NewGuid().ToString("N");
            await DeskProtocol.Write(pipe, new DeskRequest(DeskProtocol.Version, id, actor ?? CageActor.Local, payload), DeskProtocol.RequestLimit, clock.Token);
            var response = await DeskProtocol.Read<DeskResponse>(pipe, DeskProtocol.ResponseLimit, clock.Token);
            if (response.Version != DeskProtocol.Version || response.Id != id || response.Result is null)
                throw new CageException("CG810", "分身回执与当前协作请求不匹配。");
            return response.Result;
        }
        catch (OperationCanceledException error) when (!cancellation.IsCancellationRequested)
        { throw new CageException("CG110", "分身 MCP 响应超时。", error); }
    }

    public void Dispose()
    {
        stop.Cancel();
        if (service is null) stop.Dispose();
        else _ = service.ContinueWith(task => { _ = task.Exception; stop.Dispose(); }, TaskScheduler.Default);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(uint pid, out uint session);
}
