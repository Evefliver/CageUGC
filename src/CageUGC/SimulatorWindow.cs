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
    private readonly SemaphoreSlim capturing=new(1,1);
    private (int Width,int Height) frameSize;
    private readonly string sourceId=Guid.NewGuid().ToString("N");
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
    internal Window Shell=>shell;
    internal IntPtr BrowserHandle=>view.Handle;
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
        var clear=new Button{Content="清除标记",Padding=new(12,5,12,5),Margin=new(0,0,8,0),
            ToolTip="按 Alt 拖动圈选。标记不写入工程。"};
        clear.Click+=async (_,_)=>{
            if(!loaded.Task.IsCompletedSuccessfully)return;
            try{await Core().ExecuteScriptAsync("window.cageInk('clear')");}
            catch(Exception){note.Text="未能清除标记，请检查模拟器。";}
        };
        DockPanel.SetDock(clear,Dock.Right);
        var build=new Button{Content="生成试玩包",Padding=new(12,5,12,5),Margin=new(0,0,8,0),
            ToolTip="用当前工程副本生成独立的超限关卡，不会提交到游戏"};
        DockPanel.SetDock(build,Dock.Right);
        build.Click+=async (_,_)=>{
            if(!loaded.Task.IsCompletedSuccessfully||!server.Alive||StudioGuard.Active)return;
            build.IsEnabled=false;
            try
            {
                if(string.IsNullOrEmpty(BetterBridge.Current()?.Folder))
                {
                    if(!Ui.Confirm(shell,"绑定离线编辑器","生成独立关卡需要本机的离线编辑器。请选择可信的 BetterUGC.exe 或 EditorInputDesk.exe。","选择程序","取消"))return;
                    BetterBridge.Select(shell);
                    if(string.IsNullOrEmpty(BetterBridge.Current()?.Folder))return;
                }
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                var rev=Mcp.Num(await State(limit.Token),"version")??throw Problem("请先检查工程状态。");
                note.Text="正在转换独立工程并核对脚本…";
                var result=await StudioTransfer.Package(this,rev,limit.Token);
                var json=JsonSerializer.Deserialize<JsonElement>(result.Text);
                var r=json.GetProperty("receipt").Deserialize<StudioTransfer.Receipt>(Store.Wire)!;
                note.Text="已生成 "+r.Name+".gil";
                string details=$"已生成 {r.Name}.gil · 控件 {r.Controls} 个 · 提示 {r.Warnings} 条。"+
                    (r.AddedRootScript?"无脚本工程只在转换副本中补了空入口。":"")+
                    "\n\n在原神「我的奇域 → 本地存档」中导入 .gil。核对新关卡名称后再试玩。程序没有上传或发布。";
                if(r.Warnings>0)details+="\n\n请先查看目录中的 conversion.json。";
                if(Ui.Confirm(shell,"独立测试关已生成",details,"打开目录","完成"))
                    StudioUi.OpenFolder(Path.GetDirectoryName(StudioTransfer.PathOf(r))!);
            }
            catch(Exception ex){if(!disposed){note.Text="生成未完成";Ui.Alert(shell,"生成试玩包",ex.Message,AlertKind.Warning);}}
            finally{build.IsEnabled=true;}
        };
        header.Children.Add(title);header.Children.Add(close);header.Children.Add(clear);header.Children.Add(build);header.Children.Add(note);
        page.Children.Add(header);page.Children.Add(view);shell.Content=page;
        shell.Closed+=(_,_)=>Dispose();
        shell.Closing+=async (_,e)=>
        {
            if(!allowClose && StudioGuard.Active){e.Cancel=true;return;}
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
            win.shell.WindowState=WindowState.Maximized;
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
            await win.InstallInk(stop);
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
        if(sent!="true")throw Problem("编辑器当前不能直接试玩，请在模拟器中检查页面。");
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
        throw Problem("未能确认试玩已启动，请在模拟器中检查日志和控件模板。");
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
        if(Current==this){StudioGuard.Stop();Current=null;}
        loaded.TrySetCanceled();
        try {view.Dispose();} finally {server.Dispose();}
    }
    private CoreWebView2 Core()=>!disposed&&server.Alive&&loaded.Task.IsCompletedSuccessfully?view.CoreWebView2:
        throw Problem("模拟器尚未就绪。");

    private async Task InstallInk(CancellationToken stop)
    {
        var ok=await view.CoreWebView2.ExecuteScriptAsync("""
            (()=>{
              if(window.cageInk)return true;
              const svg='http://www.w3.org/2000/svg';
              const layer=document.createElementNS(svg,'svg');
              layer.style.cssText='position:fixed;inset:0;width:100%;height:100%;pointer-events:none;z-index:2147483646;overflow:hidden';
              layer.setAttribute('aria-hidden','true');
              document.body.append(layer);
              let marks=[], start=null;
              function draw(){
                layer.replaceChildren();
                for(const [kind,x,y,u,v] of marks){
                  const a=x*innerWidth,b=y*innerHeight,c=u*innerWidth,d=v*innerHeight;
                  function add(tag,attrs){
                    const s=document.createElementNS(svg,tag);
                    for(const key in attrs)s.setAttribute(key,attrs[key]);
                    s.style.cssText='fill:none;stroke:#ff503b;stroke-width:3;stroke-linecap:round;stroke-linejoin:round;filter:drop-shadow(0 1px 1px #0009) drop-shadow(0 0 1px white);pointer-events:none';
                    layer.append(s);
                  }
                  if(kind==='arrow'){
                    const t=Math.atan2(d-b,c-a);
                    add('path',{d:'M'+a+' '+b+' L'+c+' '+d+' m'+(-14*Math.cos(t-.5))+' '+(-14*Math.sin(t-.5))+' L'+c+' '+d+' l'+(-14*Math.cos(t+.5))+' '+(-14*Math.sin(t+.5))});
                  }else if(kind==='point'||Math.hypot(a-c,b-d)<5){
                    add('circle',{cx:a,cy:b,r:13});add('circle',{cx:a,cy:b,r:2});
                  }else add('ellipse',{cx:(a+c)/2,cy:(b+d)/2,rx:Math.max(4,Math.abs(c-a)/2),ry:Math.max(4,Math.abs(d-b)/2)});
                }
              }
              window.cageInk=(kind,...coords)=>{
                if(kind==='clear')marks=[];
                else if(kind==='undo')marks.pop();
                else if(kind!=='status'){marks.push([kind,...coords]);if(marks.length>64)marks.shift();}
                if(kind!=='status')draw();
                return marks.length;
              };
              addEventListener('resize',draw);
              addEventListener('pointerdown',e=>{
                if(e.altKey&&e.button===0){start=[e.clientX/innerWidth,e.clientY/innerHeight];e.preventDefault();e.stopImmediatePropagation();}
              },true);
              addEventListener('pointerup',e=>{
                if(!start)return;
                window.cageInk('circle',...start,e.clientX/innerWidth,e.clientY/innerHeight);
                start=null;e.preventDefault();e.stopImmediatePropagation();
              },true);
              addEventListener('blur',()=>start=null);
              return true;
            })()
            """).WaitAsync(stop);
        if(ok!="true")throw Problem("无法初始化模拟器指示层。");
    }

    internal static double[] Coordinates(int w,int h,int x,int y,int endX,int endY)
    {
        if(w<1||h<1||x<0||x>=w||y<0||y>=h||endX<0||endX>=w||endY<0||endY>=h)throw Problem("请使用当前原图范围内的像素坐标。");
        return [(x+.5)/w,(y+.5)/h,(endX+.5)/w,(endY+.5)/h];
    }

    internal async Task<ToolResult> Ink(JsonElement a,CancellationToken stop)
    {
        string? kind=Mcp.Str(a,"kind");
        if(kind is not ("circle" or "point" or "arrow" or "undo" or "clear" or "status") ||
           Mcp.Str(a,"source")!=sourceId || Mcp.Num(a,"width")!=frameSize.Width || Mcp.Num(a,"height")!=frameSize.Height)
            throw Problem("源窗口或尺寸已变化，请刷新画面后再标记。");
        int x=Mcp.Num(a,"x")??0,y=Mcp.Num(a,"y")??0;
        var coords=Coordinates(frameSize.Width,frameSize.Height,x,y,Mcp.Num(a,"endX")??x,Mcp.Num(a,"endY")??y);
        var value=await Core().ExecuteScriptAsync($"window.cageInk('{kind}',...{JsonSerializer.Serialize(coords)})").WaitAsync(stop);
        if(!int.TryParse(value,out var count))throw Problem("模拟器画面已变化，请重新打开。");
        return ToolResult.From(new{ok=true,marks=count,source=sourceId});
    }

    internal async Task<ToolResult> Frame(bool lossless,CancellationToken stop)
    {
        await capturing.WaitAsync(stop);
        try{return await ReadFrame(lossless,stop);}
        finally{capturing.Release();}
    }
    private async Task<ToolResult> ReadFrame(bool lossless,CancellationToken stop)
    {
        // CapturePreviewAsync is independent of desktop visibility. A minimized
        // window can still produce fresh frames, including changes to the ink layer.
        using var buffer=new MemoryStream();
        try
        {
            await Core().CapturePreviewAsync(lossless?CoreWebView2CapturePreviewImageFormat.Png:CoreWebView2CapturePreviewImageFormat.Jpeg,buffer)
                .WaitAsync(stop);
            if(buffer.Length is <64 or >9*1024*1024)throw Problem("模拟器画面不可用或过大。");
        }
        catch(Exception e) when(!stop.IsCancellationRequested && shell.WindowState==WindowState.Minimized &&
            e is System.Runtime.InteropServices.COMException or InvalidOperationException or CageException or IOException)
        {
            throw new CageException("CG587","当前设备未能在后台取到新画面。点「回到编辑器」恢复源窗口，再切回预览。",e);
        }
        buffer.Position=0;
        using var frame=System.Drawing.Image.FromStream(buffer,false,false);
        frameSize=(frame.Width,frame.Height);
        return ToolResult.From(new{window=WindowId,source=sourceId,minimized=shell.WindowState==WindowState.Minimized,format=lossless?"png":"jpeg",version=Version,width=frame.Width,height=frame.Height,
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
