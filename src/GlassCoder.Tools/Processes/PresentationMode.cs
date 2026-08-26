namespace GlassCoder.Tools.Processes;

/// <summary>
/// Whether a launch is being run for somebody to watch, and how slowly (workplan task 85).
/// <para>
/// <c>launch_app</c> is built for a critic reading a sentence, and every pace in it is set for
/// that reader: the window is killed the instant the probe stops learning from it, and a probe
/// step is a <c>SetValue</c> that puts the whole string in a box between two frames. Nobody
/// watching the screen sees any of it. That is the right default - a run does many launches, and
/// two seconds each buys the model nothing - so this is a switch on the shell rather than a new
/// number in the configuration, and it is off unless an operator turned it on for this session.
/// </para>
/// <para>
/// <strong>Deliberately not settings.</strong> Everything in <c>IConfiguration</c> is hashed into
/// the provenance stamp so that a run's arm is identifiable, and a demo toggle that relabelled
/// every arm would make the runs on either side of it incomparable - the same reason
/// <c>IUiStateStore</c> exists. The paces below are constants for the same reason: they are how
/// fast a person reads, not a budget anybody needs to tune per machine.
/// </para>
/// <para>
/// <strong>Nothing here sends input to the operating system.</strong> Presentation slows the
/// probe down and asks for a highlight to be drawn over the window. The typing is UI Automation
/// setting a value one character longer each time, and the press is UI Automation's own Invoke;
/// no mouse is moved and no keystroke is synthesised, so nothing here can land in a window it was
/// not aimed at. What it <em>does</em> do is move the launched window onto the shell's screen and
/// bring it forward, once, at the start of a probe - there is no demonstrating a window that is
/// behind the shell that launched it, or on a monitor nobody is sharing - so a presented launch
/// rearranges one window and takes the foreground away from whatever had it.
/// </para>
/// </summary>
public sealed class PresentationMode
{
    /// <summary>
    /// How long the window stays up after everything has been learned from it. Two seconds is
    /// the ask: long enough to read a dialogue, short enough that a run with presentation left
    /// on is slow rather than stuck.
    /// </summary>
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The pause on either side of an action - the beat that puts the highlight on screen before
    /// anything moves, and holds it there afterwards so what changed is attributable to what was
    /// done. Without the second half the observer sees a result and has to guess its cause.
    /// </summary>
    public static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(700);

    /// <summary>Between two characters of a value being typed into a box.</summary>
    public static readonly TimeSpan Keystroke = TimeSpan.FromMilliseconds(55);

    /// <summary>How long one control is held up while the unasked-for sweep reads it.</summary>
    public static readonly TimeSpan Glance = TimeSpan.FromMilliseconds(320);

    /// <summary>
    /// Longest a presented launch may add to the timeout the caller asked for.
    /// <para>
    /// The timeout is the promise <c>launch_app</c> actually makes - the process tree is killed
    /// when the clock runs out, every time - so presentation buys a bounded extension rather than
    /// suspending it. Ten paced steps, a sweep and the linger fit inside this; a window that hangs
    /// costs one step, as before.
    /// </para>
    /// </summary>
    public static readonly TimeSpan Allowance = TimeSpan.FromSeconds(45);

    private volatile bool _enabled;
    private IntPtr _anchor;

    /// <summary>
    /// Whether launches are being presented. Written by the shell, read by the launch and the
    /// probe on their own threads, which is what the volatile field is for.
    /// </summary>
    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    /// <summary>
    /// The shell's own window, which is where a presented launch puts the application it starts
    /// (workplan task 86). Zero - the default - means there is nowhere to centre on, and the
    /// launch leaves the window where the operating system put it.
    /// <para>
    /// A handle rather than a rectangle, so that nothing here can go stale: the operator may move
    /// the shell between two launches, and the placement reads the position at the moment it acts.
    /// Written once by the shell and read from the launch's own thread; <c>volatile</c> cannot be
    /// applied to <see cref="IntPtr"/>, so the same guarantee is spelled out with
    /// <see cref="Volatile"/> instead of assumed.
    /// </para>
    /// </summary>
    public IntPtr Anchor
    {
        get => Volatile.Read(ref _anchor);
        set => Volatile.Write(ref _anchor, value);
    }
}
