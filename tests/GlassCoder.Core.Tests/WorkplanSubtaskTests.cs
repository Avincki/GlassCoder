using GlassCoder.Core.Planning;

namespace GlassCoder.Core.Tests;

/// <summary>
/// Workplan format v2.1 - the subtask level, as GlassContext emits it.
/// <para>
/// The property under test is that this harness runs the level a plan is actually decomposed at.
/// Before v2.1 this reader saw only <c>##</c> headings, so a decomposed plan arrived as a handful
/// of human-sized tasks whose subtask fields had been absorbed into their descriptions - and the
/// first subtask's slug and oracle would have been adopted as the whole task's. That failure is
/// silent: a run finishes, a box is ticked, and the record says the wrong work was graded by the
/// wrong test.
/// </para>
/// <para>
/// The fixtures are ported from GlassContext's <c>WorkplanSubtaskTests</c> for the same reason the
/// v2 ones were: two programs that quietly disagree about this format disagree about which unit a
/// run's metrics belong to.
/// </para>
/// </summary>
public sealed class WorkplanSubtaskTests
{
    // ── Reading ──

    [Fact]
    public void Subtasks_are_read_with_their_own_slug_steps_and_oracle()
    {
        WorkplanTask task = Workplan.Parse(Decomposed()).Tasks[0];

        task.HasSubtasks.ShouldBeTrue();
        task.Subtasks.Count.ShouldBe(2);

        WorkplanSubtask first = task.Subtasks[0];
        first.Title.ShouldBe("Classify retryable status codes");
        first.Number.ShouldBe("1.1");
        first.Slug.ShouldBe("classify-retryable-codes");
        first.Steps.ShouldBe(8);
        first.Oracle.ShouldBe("dotnet test --filter ClassifyRetryableTests");
        first.TargetFiles.ShouldBe(["src/Core/Transport.cs"]);
        first.Description.ShouldBe("429, 529 and 5xx retry; other 4xx do not.");
        first.TestFilter.ShouldBe("ClassifyRetryableTests");
    }

    [Fact]
    public void The_task_keeps_the_hour_estimate_and_the_subtask_gets_none()
    {
        WorkplanTask task = Workplan.Parse(Decomposed()).Tasks[0];

        task.EstimatedTime.ShouldBe("1d");
        task.Steps.ShouldBeNull();

        // A subtask has no hour estimate to read, and its budget is the only size it carries.
        task.Subtasks[1].Steps.ShouldBe(14);
    }

    [Fact]
    public void A_task_description_stops_at_its_first_subtask()
    {
        Workplan.Parse(Decomposed()).Tasks[0].Description.ShouldBe("Retry 429 and 5xx with backoff.");
    }

    [Fact]
    public void A_subtask_checkbox_is_read_as_complete()
    {
        WorkplanTask task = Workplan.Parse(Decomposed(firstSubtaskComplete: true)).Tasks[0];

        task.Subtasks[0].IsComplete.ShouldBeTrue();
        task.Subtasks[1].IsComplete.ShouldBeFalse();
    }

    [Fact]
    public void A_subtask_with_no_step_budget_still_reads()
    {
        Workplan plan = Workplan.Parse("""
            # Workplan

            ## 1. Ship the thing

            ### 1.1 Do the first bit

            - [ ]

            No budget was estimated.
            """);

        WorkplanSubtask subtask = plan.Tasks[0].Subtasks.ShouldHaveSingleItem();
        subtask.Steps.ShouldBeNull();
        subtask.IsComplete.ShouldBeFalse();
        subtask.Description.ShouldBe("No budget was estimated.");
    }

    [Fact]
    public void A_checklist_bullet_in_a_subtask_body_is_not_its_checkbox()
    {
        // The budget line is the one in the header block. Consuming a later bullet would both lose
        // the line and misreport whether the subtask is done.
        Workplan plan = Workplan.Parse("""
            # Workplan

            ## 1. Ship the thing

            ### 1.1 Do the first bit

            - [ ] **Steps:** ~5

            Acceptance:

            - [ ] the parser round-trips
            """);

        WorkplanSubtask subtask = plan.Tasks[0].Subtasks.ShouldHaveSingleItem();
        subtask.Steps.ShouldBe(5);
        subtask.IsComplete.ShouldBeFalse();
        subtask.Description.ShouldContain("- [ ] the parser round-trips");
    }

    [Fact]
    public void A_subtask_heading_before_any_task_is_preamble()
    {
        Workplan plan = Workplan.Parse("""
            # Workplan

            ### Orphan heading

            - [ ] **Steps:** ~5

            ## 1. The first real task

            - [ ] **Estimated time:** 2h
            """);

        plan.Tasks.ShouldHaveSingleItem().Title.ShouldBe("The first real task");
    }

    [Fact]
    public void A_prose_section_heading_is_not_a_subtask()
    {
        // Hand-written plans use `###` for section headings - this repository's own
        // WORKPLAN-glasscontext.md ends with "### Acceptance". Promoting one to a subtask would
        // hand the runner a unit with no oracle, which it would run and then report as needing a
        // human decision: work invented by a parser. A subtask has to look like one.
        Workplan plan = Workplan.Parse("""
            # Workplan

            ## 1. Ship the thing

            - [ ] **Estimated time:** 2h

            Body.

            ### Acceptance

            - the suite passes
            - [ ] a checklist item with text is still prose
            """);

        plan.Tasks[0].Subtasks.ShouldBeEmpty();
        plan.Tasks[0].Description.ShouldContain("### Acceptance");
        plan.Tasks[0].Description.ShouldContain("- [ ] a checklist item with text is still prose");
    }

    [Fact]
    public void A_section_heading_with_a_slug_marker_is_a_subtask()
    {
        // The other side of the same rule: a marker is enough on its own, since nothing but a
        // subtask declares one.
        Workplan plan = Workplan.Parse("""
            # Workplan

            ## 1. Ship the thing

            - [ ] **Estimated time:** 2h

            ### Do the first bit

            <!-- task:first-bit -->

            No checkbox, but it declares a slug.
            """);

        plan.Tasks[0].Subtasks.ShouldHaveSingleItem().Slug.ShouldBe("first-bit");
    }

    [Fact]
    public void Ticking_never_reaches_into_a_prose_section()
    {
        // Tick walks the way Parse does, so it has to answer "is this a subtask" identically -
        // otherwise the two disagree about which unit a line belongs to.
        string source = """
            # Workplan

            ## 1. Ship the thing

            <!-- task:ship-the-thing -->

            - [ ] **Estimated time:** 2h

            ### Acceptance

            - the suite passes
            """.ReplaceLineEndings("\n");

        string ticked = Workplan.Tick(source, "ship-the-thing");

        Workplan.Parse(ticked).Tasks[0].IsComplete.ShouldBeTrue();
        Workplan.Tick(source, "acceptance").ShouldBe(source);
    }

    [Fact]
    public void A_v2_plan_still_has_no_subtasks()
    {
        Workplan plan = Workplan.Parse("""
            # Workplan

            ## 1. Build the parser

            <!-- task:build-parser -->

            - [ ] **Estimated time:** 2h · **Steps:** ~12

            **Oracle:** `dotnet test --filter ParserTests`

            Nothing here is v2.1.
            """);

        plan.Tasks[0].Subtasks.ShouldBeEmpty();
        plan.Tasks[0].HasSubtasks.ShouldBeFalse();
        plan.RunnableUnits().ShouldHaveSingleItem().Slug.ShouldBe("build-parser");
    }

    // ── Round trip ──

    [Fact]
    public void A_decomposed_plan_round_trips_byte_for_byte()
    {
        string source = Decomposed();

        Workplan.Parse(source).ToMarkdown().ShouldBe(source);
    }

    [Fact]
    public void Subtask_heading_numbers_are_put_back_as_they_were_found()
    {
        // The same promise the task numbers carry: this reader is a guest in a file it did not
        // number, and renumbering would make its round trip a claim it cannot support.
        string source = """
            # Workplan

            ## 7. A plan numbered from seven

            <!-- task:numbered-from-seven -->

            - [ ] **Estimated time:** 1d

            The task body.

            ### 7.3 A subtask numbered from three

            <!-- task:numbered-from-three -->

            - [ ] **Steps:** ~5

            The subtask body.

            """.ReplaceLineEndings("\n");

        Workplan.Parse(source).ToMarkdown().ShouldBe(source);
    }

    // ── Runnable units ──

    [Fact]
    public void The_runnable_units_are_the_subtasks_and_never_their_task()
    {
        IReadOnlyList<RunnableUnit> units = Workplan.Parse(Decomposed()).RunnableUnits();

        units.Select(unit => unit.Slug)
            .ShouldBe(["classify-retryable-codes", "retry-backoff", "polish-settings"]);

        // The decomposed task's own slug is not a runnable unit: nothing runs it.
        units.Select(unit => unit.Slug).ShouldNotContain("retry-transport");
    }

    [Fact]
    public void A_runnable_unit_carries_the_task_it_came_from()
    {
        IReadOnlyList<RunnableUnit> units = Workplan.Parse(Decomposed()).RunnableUnits();

        units[0].DisplayTitle.ShouldBe("Add retry to the transport - Classify retryable status codes");
        units[0].Task.Title.ShouldBe("Add retry to the transport");
        units[2].Subtask.ShouldBeNull();
        units[2].DisplayTitle.ShouldBe("Polish the settings screen");
    }

    // ── Ticking ──

    [Fact]
    public void Ticking_a_subtask_ticks_its_own_checkbox_and_not_its_task()
    {
        string ticked = Workplan.Tick(Decomposed(), "classify-retryable-codes");
        WorkplanTask task = Workplan.Parse(ticked).Tasks[0];

        task.Subtasks[0].IsComplete.ShouldBeTrue();
        task.Subtasks[1].IsComplete.ShouldBeFalse();

        // The parent's box is a human's to tick, and nothing here inferred it from the children.
        task.IsComplete.ShouldBeFalse();
    }

    [Fact]
    public void Ticking_touches_exactly_one_line()
    {
        string source = Decomposed();
        string ticked = Workplan.Tick(source, "retry-backoff");

        string[] before = source.Split('\n');
        string[] after = ticked.Split('\n');

        after.Length.ShouldBe(before.Length);
        before.Where((line, index) => line != after[index]).ShouldHaveSingleItem()
            .ShouldBe("- [ ] **Steps:** ~14");
    }

    [Fact]
    public void Ticking_an_undecomposed_task_still_finds_its_estimate_line()
    {
        string ticked = Workplan.Tick(Decomposed(), "polish-settings");

        Workplan.Parse(ticked).Tasks[1].IsComplete.ShouldBeTrue();
    }

    [Fact]
    public void Ticking_a_slug_no_unit_carries_changes_nothing()
    {
        string source = Decomposed();

        Workplan.Tick(source, "no-such-unit").ShouldBe(source);
    }

    // ── Running ──

    [Fact]
    public async Task Every_subtask_is_run_separately_and_the_task_itself_is_not()
    {
        using WorkplanRunnerTests.Fixture fixture = new(Decomposed());

        WorkplanRunReport report = await fixture.RunAsync();

        // Three runs, one per unit - not two runs, one per heading.
        fixture.Loop.Requests.Select(request => request.TaskId)
            .ShouldBe(["classify-retryable-codes", "retry-backoff", "polish-settings"]);
        report.Complete.ShouldBeTrue();
        report.Remaining.ShouldBe(0);
    }

    [Fact]
    public async Task A_failing_subtask_stops_the_plan_at_that_subtask()
    {
        using WorkplanRunnerTests.Fixture fixture = new(Decomposed());
        fixture.Ladder.Passed = false;

        WorkplanRunReport report = await fixture.RunAsync();

        fixture.Loop.Requests.ShouldHaveSingleItem().TaskId.ShouldBe("classify-retryable-codes");
        report.Stopper!.Slug.ShouldBe("classify-retryable-codes");

        // Remaining counts units, so a plan of three units with none done is three and not two.
        report.Remaining.ShouldBe(3);
    }

    [Fact]
    public async Task An_already_ticked_subtask_is_resumed_past()
    {
        using WorkplanRunnerTests.Fixture fixture = new(Decomposed(firstSubtaskComplete: true));

        await fixture.RunAsync();

        fixture.Loop.Requests.Select(request => request.TaskId)
            .ShouldBe(["retry-backoff", "polish-settings"]);
    }

    [Fact]
    public async Task A_subtask_is_verified_against_its_own_oracle()
    {
        using WorkplanRunnerTests.Fixture fixture = new(Decomposed());

        await fixture.RunAsync();

        // Not the task's, and not the first subtask's for all three.
        fixture.Ladder.Filters.ShouldBe(["ClassifyRetryableTests", "BackoffTests", "SettingsTests"]);
    }

    [Fact]
    public async Task The_goal_frames_a_subtask_with_its_task_but_asks_only_for_the_subtask()
    {
        // Read off the request the loop was handed, which is the only place the wording matters.
        using WorkplanRunnerTests.Fixture fixture = new(Decomposed());

        await fixture.RunAsync();

        string goal = fixture.Loop.Requests[0].Goal;

        // A subtask description is a sentence or two and reads as an instruction with no purpose
        // on its own, so the task is included as framing - and labelled as framing.
        goal.ShouldContain("Part of: Add retry to the transport");
        goal.ShouldContain("Retry 429 and 5xx with backoff.");
        goal.ShouldContain("Do only this part:");
        goal.ShouldContain("Classify retryable status codes");

        // The oracle named is the subtask's, because that is what will grade the run.
        goal.ShouldContain("ClassifyRetryableTests");
        goal.ShouldNotContain("BackoffTests");
    }

    [Fact]
    public async Task The_goal_for_an_undecomposed_task_is_unchanged()
    {
        using WorkplanRunnerTests.Fixture fixture = new(Decomposed());

        await fixture.RunAsync();

        string goal = fixture.Loop.Requests[2].Goal;

        goal.ShouldStartWith("Polish the settings screen");
        goal.ShouldNotContain("Part of:");
    }

    private static string Decomposed(bool firstSubtaskComplete = false) =>
        $$"""
        # Workplan

        ## 1. Add retry to the transport

        <!-- task:retry-transport -->

        - [ ] **Estimated time:** 1d

        Retry 429 and 5xx with backoff.

        ### 1.1 Classify retryable status codes

        <!-- task:classify-retryable-codes -->

        - [{{(firstSubtaskComplete ? "x" : " ")}}] **Steps:** ~8

        **Target files:** `src/Core/Transport.cs`

        **Oracle:** `dotnet test --filter ClassifyRetryableTests`

        429, 529 and 5xx retry; other 4xx do not.

        ### 1.2 Back off between attempts

        <!-- task:retry-backoff -->

        - [ ] **Steps:** ~14

        **Oracle:** `dotnet test --filter BackoffTests`

        Three attempts, longer waits for rate limits.

        ## 2. Polish the settings screen

        <!-- task:polish-settings -->

        - [ ] **Estimated time:** 2h · **Steps:** ~9

        **Oracle:** `dotnet test --filter SettingsTests`

        Tooltips and tab order.

        """.ReplaceLineEndings("\n");
}
