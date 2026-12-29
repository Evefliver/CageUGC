using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CageUGC;

internal static class GameLaunchUiTests
{
    // Standalone layout check. No main window, session pipe, desktop input or game.
    internal static Task Run(string output)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                if (Directory.Exists(output) || Directory.Exists(Store.Root))
                    throw new InvalidOperationException("Use a fresh test output directory.");
                Directory.CreateDirectory(output);
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Ui.Install(app);
                app.Startup += async (_, _) =>
                {
                    try
                    {
                        var root = Path.Combine(Store.Root, "sample");
                        string data = Path.Combine(root, "games", "Genshin Impact Game", "YuanShen_Data");
                        Directory.CreateDirectory(data);
                        var player = Path.Combine(Path.GetDirectoryName(data)!, "YuanShen.exe");
                        var launcher = Path.Combine(root, "launcher.exe");
                        foreach (var file in new[] { player, launcher, Path.Combine(data, "globalgamemanagers") })
                            File.WriteAllText(file, "fixture");
                        var old = new Settings { Game = launcher, DisplayWidth = 1920 };
                        Store.Save(old);
                        var editor = new SettingsWindow(Store.Load().Settings);
                        bool saved = false;
                        editor.PageSaved = () => saved = true;
                        var page = (FrameworkElement)editor.Content;
                        void Layout(FrameworkElement visual, double width, double height)
                        {
                            visual.Measure(new Size(width,height));
                            visual.Arrange(new Rect(0,0,width,height));
                            visual.UpdateLayout();
                        }
                        editor.Content = null;
                        var bg = new Border { Background = Ui.Brush("Canvas"), Child = page };
                        Layout(bg, 880, 720);
                        var field = Children<TextBox>(page).Single(x => x.Text == launcher);
                        field.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                        Button Find(string name) => Children<Button>(page).Single(b => Equals(b.Content, name));
                        var apply = Find("使用检测到的主程序");
                        for(int i=0; i<60 && apply.Visibility!=Visibility.Visible; i++) await Task.Delay(40);
                        if(apply.Visibility!=Visibility.Visible || Store.Load().Settings.Game!=launcher)
                            throw new Exception("missing suggestion or unintended settings change");
                        Layout(bg,880,720);
                        CodeDeskTests.Capture(bg,Path.Combine(output,"settings.png"));
                        var plan = GameLocation.Resolve(launcher);
                        var warning = MainWindow.GamePathDialog(null,plan);
                        var body = (FrameworkElement)warning.Content;
                        warning.Content = null;
                        var panel = new Border { Background = Ui.Brush("Canvas"), Child = body };
                        Layout(panel,560,438);
                        if(Children<Button>(panel).Count()!=3)throw new Exception("launcher choices missing");
                        CodeDeskTests.Capture(panel,Path.Combine(output,"warning.png"));
                        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if(field.Text!=player || Store.Load().Settings.Game!=launcher)throw new Exception("previewed choice");
                        Find("保存设置").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var current = Store.Load().Settings;
                        if (!saved || current.Game!=player || current.DisplayWidth!=1920 || GameLocation.Resolve(current.Game).Warning!=null)
                            throw new Exception("corrected game not persisted");
                        Console.WriteLine(JsonSerializer.Serialize(new { saved, warning=true, buttons=3, corrected=Path.GetFileName(current.Game) }));
                    }
                    catch(Exception error){done.TrySetException(error);}
                    finally{app.Shutdown();}
                };
                app.Run();
                done.TrySetResult();
            }
            catch(Exception error){done.TrySetException(error);}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static IEnumerable<T> Children<T>(DependencyObject obj) where T:DependencyObject
    {
        if (obj is T child) yield return child;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
            foreach (var nested in Children<T>(VisualTreeHelper.GetChild(obj, i))) yield return nested;
    }
}
