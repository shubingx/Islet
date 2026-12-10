using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Threading;
using Islet.Services;

namespace Islet.ViewModels;

public enum UpdateStage
{
    Idle,         // nothing to offer (up to date, not checked yet, or the offer was skipped)
    Checking,     // a check the user asked for is running
    Available,    // a newer version was found
    Downloading,
    Ready,        // downloaded and verified; waiting for the user to restart
}

/// <summary>
/// The update state the whole app shares: the 關於 page shows and drives it, and the islet reads
/// <see cref="HasNotice"/> to show its "new version" line. Nothing is ever downloaded or installed
/// without the user pressing the button for it; the automatic check only looks.
/// </summary>
public sealed class UpdateViewModel : ViewModelBase
{
    public static UpdateViewModel Instance { get; } = new();

    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(20);   // let start-up settle first
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private static UpdateSettings S => SettingsService.Current.Update;

    private readonly DispatcherTimer _timer = new();
    private CancellationTokenSource? _downloadCancel;
    private string? _downloadedPath;
    private bool _preview;

    /// <summary>Whether this copy could install an update (preview mode pretends it can).</summary>
    private bool CanInstallHere => _preview || UpdateService.CanApply;

    private UpdateViewModel()
    {
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = CheckInterval;
            await CheckAsync(manual: false);
        };
        if (UpdateService.JustUpdated) _status = $"已更新到 v{UpdateService.CurrentVersion}";
    }

    /// <summary>Starts the automatic checks: shortly after start-up, then once a day. Call once, on the UI thread.</summary>
    public void Start()
    {
        _timer.Interval = FirstCheckDelay;
        _timer.Start();
    }

    // ---- Settings ------------------------------------------------------------

    public string CurrentVersionText => $"版本 {UpdateService.CurrentVersion}";

    public bool AutoCheck
    {
        get => S.AutoCheck;
        set
        {
            if (value == S.AutoCheck) return;
            S.AutoCheck = value;
            SettingsService.Update();
            OnPropertyChanged();
        }
    }

    // ---- State ---------------------------------------------------------------

    private UpdateStage _stage;

    public UpdateStage Stage
    {
        get => _stage;
        private set
        {
            if (Set(ref _stage, value)) RaiseDerived();
        }
    }

    private UpdateInfo? _available;

    /// <summary>The newer version on offer, if any.</summary>
    public UpdateInfo? Available
    {
        get => _available;
        private set
        {
            _available = value;
            OnPropertyChanged();
            RaiseDerived();
        }
    }

    private double _progress;

    /// <summary>Download progress, 0–1.</summary>
    public double Progress
    {
        get => _progress;
        private set => Set(ref _progress, value);
    }

    private string _status = "";

    /// <summary>A short line under the version: checking…, up to date, skipped, just updated.</summary>
    public string StatusText
    {
        get => _status;
        private set
        {
            if (Set(ref _status, value)) OnPropertyChanged(nameof(HasStatus));
        }
    }

    public bool HasStatus => _status.Length > 0;

    private string _error = "";

    public string ErrorText
    {
        get => _error;
        private set
        {
            if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => _error.Length > 0;

    // What the 關於 page shows and enables.
    public bool CanCheck => Stage is UpdateStage.Idle or UpdateStage.Available or UpdateStage.Ready;
    public bool ShowUpdateCard => Available is not null && Stage is UpdateStage.Available or UpdateStage.Downloading or UpdateStage.Ready;
    public bool ShowDownload => Stage == UpdateStage.Available && CanInstallHere;
    public bool IsDownloading => Stage == UpdateStage.Downloading;
    public bool IsReady => Stage == UpdateStage.Ready;
    public bool CanSkip => ShowUpdateCard && Stage != UpdateStage.Downloading;
    public bool IsDevBuild => ShowUpdateCard && !CanInstallHere;
    public bool IsSkipped => Available is not null && Available.Version.ToString() == S.SkippedVersion;

    public string AvailableTitle => Available is null ? "" : $"發現新版本 v{Available.Version}";
    public string SizeText => Available is { Size: > 0 } a ? $"{a.Size / 1048576.0:0.#} MB" : "";
    public string NotesText => Available is null ? "" : CleanNotes(Available.Notes);
    public bool HasNotes => NotesText.Length > 0;

    /// <summary>For the islet: a newer version the user hasn't skipped. Goes away on skip or update.</summary>
    public bool HasNotice => Available is not null && !IsSkipped;
    public string NoticeText => Available is null ? "" : $"有新版本 v{Available.Version}";

    private void RaiseDerived()
    {
        foreach (var name in new[]
                 {
                     nameof(CanCheck), nameof(ShowUpdateCard), nameof(ShowDownload), nameof(IsDownloading),
                     nameof(IsReady), nameof(CanSkip), nameof(IsDevBuild), nameof(IsSkipped), nameof(AvailableTitle),
                     nameof(SizeText), nameof(NotesText), nameof(HasNotes), nameof(HasNotice), nameof(NoticeText),
                 })
            OnPropertyChanged(name);
    }

    // ---- Actions -------------------------------------------------------------

    /// <summary>
    /// Looks for a newer version. A manual check always shows what it finds (even a skipped version) and
    /// reports errors; the automatic one stays quiet, skips skipped versions and doesn't interrupt anything.
    /// </summary>
    public async Task CheckAsync(bool manual)
    {
        if (!CanCheck) return;
        if (!manual && (!S.AutoCheck || Stage != UpdateStage.Idle)) return;

        var before = Stage;
        if (manual)
        {
            ErrorText = "";
            StatusText = "正在檢查更新…";
            Stage = UpdateStage.Checking;
        }

        try
        {
            var found = await UpdateService.CheckAsync();

            if (found is null)
            {
                if (!manual) return;
                Available = null;
                _downloadedPath = null;
                StatusText = "已是最新版本";
                Stage = UpdateStage.Idle;
                return;
            }

            if (!manual && found.Version.ToString() == S.SkippedVersion) return;

            StatusText = "";
            if (Available is not null && Available.Version == found.Version && before is UpdateStage.Available or UpdateStage.Ready)
            {
                Stage = before;   // same offer as before; keep a finished download
                return;
            }

            Available = found;
            _downloadedPath = null;
            Stage = UpdateStage.Available;
        }
        catch (Exception ex)
        {
            string message = ex is UpdateException ? ex.Message : "檢查更新時發生未預期的錯誤，詳情請看錯誤記錄。";
            App.Log($"檢查更新失敗：{ex}");
            if (!manual) return;
            StatusText = "";
            ErrorText = message;
            Stage = before;
        }
    }

    public async Task DownloadAsync()
    {
        if (Stage != UpdateStage.Available || Available is not { } update || !CanInstallHere) return;

        ErrorText = "";
        Progress = 0;
        Stage = UpdateStage.Downloading;
        _downloadCancel = new CancellationTokenSource();
        try
        {
            _downloadedPath = _preview
                ? await FakeDownloadAsync(_downloadCancel.Token)
                : await UpdateService.DownloadAsync(update, new global::System.Progress<double>(p => Progress = p),
                    _downloadCancel.Token);
            Stage = UpdateStage.Ready;
        }
        catch (OperationCanceledException)
        {
            Stage = UpdateStage.Available;
        }
        catch (Exception ex)
        {
            App.Log($"下載更新失敗：{ex}");
            ErrorText = ex is UpdateException ? ex.Message : "下載更新時發生未預期的錯誤，詳情請看錯誤記錄。";
            Stage = UpdateStage.Available;
        }
        finally
        {
            _downloadCancel.Dispose();
            _downloadCancel = null;
        }
    }

    public void CancelDownload() => _downloadCancel?.Cancel();

    /// <summary>Swaps in the downloaded version and restarts. Only returns if that failed.</summary>
    public void Install()
    {
        if (Stage != UpdateStage.Ready || _downloadedPath is null) return;
        ErrorText = "";
        if (_preview)
        {
            ErrorText = "預覽模式：不會真的替換檔案或重新啟動。";
            return;
        }
        try
        {
            UpdateService.ApplyAndRestart(_downloadedPath);
        }
        catch (UpdateException ex)
        {
            ErrorText = ex.Message;
        }
    }

    /// <summary>Stops offering this version (the islet's notice goes away) until a newer one comes out.</summary>
    public void Skip()
    {
        if (Available is not { } update || Stage == UpdateStage.Downloading) return;

        if (!_preview)   // a preview must not leave a skipped version behind in settings.json
        {
            S.SkippedVersion = update.Version.ToString();
            SettingsService.Update();
        }

        if (_downloadedPath is not null && !_preview)
        {
            try { File.Delete(_downloadedPath); }
            catch (Exception ex) { App.Log($"無法刪除略過的更新檔：{ex.Message}"); }
        }

        _downloadedPath = null;
        ErrorText = "";
        StatusText = $"已略過 v{update.Version}，之後有更新的版本才會再提醒";
        Available = null;
        Stage = UpdateStage.Idle;
    }

    /// <summary>Opens the release page in the browser (this version's, or the latest one).</summary>
    public void OpenReleasePage()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Available?.PageUrl ?? UpdateService.ReleasesPage) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log($"無法開啟發布頁面：{ex.Message}");
        }
    }

    // ---- Preview (debug builds) ---------------------------------------------------

    /// <summary>
    /// Pretends a newer version was found, so the 關於 page and the gear's dot can be seen without a real
    /// release. Start a debug build with --preview-update. Download is simulated; nothing is installed
    /// and nothing about it is saved.
    /// </summary>
    public void ShowPreview()
    {
        _preview = true;
        var v = UpdateService.CurrentVersion;
        Available = new UpdateInfo(
            new Version(v.Major, v.Minor, v.Build + 1),
            "## 新功能\n- 設定的「關於」頁可以檢查與安裝更新\n- 重複開啟 Islet 時，島會彈一下\n\n## 修正\n- **關於** 頁顯示正確的版本號",
            UpdateService.ReleasesPage, "", 74_500_000, "");
        StatusText = "";
        Stage = UpdateStage.Available;
    }

    private async Task<string> FakeDownloadAsync(CancellationToken cancel)
    {
        for (int i = 1; i <= 60; i++)
        {
            await Task.Delay(50, cancel);
            Progress = i / 60.0;
        }
        return "preview";
    }

    /// <summary>GitHub release notes are Markdown; show them as plain text with simple bullets.</summary>
    private static string CleanNotes(string markdown)
    {
        var text = new StringBuilder();
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith('#')) line = trimmed.TrimStart('#').Trim();
            else if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ")) line = "• " + trimmed[2..];
            text.AppendLine(line.Replace("**", "").Replace("`", ""));
        }
        return text.ToString().Trim();
    }
}
