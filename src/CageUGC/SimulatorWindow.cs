using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace CageUGC;

// One editor and one Lua runtime per workbench. The preview streams that
// WebView, including unsaved state. There is never a second editing client.
internal sealed class SimulatorWindow : IDisposable
{
    private readonly Window shell;
    private readonly WebView2 view=new();
    private readonly TextBlock note=Ui.Info("正在启动模拟器…");
    private readonly TaskCompletionSource loaded=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SimulatorServer server;
    private bool disposed,allowClose,checking;
    private long next;
    private static readonly JsonSerializerOptions Detail=new(JsonSerializerDefaults.Web){MaxDepth=96};
    private const string Adapter="""
        (() => {
          if (location.pathname !== '/editor' || window.top !== window) return;
          const tools = new Map(), inbox = new Map();
          const context = {registerTool(tool, options) {
            if (!tool?.name?.startsWith('qxqy_') || typeof tool.execute !== 'function') return;
            tools.set(tool.name,tool);
            options?.signal?.addEventListener('abort',()=>{if(tools.get(tool.name)===tool) tools.delete(tool.name)},{once:true});
          }};
          Object.defineProperty(document, 'modelContext', {value:context});
          Object.defineProperty(window,'cageStudio',{value:{
            ready:()=>tools.has('qxqy_studio_get')&&tools.has('qxqy_studio_play'),
            spec:name=>{
              const t=tools.get(name);
              return t?{name:t.name, description:t.description, inputSchema:t.inputSchema}:null;
            },
            run:(id,name,data)=>{
              if(!tools.has(name))return false;
              const task={};inbox.set(id,task);
              Promise.resolve().then(()=>tools.get(name).execute(data))
                .then(v=>{task.value={ok:true,result:v}},e=>{task.value={ok:false,message:String(e)}});
              return true;
            },
            poll:(id)=>{const t=inbox.get(id);if(!t?.value)return null;inbox.delete(id);return t.value},
            forget:id=>inbox.delete(id)
          }});
        })();
        """;

    internal static SimulatorWindow? Current {get;private set;}
    internal static bool Running=>Current is {disposed:false};
    internal string WindowId=>new WindowInteropHelper(shell).Handle.ToInt64().ToString("X");
    internal string Version=>server.Version.Label;
    private static CageException Problem(string message)=>new("CG585",message);

    private SimulatorWindow(SimulatorServer server)
    {
        this.server=server;
        shell=Ui.Style(new Window{Title="2D 模拟器 · CageUGC",Width=1420,Height=890,MinWidth=760,MinHeight=500,
            WindowStartupLocation=WindowStartupLocation.CenterScreen},"WindowChrome");
        WindowSizing.Attach(shell);
        var page=new DockPanel{Background=Ui.Brush("Canvas")};
        var header=new DockPanel{Margin=new(14,5,14,5)};
        DockPanel.SetDock(header,Dock.Top);
        var title=new TextBlock{Text="2D 模拟器",FontWeight=FontWeights.SemiBold,Foreground=Ui.Brush("Accent"),
            VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,14,0)};
        var close=new Button{Content="关闭模拟器",Padding=new(12,5,12,5)};
        close.Click+=(_,_)=>shell.Close();
        DockPanel.SetDock(close,Dock.Right);
        note.Margin=new(0,0,8,0);note.VerticalAlignment=VerticalAlignment.Center;
        note.TextTrimming=TextTrimming.CharacterEllipsis;
        header.Children.Add(title);header.Children.Add(close);header.Children.Add(note);
        page.Children.Add(header);page.Children.Add(view);shell.Content=page;
        shell.Closed+=(_,_)=>Dispose();
        shell.Closing+=async (_,e)=>
        {
            if(allowClose||disposed||!loaded.Task.IsCompletedSuccessfully)return;
            e.Cancel=true;
            if(checking)return;
            checking=true;
            try
            {
                await Task.Yield();
                bool dirty=true;
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try{dirty=Dirty(await State(limit.Token));}catch{ /* Treat unknown state as unsaved. */ }
                if(!disposed&&(!dirty||Ui.Confirm(shell,"尚有未保存的内容","关闭会结束当前编辑和试玩。请先保存需要保留的内容。",
                    "放弃并关闭","返回编辑",AlertKind.Warning,destructive:true)))Close();
            }
            finally {checking=false;}
        };
    }

    internal static CoreWebView2CreationProperties Properties(string role)=>new()
    {
        UserDataFolder=Path.Combine(SimulatorPackages.Root,"WebView","S"+Sessions.Current+"-"+role),
        Language="zh-CN",IsInPrivateModeEnabled=true,ProfileName="cage-"+role
    };
    internal static async Task Protect(CoreWebView2 core,string origin)
    {
        core.Settings.AreHostObjectsAllowed=false;
        core.Settings.IsWebMessageEnabled=false;
        core.Settings.AreDevToolsEnabled=false;
        core.Settings.IsPasswordAutosaveEnabled=false;
        core.Settings.IsGeneralAutofillEnabled=false;
        core.Settings.IsStatusBarEnabled=false;
        core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        core.NavigationStarting+=(_,e)=>
        {
            if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri)||uri.GetLeftPart(UriPartial.Authority)!=origin)e.Cancel=true;
        };
        // The upstream editor supports in-page play when popups are blocked.
        // No external browser, extra profile or duplicated editing session.
        core.NewWindowRequested+=(_,e)=>e.Handled=true;
        await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
            try {
              if (!localStorage.getItem("qxqy-ui-theme")) localStorage.setItem("qxqy-ui-theme","{{(Ui.Theme==AppearanceMode.Dark?"dark":"light")}}");
              if (!localStorage.getItem("qxqy-ui-language")) localStorage.setItem("qxqy-ui-language","zh");
            } catch {}
            """);
    }

    internal static async Task<SimulatorWindow> Open(CancellationToken stop)
    {
        if(Current is { } running)
        {
            if(!running.server.Alive)throw Problem("模拟器服务已退出，请关闭窗口后重开。");
            running.Focus();
            await running.loaded.Task.WaitAsync(stop);
            return running;
        }
        var version=SimulatorPackages.Current();
        try{return await OpenVersion(version,stop);}
        catch(CageException e) when(e.Code is "CG581" or "CG585" && !stop.IsCancellationRequested)
        {
            // No user project was sent to the incompatible editor. Never replay an edit.
            if(SimulatorPackages.Recover(version.Id) is not { } previous)throw;
            var restored=await OpenVersion(previous,stop);
            restored.note.Text="新版本未能启动，已恢复至 "+previous.Label+"。自动更新已暂停。";
            return restored;
        }
    }
    private static async Task<SimulatorWindow> OpenVersion(StudioVersion version,CancellationToken stop)
    {
        var server=await SimulatorServer.Start(version,SimulatorPackages.Projects,null,stop);
        SimulatorWindow? win=null;
        try
        {
            win=new(server);Current=win;
            win.view.CreationProperties=Properties("editor");
            win.shell.Show();
            await win.view.EnsureCoreWebView2Async().WaitAsync(stop);
            var core=win.view.CoreWebView2;
            await Protect(core,server.Origin).WaitAsync(stop);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Adapter).WaitAsync(stop);
            var navigation=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationCompleted+=(_,e)=>
            {
                if(e.IsSuccess)navigation.TrySetResult();
                else navigation.TrySetException(Problem("模拟器网页加载失败 · "+e.WebErrorStatus));
            };
            core.ProcessFailed+=(_,_)=>win.note.Text="网页进程已断开，关闭前请检查当前存档。";
            core.Navigate(server.Origin+"/editor");
            await navigation.Task.WaitAsync(TimeSpan.FromSeconds(14),stop);
            var watch=Stopwatch.StartNew();
            while(await core.ExecuteScriptAsync("window.cageStudio?.ready()===true").WaitAsync(stop)!="true")
            {
                if(watch.ElapsedMilliseconds>9000)throw Problem("模拟器没有注册编辑接口，请检查兼容版本或回退。");
                await Task.Delay(100,stop);
            }
            win.loaded.TrySetResult();
            win.note.Text="本地编辑 · "+win.Version+"   保存时使用工程目录内的相对文件名";
            return win;
        }
        catch
        {
            win?.loaded.TrySetCanceled();
            if(win!=null)win.Close();else server.Dispose();
            throw;
        }
    }
    internal async Task StartVisiblePlay(CancellationToken stop)
    {
        // Let the editor commit its own UI state and show its native embedded
        // player. A running preview is left untouched.
        var core=Core();
        const string seen="""!!document.querySelector('iframe[src*="/editor/play"]')""";
        if(await core.ExecuteScriptAsync(seen).WaitAsync(stop)=="true")
        {
            var state=await Invoke("studio_play",new {action="get",args=new {}},stop);
            if(Mcp.Flag(state,"running")==true&&string.IsNullOrWhiteSpace(Mcp.Str(state,"mountError")))return;
            throw Problem("当前试玩窗口没有运行中的画面，请检查错误或关闭试玩后重开。");
        }
        string sent=await core.ExecuteScriptAsync("""
            (() => {
              const buttons = document.querySelectorAll('button[data-quick-start-target="play"]');
              if (buttons.length!==1 || buttons[0].disabled || !buttons[0].getClientRects().length) return false;
              buttons[0].click(); return true;
            })()
            """).WaitAsync(stop);
        if(sent!="true")throw Problem("编辑器当前不能直接试玩，请在分身中检查页面。");
        var time=Stopwatch.StartNew();
        do
        {
            await Task.Delay(130,stop);
            if(await core.ExecuteScriptAsync(seen).WaitAsync(stop)=="true")
            {
                var r=await Invoke("studio_play",new {action="get",args=new {}},stop);
                if(Mcp.Flag(r,"running")==true&&string.IsNullOrWhiteSpace(Mcp.Str(r,"mountError")))return;
            }
        }while(time.ElapsedMilliseconds<7000);
        throw Problem("未能确认试玩已启动，请在分身中检查日志和控件模板。");
    }
    internal void Focus()
    {
        if(shell.WindowState==WindowState.Minimized)shell.WindowState=WindowState.Normal;
        shell.Activate();
        view.Focus();
    }
    internal void Close()
    {
        allowClose=true;
        if(!disposed)shell.Close();
        Dispose();
    }
    internal void RequestClose()=>shell.Close();
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(Current==this)Current=null;
        loaded.TrySetCanceled();
        try {view.Dispose();} finally {server.Dispose();}
    }
    private CoreWebView2 Core()=>!disposed&&server.Alive&&loaded.Task.IsCompletedSuccessfully?view.CoreWebView2:
        throw Problem("模拟器尚未就绪。");

    internal async Task<ToolResult> Frame(bool lossless,CancellationToken stop)
    {
        if(shell.WindowState==WindowState.Minimized)throw Problem("模拟器窗口已最小化，点击「显示分身窗口」恢复。");
        using var buffer=new MemoryStream();
        await Core().CapturePreviewAsync(lossless?CoreWebView2CapturePreviewImageFormat.Png:CoreWebView2CapturePreviewImageFormat.Jpeg,buffer)
            .WaitAsync(stop);
        if(buffer.Length is <64 or >9*1024*1024)throw Problem("模拟器画面不可用或过大。");
        buffer.Position=0;
        using var frame=System.Drawing.Image.FromStream(buffer,false,false);
        return ToolResult.From(new{window=WindowId,version=Version,width=frame.Width,height=frame.Height,
            sequence=++next},Convert.ToBase64String(buffer.GetBuffer(),0,(int)buffer.Length));
    }
    internal static bool Dirty(JsonElement state)=>Mcp.Flag(state,"hasDraft")==true ||
        state.TryGetProperty("storage",out var storage) && Mcp.Flag(storage,"dirty")==true;
    internal async Task<JsonElement> State(CancellationToken stop)
    {
        var state=await Invoke("studio_get",new {},stop);
        if(state.TryGetProperty("storage",out var storage))
        {
            var etag=Mcp.Str(storage,"path")??"";
            note.Text=$"{Version}   ·   {(string.IsNullOrEmpty(etag)?"新工程":etag)}   ·   {(Dirty(state)?"还有修改未保存":"已同步")}";
        }
        return state;
    }

    // Constant adapter and allowlisted operation names. The page never executes
    // a client script. JSON serialization escapes script delimiters.
    private static void Supported(string tool)
    {
        if(tool is not ("studio_get" or "studio_patch" or "studio_load" or "project_save" or "project_open" or
            "studio_play" or "studio_play_screenshot" or "studio_ui_screenshot" or "server_logic_get" or "server_logic_patch" or
            "studio_import" or "studio_export" or "server_logic_test"))
            throw Problem("编辑器不支持此操作。请先用 schema 列出可查询的接口。");
    }
    internal async Task<JsonElement> Definition(string tool,CancellationToken stop)
    {
        Supported(tool);
        string json=await Core().ExecuteScriptAsync($"window.cageStudio?.spec('qxqy_{tool}')").WaitAsync(stop);
        if(json=="null")throw Problem($"当前页面未提供 qxqy_{tool}。");
        return JsonSerializer.Deserialize<JsonElement>(json,Detail);
    }
    internal async Task<JsonElement> Invoke(string tool,object args,CancellationToken stop)
    {
        Supported(tool);
        string key=Guid.NewGuid().ToString("N");
        var core=Core();
        string script=$"window.cageStudio?.run('{key}','qxqy_{tool}',{JsonSerializer.Serialize(args,Detail)})";
        if(await core.ExecuteScriptAsync(script).WaitAsync(stop)!="true")throw Problem($"当前页面未提供 qxqy_{tool}。");
        bool read=false;
        try
        {
            var clock=Stopwatch.StartNew();
            do
            {
                string json=await core.ExecuteScriptAsync($"window.cageStudio?.poll('{key}')").WaitAsync(stop);
                if(json!="null")
                {
                    read=true;
                    var reply=JsonSerializer.Deserialize<JsonElement>(json,Detail);
                    if(Mcp.Flag(reply,"ok")!=true)throw Problem(Mcp.Str(reply,"message")??"模拟器未完成操作。");
                    var result=reply.GetProperty("result");
                    if(Mcp.Str(result,"error") is {Length:>0} why)throw Problem(why);
                    return result;
                }
                await Task.Delay(clock.ElapsedMilliseconds<120?14:60,stop);
            }while(clock.ElapsedMilliseconds<28000);
            throw Problem("模拟器回执超时，请先核对画面和版本。");
        }
        finally
        {
            if(!read&&!disposed)_=core.ExecuteScriptAsync($"window.cageStudio?.forget('{key}')");
        }
    }
}
