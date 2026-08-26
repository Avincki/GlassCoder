using GlassCoder.Core.Metrics;
using Microsoft.Extensions.AI;

namespace GlassCoder.Core.Agent;

/// <summary>Why the loop stopped.</summary>
public enum AgentStopReason
{
    /// <summary>The model answered without calling a tool: the goal is met as far as it is concerned.</summary>
    Completed,

    /// <summary>The step limit tripped.</summary>
    StepLimit,

    /// <summary>The token budget tripped.</summary>
    TokenLimit,

    /// <summary>The wall-clock limit tripped.</summary>
    TimeLimit,

    /// <summary>The cost budget tripped.</summary>
    CostLimit,

    /// <summary>Too many consecutive tool calls failed to parse or bind.</summary>
    ToolFailureLimit,

    /// <summary>
    /// The same tool failed the same way too many times running.
    /// <para>
    /// Distinct from <see cref="ToolFailureLimit"/>, which counts calls the registry could not
    /// bind. These calls bind and execute perfectly - they are simply unsatisfiable, and the
    /// agent has stopped learning anything from repeating them. A run once spent seventeen
    /// consecutive steps on one such call while tool-call validity read 100%.
    /// </para>
    /// </summary>
    RepeatedToolFailure,

    /// <summary>
    /// The same call kept succeeding with the same answer while nothing changed.
    /// <para>
    /// The mirror image of <see cref="RepeatedToolFailure"/>: run 21f25fea cycled three
    /// read-only calls for twenty-five steps, every one succeeding with a byte-identical
    /// result, and tool-call validity read 100% all the way to the step limit. A repeated
    /// identical question with a repeated identical answer is not progress either.
    /// </para>
    /// </summary>
    Stalled,

    /// <summary>
    /// The model ran into its output-token ceiling twice without producing a tool call.
    /// <para>
    /// Not <see cref="Completed"/>, which is what it used to read as. Run b1b9763c spent its
    /// whole <c>MaxOutputTokens</c> on step 0 - a reasoning model thinking the entire task
    /// through - and came back with an empty message and <c>finish_reason: length</c>; the loop
    /// saw "no tool call", called the goal met, and recorded a green run with no edits. A reply
    /// the ceiling cut off is not an answer. The first cut is sent back as a nudge to act in
    /// fewer tokens; a second is this stop, so the record says what happened instead of
    /// "done".
    /// </para>
    /// </summary>
    OutputTruncated,

    /// <summary>The caller cancelled the run.</summary>
    Cancelled,

    /// <summary>
    /// The model call itself failed.
    /// <para>
    /// The coarsest reason on the list, and deliberately so: a closed port, a name that stopped
    /// resolving, a timeout, a rejected key and a 400 from the server's validator are one enum
    /// value and five different fixes. Which one it was lives in <see cref="AgentRunResult.Error"/>,
    /// written by <c>ModelCallFailure.Describe</c> - a caller that shows this reason without that
    /// text has told the reader only that something went wrong.
    /// </para>
    /// </summary>
    ModelError,
}

/// <summary>One task handed to the loop.</summary>
public sealed record AgentRunRequest
{
    /// <summary>Identifies the task, for cross-run comparison in the metrics store.</summary>
    public required string TaskId { get; init; }

    /// <summary>What the agent is asked to do.</summary>
    public required string Goal { get; init; }

    /// <summary>Run identifier. Generated when not supplied.</summary>
    public string RunId { get; init; } = Guid.NewGuid().ToString("n");

    /// <summary>Served role to drive. Falls back to the configured role.</summary>
    public string? Role { get; init; }

    /// <summary>
    /// Which critic judges this run - rung 6 during it, and the review after it. Null takes the
    /// configured default.
    /// <para>
    /// Fixed before the first step on purpose. A critic that could be swapped mid-run would make
    /// the run two arms and its metrics unattributable, so the choice is part of the request and
    /// is recorded in the transcript alongside everything else the run was.
    /// </para>
    /// </summary>
    public string? CriticRole { get; init; }

    /// <summary>
    /// Whether this run is supervised: the barrier arms at its tool boundaries and a supervisor may
    /// interrupt it (workplan task 94).
    /// <para>
    /// On the request for the reason <see cref="CriticRole"/> is. Supervision changes what the run
    /// <em>does</em> - which models it addresses, what reaches its context, how many steps it takes
    /// - so a switch that could be flipped mid-run would make one run two arms and its metrics
    /// unattributable. Read once, when the run starts.
    /// </para>
    /// <para>
    /// Deliberately not in <c>IConfiguration</c>: everything there is hashed into the provenance
    /// stamp, so an operator's checkbox living in it would relabel every arm and make the runs
    /// either side incomparable. The <em>settings</em> - thresholds, deadlines, the supervisor's
    /// endpoint - do belong in the hash, because they genuinely change what a supervised run is.
    /// <c>GlassCoder:Supervision:Enabled</c> is the configuration lever that supervises every run,
    /// which is what an ablation arm needs; this is the one that supervises this one.
    /// </para>
    /// </summary>
    public bool Supervised { get; init; }

    /// <summary>System prompt override. Falls back to the configured prompt.</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>Per-run limit overrides. Falls back to the configured limits.</summary>
    public AgentOptions? Limits { get; init; }

    /// <summary>
    /// Which attempt at this task this run is. 1 unless something re-ran the task.
    /// <para>
    /// Recorded because pass@1 is defined over first attempts (CLAUDE.md §11). A retry prompted
    /// by a critic's review is a second attempt, and a metrics store that cannot tell the two
    /// apart reports pass@2 under the name pass@1.
    /// </para>
    /// </summary>
    public int Attempt { get; init; } = 1;

    /// <summary>
    /// Whether the loop writes this run's metrics row itself. True for every ordinary run.
    /// <para>
    /// Set false only by a caller that will write a richer row for the same run - the workplan
    /// runner, which knows the oracle's verdict where the loop does not. Two rows for one run is
    /// not merely redundant: a consumer that sums steps or tokens per task counts both, and
    /// GlassContext's workplan importer does exactly that.
    /// </para>
    /// </summary>
    public bool RecordMetrics { get; init; } = true;
}

/// <summary>Everything one run produced.</summary>
public sealed record AgentRunResult
{
    /// <summary>Run identifier.</summary>
    public required string RunId { get; init; }

    /// <summary>Task identifier.</summary>
    public required string TaskId { get; init; }

    /// <summary>The goal the run was given, so a reviewer can judge the result against the ask.</summary>
    public string? Goal { get; init; }

    /// <summary>The critic this run asked for, carried so the review uses the same oracle.</summary>
    public string? CriticRole { get; init; }

    /// <summary>Which attempt at the task this was. 1 unless something re-ran it.</summary>
    public int Attempt { get; init; } = 1;

    /// <summary>Why the loop stopped.</summary>
    public required AgentStopReason StopReason { get; init; }

    /// <summary>Completed loop iterations.</summary>
    public required int Steps { get; init; }

    /// <summary>The model's last text response, if it produced one.</summary>
    public string? FinalText { get; init; }

    /// <summary>
    /// What the run actually executed, counted, for the sentence the operator reads beside the
    /// run's own account of itself (workplan task 88). Null when the run executed none of the
    /// things this counts. See <see cref="Diagnostics.RunLedger"/>.
    /// </summary>
    public string? Ledger { get; init; }

    /// <summary>
    /// The trajectory conditions the harness recognised, by name and count (workplan task 91).
    /// Null when it recognised none. See <see cref="Supervision.SupervisionTrigger"/>.
    /// </summary>
    public IReadOnlyDictionary<string, int>? Triggers { get; init; }

    /// <summary>Prompt tokens across the run.</summary>
    public long InputTokens { get; init; }

    /// <summary>Completion tokens across the run.</summary>
    public long OutputTokens { get; init; }

    /// <summary>Total tokens across the run.</summary>
    public long TotalTokens { get; init; }

    /// <summary>Estimated spend from the per-role token prices.</summary>
    public decimal EstimatedCostUsd { get; init; }

    /// <summary>Wall-clock for the run.</summary>
    public required TimeSpan Elapsed { get; init; }

    /// <summary>Tool calls the model issued.</summary>
    public int ToolCallsTotal { get; init; }

    /// <summary>Tool calls that parsed and executed.</summary>
    public int ToolCallsValid { get; init; }

    /// <summary>
    /// Tool-call validity rate - the single best early diagnostic for a weak model
    /// (CLAUDE.md §11). One when no tool call was attempted.
    /// </summary>
    public double ToolCallValidityRate => ToolCallsTotal == 0 ? 1d : (double)ToolCallsValid / ToolCallsTotal;

    /// <summary>The full message history, for the UI and for tests.</summary>
    public required IReadOnlyList<ChatMessage> Messages { get; init; }

    /// <summary>Failure detail when <see cref="StopReason"/> is <see cref="AgentStopReason.ModelError"/>.</summary>
    public string? Error { get; init; }

    /// <summary>
    /// What the run measured (CLAUDE.md §11). Carried on the result so a caller that knows the
    /// oracle verdict - a checkpoint, an ablation arm - can record the same numbers with pass@1
    /// filled in, rather than recomputing them and getting a subtly different answer.
    /// </summary>
    public RunMetrics? Metrics { get; init; }

    /// <summary>Whether the run ended by the model deciding it was done.</summary>
    public bool RanToCompletion => StopReason == AgentStopReason.Completed;
}
