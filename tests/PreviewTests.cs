using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using CageUGC;

internal static class PreviewTests
{
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    // Opt-in desktop test. Run from a separate test install with no active clone.
    internal static Task Run(string? codeOutput = null)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                if (Sessions.Child() != null) throw new Exception("Use an idle desktop with no child session.");
                var app = new Application();
                Ui.Install(app);
                var original = Store.Load().Settings;
                Store.Save(original with { AutoConnectOnStart = false, AutoMinimizeOnOperation = true });
                var viewer = new MainWindow(false, false)
                {
                    ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Top = -20000, Left = -20000
                };
                void Toggle() => viewer.FocusPreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                void Check(string name, bool topmost, bool minimized)
                {
                    var native = (GetWindowLong(new WindowInteropHelper(viewer).Handle, -20) & 8) != 0;
                    if (viewer.Topmost != topmost || native != topmost || (viewer.WindowState == WindowState.Minimized) != minimized)
                        throw new Exception($"{name}: Topmost={viewer.Topmost}, WS_EX_TOPMOST={native}, state={viewer.WindowState}");
                    Console.WriteLine($"PASS {name}, WS_EX_TOPMOST={native}, state={viewer.WindowState}");
                }
                viewer.Loaded += async (_, _) =>
                {
                    try
                    {
                        void Choose(string label)
                        {
                            var prompt = app.Windows.OfType<Window>().Single(w => w != viewer && w.IsVisible);
                            if (prompt.ShowActivated || !prompt.Topmost) throw new Exception("prompt must not steal activation");
                            if (codeOutput != null) CodeDeskTests.Capture(prompt, Path.Combine(codeOutput, label + ".png"));
                            CodeDeskTests.Click(prompt, label);
                        }
                        viewer.ApplyPreviewSignal("begin");
                        Check("normal automation", false, true);
                        await Task.Delay(160);
                        Choose("保持最小化");
                        Check("keep minimized", false, true);
                        viewer.WindowState = WindowState.Normal;
                        await Task.Delay(200);
                        Check("manual restore during input prompts again", false, true);
                        Choose("进入专注模式");
                        Check("switch to focus during automation", true, false);
                        viewer.ApplyPreviewSignal("end");
                        Check("focus survives end", true, false);
                        Toggle();
                        viewer.ApplyPreviewSignal("begin");
                        viewer.ApplyPreviewSignal("end");
                        Check("coalesced preview stays minimized", false, true);
                        await Task.Delay(300);
                        viewer.ApplyPreviewSignal("begin");
                        await Task.Delay(400);
                        Check("no restore during next action", false, true);
                        viewer.ApplyPreviewSignal("end");
                        await Task.Delay(800);
                        Check("normal restored", false, false);
                        Toggle();
                        Check("enter focused preview", true, false);
                        viewer.ApplyPreviewSignal("begin");
                        viewer.ApplyPreviewSignal("begin");
                        Check("nested automation", true, false);
                        viewer.WindowState = WindowState.Minimized;
                        viewer.ApplyPreviewSignal("end");
                        viewer.ApplyPreviewSignal("end");
                        Check("manual minimize survives completion", true, true);
                        viewer.ApplyPreviewSignal("begin");
                        viewer.ApplyPreviewSignal("end");
                        Check("new automation preserves minimized state", true, true);
                        viewer.WindowState = WindowState.Normal;
                        Check("manual restore", true, false);
                        Toggle();
                        Check("exit focus", false, false);
                        viewer.ApplyPreviewSignal("begin");
                        Check("auto-minimize resumes", false, true);
                        viewer.WindowState = WindowState.Normal;
                        Toggle();
                        viewer.WindowState = WindowState.Minimized;
                        viewer.ApplyPreviewSignal("end");
                        Check("old signal cannot restore after mode switch", true, true);
                        if (codeOutput != null)
                        {
                            Toggle();
                            viewer.WindowState = WindowState.Normal;
                            await CodeDeskTests.Run(viewer, codeOutput);
                        }
                    }
                    catch (Exception e) { done.TrySetException(e); }
                    finally { viewer.Close(); }
                };
                try { app.Run(viewer); }
                finally { Store.Save(original); }
                done.TrySetResult();
            }
            catch (Exception e) { done.TrySetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
