namespace GlassCoder.Core.Supervision;

/// <summary>
/// The trajectory conditions this harness can recognise, by name (workplan task 91).
/// <para>
/// The names are stable and greppable across runs for the reason
/// <c>StepCritiqueRecord.EvidenceUnchanged</c> is recorded rather than acted on: a question about
/// many runs - <em>do these conditions actually predict failure?</em> - cannot be asked at all
/// unless the fact is on disk. Three of the five are rules <c>RunProgressSentry</c> has enforced
/// for months and never counted.
/// </para>
/// </summary>
public static class SupervisionTrigger
{
    /// <summary>A whole step of calls that all repeated earlier ones, with nothing applied.</summary>
    public const string RepeatCall = "REPEAT_CALL";

    /// <summary>The same call failing the same way, counting attempts either side of other work.</summary>
    public const string SameError = "SAME_ERROR";

    /// <summary>Verification re-confirming what the run already knew, or failing identically again.</summary>
    public const string FlatVerify = "FLAT_VERIFY";

    /// <summary>One file written repeatedly without the verification verdict moving.</summary>
    public const string FileChurn = "FILE_CHURN";

    /// <summary>Most of the token budget spent without the tree ever having verified green.</summary>
    public const string BudgetBurn = "BUDGET_BURN";

    /// <summary>One file read over and over with nothing applied between the reads.</summary>
    public const string PathReread = "PATH_REREAD";
}

/// <summary>
/// Detector thresholds (workplan task 91).
/// <para>
/// Configuration rather than constants, and the numbers below are <strong>starting points to be
/// tuned against the frozen task set</strong>, not recommendations. A threshold that arrives as a
/// constant is a threshold nobody ever tunes.
/// </para>
/// <para>
/// The three that mirror rules <c>RunProgressSentry</c> already enforces deliberately keep the
/// sentry's own values, so naming and counting them changes no behaviour. Making the tally
/// additive is what lets the tally be trusted as evidence about the runs that already happened.
/// </para>
/// </summary>
public sealed class SupervisionOptions
{
    /// <summary>Configuration section these options bind from.</summary>
    public const string SectionName = "GlassCoder:Supervision";

    /// <summary>
    /// Writes to one path, with the verification verdict unchanged between them, before
    /// <see cref="SupervisionTrigger.FileChurn"/> fires. Distinct from a re-read: the sentry
    /// already counts reads of an unchanged file, and a file written four times to no effect is a
    /// different failure from a file read four times.
    /// </summary>
    public int FileChurnWrites { get; set; } = 3;

    /// <summary>
    /// Fraction of the token budget that may be spent with no climb ever having passed before
    /// <see cref="SupervisionTrigger.BudgetBurn"/> fires. <c>IsRunningOutOfSteps</c> does not say
    /// this: it counts steps remaining and knows nothing about whether the tree has ever verified.
    /// </summary>
    public double BudgetBurnFraction { get; set; } = 0.6;

    /// <summary>Whether the two detectors this harness did not already have are counted at all.</summary>
    public bool DetectFileChurn { get; set; } = true;

    /// <inheritdoc cref="DetectFileChurn" />
    public bool DetectBudgetBurn { get; set; } = true;

    /// <summary>
    /// Whether the barrier arms at all (workplan task 92). Off leaves the loop byte-for-byte the
    /// loop it was; the detectors above still count, because counting is what decides whether any
    /// of this is worth switching on.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// How long a deliberation may take before the worker is released without one. On expiry the
    /// barrier releases and logs a miss rather than waiting longer: a supervisor that can stall the
    /// worker indefinitely is worse than no supervisor.
    /// </summary>
    public int BarrierTimeoutMs { get; set; } = 30_000;

    /// <summary>
    /// The fallback allowance for an in-flight tool that does not declare its own timeout. The real
    /// deadline is the tool's own entitlement plus <see cref="BarrierTimeoutMs"/> - a constant here
    /// would expire on legitimate work, since a cold build over a solution can outlast any number
    /// somebody picks in the abstract.
    /// </summary>
    public int ArmingDeadlineMs { get; set; } = 600_000;

    /// <summary>
    /// How often one run may be interrupted. On exhaustion the barrier says so once and stops
    /// supervising - a cap that keeps detecting in silence cannot be told from a detector that
    /// stopped working.
    /// </summary>
    public int MaxInterventionsPerRun { get; set; } = 5;

    /// <summary>
    /// Steps of quiet after an intervention on one condition before that condition may interrupt
    /// again (workplan task 93).
    /// <para>
    /// Detectors run against history and history changes slowly, so a condition true at step 12 is
    /// very likely still true at 13. The sentry's own discipline is to suppress per <em>subject</em>
    /// rather than for a fixed number of steps, and both are kept: the subject rule is what stops a
    /// second opinion about the same file, and this is what stops a storm about a run that is
    /// genuinely stuck.
    /// </para>
    /// </summary>
    public int PerTriggerCooldownSteps { get; set; } = 3;
}
