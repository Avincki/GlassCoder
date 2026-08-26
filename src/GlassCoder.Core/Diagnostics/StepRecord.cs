using GlassCoder.Tools.Planning;

namespace GlassCoder.Core.Diagnostics;

/// <summary>
/// One message as it was sent to, or received from, the model.
/// </summary>
/// <param name="Role">Chat role: system, user, assistant or tool.</param>
/// <param name="Text">Message text, after redaction and truncation.</param>
/// <param name="ToolCallNames">Names of any tool calls carried by the message.</param>
public sealed record TranscriptMessage(string Role, string? Text, IReadOnlyList<string>? ToolCallNames = null);

/// <summary>
/// Marks a field the model was actually shown, which no retelling of the run may silently drop.
/// <para>
/// This exists because dropping one has now happened four times, each time in a different renderer
/// and each time discovered by a reviewer reasoning from the half it was given. The verdict word
/// was unified on <c>VerificationVerdict.Describe</c> with a source scan; that scan works because
/// the mistake had a syntactic shape, and the next one will not. So the fields declare themselves
/// instead, and <c>RetrospectiveDigestTests</c> fails the build when a marked field populated on a
/// step cannot be found in the digest of that step.
/// </para>
/// <para>
/// <see cref="ToolCallRecord.Result"/> was left unmarked at first, on the argument that a raw
/// payload is the one thing a digest is right to leave out. Run <c>dbaa0580</c> answered that: its
/// process reviewer concluded a build step "returned strictly less information" than the one before
/// it and built an argument on that, while the model had been handed the MSB1011 diagnostics in the
/// payload all along. So it is marked, and rendered where it decides something - on a call whose
/// outcome failed, capped like every other line. The condition is the exception that proves the
/// rule: a field may be conditionally rendered, never silently dropped, and the condition has to be
/// written down where the next reader will find it.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ModelFacingAttribute : Attribute;

/// <summary>One tool call within a step, with everything needed to explain what happened.</summary>
/// <param name="CallId">Correlation id the model issued.</param>
/// <param name="Name">Tool name as called.</param>
/// <param name="Arguments">Arguments as supplied by the model.</param>
/// <param name="Status">Registry status: succeeded, failed, unknown_tool, invalid_arguments, faulted.</param>
/// <param name="Parsed">Whether the call parsed and executed - the numerator of tool-call validity.</param>
/// <param name="DurationMs">Wall-clock spent inside the tool.</param>
/// <param name="Result">The observation returned to the model, after redaction and truncation.</param>
/// <param name="Error">Failure detail, when there is one.</param>
/// <param name="Summary">
/// The observation's own one-line account of what happened.
/// <para>
/// Carried separately from <paramref name="Result"/> rather than read back out of it, for two
/// reasons. It survives content redaction, which blanks the result entirely. And it is what the
/// console line needs to stop being ambiguous: <c>Status</c> says whether the <em>call</em> ran,
/// so a build that compiled nothing still logged as <c>build:Succeeded</c> - true of the call,
/// and read by every human as a claim about the build.
/// </para>
/// </param>
/// <param name="Hint">
/// The next step the tool said would make the call succeed, when it refused with one.
/// <para>
/// Carried because it is the most actionable sentence the harness ever writes and it was reaching
/// the model and stopping there. Step 2 of run <c>dd11ef7c</c> was refused with a filename, a tool
/// name and an ordering; both reviewers of that run worked from a digest that had none of it, and
/// argued about the wording of a message they had been shown half of.
/// </para>
/// </param>
public sealed record ToolCallRecord(
    string CallId,
    string Name,
    IReadOnlyDictionary<string, object?>? Arguments,
    string Status,
    bool Parsed,
    double DurationMs,
    [property: ModelFacing] string? Result,
    [property: ModelFacing] string? Error,
    [property: ModelFacing] string? Summary = null,
    [property: ModelFacing] string? Hint = null)
{
    /// <summary>
    /// Whether the operation the tool relayed achieved its purpose, as distinct from whether the
    /// call ran. A failed build is a successful call.
    /// <para>
    /// Carried onto the record because it is what decides whether the payload is worth rendering:
    /// the interesting case for a reader is the call that did not do what it set out to do.
    /// </para>
    /// </summary>
    public bool OutcomeOk { get; init; } = true;

    /// <summary>
    /// Whether this answer came from a cache rather than from doing the work again.
    /// <para>
    /// Carried onto the record because the run ledger counts it, and a reused answer is shaped
    /// exactly like a fresh one: run 60f02f2c's step 2 was handed "All 34 tests passed (unchanged
    /// since the last run, so this result was reused)", counted it as the second of three trials,
    /// and reported three. The flag was in the harness at that moment and reached exactly one
    /// reader, the progress sentry's streak counter.
    /// </para>
    /// </summary>
    public bool ServedFromCache { get; init; }
}

/// <summary>
/// The critique panel's verdict on a step, vote by vote.
/// <para>
/// The tally alone hid the interesting half: run 05e1bedb's completion was accepted 2/3, and
/// the dissenting critic's reason - the one sentence a human would actually want to read - was
/// discarded with the votes. The panel's opinion is only reconstructable if every verdict is
/// carried, the minority and the unreachable included, exactly as the post-run
/// <see cref="ReviewRecord"/> already does.
/// </para>
/// </summary>
/// <param name="CriticRole">The role that judged, so the transcript records which oracle spoke.</param>
/// <param name="Refuted">Whether the panel refuted the work.</param>
/// <param name="Inconclusive">Whether too little of the panel voted to conclude anything.</param>
/// <param name="RefutingVotes">How many critics refuted.</param>
/// <param name="RespondingVotes">How many critics actually judged.</param>
/// <param name="UnavailableVotes">How many critics could not be reached.</param>
/// <param name="Votes">Every verdict, including the minority and the critics that never arrived.</param>
public sealed record StepCritiqueRecord(
    string CriticRole,
    bool Refuted,
    bool Inconclusive,
    int RefutingVotes,
    int RespondingVotes,
    int UnavailableVotes,
    IReadOnlyList<ReviewVoteRecord> Votes)
{
    /// <summary>
    /// Whether this panel judged the same evidence a previous panel had already refuted
    /// (workplan task 72).
    /// <para>
    /// Recorded rather than acted on. Between steps 22 and 27 of run <c>d5edbc59</c> the evidence
    /// set did not change - same rungs, same summaries, no runtime anything - two XAML attributes
    /// moved, and two of three critics flipped from refute to accept. Whether that is a panel
    /// being reasonable or a panel being talked round is a question about many runs, not one, and
    /// it cannot be asked at all unless the fact is greppable.
    /// </para>
    /// </summary>
    public bool EvidenceUnchanged { get; init; }

    /// <summary>The alias the critic role addressed.</summary>
    public string? CriticModelId { get; init; }

    /// <summary>The weights behind that alias, when the server named them.</summary>
    public string? CriticCheckpoint { get; init; }
}

/// <summary>What one automatic verification climb concluded (workplan task 36).</summary>
/// <param name="Passed">Whether every gating rung that ran passed.</param>
/// <param name="HighestRungReached">The last rung that ran.</param>
/// <param name="FailedRung">The rung that stopped the climb, when one did.</param>
/// <param name="DurationMs">Wall-clock for the whole climb.</param>
/// <param name="Summary">What the model was told.</param>
/// <param name="CritiqueCostUsd">What rung 6 spent, at the critic role's own prices.</param>
public sealed record StepVerificationRecord(
    bool Passed,
    string HighestRungReached,
    string? FailedRung,
    double DurationMs,
    string Summary,
    decimal CritiqueCostUsd)
{
    /// <summary>The panel's full verdict, when the critique spoke on this step. Null otherwise.</summary>
    public StepCritiqueRecord? Critique { get; init; }

    /// <summary>
    /// Whether a rung ran and verified nothing, and whether one had something to say about what
    /// it did verify. Persisted rather than derived, so a run can be grepped for the pattern
    /// instead of reconstructed from summary prose.
    /// </summary>
    public bool Unverified { get; init; }

    /// <inheritdoc cref="Unverified" />
    public bool Noticed { get; init; }

    /// <summary>
    /// Whether this climb actually ran a suite, and whether that suite's result was the previous
    /// execution's repeated rather than a fresh one.
    /// <para>
    /// Here because the ladder is the door most test runs arrive through - the prompt tells the
    /// model not to call <c>run_tests</c> itself - so a ledger that counted only tool calls would
    /// report zero executions for a run whose tests ran eleven times. Counted from both doors, on
    /// the precedent of <c>RunProgressSentry</c>'s test-outcome rule.
    /// </para>
    /// </summary>
    public bool RanTests { get; init; }

    /// <inheritdoc cref="RanTests" />
    public bool TestsReused { get; init; }
}

/// <summary>
/// What the supervision barrier did at one step's tool boundary (workplan task 95).
/// <para>
/// Recorded inside the step it judged rather than as a step of its own, which is the shape
/// <see cref="StepCritiqueRecord"/> already uses for the same reason: a panel and a supervisor are
/// both actors that call no tool, and inventing a step for them would put a row in the transcript
/// that the loop never took.
/// </para>
/// <para>
/// Both predicate states are here because they are what makes "was that intervention justified" a
/// question with an answer rather than a judgement call - and because the interventions that
/// release for nothing, on revalidation, are the ones the design is built around.
/// </para>
/// </summary>
/// <param name="TriggerId">The condition that armed the barrier - see <c>SupervisionTrigger</c>.</param>
/// <param name="Release">Why the worker was let go - see <c>SupervisionRelease</c>.</param>
/// <param name="WaitedMs">How long the worker was actually held.</param>
/// <param name="Before">What held when the barrier armed, before the tool ran.</param>
/// <param name="After">What held once the tool's result was in the ledger.</param>
public sealed record StepSupervisionRecord(
    string TriggerId,
    string Release,
    double WaitedMs,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After)
{
    /// <summary>The verdict word, when anything was asked and answered.</summary>
    public string? Verdict { get; init; }

    /// <summary>The one sentence it gave, which is advice rather than the mechanism.</summary>
    [ModelFacing]
    public string? Reason { get; init; }

    /// <summary>What it wrote into the pinned block, which is the durable half.</summary>
    public IReadOnlyList<string>? Forbid { get; init; }

    /// <summary>
    /// The model the server said answered - the checkpoint where it names one. An alias is
    /// indirection, and a repointed alias silently changes what every supervised/unsupervised
    /// comparison means.
    /// </summary>
    public string? Model { get; init; }
}

/// <summary>
/// The per-step log schema (CLAUDE.md §9, workplan task 5).
/// <para>
/// This is the contract that makes a run reconstructable as a transcript from the logs alone.
/// One of these is written per loop iteration, as a single JSONL record, and the transcript
/// view, the metrics harness and the ablation runner all read this and nothing else.
/// </para>
/// </summary>
public sealed record StepRecord
{
    /// <summary>Identifies the run this step belongs to.</summary>
    public required string RunId { get; init; }

    /// <summary>Identifies the task being attempted, for cross-run comparison.</summary>
    public required string TaskId { get; init; }

    /// <summary>0-based index of this step within the run.</summary>
    public required int StepIndex { get; init; }

    /// <summary>Served role that produced the response.</summary>
    public required string Role { get; init; }

    /// <summary>Model id the server reported, when it reports one. Usually the alias.</summary>
    public string? ModelId { get; init; }

    /// <summary>
    /// The checkpoint behind the alias, when the server names one.
    /// <para>
    /// Separate from <see cref="ModelId"/> because they answer different questions and an
    /// OpenAI-compatible server gives the same string for both: it echoes back the alias it was
    /// asked for. A run on <c>worker</c> therefore recorded that <c>worker</c> produced it, which
    /// is true and says nothing - and it is precisely what a retrospective comparing two
    /// checkpoints needs to tell apart.
    /// </para>
    /// </summary>
    public string? ModelCheckpoint { get; init; }

    /// <summary>When the step started.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>The full prompt as sent for this step.</summary>
    public required IReadOnlyList<TranscriptMessage> Prompt { get; init; }

    /// <summary>The model's text response, if any.</summary>
    public string? ResponseText { get; init; }

    /// <summary>
    /// The model's reasoning for this step, when the server returned it; capped, with the head
    /// and the tail kept when it was longer.
    /// <para>
    /// Separate from <see cref="ResponseText"/> because a reasoning model's visible answer can be
    /// empty while its thinking is four thousand tokens long - run b1b9763c - and a record that
    /// held only the text said nothing about what the step spent its time on. The tail is kept
    /// because what the model was doing when the ceiling cut it off is the part worth reading.
    /// </para>
    /// </summary>
    public string? ResponseReasoning { get; init; }

    /// <summary>Every tool call issued in this step, in order.</summary>
    public required IReadOnlyList<ToolCallRecord> ToolCalls { get; init; }

    /// <summary>Request properties attached by constrained decoding, so an arm is auditable.</summary>
    public IReadOnlyDictionary<string, object?>? RequestProperties { get; init; }

    /// <summary>Prompt tokens reported for this call.</summary>
    public long? InputTokens { get; init; }

    /// <summary>Completion tokens reported for this call.</summary>
    public long? OutputTokens { get; init; }

    /// <summary>Total tokens reported for this call.</summary>
    public long? TotalTokens { get; init; }

    /// <summary>Wall-clock spent in the model call.</summary>
    public required double ModelLatencyMs { get; init; }

    /// <summary>Wall-clock for the whole step, including tool execution.</summary>
    public required double StepLatencyMs { get; init; }

    /// <summary>Finish reason the server reported.</summary>
    public string? FinishReason { get; init; }

    /// <summary>
    /// The reasoning level the role was asked at for this step, by name - Off, Low, Medium, High,
    /// ServerDefault - and, in <see cref="ReasoningRequest"/>, the words it was said in on the
    /// wire (HISTORY 2026-08-23). On the step rather than in configuration, for the reason the
    /// checkpoint is: configuration says what a role is set to now, the step says what it was
    /// asked then, and a retrospective comparing two runs needs then.
    /// </summary>
    public string? ReasoningLevel { get; init; }

    /// <summary>
    /// How the level was said on the wire - <c>chat_template_kwargs={"enable_thinking": false}</c>,
    /// <c>reasoning_effort="xhigh"</c> - or null when nothing was said about it.
    /// </summary>
    public string? ReasoningRequest { get; init; }

    /// <summary>Estimated size of the window that was sent, for context-budget analysis.</summary>
    public int? EstimatedContextTokens { get; init; }

    /// <summary>Whether older turns were compacted before this step was sent.</summary>
    public bool ContextCompacted { get; init; }

    /// <summary>What the loop did next: continued, completed, or the limit that stopped it.</summary>
    public required string Outcome { get; init; }

    /// <summary>
    /// What automatic verification concluded about this step's changes, when the step applied
    /// any (workplan task 36). Null when nothing was verified.
    /// </summary>
    public StepVerificationRecord? Verification { get; init; }

    /// <summary>
    /// What the supervision barrier did at this step's tool boundary (workplan task 95). Null on
    /// every step of an unsupervised run, and on every step of a supervised one where no condition
    /// held.
    /// </summary>
    public StepSupervisionRecord? Supervision { get; init; }

    /// <summary>Error detail when the step failed.</summary>
    public string? Error { get; init; }

    /// <summary>
    /// The agent's plan as it stood at this step. Recording it per step is what makes an
    /// abandoned plan visible afterwards (workplan task 24).
    /// </summary>
    public IReadOnlyList<TodoItem>? Todos { get; init; }
}
