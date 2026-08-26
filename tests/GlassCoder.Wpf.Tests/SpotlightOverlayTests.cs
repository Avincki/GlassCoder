using System.Windows;
using GlassCoder.Tools.Processes;
using GlassCoder.Wpf.Services;

namespace GlassCoder.Wpf.Tests;

/// <summary>
/// The highlight the probe draws over a launched application (workplan task 85), and the one
/// property of it that is not about pixels: it must not keep GlassCoder alive.
/// <para>
/// This is a regression test for a defect that shipped and was found by running the application
/// rather than by any test. The overlay was hidden between cues, and WPF's default
/// <c>ShutdownMode.OnLastWindowClose</c> counts windows that are <em>open</em> - a hidden window
/// is still open. So after any presented launch, closing the shell left this window behind:
/// invisible, absent from the taskbar and from Alt-Tab by its own extended styles, holding the
/// process up with nothing on screen to close. The symptom is a GlassCoder that has no window,
/// answers its message pump, and locks its own build output.
/// </para>
/// </summary>
public sealed class SpotlightOverlayTests
{
    private const string OverlayTitle = "GlassCoder presentation overlay";

    /// <summary>Long enough for a posted paint on a cold machine, short enough to fail fast.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    [Fact]
    public void The_highlight_leaves_no_window_open_to_hold_the_application_up()
    {
        (bool Drew, bool Cleared) seen = UiThread.RunOnApplicationThread(dispatcher =>
        {
            TestApplication.Ensure();

            using SpotlightOverlay overlay = new(dispatcher);

            overlay.Show(new SpotlightCue(
                "read Fahrenheit", new ScreenRectangle(120, 120, 240, 40), SpotlightKind.Reading));

            // Both halves are asserted, and the first is what stops this passing vacuously: an
            // overlay that never drew anything would satisfy the second on its own.
            bool drew = UiThread.Pump(dispatcher, () => Overlays() == 1, Budget);

            overlay.Hide();
            bool cleared = UiThread.Pump(dispatcher, () => Overlays() == 0, Budget);

            return (drew, cleared);
        });

        seen.Drew.ShouldBeTrue("the overlay never put a window on screen, so this proves nothing");
        seen.Cleared.ShouldBeTrue(
            "the overlay window was still open after the highlight came off, which is what stops " +
            "GlassCoder exiting when its own window is closed");
    }

    /// <summary>
    /// Disposal is the other way out - the container disposes the singleton when the host stops -
    /// and it has to leave no window either, whether or not the last cue was hidden first.
    /// </summary>
    [Fact]
    public void Disposing_the_overlay_closes_the_window_it_left_up()
    {
        bool cleared = UiThread.RunOnApplicationThread(dispatcher =>
        {
            SpotlightOverlay overlay = new(dispatcher);

            overlay.Show(new SpotlightCue(
                "click Convert", new ScreenRectangle(200, 200, 120, 30), SpotlightKind.Pressing));
            UiThread.Pump(dispatcher, () => Overlays() == 1, Budget);

            // No Hide first: this is the shell closing while a launch is still being presented.
            overlay.Dispose();
            return UiThread.Pump(dispatcher, () => Overlays() == 0, Budget);
        });

        cleared.ShouldBeTrue("disposing the overlay left a window open, which would stop the app exiting");
    }

    /// <summary>
    /// A closed WPF window cannot be shown again, so the cue after a hide has to build a fresh
    /// one. Worth its own case: the fix for the defect above is what introduced the possibility of
    /// a second cue adopting the visuals of a window that no longer exists.
    /// </summary>
    [Fact]
    public void A_cue_after_the_highlight_came_off_draws_again()
    {
        bool redrew = UiThread.RunOnApplicationThread(dispatcher =>
        {
            using SpotlightOverlay overlay = new(dispatcher);

            overlay.Show(new SpotlightCue(
                "type 100 into Celsius", new ScreenRectangle(100, 100, 200, 40), SpotlightKind.Typing));
            UiThread.Pump(dispatcher, () => Overlays() == 1, Budget);

            overlay.Hide();
            UiThread.Pump(dispatcher, () => Overlays() == 0, Budget);

            overlay.Show(new SpotlightCue(
                "read Fahrenheit", new ScreenRectangle(100, 160, 200, 40), SpotlightKind.Reading));
            return UiThread.Pump(dispatcher, () => Overlays() == 1, Budget);
        });

        redrew.ShouldBeTrue("the overlay did not come back after being taken off screen");
    }

    /// <summary>
    /// How many overlay windows the application is holding open. By title rather than by type,
    /// because what matters is the count WPF's shutdown rule reads, and that is a count of open
    /// windows in <see cref="Application.Windows"/> - not of instances anyone still references.
    /// </summary>
    private static int Overlays()
    {
        if (Application.Current is not { } application)
        {
            return 0;
        }

        int open = 0;
        foreach (Window window in application.Windows)
        {
            if (string.Equals(window.Title, OverlayTitle, StringComparison.Ordinal))
            {
                open++;
            }
        }

        return open;
    }
}
