using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Islet.Models;
using Islet.Services;
using Calendar = System.Windows.Controls.Calendar;

namespace Islet.Controls;

/// <summary>
/// The small clock pill that sets a todo's time, made for the islet: no form to fill in.
/// <list type="bullet">
/// <item>Wheel (or ↓↑ when focused): 30 minutes per notch, starting at the next :00 or :30.
/// Rolling back past the first slot clears the time.</item>
/// <item>Shift + wheel (Shift + ↑↓): one day per notch, same time of day.</item>
/// <item>Right-click (or Delete): clear.</item>
/// <item>Double-click: a calendar for dates further away; leaving the time blank makes it a date-only todo.</item>
/// </list>
/// The look comes from the TodoTimePill style in Themes/Controls.xaml.
/// </summary>
public sealed class TodoTimePill : Control
{
    private const int StepMinutes = 30;

    private Popup? _popup;
    private Calendar? _calendar;
    private TextBox? _timeBox;
    private int _wheelAccum;

    static TodoTimePill()
    {
        FocusableProperty.OverrideMetadata(typeof(TodoTimePill), new FrameworkPropertyMetadata(true));
    }

    public TodoTimePill()
    {
        // Relative text ("35 分後", "逾期") moves on with the clock; only listen while on screen.
        Loaded += (_, _) =>
        {
            MinuteClock.Ticked -= Refresh;
            MinuteClock.Ticked += Refresh;
            Refresh();
        };
        Unloaded += (_, _) => MinuteClock.Ticked -= Refresh;

        MouseEnter += (_, _) => UpdateActive();
        MouseLeave += (_, _) => UpdateActive();
        ContextMenuOpening += (_, e) => e.Handled = true;   // right-click clears; no islet menu here
    }

    // ---- Properties ----------------------------------------------------------

    public static readonly DependencyProperty DueProperty = DependencyProperty.Register(
        nameof(Due), typeof(DateTimeOffset?), typeof(TodoTimePill),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnDueChanged));

    /// <summary>The chosen moment; null when no time is set.</summary>
    public DateTimeOffset? Due
    {
        get => (DateTimeOffset?)GetValue(DueProperty);
        set => SetValue(DueProperty, value);
    }

    public static readonly DependencyProperty DueHasTimeProperty = DependencyProperty.Register(
        nameof(DueHasTime), typeof(bool), typeof(TodoTimePill),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnDueChanged));

    /// <summary>False for a date-only todo (Due then holds that day's midnight).</summary>
    public bool DueHasTime
    {
        get => (bool)GetValue(DueHasTimeProperty);
        set => SetValue(DueHasTimeProperty, value);
    }

    public static readonly DependencyProperty IsDoneProperty = DependencyProperty.Register(
        nameof(IsDone), typeof(bool), typeof(TodoTimePill), new PropertyMetadata(false, OnDueChanged));

    /// <summary>A done todo shows its time plainly: no countdown, never overdue.</summary>
    public bool IsDone
    {
        get => (bool)GetValue(IsDoneProperty);
        set => SetValue(IsDoneProperty, value);
    }

    private static readonly DependencyPropertyKey IsOverdueKey = DependencyProperty.RegisterReadOnly(
        nameof(IsOverdue), typeof(bool), typeof(TodoTimePill), new PropertyMetadata(false));
    public static readonly DependencyProperty IsOverdueProperty = IsOverdueKey.DependencyProperty;

    public bool IsOverdue => (bool)GetValue(IsOverdueProperty);

    private static readonly DependencyPropertyKey DisplayTextKey = DependencyProperty.RegisterReadOnly(
        nameof(DisplayText), typeof(string), typeof(TodoTimePill), new PropertyMetadata(""));
    public static readonly DependencyProperty DisplayTextProperty = DisplayTextKey.DependencyProperty;

    /// <summary>What the pill reads, e.g. "35 分後", "明天 09:30", "逾期 30 分"; empty when no time is set.</summary>
    public string DisplayText => (string)GetValue(DisplayTextProperty);

    private static readonly DependencyPropertyKey HasDueKey = DependencyProperty.RegisterReadOnly(
        nameof(HasDue), typeof(bool), typeof(TodoTimePill), new PropertyMetadata(false));
    public static readonly DependencyProperty HasDueProperty = HasDueKey.DependencyProperty;

    public bool HasDue => (bool)GetValue(HasDueProperty);

    private static void OnDueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((TodoTimePill)d).Refresh();

    /// <summary>Re-reads the text; runs on every <see cref="MinuteClock"/> tick.</summary>
    public void Refresh()
    {
        var now = DateTime.Now;
        SetValue(HasDueKey, Due is not null);
        SetValue(IsOverdueKey, Due is { } d && !IsDone && DueText.IsOverdue(d, DueHasTime, now));
        SetValue(DisplayTextKey, Due is { } due ? DueText.Describe(due, DueHasTime, now, IsDone) : "");
    }

    // ---- Active: hovered or picking --------------------------------------------

    /// <summary>True while the cursor is on the pill or its calendar is open.</summary>
    public bool IsActive { get; private set; }

    public static readonly RoutedEvent ActiveChangedEvent = EventManager.RegisterRoutedEvent(
        "ActiveChanged", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(TodoTimePill));

    /// <summary>Raised when <see cref="IsActive"/> changes; a list can hold its order meanwhile.</summary>
    public event RoutedEventHandler ActiveChanged
    {
        add => AddHandler(ActiveChangedEvent, value);
        remove => RemoveHandler(ActiveChangedEvent, value);
    }

    /// <summary>True while any pill's calendar is open (it lies outside the islet, which must stay open).</summary>
    public static bool IsPickerOpen { get; private set; }

    public static event Action? PickerClosed;

    private void UpdateActive()
    {
        bool active = IsMouseOver || _popup?.IsOpen == true;
        if (active == IsActive) return;
        IsActive = active;
        RaiseEvent(new RoutedEventArgs(ActiveChangedEvent, this));
    }

    // ---- Input -------------------------------------------------------------------

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        e.Handled = true;   // never scroll the list or flip the page from here

        // Touchpads send many small deltas: add them up to whole notches.
        _wheelAccum += e.Delta;
        int notches = _wheelAccum / Mouse.MouseWheelDeltaForOneLine;
        if (notches == 0) return;
        _wheelAccum -= notches * Mouse.MouseWheelDeltaForOneLine;

        // Wheel down = later, wheel up = earlier (like the ↓↑ keys).
        Step(-notches, byDay: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        Clear();
        e.Handled = true;
    }

    protected override void OnMouseDoubleClick(MouseButtonEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.ChangedButton != MouseButton.Left) return;
        OpenPicker();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool byDay = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Down: Step(+1, byDay); break;
            case Key.Up: Step(-1, byDay); break;
            case Key.Delete or Key.Back: Clear(); break;
            default: return;   // Enter and others bubble to the owner (e.g. "add this todo")
        }
        e.Handled = true;
    }

    // ---- Stepping ----------------------------------------------------------------

    /// <summary>Moves the time <paramref name="steps"/> slots later (negative: earlier).</summary>
    private void Step(int steps, bool byDay)
    {
        if (steps == 0) return;
        var first = NextSlot(DateTime.Now);

        if (Due is not { } due)
        {
            if (steps < 0) return;   // already as early as it gets
            Set(byDay ? first.AddDays(steps - 1) : first.AddMinutes(StepMinutes * (steps - 1)), hasTime: true);
            return;
        }

        var local = due.LocalDateTime;
        if (!DueHasTime)
        {
            if (byDay || steps < 0)
            {
                var day = local.Date.AddDays(steps);
                if (day < DateTime.Today) Clear();
                else Set(day, hasTime: false);
            }
            else
            {
                // A date-only todo gets a time: 09:00 that day, or the next slot if that has passed.
                var start = local.Date.AddHours(9);
                if (start < first) start = first;
                Set(start.AddMinutes(StepMinutes * (steps - 1)), hasTime: true);
            }
            return;
        }

        var next = byDay ? local.AddDays(steps) : local.AddMinutes(StepMinutes * steps);
        if (next < first)
        {
            if (steps < 0) Clear();          // rolled back past the first slot
            else Set(first, hasTime: true);  // an overdue time jumps forward to now-ish
            return;
        }
        Set(next, hasTime: true);
    }

    /// <summary>The next :00 or :30 strictly after <paramref name="now"/>.</summary>
    public static DateTime NextSlot(DateTime now)
    {
        int minutes = now.Hour * 60 + now.Minute;
        return now.Date.AddMinutes((minutes / StepMinutes + 1) * StepMinutes);
    }

    private void Set(DateTime local, bool hasTime)
    {
        // Set the flag first: Due changing re-sorts the list, which should see the final pair.
        DueHasTime = hasTime;
        Due = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local));
    }

    private void Clear()
    {
        DueHasTime = false;
        Due = null;
    }

    // ---- Calendar picker -----------------------------------------------------------

    private void OpenPicker()
    {
        _popup ??= BuildPicker();

        var local = Due?.LocalDateTime;
        _calendar!.DisplayDateStart = DateTime.Today;
        _calendar.SelectedDate = local is { } d && d.Date >= DateTime.Today ? d.Date : DateTime.Today;
        _calendar.DisplayDate = _calendar.SelectedDate.Value;
        _timeBox!.Text = local is { } t && DueHasTime ? t.ToString("HH:mm") : "";
        _timeBox.ClearValue(Control.BorderBrushProperty);

        _popup.IsOpen = true;
        IsPickerOpen = true;
        UpdateActive();
        // Focus once the popup's window exists.
        Dispatcher.InvokeAsync(() =>
        {
            _timeBox.Focus();
            _timeBox.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ClosePicker()
    {
        if (_popup is { IsOpen: true }) _popup.IsOpen = false;
    }

    private void ConfirmPicker()
    {
        var date = _calendar!.SelectedDate ?? DateTime.Today;
        string text = _timeBox!.Text.Trim();
        if (text.Length == 0)
        {
            Set(date.Date, hasTime: false);
        }
        else if (TryParseTime(text, out var time))
        {
            Set(date.Date + time, hasTime: true);
        }
        else
        {
            _timeBox.BorderBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A));
            _timeBox.Focus();
            return;
        }
        ClosePicker();
    }

    /// <summary>Accepts "9", "930", "0930", "9:30", "21.30".</summary>
    private static bool TryParseTime(string text, out TimeSpan time)
    {
        time = default;
        var m = Regex.Match(text, @"^(\d{1,2})(?:[:：.]?(\d{2}))?$");
        if (!m.Success) return false;
        int h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        if (h > 23 || min > 59) return false;
        time = new TimeSpan(h, min, 0);
        return true;
    }

    private Popup BuildPicker()
    {
        Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

        _calendar = new Calendar { Margin = new Thickness(0, 0, 0, 8) };
        // A Calendar in a Popup keeps the mouse captured after a click; let go so the next click works.
        _calendar.PreviewMouseUp += (_, _) =>
        {
            if (Mouse.Captured is CalendarItem) Mouse.Capture(null);
        };

        _timeBox = new TextBox
        {
            Width = 64,
            Padding = new Thickness(4, 2, 4, 2),
            Background = Res("Surface.Hover", Brushes.DimGray),
            Foreground = Res("Text.Primary", Brushes.White),
            CaretBrush = Res("Text.Primary", Brushes.White),
            BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "例如 9:30；留空表示只設日期",
        };
        _timeBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { ConfirmPicker(); e.Handled = true; }
            else if (e.Key == Key.Escape) { ClosePicker(); e.Handled = true; }
        };

        Button MakeButton(string text, Action click)
        {
            var b = new Button { Content = text, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
            if (TryFindResource("PillButton") is Style style) b.Style = style;
            b.Click += (_, _) => click();
            return b;
        }

        var timeRow = new DockPanel { LastChildFill = false };
        timeRow.Children.Add(new TextBlock
        {
            Text = "時間",
            Foreground = Res("Text.Secondary", Brushes.Gray),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 6, 0),
        });
        timeRow.Children.Add(_timeBox);
        var ok = MakeButton("確定", ConfirmPicker);
        var clear = MakeButton("清除", () => { Clear(); ClosePicker(); });
        DockPanel.SetDock(ok, Dock.Right);
        DockPanel.SetDock(clear, Dock.Right);
        timeRow.Children.Add(ok);
        timeRow.Children.Add(clear);

        var panel = new StackPanel();
        panel.Children.Add(_calendar);
        panel.Children.Add(timeRow);

        var popup = new Popup
        {
            PlacementTarget = this,
            Placement = PlacementMode.Bottom,
            VerticalOffset = 6,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            Child = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1E)),
                BorderBrush = Res("Surface.Hover", Brushes.DimGray),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10),
                Child = panel,
            },
        };
        popup.Closed += (_, _) =>
        {
            IsPickerOpen = false;
            UpdateActive();
            PickerClosed?.Invoke();
        };
        return popup;
    }
}
