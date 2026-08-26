using GlassCoder.Core.Agent;
using GlassCoder.Core.Supervision;
using GlassCoder.Core.Verification;
using GlassCoder.Tools.Registry;

namespace GlassCoder.Core.Tests;

/// <summary>
/// The trajectory conditions this harness recognises, counted (workplan task 91).
/// <para>
/// Three of the five are rules <c>RunProgressSentry</c> has enforced for months without ever
/// counting, which is why "do these conditions predict a run that fails" has never been a question
/// anybody could answer from the logs. Naming and counting them must change no behaviour - that is
/// what makes the tally evidence about the runs that already happened rather than about a harness
/// that was altered to produce it.
/// </para>
/// </summary>
public sealed class SupervisionDetectorTests
{
    [Fact]
    public void The_same_failure_three_times_is_counted_once_under_its_name()
    {
        RunProgressSentry sentry = new();

        for (int i = 0; i < 3; i++)
        {
            sentry.ObserveStep([Failed("edit_file", "src/A.cs", "the anchor was not found")], changesApplied: false);
        }

        sentry.Triggers[SupervisionTrigger.SameError].ShouldBe(1);

        // And the nudge it was already raising is untouched: the count is an account of what the
        // harness noticed, not a second mechanism beside it.
        sentry.FailureNudge().ShouldNotBeNull();
    }

    [Fact]
    public void Three_stalled_steps_are_counted_as_one_repeat_call()
    {
        RunProgressSentry sentry = new();
        ToolInvocation read = Succeeded("read_file", "src/A.cs");

        sentry.ObserveStep([read], changesApplied: false);
        for (int i = 0; i < 3; i++)
        {
            sentry.ObserveStep([read], changesApplied: false);
        }

        sentry.Triggers[SupervisionTrigger.RepeatCall].ShouldBe(1);
    }

    [Fact]
    public void A_stretch_of_reused_verifications_is_flat_verify()
    {
        RunProgressSentry sentry = new();
        ToolInvocation cached = Succeeded("build", ".") with { ServedFromCache = true };

        sentry.ObserveStep([cached], changesApplied: false);
        sentry.ObserveStep([cached], changesApplied: false);

        sentry.Triggers[SupervisionTrigger.FlatVerify].ShouldBe(1);
    }

    /// <summary>
    /// The one detector in the specification this harness genuinely did not have.
    /// <para>
    /// A file written three times while the climb keeps landing on the same verdict is a model
    /// editing around a problem rather than at it - and every one of those edits honestly resets
    /// the stall counter, the failure counter and the repeat set, because a change really was
    /// applied. That is the blind spot, and nothing in the sentry could see it.
    /// </para>
    /// </summary>
    [Fact]
    public void A_file_written_three_times_without_the_verdict_moving_is_churn()
    {
        RunProgressSentry sentry = new();

        for (int i = 0; i < 3; i++)
        {
            sentry.ObserveStep([Succeeded("edit_file", "src/Pager.cs")], changesApplied: true);
            sentry.ObserveVerification(passed: false, failedRung: "UnitTests");
        }

        sentry.Triggers[SupervisionTrigger.FileChurn].ShouldBe(1);
    }

    [Fact]
    public void A_verdict_that_moved_means_the_edits_taught_the_run_something()
    {
        // Cleared by the verdict changing rather than by an edit landing, because an edit is
        // exactly what a churning run keeps producing.
        RunProgressSentry sentry = new();

        sentry.ObserveStep([Succeeded("edit_file", "src/Pager.cs")], changesApplied: true);
        sentry.ObserveVerification(passed: false, failedRung: "Compile");
        sentry.ObserveStep([Succeeded("edit_file", "src/Pager.cs")], changesApplied: true);
        sentry.ObserveVerification(passed: false, failedRung: "UnitTests");
        sentry.ObserveStep([Succeeded("edit_file", "src/Pager.cs")], changesApplied: true);
        sentry.ObserveVerification(passed: false, failedRung: "UnitTests");

        sentry.Triggers.ShouldNotContainKey(SupervisionTrigger.FileChurn);
    }

    [Fact]
    public void A_file_read_repeatedly_is_not_the_same_condition_as_a_file_written_repeatedly()
    {
        RunProgressSentry sentry = new();

        for (int i = 0; i < 4; i++)
        {
            sentry.ObserveStep([Succeeded("read_file", "src/Pager.cs")], changesApplied: false);
        }

        sentry.Triggers.ShouldContainKey(SupervisionTrigger.PathReread);
        sentry.Triggers.ShouldNotContainKey(SupervisionTrigger.FileChurn);
    }

    [Fact]
    public void Most_of_the_budget_spent_with_nothing_ever_green_is_budget_burn()
    {
        RunProgressSentry sentry = new();

        sentry.ObserveBudget(0.5);
        sentry.Triggers.ShouldNotContainKey(SupervisionTrigger.BudgetBurn);

        sentry.ObserveBudget(0.7);
        sentry.Triggers[SupervisionTrigger.BudgetBurn].ShouldBe(1);

        // Once per run: the condition holds for every step after it, and counting each of those
        // would make the tally a measure of how long the run went on.
        sentry.ObserveBudget(0.9);
        sentry.Triggers[SupervisionTrigger.BudgetBurn].ShouldBe(1);
    }

    [Fact]
    public void A_run_that_has_verified_green_is_not_burning_its_budget()
    {
        // The distinction IsRunningOutOfSteps cannot draw: it counts steps remaining and knows
        // nothing about whether the tree has ever verified.
        RunProgressSentry sentry = new();

        sentry.ObserveVerification(passed: true, failedRung: null);
        sentry.ObserveBudget(0.9);

        sentry.Triggers.ShouldNotContainKey(SupervisionTrigger.BudgetBurn);
    }

    [Fact]
    public void Thresholds_come_from_configuration_rather_than_from_constants()
    {
        RunProgressSentry sentry = new(new SupervisionOptions { FileChurnWrites = 2, BudgetBurnFraction = 0.9 });

        sentry.ObserveStep([Succeeded("edit_file", "src/A.cs")], changesApplied: true);
        sentry.ObserveVerification(passed: false, failedRung: "Compile");
        sentry.ObserveStep([Succeeded("edit_file", "src/A.cs")], changesApplied: true);
        sentry.ObserveVerification(passed: false, failedRung: "Compile");

        sentry.Triggers[SupervisionTrigger.FileChurn].ShouldBe(1);

        sentry.ObserveBudget(0.7);
        sentry.Triggers.ShouldNotContainKey(SupervisionTrigger.BudgetBurn);
    }

    [Fact]
    public void A_detector_switched_off_counts_nothing()
    {
        RunProgressSentry sentry = new(new SupervisionOptions { DetectFileChurn = false, DetectBudgetBurn = false });

        for (int i = 0; i < 5; i++)
        {
            sentry.ObserveStep([Succeeded("edit_file", "src/A.cs")], changesApplied: true);
            sentry.ObserveVerification(passed: false, failedRung: "Compile");
        }

        sentry.ObserveBudget(1.0);
        sentry.Triggers.ShouldBeEmpty();
    }

    [Fact]
    public void A_run_that_went_well_recognises_nothing()
    {
        RunProgressSentry sentry = new();

        sentry.ObserveStep([Succeeded("read_file", "src/A.cs")], changesApplied: false);
        sentry.ObserveStep([Succeeded("edit_file", "src/A.cs")], changesApplied: true);
        sentry.ObserveVerification(passed: true, failedRung: null);
        sentry.ObserveBudget(0.3);

        sentry.Triggers.ShouldBeEmpty();
    }

    private static ToolInvocation Succeeded(string tool, string path) => new()
    {
        CallId = "c1",
        ToolName = tool,
        Arguments = new Dictionary<string, object?> { ["path"] = path },
        Status = ToolCallStatus.Succeeded,
        Duration = TimeSpan.FromMilliseconds(5),
        Summary = $"{tool} on {path}",
        Result = null,
    };

    private static ToolInvocation Failed(string tool, string path, string error) => Succeeded(tool, path) with
    {
        Status = ToolCallStatus.Failed,
        ErrorMessage = error,
    };
}
