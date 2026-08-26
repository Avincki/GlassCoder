namespace GlassCoder.Tools.Processes;

/// <summary>A rectangle in screen pixels, as UI Automation reports one.</summary>
/// <param name="Left">Distance from the left edge of the primary display, in physical pixels.</param>
/// <param name="Top">Distance from its top edge.</param>
/// <param name="Width">Width in physical pixels.</param>
/// <param name="Height">Height in physical pixels.</param>
/// <remarks>
/// Its own type rather than <c>System.Windows.Rect</c> for the reason this whole file is here:
/// the rectangle is passed <em>from</em> a Windows-only probe <em>to</em> a Windows-only overlay,
/// but the seam between them is declared in a library that <c>ArchitectureTests</c> asserts has no
/// UI dependency at all.
/// </remarks>
public readonly record struct ScreenRectangle(double Left, double Top, double Width, double Height)
{
    /// <summary>Nothing to draw around - a control that was never laid out reports this.</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>Which of the three things is being done to the control under the highlight.</summary>
public enum SpotlightKind
{
    /// <summary>Text is going into it, a character at a time.</summary>
    Typing,

    /// <summary>It is about to be pressed.</summary>
    Pressing,

    /// <summary>It is being read, and nothing is being done to it.</summary>
    Reading,
}

/// <summary>One thing to show an observer: what is happening, and where on the screen.</summary>
/// <param name="Caption">The action in words - "type 100 into Celsius", "click Convert".</param>
/// <param name="Target">Where the control is, in screen pixels.</param>
/// <param name="Kind">Which action it is, which is what the highlight's shape and colour say.</param>
public sealed record SpotlightCue(string Caption, ScreenRectangle Target, SpotlightKind Kind);

/// <summary>
/// Drawing the harness's actions on top of somebody else's window, so a person watching can see
/// what was done and to what (workplan task 85).
/// <para>
/// The launched application is a separate process, so a highlight cannot be part of it: it is a
/// transparent, click-through, never-activated window of the harness's own, positioned over the
/// control the probe is about to touch. That is the whole of the contract, and it is why this is a
/// seam - a host with no desktop leaves it null, and the probe runs exactly as it always did.
/// </para>
/// <para>
/// <strong>Both methods return immediately.</strong> They are called from the probe's thread
/// inside a launch that is holding a live window on a clock, and an overlay that made the probe
/// wait on a busy UI thread would spend the launch's timeout on chrome. The implementation posts
/// the work and gets out of the way; the pacing that makes the highlight readable belongs to the
/// probe, which is the half that knows what it is about to do.
/// </para>
/// </summary>
public interface IActionSpotlight
{
    /// <summary>Puts the highlight over <paramref name="cue"/>'s target, replacing any previous one.</summary>
    void Show(SpotlightCue cue);

    /// <summary>Takes the highlight off the screen.</summary>
    void Hide();
}
