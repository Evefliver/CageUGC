using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CageUGC;
internal static class MediaUiCheck
{
    internal static void Run(string folder)
    {
        Exception? fault=null;
        var thread=new Thread(()=>{
            try{
                Directory.CreateDirectory(folder);
                var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                Ui.Install(app);
                Ui.ApplyTheme(AppearanceMode.Resolve(new Settings(),false));
                var window=new MediaWindow();
                var body=(DockPanel)window.Content;
                var tabs=body.Children.OfType<TabControl>().Single();
                for(int i=0;i<4;i++){
                    tabs.SelectedIndex=i;
                    var size=new Size(740,695);body.Measure(size);body.Arrange(new Rect(size));body.UpdateLayout();
                    var image=new RenderTargetBitmap(740,695,96,96,PixelFormats.Pbgra32);
                    image.Render(body);
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
                    using var stream=File.Create(Path.Combine(folder,$"tab-{i}.png"));encoder.Save(stream);
                }
                app.Shutdown();
            }catch(Exception ex){fault=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(fault!=null)throw fault;
    }
}
