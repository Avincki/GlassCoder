using GlassCoder.Models.Configuration;
using GlassCoder.TestSupport;

namespace GlassCoder.Models.Tests;

/// <summary>
/// The connection check behind the settings dialog's "does this work?" button.
/// <para>
/// Exercised against a real socket rather than a faked <see cref="Microsoft.Extensions.AI.IChatClient"/>:
/// the whole value of the check is that it crosses the seam, so a test that stops short of the
/// wire would prove nothing about it.
/// </para>
/// </summary>
public sealed class ModelConnectionProbeTests
{
    [Fact]
    public async Task A_working_endpoint_passes_every_step()
    {
        using FakeOpenAiServer server = new();
        server.EnqueueText("pong");
        using ModelConnectionProbe probe = new();

        ConnectionCheckResult result = await probe.CheckAsync("worker", Role(server, apiKey: "sk-test-key"));

        result.Outcome.ShouldBe(ConnectionCheckOutcome.Ok);
        result.Succeeded.ShouldBeTrue();
        result.ServedModels.ShouldContain("worker");
        result.Steps.Select(step => step.Name).ShouldBe(["Settings", "Server", "Alias", "Completion"]);
        result.Steps[^1].Detail.ShouldContain("pong");
    }

    [Fact]
    public async Task A_reasoning_level_the_server_accepts_is_reported_with_what_was_sent()
    {
        using FakeOpenAiServer server = new();
        server.EnqueueText("pong");
        server.EnqueueReasoning("a short thought", "pong", "stop", completionTokens: 12);
        using ModelConnectionProbe probe = new();
        ModelRoleOptions role = Role(server);
        role.Reasoning.Level = ReasoningLevel.High;
        role.Reasoning.HighValue = "xhigh";

        ConnectionCheckResult result = await probe.CheckAsync("worker", role);

        result.Outcome.ShouldBe(ConnectionCheckOutcome.Ok);
        result.Steps.Select(step => step.Name).ShouldBe(["Settings", "Server", "Alias", "Completion", "Reasoning"]);
        result.Steps[^1].Detail.ShouldContain("accepted High");
        result.Steps[^1].Detail.ShouldContain("reasoning_effort=\"xhigh\"");
        result.Steps[^1].Detail.ShouldContain("carried reasoning");

        // The level rode the second request, not the bare completion.
        server.Request(0).TryGetProperty("reasoning_effort", out _).ShouldBeFalse();
        server.Request(1).GetProperty("reasoning_effort").GetString().ShouldBe("xhigh");
    }

    [Fact]
    public async Task A_reasoning_level_the_server_refuses_fails_the_check_and_quotes_the_server()
    {
        // vLLM 0.27 serving Qwen3.8: "high" is refused with a 400 that names the three it knows.
        // A run would stop as ModelError on step 0; the operator hears it here instead.
        using FakeOpenAiServer server = new();
        server.EnqueueText("pong");
        server.RefuseChat = body => body.Contains("reasoning_effort", StringComparison.Ordinal)
            ? """{"object":"error","message":"Unexpected reasoning effort high. Supported types are xhigh (default), medium, and low.","type":"BadRequestError","code":400}"""
            : null;
        using ModelConnectionProbe probe = new();
        ModelRoleOptions role = Role(server);
        role.Reasoning.Level = ReasoningLevel.High;

        ConnectionCheckResult result = await probe.CheckAsync("worker", role);

        result.Outcome.ShouldBe(ConnectionCheckOutcome.Failed);
        result.Steps[^1].Name.ShouldBe("Reasoning");
        result.Steps[^1].Detail.ShouldContain("refused High");
        result.Steps[^1].Detail.ShouldContain("Supported types are xhigh");
        result.Steps[^2].Outcome.ShouldBe(ConnectionCheckOutcome.Ok, "the bare completion passed before the level was tried");
    }

    [Fact]
    public async Task A_thinking_model_that_ran_out_of_probe_tokens_is_not_a_warning()
    {
        // Sixteen tokens of reasoning and no text is what a reasoning model does with a
        // sixteen-token probe. The server answered; saying "no text" would send the operator
        // looking for a fault that is not there.
        using FakeOpenAiServer server = new();
        server.EnqueueReasoning("The user wants pong. I should", "", "length", completionTokens: 16);
        using ModelConnectionProbe probe = new();

        ConnectionCheckResult result = await probe.CheckAsync("worker", Role(server));

        ConnectionCheckStep completion = result.Steps.Single(step => step.Name == "Completion");
        completion.Outcome.ShouldBe(ConnectionCheckOutcome.Ok);
        completion.Detail.ShouldContain("still thinking");
    }

    [Fact]
    public async Task Server_default_reasoning_adds_no_step()
    {
        using FakeOpenAiServer server = new();
        server.EnqueueText("pong");
        using ModelConnectionProbe probe = new();

        ConnectionCheckResult result = await probe.CheckAsync("worker", Role(server));

        result.Steps.Select(step => step.Name).ShouldNotContain("Reasoning");
        server.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_configured_key_is_sent_to_the_server()
    {
        using FakeOpenAiServer server = new();
        server.EnqueueText("pong");
        using ModelConnectionProbe probe = new();

        await probe.CheckAsync("worker", Role(server, apiKey: "sk-test-key"));

        server.AuthorizationHeaders.ShouldAllBe(header => header == "Bearer sk-test-key");
    }

    [Fact]
    public async Task A_rejected_key_is_reported_as_a_rejected_key()
    {
        using FakeOpenAiServer server = new() { ModelsStatusCode = 401 };
        using ModelConnectionProbe probe = new();

        ConnectionCheckResult result = await probe.CheckAsync("worker", Role(server, apiKey: "sk-wrong"));

        result.Outcome.ShouldBe(ConnectionCheckOutcome.Failed);
        result.Summary.ShouldContain("rejected the API key");
        // It stops there: asking for a completion with a key the server already refused would
        // only produce a second, less specific failure.
        result.Steps.ShouldNotContain(step => step.Name == "Completion");
    }

    [Fact]
    public async Task An_alias_the_server_does_not_serve_is_a_warning_not_a_failure()
    {
        using FakeOpenAiServer server = new();
        server.ServedModels.Clear();
        server.ServedModels.Add("qwen3-coder-30b");
        server.EnqueueText("pong");
        using ModelConnectionProbe probe = new();

        ModelRoleOptions role = Role(server);
        role.ModelAlias = "worker";

        ConnectionCheckResult result = await probe.CheckAsync("worker", role);

        result.Outcome.ShouldBe(ConnectionCheckOutcome.Warning);
        result.Succeeded.ShouldBeTrue();
        result.Summary.ShouldContain("qwen3-coder-30b");
    }

    [Fact]
    public async Task A_server_without_a_model_list_still_passes_on_the_completion()
    {
        using FakeOpenAiServer server = new() { ModelsStatusCode = 404 };
        server.EnqueueText("pong");
        using ModelConnectionProbe probe = new();

        ConnectionCheckResult result = await probe.CheckAsync("worker", Role(server));

        result.Succeeded.ShouldBeTrue();
        result.Steps.ShouldContain(step => step.Name == "Completion" && step.Outcome == ConnectionCheckOutcome.Ok);
    }

    [Fact]
    public async Task A_misconfigured_role_fails_before_anything_touches_the_network()
    {
        using ModelConnectionProbe probe = new();

        ConnectionCheckResult result = await probe.CheckAsync(
            "worker",
            new ModelRoleOptions { Endpoint = "localhost:8001", ModelAlias = "worker" });

        result.Outcome.ShouldBe(ConnectionCheckOutcome.Failed);
        result.Steps.Count.ShouldBe(1);
        result.Steps[0].Name.ShouldBe("Settings");
        result.Summary.ShouldContain("absolute http(s) URI");
    }

    [Fact]
    public async Task An_endpoint_with_nothing_listening_says_so()
    {
        int port;
        using (FakeOpenAiServer server = new())
        {
            // Take a port the operating system just handed out, then give it straight back.
            port = server.Port;
        }

        using ModelConnectionProbe probe = new();

        ConnectionCheckResult result = await probe.CheckAsync(
            "worker",
            new ModelRoleOptions
            {
                Endpoint = $"http://127.0.0.1:{port}/v1",
                ModelAlias = "worker",
                TimeoutSeconds = 5,
            });

        result.Outcome.ShouldBe(ConnectionCheckOutcome.Failed);
        result.Summary.ShouldContain("Could not reach");
    }

    private static ModelRoleOptions Role(FakeOpenAiServer server, string? apiKey = null) => new()
    {
        Endpoint = server.Endpoint,
        ModelAlias = "worker",
        ApiKey = apiKey,
        TimeoutSeconds = 10,
    };
}
