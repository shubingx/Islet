using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Islet.Controls;

/// <summary>
/// Slim vertical scrollbar for the islet's lists, shown as a small dot with a comet trail.
/// <list type="bullet">
/// <item>Hidden until the list moves (wheel, touchpad, dragging) or the pointer is over it.</item>
/// <item>The dot glides after the thumb's centre (and sits right on it while dragged), so it never jumps, even on a tall track.</item>
/// <item>Clicking the track glides the list (and the dot) to that spot.</item>
/// <item>A trail follows behind the dot and is pulled in slowly; at the list's edge it is pulled in fast.</item>
/// <item>The bar only fades out once the dot has settled and the trail is gone.</item>
/// </list>
/// </summary>
/// <remarks>
/// The template needs a <see cref="Track"/> named <c>PART_Track</c> (its thumb is just an invisible grab
/// area), a <see cref="Canvas"/> named <c>PART_TailCanvas</c>, and inside that canvas a <see cref="Rectangle"/>
/// named <c>PART_Tail</c> and a <see cref="Shape"/> named <c>PART_Dot</c> with a <see cref="ScaleTransform"/>.
/// </remarks>
public sealed class CometScrollBar : ScrollBar
{
    // Dot position: eases after the thumb instead of sitting exactly on it. On a tall track with a short
    // scroll range (the settings window) one wheel notch moves the thumb a long way in a few frames,
    // which made the dot look like it teleported. Dragging still follows the pointer exactly.
    private const double DotTauMs = 85;

    // Dot size
    private const double ScaleTauMs = 60;
    private const double HoverScale = 1.25;
    private const double DragScale = 1.45;

    // Trail
    private const double TailTauMs = 260;       // how fast the trail catches up with the dot
    private const double DragTailTauMs = 650;   // …slower while dragging
    private const double EdgeTailTauMs = 22;    // …and fast once the dot has reached the list's edge
    private const double MaxTail = 40;          // longest trail, in pixels
    private const double MaxDragTail = 72;      // longest trail while dragging
    private const double TailOpacity = 0.6;

    // Show / hide
    private static readonly TimeSpan HideDelay = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan FadeIn = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan FadeOut = TimeSpan.FromMilliseconds(320);

    private Track? _track;
    private Canvas? _canvas;
    private Rectangle? _tail;
    private LinearGradientBrush? _tailBrush;
    private FrameworkElement? _dot;
    private ScaleTransform? _dotScale;

    private readonly DispatcherTimer _hideTimer;
    private bool _rendering;
    private bool _shown;
    private bool _placed;                       // dot/trail positions have been initialised
    private double _dotY;                       // dot centre (eases after the thumb; exact while dragging)
    private double _lag;                        // far end of the trail
    private double _scale = 1;
    private TimeSpan _lastFrame;

    public CometScrollBar()
    {
        Opacity = 0;
        _hideTimer = new DispatcherTimer { Interval = HideDelay };
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); if (!IsBusy) Hide(); };
        Unloaded += (_, _) => { StopRendering(); _hideTimer.Stop(); };
        SizeChanged += (_, _) => StartRendering();
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _track = GetTemplateChild("PART_Track") as Track;
        _canvas = GetTemplateChild("PART_TailCanvas") as Canvas;
        _tail = GetTemplateChild("PART_Tail") as Rectangle;
        _dot = GetTemplateChild("PART_Dot") as FrameworkElement;

        _tailBrush = _tail?.Fill as LinearGradientBrush;
        if (_tailBrush is { IsFrozen: true }) { _tailBrush = _tailBrush.Clone(); _tail!.Fill = _tailBrush; }

        _dotScale = _dot?.RenderTransform as ScaleTransform;
        if (_dotScale is { IsFrozen: true }) { _dotScale = _dotScale.Clone(); _dot!.RenderTransform = _dotScale; }

        if (_tail != null) _tail.Visibility = Visibility.Collapsed;
        _placed = false;
        StartRendering();
    }

    // ---- Triggers ------------------------------------------------------------

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        Show();
        StartRendering();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        // The list grew or shrank: the thumb moved without scrolling, so let the dot follow.
        if (e.Property == MaximumProperty || e.Property == ViewportSizeProperty) StartRendering();
    }

    protected override void OnMouseEnter(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        Show();
        StartRendering();
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        StartRendering();
        ScheduleHide();
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        StartRendering();   // a thumb drag just ended: shrink the dot back
        ScheduleHide();
    }

    protected override void OnPreviewMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        StartRendering();   // a drag may be starting: grow the dot
        Show();

        // A press on the dot's grab area starts a drag as usual.
        if (_track == null || IsInside<Thumb>(e.OriginalSource as DependencyObject))
        {
            base.OnPreviewMouseLeftButtonDown(e);
            return;
        }

        // A press anywhere else on the track glides straight to that spot.
        double value = Math.Clamp(_track.ValueFromPoint(e.GetPosition(_track)), Minimum, Maximum);
        if (SmoothScroller.For(TemplatedParent as ScrollViewer) is { } smooth) smooth.ScrollTo(value);
        else Value = value;
        e.Handled = true;
    }

    private static bool IsInside<T>(DependencyObject? d) where T : DependencyObject
    {
        for (; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T) return true;
        return false;
    }

    /// <summary>Hovered, being dragged, or still animating: the bar must stay visible.</summary>
    private bool IsBusy => IsMouseOver || (_track?.Thumb?.IsDragging ?? false) || _rendering;

    // ---- Show / hide ---------------------------------------------------------

    private void Show()
    {
        _hideTimer.Stop();
        if (_shown) return;
        _shown = true;
        BeginAnimation(OpacityProperty, new DoubleAnimation(1, FadeIn) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void ScheduleHide()
    {
        if (!_shown || IsBusy) return;
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void Hide()
    {
        if (!_shown) return;
        _shown = false;
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, FadeOut) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
    }

    // ---- Animation loop --------------------------------------------------------

    private void StartRendering()
    {
        if (_rendering) return;
        _rendering = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnRendering;
        if (_tail != null) _tail.Visibility = Visibility.Collapsed;
    }

    private static double Approach(double value, double target, double dt, double tauMs)
        => value + (target - value) * (1 - Math.Exp(-dt / tauMs));

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs args ? args.RenderingTime : TimeSpan.Zero;
        double dt = _lastFrame == TimeSpan.Zero ? 16 : (now - _lastFrame).TotalMilliseconds;
        if (dt <= 0) return;                     // same frame reported twice
        _lastFrame = now;

        var thumb = _track?.Thumb;
        if (thumb == null || _canvas == null || _tail == null || _tailBrush == null || _dot == null
            || thumb.ActualHeight <= 0 || !thumb.IsVisible)
        {
            _placed = false;
            StopRendering();
            ScheduleHide();
            return;
        }

        bool dragging = thumb.IsDragging;
        double target = thumb.TranslatePoint(new Point(0, thumb.ActualHeight / 2), _canvas).Y;
        // Keep the whole dot (even enlarged) inside the track, whatever the thumb's layout does.
        double inset = _dot.Height / 2 * DragScale + 1;
        if (_canvas.ActualHeight > inset * 2) target = Math.Clamp(target, inset, _canvas.ActualHeight - inset);

        // While the bar is invisible there is nothing to animate: just put everything in place.
        if (!_placed || (!_shown && Opacity <= 0.01))
        {
            _dotY = _lag = target;
            _placed = true;
        }

        // 1. The dot glides after the thumb (on it exactly while being dragged).
        _dotY = dragging ? target : Approach(_dotY, target, dt, DotTauMs);
        if (Math.Abs(target - _dotY) < 0.3) _dotY = target;

        // 2. The trail chases the dot; once the dot has reached the list's edge, pull it in fast.
        bool atEdge = (Value <= Minimum + 0.5 || Value >= Maximum - 0.5) && Math.Abs(target - _dotY) < 1;
        double tailTau = atEdge ? EdgeTailTauMs : dragging ? DragTailTauMs : TailTauMs;
        double maxTail = dragging ? MaxDragTail : MaxTail;
        _lag = Approach(_lag, _dotY, dt, tailTau);
        _lag = Math.Clamp(_lag, _dotY - maxTail, _dotY + maxTail);
        double gap = _dotY - _lag;               // > 0: moving down, trail is above
        if (Math.Abs(gap) < 0.5) { _lag = _dotY; gap = 0; }

        // 3. The dot grows a little on hover, more while dragging.
        double scaleTarget = dragging ? DragScale : thumb.IsMouseOver ? HoverScale : 1;
        _scale = Approach(_scale, scaleTarget, dt, ScaleTauMs);
        if (Math.Abs(scaleTarget - _scale) < 0.005) _scale = scaleTarget;

        PlaceDot();
        PlaceTrail(gap, dragging);

        // Everything at rest: stop the loop and let the bar fade out.
        if (_dotY == target && gap == 0 && _scale == scaleTarget && !dragging)
        {
            StopRendering();
            ScheduleHide();
        }
    }

    private void PlaceDot()
    {
        _dot!.Visibility = Visibility.Visible;
        Canvas.SetLeft(_dot, (_canvas!.ActualWidth - _dot.Width) / 2);
        Canvas.SetTop(_dot, _dotY - _dot.Height / 2);
        if (_dotScale != null) _dotScale.ScaleX = _dotScale.ScaleY = _scale;
    }

    private void PlaceTrail(double gap, bool dragging)
    {
        var r = _tail!;
        if (gap == 0) { r.Visibility = Visibility.Collapsed; return; }

        double y1 = Math.Min(_lag, _dotY), y2 = Math.Max(_lag, _dotY);
        double w = dragging ? 4 : 3;
        r.Width = w;
        r.Height = y2 - y1;
        r.RadiusX = r.RadiusY = w / 2;
        Canvas.SetLeft(r, (_canvas!.ActualWidth - w) / 2);
        Canvas.SetTop(r, y1);
        r.Opacity = TailOpacity * Math.Min(1, Math.Abs(gap) / 6);

        // Solid end at the dot, transparent end trailing behind.
        _tailBrush!.StartPoint = new Point(0.5, gap > 0 ? 0 : 1);
        _tailBrush.EndPoint = new Point(0.5, gap > 0 ? 1 : 0);
        r.Visibility = Visibility.Visible;
    }
}
