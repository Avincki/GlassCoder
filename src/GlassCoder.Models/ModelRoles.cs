namespace GlassCoder.Models;

/// <summary>
/// The served-model aliases the harness addresses (CLAUDE.md §2, §6). A role is a name the
/// model server serves - never a checkpoint path - so that swapping local for hosted, or a
/// small model for a large one, is a configuration change and never a code change.
/// </summary>
/// <remarks>
/// These are the well-known roles the harness itself reasons about. Configuration may define
/// any number of additional roles; nothing in the harness requires a role to be one of these.
/// </remarks>
public static class ModelRoles
{
    /// <summary>The default role that drives the controller loop.</summary>
    public const string Worker = "worker";

    /// <summary>A (usually larger) role used for drafting or hard sub-problems.</summary>
    public const string Drafter = "drafter";

    /// <summary>
    /// The reviewing role used by the verification critique pass. Ideally a different model
    /// family from <see cref="Worker"/> so its failure modes are uncorrelated.
    /// </summary>
    public const string Critic = "critic";

    /// <summary>
    /// The role that judges a run's <em>trajectory</em> rather than its output (workplan task 93).
    /// <para>
    /// A role beside the others rather than a configuration block of its own, because
    /// <see cref="Configuration.ModelRoleOptions"/> already carries everything a client needs -
    /// endpoint, alias, transport, output cap, temperature, timeout, constrained decoding,
    /// reasoning level and prices - and a parallel shape would mean two validators, two cost
    /// tables and two places to get the output cap wrong.
    /// </para>
    /// <para>
    /// Small-input, small-output and bursty, so the cheap arrangement is a second system prompt
    /// against weights already served: leaving its endpoint unset points it at
    /// <see cref="Critic"/>'s, and moving it to dedicated weights is one line.
    /// </para>
    /// </summary>
    public const string Supervisor = "supervisor";
}
