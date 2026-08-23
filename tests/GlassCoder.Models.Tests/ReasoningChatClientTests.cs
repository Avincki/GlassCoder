using System.Text.Json;
using GlassCoder.Models.Configuration;
using GlassCoder.TestSupport;
using Microsoft.Extensions.AI;

namespace GlassCoder.Models.Tests;

/// <summary>
/// The reasoning level (HISTORY 2026-08-23). The point is that a level becomes exactly one wire
/// property, in the server's own words, on every request - and that the escape hatch still works
/// when no level is set.
/// </summary>
public sealed class ReasoningChatClientTests
{
    [Fact]
    public async Task Server_default_passes_the_options_through_untouched()
    {
        (ReasoningChatClient client, FakeChatClient inner) = Build(new ReasoningLevelOptions());
        ChatOptions options = new()
        {
            AdditionalProperties = new AdditionalPropertiesDictionary { ["chat_template_kwargs"] = "hand-set" },
        };

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], options);
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], options: null);

        // The same instance, so a role's own request properties say what this setting has no
        // name for.
        inner.Requests[0].Options.ShouldBeSameAs(options);
        inner.Requests[1].Options.ShouldBeNull();
    }

    [Fact]
    public async Task Off_is_said_with_the_chat_template_switch_as_json()
    {
        (ReasoningChatClient client, FakeChatClient inner) = Build(new ReasoningLevelOptions { Level = ReasoningLevel.Off });

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], new ChatOptions());

        AdditionalPropertiesDictionary sent = inner.Requests[0].Options!.AdditionalProperties!;
        JsonElement value = sent["chat_template_kwargs"].ShouldBeOfType<JsonElement>();
        value.GetProperty("enable_thinking").GetBoolean().ShouldBeFalse();
        sent.ContainsKey("reasoning_effort").ShouldBeFalse();
    }

    [Theory]
    [InlineData(ReasoningLevel.Low, "low")]
    [InlineData(ReasoningLevel.Medium, "medium")]
    [InlineData(ReasoningLevel.High, "high")]
    public async Task An_effort_level_is_said_with_reasoning_effort(ReasoningLevel level, string expected)
    {
        (ReasoningChatClient client, FakeChatClient inner) = Build(new ReasoningLevelOptions { Level = level });

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], new ChatOptions());

        AdditionalPropertiesDictionary sent = inner.Requests[0].Options!.AdditionalProperties!;
        sent["reasoning_effort"].ShouldBe(expected);
        sent.ContainsKey("chat_template_kwargs").ShouldBeFalse();
    }

    [Fact]
    public async Task The_wire_words_are_the_operators_not_the_harnesses()
    {
        // vLLM 0.27 serving Qwen3.8 says "xhigh" and refuses "high" with a 400 that lists the
        // three it knows. The operator changes the value; the level keeps its name.
        (ReasoningChatClient client, FakeChatClient inner) = Build(new ReasoningLevelOptions
        {
            Level = ReasoningLevel.High,
            HighValue = "xhigh",
            EffortPropertyName = "thinking_effort",
        });

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], new ChatOptions());

        inner.Requests[0].Options!.AdditionalProperties!["thinking_effort"].ShouldBe("xhigh");
    }

    [Fact]
    public async Task A_level_owns_both_keys_so_a_hand_set_value_cannot_contradict_it()
    {
        // The role's AdditionalRequestProperties are applied before this stage. Off removes a
        // hand-set effort, an effort removes a hand-set off-switch: one key, never both.
        (ReasoningChatClient off, FakeChatClient offInner) = Build(new ReasoningLevelOptions { Level = ReasoningLevel.Off });
        (ReasoningChatClient medium, FakeChatClient mediumInner) = Build(new ReasoningLevelOptions { Level = ReasoningLevel.Medium });
        ChatOptions handSet = new()
        {
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                ["chat_template_kwargs"] = "hand-set",
                ["reasoning_effort"] = "hand-set",
                ["top_k"] = 20,
            },
        };

        await off.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], handSet);
        await medium.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], handSet);

        AdditionalPropertiesDictionary offSent = offInner.Requests[0].Options!.AdditionalProperties!;
        offSent["chat_template_kwargs"].ShouldBeOfType<JsonElement>();
        offSent.ContainsKey("reasoning_effort").ShouldBeFalse();
        offSent["top_k"].ShouldBe(20);

        AdditionalPropertiesDictionary mediumSent = mediumInner.Requests[0].Options!.AdditionalProperties!;
        mediumSent["reasoning_effort"].ShouldBe("medium");
        mediumSent.ContainsKey("chat_template_kwargs").ShouldBeFalse();
        mediumSent["top_k"].ShouldBe(20);

        // And the caller's own options were not edited in place.
        handSet.AdditionalProperties["chat_template_kwargs"].ShouldBe("hand-set");
        handSet.AdditionalProperties["reasoning_effort"].ShouldBe("hand-set");
    }

    private static (ReasoningChatClient Client, FakeChatClient Inner) Build(ReasoningLevelOptions reasoning)
    {
        FakeChatClient inner = new(FakeChatClient.Text("ok"));
        ModelRoleOptions role = new()
        {
            Endpoint = "http://localhost:8002/v1",
            ModelAlias = "worker",
            Reasoning = reasoning,
        };
        return (new ReasoningChatClient(inner, role), inner);
    }
}
