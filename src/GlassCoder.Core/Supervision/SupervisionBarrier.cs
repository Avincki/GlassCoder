using Microsoft.Extensions.Logging;

namespace GlassCoder.Core.Supervision;

/// <summary>Why the worker was let go again (workplan task 92).</summary>
public enum SupervisionRelease
{
    /// <summary>The condition that armed the barrier was gone by the time the tool finished.</summary>
    ClearedOnRevalidation,

    /// <summary>The in-flight tool outlasted what the barrier could describe. Nothing was asked.</summary>
    ArmingDeadline,

    /// <summary>Nothing is configured to deliberate. The barrier is machinery, not a supervisor.</summary>
    NoSupervisor,

    /// <summary>This run has already been interrupted as often as it may be.</summary>
    InterventionCap,

    /// <summary>The deliberation did not return inside its budget.</summary>
    BarrierTimeout,

    /// <summary>The run ended while the barrier was still held.</summary>
    RunCompleted,

    /// <summary>Something was asked and answered nothing usable.</summary>
    NothingToSay,

    /// <summary>Something was asked, and answered.</summary>
    Deliberated,
}

/// <summary>
/// One arm-and-release, as the record keeps it (workplan task 92).
/// </summary>
/// <param name="TriggerId">What armed the barrier.</param>
/// <param name="Step">The step whose tool boundary this was.</param>
/// <param name="Release">Why the worker was let go.</param>
/// <param name="WaitedMs">How long the worker was actually held.</param>
/// <param name="Before">The conditions that held when the barrier armed, before the tool ran.</param>
/// <param name="After">The conditions that held once the tool's result was in the ledger.</param>
/// <param name="Verdict">What the deliberation said, when there was one.</param>
public sealed record SupervisionOutcome(
    string TriggerId,
    int Step,
    SupervisionRelease Release,
    double WaitedMs,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After,
    SupervisorVerdict? Verdict = null)
{
    /// <summary>Whether anything was actually asked of a model.</summary>
    public bool Deliberated => Release is SupervisionRelease.Deliberated or SupervisionRelease.NothingToSay;
}

/// <summary>
/// The pause at the tool boundary (workplan task 92,
/// <c>docs/NewFeatures/glasscoder-supervisor-spec.md</c> §2 and §5).
/// <para>
/// Built and measured with nothing behind it, deliberately. The first time a deliberation is slow,
/// the thing being debugged should be the deliberation and not the machinery around it - and a
/// barrier that can stall the worker indefinitely is worse than no barrier at all, so every path
/// out of this class terminates.
/// </para>
/// <para>
/// <strong>Armed before the tool, revalidated after it, and that ordering is the design.</strong>
/// The naive sequence deliberates first and then checks whether the tool changed anything, which
/// spends a model call speculatively and holds the worker while a second one runs. Here the
/// deterministic predicate runs twice - <c>RunProgressSentry.LiveTriggers</c>, zero tokens,
/// sub-millisecond - and the second evaluation frequently clears the condition on its own: a step
/// that applied a change resets the failure counts, the repeat set and the read counts, which is
/// precisely the case where a model would have been asked about a problem the tool had just
/// solved. Both states are recorded, which is what turns "was that intervention justified" into a
/// question with an answer rather than a judgement call.
/// </para>
/// <para>
/// <strong>Never mid-tool.</strong> A tool is interrupted by nothing. The worker finishes its
/// in-flight execution, writes the result into the ledger, and only then arrives here.
/// </para>
/// </summary>
public sealed class SupervisionBarrier
{
    private readonly SupervisionOptions _options;
    private readonly ISupervisor? _supervisor;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SupervisionPresence? _presence;

    private string? _armedTrigger;
    private DateTimeOffset _armedAt;
    private int _interventions;

    /// <summary>Creates a barrier for one run.</summary>
    /// <param name="options">Deadlines and caps.</param>
    /// <param name="supervisor">What deliberates, when anything does. Null is the ordinary case.</param>
    /// <param name="time">Clock, so the deadlines are testable without waiting for them.</param>
    /// <param name="logger">Where every arm-and-release is recorded.</param>
    /// <param name="presence">What puts the pause on screen, when anything does.</param>
    public SupervisionBarrier(
        SupervisionOptions? options = null,
        ISupervisor? supervisor = null,
        TimeProvider? time = null,
        ILogger? logger = null,
        SupervisionPresence? presence = null)
    {
        _options = options ?? new SupervisionOptions();
        _supervisor = supervisor;
        _time = time ?? TimeProvider.System;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        _presence = presence;
        Enabled = _options.Enabled;
    }

    /// <summary>
    /// Whether this barrier arms at all. Two switches reach it and they mean different things:
    /// <c>GlassCoder:Supervision:Enabled</c> supervises every run - a configuration lever, hashed
    /// into the provenance stamp, which is what an ablation arm needs - and
    /// <c>AgentRunRequest.Supervised</c> supervises one, which is what the operator's checkbox is.
    /// Defaults to the configured value; the loop sets it once at the top of a run.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>Whether a condition is currently waiting to be revalidated at the next boundary.</summary>
    public bool IsArmed => _armedTrigger is not null;

    /// <summary>Every arm-and-release this run has made, in order.</summary>
    public IReadOnlyList<SupervisionOutcome> Outcomes => _outcomes;

    private readonly List<SupervisionOutcome> _outcomes = [];

    /// <summary>
    /// Arms on the first live condition, before the step's tools are dispatched. Does nothing when
    /// nothing holds, and nothing when the barrier is already armed - one pause per boundary.
    /// </summary>
    /// <param name="live">What <c>RunProgressSentry.LiveTriggers</c> says holds right now.</param>
    public void Arm(IReadOnlyList<string> live)
    {
        ArgumentNullException.ThrowIfNull(live);

        if (_armedTrigger is not null || live.Count == 0 || !Enabled)
        {
            return;
        }

        // The first in the sentry's own fixed order that is not still in its refractory period,
        // never the "worst": two runs given the same ledger must arm on the same condition, or a
        // replayed run is not the run it replays.
        //
        // Detectors run against history and history changes slowly, so a condition true at step 12
        // is very likely still true at 13, 14 and 15. Without the cooldown that is an intervention
        // storm: every step injects, the budget goes on supervision, and the worker's context
        // fills with text about the work instead of the work.
        foreach (string trigger in live)
        {
            if (_cooldowns.TryGetValue(trigger, out int until) && _steps < until)
            {
                continue;
            }

            _armedTrigger = trigger;
            _armedAt = _time.GetUtcNow();
            _armedBefore = live;
            return;
        }
    }

    /// <summary>
    /// One step has passed. Drives the per-condition refractory period, which is counted in steps
    /// rather than in time because a step is what the worker experiences.
    /// </summary>
    public void CountStep() => _steps++;

    private readonly Dictionary<string, int> _cooldowns = new(StringComparer.Ordinal);
    private int _steps;

    private IReadOnlyList<string> _armedBefore = [];

    /// <summary>
    /// The worker arrives at the boundary with its tool result written. Releases, always - the
    /// question is only which way and how much it cost.
    /// </summary>
    /// <param name="live">What holds now that the tool's result is in the ledger.</param>
    /// <param name="step">The step whose boundary this is.</param>
    /// <param name="request">What a deliberation would be asked, built only if one happens.</param>
    /// <param name="toolAllowance">
    /// How long the in-flight tool was entitled to take. The arming deadline is this plus the
    /// barrier's own budget, rather than a constant: a five-minute constant expires on legitimate
    /// work, since <c>launch_app</c> allows two minutes by its own cap and a cold build over a
    /// solution can exceed either.
    /// </param>
    /// <param name="cancellationToken">The run's token. Cancellation releases rather than throwing.</param>
    public async Task<SupervisionOutcome?> ArriveAsync(
        IReadOnlyList<string> live,
        int step,
        Func<SupervisorRequest>? request = null,
        TimeSpan? toolAllowance = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(live);

        if (_armedTrigger is not { } trigger)
        {
            return null;
        }

        IReadOnlyList<string> before = _armedBefore;
        _armedTrigger = null;
        _armedBefore = [];

        TimeSpan waited = _time.GetUtcNow() - _armedAt;

        // Free, and the reason the model call moved behind it. The tool that just ran is the most
        // likely thing in the world to have answered the condition that armed this.
        if (!live.Contains(trigger, StringComparer.Ordinal))
        {
            return Record(trigger, step, SupervisionRelease.ClearedOnRevalidation, waited, before, live);
        }

        TimeSpan allowance = (toolAllowance ?? TimeSpan.FromMilliseconds(_options.ArmingDeadlineMs)) +
                             TimeSpan.FromMilliseconds(_options.BarrierTimeoutMs);
        if (waited > allowance)
        {
            // A stale armed barrier must not fire against a ledger it no longer describes.
            return Record(trigger, step, SupervisionRelease.ArmingDeadline, waited, before, live);
        }

        if (_supervisor is not { Enabled: true } supervisor || request is null)
        {
            return Record(trigger, step, SupervisionRelease.NoSupervisor, waited, before, live);
        }

        if (_options.MaxInterventionsPerRun > 0 && _interventions >= _options.MaxInterventionsPerRun)
        {
            // Loudly, once, and then never again this run: a cap that keeps detecting in silence is
            // a cap nobody can tell from a detector that stopped working.
            if (_interventions == _options.MaxInterventionsPerRun)
            {
                _interventions++;
                _logger.LogInformation(
                    "Supervision reached its cap of {Cap} interventions in this run and has stopped supervising",
                    _options.MaxInterventionsPerRun);
            }

            return Record(trigger, step, SupervisionRelease.InterventionCap, waited, before, live);
        }

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(_options.BarrierTimeoutMs));

        // On screen for as long as the worker is actually held (workplan task 95), and released on
        // every path out of here including the ones that throw.
        using IDisposable? shown = _presence?.Hold(trigger);

        try
        {
            SupervisorVerdict? verdict =
                await supervisor.DeliberateAsync(request(), deadline.Token).ConfigureAwait(false);

            _interventions++;
            waited = _time.GetUtcNow() - _armedAt;

            // Quiet on this condition for a while, whatever it said: a supervisor asked the same
            // question three steps running answers it three times, and the third answer is not
            // worth a third of the run's supervision budget.
            if (_options.PerTriggerCooldownSteps > 0)
            {
                _cooldowns[trigger] = _steps + _options.PerTriggerCooldownSteps;
            }

            return verdict is null
                ? Record(trigger, step, SupervisionRelease.NothingToSay, waited, before, live)
                : Record(trigger, step, SupervisionRelease.Deliberated, waited, before, live, verdict);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The worker succeeded, or the operator cancelled, while this was thinking.
            return Record(trigger, step, SupervisionRelease.RunCompleted, waited, before, live);
        }
        catch (OperationCanceledException)
        {
            return Record(trigger, step, SupervisionRelease.BarrierTimeout, waited, before, live);
        }
        catch (Exception ex)
        {
            // A supervisor that throws is a supervisor that is not there. Nothing it can do may
            // reach the loop as an exception.
            _logger.LogWarning(ex, "The supervisor failed while deliberating on {Trigger}", trigger);
            return Record(trigger, step, SupervisionRelease.NothingToSay, waited, before, live);
        }
    }

    private SupervisionOutcome Record(
        string trigger,
        int step,
        SupervisionRelease release,
        TimeSpan waited,
        IReadOnlyList<string> before,
        IReadOnlyList<string> after,
        SupervisorVerdict? verdict = null)
    {
        SupervisionOutcome outcome =
            new(trigger, step, release, waited.TotalMilliseconds, before, [.. after], verdict);
        _outcomes.Add(outcome);

        _logger.LogInformation(
            "Supervision barrier at step {Step}: armed on {Trigger}, released as {Release} after {Waited:F0} ms " +
            "(before: {Before}; after: {After})",
            step, trigger, release, outcome.WaitedMs,
            before.Count == 0 ? "-" : string.Join(",", before),
            after.Count == 0 ? "-" : string.Join(",", after));

        return outcome;
    }
}
