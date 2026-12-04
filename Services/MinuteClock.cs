using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Islet.Services;

/// <summary>
/// Ticks at the start of every minute, and right away when the PC wakes up or the system clock is
/// changed, so time-relative text ("35 分後", "逾期") never stays stale. Ticks on the UI thread.
/// </summary>
public static class MinuteClock
{
    private static readonly DispatcherTimer _timer = new(DispatcherPriority.Background);

    public static event Action? Ticked;

    static MinuteClock()
    {
        _timer.Tick += (_, _) => Tick();
        Arm();

        // SystemEvents call back on their own thread; hop to the UI thread.
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == PowerModes.Resume) TickSoon();
        };
        SystemEvents.TimeChanged += (_, _) => TickSoon();
    }

    private static void TickSoon()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        dispatcher.InvokeAsync(Tick);
    }

    private static void Tick()
    {
        Arm();   // re-aim at the next minute boundary (also after a sleep or a clock change)
        Ticked?.Invoke();
    }

    private static void Arm()
    {
        var now = DateTime.Now;
        var next = now.Date.AddHours(now.Hour).AddMinutes(now.Minute + 1);
        _timer.Stop();
        _timer.Interval = next - now + TimeSpan.FromMilliseconds(50);
        _timer.Start();
    }
}
