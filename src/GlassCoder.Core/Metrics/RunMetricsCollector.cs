using System.Text.Json;
using GlassCoder.Core.Agent;
using GlassCoder.Core.Verification;
using GlassCoder.Tools.Registry;

namespace GlassCoder.Core.Metrics;

/// <summary>
/// Accumulates the Section 11 indicators as a run happens (workplan task 20).
/// <para>
/// It reads the observations the tools already return rather than asking the tools to report
/// metrics themselves. That keeps measurement out of the tool contract - a tool's job is to do
/// the thing and describe what happened - and it means the numbers describe what the model
/// actually saw, which is the thing being measured.
/// </para>
/// </summary>
public sealed class RunMetricsCollector
{
    private int _editsSinceBreak;
    private bool _broken;

    /// <summary>Edits applied.</summary>
    public int Edits { get; private set; }

    /// <summary>Edits followed by a failing build.</summary>
    public int EditsWithCompileErrors { get; private set; }

    /// <summary>Builds run.</summary>
    public int Builds { get; private set; }

    /// <summary>Builds that failed.</summary>
    public int BuildFailures { get; private set; }

    /// <summary>Test runs.</summary>
    public int TestRuns { get; private set; }

    /// <summary>Test runs that were red.</summary>
    public int TestFailures { get; private set; }

    /// <summary>Edits taken to restore a compiling state after the most recent break.</summary>
    public int EditsToGreen { get; private set; }

    /// <summary>Times the agent was in a failing state.</summary>
    public int RecoveryOpportunities { get; private set; }

    /// <summary>Times it got back out of one.</summary>
    public int Recoveries { get; private set; }

    /// <summary>Diagnostics the compiler reported.</summary>
    public int DiagnosticsReported { get; private set; }

    /// <summary>Diagnostics the summariser showed.</summary>
    public int DiagnosticsShown { get; private set; }

    /// <summary>Folds one executed tool call into the running totals.</summary>
    public void Observe(ToolInvocation invocation)
    {
        ArgumentNullException.ThrowIfNull(invocation);

        if (!invocation.IsValid)
        {
            return;
        }

        JsonElement? data = Payload(invocation.Result);

        switch (invocation.ToolName)
        {
            case "edit_file":
            case "create_file":
                if (invocation.Status == ToolCallStatus.Succeeded)
                {
                    Edits++;
                    _editsSinceBreak++;
                }

                break;

            case "build":
                ObserveBuild(data);
                break;

            case "run_tests":
                ObserveTests(data);
                break;

            default:
                break;
        }
    }

    /// <summary>Records what a diagnostic summary hid, which is what the cascade ratio measures.</summary>
    public void ObserveDiagnostics(int reported, int shown)
    {
        DiagnosticsReported += reported;
        DiagnosticsShown += shown;
    }

    /// <summary>
    /// Folds a verification-ladder climb into the same counters the build and test tools feed
    /// (workplan task 36). A run whose oracles the harness drove must measure like one whose
    /// oracles the model called itself, or recovery rate would depend on who pressed the button.
    /// </summary>
    public void ObserveVerification(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        foreach (RungResult rung in report.Results)
        {
            if (rung.Skipped)
            {
                continue;
            }

            if (rung.Unverified)
            {
                UnverifiedVerifications++;
            }

            switch (rung.Rung)
            {
                case VerificationRung.Syntax when !rung.Passed:
                    // A syntax error in the working tree is a broken state even though no
                    // build ran to prove it - the compile rung it blocked would only agree.
                    if (Edits > 0)
                    {
                        EditsWithCompileErrors++;
                    }

                    if (!_broken)
                    {
                        _broken = true;
                        RecoveryOpportunities++;
                        _editsSinceBreak = 0;
                    }

                    break;

                case VerificationRung.Compile:
                    ObserveBuildOutcome(rung.Passed);
                    break;

                case VerificationRung.UnitTests:
                case VerificationRung.FullSuite:
                    ObserveTestOutcome(rung.Passed);
                    break;

                default:
                    break;
            }
        }
    }

    /// <summary>Completion critique panels that ran this run - at most two, by construction.</summary>
    public int CompletionCritiquePanels { get; private set; }

    /// <summary>How many of them refuted the finished work.</summary>
    public int CompletionCritiqueRefusals { get; private set; }

    /// <summary>
    /// Whether the run finished with a refutation standing.
    /// <para>
    /// The number this file was missing. It has now happened in runs <c>216360bf</c>,
    /// <c>d5edbc59</c> and <c>ae72c5ad</c>; each was recorded on its own transcript and none was
    /// countable across runs, so "is this getting better or worse" could only be answered by
    /// reading three transcripts by hand. Not a verdict on the run - completing over an advisory
    /// refutation is allowed and sometimes right - but a rate worth watching.
    /// </para>
    /// </summary>
    public bool CompletedOverRefutation { get; private set; }

    /// <summary>
    /// Rungs that ran, failed nothing and verified nothing - a test rung that discovered no test.
    /// Counted for the same reason: an arm whose greens are mostly this is not the arm its pass
    /// rate says it is.
    /// </summary>
    public int UnverifiedVerifications { get; private set; }

    /// <summary>Whether the barrier was armed for this run at all (workplan task 96).</summary>
    public bool Supervised { get; set; }

    /// <summary>Times the barrier armed and the worker was held at a boundary.</summary>
    public int SupervisionPauses { get; private set; }

    /// <summary>How many of those the tool's own result had already answered, for nothing.</summary>
    public int SupervisionClearedOnRevalidation { get; private set; }

    /// <summary>How many actually asked something of a model.</summary>
    public int SupervisionDeliberations { get; private set; }

    /// <summary>How many asked the worker for something rather than saying carry on.</summary>
    public int SupervisionInterventions { get; private set; }

    /// <summary>
    /// Counts one arm-and-release (workplan task 96). The cheap outcomes are counted because they
    /// are most of the design: a supervisor that never fires and one that fires and is always right
    /// look identical unless the releases are on the record too.
    /// </summary>
    /// <param name="release">Why the worker was let go.</param>
    /// <param name="deliberated">Whether anything was asked of a model.</param>
    /// <param name="intervened">Whether the answer asked the worker for something.</param>
    public void ObserveSupervision(string release, bool deliberated, bool intervened)
    {
        SupervisionPauses++;

        if (string.Equals(release, "ClearedOnRevalidation", StringComparison.Ordinal))
        {
            SupervisionClearedOnRevalidation++;
        }

        if (deliberated)
        {
            SupervisionDeliberations++;
        }

        if (intervened)
        {
            SupervisionInterventions++;
        }
    }

    /// <summary>Records what one completion panel concluded.</summary>
    public void ObserveCompletionCritique(bool refuted)
    {
        CompletionCritiquePanels++;
        if (refuted)
        {
            CompletionCritiqueRefusals++;
        }
    }

    /// <summary>Records that the run completed anyway, with the panel unconvinced.</summary>
    public void ObserveCompletionOverRefutation() => CompletedOverRefutation = true;

    /// <summary>Characters of reasoning the server returned, summed over the run's steps.</summary>
    public long ReasoningCharacters { get; private set; }

    /// <summary>Steps whose response carried any reasoning.</summary>
    public int ReasoningSteps { get; private set; }

    /// <summary>The role's reasoning level as the run was asked, for the metrics row. Set by the loop.</summary>
    public string? ReasoningLevel { get; set; }

    /// <summary>Records what one step's response thought, by length. Zero records nothing.</summary>
    public void ObserveReasoning(long characters)
    {
        if (characters <= 0)
        {
            return;
        }

        ReasoningCharacters += characters;
        ReasoningSteps++;
    }

    /// <summary>
    /// What retrieval spent this run (workplan task 61), or null when no policy was in play.
    /// <para>
    /// Set by the loop from <c>IRetrievalPolicy.Stats</c> before the record is built. The policy
    /// has counted these since task 55 and nothing read them - its own summary said "read by the
    /// metrics recorder" while no recorder did, which is the kind of comment that ages into a lie.
    /// </para>
    /// </summary>
    public GlassCoder.Tools.Retrieval.RetrievalStats? Retrieval { get; set; }

    /// <summary>Builds the record for a finished run.</summary>
    public RunMetrics Build(AgentRunResult result, string source, bool? oraclePassed, DateTimeOffset recordedAt)
    {
        ArgumentNullException.ThrowIfNull(result);

        return new RunMetrics
        {
            RunId = result.RunId,
            TaskId = result.TaskId,
            Role = source,
            Attempt = result.Attempt,
            CriticRole = result.CriticRole,
            Source = source,
            RecordedAt = recordedAt,
            StopReason = result.StopReason.ToString(),
            OraclePassed = oraclePassed,
            Steps = result.Steps,
            InputTokens = result.InputTokens,
            OutputTokens = result.OutputTokens,
            TotalTokens = result.TotalTokens,
            WallClockMs = result.Elapsed.TotalMilliseconds,
            CostUsd = result.EstimatedCostUsd,
            ToolCallsTotal = result.ToolCallsTotal,
            ToolCallsValid = result.ToolCallsValid,
            Edits = Edits,
            EditsWithCompileErrors = EditsWithCompileErrors,
            Builds = Builds,
            BuildFailures = BuildFailures,
            TestRuns = TestRuns,
            TestFailures = TestFailures,
            EditsToGreen = EditsToGreen,
            RecoveryOpportunities = RecoveryOpportunities,
            Recoveries = Recoveries,
            DiagnosticsReported = DiagnosticsReported,
            DiagnosticsShown = DiagnosticsShown,
            RetrievalCallsAllowed = Retrieval?.Allowed ?? 0,
            RetrievalCallsBlocked = Retrieval?.Blocked ?? new Dictionary<string, int>(StringComparer.Ordinal),
            RetrievalCharsReturned = Retrieval?.CharsReturned ?? 0,
            Supervised = Supervised,
            SupervisionPauses = SupervisionPauses,
            SupervisionClearedOnRevalidation = SupervisionClearedOnRevalidation,
            SupervisionDeliberations = SupervisionDeliberations,
            SupervisionInterventions = SupervisionInterventions,
            CompletionCritiquePanels = CompletionCritiquePanels,
            CompletionCritiqueRefusals = CompletionCritiqueRefusals,
            CompletedOverRefutation = CompletedOverRefutation,
            UnverifiedVerifications = UnverifiedVerifications,
            ReasoningCharacters = ReasoningCharacters,
            ReasoningSteps = ReasoningSteps,
            ReasoningLevel = ReasoningLevel,
        };
    }

    private void ObserveBuild(JsonElement? data)
    {
        int errors = Count(data, "totalErrors");
        ObserveDiagnostics(errors, Math.Min(errors, CountedEntries(data)));
        ObserveBuildOutcome(Flag(data, "succeeded") ?? false);
    }

    private void ObserveBuildOutcome(bool succeeded)
    {
        Builds++;

        if (succeeded)
        {
            if (_broken)
            {
                // The agent broke the build and got itself back out. That round trip is what
                // edits-to-green and recovery rate are counting.
                Recoveries++;
                EditsToGreen = _editsSinceBreak;
                _broken = false;
            }

            _editsSinceBreak = 0;
            return;
        }

        BuildFailures++;
        if (Edits > 0)
        {
            EditsWithCompileErrors++;
        }

        if (!_broken)
        {
            _broken = true;
            RecoveryOpportunities++;
            _editsSinceBreak = 0;
        }
    }

    private void ObserveTests(JsonElement? data) => ObserveTestOutcome(Flag(data, "ok") ?? false);

    private void ObserveTestOutcome(bool ok)
    {
        TestRuns++;

        if (ok)
        {
            if (_broken)
            {
                Recoveries++;
                _broken = false;
            }

            return;
        }

        TestFailures++;
        if (!_broken)
        {
            _broken = true;
            RecoveryOpportunities++;
        }
    }

    /// <summary>
    /// How many diagnostics the summary actually listed, read back out of its rendered text.
    /// </summary>
    private static int CountedEntries(JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } payload ||
            !payload.TryGetProperty("diagnostics", out JsonElement text) ||
            text.ValueKind != JsonValueKind.String)
        {
            return 0;
        }

        string? rendered = text.GetString();
        if (string.IsNullOrEmpty(rendered))
        {
            return 0;
        }

        int entries = 0;
        foreach (string line in rendered.Split('\n'))
        {
            if (line.StartsWith("  ", StringComparison.Ordinal) && !line.Contains('…', StringComparison.Ordinal))
            {
                entries++;
            }
        }

        return entries;
    }

    private static JsonElement? Payload(object? result)
    {
        JsonElement element;
        switch (result)
        {
            case JsonElement json:
                element = json;
                break;

            default:
                if (result is null)
                {
                    return null;
                }

                try
                {
                    element = JsonSerializer.SerializeToElement(result, ToolFunctionFactory.SerializerOptions);
                }
                catch (NotSupportedException)
                {
                    return null;
                }

                break;
        }

        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty("data", out JsonElement data)
            ? data
            : null;
    }

    // Both readers check the payload is an object first. TryGetProperty throws on anything else,
    // and metrics are a bystander here: a tool whose payload is not the shape this expected must
    // cost a missing number, never the run.
    private static bool? Flag(JsonElement? data, string property) =>
        data is { ValueKind: JsonValueKind.Object } payload &&
        payload.TryGetProperty(property, out JsonElement value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static int Count(JsonElement? data, string property) =>
        data is { ValueKind: JsonValueKind.Object } payload &&
        payload.TryGetProperty(property, out JsonElement value) &&
        value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : 0;
}
