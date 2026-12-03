using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Islet.Models;
using Islet.Services;

namespace Islet.Shell;

/// <summary>
/// Drag-to-delete for the todo list. Settings → 待辦 picks the gesture:
/// <list type="bullet">
/// <item>Swipe: drag a row left (iOS style). A red delete area opens behind it; letting go past half
/// the row deletes it, a shorter swipe leaves the delete button showing.</item>
/// <item>Throw: lift the row out of the list. A snapshot of it follows the cursor in its own window
/// (the islet clips its content, so the row itself can't leave), and dropping it outside the islet
/// lets it fall away. Dropped inside, it springs back.</item>
/// </list>
/// Each row is a Grid: child 0 is the red backdrop holding the delete button, child 1 is the row content.
/// </summary>
internal sealed class TodoDragController
{
    private const double StartDistance = 6;     // movement before a press becomes a drag
    private const double OpenOffset = -72;      // a swipe that stays open shows a button this wide

    private enum Mode { None, Pending, Swipe, Throw }

    private readonly Window _window;
    private readonly FrameworkElement _islet;
    private readonly Action<TodoItem> _remove;
    private readonly ConditionalWeakTable<Grid, SpringAnimator> _springs = new();
    private readonly List<(long Ms, Point P)> _samples = new();

    private Mode _mode;
    private Grid? _row;           // row being pressed or dragged
    private Point _start;         // where the press began (screen DIPs)
    private double _baseOffset;   // the row's swipe offset when the press began
    private Grid? _openRow;       // row left open with its delete button showing

    private TodoGhostWindow? _ghost;
    private Point _grab;          // cursor position inside the lifted row

    public TodoDragController(Window window, FrameworkElement islet, Action<TodoItem> remove)
    {
        _window = window;
        _islet = islet;
        _remove = remove;
    }

    /// <summary>True while a row is being dragged; the islet must not collapse under it.</summary>
    public bool IsDragging => _mode is Mode.Swipe or Mode.Throw;

    /// <summary>Raised when a drag ends (released or cancelled).</summary>
    public event Action? DragFinished;

    // ---- Mouse events (forwarded from the row template) --------------------

    public void MouseDown(Grid row, MouseButtonEventArgs e)
    {
        try { DoMouseDown(row, e); }
        catch (Exception ex) { Abort(row, ex); }
    }

    private void DoMouseDown(Grid row, MouseButtonEventArgs e)
    {
        if (IsDragging) return;
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null) return;   // the delete button

        if (_openRow is not null && _openRow != row) CloseOpenRow();

        _row = row;
        _mode = Mode.Pending;
        _start = ScreenPoint(e);
        _baseOffset = Front(row).X;
        _samples.Clear();
        AddSample(_start);
    }

    public void MouseMove(Grid row, MouseEventArgs e)
    {
        try { DoMouseMove(row, e); }
        catch (Exception ex) { Abort(row, ex); }
    }

    private void DoMouseMove(Grid row, MouseEventArgs e)
    {
        if (_row != row || _mode == Mode.None) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (_mode == Mode.Pending) Forget();
            return;
        }

        var p = ScreenPoint(e);
        AddSample(p);
        var d = p - _start;

        if (_mode == Mode.Pending)
        {
            if (Math.Abs(d.X) < StartDistance && Math.Abs(d.Y) < StartDistance) return;

            bool horizontal = Math.Abs(d.X) >= Math.Abs(d.Y);
            bool swipeLike = horizontal && (d.X < 0 || _baseOffset < 0);   // rightwards only closes an open row
            var next = SettingsService.Current.Todo.DeleteGesture switch
            {
                TodoDeleteGesture.Swipe => horizontal ? Mode.Swipe : Mode.None,
                TodoDeleteGesture.Throw => Mode.Throw,
                _ => swipeLike ? Mode.Swipe : Mode.Throw,
            };
            if (next == Mode.None)
            {
                Forget();
                return;
            }

            _mode = next;
            row.CaptureMouse();   // also takes the press away from the checkbox, so it won't toggle
            if (_mode == Mode.Throw) BeginThrow(row, p);
            else Spring(row).Reset(_baseOffset);
        }

        if (_mode == Mode.Swipe) SetSwipe(row, Rubber(_baseOffset + d.X, row.ActualWidth));
        else if (_mode == Mode.Throw) MoveGhost(p);
        e.Handled = true;
    }

    public void MouseUp(Grid row, MouseButtonEventArgs e)
    {
        try { DoMouseUp(row, e); }
        catch (Exception ex) { Abort(row, ex); }
    }

    private void DoMouseUp(Grid row, MouseButtonEventArgs e)
    {
        if (_row != row) return;
        if (!IsDragging)
        {
            Forget();
            if (_openRow == row)
            {
                // A tap on a row that's swiped open just closes it (and doesn't tick its checkbox).
                CloseOpenRow();
                Mouse.Capture(null);   // the checkbox took capture on press; release it without a click
                e.Handled = true;
            }
            return;
        }

        e.Handled = true;   // the checkbox under the cursor must not see this as a click
        var p = ScreenPoint(e);
        AddSample(p);
        Finish(row, p, Velocity(), cancelled: false);
    }

    /// <summary>Capture was taken away (Alt+Tab, a dialog…): put things back where they were.</summary>
    public void LostCapture(Grid row)
    {
        if (_row != row || !IsDragging) return;
        try { Finish(row, _start, new Vector(), cancelled: true); }
        catch (Exception ex) { Abort(row, ex); }
    }

    /// <summary>The delete button of a row that was swiped open.</summary>
    public void DeleteButtonClicked(Button button)
    {
        if (FindAncestor<Grid>(button, g => Equals(g.Tag, "todo-row")) is not { } row) return;
        try { SlideOutAndRemove(row); }
        catch (Exception ex) { Abort(row, ex); }
    }

    /// <summary>The islet collapsed: close any open row without animating.</summary>
    public void Reset()
    {
        if (_openRow is null) return;
        Spring(_openRow).Reset(0);
        SetSwipe(_openRow, 0);
        _openRow = null;
    }

    private void Finish(Grid row, Point p, Vector v, bool cancelled)
    {
        var mode = _mode;
        _mode = Mode.None;   // before releasing capture, so LostCapture ignores it
        _row = null;
        if (row.IsMouseCaptured) row.ReleaseMouseCapture();

        if (mode == Mode.Swipe) ReleaseSwipe(row, cancelled ? 0 : v.X);
        else if (mode == Mode.Throw) ReleaseThrow(row, p, v, cancelled);

        DragFinished?.Invoke();
    }

    /// <summary>
    /// Something went wrong mid-drag: log it and put everything back — release the mouse, drop the
    /// ghost, show the row where it was — so a bug costs one drag instead of a stuck islet.
    /// </summary>
    private void Abort(Grid row, Exception ex)
    {
        App.Log($"待辦拖曳出錯，已還原：{ex}");

        var ghost = _ghost;
        _ghost = null;
        _mode = Mode.None;
        _row = null;
        if (_openRow == row) _openRow = null;

        try { ghost?.Close(); } catch { }
        try
        {
            if (row.IsMouseCaptured) row.ReleaseMouseCapture();
            row.BeginAnimation(UIElement.OpacityProperty, null);
            row.Opacity = 1;
            row.IsHitTestVisible = true;
            Front(row).BeginAnimation(TranslateTransform.XProperty, null);
            Spring(row).Reset(0);
            SetSwipe(row, 0);
        }
        catch (Exception again)
        {
            App.Log($"還原待辦列失敗：{again.Message}");
        }

        DragFinished?.Invoke();
    }

    private void Forget()
    {
        _mode = Mode.None;
        _row = null;
    }

    // ---- Swipe -------------------------------------------------------------

    /// <summary>Past either end the row resists, like a rubber band.</summary>
    private static double Rubber(double x, double width)
    {
        if (x > 0) return x * 0.25;
        if (x < -width) return -width + (x + width) * 0.3;
        return x;
    }

    private void ReleaseSwipe(Grid row, double vx)
    {
        double x = Front(row).X;
        double w = Math.Max(1, row.ActualWidth);
        bool fullDelete = SettingsService.Current.Todo.SwipeFullDelete;

        if (fullDelete && (x < -w * 0.5 || (vx < -1400 && x < OpenOffset / 2)))
        {
            SlideOutAndRemove(row);
        }
        else if (vx < 400 && (x < OpenOffset / 2 || (vx < -500 && x < 0)))
        {
            _openRow = row;
            Spring(row).SetTarget(OpenOffset);
        }
        else
        {
            if (_openRow == row) _openRow = null;
            Spring(row).SetTarget(0);
        }
    }

    private void CloseOpenRow()
    {
        if (_openRow is null) return;
        Spring(_openRow).SetTarget(0);
        _openRow = null;
    }

    private SpringAnimator Spring(Grid row) => _springs.GetValue(row, r =>
    {
        var spring = new SpringAnimator(new[] { 0.0 }, stiffness: 700, damping: 42);
        spring.Updated += v => SetSwipe(r, v[0]);
        return spring;
    });

    /// <summary>Slides the row content to <paramref name="x"/> and opens the red area behind it.</summary>
    private void SetSwipe(Grid row, double x)
    {
        Front(row).X = x;
        var back = (Border)row.Children[0];
        var button = (Button)back.Child;
        back.Opacity = x < 0 ? Math.Min(1, -x / 24) : 0;
        button.Width = Math.Max(0, -x);

        // The bin pops a little once letting go would delete.
        bool armed = SettingsService.Current.Todo.SwipeFullDelete && x < -row.ActualWidth * 0.5;
        if (button.Content is FrameworkElement icon && !Equals(icon.Tag, armed))
        {
            if (icon.RenderTransform is not ScaleTransform { IsFrozen: false } scale)
            {
                scale = new ScaleTransform();   // own instance; see Front()
                icon.RenderTransform = scale;
                icon.RenderTransformOrigin = new Point(0.5, 0.5);
            }
            icon.Tag = armed;
            var to = armed ? 1.3 : 1.0;
            var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(140)) { EasingFunction = new BackEase { Amplitude = 0.6 } };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }
    }

    private void SlideOutAndRemove(Grid row)
    {
        if (_openRow == row) _openRow = null;
        Spring(row).Reset(Front(row).X);
        row.IsHitTestVisible = false;

        var back = (Border)row.Children[0];
        back.Opacity = 1;
        ((Button)back.Child).Width = row.ActualWidth;

        var slide = new DoubleAnimation(-row.ActualWidth - 16, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        slide.Completed += (_, _) => CollapseAndRemove(row);
        Front(row).BeginAnimation(TranslateTransform.XProperty, slide);
    }

    /// <summary>Folds the row's space away, then removes the item from the list.</summary>
    private void CollapseAndRemove(Grid row)
    {
        if (row.DataContext is not TodoItem item) return;
        row.IsHitTestVisible = false;

        var duration = TimeSpan.FromMilliseconds(190);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var height = new DoubleAnimation(row.ActualHeight, 0, duration) { EasingFunction = ease };
        height.Completed += (_, _) => _remove(item);
        row.BeginAnimation(FrameworkElement.HeightProperty, height);
        row.BeginAnimation(FrameworkElement.MarginProperty, new ThicknessAnimation(new Thickness(0), duration) { EasingFunction = ease });
        row.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, duration));
    }

    // ---- Throw -------------------------------------------------------------

    private void BeginThrow(Grid row, Point p)
    {
        if (_openRow == row) _openRow = null;
        Spring(row).Reset(0);
        SetSwipe(row, 0);

        var content = (FrameworkElement)row.Children[1];
        var bounds = ScreenRect(content);
        _grab = new Point(p.X - bounds.X, p.Y - bounds.Y);

        _ghost = new TodoGhostWindow(Snapshot(content), bounds.Size, _window);
        _ghost.MoveTo(bounds.TopLeft, 0);
        _ghost.Show();
        _ghost.Lift();

        // Leave a faint placeholder where the row was.
        row.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.25, TimeSpan.FromMilliseconds(120)));
    }

    private void MoveGhost(Point p)
    {
        if (_ghost is null) return;
        double tilt = Math.Clamp(Velocity().X * 0.01, -12, 12);
        _ghost.MoveTo(new Point(p.X - _grab.X, p.Y - _grab.Y), _ghost.Tilt * 0.75 + tilt * 0.25);
        _ghost.SetDanger(IsOutsideIslet(p));
    }

    private void ReleaseThrow(Grid row, Point p, Vector v, bool cancelled)
    {
        var ghost = _ghost;
        _ghost = null;
        if (ghost is null) return;

        if (!cancelled && IsOutsideIslet(p))
        {
            ghost.Fall(v);
            CollapseAndRemove(row);
            return;
        }

        var home = ScreenRect((FrameworkElement)row.Children[1]).TopLeft;
        ghost.ReturnTo(home, () =>
        {
            row.BeginAnimation(UIElement.OpacityProperty, null);
            row.Opacity = 1;
        });
    }

    private bool IsOutsideIslet(Point screen) => !ScreenRect(_islet).Contains(screen);

    /// <summary>Picture of the row as it looks now, at the screen's real resolution.</summary>
    private static ImageSource Snapshot(FrameworkElement element)
    {
        var dpi = VisualTreeHelper.GetDpi(element);
        double w = element.ActualWidth * IsletWindow.UiScale, h = element.ActualHeight * IsletWindow.UiScale;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.Fill }, null, new Rect(0, 0, w, h));

        var bitmap = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(w * dpi.DpiScaleX)), Math.Max(1, (int)Math.Ceiling(h * dpi.DpiScaleY)),
            96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    // ---- Helpers -----------------------------------------------------------

    /// <summary>
    /// The row content's own slide transform. Created here rather than in XAML: WPF freezes and shares
    /// Freezables declared inside a DataTemplate, so a transform from the template can't be changed.
    /// </summary>
    private static TranslateTransform Front(Grid row)
    {
        var content = (UIElement)row.Children[1];
        if (content.RenderTransform is TranslateTransform { IsFrozen: false } t) return t;
        t = new TranslateTransform();
        content.RenderTransform = t;
        return t;
    }

    /// <summary>Cursor position in screen DIPs (keeps working outside the window while captured).</summary>
    private Point ScreenPoint(MouseEventArgs e)
    {
        var p = e.GetPosition(_window);
        return new Point(_window.Left + p.X, _window.Top + p.Y);
    }

    private Rect ScreenRect(FrameworkElement element)
    {
        var r = element.TransformToAncestor(_window).TransformBounds(new Rect(element.RenderSize));
        r.Offset(_window.Left, _window.Top);
        return r;
    }

    private void AddSample(Point p)
    {
        long now = Environment.TickCount64;
        _samples.Add((now, p));
        _samples.RemoveAll(s => now - s.Ms > 100);
    }

    /// <summary>Recent cursor speed in DIPs per second.</summary>
    private Vector Velocity()
    {
        if (_samples.Count < 2) return new Vector();
        var (t0, p0) = _samples[0];
        var (t1, p1) = _samples[^1];
        double dt = (t1 - t0) / 1000.0;
        return dt < 0.01 ? new Vector() : (p1 - p0) / dt;
    }

    private static T? FindAncestor<T>(DependencyObject? d, Func<T, bool>? match = null) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T t && (match is null || match(t))) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }
}

/// <summary>
/// The lifted copy of a todo row. A borderless, click-through, never-focused window, so it can travel
/// anywhere on screen while the islet window stays its own size.
/// </summary>
internal sealed class TodoGhostWindow : Window
{
    private const double Pad = 90;   // room around the card for its shadow and tilt

    private static readonly SolidColorBrush DangerRed = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)));

    private readonly Border _card;
    private readonly Border _danger;
    private readonly RotateTransform _rotate = new();
    private readonly ScaleTransform _scale = new(1, 1);
    private bool _isDanger;

    public TodoGhostWindow(ImageSource image, Size size, Window owner)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        Owner = owner;
        Width = size.Width + Pad * 2;
        Height = size.Height + Pad * 2;

        _danger = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1.5),
            BorderBrush = DangerRed,
            Background = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0x45, 0x3A)),
            Opacity = 0,
            Child = new TextBlock
            {
                Text = "",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
            },
        };

        var grid = new Grid();
        grid.Children.Add(new Image { Source = image, Width = size.Width, Height = size.Height, Stretch = Stretch.Fill });
        grid.Children.Add(_danger);

        _card = new Border
        {
            Width = size.Width,
            Height = size.Height,
            CornerRadius = new CornerRadius(8),
            Background = (Brush?)Application.Current.TryFindResource("Islet.Background") ?? Brushes.Black,
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush?)Application.Current.TryFindResource("Surface.Hover") ?? Brushes.Gray,
            Child = grid,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { _scale, _rotate } },
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 8, Opacity = 0.55, Color = Colors.Black },
        };
        Content = new Grid { Children = { _card } };
    }

    public double Tilt => _rotate.Angle;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        int ex = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE,
            ex | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
    }

    /// <summary>Places the card's top-left corner at a screen point (DIPs).</summary>
    public void MoveTo(Point topLeft, double tilt)
    {
        Left = topLeft.X - Pad;
        Top = topLeft.Y - Pad;
        _rotate.Angle = tilt;
    }

    private Point CardTopLeft => new(Left + Pad, Top + Pad);

    /// <summary>Picked up: grows slightly.</summary>
    public void Lift() => ScaleTo(1.04, 160);

    /// <summary>Outside the islet: turns red and shrinks a touch, "let go and it's gone".</summary>
    public void SetDanger(bool on)
    {
        if (on == _isDanger) return;
        _isDanger = on;
        _danger.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(120)));
        ScaleTo(on ? 0.94 : 1.04, 160);
    }

    /// <summary>Dropped outside: keeps the throw's speed, falls under gravity, spins and fades.</summary>
    public void Fall(Vector velocity)
    {
        const double Gravity = 3000, Duration = 0.6, MaxSpeed = 2400;
        if (velocity.Length > MaxSpeed) velocity *= MaxSpeed / velocity.Length;

        var pos = CardTopLeft;
        double angle = _rotate.Angle;
        double spin = Math.Clamp(velocity.X * 0.3, -420, 420);
        if (Math.Abs(spin) < 60) spin = spin < 0 ? -60 : 60;
        double startScale = _scale.ScaleX;
        TimeSpan last = TimeSpan.Zero;
        double t = 0;

        _danger.BeginAnimation(OpacityProperty, null);
        _danger.Opacity = 1;

        EventHandler? tick = null;
        tick = (_, e) =>
        {
            try { Step(e); }
            catch (Exception ex)
            {
                App.Log($"待辦掉落動畫出錯：{ex.Message}");
                CompositionTarget.Rendering -= tick;
                Close();
            }
        };

        void Step(EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            double dt = last == TimeSpan.Zero ? 1.0 / 60 : Math.Min((now - last).TotalSeconds, 1.0 / 30);
            last = now;
            if (dt <= 0) return;
            t += dt;

            velocity.Y += Gravity * dt;
            pos += velocity * dt;
            angle += spin * dt;

            double k = Math.Clamp(t / Duration, 0, 1);
            double s = startScale * (1 - 0.25 * k);
            _scale.ScaleX = _scale.ScaleY = s;
            _card.Opacity = 1 - Math.Clamp((t - Duration * 0.35) / (Duration * 0.65), 0, 1);
            MoveTo(pos, angle);

            if (t < Duration) return;
            CompositionTarget.Rendering -= tick;
            Close();
        }
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        CompositionTarget.Rendering += tick;
    }

    /// <summary>Dropped inside the islet: springs back onto its row, then disappears.</summary>
    public void ReturnTo(Point topLeft, Action done)
    {
        SetDanger(false);
        ScaleTo(1, 180);

        var from = CardTopLeft;
        var spring = new SpringAnimator(new[] { from.X, from.Y, _rotate.Angle }, stiffness: 520, damping: 36);
        spring.Updated += v => MoveTo(new Point(v[0], v[1]), v[2]);
        spring.Completed += () =>
        {
            done();
            Close();
        };
        spring.SetTarget(topLeft.X, topLeft.Y, 0);
    }

    private void ScaleTo(double to, int ms)
    {
        var anim = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }
}
