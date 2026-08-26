using GlassCoder.Core.Context;
using GlassCoder.Core.Orchestration;
using GlassCoder.Core.Supervision;
using GlassCoder.Core.Verification;
using GlassCoder.Models.Configuration;
using GlassCoder.Tools.Execution;
using GlassCoder.Tools.Retrieval;
using GlassCoder.Tools.Verification;

namespace GlassCoder.Lab.Ablation;

/// <summary>
/// The arms worth running first (CLAUDE.md §17, workplan task 22).
/// <para>
/// Each one isolates a single lever from <c>capability ≈ model × harness × context</c>, because
/// an ablation that moves two things at once measures neither.
/// </para>
/// </summary>
public static class StandardArms
{
    /// <summary>
    /// Everything on. The number every other arm is read against.
    /// <para>
    /// It states the optional capabilities <em>off</em> rather than saying nothing about them,
    /// which is not the same as leaving them out. An arm is a configuration layer over whatever
    /// is already there, and what is already there includes the settings the desktop dialog
    /// saves - so an operator who switched retrieval on to try it would have made every arm
    /// silently a retrieval arm, and the comparison would measure nothing while looking exactly
    /// as it always does. A lever an arm does not name is a lever the arm does not control.
    /// </para>
    /// </summary>
    public static AblationArm Baseline { get; } = new(
        "baseline",
        "The full harness with every lever engaged, and every optional capability explicitly off.",
        NoOptionalCapabilities());

    /// <summary>Harness lever: does constrained decoding actually buy tool-call validity?</summary>
    public static AblationArm NoConstrainedDecoding { get; } = new(
        "no-constrained-decoding",
        "Constrained decoding off. Watch tool-call validity rate.",
        Lever($"{ModelsOptions.SectionName}:Roles:worker:ConstrainedDecoding:Enabled", "false"));

    /// <summary>Harness lever: is the pre-write compile check worth its latency?</summary>
    public static AblationArm NoPreWriteVerification { get; } = new(
        "no-prewrite-verification",
        "Edits are written without the in-memory compile check. Watch compile-error rate per edit.",
        Lever($"{VerificationOptions.SectionName}:VerifyEditsBeforeWrite", "false"));

    /// <summary>Context lever: does the always-loaded root earn its tokens?</summary>
    public static AblationArm NoContext { get; } = new(
        "no-context",
        "No always-loaded root context. Watch pass@1 and tokens-to-solve.",
        Lever($"{ContextOptions.SectionName}:RootContextFiles:0", string.Empty));

    /// <summary>Harness lever: does the summariser change outcomes, or only comfort?</summary>
    public static AblationArm UnsummarisedDiagnostics { get; } = new(
        "unsummarised-diagnostics",
        "Diagnostic cap raised to 500, so the model sees the cascade. Watch tokens and recovery rate.",
        Lever($"{VerificationOptions.SectionName}:MaxSummarisedDiagnostics", "500"));

    /// <summary>Verification lever: what does the Phase 2 critique pass do to recovery rate?</summary>
    public static AblationArm WithCritique { get; } = new(
        "with-critique",
        "Multi-critic refutation enabled on the critic role. Watch recovery rate.",
        Lever($"{CritiqueOptions.SectionName}:Enabled", "true"));

    /// <summary>Capability lever: do sub-agents earn their fan-out?</summary>
    public static AblationArm WithOrchestration { get; } = new(
        "with-orchestration",
        "Sub-agent orchestration enabled. Watch steps/tokens-to-solve and wall-clock.",
        Lever($"{OrchestrationOptions.SectionName}:Enabled", "true"));

    /// <summary>
    /// Capability lever: does watching the trajectory earn its interruptions? (Workplan task 96.)
    /// <para>
    /// Read against the unsupervised baseline on pass@1, tokens-to-solve and the share of runs that
    /// end in budget exhaustion - and read with <c>SupervisionInterventions</c> beside them, because
    /// a supervisor with good precision on genuinely stuck runs and poor precision overall makes the
    /// system worse while looking busy in the transcript.
    /// </para>
    /// <para>
    /// <strong>The confound has to be stated.</strong> <c>RunProgressSentry</c> already intervenes
    /// on every run, supervised or not, so this arm against the baseline is supervisor+sentry
    /// against sentry. Separating the two needs a sentry-off arm; what task 91's counters give is
    /// the ability to ask the question at all.
    /// </para>
    /// </summary>
    public static AblationArm WithSupervision { get; } = new(
        "with-supervision",
        "Trajectory supervision armed on every run. Watch pass@1, tokens-to-solve, budget " +
        "exhaustion and interventions - and read it as supervisor+sentry, not supervisor alone.",
        Lever($"{SupervisionOptions.SectionName}:Enabled", "true"));

    /// <summary>Capability lever: does a shell change outcomes the typed tools cannot reach?</summary>
    public static AblationArm WithBash { get; } = new(
        "with-bash",
        "The bash tool enabled inside the existing sandbox. Watch pass@1 and validity.",
        Lever($"{SandboxOptions.SectionName}:EnableBashTool", "true"));

    /// <summary>The combination: every dormant capability at once, read against each one alone.</summary>
    public static AblationArm AllCapabilities { get; } = new(
        "all-capabilities",
        "Critique, orchestration and bash together - the task 38 combination row.",
        Levers(
            ($"{CritiqueOptions.SectionName}:Enabled", "true"),
            ($"{OrchestrationOptions.SectionName}:Enabled", "true"),
            ($"{SandboxOptions.SectionName}:EnableBashTool", "true")));

    /// <summary>
    /// Model lever: where does the thinking happen - inside the model's think block, or in the
    /// harness's visible loop? (HISTORY 2026-08-23.)
    /// <para>
    /// One arm per level, each naming the level explicitly, because the level is whatever the
    /// desktop dialog last saved and an arm that did not say would measure that instead. Read
    /// pass@1, steps, tokens-to-solve and wall-clock across the five: the hypothesis the worker
    /// ships on - Off, because its output per call is one tool call and thinking that is not
    /// written into the conversation is gone when the call ends - is a hypothesis, and this is
    /// the table that tests it. <c>reasoning-high</c> sends the role's configured HighValue;
    /// vLLM 0.27 serving Qwen3.8 wants <c>xhigh</c> there and refuses <c>high</c>.
    /// </para>
    /// </summary>
    public static AblationArm ReasoningOff { get; } = new(
        "reasoning-off",
        "Worker thinking off. Watch wall-clock, tokens-to-solve and pass@1 against the other levels.",
        Lever(ReasoningLevelKey, nameof(ReasoningLevel.Off)));

    /// <inheritdoc cref="ReasoningOff" />
    public static AblationArm ReasoningLow { get; } = new(
        "reasoning-low",
        "Worker at the server's lowest thinking effort.",
        Lever(ReasoningLevelKey, nameof(ReasoningLevel.Low)));

    /// <inheritdoc cref="ReasoningOff" />
    public static AblationArm ReasoningMedium { get; } = new(
        "reasoning-medium",
        "Worker at the server's middle thinking effort.",
        Lever(ReasoningLevelKey, nameof(ReasoningLevel.Medium)));

    /// <inheritdoc cref="ReasoningOff" />
    public static AblationArm ReasoningHigh { get; } = new(
        "reasoning-high",
        "Worker at the server's highest thinking effort, as the role's HighValue names it.",
        Lever(ReasoningLevelKey, nameof(ReasoningLevel.High)));

    /// <inheritdoc cref="ReasoningOff" />
    public static AblationArm ReasoningServerDefault { get; } = new(
        "reasoning-server-default",
        "Worker thinking left to the server: nothing sent about it.",
        Lever(ReasoningLevelKey, nameof(ReasoningLevel.ServerDefault)));

    /// <summary>Knowledge lever: does authoritative documentation change what the worker writes?</summary>
    public static AblationArm WithLearn { get; } = new(
        "with-learn",
        "Microsoft Learn registered, replay mode. Watch pass@1 and compile errors per edit.",
        WithServers(learn: true, github: false));

    /// <summary>Knowledge lever: is public code search a hallucination detector worth its schema?</summary>
    public static AblationArm WithCodeSearch { get; } = new(
        "with-code-search",
        "GitHub symbol search registered, replay mode. Watch compile errors per edit.",
        WithServers(learn: false, github: true));

    /// <summary>Both, to see whether they interact or merely double-count.</summary>
    public static AblationArm WithRetrieval { get; } = new(
        "with-retrieval",
        "Learn and GitHub together, replay mode.",
        WithServers(learn: true, github: true));

    /// <summary>
    /// The cost of Learn's mere presence (workplan task 61).
    /// <para>
    /// The two <c>*-tools-only</c> arms are the important ones, and the reason is a confound.
    /// Reading <c>with-learn</c> against <c>baseline</c> measures two things at once: what it
    /// costs to carry a tool - its schema on every request, and the model's willingness to reach
    /// for it rather than think - and what its answers are worth. These arms register the tools
    /// and return nothing, which is the first effect alone. If presence is meaningfully worse than
    /// baseline on tool-call validity or steps-to-solve, retrieval must clear that deficit before
    /// any result reads as a win.
    /// </para>
    /// </summary>
    public static AblationArm LearnToolsOnly { get; } = new(
        "learn-tools-only",
        "Learn's tools registered and answering nothing. The cost of presence, without the answers.",
        Stubbed(learn: true, github: false));

    /// <summary>The same instrument, for GitHub - whose one tool costs more schema than Learn's two.</summary>
    public static AblationArm GitHubToolsOnly { get; } = new(
        "github-tools-only",
        "GitHub's tool registered and answering nothing. The cost of presence, without the answers.",
        Stubbed(learn: false, github: true));

    /// <summary>
    /// Run-to-run variance with no cache under it.
    /// <para>
    /// Worth running once and probably never again. If its variance is large, every uncached
    /// result anyone has ever read was an anecdote - including the ones that argued for retrieval.
    /// </para>
    /// </summary>
    public static AblationArm RetrievalNoCache { get; } = new(
        "retrieval-no-cache",
        "Learn on and answering live, so nothing is replayed. Run it twice and compare the two.",
        LiveServers(learn: true, github: false));

    /// <summary>
    /// Every optional capability off, and every one of them named.
    /// <para>
    /// The dictionary the arms are built from, so a lever is never inherited from whatever the
    /// desktop settings happen to hold. Retrieval is pinned to Replay as well as off, because an
    /// arm that reached the network would stop being comparable with the one beside it.
    /// </para>
    /// </summary>
    private static Dictionary<string, string?> NoOptionalCapabilities() =>
        new(StringComparer.Ordinal)
        {
            [$"{CritiqueOptions.SectionName}:Enabled"] = "false",
            [$"{OrchestrationOptions.SectionName}:Enabled"] = "false",
            [$"{SandboxOptions.SectionName}:EnableBashTool"] = "false",

            // Named for the reason the retrieval levers below are: an operator who left
            // supervision on to try it would have made every arm silently a supervised arm, and
            // the comparison would measure nothing while looking exactly as it always does.
            [$"{SupervisionOptions.SectionName}:Enabled"] = "false",
            [$"{RetrievalOptions.SectionName}:Enabled"] = "false",
            [$"{RetrievalOptions.SectionName}:Learn:Enabled"] = "false",
            [$"{RetrievalOptions.SectionName}:GitHub:Enabled"] = "false",
            [$"{RetrievalOptions.SectionName}:Mode"] = nameof(RetrievalMode.Replay),

            // The four levers that decide whether an admitted call happens and how much it may
            // bring back. Every one of them is editable on the Retrieval settings tab, so leaving
            // any unnamed means an arm measures the operator's saved preferences: a machine where
            // "Allow unprompted" was ticked to try the feature by hand runs unrestricted
            // retrieval, and one where it was not admits nothing at all, with the two comparisons
            // looking identical in the report.
            [$"{RetrievalOptions.SectionName}:AllowProactive"] = "false",
            [$"{RetrievalOptions.SectionName}:MaxCallsPerRun"] = "3",
            [$"{RetrievalOptions.SectionName}:MaxResultChars"] = "3000",
            [$"{RetrievalOptions.SectionName}:MaxCallsWithoutAppliedChange"] = "2",

            // The presence-only lever (task 61). Named here for the same reason as the four above:
            // an arm that inherited it would answer nothing while looking exactly like one that
            // answers everything, and the guard test below is what caught it going unnamed.
            [$"{RetrievalOptions.SectionName}:AnswersDisabled"] = "false",
        };

    /// <summary>The explicit baseline with one key moved - which is what "one lever" means.</summary>
    /// <summary>The worker's reasoning level, the one key every reasoning arm moves.</summary>
    private const string ReasoningLevelKey = ModelsOptions.SectionName + ":Roles:worker:Reasoning:Level";

    private static Dictionary<string, string?> Lever(string key, string? value) => Levers((key, value));

    /// <summary>The explicit baseline with several keys moved, for the combination arms.</summary>
    private static Dictionary<string, string?> Levers(params (string Key, string? Value)[] levers)
    {
        Dictionary<string, string?> overrides = NoOptionalCapabilities();
        foreach ((string key, string? value) in levers)
        {
            overrides[key] = value;
        }

        return overrides;
    }

    /// <summary>Baseline with one or both retrieval servers switched back on.</summary>
    private static Dictionary<string, string?> WithServers(bool learn, bool github)
    {
        Dictionary<string, string?> overrides = NoOptionalCapabilities();
        overrides[$"{RetrievalOptions.SectionName}:Enabled"] = "true";
        overrides[$"{RetrievalOptions.SectionName}:Learn:Enabled"] = learn ? "true" : "false";
        overrides[$"{RetrievalOptions.SectionName}:GitHub:Enabled"] = github ? "true" : "false";
        return overrides;
    }

    /// <summary>Servers registered, every answer refused - the presence-only instrument.</summary>
    private static Dictionary<string, string?> Stubbed(bool learn, bool github)
    {
        Dictionary<string, string?> overrides = WithServers(learn, github);
        overrides[$"{RetrievalOptions.SectionName}:AnswersDisabled"] = "true";
        return overrides;
    }

    /// <summary>
    /// Servers answering live rather than from the corpus. The one arm that is deliberately not
    /// hermetic, which is the whole question it asks - so it is named, never inherited.
    /// </summary>
    private static Dictionary<string, string?> LiveServers(bool learn, bool github)
    {
        Dictionary<string, string?> overrides = WithServers(learn, github);
        overrides[$"{RetrievalOptions.SectionName}:Mode"] = nameof(RetrievalMode.Live);
        return overrides;
    }

    /// <summary>The default comparison: baseline against each single-lever variant.</summary>
    public static IReadOnlyList<AblationArm> Default { get; } =
    [
        Baseline,
        NoConstrainedDecoding,
        NoPreWriteVerification,
        NoContext,
        UnsummarisedDiagnostics,
    ];

    /// <summary>
    /// The task 38 grid: baseline, each dormant capability in isolation, then all of them
    /// together. Isolation says what a capability does; the combination says whether they
    /// still do it in each other's company.
    /// </summary>
    public static IReadOnlyList<AblationArm> Capabilities { get; } =
    [
        Baseline,
        WithCritique,
        WithOrchestration,
        WithBash,
        AllCapabilities,
    ];

    /// <summary>
    /// The pair task 96 asks for: unsupervised against supervised, and nothing else moved.
    /// <para>
    /// A pair rather than a row in the capability grid, because the combination arm above is the
    /// task 38 grid and reading a new lever into it would change what that row has always meant.
    /// And a pair is what the question needs: pass@1, tokens-to-solve, the share of runs that end
    /// in budget exhaustion, and the interventions beside them.
    /// </para>
    /// <para>
    /// Both arms still carry <c>RunProgressSentry</c>, so this is supervisor+sentry against sentry
    /// and any conclusion has to say so.
    /// </para>
    /// </summary>
    public static IReadOnlyList<AblationArm> Supervision { get; } = [Baseline, WithSupervision];

    /// <summary>
    /// The retrieval grid: baseline, each server alone, then both. Runnable today and not yet
    /// worth reading - every suite fixture is self-contained, so a perfect retrieval tool scores
    /// exactly the same as none at all until task 60 writes one that asks a question the
    /// repository cannot answer.
    /// </summary>
    public static IReadOnlyList<AblationArm> Retrieval { get; } =
    [
        Baseline,
        WithLearn,
        WithCodeSearch,
        WithRetrieval,

        // Read the two above against these, not against baseline alone: the difference between
        // baseline and with-learn is presence *plus* answers, and only these separate them.
        LearnToolsOnly,
        GitHubToolsOnly,
    ];

    /// <summary>
    /// The reasoning grid: the worker at every level the setting has a name for. The row the
    /// worker ships on is <c>reasoning-off</c>; the others are what it is read against.
    /// </summary>
    public static IReadOnlyList<AblationArm> Reasoning { get; } =
    [
        ReasoningOff,
        ReasoningLow,
        ReasoningMedium,
        ReasoningHigh,
        ReasoningServerDefault,
    ];

    /// <summary>Every named arm, for selection by name.</summary>
    public static IReadOnlyList<AblationArm> All { get; } =
    [
        Baseline,
        WithLearn,
        WithCodeSearch,
        WithRetrieval,
        LearnToolsOnly,
        GitHubToolsOnly,
        RetrievalNoCache,
        NoConstrainedDecoding,
        NoPreWriteVerification,
        NoContext,
        UnsummarisedDiagnostics,
        WithCritique,
        WithOrchestration,
        WithBash,
        WithSupervision,
        AllCapabilities,
        ReasoningOff,
        ReasoningLow,
        ReasoningMedium,
        ReasoningHigh,
        ReasoningServerDefault,
    ];

    /// <summary>
    /// Resolves an arm selection: a set name (<c>default</c>, <c>capabilities</c>,
    /// <c>retrieval</c>, <c>reasoning</c> or <c>supervision</c>) or
    /// comma-separated arm names, deduplicated in the order given. Null or blank selects
    /// <see cref="Default"/>.
    /// </summary>
    /// <returns>The arms, or null when a name matches nothing - <paramref name="unknown"/> says which.</returns>
    public static IReadOnlyList<AblationArm>? Resolve(string? selection, out string? unknown)
    {
        unknown = null;

        if (string.IsNullOrWhiteSpace(selection)
            || selection.Equals("default", StringComparison.OrdinalIgnoreCase))
        {
            return Default;
        }

        if (selection.Equals("capabilities", StringComparison.OrdinalIgnoreCase))
        {
            return Capabilities;
        }

        if (selection.Equals("retrieval", StringComparison.OrdinalIgnoreCase))
        {
            return Retrieval;
        }

        if (selection.Equals("reasoning", StringComparison.OrdinalIgnoreCase))
        {
            return Reasoning;
        }

        if (selection.Equals("supervision", StringComparison.OrdinalIgnoreCase))
        {
            return Supervision;
        }

        List<AblationArm> arms = [];
        foreach (string name in selection.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            AblationArm? arm = All.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (arm is null)
            {
                unknown = name;
                return null;
            }

            if (!arms.Contains(arm))
            {
                arms.Add(arm);
            }
        }

        return arms.Count == 0 ? Default : arms;
    }
}
