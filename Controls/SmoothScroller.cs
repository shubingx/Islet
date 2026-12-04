using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Islet.Controls;

/// <summary>
/// Smooth scrolling and edge bounce for a <see cref="ScrollViewer"/>. Turned on per ScrollViewer with
/// <c>SmoothScroller.IsEnabled="True"</c> (the IsletScrollViewer style does this); the islet's wheel
/// handler then sends its wheel input here instead of letting the ScrollViewer jump.
/// <list type="bullet">
/// <item>Mouse wheel (whole notches of 120): the list glides to the new position. Fast spins add up on
/// the target, so they travel far without being slowed down by the animation.</item>
/// <item>Touchpad (small deltas): applied directly; touchpads are already smooth and extra easing would feel laggy.</item>
/// <item>Pushing past the top or bottom stretches the list a little and springs it back.</item>
/// <item>Dragging the scrollbar or anything else moving the list cancels the glide.</item>
/// </list>
/// </summary>
public sealed class SmoothScroller
{
    private const double GlideTauMs = 60;      // wheel glide: ~0.18 s to settle
    private const double MaxOverscroll = 32;   // furthest the list can be stretched past its edge, px
    private const double NotchBounce = 14;     // peak stretch from one wheel notch past the edge, px
    private const double TouchpadStretch = 0.35; // share of touchpad movement past the edge that stretches the list
    private const double SpringOmega = 20;     // bounce spring stiffness (rad/s)
    private const double SpringZeta = 0.75;    // bounce damping: a touch under critical, so it settles with a soft rebound

    // ---- Opt-in attached property ---------------------------------------------

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SmoothScroller), new PropertyMetadata(false));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static readonly ConditionalWeakTable<ScrollViewer, SmoothScroller> Instances = new();

    /// <summary>The scroller for <paramref name="sv"/>, or null if smooth scrolling isn't turned on for it.</summary>
    public static SmoothScroller? For(ScrollViewer? sv)
        => sv != null && GetIsEnabled(sv) ? Instances.GetValue(sv, s => new SmoothScroller(s)) : null;

    // ---- State ----------------------------------------------------------------

    private readonly ScrollViewer _sv;
    private double _pos;            // where we've put the list
    private double _target;         // where the list is gliding to
    private double _lastSet;        // the offset we last asked the ScrollViewer for
    private double _over;           // stretch past the edge, px (> 0: past the bottom, < 0: past the top)
    private double _overVel;        // px/s
    private double _pendingKick;    // bounce velocity to apply once the glide reaches the edge
    private bool _running;
    private TimeSpan _lastFrame;
    private TranslateTransform? _stretch;

    private SmoothScroller(ScrollViewer sv)
    {
        _sv = sv;
        _pos = _target = _lastSet = sv.VerticalOffset;
        sv.ScrollChanged += OnScrollChanged;
        sv.Unloaded += (_, _) => { Stop(); ResetStretch(); };
    }

    private double Max => Math.Max(0, _sv.ScrollableHeight);
    private static double Step => SystemParameters.WheelScrollLines * 16.0;   // what WPF itself scrolls per notch

    /// <summary>Can the list still move in this wheel direction? Judged by where it's heading, not where it is.</summary>
    public bool CanScroll(int delta) => delta < 0 ? _target < Max - 0.5 : _target > 0.5;

    /// <summary>Scroll by a wheel or touchpad delta (positive = up, like <c>MouseWheelEventArgs.Delta</c>).</summary>
    public void Scroll(int delta)
    {
        double px = -delta / 120.0 * Step;
        if (IsNotch(delta))
        {
            double wanted = _target + px;
            _target = Math.Clamp(wanted, 0, Max);
            double excess = wanted - _target;
            if (Math.Abs(excess) > 0.5) _pendingKick += KickVelocity(Math.Sign(excess) * Math.Min(1, Math.Abs(excess) / Step));
        }
        else
        {
            double wanted = _pos + px;
            _pos = _target = Math.Clamp(wanted, 0, Max);
            Stretch(wanted - _pos);
            Apply();
        }
        Start();
    }

    /// <summary>The list is already at its edge and keeps being pushed: stretch it and let it spring back.</summary>
    public void Overscroll(int delta)
    {
        double px = -delta / 120.0 * Step;
        if (IsNotch(delta)) _pendingKick += KickVelocity(Math.Sign(px));
        else Stretch(px);
        Start();
    }

    /// <summary>Glide to an offset (used by clicking the scrollbar's track).</summary>
    public void ScrollTo(double offset)
    {
        _target = Math.Clamp(offset, 0, Max);
        Start();
    }

    private static bool IsNotch(int delta) => delta != 0 && delta % 120 == 0;

    // ---- Bounce -----------------------------------------------------------------

    private double Resistance(double dir)
    {
        // Pushing further out gets harder the more it's already stretched; pulling back is free.
        if (Math.Sign(dir) != Math.Sign(_over) || _over == 0) return 1;
        return Math.Max(0, 1 - Math.Abs(_over) / MaxOverscroll);
    }

    /// <summary>Spring velocity that gives a peak stretch of NotchBounce×<paramref name="amount"/>.</summary>
    private static double KickVelocity(double amount) => amount * NotchBounce * SpringOmega * Math.E;

    private void Stretch(double px)
    {
        if (Math.Abs(px) < 0.01) return;
        _over += px * TouchpadStretch * Resistance(px);
        _over = Math.Clamp(_over, -MaxOverscroll, MaxOverscroll);
    }

    private void ResetStretch()
    {
        _over = _overVel = _pendingKick = 0;
        if (_stretch != null) _stretch.Y = 0;
    }

    // ---- Loop --------------------------------------------------------------------

    private void Start()
    {
        if (_running) return;
        _running = true;
        _lastFrame = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        double dtMs = _lastFrame == TimeSpan.Zero ? 16 : (now - _lastFrame).TotalMilliseconds;
        if (dtMs <= 0) return;
        _lastFrame = now;
        dtMs = Math.Min(dtMs, 50);               // after a hitch, don't jump

        // Glide.
        _target = Math.Clamp(_target, 0, Max);
        _pos += (_target - _pos) * (1 - Math.Exp(-dtMs / GlideTauMs));
        if (Math.Abs(_target - _pos) < 0.3) _pos = _target;

        // A wheel notch past the edge bounces only once the glide has actually reached the edge.
        if (_pendingKick != 0 && Math.Abs(_target - _pos) < 2)
        {
            _overVel += _pendingKick * Resistance(_pendingKick);
            _pendingKick = 0;
        }

        // Spring the stretch back (a few small steps per frame keep it stable).
        double dt = dtMs / 1000;
        int steps = (int)Math.Ceiling(dtMs / 8);
        for (int i = 0; i < steps; i++)
        {
            double h = dt / steps;
            double acc = -SpringOmega * SpringOmega * _over - 2 * SpringZeta * SpringOmega * _overVel;
            _overVel += acc * h;
            _over += _overVel * h;
        }
        _over = Math.Clamp(_over, -MaxOverscroll, MaxOverscroll);
        if (Math.Abs(_over) < 0.2 && Math.Abs(_overVel) < 5 && _pendingKick == 0) _over = _overVel = 0;

        Apply();

        if (_pos == _target && _over == 0 && _overVel == 0 && _pendingKick == 0) Stop();
    }

    private void Apply()
    {
        if (Math.Abs(_sv.VerticalOffset - _pos) > 0.01)
        {
            _lastSet = _pos;
            _sv.ScrollToVerticalOffset(_pos);
        }

        if (_over != 0 || _stretch is { Y: not 0 })
        {
            if (_stretch == null && _sv.Content is UIElement content)
            {
                _stretch = content.RenderTransform as TranslateTransform ?? new TranslateTransform();
                if (_stretch.IsFrozen) _stretch = new TranslateTransform();
                content.RenderTransform = _stretch;
            }
            if (_stretch != null) _stretch.Y = -_over;   // past the bottom moves the content up, leaving a gap below
        }
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Something else moved the list (dragging the scrollbar, ScrollIntoView…): stop gliding and follow it.
        if (e.VerticalChange != 0 && Math.Abs(_sv.VerticalOffset - _lastSet) > 1)
        {
            _pos = _target = _lastSet = _sv.VerticalOffset;
            _pendingKick = 0;
        }

        // The list grew or shrank: keep the target inside it.
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            _target = Math.Clamp(_target, 0, Max);
            _pos = Math.Clamp(_pos, 0, Max);
        }
    }
}
