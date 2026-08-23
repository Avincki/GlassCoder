using GlassCoder.Models.Configuration;
using Microsoft.Extensions.AI;

namespace GlassCoder.Models;

/// <summary>
/// Says the role's <see cref="ReasoningLevelOptions"/> on every request that passes through it.
/// <para>
/// It writes request properties and nothing else - the same currency as
/// <see cref="ConstrainedDecodingChatClient"/>, carried to the body by
/// <see cref="RequestPropertiesChatClient"/> and recorded in the step's request properties, so
/// the transcript of a run says which level it ran at. Deliberately not
/// <see cref="ChatOptions.Reasoning"/>: the OpenAI client would translate that into its own
/// wire strings, and the string a local server accepts is the one thing this setting exists to
/// let the operator choose.
/// </para>
/// <para>
/// <see cref="Apply"/> is public and pure for the same reason
/// <see cref="ConstrainedDecodingChatClient.Constrain"/> is: the loop asks the pipeline what it
/// will send, so the transcript records the arm's settings rather than the caller's intent.
/// </para>
/// </summary>
public sealed class ReasoningChatClient : DelegatingChatClient
{
    private readonly ReasoningLevelOptions _reasoning;

    /// <summary>Creates the stage for one served role.</summary>
    /// <param name="innerClient">The next client in the pipeline.</param>
    /// <param name="role">Settings of the role this pipeline serves.</param>
    public ReasoningChatClient(IChatClient innerClient, ModelRoleOptions role)
        : base(innerClient)
    {
        ArgumentNullException.ThrowIfNull(role);
        _reasoning = role.Reasoning;
    }

    /// <inheritdoc />
    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(messages, Apply(options), cancellationToken);

    /// <inheritdoc />
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(messages, Apply(options), cancellationToken);

    /// <summary>
    /// The level as it is said on the wire - <c>chat_template_kwargs={"enable_thinking": false}</c>,
    /// <c>reasoning_effort="xhigh"</c> - or null at <see cref="ReasoningLevel.ServerDefault"/>, where
    /// nothing is said. What the transcript records beside the level name, so a reader of a run
    /// sees the words the server was given and not only the harness's name for them.
    /// </summary>
    public string? Describe()
    {
        ReasoningLevel level = _reasoning.Level;
        return level switch
        {
            ReasoningLevel.ServerDefault => null,
            ReasoningLevel.Off => $"{_reasoning.OffPropertyName}={_reasoning.OffPropertyValue}",
            _ => $"{_reasoning.EffortPropertyName}=\"{_reasoning.EffortValue(level)}\"",
        };
    }

    /// <summary>
    /// The options with the level written as request properties. At
    /// <see cref="ReasoningLevel.ServerDefault"/> the options pass through untouched, which is
    /// what lets a role's own request properties say what this setting has no name for.
    /// </summary>
    public ChatOptions? Apply(ChatOptions? options)
    {
        ReasoningLevel level = _reasoning.Level;
        if (level == ReasoningLevel.ServerDefault)
        {
            return options;
        }

        ChatOptions applied = options?.Clone() ?? new ChatOptions();
        applied.AdditionalProperties ??= [];

        // One of the two keys, never both: a template that reads both decides precedence on its
        // own terms, and a level should not depend on that.
        applied.AdditionalProperties.Remove(_reasoning.OffPropertyName);
        applied.AdditionalProperties.Remove(_reasoning.EffortPropertyName);

        if (level == ReasoningLevel.Off)
        {
            applied.AdditionalProperties[_reasoning.OffPropertyName] =
                RequestPropertyValue.Parse(_reasoning.OffPropertyValue);
        }
        else
        {
            applied.AdditionalProperties[_reasoning.EffortPropertyName] = _reasoning.EffortValue(level);
        }

        return applied;
    }
}
