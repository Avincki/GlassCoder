using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using GlassCoder.Tools.Processes;

namespace GlassCoder.Wpf.Services;

/// <summary>
/// The highlight the probe draws over a launched application's window (workplan task 85).
/// <para>
/// The application being demonstrated is somebody else's process, so nothing can be drawn
/// <em>inside</em> it. This is a window of GlassCoder's own, the size of the whole virtual screen,
/// transparent, never activated and clicked straight through, with a ring and a caption placed at
/// the screen coordinates UI Automation reports for the control the probe is about to touch.
/// </para>
/// <para>
/// <strong>It is chrome, and it must never become a participant.</strong> The extended style bits
/// set below are what keep it out of the way: <c>WS_EX_TRANSPARENT</c> so every click lands on the
/// application underneath, <c>WS_EX_NOACTIVATE</c> so it cannot steal focus from a window whose
/// bindings commit on focus loss - which would make the harness's own overlay the cause of a
/// value the probe then read back and reported.
/// </para>
/// <para>
/// One window, created on first use and <strong>closed rather than hidden</strong> when the
/// highlight comes off. That is not tidiness, it is the application's ability to exit: WPF's
/// default <c>ShutdownMode.OnLastWindowClose</c> counts windows that are <em>open</em>, and
/// <c>Window.Hide()</c> leaves one open. Hiding it meant that after any presented launch, closing
/// the shell left this window behind - invisible, in no taskbar, holding the process up forever
/// with no window on screen to close. Cheap to pay for: the highlight comes off twice in a launch
/// - after the driven steps and after the sweep - not once per cue.
/// </para>
/// <para>
/// Owned by the shell as well, for the case closing cannot cover: a launch still in flight when
/// the operator closes the window. WPF closes an owned window with its owner, so an overlay that
/// is up at that moment goes with the shell instead of outliving it.
/// </para>
/// </summary>
public sealed class SpotlightOverlay : IActionSpotlight, IDisposable
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    /// <summary>How far outside the control the ring sits, so it frames rather than covers it.</summary>
    private const double RingMargin = 6;

    /// <summary>Height allowed for the caption, used to decide whether it fits above the ring.</summary>
    private const double CaptionHeight = 34;

    private readonly Dispatcher _dispatcher;
    private Window? _window;
    private Canvas? _canvas;
    private Border? _ring;
    private Border? _caption;
    private TextBlock? _captionText;
    private Ellipse? _dot;
    private Ellipse? _ripple;
    private bool _disposed;

    /// <summary>Creates the overlay. Nothing is shown, and no window is built, until the first cue.</summary>
    /// <param name="dispatcher">The UI thread. The probe calls in from its own.</param>
    public SpotlightOverlay(Dispatcher dispatcher) => _dispatcher = dispatcher;

    /// <inheritdoc />
    public void Show(SpotlightCue cue)
    {
        ArgumentNullException.ThrowIfNull(cue);

        if (_disposed || cue.Target.IsEmpty)
        {
            return;
        }

        // Posted, not awaited. The probe is inside a launch that is holding a live window on a
        // clock, and making it wait on a busy UI thread would spend the launch's timeout on
        // chrome. The dispatcher queue is ordered, so a Show and the Hide after it still arrive
        // in the order the probe asked for.
        _dispatcher.InvokeAsync(() => Paint(cue), DispatcherPriority.Render);
    }

    /// <inheritdoc />
    public void Hide()
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.InvokeAsync(Teardown, DispatcherPriority.Render);
    }

    /// <summary>Closes the overlay window, if one is up, and takes no more cues.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _dispatcher.InvokeAsync(Teardown, DispatcherPriority.Render);
    }

    /// <summary>
    /// Takes the highlight off the screen by closing the window it is drawn on. Runs on the UI
    /// thread; the next cue builds a fresh one.
    /// </summary>
    private void Teardown()
    {
        // The animations first. They hold references into a visual tree that is about to go, and
        // the ripple is a composition every frame for a highlight nobody can see.
        _ring?.BeginAnimation(UIElement.OpacityProperty, null);
        _caption?.BeginAnimation(UIElement.OpacityProperty, null);
        _ripple?.BeginAnimation(UIElement.OpacityProperty, null);

        _window?.Close();

        // Every field, because a closed WPF window cannot be shown again: leaving the others
        // behind would have Build() adopt the visuals of a window that no longer exists.
        _window = null;
        _canvas = null;
        _ring = null;
        _caption = null;
        _captionText = null;
        _dot = null;
        _ripple = null;
    }

    /// <summary>Places the ring and the caption for one cue. Runs on the UI thread.</summary>
    private void Paint(SpotlightCue cue)
    {
        Build();

        if (_window is null || _canvas is null || _ring is null || _caption is null ||
            _captionText is null || _dot is null || _ripple is null)
        {
            return;
        }

        _window.Show();

        // Screen pixels to canvas units in one step: UI Automation reports physical pixels, and
        // PointFromScreen is the conversion WPF applies for the display this window is on.
        //
        // Correct while every display runs at the same scale, and only then - see workplan task
        // 87. The transform this applies is *this window's*, and this window spans the whole
        // virtual desktop, so WPF resolves it against whichever monitor the window most overlaps.
        // Convert a rectangle that lives on another monitor at another scale and the ring drifts
        // by the ratio between them, further off the further from the origin the control sits.
        // Task 86 keeps the launched window on the shell's screen, which is what makes this
        // unreachable in practice rather than what makes it right.
        Point topLeft = _canvas.PointFromScreen(new Point(cue.Target.Left, cue.Target.Top));
        Point bottomRight = _canvas.PointFromScreen(
            new Point(cue.Target.Left + cue.Target.Width, cue.Target.Top + cue.Target.Height));

        double left = topLeft.X - RingMargin;
        double top = topLeft.Y - RingMargin;
        double width = Math.Max(bottomRight.X - topLeft.X, 8) + (RingMargin * 2);
        double height = Math.Max(bottomRight.Y - topLeft.Y, 8) + (RingMargin * 2);

        Color accent = Accent(cue.Kind);

        _ring.BorderBrush = new SolidColorBrush(accent);

        DropShadowEffect glow = new()
        {
            Color = accent,
            BlurRadius = 18,
            ShadowDepth = 0,
            Opacity = 0.9,
        };

        _ring.Effect = glow;
        Breathe(glow);

        _ring.Width = width;
        _ring.Height = height;
        Canvas.SetLeft(_ring, left);
        Canvas.SetTop(_ring, top);

        _captionText.Text = cue.Caption;
        _dot.Fill = new SolidColorBrush(accent);

        // Measured before it is placed, because where it goes depends on how wide it turned out:
        // a caption that runs off the right edge of the screen is a caption nobody can read.
        _caption.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double captionWidth = _caption.DesiredSize.Width;

        // Above the control by preference - that is where a label belongs and it leaves the
        // control itself unobscured - and below it when there is no room above.
        double captionTop = top - CaptionHeight >= 0 ? top - CaptionHeight : top + height + 8;
        double captionLeft = Math.Max(0, Math.Min(left, _canvas.ActualWidth - captionWidth - 8));

        Canvas.SetLeft(_caption, captionLeft);
        Canvas.SetTop(_caption, captionTop);

        // The ripple only for a press. On a read or a keystroke it would be saying that something
        // was clicked, and nothing was - the overlay must not narrate an action the probe did not
        // take, for the same reason the launch summary distinguishes typing from reading back.
        if (cue.Kind == SpotlightKind.Pressing)
        {
            _ripple.Visibility = Visibility.Visible;
            _ripple.Stroke = new SolidColorBrush(accent);
            _ripple.Width = Math.Max(width, height) * 1.2;
            _ripple.Height = _ripple.Width;
            Canvas.SetLeft(_ripple, left + (width / 2) - (_ripple.Width / 2));
            Canvas.SetTop(_ripple, top + (height / 2) - (_ripple.Height / 2));
            Ripple(_ripple);
        }
        else
        {
            _ripple.Visibility = Visibility.Collapsed;
            _ripple.BeginAnimation(UIElement.OpacityProperty, null);
        }

        Appear(_ring);
        Appear(_caption);
    }

    /// <summary>Builds the window on first use.</summary>
    private void Build()
    {
        if (_window is not null)
        {
            return;
        }

        _ring = new Border
        {
            BorderThickness = new Thickness(3),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            IsHitTestVisible = false,
        };

        _captionText = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };

        _dot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        StackPanel captionContent = new() { Orientation = Orientation.Horizontal };
        captionContent.Children.Add(_dot);
        captionContent.Children.Add(_captionText);

        // The shell's own chrome colour. The overlay is GlassCoder speaking over somebody else's
        // window, and it should be legible as GlassCoder rather than as part of the application.
        _caption = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x26, 0x32, 0x38)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 5, 12, 5),
            IsHitTestVisible = false,
            Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.5 },
            Child = captionContent,
        };

        _ripple = new Ellipse
        {
            StrokeThickness = 3,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };

        _canvas = new Canvas { IsHitTestVisible = false };
        _canvas.Children.Add(_ripple);
        _canvas.Children.Add(_ring);
        _canvas.Children.Add(_caption);

        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowActivated = false,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            IsHitTestVisible = false,
            Focusable = false,
            Title = "GlassCoder presentation overlay",

            // The whole virtual screen, so one window serves every control on every monitor and
            // no cue has to move it. These are already WPF units, unlike the rectangles that
            // arrive from the probe.
            Left = SystemParameters.VirtualScreenLeft,
            Top = SystemParameters.VirtualScreenTop,
            Width = SystemParameters.VirtualScreenWidth,
            Height = SystemParameters.VirtualScreenHeight,
            Content = _canvas,
        };

        _window.SourceInitialized += (sender, _) => StandAside(sender as Window);

        // Owned by the shell when there is one, so a launch interrupted by the operator closing
        // the window does not leave this behind. Guarded because a host may have no Application
        // at all - the probe runs under a bare dispatcher in tests - and because setting an owner
        // that is not itself shown throws.
        if (Application.Current?.MainWindow is { IsLoaded: true } shell && !ReferenceEquals(shell, _window))
        {
            _window.Owner = shell;
        }
    }

    /// <summary>
    /// Sets the extended styles that make the window chrome rather than a participant: clicks pass
    /// through it, and it can never be activated or appear in Alt-Tab.
    /// <para>
    /// Best effort. A machine where the call does not take leaves an overlay that is merely
    /// topmost, which is a worse demonstration and not a broken one - so this must not throw into
    /// a window that is mid-initialisation.
    /// </para>
    /// </summary>
    private static void StandAside(Window? window)
    {
        if (window is null)
        {
            return;
        }

        try
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            IntPtr existing = GetWindowLongPtr(handle, GwlExStyle);
            IntPtr wanted = existing | WsExTransparent | WsExNoActivate | WsExToolWindow;
            SetWindowLongPtr(handle, GwlExStyle, wanted);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // Nothing to do and nothing to say: the overlay still draws.
        }
    }

    /// <summary>The colour that says which of the three things is happening.</summary>
    private static Color Accent(SpotlightKind kind) => kind switch
    {
        SpotlightKind.Typing => Color.FromRgb(0xFF, 0xB3, 0x00),
        SpotlightKind.Pressing => Color.FromRgb(0xFF, 0x70, 0x43),
        _ => Color.FromRgb(0x4F, 0xC3, 0xF7),
    };

    /// <summary>
    /// Fades an element in and leaves it there.
    /// <para>
    /// Once, and held. A repeating fade was the first thing tried and it is wrong in a way only a
    /// running window shows: every loop restarts at zero, so the ring the observer is meant to be
    /// following blinks out completely once a cycle. What breathes is the glow behind it
    /// (<see cref="Breathe"/>), which reads as alive without the thing itself ever going away.
    /// </para>
    /// </summary>
    private static void Appear(UIElement element)
    {
        DoubleAnimation fade = new(0, 1, new Duration(TimeSpan.FromMilliseconds(180)))
        {
            FillBehavior = FillBehavior.HoldEnd,
        };

        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>The glow around the ring, pulsing between bright and soft so a still screen reads as live.</summary>
    private static void Breathe(DropShadowEffect glow)
    {
        DoubleAnimation pulse = new(0.9, 0.3, new Duration(TimeSpan.FromMilliseconds(900)))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
        };

        glow.BeginAnimation(DropShadowEffect.OpacityProperty, pulse);
    }

    /// <summary>
    /// The expanding ring that says a press happened here. Purely a picture of the click: the
    /// press itself goes through UI Automation, and no mouse is moved.
    /// </summary>
    private static void Ripple(Ellipse ripple)
    {
        ScaleTransform scale = new(0.6, 0.6);
        ripple.RenderTransform = scale;

        Duration duration = new(TimeSpan.FromMilliseconds(900));

        DoubleAnimation grow = new(0.6, 1.35, duration) { RepeatBehavior = RepeatBehavior.Forever };
        DoubleAnimation fade = new(0.75, 0, duration) { RepeatBehavior = RepeatBehavior.Forever };

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        ripple.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
}
