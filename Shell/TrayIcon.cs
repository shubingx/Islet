using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;

namespace Islet.Shell;

/// <summary>
/// The icon next to the clock, with a small menu: 設定… and 結束 Islet. The islet has no taskbar button and
/// can be hidden, so this is where people look when they want to close it. Left and right click both open the
/// menu, so nobody has to know about right-clicking. Uses Win32 directly: WPF has no tray icon, and pulling
/// in Windows Forms for one would make the download bigger.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint IconId = 1;
    private const int CallbackMessage = 0x8001;   // WM_APP + 1

    // Sent to every top-level window when Explorer (re)starts; its icons are gone by then.
    private static readonly int TaskbarCreated = (int)RegisterWindowMessage("TaskbarCreated");

    private readonly HwndSource _window;
    private readonly ContextMenu _menu;
    private readonly IntPtr _icon;
    private bool _disposed;

    public TrayIcon(Action openSettings, Action exit)
    {
        _menu = new ContextMenu
        {
            Style = (Style)Application.Current.FindResource("IsletContextMenu"),
            Placement = PlacementMode.MousePoint,
        };
        // Let the menu close before the window opens (same as the islet's own menu).
        AddItem("設定…", "\uE713", () => _menu.Dispatcher.BeginInvoke(openSettings));
        _menu.Items.Add(new Separator());
        AddItem("結束 Islet", "\uE7E8", exit);

        // Never shown; it receives the icon's clicks. A real top-level window rather than a
        // message-only one, because those don't get the TaskbarCreated broadcast.
        _window = new HwndSource(new HwndSourceParameters("Islet tray")
        {
            WindowStyle = 0,
            ExtendedWindowStyle = NativeMethods.WS_EX_TOOLWINDOW,
            Width = 0,
            Height = 0,
        });
        _window.AddHook(WndProc);

        // 32512 is where the compiler puts ApplicationIcon in Islet.exe.
        _icon = LoadImage(GetModuleHandle(null), 32512, IMAGE_ICON,
                          GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), 0);
        if (_icon == IntPtr.Zero) App.Log("系統匣圖示：無法從 Islet.exe 載入圖示。");

        Add();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var data = NewData();
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _window.Dispose();
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
    }

    private void AddItem(string header, string glyph, Action onClick)
    {
        var item = new MenuItem { Header = header, Icon = glyph };
        item.Click += (_, _) => onClick();
        _menu.Items.Add(item);
    }

    private void Add()
    {
        var data = NewData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = _icon;
        data.szTip = "Islet";
        // Right after signing in the taskbar may not be there yet; TaskbarCreated brings us back here.
        if (!Shell_NotifyIcon(NIM_ADD, ref data)) return;

        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    private NOTIFYICONDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = IconId,
        szTip = "",
        szInfo = "",
        szInfoTitle = "",
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == TaskbarCreated)
        {
            Add();
        }
        else if (msg == CallbackMessage)
        {
            handled = true;
            int what = (int)(lParam.ToInt64() & 0xFFFF);
            if (what is NIN_SELECT or NIN_KEYSELECT or WM_CONTEXTMENU) OpenMenu();
        }
        else if (msg == WM_ACTIVATEAPP && wParam == IntPtr.Zero)
        {
            _menu.IsOpen = false;   // the user clicked in some other app
        }
        return IntPtr.Zero;
    }

    private void OpenMenu()
    {
        // Without the foreground, the menu wouldn't notice clicks elsewhere and would stay open.
        SetForegroundWindow(_window.Handle);
        _menu.IsOpen = true;
    }

    // ---- Win32 -------------------------------------------------------------

    private const uint NIM_ADD = 0, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x01, NIF_ICON = 0x02, NIF_TIP = 0x04, NIF_SHOWTIP = 0x80;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const int NIN_SELECT = 0x0400, NIN_KEYSELECT = 0x0401, WM_CONTEXTMENU = 0x007B;
    private const int WM_ACTIVATEAPP = 0x001C;
    private const uint IMAGE_ICON = 1;
    private const int SM_CXSMICON = 49, SM_CYSMICON = 50;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr module, IntPtr name, uint type, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}
