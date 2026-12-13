using System.ComponentModel;
using System.Globalization;
using GlassCoder.Tools.Changes;
using GlassCoder.Tools.Guardrails;
using GlassCoder.Tools.Processes;
using GlassCoder.Tools.Registry;
using GlassCoder.Tools.Verification;
using Microsoft.Extensions.Logging;

namespace GlassCoder.Tools.Build;

/// <summary>Result payload of <c>launch_app</c>.</summary>
/// <param name="Path">The project that was launched.</param>
/// <param name="Started">Whether the application got as far as running.</param>
/// <param name="StayedUp">Whether it was still running when the timeout arrived.</param>
/// <param name="ExitCode">Its exit code, when it exited on its own.</param>
/// <param name="Error">Tail of anything it wrote to standard error.</param>
/// <param name="ElapsedMs">How long it ran.</param>
public sealed record LaunchAppResult(
    [property: Description("The project that was launched.")] string Path,
    [property: Description("True when the application ran rather than failing to start.")] bool Started,
    [property: Description("True when it was still running at the timeout - for a desktop app, the good outcome.")] bool StayedUp,
    [property: Description("Exit code, when it exited on its own.")] int ExitCode,
    [property: Description("Tail of standard error.")] string Error,
    [property: Description("How long it ran, in milliseconds.")] double ElapsedMs)
{
    /// <summary>Whether a window actually appeared, which is the strongest evidence here.</summary>
    [Description("True when the application drew a window - stronger evidence than merely staying up.")]
    public bool ShowedWindow { get; init; }

    /// <summary>
    /// Whether this launch put a value into a control or pressed one, as distinct from watching a
    /// window that nobody touched.
    /// <para>
    /// On the payload rather than only in the summary's prose because the run ledger counts it,
    /// and a count read out of a sentence is a count keyed on wording the sentence is free to
    /// change. The same predicate the hedge uses, so the two cannot disagree.
    /// </para>
    /// </summary>
    [Description("True when this launch typed into a control or pressed one, rather than only watching the window.")]
    public bool DroveInput { get; init; }
}

/// <summary>
/// <c>launch_app</c> - the runtime evidence a completion critique keeps asking for (workplan
/// task 71).
/// <para>
/// Twice a panel has refused finished work for want of proof that the application runs, and twice
/// the model has had no way to produce any: run <c>008007e1</c> on 2026-08-07, and run
/// <c>d5edbc59</c> at step 22, refuted 3/3. What was fixed in between was the gate's wording and
/// its concession behaviour, not the missing capability - so the refutation stayed correct and
/// stayed unanswerable, and the only available response was churn. Task 65 built the launch
/// machinery and gave it to the operator; the loop still had no way to start anything.
/// </para>
/// <para>
/// <strong>Deliberately not a screenshot.</strong> Pixels are a separate and much larger question.
/// "The application started, stayed up, and did not crash" is already a strictly better evidence
/// base than compile-and-unit-tests, and it is the part available now.
/// </para>
/// <para>
/// <strong>It runs on the host, and that is a real decision.</strong> The sandbox has no display,
/// so a desktop application cannot start in it - the same reason <c>GitTool</c> and the headless
/// reviewers run on the host. What bounds it is the timeout: the process tree is killed when the
/// clock runs out, every time, so a hung application costs one step rather than a run.
/// </para>
/// </summary>
public sealed class LaunchAppTool : IToolSet
{
    private const string ToolName = "launch_app";
    private const int MaxErrorCharacters = 2000;

    /// <summary>Longest a launch may take before the process tree is killed.</summary>
    private const int MaxTimeoutSeconds = 120;

    private readonly IProcessRunner _processes;
    private readonly IPathGuard _guard;
    private readonly RuntimeEvidence _evidence;
    private readonly IWindowPresence? _windows;
    private readonly IUiProbe? _probe;
    private readonly IChangeLog? _changes;
    private readonly PresentationMode? _presentation;
    private readonly IWindowPlacement? _placement;
    private readonly ILogger<LaunchAppTool> _logger;

    /// <summary>Creates the tool.</summary>
    public LaunchAppTool(
        IProcessRunner processes,
        IPathGuard guard,
        RuntimeEvidence evidence,
        IWindowPresence? windows = null,
        IUiProbe? probe = null,
        IChangeLog? changes = null,
        PresentationMode? presentation = null,
        IWindowPlacement? placement = null,
        ILogger<LaunchAppTool>? logger = null)
    {
        _processes = processes;
        _guard = guard;
        _evidence = evidence;
        _windows = windows;
        _probe = probe;
        _changes = changes;
        _presentation = presentation;
        _placement = placement;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<LaunchAppTool>.Instance;
    }

    /// <summary>
    /// Whether launches are being shown to somebody right now.
    /// <para>
    /// Live rather than cached, because the switch is on the shell and an operator may reach for
    /// it between two steps of a running agent. Each launch reads it into a local at the top for
    /// the twin reason: a launch cannot be half presented, because the timeout it was given and
    /// the pace the probe keeps have to be the same decision.
    /// </para>
    /// </summary>
    private bool Presenting => _presentation?.Enabled == true;

    /// <summary>Starts the application and reports whether it ran.</summary>
    [GlassCoderTool(ToolName, Order = 65)]
    [Description("Run the app to prove it starts. Build first. For a desktop app, still running at the "
        + "timeout is success. This is the runtime evidence to offer, not tests that parse XAML.")]
    public async Task<ToolObservation<LaunchAppResult>> LaunchAsync(
        [Description("Repo-relative project to run.")]
        string projectPath,
        [Description("Seconds to run before stopping it.")]
        int timeoutSeconds = 10,
        // Placeholders that could be mistaken for control names are not free: run 457867c7 sent
        // 'Box=0' three times, got nothing, and wrote two x:Name attributes into shipped markup to
        // make the harness's example true. The names here cannot be mistaken for anything, and the
        // launch summary prints the identities the window actually offers.
        [Description("Optional window checks, ';'-separated. <name>=12 types, <name>! clicks, <name>? reads. "
            + "Names are as the launch summary prints them.")]
        string? probe = null,
        CancellationToken cancellationToken = default)
    {
        PathGuardResult verdict = _guard.Resolve(projectPath ?? string.Empty, PathAccess.Read);
        if (!verdict.Allowed || verdict.FullPath is null)
        {
            return Observation.Fail<LaunchAppResult>(ToolName, ToolErrorCodes.PathNotAllowed, verdict.Reason!);
        }

        // A directory that holds exactly one runnable project is not ambiguous, and refusing it
        // cost a step on four consecutive desktop runs - ae72c5ad step 10, dd11ef7c step 19,
        // 457867c7 step 24, and the same shape reached `build` as MSB1011 on dbaa0580. The
        // precedent for accepting the spelling the model actually sends rather than the one the
        // API prefers is task 45's line endings and the argument aliases of 2026-08-08.
        if (Directory.Exists(verdict.FullPath))
        {
            List<string> runnable =
            [
                .. ProjectLocator.FindAllProjects(verdict.FullPath).Where(ProjectLocator.IsExecutableProject),
            ];

            if (runnable.Count != 1)
            {
                string offer = runnable.Count == 0
                    ? "It holds no project that produces an executable."
                    : "It holds " + string.Join(", ", runnable.Take(6).Select(_guard.ToRelativePath)) +
                      " - name the one to run.";

                return Observation.Fail<LaunchAppResult>(
                    ToolName,
                    ToolErrorCodes.InvalidArgument,
                    $"'{verdict.RelativePath}' is a directory, and this needs one project to run.",
                    offer);
            }

            verdict = _guard.Resolve(_guard.ToRelativePath(runnable[0]), PathAccess.Read);
            if (!verdict.Allowed || verdict.FullPath is null)
            {
                return Observation.Fail<LaunchAppResult>(ToolName, ToolErrorCodes.PathNotAllowed, verdict.Reason!);
            }
        }

        int seconds = Math.Clamp(timeoutSeconds, 1, MaxTimeoutSeconds);

        // Read once. Everything downstream - the clock, the linger, whether the reuse shortcut is
        // taken - has to agree about which kind of launch this is.
        bool presenting = Presenting;

        // The application's own executable when it can be found, because the window belongs to
        // whatever process draws it: under `dotnet run` that is a grandchild, and the handle this
        // polls for would stay zero for the whole timeout. Falling back to `dotnet run` costs
        // nothing that was ever there - it is what this tool always did.
        string? executable = FindExecutable(verdict.FullPath);
        bool watched = executable is not null && _windows is not null;

        ProcessRunRequest request = executable is null
            ? new ProcessRunRequest("dotnet", ["run", "--project", verdict.FullPath, "--no-build"])
                { WorkingDirectory = Path.GetDirectoryName(verdict.FullPath) }
            : new ProcessRunRequest(executable, [])
                { WorkingDirectory = Path.GetDirectoryName(executable) };

        // What the model asked to be read off the window, if anything. Parsed before the launch so
        // a script that makes no sense is answered without starting anything.
        UiProbeScript script = UiProbeScript.Parse(probe);

        // The same launch twice over an unchanged tree cannot show anything new, and run ae72c5ad
        // spent a step proving it: the identical call, the identical string back, and nothing in
        // either saying it was a repeat. Same shape as build's and run_tests' reuse, so the sentry
        // that already counts the flag sees this one too. The probe is part of the key - a
        // different question of the same window is a different launch.
        string memo = string.Create(
            CultureInfo.InvariantCulture,
            $"{verdict.RelativePath}|{AppliedChanges()}|{probe ?? string.Empty}");

        // Except when somebody is watching. Reuse is an answer to a reader who has already been
        // told what the window showed; an audience has not, and a demonstration whose second
        // launch prints "the previous result was reused" over a screen where nothing happened is
        // the flash-and-vanish defect one layer up. The launch is real either way - what
        // presentation turns off is the shortcut, not the evidence.
        if (!presenting && _evidence.TryReuse(memo, out LaunchAppResult reused, out string reusedSummary))
        {
            return Observation.Ok(
                ToolName,
                reused,
                $"{reusedSummary} (Nothing has been applied since this ran, so the previous result " +
                "was reused. A launch of an unchanged tree cannot show anything new - change " +
                "something, or ask the probe a different question.)",
                outcomeOk: reused.Started,
                reused: true);
        }

        // Asked-for and unasked-for are different questions and must stay distinguishable all the
        // way to the summary: one drove the application, the other only looked at it. They are two
        // lists for the same reason, and both are now collected on every launch.
        List<UiProbeReading> readings = [];
        UiSweep swept = UiSweep.Empty;

        bool asked = script.Steps.Count > 0;
        bool canProbe = _probe is not null && watched;

        // Where the audience is looking (workplan task 86). Only while presenting, only when the
        // shell said where it is, and only when there is a window to move - a launch nobody is
        // watching has no business rearranging the operator's desktop, and one with no anchor has
        // nowhere to put it. Recorded, because a summary that claimed the window had been moved
        // when it had not would misattribute everything the probe went on to read.
        bool placing = presenting && _placement is not null && watched && _presentation!.Anchor != IntPtr.Zero;
        bool moved = false;

        request = request with
        {
            // A presented launch is paced for eyes, so it needs room the model's timeout was never
            // sized for - a beat on either side of every step, a value typed a character at a
            // time, and two seconds at the end with the answer on screen. Bounded, and bounded by
            // a constant: the tree is still killed on a clock, which is the only promise this tool
            // makes about a window that hangs.
            Timeout = TimeSpan.FromSeconds(seconds) + (presenting ? PresentationMode.Allowance : TimeSpan.Zero),
            Linger = presenting ? PresentationMode.Linger : TimeSpan.Zero,
            ReadyWhen = watched ? _windows!.HasVisibleWindow : null,

            // The probe runs in the one gap where the application is both up and about to be
            // killed. It cannot extend the launch: the timeout still owns the clock. Its own
            // failure is recorded as a reading rather than allowed out - the runner would swallow
            // it, and a silent probe is the one outcome this must never report.
            //
            // With nothing asked for it reads the window anyway. Run dd11ef7c is the argument: the
            // probe existed, the goal was about two values agreeing, and launch_app was called with
            // two arguments - so the harness reported that a window drew while that window showed 0
            // beside 0. A capability the model has to elect is advice; this is the same capability
            // as a mechanism, and reading costs nothing and changes nothing.
            OnReady = canProbe || placing
                ? async (processId, token) =>
                {
                    // Before anything is driven or read. The probe's first cue asks the overlay to
                    // ring a control at the coordinates UI Automation reports, so a window moved
                    // after that would leave the ring where the window used to be - and the sweep's
                    // clipping oracle would be measuring a layout that is no longer on screen.
                    if (placing)
                    {
                        moved = Place(processId);

                        if (moved)
                        {
                            // A beat to let the application finish laying out where it now is.
                            // Crossing between two monitors at different scales sends it a DPI
                            // change and a fresh layout pass, so the rectangles read before this
                            // pause are the ones it had on the screen it came from.
                            try
                            {
                                await Task.Delay(PresentationMode.Beat, token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                return;
                            }
                        }
                    }

                    if (!canProbe)
                    {
                        return;
                    }

                    try
                    {
                        if (asked)
                        {
                            readings.AddRange(
                                await _probe!.RunAsync(processId, script.Steps, token).ConfigureAwait(false));
                        }

                        // And then the sweep, whether or not anything was asked for. Asking used to
                        // switch it off, so the whole window went unread on exactly the launches
                        // where it had just been changed: run 457867c7 typed into one box at steps
                        // 35-37 and never looked at the rest of a window it had rewritten twice.
                        swept = await _probe!.ReadAllAsync(processId, token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "The UI probe failed on {Path}", verdict.RelativePath);
                        readings.Add(new UiProbeReading(
                            "probe", Ok: false, Saw: null, Problem: $"it could not run: {ex.Message}"));
                    }
                }
                : null,
        };

        ProcessRunResult result;
        try
        {
            result = await _processes.RunAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Observation.Fail<LaunchAppResult>(
                ToolName,
                ToolErrorCodes.SandboxUnavailable,
                $"The application could not be started: {ex.Message}");
        }

        // Three ways to still be alive, and they are not equally good evidence. A window on the
        // screen is the thing the critique panels kept asking for; surviving the clock is the
        // weaker claim this tool used to make; and an immediate non-zero exit is the failure it
        // is looking for.
        bool showedWindow = result.ReadySignalled;
        bool stayedUp = result.TimedOut || showedWindow;
        bool started = stayedUp || result.ExitCode == 0;

        LaunchAppResult payload = new(
            verdict.RelativePath!,
            started,
            stayedUp,
            stayedUp ? 0 : result.ExitCode,
            Cap(result.StandardError),
            result.Duration.TotalMilliseconds)
        {
            ShowedWindow = showedWindow,
        };

        // An asked-for probe replaces the hedge rather than joining it: "whether the window is
        // right still needs eyes on it" is the honest thing to say about a launch that only
        // watched, and an understatement over a readback of the field the refutation was about -
        // the sentence three critics quoted back at run ae72c5ad while the harness had nothing
        // better to offer.
        //
        // A sweep does not earn that. It reports what the window shows at rest, which is a fact
        // about the product and not evidence that the product is correct: on run dd11ef7c it would
        // have said 0 and 0, which is the defect rather than its absence. So the hedge narrows
        // instead of disappearing, and what is missing is nameable - and answerable in one step.
        // Three states, because there are three: a window nobody touched, a window that was driven
        // and answered, and a window read after being driven - which is the strongest of the three
        // and had no way to say so while asking a question switched the sweep off.
        //
        // Driven means driven, whether or not the script also asked a question. Read back alone
        // was the original test and it is wrong by one probe: `Answer=Alex; Ok!` types into a
        // window and presses a button, reads nothing because it was not asked to, and was
        // reported as "nothing was typed into it" - a launch that drove an application telling
        // the model it had not touched it. Found by a dialogue driven under presentation
        // (workplan task 85); the same sentence has been available to any probe that typed
        // without reading since the probe shipped.
        bool droveIt = asked && (readings.Any(r => r.Saw is not null) || InputSent(script, readings));
        payload = payload with { DroveInput = droveIt };

        string hedge = (droveIt, swept.Readings.Count > 0) switch
        {
            (true, true) => ", and this is the whole window after that input.",
            (true, false) => ".",
            // The way out is named, not merely implied (workplan task 70, applied to an
            // observation that succeeded). Six launches across runs 1-5 of 2026-08-26 read this
            // sentence; it states the gap and withholds the remedy, and the window was finally
            // driven only after the operator typed the words "with random numbers" - 33 steps
            // after `launch_app` shipped the capability to do it. The syntax is the probe
            // parameter's own, and the placeholders stay `<name>` for the reason that
            // description gives: run 457867c7 was sent `Box=0`, got nothing, and wrote two
            // x:Name attributes into shipped markup to make the harness's example true.
            (false, true) => "; nothing was typed into it, so this is what it shows at rest. " +
                             "To see what it does rather than what it shows, launch it again with " +
                             "probe:\"<name>=12; <name>!; <name>?\" - '=' types a value in, '!' presses, " +
                             "'?' reads a value back - using the names listed above.",
            _ => "; whether the window is *right* still needs eyes on it.",
        };

        string summary = (showedWindow, stayedUp, result.ExitCode) switch
        {
            (true, _, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"'{verdict.RelativePath}' started and drew a window after " +
                $"{result.Duration.TotalSeconds:F1}s, then was stopped. It runs and renders{hedge}"),

            // Watched and saw nothing is a different fact from never having looked, and saying
            // the first when the second is true would invent evidence against the change.
            (false, true, _) when watched => string.Create(
                CultureInfo.InvariantCulture,
                $"'{verdict.RelativePath}' was still running after {seconds}s but never drew a " +
                $"window. It launches without crashing; something is keeping the UI from " +
                $"appearing.{Describe(result.StandardError)}"),
            (false, true, _) => string.Create(
                CultureInfo.InvariantCulture,
                $"'{verdict.RelativePath}' started and was still running after {seconds}s, then was " +
                $"stopped. It launches without crashing; whether the window is right is the " +
                $"operator's Run app to say."),
            (false, false, 0) => string.Create(
                CultureInfo.InvariantCulture,
                $"'{verdict.RelativePath}' ran and exited 0 after {result.Duration.TotalSeconds:F1}s."),
            _ => string.Create(
                CultureInfo.InvariantCulture,
                $"'{verdict.RelativePath}' exited {result.ExitCode} after {result.Duration.TotalSeconds:F1}s " +
                $"without staying up.{Describe(result.StandardError)}"),
        };

        summary += ProbeReport(asked, script, readings, swept, showedWindow, watched);

        // Said out loud, because everything after it was read off a window this tool had just
        // moved. The rest of the summary is careful about separating what the harness did from
        // what it observed, and a clipping oracle's verdict taken after a relocation should be
        // attributable to it - the more so as the size is the one thing that did not change.
        if (moved)
        {
            summary += " The window was moved over GlassCoder for the demonstration; " +
                "its size was not changed.";
        }

        bool inputSent = InputSent(script, readings);

        // Kept for the completion critique, which is the panel that asked for this in the first
        // place and cannot see a tool observation on its own - and keyed, so the next identical
        // call is answered rather than re-run.
        _evidence.Record(summary, started, memo, payload, showedWindow, inputSent);

        _logger.LogInformation(
            "launch_app on {Path}: started={Started}, stayedUp={StayedUp}, window={ShowedWindow}, " +
            "probed={Probed}, exit={ExitCode}, {ElapsedMs:F0}ms",
            verdict.RelativePath, started, stayedUp, showedWindow, readings.Count, result.ExitCode,
            result.Duration.TotalMilliseconds);

        return Observation.Ok(ToolName, payload, summary, outcomeOk: started);
    }

    /// <summary>
    /// How much this run has applied so far, as one number.
    /// <para>
    /// Applied changes only, because that is the whole of what a relaunch could be showing:
    /// a proposal that was refused moved no bytes, and a status re-announced at the value it
    /// already held - which <c>AgentLoop</c> writes after every verified step - moves none either.
    /// That re-announcement is what made the build cache unreadable for months, so this counts
    /// states rather than listening for events.
    /// </para>
    /// </summary>
    /// <summary>
    /// Whether anything was done <em>to</em> the window, as opposed to read off it.
    /// <para>
    /// A Set or an Invoke that worked is the one reading that comes back Ok with nothing read
    /// back - the probe returns what it saw only for a Read - and the script is consulted too so
    /// this can only be true of a launch that asked to drive something in the first place.
    /// </para>
    /// <para>
    /// One function because two callers now need the same answer, and they are the two halves of
    /// the same claim: the sentence the model reads, and the flag the completion critique reads.
    /// They disagreed for as long as only the second existed.
    /// </para>
    /// </summary>
    private static bool InputSent(UiProbeScript script, IReadOnlyList<UiProbeReading> readings) =>
        script.Steps.Any(s => s.Action is UiProbeAction.Set or UiProbeAction.Invoke) &&
        readings.Any(r => r.Ok && r.Saw is null);

    /// <summary>
    /// Moves the launched window over the shell, and answers whether it went (workplan task 86).
    /// <para>
    /// Swallowing, like everything else presentation does. The placement reaches into another
    /// process's window, and a machine where that does not take is a demonstration the operator
    /// arranges by hand rather than a launch that failed - nothing in the evidence depends on it,
    /// which is exactly why the return value is only ever used to decide what the summary claims.
    /// </para>
    /// </summary>
    private bool Place(int processId)
    {
        try
        {
            return _placement!.Centre(processId, _presentation!.Anchor);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "The launched window could not be placed over the shell");
            return false;
        }
    }

    private int AppliedChanges() =>
        _changes is null
            ? 0
            : _changes.All().Count(c =>
                string.Equals(c.RunId, RunContext.Current.RunId, StringComparison.Ordinal) &&
                c.Status == ChangeStatus.Applied);

    /// <summary>
    /// What the probe did, or why it did nothing - and never silence.
    /// <para>
    /// Every branch here says which of the four things happened, because they are four different
    /// facts and only one of them is evidence about the code: the probe read the window; the host
    /// has no probe to read it with; there was no window to read; the script did not parse. Run
    /// <c>ae72c5ad</c> is the whole argument for the distinction - a launch that reported less than
    /// it knew was read by three critics as a launch that had nothing to report.
    /// </para>
    /// </summary>
    private string ProbeReport(
        bool asked,
        UiProbeScript script,
        IReadOnlyList<UiProbeReading> readings,
        UiSweep swept,
        bool showedWindow,
        bool watched)
    {
        string complaint = script.Problem is null ? string.Empty : $" The probe was only partly read: {script.Problem}.";

        // With what was left out, when anything was. The sweep is capped, and a capped list that
        // does not say so reads as the whole window: run a043c983's critics refuted 3/3 over ten
        // of twenty controls, and on the line in front of them they were right.
        string window = swept.Readings.Count == 0
            ? string.Empty
            : $" Window: {string.Join("; ", swept.Readings.Select(r => r.Describe()))}{swept.Dropped()}.";

        // The sweep first, always. It is evidence about the product; the probe line is a record of
        // what was asked for, and at step 19 of run 29356042 a probe for a name that does not exist
        // printed ten offered identities and pushed the at-rest window - the whole point of this
        // rung - past where the digest truncates. Both reviewers of that run reasoned from the half
        // that survived.
        if (readings.Count > 0)
        {
            return $"{window} Probe: {string.Join("; ", readings.Select(r => r.Describe()))}.{complaint}";
        }

        if (swept.Readings.Count > 0)
        {
            return $"{window}{complaint}";
        }

        if (_probe is null)
        {
            return " No UI probe is available on this host, so nothing was read from the window." + complaint;
        }

        if (!watched)
        {
            return " There was no built executable to attach to, so the window could not be probed." + complaint;
        }

        if (!showedWindow)
        {
            return " No window appeared, so nothing could be read from it." + complaint;
        }

        // A window with nothing readable in it is a fact about the product, and a different one
        // from every branch above. It is also the branch a canvas-drawn or custom-rendered UI
        // lands in, where the absence of automation elements says nothing about correctness.
        return asked
            ? " The probe ran and read nothing." + complaint
            : " Nothing named could be read from the window." + complaint;
    }

    /// <summary>
    /// The application's own executable under <c>bin</c>, or null when there is no obvious one.
    /// <para>
    /// Matched by name - <c>&lt;project&gt;.exe</c> - rather than taking any executable in the
    /// output, because <c>bin</c> is full of other projects' apphosts and picking the wrong one
    /// would launch the wrong application and report on it confidently. A project whose
    /// <c>AssemblyName</c> differs from its file name finds nothing here and falls back to
    /// <c>dotnet run</c>, which is the behaviour that shipped in task 71.
    /// </para>
    /// </summary>
    private static string? FindExecutable(string projectFullPath)
    {
        // The apphost is extensionless off Windows, which makes "is this the app or a stray file"
        // a guess rather than a match. Not worth being wrong about for a fallback that works.
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        string bin = Path.Combine(Path.GetDirectoryName(projectFullPath) ?? ".", "bin");
        if (!Directory.Exists(bin))
        {
            return null;
        }

        string expected = Path.GetFileNameWithoutExtension(projectFullPath) + ".exe";

        // Newest wins: Debug and Release both persist, and the one just built is the one the
        // model has been editing.
        return new DirectoryInfo(bin)
            .EnumerateFiles(expected, SearchOption.AllDirectories)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }

    private static string Describe(string? standardError)
    {
        string error = Cap(standardError);
        return error.Length == 0 ? string.Empty : $" It wrote: {error}";
    }

    private static string Cap(string? text)
    {
        string value = (text ?? string.Empty).Trim();
        return value.Length <= MaxErrorCharacters ? value : value[..MaxErrorCharacters] + "â€¦";
    }
}

/// <summary>
/// The last thing a run learned by actually running its application (workplan task 71).
/// <para>
/// A tool observation reaches the model and the transcript, and stops there. The completion
/// critique reads the verification summary, so runtime evidence that lived only in an observation
/// would answer the refutation everywhere except where the refutation is made. This carries it
/// the last step, keyed by run on the <c>VerificationRefusalTracker</c> pattern.
/// </para>
/// </summary>
public sealed class RuntimeEvidence
{
    /// <summary>
    /// How many launches the panel is shown. A run that demonstrates four input/output pairs has
    /// made its case; past that the evidence string starts crowding out the diff.
    /// </summary>
    private const int MaxRemembered = 4;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<string>> _seen =
        new(StringComparer.Ordinal);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Launch> _launches =
        new(StringComparer.Ordinal);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Touched> _touched =
        new(StringComparer.Ordinal);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, LaunchTally> _tally =
        new(StringComparer.Ordinal);

    /// <summary>Records what the last launch in this run showed.</summary>
    /// <param name="summary">What the tool told the model.</param>
    /// <param name="started">Whether the application ran.</param>
    /// <param name="key">
    /// What this launch was: the project, the state of the change log, and the probe asked for.
    /// Two launches with the same key cannot see different things, which is what makes the second
    /// one reusable. Null skips the memo entirely.
    /// </param>
    /// <param name="payload">The result to hand back should the same launch be asked for again.</param>
    /// <param name="showedWindow">Whether this launch drew a window there was anything to type into.</param>
    /// <param name="inputSent">
    /// Whether this launch put text into a control or pressed one. A probe that only read left the
    /// window exactly as it found it, which is the same evidence about the product as never having
    /// asked - so a read does not count here, and <see cref="WindowWentUntouched"/> is the fact the
    /// completion panel needs and could not previously see.
    /// </param>
    public void Record(
        string summary,
        bool started,
        string? key = null,
        LaunchAppResult? payload = null,
        bool showedWindow = false,
        bool inputSent = false)
    {
        ArgumentNullException.ThrowIfNull(summary);

        _touched.AddOrUpdate(
            RunContext.Current.RunId,
            new Touched(showedWindow, inputSent),
            (_, seen) => new Touched(seen.Window || showedWindow, seen.Input || inputSent));

        // And the same two facts as counts, for the run ledger. The flags above answer "did this
        // run ever", which is what the completion panel needs; the ledger answers "how many of
        // them", which is what a report claiming three trials over one execution needs.
        _tally.AddOrUpdate(
            RunContext.Current.RunId,
            new LaunchTally(1, inputSent ? 1 : 0, 0),
            (_, seen) => seen with
            {
                Executed = seen.Executed + 1,
                DroveInput = seen.DroveInput + (inputSent ? 1 : 0),
            });

        string line = $"Runtime: {(started ? "ok" : "FAILED")} - {summary}";
        List<string> seen = _seen.GetOrAdd(RunContext.Current.RunId, _ => []);
        lock (seen)
        {
            // Deduplicated, because two launches proving the same thing are one piece of evidence,
            // and a reused answer must not arrive twice. Oldest dropped first: the panel is judging
            // the work as it now stands.
            if (!seen.Contains(line, StringComparer.Ordinal))
            {
                seen.Add(line);
                if (seen.Count > MaxRemembered)
                {
                    seen.RemoveAt(0);
                }
            }
        }

        if (key is not null && payload is not null)
        {
            _launches[RunContext.Current.RunId] = new Launch(key, summary, payload);
        }
    }

    /// <summary>
    /// The previous launch, when it was this same launch - same project, same probe, and nothing
    /// applied in between.
    /// <para>
    /// Run <c>ae72c5ad</c> is what this is for. Step 12 launched the application; the panel refuted
    /// the work anyway; step 15 issued the identical call and got back a byte-identical string,
    /// which the next panel correctly read as a non-event. The launch was not wrong, it was spent -
    /// and nothing in the observation said so, exactly as <c>build</c>'s repeats said nothing
    /// before task 74. The sentry already counts this flag.
    /// </para>
    /// </summary>
    public bool TryReuse(string key, out LaunchAppResult payload, out string summary)
    {
        if (_launches.TryGetValue(RunContext.Current.RunId, out Launch? previous) &&
            string.Equals(previous.Key, key, StringComparison.Ordinal))
        {
            // A reused answer is a launch the run asked for and not an application that started,
            // and the ledger says both. What it deliberately does not do is inherit the remembered
            // launch's input flag: this call typed nothing into anything.
            _tally.AddOrUpdate(
                RunContext.Current.RunId,
                new LaunchTally(1, 0, 1),
                (_, seen) => seen with { Executed = seen.Executed + 1, Reused = seen.Reused + 1 });

            payload = previous.Payload;
            summary = previous.Summary;
            return true;
        }

        payload = null!;
        summary = string.Empty;
        return false;
    }

    /// <summary>
    /// Everything this run has shown about running its application, oldest first, or null if it
    /// never ran it.
    /// <para>
    /// A list rather than a slot, because a slot was losing the case the run had built. Run
    /// <c>457867c7</c> demonstrated three input/output pairs at steps 35-37 - 0 to 32, 100 to 212,
    /// and 212 back to 100 - and the panel that judged it was handed the last one. This is the same
    /// shape the <c>[ModelFacing]</c> invariant was written for: a fact collected and dropped one
    /// organ short of the reader who needed it.
    /// </para>
    /// </summary>
    public string? Latest
    {
        get
        {
            if (!_seen.TryGetValue(RunContext.Current.RunId, out List<string>? seen))
            {
                return null;
            }

            lock (seen)
            {
                return seen.Count == 0 ? null : string.Join(Environment.NewLine, seen);
            }
        }
    }

    /// <summary>
    /// Whether this run drew a window and never typed into it or pressed anything in it.
    /// <para>
    /// The absence the completion panel could not state. Run <c>31983adb</c> launched at step 18
    /// under a unanimous refutation; the summary said in plain text <em>"nothing was typed into it,
    /// so this is what it shows at rest"</em>; step 19 read that back as "the application is
    /// working correctly" and all three critics accepted, one of them reasoning explicitly from
    /// "displays the required UI elements". The goal's verb was <em>press Multiply</em>, and the
    /// button was never pressed by anyone. The critique rung's gate is effectively <em>did a launch
    /// happen</em>, so once one existed the gate opened on a rest-state snapshot.
    /// </para>
    /// <para>
    /// This is the same correction 2026-08-15 made one door over, where the panel had to infer a
    /// missing launch from a line that was not there. A hedge inside a summary is not an absence
    /// the panel can see; this is.
    /// </para>
    /// </summary>
    public bool WindowWentUntouched =>
        _touched.TryGetValue(RunContext.Current.RunId, out Touched seen) && seen is { Window: true, Input: false };

    /// <summary>
    /// What this run's launches came to, as counts: how many were asked for, how many typed into a
    /// control or pressed one, and how many were a remembered answer rather than a new start.
    /// <para>
    /// Here rather than derived from the transcript because this is the organ that sees every
    /// launch - it serves the reused ones itself - and because the transcript's copy of a launch
    /// payload is redacted and capped, so a count read back out of it would be a count of what
    /// survived the log.
    /// </para>
    /// </summary>
    /// <param name="runId">The run to report on.</param>
    public LaunchTally Launches(string runId) =>
        _tally.TryGetValue(runId, out LaunchTally tally) ? tally : default;

    private sealed record Launch(string Key, string Summary, LaunchAppResult Payload);

    /// <summary>What this run's launches did to the window, as opposed to what they saw in it.</summary>
    private readonly record struct Touched(bool Window, bool Input);
}

/// <summary>One run's launches, counted (workplan task 88).</summary>
/// <param name="Executed">Launches the run asked for, reused answers included.</param>
/// <param name="DroveInput">How many typed a value into a control or pressed one.</param>
/// <param name="Reused">How many were the previous launch's answer repeated rather than a new start.</param>
public readonly record struct LaunchTally(int Executed, int DroveInput, int Reused);
