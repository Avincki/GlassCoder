using GlassCoder.Core.Supervision;
using Microsoft.Extensions.Time.Testing;

namespace GlassCoder.Core.Tests;

/// <summary>
/// The pause at the tool boundary (workplan task 92).
/// <para>
/// Built and measured with nothing behind it. The governing rule is that every path out releases:
/// a supervisor that can stall the worker indefinitely is worse than no supervisor, and the first
/// time a deliberation is slow the thing being debugged should be the deliberation rather than the
/// machinery around it.
/// </para>
/// </summary>
public sealed class SupervisionBarrierTests
{
    private static readonly SupervisionOptions On = new() { Enabled = true };

    [Fact]
    public async Task A_barrier_that_never_armed_costs_the_step_nothing()
    {
        SupervisionBarrier barrier = new(On);

        barrier.Arm([]);
        barrier.IsArmed.ShouldBeFalse();

        (await barrier.ArriveAsync([], step: 1)).ShouldBeNull();
        barrier.Outcomes.ShouldBeEmpty();
    }

    /// <summary>
    /// The core of the design (spec §2.1). The tool about to run is the most likely thing in the
    /// world to answer the condition that armed the barrier, and finding that out costs nothing -
    /// which is why the model call moved behind revalidation rather than in front of it.
    /// </summary>
    [Fact]
    public async Task A_condition_the_tool_answered_releases_for_nothing()
    {
        RecordingSupervisor supervisor = new();
        SupervisionBarrier barrier = new(On, supervisor);

        barrier.Arm([SupervisionTrigger.SameError]);
        SupervisionOutcome outcome = (await barrier.ArriveAsync(
            [], step: 4, () => Request())).ShouldNotBeNull();

        outcome.Release.ShouldBe(SupervisionRelease.ClearedOnRevalidation);
        outcome.Before.ShouldBe([SupervisionTrigger.SameError]);
        outcome.After.ShouldBeEmpty();
        supervisor.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_condition_that_survived_is_the_only_one_that_costs_anything()
    {
        RecordingSupervisor supervisor = new();
        SupervisionBarrier barrier = new(On, supervisor);

        barrier.Arm([SupervisionTrigger.SameError]);
        SupervisionOutcome outcome = (await barrier.ArriveAsync(
            [SupervisionTrigger.SameError], step: 4, () => Request())).ShouldNotBeNull();

        outcome.Release.ShouldBe(SupervisionRelease.Deliberated);
        outcome.Verdict.ShouldNotBeNull().Kind.ShouldBe(SupervisorVerdictKind.Redirect);
        supervisor.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task The_barrier_arms_on_one_condition_per_boundary_and_on_a_fixed_one()
    {
        // Two runs given the same ledger must arm on the same condition, or a replayed run is not
        // the run it replays.
        SupervisionBarrier barrier = new(On);

        barrier.Arm([SupervisionTrigger.SameError, SupervisionTrigger.FileChurn]);
        barrier.Arm([SupervisionTrigger.BudgetBurn]);

        SupervisionOutcome outcome = (await barrier.ArriveAsync([], step: 1)).ShouldNotBeNull();
        outcome.TriggerId.ShouldBe(SupervisionTrigger.SameError);
    }

    [Fact]
    public async Task A_deliberation_that_does_not_return_releases_the_worker_anyway()
    {
        SupervisionBarrier barrier = new(
            new SupervisionOptions { Enabled = true, BarrierTimeoutMs = 30 }, new HangingSupervisor());

        barrier.Arm([SupervisionTrigger.SameError]);
        SupervisionOutcome outcome = (await barrier.ArriveAsync(
            [SupervisionTrigger.SameError], step: 2, () => Request())).ShouldNotBeNull();

        outcome.Release.ShouldBe(SupervisionRelease.BarrierTimeout);
        outcome.Verdict.ShouldBeNull();
    }

    [Fact]
    public async Task A_run_that_ended_while_the_barrier_was_held_releases_rather_than_throwing()
    {
        using CancellationTokenSource cancellation = new();
        SupervisionBarrier barrier = new(On, new HangingSupervisor());

        barrier.Arm([SupervisionTrigger.SameError]);
        await cancellation.CancelAsync();

        SupervisionOutcome outcome = (await barrier.ArriveAsync(
            [SupervisionTrigger.SameError], step: 9, () => Request(), null, cancellation.Token))
            .ShouldNotBeNull();

        outcome.Release.ShouldBe(SupervisionRelease.RunCompleted);
    }

    /// <summary>
    /// The deadline is keyed to the tool, not to a constant. A five-minute constant expires on
    /// legitimate work - <c>launch_app</c> allows two minutes by its own cap, and a cold build over
    /// a solution can outlast either - and what the deadline guards against is a stale armed
    /// barrier firing against a ledger it no longer describes.
    /// </summary>
    [Fact]
    public async Task A_tool_that_outlasted_what_the_barrier_can_describe_releases_unasked()
    {
        FakeTimeProvider time = new(new DateTimeOffset(2026, 8, 26, 12, 0, 0, TimeSpan.Zero));
        RecordingSupervisor supervisor = new();
        SupervisionBarrier barrier = new(
            new SupervisionOptions { Enabled = true, BarrierTimeoutMs = 30_000 }, supervisor, time);

        barrier.Arm([SupervisionTrigger.SameError]);
        time.Advance(TimeSpan.FromMinutes(4));

        SupervisionOutcome outcome = (await barrier.ArriveAsync(
            [SupervisionTrigger.SameError], step: 3, () => Request(), TimeSpan.FromSeconds(120)))
            .ShouldNotBeNull();

        outcome.Release.ShouldBe(SupervisionRelease.ArmingDeadline);
        supervisor.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task A_tool_that_took_the_time_it_was_entitled_to_is_not_stale()
    {
        FakeTimeProvider time = new(new DateTimeOffset(2026, 8, 26, 12, 0, 0, TimeSpan.Zero));
        RecordingSupervisor supervisor = new();
        SupervisionBarrier barrier = new(
            new SupervisionOptions { Enabled = true, BarrierTimeoutMs = 30_000 }, supervisor, time);

        barrier.Arm([SupervisionTrigger.SameError]);
        time.Advance(TimeSpan.FromMinutes(4));

        SupervisionOutcome outcome = (await barrier.ArriveAsync(
            [SupervisionTrigger.SameError], step: 3, () => Request(), TimeSpan.FromMinutes(10)))
            .ShouldNotBeNull();

        outcome.Release.ShouldBe(SupervisionRelease.Deliberated);
    }

    [Fact]
    public async Task A_supervisor_that_throws_is_a_supervisor_that_is_not_there()
    {
        SupervisionBarrier barrier = new(On, new ThrowingSupervisor());

        barrier.Arm([SupervisionTrigger.SameError]);
        SupervisionOutcome outcome = (await barrier.ArriveAsync(
            [SupervisionTrigger.SameError], step: 5, () => Request())).ShouldNotBeNull();

        outcome.Release.ShouldBe(SupervisionRelease.NothingToSay);
    }

    [Fact]
    public async Task With_nothing_registered_the_barrier_is_machinery_and_says_so()
    {
        SupervisionBarrier barrier = new(On);

        barrier.Arm([SupervisionTrigger.FileChurn]);
        SupervisionOutcome outcome = (await barrier.ArriveAsync(
            [SupervisionTrigger.FileChurn], step: 7, () => Request())).ShouldNotBeNull();

        outcome.Release.ShouldBe(SupervisionRelease.NoSupervisor);
    }

    [Fact]
    public async Task The_cap_stops_supervising_loudly_rather_than_detecting_in_silence()
    {
        RecordingSupervisor supervisor = new();
        SupervisionBarrier barrier = new(
            new SupervisionOptions
            {
                Enabled = true,
                MaxInterventionsPerRun = 2,

                // The cap is what this is about; the cooldown is the other guard and has its own test.
                PerTriggerCooldownSteps = 0,
            },
            supervisor);

        for (int step = 0; step < 5; step++)
        {
            barrier.Arm([SupervisionTrigger.SameError]);
            await barrier.ArriveAsync([SupervisionTrigger.SameError], step, () => Request());
        }

        supervisor.Calls.ShouldBe(2);
        barrier.Outcomes.Count(o => o.Release == SupervisionRelease.InterventionCap).ShouldBe(3);
    }

    /// <summary>
    /// Detectors run against history and history changes slowly, so a condition true at step 12 is
    /// very likely still true at 13, 14 and 15. Without suppression that is an intervention storm:
    /// every step injects, the budget goes on supervision, and the worker's context fills with text
    /// about the work rather than the work.
    /// </summary>
    [Fact]
    public async Task One_condition_does_not_interrupt_on_every_step_it_holds()
    {
        RecordingSupervisor supervisor = new();
        SupervisionBarrier barrier = new(
            new SupervisionOptions { Enabled = true, PerTriggerCooldownSteps = 3 }, supervisor);

        // Judged on the first, then quiet for the three steps of its refractory period.
        for (int step = 0; step < 3; step++)
        {
            barrier.Arm([SupervisionTrigger.SameError]);
            await barrier.ArriveAsync([SupervisionTrigger.SameError], step, () => Request());
            barrier.CountStep();
        }

        supervisor.Calls.ShouldBe(1, "the condition held throughout and was judged once");

        // And it may be raised again once the run has moved past it - a condition that is still
        // true three steps later is worth saying twice, which is not the same as saying it every
        // step.
        barrier.Arm([SupervisionTrigger.SameError]);
        await barrier.ArriveAsync([SupervisionTrigger.SameError], step: 3, () => Request());

        supervisor.Calls.ShouldBe(2);
    }

    [Fact]
    public async Task A_condition_in_its_cooldown_does_not_hide_a_different_one()
    {
        RecordingSupervisor supervisor = new();
        SupervisionBarrier barrier = new(
            new SupervisionOptions { Enabled = true, PerTriggerCooldownSteps = 5 }, supervisor);

        barrier.Arm([SupervisionTrigger.SameError]);
        await barrier.ArriveAsync([SupervisionTrigger.SameError], step: 0, () => Request());
        barrier.CountStep();

        barrier.Arm([SupervisionTrigger.SameError, SupervisionTrigger.FileChurn]);
        SupervisionOutcome outcome = (await barrier.ArriveAsync(
            [SupervisionTrigger.SameError, SupervisionTrigger.FileChurn], step: 1, () => Request()))
            .ShouldNotBeNull();

        outcome.TriggerId.ShouldBe(SupervisionTrigger.FileChurn);
    }

    [Fact]
    public async Task A_barrier_that_is_switched_off_never_arms()
    {
        RecordingSupervisor supervisor = new();
        SupervisionBarrier barrier = new(new SupervisionOptions(), supervisor);

        barrier.Arm([SupervisionTrigger.SameError]);

        barrier.IsArmed.ShouldBeFalse();
        (await barrier.ArriveAsync([SupervisionTrigger.SameError], step: 1, () => Request())).ShouldBeNull();
        supervisor.Calls.ShouldBe(0);
    }

    private static SupervisorRequest Request() =>
        new("run-1", 4, SupervisionTrigger.SameError, "step  call\n4     build   did not succeed");

    private sealed class RecordingSupervisor : ISupervisor
    {
        public int Calls { get; private set; }

        public bool Enabled => true;

        public Task<SupervisorVerdict?> DeliberateAsync(SupervisorRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<SupervisorVerdict?>(
                new SupervisorVerdict(SupervisorVerdictKind.Redirect, "That has not worked three times.", ["build"]));
        }
    }

    private sealed class HangingSupervisor : ISupervisor
    {
        public bool Enabled => true;

        public async Task<SupervisorVerdict?> DeliberateAsync(
            SupervisorRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return null;
        }
    }

    private sealed class ThrowingSupervisor : ISupervisor
    {
        public bool Enabled => true;

        public Task<SupervisorVerdict?> DeliberateAsync(SupervisorRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the endpoint is not there");
    }
}
