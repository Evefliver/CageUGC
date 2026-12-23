using System.Text.Json;

namespace CageUGC;

internal static class BuiltInAssistant
{
    internal static readonly string[] Examples =
        ["检查会话", "查找 UGC", "整理窗口", "打开浏览器", "打开原神", "打开我的奇域", "打开外部系统管理", "查看研究脚本", "打开文件管理", "截图", "识别文字", "查看共享工作区"];
    internal sealed record Step(string Title, string Tool, object Arguments);

    internal static JsonElement Tool(string name, object? args = null) =>
        JsonSerializer.SerializeToElement(new { name, arguments = args ?? new { } }, Store.Wire);

    internal static Step[] Plan(string? task)
    {
        if (string.IsNullOrWhiteSpace(task) || task.Length > 140)
            throw new CageException("CG825", "请输入一个简短任务。");
        var items = task.Replace("然后", "；", StringComparison.Ordinal).Split(['；', ';', '，', ','],
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (items.Length is < 1 or > 3) throw new CageException("CG825", "每次可组合 1–3 个任务。");
        return items.Select(text => Parse(text.Trim('。', '.', '！', '!'))).ToArray();
    }

    internal static async Task<ToolResult> Run(string? task, Func<JsonElement, Task<ToolResult>> execute)
    {
        Step[] plan = Plan(task);
        var report = new List<object>();
        string? image = null;
        foreach (var step in plan)
        {
            var result = await execute(Tool(step.Tool, step.Arguments));
            using var payload = JsonDocument.Parse(result.Text);
            report.Add(new { step.Title, step.Tool, ok = result.Succeeded, output = payload.RootElement.Clone() });
            if (result.Image is not null) image = result.Image;
            if (!result.Succeeded) return new(JsonSerializer.Serialize(new { completed = false, steps = report }, Store.Wire), image, result.IsError);
        }
        return ToolResult.From(new { completed = true, steps = report }, image);
    }

    private static Step Parse(string text) => text.ToLowerInvariant() switch
    {
        "检查会话" or "查看状态" or "分身状态" or "状态" => new(text, "cage_status", new { }),
        "查找 ugc" or "查找ugc" or "列出项目文件" => new(text, "cage_ugc_assets", new { }),
        "整理窗口" or "适应当前窗口" => new(text, "cage_window_layout", new { action = "fit" }),
        "打开浏览器" or "启动浏览器" => new(text, "cage_launch", new { app = "browser" }),
        "打开原神" or "启动原神" => new(text, "cage_launch", new { app = "game" }),
        "打开我的奇域" or "打开本地存档" => new(text, "cage_genshin_open", new { page = "my_qiyu" }),
        "打开外部系统管理" => new(text, "cage_genshin_open", new { page = "external_system" }),
        "查看研究脚本" => new(text, "cage_script", new { action = "list" }),
        "打开文件管理" or "打开资源管理器" => new(text, "cage_launch", new { app = "files" }),
        "截图" or "截取分身画面" => new(text, "cage_screenshot", new { save = true }),
        "识别文字" or "ocr" => new(text, "cage_ocr", new { }),
        "查看共享工作区" or "查看共享文档" => new(text, "cage_shared", new { action = "list" }),
        _ => throw new CageException("CG825", $"暂不识别「{text}」。可用任务包括 {string.Join("、", Examples)}。")
    };
}
