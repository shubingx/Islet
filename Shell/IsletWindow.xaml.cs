using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Islet.Controls;
using Islet.Models;
using Islet.Services;
using Islet.ViewModels;

namespace Islet.Shell;

/// <summary>Islet visual states. Order matters: a higher value means a bigger islet.</summary>
public enum IsletState
{
    Idle,
    Peek,
    Expanded,
}

public partial class IsletWindow : Window
{
    // Space around the islet inside the window (shadow + spring overshoot).
    private const double HPad = 28;
    private const double TopMargin = 8;
    private const double BottomPad = 28;

    /// <summary>Overall size of the islet. 1.0 = original design size; lower = smaller.</summary>
    public const double UiScale = 1.0;

    // Collapsed islet: hovering this long expands it. Longer than before so that reaching
    // for a browser tab / the new-tab button underneath doesn't pop it open.
    private static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(400);

    // Spring tuning: higher stiffness = faster. Shrinking uses a stiffer spring so collapse feels snappy.
    private const double GrowStiffness = 950, GrowDamping = 46;
    private const double ShrinkStiffness = 1500, ShrinkDamping = 66;

    private readonly MainViewModel _vm = new();
    private readonly SpringAnimator _spring;
    private readonly DispatcherTimer _hoverTimer = new() { Interval = HoverDelay };
    private readonly DispatcherTimer _hoverPoll = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly DispatcherTimer _collapseTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _peekTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _nudgeTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    // Auto-hide: the islet slides out of the top of the screen (see "Auto-hide" below).
    // The collapsed islet only shows for this long, after start-up, a nudge or switching auto-hide on.
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    // It comes out like a drop of water: a ball swells out of the edge and spreads into the full size while it
    // sinks, hanging on by a neck that thins and snaps. Going back it gathers up and is sucked in.
    // The sink overshoots on purpose: that's what carries it far enough down to break the neck.
    private const double SinkStiffness = 210, SinkDamping = 16.8;
    private const double SpreadWidthStiffness = 380, SpreadWidthDamping = 30.5;
    private const double SpreadHeightStiffness = 320, SpreadHeightDamping = 26;   // lags the width a little
    private const double SuckInStiffness = 170, SuckInDamping = 26;
    private const double GatherStiffness = 620, GatherDamping = 46;
    // How watery it looks: lower the neck values for less. (The wobble at the end is the Spread damping: higher = less.)
    private const double SpreadAt = 0.5;       // share of the ball still above the edge when it starts to spread; lower = rounder for longer
    private const double NeckLength = 0.07;    // gap at which it snaps, as a share of the way down; above 0.1 it may not snap in time
    private const double NeckWidth = 0.2;      // half the width of the neck, as a share of the ball
    private const double NeckFlare = 0.16;     // how far it spreads along the screen edge, as a share of the ball
    private readonly SpringAnimator _slideSpring = new(new[] { 0.0 }, SinkStiffness, SinkDamping);
    // % of the way from the ball (0) to the full size of the current state (100).
    private readonly SpringAnimator _spreadWidth = new(new[] { 100.0 }, SpreadWidthStiffness, SpreadWidthDamping);
    private readonly SpringAnimator _spreadHeight = new(new[] { 100.0 }, SpreadHeightStiffness, SpreadHeightDamping);
    private readonly TranslateTransform _slide = new();
    private double _spreadW = 100, _spreadH = 100;
    private double _ball = 100;      // diameter of the drop, set when a slide starts
    private bool _balled;            // coming out, and not spreading yet
    private double _neckBreak;       // gap to the screen edge at which the neck snaps; 0 = no neck
    private double _baseW, _baseH, _baseR;   // size of the islet itself, whatever shape the drop is in
    private bool _autoHide;
    private readonly FullscreenWatcher _fullscreenWatcher = new();
    private bool _fullscreen;        // another window covers the screen (and the setting to hide then is on)
    private bool _hidden;            // out of sight, or sliding there
    private bool _edgeSuppressed;    // a mouse button was used at the edge; ignore it until the cursor leaves
    private long? _edgeSince;        // when the cursor reached the edge above the hidden islet

    private IsletState _state = IsletState.Idle;
    private bool _pinned;
    private bool _mouseOver;
    private bool _hoverSuppressed;   // user clicked through the islet; ignore hover until the cursor leaves
    private bool _clickThrough;
    private IntPtr _hwnd;
    private bool _menuOpen;
    private SettingsWindow? _settingsWindow;
    private readonly TodoDragController _todoDrag;

    // Paging
    private FrameworkElement[] _pages = Array.Empty<FrameworkElement>();
    private RadioButton[] _dots = Array.Empty<RadioButton>();
    private string[] _pageIds = Array.Empty<string>();
    private int _pageIndex = -1;
    private int _wheelAccum;
    private long _lastWheelTick;
    private long _lastFlipTick;
    private const int WheelCooldownMs = 320;  // min gap between two page flips
    private const int WheelGestureGapMs = 300; // a pause this long ends one wheel/touchpad gesture
    private bool _gestureScrolledList;         // this gesture has scrolled a list, so it must not flip the page

    public IsletWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        Root.LayoutTransform = new ScaleTransform(UiScale, UiScale);

        _todoDrag = new TodoDragController(this, IsletHost, _vm.RemoveTodo);
        _vm.TodosReordering += () => _todoTops = TodoRowTops();
        _vm.TodosReordered += SlideTodoRows;
        TodoTimePill.PickerClosed += () =>
        {
            // The calendar lies outside the islet; collapse now if the cursor isn't back on it.
            CollapseSoon();
        };
        _todoDrag.DragFinished += () =>
        {
            // The cursor may have left the islet while dragging; collapse now that it's let go.
            CollapseSoon();
        };

        var idle = SizeOf(IsletState.Idle);
        _spring = new SpringAnimator(new[] { idle.W, idle.H, idle.R }, stiffness: GrowStiffness, damping: GrowDamping);
        _spring.Updated += v => ApplyIsletSize(v[0], v[1], v[2]);
        _spring.Completed += () => ApplyWindowSize(_state);

        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_mouseOver && !_hoverSuppressed) SetState(IsletState.Expanded);
        };
        _collapseTimer.Tick += (_, _) =>
        {
            _collapseTimer.Stop();
            if (!StaysOpen && !_mouseOver && !IsBusy) Collapse();
        };
        _peekTimer.Tick += (_, _) =>
        {
            _peekTimer.Stop();
            if (_state == IsletState.Peek && !_mouseOver) Collapse();
        };

        _nudgeTimer.Tick += (_, _) => EndNudge();

        IsletHost.RenderTransform = _slide;
        _slideSpring.Updated += v => ApplySlide(v[0]);
        _spreadWidth.Updated += v => { _spreadW = v[0]; ApplyShape(); };
        _spreadHeight.Updated += v => { _spreadH = v[0]; ApplyShape(); };
        _slideSpring.Completed += OnSlideCompleted;
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            if (StaysHidden && _state == IsletState.Idle && !_mouseOver) HideIslet();
        };

        _fullscreenWatcher.Changed += () => SetFullscreen(_fullscreenWatcher.IsFullscreen);

        _vm.PeekRequested += OnPeekRequested;
        _vm.PropertyChanged += OnViewModelPropertyChanged;

        ApplyIsletSize(idle.W, idle.H, idle.R);
        ApplyWindowSize(IsletState.Idle);
        ApplySettings();
        SettingsService.Changed += ApplySettings;
        UpdateEqualizer();

        _hoverPoll.Tick += (_, _) => HoverPoll();
        _hoverPoll.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // Hide from Alt+Tab. (WS_EX_NOACTIVATE is intentionally not set in this test build:
        // it would also stop the todo TextBox from receiving keyboard input.)
        _hwnd = new WindowInteropHelper(this).Handle;
        int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex | NativeMethods.WS_EX_TOOLWINDOW);
        SetClickThrough(true);
    }

    /// <summary>
    /// Collapsed / peek: clicks pass through to the window below (e.g. Chrome's tab strip).
    /// Expanded: the islet takes clicks normally.
    /// </summary>
    private void SetClickThrough(bool on)
    {
        if (_hwnd == IntPtr.Zero || on == _clickThrough) return;
        _clickThrough = on;
        int ex = NativeMethods.GetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE);
        ex = on ? ex | NativeMethods.WS_EX_TRANSPARENT : ex & ~NativeMethods.WS_EX_TRANSPARENT;
        NativeMethods.SetWindowLong(_hwnd, NativeMethods.GWL_EXSTYLE, ex);
    }

    // ---- State machine -----------------------------------------------------

    private static (double W, double H, double R) SizeOf(IsletState state) => state switch
    {
        IsletState.Idle => (126, 34, 17),
        IsletState.Peek => (300, 46, 23),
        _ => (420, 200, 28),
    };

    private void SetState(IsletState next)
    {
        if (next == _state) return;

        var previous = _state;
        _state = next;
        SetClickThrough(next != IsletState.Expanded);

        var (w, h, r) = SizeOf(next);

        // Growing: enlarge the window first so the islet has room to animate into.
        // Shrinking: the window is trimmed after the spring settles (see Completed).
        if (next > previous) ApplyWindowSize(next);

        bool growing = next > previous;
        _spring.Stiffness = growing ? GrowStiffness : ShrinkStiffness;
        _spring.Damping = growing ? GrowDamping : ShrinkDamping;
        _spring.SetTarget(w, h, r);

        if (next == IsletState.Expanded && previous != IsletState.Expanded &&
            SettingsService.Current.General.ResetPageOnExpand && _pageIndex != 0)
        {
            _pageIndex = -1;   // jump straight to the first page, no slide
            ShowPage(0);
        }

        if (next != IsletState.Expanded) _todoDrag.Reset();

        UpdateLayers(next);
        UpdatePerfSampling();
    }

    private void UpdateLayers(IsletState state, bool instant = false)
    {
        bool idle = state == IsletState.Idle;
        bool peek = state == IsletState.Peek;
        bool expanded = state == IsletState.Expanded;

        Fade(IdleLayer, idle ? 1 : 0, idle ? 130 : 60, idle ? 40 : 0, instant);
        Fade(PeekLayer, peek ? 1 : 0, peek ? 150 : 70, peek ? 60 : 0, instant);
        Fade(ExpandedLayer, expanded ? 1 : 0, expanded ? 140 : 50, expanded ? 50 : 0, instant);
    }

    private static void Fade(UIElement element, double to, int durationMs, int delayMs, bool instant)
    {
        element.IsHitTestVisible = to > 0;
        if (instant)
        {
            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = to;
            return;
        }
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(durationMs))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
        });
    }

    private void ApplyIsletSize(double w, double h, double r)
    {
        (_baseW, _baseH, _baseR) = (w, h, r);
        ApplyShape();
    }

    /// <summary>Gives the islet its size, or that of the drop it is while it slides in or out.</summary>
    private void ApplyShape()
    {
        var (w, h) = ShapeSize();
        double round = Math.Clamp(1 - _spreadW / 100, 0, 1);
        double r = _baseR + (Math.Min(w, h) / 2 - _baseR) * round;

        // The content keeps its size and is only cropped by the drop, so it shows once there's room for it.
        double shown = Math.Clamp((_spreadW - 45) / 45, 0, 1);
        ContentHost.Opacity = shown * shown * (3 - 2 * shown);

        IsletHost.Width = Math.Max(20, w);
        IsletHost.Height = Math.Max(20, h);
        IsletBg.CornerRadius = new CornerRadius(Math.Max(0, r));

        // Clip content to the islet's rounded shape (not just its box), so edge-to-edge content
        // such as the home wallpaper follows the corners while the spring animates.
        double cw = IsletHost.Width, ch = IsletHost.Height, cr = Math.Max(0, Math.Min(r, Math.Min(cw, ch) / 2));
        ContentHost.Clip = new RectangleGeometry(new Rect(0, 0, cw, ch), cr, cr);

        DrawNeck(cw, ch, cr);
    }

    /// <summary>Sizes and centers the (transparent) window around the islet for a given state.</summary>
    private void ApplyWindowSize(IsletState state)
    {
        var (w, h, _) = SizeOf(state);
        Width = (w + HPad * 2) * UiScale;
        Height = (h + TopMargin + BottomPad) * UiScale;
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        Top = 0;
    }

    // ---- Mouse / keyboard --------------------------------------------------

    /// <summary>Tracks whether the cursor is over the islet (works even while click-through).</summary>
    private void HoverPoll()
    {
        if (!NativeMethods.GetCursorPos(out var p)) return;
        if (!_hidden && !IsVisible) return;

        bool over;
        try
        {
            // Measure from where the islet rests, at its full size, not from the drop it is while it slides.
            var local = Root.PointFromScreen(new Point(p.X, p.Y));
            local.Offset(-(Root.ActualWidth - _baseW) / 2, -TopMargin);
            bool inWidth = local.X >= 0 && local.X <= _baseW;
            if (_hidden)
            {
                EdgePoll(inWidth && p.Y == 0);   // the primary screen's top row of pixels is always 0
                return;
            }

            // With auto-hide the gap above the islet counts too: the cursor is still up there when it comes out.
            double top = _autoHide ? -TopMargin - 0.5 : 0;
            over = inWidth && local.Y >= top && local.Y <= _baseH;
        }
        catch (InvalidOperationException)
        {
            return; // not yet connected to a presentation source
        }

        if (over && _clickThrough &&
            (NativeMethods.IsKeyDown(NativeMethods.VK_LBUTTON) || NativeMethods.IsKeyDown(NativeMethods.VK_RBUTTON)))
        {
            // The click went to the app underneath (e.g. Chrome's "+" button): don't pop open on it.
            _hoverSuppressed = true;
            _hoverTimer.Stop();
        }

        if (over == _mouseOver) return;
        if (over) OnHoverEnter();
        else OnHoverLeave();
    }

    private void OnHoverEnter()
    {
        _mouseOver = true;
        _collapseTimer.Stop();
        _peekTimer.Stop();
        _noticeTimer.Stop();
        if (_state != IsletState.Expanded && !_hoverSuppressed) _hoverTimer.Start();
    }

    private void OnHoverLeave()
    {
        _mouseOver = false;
        _hoverSuppressed = false;
        _hoverTimer.Stop();
        if (_state == IsletState.Peek) { _peekTimer.Stop(); _peekTimer.Start(); }
        CollapseSoon();
    }

    /// <summary>Collapses after the usual delay, unless the cursor is on the islet or it's pinned open.</summary>
    private void CollapseSoon()
    {
        if (_mouseOver || StaysOpen) return;
        _collapseTimer.Stop();
        _collapseTimer.Start();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        _pinned = false;
        Collapse();
    }

    // ---- Hiding (auto-hide, fullscreen) ------------------------------------

    // Two separate reasons to stay hidden: auto-hide, where the screen edge brings the islet out, and a
    // fullscreen window, where only a peek does.
    private bool StaysHidden => _autoHide || _fullscreen;

    /// <summary>Pinned open. A fullscreen window overrules it until it's gone.</summary>
    private bool StaysOpen => _pinned && !_fullscreen;

    /// <summary>Something that belongs to the islet is open or going on; hiding now would take it along.</summary>
    private bool IsBusy => _menuOpen || _todoDrag.IsDragging || TodoTimePill.IsPickerOpen;

    // Hidden is separate from IsletState: the islet slides in and out as whatever it is (the panel as a
    // panel, a peek as a peek), without turning into the capsule on the way. Once out of sight the window
    // itself is hidden too, and the islet waits there collapsed.

    /// <summary>The islet is no longer needed: back to the capsule, or off the screen.</summary>
    private void Collapse()
    {
        if (StaysHidden) HideIslet();
        else SetState(IsletState.Idle);
    }

    /// <summary>Diameter of the drop an islet of this state comes out as.</summary>
    private static double BallOf(IsletState state) => state switch
    {
        IsletState.Idle => 30,
        IsletState.Peek => 40,
        _ => 100,
    };

    /// <summary>How far up the drop has to go to take its shadow along.</summary>
    private double HiddenOffset => -(_ball + TopMargin + BottomPad);

    private void ApplySlide(double y)
    {
        _slide.Y = y;
        if (!_hidden)
        {
            double top = TopMargin + y;
            if (_balled && top >= -_ball * SpreadAt) Spread();
            if (top >= _neckBreak) _neckBreak = 0;   // snapped; it doesn't grow back as the islet settles
        }
        ApplyShape();
    }

    /// <summary>Enough of the ball is out: it spreads into the full islet on the rest of the way down.</summary>
    private void Spread()
    {
        _balled = false;
        (_spreadWidth.Stiffness, _spreadWidth.Damping) = (SpreadWidthStiffness, SpreadWidthDamping);
        (_spreadHeight.Stiffness, _spreadHeight.Damping) = (SpreadHeightStiffness, SpreadHeightDamping);
        _spreadWidth.SetTarget(100);
        _spreadHeight.SetTarget(100);
    }

    private (double W, double H) ShapeSize() =>
        (_ball + (_baseW - _ball) * _spreadW / 100, _ball + (_baseH - _ball) * _spreadH / 100);

    /// <summary>Draws the water between the screen edge and the drop: a neck that thins as the gap grows,
    /// with a flare where it meets the edge. It covers the top of the drop too, so there's no seam.</summary>
    private void DrawNeck(double w, double h, double r)
    {
        double top = TopMargin + _slide.Y;
        double hold = _neckBreak <= 0 ? 0 : Math.Clamp(1 - top / _neckBreak, 0, 1);
        if (hold <= 0 || top + h <= 0)
        {
            Neck.Data = null;
            return;
        }

        const double flareDepth = 14;
        double neck = _ball * NeckWidth * Math.Pow(hold, 0.6);
        double flare = _ball * NeckFlare * hold * Math.Clamp((top + h) / 12, 0, 1);
        double middle = top + h / 2;
        double end = Math.Min(top + h, Math.Max(middle, flareDepth));

        // Half the width of the water at this height.
        double HalfAt(double y)
        {
            double fromTop = y - top, fromEnd = Math.Min(fromTop, h - fromTop), drop = 0;
            if (fromEnd >= r) drop = w / 2;
            else if (fromEnd > 0) drop = w / 2 - r + Math.Sqrt(r * r - (r - fromEnd) * (r - fromEnd));

            drop = Math.Max(0, drop - 0.5);   // just inside the drop, or their soft edges add up to a ridge
            double half = drop;
            if (y < middle)
            {
                // Smooth maximum: rounds off the corner where the neck runs into the drop.
                double blend = Math.Min(10, neck);
                double near = Math.Max(blend - Math.Abs(drop - neck), 0);
                half = Math.Max(drop, neck) + near * near / (4 * blend);
            }
            double up = Math.Max(0, 1 - y / flareDepth);
            return half + flare * up * up * up;
        }

        const int steps = 40;
        double center = Root.ActualWidth / 2;
        var points = new Point[steps * 2 + 1];
        for (int i = 0; i <= steps; i++)
        {
            double y = end * i / steps, half = HalfAt(y);
            if (i > 0) points[i - 1] = new Point(center + half, y);
            points[steps * 2 - i] = new Point(center - half, y);
        }

        var shape = new StreamGeometry();
        using (var ctx = shape.Open())
        {
            ctx.BeginFigure(new Point(center + HalfAt(0), 0), isFilled: true, isClosed: true);
            ctx.PolyLineTo(points, isStroked: false, isSmoothJoin: false);
        }
        shape.Freeze();
        Neck.Data = shape;
    }

    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        if (on)
        {
            // Nothing reacts to the cursor in fullscreen: neither the screen edge nor a peek.
            _hoverPoll.Stop();
            _hoverTimer.Stop();
            _mouseOver = false;

            if (_state == IsletState.Peek && !_hidden)
            {
                _peekTimer.Stop();
                _peekTimer.Start();   // let it be read; it hides when it's done
            }
            else if (!IsBusy)
            {
                HideIslet();          // busy: CollapseSoon hides it afterwards
            }
            return;
        }

        _edgeSince = null;
        _hoverPoll.Start();
        if (_pinned)
        {
            _peekTimer.Stop();
            Reveal(IsletState.Expanded);
            SetState(IsletState.Expanded);   // a peek or the capsule was showing
        }
        else if (!_autoHide)
        {
            Reveal(IsletState.Idle);
        }
        if (_state == IsletState.Expanded) CollapseSoon();
    }

    private void HideIslet()
    {
        if (_hidden) return;
        _hidden = true;
        _balled = false;
        _mouseOver = false;
        _hoverSuppressed = false;
        _hoverTimer.Stop();
        _collapseTimer.Stop();
        _peekTimer.Stop();
        _noticeTimer.Stop();
        _edgeSince = null;
        _edgeSuppressed = true;   // e.g. Esc with the cursor still at the edge: don't come straight back
        SetClickThrough(true);

        // The ball takes the shape's place at 0%, so only switch its size while it's fully spread.
        if (_spreadW == 100 && _spreadH == 100) _ball = BallOf(_state);
        _neckBreak = TopMargin;   // touches the edge again as soon as it moves up
        (_spreadWidth.Stiffness, _spreadWidth.Damping) = (GatherStiffness, GatherDamping);
        (_spreadHeight.Stiffness, _spreadHeight.Damping) = (GatherStiffness, GatherDamping);
        _spreadWidth.SetTarget(0);
        _spreadHeight.SetTarget(0);
        (_slideSpring.Stiffness, _slideSpring.Damping) = (SuckInStiffness, SuckInDamping);
        _slideSpring.SetTarget(HiddenOffset);
    }

    private void OnSlideCompleted()
    {
        if (!_hidden)
        {
            _neckBreak = 0;
            if (_balled) Spread();   // never leave it as a ball
            return;
        }
        Hide();
        _neckBreak = 0;
        JumpTo(IsletState.Idle);
        UpdateEqualizer();
    }

    /// <summary>Slides a hidden islet in as <paramref name="state"/>; does nothing when it's already showing.</summary>
    private void Reveal(IsletState state)
    {
        if (!_hidden) return;
        _hidden = false;

        JumpTo(state);
        _ball = BallOf(state);
        double from = HiddenOffset;
        _balled = true;
        _neckBreak = TopMargin - from * NeckLength;   // well within the overshoot of the sink
        _spreadW = _spreadH = 0;
        _spreadWidth.Reset(0);
        _spreadHeight.Reset(0);
        _slideSpring.Reset(from);
        ApplySlide(from);
        if (!IsVisible) Show();   // ShowActivated is off, so this doesn't take focus
        UpdateEqualizer();

        (_slideSpring.Stiffness, _slideSpring.Damping) = (SinkStiffness, SinkDamping);
        _slideSpring.SetTarget(0);
    }

    /// <summary>Changes state without the size and fade animations, for while the islet is out of sight.</summary>
    private void JumpTo(IsletState state)
    {
        SetState(state);
        var (w, h, r) = SizeOf(state);
        _spring.Reset(w, h, r);
        ApplyIsletSize(w, h, r);
        ApplyWindowSize(state);
        UpdateLayers(state, instant: true);
        UpdateLayout();
    }

    /// <summary>While hidden: the cursor resting on the screen edge above the islet brings the panel out.</summary>
    private void EdgePoll(bool atEdge)
    {
        if (!atEdge)
        {
            _edgeSince = null;
            _edgeSuppressed = false;
            return;
        }

        // Dragging a window to the top, or clicking a tab there, isn't asking for the islet.
        if (NativeMethods.IsKeyDown(NativeMethods.VK_LBUTTON) || NativeMethods.IsKeyDown(NativeMethods.VK_RBUTTON))
            _edgeSuppressed = true;
        if (_edgeSuppressed || IsVisible) return;   // visible: still on its way out

        // The panel covers what's underneath and takes clicks, so wait as long as the capsule would.
        long now = Environment.TickCount64;
        _edgeSince ??= now;
        if (now - _edgeSince < SettingsService.Current.General.HoverDelayMs) return;

        Reveal(IsletState.Expanded);
        _mouseOver = true;   // so that the next poll notices if the cursor has already left
    }

    // ---- Peek --------------------------------------------------------------

    private void OnPeekRequested()
    {
        // The expanded islet already shows everything; only peek from smaller states.
        if (_state == IsletState.Expanded && !_hidden) return;

        Reveal(IsletState.Peek);
        SetState(IsletState.Peek);
        _peekTimer.Stop();
        _peekTimer.Start();
    }

    // ---- Nudge -------------------------------------------------------------

    // Launching Islet while it's already running gives the islet a quick springy bounce: "I'm here".
    private const double NudgeGrowW = 16, NudgeGrowH = 6, NudgeGrowR = 3;
    private const double NudgeSettleDamping = 18;   // looser than usual, so it wobbles back into place
    private IsletState _nudgeState;

    /// <summary>Bounces the islet once, in whatever state it's in. Called when Islet is launched again.</summary>
    public void Nudge()
    {
        Reveal(IsletState.Idle);
        ShowNotice();

        _nudgeState = _state;
        var (w, h, r) = SizeOf(_state);
        _spring.Stiffness = GrowStiffness;
        _spring.Damping = GrowDamping;
        _spring.SetTarget(w + NudgeGrowW, h + NudgeGrowH, r + NudgeGrowR);
        _nudgeTimer.Stop();
        _nudgeTimer.Start();
    }

    private void EndNudge()
    {
        _nudgeTimer.Stop();
        if (_state != _nudgeState) return;   // the islet changed state meanwhile; SetState owns the spring now

        var (w, h, r) = SizeOf(_state);
        _spring.Damping = NudgeSettleDamping;
        _spring.SetTarget(w, h, r);
    }

    // ---- Equalizer bars ----------------------------------------------------

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsPlaying)) UpdateEqualizer();
    }

    private void UpdateEqualizer()
    {
        foreach (var (bar, ms) in new[] { (EqA, 420), (EqB, 330), (EqC, 520) })
        {
            var scale = (ScaleTransform)bar.RenderTransform;
            if (_vm.IsPlaying && (IsVisible || !_hidden))
            {
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(ms))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                    });
            }
            else
            {
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                scale.ScaleY = 0.4;
            }
        }
    }

    // ---- Context menu ------------------------------------------------------

    private void Menu_Opened(object sender, RoutedEventArgs e)
    {
        _menuOpen = true;
        if (sender is ContextMenu menu) SyncMenu(menu.Items);
    }

    private void Menu_Closed(object sender, RoutedEventArgs e)
    {
        _menuOpen = false;
        CollapseSoon();
    }

    private void SyncMenu(ItemCollection items)
    {
        foreach (var entry in items)
        {
            if (entry is not MenuItem item) continue;

            if (item.Tag is string tag)
            {
                if (tag == "dnd") item.IsChecked = _vm.IsDnd;
                else if (tag == "pin") item.IsChecked = _pinned;
                else if (tag.StartsWith("mode:")) item.IsChecked = tag.Substring(5) == _vm.Mode;
                else if (tag == "wallpaper:clear") item.IsEnabled = _vm.HasHomeWallpaper;
            }

            if (item.HasItems) SyncMenu(item.Items);
        }
    }

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not MenuItem { Tag: string tag } item) return;

        switch (tag)
        {
            case "settings":
                // Let the menu close first.
                Dispatcher.BeginInvoke(new Action(OpenSettings));
                break;
            case "dnd":
                _vm.IsDnd = item.IsChecked;
                break;
            case "pin":
                _pinned = item.IsChecked;
                if (_pinned) SetState(IsletState.Expanded);
                break;
            case "wallpaper:set":
                // Let the menu close first, then open the picker.
                Dispatcher.BeginInvoke(new Action(PickHomeWallpaper));
                break;
            case "wallpaper:clear":
                _vm.ClearHomeWallpaper();
                break;
            case "exit":
                Application.Current.Shutdown();
                break;
            default:
                if (tag.StartsWith("mode:")) _vm.SetMode(tag.Substring(5));
                break;
        }
    }

    // ---- Settings ----------------------------------------------------------

    // The gear carries the "new version" dot, so while it shows, the gear goes straight to 關於.
    // (設定… in the right-click menu still opens wherever the user was.)
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        OpenSettings();
        if (UpdateViewModel.Instance.HasNotice) _settingsWindow?.ShowAbout();
    }

    /// <summary>Opens the settings window, or brings it to the front if it's already open.</summary>
    private void OpenSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_vm);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    /// <summary>Applies settings that live in the window: hover/collapse delays and the page list.
    /// Runs at start-up and again whenever something changes in the settings window.</summary>
    private void ApplySettings()
    {
        var general = SettingsService.Current.General;
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, general.HoverDelayMs));
        _collapseTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, general.CollapseDelayMs));
        ApplyAutoHide(general.AutoHide);
        _fullscreenWatcher.Enabled = general.HideInFullscreen;
        ApplyPages();
    }

    private void ApplyAutoHide(bool on)
    {
        if (on == _autoHide) return;   // some other setting changed
        _autoHide = on;
        if (!on)
        {
            if (_fullscreen) return;   // comes back when that's over
            _noticeTimer.Stop();
            Reveal(IsletState.Idle);
        }
        else
        {
            ShowNotice();   // stay a moment, so the user sees where it goes
        }
    }

    /// <summary>With auto-hide on (or in fullscreen), lets the capsule show for a moment before it hides.</summary>
    private void ShowNotice()
    {
        _noticeTimer.Stop();
        if (StaysHidden && _state == IsletState.Idle && !_mouseOver) _noticeTimer.Start();
    }

    /// <summary>Shows only the enabled pages, in the order chosen in Settings → 分頁.
    /// Stays on the page that was showing if it's still there.</summary>
    private void ApplyPages()
    {
        var all = new Dictionary<string, (FrameworkElement Page, RadioButton Dot)>
        {
            ["home"] = (PageHome, TabHome),
            ["music"] = (PageMusic, TabMusic),
            ["notif"] = (PageNotif, TabNotif),
            ["todo"] = (PageTodo, TabTodo),
            ["timer"] = (PageTimer, TabTimer),
            ["perf"] = (PagePerf, TabPerf),
        };

        var ids = SettingsService.Current.Pages
            .Where(p => p.Enabled && all.ContainsKey(p.Id))
            .Select(p => p.Id)
            .ToArray();
        if (ids.Length == 0) ids = new[] { "home" };
        if (ids.SequenceEqual(_pageIds)) return;   // something else changed (e.g. a slider); leave the pages alone

        string? current = _pageIndex >= 0 && _pageIndex < _pageIds.Length ? _pageIds[_pageIndex] : null;

        _pageIds = ids;
        _pages = ids.Select(id => all[id].Page).ToArray();
        _dots = ids.Select(id => all[id].Dot).ToArray();

        foreach (var (page, dot) in all.Values)
        {
            page.Visibility = Visibility.Collapsed;
            dot.IsChecked = false;
        }

        DotsPanel.Children.Clear();
        for (int i = 0; i < _dots.Length; i++)
        {
            _dots[i].Tag = i.ToString();
            DotsPanel.Children.Add(_dots[i]);
        }
        DotsPanel.Visibility = _dots.Length > 1 ? Visibility.Visible : Visibility.Hidden;

        _pageIndex = -1;
        ShowPage(current is null ? 0 : Math.Max(0, Array.IndexOf(_pageIds, current)));
    }

    // ---- Home wallpaper ----------------------------------------------------

    private void HomeWallpaper_Click(object sender, MouseButtonEventArgs e)
    {
        // Only the "pick a picture" hint is clickable; otherwise change it in Settings or the right-click menu.
        if (!_vm.HomeShowHint || !_vm.HomeHintClickable) return;
        e.Handled = true;
        PickHomeWallpaper();
    }

    private void PickHomeWallpaper()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "選擇首頁圖片",
            Filter = Islet.Services.WallpaperService.DialogFilter,
            Multiselect = false,
        };

        // Keep the islet expanded while the dialog is up (the cursor leaves the islet).
        _menuOpen = true;
        bool? ok;
        try
        {
            ok = dialog.ShowDialog(this);
        }
        finally
        {
            _menuOpen = false;
        }

        if (ok == true && !_vm.SetHomeWallpaper(dialog.FileName))
            MessageBox.Show(this, "這個檔案無法當作圖片開啟，請換一張試試。", "Islet",
                            MessageBoxButton.OK, MessageBoxImage.Warning);

        CollapseSoon();
    }

    // ---- Pages (dots + mouse wheel) ----------------------------------------

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag }) return;
        if (int.TryParse(tag, out int index)) ShowPage(index);
    }

    /// <summary>Shows page <paramref name="index"/>, sliding in from the side it comes from.</summary>
    private void ShowPage(int index)
    {
        if (_pages.Length == 0) return;
        index = Math.Clamp(index, 0, _pages.Length - 1);
        if (index == _pageIndex) return;

        int direction = _pageIndex < 0 ? 0 : Math.Sign(index - _pageIndex);
        _pageIndex = index;

        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;

        if (_dots[index].IsChecked != true) _dots[index].IsChecked = true;

        HomeBackdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(
            _pages[index] == PageHome ? 1 : 0, TimeSpan.FromMilliseconds(direction == 0 ? 0 : 200)));

        if (direction != 0) SlideIn(_pages[index], direction * 36);
        UpdatePerfSampling();
    }

    /// <summary>Performance counters are only read while the expanded islet shows that page.</summary>
    private void UpdatePerfSampling() =>
        _vm.Perf.IsActive = _state == IsletState.Expanded && _pageIndex >= 0 && _pages.Length > 0
                            && _pages[_pageIndex] == PagePerf;

    private static void SlideIn(UIElement element, double fromX)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(240);

        if (element.RenderTransform is TranslateTransform tt)
            tt.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(fromX, 0, duration) { EasingFunction = ease });

        element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
    }

    private void Islet_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_state != IsletState.Expanded) return;
        if (_todoDrag.IsDragging) { e.Handled = true; return; }
        if (FindAncestor<TodoTimePill>(e.OriginalSource as DependencyObject) != null) return;   // the wheel sets a todo's time

        long now = Environment.TickCount64;
        if (now - _lastWheelTick > WheelGestureGapMs)
        {
            // New gesture: forget what the previous one did.
            _wheelAccum = 0;
            _gestureScrolledList = false;
        }
        _lastWheelTick = now;

        // Let a list scroll first. Once a gesture has scrolled a list, hitting the list's edge
        // stops it there: the rest of that gesture (touchpad inertia, a fast wheel spin) only
        // stretches the list and springs it back, and a fresh gesture after a short pause flips the page.
        var sv = FindAncestor<ScrollViewer>(e.OriginalSource as DependencyObject);
        if (sv != null && sv.ScrollableHeight > 0)
        {
            var smooth = SmoothScroller.For(sv);
            if (smooth != null)
            {
                // Our lists: we do the scrolling (wheel glides, touchpad direct, bounce at the edges).
                e.Handled = true;
                if (smooth.CanScroll(e.Delta))
                {
                    _gestureScrolledList = true;
                    _wheelAccum = 0;
                    smooth.Scroll(e.Delta);
                    return;
                }
                if (_gestureScrolledList) { smooth.Overscroll(e.Delta); return; }
            }
            else
            {
                // Any other scrollable area: leave the scrolling to WPF.
                bool canScroll = e.Delta < 0
                    ? sv.VerticalOffset < sv.ScrollableHeight - 0.5
                    : sv.VerticalOffset > 0.5;
                if (canScroll)
                {
                    _gestureScrolledList = true;
                    _wheelAccum = 0;
                    return;
                }
            }
        }

        e.Handled = true;
        if (_gestureScrolledList) return;

        // Touchpads send many small deltas; add them up to one notch (120) before flipping.
        _wheelAccum += e.Delta;
        if (Math.Abs(_wheelAccum) < Mouse.MouseWheelDeltaForOneLine) return;
        if (now - _lastFlipTick < WheelCooldownMs) return;

        int step = _wheelAccum < 0 ? +1 : -1;   // wheel down = next page
        _wheelAccum = 0;
        _lastFlipTick = now;
        ShowPage(_pageIndex + step);
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T match) return match;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void Mode_Click(object sender, MouseButtonEventArgs e) => _vm.CycleMode();

    // ---- Music page --------------------------------------------------------

    private void Play_Click(object sender, RoutedEventArgs e) => _vm.TogglePlay();
    private void Next_Click(object sender, RoutedEventArgs e) => _vm.NextTrack();
    private void Prev_Click(object sender, RoutedEventArgs e) => _vm.PrevTrack();

    private void Progress_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement bar || bar.ActualWidth <= 0) return;
        _vm.Seek(e.GetPosition(bar).X / bar.ActualWidth);
    }

    // ---- Notifications page ------------------------------------------------

    private void Notif_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NotificationItem item }) _vm.OpenNotification(item);
    }

    private void NotifSettings_Click(object sender, RoutedEventArgs e) => _vm.OpenNotificationSettings();

    private void Notif_Dismiss(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NotificationItem item }) _vm.Dismiss(item);
        e.Handled = true;
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e) => _vm.ClearNotifications();

    // ---- Todo page ---------------------------------------------------------

    private void Todo_TextChanged(object sender, TextChangedEventArgs e)
    {
        TodoHint.Visibility = string.IsNullOrEmpty(TodoInput.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Todo_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        _vm.AddTodo(TodoInput.Text);
        TodoInput.Clear();
        e.Handled = true;
    }

    private void TodoRow_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // Selecting text in the edit box must not start a swipe or a throw.
        if (IsInsideTextBox(e.OriginalSource as DependencyObject)) return;
        if (sender is Grid row) _todoDrag.MouseDown(row, e);
    }

    /// <summary>Scrolling a row's clock pill: keep the list order until the cursor leaves it.</summary>
    private void TodoPill_ActiveChanged(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TodoTimePill { DataContext: TodoItem } pill) _vm.HoldTodoOrder(pill.IsActive);
    }

    private Dictionary<TodoItem, double>? _todoTops;

    /// <summary>Where each todo row is now, relative to the list.</summary>
    private Dictionary<TodoItem, double>? TodoRowTops()
    {
        if (!TodoList.IsVisible) return null;
        var tops = new Dictionary<TodoItem, double>();
        foreach (var item in _vm.Todos)
            if (TodoList.ItemContainerGenerator.ContainerFromItem(item) is UIElement row)
                tops[item] = row.TranslatePoint(new Point(0, 0), TodoList).Y;
        return tops;
    }

    /// <summary>After a re-sort, slides each row from its old place to its new one.</summary>
    private void SlideTodoRows()
    {
        var before = _todoTops;
        _todoTops = null;
        if (before is null || !TodoList.IsVisible) return;

        TodoList.UpdateLayout();
        var duration = TimeSpan.FromMilliseconds(260);
        foreach (var (item, oldTop) in before)
        {
            if (TodoList.ItemContainerGenerator.ContainerFromItem(item) is not UIElement row) continue;
            if (row.RenderTransform is not TranslateTransform { IsFrozen: false } shift)
            {
                shift = new TranslateTransform();
                row.RenderTransform = shift;
            }
            // Measure without the slide in progress, then start from where the row was seen.
            shift.BeginAnimation(TranslateTransform.YProperty, null);
            shift.Y = 0;
            double dy = oldTop - row.TranslatePoint(new Point(0, 0), TodoList).Y;
            if (Math.Abs(dy) < 0.5) continue;
            shift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(dy, 0, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    /// <summary>Double-clicking a todo's text swaps it for an edit box.</summary>
    private void TodoText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not Grid { DataContext: TodoItem item } host) return;
        if (host.Children.OfType<TextBox>().FirstOrDefault() is not { } box || box.IsVisible) return;

        box.Text = item.Text;
        box.Visibility = Visibility.Visible;
        box.Focus();
        box.SelectAll();
        e.Handled = true;
    }

    private void TodoEdit_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (e.Key == Key.Enter) EndTodoEdit(box, commit: true);
        else if (e.Key == Key.Escape) EndTodoEdit(box, commit: false);   // and don't collapse the islet
        else return;
        e.Handled = true;
    }

    private void TodoEdit_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox box) EndTodoEdit(box, commit: true);
    }

    private void EndTodoEdit(TextBox box, bool commit)
    {
        if (box.Visibility != Visibility.Visible) return;
        box.Visibility = Visibility.Collapsed;   // first: hiding it moves focus, which calls back here
        if (commit && box.DataContext is TodoItem item) _vm.RenameTodo(item, box.Text);
    }

    private static bool IsInsideTextBox(DependencyObject? d)
    {
        while (d is not null)
        {
            if (d is TextBox) return true;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void TodoRow_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is Grid row) _todoDrag.MouseMove(row, e);
    }

    private void TodoRow_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Grid row) _todoDrag.MouseUp(row, e);
    }

    private void TodoRow_LostMouseCapture(object sender, MouseEventArgs e)
    {
        // LostMouseCapture bubbles: when a drag starts, the checkbox losing its capture arrives here too.
        if (sender is Grid row && ReferenceEquals(e.OriginalSource, row)) _todoDrag.LostCapture(row);
    }

    private void TodoDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button) _todoDrag.DeleteButtonClicked(button);
        e.Handled = true;
    }

    // ---- Timer page --------------------------------------------------------

    private void TimerMode_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag }) _vm.Timer.IsStopwatchMode = tag == "stopwatch";
    }

    private void TimerToggle_Click(object sender, RoutedEventArgs e) => _vm.Timer.Toggle();
    private void TimerReset_Click(object sender, RoutedEventArgs e) => _vm.Timer.Reset();

    private void TimerPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out int minutes))
            _vm.Timer.SetDuration(TimeSpan.FromMinutes(minutes));
    }

    private void TimerAdjust_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out int minutes))
            _vm.Timer.Adjust(minutes);
    }
}
