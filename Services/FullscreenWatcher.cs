using System.Diagnostics;
using System.Text;
using System.Windows.Threading;
using Islet.Shell;

namespace Islet.Services;

/// <summary>
/// Tells when a window covers the whole primary screen (a game, a video, a slide show), by looking at the
/// foreground window twice a second. Only looks at its size, style and class; never at its title or content.
/// </summary>
public sealed class FullscreenWatcher
{
    // Seen this many times in a row before it counts, so that passing through a window doesn't make the islet blink.
    private const int ChecksToEnter = 2;

    // The desktop, the taskbar, and the Alt+Tab / task view overlays all span the screen without being fullscreen apps.
    private static readonly HashSet<string> DesktopClasses = new() { "Progman", "WorkerW" };
    private static readonly HashSet<string> ShellClasses = new()
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "ForegroundStaging",
    };

    // Start, search and the like share their window class with ordinary Store apps, so tell them apart by process.
    private const string CoreWindowClass = "Windows.UI.Core.CoreWindow";
    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost", "SearchHost", "SearchApp", "ShellExperienceHost", "ShellHost", "TextInputHost", "LockApp",
    };

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private IntPtr _covering;   // the window that covers the screen, while there is one
    private int _hits;

    public bool IsFullscreen { get; private set; }

    /// <summary>Raised on the UI thread when <see cref="IsFullscreen"/> changes.</summary>
    public event Action? Changed;

    public FullscreenWatcher() => _timer.Tick += (_, _) => Check();

    public bool Enabled
    {
        get => _timer.IsEnabled;
        set
        {
            if (value == _timer.IsEnabled) return;
            if (value)
            {
                _timer.Start();
                return;
            }
            _timer.Stop();
            Set(false);
        }
    }

    private void Check()
    {
        IntPtr front = NativeMethods.GetForegroundWindow();
        if (Covers(front))
        {
            _covering = front;
            if (IsFullscreen || ++_hits >= ChecksToEnter) Set(true);
            return;
        }

        _hits = 0;
        if (IsFullscreen && !StillCovered(front)) Set(false);
    }

    private void Set(bool fullscreen)
    {
        _hits = 0;
        if (!fullscreen) _covering = IntPtr.Zero;
        if (fullscreen == IsFullscreen) return;
        IsFullscreen = fullscreen;
        Changed?.Invoke();
    }

    /// <summary>The user is working in another window: is the fullscreen one still what the primary screen shows?</summary>
    private bool StillCovered(IntPtr front)
    {
        if (!Covers(_covering)) return false;
        if (front == IntPtr.Zero) return true;   // between two windows

        // The desktop is one window across all screens. It may have been clicked on another one.
        if (DesktopClasses.Contains(ClassOf(front))) return IsOnTop(_covering);

        return IsShell(front) || NativeMethods.MonitorFromWindow(front, NativeMethods.MONITOR_DEFAULTTONEAREST) != PrimaryMonitor();
    }

    private static bool Covers(IntPtr window)
    {
        if (window == IntPtr.Zero || !NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window)) return false;

        if (!PrimaryBounds(out var screen) || !NativeMethods.GetWindowRect(window, out var r)) return false;
        if (r.Left > screen.Left || r.Top > screen.Top || r.Right < screen.Right || r.Bottom < screen.Bottom) return false;

        // With a taskbar that hides itself, a maximized window covers the screen too. It still has its title bar.
        int style = NativeMethods.GetWindowLong(window, NativeMethods.GWL_STYLE);
        if (NativeMethods.IsZoomed(window) && (style & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION) return false;

        // Windows keeps some Store apps and other desktops' windows around as "visible" but cloaked.
        if (NativeMethods.DwmGetWindowAttribute(window, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        return !DesktopClasses.Contains(ClassOf(window)) && !IsShell(window) && ProcessIdOf(window) != Environment.ProcessId;
    }

    private static bool IsShell(IntPtr window)
    {
        string name = ClassOf(window);
        if (ShellClasses.Contains(name)) return true;
        if (name != CoreWindowClass) return false;
        try
        {
            using var process = Process.GetProcessById(ProcessIdOf(window));
            return ShellProcesses.Contains(process.ProcessName);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;   // it has just closed
        }
    }

    private static bool IsOnTop(IntPtr window)
    {
        if (!PrimaryBounds(out var s)) return false;
        var middle = new NativeMethods.POINT { X = (s.Left + s.Right) / 2, Y = (s.Top + s.Bottom) / 2 };
        return NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(middle), NativeMethods.GA_ROOT) == window;
    }

    private static IntPtr PrimaryMonitor() =>
        NativeMethods.MonitorFromPoint(default, NativeMethods.MONITOR_DEFAULTTOPRIMARY);

    private static bool PrimaryBounds(out NativeMethods.RECT bounds)
    {
        var info = new NativeMethods.MONITORINFO { Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        bool ok = NativeMethods.GetMonitorInfo(PrimaryMonitor(), ref info);
        bounds = info.Monitor;
        return ok;
    }

    private static string ClassOf(IntPtr window)
    {
        var name = new StringBuilder(256);
        NativeMethods.GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private static int ProcessIdOf(IntPtr window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out int id);
        return id;
    }
}
