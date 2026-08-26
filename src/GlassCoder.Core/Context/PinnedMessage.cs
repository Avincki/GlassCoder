using Microsoft.Extensions.AI;

namespace GlassCoder.Core.Context;

/// <summary>
/// Marks a message the compactor may not fold away (workplan task 89).
/// <para>
/// The defect this exists for is silent and was found by specifying something else.
/// <see cref="DigestCompactor"/> preserves the leading system messages and the first user
/// message, folds everything older than the recent window into a digest, and that digest reads
/// <c>FunctionCallContent</c>, their observations and the last assistant text - and nothing
/// else. A <c>user</c>-role message carrying no tool call is therefore dropped <em>entirely</em>
/// at the compaction horizon. That is every <c>RunProgressSentry</c> nudge and every budget
/// warning: the harness tells the model it is repeating itself, and then quietly forgets it
/// said so, on exactly the runs long enough to need telling.
/// </para>
/// <para>
/// Nothing measured it, because the transcript records that the nudge was <em>emitted</em> and
/// the assembled context is not what the transcript shows. This is the same shape as the
/// <c>[ModelFacing]</c> invariant one layer down: a fact collected, and dropped one organ short
/// of the reader who needed it.
/// </para>
/// <para>
/// <strong>Marked, never inferred.</strong> The obvious alternative - keep user messages that
/// look like guidance - is prose that detection keys on, which this repository forbids for the
/// reason <c>AdvisoryNotices</c> and the failure counter both key on a subject rather than on a
/// sentence. The mark rides on the message, so the compactor asks a flag.
/// </para>
/// </summary>
public static class PinnedMessage
{
    /// <summary>
    /// The property that carries the mark. Namespaced because
    /// <see cref="ChatMessage.AdditionalProperties"/> is a shared dictionary, and a bare "pinned"
    /// is the kind of key two libraries pick independently.
    /// </summary>
    public const string PinnedKey = "glasscoder.pinned";

    /// <summary>Marks an existing message as one the compactor may not fold away.</summary>
    /// <param name="message">The message to pin. Mutated in place and returned, for use inline.</param>
    public static ChatMessage Pin(this ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        (message.AdditionalProperties ??= [])[PinnedKey] = true;
        return message;
    }

    /// <summary>A pinned message, built and marked in one expression.</summary>
    /// <param name="role">The role to speak as. Every caller today is <see cref="ChatRole.User"/>.</param>
    /// <param name="text">What the model is told.</param>
    public static ChatMessage Create(ChatRole role, string text) => new ChatMessage(role, text).Pin();

    /// <summary>Whether this message survives compaction.</summary>
    public static bool IsPinned(this ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return message.AdditionalProperties?.TryGetValue(PinnedKey, out object? value) == true &&
               value is bool pinned &&
               pinned;
    }
}
