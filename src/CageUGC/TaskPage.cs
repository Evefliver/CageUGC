using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed class TaskPage
{
    internal readonly DockPanel Root=new(){Margin=new(12)};
    private readonly LabPage lab;
    private readonly Window owner;
    private readonly ComboBox library=new(){Width=247,Margin=new(0,0,8,7),DisplayMemberPath="Title"};
    private readonly TextBox editor=Ui.Report(),parameters=Ui.Report("{}"),outcome=Ui.Report();
    private readonly TextBlock message=Note("点击预检核对步骤和实际参数。执行前请将操作目标放到分身前台。");
    private readonly Button run,resume,validate,stop;
    private readonly TextBox caseName=new(){MinWidth=140,MaxLength=48,ToolTip="选填，填测试用例或独立测试关的简称。",Margin=new(0,0,10,6)};
    private readonly CheckBox keepSteps=new(){Content="保存步骤",ToolTip="保存左侧方案，不包含右侧参数值。",Margin=new(0,0,12,4)};
    private readonly CheckBox keepImage=new(){Content="保留结束截图",ToolTip="仅在原目标仍为无遮挡前台时截取。",Margin=new(0,0,8,4)};
    private sealed record Entry(string Title,JsonElement Steps){public override string ToString()=>Title;}
    private string? approval;
    private bool busy;
    internal Checkpoint.Receipt? Last{get;private set;}
    private static string Folder=>Path.Combine(Store.Root,"Automation","Tests");
    private static readonly JsonSerializerOptions Pretty=new(JsonSerializerDefaults.Web)
        {WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    internal TaskPage(Window owner,LabPage lab)
    {
        this.lab=lab;this.owner=owner;
        editor.IsReadOnly=parameters.IsReadOnly=false;
        editor.AcceptsReturn=parameters.AcceptsReturn=true;
        parameters.Height=80;parameters.Margin=new(0,0,0,8);
        editor.TextChanged+=(_,_)=>Invalidate();parameters.TextChanged+=(_,_)=>Invalidate();
        run=Button("执行",()=>_=Run(false),true);
        resume=Button("从断点继续",()=>_=Run(true));
        validate=Button("预检",()=>Try(Validate));
        stop=Button("中止任务",()=>_=Stop());
        Dock(Root,Row(library,Button("载入",()=>Try(Load)),Button("导入",()=>Try(Import)),Button("另存",()=>Try(Save)),
            Button("历史对比",lab.History),Button("测试目录",()=>Try(()=>OpenFolder(Folder)))));
        Dock(Root,Row(Note("用例名   "),caseName,keepSteps,keepImage));
        Dock(Root,Stack(message,Row(validate,run,resume,stop,Button("导出验收记录",lab.Export))),System.Windows.Controls.Dock.Bottom);
        var container=new Grid();
        container.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.2,GridUnitType.Star)});
        container.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var left=new DockPanel{Margin=new(0,0,8,8)};
        Dock(left,Title("操作步骤"));left.Children.Add(editor);
        var right=new DockPanel{Margin=new(8,0,0,8)};
        Dock(right,Title("参数"));Dock(right,parameters);Dock(right,Title("执行结果"));right.Children.Add(outcome);
        Grid.SetColumn(right,1);
        container.Children.Add(left);container.Children.Add(right);Root.Children.Add(container);
        LoadLibrary();Load();
    }
    private void Try(Action action)
    {
        if(busy)return;
        try{action();}catch(Exception e){Error(e);}
    }
    private void Error(Exception e)=>Color(message,e is JsonException?"请检查 JSON 格式。":CageException.From(e).Display,"Warning");
    private void Invalidate()
    {
        approval=null;Last=null;outcome.Text="";Enable();
        Color(message,"步骤或参数已更改，请重新预检。");
    }
    private void Enable()
    {
        editor.IsEnabled=parameters.IsEnabled=validate.IsEnabled=library.IsEnabled=caseName.IsEnabled=keepSteps.IsEnabled=keepImage.IsEnabled=!busy;
        run.IsEnabled=!busy&&approval!=null;
        resume.IsEnabled=!busy&&approval!=null&&Last is {Passed:false,Running:false};
        stop.IsEnabled=busy;
    }
    private void LoadLibrary()
    {
        var entries=new List<Entry>();
        void Example(string title,object steps)=>entries.Add(new(title,JsonSerializer.SerializeToElement(steps)));
        Example("检查当前窗口",new[]{new{action="pageState"},new{action="capture"}});
        Example("千星 · 当前页面",new[]{new{action="qx",operation="inspect",zone="hud",readText=true}});
        Example("千星 · 检查试玩状态",new[]{new{action="qx",operation="wait",untilPage="qx.playing",timeoutMs=3000}});
        Example("动作 · 同时按住多个键",new[]{new{action="keyhold",value="W+D",durationMs=300}});
        entries.AddRange(Flows.LoadWorkflows().Select(f=>new Entry("工作流 · "+f.Title,f.Steps)));
        Directory.CreateDirectory(Folder);
        foreach(var file in Directory.EnumerateFiles(Folder,"*.json").Take(150))
        {
            if(new FileInfo(file).Length>60000||File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))continue;
            try {entries.Add(new(Path.GetFileNameWithoutExtension(file),ReadSteps(file)));}catch(JsonException){}
        }
        library.ItemsSource=entries;library.SelectedIndex=0;
    }
    private static JsonElement ReadSteps(string file)
    {
        var data=JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(file),Store.Wire);
        return data.ValueKind==JsonValueKind.Object&&data.TryGetProperty("steps",out var s)?s:data;
    }
    private void Load()
    {
        if(library.SelectedItem is Entry entry)
        {
            SetSteps(entry.Steps);
            caseName.Text=new string(entry.Title.Where(c=>char.IsLetterOrDigit(c)||c is '.' or '-' or '_' or ' ').Take(48).ToArray()).Trim();
        }
    }
    internal void SetSteps(object steps)
    {
        if(busy)return;
        editor.Text=JsonSerializer.Serialize(steps,Pretty);parameters.Text="{}";caseName.Text="";keepSteps.IsChecked=keepImage.IsChecked=false;Invalidate();
    }
    private void Import()
    {
        var open=new OpenFileDialog{Title="载入测试步骤或工作流",Filter="JSON|*.json",InitialDirectory=Folder,CheckFileExists=true};
        if(open.ShowDialog(owner)!=true)return;
        if(new FileInfo(open.FileName).Length>60000)throw new CageException("CG360","测试文件过大。");
        SetSteps(ReadSteps(open.FileName));
    }
    private void Save()
    {
        var steps=Steps();
        var dialog=new SaveFileDialog{Title="另存测试步骤（不含参数值）",InitialDirectory=Folder,Filter="JSON|*.json",
            FileName="分身测试-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".json",OverwritePrompt=false};
        if(dialog.ShowDialog(owner)!=true)return;
        if(!dialog.FileName.EndsWith(".json",StringComparison.OrdinalIgnoreCase))throw new CageException("CG360","请使用 .json 文件。");
        if(!Ui.Confirm(owner,"保存测试步骤","只保存左侧 JSON，不含右侧参数值。请确认步骤中未填写密码或隐私内容。","另存","取消"))return;
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(new {version=1,steps},Pretty);
        if(bytes.Length>60000)throw new CageException("CG360","保存的步骤过大。");
        using(var dest=new FileStream(dialog.FileName,FileMode.CreateNew,FileAccess.Write))dest.Write(bytes);
        LoadLibrary();Color(message,"已保存到新文件。","Success");
    }
    private JsonElement Steps()
    {
        var steps=JsonSerializer.Deserialize<JsonElement>(editor.Text,Store.Wire);
        if(steps.ValueKind!=JsonValueKind.Array)throw new CageException("CG360","左侧请填写步骤数组。");
        return steps;
    }
    private JsonElement Parameters()=>JsonSerializer.Deserialize<JsonElement>(parameters.Text,Store.Wire);
    private void Validate()
    {
        var args=JsonSerializer.SerializeToElement(new{steps=Steps(),parameters=Parameters()},Store.Wire);
        var preview=Checkpoint.Prepare(args,true);
        approval=preview.Digest;
        outcome.Text=string.Join("\n",preview.Steps.EnumerateArray().Select((s,i)=>$"{i+1:00}    {Mcp.Str(s,"action")}"));
        Color(message,$"预检通过，共 {preview.Steps.GetArrayLength()} 步。仍需分身前台和对应权限。","Success");
        Enable();
    }
    private async Task Stop()
    {
        try{await lab.Call(new{action="stop"});Color(message,"已请求停止，正在核对最后一步。");}
        catch(Exception ex){Error(ex);}
    }
    private async Task Run(bool again)
    {
        if(busy||approval==null||again&&Last==null)return;
        busy=true;Enable();
        try
        {
            var target=await lab.Foreground();
            var retry=again&&Last!.RetryRequired;
            var prompt=$"目标   {target.Process} · {target.Title}\n"+(again?$"将从第 {Last!.Completed+1} 步继续。":"将从第一步运行。");
            if(retry)prompt+="\n上一步可能已经发出输入。仅在核实需要重试时继续。";
            if(keepSteps.IsChecked==true)prompt+="\n保存原始步骤（不保存参数栏的值）。请确认步骤中没有隐私内容。";
            if(keepImage.IsChecked==true)prompt+="\n将保存目标窗口结束时的画面，可能包含账号信息。";
            if(!Ui.Confirm(owner,"执行分身测试",prompt,"确认执行","取消"))return;
            var request=new {action=again?"resume":"run",run=again?Last?.Run:null,approval,window=target.Window,steps=Steps(),
                parameters=Parameters(),retryUncertain=retry,caseName=caseName.Text,keepSteps=keepSteps.IsChecked==true,
                keepImage=keepImage.IsChecked==true};
            Color(message,"正在执行，切到运行监视可查看进度。","Accent");
            var reply=await lab.Call(request);
            var data=JsonSerializer.Deserialize<JsonElement>(reply.Text);
            Last=data.GetProperty("receipt").Deserialize<Checkpoint.Receipt>(Store.Wire)!;
            outcome.Text=string.Join("\n",Last.Steps.Select(s=>$"{s.Index:00}   {(s.Ok?"通过":"停止")}   {s.Action}    {s.Ms:0} ms  {s.Code}"));
            string verdict=Last.Passed?$"通过 {Last.Count} 步。":$"第 {Last.Completed+1} 步未完成 · {Last.Failure}，确认现场后可从断点继续。";
            if(data.TryGetProperty("archive",out var a)&&a.ValueKind==JsonValueKind.Object)
            {
                if(Mcp.Flag(a,"saved")!=true)verdict+=" "+Mcp.Str(a,"message");
                else foreach(var warning in a.GetProperty("warnings").EnumerateArray())verdict+=" "+warning.GetString();
            }
            Color(message,verdict,Last.Passed?"Success":"Warning");
        }
        catch(Exception ex){Error(ex);}
        finally{busy=false;Enable();}
    }
}
