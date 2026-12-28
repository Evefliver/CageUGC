using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CageUGC;

internal sealed record CageActor(string Id, string Role, string Instance, string? Token)
{
    public string? ModelLabel {get;init;}
    private static readonly string InstanceId = Guid.NewGuid().ToString("N");
    internal static CageActor Local { get; } = new("local", "single", InstanceId, null);
    internal static CageActor FromEnvironment() => new(
        Environment.GetEnvironmentVariable("CAGE_AI_ID") ?? "local",
        Environment.GetEnvironmentVariable("CAGE_AI_ROLE") ?? "single",
        InstanceId, Environment.GetEnvironmentVariable("CAGE_AI_TOKEN"))
        {ModelLabel=ActivityTrace.Model(Environment.GetEnvironmentVariable("CAGE_MODEL_LABEL"))};
    internal static CageActor Configured(string id, string role, string? token) => new(id, role, InstanceId, token);
    internal bool Coordinator => Role is "coordinator" or "builtin";
}

internal sealed record LeaseRule(string Name, int Priority, int DefaultSeconds, int MaxSeconds, int MaxTotalSeconds)
{
    internal static LeaseRule Standard { get; } = new("standard", 4, 25, 90, 180);
    internal bool IsValid => TeamOptions.ValidName(Name) && Priority is >= 1 and <= 9 &&
        DefaultSeconds >= 5 && DefaultSeconds <= MaxSeconds && MaxSeconds <= 3600 &&
        MaxTotalSeconds >= MaxSeconds && MaxTotalSeconds <= 14400;

    internal static void Validate(LeaseRule rule)
    {
        if (!rule.IsValid)
            throw new CageException("CG807", "规则名需使用字母、数字、短横线或下划线；优先级 1–9，租期按默认、单次、累计递增。单次最多 3600 秒，累计最多 14400 秒。");
    }
}

internal sealed record TeamOptions(bool Enabled, bool BuiltIn, string Key, Dictionary<string, string> Workers, string Revision, LeaseRule[]? Rules = null)
{
    private static string FileName => Path.Combine(Store.Root, "team.json");
    private static readonly Regex NamePattern = new(@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,29}\z", RegexOptions.CultureInvariant);
    internal const string Leader = "coordinator";
    internal const string BuiltInId = "builtin";

    internal static bool ValidName(string? value) => value is { Length: > 0 and <= 30 } && NamePattern.IsMatch(value);
    internal static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    // Keep checking the actual file on every reauthorization. Only identical
    // bytes may reuse a validated policy (including after atomic replacement).
    private static readonly object CacheLock = new();
    private static byte[]? lastBytes;
    private static TeamOptions? lastOptions;
    internal static TeamOptions Load()
    {
        if (!File.Exists(FileName)) return new(false, false, "", new(StringComparer.Ordinal), "");
        try
        {
            if (new FileInfo(FileName).Length > 16384) throw new JsonException("协作配置超出大小上限。");
            byte[] bytes = File.ReadAllBytes(FileName);
            lock (CacheLock)
                if (lastOptions != null && bytes.AsSpan().SequenceEqual(lastBytes))
                    return lastOptions;
            var value = JsonSerializer.Deserialize<TeamOptions>(bytes, Store.Wire);
            if (value is null || !ValidToken(value.Key) || value.Workers is null || value.Workers.Count > 12 ||
                value.Workers.Any(pair => !ValidName(pair.Key) || pair.Key is Leader or BuiltInId or "local" or "operator" || !ValidToken(pair.Value)) ||
                !Guid.TryParseExact(value.Revision, "N", out _) ||
                value.Rules is { } rules && (rules.Length > 12 || rules.Any(rule => rule is null || !rule.IsValid) ||
                    rules.Select(rule => rule.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rules.Length))
                throw new JsonException("协作配置字段无效。");
            lock (CacheLock)
            {
                lastBytes = bytes;
                lastOptions = value;
            }
            return value;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        { throw new CageException("CG801", "协作配置无法读取，已暂停 MCP 协作。", error); }
    }

    private static bool ValidToken(string? token) => token is { Length: 48 } && token.All(Uri.IsHexDigit);

    internal static TeamOptions Update(Func<TeamOptions, TeamOptions> edit)
    {
        Directory.CreateDirectory(Store.Root);
        using var locked = DesktopProtection.Lock(Path.Combine(Store.Root, "team.lock"), "CG806", "其他窗口正在保存协作设置。");
        var old = Load();
        var updated = edit(old) with { Revision = Guid.NewGuid().ToString("N") };
        AtomicJson.Write(FileName, updated);
        return updated;
    }

    internal CageActor LocalAssistant() => Enabled && BuiltIn ? CageActor.Configured(BuiltInId, "builtin", Key) : CageActor.Local;
    internal CageActor LocalOperator() => CageActor.Configured("operator", "operator", Enabled ? Key : null);
    internal IEnumerable<LeaseRule> DisplayRules()
    {
        var rules = Rules ?? [];
        if (!rules.Any(rule => rule.Name.Equals("standard", StringComparison.OrdinalIgnoreCase))) yield return LeaseRule.Standard;
        foreach (var rule in rules) yield return rule;
    }

    internal LeaseRule FindRule(string? name) => DisplayRules().FirstOrDefault(
        rule => rule.Name.Equals(name ?? "standard", StringComparison.OrdinalIgnoreCase)) ??
        throw new CageException("CG807", "租期规则不存在。请先查看当前规则。");

    internal static TeamOptions SaveRule(LeaseRule rule, string? expectedRevision = null)
    {
        LeaseRule.Validate(rule);
        return Update(options =>
        {
            if (expectedRevision is not null && options.Revision != expectedRevision)
                throw new CageException("CG807", "协作设置已更新，请重新查询后再修改规则。");
            var edited = (options.Rules ?? []).Where(item => !item.Name.Equals(rule.Name, StringComparison.OrdinalIgnoreCase))
                .Append(rule).ToArray();
            if (edited.Length > 12) throw new CageException("CG807", "最多保存 12 条自定义租期规则。");
            return options with { Rules = edited, Key = options.Key.Length == 0 ? Token() : options.Key };
        });
    }

    internal static TeamOptions RemoveRule(string name) => Update(options => options with
    {
        Rules = (options.Rules ?? []).Where(item => !item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray()
    });

    internal void Authenticate(CageActor actor)
    {
        if (!ValidName(actor.Id) || !Guid.TryParseExact(actor.Instance, "N", out _))
            throw new CageException("CG802", "MCP 协作身份无效。");
        if (!Enabled)
        {
            if (((actor.Role == "single" && actor.Id == "local") || (actor.Role == "operator" && actor.Id == "operator")) &&
                string.IsNullOrEmpty(actor.Token)) return;
            throw new CageException("CG802", "当前是单 AI 模式。请用单 AI 配置重新连接。");
        }

        string? expected = actor.Role switch
        {
            "coordinator" when !BuiltIn && actor.Id == Leader => Key,
            "builtin" when BuiltIn && actor.Id == BuiltInId => Key,
            "operator" when actor.Id == "operator" => Key,
            "worker" when Workers.TryGetValue(actor.Id, out string? token) => token,
            _ => null
        };
        if (expected is null || actor.Token is not { Length: 48 } actual ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(expected)))
            throw new CageException("CG802", "多 AI 模式需要匹配当前工作台的角色与凭据。");
    }
}

internal static class AtomicJson
{
    internal static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(pending, JsonSerializer.SerializeToUtf8Bytes(value, Store.Wire));
            File.Move(pending, path, true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }
}

internal sealed class TeamCoordinator(TimeProvider? time = null)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly object sync = new();
    private readonly Dictionary<string, Presence> online = new(StringComparer.Ordinal);
    private readonly List<Pending> pending = [];
    private Hold? lease;
    private string revision = "";
    private bool active = true;
    private sealed record Presence(string Id, string Role, string Instance, DateTimeOffset Until);
    private sealed record Pending(string Id, string Worker, string Reason, int Seconds, int Priority, LeaseRule Rule,
        DateTimeOffset Created, DateTimeOffset Until);
    private sealed record Hold(string Worker, string Instance, DateTimeOffset Until, DateTimeOffset Maximum, LeaseRule Rule);
    private bool LeaderOnline(TeamOptions options) => options.BuiltIn ? active : online.ContainsKey(TeamOptions.Leader);

    internal void SetConnected(bool connected)
    {
        lock (sync)
        {
            if (active && !connected)
            {
                online.Clear();
                pending.Clear();
                lease = null;
            }
            active = connected;
        }
    }

    internal void Authorize(TeamOptions options, CageActor actor, bool desktop, bool administrative)
    {
        lock (sync)
        {
            Refresh(options, actor);
            if (!options.Enabled) return;
            if (actor.Role == "operator") return;
            if (administrative && !actor.Coordinator) throw new CageException("CG803", "此工具由调度者执行。");
            if (!desktop) return;
            if (!active) throw new CageException("CG103", "分身未连接，桌面租约已收回。");
            if (!LeaderOnline(options)) throw new CageException("CG803", "调度者未在线，已暂停自动操作。");
            if (actor.Coordinator && lease is null) return;
            if (lease is { } current && current.Worker == actor.Id && current.Instance == actor.Instance) return;
            throw new CageException("CG804", lease is null ? "请申请桌面租约，再由调度者批准。" : $"桌面由 {lease.Worker} 暂时持有。");
        }
    }

    internal void CheckManual(TeamOptions options,CageActor actor)
    {
        lock(sync)
        {
            Refresh(options,actor);
            if(lease!=null)throw new CageException("CG804","当前有 AI 持有分身，请先等它释放租约。");
        }
    }

    internal object Execute(TeamOptions options, CageActor actor, JsonElement args)
    {
        lock (sync)
        {
            Refresh(options, actor);
            string action = Mcp.Str(args, "action") ?? "status";
            if (action == "status") return Snapshot(options);
            if (!options.Enabled) throw new CageException("CG803", "当前是单 AI 模式。");
            if (!active) throw new CageException("CG103", "分身未连接，桌面租约已收回。");
            var now = clock.GetUtcNow();
            switch (action)
            {
                case "request" when actor.Role == "worker":
                    if (!LeaderOnline(options)) throw new CageException("CG803", "调度者未在线。");
                    if (lease?.Worker == actor.Id) return Snapshot(options);
                    var existing = pending.Find(item => item.Worker == actor.Id);
                    if (existing is not null) return new { request = existing, state = Snapshot(options) };
                    if (pending.Count >= 12) throw new CageException("CG806", "待协调请求已满。");
                    string? reason = Mcp.Str(args, "reason");
                    if (string.IsNullOrWhiteSpace(reason) || reason.Length > 280)
                        throw new CageException("CG805", "请说明本次操作目的，使用 1–280 个字符。");
                    LeaseRule rule = options.FindRule(Mcp.Str(args, "rule"));
                    var request = new Pending(Guid.NewGuid().ToString("N"), actor.Id, reason.Trim(),
                        Math.Clamp(Mcp.Num(args, "seconds") ?? rule.DefaultSeconds, 5, rule.MaxSeconds),
                        Math.Clamp(Mcp.Num(args, "priority") ?? rule.Priority, 1, rule.Priority), rule, now, now.AddSeconds(45));
                    pending.Add(request);
                    Audit(actor.Id, "申请");
                    return new { request, state = Snapshot(options) };
                case "grant" or "deny" when actor.Coordinator:
                    var item = pending.Find(entry => entry.Id == Mcp.Str(args, "request")) ??
                        throw new CageException("CG805", "这条申请已到期或已处理。");
                    if (action == "grant")
                    {
                        if (lease is not null) throw new CageException("CG804", "已有租约，请先释放或收回。");
                        if (!online.TryGetValue(item.Worker, out var worker))
                            throw new CageException("CG805", "该工作 AI 已离线。");
                        int length = Math.Clamp(Mcp.Num(args, "seconds") ?? item.Seconds, 5, item.Rule.MaxSeconds);
                        lease = new(worker.Id, worker.Instance, now.AddSeconds(length), now.AddSeconds(item.Rule.MaxTotalSeconds), item.Rule);
                    }
                    pending.Remove(item);
                    Audit(item.Worker, action == "grant" ? "授予租约" : "拒绝申请");
                    return Snapshot(options);
                case "release" when lease?.Worker == actor.Id && lease.Instance == actor.Instance:
                case "revoke" when actor.Coordinator:
                    Audit(lease?.Worker ?? actor.Id, "收回租约");
                    lease = null;
                    return Snapshot(options);
                case "renew" when lease?.Worker == actor.Id && lease.Instance == actor.Instance:
                    var until = now.AddSeconds(Math.Clamp(Mcp.Num(args, "seconds") ?? lease.Rule.DefaultSeconds, 5, lease.Rule.MaxSeconds));
                    if (until > lease.Until) lease = lease with { Until = until < lease.Maximum ? until : lease.Maximum };
                    return Snapshot(options);
                case "cancel" when actor.Role == "worker":
                    pending.RemoveAll(item => item.Worker == actor.Id);
                    return Snapshot(options);
                case "save_rule" when actor.Coordinator:
                    var updated = TeamOptions.SaveRule(new LeaseRule(Mcp.Str(args, "rule") ?? "", Mcp.Num(args, "priority") ?? 0,
                        Mcp.Num(args, "defaultSeconds") ?? 0, Mcp.Num(args, "maxSeconds") ?? 0,
                        Mcp.Num(args, "maxTotalSeconds") ?? 0), options.Revision);
                    Refresh(updated, actor);
                    return Snapshot(updated);
                default: throw new CageException("CG805", "当前角色或租约状态不允许这个操作。");
            }
        }
    }

    private void Refresh(TeamOptions options, CageActor actor)
    {
        options.Authenticate(actor);
        if (revision != options.Revision)
        {
            revision = options.Revision;
            online.Clear();
            pending.Clear();
            lease = null;
        }
        if (!options.Enabled || !active) return;
        var now = clock.GetUtcNow();
        foreach (string id in online.Where(pair => pair.Value.Until <= now).Select(pair => pair.Key).ToArray()) online.Remove(id);
        if (!LeaderOnline(options))
        {
            pending.Clear();
            lease = null;
        }
        pending.RemoveAll(item => item.Until <= now || !online.ContainsKey(item.Worker));
        if (lease is { } prior && (prior.Until <= now || !online.ContainsKey(prior.Worker))) lease = null;
        if (actor.Role == "operator") return;
        if (actor.Role != "builtin" && online.TryGetValue(actor.Id, out var old) && old.Instance != actor.Instance)
            throw new CageException("CG802", "这个 AI 名称已有连接，请使用不同工作名或等待旧连接超时。");
        online[actor.Id] = new(actor.Id, actor.Role, actor.Instance, now.AddSeconds(15));
    }

    private object Snapshot(TeamOptions options) => new
    {
        mode = options.Enabled ? "multi" : "single", coordinator = options.BuiltIn ? "builtin" : "external",
        active, coordinatorOnline = LeaderOnline(options),
        actors = online.Values.Select(actor => new { actor.Id, actor.Role, actor.Until }).ToArray(),
        rules = options.DisplayRules().ToArray(),
        pending = pending.OrderByDescending(item => Math.Min(9,
            item.Priority + (int)((clock.GetUtcNow() - item.Created).TotalSeconds / 15))).ThenBy(item => item.Created).ToArray(),
        lease = lease is null ? null : new { lease.Worker, lease.Until, lease.Maximum, rule = lease.Rule.Name }
    };

    private static void Audit(string id, string action) => Store.Log("info", "CG800", $"{id} · {action}");
}
