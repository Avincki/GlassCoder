using GlassCoder.Core.Provenance;
using GlassCoder.Tools.Planning;

namespace GlassCoder.Core.Diagnostics;

/// <summary>
/// The run-level companion to <see cref="StepRecord"/> (workplan task 11).
/// <para>
/// The steps alone describe what happened; this says what the run <em>was</em> - the goal, the
/// prompt it started from, and how it ended. Together they are what "a run is fully
/// reconstructable from the logs alone" means (CLAUDE.md §9).
/// </para>
/// </summary>
public sealed record RunRecord
{
    /// <summary>Run identifier, shared with every <see cref="StepRecord"/> of the run.</summary>
    public required string RunId { get; init; }

    /// <summary>Task identifier, for cross-run comparison.</summary>
    public required string TaskId { get; init; }

    /// <summary>Served role that drove the run.</summary>
    public required string Role { get; init; }

    /// <summary>
    /// The critic role the run was submitted with, when one was named. Recorded because it is
    /// part of what the run <em>was</em>: two runs of the same goal judged by different oracles
    /// are two arms, and a transcript that omits which one ran cannot say so.
    /// </summary>
    public string? CriticRole { get; init; }

    /// <summary>
    /// Whether this run was supervised (workplan task 94). Recorded for the reason
    /// <see cref="CriticRole"/> is: two runs of one goal, one supervised and one not, are two arms,
    /// and a transcript that omits which one ran cannot say so.
    /// </summary>
    public bool Supervised { get; init; }

    /// <summary>
    /// The reasoning level the worker role was asked at, by name, and - in
    /// <see cref="ReasoningRequest"/> - the words it was said in on the wire (HISTORY 2026-08-23).
    /// On the run record as well as on every step, so the transcript file says it where a reader
    /// of the run looks first, and a run cut short before its first step still says what it was
    /// going to be asked.
    /// </summary>
    public string? ReasoningLevel { get; init; }

    /// <inheritdoc cref="ReasoningLevel" />
    public string? ReasoningRequest { get; init; }

    /// <summary>Which attempt at the task this run was. 1 unless something re-ran it.</summary>
    public int Attempt { get; init; } = 1;

    /// <summary>The goal the agent was given.</summary>
    public string? Goal { get; init; }

    /// <summary>The system prompt in force, without which a transcript cannot be replayed.</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>When the run started.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When the run stopped.</summary>
    public required DateTimeOffset CompletedAt { get; init; }

    /// <summary>Why the loop stopped.</summary>
    public required string StopReason { get; init; }

    /// <summary>Completed loop iterations.</summary>
    public required int Steps { get; init; }

    /// <summary>The model's closing text, when it produced one.</summary>
    public string? FinalText { get; init; }

    /// <summary>
    /// What the run actually executed, counted: test executions and how many of them were cache
    /// hits, launches and how many typed into the window, edits applied (workplan task 88). Null
    /// for a run that did none of those, and for every run recorded before this was.
    /// <para>
    /// Persisted rather than derived, because the facts behind it do not survive the log: the
    /// transcript's copy of a tool result is redacted and capped, and a reused answer looks exactly
    /// like a fresh one once it is prose. See <see cref="RunLedger"/> for the runs this was written
    /// from.
    /// </para>
    /// </summary>
    public string? Ledger { get; init; }

    /// <summary>
    /// The trajectory conditions the harness recognised in this run, by name, with how many times
    /// each was recognised (workplan task 91). Null when it recognised none.
    /// <para>
    /// Recorded and not acted on, which is the whole point. Three of these rules have nudged the
    /// model for months and none has ever been counted, so "do these conditions predict a run that
    /// fails" has never been a question anybody could answer from the logs. It is now, and the
    /// answer decides whether the machinery above them is worth building. See
    /// <see cref="Supervision.SupervisionTrigger"/>.
    /// </para>
    /// </summary>
    public IReadOnlyDictionary<string, int>? Triggers { get; init; }

    /// <summary>Prompt tokens across the run.</summary>
    public required long InputTokens { get; init; }

    /// <summary>Completion tokens across the run.</summary>
    public required long OutputTokens { get; init; }

    /// <summary>Total tokens across the run.</summary>
    public required long TotalTokens { get; init; }

    /// <summary>Estimated spend from the per-role token prices.</summary>
    public required decimal EstimatedCostUsd { get; init; }

    /// <summary>Wall-clock for the run.</summary>
    public required double ElapsedMs { get; init; }

    /// <summary>Tool calls the model issued.</summary>
    public required int ToolCallsTotal { get; init; }

    /// <summary>Tool calls that parsed and executed.</summary>
    public required int ToolCallsValid { get; init; }

    /// <summary>Failure detail when the run ended in an error.</summary>
    public string? Error { get; init; }

    /// <summary>What produced this run, and whether its context was fresh (workplan task 35).</summary>
    public ProvenanceStamp? Provenance { get; init; }

    /// <summary>The plan as it stood when the run ended (workplan task 24).</summary>
    public IReadOnlyList<TodoItem>? Todos { get; init; }
}
