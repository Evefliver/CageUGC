using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace CageUGC;

// This window uses an isolated WebView profile in the child session. Commands
// are data for a fixed DOM adapter. There is deliberately no script parameter.
internal sealed class WorkbenchBrowser
{
    internal static readonly string[] Actions=["open","observe","wait","click","fill","select","scroll","back","forward","reload","close"];
    internal static bool Mutates(JsonElement args)=>Mcp.Str(args,"action") is not (null or "observe" or "wait");
    private static readonly SemaphoreSlim Gate=new(1,1);
    private static readonly Dictionary<string,WorkbenchBrowser> Pages=new();
    private readonly string id=Guid.NewGuid().ToString("N");
    private readonly string actor;
    private readonly Window shell;
    private readonly WebView2 view=new();
    private readonly TextBlock location=Ui.Info("正在准备独立网页…");
    private long revision;
    private int navigation;
    private bool closed,loading;
    private string? failed;
    private JsonElement snapshot;
    private static CageException Invalid(string message)=>new("CG357",message);

    internal static string Address(string? text)
    {
        if(text is not {Length:>0 and <=4096} || text.Any(char.IsControl) ||
            !Uri.TryCreate(text,UriKind.Absolute,out var uri) || uri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrEmpty(uri.Host))
            throw Invalid("请提供不含账号密码的 HTTP 或 HTTPS 网址。");
        return uri.AbsoluteUri;
    }

    private WorkbenchBrowser(string instance)
    {
        actor=instance;
        shell=Ui.Style(new Window{Title="独立网页 · CageUGC",Width=1140,Height=760,MinWidth=650,MinHeight=430,
            WindowStartupLocation=WindowStartupLocation.CenterScreen},"WindowChrome");
        WindowSizing.Attach(shell);
        var page=new DockPanel{Background=Ui.Brush("Canvas")};
        var top=new DockPanel{Margin=new(14,8,14,8)};
        DockPanel.SetDock(top,Dock.Top);
        page.Children.Add(top);
        var badge=new TextBlock{Text="独立网页",FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,
            Foreground=Ui.Brush("Accent"),Margin=new(0,0,18,0)};
        top.Children.Add(badge);
        var close=new Button{Content="关闭网页",Padding=new(14,5,14,5)};
        close.Click+=(_,_)=>shell.Close();
        DockPanel.SetDock(close,Dock.Right);top.Children.Add(close);
        location.TextTrimming=TextTrimming.CharacterEllipsis;
        location.Margin=new(0,0,14,0);
        location.VerticalAlignment=VerticalAlignment.Center;
        top.Children.Add(location);
        page.Children.Add(view);
        shell.Content=page;
        shell.Closed+=(_,_)=>
        {
            closed=true;
            Pages.Remove(id);
            view.Dispose();
        };
    }

    private async Task Create(Settings settings,string url,CancellationToken stop)
    {
        string? proxy=null;
        if(settings.BrowserProxy.Length>0)
        {
            if(!Uri.TryCreate(settings.BrowserProxy,UriKind.Absolute,out var parsed) ||
                parsed.Scheme is not ("http" or "https" or "socks5") || parsed.UserInfo.Length>0)
                throw Invalid("浏览器代理地址无效。");
            proxy="--proxy-server="+parsed.GetLeftPart(UriPartial.Authority);
        }
        view.CreationProperties=new CoreWebView2CreationProperties
        {
            UserDataFolder=Path.Combine(Store.Root,"Browser","Independent-"+Sessions.Current),
            IsInPrivateModeEnabled=true,ProfileName="cage-"+id,Language="zh-CN",AdditionalBrowserArguments=proxy??""
        };
        shell.Show();
        await view.EnsureCoreWebView2Async().WaitAsync(stop);
        var core=view.CoreWebView2;
        core.Settings.AreHostObjectsAllowed=false;
        core.Settings.IsWebMessageEnabled=false;
        core.Settings.AreDevToolsEnabled=false;
        core.Settings.IsPasswordAutosaveEnabled=false;
        core.Settings.IsGeneralAutofillEnabled=false;
        core.Settings.AreDefaultScriptDialogsEnabled=false;
        core.Settings.AreDefaultContextMenusEnabled=false;
        core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
        core.NewWindowRequested+=(_,e)=>e.Handled=true;
        core.DownloadStarting+=(_,e)=>e.Cancel=true;
        core.LaunchingExternalUriScheme+=(_,e)=>e.Cancel=true;
        core.NavigationStarting+=(_,e)=>
        {
            try { _=Address(e.Uri); }
            catch(CageException){e.Cancel=true;failed="网页尝试打开不支持的地址。";return;}
            navigation++;revision++;snapshot=default;loading=true;failed=null;
            var uri=new Uri(e.Uri);
            location.Text=uri.GetLeftPart(UriPartial.Authority);
        };
        core.NavigationCompleted+=(_,e)=>
        {
            loading=false;
            if(!e.IsSuccess && e.WebErrorStatus!=CoreWebView2WebErrorStatus.OperationCanceled)
                failed="页面加载失败 "+e.WebErrorStatus;
        };
        Check(stop,true);
        core.Navigate(url);
        await Loaded(stop,true);
        Check(stop,true);
        var handle=new WindowInteropHelper(shell).Handle.ToInt64().ToString("X");
        if(!DesktopTools.IsForeground(handle))await Flows.EnsureForeground(handle,stop);
    }

    private void Check(CancellationToken stop,bool mutating)
    {
        stop.ThrowIfCancellationRequested();
        DesktopProtection.Recheck.Value?.Invoke();
        if(closed)throw Invalid("独立网页已关闭。");
        if(mutating && (DesktopProtection.Paused||DesktopTools.LiveInputAllowed?.Invoke()==false))
            throw Invalid("分身已暂停或键鼠授权已撤回。");
    }
    private async Task Loaded(CancellationToken stop,bool starting=false)
    {
        if(starting)await Task.Delay(125,stop);
        for(int i=0;i<300 && (loading||navigation==0);i++)
        {
            Check(stop,false);
            await Task.Delay(40,stop);
        }
        Check(stop,false);
        if(loading || navigation==0)throw Invalid("网页载入超时，请先 observe。");
        if(failed!=null)throw Invalid(failed);
    }

    internal static async Task<ToolResult> Run(JsonElement args,Settings settings,bool allowed,CancellationToken stop)
    {
        string action=Mcp.Str(args,"action")??"observe";
        if(!Actions.Contains(action))throw Invalid("未知网页操作。");
        if(Mutates(args))Flows.RequireInput(allowed);
        var owner=OperationTiming.Current.Value?.ActorInstance??throw Invalid("独立网页需要工作台连接。");
        if(action=="open")_=Address(Mcp.Str(args,"url"));
        Sessions.RequireInteractive();
        await Gate.WaitAsync(stop);
        try
        {
            var dispatcher=Application.Current?.Dispatcher??throw Invalid("图形工作台尚未就绪。");
            return await dispatcher.InvokeAsync(async ()=>
            {
                stop.ThrowIfCancellationRequested();
                DesktopProtection.Recheck.Value?.Invoke();
                if(action=="open")
                {
                    if(Pages.Count>=4)throw Invalid("已有四个独立网页，请先关闭一个。");
                    var created=new WorkbenchBrowser(owner);
                    Pages[created.id]=created;
                    try
                    {
                        await created.Create(settings,Address(Mcp.Str(args,"url")),stop);
                        return await created.Observe(stop);
                    }
                    catch
                    {
                        if(!created.closed)created.shell.Close();
                        throw;
                    }
                }
                if(!Pages.TryGetValue(Mcp.Str(args,"page")??"",out var page) || page.actor!=owner)
                    throw Invalid("网页已关闭或不属于当前连接。");
                return await page.Use(action,args,stop);
            },DispatcherPriority.Normal,stop).Task.Unwrap();
        }
        catch(WebView2RuntimeNotFoundException){throw Invalid("没有可用的 WebView2 运行库。");}
        finally{Gate.Release();}
    }

    private async Task<JsonElement> Execute(object command,CancellationToken stop)
    {
        var js=Script.Replace("/*request*/",JsonSerializer.Serialize(command,Store.Wire),StringComparison.Ordinal);
        var raw=await view.CoreWebView2.ExecuteScriptAsync(js).WaitAsync(stop);
        if(raw.Length>260000)throw Invalid("页面响应太长。");
        using var doc=JsonDocument.Parse(raw);
        var result=doc.RootElement;
        if(result.ValueKind!=JsonValueKind.Object || Mcp.Flag(result,"ok")!=true)
            throw Invalid(Mcp.Str(result,"problem") switch
            {
                "stale"=>"网页控件已变化，请重新 observe。","duplicate"=>"存在多个同名控件，请用 rev 和 ref。",
                "blocked"=>"该控件不可操作或属于受保护输入框。",_=>"没有找到可见目标，请重新 observe。"
            });
        return result.Clone();
    }

    private async Task<ToolResult> Observe(CancellationToken stop)
    {
        await Loaded(stop);
        int epoch=navigation;
        var state=await Execute(new{action="observe"},stop);
        if(loading||epoch!=navigation)throw Invalid("读取中途网页已切换，请重新 observe。");
        snapshot=state;
        string origin=new Uri(Address(view.CoreWebView2.Source)).GetLeftPart(UriPartial.Authority);
        return ToolResult.From(new {ok=true,page=id,rev=++revision,window=new WindowInteropHelper(shell).Handle.ToInt64().ToString("X"),
            origin,title=Mcp.Str(state,"title"),elements=state.GetProperty("elements"),text=Mcp.Str(state,"text"),
            truncated=Mcp.Flag(state,"truncated")});
    }

    private async Task<ToolResult> Use(string action,JsonElement args,CancellationToken stop)
    {
        bool mutate=Mutates(args);
        Check(stop,mutate);
        if(action=="close"){shell.Close();return ToolResult.From(new{ok=true,closed=true});}
        if(action=="observe")return await Observe(stop);
        var core=view.CoreWebView2;
        if(action=="wait")
        {
            string text=Mcp.Str(args,"text")??"";
            if(text.Length is <1 or >160)throw Invalid("等待文字需要 1–160 字。");
            var watch=Stopwatch.StartNew();
            int limit=CloneAudio.Number(args,"timeoutMs",2500,100,12000);
            do
            {
                await Loaded(stop);
                if(Mcp.Flag(await Execute(new{action,text},stop),"found")==true)return await Observe(stop);
                await Task.Delay(95,stop);
            }while(watch.ElapsedMilliseconds<limit);
            return ToolResult.From(new{ok=false,code="CG357",page=id,timedOut=true});
        }
        await Loaded(stop);
        Check(stop,true);
        if(!DesktopTools.IsForeground(new WindowInteropHelper(shell).Handle.ToInt64().ToString("X")))
            throw Invalid("请先将该独立网页切回分身前台。");
        if(Mcp.Num(args,"rev")!=revision || snapshot.ValueKind!=JsonValueKind.Object)
            throw Invalid("操作前请提供当前网页 rev。");
        string? reference=Mcp.Str(args,"ref");
        string? target=Mcp.Str(args,"name");
        string? role=Mcp.Str(args,"role");
        object? expected=null;
        if(action is "click" or "fill" or "select")
        {
            if(string.IsNullOrWhiteSpace(reference)&&string.IsNullOrWhiteSpace(target))throw Invalid("请选择一个控件。");
            var candidates=snapshot.GetProperty("elements").EnumerateArray().Where(e=>
                (reference==null||Mcp.Str(e,"ref")==reference)&&(target==null||Mcp.Str(e,"name")==target)&&
                (role==null||Mcp.Str(e,"role")==role)).ToArray();
            if(candidates.Length!=1)throw Invalid("控件不存在或同名不唯一。");
            expected=candidates[0];
        }
        string? value=Mcp.Str(args,"value");
        if(action is "fill" or "select" && (value==null || value.Length>4096))throw Invalid("填写内容不得超过 4096 字。");
        int delta=action=="scroll"?CloneAudio.Number(args,"delta",560,-2400,2400):0;
        revision++;snapshot=default;
        bool? valueVerified=null;
        switch(action)
        {
            case "back" when core.CanGoBack:core.GoBack();break;
            case "forward" when core.CanGoForward:core.GoForward();break;
            case "back" or "forward":throw Invalid("没有可到达的历史页面。");
            case "reload":core.Reload();break;
            default:
                var ack=await Execute(new{action,expected,value,delta},stop);
                if(action is "fill" or "select")valueVerified=Mcp.Flag(ack,"valueVerified")==true;
                break;
        }
        try
        {
            await Loaded(stop,true);
            var current=await Observe(stop);
            return ToolResult.From(new{ok=valueVerified!=false,submitted=true,valueVerified,action,page=id,
                code=valueVerified==false?"CG357":null,
                message=valueVerified==false?"控件未保留预期值，请先核对网页反馈。":null,
                state=JsonSerializer.Deserialize<JsonElement>(current.Text)});
        }
        catch(CageException e){return ToolResult.From(new{ok=false,submitted=true,valueVerified,e.Code,e.Message,action,page=id});}
    }

    private const string Script="""
    (request=>{
      const clean=(s,n=150)=>String(s||'').replace(/\s+/g,' ').trim().slice(0,n);
      if(request.action==='wait')return {ok:true,found:(document.body?.innerText||'').includes(request.text)};
      const list=[];
      const query='a[href],button,input,textarea,select,summary,[role=button],[role=link],[role=checkbox],[role=tab]';
      for(const el of document.querySelectorAll(query)){
        const box=el.getBoundingClientRect();
        if(box.width<1||box.height<1||el.closest('[hidden],[inert],[aria-hidden=true]'))continue;
        const style=getComputedStyle(el);
        if(style.visibility!=='visible'||style.display==='none'||style.opacity==='0')continue;
        const type=el.type||'',tag=el.tagName;
        const role=el.getAttribute('role') || ({A:'link',BUTTON:'button',SELECT:'combobox',
            SUMMARY:'button',INPUT:({submit:'button',button:'button',checkbox:'checkbox',radio:'radio'})[type]})[tag] || 'textbox';
        const name=clean(el.getAttribute('aria-label')||el.labels?.[0]?.innerText||el.innerText||
             el.getAttribute('placeholder')||el.title||el.getAttribute('name'));
        const blocked=el.disabled||el.getAttribute('aria-disabled')==='true'||['password','hidden','file'].includes(type);
        const ref='b'+list.length;
        const detail={ref,role,name,tag,type,blocked:!!blocked,x:Math.round(box.x),y:Math.round(box.y),
          w:Math.round(box.width),h:Math.round(box.height),checked:!!el.checked};
        if(tag==='SELECT')detail.options=Array.from(el.options).slice(0,20).map(o=>clean(o.text,48));
        list.push({detail,el});if(list.length>=121)break;
      }
      const action=request.action;
      if(action==='observe')return {ok:true,title:clean(document.title,200),text:clean(document.body?.innerText,2400),
        truncated:list.length>120,elements:list.slice(0,120).map(i=>i.detail)};
      if(action==='scroll'){window.scrollBy(0,request.delta);return {ok:true}}
      const e=request.expected,chosen=list.find(x=>x.detail.ref===e?.ref);
      if(!chosen||['name','role','tag','type','x','y','w','h','checked'].some(k=>chosen.detail[k]!==e[k]))
         return {ok:false,problem:'stale'};
      const {detail:d,el}=chosen;
      if(d.blocked)return {ok:false,problem:'blocked'};
      el.scrollIntoView({block:'nearest',inline:'nearest',behavior:'instant'});
      const rect=el.getBoundingClientRect(),at=document.elementFromPoint(rect.x+rect.width/2,rect.y+rect.height/2);
      if(!at||!el.contains(at))return {ok:false,problem:'stale'};
      if(action==='click')el.click();
      else if(action==='fill'&&['INPUT','TEXTAREA'].includes(d.tag)&&!el.readOnly&&
        ['text','email','tel','url','number','search','textarea','date','time'].includes(d.type)){
          const setter=Object.getOwnPropertyDescriptor(Object.getPrototypeOf(el),'value')?.set;
          if(!setter)return {ok:false,problem:'blocked'};
          setter.call(el,request.value);
          el.dispatchEvent(new Event('input',{bubbles:true}));el.dispatchEvent(new Event('change',{bubbles:true}));
          return {ok:true,valueVerified:el.isConnected && el.value===request.value};
      }else if(action==='select'&&d.tag==='SELECT'){
          const choices=Array.from(el.options).filter(o=>!o.disabled&&(o.value===request.value||o.text===request.value));
          if(choices.length!==1)return {ok:false,problem:'duplicate'};
          el.selectedIndex=choices[0].index;
          el.dispatchEvent(new Event('input',{bubbles:true}));el.dispatchEvent(new Event('change',{bubbles:true}));
          return {ok:true,valueVerified:el.isConnected && choices[0].selected && el.selectedIndex===choices[0].index};
      }else return {ok:false,problem:'blocked'};
      return {ok:true};
    })(/*request*/)
    """;
}
