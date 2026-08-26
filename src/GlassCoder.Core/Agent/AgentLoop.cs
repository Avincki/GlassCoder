using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using GlassCoder.Core.Context;
using GlassCoder.Core.Supervision;
using GlassCoder.Core.Diagnostics;
using GlassCoder.Core.Metrics;
using GlassCoder.Core.Provenance;
using GlassCoder.Core.Verification;
using GlassCoder.Models;
using GlassCoder.Models.Configuration;
using GlassCoder.Tools.Build;
using GlassCoder.Tools.Changes;
using GlassCoder.Tools.Guardrails;
using GlassCoder.Tools.Planning;
using GlassCoder.Tools.Registry;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GlassCoder.Core.Agent;

/// <summary>
/// The controller loop: Observe → Think → Act → Result, repeated until the goal is met or a
/// limit trips (CLAUDE.md §3.1, workplan task 10).
/// <para>
/// <b>The loop is the agent.</b> It is deliberately small and deliberately hand-written. A
/// framework auto-invoker (<c>UseFunctionInvocation()</c>) would run this same cycle out of
/// reach: not interruptible, not budgetable, not loggable at the granularity the transcript
/// needs. Intelligence belongs in the tools and the verifier, not here.
/// </para>
/// </summary>
public sealed class AgentLoop : IAgentLoop
{
    private readonly IChatClientFactory _clients;
    private readonly IServedModelIdentity? _identity;
    private readonly IToolRegistry _tools;
    private readonly IStepLogger _stepLogger;
    private readonly IContextAssembler _context;
    private readonly IMetricsRecorder _metrics;
    private readonly ITodoList _todos;
    private readonly IProvenanceStamper? _provenance;
    private readonly IVerificationLadder? _verifier;
    private readonly IChangeLog? _changes;
    private readonly ICriticPanel? _critics;
    private readonly VerificationLadderOptions _verification;
    private readonly AgentOptions _defaults;
    private readonly TimeProvider _time;
    private readonly ILogger<AgentLoop> _logger;
    private readonly ILimitExtensionGate? _limitGate;
    private readonly RuntimeEvidence? _runtime;
    private readonly AbandonedIntents? _intents;
    private readonly AdvisoryNotices? _notices;
    private readonly WorkspaceOptions? _workspace;
    private readonly GlassCoder.Tools.Retrieval.IRetrievalPolicy? _retrieval;
    private readonly SupervisionOptions _supervision;
    private readonly ISupervisor? _supervisor;
    private readonly SupervisionPresence? _presence;

    /// <summary>Creates the loop.</summary>
    public AgentLoop(
        IChatClientFactory clients,
        IToolRegistry tools,
        IStepLogger stepLogger,
        IContextAssembler context,
        IMetricsRecorder metrics,
        IOptions<AgentOptions> options,
        ITodoList? todos = null,
        IProvenanceStamper? provenance = null,
        TimeProvider? timeProvider = null,
        ILogger<AgentLoop>? logger = null,
        IVerificationLadder? verifier = null,
        IChangeLog? changes = null,
        IOptions<VerificationLadderOptions>? verificationOptions = null,
        ICriticPanel? critics = null,
        ILimitExtensionGate? limitGate = null,
        RuntimeEvidence? runtime = null,
        AbandonedIntents? intents = null,
        AdvisoryNotices? notices = null,
        IOptions<WorkspaceOptions>? workspace = null,
        GlassCoder.Tools.Retrieval.IRetrievalPolicy? retrieval = null,
        IServedModelIdentity? identity = null,
        IOptions<SupervisionOptions>? supervision = null,
        ISupervisor? supervisor = null,
        SupervisionPresence? presence = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        _clients = clients;
        _identity = identity;
        _tools = tools;
        _stepLogger = stepLogger;
        _context = context;
        _metrics = metrics;
        _todos = todos ?? new TodoList();
        _provenance = provenance;
        _verifier = verifier;
        _changes = changes;
        _critics = critics;
        _verification = verificationOptions?.Value ?? new VerificationLadderOptions();
        _defaults = options.Value;
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentLoop>.Instance;
        _limitGate = limitGate;
        _runtime = runtime;
        _intents = intents;
        _notices = notices;
        _workspace = workspace?.Value;
        _retrieval = retrieval;
        _supervision = supervision?.Value ?? new SupervisionOptions();
        _supervisor = supervisor;
        _presence = presence;
    }

    /// <inheritdoc />
    public async Task<AgentRunResult> RunAsync(AgentRunRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        AgentOptions limits = request.Limits ?? _defaults;
        string role = request.Role ?? limits.Role;
        IChatClient client = _clients.GetClient(role);
        ModelRoleOptions roleOptions = _clients.GetRoleOptions(role);
        ChatOptions chatOptions = new() { Tools = [.. _tools.Tools], ToolMode = ChatToolMode.Auto };

        // `messages` is the complete history and stays complete - it is the transcript. What
        // goes over the wire each step is the assembled window, which may be compacted.
        List<ChatMessage> messages =
            [.. _context.CreateInitialMessages(request.SystemPrompt ?? limits.SystemPrompt, request.Goal)];

        // Asked once, here, rather than per step: it is a fact about the server rather than about
        // the step, and a lookup between every thought would be a network call the run does not
        // need. Null when nothing could answer, which the record reports as unknown.
        string? checkpoint = _identity is null
            ? null
            : await _identity.ResolveAsync(role, cancellationToken).ConfigureAwait(false);

        RunBudget budget = new(limits, roleOptions, _time);
        RunMetricsCollector metrics = new() { ReasoningLevel = roleOptions.Reasoning.Level.ToString() };

        // The level the role is asked at, and the words it is said in - on every step, for the
        // same reason the checkpoint is: what a run was asked then, not what the role is set to now.
        string reasoningLevel = roleOptions.Reasoning.Level.ToString();
        string? reasoningRequest = client.GetService<ReasoningChatClient>()?.Describe();

        // Tools need to know which run they are serving without it being threaded through every
        // signature, and each run starts from a blank plan.
        RunContext.Set(new RunContext(request.RunId, request.TaskId));
        _todos.Clear();
        ProvenanceStamp? stamp = _provenance?.Stamp();
        IReadOnlyDictionary<string, object?>? requestProperties = DescribeRequestProperties(client, chatOptions);
        DateTimeOffset startedAt = _time.GetUtcNow();

        using Activity? runActivity = GlassCoderActivity.Source.StartActivity("glasscoder.run");
        runActivity?.SetTag("glasscoder.run_id", request.RunId);
        runActivity?.SetTag("glasscoder.task_id", request.TaskId);
        runActivity?.SetTag("glasscoder.role", role);

        _logger.LogInformation(
            "Run {RunId} started for task {TaskId} on role {Role} with {ToolCount} tools",
            request.RunId, request.TaskId, role, _tools.Functions.Count);

        AgentStopReason stopReason;
        string? finalText = null;
        string? error = null;

        // Cursor into this run's slice of the change log, so each step verifies only the
        // changes it applied itself (workplan task 36).
        int changesSeen = 0;

        // The step-budget warning is sent once. Repeating it every step would spend the very
        // budget it is warning about.
        bool warnedAboutSteps = false;

        // The critique panel speaks at most twice per run, at completion claims, judging them
        // against the latest ladder summary. Once proved gameable: run f4ed50e0 answered a
        // refutation by adding UI-test packages, wrote no test that used them, and completed on
        // the spent critique - so the recovery now gets judged too. Twice is a hard ceiling on
        // purpose: unbounded refutation once drove a worker into a revert loop (run 4b582162),
        // so a second refutation completes with a recorded caveat instead of a third argument.
        const int MaxCritiquePanels = 2;
        int critiquePanels = 0;
        string? critiqueCaveat = null;

        // Replies the output ceiling cut off before they held a tool call. The first is nudged,
        // the second stops the run as OutputTruncated - the same one-push-back shape as the
        // critique panel, and for the same reason: a third round would spend the step budget
        // on a ceiling the run cannot raise.
        const int MaxTruncatedReplies = 2;
        int truncatedReplies = 0;

        // The whole record, not just its summary: the completion panel's advisory wording names
        // what actually verified the change, and a summary string cannot say whether the tests
        // rung ran, ran and found nothing, or was never reached.
        StepVerificationRecord? lastVerification = null;

        // What the first panel concluded, so the second can be told whether anything it asked for
        // arrived (workplan task 72).
        CritiqueHistory critiqueHistory = new();

        // Everything about not-making-progress - repeated failures, stalled read loops, and
        // stopping over a red tree - lives in the sentry, so the loop body stays the cycle.
        RunProgressSentry sentry = new(_supervision);

        // And everything the run actually executed, so the report it ends on can be read beside a
        // count of the work behind it (workplan task 88).
        RunLedger ledger = new();

        // The pause at the tool boundary (workplan task 92). Off unless configuration says
        // otherwise, and with nothing behind it unless a supervisor was registered - in which case
        // it arms, revalidates for free, and releases, which is all the machinery ever does.
        // Two switches, and they mean different things (workplan task 94). Configuration supervises
        // every run, which is what an ablation arm needs and what belongs in the provenance hash;
        // the request supervises this one, which is what the operator's checkbox is. Read once,
        // here: from this point the run is one arm whatever anything does next.
        bool supervised = _supervision.Enabled || request.Supervised;
        metrics.Supervised = supervised;
        SupervisionBarrier barrier =
            new(_supervision, _supervisor, _time, _logger, _presence) { Enabled = supervised };

        // The run as it accumulates, for the supervisor's ledger (workplan task 90). Kept here
        // rather than read back off the transcript bus: the bus holds the whole session, and what a
        // supervisor judges is this run.
        List<StepRecord> steps = [];

        while (true)
        {
            if (budget.Exhausted() is { } exhausted)
            {
                // The operator may buy the run one more allotment of the tripped ceiling - a
                // run that dies three steps from done used to restart from zero. Asked again
                // each time the extended ceiling trips; a run nobody answers for stops exactly
                // as before, and only steps and tokens are extendable.
                if (exhausted is AgentStopReason.StepLimit or AgentStopReason.TokenLimit &&
                    await RequestExtensionAsync(exhausted, budget, cancellationToken).ConfigureAwait(false))
                {
                    budget.Extend(exhausted);
                    _logger.LogInformation(
                        "Run {RunId}: {Reason} reached and extended by the operator; ceilings now " +
                        "{MaxSteps} steps, {MaxTokens} tokens",
                        request.RunId, exhausted, budget.MaxSteps, budget.MaxTotalTokens);
                    continue;
                }

                stopReason = exhausted;
                break;
            }

            // Observe: assemble the leanest window that still contains what the agent needs.
            AssembledContext window = _context.Assemble(messages);
            StepContext step = new(request, role, budget.Steps, _time.GetUtcNow(), requestProperties, checkpoint)
            {
                Context = window,
                ReasoningLevel = reasoningLevel,
                ReasoningRequest = reasoningRequest,
            };

            // Think.
            ChatResponse response;
            long modelStart = Stopwatch.GetTimestamp();
            try
            {
                response = await client.GetResponseAsync(window.Messages, chatOptions, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                stopReason = AgentStopReason.Cancelled;
                LogStep(step, messages, response: null, [], Stopwatch.GetElapsedTime(modelStart), stopReason.ToString(), null);
                break;
            }
            catch (Exception ex)
            {
                // "ModelError" names the stop, not the cause, and `ex.Message` alone names the
                // symptom without the endpoint it happened against. What a reader needs to act -
                // which role, which endpoint, and which of the half-dozen distinct failures this
                // was - is spread across the exception chain and the role's settings, so it is
                // assembled here rather than left for whoever reads the transcript to reconstruct.
                TimeSpan failedAfter = Stopwatch.GetElapsedTime(modelStart);
                stopReason = AgentStopReason.ModelError;
                error = ModelCallFailure.Describe(role, roleOptions, ex, failedAfter).Message;
                _logger.LogError(ex, "Model call failed on step {StepIndex}: {Failure}", budget.Steps, error);
                LogStep(step, messages, response: null, [], failedAfter, stopReason.ToString(), error);
                break;
            }

            TimeSpan modelLatency = Stopwatch.GetElapsedTime(modelStart);
            budget.AddUsage(response.Usage);
            metrics.ObserveReasoning(ReasoningLength(response));

            // The prompt recorded in the transcript is the window that was actually sent, and it
            // must be a snapshot: when the window is not compacted it *is* the history list, and
            // the next lines are about to append to that list.
            IReadOnlyList<ChatMessage> prompt = [.. window.Messages];
            messages.AddMessages(response);

            // Act: exactly the calls the model asked for, no more.
            List<FunctionCallContent> calls =
                [.. response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()];

            if (calls.Count == 0)
            {
                // A reply the output ceiling cut off is not an answer, whatever it contains.
                // Run b1b9763c spent all 4096 output tokens of step 0 thinking, came back with
                // an empty message and finish_reason "length", and the loop read "no tool call"
                // as "goal met": a green run with no edits. Checked before anything else in this
                // branch, because the red-tree challenge and the critique panel are both
                // arguments with a claim of completion, and there is no claim here.
                if (response.FinishReason == ChatFinishReason.Length)
                {
                    truncatedReplies++;
                    long? outputTokens = response.Usage?.OutputTokenCount;
                    string cutOff = outputTokens is { } n
                        ? $"The reply was cut off by the output-token ceiling after {n} tokens"
                        : "The reply was cut off by the output-token ceiling";

                    if (truncatedReplies < MaxTruncatedReplies)
                    {
                        // One nudge, then a stop: the first cut can be a model that thought the
                        // whole task through before acting - it is told to act in less - and a
                        // second says the ceiling, not the nudge, is what decides this step.
                        budget.CountStep();
                        messages.Add(new ChatMessage(ChatRole.User, TruncationNudge(outputTokens)));
                        LogStep(
                            step with { Prompt = prompt },
                            messages, response, [], modelLatency, "continued",
                            $"{cutOff}, before it contained a tool call or an answer. Nudged once to act in fewer tokens.");
                        continue;
                    }

                    stopReason = AgentStopReason.OutputTruncated;
                    error = $"{cutOff} for the second time, before it contained a tool call or an answer. " +
                        "Raise the role's MaxOutputTokens, or serve a model that reasons in fewer tokens.";
                    _logger.LogWarning("Run {RunId}: {Error}", request.RunId, error);
                    budget.CountStep();
                    LogStep(step with { Prompt = prompt }, messages, response, [], modelLatency, stopReason.ToString(), error);
                    break;
                }

                // Once, not every time: a model that maintains "done" over a red tree after
                // being told is stuck, and looping the challenge would spend the rest of the
                // budget restating it.
                // The red-tree challenge first, then the suite notice: a failing rung is the more
                // urgent thing to be told, and only one push-back is spent per stop attempt.
                if ((sentry.ChallengeCompletion() ?? sentry.ChallengeNotice()) is { } challenge)
                {
                    budget.CountStep();
                    messages.Add(new ChatMessage(ChatRole.User, challenge));
                    LogStep(step with { Prompt = prompt }, messages, response, [], modelLatency, "continued", null);
                    continue;
                }

                // The critique boundary. The panel used to sit on the ladder and judge every
                // applied change against the whole run goal - a question no intermediate step
                // can answer, so it refuted 14 of 14 changes in run 4b582162 and its prose
                // drove the worker into a revert loop until the run was cancelled. "The goal
                // is met" is the one claim the refutation prompt was built for; it is judged
                // at most twice, and the second verdict is final either way.
                StepVerification? critique = null;
                if (critiquePanels < MaxCritiquePanels && _critics is not null)
                {
                    critiquePanels++;
                    critique = await CritiqueCompletionAsync(
                        request, response.Text, lastVerification, budget, critiqueHistory, cancellationToken)
                        .ConfigureAwait(false);

                    if (critique?.Record.Critique is { } panel)
                    {
                        metrics.ObserveCompletionCritique(panel.Refuted);
                    }

                    if (critique?.Message is { } review)
                    {
                        if (critiquePanels < MaxCritiquePanels)
                        {
                            budget.CountStep();
                            messages.Add(new ChatMessage(ChatRole.User, review));
                            LogStep(
                                step with { Prompt = prompt },
                                messages, response, [], modelLatency, "continued", null, critique.Record);
                            continue;
                        }

                        // A second refutation ends the argument rather than extending it: the
                        // run completes, and the record says the panel was never convinced -
                        // in advisory mode too. Run 216360bf finished as "Completed" while the
                        // review banner read REFUTED, and a record that disagrees with its own
                        // review is the kind of green that defers the real fix. The caveat is
                        // information, not a gate; finishing as-is stays allowed.
                        critiqueCaveat = Cap(
                            $"Completed despite a second critique refutation. {review}",
                            MaxCritiqueFeedbackCharacters);
                        metrics.ObserveCompletionOverRefutation();
                    }
                }

                stopReason = AgentStopReason.Completed;
                finalText = response.Text;
                List<string> caveats = [];
                if (critiqueCaveat is not null)
                {
                    caveats.Add(critiqueCaveat);
                }

                if (sentry.CompletionCaveat() is { } caveat)
                {
                    caveats.Add(caveat);
                }

                if (sentry.NoticeCaveat() is { } noticeCaveat)
                {
                    caveats.Add(noticeCaveat);
                }

                // On the record as well as in front of the panel: the run that shipped without a
                // root solution finished green, and the fact that it had asked for one and been
                // told how to get it existed nowhere a later reader would look.
                if (_intents?.Summary() is { } abandonedCaveat)
                {
                    caveats.Add(abandonedCaveat);
                }

                if (_notices?.Summary() is { } unansweredCaveat)
                {
                    caveats.Add(unansweredCaveat);
                }

                if (EmptySolutions() is { } emptyCaveat)
                {
                    caveats.Add(emptyCaveat);
                }

                if (caveats.Count > 0)
                {
                    error = string.Join(" ", caveats);
                    _logger.LogWarning("Run {RunId}: {Caveat}", request.RunId, error);
                }

                budget.CountStep();
                LogStep(
                    step with { Prompt = prompt },
                    messages, response, [], modelLatency, stopReason.ToString(), error, critique?.Record);
                break;
            }

            // Armed before the tools are dispatched and revalidated after their results land
            // (workplan task 92). The ordering is the design: the tool about to run is the most
            // likely thing in the world to answer the condition that armed this, and finding that
            // out costs nothing.
            barrier.Arm(sentry.LiveTriggers());

            List<ToolInvocation> invocations =
                await ExecuteAsync(calls, budget, metrics, cancellationToken).ConfigureAwait(false);

            // One snapshot of what this step changed, shared by everyone who cares: the sentry
            // (progress is measured against it) and the verifier (it climbs over exactly this
            // slice). Two mechanisms once kept two cursors over the same log; this is the one
            // read per step that both derive from.
            IReadOnlyList<CodeChange> runChanges = _changes is null
                ? []
                : [.. _changes.All().Where(c => string.Equals(c.RunId, request.RunId, StringComparison.Ordinal))];
            IReadOnlyList<CodeChange> newlyApplied =
                [.. runChanges.Skip(changesSeen).Where(c => c.Status == ChangeStatus.Applied)];
            changesSeen = runChanges.Count;

            // Not-making-progress is the sentry's department: repeated identical failures,
            // whole steps of verbatim repeats, and completions over a red tree.
            sentry.ObserveStep(invocations, newlyApplied.Count > 0);

            // What the run actually executed, for the sentence the operator reads at the end of it
            // (workplan task 88). Counted here rather than derived afterwards, because a reused
            // answer is only distinguishable from a fresh one at the moment the tool returns it.
            foreach (ToolInvocation invocation in invocations)
            {
                if (RunLedger.IsTestExecution(invocation.ToolName, invocation.Arguments))
                {
                    ledger.ObserveTestCall(invocation.ServedFromCache);
                }
            }

            // What was wanted and refused, and whether it was ever achieved. Every observation,
            // not just the failures: a success is what closes an entry, and step 19 of run
            // dd11ef7c - refused, then repaired on the next call - must leave no trace at all.
            if (_intents is not null)
            {
                foreach (ToolInvocation invocation in invocations)
                {
                    _intents.Observe(
                        invocation.ToolName,
                        Operation(invocation),
                        invocation.Status == ToolCallStatus.Succeeded && invocation.OutcomeOk,
                        budget.Steps);
                }
            }

            messages.Add(new ChatMessage(
                ChatRole.Tool,
                [.. invocations.Select(i => (AIContent)new FunctionResultContent(i.CallId, i.Result))]));

            // Verify: when the step applied changes, climb the ladder before the next thought,
            // so the model learns immediately whether its change survives the cheap oracles
            // (CLAUDE.md §8, workplan task 36).
            StepVerification? verification = null;
            if (_verifier is not null && _verification.VerifyAppliedChanges && newlyApplied.Count > 0)
            {
                verification = await VerifyChangesAsync(request, newlyApplied, budget, metrics, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (verification is not null)
            {
                // The report goes back as an observation, not a verdict the loop acts on
                // itself: the failure policy is that the model corrects, the same way it
                // corrects after a failing tool call. Rejected-at-the-gate is the write
                // tools' job; reverting applied work is a human's.
                messages.Add(new ChatMessage(ChatRole.User, verification.Message));
                sentry.ObserveVerification(
                    verification.Record.Passed,
                    verification.Record.FailedRung,
                    verification.Record.Noticed,
                    verification.Tests);

                // The other door tests arrive through, and the ordinary one: the prompt tells the
                // model not to call run_tests itself.
                if (verification.Record.RanTests)
                {
                    ledger.ObserveClimb(verification.Record.TestsReused);
                }

                lastVerification = verification.Record;
            }

            // The worker arrives at the boundary with its tool result and its climb both written
            // (workplan task 92). Revalidation is free and usually enough; anything past it is
            // bounded by the barrier's own deadline, and every path out of here releases.
            IReadOnlyList<string> liveNow = sentry.LiveTriggers();
            SupervisionOutcome? intervention = await barrier.ArriveAsync(
                liveNow,
                budget.Steps,

                // Built only if a deliberation actually happens. The projection walks every step of
                // the run, and the common case at this boundary is that revalidation cleared the
                // condition for nothing.
                () => new SupervisorRequest(
                    request.RunId,
                    budget.Steps,
                    liveNow.Count > 0 ? liveNow[0] : "unknown",
                    // The step that has just happened is the point of revalidating, so it has to be
                    // in what the supervisor reads - and it is not written to the transcript until
                    // the end of the loop body, because its record carries the prompt that is still
                    // being assembled. This is the same step as the ledger reads it: index, calls,
                    // climb, and nothing the projection would not have kept anyway.
                    SupervisorLedger.Describe(
                        [
                            .. steps,
                            new StepRecord
                            {
                                RunId = request.RunId,
                                TaskId = request.TaskId,
                                StepIndex = step.Index,
                                Role = step.Role,
                                StartedAt = step.StartedAt,
                                Prompt = [],
                                ToolCalls = [.. invocations.Select(Describe)],
                                ModelLatencyMs = modelLatency.TotalMilliseconds,
                                StepLatencyMs = 0,
                                Outcome = "continued",
                                Verification = verification?.Record,
                            },
                        ],
                        ledger.Describe())),
                toolAllowance: ToolAllowance(invocations),
                cancellationToken).ConfigureAwait(false);

            if (intervention is not null)
            {
                metrics.ObserveSupervision(
                    intervention.Release.ToString(),
                    intervention.Deliberated,
                    intervention.Verdict is { Kind: not SupervisorVerdictKind.Continue });
            }

            budget.CountStep();
            barrier.CountStep();

            // How much of the ceiling is gone, and whether anything has ever verified green behind
            // it (workplan task 91). Counted, never acted on: the budget already stops the run, and
            // a second organ stopping it earlier would be a gate nobody asked for.
            if (budget.MaxTotalTokens > 0)
            {
                sentry.ObserveBudget((double)budget.TotalTokens / budget.MaxTotalTokens);
            }

            // Nudged well before the limits, and told what to do differently. A model repeating
            // an unsatisfiable call is usually missing an option, not stuck.
            //
            // Pinned, every one of them (workplan task 89). Each is one-shot per subject, so it is
            // said once and then has to survive on its own; before the pin it did not - the
            // compactor's digest reads tool calls and their observations, and a user-role message
            // carrying neither was dropped whole at the horizon. The run long enough to compact is
            // exactly the run that was told it was repeating itself.
            if (sentry.FailureNudge() is { } failureNudge)
            {
                messages.Add(PinnedMessage.Create(ChatRole.User, failureNudge));
            }

            if (sentry.StallNudge() is { } stallNudge)
            {
                messages.Add(PinnedMessage.Create(ChatRole.User, stallNudge));
            }

            if (sentry.PathReadNudge() is { } pathReadNudge)
            {
                messages.Add(PinnedMessage.Create(ChatRole.User, pathReadNudge));
            }

            if (sentry.TestFailureNudge() is { } testFailureNudge)
            {
                messages.Add(PinnedMessage.Create(ChatRole.User, testFailureNudge));
            }

            if (sentry.RedundantVerificationNudge() is { } cachedVerificationNudge)
            {
                messages.Add(PinnedMessage.Create(ChatRole.User, cachedVerificationNudge));
            }

            // After the harness's own notes rather than before them, so one step that fires both
            // organs reads as one turn: what was observed, then what it was judged to mean. A
            // supervisor's sentence arriving above the facts it is about would be the second voice
            // talking over the first.
            if (intervention?.Verdict is { Kind: not SupervisorVerdictKind.Continue } supervisorVerdict)
            {
                messages.Add(PinnedMessage.Create(ChatRole.User, Describe(supervisorVerdict)));
            }

            // Told once, when it starts to matter. A run that spends its last steps re-checking
            // finished work rather than finishing it is the common way a step limit is reached,
            // and the agent cannot pace itself against a ceiling it cannot see.
            if (!warnedAboutSteps && budget.IsRunningOutOfSteps)
            {
                warnedAboutSteps = true;
                messages.Add(PinnedMessage.Create(
                    ChatRole.User,
                    $"Budget: {budget.StepsRemaining} of {budget.MaxSteps} steps remain. Finish the highest-value " +
                    "work now and stop. Do not re-run a build or test whose result you already have, and do not " +
                    "start anything you cannot complete in the steps left."));
            }

            steps.Add(LogStep(
                step with { Prompt = prompt },
                messages,
                response,
                invocations,
                modelLatency,
                "continued",
                null,
                verification?.Record,
                Describe(intervention)));

            // Stopping is kinder than the alternative, which is spending the rest of a finite
            // budget on calls whose answers will not change.
            if (sentry.StopVerdict(limits) is { } verdict)
            {
                stopReason = verdict.Reason;
                error = verdict.Error;
                _logger.LogWarning("Run {RunId} stopped by the progress sentry: {Error}", request.RunId, verdict.Error);
                break;
            }
        }

        // The run's own account of what it executed, closed off now that nothing more will happen
        // in it. The launches come from the organ that served them - including the ones it served
        // from its own memory - and the edits from the change log, which is the only place that
        // knows which writes survived.
        if (_runtime is not null)
        {
            LaunchTally launches = _runtime.Launches(request.RunId);
            ledger.RecordLaunches(launches.Executed, launches.DroveInput, launches.Reused);
        }

        if (_changes is not null)
        {
            ledger.RecordEditsApplied(_changes.All().Count(c =>
                string.Equals(c.RunId, request.RunId, StringComparison.Ordinal) &&
                c.Status == ChangeStatus.Applied));
        }

        string? runLedger = ledger.Describe();

        // What the harness recognised on the way past, by name (workplan task 91). Recorded and
        // nothing else: three of these rules have nudged for months without ever being counted, so
        // whether they predict a run that fails has never been an answerable question.
        IReadOnlyDictionary<string, int>? triggers = sentry.Triggers.Count == 0 ? null : sentry.Triggers;

        AgentRunResult result = new()
        {
            RunId = request.RunId,
            Ledger = runLedger,
            Triggers = triggers,
            TaskId = request.TaskId,
            Goal = request.Goal,
            CriticRole = request.CriticRole,
            Attempt = request.Attempt,
            StopReason = stopReason,
            Steps = budget.Steps,
            FinalText = finalText,
            InputTokens = budget.InputTokens,
            OutputTokens = budget.OutputTokens,
            TotalTokens = budget.TotalTokens,
            EstimatedCostUsd = budget.EstimatedCostUsd,
            Elapsed = budget.Elapsed,
            ToolCallsTotal = budget.ToolCallsTotal,
            ToolCallsValid = budget.ToolCallsValid,
            Messages = messages,
            Error = error,
        };

        // The run record closes the transcript: the steps say what happened, this says what the
        // run was and how it ended (workplan task 11).
        _stepLogger.LogRun(new RunRecord
        {
            RunId = request.RunId,
            TaskId = request.TaskId,
            Role = role,
            CriticRole = request.CriticRole,
            Supervised = supervised,
            ReasoningLevel = reasoningLevel,
            ReasoningRequest = reasoningRequest,
            Attempt = request.Attempt,
            Goal = request.Goal,
            SystemPrompt = request.SystemPrompt ?? limits.SystemPrompt,
            StartedAt = startedAt,
            CompletedAt = _time.GetUtcNow(),
            StopReason = stopReason.ToString(),
            Steps = budget.Steps,
            FinalText = finalText,
            Ledger = runLedger,
            Triggers = triggers,
            InputTokens = budget.InputTokens,
            OutputTokens = budget.OutputTokens,
            TotalTokens = budget.TotalTokens,
            EstimatedCostUsd = budget.EstimatedCostUsd,
            ElapsedMs = budget.Elapsed.TotalMilliseconds,
            ToolCallsTotal = budget.ToolCallsTotal,
            ToolCallsValid = budget.ToolCallsValid,
            Error = error,
            Provenance = stamp,
            Todos = _todos.Items.Count == 0 ? null : _todos.Items,
        });

        // What retrieval spent, read once at the end (workplan task 61). Without it a retrieval
        // arm is pass@1 against pass@1, which cannot tell an arm whose tool was never called from
        // one whose answers did not help.
        metrics.Retrieval = _retrieval?.Stats;

        // Performance indicators, per run, in a shape that is comparable across runs and
        // across ablation arms (CLAUDE.md §11, workplan task 20).
        RunMetrics runMetrics = metrics.Build(result, "loop", oraclePassed: null, recordedAt: _time.GetUtcNow())
            with
            {
                RepoCommit = stamp?.RepoCommit,
                ConfigHash = stamp?.ConfigHash,
                ContextFresh = stamp?.ContextFresh,
            };
        result = result with { Metrics = runMetrics };

        if (request.RecordMetrics)
        {
            _metrics.Record(runMetrics);
        }

        runActivity?.SetTag("glasscoder.stop_reason", stopReason.ToString());
        runActivity?.SetTag("glasscoder.steps", budget.Steps);
        runActivity?.SetTag("glasscoder.total_tokens", budget.TotalTokens);

        // The closing line carries the failure detail with it: a reader who tails the log sees the
        // stop and its cause together, rather than the stop here and the reason forty stack-trace
        // lines earlier.
        _logger.LogInformation(
            "Run {RunId} stopped: {StopReason} after {Steps} steps, {TotalTokens} tokens, {Elapsed:F1}s, tool-call validity {Validity:P0}{Failure}",
            request.RunId, stopReason, budget.Steps, budget.TotalTokens, result.Elapsed.TotalSeconds, result.ToolCallValidityRate,
            error is null ? string.Empty : $" · {error}");

        return result;
    }

    /// <summary>
    /// Asks the gate whether the tripped ceiling may grow. A gate that is absent, declines,
    /// or fails answers no - an extension is a favour, never a dependency the run can crash on.
    /// </summary>
    private async Task<bool> RequestExtensionAsync(
        AgentStopReason exhausted, RunBudget budget, CancellationToken cancellationToken)
    {
        if (_limitGate is null)
        {
            return false;
        }

        RunLimitReached limit = exhausted == AgentStopReason.StepLimit
            ? new RunLimitReached(exhausted, budget.Steps, budget.MaxSteps, budget.StepAllotment)
            : new RunLimitReached(exhausted, budget.TotalTokens, budget.MaxTotalTokens, budget.TokenAllotment);

        try
        {
            return await _limitGate.RequestExtensionAsync(limit, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The limit-extension gate failed; stopping at the limit as configured");
            return false;
        }
    }

    private async Task<List<ToolInvocation>> ExecuteAsync(
        List<FunctionCallContent> calls,
        RunBudget budget,
        RunMetricsCollector metrics,
        CancellationToken cancellationToken)
    {
        List<ToolInvocation> invocations = new(calls.Count);

        foreach (FunctionCallContent call in calls)
        {
            using Activity? activity = GlassCoderActivity.Source.StartActivity("glasscoder.tool");
            activity?.SetTag("glasscoder.tool", call.Name);

            ToolInvocation invocation = await _tools.InvokeAsync(call, cancellationToken).ConfigureAwait(false);
            budget.CountToolCall(invocation.IsValid);
            metrics.Observe(invocation);
            activity?.SetTag("glasscoder.tool_status", invocation.Status.ToString());
            invocations.Add(invocation);
        }

        return invocations;
    }

    /// <summary>
    /// Climbs the verification ladder over the changes one step applied (workplan task 36).
    /// <para>
    /// The failure policy is correction, not rejection: the report goes back to the model as an
    /// observation and the loop carries on. The write tools already refuse changes their
    /// in-memory check can prove broken; what the ladder catches here - a red test, a break in
    /// another project - is applied work, and silently reverting applied work would leave the
    /// model reasoning about a working tree that no longer matches what it was told.
    /// </para>
    /// </summary>
    private async Task<StepVerification?> VerifyChangesAsync(
        AgentRunRequest request,
        IReadOnlyList<CodeChange> applied,
        RunBudget budget,
        RunMetricsCollector metrics,
        CancellationToken cancellationToken)
    {
        // A single-file step gets the syntax rung on exactly what changed; a multi-file step
        // starts at the compile rung, which covers every file at once.
        CodeChange? single = applied.Count == 1 ? applied[0] : null;

        VerificationReport report;
        try
        {
            report = await _verifier!.VerifyAsync(
                new VerificationRequest(
                    FilePath: single?.Path,
                    FileText: single?.AfterText,
                    TestFilter: _verification.TestFilter,
                    RunFullSuite: _verification.RunFullSuite,
                    Goal: request.Goal,
                    // Deliberately absent, which parks the critique rung: a panel judging one
                    // step's diff against the whole run goal refuted everything it saw (run
                    // 4b582162). The panel now speaks at the completion claim instead.
                    ChangeDescription: null,
                    CriticRole: request.CriticRole)
                {
                    // What the step touched, so the ladder can build the project that owns it
                    // rather than guessing at the workspace root.
                    ChangedPaths = [.. applied.Select(c => c.Path)],
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The harness failing to verify is not the model failing to code. Log it and
            // continue unverified rather than handing the model an error it cannot act on.
            _logger.LogWarning(ex, "Verification could not run after step; continuing unverified");
            return null;
        }

        if (report.Results.All(r => r.Skipped))
        {
            // Nothing could judge this change - not a C# file, no sandbox. Silence is more
            // honest than a hollow "verified".
            return null;
        }

        if (report.Critique is { } critique)
        {
            // Rung 6 spends the critic role's tokens; bill them at the critic role's prices.
            budget.AddCriticSpend(critique.EstimatedCostUsd);
        }

        metrics.ObserveVerification(report);

        foreach (CodeChange change in applied)
        {
            // Tie the outcome to the change that produced it (CLAUDE.md §10).
            _changes!.Update(change.Id, change.Status, verificationSummary: report.Summary);
        }

        _logger.LogInformation(
            "Verification after step: {Outcome} at rung {Rung} in {Duration:F0} ms",
            VerificationVerdict.Describe(report.Passed, report.Unverified, report.Noticed),
            report.FailedRung ?? report.HighestRungReached,
            report.DurationMs);

        // A failure right after a deletion gets one extra sentence: run d21eb210 deleted the
        // only copy of its deliverable, and when the build then missed the file, "fixed" it by
        // removing the reference too - the goal quietly went with it. The recovery that keeps
        // the work has to be named at the moment the wrong one looks easier.
        bool deleted = applied.Any(c => c.BeforeText.Length > 0 && c.AfterText.Length == 0);

        // The header the model reads used to say "passed" whatever the body said underneath, while
        // the logger one call up already distinguished "passed (0 tests)" for the operator. Run
        // 4c7de12b got "passed" four times over "the test run exited cleanly but ran 0 tests -
        // nothing was verified", which is the one place a reader stops if the first line is
        // reassuring. Same condition, same words, both audiences.
        string message = report.Passed
            ? report.Unverified
                ? $"Automatic verification of your change reached {report.HighestRungReached}, " +
                  $"which verified nothing.\n{report.Summary}"
                : $"Automatic verification of your change passed (reached {report.HighestRungReached}).\n{report.Summary}"
            : $"Automatic verification of your change FAILED at {report.FailedRung}.\n{report.Summary}\n" +
              "The change is written but does not verify. Fix the reported problems before continuing." +
              (deleted
                  ? " This step deleted a file; if the failure is a missing source or symbol, restore the " +
                    "file (its content is in the change log) instead of removing whatever refers to it."
                  : string.Empty);

        return new StepVerification(
            new StepVerificationRecord(
                report.Passed,
                report.HighestRungReached.ToString(),
                report.FailedRung?.ToString(),
                report.DurationMs,
                report.Summary,
                report.Critique?.EstimatedCostUsd ?? 0m)
            {
                Critique = report.Critique is { } rungCritique ? Record(rungCritique) : null,
                Unverified = report.Unverified,
                Noticed = report.Noticed,

                // What this climb spent on tests, for the run ledger. `TestRun` is already the
                // ladder's own account of "the rung that actually ran a suite" - skipped and
                // verified-nothing rungs are not it - so the ledger and the sentry count the same
                // event.
                RanTests = report.TestRun is not null,
                TestsReused = report.TestRun?.Reused ?? false,
            },
            message,

            // The rung that ran the tests, for the sentry. The record above carries the climb's
            // verdict and its prose; what a repeated-failure counter needs is which suite this was
            // and what its first line said, and neither survives the flattening into a summary.
            report.TestRun);
    }

    /// <summary>
    /// Ceiling on the critique text handed back to the worker. The full verdicts go to the
    /// transcript; the worker gets the tally and the leading reasons. Three full paragraphs of
    /// critic prose per step is most of what turned run 4b582162's context into critique.
    /// </summary>
    private const int MaxCritiqueFeedbackCharacters = 800;

    /// <summary>
    /// Ceiling on a tool result replayed into a step's prompt record.
    /// <para>
    /// Much tighter than <see cref="LoggingOptions.MaxLoggedTextLength"/>, because every step logs
    /// the <em>whole</em> conversation: one result is written once per step for the rest of the
    /// run, so recording these at the 16,000-character limit would grow the transcript with the
    /// square of the step count - a thirty-step run could log nine megabytes of the same tool
    /// output. The authoritative full copy is written once, in
    /// <see cref="ToolCallRecord.Result"/> on the step that made the call; this is the replay, and
    /// it only has to be enough to read the conversation by.
    /// </para>
    /// </summary>
    private const int MaxReplayedResultCharacters = 2_000;

    /// <summary>
    /// One critique of the finished work, at the moment the model first claims the goal is met.
    /// <para>
    /// Null when there was nothing to judge - no panel, no applied changes, a panel that could
    /// not be reached. A non-null result with a null <see cref="StepVerification.Message"/> is
    /// an acceptance: recorded, but not worth a message the model would have to answer.
    /// </para>
    /// <para>
    /// The refutation is worded as advisory unless critique gates: the compiler and tests have
    /// already had their say, and a small worker treats critic prose as instructions whatever
    /// the flag says - so the wording, the cap and the single shot are the actual guardrails.
    /// </para>
    /// </summary>
    private async Task<StepVerification?> CritiqueCompletionAsync(
        AgentRunRequest request,
        string claim,
        StepVerificationRecord? lastVerification,
        RunBudget budget,
        CritiqueHistory history,
        CancellationToken cancellationToken)
    {
        string? evidence = lastVerification?.Summary;

        if (_critics is null || _changes is null || !_critics.CanCritique(request.CriticRole))
        {
            return null;
        }

        IReadOnlyList<CodeChange> applied = [.. _changes.All()
            .Where(c => string.Equals(c.RunId, request.RunId, StringComparison.Ordinal) &&
                        c.Status == ChangeStatus.Applied)];
        if (applied.Count == 0)
        {
            // A run that changed nothing made no refutable claim - it answered a question.
            return null;
        }

        // What the panel is judging, and whether it is the same thing the last panel refused
        // (workplan task 72). The fingerprint is over the *evidence*, not the diff: run d5edbc59's
        // second panel saw two changed XAML attributes and an identical verification set, and a
        // diff-based fingerprint would have called that new evidence and said nothing.
        // Runtime evidence reaches the panel that asked for it (workplan task 71). A tool
        // observation stops at the model and the transcript; the critique reads this string, so
        // without the last step a launch would answer the refutation everywhere except where the
        // refutation is made.
        string? runtime = _runtime?.Latest;
        if (runtime is not null)
        {
            evidence = string.IsNullOrWhiteSpace(evidence) ? runtime : $"{evidence}\n{runtime}";

            // The sibling absence. A launch happened, so the line below never fires - and the
            // panel's gate is effectively "did a launch happen", which is how run 31983adb closed
            // 3/3 on a window nobody had typed into, over a goal whose verb was "press Multiply".
            // The fact was in the launch summary's own hedge and three critics and the worker all
            // read past it; an absence has to be stated to be judged, which is the whole argument
            // the line below was built on.
            if (_runtime!.WindowWentUntouched)
            {
                const string untouched = "Runtime: a window was drawn, but nothing was ever typed into it and " +
                                         "nothing in it was pressed - so this is the window at rest, not what it " +
                                         "does when it is used.";
                evidence = $"{evidence}\n{untouched}";
            }
        }
        else if (BuiltSomethingRunnable())
        {
            // An absence, stated. The panel's prompt already treats a missing launch as grounds to
            // refute for a goal about a running application, and it works: eleven seconds after
            // this panel accepted run dbaa0580 3/3, the post-run reviewer - same critic role, same
            // three lenses, same work - refuted 3/3 with every lens naming the missing launch. The
            // only difference was that one of them could see the absence and the other had to
            // infer it from a line that was not there. This is the line.
            const string never = "Runtime: the application was never launched in this run, " +
                                 "so nothing observed what it does when it opens.";
            evidence = string.IsNullOrWhiteSpace(evidence) ? never : $"{evidence}\n{never}";
        }

        // And what the run asked for, was refused, and never came back to. The panel is judging
        // whether the goal was met; a build that was never made and a solution that was never
        // created are exactly the kind of absence a green climb cannot show it.
        if (_intents?.Summary() is { } abandoned)
        {
            evidence = string.IsNullOrWhiteSpace(evidence) ? abandoned : $"{evidence}\n{abandoned}";
        }

        // And what the harness kept saying that nothing acted on. The refusal ledger above is the
        // failure half of the same question; run 31983adb spent a third of its steps carrying an
        // item the harness disowned on all five touches, with no organ counting that it had.
        if (_notices?.Summary() is { } unanswered)
        {
            evidence = string.IsNullOrWhiteSpace(evidence) ? unanswered : $"{evidence}\n{unanswered}";
        }

        if (EmptySolutions() is { } empty)
        {
            evidence = string.IsNullOrWhiteSpace(evidence) ? empty : $"{evidence}\n{empty}";
        }

        string fingerprint = Fingerprint(evidence);
        bool unchanged = history.Refutation is not null &&
                         string.Equals(history.Fingerprint, fingerprint, StringComparison.Ordinal);

        string context = unchanged
            ? "\n\nA previous panel in this run refused this work, and the verification evidence " +
              "is unchanged since then. It refused because: " +
              $"{Cap(history.Refutation!, MaxCritiqueFeedbackCharacters)}\n" +
              "This is context, not an instruction - judge the work in front of you. But if you " +
              "accept now, say what changed your mind, because nothing in the evidence did."
            : string.Empty;

        long start = Stopwatch.GetTimestamp();
        CritiqueResult critique;
        try
        {
            critique = await _critics.CritiqueAsync(
                request.Goal,
                DescribeChanges(applied),
                $"{evidence ?? "No automatic verification ran."}{context}",
                request.CriticRole,
                string.IsNullOrWhiteSpace(claim) ? null : claim,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The panel failing is not the model failing; finish rather than block on a critic.
            _logger.LogWarning(ex, "Completion critique could not run; finishing without it");
            return null;
        }

        budget.AddCriticSpend(critique.EstimatedCostUsd);
        _logger.LogInformation(
            "Completion critique for run {RunId}: {Outcome} - {Summary}",
            request.RunId,
            critique.Inconclusive ? "inconclusive" : critique.Refuted ? "REFUTED" : "accepted",
            critique.Summary);

        string? message = null;
        if (critique.Refuted)
        {
            // The recovery instruction is concrete because run f4ed50e0's was not: told the
            // evidence was thin, it added UI-test packages, wrote no test that used them, and
            // resubmitted - motion shaped like work. The screen sentence is run 216360bf's
            // scar: refuted over UI visibility, it wrote XAML-parsing layout tests that can
            // never pass in a plain test process, burned ~28 steps, and deleted them.
            //
            // And it is conditional, because the harness had learned to stop *saying* satisfiable
            // things and not yet to stop *prescribing* them. Run ae72c5ad had already launched at
            // step 12; its result was inside the very evidence this panel had just refuted; the
            // sentence told the model to launch, so at step 15 it did, and the identical string
            // came back. A remedy the harness can see is already spent is worth one step and
            // nothing else - the same correction 2026-08-11 made to the orphan-type notice.
            string screen = runtime is null
                ? "If the refutation concerns what is visible on screen, fix the layout in the XAML " +
                  "(SizeToContent, Height, margins) - tests that parse XAML text prove nothing about " +
                  "rendering. Then call launch_app: it starts the application and reports whether it " +
                  "came up and drew a window, which is the evidence a refutation like that is asking " +
                  "for. "
                : "The application has already been launched this run and the panel read that result " +
                  "before refusing, so launching it again unchanged answers nothing. What is still " +
                  "missing is what the window does: give launch_app a probe (Box=value types into a " +
                  "control, Btn! clicks it, Out? reads one back) so the answer is what the window " +
                  "showed for a given input, or change the code the refutation is about. ";
            string reasons = Cap(critique.Summary, MaxCritiqueFeedbackCharacters);
            message = _verification.CritiqueGates
                ? $"A critique panel refuted the finished work: {reasons}\n" +
                  "Address the refutation with substantive work - new or changed code, and tests that " +
                  "exercise it; adding packages without tests that use them addresses nothing. " +
                  screen + "Then reply with your final summary to finish."
                : $"Advisory review of the finished work - {Authority(lastVerification)}, and you may " +
                  $"finish as-is if you disagree: {reasons}\n" +
                  "Address only what you agree with - with code and tests, not package references " +
                  "alone. " + screen + "Then reply with your final summary to finish.";
        }

        // Remembered for the next panel, whichever way this one voted.
        history.Fingerprint = fingerprint;
        history.Refutation = critique.Refuted ? critique.Summary : history.Refutation;

        if (unchanged && !critique.Refuted)
        {
            // Not a veto - the run proceeds exactly as it would have. Logged so that "accepted on
            // unchanged evidence" is greppable across runs rather than reconstructed from two
            // transcripts by hand.
            _logger.LogInformation(
                "Completion critique for run {RunId} accepted on evidence unchanged since the previous refutation",
                request.RunId);
        }

        return new StepVerification(
            new StepVerificationRecord(
                !critique.Refuted || !_verification.CritiqueGates,
                nameof(VerificationRung.Critique),
                critique.Refuted && _verification.CritiqueGates ? nameof(VerificationRung.Critique) : null,
                Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                critique.Summary,
                critique.EstimatedCostUsd)
            {
                Critique = Record(critique) with { EvidenceUnchanged = unchanged },
            },
            message);
    }

    /// <summary>
    /// The solutions this run leaves behind with no projects in them, or null when there are none.
    /// <para>
    /// A fact the harness has been able to compute for weeks and could only deliver if the model
    /// chose to ask for it. Run <c>29356042</c> is what that costs: refused a solution below the
    /// root at step 1, created one at the root at step 2, never added a project to it, and shipped
    /// a repository whose <c>dotnet test</c> runs zero tests and exits 0. <c>AbandonedIntents</c>
    /// could not catch it either - it keys on tool and operation, so the successful
    /// <c>new_solution</c> closed the refused one's entry, and <c>add_to_solution</c> never opened
    /// an entry because it was never called. Key the mechanism on the fact, not on the event that
    /// revealed it.
    /// </para>
    /// <para>
    /// A notice, never a gate, on the contract <see cref="AbandonedIntents"/> ships under.
    /// </para>
    /// </summary>
    private string? EmptySolutions()
    {
        if (_workspace?.RepoRoot is not { Length: > 0 } root)
        {
            return null;
        }

        List<string> empty =
        [
            .. GlassCoder.Tools.Verification.ProjectLocator.FindEmptySolutions(root)
                .Select(s => GlassCoder.Tools.Verification.ProjectLocator.EmptySolutionMessage(
                    Path.GetRelativePath(root, s).Replace('\\', '/'))),
        ];

        return empty.Count == 0 ? null : string.Join(" ", empty);
    }

    /// <summary>
    /// Whether this workspace holds something that can be run at all.
    /// <para>
    /// The launch-absence line is worth saying about a desktop or console application and is noise
    /// about a library, where there is nothing to launch and a critic told otherwise would be
    /// refusing work for want of evidence nobody could produce - the deadlock this panel's wording
    /// has been shaped twice to avoid.
    /// </para>
    /// </summary>
    private bool BuiltSomethingRunnable() =>
        _workspace?.RepoRoot is { Length: > 0 } root &&
        GlassCoder.Tools.Verification.ProjectLocator.AnyExecutableProject(root);

    /// <summary>
    /// The operation a call was for, where its tool has operations.
    /// <para>
    /// <c>dotnet_project new_solution</c> and <c>dotnet_project add_reference</c> are two different
    /// intents behind one tool name, and a ledger keyed on the name alone would let the second
    /// close the first's entry. Read off the arguments the model actually sent rather than from a
    /// list of which tools have operations, which would be a second place to keep in step.
    /// </para>
    /// </summary>
    private static string? Operation(ToolInvocation invocation) =>
        invocation.Arguments is not null &&
        invocation.Arguments.TryGetValue("operation", out object? operation)
            ? operation?.ToString()
            : null;

    /// <summary>
    /// What the advisory concession is allowed to call the authority: only what actually ran.
    /// <para>
    /// The clause used to say "the compiler and test results above remain the authority" whatever
    /// the climb had done. In run <c>ae72c5ad</c> the test result above was a UnitTests rung that
    /// found no test - <see cref="StepVerificationRecord.Unverified"/> was set, and the loop's own
    /// message three hundred lines earlier already said the climb verified nothing. The sentence
    /// pointed the model at the weakest evidence in the run and offered it the exit, and the model
    /// took it. This is the same correction 2026-08-09 made to the model-facing verdict; this was
    /// the one remaining place that still overstated what a climb had established.
    /// </para>
    /// </summary>
    private static string Authority(StepVerificationRecord? verification) => verification switch
    {
        // Nothing climbed at all. There is no authority to defer to, and inventing one would be
        // the same lie in the other direction.
        null => "nothing automatic verified this change",

        // The tests rung ran and found nothing to run. Naming the compiler is honest; naming
        // "test results" points at a rung that established nothing.
        { Unverified: true } => "the compiler above remains the authority - no test verified this change",

        // The climb stopped below the tests. Do not mention tests at all.
        { } reached when !ReachedTests(reached) => "the compiler above remains the authority",

        _ => "the compiler and test results above remain the authority",
    };

    /// <summary>Whether the climb got as far as a rung that runs tests.</summary>
    private static bool ReachedTests(StepVerificationRecord verification) =>
        Enum.TryParse(verification.HighestRungReached, out VerificationRung rung) &&
        rung is VerificationRung.UnitTests or VerificationRung.FullSuite;

    /// <summary>
    /// One stable string for the evidence a panel judged (workplan task 72).
    /// <para>
    /// Over the verification summary rather than the diff, deliberately. The question is not
    /// "did the code move" - it always does between panels - but "did anything the refutation
    /// asked for arrive". Run <c>d5edbc59</c>'s second panel had two changed XAML attributes and
    /// the identical set of rung results, which is precisely the case worth naming.
    /// </para>
    /// </summary>
    private static string Fingerprint(string? evidence) =>
        Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(evidence ?? string.Empty)));

    /// <summary>
    /// What the previous critique panel in this run concluded, carried to the next one.
    /// Mutable and run-scoped: it exists for the length of one <c>RunAsync</c>.
    /// </summary>
    private sealed class CritiqueHistory
    {
        /// <summary>The evidence the last panel judged.</summary>
        public string? Fingerprint { get; set; }

        /// <summary>Why the last refusing panel refused, when one did.</summary>
        public string? Refutation { get; set; }
    }

    /// <summary>
    /// The panel's verdict vote by vote, for the transcript. The tally alone hid the dissent:
    /// run 05e1bedb was accepted 2/3 and the one refuting reason - the line a human would
    /// actually read - was discarded with the votes.
    /// </summary>
    private static StepCritiqueRecord Record(CritiqueResult critique) => new(
        critique.Role,
        critique.Refuted,
        critique.Inconclusive,
        critique.RefutingVotes,
        critique.RespondingVotes,
        critique.UnavailableVotes,
        [.. critique.Votes.Select(v => new ReviewVoteRecord(v.Refuted, v.Confidence, v.Reason, v.Available, v.Lens))])
    {
        CriticModelId = string.IsNullOrWhiteSpace(critique.ModelId) ? null : critique.ModelId,
        CriticCheckpoint = critique.Checkpoint,
    };

    private static string Cap(string text, int limit) =>
        text.Length <= limit ? text : text[..limit] + " [...]";

    /// <summary>
    /// What the model is told after a reply the output ceiling cut off.
    /// <para>
    /// Says what happened in the model's own terms - tokens, not "finish_reason" - and asks for
    /// the smallest next thing rather than for the whole answer again: a reasoning model that
    /// planned the entire task before its first call will do it again if merely asked to retry.
    /// </para>
    /// </summary>
    private static string TruncationNudge(long? outputTokens)
    {
        string spent = outputTokens is { } n ? $"after {n} tokens" : "by the output-token ceiling";
        return $"Your last reply was cut off {spent}, before it contained a tool call or an answer, " +
            "and none of it reached this conversation. Do not plan the whole task first. Decide " +
            "only the next step, in a few sentences at most, then call exactly one tool - or, if " +
            "the goal is already met and verified, reply with a short plain-text summary.";
    }

    /// <summary>Reasoning kept per step in the transcript; beyond this the head and tail are kept.</summary>
    private const int MaxReasoningCharacters = 12_000;

    /// <summary>The uncapped length of a response's reasoning, for the metrics; zero when there is none.</summary>
    private static long ReasoningLength(ChatResponse response) =>
        response.Messages.SelectMany(m => m.Contents).OfType<TextReasoningContent>().Sum(r => (long)(r.Text?.Length ?? 0));

    /// <summary>
    /// The model's reasoning for a response, as one string, capped with its head and tail.
    /// <para>
    /// Whatever the server called it - <c>reasoning_content</c>, or vLLM 0.27's <c>reasoning</c>
    /// - reaches the loop as <see cref="TextReasoningContent"/>, so this reads one content type.
    /// Null when the model returned no reasoning, so a non-reasoning model's record is unchanged.
    /// </para>
    /// </summary>
    private static string? DescribeReasoning(ChatResponse? response)
    {
        if (response is null)
        {
            return null;
        }

        string reasoning = string.Concat(
            response.Messages
                .SelectMany(m => m.Contents)
                .OfType<TextReasoningContent>()
                .Select(r => r.Text));

        if (string.IsNullOrWhiteSpace(reasoning))
        {
            return null;
        }

        if (reasoning.Length <= MaxReasoningCharacters)
        {
            return reasoning;
        }

        // The tail is what the model was doing when it stopped, or was stopped - the part a
        // reader of a truncated step wants - so the cap keeps both ends rather than the start.
        int head = MaxReasoningCharacters * 2 / 3;
        int tail = MaxReasoningCharacters - head;
        return string.Concat(
            reasoning.AsSpan(0, head),
            $" [... {reasoning.Length - MaxReasoningCharacters} characters elided ...] ",
            reasoning.AsSpan(reasoning.Length - tail));
    }

    /// <summary>Renders the run's edits as diffs for the critique - "it edited Pager.cs" is not refutable.</summary>
    private string DescribeChanges(IReadOnlyList<CodeChange> applied)
    {
        StringBuilder text = new();
        foreach (CodeChange change in applied)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"--- {change.Path}");
            foreach (DiffLine line in change.Diff())
            {
                text.AppendLine(line.ToString());
            }

            if (text.Length >= _verification.MaxChangeCharacters)
            {
                text.AppendLine(CultureInfo.InvariantCulture,
                    $"[truncated at {_verification.MaxChangeCharacters} characters]");
                break;
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// Asks the pipeline what it will actually attach to a request - the constrained-decoding
    /// settings, then the reasoning level over them, in the pipeline's own order - so the
    /// transcript records the arm's settings rather than the caller's intent.
    /// </summary>
    private static Dictionary<string, object?>? DescribeRequestProperties(IChatClient client, ChatOptions options)
    {
        ChatOptions? described = options;
        if (client.GetService<ConstrainedDecodingChatClient>() is { } decoding)
        {
            described = decoding.Constrain(described);
        }

        if (client.GetService<ReasoningChatClient>() is { } reasoning)
        {
            described = reasoning.Apply(described);
        }

        AdditionalPropertiesDictionary? properties = described?.AdditionalProperties;
        if (properties is null)
        {
            return null;
        }

        // A JSON-valued property - chat_template_kwargs, guided_json - is a JsonElement here, and
        // the transcript's serialiser renders that as its type name and nothing else. Its raw
        // text is what was sent, so that is what is recorded.
        return properties.ToDictionary(
            pair => pair.Key,
            pair => pair.Value is JsonElement element ? element.GetRawText() : pair.Value,
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Writes one step to the transcript and hands the record back, so the loop can keep the run
    /// it is assembling without re-reading the log it has just written (workplan task 93).
    /// </summary>
    private StepRecord LogStep(
        StepContext step,
        IReadOnlyList<ChatMessage> messages,
        ChatResponse? response,
        IReadOnlyList<ToolInvocation> invocations,
        TimeSpan modelLatency,
        string outcome,
        string? error,
        StepVerificationRecord? verification = null,
        StepSupervisionRecord? supervision = null) =>
        LogRecord(new StepRecord
        {
            RunId = step.Request.RunId,
            TaskId = step.Request.TaskId,
            StepIndex = step.Index,
            Role = step.Role,
            ModelId = response?.ModelId,
            ModelCheckpoint = step.Checkpoint,
            StartedAt = step.StartedAt,
            Prompt = [.. (step.Prompt ?? messages).Select(Describe)],
            ResponseText = response?.Text,
            ResponseReasoning = DescribeReasoning(response),
            ToolCalls = [.. invocations.Select(Describe)],
            RequestProperties = step.RequestProperties,
            InputTokens = response?.Usage?.InputTokenCount,
            OutputTokens = response?.Usage?.OutputTokenCount,
            TotalTokens = response?.Usage?.TotalTokenCount,
            ModelLatencyMs = modelLatency.TotalMilliseconds,
            StepLatencyMs = (_time.GetUtcNow() - step.StartedAt).TotalMilliseconds,
            FinishReason = response?.FinishReason?.Value,
            ReasoningLevel = step.ReasoningLevel,
            ReasoningRequest = step.ReasoningRequest,
            EstimatedContextTokens = step.Context?.EstimatedTokens,
            ContextCompacted = step.Context?.Compacted ?? false,
            Outcome = outcome,
            Error = error,
            Verification = verification,
            Supervision = supervision,
            Todos = _todos.Items.Count == 0 ? null : _todos.Items,
        });

    private StepRecord LogRecord(StepRecord record)
    {
        _stepLogger.LogStep(record);
        return record;
    }

    /// <summary>
    /// One message, reduced to what a transcript needs.
    /// <para>
    /// <see cref="ChatMessage.Text"/> concatenates the <see cref="TextContent"/> parts and nothing
    /// else - which for two of the four roles is nothing at all. An assistant turn that only called
    /// a tool carries a <see cref="FunctionCallContent"/>, and the tool's answer comes back as a
    /// <see cref="FunctionResultContent"/>; reading only <c>Text</c> recorded both as empty, so the
    /// replayed conversation was a column of blank <c>[assistant]</c> and <c>[tool]</c> lines and
    /// the run could not be reconstructed as the model saw it.
    /// </para>
    /// <para>
    /// Redaction still happens in <see cref="StepLogger"/>. This only decides what there is to
    /// redact.
    /// </para>
    /// </summary>
    private static TranscriptMessage Describe(ChatMessage message)
    {
        List<string>? toolCalls = null;
        List<string>? results = null;

        foreach (AIContent content in message.Contents)
        {
            switch (content)
            {
                case FunctionCallContent call:
                    (toolCalls ??= []).Add(call.Name);
                    break;

                case FunctionResultContent result when Serialise(result.Result) is { Length: > 0 } text:
                    (results ??= []).Add(SecretRedactor.Truncate(text, MaxReplayedResultCharacters)!);
                    break;

                default:
                    break;
            }
        }

        // The message's own text wins wherever it has any; a tool result only stands in where
        // there was none, which is precisely the case that recorded as blank.
        string? described = !string.IsNullOrEmpty(message.Text)
            ? message.Text
            : results is null ? null : string.Join(Environment.NewLine, results);

        return new TranscriptMessage(message.Role.Value, described, toolCalls);
    }

    /// <summary>
    /// How long the tools of one step were entitled to take, for the barrier's arming deadline
    /// (workplan task 92).
    /// <para>
    /// Keyed to the call rather than to a constant: <c>launch_app</c> asks for its own clock and
    /// caps it at two minutes, and a cold build over a solution can outlast any number picked in
    /// the abstract. What the deadline is guarding against is a stale armed barrier firing against
    /// a ledger it no longer describes - not a tool that legitimately took a while.
    /// </para>
    /// </summary>
    private TimeSpan ToolAllowance(IReadOnlyList<ToolInvocation> invocations)
    {
        TimeSpan declared = TimeSpan.Zero;

        foreach (ToolInvocation invocation in invocations)
        {
            if (invocation.Arguments?.GetValueOrDefault("timeoutSeconds") is { } value &&
                double.TryParse(value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double seconds) &&
                seconds > 0)
            {
                TimeSpan asked = TimeSpan.FromSeconds(seconds);
                if (asked > declared)
                {
                    declared = asked;
                }
            }
        }

        return declared > TimeSpan.Zero
            ? declared
            : TimeSpan.FromMilliseconds(_supervision.ArmingDeadlineMs);
    }

    /// <summary>
    /// A verdict as the worker reads it (workplan task 93). The forbidden list leads, because it is
    /// the durable half: the reason is one sentence of advice and the list is the mechanism.
    /// </summary>
    private static string Describe(SupervisorVerdict verdict)
    {
        StringBuilder text = new();
        text.Append("Supervision: ");
        text.Append(verdict.Kind switch
        {
            SupervisorVerdictKind.Redirect =>
                "this run has been going over the same ground. Change approach rather than repeating it. ",
            SupervisorVerdictKind.EnrichContext =>
                "this run looks to be missing something it cannot work out from the tree in front of it. ",
            _ => string.Empty,
        });

        text.Append(verdict.Reason);

        if (verdict.Forbid is { Count: > 0 } forbid)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"\nAlready tried in this run, and not working: {string.Join("; ", forbid)}.");
        }

        return text.ToString();
    }

    /// <summary>
    /// One arm-and-release as the transcript keeps it (workplan task 95). Both predicate states go
    /// with it: the releases that cost nothing are the ones the design is built around, and a
    /// record that kept only the interventions would make the cheap half invisible.
    /// </summary>
    private static StepSupervisionRecord? Describe(SupervisionOutcome? outcome) =>
        outcome is null
            ? null
            : new StepSupervisionRecord(
                outcome.TriggerId,
                outcome.Release.ToString(),
                outcome.WaitedMs,
                outcome.Before,
                outcome.After)
            {
                Verdict = outcome.Verdict?.Kind.ToString(),
                Reason = outcome.Verdict?.Reason,
                Forbid = outcome.Verdict?.Forbid,
                Model = outcome.Verdict?.Model,
            };

    private static ToolCallRecord Describe(ToolInvocation invocation) =>
        new(
            invocation.CallId,
            invocation.ToolName,
            invocation.Arguments,
            invocation.Status.ToString(),
            invocation.IsValid,
            invocation.Duration.TotalMilliseconds,
            Serialise(invocation.Result),
            invocation.ErrorMessage,
            invocation.Summary,
            invocation.Hint)
        {
            OutcomeOk = invocation.OutcomeOk,
            ServedFromCache = invocation.ServedFromCache,
        };

    private static string? Serialise(object? result)
    {
        switch (result)
        {
            case null:
                return null;

            case JsonElement element:
                return element.GetRawText();

            default:
                try
                {
                    return JsonSerializer.Serialize(result, ToolFunctionFactory.SerializerOptions);
                }
                catch (NotSupportedException)
                {
                    return result.ToString();
                }
        }
    }

    /// <summary>One climb's outcome: what to log, what - if anything - to tell the model, and the
    /// test rung itself when one ran, which the sentry counts and the record cannot carry.</summary>
    private sealed record StepVerification(
        StepVerificationRecord Record,
        string? Message,
        RungResult? Tests = null);

    /// <summary>Per-step scratch state, kept out of the loop body so it stays readable.</summary>
    private sealed record StepContext(
        AgentRunRequest Request,
        string Role,
        int Index,
        DateTimeOffset StartedAt,
        IReadOnlyDictionary<string, object?>? RequestProperties,
        string? Checkpoint = null)
    {
        public IReadOnlyList<ChatMessage>? Prompt { get; init; }

        /// <summary>The reasoning level the role was asked at, by name.</summary>
        public string? ReasoningLevel { get; init; }

        /// <summary>The level as said on the wire, or null when nothing was said.</summary>
        public string? ReasoningRequest { get; init; }

        public AssembledContext? Context { get; init; }
    }
}
