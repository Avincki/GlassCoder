using GlassCoder.Core.Diagnostics;

namespace GlassCoder.Core.Tests;

/// <summary>
/// What a run actually executed, counted, for the sentence a person reads at the end of it
/// (workplan task 88).
/// <para>
/// The defect these were written from is run <c>60f02f2c</c>, which ended two of its five runs on
/// a report contradicted by facts the harness was holding at that moment: "3 trials" over one test
/// execution, one cache hit and a <c>build</c>; and "the app is stable" over three launches that
/// typed nothing into the window. Both flags existed and each had exactly one reader, neither of
/// which was the operator.
/// </para>
/// </summary>
public sealed class RunLedgerTests
{
    [Fact]
    public void A_reused_test_result_is_counted_apart_from_an_execution()
    {
        // The sentence the retrospective asked for, verbatim in shape: run 2 of that session was
        // handed one execution and one cache hit and reported three trials.
        RunLedger ledger = new();
        ledger.ObserveTestCall(servedFromCache: true);

        ledger.Describe().ShouldBe("1 test execution (1 served from cache, 0 new)");
    }

    [Fact]
    public void Executions_and_cache_hits_are_both_named_when_there_are_both()
    {
        RunLedger ledger = new();
        ledger.ObserveTestCall(servedFromCache: false);
        ledger.ObserveClimb(servedFromCache: true);
        ledger.ObserveClimb(servedFromCache: false);

        ledger.Describe().ShouldBe("3 test executions (1 served from cache, 2 new)");
    }

    [Fact]
    public void A_run_that_never_reused_an_answer_says_only_how_many_it_ran()
    {
        // No parenthesis where there is nothing to distinguish. The clause exists to separate two
        // things, and printing "(0 served from cache)" on every run would make the one that
        // matters harder to see rather than easier.
        RunLedger ledger = new();
        ledger.ObserveClimb(servedFromCache: false);
        ledger.ObserveClimb(servedFromCache: false);

        ledger.Describe().ShouldBe("2 test executions");
    }

    [Fact]
    public void The_ladder_and_the_model_count_through_the_same_door()
    {
        // The prompt tells the model not to call run_tests itself, so a ledger keyed to tool calls
        // alone would report zero for a run whose tests ran a dozen times - the failure mode
        // RunProgressSentry's test-outcome rule was rewritten to avoid.
        RunLedger ledger = new();
        ledger.ObserveTestCall(servedFromCache: false);
        ledger.ObserveClimb(servedFromCache: false);

        ledger.TestsExecuted.ShouldBe(2);
    }

    [Fact]
    public void Launches_that_typed_nothing_say_so()
    {
        RunLedger ledger = new();
        ledger.RecordLaunches(launches: 3, drivingInput: 0, servedFromCache: 0);

        ledger.Describe().ShouldBe("3 launches, none of which typed into the window");
    }

    [Fact]
    public void A_launch_that_drove_the_window_is_counted_as_one()
    {
        RunLedger ledger = new();
        ledger.RecordLaunches(launches: 4, drivingInput: 1, servedFromCache: 1);

        ledger.Describe().ShouldBe("4 launches, 1 of which typed into the window (1 served from cache)");
    }

    [Fact]
    public void Edits_applied_are_the_ones_the_change_log_kept()
    {
        RunLedger ledger = new();
        ledger.RecordEditsApplied(1);

        ledger.Describe().ShouldBe("1 edit applied");
    }

    [Fact]
    public void The_three_counts_read_as_one_line()
    {
        RunLedger ledger = new();
        ledger.ObserveTestCall(servedFromCache: true);
        ledger.RecordLaunches(launches: 3, drivingInput: 0, servedFromCache: 0);
        ledger.RecordEditsApplied(2);

        ledger.Describe().ShouldBe(
            "1 test execution (1 served from cache, 0 new) · " +
            "3 launches, none of which typed into the window · 2 edits applied");
    }

    [Fact]
    public void A_run_that_executed_none_of_these_declares_nothing()
    {
        // A run that read files and answered a question has nothing to declare, and three zeroes
        // would be noise rather than record. The ledger is a statement, never a gate, so silence
        // is a legitimate answer.
        new RunLedger().Describe().ShouldBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData("true")]
    public void A_listing_of_the_tests_is_not_an_execution_of_them(object flag)
    {
        // Discovery is never served from the cache and never runs anything; counting it would
        // report executions a run never made. Models send the flag as a JSON boolean and as the
        // string, and both have been seen in this repository's own logs.
        RunLedger.IsTestExecution("run_tests", new Dictionary<string, object?> { ["listOnly"] = flag })
            .ShouldBeFalse();

        RunLedger.IsTestExecution("run_tests", new Dictionary<string, object?> { ["path"] = "." })
            .ShouldBeTrue();

        RunLedger.IsTestExecution("build", null).ShouldBeFalse();
    }
}
