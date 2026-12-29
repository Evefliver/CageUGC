using System.IO;
using System.Text.Json;
using CageUGC;

internal static class GameLaunchTests
{
    internal static async Task Run(Action<bool, string> check, Action<Action,string,string> reject)
    {
        // Only fixture files, never start a game or connect to another session.
        var root = Path.Combine(Store.Root, "launch-fixtures", "游戏目录", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string FileAt(string folder, string name)
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name);
            File.WriteAllText(path, "fixture");
            return path;
        }
        string Install(string folder, string name)
        {
            FileAt(Path.Combine(folder,name+"_Data"),"globalgamemanagers");
            return FileAt(folder,name+".exe");
        }
        string launcher = FileAt(root, "launcher.exe");
        string cn = Install(Path.Combine(root,"games","Genshin Impact Game"),"YuanShen");
        string intl = Install(Path.Combine(root,"international"),"GenshinImpact");
        GameLocation Resolve(string path) => GameLocation.Resolve(path, () => [root]);
        var old = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(new { game=launcher }),Store.Json)!;
        var plan = Resolve(old.Game);
        check(plan.Source == "nearby" && plan.Game == cn && plan.Launcher == launcher && old.Game == launcher,
            "1.1 launcher path suggests the adjacent player without overwriting preferences");
        reject(() => GameLaunch.Select(plan,null),"CG210","old launcher blocked before any unconfirmed start");
        check(GameLaunch.Select(plan,"detected")==cn && GameLaunch.Select(plan,"launcher")==launcher,
            "launcher and game require distinct choices");
        check(Resolve("").Game==cn && Resolve("").Warning==null,"empty setting auto locates the game");
        reject(()=>GameLaunch.Select(Resolve(intl),"launcher"),"CG210","stale launcher choice never switches targets silently");
        check(Resolve(intl).Game==intl && Resolve(intl).Warning==null,"explicit international install takes precedence");
        check(Resolve(Path.Combine(root,"missing","launcher.exe")) is { Game:not null, Warning:not null, Launcher:null, Source:"registry" },
            "stale launcher repaired from installation record with warning");
        check(Resolve(Path.Combine(root,"moved","YuanShen.exe")).Game==cn,"moved game recovers");
        check(Resolve(FileAt(root,"unknown.exe")).Launcher==null,"unrelated executable never used as launcher");
        var incomplete=FileAt(Path.Combine(root,"partial"),"YuanShen.exe");
        check(!GameLocation.Valid(incomplete) && Resolve(incomplete).Warning!=null,"missing game data rejected");
        var ambiguous=GameLocation.Resolve("",()=>[root,Path.GetDirectoryName(intl)!]);
        check(ambiguous.Game==null && ambiguous.Source=="multiple","two valid installations require a choice");
        var empty=GameLocation.Resolve("",()=>[]);
        reject(()=>GameLaunch.Select(empty,null),"CG202","missing install gives actionable error");
        var only=GameLocation.Resolve(FileAt(Path.Combine(root,"launcher-only"),"HYP.exe"),()=>[]);
        check(only.Game==null && only.Launcher!=null,"launcher alone is never a confirmed game");
        reject(()=>GameLaunch.Select(only,"detected"),"CG210","no fallback to launching the launcher as a game");
        check(Resolve("\0bad").Warning!=null,"invalid path does not break diagnostics");
        check(Resolve(Path.Combine(root,"missing.lnk")).Warning!=null,"broken shortcut warned");
        string MakeShortcut(string title, string path)
        {
            string shortcut = Path.Combine(root, title + ".lnk");
            var link = new GameLocation.ShellLink();
            try
            {
                var info = (GameLocation.IShellLinkW)link;
                info.SetPath(path);
                info.SetArguments("--game=hk4e_cn");
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(shortcut, true);
                return shortcut;
            }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(link); }
        }
        var lnk = Resolve(MakeShortcut("原神", launcher));
        check(lnk.Game==cn && lnk.Launcher==launcher && lnk.Warning!=null,"desktop shortcut to launcher suggests actual game");
        var direct = Resolve(MakeShortcut("游戏主程序", intl));
        check(direct.Game==intl && direct.Source=="shortcut","direct desktop shortcut resolves to game");
        check(Resolve(FileAt(root,"损坏.lnk")).Warning!=null, "invalid shortcut is never executed");

        check(!GameLaunch.IsGameWindow("launcher","原神","UnityWndClass") &&
              !GameLaunch.IsGameWindow("YuanShen","原神","#32770") &&
              GameLaunch.IsGameWindow("GenshinImpact","Genshin Impact","UnityWndClass"),
              "reject launcher and error dialogs, accept game window");
        var none=new GameLaunch.Observation(null,null);
        var starting=new GameLaunch.Observation(42,null);
        var visible=new GameLaunch.Observation(42,"ABC");
        async Task<GameLaunch.Outcome> Poll(Func<int,GameLaunch.Observation> probe, bool viaLauncher=false)
        {
            int clock=0;
            return await GameLaunch.WaitForWindow(()=>probe(clock),viaLauncher,()=>TimeSpan.FromMilliseconds(clock),
                _=>{clock+=300;return Task.CompletedTask;},default);
        }
        var ready=await Poll(t=>t<1800?starting:visible);
        check(ready.Ok && ready.State.Pid==42 && ready.State.Window=="ABC" && ready.Code=="CG211","confirmed game returns window and pid");
        check((await Poll(t=>t<300?visible:none)).Code=="CG212","brief splash followed by exit fails");
        check((await Poll(_=>starting)).Code=="CG213","running without a window does not pass");
        check((await Poll(_=>none,true)).Code=="CG215","launcher process alone is not success");
        check((await Poll(t=>t<8000?none:visible,true)).Ok,"slow launcher handoff verified");
        check((await Poll(t=>new(42,(t%600).ToString()))).Code=="CG213","changing handles never count as stable");
        try { await Poll(_=>new(null,null,true)); throw new Exception("expected cross-session refusal"); }
        catch(CageException e) {check(e.Code=="CG203","foreign session cannot satisfy verification");}
        try {await GameLaunch.WaitForWindow(()=>visible,false,()=>TimeSpan.Zero,_=>Task.CompletedTask,new(true));throw new Exception("cancel ignored");}
        catch(OperationCanceledException){check(true,"cancellation stops verification");}
        var call=JsonSerializer.SerializeToElement(new{name="cage_launch",arguments=new{app="game"}});
        check(SessionPipe.ExecutionSeconds(call)>GameLaunch.TimeoutSeconds,"MCP deadline includes game window verification");
    }
}
