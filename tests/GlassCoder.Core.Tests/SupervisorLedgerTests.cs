using GlassCoder.Core.Diagnostics;
using GlassCoder.Core.Supervision;

namespace GlassCoder.Core.Tests;

/// <summary>
/// What a trajectory judge is allowed to see (workplan task 90).
/// <para>
/// The supervisor answers "is this run going anywhere" and must never answer "is this code right".
/// The specification argues that boundary and then leaves it to the prompt; these tests are the
/// boundary being enforced by construction instead, because the obvious contents of a step ledger
/// are edit bodies and compiler diagnostics, and a supervisor told not to talk about code while
/// being handed nothing but code is the ClaudeContextGenerator failure with the roles swapped.
/// </para>
/// </summary>
public sealed class SupervisorLedgerTests
{
    [Fact]
    public void A_write_contributes_its_path_and_not_a_line_of_what_it_wrote()
    {
        StepRecord step = Step(3, Call(
            "edit_file",
            new Dictionary<string, object?>
            {
                ["path"] = "src/Pager.cs",
                ["oldText"] = "for (int i = 0; i <= count; i++)",
                ["newText"] = "for (int i = 0; i < count; i++)",
            }));

        string ledger = SupervisorLedger.Describe([step]);

        ledger.ShouldContain("src/Pager.cs");
        ledger.ShouldNotContain("i <= count");
        ledger.ShouldNotContain("i < count");
    }

    [Fact]
    public void An_argument_nobody_allowed_is_absent_without_the_projection_knowing_its_name()
    {
        // The allow-list is the whole mechanism. A deny-list goes stale the first time a tool is
        // added, and the tool that leaks is the one nobody thought about - so a wholly invented
        // argument has to be absent for the same reason the real ones are.
        StepRecord step = Step(0, Call(
            "some_future_tool",
            new Dictionary<string, object?>
            {
                ["path"] = "src/App.xaml",
                ["somethingNobodyPlannedFor"] = "public sealed class Leak { }",
            }));

        string ledger = SupervisorLedger.Describe([step]);

        ledger.ShouldContain("src/App.xaml");
        ledger.ShouldNotContain("Leak");
        ledger.ShouldNotContain("somethingNobodyPlannedFor");
    }

    [Fact]
    public void A_failure_arrives_as_a_signature_and_never_as_its_text()
    {
        // Recognising a repeat needs an identity, not a diagnostic. CS0103 with a member name in it
        // is source, and the sentry itself keys on the first line rather than the whole message
        // because the later lines of one failure legitimately vary.
        StepRecord step = Step(4, Call(
            "build",
            new Dictionary<string, object?> { ["path"] = "src/App/App.csproj" },
            status: "Succeeded",
            outcomeOk: false,
            error: "src/App/MainWindow.xaml.cs(42,17): error CS0103: The name 'Recalculate' does not exist"));

        string ledger = SupervisorLedger.Describe([step]);

        ledger.ShouldNotContain("CS0103");
        ledger.ShouldNotContain("Recalculate");
        ledger.ShouldContain("did not succeed");

        SupervisorLedgerRow row = SupervisorLedger.Project([step])[0];
        row.FailureSignature.ShouldNotBeNull().Length.ShouldBe(8);
    }

    [Fact]
    public void The_same_failure_twice_carries_the_same_signature_and_a_different_one_does_not()
    {
        // The only thing a signature has to support: sameness. Two identical failures must be
        // recognisable as one recurrence without either being read.
        StepRecord first = Step(1, Call("build", null, "Succeeded", outcomeOk: false, error: "error CS0103: nope"));
        StepRecord again = Step(2, Call("build", null, "Succeeded", outcomeOk: false, error: "error CS0103: nope"));
        StepRecord other = Step(3, Call("build", null, "Succeeded", outcomeOk: false, error: "error CS1002: also nope"));

        IReadOnlyList<SupervisorLedgerRow> rows = SupervisorLedger.Project([first, again, other]);

        rows[0].FailureSignature.ShouldBe(rows[1].FailureSignature);
        rows[0].FailureSignature.ShouldNotBe(rows[2].FailureSignature);
    }

    [Fact]
    public void A_reused_answer_says_it_is_a_repeat_rather_than_a_second_execution()
    {
        // Task 88's lesson, and it applies hardest here: a judge of trajectory that reads an [ok]
        // repeat as an [ok] execution reads motion as movement.
        StepRecord step = Step(6, Call("run_tests", new Dictionary<string, object?> { ["path"] = "." })
            with { ServedFromCache = true });

        string ledger = SupervisorLedger.Describe([step]);

        ledger.ShouldContain("a repeat, not a new execution");
    }

    [Fact]
    public void A_climb_of_the_ladder_is_a_row_like_any_other()
    {
        // Most verification in this harness arrives through the ladder rather than through a tool
        // call - the prompt tells the model not to run the tests itself - so a ledger of tool calls
        // alone would show a run that never verified anything.
        StepRecord step = Step(2, Call("edit_file", new Dictionary<string, object?> { ["path"] = "src/A.cs" }))
            with
        {
            Verification = new StepVerificationRecord(
                Passed: false,
                HighestRungReached: "UnitTests",
                FailedRung: "UnitTests",
                DurationMs: 900,
                Summary: "2 of 30 tests failed: PagerTests.Wraps, PagerTests.Stops",
                CritiqueCostUsd: 0m),
        };

        string ledger = SupervisorLedger.Describe([step]);

        ledger.ShouldContain("verify");
        ledger.ShouldContain("UnitTests");

        // And the summary is a diagnostic: it names the tests and, one rung down, the assertions.
        ledger.ShouldNotContain("PagerTests");
    }

    [Fact]
    public void The_run_ledger_leads_because_it_is_what_the_run_actually_executed()
    {
        string ledger = SupervisorLedger.Describe(
            [Step(0, Call("read_file", new Dictionary<string, object?> { ["path"] = "src/A.cs" }))],
            runLedger: "1 test execution (1 served from cache, 0 new)");

        ledger.ShouldContain("What this run has executed: 1 test execution (1 served from cache, 0 new)");
    }

    [Fact]
    public void A_long_run_folds_rather_than_truncating_silently()
    {
        List<StepRecord> steps =
            [.. Enumerable.Range(0, 40).Select(i => Step(i, Call("read_file",
                new Dictionary<string, object?> { ["path"] = $"src/File{i}.cs" })))];

        string ledger = SupervisorLedger.Describe(steps, maxRows: 10);

        ledger.ShouldContain("30 earlier calls are not listed");
        ledger.ShouldContain("src/File39.cs");
        ledger.ShouldNotContain("src/File0.cs");
    }

    [Fact]
    public void A_run_that_has_called_nothing_says_so()
    {
        SupervisorLedger.Describe([]).ShouldContain("no tool call yet");
    }

    private static ToolCallRecord Call(
        string name,
        IReadOnlyDictionary<string, object?>? arguments = null,
        string status = "Succeeded",
        bool outcomeOk = true,
        string? error = null) =>
        new("c1", name, arguments, status, true, 5, Result: "{\"ok\":true}", Error: error, Summary: "did a thing")
        {
            OutcomeOk = outcomeOk,
        };

    private static StepRecord Step(int index, ToolCallRecord call) => new()
    {
        RunId = "run-1",
        TaskId = "desktop",
        StepIndex = index,
        Role = "worker",
        StartedAt = DateTimeOffset.UnixEpoch,
        Prompt = [],
        ToolCalls = [call],
        ModelLatencyMs = 1,
        StepLatencyMs = 1,
        Outcome = "continued",
    };
}
