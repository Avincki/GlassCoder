using System.Globalization;
using System.Text;
using System.Text.Json;
using GlassCoder.Tools;
using Microsoft.Extensions.AI;

namespace GlassCoder.Core.Context;

/// <summary>Outcome of a compaction pass.</summary>
/// <param name="Messages">The window to send.</param>
/// <param name="Compacted">Whether anything was summarised.</param>
/// <param name="TurnsSummarised">How many messages were folded into the summary.</param>
public sealed record CompactionResult(IReadOnlyList<ChatMessage> Messages, bool Compacted, int TurnsSummarised);

/// <summary>
/// Summarises older turns when the window is over budget (CLAUDE.md §12, workplan task 12).
/// </summary>
public interface IConversationCompactor
{
    /// <summary>
    /// Compacts <paramref name="messages"/> to fit <paramref name="tokenBudget"/>, preserving
    /// the system prompt, the original goal, and up to <paramref name="maxPinned"/> of the
    /// messages marked by <see cref="PinnedMessage"/>.
    /// </summary>
    CompactionResult Compact(
        IReadOnlyList<ChatMessage> messages, int tokenBudget, int keepRecentTurns, int maxPinned = 8);
}

/// <summary>
/// Compacts by replacing older turns with a deterministic digest of what they did.
/// <para>
/// A model-written summary is the obvious alternative and it is the wrong default here: it
/// costs a model call inside the loop, it is non-reproducible so it silently contaminates
/// ablation arms, and it can hallucinate a history that never happened. What the agent
/// actually needs from its distant past is which tools it ran, on what, and how they turned
/// out - and that can be stated exactly.
/// </para>
/// </summary>
public sealed class DigestCompactor : IConversationCompactor
{
    private readonly ITokenEstimator _estimator;

    /// <summary>Creates the compactor.</summary>
    public DigestCompactor(ITokenEstimator estimator) => _estimator = estimator;

    /// <inheritdoc />
    public CompactionResult Compact(
        IReadOnlyList<ChatMessage> messages, int tokenBudget, int keepRecentTurns, int maxPinned = 8)
    {
        ArgumentNullException.ThrowIfNull(messages);

        if (_estimator.Estimate(messages) <= tokenBudget)
        {
            return new CompactionResult(messages, Compacted: false, TurnsSummarised: 0);
        }

        // The system prompt and the goal are load-bearing: without them the agent forgets what
        // it is doing, which is a worse failure than forgetting how it got here.
        List<ChatMessage> preserved = [.. messages.TakeWhile(m => m.Role == ChatRole.System)];
        int preservedCount = preserved.Count;

        for (int i = preservedCount; i < messages.Count; i++)
        {
            if (messages[i].Role == ChatRole.User)
            {
                preserved.Add(messages[i]);
                preservedCount = i + 1;
                break;
            }
        }

        int keep = Math.Max(0, Math.Min(keepRecentTurns, messages.Count - preservedCount));
        int summariseCount = messages.Count - preservedCount - keep;

        if (summariseCount <= 0)
        {
            // Nothing left to fold: the recent turns alone are over budget. Returning them
            // unchanged is right - the caller's token limit will stop the run rather than the
            // window silently dropping the very context the agent is working from.
            return new CompactionResult(messages, Compacted: false, TurnsSummarised: 0);
        }

        IReadOnlyList<ChatMessage> summarised = [.. messages.Skip(preservedCount).Take(summariseCount)];

        // What the fold is not allowed to take with it (workplan task 89). Lifted out of the
        // summarised slice rather than left in it, because the digest reads tool calls and their
        // observations - a user-role message carrying neither vanishes without trace, which is what
        // was happening to every nudge the sentry has ever written.
        //
        // Only from the slice being folded: a pin inside the recent window is already there
        // verbatim, and re-appending it would say the same thing twice in one prompt.
        List<ChatMessage> pinned = [.. summarised.Where(PinnedMessage.IsPinned)];
        int droppedPins = Math.Max(0, pinned.Count - Math.Max(0, maxPinned));
        if (droppedPins > 0)
        {
            // Newest kept, oldest dropped: the run's most recent advice is the advice about where
            // it now is.
            pinned = [.. pinned.Skip(droppedPins)];
        }

        List<ChatMessage> window =
            [.. preserved, new ChatMessage(ChatRole.User, Digest(summarised, droppedPins))];

        // After the digest and before the recent turns: the digest is what happened, the pins are
        // what the model was told about it, and both belong behind the exchange it is answering.
        window.AddRange(pinned);
        window.AddRange(messages.Skip(preservedCount + summariseCount));

        return new CompactionResult(window, Compacted: true, TurnsSummarised: summariseCount);
    }

    /// <param name="messages">The slice being folded away.</param>
    /// <param name="droppedPins">
    /// Pinned notes the cap would not carry. Declared rather than silently lost - the digest
    /// already says how many messages it folded, and an undeclared drop is workplan task 89's own
    /// defect one layer up.
    /// </param>
    private static string Digest(IReadOnlyList<ChatMessage> messages, int droppedPins = 0)
    {
        CultureInfo culture = CultureInfo.InvariantCulture;
        StringBuilder digest = new();
        digest.AppendLine(culture, $"[Earlier in this run, {messages.Count} messages were summarised to save context.]");

        Dictionary<string, IToolObservation> outcomes = Outcomes(messages);

        // One row per distinct rendering, in order of first use, with a repeat count. Ten
        // identical refusals are one fact, not ten lines - and the count is the fact: it says
        // "this exact attempt keeps happening" without asking the model to notice it across a
        // list (run 5c071f37).
        List<string> rows = [];
        Dictionary<string, int> repeats = new(StringComparer.Ordinal);
        bool anyFailed = false;
        bool anyOther = false;

        foreach (ChatMessage message in messages)
        {
            foreach (AIContent content in message.Contents)
            {
                if (content is not FunctionCallContent call)
                {
                    continue;
                }

                // Outcome-failed counts as failed: a relayed dotnet command that exited non-zero
                // must not be filed under "do not repeat" as though it had worked.
                IToolObservation? outcome = call.CallId is { } id ? outcomes.GetValueOrDefault(id) : null;
                bool failed = outcome is { Ok: false } or { OutcomeOk: false };
                anyFailed |= failed;
                anyOther |= !failed;

                string row = Row(call, outcome);
                if (repeats.TryGetValue(row, out int seen))
                {
                    repeats[row] = seen + 1;
                }
                else
                {
                    repeats[row] = 1;
                    rows.Add(row);
                }
            }
        }

        if (rows.Count > 0)
        {
            digest.AppendLine("Tools already run, in order of first use (✓ succeeded, ✗ failed):");
            foreach (string row in rows)
            {
                int count = repeats[row];
                digest.AppendLine(count > 1 ? string.Create(culture, $"  - {row} (×{count})") : $"  - {row}");
            }

            if (anyOther)
            {
                digest.AppendLine("Do not repeat a call above unless it failed or the file has changed since.");
            }

            if (anyFailed)
            {
                digest.AppendLine("Calls marked ✗ changed nothing: their targets are exactly as they were.");
            }
        }

        string? lastAssistantText = messages
            .Where(m => m.Role == ChatRole.Assistant && !string.IsNullOrWhiteSpace(m.Text))
            .Select(m => m.Text)
            .LastOrDefault();

        if (!string.IsNullOrWhiteSpace(lastAssistantText))
        {
            digest.AppendLine(culture, $"Your last reasoning before this summary: {Shorten(lastAssistantText, 600)}");
        }

        if (droppedPins > 0)
        {
            digest.AppendLine(string.Create(
                culture,
                $"[{droppedPins} earlier note{(droppedPins == 1 ? " was" : "s were")} dropped to stay within the " +
                $"pinned budget. The most recent ones follow this summary.]"));
        }

        return digest.ToString();
    }

    /// <summary>
    /// Each call's observation, found by its id. The digest previously read only the calls,
    /// which meant every outcome - the ok flags, the refusal reasons, the run's whole record of
    /// what worked - vanished at the compaction horizon, and "do not repeat a call above" was
    /// actively wrong for a refused write. The observations are still sitting in the folded
    /// messages; this is the pass that reads them.
    /// </summary>
    private static Dictionary<string, IToolObservation> Outcomes(IReadOnlyList<ChatMessage> messages)
    {
        Dictionary<string, IToolObservation> outcomes = new(StringComparer.Ordinal);
        foreach (ChatMessage message in messages)
        {
            foreach (AIContent content in message.Contents)
            {
                if (content is FunctionResultContent { Result: { } raw } result &&
                    Observed(raw) is { } observation)
                {
                    outcomes[result.CallId] = observation;
                }
            }
        }

        return outcomes;
    }

    /// <summary>
    /// The observation however it arrived: as the object a test constructed, or as the
    /// JsonElement the AI function layer serialises every live result into. Without the second
    /// reading, live runs carry no outcomes at all and every row goes unmarked.
    /// </summary>
    private static IToolObservation? Observed(object raw) => raw switch
    {
        IToolObservation observation => observation,
        JsonElement { ValueKind: JsonValueKind.Object } element => new ElementObservation(
            Ok: !element.TryGetProperty("ok", out JsonElement ok) || ok.ValueKind != JsonValueKind.False,
            OutcomeOk: !element.TryGetProperty("outcomeOk", out JsonElement outcome) ||
                outcome.ValueKind != JsonValueKind.False,
            Tool: element.TryGetProperty("tool", out JsonElement tool) ? tool.GetString() ?? string.Empty : string.Empty,
            Summary: element.TryGetProperty("summary", out JsonElement summary) ? summary.GetString() : null,
            Error: element.TryGetProperty("error", out JsonElement error) &&
                   error.ValueKind == JsonValueKind.Object
                ? new ToolError(
                    error.TryGetProperty("code", out JsonElement code) ? code.GetString() ?? "failed" : "failed",
                    error.TryGetProperty("message", out JsonElement text) ? text.GetString() ?? string.Empty : string.Empty)
                : null),
        _ => null,
    };

    /// <summary>An observation read back off the wire shape.</summary>
    private sealed record ElementObservation(
        bool Ok, bool OutcomeOk, string Tool, string? Summary, ToolError? Error) : IToolObservation;

    /// <summary>
    /// One call as the digest states it: outcome mark, the call, and for a failure the stable
    /// first line of its reason. A call whose result was not found - the fold can cut between a
    /// call and its answer - is listed unmarked rather than guessed at.
    /// </summary>
    private static string Row(FunctionCallContent call, IToolObservation? outcome)
    {
        string arguments = call.Arguments is { Count: > 0 }
            ? string.Join(", ", call.Arguments.Select(a => $"{a.Key}={Shorten(a.Value?.ToString())}"))
            : string.Empty;
        string rendered = $"{call.Name}({arguments})";

        return outcome switch
        {
            null => rendered,
            { Ok: true, OutcomeOk: true } => $"✓ {rendered}",
            _ => $"✗ {rendered} — {outcome.Error?.Code ?? "failed"}: " +
                 Shorten(FirstLine(outcome.Error?.Message ?? outcome.Summary), 120),
        };
    }

    /// <summary>
    /// The first line only, because it is the stable core of an error: the lines after it
    /// legitimately vary between identical failures - a refusal's strike countdown, a wobbling
    /// diagnostics total - and a digest that quoted them would never aggregate anything.
    /// </summary>
    private static string FirstLine(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        int end = text.IndexOf('\n');
        return (end < 0 ? text : text[..end]).TrimEnd('\r');
    }

    private static string Shorten(string? value, int maxLength = 80)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        string single = value.ReplaceLineEndings(" ");
        return single.Length <= maxLength ? single : string.Concat(single.AsSpan(0, maxLength), "…");
    }
}
