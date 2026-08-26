using GlassCoder.Core.Diagnostics;
using GlassCoder.Core.Supervision;

namespace GlassCoder.Core.Tests;

/// <summary>
/// Replay, and the metric that decides the feature (workplan task 96).
/// <para>
/// Regret is the number: the share of interventions that fired on runs which would have succeeded
/// anyway. A supervisor with good precision on genuinely stuck runs and poor precision overall
/// makes the system worse while looking busy in the transcript, and a pane full of interventions is
/// exactly what would hide that.
/// </para>
/// </summary>
public sealed class SupervisionMeasurementTests
{
    [Fact]
    public void A_runs_interventions_are_read_off_the_steps_that_recorded_them()
    {
        IReadOnlyList<SupervisionIntervention> trace = SupervisionTrace.Read(
            "run-1",
            [
                Step(0, null),
                Step(1, Cleared()),
                Step(2, Redirect(["src/Pager.cs"])),
            ]);

        trace.Count.ShouldBe(2);
        trace[0].SurvivedRevalidation.ShouldBeFalse();
        trace[0].Intervened.ShouldBeFalse();
        trace[1].Step.ShouldBe(2);
        trace[1].Intervened.ShouldBeTrue();
    }

    [Fact]
    public void A_trace_round_trips()
    {
        IReadOnlyList<SupervisionIntervention> trace =
            SupervisionTrace.Read("run-1", [Step(2, Redirect(["src/Pager.cs", "a3f10c22"]))]);

        IReadOnlyList<SupervisionIntervention> back = SupervisionTrace.Parse(SupervisionTrace.Write(trace));

        back.Count.ShouldBe(1);
        back[0].Step.ShouldBe(2);
        back[0].Verdict.ShouldBe("Redirect");
        back[0].Forbid.ShouldBe(["src/Pager.cs", "a3f10c22"]);
    }

    [Fact]
    public void An_unreadable_trace_is_no_trace_rather_than_a_broken_run()
    {
        SupervisionTrace.Parse("this was never JSON").ShouldBeEmpty();
    }

    /// <summary>
    /// Barrier timing depends on latency, so a supervised run is not reproducible the way an
    /// unsupervised one is. Replaying the recorded text at the recorded indices is what makes a
    /// worker regression testable against a fixed supervisor.
    /// </summary>
    [Fact]
    public async Task A_replayed_run_says_what_the_recording_said_where_it_said_it()
    {
        ReplaySupervisor replay = new(SupervisionTrace.Read("run-1", [Step(2, Redirect(["src/Pager.cs"]))]));

        SupervisorVerdict verdict = (await replay.DeliberateAsync(Request(step: 2), default)).ShouldNotBeNull();
        verdict.Kind.ShouldBe(SupervisorVerdictKind.Redirect);
        verdict.Forbid.ShouldBe(["src/Pager.cs"]);

        // And says nothing at a step the recording never reached: inventing a verdict there would
        // be a different experiment wearing the recording's name.
        (await replay.DeliberateAsync(Request(step: 3), default)).ShouldBeNull();
    }

    [Fact]
    public async Task Two_identical_replays_produce_identical_traces()
    {
        IReadOnlyList<SupervisionIntervention> recorded =
            SupervisionTrace.Read("run-1", [Step(2, Redirect(["src/Pager.cs"])), Step(5, Redirect(["a3f10c22"]))]);

        ReplaySupervisor first = new(recorded);
        ReplaySupervisor second = new(recorded);

        foreach (int step in (int[])[2, 3, 5])
        {
            SupervisorVerdict? a = await first.DeliberateAsync(Request(step), default);
            SupervisorVerdict? b = await second.DeliberateAsync(Request(step), default);
            a.ShouldBe(b);
        }
    }

    [Fact]
    public void Regret_is_the_share_of_interventions_that_fired_on_runs_that_passed_anyway()
    {
        SupervisionScore score = SupervisionRegret.Score(
        [
            Run(passed: true, Step(2, Redirect(["src/A.cs"]))),
            Run(passed: false, Step(2, Redirect(["src/B.cs"]))),
        ]);

        score.Interventions.ShouldBe(2);
        score.InterventionsOnRunsThatPassed.ShouldBe(1);
        score.Regret.ShouldBe(0.5);
    }

    [Fact]
    public void A_rate_over_no_interventions_is_unmeasured_rather_than_zero()
    {
        // Zero regret over nothing is the most flattering possible reading of a supervisor that
        // never did anything.
        SupervisionScore score = SupervisionRegret.Score([Run(passed: true, Step(1, Cleared()))]);

        score.Interventions.ShouldBe(0);
        score.Regret.ShouldBeNull();
        score.Compliance.ShouldBeNull();
    }

    /// <summary>
    /// Compliance is first-class, because the two available verdicts are the two the worker may
    /// ignore - and it is read off what the next step actually called rather than off what it said.
    /// An agent that agrees in prose and edits the same file again has not complied.
    /// </summary>
    [Fact]
    public void Compliance_is_read_off_what_the_next_step_did()
    {
        SupervisionScore honoured = SupervisionRegret.Score(
            [Run(passed: false, Step(2, Redirect(["src/Pager.cs"])), Wrote(3, "src/Other.cs"))]);

        honoured.Complied.ShouldBe(1);
        honoured.Compliance.ShouldBe(1d);

        SupervisionScore ignored = SupervisionRegret.Score(
            [Run(passed: false, Step(2, Redirect(["src/Pager.cs"])), Wrote(3, "src/Pager.cs"))]);

        ignored.Complied.ShouldBe(0);
        ignored.Compliance.ShouldBe(0d);
    }

    [Fact]
    public void A_supervised_run_that_never_armed_is_still_evidence()
    {
        // And it looks exactly like an unsupervised run unless the flag is on the record.
        SupervisionScore score = SupervisionRegret.Score([Run(passed: true, supervised: true)]);

        score.Runs.ShouldBe(1);
        score.SupervisedRuns.ShouldBe(1);
        score.Interventions.ShouldBe(0);
    }

    private static SupervisedRun Run(bool passed, params StepRecord[] steps) =>
        Run(passed, supervised: true, steps);

    private static SupervisedRun Run(bool passed, bool supervised, params StepRecord[] steps) =>
        new(supervised, passed, steps, SupervisionTrace.Read("run-1", steps));

    private static SupervisorRequest Request(int step) =>
        new("run-1", step, SupervisionTrigger.SameError, "ledger");

    private static StepSupervisionRecord Cleared() =>
        new(SupervisionTrigger.SameError, nameof(SupervisionRelease.ClearedOnRevalidation), 2, ["SAME_ERROR"], []);

    private static StepSupervisionRecord Redirect(IReadOnlyList<string> forbid) =>
        new(SupervisionTrigger.SameError, nameof(SupervisionRelease.Deliberated), 900, ["SAME_ERROR"], ["SAME_ERROR"])
        {
            Verdict = nameof(SupervisorVerdictKind.Redirect),
            Reason = "That has not worked three times.",
            Forbid = forbid,
            Model = "org/Qwen3.8-27B",
        };

    private static StepRecord Wrote(int index, string path) => Step(index, null) with
    {
        ToolCalls =
        [
            new ToolCallRecord(
                "c1",
                "edit_file",
                new Dictionary<string, object?> { ["path"] = path },
                "Succeeded",
                true,
                4,
                null,
                null,
                "wrote it"),
        ],
    };

    private static StepRecord Step(int index, StepSupervisionRecord? supervision) => new()
    {
        RunId = "run-1",
        TaskId = "desktop",
        StepIndex = index,
        Role = "worker",
        StartedAt = DateTimeOffset.UnixEpoch,
        Prompt = [],
        ToolCalls = [],
        ModelLatencyMs = 1,
        StepLatencyMs = 1,
        Outcome = "continued",
        Supervision = supervision,
    };
}
