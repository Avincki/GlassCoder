namespace GlassCoder.Core.Context;

/// <summary>
/// Context-window policy (CLAUDE.md §12, workplan task 12).
/// <para>
/// The governing fact: effective context lags advertised context, and dilution costs
/// wall-clock on <em>every</em> loop step, not just the one that added the tokens. So the
/// window is assembled from a lean always-loaded root plus whatever the agent retrieves on
/// demand - never a dump of the doc tree.
/// </para>
/// </summary>
public sealed class ContextOptions
{
    /// <summary>Configuration section these options bind from.</summary>
    public const string SectionName = "GlassCoder:Context";

    /// <summary>
    /// Token ceiling for the assembled window. Deliberately below any served model's advertised
    /// window: the last tokens of a long window are the least reliable.
    /// </summary>
    public int MaxContextTokens { get; set; } = 48_000;

    /// <summary>Fraction of <see cref="MaxContextTokens"/> at which compaction starts.</summary>
    public double CompactionThreshold { get; set; } = 0.8;

    /// <summary>
    /// Files always loaded into the window, resolved through the path guard. Keep this short -
    /// this is the "lean root", not a documentation index.
    /// </summary>
    public IList<string> RootContextFiles { get; } = [];

    /// <summary>Token ceiling for the root context, after which it is truncated.</summary>
    public int MaxRootContextTokens { get; set; } = 6_000;

    /// <summary>
    /// Whether the window opens with a generated map of the workspace: the file listing, plus
    /// the contents of the smallest files while the budget lasts. A small workspace is fully
    /// visible at step 0 instead of costing half a dozen discovery steps; a large one degrades
    /// to a capped listing.
    /// </summary>
    public bool IncludeWorkspaceMap { get; set; } = true;

    /// <summary>Token ceiling for the workspace map, listing and inlined contents together.</summary>
    public int MaxWorkspaceMapTokens { get; set; } = 2_000;

    /// <summary>Whether older turns are compacted when the budget is exceeded.</summary>
    public bool EnableCompaction { get; set; } = true;

    /// <summary>
    /// Turns kept verbatim at the tail. The most recent exchanges are the ones the model is
    /// actually reasoning over; everything before them can be summarised.
    /// </summary>
    public int KeepRecentTurns { get; set; } = 6;

    /// <summary>Characters per token used by the heuristic estimator.</summary>
    public double CharactersPerToken { get; set; } = 4.0;

    /// <summary>
    /// How many pinned messages survive one compaction, newest first (workplan task 89).
    /// <para>
    /// A pin that never expires is a context leak with a polite name: forty steps of pinned
    /// advisories would crowd out the work they are advice about. Eight, because the sentry's
    /// nudges are one-shot per subject and there are not eight subjects in a healthy run - a run
    /// that reaches the cap is a run whose real problem is the number of times it was told
    /// something. Every drop is declared in the digest.
    /// </para>
    /// </summary>
    public int MaxPinnedMessages { get; set; } = 8;
}
