using GlassCoder.Core.Diagnostics;
using GlassCoder.Core.Metrics;
using GlassCoder.Wpf.ViewModels;

namespace GlassCoder.Wpf.Tests;

/// <summary>
/// What the model thought, made visible (HISTORY 2026-08-23): the step row says how much, the
/// detail pane says what, and the metrics table says how much per run at which level.
/// </summary>
public sealed class TranscriptThinkingTests
{
    private static readonly DateTimeOffset Origin = new(2026, 8, 23, 14, 20, 0, TimeSpan.Zero);

    [Fact]
    public void A_step_without_reasoning_shows_a_dash()
    {
        Row(Step(reasoning: null)).Thinking.ShouldBe("-");
    }

    [Fact]
    public void A_step_with_reasoning_shows_its_length()
    {
        Row(Step(reasoning: new string('x', 428))).Thinking.ShouldBe("428");
        Row(Step(reasoning: new string('x', 12_034))).Thinking.ShouldBe("12.0k");
    }

    [Fact]
    public void A_step_the_ceiling_cut_off_says_so()
    {
        // Run b1b9763c: 12k characters of thinking, finish_reason length, nothing else. The badge
        // is what tells a reader why the tools column is empty and the latency column says 72 s.
        Row(Step(reasoning: new string('x', 12_034), finishReason: "length")).Thinking.ShouldBe("12.0k cut");
        Row(Step(reasoning: null, finishReason: "length")).Thinking.ShouldBe("cut");
    }

    [Fact]
    public void The_detail_pane_shows_the_reasoning_before_the_answer()
    {
        StepRecord record = Step(reasoning: "The goal is trivial; answer directly.") with { ResponseText = "done" };

        string detail = Row(record).Detail;

        detail.ShouldContain("[reasoning] The goal is trivial; answer directly.");
        detail.IndexOf("[reasoning]", StringComparison.Ordinal)
            .ShouldBeLessThan(detail.IndexOf("[assistant] done", StringComparison.Ordinal));
    }

    [Fact]
    public void The_metrics_row_averages_thinking_and_steps_per_run()
    {
        MetricsRowViewModel row = new(
            "Off",
            [Metrics(reasoningCharacters: 0, steps: 20), Metrics(reasoningCharacters: 24_000, steps: 30)],
            maxTokens: 1000);

        row.ThinkingCharacters.ShouldBe(12_000);
        row.ThinkingText.ShouldBe("12.0k");
        row.StepsToSolve.ShouldBe(25);

        new MetricsRowViewModel("None", [Metrics(reasoningCharacters: 0, steps: 1)], 1000).ThinkingText.ShouldBe("-");
        new MetricsRowViewModel("Small", [Metrics(reasoningCharacters: 428, steps: 1)], 1000).ThinkingText.ShouldBe("428");
    }

    private static StepRowViewModel Row(StepRecord record) => new(record, Origin);

    private static StepRecord Step(string? reasoning, string? finishReason = null) => new()
    {
        RunId = "run-1",
        TaskId = "task-1",
        StepIndex = 0,
        Role = "worker",
        StartedAt = Origin,
        Prompt = [],
        ToolCalls = [],
        ResponseReasoning = reasoning,
        FinishReason = finishReason,
        ModelLatencyMs = 100,
        StepLatencyMs = 120,
        Outcome = "continued",
    };

    private static RunMetrics Metrics(long reasoningCharacters, int steps) => new()
    {
        RunId = Guid.NewGuid().ToString("n"),
        TaskId = "desktop",
        Role = "loop",
        Source = "loop",
        RecordedAt = Origin,
        StopReason = "Completed",
        Steps = steps,
        InputTokens = 100,
        OutputTokens = 100,
        TotalTokens = 200,
        WallClockMs = 1000,
        CostUsd = 0,
        ToolCallsTotal = steps,
        ToolCallsValid = steps,
        Edits = 0,
        EditsWithCompileErrors = 0,
        Builds = 0,
        BuildFailures = 0,
        TestRuns = 0,
        TestFailures = 0,
        EditsToGreen = 0,
        RecoveryOpportunities = 0,
        Recoveries = 0,
        DiagnosticsReported = 0,
        DiagnosticsShown = 0,
        ReasoningCharacters = reasoningCharacters,
        ReasoningSteps = reasoningCharacters > 0 ? 1 : 0,
        ReasoningLevel = "Off",
    };
}
