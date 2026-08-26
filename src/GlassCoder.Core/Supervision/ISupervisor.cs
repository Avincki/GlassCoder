namespace GlassCoder.Core.Supervision;

/// <summary>What a supervisor may say (workplan task 93).</summary>
public enum SupervisorVerdictKind
{
    /// <summary>Nothing needs saying. No injection; the outcome is logged and the worker goes on.</summary>
    Continue,

    /// <summary>The approach has been tried and has not worked. What was tried is written down.</summary>
    Redirect,

    /// <summary>The run is missing something it cannot derive from the tree in front of it.</summary>
    EnrichContext,
}

/// <summary>
/// One deliberation's answer (workplan task 93).
/// <para>
/// A closed set, because a closed set cannot hallucinate a tool name, is trivially loggable, and
/// makes intervention quality measurable. Free-form advice appended to a worker's context is the
/// version of this that fails quietly - it looks busy in the transcript and cannot be scored.
/// </para>
/// </summary>
/// <param name="Kind">Which of the three things it is saying.</param>
/// <param name="Reason">
/// One short sentence for the operator and the record. Advice, and named as such: the durable half
/// of a <see cref="SupervisorVerdictKind.Redirect"/> is <paramref name="Forbid"/>, because this
/// repository's standing rule is that asking a model to do the right thing is not a mechanism.
/// </param>
/// <param name="Forbid">
/// Approaches this run has already tried, by the identity the ledger gave them - a path, a rung, a
/// failure signature. Written into the pinned block, where compaction cannot take it.
/// </param>
public sealed record SupervisorVerdict(
    SupervisorVerdictKind Kind,
    string Reason,
    IReadOnlyList<string>? Forbid = null)
{
    /// <summary>
    /// The model the server said answered, which is the checkpoint where it names one and the
    /// alias only where it does not.
    /// <para>
    /// Recorded because an alias is indirection: repoint it on the server and every
    /// supervised/unsupervised comparison in the harness silently changes meaning while the
    /// configuration file still reads <c>"supervisor"</c>. The same reason
    /// <c>StepRecord.ModelCheckpoint</c> exists separately from <c>ModelId</c>.
    /// </para>
    /// </summary>
    public string? Model { get; init; }
}

/// <summary>What a deliberation is given (workplan task 93).</summary>
/// <param name="RunId">The run being supervised.</param>
/// <param name="Step">The step whose tool boundary this is.</param>
/// <param name="TriggerId">The condition that armed the barrier - see <see cref="SupervisionTrigger"/>.</param>
/// <param name="Ledger">
/// The run as <see cref="SupervisorLedger"/> is willing to describe it: paths, outcomes, cache
/// flags and failure signatures, and no line of source.
/// </param>
public sealed record SupervisorRequest(string RunId, int Step, string TriggerId, string Ledger);

/// <summary>
/// Whatever sits behind <see cref="SupervisionBarrier"/> and answers when a condition survives
/// revalidation.
/// <para>
/// A seam rather than a class so the barrier can be built, deadlocked against and measured with
/// nothing behind it (workplan task 92) before anything is asked of a model (workplan task 93). The
/// implementation may take as long as it likes; the barrier owns the deadline.
/// </para>
/// </summary>
public interface ISupervisor
{
    /// <summary>Whether this supervisor is configured and willing to answer.</summary>
    bool Enabled { get; }

    /// <summary>
    /// Judges one trajectory. Returns null when it has nothing usable to say - which the barrier
    /// treats exactly as it treats a timeout: release, and log.
    /// </summary>
    Task<SupervisorVerdict?> DeliberateAsync(SupervisorRequest request, CancellationToken cancellationToken);
}
