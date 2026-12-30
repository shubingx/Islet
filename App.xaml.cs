using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Islet.Services;
using Islet.Shell;
using Islet.ViewModels;

namespace Islet;

public partial class App : Application
{
    /// <summary>%LOCALAPPDATA%\Islet\islet.log — crashes and other errors worth looking at.</summary>
    public static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Islet", "islet.log");

    private static readonly object LogLock = new();

    /// <summary>
    /// Passed to the new Islet.exe when Islet restarts itself (e.g. after an update): the old copy
    /// is still closing, so the new one waits for it instead of treating it as a second copy.
    /// </summary>
    public const string RestartArg = "--restart";

    private static readonly TimeSpan RestartWait = TimeSpan.FromSeconds(10);

    /// <summary>False when this process found Islet already running and is about to exit.</summary>
    private bool _isRunningCopy;

    private TrayIcon? _trayIcon;

    public static void Log(string message)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never take the app down.
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Only one Islet at a time. A second launch gives the running islet a little bounce
        // (so the user can see it's already there) and quietly exits.
        bool restarting = e.Args.Contains(RestartArg);
        if (!SingleInstance.TryAcquire(restarting ? RestartWait : TimeSpan.Zero))
        {
            if (restarting) Log("重新啟動時，先前的 Islet 沒有在時間內結束；這次啟動取消。");
            SingleInstance.SignalRunningCopy();
            Shutdown();
            return;
        }
        _isRunningCopy = true;

        // Exceptions on the UI thread: log, show, and keep running when possible.
        DispatcherUnhandledException += (_, args) =>
        {
            Report("UI 執行緒", args.Exception);
            args.Handled = true;
        };

        // Exceptions on background threads can't be recovered; at least leave a record.
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Report("背景執行緒", args.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log($"未處理的 Task 例外：{args.Exception}");
            args.SetObserved();
        };

        base.OnStartup(e);

        UpdateService.CleanUpAfterStart();

        var islet = new IsletWindow();
        MainWindow = islet;
        islet.Show();
        _trayIcon = new TrayIcon(islet.OpenSettings, Shutdown);
        SingleInstance.ListenForLaunches(() => Dispatcher.BeginInvoke(new Action(islet.Nudge)));
#if DEBUG
        // Dev only: see the update UI without a real release (dotnet run -- --preview-update).
        if (e.Args.Contains("--preview-update")) UpdateViewModel.Instance.ShowPreview();
#endif
        UpdateViewModel.Instance.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_isRunningCopy)
        {
            // Settings and todos are saved shortly after each change; write anything still pending.
            SettingsService.Flush();
            TodoStore.Flush();
            _trayIcon?.Dispose();
            SingleInstance.Release();
        }
        base.OnExit(e);
    }

    private static int _dialogShown;
    private static string _lastLogged = "";

    private static void Report(string where, Exception? ex)
    {
        string text = ex?.ToString() ?? "(未知錯誤)";
        // A broken binding can throw on every render; log each distinct error once.
        if (text != _lastLogged)
        {
            _lastLogged = text;
            Log($"未處理的例外（{where}）：{text}");
            Console.Error.WriteLine($"[Islet] 未處理的例外（{where}）：{text}");
        }

        // Only one error dialog per run, so a repeating error can't bury the screen.
        if (Interlocked.Exchange(ref _dialogShown, 1) == 1) return;
        try
        {
            MessageBox.Show($"{ex?.GetType().Name}: {ex?.Message}\n\n詳細記錄：{LogPath}",
                "Islet 發生錯誤", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
        }
    }
}
