using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed class ProvidersPage
{
    internal DockPanel Root {get;}=new(){Margin=new(14)};
    private readonly Window owner;
    private readonly ComboBox services=new(){MinWidth=210,MaxWidth=365,Margin=new(0,0,8,7)};
    private readonly ComboBox tools=new(){MinWidth=215,MaxWidth=390,Margin=new(0,0,8,7),DisplayMemberPath="Name",IsTextSearchEnabled=true};
    private readonly TextBlock state=Note(),description=Note(),notice=Note();
    private readonly TextBox input=Ui.Report("{}"),output=Ui.Report();
    private readonly Image picture=new(){MaxHeight=150,Stretch=System.Windows.Media.Stretch.Uniform};
    private readonly Button connect,call,cancel,share,schema;
    private CancellationTokenSource? job;
    private ExtensionSpec? Selected=>services.SelectedItem as ExtensionSpec;
    private ExtensionMethod? Method=>tools.SelectedItem as ExtensionMethod;
    private ExtensionConnection? Client=>Selected!=null?ExtensionHub.Find(Selected.Id):null;
    internal ProvidersPage(Window owner)
    {
        this.owner=owner;
        connect=Button("连接",()=>_=Toggle(),true);
        call=Button("运行一次",()=>_=Invoke(),true);
        cancel=Button("取消等待",Stop);
        share=Button("开放此工具",()=>Try(Share));
        schema=Button("查看参数",()=>Try(Schema));
        services.SelectionChanged+=(_,_)=>Try(Refresh);
        tools.SelectionChanged+=(_,_)=>Try(ShowMethod);
        Dock(Root,Row(services,connect,Button("导入配置",()=>Try(Import)),Button("手动添加",()=>Try(Add)),Button("试用示例",()=>_=Demo()),Button("移除",()=>Try(Remove))));
        Dock(Root,state);
        Dock(Root,Row(tools,schema,share));
        description.MaxHeight=56;description.TextTrimming=TextTrimming.CharacterEllipsis;
        Dock(Root,description);
        Dock(Root,Stack(notice,Row(call,cancel,Button("复制返回值",()=>Try(()=>Clipboard.SetText(output.Text))))),
            System.Windows.Controls.Dock.Bottom);
        input.IsReadOnly=false;input.AcceptsReturn=true;input.AcceptsTab=true;
        var content=new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition{Width=new(44,GridUnitType.Star)});
        content.ColumnDefinitions.Add(new ColumnDefinition{Width=new(56,GridUnitType.Star)});
        var left=new DockPanel{Margin=new(0,0,7,6)};var right=new DockPanel{Margin=new(7,0,0,6)};
        Dock(left,Title("输入参数 · JSON"));left.Children.Add(input);
        Dock(right,Title("返回值"));Dock(right,picture,System.Windows.Controls.Dock.Bottom);right.Children.Add(output);
        Grid.SetColumn(right,1);content.Children.Add(left);content.Children.Add(right);
        Root.Children.Add(content);
        Root.Loaded+=(_,_)=>{if(services.Items.Count==0)Try(()=>Reload());};
    }
    private async Task Demo()
    {
        if(job!=null)return;
        try
        {
            var example=ExtensionSpec.Parse(File.ReadAllText(Path.Combine(IntegrationsPage.Examples,"canvas-stdio.json")),
                IntegrationsPage.Examples).Single();
            var existing=services.Items.OfType<ExtensionSpec>().FirstOrDefault(t=>t.Id==example.Id);
            if(existing==null)
            {
                Save([example]);
                if(Selected?.Id!=example.Id)return;
            }
            else
            {
                if(existing.Command!=example.Command||existing.Directory!=example.Directory||
                    existing.Args==null||!existing.Args.SequenceEqual(example.Args!))
                    throw ExtensionSpec.Bad("本机已有不同的同名配置，请核对后手动连接。");
                services.SelectedItem=existing;
            }
            if(Client==null)await Toggle();
            if(Client?.Ready==true&&Method?.Name=="fit_canvas")
            {
                input.Text="{\n  \"width\": 800,\n  \"height\": 800\n}";
                await Invoke();
            }
        }
        catch(Exception ex){Failure(ex);}
    }
    private void Try(Action action)
    {
        try{action();}
        catch(Exception ex){Failure(ex);}
    }
    private void Failure(Exception ex)=>Color(notice,ex switch
    {
        CageException ce=>ce.Message,OperationCanceledException=>"等待已取消。请核实外部结果，避免重复操作。",
        JsonException=>"请检查 JSON、字段拼写和配置格式。",_=>"接入操作未完成，请核对路径、权限和服务状态。"
    },"Warning");
    private void Reload(string? id=null)
    {
        var installed=ExtensionSpec.Installed();
        services.ItemsSource=installed;
        services.SelectedItem=installed.FirstOrDefault(x=>x.Id==id)??installed.FirstOrDefault();
        Refresh();
    }
    private void Refresh()
    {
        var client=Client;
        services.IsEnabled=job==null;
        connect.Content=client==null?"连接":"断开";
        connect.IsEnabled=job==null&&Selected!=null;
        tools.ItemsSource=client?.Methods??[];
        if(tools.Items.Count>0)tools.SelectedIndex=0;
        Color(state,Selected==null?"尚未添加服务。可以导入已有的 MCP 配置，也可以试用画布助手算一次居中布局。":
            client==null?"未连接   ·   "+(Selected.Command??Selected.Url):
            client.Ready?$"已连接   ·   {client.Methods.Length} 个工具   ·   只向 AI 和 API 提供逐项授权的功能":"服务已退出，请断开再连接。",
            client?.Ready==true?"Success":"Muted");
        ShowMethod();
    }
    private static string FileFor(ExtensionSpec s)=>Path.Combine(ExtensionSpec.Root,s.Id+".json");
    private void Save(ExtensionSpec[] entries)
    {
        if(job!=null)return;
        foreach(var entry in entries)
        {
            if(File.Exists(FileFor(entry)))throw ExtensionSpec.Bad("已存在同名扩展 "+entry.Id+"，请修改编号。");
        }
        string names=string.Join("\n",entries.Select(s=>s.Id+"   ·   "+s.Title+"   ·   "+s.Transport));
        if(!Ui.Confirm(owner,"导入配置",names+"\n\n只保存连接配置，不会启动服务。请确认配置和参数中没有明文密钥。","导入","取消"))return;
        Directory.CreateDirectory(ExtensionSpec.Root);
        foreach(var entry in entries)
        {
            using var stream=new FileStream(FileFor(entry),FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(stream,entry,Store.Json);
        }
        Reload(entries[0].Id);
        Color(notice,"已导入。选择服务后点击连接。","Success");
    }
    private void Import()
    {
        if(job!=null)return;
        var dialog=new OpenFileDialog {Title="导入扩展或 MCP 配置",InitialDirectory=IntegrationsPage.Examples,
            Filter="JSON 配置|*.json",CheckFileExists=true};
        if(dialog.ShowDialog(owner)!=true)return;
        if(new FileInfo(dialog.FileName).Length>524288)throw ExtensionSpec.Bad("配置文件应小于 512 KiB。");
        Save(ExtensionSpec.Parse(File.ReadAllText(dialog.FileName),Path.GetDirectoryName(dialog.FileName)));
    }
    private void Add()
    {
        if(job!=null)return;
        var dialog=Ui.Dialog(owner,"手动添加扩展",710,610);
        var panel=Ui.Page("接入服务","粘贴已有的 mcpServers 配置，或选择下方模板修改参数。不接受明文请求头和环境变量。");
        var edit=Ui.Report();edit.IsReadOnly=false;edit.AcceptsReturn=true;edit.AcceptsTab=true;
        var problem=Note();ExtensionSpec[] ready=[];
        void Choose(string template)=>edit.Text=File.ReadAllText(Path.Combine(IntegrationsPage.Examples,template+".json"));
        Dock(panel,Row(Button("本机 MCP",()=>Try(()=>Choose("canvas-stdio"))),Button("流式 HTTP",()=>Try(()=>Choose("canvas-mcp-http"))),
            Button("REST",()=>Try(()=>Choose("canvas-rest")))));
        Dock(panel,Stack(problem,Row(Button("检查配置",()=>
        {
            try {ready=ExtensionSpec.Parse(edit.Text,IntegrationsPage.Examples);dialog.DialogResult=true;}
            catch(Exception ex){Color(problem,ex is CageException ce?ce.Message:"请检查服务格式。","Warning");}
        },true),Button("取消",()=>dialog.DialogResult=false))),System.Windows.Controls.Dock.Bottom);
        panel.Children.Add(edit);dialog.Content=panel;
        if(dialog.ShowDialog()==true)Save(ready);
    }
    private void Remove()
    {
        if(job!=null||Selected is not { } entry)return;
        if(Client!=null)throw ExtensionSpec.Bad("请先断开服务。");
        if(!Ui.Confirm(owner,"移除配置",$"移除「{entry.Title}」在 Cage 内保存的配置副本？不会卸载原程序或修改原配置文件。","移除","取消",destructive:true))return;
        File.Delete(FileFor(entry));Reload();
    }
    private async Task Toggle()
    {
        if(job!=null||Selected is not { } spec)return;
        try
        {
            if(Client!=null){await ExtensionHub.Disconnect(spec.Id);Color(notice,"已断开，临时授权已清除。");return;}
            string address=spec.Transport=="stdio"?$"程序   {spec.Command}\n参数   {JsonSerializer.Serialize(spec.Args)}\n目录   {spec.Directory}":
                "地址   "+spec.Url+(spec.TokenEnv==null?"":"\n凭据来自环境变量   "+spec.TokenEnv);
            if(!Ui.Confirm(owner,"连接「"+spec.Title+"」",address+"\n\n请只连接你信任的程序。标准输入输出服务将以当前 Windows 用户的权限运行。","连接","取消"))return;
            job=new();
            Refresh();Color(notice,"正在连接…","Accent");
            var token=job.Token;
            await Task.Run(()=>ExtensionHub.Connect(spec,token),token);
            Color(notice,"已连接。可先手动运行，再决定是否开放给 AI。","Success");
        }
        catch(Exception ex){Failure(ex);}
        finally{job?.Dispose();job=null;Refresh();}
    }
    private void ShowMethod()
    {
        if(job!=null){Buttons();return;}
        output.Text="";picture.Source=null;description.Text="";
        var data=new JsonObject();
        if(Method is { } method)
        {
            description.Text=method.Description;description.ToolTip=method.Description;
            var schema=method.InputSchema;
            var required=Mcp.StringArray(schema,"required");
            if(schema.TryGetProperty("properties",out var fields)&&fields.ValueKind==JsonValueKind.Object)
                foreach(var p in fields.EnumerateObject())
                {
                    if(p.Value.ValueKind!=JsonValueKind.Object)continue;
                    if(p.Value.TryGetProperty("default",out var value))data[p.Name]=JsonNode.Parse(value.GetRawText());
                    else if(required.Contains(p.Name))data[p.Name]=Mcp.Str(p.Value,"type") switch
                    {
                        "object"=>new JsonObject(),"array"=>new JsonArray(),"number" or "integer"=>JsonValue.Create(0),
                        "boolean"=>JsonValue.Create(false),_=>JsonValue.Create("")
                    };
                }
        }
        input.Text=data.ToJsonString(Store.Json);
        Buttons();
    }
    private void Buttons()
    {
        bool active=Method!=null&&Selected!=null&&Client?.Ready==true;
        share.Content=active&&ExtensionHub.IsShared(Selected!.Id,Method!.Name)?"收回授权":"开放此工具";
        call.IsEnabled=share.IsEnabled=schema.IsEnabled=active&&job==null;
        connect.IsEnabled=Selected!=null&&job==null;
        services.IsEnabled=tools.IsEnabled=input.IsEnabled=job==null;
        cancel.Visibility=job==null?Visibility.Collapsed:Visibility.Visible;
    }
    private void Schema(){if(Method!=null)output.Text=JsonSerializer.Serialize(Method.InputSchema,new JsonSerializerOptions{WriteIndented=true,MaxDepth=64});}
    private void Share()
    {
        if(Selected is not { } entry||Method is not { } tool)return;
        bool enabled=!ExtensionHub.IsShared(entry.Id,tool.Name);
        if(enabled&&!Ui.Confirm(owner,"开放外部功能",$"允许已授权的 AI 和本机 API 客户端调用 {entry.Id} / {tool.Name}？调用时参数会交给此外部服务，直到你收回或断开连接。",
            "仅本次连接","取消"))return;
        ExtensionHub.Share(entry.Id,tool.Name,enabled);
        Buttons();Color(notice,enabled?"已开放。通过 cage_extension 调用此工具。":"授权已收回。","Success");
    }
    private async Task Invoke()
    {
        if(job!=null||Method is not { } tool||Client is not { } client)return;
        try
        {
            var args=JsonSerializer.Deserialize<JsonElement>(input.Text,Store.Wire);
            job=new();Buttons();output.Text="";picture.Source=null;Color(notice,"正在等待外部工具返回…","Accent");
            var stop=job.Token;
            var reply=await Task.Run(()=>client.Call(tool.Name,args,stop),stop);
            if(reply.Image!=null)picture.Source=StudioUi.Image(Convert.FromBase64String(reply.Image),760);
            var raw=JsonSerializer.Deserialize<JsonElement>(reply.Text);
            string text=JsonSerializer.Serialize(raw,new JsonSerializerOptions{WriteIndented=true,
                Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,MaxDepth=64});
            output.Text=text.Length>128000?text[..128000]+"\n…":text;
            Color(notice,reply.Succeeded?"已返回结果。外部内容仅供查看。":"工具未执行成功，请查看返回值。",reply.Succeeded?"Success":"Warning");
        }
        catch(Exception ex){Failure(ex);}
        finally{job?.Dispose();job=null;Buttons();}
    }
    internal bool Busy=>job!=null;
    internal void ReloadAfterChange(string? id=null)=>Reload(id??Selected?.Id);
    internal void Stop()=>job?.Cancel();
}
