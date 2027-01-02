using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Shapes;
namespace CageUGC;
internal static class RegionPicker
{
    internal static MediaReply Pick()
    {
        var canvas=new Canvas{Background=new SolidColorBrush(Color.FromArgb(48,0,20,45))};
        var win=new Window{WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,
            WindowState=WindowState.Maximized,Left=0,Top=0,ShowInTaskbar=false,Topmost=true,Content=canvas,Cursor=Cursors.Cross};
        var rect=new Rectangle{Stroke=Brushes.DeepSkyBlue,StrokeThickness=2};
        var text=new TextBlock{Text="拖动框选录制范围 · Esc 取消",Padding=new Thickness(10),Background=Brushes.MidnightBlue,Foreground=Brushes.White};
        canvas.Children.Add(rect);canvas.Children.Add(text);
        string area="";Point first=new();bool dragging=false;
        win.KeyDown+=(_,e)=>{if(e.Key==Key.Escape)win.Close();};
        canvas.MouseLeftButtonDown+=(_,e)=>{first=e.GetPosition(canvas);dragging=true;canvas.CaptureMouse();};
        canvas.MouseMove+=(_,e)=>{
            if(!dragging)return;
            Rect box=new(first,e.GetPosition(canvas));var dpi=VisualTreeHelper.GetDpi(win);
            Canvas.SetTop(rect,box.Y);Canvas.SetLeft(rect,box.X);rect.Width=box.Width;rect.Height=box.Height;
            int w=(int)(box.Width*dpi.DpiScaleX),h=(int)(box.Height*dpi.DpiScaleY);
            area=w>=2&&h>=2?$"{(int)(box.X*dpi.DpiScaleX)},{(int)(box.Y*dpi.DpiScaleY)},{w},{h}":"";
            text.Text=area;
        };
        canvas.MouseLeftButtonUp+=(_,_)=>{if(dragging){canvas.ReleaseMouseCapture();win.DialogResult=true;}};
        return new("selected",win.ShowDialog()==true?area:"");
    }
}
