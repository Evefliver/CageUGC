using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using System.Text.Json;
using System.Text;
using System.Diagnostics;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed partial class IntegrationsPage : IAsyncDisposable
{
    internal DockPanel Root{get;}=Ui.Page("扩展");
    private readonly Window owner;
    private readonly CancellationTokenSource lifetime=new();
    private LocalApi? server;
    internal bool Serving=>server!=null;
    private ApiPreferences settings;
    private readonly TextBox port=new(){Width=96,MaxLength=5,Margin=new(0,0,8,7)};
    private readonly CheckBox automatic=new(){Content="随主桌面启动",Margin=new(8,8,0,0)};
    private readonly DataGrid clients=Ui.Grid(("接入程序","Client",160),("已开放的能力","Rights",0),("协作成员","Member",135));
    private readonly TextBlock empty=Note("还没有接入程序。点击「新建授权」，选择程序能使用的功能。");
    private readonly TextBlock state=Note(),feedback=Note();
    private readonly Button toggle,issue,revoke;
    private bool busy;
    private readonly ProvidersPage providers;
    private readonly TabControl tabs=new();
    private sealed record RowView(string Client,string Rights,string Member);
    internal static string Examples=>Path.Combine(AppPaths.Root,"Examples");
    private static readonly (ApiScope Scope,string Title,string Description)[] Options=
    [
        (ApiScope.Screen,"观察分身","窗口、截图、文字识别、锚点及页面检查"),
        (ApiScope.Control,"操作分身","含观察、键鼠、实时操作、工作流、网页和千星操作"),
        (ApiScope.Audio,"监听分身","需要另外打开工作台的监听权限"),
        (ApiScope.Simulator,"2D 模拟器","编辑、拟合、保存、试玩工程，操作还须有工作台授权"),
        (ApiScope.Editor,"离线编辑器","读取已绑定的本机工程、资源和节点资料"),
        (ApiScope.Extensions,"调用外部工具","只允许使用你在「接入工具」中逐项开放的功能")
    ];
    internal IntegrationsPage(Window owner)
    {
        this.owner=owner;
        settings=ApiPreferences.Load();port.Text=settings.Port.ToString();
        providers=new(owner);
        automatic.IsChecked=settings.AutoStart;
        toggle=Button("启动 API",()=>_=Toggle(),true);
        issue=Button("新建授权",()=>_=Issue(),true);
        revoke=Button("撤销所选授权",()=>_=Revoke());
        automatic.Click+=(_,_)=>Try(()=>
        {
            if(automatic.IsChecked==true&&(settings.Clients?.Length??0)==0)
            {automatic.IsChecked=false;throw ClientGrant.Problem("请先新建授权。");}
            var next=settings with {Port=Port(),AutoStart=automatic.IsChecked==true};
            next.Save();settings=next;Refresh();
        });
        var api=new DockPanel{Margin=new(15)};
        Dock(api,Title("让其他程序使用 CageUGC"));
        Dock(api,Note("实验性功能。请先用测试项目接入，只给程序授予需要的权限。"));
        Dock(api,Row(Button("绑定离线编辑器",()=>Try(()=>BetterBridge.Select(owner)))));
        Dock(api,state);
        Dock(api,Row(new TextBlock{Text="127.0.0.1",Margin=new(0,6,10,0)},port,toggle,
            Button("复制地址",()=>Try(()=>{Clipboard.SetText(server?.Address??"http://127.0.0.1:"+Port());Color(feedback,"已复制本机地址。","Success");})),
            automatic));
        Dock(api,Row(issue,revoke,Button("示例与客户端",()=>Try(()=>OpenFolder(Examples)))));
        Dock(api,Stack(feedback,Note("每个程序使用独立密钥。默认只读运行状态和按键清单。多 AI 模式须绑定成员并申请租约。")),
            System.Windows.Controls.Dock.Bottom);
        var registry=new Grid();
        registry.Children.Add(clients);registry.Children.Add(empty);
        empty.HorizontalAlignment=HorizontalAlignment.Center;empty.VerticalAlignment=VerticalAlignment.Center;
        empty.Margin=new(18,35,18,12);empty.IsHitTestVisible=false;
        api.Children.Add(registry);
        tabs.Items.Add(new TabItem{Header="开放给其他程序",Content=api});
        tabs.Items.Add(new TabItem{Header="接入外部工具",Content=providers.Root});
        var usage=Scroll(Stack(
            Card(Title("从外部调用"),Note("1   新建授权，只勾选需要的能力。复制密钥并在自己的程序中设置 CAGE_API_TOKEN。"),
                Note("2   启动 API。默认地址为 http://127.0.0.1:46281，修改端口后同步设置 CAGE_API_PORT。"),
                Note("3   用示例中的 Python 或 Node 客户端查询工具，或读取 /v1/openapi.json。每个请求都需要 Bearer 密钥。")),
            Card(Title("让 Cage 调用外部程序"),
                Note("「接入外部工具」支持 MCP 标准输入输出、流式 HTTP 和普通 REST。先导入配置，核对启动参数或地址后连接。"),
                Note("内置例子 canvas-stdio.json 用 Node.js 启动画布计算器。选中 fit_canvas，输入宽和高就能试用。"),
                Note("手动调用和 AI 授权分开。只分享你信任的工具，断开后权限自动清空。")),
            Card(Title("接口与示例"),Row(Button("打开示例",()=>Try(()=>OpenFolder(Examples))),Button("查看接入说明",ReadGuide)))));
        usage.Margin=new(12);
        tabs.Items.Add(new TabItem{Header="使用说明",Content=usage});
        Root.Children.Add(tabs);
        Root.Loaded+=(_,_)=>Refresh();
        Refresh();
    }
    private void ReadGuide()=>Try(()=>
    {
        string guide=Path.Combine(AppPaths.Root,"Documentation","API-1.2.0.md");
        if(!File.Exists(guide))throw ClientGrant.Problem("未找到 API-1.2.0.md。");
        var dialog=Ui.Dialog(owner,"本机 API 和外部工具",850,670);
        var text=Ui.Report(File.ReadAllText(guide));
        text.Margin=new(16);dialog.Content=text;dialog.ShowDialog();
    });
    private int Port()=>int.TryParse(port.Text,out int n)&&n is >=1024 and <=65535?n:throw ClientGrant.Problem("端口应在 1024 到 65535 之间。");
    private void Try(Action action){try{action();}catch(Exception ex){Color(feedback,CageException.From(ex).Display,"Warning");}}
    private void Refresh()
    {
        toggle.Content=server==null?"启动 API":"关闭 API";
        toggle.IsEnabled=issue.IsEnabled=revoke.IsEnabled=automatic.IsEnabled=!busy;
        port.IsEnabled=!busy&&server==null;
        automatic.IsChecked=settings.AutoStart;
        clients.ItemsSource=(settings.Clients??[]).Select(c=>new RowView(c.Name,
            "状态"+string.Concat(Options.Where(t=>c.Scopes.HasFlag(t.Scope)).Select(t=>"、"+t.Title)),c.Worker??"单 AI")).ToArray();
        empty.Visibility=clients.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        revoke.IsEnabled=!busy&&clients.Items.Count>0;
        toggle.IsEnabled=!busy&&(clients.Items.Count>0||server!=null);
        Color(state,server==null?"未启动   ·   不监听任何端口":$"已启动   ·   {server.Address}   ·   密钥只在创建时显示一次",
            server==null?"Muted":"Success");
    }
    internal Task AutoStart()=>settings.AutoStart?Toggle():Task.CompletedTask;
    private async Task Toggle(bool surfaceError=false)
    {
        if(busy)return;
        busy=true;
        try
        {
            Refresh();
            if(server==null)
            {
                var next=settings with{Port=Port()};
                server=await LocalApi.Start(next,lifetime.Token);
                try{next.Save();settings=next;}
                catch{await server.DisposeAsync();server=null;throw;}
                Color(feedback,"API 已启动。停止服务或撤销密钥会中断该连接正在执行的操作。","Success");
            }
            else
            {
                var old=server;server=null;
                await old.DisposeAsync();
                if(settings.AutoStart){settings=settings with {AutoStart=false};settings.Save();}
                Color(feedback,"API 已关闭，不会随软件启动。");
            }
        }
        catch(Exception ex)
        {
            Color(feedback,ex is CageException e?e.Message:"无法启动服务，请检查所选端口是否已占用。","Warning");
            Store.Log("warning","CG590","本机 API 状态变更失败。");
            if(surfaceError)throw ClientGrant.Problem("本机 API 状态未成功切换，请核对授权和端口占用。");
        }
        finally{busy=false;Refresh();}
    }
    private async Task Issue()
    {
        if(busy)return;
        try
        {
            var dialog=Ui.Dialog(owner,"新建接入授权",590,610);
            var page=Ui.Page("新建接入授权","只在本机有效。程序名称使用字母、数字、短横线或下划线。");
            var name=new TextBox {MaxLength=30,Margin=new(0,0,0,10)};
            var fields=Stack(Title("程序名称"),name);
            var checks=new List<(CheckBox Box,ApiScope Scope)>();
            foreach(var option in Options)
            {
                var check=new CheckBox{Content=option.Title,Margin=new(0,3,0,1)};
                checks.Add((check,option.Scope));
                fields.Children.Add(check);
                var help=Note(option.Description);help.Margin=new(22,0,0,7);fields.Children.Add(help);
            }
            checks[1].Box.Click+=(_,_)=>{if(checks[1].Box.IsChecked==true)checks[0].Box.IsChecked=true;checks[0].Box.IsEnabled=checks[1].Box.IsChecked!=true;};
            var team=TeamOptions.Load();
            var member=new ComboBox{ItemsSource=team.Workers.Keys.Order().ToArray(),MinWidth=160,Margin=new(0,6,0,4)};
            if(team.Enabled){fields.Children.Add(Title("绑定多 AI 协作成员"));fields.Children.Add(member);}
            var problem=Note();
            var bar=Stack(problem,Row(Button("生成密钥",()=>
            {
                if(!TeamOptions.ValidName(name.Text)){Color(problem,"请检查程序名称。","Warning");return;}
                if((settings.Clients??[]).Any(c=>c.Name.Equals(name.Text,StringComparison.OrdinalIgnoreCase)))
                {Color(problem,"已有同名程序，请换一个名称或先撤销旧密钥。","Warning");return;}
                if(team.Enabled&&member.SelectedItem==null){Color(problem,"请先在多 AI 协作中添加成员，再选择要绑定的成员。","Warning");return;}
                dialog.DialogResult=true;
            },true),Button("取消",()=>dialog.DialogResult=false)));
            Dock(page,bar,System.Windows.Controls.Dock.Bottom);
            page.Children.Add(Scroll(fields));dialog.Content=page;
            if(dialog.ShowDialog()!=true)return;
            busy=true;
            var scope=checks.Where(t=>t.Box.IsChecked==true).Aggregate(ApiScope.Status,(all,c)=>all|c.Scope);
            await AddGrant(name.Text,scope,member.SelectedItem as string);
        }
        catch(Exception ex){Color(feedback,CageException.From(ex).Display,"Warning");}
        finally{busy=false;Refresh();}
    }
    private async Task Revoke()
    {
        if(clients.SelectedItem is not RowView row){Color(feedback,"请先选择接入程序。");return;}
        if(busy||!Ui.Confirm(owner,"撤销接入授权",$"「{row.Client}」的密钥会立即失效，正在执行的请求也会停止。","撤销","取消",destructive:true))return;
        busy=true;
        try
        {
            await RemoveGrant(row.Client);
        }
        catch(Exception ex){Color(feedback,CageException.From(ex).Display,"Warning");}
        finally{busy=false;Refresh();}
    }
    private async Task AddGrant(string name,ApiScope scope,string? worker)
    {
        var (grant,key)=ClientGrant.Issue(name,scope,worker);
        var next=settings with {Clients=[..settings.Clients??[],grant]};
        next.Save();settings=next;
        if(server!=null)await server.ChangeGrants(next.Clients!);
        var keyDialog=Ui.Dialog(owner,"保存接入密钥",635,372);
        var keyBox=new PasswordBox{Password=key,IsEnabled=false,Margin=new(0,2,0,10),Padding=new(6)};
        var copied=Note("本页关闭后无法再次查看。软件仅保存校验值。不要把密钥写进源码或截图。");
        var block=Ui.Page("接入密钥   ·   "+grant.Name);
        block.Children.Add(Stack(copied,keyBox,Row(Button("复制密钥",()=>
        {
            try{Clipboard.SetText(key);Color(copied,"已复制。请保存到接入程序的本机环境变量 CAGE_API_TOKEN。","Success");}
            catch{Color(copied,"剪贴板占用中，请重试。","Warning");}
        },true),Button("完成",()=>keyDialog.Close()))));
        keyDialog.Content=block;keyDialog.ShowDialog();
        keyBox.Clear();
        Color(feedback,"授权已保存。丢失密钥可撤销后重建。","Success");
    }
    private async Task RemoveGrant(string client)
    {
        var keep=(settings.Clients??[]).Where(c=>c.Name!=client).ToArray();
        var next=settings with {Clients=keep,AutoStart=keep.Length>0&&settings.AutoStart};
        next.Save();settings=next;
        if(server!=null)
        {
            if(keep.Length==0){var old=server;server=null;await old.DisposeAsync();}
            else await server.ChangeGrants(keep);
        }
        Color(feedback,"已撤销所选授权。","Success");
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        providers.Stop();
        if(server!=null){var active=server;server=null;await active.DisposeAsync().ConfigureAwait(false);}
        await ExtensionHub.CloseAll().ConfigureAwait(false);
        lifetime.Dispose();
    }
}
