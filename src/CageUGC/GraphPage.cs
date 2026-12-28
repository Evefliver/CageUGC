using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed class GraphPage
{
    internal readonly DockPanel Root=new(){Margin=new(12)};
    private readonly Window owner;
    private readonly GraphSurface canvas=new();
    private readonly TextBlock caption=Title("节点图"),note=Note("自动连线为实验性功能。请先选连线方案，再选同名草稿。也可以直接查看单图 GIA。"),
        files=Note(),details=Note("蓝色为流程，绿色为数据，红色虚线为缺少的连接。");
    private readonly TextBox search=new(){Width=128,ToolTip="按名称或编号定位",Margin=new(0,0,7,7)};
    private readonly Button generate,compare;
    private GraphPlan? plan;
    private GiaGraph? source;
    private string? planFile,reference,projectRoot;
    private bool busy;
    internal GraphPage(Window owner)
    {
        this.owner=owner;
        canvas.Describe=text=>details.Text=text;
        generate=Button("另存补线稿",()=>_=Write(),true);
        compare=Button("核对导出文件",()=>Try(()=>Pick("compare")));
        generate.IsEnabled=compare.IsEnabled=false;
        Dock(Root,Row(Button("打开连线方案",()=>Try(()=>Pick("plan"))),Button("打开 GIA",()=>Try(()=>Pick("reference"))),
            compare,generate,Button("项目目录",()=>Try(()=>OpenFolder(CurrentRoot()))),Button("清空视图",()=>Try(Clear))));
        Dock(Root,files);
        Dock(Root,Row(caption,search,Button("定位",()=>canvas.Locate(search.Text.Trim())),Button("−",()=>canvas.Zoom(.8)),
            Button("＋",()=>canvas.Zoom(1.25)),Button("全图",canvas.Fit)));
        Dock(Root,new ScrollViewer{Content=details,MaxHeight=69,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},System.Windows.Controls.Dock.Bottom);
        Dock(Root,new ScrollViewer{Content=note,MaxHeight=65,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},System.Windows.Controls.Dock.Bottom);
        Root.Children.Add(canvas);
        Root.Loaded+=(_,_)=>Try(()=>{if(projectRoot!=null&&CurrentRoot()!=projectRoot)Clear();});
        search.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter)canvas.Locate(search.Text.Trim());};

        caption.Margin=new(0,4,18,7);
    }
    private static string CurrentRoot()=>Workspace.Projects(Store.Load().Settings);
    private void Try(Action task)
    {
        if(busy)return;
        try{task();}
        catch(Exception ex){Color(note,CageException.From(ex).Display,"Warning");}
    }
    private void Clear()
    {
        plan=null;source=null;planFile=reference=projectRoot=null;
        canvas.Reset();files.Text="";search.Clear();caption.Text="节点图";
        details.Text="蓝色为流程，绿色为数据，红色虚线为缺少的连接。";
        Color(note,"视图已清空，磁盘文件保持不变。");
        generate.IsEnabled=compare.IsEnabled=false;
    }
    private void Pick(string kind)
    {
        string root=CurrentRoot();
        bool json=kind=="plan";
        var dlg=new OpenFileDialog{Title=json?"选择 BetterUGC 连线方案":kind=="compare"?"选择从编辑器导出的 GIA":"选择单张实体节点图",
            InitialDirectory=root,Filter=json?"连线方案|*.json":"单张 GIA|*.gia",CheckFileExists=true};
        if(dlg.ShowDialog(owner)!=true)return;
        string rel=Path.GetRelativePath(root,dlg.FileName);
        if(root!=projectRoot)Clear();
        Open(kind,rel);
    }

    internal void Open(string kind,string relative)
    {
        var cfg=Store.Load().Settings;
        if(kind=="compare")
        {
            if(plan==null||source==null)throw GraphPlan.Bad("请先加载连线方案和草稿。");
            var actual=GiaGraph.Load(cfg,relative);
            var report=GraphReadback.Compare(plan,source,actual);
            ShowReport(report,Path.GetFileName(relative)+"   ·   "+actual.Sha256[..10]);
            return;
        }
        if(kind=="plan")
        {
            var loaded=GraphPlan.Open(cfg,JsonSerializer.SerializeToElement(new{planFile=relative}));
            plan=loaded;planFile=relative;
            if(source?.Name!=loaded.Name){source=null;reference=null;}
        }
        else
        {
            var loaded=GiaGraph.Load(cfg,relative);
            source=loaded;reference=relative;
            if(plan?.Name!=loaded.Name){plan=null;planFile=null;}
        }
        projectRoot=Workspace.Projects(cfg);
        var picture=plan??FromGraph(source!);
        canvas.Show(picture);
        caption.Text=$"{picture.Name}   ·   {picture.Nodes.Length} 个节点   {picture.Wires.Length} 条线";
        files.Text="方案   "+(planFile??"未加载")+"        草稿   "+(reference??"未加载");
        details.Text="蓝色为流程，绿色为数据，红色虚线为缺少的连接。单击节点可查看端口和相邻连接。";
        generate.IsEnabled=compare.IsEnabled=false;
        if(plan!=null&&source!=null)
        {
            var report=GraphReadback.Compare(plan,source,source);
            ShowReport(report,"草稿");
            compare.IsEnabled=true;
            generate.IsEnabled=report.Missing.Length>0&&report.Unexpected.Length+report.Variables.Length+
                report.Constants.Length+report.NodeTypes.Length==0;
        }
        else Color(note,source==null?"选中同名的单图 GIA 后可以补线或比对导出结果。":
            $"图编号 {source.Guid}   ·   {(source.Mode=="classic"?"经典":"超限")}   ·   {source.Variables.Count} 个变量   ·   仅显示实际使用的端口。");
    }
    private void ShowReport(GraphReadback.Report report,string title)
    {
        var diff=report.Unexpected.Concat(report.Variables).Concat(report.Constants).Concat(report.NodeTypes).Take(5);
        canvas.Show(plan!,report.Missing);
        string state=report.Passed?"核对通过":$"缺 {report.Missing.Length} 条   多 {report.Unexpected.Length} 条   变量差异 {report.Variables.Length}   其他差异 {report.Constants.Length+report.NodeTypes.Length}";
        Color(note,$"{title}   ·   {state}    {string.Join("，",diff)}",report.Passed?"Success":"Warning");
    }
    private async Task Write()
    {
        if(busy||plan==null||source==null||projectRoot==null||planFile==null||reference==null)return;
        busy=true;
        try
        {
            if(projectRoot!=CurrentRoot())throw GraphPlan.Bad("项目目录已变化，请重新打开。");
            var dialog=new SaveFileDialog{InitialDirectory=projectRoot,Title="另存补线稿（仅新建）",FileName=Path.GetFileNameWithoutExtension(reference)+"-补线-"+DateTime.Now.ToString("HHmmss")+".gia",
                DefaultExt=".gia",Filter="节点图|*.gia",OverwritePrompt=false};
            if(dialog.ShowDialog(owner)!=true)return;
            var path=Path.GetRelativePath(projectRoot,dialog.FileName);
            if(path!=Path.GetFileName(dialog.FileName)||File.Exists(dialog.FileName))
                throw GraphPlan.Bad("请在项目目录根部选择未使用的 .gia 文件名。");
            var settings=Store.Load().Settings;
            if(projectRoot!=Workspace.Projects(settings))throw GraphPlan.Bad("项目目录已变化。");
            var args=JsonSerializer.SerializeToElement(new {operation="patch",planFile,reference,output=path,
                approval=GraphFiles.Approval(plan,source)});
            var write=await Task.Run(()=>GraphFiles.Execute(settings,args,true,CancellationToken.None));
            if(!write.Succeeded)throw GraphPlan.Bad("生成后回读差异未通过，请核对。");
            var actual=GiaGraph.Load(settings,path);
            ShowReport(GraphReadback.Compare(plan,source,actual),path+"   ·   离线回读");
        }
        catch(Exception ex){Color(note,CageException.From(ex).Display,"Warning");}
        finally{busy=false;}
    }
    internal static GraphPlan FromGraph(GiaGraph graph)
    {
        static string Id(int node)=>"n"+node;
        static string Type(int kind)=>kind is 1 or 2?"流程":"数据";
        static string Name(GiaGraph.Terminal term)=>Type(term.Kind)+" #"+term.Index;
        var ends=graph.Edges.SelectMany(e=>new[]{e.Source,e.Destination}).Distinct().ToLookup(p=>p.Node);
        GraphPlan.Pin[] Pins(int id,bool input)=>ends[id].Where(p=>(p.Kind is 1 or 3)==input)
            .OrderBy(p=>p.Kind).ThenBy(p=>p.Index).Select((p,i)=>new GraphPlan.Pin(Name(p),Type(p.Kind),p.Kind,p.Index,i+1)).ToArray();
        var nodes=graph.Nodes.Values.Select(n=>new GraphPlan.Card(Id(n.Id),GraphReadback.TypeName(n.Type),n.X,n.Y,
            Pins(n.Id,true),Pins(n.Id,false),[],n.Type)).ToArray();
        var wires=graph.Edges.Select((e,i)=>new GraphPlan.Connection(i,Id(e.Source.Node),Name(e.Source),
            Id(e.Destination.Node),Name(e.Destination),Type(e.Source.Kind))).ToArray();
        return new GraphPlan(graph.Name,nodes,wires,[],graph.Sha256);
    }
}
