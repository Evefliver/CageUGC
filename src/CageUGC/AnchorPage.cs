using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static CageUGC.StudioUi;

namespace CageUGC;

internal sealed class TargetCanvas : FrameworkElement
{
    private bool dragging;
    private Point origin;
    private FrameRegion? selected;
    internal FrameRegion? Region=>selected;
    internal Action? SelectionChanged;
    private BitmapSource? image;
    private ActivityTrace.Trace? action;
    private readonly bool interactive;
    internal TargetCanvas(bool editable=false)
    {
        ClipToBounds=true;interactive=editable;
        if(!editable)return;
        Cursor=Cursors.Cross;
        MouseLeftButtonDown+=(_,e)=>
        {
            var p=e.GetPosition(this);
            if(image==null||!Bounds.Contains(p))return;
            dragging=CaptureMouse();
            origin=p;selected=null;InvalidateVisual();
        };
        MouseMove+=(_,e)=>{if(dragging)Select(e.GetPosition(this));};
        MouseLeftButtonUp+=(_,e)=>
        {
            if(!dragging)return;
            Select(e.GetPosition(this));dragging=false;ReleaseMouseCapture();SelectionChanged?.Invoke();
        };
        LostMouseCapture+=(_,_)=>dragging=false;
    }
    private Rect Bounds
    {
        get
        {
            if(image==null||ActualWidth<1||ActualHeight<1)return Rect.Empty;
            double z=Math.Min(ActualWidth/image.PixelWidth,ActualHeight/image.PixelHeight);
            double w=image.PixelWidth*z,h=image.PixelHeight*z;
            return new((ActualWidth-w)/2,(ActualHeight-h)/2,w,h);
        }
    }
    internal static FrameRegion? Selection(Rect b,Point a,Point c)
    {
        if(b.Width<=0||b.Height<=0||!b.Contains(a))return null;
        var tile=Rect.Intersect(new Rect(a,c),b);
        if(tile.Width<4||tile.Height<4)return null;
        return new((tile.Left-b.Left)/b.Width,(tile.Top-b.Top)/b.Height,tile.Width/b.Width,tile.Height/b.Height);
    }
    private void Select(Point end){selected=Selection(Bounds,origin,end);InvalidateVisual();}
    internal void Show(BitmapSource? source,ActivityTrace.Trace? trace=null)
    {
        image=source;action=trace;
        if(!dragging)selected=null;
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawRectangle(Ui.Brush("Canvas"),null,new Rect(RenderSize));
        var b=Bounds;
        if(image==null||b.IsEmpty)
        {
            var title=new FormattedText(interactive?"采集当前窗口后，在画面上拖出识别区域":"点击「显示画面」查看分身前台",
                System.Globalization.CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Microsoft YaHei UI"),14,
                Ui.Brush("Muted"),VisualTreeHelper.GetDpi(this).PixelsPerDip){MaxTextWidth=Math.Max(1,ActualWidth-32)};
            dc.DrawText(title,new Point(Math.Max(8,(ActualWidth-title.Width)/2),Math.Max(4,(ActualHeight-title.Height)/2)));
            return;
        }
        dc.DrawImage(image,b);
        if(selected is { } s)
        {
            var at=new Rect(b.X+s.X*b.Width,b.Y+s.Y*b.Height,s.Width*b.Width,s.Height*b.Height);
            var shade=new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(b),new RectangleGeometry(at));
            dc.DrawGeometry(new SolidColorBrush(System.Windows.Media.Color.FromArgb(132,8,15,26)),null,shade);
            dc.DrawRectangle(null,new Pen(Brushes.White,3),at);dc.DrawRectangle(null,new Pen(Brushes.DodgerBlue,1.6),at);
        }
        if(action is {X:double x,Y:double y})
        {
            var point=new Point(b.X+x*b.Width,b.Y+y*b.Height);
            dc.DrawEllipse(null,new Pen(Brushes.Black,5),point,10,10);
            dc.DrawEllipse(null,new Pen(Brushes.Gold,2.8),point,10,10);
            dc.DrawEllipse(Brushes.White,null,point,2.4,2.4);
        }
    }
}

internal sealed class AnchorPage
{
    internal readonly DockPanel Root=new(){Margin=new(13)};
    private readonly TargetCanvas image=new(true);
    private readonly TextBlock readout=Note("截图只留在本页，保存锚点时只保存选区。"),message=Note();
    private readonly TextBox name=new(){Width=152,MaxLength=48,Margin=new(0,0,8,7),ToolTip="给选区起一个名称"};
    private readonly ComboBox anchors=new(){Width=202,Margin=new(0,0,8,7),DisplayMemberPath="Name"};
    private readonly Slider slider=new(){Minimum=60,Maximum=99,Value=90,TickFrequency=1,IsSnapToTickEnabled=true,Width=115,Margin=new(0,4,5,7)};
    private byte[]? data;
    private readonly LabPage lab;
    private LabPage.Target? original;
    internal AnchorPage(LabPage lab)
    {
        this.lab=lab;
        var threshold=Note("90%");
        slider.ValueChanged+=(_,_)=>threshold.Text=$"{slider.Value:0}%";
        Dock(Root,Row(Button("采集前台",()=>_=Capture(),true),name,Note("匹配门槛  "),slider,threshold,
            Button("保存新锚点",Save),Button("复制区域",CopyRegion)));
        Dock(Root,Row(anchors,Button("用当前画面测试",()=>_=Test()),Button("生成等待步骤",MakeStep),Button("清空画面",Clear)));
        Dock(Root,readout);
        Dock(Root,message,System.Windows.Controls.Dock.Bottom);
        Root.Children.Add(image);
        image.SelectionChanged+=()=>
        {
            if(image.Region is { } r)readout.Text="相对坐标与宽高   "+AsJson(r);
            else readout.Text="请在图上拖出大一点的选区。";
        };
        Root.Loaded+=(_,_)=>Load();
    }
    private static string AsJson(FrameRegion s)=>JsonSerializer.Serialize(new[]{s.X,s.Y,s.Width,s.Height}.Select(x=>Math.Round(x,6)));
    private void Load(string? pick=null)
    {
        pick??=(anchors.SelectedItem as AnchorDef)?.Name;
        var values=Anchors.Load().OrderBy(a=>a.Name).ToArray();anchors.ItemsSource=values;
        anchors.SelectedItem=values.FirstOrDefault(a=>a.Name==pick)??values.FirstOrDefault();
    }
    private void Clear(){data=null;original=null;image.Show(null);readout.Text="截图已清空。";}
    internal async Task Capture()
    {
        try
        {
            var target=await lab.Foreground();
            var bytes=await lab.Frame(target,false);
            var bitmap=StudioUi.Image(bytes);
            original=target;data=bytes;
            image.Show(bitmap);
            readout.Text=$"{bitmap.PixelWidth} × {bitmap.PixelHeight}   ·   拖动选择稳定的图标或文字";
            Color(message,"已采集 "+target.Process,"Success");
        }
        catch(Exception ex){Color(message,CageException.From(ex).Display,"Warning");}
    }
    private void CopyRegion()
    {
        try
        {
            if(image.Region==null)throw new CageException("CG350","请先框选区域。");
            Clipboard.SetText(AsJson(image.Region.Value));Color(message,"已复制 region 数组。","Success");
        }
        catch(Exception ex){Color(message,CageException.From(ex).Display,"Warning");}
    }
    private void Save()
    {
        try
        {
            if(original==null||data==null||image.Region is not { } s)throw new CageException("CG350","请先采集前台并框选区域。");
            using var input=new MemoryStream(data);
            using var source=new System.Drawing.Bitmap(input);
            Anchors.SavePicture(source,original.Title,name.Text,[s.X,s.Y,s.Width,s.Height],slider.Value/100);
            Load(name.Text.Trim());
            Color(message,"已保存选区。切到其他画面后再测试一次，可检查是否误触。","Success");
        }
        catch(Exception ex){Color(message,CageException.From(ex).Display,"Warning");}
    }
    private async Task Test()
    {
        if(anchors.SelectedItem is not AnchorDef expected)return;
        try
        {
            var target=await lab.Foreground();
            var result=await lab.Call(new {action="match",window=target.Window,anchor=expected.Name});
            var data=JsonSerializer.Deserialize<JsonElement>(result.Text);
            bool titleOk=Mcp.Flag(data,"visible")==true;
            double match=Mcp.Dbl(data,"score")??0;
            Color(message,!titleOk?"窗口标题不匹配。":$"{expected.Name}   ·   相似度 {match:P1}   门槛 {expected.Threshold:P1}   ·   "+
                (match>=expected.Threshold?"命中":"未命中"),match>=expected.Threshold?"Success":"Warning");
        }
        catch(Exception ex){Color(message,CageException.From(ex).Display,"Warning");}
    }
    private void MakeStep()
    {
        if(anchors.SelectedItem is not AnchorDef selected)return;
        lab.UseSteps(new[]{new{action="waitAnchor",anchor=selected.Name,timeoutMs=5000}});
    }
}
