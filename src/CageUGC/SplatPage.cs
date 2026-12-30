using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed class SplatPage : IDisposable
{
    private readonly Window owner;
    private readonly ComboBox engines=new(){ItemsSource=new[]{"opt1-flash · 默认加速","opt1-plus · 优化前原版","opt1-pro · 实验性"},SelectedIndex=0,Width=185,Margin=new(0,0,6,7)};
    private readonly TextBlock trade=Note();
    private readonly ComboBox focus=new(){ItemsSource=new[]{"关闭关注","自动细节","手绘 / 混合配置"},SelectedIndex=1,MinWidth=136,Margin=new(0,0,7,7)};
    private readonly CheckBox original=new(){Content="使用原图尺寸",IsChecked=true,Margin=new(0,2,0,7)};
    private readonly TextBlock component=Note(),profileHint=Note("未选择关注配置"),extras=Note();
    private readonly TextBox interval=Field(50),lr=Field(1),lrEnd=new(){Width=86,Text="0.01",Margin=new(0,0,8,8)},blurMax=Field(255);
    private readonly Button install,offline,importFocus;
    private readonly StackPanel focusBox,advanced;
    private string? profile,restart,blur;
    private string Engine=>engines.SelectedIndex switch{1=>"opt1-plus",2=>"opt1-pro",_=>"opt1-flash"};
    private readonly Button run,cancel,editor,output,configure,launch,reuse,pick;
    private readonly CheckBox textLayer=new(){Content="保留可编辑文字（纯色底）",Margin=new(0,1,0,6)};
    private readonly CheckBox capture=new(){Content="额外生成试玩对照图（耗时较长）",Margin=new(0,1,0,6)};
    private readonly CheckBox create=new(){Content="生成独立工程并核对图元数量",Margin=new(0,5,0,6)};
    private readonly TextBlock source=Note("未选择图片"),result=Note("选择 PNG、JPG、BMP 或已有的 splats.json。"),
        badge=Note(),previewHint=Title("拟合预览");
    private readonly Image image=new(){Stretch=Stretch.Uniform};
    private readonly ComboBox views=new(){MinWidth=130,Margin=new(0,0,8,7)};
    private readonly TextBox count=Field(128),iterations=Field(400),refine=Field(180),batch=Field(32),
        bleed=Field(5),height=Field(900),seed=Field(73);
    private readonly ProgressBar busy=new(){Height=4,Visibility=Visibility.Collapsed,Margin=new(0,3,0,9)};
    private readonly Action<string> open;
    private readonly Dictionary<string,string> files=[];
    private string? input,folder,project;
    private CancellationTokenSource? job;
    private bool? ready;
    internal bool Busy=>job!=null;
    internal Grid Content {get;}=new(){Margin=new(14)};

    internal SplatPage(Window owner,Action<string> open,Action setup)
    {
        this.owner=owner;this.open=open;
        pick=Button("选择图片 / JSON",Choose,true);
        run=Button("开始拟合",()=>_=Fit(),true);
        cancel=Button("停止",()=>job?.Cancel());
        editor=Button("打开图元编辑器",()=>Try(()=>SplatJob.ShowEditor(Engine)));
        editor.ToolTip="完整 mw_splat 图形界面，opt1-pro（实验性）可绘制选区并保存关注配置";
        install=Button("安装",()=>_=Install(false));
        offline=Button("离线导入",()=>_=Install(true));
        offline.ToolTip="选择当前版本官方发布页的 opt1-flash 与 opt1-plus 合包或 opt1-pro（实验性）组件 ZIP";
        importFocus=Button("选择配置",()=>Try(()=>
        {
            if(PickFile("关注配置|*.json") is {} file)
            {
                profile=file;focus.SelectedIndex=2;
                profileHint.Text=Path.GetFileName(file);profileHint.ToolTip=file;
            }
        }));
        focusBox=Stack(Title("opt1-pro 关注区域 · 实验性"),Row(focus,importFocus),profileHint,
            Note("在图元编辑器里打开同一张图，点 Focus areas 标注，再用 Save JSON 导出。自动细节会增强纹理，不识别人脸。"));
        advanced=Stack(
            Row(Label("随机种子",seed),Label("重分布间隔",interval),Label("学习率",lr)),
            Row(Label("精修末值",lrEnd),Label("模糊上限",blurMax)),
            Row(Button("续拟合 JSON",()=>Try(()=>{restart=PickFile("图元|*.json")??restart;Enable();})),
                Button("模糊图",()=>Try(()=>{blur=PickFile("图片|*.png;*.bmp;*.jpg;*.jpeg")??blur;Enable();})),
                Button("清除",()=>{restart=blur=null;Enable();})),extras,
            Note("续拟合沿用 JSON 中的图元数。直接选择 JSON 只生成工程或 Lua。关闭原图尺寸将长边限制为 1600 像素。"));
        configure=Button("安装模拟器",setup);
        output=Button("查看结果",()=>Try(()=>OpenFolder(folder??SimulatorPackages.Jobs)));
        launch=Button("分身试玩",()=>Try(()=>open(project!)),true);
        reuse=Button("重做导出",()=>Try(()=>Select(Path.Combine(folder!,"splats.json"))));
        reuse.ToolTip="使用本次图元调整扩边、画布高度和每帧数量，不重新拟合";
        var left=new DockPanel{Margin=new(0,0,2,0)};
        Dock(left,Stack(Title("图片拟合与拼图"),Row(pick,editor),source));
        var actionBar=Stack(busy,Row(run,cancel,configure),result);
        actionBar.Margin=new(0,9,0,0);
        Dock(left,actionBar,System.Windows.Controls.Dock.Bottom);
        var expanded=Note("高级选项");
        expanded.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
        left.Children.Add(Scroll(Stack(
            Row(engines,install,offline),component,trade,focusBox,original,
            Row(Button("套用 5,000 档",()=>{count.Text="5000";iterations.Text="2000";refine.Text="6000";
                interval.Text="50";lr.Text="1";lrEnd.Text="0.01";seed.Text="0";original.IsChecked=true;
                blur=restart=null;Enable();})),
            Row(Label("图元数量",count),Label("拟合轮数",iterations),Label("精修轮数",refine)),
            Row(Label("每帧生成",batch),Label("画布高度",height),Label("扩边像素",bleed)),
            new Expander{Header=expanded,Content=advanced,Margin=new(0,2,0,7)},
            Note("按原图比例放入 1600 × 900 画布。接缝明显可上调扩边，轮廓变粗则下调。设为 0 保留原始大小。"),
            create,textLayer,capture,
            Note("图片只在本机处理，可拟合 4 至 10,000 个图元。项目和 Lua 保存在新目录，导入游戏后需核对模板索引。"),
            Button("所有历史结果",()=>Try(()=>OpenFolder(SimulatorPackages.Jobs))))));
        Content.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(330)});
        Content.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        source.TextTrimming=TextTrimming.CharacterEllipsis;source.TextWrapping=TextWrapping.NoWrap;
        var right=new DockPanel{Margin=new(10,0,0,0)};
        Dock(right,Row(views,reuse,output,launch));
        Dock(right,badge,System.Windows.Controls.Dock.Bottom);
        previewHint.HorizontalAlignment=HorizontalAlignment.Center;previewHint.VerticalAlignment=VerticalAlignment.Center;
        previewHint.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        var box=new Grid {ClipToBounds=true};
        box.Children.Add(previewHint);box.Children.Add(image);
        var matte=new Border{CornerRadius=new(10),Child=box,Padding=new(6)};
        matte.SetResourceReference(Border.BackgroundProperty,"Canvas");right.Children.Add(matte);
        views.SelectionChanged+=(_,_)=>Try(Display);
        Grid.SetColumn(right,1);
        Content.Children.Add(left);Content.Children.Add(right);
        Content.AllowDrop=true;
        Content.PreviewDragOver+=(_,e)=>{e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
        Content.Drop+=(_,e)=>
        {
            if(!Busy&&e.Data.GetData(DataFormats.FileDrop) is string[] {Length:>0} dropped)Try(()=>Select(dropped[0]));
            e.Handled=true;
        };
        engines.SelectionChanged+=(_,_)=>Enable();
        focus.SelectionChanged+=(_,_)=>Enable();
        create.Click+=(_,_)=>Enable();
        Enable();
    }
    internal void SyncSetup(bool installed)
    {
        if(ready!=installed)create.IsChecked=installed;
        ready=installed;
        Enable();
    }
    private void Enable()
    {
        bool json=input?.EndsWith(".json",StringComparison.OrdinalIgnoreCase)==true;
        run.Content=json?"生成工程 / Lua":"开始拟合";
        var id=Engine;
        bool installed=SplatPackages.Ready(id);
        string name=SplatPackages.Name(id);
        engines.IsEnabled=install.IsEnabled=offline.IsEnabled=!Busy;
        install.Content=installed?"重装":"安装";
        component.Text=installed?name+" 已安装":name+" 未安装 · 由你选择安装，已有 JSON 可直接导出";
        trade.Visibility=id!="opt1-pro"?Visibility.Visible:Visibility.Collapsed;
        trade.Text=id=="opt1-plus"?"与 opt1-flash 一起安装。使用优化前的算法，通常耗时更长。":"与 opt1-plus 一起安装。五档测试合计省时约 41%，结果可能有轻微差异。";
        focusBox.Visibility=id=="opt1-pro"&&!json?Visibility.Visible:Visibility.Collapsed;
        profileHint.Visibility=focus.SelectedIndex==2?Visibility.Visible:Visibility.Collapsed;
        focusBox.IsEnabled=advanced.IsEnabled=!Busy&&!json;
        original.IsEnabled=!Busy&&!json&&!(id=="opt1-pro"&&focus.SelectedIndex==2||blur!=null);
        if(!Busy&&!json&&!original.IsEnabled)original.IsChecked=true;
        extras.Text=string.Join("  ",new[]{restart==null?null:"续拟合 "+Path.GetFileName(restart),
            blur==null?null:"模糊图 "+Path.GetFileName(blur)}.Where(x=>x!=null));
        run.IsEnabled=!Busy&&input!=null&&(json||installed);
        cancel.Visibility=Busy?Visibility.Visible:Visibility.Collapsed;
        busy.Visibility=cancel.Visibility;busy.IsIndeterminate=Busy;
        editor.IsEnabled=!Busy&&installed;
        pick.IsEnabled=!Busy;
        launch.IsEnabled=!Busy&&project!=null;
        output.IsEnabled=reuse.IsEnabled=!Busy&&folder!=null;
        create.IsEnabled=!Busy&&ready==true;
        capture.IsEnabled=create.IsEnabled&&create.IsChecked==true;
        textLayer.IsEnabled=capture.IsEnabled&&!json;
        configure.Visibility=ready==true?Visibility.Collapsed:Visibility.Visible;
        count.IsEnabled=iterations.IsEnabled=refine.IsEnabled=seed.IsEnabled=!json&&!Busy;
        bleed.IsEnabled=batch.IsEnabled=height.IsEnabled=!Busy;
    }
    private static TextBox Field(int value)=>new(){Width=86,Text=value.ToString(),MaxLength=9,Margin=new(0,0,8,8)};
    private static StackPanel Label(string title,TextBox input)=>Stack(Note(title),input);
    private static int Number(TextBox input)=>int.TryParse(input.Text.Trim(),out int value)?value:throw new CageException("CG584","图元数量、轮数、种子、每帧数量和高度需要填写整数。");
    private void Try(Action task){try{task();}catch(Exception ex){Color(result,CageException.From(ex).Display,"Warning");}}
    private void Choose()=>Try(()=>
    {
        var dialog=new OpenFileDialog{Title="选择拟合素材或已有图元",Filter="图片与图元|*.png;*.jpg;*.jpeg;*.bmp;*.json"};
        if(dialog.ShowDialog(owner)==true)Select(dialog.FileName);
    });
    private void Select(string file)
    {
        if(!File.Exists(file)||new FileInfo(file).Length>48*1024*1024)throw new CageException("CG584","请选择小于 48 MB 的图片或图元数据。");
        bool json=Path.GetExtension(file).Equals(".json",StringComparison.OrdinalIgnoreCase);
        string message=json?$"已读入 {SplatPicture.Read(file).Splats.Length} 个图元，生成时跳过拟合。":"图片已选中，可调整参数后开始。";
        if(!json&&Path.GetExtension(file).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".bmp"))
            throw new CageException("CG584","不支持这种图片格式。");
        if(input!=null&&input!=file)
        {
            restart=blur=profile=null;profileHint.Text="未选择关注配置";profileHint.ToolTip=null;
        }
        input=file;folder=null;project=null;
        source.Text=Path.GetFileName(file);source.ToolTip=file;
        badge.Text="";image.Source=null;previewHint.Visibility=Visibility.Visible;
        Color(result,message);files.Clear();
        if(!json)files["原图"]=file;
        ShowChoices();Enable();
    }
    private void ShowChoices()
    {
        views.ItemsSource=files.Keys.ToArray();
        views.SelectedIndex=views.Items.Count-1;
    }
    private void Display()
    {
        if(views.SelectedItem is not string name||!files.TryGetValue(name,out string? file))return;
        using var stream=File.OpenRead(file);
        var preview=new System.Windows.Media.Imaging.BitmapImage();
        preview.BeginInit();preview.StreamSource=stream;preview.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        preview.DecodePixelWidth=1540;preview.EndInit();preview.Freeze();
        image.Source=preview;previewHint.Visibility=Visibility.Collapsed;
    }
    private string? PickFile(string filter)
    {
        var picker=new OpenFileDialog{Filter=filter};
        return picker.ShowDialog(owner)==true?picker.FileName:null;
    }
    private async Task Install(bool fromFile)
    {
        if(Busy)return;
        try
        {
            string id=Engine,name=SplatPackages.Name(id);
            var info=SplatPackages.Lookup(id);
            string? local=fromFile?PickFile($"{info.Archive}|*.zip"):null;
            if(fromFile&&local==null)return;
            if(!fromFile&&MessageBox.Show(owner,$"从 CageUGC 官方 GitHub 发布页下载并安装 {name}？\n{info.Build} · {info.Bytes/1048576d:0.0} MiB\n{(id=="opt1-pro"?"单独安装实验性工具。":"同时安装 opt1-flash 和 opt1-plus。")}保留工程。","安装图元工具",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
            using var op=new CancellationTokenSource();
            job=op;Enable();
            Color(result,"正在准备 "+name);
            var report=new Progress<UpdateStep>(step=>{if(job==op)Color(result,step.Label,"Accent");});
            await Task.Run(()=>SplatPackages.Install(id,local,report,op.Token),op.Token);
            Color(result,name+" 已安装并通过校验。","Success");
        }
        catch(OperationCanceledException){Color(result,"已取消安装。");}
        catch(Exception ex){Color(result,"未能安装。"+CageException.From(ex).Message+" 可从当前发布页下载组件 ZIP 后离线导入。","Warning");}
        finally{job=null;Enable();}
    }
    private static double DecimalValue(TextBox field)=>double.TryParse(field.Text.Trim(),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:
        throw new CageException("CG584","学习率需为数字，小数点请用英文句点。");
    private async Task Fit()
    {
        if(Busy||input==null)return;
        try
        {
            if(!double.TryParse(bleed.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out double pad))
                throw new CageException("CG584","请输入 0 到 8 的扩边像素。");
            bool json=Path.GetExtension(input).Equals(".json",StringComparison.OrdinalIgnoreCase);
            var options=new SplatOptions(json?128:Number(count),json?400:Number(iterations),json?180:Number(refine),Number(batch),
                json?73:Number(seed),Number(height),pad,Capture:capture.IsChecked==true,KeepText:textLayer.IsEnabled&&textLayer.IsChecked==true,
                Engine:Engine,OriginalSize:original.IsChecked==true,
                Redistribute:json?50:Number(interval),Lr:json?1:DecimalValue(lr),RefineTo:json?0.01:DecimalValue(lrEnd),
                Reuse:json?null:restart,Blur:json?null:blur,BlurMax:json?255:Number(blurMax),
                Focus:json||Engine!="opt1-pro"?"off":focus.SelectedIndex switch {
                    1=>"auto",2=>profile??throw new CageException("CG584","请先选择关注配置。"),_=>"off"});
            options.Validate();
            job=new();Enable();
            var stop=job.Token;
            var progress=new Progress<string>(text=>{if(Busy)Color(result,text,"Accent");});
            string src=input;
            bool build=create.IsChecked==true;
            Color(result,"正在准备图元…","Accent");
            var outcome=await Task.Run(()=>SplatJob.Run(src,options,build,progress,stop,(file,rows)=>owner.Dispatcher.InvokeAsync(
                ()=>Review(file,rows),System.Windows.Threading.DispatcherPriority.Normal,stop).Task),stop);
            folder=outcome.Folder();project=outcome.Project;
            files.Clear();
            foreach(var (name,path) in new[]{("原图","input.png"),("图元边界","render_outlined.png"),("拟合效果","render.png"),("模拟器实拍","simulator.png")})
            {
                string target=Path.Combine(folder,path);
                if(File.Exists(target))files[name]=target;
            }
            if(files.Count==0){image.Source=null;previewHint.Text="已生成图元脚本";previewHint.Visibility=Visibility.Visible;}
            ShowChoices();
            string quality=outcome.FitPsnr is { } psnr?$"    拟合 PSNR {psnr:0.0} dB":"";
            string engine=outcome.Engine=="json"?"JSON":SplatPackages.Name(outcome.Engine);
            badge.Text=$"{engine}    {outcome.Count} 个图元    {outcome.TextLayers} 个文字层    {outcome.Frames} 帧    共 {outcome.TotalMs/1000.0:0.0} 秒{quality}";
            Color(result,outcome.Warning??(project!=null?$"已生成独立工程，模板索引 {outcome.Template}。"+(outcome.TextLayers>0?"拟合预览只显示底图，请在分身试玩中检查文字。":options.KeepText?"未找到可靠的纯色底文字，已按原图拟合。":""):"已生成图元和 Lua。请填写图片模板编号。"),
                outcome.Warning==null?"Success":"Warning");
        }
        catch(OperationCanceledException){Color(result,"已停止。已有工程未改动。");}
        catch(Exception ex){Color(result,CageException.From(ex).Display,"Warning");}
        finally{job?.Dispose();job=null;Enable();}
    }
    private string[] Review(string file,SplatText[] rows)
    {
        var dialog=Ui.Dialog(owner,"校对可编辑文字",700,570);
        var panel=Ui.Page("校对可编辑文字","请对照图片修改识别结果。清空某一行即可保留这行原画，不拆成文本。");
        var preview=StudioUi.Image(File.ReadAllBytes(file));
        var inputs=rows.Select(row=>new TextBox{Text=row.Text,MaxLength=80,MinWidth=180}).ToArray();
        var lines=new StackPanel();
        for(int i=0;i<rows.Length;i++)
        {
            var line=rows[i];
            int x=Math.Max(0,(int)((line.X-line.Width/2)*preview.PixelWidth)-2),
                y=Math.Max(0,(int)((line.Y-line.Height/2)*preview.PixelHeight)-2);
            int w=Math.Min(preview.PixelWidth-x,(int)Math.Ceiling(line.Width*preview.PixelWidth)+5),
                h=Math.Min(preview.PixelHeight-y,(int)Math.Ceiling(line.Height*preview.PixelHeight)+5);
            var crop=new System.Windows.Media.Imaging.CroppedBitmap(preview,new Int32Rect(x,y,w,h));
            var item=new DockPanel{Margin=new(0,5,0,5)};
            Dock(item,new Image {Source=crop,Width=208,Height=50,Stretch=Stretch.Uniform,Margin=new(0,0,15,0)},System.Windows.Controls.Dock.Left);
            Dock(item,Note($"{line.Confidence:P0}"),System.Windows.Controls.Dock.Right);
            inputs[i].VerticalAlignment=VerticalAlignment.Center;
            inputs[i].Margin=new(0,0,15,0);
            item.Children.Add(inputs[i]);
            lines.Children.Add(item);
        }
        var buttons=Row(Button("继续拟合",()=>dialog.DialogResult=true,true),Button("取消",()=>dialog.DialogResult=false));
        buttons.HorizontalAlignment=HorizontalAlignment.Right;
        Dock(panel,buttons,System.Windows.Controls.Dock.Bottom);
        panel.Children.Add(Scroll(lines));dialog.Content=panel;
        if(dialog.ShowDialog()!=true)throw new OperationCanceledException();
        return inputs.Select(t=>t.Text.Trim()).ToArray();
    }
    public void Dispose()=>job?.Cancel();
}
