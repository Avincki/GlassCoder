using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GlassCoder.Core.Diagnostics;

namespace GlassCoder.Core.Supervision;

/// <summary>
/// One row of what a run did, as a trajectory judge is allowed to see it (workplan task 90).
/// </summary>
/// <param name="Step">The step this happened in.</param>
/// <param name="Tool">The tool as the model called it, or <c>verify</c> for a climb of the ladder.</param>
/// <param name="Subject">The repo-relative path or operation the call named, when it named one.</param>
/// <param name="Ok">Whether the call itself ran.</param>
/// <param name="OutcomeOk">Whether what it relayed achieved its purpose. A failed build is a successful call.</param>
/// <param name="ServedFromCache">Whether the answer was a repeat rather than work done again.</param>
/// <param name="FailureSignature">
/// A stable short identity for <em>this</em> failure, so a repeat is recognisable without the text
/// being read. Never the message: a compiler diagnostic is source, and a supervisor that could read
/// one would be a second critic with worse evidence.
/// </param>
public sealed record SupervisorLedgerRow(
    int Step,
    string Tool,
    string? Subject,
    bool Ok,
    bool OutcomeOk,
    bool ServedFromCache,
    string? FailureSignature);

/// <summary>
/// What the supervisor is shown, and - more to the point - what it is not
/// (<c>docs/NewFeatures/glasscoder-supervisor-spec.md</c> §1, workplan task 90).
/// <para>
/// The supervisor answers one question, <em>is this run going anywhere</em>, and must never answer
/// <em>is this code right</em>, which is the critic's with far better evidence. The specification
/// argues that boundary well and then leaves it to the prompt, where it cannot live: the obvious
/// contents of a step ledger are tool arguments carrying paths and edit bodies, and results
/// carrying compiler diagnostics. A supervisor told not to talk about code while being handed
/// nothing but code is the ClaudeContextGenerator failure with the roles swapped - a reviewer blind
/// to source hallucinating tool and API names, and passing accuracy review while it did.
/// </para>
/// <para>
/// So the boundary is enforced by construction, in the projection, and it is an <strong>allow-list
/// of fields</strong> rather than a deny-list. A deny-list goes stale the first time a tool is
/// added, and the tool that leaks is the one nobody thought about.
/// </para>
/// <para>
/// <strong>A path is identity; a path's contents are not.</strong> File churn cannot be detected
/// without knowing which file, and knowing which file is not knowing what is in it. The same rule
/// puts a failure's <em>signature</em> in and its text out: recognising a repeat needs an identity,
/// not a diagnostic.
/// </para>
/// </summary>
public static class SupervisorLedger
{
    /// <summary>The row a climb of the verification ladder contributes, in the tool column.</summary>
    public const string VerifyTool = "verify";

    /// <summary>
    /// Argument names whose value is a location rather than content. Everything else a model sends
    /// is dropped - <c>text</c>, <c>oldText</c>, <c>proposedText</c> and every future sibling of
    /// theirs - without this list having to know about them.
    /// </summary>
    private static readonly string[] SubjectArguments =
        ["path", "filePath", "projectPath", "from", "to", "operation"];

    /// <summary>Projects a run's steps into the rows a supervisor may read.</summary>
    /// <param name="steps">The run's steps, in order.</param>
    public static IReadOnlyList<SupervisorLedgerRow> Project(IReadOnlyList<StepRecord> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        List<SupervisorLedgerRow> rows = [];

        foreach (StepRecord step in steps)
        {
            foreach (ToolCallRecord call in step.ToolCalls)
            {
                bool ok = string.Equals(call.Status, "Succeeded", StringComparison.OrdinalIgnoreCase);
                rows.Add(new SupervisorLedgerRow(
                    step.StepIndex,
                    call.Name,
                    Subject(call),
                    ok,
                    call.OutcomeOk,
                    call.ServedFromCache,

                    // Keyed on the first line for the reason RunProgressSentry keys on it: the
                    // later lines of one failure legitimately vary between identical occurrences -
                    // a strike countdown, a wobbling diagnostics total - so a signature over the
                    // whole thing would call the same failure two failures.
                    ok && call.OutcomeOk ? null : Signature(call.Name, FirstLine(call.Error ?? call.Summary))));
            }

            if (step.Verification is { } climb)
            {
                rows.Add(new SupervisorLedgerRow(
                    step.StepIndex,
                    VerifyTool,
                    climb.FailedRung ?? climb.HighestRungReached,
                    Ok: true,
                    climb.Passed,
                    climb.TestsReused,
                    climb.Passed ? null : Signature(VerifyTool, climb.FailedRung ?? "unknown")));
            }
        }

        return rows;
    }

    /// <summary>
    /// The ledger as the supervisor reads it: the run's own count of what it executed, then one
    /// line per call.
    /// </summary>
    /// <param name="steps">The run's steps, in order.</param>
    /// <param name="runLedger">
    /// <see cref="Diagnostics.RunLedger"/>'s line for the run so far, when there is one. Included
    /// because task 88's lesson applies hardest here: an <c>[ok]</c> that is a repeat looks exactly
    /// like an <c>[ok]</c> that is progress, and a judge of trajectory that cannot tell them apart
    /// reads motion as movement.
    /// </param>
    /// <param name="maxRows">
    /// The newest rows kept. A run of eighty steps folds rather than truncating silently, and the
    /// fold declares itself, on the compactor's own terms.
    /// </param>
    public static string Describe(
        IReadOnlyList<StepRecord> steps, string? runLedger = null, int maxRows = 60)
    {
        IReadOnlyList<SupervisorLedgerRow> rows = Project(steps);
        StringBuilder text = new();

        if (!string.IsNullOrWhiteSpace(runLedger))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"What this run has executed: {runLedger}");
            text.AppendLine();
        }

        int dropped = Math.Max(0, rows.Count - Math.Max(1, maxRows));
        if (dropped > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture,
                $"[{dropped} earlier calls are not listed. The most recent {maxRows} follow.]");
            rows = [.. rows.Skip(dropped)];
        }

        if (rows.Count == 0)
        {
            text.AppendLine("This run has made no tool call yet.");
            return text.ToString();
        }

        text.AppendLine("step  call                 subject                        outcome");
        foreach (SupervisorLedgerRow row in rows)
        {
            string outcome = (row.Ok, row.OutcomeOk) switch
            {
                (false, _) => "call failed",
                (true, false) => "did not succeed",
                _ => row.ServedFromCache ? "ok (a repeat, not a new execution)" : "ok",
            };

            if (row.FailureSignature is { } signature)
            {
                outcome = $"{outcome} [{signature}]";
            }

            text.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{row.Step,-5} {Fit(row.Tool, 20)} {Fit(row.Subject ?? "-", 30)} {outcome}"));
        }

        return text.ToString();
    }

    /// <summary>
    /// The location or operation a call named, from the allow-list and nowhere else. A tool with
    /// none of those arguments contributes its name and its outcome, which is all a trajectory
    /// needs from it.
    /// </summary>
    private static string? Subject(ToolCallRecord call)
    {
        if (call.Arguments is null)
        {
            return null;
        }

        foreach (string name in SubjectArguments)
        {
            if (call.Arguments.TryGetValue(name, out object? value) &&
                value?.ToString() is { Length: > 0 } text)
            {
                return Fit(text, 60);
            }
        }

        return null;
    }

    /// <summary>
    /// A short, stable identity for one failure. Eight hex characters: enough that two different
    /// failures in one run will not collide, short enough that a repeat is recognisable at a
    /// glance, and opaque enough that there is nothing in it to reason about but sameness.
    /// </summary>
    private static string Signature(string tool, string? detail)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{tool} {detail ?? string.Empty}"));
        return Convert.ToHexStringLower(hash)[..8];
    }

    private static string? FirstLine(string? text) =>
        text is null ? null : text.Split('\n', 2)[0].TrimEnd('\r');

    private static string Fit(string text, int width) =>
        text.Length <= width ? text.PadRight(width) : text[..(width - 1)] + "…";
}
