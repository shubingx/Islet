namespace Islet.Services;

/// <summary>
/// Keeps Islet to one running copy per signed-in user. A second launch tells the running copy
/// (which bounces the islet) and then exits.
/// </summary>
public static class SingleInstance
{
    // "Local\" scopes both names to the current logon session, so each signed-in user gets their own Islet.
    private const string MutexName = @"Local\Islet.SingleInstance";
    private const string LaunchSignalName = @"Local\Islet.Launched";

    private static Mutex? _mutex;
    private static EventWaitHandle? _launchSignal;
    private static RegisteredWaitHandle? _launchWait;

    /// <summary>
    /// Tries to become the running copy, waiting up to <paramref name="wait"/> for another copy to exit.
    /// Returns false if another copy is still running.
    /// </summary>
    public static bool TryAcquire(TimeSpan wait)
    {
        var mutex = new Mutex(initiallyOwned: false, MutexName);
        bool owned;
        try
        {
            owned = mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            owned = true;   // the previous copy crashed or was killed without letting go; it's ours now
        }

        if (!owned)
        {
            mutex.Dispose();
            return false;
        }

        _mutex = mutex;
        // Create the signal right away, so a launch that happens during start-up isn't missed.
        _launchSignal = new EventWaitHandle(false, EventResetMode.AutoReset, LaunchSignalName);
        return true;
    }

    /// <summary>Lets the running copy know that Islet was launched again.</summary>
    public static void SignalRunningCopy()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(LaunchSignalName, out var signal))
                using (signal) signal.Set();
        }
        catch (Exception ex)
        {
            App.Log($"無法通知執行中的 Islet：{ex.Message}");
        }
    }

    /// <summary>Calls <paramref name="onLaunch"/> (on a thread-pool thread) each time Islet is launched again.</summary>
    public static void ListenForLaunches(Action onLaunch)
    {
        if (_launchSignal is null || _launchWait is not null) return;
        _launchWait = ThreadPool.RegisterWaitForSingleObject(
            _launchSignal, (_, _) => onLaunch(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Lets go of the lock, so a restarted Islet can take over without waiting. Call from the UI thread.</summary>
    public static void Release()
    {
        _launchWait?.Unregister(null);
        _launchWait = null;
        _launchSignal?.Dispose();
        _launchSignal = null;

        if (_mutex is null) return;
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not held by this thread; disposing below still lets it go when the process exits.
        }
        _mutex.Dispose();
        _mutex = null;
    }
}
