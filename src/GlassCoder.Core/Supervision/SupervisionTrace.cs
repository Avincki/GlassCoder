using System.Text.Json;
using System.Text.Json.Serialization;
using GlassCoder.Core.Diagnostics;

namespace GlassCoder.Core.Supervision;

/// <summary>
/// One intervention as the measurement needs it (workplan task 96).
/// </summary>
/// <param name="RunId">The run it happened in.</param>
/// <param name="Step">The step whose tool boundary it was.</param>
/// <param name="TriggerId">The condition that armed the barrier.</param>
/// <param name="Before">What held before the tool ran.</param>
/// <param name="After">What held once its result was in the ledger.</param>
/// <param name="Release">Why the worker was let go.</param>
/// <param name="Verdict">The verdict word, when anything was asked and answered.</param>
/// <param name="Reason">The one sentence it gave.</param>
/// <param name="Forbid">What it wrote into the pinned block.</param>
/// <param name="Model">The model that answered, by the identity the server gave.</param>
/// <param name="WaitedMs">How long the worker was actually held.</param>
public sealed record SupervisionIntervention(
    string RunId,
    int Step,
    string TriggerId,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After,
    string Release,
    string? Verdict,
    string? Reason,
    IReadOnlyList<string>? Forbid,
    string? Model,
    double WaitedMs)
{
    /// <summary>Whether the predicate survived the tool that ran after it armed.</summary>
    [JsonIgnore]
    public bool SurvivedRevalidation => After.Contains(TriggerId, StringComparer.Ordinal);

    /// <summary>Whether anything was actually asked of a model.</summary>
    [JsonIgnore]
    public bool Deliberated => Verdict is not null ||
        string.Equals(Release, nameof(SupervisionRelease.NothingToSay), StringComparison.Ordinal);

    /// <summary>Whether it asked the worker to do anything at all.</summary>
    [JsonIgnore]
    public bool Intervened =>
        Verdict is not null && !string.Equals(Verdict, nameof(SupervisorVerdictKind.Continue), StringComparison.Ordinal);
}

/// <summary>
/// A run's interventions, read off its steps and replayable back onto them (workplan task 96).
/// <para>
/// <strong>Why a trace exists at all.</strong> Barrier timing depends on latency, so a supervised
/// run is not reproducible the way an unsupervised one is: the on/off delta acquires a noise band
/// that may exceed the effect being measured, and supervised results stop being comparable across
/// builds. Replaying a recorded trace at its recorded step indices makes a worker regression
/// testable against a fixed supervisor - the same problem the retrieval cache solves for
/// retrieval, and the reason the mechanism is worth having once rather than twice.
/// </para>
/// </summary>
public static class SupervisionTrace
{
    private static readonly JsonSerializerOptions Format =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Reads a run's interventions off the steps that recorded them.</summary>
    /// <param name="runId">The run these steps belong to.</param>
    /// <param name="steps">The run's steps, in order.</param>
    public static IReadOnlyList<SupervisionIntervention> Read(string runId, IReadOnlyList<StepRecord> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        return
        [
            .. steps
                .Where(step => step.Supervision is not null)
                .Select(step => new SupervisionIntervention(
                    runId,
                    step.StepIndex,
                    step.Supervision!.TriggerId,
                    step.Supervision.Before,
                    step.Supervision.After,
                    step.Supervision.Release,
                    step.Supervision.Verdict,
                    step.Supervision.Reason,
                    step.Supervision.Forbid,
                    step.Supervision.Model,
                    step.Supervision.WaitedMs)),
        ];
    }

    /// <summary>Writes a trace out, for a later run to be measured against.</summary>
    public static string Write(IReadOnlyList<SupervisionIntervention> interventions) =>
        JsonSerializer.Serialize(interventions, Format);

    /// <summary>Reads a trace back. An unreadable file is no trace rather than a broken run.</summary>
    public static IReadOnlyList<SupervisionIntervention> Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<SupervisionIntervention>>(json, Format) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>
/// A supervisor that says what a recorded run said, at the steps it said it (workplan task 96).
/// <para>
/// Deterministic and free: no endpoint, no tokens, no latency. A worker regression can then be
/// tested against a fixed supervisor trace, and two identical replayed runs produce identical
/// traces - which is the property a supervised ablation arm needs and cannot otherwise have.
/// </para>
/// <para>
/// A step the trace does not cover answers nothing, which the barrier treats exactly as it treats
/// a timeout. That is deliberate: a replay that invented a verdict for a step the recording never
/// reached would be a different experiment wearing the recording's name.
/// </para>
/// </summary>
public sealed class ReplaySupervisor : ISupervisor
{
    private readonly Dictionary<int, SupervisionIntervention> _byStep;

    /// <summary>Creates a supervisor over one recorded trace.</summary>
    /// <param name="trace">The interventions to replay, keyed by the step they happened at.</param>
    public ReplaySupervisor(IReadOnlyList<SupervisionIntervention> trace)
    {
        ArgumentNullException.ThrowIfNull(trace);

        _byStep = trace
            .Where(intervention => intervention.Verdict is not null)
            .GroupBy(intervention => intervention.Step)
            .ToDictionary(group => group.Key, group => group.Last());
    }

    /// <inheritdoc />
    public bool Enabled => true;

    /// <summary>Every step the trace has something to say at.</summary>
    public IReadOnlyCollection<int> Steps => _byStep.Keys;

    /// <inheritdoc />
    public Task<SupervisorVerdict?> DeliberateAsync(SupervisorRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_byStep.TryGetValue(request.Step, out SupervisionIntervention? recorded) ||
            recorded.Verdict is not { } word)
        {
            return Task.FromResult<SupervisorVerdict?>(null);
        }

        SupervisorVerdictKind kind = word switch
        {
            nameof(SupervisorVerdictKind.Redirect) => SupervisorVerdictKind.Redirect,
            nameof(SupervisorVerdictKind.EnrichContext) => SupervisorVerdictKind.EnrichContext,
            _ => SupervisorVerdictKind.Continue,
        };

        return Task.FromResult<SupervisorVerdict?>(
            new SupervisorVerdict(kind, recorded.Reason ?? string.Empty, recorded.Forbid)
            {
                Model = recorded.Model,
            });
    }
}
