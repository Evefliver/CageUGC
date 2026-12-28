using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CageUGC;

// Cage owns one loopback service. T3 owns its providers, git state and conversations.
// Only explicit handoff actions cross the boundary to the existing shared workspace.
internal sealed class CodeDesk : IDisposable
{
    internal const string Version = "0.1.18";
    private const string Folder = "t3-" + Version + "-win32-x64";
    private const string ZipHash = "BEB0551CC980EA54C04901D3F4266510EFA307D27B03FD7F8048A7A41784D26E";
    private const string ExeHash = "D820EB0A3F40D17A4C58DB69B031A4B2DE05D9537E2225AA06A99A74CAB8EF1E";
    private static readonly HttpClient Local = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(2) };
    private readonly string home = Path.Combine(Store.Root, "CodeDesk");
    private readonly CancellationTokenSource lifetime = new();
    private Process? server;
    internal static bool Available=>File.Exists(Path.Combine(Store.Root,"CodeDesk",Folder,"t3.exe"))||
        File.Exists(Environment.GetEnvironmentVariable("CAGE_T3_ARCHIVE")??Path.Combine(AppContext.BaseDirectory,"components",Folder+".zip"));
    private string Runtime => Path.Combine(home, Folder, "t3.exe");
    private string StateFile => Path.Combine(home, "workspace.json");
    internal string Profile => Path.Combine(home, "WebView");
    internal Uri? Origin { get; private set; }
    internal bool Running => server is { HasExited: false };
    internal string Project { get; private set; } = "";
    internal sealed record Conversation(string Id, string Title, string Status, string Provider, string Model, string? Route, string Worker,
        string Desktop = "—");
    private string LinksFile => Path.Combine(home, "assignments.json");

    private Dictionary<string,string> Links() => File.Exists(LinksFile)
        ? JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(LinksFile)) ?? new() : new();

    internal void Assign(string id, string? worker)
    {
        var team = TeamOptions.Load();
        if (worker != null && (!team.Enabled || !team.Workers.ContainsKey(worker)))
            throw Problem("工作 AI 已变化，请重新选择。");
        var links = Links();
        if (worker == null) links.Remove(id); else links[id] = worker;
        AtomicJson.Write(LinksFile, links);
    }

    private static string? ThreadRoute(JsonElement item)
    {
        if (!Uri.TryCreate(Mcp.Str(item, "link"), UriKind.Absolute, out var url) ||
            url.Segments.Length != 4 || url.Segments[1] != "threads/" ||
            !Guid.TryParse(url.Segments[2].TrimEnd('/'), out var environment)) return null;
        string id = Mcp.Str(item, "threadId") ?? "";
        return id.Length > 0 && Uri.UnescapeDataString(url.Segments[3]) == id
            ? $"/{environment}/{Uri.EscapeDataString(id)}" : null;
    }
    internal string LastPath()
    {
        if (Project.Length > 0) return Project;
        try
        {
            if (File.Exists(StateFile))
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(StateFile));
                if (Mcp.Str(json.RootElement, "folder") is { Length: > 0 } path) return path;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return Store.Load().Settings.Projects;
    }

    private static CageException Problem(string message) => new("CG840", message);
    private void Install(CancellationToken token)
    {
        Directory.CreateDirectory(home);
        using var guard = DesktopProtection.Lock(Path.Combine(home, "install.lock"), "CG840", "会话组件正在准备中。");
        if (!File.Exists(Runtime))
        {
            string archive = Environment.GetEnvironmentVariable("CAGE_T3_ARCHIVE") ??
                Path.Combine(AppContext.BaseDirectory, "components", Folder + ".zip");
            if (!File.Exists(archive)) throw Problem("缺少会话组件。请使用包含 components 目录的完整安装包。");
            using var stream = File.OpenRead(archive);
            if (Convert.ToHexString(SHA256.HashData(stream)) != ZipHash)
                throw Problem("会话组件校验失败，请重新解压完整安装包。");
            stream.Position = 0;
            token.ThrowIfCancellationRequested();
            string stage = Path.Combine(home, ".stage-" + Guid.NewGuid().ToString("N"));
            ZipFile.ExtractToDirectory(stream, stage);
            Directory.Move(Path.Combine(stage, Folder), Path.Combine(home, Folder));
            Directory.Delete(stage);
        }
        using var binary = File.OpenRead(Runtime);
        if (Convert.ToHexString(SHA256.HashData(binary)) != ExeHash)
            throw Problem("本地会话组件版本不匹配，已停止启动。");
    }

    private ProcessStartInfo Command(params string[] args)
    {
        var start = new ProcessStartInfo(Runtime)
        {
            WorkingDirectory = Project, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        // Ignore inherited server overrides. Never pass a Cage worker credential to a project shell.
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("T3CODE_", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("CAGE_AI_", StringComparison.OrdinalIgnoreCase) || key == "VITE_DEV_SERVER_URL").ToArray())
            start.Environment.Remove(key);
        start.Environment["T3CODE_HOME"] = Path.Combine(home, "Server");
        foreach (string arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    private async Task<string> Call(string[] args, CancellationToken stop, string? input = null)
    {
        if (!Running) throw Problem("本机 AI 会话服务未运行。");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stop, lifetime.Token);
        budget.CancelAfter(TimeSpan.FromSeconds(20));
        using var tool = Process.Start(Command(args)) ?? throw Problem("会话组件启动失败。");
        try
        {
            var output = tool.StandardOutput.ReadToEndAsync(budget.Token);
            var errors = tool.StandardError.BaseStream.CopyToAsync(Stream.Null, budget.Token);
            if (input != null) await tool.StandardInput.WriteAsync(input.AsMemory(), budget.Token);
            tool.StandardInput.Close();
            await tool.WaitForExitAsync(budget.Token);
            await errors;
            var json = await output;
            if (tool.ExitCode != 0 && args.Contains("configure"))
                throw Problem("AI 切换未确认，请在接入管理中核对实例名称、模型和登录状态，再刷新会话。");
            if (tool.ExitCode != 0) throw Problem(input == null ? "读取 AI 会话服务失败，请检查任务目录和服务状态。" :
                "任务未确认。请先在AI 对话核对会话和模型登录状态，避免重复提交。");
            return json;
        }
        finally { if (!tool.HasExited) tool.Kill(entireProcessTree: true); }
    }

    internal async Task Start(string folder, CancellationToken stop)
    {
        if (Running) throw Problem("请先停止当前 AI 会话服务再切换目录。");
        if (string.IsNullOrWhiteSpace(folder)) throw Problem("请先选择项目目录。");
        string path = Path.TrimEndingDirectorySeparator(Store.Resolve(folder.Trim()));
        if (path == Path.GetPathRoot(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase) ||
            path.Equals(Store.Root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            path.Equals(home, StringComparison.OrdinalIgnoreCase)) throw Problem("请选择独立的本机项目目录。");
        if (!Directory.Exists(path))
        {
            if (path != Store.Resolve("Data/Projects")) throw Problem("项目目录不存在，请重新选择。");
            Directory.CreateDirectory(path);
        }
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stop, lifetime.Token);
        budget.CancelAfter(TimeSpan.FromSeconds(55));
        await Task.Run(() => Install(budget.Token), budget.Token);
        budget.Token.ThrowIfCancellationRequested();
        Project = path;
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        Origin = new Uri($"http://127.0.0.1:{port}/");
        try
        {
            server?.Dispose();
            server = Process.Start(Command("--no-browser", "--host", "127.0.0.1", "--port", port.ToString(),
                "--auto-bootstrap-project-from-cwd", Project)) ?? throw Problem("无法启动本机 AI 会话服务。");
            // stdout can include one-time pairing data. Drain both streams without logging.
            _ = server.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            _ = server.StandardError.BaseStream.CopyToAsync(Stream.Null);
            int retries = 0;
            while (Running)
            {
                budget.Token.ThrowIfCancellationRequested();
                try
                {
                    using var status = await Local.GetAsync(new Uri(Origin, "api/auth/session"), budget.Token);
                    if (status.IsSuccessStatusCode && status.Content.Headers.ContentType?.MediaType == "application/json")
                    {
                        // HTTP is reachable slightly before the server registers its CLI endpoint.
                        try { _ = await Threads(budget.Token); }
                        catch (CageException) when (Running && retries++ < 10)
                        {
                            await Task.Delay(450, budget.Token);
                            continue;
                        }
                        string saved = path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)
                            ? Path.GetRelativePath(AppContext.BaseDirectory, path) : path;
                        AtomicJson.Write(StateFile, new { folder = saved });
                        return;
                    }
                }
                catch (HttpRequestException) { }
                await Task.Delay(200, budget.Token);
            }
            throw Problem("本机 AI 会话服务已退出，请确认目录可用并重新启动。");
        }
        catch { Stop(); throw; }
    }

    internal async Task<Uri> Pair(CancellationToken stop)
    {
        if (Origin == null) throw Problem("请启动 AI 会话服务。");
        var json = await Call(["auth", "pairing", "create", "--base-url", Origin.AbsoluteUri, "--ttl", "1m", "--json"], stop);
        using var data = JsonDocument.Parse(json);
        if (!Uri.TryCreate(Mcp.Str(data.RootElement, "pairUrl"), UriKind.Absolute, out var url) ||
            !LocalAddress(url) || url.AbsolutePath != "/pair") throw Problem("未获得本机连接地址。");
        return url;
    }

    internal bool LocalAddress(Uri url) => Running && url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttp &&
        url.Host == "127.0.0.1" && url.Port == Origin?.Port && url.UserInfo.Length == 0;

    internal async Task<Conversation[]> Threads(CancellationToken stop)
    {
        var json = await Call(["thread", "list", "--json", "--project", Project], stop);
        using var data = JsonDocument.Parse(json);
        var bindings = Links();
        var team = TeamOptions.Load();
        return data.RootElement.EnumerateArray().Select(item => new Conversation(Mcp.Str(item, "threadId") ?? "",
            Mcp.Str(item, "title") is null or "New thread" ? "新会话" : Mcp.Str(item, "title")!, Mcp.Flag(item, "waitingForInput") == true ? "等待输入" :
            Mcp.Flag(item, "settled") == true ? "已归档" : Mcp.Str(item, "status") switch
            {
                "idle" => "空闲", "running" => "运行中", "error" => "出错", "interrupted" => "已中断",
                "completed" => "已完成", null => "—", var status => status
            }, Mcp.Str(item, "providerInstanceId") ?? "", Mcp.Str(item, "model") ?? "", ThreadRoute(item),
            team.Enabled && bindings.TryGetValue(Mcp.Str(item, "threadId") ?? "", out string? worker) && team.Workers.ContainsKey(worker)
                ? worker : "")).ToArray();
    }

    internal async Task Switch(Conversation thread, string provider, string model, CancellationToken stop)
    {
        if (provider.Length is < 1 or > 120 || model.Length is < 1 or > 180 || provider.StartsWith('-') || model.StartsWith('-') ||
            provider.Any(char.IsControl) || model.Any(char.IsControl)) throw Problem("请填写有效的 AI 接入实例和模型。");
        await Call(["thread", "configure", thread.Id, "--provider", provider, "--model", model, "--json"], stop);
        using var state = JsonDocument.Parse(await Call(["thread", "configure", thread.Id, "--json"], stop));
        if (Mcp.Str(state.RootElement, "instanceId") != provider || Mcp.Str(state.RootElement, "model") != model)
            throw Problem("未能确认模型切换，请刷新后核对。");
    }

    internal async Task Submit(string text, Conversation? thread, CancellationToken stop)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 18000) throw Problem("任务说明需要 1–18000 个字符。");
        string[] args = thread != null ? ["thread", "send", "--json", thread.Id, "-"] : ["thread", "start", "--json", Project, "-"];
        _ = await Call(args, stop, text);
    }

    internal void Stop()
    {
        if (server is { } process)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.Dispose();
            server = null;
        }
        Origin = null;
    }
    public void Dispose()
    {
        if (lifetime.IsCancellationRequested) return;
        lifetime.Cancel();
        Stop();
        lifetime.Dispose();
    }
}
