using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using CageUGC;

if(args is ["--game-guard"]){await GameGuardChecks.Run();return;}
if(args.FirstOrDefault()=="--media-load"){
    if(args.Length!=3)throw new ArgumentException("Supply the protected viewer installation ID.");
    MediaLoadFixture.Run(args[1],args[2]);return;
}
if(args is ["--media-ui",var uiDir]){MediaUiCheck.Run(uiDir);return;}
if(args is ["--media-window",var windowBin,var windowDir]){Environment.ExitCode=MediaWindowChecks.Run(windowBin,windowDir);return;}
if(args is ["--media-check",var ffBin,var testDir]){await MediaChecks.Run(ffBin,testDir);return;}
if(args is ["--fit-packages",var packagesForFit,var sampleForFit,var profileForFit])
{
    await FitChecks.Installed(packagesForFit,sampleForFit,profileForFit);return;
}
if(args is ["--test-workspace",var targetSession] && int.TryParse(targetSession,out var activeChild))
{
    if(!File.Exists(Path.Combine(Store.Root,"studio-test.flag")))throw new Exception("Only an isolated test install.");
    Sessions.StartWorkspace(activeChild,true);return;
}
if(args is ["--studio-transfer",var projectFile,var editorFile])
{
    await StudioTransferTests.Run(projectFile,editorFile);return;
}
if(args is ["--lens-minimized"])
{
    await LensMinimizedTests.Run();return;
}
if(args is ["--editor-bridge",var bindingFile])
{
    await StudioBridgeChecks.Read(bindingFile);return;
}
if(args is ["--modules",var moduleRoot,var modulesFolder])
{
    await UpdateChecks.Modules(Path.GetFullPath(moduleRoot),Path.GetFullPath(modulesFolder));return;
}
if(args is ["--compute-bench"])
{
    Console.WriteLine(JsonSerializer.Serialize(ComputeChecks.Run(),Store.Json));
    return;
}
if(args is ["--game-launch-ui",var gameUiFolder])
{
    await GameLaunchUiTests.Run(Path.GetFullPath(gameUiFolder));
    return;
}
if(args is ["--announcement-check",var outFolder])
{
    await AnnouncementTests.Run(Path.GetFullPath(outFolder));
    return;
}
if(args is ["--update-faults",var faultRoot])
{
    await UpdateChecks.Faults(Path.GetFullPath(faultRoot));
    return;
}
if(args is ["--package-cycle",var cycleRoot,var oldZip,var newZip])
{
    await UpdateChecks.Package(Path.GetFullPath(cycleRoot),Path.GetFullPath(oldZip),Path.GetFullPath(newZip));
    return;
}
if(args is ["--setup-check",var setupRepo,var setupOut])
{
    await SetupTests.Run(Path.GetFullPath(setupRepo),Path.GetFullPath(setupOut));
    return;
}
if(args is ["--workspace-live",var attachedSession,var workerProcess,var screenshots])
{
    await WorkspaceLiveTests.Run(int.Parse(attachedSession),int.Parse(workerProcess),Path.GetFullPath(screenshots));
    return;
}
if(args is ["--api-live",var liveSession,var livePid,var fixtureFile,var dest])
{
    await ApiLiveTests.Run(int.Parse(liveSession),int.Parse(livePid),Path.GetFullPath(fixtureFile),Path.GetFullPath(dest));
    return;
}
if(args is ["--lab-view",var projectRoot,var viewRoot])
{
    await LabUiTests.Run(Path.GetFullPath(projectRoot),Path.GetFullPath(viewRoot));
    return;
}
if(args is ["--bridge-check",var repoDir])
{
    await ExtensionTests.Run(Path.GetFullPath(repoDir));
    return;
}
if (args is ["--fit-art" or "--fit-quick" or "--fit-text", var pathArt,var batchArt,var bleedArt])
{
    await SimulatorTests.Fit(pathArt,int.Parse(batchArt),double.Parse(bleedArt,System.Globalization.CultureInfo.InvariantCulture),args[0]=="--fit-art",args[0]=="--fit-text");
    return;
}

if (args is ["--sim-package", var mode])
{
    using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
    string note = mode switch
    {
        "check" => (await SimulatorPackages.Check(limit.Token)).Label,
        "rollback" => SimulatorPackages.Rollback().Active!.Label,
        "install" or "repair" or "auto" => await SimulatorPackages.Update(mode=="auto",limit.Token,
            new Progress<UpdateStep>(s=>Console.Error.WriteLine(s.Label)),mode=="repair"),
        _=>throw new ArgumentException("check/install/repair/auto/rollback")
    };
    Console.WriteLine(JsonSerializer.Serialize(new{mode,note,info=SimulatorPackages.Read()}, Store.Json));
    return;
}

if (args is ["--replay-qx", var replayRoot, .. var options])
{
    await GameReplay.Run(Path.GetFullPath(replayRoot), options);
    return;
}

if (args is ["--control-fixture"])
{
    await ControlFixture.Run();
    return;
}

if (args is ["--focus-preview"])
{
    await PreviewTests.Run();
    return;
}

if (args is ["--code-preview", var codeEvidence])
{
    await PreviewTests.Run(Path.GetFullPath(codeEvidence));
    return;
}

if (args is ["--viewer", var nodeScript])
{
    await ViewerSmoke.Run(Path.GetFullPath(nodeScript));
    return;
}

if (args is ["--game-location"])
{
    var found=Workspace.Game(new Settings());
    Console.WriteLine(JsonSerializer.Serialize(new{detected=File.Exists(found),file=Path.GetFileName(found),
        library=found?.Contains("TapTap",StringComparison.OrdinalIgnoreCase)==true?"TapTap":"registered"}));
    return;
}
if (args is ["--game-evidence", var cageRoot])
{
    await AutomationEvidence.Run(cageRoot);
    return;
}

if (args is ["--pipe-deadline"])
{
    await AutomationEvidence.CheckPipeDeadline();
    return;
}

var checks = new List<string>();
void Check(bool result, string name)
{
    if (!result) throw new Exception("FAIL " + name);
    checks.Add(name);
}
void Reject(Action action, string code, string name)
{
    try { action(); }
    catch (CageException error) when (error.Code == code) { checks.Add(name); return; }
    throw new Exception("FAIL " + name);
}

Check(PreviewLayout.Fit(1960, 1268, 1600, 900, true) == (1960, 1102), "reported white-bar viewport fits source ratio");
Check(PreviewLayout.Fit(1960, 1268, 1600, 900, false) == (1600, 900), "older RDP clients use a native-size matte");
Check(PreviewLayout.Fit(800, 720, 1600, 900, true) == (800, 450), "preview downscales without cropping");
Check(PreviewLayout.Fit(0, 0, 1600, 900, true) == (0, 0), "minimized preview has no native surface bounds");
Check(WindowSizing.Choose(2560, 1440, 192, 1160, 730, false) == (1024, 576),
    "200 percent scaling uses logical monitor work area");
Check(WindowSizing.Choose(1920, 1040, 96, 1160, 730, false) == (1160, 730),
    "larger logical work area caps initial window without maximizing");
Check(WindowSizing.Choose(1280, 680, 144, 940, 650, true).Height < 430, "dialogs fit small high-DPI work areas");
Reject(() => Sessions.Logoff(Sessions.Current), "CG114", "current desktop session refuses logoff");
Reject(() => Sessions.Logoff(unchecked((int)Sessions.Console)), "CG114", "console session refuses logoff");
Check(!Sessions.InUse(0), "invalid session is never reported in use");
Check(AppearanceMode.Resolve(new Settings(), false) == AppearanceMode.Light && AppearanceMode.Resolve(new Settings(), true) == AppearanceMode.Light,
    "appearance defaults to light for main and clone");
Check(AppearanceMode.Resolve(new Settings { Appearance = AppearanceMode.Dark }, true) == AppearanceMode.Dark,
    "clone follows main appearance by default");
Check(AppearanceMode.Resolve(new Settings { Appearance = AppearanceMode.Dark, FollowMainAppearance = false,
    WorkerAppearance = AppearanceMode.Light }, true) == AppearanceMode.Light,
    "clone can keep a separate appearance when following is disabled");
var themeSettings = new Settings { Appearance = AppearanceMode.Dark, FollowMainAppearance = false, WorkerAppearance = AppearanceMode.Dark };
var themeRoundTrip = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(themeSettings, Store.Json), Store.Json)!;
Check(themeRoundTrip.Appearance == AppearanceMode.Dark && !themeRoundTrip.FollowMainAppearance &&
      themeRoundTrip.WorkerAppearance == AppearanceMode.Dark, "appearance settings persist round trip");
Reject(() => (new Settings { Appearance = "midnight" }).Validate(), "CG401", "appearance rejects unknown theme names");
Check(new Settings().FollowMainAppearance, "new settings follow main appearance by default");
Check(!new Settings().AutoMinimizeOnOperation, "auto-minimize is off by default");
var autoMinimizeSettings = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(new Settings { AutoMinimizeOnOperation = true }, Store.Json), Store.Json)!;
Check(autoMinimizeSettings.AutoMinimizeOnOperation, "auto-minimize setting persists round trip");
var previewArgs = JsonSerializer.SerializeToElement(new { }, Store.Wire);
Check(AutomationJournal.PreviewWorthy("cage_input", previewArgs) &&
      !AutomationJournal.PreviewWorthy("cage_screenshot", previewArgs) &&
      AutomationJournal.PreviewWorthy("cage_ui", JsonSerializer.SerializeToElement(new { action = "toggle" }, Store.Wire)) &&
      !AutomationJournal.PreviewWorthy("cage_ui", JsonSerializer.SerializeToElement(new { action = "observe" }, Store.Wire)),
    "auto-minimize signal is limited to mutating operations");

Check(McpCatalog.Entries.Length == 84 && McpCatalog.Entries.Select(e => e.Name).Distinct().Count() == 84 &&
      McpCatalog.Entries.All(e => e.Purpose.Length > 0 && e.Title.Length > 0), "MCP tool catalog: 84 canonical entries with titles/purposes");
await GestureTests.Run(Check, Reject);
await ControlTests.Run(Check, Reject);
await StudioTests.Run(Check, Reject);
SimulatorTests.Run(Check, Reject);
FitChecks.Run(Check, Reject);
await StudioFeatureTests.Run(Check, Reject);
ReleaseUpdateTests.Run(Check);
await UpdateChecks.EditorPreloadChecks(Check);
ModernChecks.Run(Check);
StudioBridgeChecks.Core(Check);
await GameLaunchTests.Run(Check, Reject);
var sessionSnapshot = JsonSerializer.SerializeToElement(new { active=true, lease=new {worker="a"}, pending=new[]{new {worker="b"}}, actors=new[]{new {id="c"}} });
Check(CodeDeskPage.LeaseStatus(sessionSnapshot,"a")=="持有中" && CodeDeskPage.LeaseStatus(sessionSnapshot,"b")=="排队中" &&
      CodeDeskPage.LeaseStatus(sessionSnapshot,"c")=="在线" && CodeDeskPage.LeaseStatus(sessionSnapshot,"d")=="离线" &&
      CodeDeskPage.LeaseStatus(default,"d")=="未连接", "one collaboration lease snapshot drives session labels");
Check(McpCatalog.ResolveAlias("ugc_assets") == "cage_ugc_assets" && McpCatalog.ResolveAlias("ugc_inspect") == "cage_ugc_inspect",
    "legacy UGC tool names resolve to canonical cage_ugc_* names");
var toolCatalogResult = await Mcp.Call(JsonSerializer.SerializeToElement(new { name = "cage_tool_catalog", arguments = new { } }, Store.Wire),
    new Settings(), false, null, CancellationToken.None);
Check(toolCatalogResult.Text.Contains("cage_genshin_open") && toolCatalogResult.Text.Contains("cage_miliastra_open") &&
      toolCatalogResult.Text.Contains("cage_desktop_watch") && toolCatalogResult.Text.Contains("\"count\":84"),
    "cage_tool_catalog exposes all 83 tools with usage");

// Clone sound remains memory-only and frame offsets remain exact across chunked reads.
Check(!new Settings().AudioMonitor && !new Settings().Audio, "audio off before local consent");
Check(McpCatalog.Entries.Count(t => CloneAudio.IsTool(t.Name)) == 6, "all clone audio tools registered");
var tone = Enumerable.Range(0,9600).Select(i=>(short)(Math.Sin(i*823*2*Math.PI/48000)*9000)).ToArray();
Check(CloneAudio.TonePresent(tone) && !CloneAudio.TonePresent(new short[4800]) &&
    !CloneAudio.TonePresent(Enumerable.Range(0,9600).Select(i=>(short)(Math.Sin(i*440*2*Math.PI/48000)*9000)).ToArray()),
    "self-test distinguishes calibration signal from other sounds");
var wave = CloneAudio.Wave(tone);
Check(wave.AsSpan(0,4).SequenceEqual("RIFF"u8) && wave.AsSpan(8,4).SequenceEqual("WAVE"u8) &&
    BitConverter.ToInt32(wave,4)==wave.Length-8 && BitConverter.ToInt32(wave,24)==48000 &&
    BitConverter.ToInt32(wave,40)==tone.Length*2 && wave.Length==tone.Length*2+44, "WAV header is PCM 48 kHz mono");
var track = new CloneAudio.Samples(200);
track.Write(tone,9600,0);
var piece = track.Slice(4800,9600,true,false,false,null,"test");
Check(Convert.FromBase64String(piece.Audio!).AsSpan(44).SequenceEqual(wave.AsSpan(44+9600)) &&
    piece.Text.Contains("\"next\":9600") && !piece.Text.Contains("UklGR"), "WAV chunk boundaries and exact next offset");
Check(track.Slice(0,4800,false,false,false,null,null).Audio==null,"metrics-only does not carry audio");
Reject(()=>track.Write(tone,1,0),"CG113","sample capacity enforced");
Reject(()=>track.Slice(-1,20,true,false,false,null,null),"CG113","negative offset rejected");
track.Clear();
Check(track.Count==0 && track.Slice(0,48,true,false,false,null,null).Audio==null,"audio stop clears captured material");
track.Write(new short[]{ short.MinValue,short.MaxValue },2,1);
Check(track.Slice(0,10,false,true,false,1,"test").Text.Contains("\"peak\":32768"),"full-scale signed PCM");
track.Clear();
track.Write(new short[]{-1,0,1,0},4,0);
Check(track.Slice(0,4,false,true,false,1,"test").Text.Contains("\"silent\""),"one-bit conversion noise is silent");
track.Clear();
Check(track.Slice(0,4,false,false,false,1,"test").Text.Contains("\"noPackets\""),"no packets is not silence");
var invalidDuration=JsonSerializer.SerializeToElement(new { durationMs=-3, pid="1" });
Reject(()=>CloneAudio.Number(invalidDuration,"durationMs",500,100,10000),"CG113","no unlimited duration");
Reject(()=>CloneAudio.Number(invalidDuration,"pid",0,1,int.MaxValue),"CG113","malformed pid cannot widen target");
var audioReply = JsonSerializer.Deserialize<ToolResult>(JsonSerializer.Serialize(piece,Store.Wire),Store.Wire);
Check(audioReply?.Audio==piece.Audio && audioReply?.Image==null && audioReply?.Succeeded==true, "typed audio survives wire");

Check(DesktopProtection.Recheck.Value == null && !CloneAudio.Listening,"no implicit audio collection");
if (Sessions.Current == Sessions.Console)
    Reject(()=>CloneAudio.Run("cage_audio_status",default,"test",0,default).GetAwaiter().GetResult(),"CG101","console audio is never selected");
var clock = new ManualClock();
var policy = new TeamOptions(true, false, TeamOptions.Token(),
    new() { ["worker_a"] = TeamOptions.Token(), ["worker_b"] = TeamOptions.Token() }, Guid.NewGuid().ToString("N"));
var captain = CageActor.Configured(TeamOptions.Leader, "coordinator", policy.Key);
var a = CageActor.Configured("worker_a", "worker", policy.Workers["worker_a"]);
var b = CageActor.Configured("worker_b", "worker", policy.Workers["worker_b"]);
var room = new TeamCoordinator(clock);
JsonElement Args(object value) => JsonSerializer.SerializeToElement(value, Store.Wire);
JsonElement Model(object value) => JsonSerializer.SerializeToElement(value, Store.Wire);
var initialPixels = new int[120 * 80];
var alteredPixels = new int[120 * 80];
for (int y = 12; y < 25; y++)
for (int x = 12; x < 25; x++) alteredPixels[y * 120 + x] = 0xA45E43;
Check(DesktopFrames.Different(initialPixels, alteredPixels, 120, 80) &&
      DesktopFrames.Different(initialPixels, alteredPixels, 120, 80, new Point(18, 18)) &&
      !DesktopFrames.Different(initialPixels, alteredPixels, 120, 80, new Point(100, 60)),
    "desktop frames detect changed windows and reject clicks on changed target pixels");
Check(!DesktopFrames.Different(initialPixels, initialPixels, 120, 80), "stable frames can skip another image");
Check(SessionPipe.ExecutionSeconds(Args(new { name = "cage_desktop_watch" })) >= 22, "desktop observation has time to return its final frame");
Check(SessionPipe.ExecutionSeconds(Args(new { name = "cage_workflow_run" })) == 120 &&
      SessionPipe.ExecutionSeconds(Args(new { name = "cage_wait_page" })) == 65,
    "client/server budgets cover long composite operations and canonical aliases");
Check(!ToolResult.From(new { ok = false }).Succeeded && !ToolResult.From(new { reached = false }).Succeeded,
    "failed workflow and timed-out UI conditions cannot advance replay");
Reject(() => Flows.ValidateSteps(Args(new object[] { new { action = "focus" }, new { action = "click", point = new[] { 0.1, 1.5 } } }), true),
    "CG351", "flow rejects coordinates outside the window before dispatch");
Reject(() => Flows.ValidateSteps(Args(new object[] { new { action = "focus" }, new { action = "key", value = "Enter" } }), false),
    "CG309", "flow validates keyboard permission before executing an earlier step");
Check(WindowCapture.MapPoint(new Rectangle(-120, 20, 100, 50), 1, 1) == new Point(-21, 69),
    "coordinates at the normalized right and bottom edges stay inside the target");
var ocrTarget = Args(new
{
    frame = new { x = 50, y = 40, sourceWidth = 400, sourceHeight = 200, width = 200, height = 100 },
    recognition = new { words = new[] { new { text = "我的", line = 1, x = 10, y = 10, width = 20, height = 10 },
        new { text = "奇域", line = 1, x = 32, y = 10, width = 20, height = 10 } } }
});
Check(OcrTargets.Unique(ocrTarget, "我的奇域") is { X: 112, Y: 70 } && OcrTargets.Unique(ocrTarget, "我的奇域编辑器") is null,
    "OCR joins adjacent words and never clicks a partial target");
Check(Anchors.Best([new("failing", .98, .99, false), new("valid", .95, .93, true)])?.Name == "valid",
    "an above-threshold page beats a candidate that missed its own threshold");
{
    var journalSettings = new Settings();
    _ = await AutomationJournal.Record(Args(new { action = "start", name = "selftest-record" }), journalSettings, CancellationToken.None);
    var recordStatus = await Mcp.Call(Args(new { name = "cage_status", arguments = new { } }), journalSettings, false, null, CancellationToken.None);
    Check(recordStatus.Text.Contains("inputAllowed"), "recorded mcp call succeeds");
    var stopped = await AutomationJournal.Record(Args(new { action = "stop", name = "selftest-record", overwrite = true }), journalSettings, CancellationToken.None);
    Check(stopped.Text.Contains("\"recorded\":true"), "recording saves a learned script");
    var learnedList = await AutomationJournal.Script(Args(new { action = "list" }), journalSettings, false, null, CancellationToken.None);
    Check(learnedList.Text.Contains("selftest-record"), "learned script is listed");
    var replay = await AutomationJournal.Script(Args(new { action = "run", name = "selftest-record" }), journalSettings, false, null, CancellationToken.None);
    Check(replay.Text.Contains("\"ok\":true"), "learned script replays successfully");
    _ = await AutomationJournal.Record(Args(new { action = "delete", name = "selftest-record" }), journalSettings, CancellationToken.None);
}
Reject(() => room.Authorize(policy, CageActor.Local, false, false), "CG802", "multi mode rejects uncredentialed single actor");
Reject(() => room.Authorize(policy, a, true, false), "CG803", "worker cannot operate before coordinator connects");
_ = room.Execute(policy, captain, Args(new { action = "status" }));
var pending = Model(room.Execute(policy, a, Args(new { action = "request", reason = "确认视觉结果", seconds = 20 })));
var request = pending.GetProperty("request").GetProperty("id").GetString();
_ = room.Execute(policy, captain, Args(new { action = "grant", request }));
room.Authorize(policy, a, true, false);
Reject(() => room.Authorize(policy, b, true, false), "CG804", "another AI cannot use allocated desktop");
Reject(() => room.Authorize(policy, captain, true, false), "CG804", "coordinator honors worker lease");
_ = room.Execute(policy, a, Args(new { action = "release" }));
room.Authorize(policy, captain, true, false);
clock.Advance(TimeSpan.FromSeconds(16));
Reject(() => room.Authorize(policy, b, true, false), "CG803", "coordinator absence revokes desktop access");
room.SetConnected(false);
var offline = Model(room.Execute(policy, a, Args(new { action = "status" })));
Check(!offline.GetProperty("active").GetBoolean(), "disconnect clears collaboration presence");
var longRule = new LeaseRule("scene", 8, 420, 600, 1800);
policy = policy with { Rules = [longRule], Revision = Guid.NewGuid().ToString("N") };
room.SetConnected(true);
_ = room.Execute(policy, captain, Args(new { action = "status" }));
_ = room.Execute(policy, a, Args(new { action = "request", reason = "普通操作" }));
var queued = Model(room.Execute(policy, b, Args(new { action = "request", rule = "scene", priority = 9,
    reason = "场景联测", seconds = 800 })));
var prioritized = queued.GetProperty("state").GetProperty("pending")[0];
Check(prioritized.GetProperty("worker").GetString() == b.Id &&
    prioritized.GetProperty("priority").GetInt32() == 8 && prioritized.GetProperty("seconds").GetInt32() == 600,
    "custom priority orders pending tasks and clamps long duration");
var granted = Model(room.Execute(policy, captain, Args(new { action = "grant",
    request = prioritized.GetProperty("id").GetString(), seconds = 540 }))).GetProperty("lease");
Check(granted.GetProperty("until").GetDateTimeOffset() == clock.GetUtcNow().AddMinutes(9) &&
    granted.GetProperty("maximum").GetDateTimeOffset() == clock.GetUtcNow().AddMinutes(30),
    "custom grant and cumulative long lease limits match rule");

using (var frame = new MemoryStream())
{
    var packet = new DeskRequest(DeskProtocol.Version, Guid.NewGuid().ToString("N"), a, BuiltInAssistant.Tool("cage_status"));
    await DeskProtocol.Write(frame, packet, DeskProtocol.RequestLimit, CancellationToken.None);
    frame.Position = 0;
    var read = await DeskProtocol.Read<DeskRequest>(frame, DeskProtocol.RequestLimit, CancellationToken.None);
    Check(read.Id == packet.Id && read.Actor.Id == a.Id, "original framed protocol preserves request and actor");
}
Check(BuiltInAssistant.Plan("检查会话然后查找 UGC").Select(step => step.Tool).SequenceEqual(["cage_status", "cage_ugc_assets"]),
    "built-in assistant uses typed tool plans");
Reject(() => BuiltInAssistant.Plan("不要打开浏览器"), "CG825", "ambiguous or negated plans do not execute");
string document = "test-" + Guid.NewGuid().ToString("N")[..12];
_ = SharedWork.Run(a, Args(new { action = "write", key = document, revision = 0, text = "round trip" }));
Reject(() => SharedWork.Run(b, Args(new { action = "write", key = document, revision = 0, text = "stale" })),
    "CG821", "shared document rejects stale writer revision");
var post = Model(SharedWork.Run(a, Args(new { action = "post", to = b.Id, kind = "handoff", text = "ready" })));
var bulletin = Model(SharedWork.Run(b, Args(new { action = "poll", after = post.GetProperty("sequence").GetInt64() - 1 })));
Check(bulletin.GetProperty("messages")[0].GetProperty("kind").GetString() == "handoff", "directed shared handoff reaches worker");
Check(StartupGuard.Matches("QuarkUpdaterTaskUser1.0", "QuarkUpdaterTaskUser*") &&
    !StartupGuard.Matches("Explorer", "QuarkUpdaterTaskUser*"), "startup rules have bounded prefix matching");
string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
Check(InputMethodGuard.IsSogou("SogouImeBroker", Path.Combine(windows, @"SysWOW64\IME\SogouPY\SogouImeBroker.exe")) &&
    InputMethodGuard.IsSogou("SGTool", null) && InputMethodGuard.IsSogou("SOGOUSmartAssistant", null) &&
    InputMethodGuard.IsSogou("unknown", Path.Combine(programs, @"SogouInput\16.10.0.6125\SogouCloud.exe")) &&
    !InputMethodGuard.IsSogou("TextInputHost", Path.Combine(windows, @"System32\TextInputHost.exe")) &&
    !InputMethodGuard.IsSogou("ctfmon", Path.Combine(windows, @"System32\ctfmon.exe")) && !InputMethodGuard.IsSogou("msedge", null),
    "input method guard targets only Sogou components");
Check(InputMethodGuard.InScope(3, 3) && !InputMethodGuard.InScope(3, 1) && !InputMethodGuard.InScope((int)Sessions.Console, (int)Sessions.Console),
    "input method guard is limited to its own work session");
if (args is ["--minimal"])
{
    Console.WriteLine(JsonSerializer.Serialize(new { checks, count = checks.Count }, Store.Json));
    return;
}

var settings = new Settings { SampleSeconds = 5, BrowserProxy = "http://127.0.0.1:7890", OcrLanguage = "en-US" };
Store.Save(settings);
Store.Save(settings with { SampleSeconds = 7 });
Check(Store.Load().Settings.SampleSeconds == 7, "settings atomic save");
File.WriteAllText(Store.SettingsPath, "invalid");
Check(Store.Load().Problem is not null && Store.RepairSettings().SampleSeconds == 5, "settings corruption recovery");
Store.Save(settings);
Check(Directory.EnumerateFiles(Store.Root, "settings.json.invalid-*").Any(), "invalid settings preserved");
Reject(() => (settings with { BrowserProxy = "http://user:pass@localhost:123" }).Validate(), "CG401", "proxy rejects credentials");
Check(NetworkTools.ValidInterface(@"\Device\NPF_{1914111F-1111-1111-1111-111111111111}"), "Npcap explicit adapter validation");
Reject(() => (settings with { CaptureInterface = "1" }).Validate(), "CG401", "capture adapter refuses implicit device");
string directory = Workspace.Projects(settings);
string asset = Path.Combine(directory, "cage-test.json");
File.WriteAllText(asset, """{"level":"training","objects":[]}""");
Check(JsonSerializer.Serialize(Workspace.ListAssets(settings)).Contains("cage-test.json"), "UGC inventory");
Check(JsonSerializer.Serialize(Workspace.InspectAsset(settings, "cage-test.json")).Contains("objects"), "UGC JSON asset inspection");
Reject(() => Workspace.InspectAsset(settings, "../settings.json"), "CG208", "UGC project traversal blocked");
var first = await Exchange.Copy(asset, Exchange.Box(true), CancellationToken.None);
var next = await Exchange.Copy(asset, Exchange.Box(true), CancellationToken.None);
Check(JsonSerializer.Serialize(first) != JsonSerializer.Serialize(next), "exchange preserves same-name files");
Check(JsonSerializer.Serialize(await Exchange.ForMcp(settings, "receive", "cage-test.json", CancellationToken.None))
    .Contains("cage-test-"), "MCP file reception commits duplicate as new copy");
Reject(() => Exchange.FileIn(Exchange.Box(true), @"..\settings.json"), "CG601", "exchange path traversal blocked");

Directory.CreateDirectory(NetworkTools.Folder);
string pcap = Path.Combine(NetworkTools.Folder, "fixture.pcap");
using (var file = new BinaryWriter(File.Create(pcap)))
{
    file.Write(0xA1B2C3D4u);
    file.Write((ushort)2); file.Write((ushort)4);
    file.Write(0u); file.Write(0u); file.Write(256u); file.Write(1u);
    file.Write(1u); file.Write(0u); file.Write(16u); file.Write(64u);
    file.Write(new byte[16]);
}
Check(JsonSerializer.Serialize(PacketSummary.Read(pcap, CancellationToken.None)).Contains("\"packets\":1"), "PCAP native summary");
string pcapng = Path.Combine(NetworkTools.Folder, "fixture.pcapng");
using (var file = new BinaryWriter(File.Create(pcapng)))
{
    file.Write(0x0A0D0D0Au); file.Write(28u); file.Write(0x1A2B3C4Du);
    file.Write((ushort)1); file.Write((ushort)0); file.Write(-1L); file.Write(28u);
    file.Write(1u); file.Write(20u); file.Write(1u); file.Write(256u); file.Write(20u);
    file.Write(6u); file.Write(48u); file.Write(0u); file.Write(0u); file.Write(1u);
    file.Write(16u); file.Write(64u); file.Write(new byte[16]); file.Write(48u);
}
Check(JsonSerializer.Serialize(PacketSummary.Read(pcapng, CancellationToken.None)).Contains("\"capturedBytes\":16"), "PCAPNG native summary");
Check(JsonSerializer.Serialize(await NetworkTools.Analyze(settings, pcap, "", CancellationToken.None)).Contains("\"packets\":1"),
    "packet analysis entry point");
Check(JsonSerializer.Serialize(NetworkTools.Snapshot(), Store.Wire).Contains("\"adapters\""), "session network snapshot");
Check(JsonSerializer.Serialize(RuntimeInventory.Read(settings)).Contains("vcruntime140"), "runtime inventory");

if (Sessions.Current == Sessions.Console)
{
    Reject(Sessions.RequireInteractive, "CG101", "console desktop input blocked");
    Reject(() => Workspace.Launch(settings, "notepad"), "CG101", "console desktop launch blocked");
}
var perf = new Performance();
_ = perf.Read(Sessions.Current, 80);
await Task.Delay(100);
Check(perf.Read(Sessions.Current, 80).Cpu is >= 0 and <= 100, "session CPU delta sampling");

string embeddedNotice = UsageNotice.LoadText(Path.Combine(Path.GetTempPath(), "cage-nonexistent-notice-dir-" + Guid.NewGuid().ToString("N")));
Check(embeddedNotice.Contains("使用风险与免责声明", StringComparison.Ordinal) &&
      embeddedNotice.Contains("账号与平台规则", StringComparison.Ordinal),
    "usage notice loads from embedded g.resources");
string defaultNotice = UsageNotice.LoadText();
Check(defaultNotice.Contains("使用风险与免责声明", StringComparison.Ordinal) &&
      defaultNotice.Trim().Length == embeddedNotice.Trim().Length,
    "usage notice default loader returns full notice text");

string image = Path.Combine(Store.Root, "ocr-fixture.jpg");
using (var canvas = new Bitmap(800, 220, PixelFormat.Format24bppRgb))
{
    using var graphics = Graphics.FromImage(canvas);
    graphics.Clear(Color.White);
    using var font = new Font("Arial", 54, FontStyle.Bold);
    graphics.DrawString("Cage 2026", font, Brushes.Black, new PointF(35, 40));
    canvas.Save(image, ImageFormat.Jpeg);
}
var ocr = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "CageUGC.Ocr.exe"))
{
    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    CreateNoWindow = true
};
foreach (string arg in new[] { image, "en-US" })
    ocr.ArgumentList.Add(arg);
using var recognizer = Process.Start(ocr)!;
var output = recognizer.StandardOutput.ReadToEndAsync();
var error = recognizer.StandardError.ReadToEndAsync();
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
try { await recognizer.WaitForExitAsync(stop.Token); }
catch (OperationCanceledException) { recognizer.Kill(); }
string recognized = (await output).Trim();
string ocrProblem = (await error).Trim();
if (recognizer.ExitCode == 0)
{
    Check(recognized.Contains("Cage 2026", StringComparison.OrdinalIgnoreCase), "Windows OCR fixture");
    string jpeg = Convert.ToBase64String(await File.ReadAllBytesAsync(image));
    for (int i = 0; i < 2; i++)
    {
        var result = await OcrWorker.Read(jpeg, "en-US", stop.Token);
        Check(result.GetProperty("text").GetString()!.Contains("Cage 2026", StringComparison.OrdinalIgnoreCase),
            $"memory OCR fixture {i + 1}");
    }
}
Console.WriteLine(JsonSerializer.Serialize(new { checks, count = checks.Count, ocrExit = recognizer.ExitCode,
    recognized, ocrProblem }, Store.Json));

internal sealed class ManualClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.Parse("2026-12-22T12:00:00Z");
    public override DateTimeOffset GetUtcNow() => now;
    internal void Advance(TimeSpan interval) => now += interval;
}
