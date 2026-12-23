using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace CageUGC;

internal static class ResearchScripts
{
    internal sealed record Check(string Name, string File, string Description, string[] ExpectedKeys);
    internal static readonly Check[] Checks =
    [
        new("ugc.check-entity-variables", "check-gil-entity-variables.py", "核验实体和模板自定义变量", ["levelId", "levelName", "hosts"]),
        new("ugc.check-graph-mounts", "check-gil-graph-mounts.py", "核验节点图挂载", ["levelId", "levelName", "mounts"]),
        new("ugc.check-round-setup", "check-gil-round-setup.py", "核验预设点、回合计时器及宿主", ["levelId", "levelName", "points", "timers"]),
        new("ugc.check-skill-start", "check-gil-skill-start.py", "核验职业技能槽和快速起手通知", ["levelId", "levelName", "classId", "slots"]),
        new("ugc.check-ui-text", "check-gil-ui-text.py", "核验客户端控件文本", ["levelId", "levelName", "widgets"]),
        new("ugc.check-scene-transforms", "check-scene-transforms.py", "按 GUID 核验场景实体变换", ["levelId", "levelName", "entities"])
    ];

    private static string WireTools(Settings settings)
    {
        if (settings.MiliastraTools.Length > 0) return Store.Resolve(settings.MiliastraTools);
        string? path = Environment.GetEnvironmentVariable("CAGEUGC_MILIASTRA_TOOLS");
        return Store.Resolve(string.IsNullOrWhiteSpace(path) ? "Tools/Miliastra-Tools" : path);
    }

    internal static object Status(Settings settings)
    {
        string path = WireTools(settings);
        return new { python = RuntimeInventory.Find("python.exe"), miliastraTools = path, parserAvailable = ParserAvailable(path) };
    }

    private static bool ParserAvailable(string? path) =>
        path is not null && File.Exists(Path.Combine(path, "miliastra_core", "gil", "document.py"));

    internal static Check? Find(string? name) => name is null ? null : Checks.FirstOrDefault(check =>
        check.Name.Equals(name.StartsWith("builtin:", StringComparison.OrdinalIgnoreCase) ? name[8..] : name, StringComparison.OrdinalIgnoreCase));

    internal static async Task<ToolResult> Run(Check check, JsonElement args, Settings settings, CancellationToken stop)
    {
        string gilName = Mcp.Str(args, "gil") ?? throw new CageException("CG353", "请传入项目目录内的相对 gil 路径。");
        string expectedName = Mcp.Str(args, "expected") ?? throw new CageException("CG353", "请传入项目目录内的相对 expected JSON 路径。");
        string gil = Workspace.ResolveAsset(settings, gilName);
        string expected = Workspace.ResolveAsset(settings, expectedName);
        if (!Path.GetExtension(gil).Equals(".gil", StringComparison.OrdinalIgnoreCase) ||
            !Path.GetExtension(expected).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new CageException("CG353", "gil 参数须是 .gil 文件，expected 参数须是 .json 文件。");
        if (new FileInfo(expected).Length > 4_194_304)
            throw new CageException("CG353", "期望值 JSON 超出 4 MiB。");
        using (var input = File.OpenRead(expected))
        using (var document = await JsonDocument.ParseAsync(input, cancellationToken: stop))
        {
            var root = document.RootElement;
            string[] missing = check.ExpectedKeys.Where(key => root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out _)).ToArray();
            if (missing.Length > 0) throw new CageException("CG353", $"期望值缺少字段 {string.Join("、", missing)}。");
        }
        string toolsPath = WireTools(settings);
        string? python = RuntimeInventory.Find("python.exe");
        if (python is null || !ParserAvailable(toolsPath))
            return ToolResult.From(new { ok = false, script = check.Name, code = "CG353", message = "缺少 Python 或 Miliastra-Tools。",
                dependencies = Status(settings), recovery = new { tool = "cage_diagnostics" } });

        string script = Path.Combine(AppContext.BaseDirectory, "ResearchScripts", check.File);
        if (!File.Exists(script)) throw new CageException("CG353", "发布包缺少 GIL 核验脚本。");
        var start = new ProcessStartInfo(python)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (string value in new[] { "-I", "-B", "-X", "utf8", script, gil, toolsPath, expected }) start.ArgumentList.Add(value);
        using var process = Process.Start(start) ?? throw new CageException("CG353", "无法启动 GIL 核验。");
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stop);
        budget.CancelAfter(TimeSpan.FromSeconds(40));
        try
        {
            var outputTask = process.StandardOutput.ReadToEndAsync(budget.Token);
            var errorTask = process.StandardError.ReadToEndAsync(budget.Token);
            await process.WaitForExitAsync(budget.Token);
            string output = await outputTask, error = await errorTask;
            if (output.Length > 1_048_576) throw new CageException("CG353", "核验结果超出 1 MiB，可缩小期望值范围后重试。");
            JsonElement? evidence = null;
            if (!string.IsNullOrWhiteSpace(output))
            {
                using var result = JsonDocument.Parse(output);
                evidence = result.RootElement.Clone();
            }
            bool verified = evidence is { } value && Mcp.Flag(value, "verified") == true && process.ExitCode == 0;
            return ToolResult.From(new { ok = verified, script = check.Name, gil = gilName, expected = expectedName,
                exitCode = process.ExitCode, evidence, message = error.Length == 0 ? null : error[..Math.Min(1600, error.Length)].Trim() });
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            stop.ThrowIfCancellationRequested();
            throw new CageException("CG353", "GIL 核验超时。");
        }
    }
}
