using System.Text.Json.Serialization;

namespace GlassCoder.Models.Configuration;

/// <summary>How much a reasoning model is asked to think before it answers a call.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReasoningLevel>))]
public enum ReasoningLevel
{
    /// <summary>Send nothing about reasoning; the server's own default applies.</summary>
    ServerDefault,

    /// <summary>Thinking off: the model answers directly.</summary>
    Off,

    /// <summary>The server's lowest thinking effort.</summary>
    Low,

    /// <summary>The server's middle thinking effort.</summary>
    Medium,

    /// <summary>The server's highest thinking effort.</summary>
    High,
}

/// <summary>
/// The reasoning level for one served role, and how that level is said on the wire.
/// <para>
/// The lever this exists to expose: where the thinking happens. Left to itself a thinking
/// model designs the whole task inside its think block before its first tool call - run
/// b1b9763c spent all 4096 output tokens of step 0 that way - and none of it survives the
/// call, because reasoning is not sent back and the template strips it from earlier turns; the
/// only memory the model keeps across steps is what it wrote as text or tool calls. So the
/// worker, whose output per call is one tool call, ships <see cref="ReasoningLevel.Off"/>, and a
/// role whose output is a judgment - a critic - is where a higher level earns its tokens.
/// Which is a hypothesis the ablation arms are there to test, and a run records its level in
/// every step's request properties so two runs can be compared on it.
/// </para>
/// <para>
/// The wire is server-specific and therefore configurable, as in
/// <see cref="ConstrainedDecodingOptions"/>: "off" is a chat-template switch on Qwen-style
/// servers and an effort value elsewhere, and the effort strings differ - vLLM 0.27 serving
/// Qwen3.8 accepts <c>low</c>, <c>medium</c> and <c>xhigh</c>, and rejects <c>high</c> with a 400
/// that lists the three. The defaults are the OpenAI-compatible names; an operator whose server
/// says otherwise changes the value, not the harness.
/// </para>
/// <para>
/// Two keys are this setting's to own: <see cref="OffPropertyName"/> and
/// <see cref="EffortPropertyName"/>. A level other than <see cref="ReasoningLevel.ServerDefault"/>
/// writes exactly one of them and removes any role-level value for the other, so a hand-set
/// <c>AdditionalRequestProperties</c> entry cannot contradict the level; at
/// <see cref="ReasoningLevel.ServerDefault"/> both are left to the role, which is the escape
/// hatch for a server this setting has no name for.
/// </para>
/// </summary>
public sealed class ReasoningLevelOptions
{
    /// <summary>The level. <see cref="ReasoningLevel.ServerDefault"/> sends nothing.</summary>
    public ReasoningLevel Level { get; set; } = ReasoningLevel.ServerDefault;

    /// <summary>
    /// Request property that turns thinking off. Default: the chat-template switch Qwen-style
    /// servers read (vLLM, SGLang, llama.cpp all forward <c>chat_template_kwargs</c>).
    /// </summary>
    public string OffPropertyName { get; set; } = "chat_template_kwargs";

    /// <summary>
    /// Value sent under <see cref="OffPropertyName"/> for <see cref="ReasoningLevel.Off"/>. JSON
    /// is sent as JSON. For a server that says "off" as an effort value, set this to that value
    /// and <see cref="OffPropertyName"/> to <see cref="EffortPropertyName"/>.
    /// </summary>
    public string OffPropertyValue { get; set; } = """{"enable_thinking": false}""";

    /// <summary>Request property that carries the effort level. Default: OpenAI's <c>reasoning_effort</c>.</summary>
    public string EffortPropertyName { get; set; } = "reasoning_effort";

    /// <summary>Wire value for <see cref="ReasoningLevel.Low"/>.</summary>
    public string LowValue { get; set; } = "low";

    /// <summary>Wire value for <see cref="ReasoningLevel.Medium"/>.</summary>
    public string MediumValue { get; set; } = "medium";

    /// <summary>
    /// Wire value for <see cref="ReasoningLevel.High"/>. OpenAI-compatible servers say
    /// <c>high</c>; vLLM 0.27 serving Qwen3.8 says <c>xhigh</c> and refuses <c>high</c>.
    /// </summary>
    public string HighValue { get; set; } = "high";

    /// <summary>The wire value for an effort level, or null for a level that is not an effort.</summary>
    public string? EffortValue(ReasoningLevel level) => level switch
    {
        ReasoningLevel.Low => LowValue,
        ReasoningLevel.Medium => MediumValue,
        ReasoningLevel.High => HighValue,
        _ => null,
    };
}
