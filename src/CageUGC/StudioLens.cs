using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static CageUGC.StudioUi;

namespace CageUGC;

// The image and the input surface share the same arranged bounds, including when
// zoomed or scrolled. Coordinates sent to the editor are original image pixels.
internal sealed class StudioLens
{
    internal readonly Window Shell=Ui.Style(new Window{Title="2D 模拟器 · 同步预览",Width=1340,Height=860,
        MinWidth=660,MinHeight=390,WindowStartupLocation=WindowStartupLocation.CenterScreen},"WindowChrome");
    private readonly ScrollViewer scroll=new(){HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,CanContentScroll=false};
    private readonly Grid surface=new(){HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    private readonly Image picture=new(){Stretch=Stretch.Fill,SnapsToDevicePixels=true};
    private readonly Canvas sketch=new(){IsHitTestVisible=false};
    private readonly TextBlock caption=Note(),scale=Note(),reason=Note();
    private readonly Border recovery=new(){Padding=new(24),CornerRadius=new(10),MaxWidth=480,
        VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,Visibility=Visibility.Collapsed};
    private readonly ComboBox mode=new(){ItemsSource=new[]{"圈选","箭头","指点","平移"},SelectedIndex=0,MinWidth=88,Margin=new(0,0,8,7)};
    private Point? anchor;
    private double horizontal,vertical;
    private int percent;
    private readonly Func<string,int,int,int,int,Task> draw;
    internal bool Visible=>Shell.IsVisible&&Shell.WindowState!=WindowState.Minimized;

    internal StudioLens(Func<string,int,int,int,int,Task> draw,Action focus)
    {
        this.draw=draw;
        WindowSizing.Attach(Shell);
        var body=new DockPanel{Background=Ui.Brush("Canvas"),LastChildFill=true,Margin=new(10)};
        Shell.Content=body;
        var header=Row(mode,Button("撤销",()=>_=Apply("undo")),Button("清空",()=>_=Apply("clear")),
            Button("适应",()=>Zoom(0)),Button("原大",()=>Zoom(100)),Button("－",()=>Step(-1)),Button("＋",()=>Step(1)),
            Button("回到编辑器",focus),Button("关闭",Shell.Close),scale);
        DockPanel.SetDock(header,System.Windows.Controls.Dock.Top);body.Children.Add(header);
        DockPanel.SetDock(caption,System.Windows.Controls.Dock.Bottom);body.Children.Add(caption);
        RenderOptions.SetBitmapScalingMode(picture,BitmapScalingMode.HighQuality);
        surface.Children.Add(picture);surface.Children.Add(sketch);scroll.Content=surface;
        var stage=new Grid();
        stage.Children.Add(scroll);
        recovery.SetResourceReference(Border.BackgroundProperty,"Surface");
        recovery.SetResourceReference(Border.BorderBrushProperty,"Line");
        recovery.BorderThickness=new(1);
        recovery.Child=Stack(Title("等待模拟器画面"),reason,Button("回到编辑器",focus,true));
        stage.Children.Add(recovery);body.Children.Add(stage);
        scroll.SizeChanged+=(_,_)=>Layout();
        Shell.DpiChanged+=(_,_)=>Shell.Dispatcher.InvokeAsync(Layout);
        Shell.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape){Cancel();e.Handled=true;}
            if(e.Key==Key.Z&&Keyboard.Modifiers==ModifierKeys.Control){_=Apply("undo");e.Handled=true;}
        };
        scroll.PreviewMouseWheel+=(_,e)=>{if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)){Step(Math.Sign(e.Delta));e.Handled=true;}};
        picture.MouseLeftButtonDown+=(_,e)=>{
            if(picture.Source==null)return;
            anchor=e.GetPosition(mode.SelectedIndex==3?scroll:picture);
            horizontal=scroll.HorizontalOffset;vertical=scroll.VerticalOffset;picture.CaptureMouse();e.Handled=true;
        };
        picture.LostMouseCapture+=(_,_)=>{anchor=null;sketch.Children.Clear();};
        picture.MouseMove+=(_,e)=>{
            if(anchor is not Point a)return;
            if(mode.SelectedIndex==3){
                var delta=e.GetPosition(scroll)-a;
                scroll.ScrollToHorizontalOffset(horizontal-delta.X);scroll.ScrollToVerticalOffset(vertical-delta.Y);return;
            }
            var b=e.GetPosition(picture);
            sketch.Children.Clear();
            System.Windows.Shapes.Shape shape;
            if(mode.SelectedIndex==1)shape=new System.Windows.Shapes.Line{X1=a.X,Y1=a.Y,X2=b.X,Y2=b.Y};
            else
            {
                shape=new System.Windows.Shapes.Ellipse{Width=Math.Max(2,Math.Abs(a.X-b.X)),Height=Math.Max(2,Math.Abs(a.Y-b.Y))};
                Canvas.SetLeft(shape,Math.Min(a.X,b.X));Canvas.SetTop(shape,Math.Min(a.Y,b.Y));
            }
            shape.Stroke=Brushes.OrangeRed;shape.StrokeThickness=2;sketch.Children.Add(shape);
        };
        picture.MouseLeftButtonUp+=(_,e)=>{
            if(anchor is not Point a||picture.Source is not BitmapSource img)return;
            var b=e.GetPosition(picture);Cancel();
            if(mode.SelectedIndex==3)return;
            var kind=mode.SelectedIndex==2||(a-b).Length<4?"point":mode.SelectedIndex==1?"arrow":"circle";
            int X(double n)=>Pixel(n,picture.ActualWidth,img.PixelWidth);
            int Y(double n)=>Pixel(n,picture.ActualHeight,img.PixelHeight);
            _=Apply(kind,X(a.X),Y(a.Y),X(b.X),Y(b.Y));
        };
        mode.SelectionChanged+=(_,_)=>{Cancel();picture.Cursor=mode.SelectedIndex==3?Cursors.Hand:Cursors.Cross;};
        picture.Cursor=Cursors.Cross;
    }
    internal static int Pixel(double position,double size,int pixels)=>Math.Clamp((int)(position*pixels/Math.Max(1,size)),0,pixels-1);
    private async Task Apply(string kind,int x=0,int y=0,int u=0,int v=0)
    {
        try{await draw(kind,x,y,u,v);}
        catch(Exception e){caption.Text=e.Message;}
    }
    private void Cancel(){anchor=null;sketch.Children.Clear();picture.ReleaseMouseCapture();}
    private void Step(int delta)
    {
        if(picture.Source is not BitmapSource img)return;
        int current=percent==0?(int)Math.Round(100*picture.ActualWidth*VisualTreeHelper.GetDpi(Shell).DpiScaleX/img.PixelWidth):percent;
        Zoom(Math.Clamp(current+delta*25,25,400));
    }
    internal void Zoom(int value){Cancel();percent=value;Layout();}
    private void Layout()
    {
        if(picture.Source is not BitmapSource img)return;
        var dpi=VisualTreeHelper.GetDpi(Shell);
        double w=img.PixelWidth/dpi.DpiScaleX,h=img.PixelHeight/dpi.DpiScaleY;
        double factor=percent!=0?percent/100d:Math.Min(Math.Max(1,scroll.ActualWidth-3)/w,Math.Max(1,scroll.ActualHeight-3)/h);
        surface.Width=w*factor;surface.Height=h*factor;
        RenderOptions.SetBitmapScalingMode(picture,factor>=1.99&&Math.Abs(Math.Round(factor)-factor)<.001?
            BitmapScalingMode.NearestNeighbor:BitmapScalingMode.HighQuality);
        scale.Text=$"{img.PixelWidth} × {img.PixelHeight}  ·  {factor:P0}";
    }
    internal void Interrupted(string message,bool retain)
    {
        Cancel();
        if(!retain){picture.Source=null;scale.Text="";}
        recovery.Visibility=Visibility.Visible;
        reason.Text=message;
        caption.Text=picture.Source==null?"正在等待画面，连接恢复后自动继续。":"同步暂停 · 显示最后一帧，恢复后可以继续圈点。";
        picture.Opacity=.38;picture.IsHitTestVisible=false;
    }
    internal void Update(BitmapSource? frame,string message)
    {
        if(frame==null){Interrupted(message,false);return;}
        recovery.Visibility=Visibility.Collapsed;
        picture.Opacity=1;picture.IsHitTestVisible=true;
        bool resize=picture.Source is not BitmapSource last || frame.PixelWidth!=last.PixelWidth || frame.PixelHeight!=last.PixelHeight;
        if(resize)Cancel();
        caption.Text=message;
        picture.Source=frame;
        if(resize)Layout();
    }
}
