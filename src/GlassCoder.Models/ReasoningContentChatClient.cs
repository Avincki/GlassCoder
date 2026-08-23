using System.ClientModel.Primitives;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ChatCompletion = OpenAI.Chat.ChatCompletion;

namespace GlassCoder.Models;

/// <summary>
/// Surfaces a reasoning model's thinking as <see cref="TextReasoningContent"/> whatever the server
/// called the field.
/// <para>
/// A served reasoning model returns its thinking beside the answer, and the transcript needs it:
/// run b1b9763c spent 4096 output tokens on a step that produced no text and no tool call, and
/// what those tokens were was unknowable because the step record held only
/// <see cref="ChatMessage.Text"/>. The OpenAI client maps <c>reasoning_content</c> - the name
/// older vLLM, SGLang and llama.cpp use - to <see cref="TextReasoningContent"/>, and drops
/// <c>reasoning</c>, the name vLLM 0.27 uses. The raw completion still carries the field, so
/// this stage reads it back from there when the mapped response has no reasoning of its own.
/// </para>
/// <para>
/// It adds to the response and changes nothing else: the text, the tool calls, the finish
/// reason and the usage are exactly what the transport produced. A server that sends neither
/// field passes through untouched.
/// </para>
/// </summary>
public sealed class ReasoningContentChatClient : DelegatingChatClient
{
    /// <summary>Creates the stage.</summary>
    /// <param name="innerClient">The next client in the pipeline.</param>
    public ReasoningContentChatClient(IChatClient innerClient)
        : base(innerClient)
    {
    }

    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ChatResponse response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        Surface(response);
        return response;
    }

    /// <summary>
    /// Adds the raw completion's <c>reasoning</c> to the response when the mapping left it out.
    /// </summary>
    internal static void Surface(ChatResponse response)
    {
        if (response.Messages.Count == 0 ||
            response.Messages.Any(m => m.Contents.OfType<TextReasoningContent>().Any()))
        {
            return;
        }

        if (ReadReasoning(response.RawRepresentation) is not { } reasoning)
        {
            return;
        }

        // First, not last: thinking precedes the answer, and a reader of the message's contents
        // in order sees it the way the model produced it.
        response.Messages[^1].Contents.Insert(0, new TextReasoningContent(reasoning));
    }

    private static string? ReadReasoning(object? raw)
    {
        if (raw is not IJsonModel<ChatCompletion> completion)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(
                ModelReaderWriter.Write(completion, ModelReaderWriterOptions.Json));

            if (!document.RootElement.TryGetProperty("choices", out JsonElement choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0 ||
                !choices[0].TryGetProperty("message", out JsonElement message) ||
                message.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (string field in (string[])["reasoning", "reasoning_content"])
            {
                if (message.TryGetProperty(field, out JsonElement value) &&
                    value.ValueKind == JsonValueKind.String &&
                    value.GetString() is { Length: > 0 } text)
                {
                    return text;
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            // A raw representation that cannot be re-serialised is not worth a failed step: the
            // reasoning is diagnostic detail, and the answer it sat beside is already in hand.
            return null;
        }
    }
}
