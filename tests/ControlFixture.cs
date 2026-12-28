using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CageUGC;

// Opt-in child-session test surface. Only fixture events are recorded.
internal static class ControlFixture
{
    internal static Task Run()
    {
        Sessions.RequireInteractive();
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application();
                var canvas = new Canvas { Background = Brushes.White, Focusable = true };
                var window = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    Width = 800, Height = 500, Left = 100, Top = 100, Content = canvas,
                    Title = "CageUGC Control Fixture"
                };
                // This window tests physical game controls. It has no text fields.
                // Keep the child's input method unchanged outside of the fixture.
                InputMethod.SetIsInputMethodEnabled(window, false);
                InputMethod.SetIsInputMethodEnabled(canvas, false);
                string log = Path.Combine(AppContext.BaseDirectory, $"fixture-{Environment.ProcessId}.txt");
                var clock = Stopwatch.StartNew();
                void Write(string action) => File.AppendAllText(log, $"{clock.ElapsedMilliseconds} {action}\n");
                void Add(FrameworkElement element, int x, int y)
                {
                    Canvas.SetLeft(element, x);
                    Canvas.SetTop(element, y);
                    canvas.Children.Add(element);
                }
                var number = new TextBlock { FontSize = 50, Text = "0" };
                var signal = new Border { Width = 200, Height = 100, Background = Brushes.Black };
                var advance = new Button { Content = "Advance", FontSize = 24, Width = 200, Height = 100 };
                Add(advance, 100, 50);
                Add(number, 360, 55);
                for (int i = 0; i < 2; i++)
                {
                    var twin = new Button { Content = "Twin", Width = 100, Height = 40 };
                    twin.Click += (_, _) => Write("wrong-target");
                    Add(twin, 500 + i * 120, 350);
                }
                Add(signal, 100, 200);
                Add(new LabelPixels(), 400, 200);
                int count = 0;
                advance.Click += (_, _) => { number.Text = (++count).ToString(); Write("increment"); };
                signal.MouseLeftButtonDown += (_, _) => Write("anchor");
                canvas.PreviewMouseLeftButtonDown += (_, e) =>
                {
                    var p = e.GetPosition(canvas);
                    if (p.X >= 400 && p.X <= 680 && p.Y >= 200 && p.Y <= 300) Write("ocr");
                };
                window.PreviewKeyDown += async (_, e) =>
                {
                    if (e.IsRepeat) return;
                    Write("down-" + e.Key);
                    switch (e.Key)
                    {
                        case Key.F3: signal.Background = Brushes.Black; break;
                        case Key.F4: signal.Background = Brushes.White; break;
                        case Key.F5: window.Width = window.Width == 800 ? 920 : 800; break;
                        case Key.F6:
                            window.WindowState = WindowState.Minimized;
                            await Task.Delay(800);
                            window.WindowState = WindowState.Normal;
                            window.Activate();
                            break;
                        // The UIA test leaves the Advance button focused. Switch back
                        // to the keyboard-only surface for playtest controls.
                        case Key.F7: Keyboard.Focus(canvas); break;
                        case Key.F8:
                            await Task.Delay(200);
                            signal.Background = Brushes.Black;
                            Write("signal");
                            break;
                        case Key.F12: window.Close(); break;
                    }
                };
                window.PreviewKeyUp += (_, e) => Write("up-" + e.Key);
                window.Loaded += (_, _) => { window.Activate(); Write("ready"); };
                app.Run(window);
                done.TrySetResult();
            }
            catch (Exception e) { done.TrySetException(e); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private sealed class LabelPixels : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            var label = new FormattedText("MANGO", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Arial"), 54, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(label, new Point(0, 10));
        }
        internal LabelPixels() { Width = 280; Height = 100; }
    }
}
