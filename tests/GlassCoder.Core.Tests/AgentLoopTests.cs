using System.ComponentModel;
using GlassCoder.Core.Agent;
using GlassCoder.Core.Diagnostics;
using GlassCoder.Core.Supervision;
using GlassCoder.Models.Configuration;
using GlassCoder.TestSupport;
using GlassCoder.Tools;
using GlassCoder.Tools.Registry;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace GlassCoder.Core.Tests;

/// <summary>
/// The controller loop (workplan task 10). Every limit must have a graceful give-up path, and
/// the loop - not a framework auto-invoker - must be the thing that executes the tools.
/// </summary>
public sealed class AgentLoopTests
{
    [Fact]
    public async Task A_response_without_a_tool_call_completes_the_run()
    {
        Harness harness = new(FakeChatClient.Text("All done."));

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.Completed);
        result.RanToCompletion.ShouldBeTrue();
        result.FinalText.ShouldBe("All done.");
        result.Steps.ShouldBe(1);
        harness.Client.CallCount.ShouldBe(1);
    }

    [Fact]
    public async Task The_loop_executes_the_tool_and_feeds_the_observation_back()
    {
        Harness harness = new(
            FakeChatClient.ToolCall("echo", new Dictionary<string, object?> { ["text"] = "hello" }),
            FakeChatClient.Text("Echoed."));

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.Completed);
        result.Steps.ShouldBe(2);
        result.ToolCallsTotal.ShouldBe(1);
        result.ToolCallsValid.ShouldBe(1);

        // The observation must be visible to the model on the next turn - that is the "Result"
        // leg of Observe → Think → Act → Result.
        IReadOnlyList<ChatMessage> secondPrompt = harness.Client.Requests[1].Messages;
        secondPrompt.ShouldContain(m => m.Role == ChatRole.Tool);
        secondPrompt[^1].Contents.OfType<FunctionResultContent>().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_replayed_conversation_records_the_tool_call_and_its_result()
    {
        // What the transcript surface reads. ChatMessage.Text sees only the TextContent parts, so
        // a tool-calling assistant turn and the tool's answer both reduced to an empty string -
        // the step detail showed a column of blank [assistant] and [tool] lines, and the run could
        // not be reconstructed as the model saw it.
        Harness harness = new(
            FakeChatClient.ToolCall("echo", new Dictionary<string, object?> { ["text"] = "hello" }),
            FakeChatClient.Text("Echoed."));

        await harness.RunAsync();

        // The second step replays the first step's exchange.
        IReadOnlyList<TranscriptMessage> replayed = harness.StepLogger.Steps[1].Prompt;

        TranscriptMessage assistant = replayed.Last(m => m.Role == "assistant");
        assistant.ToolCallNames.ShouldNotBeNull().ShouldBe(["echo"]);

        TranscriptMessage tool = replayed.Last(m => m.Role == "tool");
        tool.Text.ShouldNotBeNullOrWhiteSpace("a tool result that logs as empty is a lost observation");
        tool.Text.ShouldContain("hello");
    }

    [Fact]
    public async Task A_replayed_tool_result_is_capped_well_below_the_logging_limit()
    {
        // Every step logs the whole conversation, so one result is written once per remaining
        // step. At the 16,000-character logging limit that grows with the square of the step
        // count; the full copy lives once in ToolCalls[].Result on the step that made the call.
        Harness harness = new(
            FakeChatClient.ToolCall("echo", new Dictionary<string, object?> { ["text"] = new string('x', 20_000) }),
            FakeChatClient.Text("Echoed."));

        await harness.RunAsync();

        TranscriptMessage tool = harness.StepLogger.Steps[1].Prompt.Last(m => m.Role == "tool");
        tool.Text!.Length.ShouldBeLessThan(2_100);

        // ...and the step that made the call still carries the whole thing.
        harness.StepLogger.Steps[0].ToolCalls.ShouldHaveSingleItem().Result!.Length.ShouldBeGreaterThan(19_000);
    }

    [Fact]
    public async Task Tools_are_advertised_on_every_request()
    {
        Harness harness = new(FakeChatClient.Text("done"));

        await harness.RunAsync();

        harness.Client.Requests[0].Options!.Tools!.Select(t => t.Name).ToList()
            .ShouldBe(["echo", "fails", "run_tests"]);
    }

    [Fact]
    public async Task The_step_limit_stops_the_run()
    {
        Harness harness = new(new AgentOptions { MaxSteps = 3 }, FakeChatClient.ToolCall("echo"));

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.StepLimit);
        result.Steps.ShouldBe(3);
        harness.Client.CallCount.ShouldBe(3);
    }

    [Fact]
    public async Task The_token_limit_stops_the_run()
    {
        // Each scripted response reports 120 tokens.
        Harness harness = new(new AgentOptions { MaxSteps = 100, MaxTotalTokens = 200 }, FakeChatClient.ToolCall("echo"));

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.TokenLimit);
        result.TotalTokens.ShouldBe(240);
        result.Steps.ShouldBe(2);
    }

    [Fact]
    public async Task The_wall_clock_limit_stops_the_run()
    {
        FakeTimeProvider time = new();
        Harness harness = new(
            new AgentOptions { MaxSteps = 100, MaxWallClockSeconds = 60 },
            FakeChatClient.ToolCall("echo"))
        {
            TimeProvider = time,
        };
        harness.Client.OnRequest = _ => time.Advance(TimeSpan.FromSeconds(30));

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.TimeLimit);
        result.Steps.ShouldBe(2);
    }

    [Fact]
    public async Task The_cost_limit_stops_the_run()
    {
        Harness harness = new(
            new AgentOptions { MaxSteps = 100, MaxCostUsd = 0.15m },
            FakeChatClient.ToolCall("echo"))
        {
            RoleOptions = new ModelRoleOptions
            {
                Endpoint = "http://localhost/v1",
                ModelAlias = "worker",
                InputCostPerMillionTokens = 1000m,
                OutputCostPerMillionTokens = 0m,
            },
        };

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.CostLimit);
        result.EstimatedCostUsd.ShouldBeGreaterThan(0.15m);
        result.Steps.ShouldBe(2);
    }

    [Fact]
    public async Task Repeated_invalid_tool_calls_stop_the_run()
    {
        Harness harness = new(
            new AgentOptions { MaxSteps = 100, MaxConsecutiveInvalidToolCalls = 2 },
            FakeChatClient.ToolCall("no_such_tool"));

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.ToolFailureLimit);
        result.ToolCallsTotal.ShouldBe(2);
        result.ToolCallsValid.ShouldBe(0);
        result.ToolCallValidityRate.ShouldBe(0d);
    }

    [Fact]
    public async Task A_failing_model_call_stops_the_run_without_throwing()
    {
        Harness harness = new(FakeChatClient.Text("unused"));
        harness.Client.ThrowOnNextCall = new HttpRequestException("connection refused");

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.ModelError);
        result.Error.ShouldContain("connection refused");

        // ModelError is one enum value over several unrelated failures, so the run has to say
        // which role and which endpoint it was: without them the transcript records that
        // something went wrong and nothing about where to go and fix it.
        result.Error.ShouldContain("worker");
        result.Error.ShouldContain("http://localhost/v1");
    }

    [Fact]
    public async Task Cancellation_stops_the_run_gracefully()
    {
        Harness harness = new(FakeChatClient.ToolCall("echo"));
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();

        AgentRunResult result = await harness.RunAsync(cancellationToken: cancellation.Token);

        result.StopReason.ShouldBe(AgentStopReason.Cancelled);
        result.Steps.ShouldBe(0);
    }

    [Fact]
    public async Task A_reply_cut_off_by_the_output_ceiling_is_nudged_once_and_then_stops_the_run()
    {
        // Run b1b9763c: a reasoning model spent all 4096 output tokens of step 0 thinking, came
        // back with an empty message and finish_reason "length", and the loop read "no tool
        // call" as "goal met". The ceiling is not an answer: one nudge, then a stop that says so.
        Harness harness = new(
            FakeChatClient.Truncated(reasoning: "Let me plan the whole application first..."),
            FakeChatClient.Truncated(reasoning: "Actually, let me reconsider the structure..."));

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.OutputTruncated);
        result.RanToCompletion.ShouldBeFalse();
        result.Steps.ShouldBe(2);
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain("4096 tokens");
        result.Error.ShouldContain("MaxOutputTokens");

        // The nudge went back as a user turn after the truncated reply, and it asks for the
        // next step rather than for the whole answer again.
        IReadOnlyList<ChatMessage> secondPrompt = harness.Client.Requests[1].Messages;
        secondPrompt[^1].Role.ShouldBe(ChatRole.User);
        secondPrompt[^1].Text.ShouldContain("cut off after 4096 tokens");
        secondPrompt[^1].Text.ShouldContain("exactly one tool");

        // The record says what each step was, and neither says "Completed".
        harness.StepLogger.Steps.Count.ShouldBe(2);
        harness.StepLogger.Steps[0].Outcome.ShouldBe("continued");
        harness.StepLogger.Steps[0].FinishReason.ShouldBe("length");
        harness.StepLogger.Steps[0].Error.ShouldNotBeNull();
        harness.StepLogger.Steps[0].Error.ShouldContain("cut off");
        harness.StepLogger.Steps[1].Outcome.ShouldBe(nameof(AgentStopReason.OutputTruncated));
    }

    [Fact]
    public async Task A_model_that_acts_after_the_truncation_nudge_carries_on_normally()
    {
        Harness harness = new(
            FakeChatClient.Truncated(),
            FakeChatClient.ToolCall("echo", new Dictionary<string, object?> { ["text"] = "hello" }),
            FakeChatClient.Text("Echoed."));

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.Completed);
        result.Steps.ShouldBe(3);
        result.ToolCallsTotal.ShouldBe(1);
        result.FinalText.ShouldBe("Echoed.");
    }

    [Fact]
    public async Task A_truncated_reply_is_not_judged_as_a_completion_claim()
    {
        // A partial final summary the ceiling cut off is still a cut-off reply: the loop nudges
        // rather than treating the fragment as the answer.
        Harness harness = new(
            FakeChatClient.Truncated(text: "The work is done. In summary, the"),
            FakeChatClient.Text("Done: the echo tool was not needed."));

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.Completed);
        result.Steps.ShouldBe(2);
        result.FinalText.ShouldBe("Done: the echo tool was not needed.");
    }

    [Fact]
    public async Task The_model_reasoning_is_recorded_on_the_step_beside_its_text()
    {
        Harness harness = new(FakeChatClient.Reasoned("The goal is trivial; answer directly.", "All done."));

        await harness.RunAsync();

        StepRecord record = harness.StepLogger.Steps.ShouldHaveSingleItem();
        record.ResponseText.ShouldBe("All done.");
        record.ResponseReasoning.ShouldBe("The goal is trivial; answer directly.");
    }

    [Fact]
    public async Task The_run_metrics_carry_what_was_thought_and_at_which_level()
    {
        ChatResponse reasonedCall = new(new ChatMessage(
            ChatRole.Assistant,
            [
                new TextReasoningContent("Plan: call echo."),
                new FunctionCallContent("c1", "echo", new Dictionary<string, object?> { ["text"] = "hi" }),
            ]))
        {
            FinishReason = ChatFinishReason.ToolCalls,
            Usage = new UsageDetails { InputTokenCount = 100, OutputTokenCount = 20, TotalTokenCount = 120 },
        };
        Harness harness = new(reasonedCall, FakeChatClient.Text("Echoed."));
        harness.RoleOptions.Reasoning.Level = ReasoningLevel.Low;

        await harness.RunAsync();

        GlassCoder.Core.Metrics.RunMetrics metrics = harness.Metrics.Last.ShouldNotBeNull();
        metrics.ReasoningCharacters.ShouldBe("Plan: call echo.".Length);
        metrics.ReasoningSteps.ShouldBe(1);
        metrics.ReasoningLevel.ShouldBe("Low");
    }

    [Fact]
    public async Task Every_step_and_the_run_record_say_the_level_the_role_was_asked_at()
    {
        // The transcript file is what the retrospective reads, so the setting is on the record
        // twice: on each step, and on the run. The words sent are the pipeline's to say, and the
        // test harness has no pipeline stage, so here the request is null and the level is not.
        Harness harness = new(FakeChatClient.ToolCall("echo"), FakeChatClient.Text("done"));
        harness.RoleOptions.Reasoning.Level = ReasoningLevel.Off;

        await harness.RunAsync();

        harness.StepLogger.Steps.ShouldAllBe(step => step.ReasoningLevel == "Off");
        harness.StepLogger.Run.ShouldNotBeNull().ReasoningLevel.ShouldBe("Off");
    }

    [Fact]
    public async Task A_step_without_reasoning_records_none()
    {
        Harness harness = new(FakeChatClient.Text("All done."));

        await harness.RunAsync();

        harness.StepLogger.Steps.ShouldHaveSingleItem().ResponseReasoning.ShouldBeNull();
    }

    [Fact]
    public async Task Long_reasoning_is_capped_keeping_its_head_and_its_tail()
    {
        // The tail is what the model was doing when the ceiling stopped it - the part worth
        // reading on a truncated step - so a cap that kept only the head would drop the evidence.
        string reasoning = string.Concat(Enumerable.Range(0, 4000).Select(i => $"line {i:D4};"));
        Harness harness = new(FakeChatClient.Truncated(reasoning: reasoning), FakeChatClient.Text("done"));

        await harness.RunAsync();

        string recorded = harness.StepLogger.Steps[0].ResponseReasoning.ShouldNotBeNull();
        recorded.Length.ShouldBeLessThan(reasoning.Length);
        recorded.Length.ShouldBeLessThan(13_000);
        recorded.ShouldStartWith("line 0000");
        recorded.ShouldEndWith("line 3999;");
        recorded.ShouldContain("characters elided");
    }

    [Fact]
    public async Task A_handled_tool_failure_is_a_valid_call_and_the_run_carries_on()
    {
        Harness harness = new(FakeChatClient.ToolCall("fails"), FakeChatClient.Text("Recovered."));

        AgentRunResult result = await harness.RunAsync();

        result.StopReason.ShouldBe(AgentStopReason.Completed);
        result.ToolCallsTotal.ShouldBe(1);
        result.ToolCallsValid.ShouldBe(1);
    }

    [Fact]
    public async Task Every_step_is_recorded_with_the_transcript_schema()
    {
        Harness harness = new(
            FakeChatClient.ToolCall("echo", new Dictionary<string, object?> { ["text"] = "hello" }),
            FakeChatClient.Text("Echoed."));

        AgentRunResult result = await harness.RunAsync();

        harness.StepLogger.Steps.Count.ShouldBe(2);

        StepRecordAssertions.ShouldDescribeAToolStep(harness.StepLogger.Steps[0], result.RunId);
        harness.StepLogger.Steps[1].Outcome.ShouldBe(nameof(AgentStopReason.Completed));
        harness.StepLogger.Steps[1].ResponseText.ShouldBe("Echoed.");
        harness.StepLogger.Steps.Select(s => s.StepIndex).ShouldBe([0, 1]);
    }

    [Fact]
    public async Task The_run_result_carries_the_full_message_history()
    {
        Harness harness = new(FakeChatClient.ToolCall("echo"), FakeChatClient.Text("done"));

        AgentRunResult result = await harness.RunAsync();

        result.Messages[0].Role.ShouldBe(ChatRole.System);
        result.Messages[1].Role.ShouldBe(ChatRole.User);
        result.Messages.ShouldContain(m => m.Role == ChatRole.Tool);
    }

    private static class StepRecordAssertions
    {
        public static void ShouldDescribeAToolStep(Core.Diagnostics.StepRecord record, string runId)
        {
            record.RunId.ShouldBe(runId);
            record.TaskId.ShouldBe("task-1");
            record.StepIndex.ShouldBe(0);
            record.Role.ShouldBe("worker");
            record.Outcome.ShouldBe("continued");
            record.Prompt.Count.ShouldBe(2);
            record.Prompt[0].Role.ShouldBe("system");
            record.ToolCalls.ShouldHaveSingleItem();
            record.ToolCalls[0].Name.ShouldBe("echo");
            record.ToolCalls[0].Parsed.ShouldBeTrue();
            record.ToolCalls[0].Status.ShouldBe(nameof(ToolCallStatus.Succeeded));
            record.ToolCalls[0].Result.ShouldContain("hello");
            record.TotalTokens.ShouldBe(120);
            record.ModelLatencyMs.ShouldBeGreaterThanOrEqualTo(0);
        }
    }

    /// <summary>
    /// What the run executed, counted, on the result the operator's status bar reads and on the
    /// run record the retrospective reads (workplan task 88).
    /// <para>
    /// Run 60f02f2c reported "3 trials" over one execution, one cache hit and a build. The flag
    /// that would have contradicted it was in the harness at that moment and had exactly one
    /// reader - the progress sentry's streak counter - so the operator spent a whole run finding
    /// out. The ledger is a statement of record and never a gate: it does not refuse the claim, it
    /// stands beside it.
    /// </para>
    /// </summary>
    [Fact]
    public async Task The_run_says_how_much_of_what_it_reported_it_actually_ran()
    {
        Harness harness = new(
            FakeChatClient.ToolCall("run_tests", new Dictionary<string, object?> { ["path"] = "." }),
            FakeChatClient.ToolCall("run_tests", new Dictionary<string, object?> { ["path"] = "." }),
            FakeChatClient.Text("Ran three trials; all green."));

        AgentRunResult result = await harness.RunAsync();

        result.Ledger.ShouldBe("2 test executions (1 served from cache, 1 new)");

        // And on the record, because that is what the retrospective's digest reads: the
        // transcript's copy of an observation is redacted and capped, so a count derived from it
        // afterwards would be a count of what survived the log.
        harness.StepLogger.Run.ShouldNotBeNull()
            .Ledger.ShouldBe("2 test executions (1 served from cache, 1 new)");
    }

    /// <summary>
    /// What the harness recognised on the way past, on the record (workplan task 91).
    /// <para>
    /// Recorded and nothing else. Three of the sentry's rules have nudged the model for months
    /// without ever being counted, so whether they predict a run that fails has never been a
    /// question anybody could answer from the logs.
    /// </para>
    /// </summary>
    [Fact]
    public async Task The_run_records_which_conditions_the_harness_recognised()
    {
        Harness harness = new(
            FakeChatClient.ToolCall("fails"),
            FakeChatClient.ToolCall("fails"),
            FakeChatClient.ToolCall("fails"),
            FakeChatClient.Text("I cannot get past that."));

        AgentRunResult result = await harness.RunAsync();

        result.Triggers.ShouldNotBeNull()[SupervisionTrigger.SameError].ShouldBe(1);
        harness.StepLogger.Run.ShouldNotBeNull().Triggers.ShouldNotBeNull()
            .ShouldContainKey(SupervisionTrigger.SameError);
    }

    /// <summary>
    /// Which arm the run was, on the record (workplan task 94). Two runs of one goal, one
    /// supervised and one not, are two arms, and a transcript that omits which one ran cannot say
    /// so - the reason <c>CriticRole</c> is recorded beside it.
    /// </summary>
    [Fact]
    public async Task The_record_says_whether_the_run_was_supervised()
    {
        Harness harness = new(FakeChatClient.Text("Done."));

        await harness.RunAsync(supervised: true);
        harness.StepLogger.Run.ShouldNotBeNull().Supervised.ShouldBeTrue();
    }

    [Fact]
    public async Task An_ordinary_run_is_not_supervised()
    {
        Harness harness = new(FakeChatClient.Text("Done."));

        await harness.RunAsync();
        harness.StepLogger.Run.ShouldNotBeNull().Supervised.ShouldBeFalse();
    }

    [Fact]
    public async Task A_run_that_recognised_nothing_records_nothing()
    {
        Harness harness = new(FakeChatClient.ToolCall("echo"), FakeChatClient.Text("Done."));

        AgentRunResult result = await harness.RunAsync();

        result.Triggers.ShouldBeNull();
    }

    [Fact]
    public async Task A_run_that_executed_none_of_it_declares_nothing()
    {
        Harness harness = new(FakeChatClient.Text("Nothing needed doing."));

        AgentRunResult result = await harness.RunAsync();

        result.Ledger.ShouldBeNull();
    }

    /// <summary>Wires a loop over a scripted client, a real registry and a recording step logger.</summary>
    private sealed class Harness
    {
        private readonly AgentOptions _options;

        public Harness(params ChatResponse[] responses)
            : this(new AgentOptions(), responses)
        {
        }

        public Harness(AgentOptions options, params ChatResponse[] responses)
        {
            _options = options;
            Client = new FakeChatClient(responses);
        }

        public FakeChatClient Client { get; }

        public RecordingStepLogger StepLogger { get; } = new();

        public RecordingMetricsRecorder Metrics { get; } = new();

        public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

        public ModelRoleOptions RoleOptions { get; init; } =
            new() { Endpoint = "http://localhost/v1", ModelAlias = "worker" };

        public Task<AgentRunResult> RunAsync(bool supervised = false, CancellationToken cancellationToken = default)
        {
            AgentLoop loop = new(
                new FakeChatClientFactory(Client, RoleOptions),
                new ToolRegistry([new TestTools()]),
                StepLogger,
                TestContextAssembler.Create(),
                Metrics,
                Options.Create(_options),
                timeProvider: TimeProvider);

            return loop.RunAsync(
                new AgentRunRequest { TaskId = "task-1", Goal = "Do the thing.", Supervised = supervised },
                cancellationToken);
        }
    }

    private sealed class TestTools : IToolSet
    {
        [GlassCoderTool("echo", Order = 1)]
        [Description("Echoes text back, for tests.")]
        public ToolObservation<EchoData> Echo([Description("Text to echo back.")] string text = "hello") =>
            Observation.Ok("echo", new EchoData(text), "echoed");

        [GlassCoderTool("fails", Order = 2)]
        [Description("Always reports a handled failure, for tests.")]
        public ToolObservation<EchoData> Fails() =>
            Observation.Fail<EchoData>("fails", ToolErrorCodes.NotFound, "nothing here");

        private int _testRuns;

        /// <summary>
        /// A suite whose second answer is its first one, repeated - the shape run 60f02f2c's step 2
        /// was handed and reported as a second trial.
        /// </summary>
        [GlassCoderTool("run_tests", Order = 3)]
        [Description("Runs the tests, for tests.")]
        public ToolObservation<EchoData> RunTests([Description("Where.")] string path = ".") =>
            ++_testRuns == 1
                ? Observation.Ok("run_tests", new EchoData(path), "All 3 tests passed.")
                : Observation.Ok(
                    "run_tests",
                    new EchoData(path),
                    "All 3 tests passed (unchanged since the last run, so this result was reused).",
                    reused: true);
    }

    public sealed record EchoData([property: Description("The echoed text.")] string Value);
}
