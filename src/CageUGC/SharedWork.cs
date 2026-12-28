using System.Text;
using System.Text.Json;

namespace CageUGC;

internal static class SharedWork
{
    internal static string Root => Path.Combine(Store.Root, "SharedWorkspace");
    internal static string Files
    {
        get
        {
            string folder = Path.Combine(Root, "Files");
            Directory.CreateDirectory(folder);
            RequirePlain(Root);
            RequirePlain(folder);
            return folder;
        }
    }
    private static string StateFile => Path.Combine(Root, "state.json");
    private const int JournalSize = 160;
    private const int MaximumState = 3 * 1024 * 1024;

    internal sealed record Note(string Key, int Revision, string Text, string Author, DateTimeOffset Updated);
    internal sealed record Message(long Sequence, string From, string To, string Kind, string Text, DateTimeOffset Time);
    private sealed record State(long Next, Dictionary<string, Note> Notes, List<Message> Messages);

    internal static object Run(CageActor actor, JsonElement args)
    {
        if(DispatchBoard.Handles(Mcp.Str(args,"action")))return DispatchBoard.Run(actor,args);
        Directory.CreateDirectory(Root);
        RequirePlain(Root);
        using var held = DesktopProtection.Lock(Path.Combine(Root, ".state.lock"), "CG823", "共享工作区在进行另一项更新，请稍后重试。");
        var state = Load();
        string? action = Mcp.Str(args, "action");
        switch (action)
        {
            case "list":
                return new
                {
                    root = Root,
                    notes = state.Notes.Values.OrderBy(item => item.Key).Select(item => new { item.Key, item.Revision, item.Author, item.Updated }),
                    files = new DirectoryInfo(Files).EnumerateFiles().Where(file => !file.Name.StartsWith(".cage-", StringComparison.Ordinal) &&
                        !file.Attributes.HasFlag(FileAttributes.ReparsePoint)).Take(200)
                        .Select(file => new { file.Name, file.Length, file.LastWriteTimeUtc }).ToArray(),
                    next = state.Next
                };
            case "read":
                string readKey = Key(args);
                return state.Notes.TryGetValue(readKey, out var note) ? note :
                    throw new CageException("CG822", "该共享文档不存在。");
            case "write":
                string writeKey = Key(args);
                int revision = Mcp.Num(args, "revision") ?? -1;
                int previous = state.Notes.GetValueOrDefault(writeKey)?.Revision ?? 0;
                if (revision != previous)
                    throw new CageException("CG821", $"该文档当前修订号为 {previous}。请先读取再提交。");
                if (previous == 0 && state.Notes.Count >= 60) throw new CageException("CG823", "共享文档达到 60 份。");
                var next = new Note(writeKey, checked(previous + 1), Text(args, 18000, true), actor.Id, DateTimeOffset.UtcNow);
                state.Notes[writeKey] = next;
                Save(state);
                return next;
            case "post":
                string recipient = Mcp.Str(args, "to") ?? "*";
                string kind = Mcp.Str(args, "kind") ?? "note";
                if ((recipient != "*" && !TeamOptions.ValidName(recipient)) || kind is not ("task" or "result" or "handoff" or "note"))
                    throw new CageException("CG822", "协作消息的收件人或类型无效。");
                var message = new Message(state.Next, actor.Id, recipient, kind, Text(args, 6500, false), DateTimeOffset.UtcNow);
                state.Messages.Add(message);
                if (state.Messages.Count > JournalSize) state.Messages.RemoveAt(0);
                Save(state with { Next = checked(state.Next + 1) });
                return message;
            case "poll":
                long after = 0;
                if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("after", out var cursor) &&
                    (cursor.ValueKind != JsonValueKind.Number || !cursor.TryGetInt64(out after) || after < 0))
                    throw new CageException("CG822", "after 必须是非负整数游标。");
                long oldest = state.Messages.Count == 0 ? state.Next : state.Messages[0].Sequence;
                var matches = state.Messages.Where(item => item.Sequence > after &&
                    (actor.Coordinator || actor.Role == "single" || item.To == "*" || item.To == actor.Id || item.From == actor.Id))
                    .Take(24).ToArray();
                return new { next = matches.Length == 24 ? matches[^1].Sequence : Math.Max(after, state.Next - 1),
                    oldest, gap = after < oldest - 1, messages = matches };
            default: throw new CageException("CG822", "未识别的共享工作区操作。");
        }
    }

    internal static async Task<object> Material(JsonElement args, Settings settings, CancellationToken stop)
    {
        string name = Mcp.Str(args, "file") ?? "";
        string file = Exchange.FileIn(Files, name);
        switch (Mcp.Str(args, "action"))
        {
            case "publish":
                string project = Workspace.Projects(settings);
                RequirePlain(project);
                return await Exchange.Copy(Exchange.FileIn(project, name), Files, stop);
            case "receive":
                return await Exchange.Copy(file, Workspace.Projects(settings), stop);
            case "inspect":
                var data = new FileInfo(file);
                if (!data.Exists) throw new CageException("CG822", "共享文件不存在。");
                RequirePlain(file);
                string? text = null;
                if (data.Extension.ToLowerInvariant() is ".txt" or ".md" or ".json" or ".lua" or ".ts" or ".csv")
                {
                    await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (input.Length <= 24 * 1024)
                    {
                        using var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                        text = await reader.ReadToEndAsync(stop);
                    }
                }
                return new { file = data.Name, bytes = data.Length, updated = data.LastWriteTimeUtc, text };
            default:
                throw new CageException("CG822", "共享文件操作支持 publish、receive 和 inspect。");
        }
    }

    private static void Save(State state)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(state, Store.Wire);
        if (bytes.Length > MaximumState) throw new CageException("CG823", "共享工作区文本存储已满。");
        AtomicJson.Write(StateFile, state);
    }

    private static State Load()
    {
        if (!File.Exists(StateFile)) return new(1, new(StringComparer.OrdinalIgnoreCase), []);
        try
        {
            RequirePlain(StateFile);
            if (new FileInfo(StateFile).Length > MaximumState) throw new JsonException("共享状态文件过大。");
            var value = JsonSerializer.Deserialize<State>(File.ReadAllBytes(StateFile), Store.Wire);
            if (value is null || value.Next < 1 || value.Notes is null || value.Messages is null)
                throw new JsonException("共享状态不完整。");
            return value with { Notes = new(value.Notes, StringComparer.OrdinalIgnoreCase) };
        }
        catch (Exception error) when (error is IOException or JsonException or ArgumentException)
        { throw new CageException("CG822", "共享状态无法读取。原文件已保留。", error); }
    }

    private static string Key(JsonElement args)
    {
        var key = Mcp.Str(args, "key");
        if (key is null || !TeamOptions.ValidName(key))
            throw new CageException("CG822", "文档名请使用 1–30 个字母、数字、短横线或下划线。");
        return key;
    }

    private static string Text(JsonElement args, int bytes, bool empty)
    {
        var text = Mcp.Str(args, "text");
        if (text is null || (!empty && string.IsNullOrWhiteSpace(text)) || Encoding.UTF8.GetByteCount(text) > bytes)
            throw new CageException("CG822", $"文本无效或超过 {bytes:N0} 个 UTF-8 字节。");
        return text;
    }

    private static void RequirePlain(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new CageException("CG822", "共享工作区不接受联接、符号链接和重解析点。");
    }
}
