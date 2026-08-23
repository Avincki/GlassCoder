using GlassCoder.Core.Diagnostics;
using GlassCoder.Core.Verification;

namespace GlassCoder.Core.Tests;

/// <summary>
/// The reasoning settings in the digest the retrospective reasons from (HISTORY 2026-08-23).
/// Read off the steps, the way the models are: a run whose worker thought for 12,000 characters
/// on step 0 and one whose worker did not are two different experiments, and a reviewer that was
/// not told which it was reading would attribute the difference to the harness.
/// </summary>
public sealed class RetrospectiveReasoningTests
{
    [Fact]
    public void The_run_header_says_the_level_the_words_it_was_said_in_and_what_came_back()
    {
        string digest = RetrospectiveTranscript.Render(
            [
                Step("run-1", 0, level: "Off", request: """chat_template_kwargs={"enable_thinking": false}""", reasoning: null),
                Step("run-1", 1, level: "Off", request: """chat_template_kwargs={"enable_thinking": false}""", reasoning: null),
            ],
            Request("run-1"));

        digest.ShouldContain("""- Reasoning: worker Off, sent as `chat_template_kwargs={"enable_thinking": false}` · no reasoning returned in 2 steps""");
    }

    [Fact]
    public void A_thinking_run_reports_how_much_it_thought_and_how_many_steps_the_ceiling_cut()
    {
        // Run b1b9763c in miniature: the worker asked at the server's default, step 0 thought for
        // 12k characters and was cut before any call, step 1 thought briefly and called a tool.
        string digest = RetrospectiveTranscript.Render(
            [
                Step("run-1", 0, level: "ServerDefault", request: null, reasoning: new string('x', 12_034), finish: "length", call: false),
                Step("run-1", 1, level: "ServerDefault", request: null, reasoning: new string('y', 400), finish: "tool_calls"),
            ],
            Request("run-1"));

        digest.ShouldContain("- Reasoning: worker ServerDefault (nothing sent) · thinking returned: 12,434 characters over 2 of 2 steps · 1 step cut off by the output ceiling before any tool call");
    }

    [Fact]
    public void A_step_the_ceiling_cut_shows_its_thinking_at_both_ends_and_a_step_that_called_shows_only_the_size()
    {
        string began = "The user wants a WPF converter. Plan: create the project, ";
        string ended = " Wait, maybe the verification tool is compiling the file in isolation.";
        string cut = began + new string('.', 2000) + ended;

        string digest = RetrospectiveTranscript.Render(
            [
                Step("run-1", 0, level: "High", request: "reasoning_effort=\"xhigh\"", reasoning: cut, finish: "length", call: false),
                Step("run-1", 1, level: "High", request: "reasoning_effort=\"xhigh\"", reasoning: "Short thought.", finish: "tool_calls"),
            ],
            Request("run-1"));

        digest.ShouldContain("- thinking: 2,128 characters of reasoning, cut off by the output ceiling before any tool call or answer");
        digest.ShouldContain("- it began: The user wants a WPF converter.");
        digest.ShouldContain("Wait, maybe the verification tool is compiling the file in isolation.");

        // The step that called a tool: the size, and not the text - the call is what mattered.
        digest.ShouldContain("- thinking: 14 characters of reasoning");
        digest.ShouldNotContain("it read: Short thought.");
    }

    [Fact]
    public void Runs_at_different_levels_are_flagged_once_at_the_top()
    {
        string digest = RetrospectiveTranscript.Render(
            [
                Step("run-1", 0, level: "ServerDefault", request: null, reasoning: new string('x', 3000)),
                Step("run-2", 0, level: "Off", request: """chat_template_kwargs={"enable_thinking": false}""", reasoning: null),
            ],
            Request("run-2"),
            runs: [Run("run-1"), Run("run-2")]);

        digest.ShouldContain("- Reasoning levels differ between runs: worker ServerDefault · worker Off.");
        digest.ShouldContain("may be the level rather than the harness");
    }

    [Fact]
    public void A_run_recorded_before_the_level_existed_says_nothing_rather_than_something_wrong()
    {
        string digest = RetrospectiveTranscript.Render(
            [Step("run-1", 0, level: null, request: null, reasoning: null)],
            Request("run-1"));

        digest.ShouldNotContain("- Reasoning:");
        digest.ShouldNotContain("- thinking:");
    }

    [Fact]
    public void The_plain_transcript_names_the_level_and_each_steps_thinking()
    {
        RunTranscript transcript = new(
            "run-1",
            Run("run-1"),
            [
                Step("run-1", 0, level: "Medium", request: "reasoning_effort=\"medium\"", reasoning: new string('x', 270)),
                Step("run-1", 1, level: "Medium", request: "reasoning_effort=\"medium\"", reasoning: null),
            ]);

        string text = transcript.ToText();

        text.ShouldContain("reasoning: Medium, sent as reasoning_effort=\"medium\"");
        text.ShouldContain("thinking: 270 characters");
    }

    private static RetrospectiveRequest Request(string runId) => new(runId)
    {
        Goal = "Build a converter.",
        StopReason = "Completed",
        Steps = 2,
        TotalTokens = 5_000,
    };

    private static StepRecord Step(
        string runId,
        int index,
        string? level,
        string? request,
        string? reasoning,
        string? finish = null,
        bool call = true) => new()
    {
        RunId = runId,
        TaskId = "desktop",
        StepIndex = index,
        Role = "worker",
        StartedAt = DateTimeOffset.UnixEpoch,
        Prompt = [],
        ToolCalls = call ? [new ToolCallRecord("c", "build", null, "Succeeded", true, 1, null, null, "built")] : [],
        ModelLatencyMs = 1,
        StepLatencyMs = 1,
        Outcome = "continued",
        ReasoningLevel = level,
        ReasoningRequest = request,
        ResponseReasoning = reasoning,
        FinishReason = finish,
    };

    private static RunRecord Run(string runId) => new()
    {
        RunId = runId,
        TaskId = "desktop",
        Role = "worker",
        Goal = "Build a converter.",
        SystemPrompt = "system",
        StartedAt = DateTimeOffset.UnixEpoch,
        CompletedAt = DateTimeOffset.UnixEpoch.AddMinutes(1),
        StopReason = "Completed",
        Steps = 2,
        FinalText = "done",
        InputTokens = 1,
        OutputTokens = 1,
        TotalTokens = 2,
        EstimatedCostUsd = 0,
        ElapsedMs = 60_000,
        ToolCallsTotal = 1,
        ToolCallsValid = 1,
    };
}
