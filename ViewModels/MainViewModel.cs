using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Threading;
using Islet.Models;
using Islet.Services;

namespace Islet.ViewModels;

/// <summary>
/// Main view model. Music comes from Windows media controls (MediaService), notifications from
/// the Windows notification centre (NotificationService); todos are saved by TodoStore.
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    private static readonly CultureInfo Zh = CultureInfo.GetCultureInfo("zh-TW");
    private static readonly string[] Modes = { "一般", "專注", "自訂" };

    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly MediaService _media = new(Dispatcher.CurrentDispatcher);
    private readonly NotificationService _notif = new(Dispatcher.CurrentDispatcher);

    private bool _isDnd;
    private string _mode = "一般";
    private DateTime _now = DateTime.Now;
    private string _peekBadge = "";
    private string _peekText = "";
    private Brush _peekBadgeBrush = Brushes.Gray;
    private ImageSource? _peekIcon;

    public MainViewModel()
    {
        Notifications.CollectionChanged += OnNotificationsChanged;

        _clock.Tick += OnTick;
        _clock.Start();

        _media.Changed += OnMediaChanged;
        _ = _media.StartAsync();

        _notif.Arrived += OnNotificationArrived;
        _notif.Existing += OnExistingNotifications;
        _notif.AccessChanged += _ => RaiseNotificationState();
        _ = _notif.StartAsync();

        Timer.Finished += OnTimerFinished;

        Todos.CollectionChanged += OnTodosChanged;
        TodoStore.Attach(Todos);
        SortTodos();
        MinuteClock.Ticked += CheckTodoReminders;
        SettingsService.Changed += RaiseHomeBackdrop;
    }

    /// <summary>Raised when the islet should show a short "peek" summary.</summary>
    public event Action? PeekRequested;

    // ---- Clock -------------------------------------------------------------

    public string TimeText => _now.ToString("HH:mm", Zh);
    public string DateText => _now.ToString("M月d日 dddd", Zh);
    /// <summary>Compact date + time for the header chip on every page, e.g. "11/24 週二 15:09".</summary>
    public string ClockText => _now.ToString("M/d ddd HH:mm", Zh);

    // ---- Mode / DND --------------------------------------------------------

    public string Mode
    {
        get => _mode;
        private set => Set(ref _mode, value);
    }

    public bool IsDnd
    {
        get => _isDnd;
        set => Set(ref _isDnd, value);
    }

    public void SetMode(string mode)
    {
        Mode = mode;
        if (mode == "專注") IsDnd = true;
        else if (mode == "一般") IsDnd = false;
        Peek("◎", Brushes.DimGray, $"模式切換 · {mode}", force: true);
    }

    public void CycleMode()
    {
        int i = Array.IndexOf(Modes, Mode);
        SetMode(Modes[(i + 1) % Modes.Length]);
    }

    // ---- Peek --------------------------------------------------------------

    public string PeekBadge { get => _peekBadge; private set => Set(ref _peekBadge, value); }
    public string PeekText { get => _peekText; private set => Set(ref _peekText, value); }
    public Brush PeekBadgeBrush { get => _peekBadgeBrush; private set => Set(ref _peekBadgeBrush, value); }
    /// <summary>App icon for the peek (same one the notification list shows), or null for the letter badge.</summary>
    public ImageSource? PeekIcon
    {
        get => _peekIcon;
        private set
        {
            if (Set(ref _peekIcon, value))
            {
                OnPropertyChanged(nameof(HasPeekIcon));
                OnPropertyChanged(nameof(HasNoPeekIcon));
            }
        }
    }
    public bool HasPeekIcon => _peekIcon is not null;
    public bool HasNoPeekIcon => _peekIcon is null;

    private void Peek(string badge, Brush brush, string text, bool force = false, ImageSource? icon = null)
    {
        if (IsDnd && !force) return;
        PeekBadge = badge;
        PeekBadgeBrush = brush;
        PeekIcon = icon;
        PeekText = text;
        PeekRequested?.Invoke();
    }

    // ---- Music -------------------------------------------------------------
    // Real data from Windows media controls (Spotify desktop, YouTube in a browser, …).

    private static readonly Brush DefaultAccent = MakeBrush(Color.FromRgb(0x4C, 0x9A, 0xFF));

    private TrackInfo? _track;
    private readonly System.Diagnostics.Stopwatch _sinceSnapshot = new();
    private Brush _accentBrush = DefaultAccent;
    private Brush _coverBrush = DefaultAccent;

    /// <summary>False when no app is playing media (the music page then only shows a hint).</summary>
    public bool HasMedia => _track is not null;
    public bool HasNoMedia => !HasMedia;

    public string TrackTitle => _track?.Title ?? "";
    public string TrackArtist => _track?.Artist ?? "";
    public string TrackSource => _track?.Source ?? "";
    public Brush AccentBrush => _accentBrush;
    /// <summary>Album art / video thumbnail, or the accent colour when there is none.</summary>
    public Brush CoverBrush => _coverBrush;
    public bool HasNoCover => _track?.Cover is null;
    public bool IsPlaying => _track?.IsPlaying ?? false;
    public string PlayGlyph => IsPlaying ? "\uE769" : "\uE768";

    private TimeSpan Duration => _track?.Duration ?? TimeSpan.Zero;

    private TimeSpan Position
    {
        get
        {
            if (_track is null) return TimeSpan.Zero;
            var pos = _track.Position + (_track.IsPlaying ? _sinceSnapshot.Elapsed : TimeSpan.Zero);
            return Duration > TimeSpan.Zero && pos > Duration ? Duration : pos;
        }
    }

    public double ProgressFraction => Duration > TimeSpan.Zero ? Position / Duration : 0;
    public string ElapsedText => FormatTime(Position);
    public string DurationText => Duration > TimeSpan.Zero ? FormatTime(Duration) : "直播";

    public void TogglePlay() => _ = _media.TogglePlayPauseAsync();
    public void NextTrack() => _ = _media.NextAsync();
    public void PrevTrack() => _ = _media.PreviousAsync();

    public void Seek(double fraction)
    {
        if (_track is not { CanSeek: true } t) return;
        var target = Duration * Math.Clamp(fraction, 0, 1);
        _track = t with { Position = target };   // move the bar right away; the app confirms shortly
        _sinceSnapshot.Restart();
        RaiseProgress();
        _ = _media.SeekAsync(target);
    }

    private void OnMediaChanged(TrackInfo? track)
    {
        var previous = _track;
        _track = track;
        _sinceSnapshot.Restart();

        if (track is null)
        {
            _accentBrush = _coverBrush = DefaultAccent;
        }
        else if (previous is null || previous.Accent != track.Accent || !ReferenceEquals(previous.Cover, track.Cover))
        {
            _accentBrush = MakeBrush(track.Accent);
            if (track.Cover is { } cover)
            {
                var img = new ImageBrush(cover) { Stretch = Stretch.UniformToFill };
                img.Freeze();
                _coverBrush = img;
            }
            else
            {
                _coverBrush = _accentBrush;
            }
        }

        foreach (var name in new[]
        {
            nameof(HasMedia), nameof(HasNoMedia), nameof(TrackTitle), nameof(TrackArtist), nameof(TrackSource),
            nameof(AccentBrush), nameof(CoverBrush), nameof(HasNoCover), nameof(IsPlaying), nameof(PlayGlyph),
            nameof(DurationText),
        })
            OnPropertyChanged(name);
        RaiseProgress();
        UpdateTodoRing();   // now, not on the next clock tick: the ring and the music bars share a spot
        if (HomeCfg.Background == HomeBackgroundKind.MusicCover) RaiseHomeBackdrop();

        bool newSong = track is not null && track.IsPlaying &&
                       (previous is null || previous.Title != track.Title || previous.Artist != track.Artist);
        if (newSong) Peek("♪", _accentBrush, $"{track!.Source} · {track.Title}");
    }

    private void RaiseProgress()
    {
        OnPropertyChanged(nameof(ProgressFraction));
        OnPropertyChanged(nameof(ElapsedText));
    }

    private static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    // ---- Notifications -----------------------------------------------------

    public ObservableCollection<NotificationItem> Notifications { get; } = new();

    public int UnreadCount => Notifications.Count(n => n.IsUnread);
    public bool HasNoNotifications => Notifications.Count == 0;
    public bool HasNotifications => Notifications.Count > 0;
    public string NotifTabText => UnreadCount > 0 ? $"通知 {UnreadCount}" : "通知";
    public string NotifSummary => $"共 {Notifications.Count} 則，{UnreadCount} 則未讀";

    /// <summary>Windows hasn't given us access yet: show the "open settings" hint instead of an empty list.</summary>
    public bool NotifNeedsAccess => _notif.Access == NotificationAccess.Denied;

    public string NotifEmptyText => _notif.Access switch
    {
        NotificationAccess.Denied => "尚未允許 Islet 讀取通知",
        NotificationAccess.Unsupported => "這個 Windows 版本無法讀取通知（需要打包版）",
        NotificationAccess.Unknown => "正在連接通知中心…",
        _ => "沒有通知",
    };

    private const int MaxNotifications = 100;
    private static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(8);
    private string _lastPeekApp = "";
    private DateTime _lastPeekAt;
    private int _mergedCount;

    public void MarkRead(NotificationItem item) => item.IsRead = true;

    /// <summary>Click on a card: mark it read and bring up the app that sent it.</summary>
    public void OpenNotification(NotificationItem item)
    {
        item.IsRead = true;
        NotificationService.OpenSourceApp(item);
    }

    public void MarkAllRead()
    {
        foreach (var n in Notifications) n.IsRead = true;
    }

    public void OpenNotificationSettings() => NotificationService.OpenAccessSettings();

    private void OnExistingNotifications(IReadOnlyList<NotificationItem> items)
    {
        // Oldest first from the service; the list shows newest on top.
        foreach (var item in items) AddOrReplace(item);
        TrimNotifications();
    }

    private void OnNotificationArrived(NotificationItem item)
    {
        // Apps like Instagram web keep re-sending the same "你有未查看的通知。": keep one copy,
        // move it to the top, and don't peek again for the same text.
        bool repeat = AddOrReplace(item);
        TrimNotifications();
        if (repeat) return;

        // Several messages from the same app in a short burst fold into one "N 則新訊息" peek.
        var now = DateTime.Now;
        if (item.AppName == _lastPeekApp && now - _lastPeekAt < MergeWindow)
            _mergedCount++;
        else
            _mergedCount = 1;
        _lastPeekApp = item.AppName;
        _lastPeekAt = now;

        string text = _mergedCount > 1
            ? $"{item.AppName} · {_mergedCount} 則新訊息"
            : item.HasBody ? $"{item.Title}：{item.Body}" : $"{item.AppName} · {item.Title}";
        Peek(item.Badge, item.BadgeBrush, text, icon: item.Icon);   // suppressed while DND; it's still in the list
    }

    /// <summary>
    /// Puts the item on top. An older notification with the same app, title and body is removed
    /// first (it stays unread if either copy is). Returns true when it was such a repeat.
    /// </summary>
    private bool AddOrReplace(NotificationItem item)
    {
        var old = Notifications.FirstOrDefault(n =>
            n.AppName == item.AppName && n.Title == item.Title && n.Body == item.Body);
        if (old is not null)
        {
            if (old.IsUnread) item.IsRead = false;
            Notifications.Remove(old);
        }
        Notifications.Insert(0, item);
        return old is not null;
    }

    private void TrimNotifications()
    {
        while (Notifications.Count > MaxNotifications) Notifications.RemoveAt(Notifications.Count - 1);
    }

    public void Dismiss(NotificationItem item) => Notifications.Remove(item);

    public void ClearNotifications() => Notifications.Clear();

    private void OnNotificationsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null)
            foreach (NotificationItem n in e.NewItems) n.PropertyChanged += OnNotificationItemChanged;
        if (e.OldItems != null)
            foreach (NotificationItem n in e.OldItems) n.PropertyChanged -= OnNotificationItemChanged;
        RaiseNotificationState();
    }

    private void OnNotificationItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NotificationItem.IsRead)) RaiseNotificationState();
    }

    private void RaiseNotificationState()
    {
        OnPropertyChanged(nameof(UnreadCount));
        OnPropertyChanged(nameof(HasNoNotifications));
        OnPropertyChanged(nameof(HasNotifications));
        OnPropertyChanged(nameof(NotifTabText));
        OnPropertyChanged(nameof(NotifSummary));
        OnPropertyChanged(nameof(NotifNeedsAccess));
        OnPropertyChanged(nameof(NotifEmptyText));
    }

    // ---- Todos -------------------------------------------------------------

    /// <summary>Always kept in <see cref="TodoOrder"/>; the list on screen shows it as is.</summary>
    public ObservableCollection<TodoItem> Todos { get; } = new();

    private DateTimeOffset? _newTodoDue;
    private bool _newTodoDueHasTime;

    /// <summary>Time picked in the input row's clock pill for the next todo; cleared once it's added.</summary>
    public DateTimeOffset? NewTodoDue
    {
        get => _newTodoDue;
        set => Set(ref _newTodoDue, value);
    }

    public bool NewTodoDueHasTime
    {
        get => _newTodoDueHasTime;
        set => Set(ref _newTodoDueHasTime, value);
    }

    public void AddTodo(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        Todos.Add(new TodoItem
        {
            Text = text,
            Due = NewTodoDue,
            DueHasTime = NewTodoDue is not null && NewTodoDueHasTime,
        });
        NewTodoDue = null;
        NewTodoDueHasTime = false;
        SortTodos();
    }

    public void RemoveTodo(TodoItem item) => Todos.Remove(item);

    /// <summary>Changes a todo's text; blank text keeps the old one.</summary>
    public void RenameTodo(TodoItem item, string text)
    {
        text = text.Trim();
        if (text.Length > 0) item.Text = text;
    }

    private void OnTodosChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
            foreach (TodoItem item in e.OldItems) item.PropertyChanged -= OnTodoChanged;
        if (e.NewItems is not null)
            foreach (TodoItem item in e.NewItems) item.PropertyChanged += OnTodoChanged;
    }

    private void OnTodoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TodoItem.IsDone) or nameof(TodoItem.Due) or nameof(TodoItem.DueHasTime))
            SortTodos();
    }

    private bool _todoOrderHeld;
    private bool _todoSortPending;

    /// <summary>
    /// While a todo's time is being scrolled, re-sorting would pull the row from under the cursor;
    /// hold the order, and sort once the cursor leaves the clock pill.
    /// </summary>
    public void HoldTodoOrder(bool hold)
    {
        _todoOrderHeld = hold;
        if (!hold && _todoSortPending) SortTodos();
    }

    // ---- Collapsed islet: countdown ring for the next todo ------------------

    /// <summary>The ring appears this long before a todo is due and runs down to empty.</summary>
    private static readonly TimeSpan RingWindow = TimeSpan.FromHours(1);

    private bool _showTodoRing;
    private double _todoRingValue;

    /// <summary>
    /// True when no music is playing (paused or closed both count) and an open todo with a time is
    /// due within the hour; overdue todos don't count.
    /// </summary>
    public bool ShowTodoRing
    {
        get => _showTodoRing;
        private set => Set(ref _showTodoRing, value);
    }

    /// <summary>Time left for the soonest such todo, 1 (an hour) down to 0.</summary>
    public double TodoRingValue
    {
        get => _todoRingValue;
        private set => Set(ref _todoRingValue, value);
    }

    /// <summary>Runs every second with the clock.</summary>
    private void UpdateTodoRing()
    {
        TimeSpan? soonest = null;
        foreach (var t in Todos)
        {
            if (t.IsDone || !t.DueHasTime || t.Due is not { } due) continue;
            var left = due.LocalDateTime - _now;
            if (left <= TimeSpan.Zero || left > RingWindow) continue;
            if (soonest is null || left < soonest) soonest = left;
        }

        if (soonest is { } l) TodoRingValue = Math.Round(l / RingWindow, 3);
        ShowTodoRing = !IsPlaying && soonest is not null;
    }

    // ---- Todo reminders ----------------------------------------------------

    private static readonly TimeSpan EarlyReminder = TimeSpan.FromMinutes(10);

    /// <summary>A reminder whose moment passed longer ago than this (asleep, app closed) is skipped.</summary>
    private static readonly TimeSpan ReminderFreshness = TimeSpan.FromMinutes(2);

    private static readonly Brush ReminderSoonBrush = MakeBrush(Color.FromRgb(0xFF, 0x9F, 0x0A));
    private static readonly Brush ReminderDueBrush = MakeBrush(Color.FromRgb(0xFF, 0x45, 0x3A));

    private DateTime _remindersCheckedAt = DateTime.Now;

    /// <summary>
    /// Runs at every minute (MinuteClock). Peeks "10 分鐘後到期" and "到期了" for open todos with a time,
    /// whether or not music plays; not in do-not-disturb (Peek skips it). A reminder fires only when its
    /// moment falls between this check and the last one, so a restart never repeats one, and one missed
    /// while the PC slept is dropped rather than shown late.
    /// </summary>
    private void CheckTodoReminders()
    {
        var now = DateTime.Now;
        var from = _remindersCheckedAt;
        _remindersCheckedAt = now;
        if (now <= from) return;   // the clock was set back

        bool JustPassed(DateTime moment) => moment > from && moment <= now && now - moment < ReminderFreshness;

        var due = new List<TodoItem>();
        var soon = new List<TodoItem>();
        foreach (var t in Todos)
        {
            if (t.IsDone || !t.DueHasTime || t.Due is not { } d) continue;
            var at = d.LocalDateTime;
            if (JustPassed(at)) due.Add(t);
            else if (JustPassed(at - EarlyReminder)) soon.Add(t);
        }

        // "Due" matters more; several at once fold into one line.
        if (due.Count > 0)
            Peek("!", ReminderDueBrush, due.Count == 1 ? $"{due[0].Text} 到期了" : $"{due[0].Text} 等 {due.Count} 筆待辦到期了");
        else if (soon.Count > 0)
            Peek("!", ReminderSoonBrush, soon.Count == 1
                ? $"{soon[0].Text} · 10 分鐘後到期"
                : $"{soon[0].Text} 等 {soon.Count} 筆 · 10 分鐘後到期");
    }

    /// <summary>Raised before and after rows move, so the view can slide them to their new places.</summary>
    public event Action? TodosReordering;
    public event Action? TodosReordered;

    /// <summary>Moves todos into <see cref="TodoOrder"/> (Move, not Clear + Add, so rows keep their state).</summary>
    private void SortTodos()
    {
        if (_todoOrderHeld)
        {
            _todoSortPending = true;
            return;
        }
        _todoSortPending = false;

        var sorted = Todos.OrderBy(t => t, TodoOrder.Instance).ToList();
        if (sorted.SequenceEqual(Todos)) return;

        TodosReordering?.Invoke();
        for (int i = 0; i < sorted.Count; i++)
        {
            int at = Todos.IndexOf(sorted[i]);
            if (at != i) Todos.Move(at, i);
        }
        TodosReordered?.Invoke();
    }

    /// <summary>
    /// Open todos with a time, soonest first (overdue ones end up on top); then open todos without
    /// a time, newest first; then done todos at the bottom, most recently done first.
    /// </summary>
    private sealed class TodoOrder : IComparer<TodoItem>
    {
        public static readonly TodoOrder Instance = new();

        public int Compare(TodoItem? a, TodoItem? b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a is null) return 1;
            if (b is null) return -1;

            int group = Group(a).CompareTo(Group(b));
            if (group != 0) return group;

            return Group(a) switch
            {
                0 => Nullable.Compare(a.Due, b.Due) is var c && c != 0 ? c : a.CreatedAt.CompareTo(b.CreatedAt),
                1 => b.CreatedAt.CompareTo(a.CreatedAt),
                _ => Nullable.Compare(b.CompletedAt, a.CompletedAt),
            };
        }

        private static int Group(TodoItem t) => t.IsDone ? 2 : t.Due is not null ? 0 : 1;
    }

    // ---- Home page wallpaper -----------------------------------------------

    private ImageSource? _homeWallpaper = WallpaperService.Load();

    /// <summary>The user's own picture for the home page; null shows the "pick a picture" hint.</summary>
    public ImageSource? HomeWallpaper
    {
        get => _homeWallpaper;
        private set
        {
            if (!Set(ref _homeWallpaper, value)) return;
            OnPropertyChanged(nameof(HasHomeWallpaper));
            RaiseHomeBackdrop();
        }
    }

    public bool HasHomeWallpaper => _homeWallpaper != null;

    /// <summary>Uses <paramref name="path"/> as the home picture. Returns false if it isn't a readable image.</summary>
    public bool SetHomeWallpaper(string path)
    {
        try
        {
            HomeWallpaper = WallpaperService.Set(path);
            return true;
        }
        catch (Exception ex)
        {
            App.Log($"首頁圖片設定失敗（{path}）：{ex.Message}");
            return false;
        }
    }

    public void ClearHomeWallpaper()
    {
        WallpaperService.Clear();
        HomeWallpaper = null;
    }

    // ---- Home page backdrop (driven by Settings → 首頁) ---------------------

    private static HomeSettings HomeCfg => SettingsService.Current.Home;

    /// <summary>What fills the islet behind the home page, or null for nothing (plain islet).</summary>
    public Brush? HomeBackdropBrush
    {
        get
        {
            switch (HomeCfg.Background)
            {
                case HomeBackgroundKind.Color:
                    var color = SettingsViewModel.TryParseColor(HomeCfg.Color) ?? Colors.Black;
                    return MakeBrush(color);

                case HomeBackgroundKind.MusicCover:
                    return _track?.Cover is { } cover ? MakeImageBrush(cover, HomeImageFit.Fill) : null;

                default:
                    return _homeWallpaper is { } img ? MakeImageBrush(img, HomeCfg.Fit) : null;
            }
        }
    }

    public bool HasHomeBackdrop => HomeBackdropBrush is not null;

    /// <summary>The home page has nothing to show yet: display a hint instead.</summary>
    public bool HomeShowHint => !HasHomeBackdrop;

    /// <summary>Clicking the hint opens the picture picker (only in picture mode).</summary>
    public bool HomeHintClickable => HomeCfg.Background == HomeBackgroundKind.Image;

    public string HomeHintText => HomeCfg.Background == HomeBackgroundKind.MusicCover
        ? "播放音樂時會顯示封面"
        : "點一下選擇首頁圖片";

    public string HomeHintGlyph => HomeCfg.Background == HomeBackgroundKind.MusicCover ? "\uE8D6" : "\uE91B";

    public double HomeDimOpacity => HomeCfg.Dim / 100.0;
    public double HomeBlurRadius => HomeCfg.Blur;

    /// <summary>Blurring softens the picture's edges into transparency; grow it past the islet so the
    /// rounded clip cuts off the soft edge.</summary>
    public System.Windows.Thickness HomeBlurMargin => new(-HomeCfg.Blur * 1.5);

    private void RaiseHomeBackdrop()
    {
        foreach (var name in new[]
        {
            nameof(HomeBackdropBrush), nameof(HasHomeBackdrop), nameof(HomeShowHint), nameof(HomeHintClickable),
            nameof(HomeHintText), nameof(HomeHintGlyph), nameof(HomeDimOpacity), nameof(HomeBlurRadius),
            nameof(HomeBlurMargin),
        })
            OnPropertyChanged(name);
    }

    private static ImageBrush MakeImageBrush(ImageSource image, HomeImageFit fit)
    {
        var brush = new ImageBrush(image)
        {
            Stretch = fit switch
            {
                HomeImageFit.Fit => Stretch.Uniform,
                HomeImageFit.Stretch => Stretch.Fill,
                _ => Stretch.UniformToFill,
            },
            AlignmentX = AlignmentX.Center,
            AlignmentY = AlignmentY.Center,
        };
        brush.Freeze();
        return brush;
    }

    // ---- Timer page --------------------------------------------------------

    private static readonly Brush TimerBrush = MakeBrush(Color.FromRgb(0xFF, 0x9F, 0x0A));

    public TimerViewModel Timer { get; } = new();

    // ---- Performance page --------------------------------------------------

    public PerformanceViewModel Perf { get; } = new(Dispatcher.CurrentDispatcher);

    private void OnTimerFinished(TimeSpan duration)
    {
        System.Media.SystemSounds.Exclamation.Play();
        // A timer the user set themselves should get through even in do-not-disturb.
        Peek("⏱", TimerBrush, $"計時結束 · {TimerViewModel.DescribeDuration(duration)}", force: true);
    }

    // ---- Clock tick --------------------------------------------------------

    private void OnTick(object? sender, EventArgs e)
    {
        _now = DateTime.Now;
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(DateText));
        OnPropertyChanged(nameof(ClockText));

        if (IsPlaying) RaiseProgress();
        UpdateTodoRing();

        // After the user flips the switch in Settings, pick it up without a restart.
        if (_notif.Access == NotificationAccess.Denied && _now.Second % 5 == 0) _ = _notif.StartAsync();
    }

    private static SolidColorBrush MakeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
