using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace CageUGC;

// Adapted from the workspace’s BetterUGC RDP ActiveX host.
internal sealed class CloneRdpHost() : Forms.AxHost("A0C63C30-F08D-4AB4-907C-34905D770C7D")
{
    private static readonly Guid EventsInterface = new("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6");
    // OnLogonError also carries nonfatal Windows logon notifications.
    private const int ContinueLogon = -2;
    private bool disconnectRequested;
    private bool eventsJoined;
    private Action<int>? disconnected;
    private Action<int>? logonError;
    private Action<int>? fatalError;
    private Action<int, int>? sizeChanged;
    private Action? authenticationShown;
    private Action? authenticationDismissed;

    internal event Action<string>? ConnectionFailed;
    internal event Action<int, int>? DisplayChanged;
    internal bool AuthenticationPending { get; private set; }
    internal bool UpscaleAvailable { get; private set; }
    internal bool RelativeMouseAvailable { get; private set; }
    private bool relativeMouse;

    private object Client => GetOcx() ?? throw new InvalidOperationException("Windows 尚未加载远程桌面组件。");

    internal int ConnectionState => IsHandleCreated ? Convert.ToInt32(Get(Client, "Connected"), CultureInfo.InvariantCulture) : 0;

    internal void Connect(int width, int height, bool renderAudio, bool background = false)
    {
        CreateControl();
        if (ConnectionState != 0) return;

        var client = Client;
        Set(client, "Server", "localhost");
        Set(client, "DesktopWidth", width);
        Set(client, "DesktopHeight", height);
        Set(client, "ColorDepth", 32);

        var secured = Get(client, "SecuredSettings2");
        Set(secured, "KeyboardHookMode", 0);
        Set(secured, "AudioRedirectionMode", renderAudio ? 0 : 2);
        // Only playback travels from the child. Never redirect the host microphone.
        Set(Get(client, "AdvancedSettings8"), "AudioCaptureRedirectionMode", false);
        var advanced = Get(client, "AdvancedSettings7");
        Set(advanced, "RDPPort", ReadRdpPort());
        Set(advanced, "EnableCredSspSupport", true);
        Set(advanced, "SmartSizing", true);
        Set(advanced, "RedirectClipboard", false);
        Set(advanced, "RedirectDrives", false);
        try
        {
            // Documented TS_PERF flags. Keep the "enable enhanced graphics/font smoothing/
            // desktop composition" bits clear so the child desktop does not spend extra cycles
            // on remote redraw-heavy effects. These flags only affect the streamed desktop.
            const int disableWallpaper = 0x01, disableFullWindowDrag = 0x02, disableMenuAnimations = 0x04,
                disableTheming = 0x08, disableCursorShadow = 0x20, disableCursorSettings = 0x40;
            var flags = Convert.ToInt32(Get(advanced, "PerformanceFlags"), CultureInfo.InvariantCulture);
            Set(advanced, "PerformanceFlags", flags | disableWallpaper | disableFullWindowDrag |
                disableMenuAnimations | disableTheming | disableCursorShadow | disableCursorSettings);
            Store.Log("info", "CG109", "RDP 性能选项已应用：关闭壁纸、全窗拖动、菜单动画、主题、光标阴影和光标闪烁。");
        }
        catch (Exception error) when (error is COMException or TargetInvocationException or MissingMemberException)
        {
            Trace.TraceWarning($"无法设置 RDP 桌面视觉效果。{error.Message}");
        }

        object local = true;
        var extended = (IRdpExtendedSettings)client;
        extended.SetProperty("ConnectToChildSession", ref local);
        if (background && !TrySetExtended(extended, "EnableHardwareMode", false))
            Store.Log("warning", "CG505", "当前 RDP 组件不支持关闭硬件辅助解码。");
        UpscaleAvailable = TrySetExtended(extended, "EnableZoom", true);
        RelativeMouseAvailable = TrySetExtended(extended, "AllowRelativeMouseMode", true);
        Subscribe();
        disconnectRequested = false;
        AuthenticationPending = false;
        GameGuard.BeforeConnect();
        Invoke(client, "Connect");
    }

    internal bool TryRelativeMouse(bool enabled)
    {
        if (relativeMouse == enabled) return true;
        if (!RelativeMouseAvailable) return false;
        try
        {
            Set(Get(Client, "AdvancedSettings7"), "RelativeMouseMode", enabled);
            relativeMouse = enabled;
            return true;
        }
        catch (Exception error) when (error is COMException or TargetInvocationException or MissingMemberException)
        {
            RelativeMouseAvailable = false;
            Store.Log("warning", "CG109", $"相对鼠标切换失败。{error.GetBaseException().HResult:X8}");
            return false;
        }
    }

    internal void SwitchPreviousWindow()
    {
        if (ConnectionState != 1) throw new CageException("CG108", "分身画面尚未连接。");
        IntPtr input = IntPtr.Zero;
        EnumChildWindows(Handle, (window, parameter) =>
        {
            var title = new StringBuilder(80);
            _ = GetWindowText(window, title, title.Capacity);
            if (!title.ToString().Equals("Input Capture Window", StringComparison.Ordinal)) return true;
            input = window;
            return false;
        }, IntPtr.Zero);
        if (input == IntPtr.Zero) throw new CageException("CG313", "找不到分身输入窗口。");
        IntPtr previous = GetFocus();
        bool original = Enabled;
        try
        {
            Enabled = true;
            SetFocus(input);
            if (GetFocus() != input) throw new CageException("CG313", "分身输入窗口未取得焦点。");
            short[] up = [0, 0, -1, -1];
            int[] keys = [0x38, 0x0F, 0x0F, 0x38]; // Alt + Tab, explicit RDP scan codes.
            ((IRdpKeyboard)Client).SendKeys(keys.Length, ref up[0], ref keys[0]);
        }
        finally
        {
            Enabled = original;
            if (previous != IntPtr.Zero && previous != input) SetFocus(previous);
        }
    }

    [ComImport]
    [Guid("2F079C4C-87B2-4AFD-97AB-20CDB43038AE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRdpKeyboard
    {
        void SetClearTextPassword([MarshalAs(UnmanagedType.BStr)] string value);
        void SetPortablePassword([MarshalAs(UnmanagedType.BStr)] string value);
        [return: MarshalAs(UnmanagedType.BStr)] string GetPortablePassword();
        void SetPortableSalt([MarshalAs(UnmanagedType.BStr)] string value);
        [return: MarshalAs(UnmanagedType.BStr)] string GetPortableSalt();
        void SetBinaryPassword([MarshalAs(UnmanagedType.BStr)] string value);
        [return: MarshalAs(UnmanagedType.BStr)] string GetBinaryPassword();
        void SetBinarySalt([MarshalAs(UnmanagedType.BStr)] string value);
        [return: MarshalAs(UnmanagedType.BStr)] string GetBinarySalt();
        void ResetPassword();
        void NotifyRedirectDeviceChange(nuint wParam, nint lParam);
        void SendKeys(int count, [In] ref short release, [In] ref int scanCode);
    }

    private delegate bool ChildWindowCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, ChildWindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr window);

    internal void Disconnect()
    {
        disconnectRequested = true;
        AuthenticationPending = false;
        if (ConnectionState != 0) Invoke(Client, "Disconnect");
    }

    private static bool TrySetExtended(IRdpExtendedSettings extended, string property, object value)
    {
        try { extended.SetProperty(property, ref value); return true; }
        catch (COMException) { return false; }
    }

    private void Subscribe()
    {
        if (eventsJoined) return;
        var client = Client;
        disconnected = reason =>
        {
            AuthenticationPending = false;
            if (disconnectRequested) return;
            var detail = $"断开原因 {reason}（0x{reason:X8}）";
            try
            {
                var extended = Convert.ToInt32(Get(client, "ExtendedDisconnectReason"), CultureInfo.InvariantCulture);
                var description = client.GetType().InvokeMember("GetErrorDescription", BindingFlags.InvokeMethod, null, client, [(uint)reason, (uint)extended]);
                detail += $"，扩展原因 {extended}（0x{extended:X8}）。{description}";
            }
            catch (Exception error) when (error is COMException or TargetInvocationException or MissingMemberException) { }
            ConnectionFailed?.Invoke(detail);
        };
        logonError = code =>
        {
            if (code == ContinueLogon) return;
            ConnectionFailed?.Invoke($"Windows 登录错误 {code}（0x{code:X8}）。");
        };
        fatalError = code => ConnectionFailed?.Invoke($"RDP 错误 {code}（0x{code:X8}）。");
        sizeChanged = (width, height) => DisplayChanged?.Invoke(width, height);
        authenticationShown = () => AuthenticationPending = true;
        authenticationDismissed = () => AuthenticationPending = false;
        ComEventsHelper.Combine(client, EventsInterface, 4, disconnected);
        ComEventsHelper.Combine(client, EventsInterface, 10, fatalError);
        ComEventsHelper.Combine(client, EventsInterface, 12, sizeChanged);
        ComEventsHelper.Combine(client, EventsInterface, 18, authenticationShown);
        ComEventsHelper.Combine(client, EventsInterface, 19, authenticationDismissed);
        ComEventsHelper.Combine(client, EventsInterface, 22, logonError);
        eventsJoined = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && eventsJoined)
        {
            var client = GetOcx();
            if (client != null)
            {
                ComEventsHelper.Remove(client, EventsInterface, 4, disconnected!);
                ComEventsHelper.Remove(client, EventsInterface, 10, fatalError!);
                ComEventsHelper.Remove(client, EventsInterface, 12, sizeChanged!);
                ComEventsHelper.Remove(client, EventsInterface, 18, authenticationShown!);
                ComEventsHelper.Remove(client, EventsInterface, 19, authenticationDismissed!);
                ComEventsHelper.Remove(client, EventsInterface, 22, logonError!);
            }
            eventsJoined = false;
        }
        base.Dispose(disposing);
    }

    private static int ReadRdpPort()
    {
        using var local = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var config = local.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp");
        return config?.GetValue("PortNumber") is int port and > 0 and <= ushort.MaxValue ? port : 3389;
    }

    private static object Get(object instance, string name) =>
        instance.GetType().InvokeMember(name, BindingFlags.GetProperty, null, instance, null)
        ?? throw new COMException($"远程桌面组件未返回 {name}。");

    private static void Set(object instance, string name, object value) =>
        instance.GetType().InvokeMember(name, BindingFlags.SetProperty, null, instance, [value]);

    private static void Invoke(object instance, string name) =>
        instance.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, instance, null);

    [ComImport]
    [Guid("302D8188-0052-4807-806A-362B628F9AC5")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IRdpExtendedSettings
    {
        void SetProperty([MarshalAs(UnmanagedType.BStr)] string name, [MarshalAs(UnmanagedType.Struct)] ref object value);
    }

}
