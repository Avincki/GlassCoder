namespace GlassCoder.Tools.Processes;

/// <summary>
/// Putting a launched application's window where the audience is looking (workplan task 86).
/// <para>
/// A presented launch has a reader who is a person in a room, and on more than one monitor that
/// person is looking at exactly one of them - the screen being shared. Nothing in the launch ever
/// said which, so the application opened wherever Windows and its own
/// <c>WindowStartupLocation</c> put it, which on a two-monitor desk is a coin toss. Half the time
/// the demonstration happened on a screen nobody could see, and the overlay drew a ring on it
/// faithfully.
/// </para>
/// <para>
/// A seam of its own, beside <see cref="IWindowPresence"/> and for the same reason: moving another
/// process's window is platform knowledge, and everything else about launching an application is
/// the same everywhere. A host that has no shell to centre on registers nothing and launches
/// applications exactly as it always did.
/// </para>
/// <para>
/// <strong>Presentation only.</strong> An ordinary run does many launches, the window is killed the
/// moment the probe stops learning from it, and nobody is watching - rearranging the operator's
/// desktop to no audience would be the tool taking a liberty it has no reason to take.
/// </para>
/// </summary>
public interface IWindowPlacement
{
    /// <summary>
    /// Moves the process's main window so it sits centred over <paramref name="anchorWindow"/>,
    /// clamped to stay wholly inside that window's monitor.
    /// </summary>
    /// <param name="processId">The launched application. Its main window is the one that moves.</param>
    /// <param name="anchorWindow">
    /// The window to centre on - the shell's, in practice. A handle rather than a rectangle
    /// because the alternative is worse in three ways: the shell's <c>Left</c> and <c>Top</c> are
    /// device-independent units needing a conversion the shell would have to get right, they can
    /// only be read on the UI thread while this is called from a background one, and a rectangle
    /// captured earlier is stale the moment the operator moves the window. A handle is read at the
    /// moment of use, in physical pixels, from any thread.
    /// </param>
    /// <returns>
    /// Whether the window was placed. False is the ordinary answer on a machine with no desktop,
    /// a process that has drawn nothing yet, or a window that is maximised - none of which is a
    /// failed launch, and none of which the caller should do anything about beyond not claiming
    /// in its report that the window was moved.
    /// </returns>
    /// <remarks>
    /// <strong>It moves and never resizes.</strong> That is not a nicety. <c>launch_app</c>'s probe
    /// carries a clipping oracle that reports a control outside its window as a defect, so a
    /// harness that resized the window before reading it would manufacture the defects it then
    /// reported against the model's own work. A window larger than the monitor is left at that
    /// monitor's top-left rather than shrunk to fit.
    /// </remarks>
    bool Centre(int processId, IntPtr anchorWindow);
}

/// <summary>
/// Where a window goes to sit centred over another one without leaving the screen.
/// <para>
/// Its own type, and pure, because it is the half with the arithmetic in it and the half a test
/// can reach. Mixed monitors and taskbars cannot be fabricated on a build agent; three rectangles
/// can, which is what makes the clamping testable at all.
/// </para>
/// </summary>
public static class WindowCentring
{
    /// <summary>Centres <paramref name="window"/> on <paramref name="anchor"/>, inside <paramref name="workArea"/>.</summary>
    /// <param name="window">The window being moved, at its current size - which does not change.</param>
    /// <param name="anchor">What to centre on, in the same screen pixels.</param>
    /// <param name="workArea">
    /// The usable part of the anchor's monitor - the work area rather than the whole panel, so a
    /// centred window does not end up with its title bar under the taskbar.
    /// </param>
    /// <returns>The window's rectangle at its new position, the same size it arrived.</returns>
    public static ScreenRectangle Centre(ScreenRectangle window, ScreenRectangle anchor, ScreenRectangle workArea)
    {
        double left = anchor.Left + ((anchor.Width - window.Width) / 2);
        double top = anchor.Top + ((anchor.Height - window.Height) / 2);

        return new ScreenRectangle(
            Fit(left, workArea.Left, workArea.Width, window.Width),
            Fit(top, workArea.Top, workArea.Height, window.Height),
            window.Width,
            window.Height);
    }

    /// <summary>
    /// One axis: the centred position, pulled back inside the work area, at a whole pixel.
    /// <para>
    /// A window wider than the work area pins to its near edge rather than clamping to a maximum
    /// that is behind the minimum. Two odd numbers centre on a half pixel, and the rounding is
    /// here rather than at the call site because <c>SetWindowPos</c> takes integers - a caller
    /// that truncated instead would put the window one pixel off in a way no test could see.
    /// </para>
    /// </summary>
    private static double Fit(double position, double areaStart, double areaExtent, double windowExtent)
    {
        double furthest = areaStart + areaExtent - windowExtent;

        return Math.Round(furthest <= areaStart ? areaStart : Math.Clamp(position, areaStart, furthest));
    }
}
