using GlassCoder.Core.Supervision;
using GlassCoder.Core.Verification;
using GlassCoder.Tools.Registry;

namespace GlassCoder.Core.Agent;

/// <summary>
/// Watches a run for the shapes of not-making-progress the budgets cannot see, and owns what to
/// say about them (workplan task 45; runs e8f9186a, d18c0e57, 21f25fea).
/// <para>
/// Three shapes, one class: the same call <em>failing</em> the same way over and over (17
/// consecutive steps on one edit while validity read 100%); whole steps made of verbatim
/// <em>successful</em> repeats of earlier calls (25 read-only steps of byte-identical answers);
/// and a model declaring itself done over a tree whose last verification failed (a run that
/// "Completed" with eleven red builds). They lived as loose flags in the loop body until there
/// were ten of them - this class is the same logic with a name, so the loop reads as observe →
/// think → act → verify → sentry.
/// </para>
/// <para>
/// The stall rule is deliberately per-step, not per-call: a step counts as stalled only when
/// <em>every</em> successful call in it repeats an earlier one and nothing was applied. A
/// habitual list_changes beside a novel read is not a stall, and neither is re-reading an
/// unchanged file after compaction dropped it - both were false positives of a per-call count.
/// Memory clears whenever a change is applied, because a changed workspace can legitimately be
/// re-inspected.
/// </para>
/// <para>
/// The failure rule is per-signature, not per-consecutive-step. Run 5c071f37 interleaved every
/// refused write with a green build or a re-read - rational checking, not noise - so a
/// consecutive counter never reached its threshold in ten refusals. Failures are keyed by tool
/// and the <em>first line</em> of the error, because the later lines legitimately vary between
/// identical failures (the refusal's own strike countdown, a wobbling diagnostics total):
/// prose that synthesis writes must never be prose that detection keys on. Counts accumulate
/// until a change is applied - the one event that honestly resets the argument.
/// </para>
/// <para>
/// The test-outcome rule takes its input from both doors, because the harness spent a year moving
/// test results from one to the other. The model's own <c>run_tests</c> call is one; the ladder's
/// climb after an applied change is the other, and since the prompt told the model not to call
/// <c>run_tests</c> itself it is the ordinary one. A counter keyed to the door rather than to the
/// fact goes blind the moment the fact arrives by the other - run <c>d92c189b</c> produced three
/// byte-identical failing climbs and run <c>4bf2eaeb</c> four, and this counter, whose nudge says
/// precisely what both runs needed to hear, never left zero in either.
/// </para>
/// <para>
/// Public since workplan task 91, on the terms <c>AdvisoryNotices</c> and <c>AbandonedIntents</c>
/// already are: an organ of the loop whose rules are worth constraining directly, and whose
/// <see cref="Triggers"/> tally is now part of what a run records rather than only advice it gives.
/// Every rule below had been enforced for months and exercised only through the loop, which is a
/// costly way to hold a threshold to its meaning.
/// </para>
/// </summary>
public sealed class RunProgressSentry
{
    /// <summary>Identical failures before the model is told it is repeating itself.</summary>
    private const int NudgeAfterIdenticalFailures = 3;

    /// <summary>Consecutive stalled steps before the same telling-off.</summary>
    private const int NudgeAfterStalledSteps = 3;

    /// <summary>Reads of one file, with nothing applied between them, before the model is told
    /// the file has not changed. Past this count they stop counting as novel work.</summary>
    private const int NudgeAfterSamePathReads = 4;

    /// <summary>The tools whose 'path' argument names a file whose content they return. Only
    /// these feed the same-path counter: a directory-shaped path re-queried with new patterns
    /// (grep, glob) is exploration, not a loop.</summary>
    private static readonly HashSet<string> PathReadTools = new(StringComparer.Ordinal) { "read_file" };

    private readonly HashSet<string> _seenCalls = new(StringComparer.Ordinal);

    private readonly Dictionary<string, int> _failureCounts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _nudgedFailures = new(StringComparer.Ordinal);
    private string? _failureToNudge;

    private readonly Dictionary<string, int> _pathReads = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _nudgedPathReads = new(StringComparer.OrdinalIgnoreCase);
    private string? _pathReadToNudge;

    /// <summary>Identical failing test results before the model is told its edits are not landing.</summary>
    private const int NudgeAfterRepeatedTestFailures = 3;

    /// <summary>
    /// Consecutive verifications served entirely from cache, with nothing applied in between,
    /// before the model is told it is re-confirming rather than verifying. Two, because the first
    /// repeat is a reasonable double-check and the second is a habit.
    /// </summary>
    private const int NudgeAfterCachedVerifications = 2;

    /// <summary>The calls that answer "does it still work". A cached answer from either is a
    /// question the run has already had answered.</summary>
    private static readonly HashSet<string> VerificationTools =
        new(StringComparer.Ordinal) { "build", "run_tests" };

    private readonly Dictionary<string, (string Line, int Count)> _testOutcomes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _nudgedTestOutcomes = new(StringComparer.OrdinalIgnoreCase);
    private string? _testFailureToNudge;

    private int _cachedVerifications;
    private bool _nudgedAboutCachedVerification;
    private bool _cachedVerificationToNudge;

    private int _stalledSteps;
    private string? _lastRepeatedCall;
    private bool _nudgedAboutStall;

    private bool _lastVerificationFailed;
    private string? _lastFailedRung;
    private bool _completionChallenged;
    private bool _noticeOutstanding;
    private bool _noticeChallenged;

    /// <summary>The tools whose call writes to the tree, for the file-churn counter.</summary>
    private static readonly HashSet<string> WriteTools = new(StringComparer.Ordinal)
    {
        "edit_file", "create_file", "apply_patch", "delete_file", "move_file",
    };

    private readonly SupervisionOptions _supervision;

    private readonly Dictionary<string, int> _triggers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _writesPerPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _churnedPaths = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastVerdict;
    private bool _everVerifiedGreen;
    private bool _budgetBurnFired;

    /// <summary>Creates the sentry.</summary>
    /// <param name="supervision">
    /// Detector thresholds. The defaults are the sentry's own long-standing values, so naming and
    /// counting its rules changes no behaviour - which is what lets the tally be trusted as
    /// evidence about runs that already happened.
    /// </param>
    public RunProgressSentry(SupervisionOptions? supervision = null) =>
        _supervision = supervision ?? new SupervisionOptions();

    /// <summary>
    /// How many times each named condition has been recognised in this run (workplan task 91).
    /// <para>
    /// Counted at the moment a threshold is crossed, which is the same moment the corresponding
    /// nudge is armed - so this is an account of what the harness noticed, not of what it chose to
    /// say. Three of these rules have been enforced for months and never counted, which is exactly
    /// why "do these conditions predict failure" has never been an answerable question.
    /// </para>
    /// </summary>
    public IReadOnlyDictionary<string, int> Triggers => _triggers;

    private void Fired(string trigger) => _triggers[trigger] = _triggers.GetValueOrDefault(trigger) + 1;

    /// <summary>
    /// The conditions that hold <em>right now</em>, in a fixed order (workplan task 92).
    /// <para>
    /// Distinct from <see cref="Triggers"/>, which counts the moment each was first recognised and
    /// never forgets. The barrier needs a predicate it can evaluate twice - once before a tool is
    /// dispatched and once after its result is in the ledger - because the whole economy of the
    /// design rests on the second evaluation being free: a step that applied a change clears the
    /// failure counts, the repeat set and the read counts, so a condition armed before the tool ran
    /// is frequently gone by the time the tool has finished, and nothing needs to be asked of a
    /// model at all.
    /// </para>
    /// <para>
    /// Ordered, not sorted by severity: two runs given the same ledger must arm on the same trigger
    /// or a replayed run is not the run it replays.
    /// </para>
    /// </summary>
    public IReadOnlyList<string> LiveTriggers()
    {
        List<string> live = [];

        if (_failureCounts.Values.Any(count => count >= NudgeAfterIdenticalFailures))
        {
            live.Add(SupervisionTrigger.SameError);
        }

        if (_stalledSteps >= NudgeAfterStalledSteps)
        {
            live.Add(SupervisionTrigger.RepeatCall);
        }

        if (_cachedVerifications >= NudgeAfterCachedVerifications ||
            _testOutcomes.Values.Any(outcome => outcome.Count >= NudgeAfterRepeatedTestFailures))
        {
            live.Add(SupervisionTrigger.FlatVerify);
        }

        if (_supervision.DetectFileChurn &&
            _writesPerPath.Values.Any(writes => writes >= _supervision.FileChurnWrites))
        {
            live.Add(SupervisionTrigger.FileChurn);
        }

        if (_budgetBurnFired)
        {
            live.Add(SupervisionTrigger.BudgetBurn);
        }

        if (_pathReads.Values.Any(reads => reads >= NudgeAfterSamePathReads))
        {
            live.Add(SupervisionTrigger.PathReread);
        }

        return live;
    }

    /// <summary>Feeds one step's tool calls and whether the step applied any change.</summary>
    public void ObserveStep(IReadOnlyList<ToolInvocation> invocations, bool changesApplied)
    {
        _failureToNudge = null;
        _pathReadToNudge = null;
        _testFailureToNudge = null;
        _cachedVerificationToNudge = false;

        // Tracked before the applied-change reset, and deliberately not reset by it: runs
        // ea9a1f66 and 216360bf edited between every one of their identical "N of M tests
        // failed" results, and each edit honestly reset every other counter while fixing
        // nothing. A test outcome is only superseded by a different test outcome for the same
        // target - a green run, or a different failure.
        ObserveTestOutcomes(invocations);

        // Before the applied-change reset and deliberately not cleared by it, for the reason the
        // test-outcome counter is not: an edit is exactly what a churning run keeps producing, so a
        // counter an edit cleared could never see churn at all.
        ObserveWrites(invocations);

        if (changesApplied)
        {
            _seenCalls.Clear();
            _stalledSteps = 0;
            _nudgedAboutStall = false;
            _failureCounts.Clear();
            _nudgedFailures.Clear();
            _pathReads.Clear();
            _nudgedPathReads.Clear();

            // A change is the one event that makes verifying worth doing again, so it re-arms
            // the nudge as well as clearing the count.
            _cachedVerifications = 0;
            _nudgedAboutCachedVerification = false;
            return;
        }

        ObserveCachedVerifications(invocations);

        foreach (ToolInvocation invocation in invocations)
        {
            // A Succeeded call whose outcome failed - a relayed dotnet command that exited
            // non-zero - is a failure here, whatever the status says. Run 4b562c91 sent the
            // same misshapen add_to_solution five times because every relay read as success.
            if ((invocation.Status == ToolCallStatus.Succeeded && invocation.OutcomeOk) ||
                FailureKey(invocation) is not { } key)
            {
                continue;
            }

            int count = _failureCounts[key] = _failureCounts.GetValueOrDefault(key) + 1;
            if (count == NudgeAfterIdenticalFailures && _nudgedFailures.Add(key))
            {
                _failureToNudge = key;
                Fired(SupervisionTrigger.SameError);
            }
        }

        bool anySucceeded = false;
        bool anyNovel = false;
        foreach (ToolInvocation invocation in invocations)
        {
            if (invocation.Status != ToolCallStatus.Succeeded || !invocation.OutcomeOk)
            {
                continue;
            }

            anySucceeded = true;

            // The same file re-read with a wobbling window is one loop, not many novel calls.
            // Run c5eb67f6 read one test file thirteen times - offset 70, 75, 76, maxLines 20,
            // 25, 30 - and every variation minted a fresh fingerprint, so the stall counter
            // never armed while the run read itself to the token limit. Reads of one unchanged
            // path are counted as themselves, whatever the window; past the nudge they stop
            // counting as novelty.
            bool wornPath = false;
            if (PathReadTools.Contains(invocation.ToolName) && PathOf(invocation) is { } path)
            {
                string pathKey = $"{invocation.ToolName}:{path}";
                int reads = _pathReads[pathKey] = _pathReads.GetValueOrDefault(pathKey) + 1;
                wornPath = reads > NudgeAfterSamePathReads;
                if (reads == NudgeAfterSamePathReads && _nudgedPathReads.Add(pathKey))
                {
                    _pathReadToNudge = path;
                    Fired(SupervisionTrigger.PathReread);
                }
            }

            string fingerprint = DescribeCall(invocation);
            if (_seenCalls.Add(fingerprint) && !wornPath)
            {
                anyNovel = true;
            }
            else
            {
                _lastRepeatedCall = fingerprint;
            }
        }

        // A step of pure failures leaves the stall count alone: the failure counter owns those,
        // and a run alternating one repeated read with one failing edit is still going nowhere.
        if (anySucceeded)
        {
            _stalledSteps = anyNovel ? 0 : _stalledSteps + 1;
            if (_stalledSteps == NudgeAfterStalledSteps)
            {
                Fired(SupervisionTrigger.RepeatCall);
            }
        }
    }

    /// <summary>
    /// Counts writes to one path that the verification verdict never answered (workplan task 91,
    /// <c>FILE_CHURN</c>).
    /// <para>
    /// The one detector in the specification this harness genuinely did not have.
    /// <see cref="PathReadNudge"/> counts a file <em>read</em> over and over, which is a different
    /// failure. A file written four times while the climb keeps landing on the same verdict is a
    /// model editing around a problem rather than at it - and every one of those edits honestly
    /// resets the stall counter, the failure counter and the repeat set, because a change really
    /// was applied. That is the blind spot, and it is the one runs ea9a1f66 and 216360bf exposed
    /// for test outcomes, in the other half of the loop.
    /// </para>
    /// <para>
    /// Cleared when the verdict moves rather than when an edit lands, for exactly that reason.
    /// Counted once per path, on the sentry's own once-per-subject discipline.
    /// </para>
    /// </summary>
    private void ObserveWrites(IReadOnlyList<ToolInvocation> invocations)
    {
        if (!_supervision.DetectFileChurn)
        {
            return;
        }

        foreach (ToolInvocation invocation in invocations)
        {
            if (invocation.Status != ToolCallStatus.Succeeded ||
                !invocation.OutcomeOk ||
                !WriteTools.Contains(invocation.ToolName) ||
                PathOf(invocation) is not { } path)
            {
                continue;
            }

            int writes = _writesPerPath[path] = _writesPerPath.GetValueOrDefault(path) + 1;
            if (writes >= _supervision.FileChurnWrites && _churnedPaths.Add(path))
            {
                Fired(SupervisionTrigger.FileChurn);
            }
        }
    }

    /// <summary>
    /// Counts a run that has spent most of its tokens without the tree ever having verified green
    /// (workplan task 91, <c>BUDGET_BURN</c>).
    /// <para>
    /// <c>RunBudget.IsRunningOutOfSteps</c> is the nearest existing thing and it answers a
    /// different question: it counts steps remaining and knows nothing about whether anything ever
    /// passed. A run at 60% of its tokens with a green climb behind it is working; the same run
    /// with no green climb at all has not yet shown that it can.
    /// </para>
    /// </summary>
    /// <param name="fractionConsumed">Tokens spent as a fraction of the run's ceiling.</param>
    public void ObserveBudget(double fractionConsumed)
    {
        if (!_supervision.DetectBudgetBurn ||
            _budgetBurnFired ||
            _everVerifiedGreen ||
            fractionConsumed < _supervision.BudgetBurnFraction)
        {
            return;
        }

        _budgetBurnFired = true;
        Fired(SupervisionTrigger.BudgetBurn);
    }

    /// <summary>Feeds the outcome of a post-step verification climb.</summary>
    /// <param name="passed">Whether every gating rung that ran passed.</param>
    /// <param name="failedRung">The rung that stopped the climb, when one did.</param>
    /// <param name="noticed">Whether a passing rung had something to say about what it verified.</param>
    /// <param name="tests">
    /// The climb's test rung, when one actually ran tests - <see cref="VerificationReport.TestRun"/>.
    /// </param>
    public void ObserveVerification(bool passed, string? failedRung, bool noticed = false, RungResult? tests = null)
    {
        // The climb's own test result, on the same counter and the same terms as a run_tests
        // call. Since 2026-08-09 the system prompt tells the model not to call run_tests itself
        // and since 2026-08-15 update_todos tells it not even to plan one, so this is now the
        // ordinary door a failing suite arrives through: runs d92c189b (steps 22, 23, 26) and
        // 4bf2eaeb (steps 27, 29, 40, 48) each produced byte-identical failing climbs, and the
        // counter that exists for exactly that shape was watching the tool the harness had just
        // finished talking the model out of using.
        if (tests is { TestTarget: { } target })
        {
            RecordTestOutcome(target, tests.Summary, tests.Passed);
        }

        // The verdict this climb reached, as the churn counter reads it. A file edited three times
        // while this string never moves is a run editing around a problem rather than at it; a
        // verdict that changed means the last edit taught the run something, whatever it was.
        string verdict = string.Concat(passed ? "green:" : "red:", failedRung ?? "-");

        // The first climb of a run is not a verdict that moved - there was nothing for it to move
        // from - and treating it as one would discard the very edit that provoked it. Only a
        // second, different verdict says the last edit taught the run something.
        if (_lastVerdict is not null && !string.Equals(verdict, _lastVerdict, StringComparison.Ordinal))
        {
            _writesPerPath.Clear();
            _churnedPaths.Clear();
        }

        _lastVerdict = verdict;

        _lastVerificationFailed = !passed;
        _lastFailedRung = failedRung;
        if (passed)
        {
            // A tree that went green earns back the right to be challenged if it goes red again.
            _completionChallenged = false;
            _everVerifiedGreen = true;
        }

        // A notice is not cleared by the next green climb - it is cleared by the next climb that
        // has nothing to say. Otherwise the one rung that raised it is outvoted by every rung
        // after it, which is how it came to move nothing in run 4c7de12b.
        _noticeOutstanding = noticed;
    }

    /// <summary>The identical-failure nudge, exactly once per failure signature.</summary>
    public string? FailureNudge() =>
        _failureToNudge is not null
            ? $"That call has now failed the same way {NudgeAfterIdenticalFailures} times, counting attempts " +
              $"on either side of other work: {_failureToNudge}. Repeating it will not work. Change approach - " +
              "read the file again and quote from what it returns, use create_file with overwrite: true to " +
              "replace the whole file, or work on something else."
            : null;

    /// <summary>
    /// Counts verifications answered out of the build cache with nothing applied in between.
    /// <para>
    /// Task 74 made the redundant verification cheap and left the redundancy: the tools say
    /// "unchanged since the last build, so this result was reused" and run <c>46231701</c> spent
    /// steps 18, 22 and 23 asking anyway - four of twenty-six steps re-confirming the one axis
    /// never in doubt, in a run where the axis that <em>was</em> in doubt got nothing.
    /// </para>
    /// <para>
    /// Keyed on the cache flag the observation carries, never on the sentence it prints. The
    /// wording is synthesis and detection must not depend on it - the same rule the failure
    /// counter follows for the same reason.
    /// </para>
    /// </summary>
    private void ObserveCachedVerifications(IReadOnlyList<ToolInvocation> invocations)
    {
        foreach (ToolInvocation invocation in invocations)
        {
            if (invocation.Status != ToolCallStatus.Succeeded ||
                !VerificationTools.Contains(invocation.ToolName))
            {
                continue;
            }

            // A verification that actually ran is work, whatever it found, and it re-arms the
            // counter: the next cached answer is a fresh first repeat, not the third of a streak.
            if (!invocation.ServedFromCache)
            {
                _cachedVerifications = 0;
                continue;
            }

            _cachedVerifications++;
            if (_cachedVerifications >= NudgeAfterCachedVerifications && !_nudgedAboutCachedVerification)
            {
                _nudgedAboutCachedVerification = true;
                _cachedVerificationToNudge = true;
                Fired(SupervisionTrigger.FlatVerify);
            }
        }
    }

    /// <summary>
    /// The redundant-verification nudge, once per stretch. It names what is <em>not</em> verified
    /// rather than what has been re-confirmed, because the run already knows the second and the
    /// first is what it is spending steps instead of answering.
    /// </summary>
    public string? RedundantVerificationNudge()
    {
        if (!_cachedVerificationToNudge)
        {
            return null;
        }

        string open = _noticeOutstanding
            ? "the verification's notice about what your tests actually cover is still unanswered"
            : "what nothing has exercised is still unexercised - the paths your tests do not reach, " +
              "and whether the application runs at all, which launch_app answers";

        return $"That is {_cachedVerifications} verifications in a row answered from cache with nothing changed " +
            "in between, so each one re-confirmed a result you already had. Compiling is not the open question: " +
            $"{open}. Spend the next step there instead.";
    }

    /// <summary>Feeds the test outcomes of one step's own <c>run_tests</c> calls into the tracker.</summary>
    private void ObserveTestOutcomes(IReadOnlyList<ToolInvocation> invocations)
    {
        foreach (ToolInvocation invocation in invocations)
        {
            if (invocation.Status != ToolCallStatus.Succeeded ||
                !string.Equals(invocation.ToolName, "run_tests", StringComparison.Ordinal) ||
                invocation.Summary is not { } summary)
            {
                continue;
            }

            RecordTestOutcome(PathOf(invocation) ?? "(default)", summary, invocation.OutcomeOk);
        }
    }

    /// <summary>
    /// One test result, from whichever organ ran it - the model's own <c>run_tests</c> call, or the
    /// ladder's test rung after an applied change. Both are the same fact about the same suite, so
    /// both are counted here and neither gets a counter of its own.
    /// <para>
    /// Keyed on the target and the <em>first line</em> of the summary, for the reason the failure
    /// counter uses it: the lines under it legitimately vary between identical failures, and
    /// prose that synthesis writes must never be prose that detection keys on. A green result for
    /// the target ends the streak and re-arms the nudge for a later, different fight; a different
    /// failure starts a new one.
    /// </para>
    /// </summary>
    private void RecordTestOutcome(string target, string summary, bool ok)
    {
        if (ok)
        {
            _testOutcomes.Remove(target);
            _nudgedTestOutcomes.Remove(target);
            return;
        }

        int end = summary.IndexOf('\n');
        string line = (end < 0 ? summary : summary[..end]).TrimEnd('\r');

        int count = _testOutcomes.TryGetValue(target, out (string Line, int Count) seen) &&
            string.Equals(seen.Line, line, StringComparison.Ordinal)
            ? seen.Count + 1
            : 1;
        _testOutcomes[target] = (line, count);

        if (count == NudgeAfterRepeatedTestFailures && _nudgedTestOutcomes.Add(target))
        {
            _testFailureToNudge = line;

            // The same trigger as a stretch of cached verifications, because it is the same
            // condition: verification that keeps producing the answer the run already had.
            Fired(SupervisionTrigger.FlatVerify);
        }
    }

    /// <summary>
    /// The repeated failing-test nudge, exactly once per streak. It names the suite rather than
    /// the caller, because the result it is about now usually arrives from the ladder's own climb
    /// and a sentence that said <c>run_tests</c> would be describing a call the model never made.
    /// </summary>
    public string? TestFailureNudge() =>
        _testFailureToNudge is not null
            ? $"The tests have returned the same failing result {NudgeAfterRepeatedTestFailures} times in a " +
              $"row despite your edits in between: {_testFailureToNudge} Your changes are not reaching the " +
              "failure. Read the failing test and the code it exercises before editing again, rewrite the " +
              "file whole with create_file overwrite: true, or delete the failing approach and solve it " +
              "another way."
            : null;

    /// <summary>The same-path read nudge, exactly once per worn path.</summary>
    public string? PathReadNudge() =>
        _pathReadToNudge is not null
            ? $"You have now read {_pathReadToNudge} {NudgeAfterSamePathReads} times without changing " +
              "anything. The file has not changed between reads, so the answers cannot differ. Read " +
              "the exact region you need in one call (startLine and maxLines, or outline: true for " +
              "a C# file's shape), or act on what you already know - for a file this size, " +
              "create_file with overwrite: true and the full corrected content is often the shortest path."
            : null;

    /// <summary>The stall nudge, once per stretch of no-progress.</summary>
    public string? StallNudge()
    {
        if (_nudgedAboutStall || _stalledSteps < NudgeAfterStalledSteps)
        {
            return null;
        }

        _nudgedAboutStall = true;
        return $"For the last {_stalledSteps} steps, every call you made repeated an earlier call verbatim and " +
            $"received the identical answer (latest: {_lastRepeatedCall}). Asking again cannot add information - " +
            "the answer will not change until you change the workspace. Act on what you already know and take a " +
            "concrete step toward the goal, inside a writable root.";
    }

    /// <summary>
    /// Whether the run should stop for lack of progress, and how to describe it. Null while the
    /// run is still moving or the limits are switched off.
    /// </summary>
    public (AgentStopReason Reason, string Error)? StopVerdict(AgentOptions limits)
    {
        if (limits.MaxIdenticalToolFailures > 0 && _failureCounts.Count > 0)
        {
            KeyValuePair<string, int> worst = _failureCounts.MaxBy(pair => pair.Value);
            if (worst.Value >= limits.MaxIdenticalToolFailures)
            {
                return (AgentStopReason.RepeatedToolFailure,
                    $"The same call failed {worst.Value} times with no change applied in between: {worst.Key}");
            }
        }

        if (limits.MaxStalledSteps > 0 && _stalledSteps >= limits.MaxStalledSteps)
        {
            return (AgentStopReason.Stalled,
                $"The run stalled: for {_stalledSteps} consecutive steps every call repeated an earlier one " +
                $"with the identical answer (latest: {_lastRepeatedCall}).");
        }

        return null;
    }

    /// <summary>
    /// The push-back when the model stops talking over a red tree - returned once; a second
    /// attempt to stop is allowed through and <see cref="CompletionCaveat"/> records it.
    /// </summary>
    public string? ChallengeCompletion()
    {
        if (!_lastVerificationFailed || _completionChallenged)
        {
            return null;
        }

        _completionChallenged = true;
        return $"Do not stop yet: the last automatic verification FAILED at {_lastFailedRung ?? "an early rung"}, " +
            "so the tree does not verify. Fix the reported problems and confirm with a build, or state " +
            "explicitly what is still broken and why it cannot be fixed in this run.";
    }

    /// <summary>What the run record should say when a completion goes through over a red tree.</summary>
    public string? CompletionCaveat() =>
        _lastVerificationFailed
            ? $"Completed while the last verification was still failing at {_lastFailedRung ?? "an early rung"}."
            : null;

    /// <summary>
    /// The push-back when the model stops over a green suite that verified the wrong thing -
    /// returned once, on the same terms as <see cref="ChallengeCompletion"/>.
    /// <para>
    /// Deliberately not a gate. This repository has paid twice for gates that would not concede
    /// (<c>5c071f37</c>, <c>a408b61b</c>), and a suite notice is weaker evidence than a red tree:
    /// it says the tests may be testing the wrong thing, which the model is entitled to disagree
    /// with. One sentence it has to answer, then the run finishes either way and the record says
    /// what happened.
    /// </para>
    /// </summary>
    public string? ChallengeNotice()
    {
        if (!_noticeOutstanding || _noticeChallenged || _lastVerificationFailed)
        {
            return null;
        }

        _noticeChallenged = true;
        return "Before you stop: the last test run passed but the verification raised a notice about " +
            "what it actually covered - re-read it above. Either address it, or say in your summary " +
            "why the suite is adequate as it stands.";
    }

    /// <summary>What the run record should say when a completion goes through over a live notice.</summary>
    public string? NoticeCaveat() =>
        _noticeOutstanding ? "Completed over an unanswered test-suite notice." : null;

    /// <summary>
    /// A failure as the counter sees it: the tool and the first line of its error. The first
    /// line only, because that is the stable core - the later lines legitimately vary between
    /// identical failures (the verification refusal appends its strike countdown, and a
    /// diagnostics total can wobble while the refusal stays the same refusal), and keying on
    /// them made every repeat look novel.
    /// </summary>
    private static string? FailureKey(ToolInvocation invocation)
    {
        // A soft failure has no ErrorMessage - the summary is its account of the refusal, and
        // its first line ("dotnet add_reference failed with exit 1.") is stable the same way.
        string? message = invocation.ErrorMessage
            ?? (!invocation.OutcomeOk ? invocation.Summary : null);
        if (message is null)
        {
            return null;
        }

        int end = message.IndexOf('\n');
        return $"{invocation.ToolName}: {(end < 0 ? message : message[..end]).TrimEnd('\r')}";
    }

    /// <summary>The 'path' argument as a string, when the call carried one.</summary>
    private static string? PathOf(ToolInvocation invocation) =>
        invocation.Arguments is { } arguments &&
        arguments.TryGetValue("path", out object? value)
            ? value?.ToString()
            : null;

    /// <summary>
    /// A call as the repeat tracker sees it: tool, arguments and answer, all of it. The answer
    /// is part of the identity on purpose - the same question against a changed workspace gets
    /// a different summary and reads as novel.
    /// </summary>
    private static string DescribeCall(ToolInvocation invocation)
    {
        string arguments = invocation.Arguments is null
            ? string.Empty
            : string.Join(", ", invocation.Arguments
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={pair.Value}"));

        return $"{invocation.ToolName}({arguments}) => {invocation.Summary ?? invocation.ErrorMessage ?? "(no summary)"}";
    }
}
