using System.Diagnostics;
using System.Text.Json;
using CageUGC;

internal static class GameGuardChecks
{
    // No viewer, window, ActiveX, media capture or child session is started here.
    public static async Task Run()
    {
        List<string> passed = [];
        void Check(bool test,string name)
        {
            if(!test)throw new Exception("FAIL "+name);
            passed.Add(name);
        }
        void Reject(Action action,string name)
        {
            try { action(); }
            catch(CageException e) when(e.Code=="CG504"){passed.Add(name);return;}
            throw new Exception("FAIL "+name);
        }
        var old=JsonSerializer.Deserialize<MediaSettings>("""{"priority":"ai","allow":true}""",Store.Wire)!;
        Check(old.ProtectGames && old.Allow && old.Priority=="ai","migration keeps old values and enables guard");
        Check(GameGuard.Names(old.GameProcesses).Contains("htgame"),"default process includes affected game");
        var names=GameGuard.Names("One.exe， ONE;two.EXE, Game With Space");
        Check(names.Count==3 && names.Contains("two") && names.Contains("game with space"),"normalize exact names");
        Check(GameGuard.Listed([(2,"Other"),(1,"ONE")],1,names),"background game on console");
        Check(!GameGuard.Listed([(2,"one"),(1,"oneHelper")],1,names),"ignore clone and partial matches");
        bool invalid=false;
        try{GameGuard.Names(@"bad\path.exe");}catch(ArgumentException){invalid=true;}
        Check(invalid,"paths rejected");
        Check(GameGuard.Decide(true,false,3)==GameState.Fullscreen,"D3D fullscreen");
        Check(GameGuard.Decide(true,false,2)==GameState.Clear,"busy shell is not a game");
        Check(GameGuard.Decide(false,true,3)==GameState.Disabled,"local opt out");
        Reject(()=>GameGuard.RequireClear(GameGuard.Decide(true,false,null)),"unknown fail closed");
        Reject(()=>GameGuard.RequireClear(GameGuard.Decide(true,true,5)),"listed game blocked");
        Reject(()=>GameGuard.RequireClear(GameState.Fullscreen),"fullscreen blocked");
        GameGuard.RequireClear(GameState.Disabled);
        GameGuard.RequireClear(GameState.Clear);
        var delay=new GameGuard.ReleaseDelay();
        Check(delay.Update(GameState.Listed,1000)==GameState.Listed,"immediate onset");
        Check(delay.Update(GameState.Clear,5999)==GameState.Listed,"task switch hold");
        Check(delay.Update(GameState.Clear,6000)==GameState.Clear,"delayed recovery");
        Check(new[]{"connect","migrate","workspace"}.All(GameGuard.IsStart),"MCP starts covered");
        Check(!new[]{"disconnect","status","watch","control"}.Any(GameGuard.IsStart),"safe controls remain available");
        Check(!GameGuard.SilentAudio(true,true,true,false),"no redirected audio just for idle permission");
        Check(GameGuard.SilentAudio(true,true,false,true),"explicit retention works");
        Check(GameGuard.SilentAudio(false,true,true,false),"normal monitor retained");
        Check(GameGuard.SilentAudio(true,false,true,false),"opt out retains old route");
        Check(GameGuard.LiveRate(60,true,false)==4 && GameGuard.LiveRate(30,true,true)==2,"AI load shedding");
        Check(GameGuard.LiveRate(1,true,true)==1 && GameGuard.LiveRate(60,false,true)==60,"never raise requested rate");
        Check(GameGuard.RemoteRate(60,true,false)==20 && GameGuard.RemoteRate(30,true,true)==10,"stream rate tiers");
        Check(GameGuard.RemoteRate(60,false,true)==60,"normal rate restored");
        Check(GameGuard.StreamCpu(true,false)==15 && GameGuard.StreamCpu(true,true)==8 && GameGuard.StreamCpu(false,true)==0,"encoder CPU tiers");
        using(var job=MediaProcess.NewGroup()){
            Check(MediaProcess.SetCpuLimit(job,15),"empty job 15 percent");
            Check(MediaProcess.SetCpuLimit(job,8),"empty job 8 percent");
            Check(MediaProcess.SetCpuLimit(job,0),"empty job clear cap");
        }
        var pressure=new LoadMonitor.PressureWindow();
        Check(!pressure.Update(95,0,0) && !pressure.Update(20,10,5),"isolated spike ignored");
        Check(!pressure.Update(95,0,0) && pressure.Update(20,90,0),"sustained high");
        Check(pressure.Update(83,0,0),"dead band");
        Check(Enumerable.Range(0,3).All(_=>pressure.Update(0,0,0)) && !pressure.Update(0,0,0),"four samples to restore");
        Check(!pressure.Update(0,0,0,92)&&pressure.Update(0,0,0,94),"system RAM pressure");
        Check(!GameGuard.CanBenchmark(null,false) && !GameGuard.CanBenchmark(false,false) &&
            !GameGuard.CanBenchmark(true,true) && GameGuard.CanBenchmark(true,false),"benchmark fail closed");
        Check(GameGuard.ViewerClear(Guid.NewGuid().ToString("N")) is null,"missing signal");
        Check(Sessions.Current==Sessions.Console,"console-only test");
        var detected=GameGuard.Probe(old);
        using var self=Process.GetCurrentProcess();
        MediaCenter.Config=old with{GameProcesses=self.ProcessName};
        Check(GameGuard.Probe(MediaCenter.Config)==GameState.Listed,"match actual local test process");
        Reject(GameGuard.BeforeConnect,"connection gate before session changes");
        Check(GameGuard.ViewerClear(Store.InstallId)==false,"protection signal published");
        bool denied=false;
        try{
            await MediaCenter.Call("offline",JsonSerializer.SerializeToElement(new{
                action="prepare",kind="video",desktop="clone",durationSeconds=3,quality="hd",source="desktop"}));
        }catch(CageException e) when(e.Code==GameGuard.Code){denied=true;}
        Check(denied && !MediaCenter.Busy,"automatic clone recording denied before probing");
        var status=await MediaCenter.Call("offline",JsonSerializer.SerializeToElement(new{action="status"}));
        Check(status.Succeeded,"recording status still accessible");
        MediaCenter.Config=old with{ProtectGames=false};
        GameGuard.BeforeConnect();
        Check(GameGuard.ViewerClear(Store.InstallId)==false,"disabled protection never authorizes benchmark");
        await LoadMonitor.Sample();
        await Task.Delay(1100);
        await LoadMonitor.Sample();
        var history=LoadMonitor.Snapshot();
        Check(history.Contains("内存") && history.Contains("GPU 3D") && history.Contains(" | "),"passive counter history");
        Console.WriteLine(JsonSerializer.Serialize(new{count=passed.Count,passed,consoleProbe=detected.ToString(),history}));
    }
}
