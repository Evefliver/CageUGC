using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CageUGC;

internal static class StudioUi
{
    internal static TextBlock Title(string text)=>Ui.Style(new TextBlock {Text=text,Margin=new(0,1,0,5),TextWrapping=TextWrapping.Wrap},"SectionTitle");
    internal static TextBlock Note(string text="")=>Ui.Style(new TextBlock {Text=text,Margin=new(0,2,0,8),TextWrapping=TextWrapping.Wrap},"Secondary");
    internal static Button Button(string text,Action click,bool primary=false)
    {
        var button=new Button {Content=text,Padding=new(12,6,12,6),Margin=new(0,0,7,7),MinHeight=31};
        if(primary)Ui.Style(button,"Primary");
        button.Click+=(_,_)=>click();
        return button;
    }
    internal static WrapPanel Row(params UIElement[] elements)
    {
        var row=new WrapPanel();
        foreach(var item in elements)row.Children.Add(item);
        return row;
    }
    internal static StackPanel Stack(params UIElement[] elements)
    {
        var panel=new StackPanel();
        foreach(var item in elements)panel.Children.Add(item);
        return panel;
    }
    internal static Border Card(params UIElement[] elements)=>Ui.Style(new Border {Child=Stack(elements),Margin=new(0,0,0,10)},"PaddedCard");
    internal static ScrollViewer Scroll(UIElement element)=>new(){Content=element,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Padding=new(0,1,5,2)};
    internal static void Dock(DockPanel panel,UIElement child,Dock position=System.Windows.Controls.Dock.Top)
    {DockPanel.SetDock(child,position);panel.Children.Add(child);}
    internal static BitmapImage Image(byte[] bytes,int width=0)
    {
        using var data=new MemoryStream(bytes);
        var image=new BitmapImage();
        image.BeginInit();image.StreamSource=data;
        if(width>0)image.DecodePixelWidth=width;
        image.CacheOption=BitmapCacheOption.OnLoad;
        image.EndInit();image.Freeze();
        return image;
    }
    internal static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        using var process=Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"))
            {UseShellExecute=false,ArgumentList={folder}});
    }
    internal static void Color(TextBlock block,string text,string resource="Muted")
    {
        block.Text=text;block.SetResourceReference(TextBlock.ForegroundProperty,resource);
    }
}
