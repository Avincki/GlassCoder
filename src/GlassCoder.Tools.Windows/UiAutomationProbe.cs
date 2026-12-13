using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using GlassCoder.Tools.Processes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GlassCoder.Tools.Windows;

/// <summary>
/// The rung above "a window drew": UI Automation against the window the launch just opened.
/// <para>
/// Everything here is bounded and nothing here throws. The caller is holding a live application it
/// is about to kill and is inside a launch timeout, so an element that cannot be found is a
/// sentence in the report, not an exception - the same bargain <c>launch_app</c> itself strikes.
/// </para>
/// <para>
/// <strong>Element names are the ones the model wrote.</strong> A WPF control's <c>x:Name</c>
/// becomes its <c>AutomationId</c>, which is why that is looked up first; the accessible
/// <c>Name</c> is the fallback, and it is what a <c>TextBlock</c> or a labelled button answers to.
/// </para>
/// </summary>
public sealed class UiAutomationProbe : IUiProbe
{
    /// <summary>How long to keep looking for the window, which may still be laying out.</summary>
    private static readonly TimeSpan WindowWait = TimeSpan.FromSeconds(3);

    /// <summary>How long to keep looking for one element before reporting that it is not there.</summary>
    private static readonly TimeSpan ElementWait = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Most controls an unasked-for sweep will report. Ten is a window's worth of fields; past
    /// that the reading stops being evidence and starts being a page of chrome carried in every
    /// subsequent step's context.
    /// </summary>
    private const int MaxReadBack = 10;

    /// <summary>
    /// How far the walk goes when it is looking for an address rather than writing a report. Wider
    /// than the report's cap: an eleventh control is still addressable even though printing eleven
    /// would be noise.
    /// </summary>
    private const int MaxAddressable = 60;

    /// <summary>
    /// How far the sweep counts past what it prints, so it can say how much it left out. Bounded
    /// because every control counted is a round trip to another process inside a launch timeout;
    /// a window with more than this is reported as having at least this many.
    /// </summary>
    private const int MaxCounted = 200;

    /// <summary>
    /// A beat after typing, before anything is read.
    /// <para>
    /// A WPF binding with the default <c>UpdateSourceTrigger</c> does not commit until the box
    /// loses focus, so this pairs with the focus taken before a read: the read moves focus, the
    /// pause lets the handler that fires on the way out do its work. Without the pair, a converter
    /// bound the default way reads back its previous value and the probe reports a defect that is
    /// its own.
    /// </para>
    /// </summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Longest a value that is typed one character at a time. Past this the rest goes in at once:
    /// a paced keystroke is there so an observer can see the box filling, and forty characters is
    /// already longer than anything that reads as typing rather than as waiting.
    /// </summary>
    private const int MaxPacedCharacters = 40;

    private readonly ILogger<UiAutomationProbe> _logger;
    private readonly PresentationMode? _presentation;
    private readonly IActionSpotlight? _spotlight;

    /// <summary>Creates the probe.</summary>
    /// <param name="logger">Where a step that could not be carried out is recorded.</param>
    /// <param name="presentation">
    /// The shell's switch for a launch somebody is watching. Null, or off, is the ordinary case
    /// and the fast one: the probe reads and drives the window as quickly as UI Automation allows.
    /// </param>
    /// <param name="spotlight">
    /// Where to draw what is being done, when there is anywhere to draw it. Null on a host with no
    /// desktop chrome of its own, which costs the pacing nothing - a paced launch with no overlay
    /// is still a launch an observer can follow, just without the ring.
    /// </param>
    public UiAutomationProbe(
        ILogger<UiAutomationProbe>? logger = null,
        PresentationMode? presentation = null,
        IActionSpotlight? spotlight = null)
    {
        _logger = logger ?? NullLogger<UiAutomationProbe>.Instance;
        _presentation = presentation;
        _spotlight = spotlight;
    }

    /// <summary>Whether this probe is being watched. Read once per call, like the launch's own.</summary>
    private bool Presenting => _presentation?.Enabled == true;

    /// <inheritdoc />
    public Task<IReadOnlyList<UiProbeReading>> RunAsync(
        int processId,
        IReadOnlyList<UiProbeStep> steps,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(steps);

        // UI Automation is blocking COM. Off the caller's thread, so the launch's own clock keeps
        // running while this works.
        return Task.Run<IReadOnlyList<UiProbeReading>>(() => Run(processId, steps, cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<UiSweep> ReadAllAsync(
        int processId, CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadAll(processId, cancellationToken), cancellationToken);

    /// <summary>
    /// Every named text-bearing control and every button, in tree order, capped - and how many
    /// there were before the cap.
    /// <para>
    /// Edit and Text are the two control types that carry what a user reads: a WPF TextBox answers
    /// to the first, a TextBlock or Label to the second. Button is what a user presses, and is
    /// reported as one. The cap is what keeps a window with a hundred labels from writing a
    /// hundred lines into every subsequent step's context - this string is carried for the rest of
    /// the run - and the count is what keeps the cap from being read as the window.
    /// </para>
    /// </summary>
    private UiSweep ReadAll(int processId, CancellationToken cancellationToken)
    {
        List<UiProbeReading> readings = [];

        AutomationElement? window = FindWindow(processId, cancellationToken);
        if (window is null)
        {
            return UiSweep.Empty;
        }

        if (TextBearing(window, _logger) is not { } found)
        {
            return UiSweep.Empty;
        }

        // Walked past the cap, so the drop can be declared rather than merely made.
        List<Labelled> walked = Walk(found, MaxCounted, cancellationToken);

        Rect windowBounds = Bounds(window);
        bool presenting = Presenting;

        if (presenting)
        {
            Raise(window);
        }

        foreach (Labelled labelled in walked.Take(MaxReadBack))
        {
            // The sweep is the half of the rung that does not need electing, and on a launch
            // nobody asked to drive it is the *only* thing that happens - so when somebody is
            // watching, it is also the whole of the show. Each control is held up with what it
            // holds beside it, which is the fact the sweep exists to report.
            if (presenting)
            {
                Illuminate(
                    labelled.Button ? labelled.Stated() : labelled.Label + " shows “" + labelled.Value + "”",
                    labelled.Element,
                    SpotlightKind.Reading);
                Pause(PresentationMode.Glance, cancellationToken);
            }

            // And whether it is where it can be read. XamlNotices has been telling runs that
            // "compile and tests cannot see clipping; launch_app can" while launch_app read
            // nothing but text - run 29356042 was warned at step 7, launched three times at 19-21
            // with the window in front of it, and never answered the warning. A rectangle is a
            // measurement, not a judgement about the design.
            string? note = OutsideWindow(labelled.Element, windowBounds);

            // A button is stated, not read: its caption is its identity and it holds nothing else.
            readings.Add(labelled.Button
                ? new UiProbeReading(labelled.Stated(), Ok: true, Saw: null, Problem: null) { Note = note, Stated = true }
                : new UiProbeReading($"{labelled.Label}?", Ok: true, Saw: labelled.Value, Problem: null) { Note = note });
        }

        if (presenting)
        {
            // Off before the linger, so the two seconds the window is held up are two seconds of
            // the application rather than of the harness's own chrome.
            _spotlight?.Hide();
        }

        return new UiSweep(readings, walked.Count, FoundIsFloor: walked.Count >= MaxCounted);
    }

    /// <summary>
    /// The window's text-bearing controls and buttons, each with the best identity it offers, in tree order.
    /// <para>
    /// One walk, two callers, and that is the point. The sweep prints these identities and the
    /// prober accepts them back, so a window that names nothing can still be driven. Run
    /// <c>457867c7</c> is what the open loop cost: three <c>no element by that name</c> refusals,
    /// four steps, and two <c>x:Name</c> attributes added to shipped markup for no reason except
    /// that the harness could not address what it had just printed - the interface editing the
    /// product.
    /// </para>
    /// </summary>
    private static List<Labelled> Walk(AutomationElementCollection found, int cap, CancellationToken cancellationToken)
    {
        List<Labelled> walked = [];

        // The last static text walked past, so an unnamed box can be reported as the one that
        // follows it. Run dd11ef7c's window carries no x:Name on anything, which is the ordinary
        // case for generated XAML - "Edit#2 reads 0" is a fact nobody can place, and the label it
        // sits next to is the only identity the window offers.
        string? preceding = null;

        for (int index = 0; index < found.Count && walked.Count < cap; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                AutomationElement element = found[index];
                ControlType type = element.Current.ControlType;
                bool isText = Equals(type, ControlType.Text);
                bool isButton = Equals(type, ControlType.Button);

                if (isText || isButton)
                {
                    ControlType? parent = ParentType(element);

                    // A button's caption is the button. WPF exposes <Button Content="7"/> as a
                    // Button with a Text inside it, and until buttons were walked that Text was
                    // all the sweep saw: "Text#4 → 7", the shape of a label, which is how three
                    // critics in run a043c983 came to read a keypad as a column of numbers.
                    if (isText && Equals(parent, ControlType.Button))
                    {
                        continue;
                    }

                    // And the window's own furniture is not the application's: the title bar's
                    // minimise, maximise and close, a scroll bar's arrows, a combo box's drop-down.
                    if (isButton && IsChrome(parent))
                    {
                        continue;
                    }
                }

                string label = element.Current.AutomationId;
                string value = Read(element);
                bool named = !string.IsNullOrEmpty(label);

                if (isButton && !named && value.Length > 0)
                {
                    // By what it says and what it is. Find resolves a bare caption by accessible
                    // name already, so the button was always addressable; this is the reporting.
                    label = $"the \"{value}\" button";
                }
                else if (!named)
                {
                    // A static label with no text is not a fact. An *editable* box with no text is
                    // both a fact and the most important address in the window: it is what a fresh
                    // window is made of, and what a probe types into. Dropping it left a window
                    // that names nothing with nothing to say and nothing to drive.
                    if (isText && value.Length == 0)
                    {
                        preceding = null;
                        continue;
                    }

                    // Tree order, stated as tree order. "The box after 'Celsius:'" is what the
                    // window looks like and is checkable; calling it the Celsius box would be a
                    // claim about labelling that nothing here established.
                    label = (isText, preceding) switch
                    {
                        (false, not null) => $"the box after \"{preceding}\"",
                        _ => string.Create(
                            CultureInfo.InvariantCulture,
                            $"{element.Current.ControlType.ProgrammaticName.Split('.')[^1]}#{index}"),
                    };
                }

                preceding = isText && value.Length > 0 ? value : preceding;
                walked.Add(new Labelled(label, value, element) { Button = isButton, Named = named });
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
            {
                // The window is being torn down around us, which is what a launch does next.
                break;
            }
        }

        return walked;
    }

    /// <summary>
    /// Why this control cannot be read, or null when it can.
    /// <para>
    /// The cheap half of the clipping oracle, and the half that is a measurement rather than a
    /// judgement. Run <c>ea9a1f66</c> shipped a result field below the bottom of its own window
    /// past a green build, green tests and 100% tool-call validity, and the only thing that ever
    /// caught it was a person looking at the screen. This does not replace them; it answers the
    /// question <c>XamlNotices</c> has been promising a launch could answer.
    /// </para>
    /// <para>
    /// Two facts, both from UI Automation: the framework's own <c>IsOffscreen</c>, and a rectangle
    /// that does not fit inside the window's. An empty rectangle means "not laid out" rather than
    /// "clipped" - a collapsed container is the ordinary case - and says nothing, on the same
    /// bargain the sweep already strikes for controls it cannot name.
    /// </para>
    /// </summary>
    private static string? OutsideWindow(AutomationElement element, Rect window)
    {
        try
        {
            if (element.Current.IsOffscreen)
            {
                return "not visible on screen";
            }

            Rect bounds = Bounds(element);
            if (bounds.IsEmpty || window.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return null;
            }

            // Any edge past the window's own is a control the operator cannot fully read. A
            // fraction of a pixel is rounding, not clipping.
            const double slack = 1.0;
            return bounds.Right > window.Right + slack || bounds.Bottom > window.Bottom + slack ||
                   bounds.Left < window.Left - slack || bounds.Top < window.Top - slack
                ? "outside the window"
                : null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Rect Bounds(AutomationElement element)
    {
        try
        {
            return element.Current.BoundingRectangle;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
        {
            return Rect.Empty;
        }
    }

    /// <summary>Every text-bearing control and button the window has, for addressing and for reporting.</summary>
    private static AutomationElementCollection? TextBearing(AutomationElement window, ILogger logger)
    {
        try
        {
            return window.FindAll(
                TreeScope.Descendants,
                new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
        {
            logger.LogDebug(ex, "The window could not be walked");
            return null;
        }
    }

    /// <summary>
    /// What kind of control this one sits inside, or null when that cannot be read - which is
    /// treated as "nothing special", so a tree that will not answer costs no control its place.
    /// </summary>
    /// <summary>One control as an address on offer: what to call it, and what it holds.</summary>
    private static string Offered(Labelled labelled) =>
        labelled.Button ? labelled.Stated() : $"{labelled.Label}=\"{labelled.Value}\"";

    private static ControlType? ParentType(AutomationElement element)
    {
        try
        {
            return TreeWalker.ControlViewWalker.GetParent(element)?.Current.ControlType;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Whether a button under this parent is part of a control rather than a control.</summary>
    private static bool IsChrome(ControlType? parent) =>
        Equals(parent, ControlType.TitleBar) || Equals(parent, ControlType.ScrollBar) ||
        Equals(parent, ControlType.ComboBox) || Equals(parent, ControlType.Spinner) ||
        Equals(parent, ControlType.Slider) || Equals(parent, ControlType.SplitButton);

    private sealed record Labelled(string Label, string Value, AutomationElement Element)
    {
        /// <summary>Whether this is something to press rather than something to read.</summary>
        public bool Button { get; init; }

        /// <summary>Whether <see cref="Label"/> is a name the application gave it.</summary>
        public bool Named { get; init; }

        /// <summary>
        /// A button as a statement: <c>the "7" button</c>, with the name it answers to beside it
        /// when it has one - <c>the "7" button (SevenButton)</c> - and by that name alone when it
        /// carries no caption. An unnamed, uncaptioned one is already <c>Button#12</c>.
        /// </summary>
        /// <summary>
        /// Whether <paramref name="name"/> is one of the things the sweep calls this control. A
        /// named button is printed as <c>the "7" button (SevenButton)</c>, so it answers to that,
        /// to <c>the "7" button</c>, and to its name - anything printed is accepted back, which
        /// is the loop run 457867c7 paid four steps to have closed.
        /// </summary>
        public bool AnswersTo(string name) =>
            string.Equals(Label, name, StringComparison.OrdinalIgnoreCase) ||
            (Button && Value.Length > 0 &&
             (string.Equals(Stated(), name, StringComparison.OrdinalIgnoreCase) ||
              string.Equals($"the \"{Value}\" button", name, StringComparison.OrdinalIgnoreCase)));

        public string Stated() => (Named, Value.Length > 0) switch
        {
            (true, true) => $"the \"{Value}\" button ({Label})",
            (true, false) => $"the button {Label}",
            _ => Label,
        };
    }

    private List<UiProbeReading> Run(int processId, IReadOnlyList<UiProbeStep> steps, CancellationToken cancellationToken)
    {
        List<UiProbeReading> readings = [];

        AutomationElement? window = FindWindow(processId, cancellationToken);
        if (window is null)
        {
            readings.Add(new UiProbeReading(
                Describe(steps[0]), Ok: false, Saw: null, Problem: "the window could not be attached to"));
            return readings;
        }

        bool presenting = Presenting;

        // The application is somewhere behind the shell that launched it. Raised before the first
        // step rather than per step, and without taking focus: this is a demonstration of the
        // window, not a fight with whatever the operator is typing into.
        if (presenting)
        {
            Raise(window);
        }

        foreach (UiProbeStep step in steps)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                readings.Add(new UiProbeReading(Describe(step), Ok: false, Saw: null, Problem: "the launch timed out first"));
                break;
            }

            readings.Add(Perform(window, step, presenting, cancellationToken));
        }

        if (presenting)
        {
            _spotlight?.Hide();
        }

        return readings;
    }

    private UiProbeReading Perform(
        AutomationElement window, UiProbeStep step, bool presenting, CancellationToken cancellationToken)
    {
        string described = Describe(step);

        (AutomationElement? element, string? refusal) = Find(window, step.Element, cancellationToken);
        if (element is null)
        {
            return new UiProbeReading(described, Ok: false, Saw: null, Problem: refusal);
        }

        // The highlight goes up before anything moves, and comes down after the window has had a
        // beat to respond. Both halves matter to somebody watching: the first says what is about
        // to be touched, and without the second the result of a click appears with nothing on
        // screen still pointing at what caused it.
        if (presenting)
        {
            Illuminate(step.Narrate(), element, Kind(step.Action));
            Pause(PresentationMode.Beat, cancellationToken);
        }

        try
        {
            switch (step.Action)
            {
                case UiProbeAction.Set:
                    if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out object valuePattern))
                    {
                        return new UiProbeReading(described, Ok: false, Saw: null, Problem: "it does not take typed text");
                    }

                    Fill((ValuePattern)valuePattern, step.Value ?? string.Empty, presenting, cancellationToken);
                    Thread.Sleep(Settle);
                    return Held(new UiProbeReading(described, Ok: true, Saw: null, Problem: null), presenting, cancellationToken);

                case UiProbeAction.Invoke:
                    if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out object invokePattern))
                    {
                        return new UiProbeReading(described, Ok: false, Saw: null, Problem: "it is not something that can be pressed");
                    }

                    ((InvokePattern)invokePattern).Invoke();
                    Thread.Sleep(Settle);
                    return Held(new UiProbeReading(described, Ok: true, Saw: null, Problem: null), presenting, cancellationToken);

                default:
                    // Focus first: see Settle. Failing to take focus is not a failure to read - a
                    // TextBlock cannot be focused and has nothing to commit either.
                    TakeFocus(element);
                    Thread.Sleep(Settle);
                    return Held(
                        new UiProbeReading(described, Ok: true, Saw: Read(element), Problem: null),
                        presenting,
                        cancellationToken);
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or ElementNotEnabledException or InvalidOperationException)
        {
            // The application closed the element, disabled it, or was never going to allow this.
            // All three are facts about the window, which is what the probe is here to report.
            _logger.LogDebug(ex, "Probe step {Step} could not be carried out", described);
            return new UiProbeReading(described, Ok: false, Saw: null, Problem: ex.GetType().Name);
        }
    }

    /// <summary>
    /// What the element shows: the value it holds, or failing that the accessible name, which is
    /// where a <c>TextBlock</c>'s text lives.
    /// </summary>
    private static string Read(AutomationElement element)
    {
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern))
        {
            string value = ((ValuePattern)pattern).Current.Value ?? string.Empty;
            if (value.Length > 0)
            {
                return value;
            }
        }

        return element.Current.Name ?? string.Empty;
    }

    private static void TakeFocus(AutomationElement element)
    {
        try
        {
            if (element.Current.IsKeyboardFocusable)
            {
                element.SetFocus();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException)
        {
            // Focus is a means here, never the evidence.
        }
    }

    /// <summary>
    /// The application's top-level window, through the same handle
    /// <see cref="WindowPresence"/> polls - so the probe attaches to whatever the launch declared
    /// ready, rather than to some other window of the same process.
    /// <para>
    /// <strong>Except when a dialogue is up, which it takes in preference.</strong> A modal dialog
    /// is a top-level window of its own and not a descendant of the window that opened it, so a
    /// walk from the main window cannot reach a single control on it: the sweep would report the
    /// window <em>behind</em> the dialogue - disabled, untouchable, and not what anyone is looking
    /// at - and a probe step would refuse every name the dialogue offers. An application whose
    /// first act is to ask a question was, until this, an application <c>launch_app</c> could only
    /// say had drawn something.
    /// </para>
    /// </summary>
    private AutomationElement? FindWindow(int processId, CancellationToken cancellationToken)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.Elapsed < WindowWait && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                using Process process = Process.GetProcessById(processId);
                process.Refresh();
                if (process.MainWindowHandle != IntPtr.Zero)
                {
                    // The dialogue if there is one, and otherwise exactly what this always
                    // returned. Nothing changes for an application that opens no dialogue.
                    return Foremost(processId, cancellationToken) ??
                           AutomationElement.FromHandle(process.MainWindowHandle);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or ElementNotAvailableException)
            {
                _logger.LogDebug(ex, "The window of process {ProcessId} could not be attached to", processId);
                return null;
            }

            Thread.Sleep(100);
        }

        return null;
    }

    /// <summary>
    /// The window of this process that has the keyboard, when that is not the one
    /// <see cref="Process.MainWindowHandle"/> points at - which is how a dialogue is found.
    /// <para>
    /// A dialog is a top-level window of its own. When it is owned, UI Automation happens to place
    /// it under the owner, so a walk from the main window reaches it by luck; when it is opened
    /// with no owner - <c>new Window().ShowDialog()</c>, which is ordinary code - it is not
    /// reachable from the main window at all. The sweep then reports the window <em>behind</em>
    /// the dialogue, disabled and untouchable, while the thing on screen asking a question goes
    /// unmentioned, and a probe step is refused for every name the dialogue offers.
    /// </para>
    /// <para>
    /// <strong>By focus, and not by <c>IsModal</c>.</strong> That property is the obvious test and
    /// it does not work: a WPF <c>ShowDialog</c> leaves it false, so a check built on it is a
    /// check that never fires - shipped machinery that does nothing, which is worse than the gap
    /// it was meant to close. Keyboard focus is what a dialogue actually takes, whoever opened it
    /// and however it was constructed, and it is the same thing the observer's eye is on.
    /// </para>
    /// <para>
    /// Null whenever the answer is not certain - the focus is another application's, the tree
    /// cannot be walked - and the caller then has exactly the window it had before.
    /// </para>
    /// </summary>
    private AutomationElement? Foremost(int processId, CancellationToken cancellationToken)
    {
        try
        {
            AutomationElement focused = AutomationElement.FocusedElement;
            if (focused is null || focused.Current.ProcessId != processId)
            {
                return null;
            }

            TreeWalker walker = TreeWalker.ControlViewWalker;
            AutomationElement current = focused;

            while (!cancellationToken.IsCancellationRequested)
            {
                AutomationElement? parent = walker.GetParent(current);
                if (parent is null || Automation.Compare(parent, AutomationElement.RootElement))
                {
                    return current;
                }

                current = parent;
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException
                                       or ArgumentException)
        {
            _logger.LogDebug(ex, "The focused window of process {ProcessId} could not be read", processId);
        }

        return null;
    }

    /// <summary>
    /// The element a step names, by automation id, by accessible name, or by the identity the
    /// sweep would print for it - and, when nothing matches, the identities the window does offer.
    /// <para>
    /// The third lookup is what stops the harness's address space from editing the product. A
    /// positional identity is accepted for typing as well as reading, but only when it names
    /// exactly one control: the hazard is not the heuristic, it is an ambiguous match typing into
    /// a control nobody meant, and that is checkable rather than guessable.
    /// </para>
    /// </summary>
    private (AutomationElement? Element, string? Refusal) Find(
        AutomationElement window, string name, CancellationToken cancellationToken)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                AutomationElement? found =
                    window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, name)) ??
                    window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name));

                if (found is not null)
                {
                    return (found, null);
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
            {
                return (null, "the window closed while it was being read");
            }

            if (clock.Elapsed >= ElementWait || cancellationToken.IsCancellationRequested)
            {
                break;
            }

            Thread.Sleep(100);
        }

        // Named lookup is exhausted. Fall back to what the sweep can see, which is the only
        // identity an unnamed control has.
        if (TextBearing(window, _logger) is not { } found2)
        {
            return (null, "no element by that name");
        }

        List<Labelled> walked = Walk(found2, MaxAddressable, cancellationToken);
        List<Labelled> matches =
            [.. walked.Where(l => l.AnswersTo(name))];

        return matches.Count switch
        {
            1 => (matches[0].Element, null),
            > 1 => (null, $"{matches.Count} controls answer to that, so it is not an address"),
            // With what each of them holds. The walk is carrying the values already, and a bare
            // list of identities is the shape of input that invites a reader to fill in what it
            // remembers writing - which is what the model did at step 20 of run 29356042, narrating
            // an "Invalid input" that no control was showing.
            _ => (null, walked.Count == 0
                ? "no element by that name"
                : $"no element by that name; the window offers " +
                  string.Join(", ", walked.Take(MaxReadBack).Select(Offered)) +
                  (walked.Count > MaxReadBack
                      ? string.Create(CultureInfo.InvariantCulture, $" ({MaxReadBack} of {walked.Count} shown)")
                      : string.Empty)),
        };
    }

    /// <summary>
    /// Puts <paramref name="text"/> into the box - all at once, or a character at a time when
    /// somebody is watching.
    /// <para>
    /// The paced version is not decoration. A <c>SetValue</c> is one frame: the box is empty, and
    /// then it holds the whole string, and an observer who blinked has no way to tell the harness
    /// typed it from the application having started that way. It also exercises the application
    /// slightly harder, because a box that recomputes on every change recomputes here too.
    /// </para>
    /// </summary>
    private static void Fill(ValuePattern box, string text, bool presenting, CancellationToken cancellationToken)
    {
        if (!presenting || text.Length == 0)
        {
            box.SetValue(text);
            return;
        }

        int paced = Math.Min(text.Length, MaxPacedCharacters);

        box.SetValue(string.Empty);
        for (int typed = 1; typed <= paced; typed++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                // The clock running out mid-word must not leave the box holding half a value: the
                // next thing that happens is a read, and "10" where the model asked for "100"
                // would be reported as a defect in the application rather than in the pacing.
                box.SetValue(text);
                return;
            }

            box.SetValue(text[..typed]);
            Thread.Sleep(PresentationMode.Keystroke);
        }

        if (paced < text.Length)
        {
            box.SetValue(text);
        }
    }

    /// <summary>
    /// The reading, after the window has been given a beat to show what the step did. Returned
    /// through rather than called beside the result so no branch of <see cref="Perform"/> can
    /// forget the second half of the pause.
    /// </summary>
    private static UiProbeReading Held(UiProbeReading reading, bool presenting, CancellationToken cancellationToken)
    {
        if (presenting)
        {
            Pause(PresentationMode.Beat, cancellationToken);
        }

        return reading;
    }

    /// <summary>
    /// Waits, and stops waiting when the launch's clock runs out. Never throws: a pause that was
    /// cut short is a pause that got what it got, and the step it belongs to still has a reading
    /// to report.
    /// </summary>
    private static void Pause(TimeSpan howLong, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.WaitHandle.WaitOne(howLong);
        }
        catch (ObjectDisposedException)
        {
            // The launch has already finished with its token. Nothing left to wait for.
        }
    }

    /// <summary>Draws the highlight over one control, when there is anywhere to draw it.</summary>
    private void Illuminate(string caption, AutomationElement element, SpotlightKind kind)
    {
        if (_spotlight is null)
        {
            return;
        }

        ScreenRectangle where = Screen(Bounds(element));
        if (where.IsEmpty)
        {
            // A control that was never laid out has nowhere to point at. The pacing still applies,
            // so the launch reads as deliberate rather than as a stall.
            return;
        }

        _spotlight.Show(new SpotlightCue(caption, where, kind));
    }

    /// <summary>Which highlight an action gets.</summary>
    private static SpotlightKind Kind(UiProbeAction action) => action switch
    {
        UiProbeAction.Set => SpotlightKind.Typing,
        UiProbeAction.Invoke => SpotlightKind.Pressing,
        _ => SpotlightKind.Reading,
    };

    /// <summary>The UI Automation rectangle in the seam's own terms.</summary>
    private static ScreenRectangle Screen(Rect bounds) =>
        bounds.IsEmpty ? default : new ScreenRectangle(bounds.Left, bounds.Top, bounds.Width, bounds.Height);

    /// <summary>
    /// Brings the launched window out from behind the shell that launched it.
    /// <para>
    /// Through UI Automation rather than through the window manager, because that is the seam this
    /// class already holds and it needs no interop of its own. Best effort by design: a window
    /// that refuses to come forward is a demonstration the operator has to arrange, not a launch
    /// that failed, and nothing about the evidence depends on it.
    /// </para>
    /// </summary>
    private void Raise(AutomationElement window)
    {
        try
        {
            window.SetFocus();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException)
        {
            _logger.LogDebug(ex, "The launched window could not be brought forward");
        }
    }

    /// <summary>The step in the model's own notation, so its report reads back as what it asked for.</summary>
    private static string Describe(UiProbeStep step) => step.Action switch
    {
        UiProbeAction.Set => string.Create(CultureInfo.InvariantCulture, $"{step.Element}={step.Value}"),
        UiProbeAction.Invoke => $"{step.Element}!",
        _ => $"{step.Element}?",
    };
}

/// <summary>Registers the Windows-only tool implementations.</summary>
public static class WindowsToolsServiceCollectionExtensions
{
    /// <summary>
    /// Gives the harness the ability to read and drive a launched window.
    /// <para>
    /// Called by a composition root that is itself targeted at Windows. A host that does not call
    /// it launches applications exactly as before and says, when asked to probe one, that it has
    /// no probe - which is a different sentence from "nothing was there to see", and the
    /// difference is the whole point of task 71's wording.
    /// </para>
    /// </summary>
    public static IServiceCollection AddWindowsTools(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IUiProbe, UiAutomationProbe>();

        // And the ability to put the window it is about to drive where somebody can see it
        // (workplan task 86). Registered beside the probe rather than in Tools because moving
        // another process's window is a window-manager call, and Tools targets a framework that
        // has no window manager to call.
        services.TryAddSingleton<IWindowPlacement, WindowPlacement>();
        return services;
    }
}
