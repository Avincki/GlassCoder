using System.ClientModel.Primitives;
using System.Text.Json;
using GlassCoder.TestSupport;
using Microsoft.Extensions.AI;
using ChatCompletionOptions = OpenAI.Chat.ChatCompletionOptions;

namespace GlassCoder.Models.Tests;

/// <summary>
/// The transport for <see cref="ChatOptions.AdditionalProperties"/>: what the stages above decided
/// to send actually ends up in the raw request the OpenAI client builds from.
/// </summary>
public sealed class RequestPropertiesChatClientTests
{
    [Fact]
    public async Task Server_bound_properties_become_top_level_fields_of_the_raw_request()
    {
        (RequestPropertiesChatClient client, FakeChatClient inner) = Build(clientSideKeys: ["strictJsonSchema"]);
        ChatOptions options = new()
        {
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                ["chat_template_kwargs"] = JsonDocument.Parse("""{"enable_thinking": false}""").RootElement,
                ["top_k"] = JsonDocument.Parse("20").RootElement,
                ["guided_decoding_backend"] = "xgrammar",
                ["strictJsonSchema"] = true,
            },
        };

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], options);

        JsonElement body = RawBody(inner.Requests[0].Options!);
        body.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean().ShouldBeFalse();
        body.GetProperty("top_k").GetInt32().ShouldBe(20);
        body.GetProperty("guided_decoding_backend").GetString().ShouldBe("xgrammar");

        // The client-side flag stays where the client reads it and out of the body.
        body.TryGetProperty("strictJsonSchema", out _).ShouldBeFalse();
        inner.Requests[0].Options!.AdditionalProperties!["strictJsonSchema"].ShouldBe(true);
    }

    [Fact]
    public async Task Options_without_server_bound_properties_pass_through_untouched()
    {
        (RequestPropertiesChatClient client, FakeChatClient inner) = Build(clientSideKeys: ["strictJsonSchema"]);
        ChatOptions onlyClientSide = new()
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { ["strictJsonSchema"] = true },
        };

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], onlyClientSide);
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], new ChatOptions());
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], options: null);

        inner.Requests[0].Options.ShouldBeSameAs(onlyClientSide);
        inner.Requests[0].Options!.RawRepresentationFactory.ShouldBeNull();
        inner.Requests[1].Options!.RawRepresentationFactory.ShouldBeNull();
        inner.Requests[2].Options.ShouldBeNull();
    }

    [Fact]
    public async Task A_callers_own_raw_factory_is_honoured_and_patched_on_top_of()
    {
        (RequestPropertiesChatClient client, FakeChatClient inner) = Build();
        ChatOptions options = new()
        {
            RawRepresentationFactory = _ => new ChatCompletionOptions { TopLogProbabilityCount = 3 },
            AdditionalProperties = new AdditionalPropertiesDictionary { ["top_k"] = 20 },
        };

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], options);

        JsonElement body = RawBody(inner.Requests[0].Options!);
        body.GetProperty("top_logprobs").GetInt32().ShouldBe(3);
        body.GetProperty("top_k").GetInt32().ShouldBe(20);
    }

    [Fact]
    public async Task The_callers_options_are_not_mutated()
    {
        (RequestPropertiesChatClient client, _) = Build();
        ChatOptions options = new()
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { ["top_k"] = 20 },
        };

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], options);

        options.RawRepresentationFactory.ShouldBeNull();
    }

    private static (RequestPropertiesChatClient Client, FakeChatClient Inner) Build(IEnumerable<string>? clientSideKeys = null)
    {
        FakeChatClient inner = new(FakeChatClient.Text("ok"));
        return (new RequestPropertiesChatClient(inner, clientSideKeys), inner);
    }

    /// <summary>The JSON the OpenAI client would serialise from the raw options the stage produced.</summary>
    private static JsonElement RawBody(ChatOptions sent)
    {
        Func<IChatClient, object?> factory = sent.RawRepresentationFactory.ShouldNotBeNull();
        ChatCompletionOptions raw = factory(new FakeChatClient()).ShouldBeOfType<ChatCompletionOptions>();
        return JsonDocument.Parse(ModelReaderWriter.Write(raw, ModelReaderWriterOptions.Json)).RootElement.Clone();
    }
}
