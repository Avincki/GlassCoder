using System.Text.Json;
using GlassCoder.Core.Agent;
using GlassCoder.Core.DependencyInjection;
using GlassCoder.Core.Diagnostics;
using GlassCoder.TestSupport;
using GlassCoder.Tools.Guardrails;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GlassCoder.Core.Tests;

/// <summary>
/// Full-loop integration across the real HTTP seam (workplan task 32).
/// <para>
/// Everything below the loop is real here: the OpenAI client, the constrained-decoding stage,
/// JSON serialisation, tool-call parsing, the registry, the tools and the guardrail. Only the
/// model is fake - and it is fake at the socket, not at <c>IChatClient</c>, which is the whole
/// point. A test that stubs the interface cannot catch a serialisation change.
/// </para>
/// <para>
/// Set <c>GLASSCODER_SMOKE_ENDPOINT</c> to point these same tests at a real served model.
/// </para>
/// </summary>
public sealed class SeamIntegrationTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();
    private readonly FakeOpenAiServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        _workspace.Dispose();
    }

    [Fact]
    public async Task The_loop_drives_a_real_http_endpoint_end_to_end()
    {
        _workspace.WriteFile("src/Widget.cs", "public class Widget { }");
        _server.EnqueueToolCall("glob", """{"pattern":"**/*.cs"}""");
        _server.EnqueueText("Found src/Widget.cs.");

        using ServiceProvider provider = BuildProvider();
        IAgentLoop loop = provider.GetRequiredService<IAgentLoop>();

        AgentRunResult result = await loop.RunAsync(
            new AgentRunRequest { TaskId = "seam", Goal = "List the C# files." });

        result.StopReason.ShouldBe(AgentStopReason.Completed);
        result.FinalText.ShouldBe("Found src/Widget.cs.");
        result.ToolCallsTotal.ShouldBe(1);
        result.ToolCallsValid.ShouldBe(1);

        // Usage came back over the wire, not from a stub.
        result.TotalTokens.ShouldBe(50);
    }

    [Fact]
    public async Task Constrained_decoding_settings_reach_the_wire()
    {
        _server.EnqueueText("done");

        using ServiceProvider provider = BuildProvider();
        await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Say done." });

        JsonElement request = _server.Request(0);
        request.GetProperty("model").GetString().ShouldBe("worker");

        // Tools are advertised with their generated schemas.
        JsonElement tools = request.GetProperty("tools");
        tools.GetArrayLength().ShouldBeGreaterThan(0);

        JsonElement first = tools[0].GetProperty("function");
        first.GetProperty("name").GetString().ShouldNotBeNullOrWhiteSpace();
        first.GetProperty("parameters").GetProperty("type").GetString().ShouldBe("object");
    }

    [Fact]
    public async Task Tool_calls_parse_and_their_observations_go_back_over_the_wire()
    {
        _workspace.WriteFile("src/Widget.cs", "public class Widget { public int Size => 42; }");
        _server.EnqueueToolCall("read_file", """{"path":"src/Widget.cs"}""");
        _server.EnqueueText("It has a Size of 42.");

        using ServiceProvider provider = BuildProvider();
        await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "What is Widget's size?" });

        // The second request must carry the tool result the harness produced.
        JsonElement second = _server.Request(1);
        string body = second.GetProperty("messages").ToString();
        body.ShouldContain("\"tool\"");
        body.ShouldContain("Size => 42");
    }

    [Fact]
    public async Task A_run_over_the_seam_is_reconstructable_from_its_transcript()
    {
        _workspace.WriteFile("src/Widget.cs", "public class Widget { }");
        _server.EnqueueToolCall("glob", """{"pattern":"**/*.cs"}""");
        _server.EnqueueText("Done.");

        using ServiceProvider provider = BuildProvider();
        AgentRunResult result = await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "List files." });

        ITranscriptBus bus = provider.GetRequiredService<ITranscriptBus>();
        bus.Steps.Count.ShouldBe(result.Steps);
        bus.Steps[0].ToolCalls.ShouldHaveSingleItem().Name.ShouldBe("glob");
        bus.Steps[0].TotalTokens.ShouldBe(32);
    }

    [Fact]
    public async Task An_unreachable_endpoint_stops_the_run_without_throwing()
    {
        using ServiceProvider provider = BuildProvider(endpoint: "http://127.0.0.1:1/v1");

        AgentRunResult result = await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Say hello." });

        result.StopReason.ShouldBe(AgentStopReason.ModelError);
        result.Error.ShouldNotBeNullOrWhiteSpace();
        // Across the real seam, not a fake: the endpoint that could not be reached is the one
        // piece of the failure the exception alone never carries.
        result.Error.ShouldContain("http://127.0.0.1:1/v1");
    }

    [Fact]
    public async Task A_run_records_the_checkpoint_behind_its_alias_rather_than_the_alias()
    {
        // The end of the chain, across the real seam: the server echoes "worker" as the model id
        // for the completion, and only its model list knows what is loaded. Before this, every
        // step of every run recorded that "worker" produced it, and a retrospective comparing two
        // checkpoints on one alias had nothing to compare.
        _server.ServedCheckpoint = "org/Qwen3.8-27B-NVFP4";
        _server.EnqueueText("done");

        using ServiceProvider provider = BuildProvider();
        ITranscriptBus transcript = provider.GetRequiredService<ITranscriptBus>();

        await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Say done." });

        StepRecord step = transcript.Steps.ShouldHaveSingleItem();
        step.ModelId.ShouldBe("worker");
        step.ModelCheckpoint.ShouldBe("org/Qwen3.8-27B-NVFP4");
    }

    [Fact]
    public async Task A_server_that_names_no_checkpoint_leaves_it_unrecorded()
    {
        // Unknown, never invented. The absence is what lets a report say the server did not name
        // one instead of printing the alias as though it were the weights.
        _server.ServedCheckpoint = null;
        _server.EnqueueText("done");

        using ServiceProvider provider = BuildProvider();
        ITranscriptBus transcript = provider.GetRequiredService<ITranscriptBus>();

        await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Say done." });

        transcript.Steps.ShouldHaveSingleItem().ModelCheckpoint.ShouldBeNull();
    }

    [Fact]
    public async Task The_model_list_is_read_once_however_many_steps_the_run_takes()
    {
        // A lookup between every thought would be a network call the run does not need, and this
        // is a fact about the server rather than about the step.
        _server.ServedCheckpoint = "org/Qwen3.8-27B-NVFP4";
        _server.EnqueueToolCall("glob", """{"pattern":"**/*.cs"}""");
        _server.EnqueueText("done");

        using ServiceProvider provider = BuildProvider();

        await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "List then stop." });

        _server.Paths.Count(path => path.EndsWith("/models", StringComparison.Ordinal)).ShouldBe(1);
        _server.Requests.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("reasoning")]
    [InlineData("reasoning_content")]
    public async Task A_reasoning_model_has_its_thinking_recorded_whatever_the_server_called_the_field(string field)
    {
        // vLLM 0.27 sends "reasoning"; older vLLM, SGLang and llama.cpp send "reasoning_content".
        // The OpenAI client maps only the second, and the first is the one the worker on
        // thebeast actually sends - so this crosses the real seam, not a stub at IChatClient.
        _server.EnqueueReasoning("The goal is trivial; answer directly.", "done", "stop", field, completionTokens: 40);

        using ServiceProvider provider = BuildProvider();
        ITranscriptBus transcript = provider.GetRequiredService<ITranscriptBus>();

        AgentRunResult result = await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Say done." });

        result.StopReason.ShouldBe(AgentStopReason.Completed);
        result.FinalText.ShouldBe("done");

        StepRecord step = transcript.Steps.ShouldHaveSingleItem();
        step.ResponseText.ShouldBe("done");
        step.ResponseReasoning.ShouldBe("The goal is trivial; answer directly.");
    }

    [Fact]
    public async Task A_step_that_spent_its_whole_output_ceiling_thinking_is_not_a_completed_run()
    {
        // Run b1b9763c at the wire: 4096 completion tokens, finish_reason "length", an empty
        // message, thinking in vLLM 0.27's field. Twice, because the first is nudged.
        _server.EnqueueReasoning("Let me plan the whole application first...", "", "length");
        _server.EnqueueReasoning("Actually, let me reconsider the structure...", "", "length");

        using ServiceProvider provider = BuildProvider();
        ITranscriptBus transcript = provider.GetRequiredService<ITranscriptBus>();

        AgentRunResult result = await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Write the application." });

        result.StopReason.ShouldBe(AgentStopReason.OutputTruncated);
        result.Steps.ShouldBe(2);
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain("4096 tokens");

        // The nudge reached the wire as a user turn, and the thinking reached the record.
        JsonElement second = _server.Request(1);
        JsonElement messages = second.GetProperty("messages");
        JsonElement last = messages[messages.GetArrayLength() - 1];
        last.GetProperty("role").GetString().ShouldBe("user");
        last.GetProperty("content").GetString().ShouldContain("cut off after 4096 tokens");

        transcript.Steps.Count.ShouldBe(2);
        transcript.Steps[0].FinishReason.ShouldBe("length");
        transcript.Steps[0].ResponseReasoning.ShouldBe("Let me plan the whole application first...");
        transcript.Steps[1].Outcome.ShouldBe(nameof(AgentStopReason.OutputTruncated));
    }

    [Fact]
    public async Task A_role_request_property_reaches_the_request_body_as_a_top_level_field()
    {
        // The knob that turns a reasoning model's thinking off. It was configured, recorded in
        // the step's RequestProperties, and absent from the body: the OpenAI client writes only
        // the fields it knows. This is the whole journey - configuration to the bytes on the
        // socket - for a JSON-valued property and a plain one.
        _server.EnqueueText("done");

        using ServiceProvider provider = BuildProvider(settings: new Dictionary<string, string?>
        {
            ["GlassCoder:Models:Roles:worker:AdditionalRequestProperties:chat_template_kwargs"] =
                """{"enable_thinking": false}""",
            ["GlassCoder:Models:Roles:worker:AdditionalRequestProperties:top_k"] = "20",
            ["GlassCoder:Models:Roles:worker:ConstrainedDecoding:GuidedDecodingBackend"] = "xgrammar",
        });

        await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Say done." });

        JsonElement request = _server.Request(0);
        request.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean().ShouldBeFalse();
        request.GetProperty("top_k").GetInt32().ShouldBe(20);
        request.GetProperty("guided_decoding_backend").GetString().ShouldBe("xgrammar");

        // And the fields the client owns are still its own: the stage adds, it does not replace.
        request.GetProperty("model").GetString().ShouldBe("worker");
        request.GetProperty("tools").GetArrayLength().ShouldBeGreaterThan(0);
        request.GetProperty("messages").GetArrayLength().ShouldBeGreaterThan(0);

        // The transcript says what was sent, as the JSON it was - not the name of a type.
        StepRecord step = provider.GetRequiredService<ITranscriptBus>().Steps.ShouldHaveSingleItem();
        step.RequestProperties.ShouldNotBeNull();
        step.RequestProperties["chat_template_kwargs"].ShouldBeOfType<string>().ShouldContain("\"enable_thinking\": false");
    }

    [Fact]
    public async Task The_strict_schema_flag_is_read_by_the_client_and_never_written_to_the_body()
    {
        // A client-side key. Some servers ignore an unknown top-level field and some refuse the
        // call; a flag the client reads must do neither.
        _server.EnqueueText("done");

        using ServiceProvider provider = BuildProvider();

        await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Say done." });

        _server.Request(0).TryGetProperty("strictJsonSchema", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task The_reasoning_level_reaches_the_wire_in_the_servers_words_and_the_transcript_records_it()
    {
        // Off is a chat-template switch; an effort is reasoning_effort with the operator's value.
        // Both through the real client, to the socket.
        _server.EnqueueText("done");
        _server.EnqueueText("done");

        using ServiceProvider provider = BuildProvider(settings: new Dictionary<string, string?>
        {
            ["GlassCoder:Models:Roles:worker:Reasoning:Level"] = "Off",
            ["GlassCoder:Models:Roles:critic:Endpoint"] = _server.Endpoint,
            ["GlassCoder:Models:Roles:critic:ModelAlias"] = "critic",
            ["GlassCoder:Models:Roles:critic:Reasoning:Level"] = "High",
            ["GlassCoder:Models:Roles:critic:Reasoning:HighValue"] = "xhigh",
        });
        IAgentLoop loop = provider.GetRequiredService<IAgentLoop>();
        ITranscriptBus transcript = provider.GetRequiredService<ITranscriptBus>();

        await loop.RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Say done." });
        await loop.RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Say done.", Role = "critic" });

        JsonElement worker = _server.Request(0);
        worker.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean().ShouldBeFalse();
        worker.TryGetProperty("reasoning_effort", out _).ShouldBeFalse();

        JsonElement critic = _server.Request(1);
        critic.GetProperty("reasoning_effort").GetString().ShouldBe("xhigh");
        critic.TryGetProperty("chat_template_kwargs", out _).ShouldBeFalse();

        // Every step says which level it ran at, which is what makes two runs comparable on it.
        transcript.Steps.Count.ShouldBe(2);
        transcript.Steps[0].RequestProperties!["chat_template_kwargs"].ShouldBeOfType<string>().ShouldContain("enable_thinking");
        transcript.Steps[1].RequestProperties!["reasoning_effort"].ShouldBe("xhigh");

        // And says it in so many words - the level by name and the words it went out as - on the
        // step and on the run record, which is what the retrospective's digest reads.
        transcript.Steps[0].ReasoningLevel.ShouldBe("Off");
        transcript.Steps[0].ReasoningRequest.ShouldBe("""chat_template_kwargs={"enable_thinking": false}""");
        transcript.Steps[1].ReasoningLevel.ShouldBe("High");
        transcript.Steps[1].ReasoningRequest.ShouldBe("reasoning_effort=\"xhigh\"");
        transcript.Runs.Last().ReasoningLevel.ShouldBe("High");
        transcript.Runs.Last().ReasoningRequest.ShouldBe("reasoning_effort=\"xhigh\"");
    }

    [Fact]
    public async Task A_level_overrides_a_hand_set_request_property_for_the_same_lever()
    {
        // The escape hatch from earlier today - chat_template_kwargs in AdditionalRequestProperties
        // - must not survive a typed level that says otherwise: one key, never both.
        _server.EnqueueText("done");

        using ServiceProvider provider = BuildProvider(settings: new Dictionary<string, string?>
        {
            ["GlassCoder:Models:Roles:worker:AdditionalRequestProperties:chat_template_kwargs"] =
                """{"enable_thinking": false}""",
            ["GlassCoder:Models:Roles:worker:Reasoning:Level"] = "Medium",
        });

        await provider.GetRequiredService<IAgentLoop>()
            .RunAsync(new AgentRunRequest { TaskId = "seam", Goal = "Say done." });

        JsonElement request = _server.Request(0);
        request.GetProperty("reasoning_effort").GetString().ShouldBe("medium");
        request.TryGetProperty("chat_template_kwargs", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task The_supervisors_schema_reaches_the_wire_as_a_standard_response_format()
    {
        // A server that has dropped guided_json ignores it without a word, and the call comes back
        // unconstrained and looking fine. response_format is the field every OpenAI-shaped server
        // reads, so it is the one whose presence in the body is pinned here.
        _server.EnqueueText("""{"verdict":"CONTINUE","reason":"fine"}""");

        using ServiceProvider provider = BuildProvider(settings: new Dictionary<string, string?>
        {
            ["GlassCoder:Models:Roles:supervisor:Endpoint"] = _server.Endpoint,
            ["GlassCoder:Models:Roles:supervisor:ModelAlias"] = "supervisor",
        });

        await provider.GetRequiredService<GlassCoder.Core.Supervision.ISupervisor>().DeliberateAsync(
            new GlassCoder.Core.Supervision.SupervisorRequest(
                "run-1", 12, GlassCoder.Core.Supervision.SupervisionTrigger.SameError, "step  call"),
            default);

        JsonElement format = _server.Request(0).GetProperty("response_format");
        format.GetProperty("type").GetString().ShouldBe("json_schema");

        JsonElement schema = format.GetProperty("json_schema");
        schema.GetProperty("name").GetString().ShouldBe("glasscoder_supervisor");
        schema.GetProperty("schema").GetProperty("properties").TryGetProperty("verdict", out _).ShouldBeTrue();
    }

    private ServiceProvider BuildProvider(string? endpoint = null, IDictionary<string, string?>? settings = null)
    {
        // A real endpoint if one is configured, otherwise the socket-level fake.
        string resolved = endpoint
            ?? Environment.GetEnvironmentVariable("GLASSCODER_SMOKE_ENDPOINT")
            ?? _server.Endpoint;

        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings ?? new Dictionary<string, string?>())
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["GlassCoder:Models:DefaultRole"] = "worker",
                ["GlassCoder:Models:Roles:worker:Endpoint"] = resolved,
                ["GlassCoder:Models:Roles:worker:ModelAlias"] = "worker",
                ["GlassCoder:Models:Roles:worker:TimeoutSeconds"] = "15",
                [$"{WorkspaceOptions.SectionName}:RepoRoot"] = _workspace.Root,
                ["GlassCoder:Agent:MaxSteps"] = "6",
                ["GlassCoder:Telemetry:Enabled"] = "false",
                ["GlassCoder:Metrics:Enabled"] = "false",
                ["GlassCoder:Provenance:Enabled"] = "false",
            })
            .Build();

        ServiceCollection services = new();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddGlassCoder(configuration);
        return services.BuildServiceProvider();
    }
}
