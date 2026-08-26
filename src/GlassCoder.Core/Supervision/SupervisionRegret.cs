using GlassCoder.Core.Diagnostics;

namespace GlassCoder.Core.Supervision;

/// <summary>What a set of runs says about whether supervision earned its place (workplan task 96).</summary>
/// <param name="Runs">Runs considered.</param>
/// <param name="SupervisedRuns">How many of them were supervised.</param>
/// <param name="Interventions">Interventions across them - a verdict that asked for something.</param>
/// <param name="InterventionsOnRunsThatPassed">
/// How many of those fired on runs that went on to pass. The numerator of regret.
/// </param>
/// <param name="Regret">
/// The share of interventions that fired on runs which succeeded anyway. Null when nothing
/// intervened, because a rate over no interventions is not zero - it is unmeasured.
/// </param>
/// <param name="Complied">
/// Interventions the worker's next action honoured, out of those that asked for something specific.
/// </param>
/// <param name="Compliance">Complied over asked, or null when nothing asked.</param>
public sealed record SupervisionScore(
    int Runs,
    int SupervisedRuns,
    int Interventions,
    int InterventionsOnRunsThatPassed,
    double? Regret,
    int Complied,
    double? Compliance);

/// <summary>
/// The measurement that decides the feature (workplan task 96,
/// <c>docs/NewFeatures/glasscoder-supervisor-spec.md</c> §10.1).
/// <para>
/// <strong>Regret is the number.</strong> A supervisor with good precision on genuinely stuck runs
/// and poor precision overall makes the system worse while looking busy in the transcript - which
/// is exactly what a pane full of interventions would hide. What has to be counted is the share of
/// interventions that fired on runs which would have succeeded anyway.
/// </para>
/// <para>
/// <strong>Compliance is first-class</strong>, because the two available verdicts are the two the
/// worker may ignore. Sustained low compliance is not a prompt to rewrite; it is the trigger for
/// escalation - <c>ENRICH_CONTEXT</c> first, then <c>BACKTRACK</c> behind a per-iteration
/// checkpoint, then <c>ABORT</c> - and it cannot be a trigger for anything while it is unmeasured.
/// </para>
/// <para>
/// <strong>What this cannot do on its own.</strong> <c>RunProgressSentry</c> already intervenes, so
/// a supervised arm against an unsupervised one is supervisor+sentry against sentry. Any conclusion
/// drawn from these numbers has to say so, and separating the two means a sentry-off arm - which
/// task 91's counters are what make answerable.
/// </para>
/// </summary>
public static class SupervisionRegret
{
    /// <summary>
    /// Scores a set of runs. A run counts as passed on its oracle verdict where it has one, and on
    /// having completed where it does not - stated rather than hidden, because "completed" is a
    /// weaker claim than "passed" and the difference is the whole of what a suite is for.
    /// </summary>
    /// <param name="runs">One entry per run: its interventions, whether it was supervised, and how it ended.</param>
    public static SupervisionScore Score(IReadOnlyList<SupervisedRun> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);

        int supervised = 0;
        int intervened = 0;
        int onPassing = 0;
        int asked = 0;
        int complied = 0;

        foreach (SupervisedRun run in runs)
        {
            if (run.Supervised)
            {
                supervised++;
            }

            foreach (SupervisionIntervention intervention in run.Interventions)
            {
                if (!intervention.Intervened)
                {
                    continue;
                }

                intervened++;
                if (run.Passed)
                {
                    onPassing++;
                }

                if (intervention.Forbid is { Count: > 0 })
                {
                    asked++;
                    if (Complied(intervention, run.Steps))
                    {
                        complied++;
                    }
                }
            }
        }

        return new SupervisionScore(
            runs.Count,
            supervised,
            intervened,
            onPassing,
            intervened == 0 ? null : (double)onPassing / intervened,
            complied,
            asked == 0 ? null : (double)complied / asked);
    }

    /// <summary>
    /// Whether the worker's next action honoured a forbidden list.
    /// <para>
    /// Read off what the next step actually called rather than off what it said: an agent that
    /// agrees in prose and edits the same file again has not complied. A forbidden entry matches
    /// when the next step names it as the subject of a call, which is the identity the ledger gave
    /// the supervisor in the first place - so the thing being measured is the thing that was asked.
    /// </para>
    /// </summary>
    private static bool Complied(SupervisionIntervention intervention, IReadOnlyList<StepRecord> steps)
    {
        StepRecord? next = steps.FirstOrDefault(step => step.StepIndex == intervention.Step + 1);
        if (next is null)
        {
            // Nothing followed it. Not a breach, and not compliance either - but a run that ended
            // on the advice is the case where the advice cost nothing, so it counts as honoured.
            return true;
        }

        IReadOnlyList<SupervisorLedgerRow> rows = SupervisorLedger.Project([next]);
        foreach (string forbidden in intervention.Forbid ?? [])
        {
            if (rows.Any(row =>
                    string.Equals(row.Subject?.Trim(), forbidden, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(row.FailureSignature, forbidden, StringComparison.Ordinal)))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>One run, as the scoring reads it (workplan task 96).</summary>
/// <param name="Supervised">Whether the barrier armed in it at all.</param>
/// <param name="Passed">Whether it succeeded - the oracle where there is one, completion otherwise.</param>
/// <param name="Steps">Its steps, for reading what followed an intervention.</param>
/// <param name="Interventions">What the barrier did in it.</param>
public sealed record SupervisedRun(
    bool Supervised,
    bool Passed,
    IReadOnlyList<StepRecord> Steps,
    IReadOnlyList<SupervisionIntervention> Interventions);
