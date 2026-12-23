using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace CageUGC;

internal static class WindowSizing
{
    internal static (double Width, double Height) Choose(int workWidth, int workHeight, uint dpi,
        double preferredWidth, double preferredHeight, bool dialog)
    {
        double scale = Math.Max(96, (double)dpi) / 96;
        double width = workWidth / scale;
        double height = workHeight / scale;
        double margin = dialog ? (scale >= 1.5 ? 0.83 : 0.91) : (scale >= 1.5 ? 0.80 : 0.86);
        return (Math.Max(1, Math.Floor(Math.Min(preferredWidth, width * margin))),
            Math.Max(1, Math.Floor(Math.Min(preferredHeight, height * margin))));
    }

    internal static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            if (window.WindowStartupLocation == WindowStartupLocation.Manual) return;
            IntPtr handle = new WindowInteropHelper(window).Handle;
            IntPtr owner = window.Owner is { } parent ? new WindowInteropHelper(parent).Handle : IntPtr.Zero;
            var screen = owner != IntPtr.Zero ? Forms.Screen.FromHandle(owner) : Forms.Screen.FromPoint(Forms.Cursor.Position);
            var work = screen.WorkingArea;
            var current = Forms.Screen.FromHandle(handle);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            if (!screen.Equals(current))
                _ = SetWindowPos(handle, IntPtr.Zero, work.Left + 30, work.Top + 30, 0, 0, 0x0015); // SWP_NOSIZE
            uint dpi = GetDpiForWindow(handle);
            var size = Choose(work.Width, work.Height, dpi, window.Width, window.Height, owner != IntPtr.Zero);
            window.MinWidth = Math.Min(window.MinWidth, size.Width);
            window.MinHeight = Math.Min(window.MinHeight, size.Height);
            window.Width = size.Width;
            window.Height = size.Height;
            double scale = Math.Max(96, (double)dpi) / 96;
            int w = (int)Math.Round(size.Width * scale), h = (int)Math.Round(size.Height * scale);
            _ = SetWindowPos(handle, IntPtr.Zero, work.Left + (work.Width - w) / 2, work.Top + (work.Height - h) / 2, w, h, 0x0014);
        };
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr handle);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
