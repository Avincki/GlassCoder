using System;
using System.Collections.Generic;
using GlassCoder.Core.Diagnostics;
using GlassCoder.Core.Supervision;
using GlassCoder.Wpf.ViewModels;

namespace GlassCoder.Wpf.Tests;

/// <summary>
/// The supervisor on screen (workplan task 95).
/// <para>
/// It calls no tool, so without a row of its own it is an actor the transcript cannot show - the
/// gap the critic row already fills. And a run held at the barrier with nothing on screen is an
/// application that looks hung.
/// </para>
/// </summary>
public sealed class SupervisionSurfaceTests
{
    [Fact]
    public void An_intervention_is_attributed_to_the_supervisor_and_names_its_trigger()
    {
        StepRowViewModel row = new(
            Step(Supervision(SupervisionRelease.Deliberated, "REDIRECT")), DateTimeOffset.UnixEpoch);

        row.Tools.ShouldContain("supervisor.redirect on SAME_ERROR");
        row.IsSupervised.ShouldBeTrue();
    }

    [Fact]
    public void A_release_that_cost_nothing_is_shown_too_and_is_not_an_intervention()
    {
        // The cheap half is most of the design: a condition the tool answered releases for zero
        // tokens, and a pane that showed only the interventions would make the mechanism that
        // matters invisible.
        StepRowViewModel row = new(
            Step(Supervision(SupervisionRelease.ClearedOnRevalidation, verdict: null)), DateTimeOffset.UnixEpoch);

        row.Tools.ShouldContain("supervisor.released ClearedOnRevalidation on SAME_ERROR");
        row.IsSupervised.ShouldBeFalse("nothing was asked and nothing was said");
    }

    [Fact]
    public void An_intervention_does_not_move_the_severity_filter()
    {
        // A fact about the step, not a complaint about it - the rule IsRetrieval already follows.
        StepRowViewModel row = new(
            Step(Supervision(SupervisionRelease.Deliberated, "REDIRECT")), DateTimeOffset.UnixEpoch);

        row.Severity.ShouldBe("info");
    }

    [Fact]
    public void A_step_of_an_unsupervised_run_is_the_row_it_always_was()
    {
        StepRowViewModel row = new(Step(null), DateTimeOffset.UnixEpoch);

        row.IsSupervised.ShouldBeFalse();
        row.Tools.ShouldNotContain("supervisor");
    }

    [Fact]
    public void The_pause_is_visible_while_the_worker_is_held_and_gone_afterwards()
    {
        SupervisionPresence presence = new();

        presence.Waiting.ShouldBeFalse();

        using (presence.Hold(SupervisionTrigger.FileChurn))
        {
            presence.Waiting.ShouldBeTrue();
            presence.Trigger.ShouldBe(SupervisionTrigger.FileChurn);
        }

        presence.Waiting.ShouldBeFalse();
        presence.Trigger.ShouldBeNull();
    }

    [Fact]
    public void Entering_and_leaving_the_barrier_both_say_so()
    {
        SupervisionPresence presence = new();
        int changes = 0;
        presence.Changed += (_, _) => changes++;

        presence.Hold(SupervisionTrigger.SameError).Dispose();

        changes.ShouldBe(2);
    }

    private static StepSupervisionRecord Supervision(SupervisionRelease release, string? verdict) =>
        new(SupervisionTrigger.SameError, release.ToString(), 120, [SupervisionTrigger.SameError], [])
        {
            Verdict = verdict,
            Reason = verdict is null ? null : "That call has failed the same way three times.",
        };

    private static StepRecord Step(StepSupervisionRecord? supervision) => new()
    {
        RunId = "run-1",
        TaskId = "desktop",
        StepIndex = 4,
        Role = "worker",
        StartedAt = DateTimeOffset.UnixEpoch,
        Prompt = [],
        ToolCalls = [new ToolCallRecord("c1", "edit_file", null, "Succeeded", true, 4, null, null, "wrote it")],
        ModelLatencyMs = 1,
        StepLatencyMs = 1,
        Outcome = "continued",
        Supervision = supervision,
    };
}
