using System.ClientModel.Primitives;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ChatCompletionOptions = OpenAI.Chat.ChatCompletionOptions;

namespace GlassCoder.Models;

/// <summary>
/// Carries <see cref="ChatOptions.AdditionalProperties"/> onto the OpenAI wire as top-level
/// request fields.
/// <para>
/// The OpenAI client maps the properties it knows - model, temperature, tools - and drops the
/// rest, so everything this harness put in <c>AdditionalProperties</c> for the server's benefit
/// - the role's <c>AdditionalRequestProperties</c>, <c>guided_json</c>, a decoding backend -
/// reached the transcript's <c>RequestProperties</c> and never the request. Found when turning a
/// reasoning model's thinking off: <c>chat_template_kwargs</c> was configured, recorded, and
/// absent from the body. This stage is the missing transport. It sits innermost, just above the
/// transport, and only adds fields the client would not have written itself.
/// </para>
/// <para>
/// Two kinds of key live in <c>AdditionalProperties</c>: server fields, and flags the client
/// itself reads (the strict-tool-schema key). The client-side keys are named at construction
/// and left alone - a server sent an unknown top-level field either ignores it or refuses the
/// call, and neither is what a client flag is for.
/// </para>
/// <para>
/// The mechanism is the SDK's own: the request is built from a raw
/// <see cref="ChatCompletionOptions"/> that already carries the extra fields, which the SDK
/// preserves as additional data and writes back out. A caller's own raw factory, if any, is
/// honoured first and patched on top of.
/// </para>
/// </summary>
public sealed class RequestPropertiesChatClient : DelegatingChatClient
{
    private readonly HashSet<string> _clientSideKeys;

    /// <summary>Creates the stage.</summary>
    /// <param name="innerClient">The next client in the pipeline.</param>
    /// <param name="clientSideKeys">
    /// Keys in <see cref="ChatOptions.AdditionalProperties"/> that are read by the client rather
    /// than meant for the server, and so must not be written to the request.
    /// </param>
    public RequestPropertiesChatClient(IChatClient innerClient, IEnumerable<string>? clientSideKeys = null)
        : base(innerClient)
    {
        _clientSideKeys = new HashSet<string>(clientSideKeys ?? [], StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(messages, Carry(options), cancellationToken);

    /// <inheritdoc />
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(messages, Carry(options), cancellationToken);

    /// <summary>
    /// The options with a raw-representation factory that writes the server-bound properties,
    /// or the options untouched when there is nothing to carry.
    /// </summary>
    internal ChatOptions? Carry(ChatOptions? options)
    {
        if (options?.AdditionalProperties is not { Count: > 0 } properties)
        {
            return options;
        }

        List<KeyValuePair<string, object?>> wire =
            [.. properties.Where(pair => !_clientSideKeys.Contains(pair.Key))];

        if (wire.Count == 0)
        {
            return options;
        }

        ChatOptions carried = options.Clone();
        Func<IChatClient, object?>? upstream = options.RawRepresentationFactory;
        carried.RawRepresentationFactory = client =>
        {
            object? raw = upstream?.Invoke(client);
            return Patch(raw as ChatCompletionOptions ?? new ChatCompletionOptions(), wire);
        };

        return carried;
    }

    /// <summary>
    /// The same options with the wire fields added, via a round trip through the SDK's JSON:
    /// unknown properties survive a read and are written back on the next serialisation.
    /// </summary>
    internal static ChatCompletionOptions Patch(
        ChatCompletionOptions seed,
        IReadOnlyList<KeyValuePair<string, object?>> wire)
    {
        HashSet<string> overridden = new(wire.Select(pair => pair.Key), StringComparer.Ordinal);

        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        using (JsonDocument existing = JsonDocument.Parse(ModelReaderWriter.Write(seed, ModelReaderWriterOptions.Json)))
        {
            writer.WriteStartObject();

            foreach (JsonProperty property in existing.RootElement.EnumerateObject())
            {
                if (!overridden.Contains(property.Name))
                {
                    property.WriteTo(writer);
                }
            }

            foreach ((string key, object? value) in wire)
            {
                writer.WritePropertyName(key);
                JsonSerializer.Serialize(writer, value);
            }

            writer.WriteEndObject();
        }

        return ModelReaderWriter.Read<ChatCompletionOptions>(
                BinaryData.FromBytes(buffer.ToArray()), ModelReaderWriterOptions.Json)
            ?? throw new InvalidOperationException("The patched request options could not be read back.");
    }
}
