using GlassCoder.Tools.Processes;

namespace GlassCoder.Tools.Tests;

/// <summary>
/// Where a launched window goes when a presented launch puts it in front of the audience
/// (workplan task 86).
/// <para>
/// The half of the placement that has arithmetic in it, and the only half a build agent can
/// reach: a second monitor, a taskbar and a window larger than the screen cannot be fabricated
/// on one, and three rectangles can.
/// </para>
/// </summary>
public sealed class WindowCentringTests
{
    /// <summary>A 1920x1080 screen with a taskbar along the bottom, which is the ordinary desk.</summary>
    private static readonly ScreenRectangle Work = new(0, 0, 1920, 1040);

    /// <summary>
    /// The whole point: the application opens in the middle of the shell, which is the window the
    /// operator has already put on the screen they are sharing.
    /// </summary>
    [Fact]
    public void The_window_lands_in_the_middle_of_the_shell()
    {
        ScreenRectangle shell = new(200, 100, 1200, 800);
        ScreenRectangle app = new(0, 0, 400, 300);

        ScreenRectangle placed = WindowCentring.Centre(app, shell, Work);

        // 200 + (1200-400)/2, and 100 + (800-300)/2.
        placed.Left.ShouldBe(600d);
        placed.Top.ShouldBe(350d);
    }

    /// <summary>
    /// The size is what the probe's clipping oracle measures against, so it is the one thing the
    /// placement may never touch: a window resized to fit would have the harness manufacturing
    /// the "outside the window" defects it then reports against the model's own work.
    /// </summary>
    [Fact]
    public void The_size_is_never_touched()
    {
        ScreenRectangle app = new(0, 0, 640, 480);

        ScreenRectangle placed = WindowCentring.Centre(app, new ScreenRectangle(0, 0, 100, 100), Work);

        placed.Width.ShouldBe(640d);
        placed.Height.ShouldBe(480d);
    }

    /// <summary>
    /// A shell tucked against an edge would centre the application half off the screen, which on
    /// the screen being shared is the same defect as opening on the wrong monitor.
    /// </summary>
    [Theory]
    // Hard against the left edge: a 400-wide app centred on a 200-wide shell wants -100.
    [InlineData(0, 200, 400, 0)]
    // And against the right: centred on the shell it wants 1470, the furthest that fits is 1120.
    [InlineData(1820, 100, 800, 1120)]
    public void A_shell_at_the_edge_does_not_push_the_window_off_the_screen(
        double shellLeft, double shellWidth, double appWidth, double expectedLeft)
    {
        ScreenRectangle shell = new(shellLeft, 400, shellWidth, 200);
        ScreenRectangle app = new(0, 0, appWidth, 200);

        WindowCentring.Centre(app, shell, Work).Left.ShouldBe(expectedLeft);
    }

    /// <summary>
    /// The taskbar is not screen an operator can use, and a window centred into it loses the title
    /// bar - which is the one part of somebody else's window this harness cannot reach past.
    /// </summary>
    [Fact]
    public void The_taskbar_is_not_screen_to_centre_into()
    {
        ScreenRectangle shell = new(0, 900, 1920, 180);
        ScreenRectangle app = new(0, 0, 400, 300);

        // Centred on the shell it wants 840, which puts its foot 100px into the taskbar. The
        // furthest down it fits is 1040-300.
        WindowCentring.Centre(app, shell, Work).Top.ShouldBe(740d);
    }

    /// <summary>
    /// A window bigger than the screen has no position that fits, and the clamp it would otherwise
    /// hit is a maximum behind its own minimum. It goes to the near corner, and it keeps its size:
    /// the top-left is the half worth showing.
    /// </summary>
    [Fact]
    public void A_window_larger_than_the_screen_is_pinned_rather_than_shrunk()
    {
        ScreenRectangle app = new(0, 0, 2400, 1400);

        ScreenRectangle placed = WindowCentring.Centre(app, new ScreenRectangle(100, 100, 800, 600), Work);

        placed.Left.ShouldBe(0d);
        placed.Top.ShouldBe(0d);
        placed.Width.ShouldBe(2400d);
        placed.Height.ShouldBe(1400d);
    }

    /// <summary>
    /// Two odd numbers centre on a half pixel and <c>SetWindowPos</c> takes integers, so the
    /// rounding happens here - where a test can see it - rather than in a cast at the call site,
    /// which would silently take the other one.
    /// </summary>
    [Fact]
    public void A_half_pixel_is_resolved_here_and_not_by_a_cast()
    {
        ScreenRectangle placed = WindowCentring.Centre(
            new ScreenRectangle(0, 0, 300, 300),
            new ScreenRectangle(0, 0, 501, 501),
            Work);

        placed.Left.ShouldBe(Math.Round(placed.Left));
        placed.Top.ShouldBe(Math.Round(placed.Top));

        // 100.5 either way, and Math.Round settles a midpoint to the even number.
        placed.Left.ShouldBe(100d);
        placed.Top.ShouldBe(100d);
    }

    /// <summary>
    /// The work area does not start at the origin on a second monitor, and on one placed left of
    /// the primary it starts at a negative number. The arithmetic is in virtual-desktop
    /// coordinates throughout, so neither is a special case - which is what the follow-up to task
    /// 86 will need when the shell itself is allowed off the primary screen.
    /// </summary>
    [Fact]
    public void A_work_area_away_from_the_origin_is_not_a_special_case()
    {
        ScreenRectangle secondary = new(-1920, 0, 1920, 1040);
        ScreenRectangle shell = new(-1720, 100, 1000, 800);
        ScreenRectangle app = new(0, 0, 400, 300);

        ScreenRectangle placed = WindowCentring.Centre(app, shell, secondary);

        placed.Left.ShouldBe(-1420d);
        placed.Top.ShouldBe(350d);
    }
}
