using GlassCoder.Core.Supervision;
using GlassCoder.Models;
using GlassCoder.Models.Configuration;
using GlassCoder.TestSupport;
using Microsoft.Extensions.AI;

namespace GlassCoder.Core.Tests;

/// <summary>
/// The supervisor as a served role answering in a closed set (workplan task 93).
/// <para>
/// A closed set cannot hallucinate a tool name, is trivially loggable, and makes intervention
/// quality measurable. Free-form advice appended to a worker's context is the version of this that
/// fails quietly: it looks busy in the transcript and cannot be scored.
/// </para>
/// </summary>
public sealed class ModelSupervisorTests
{
    [Fact]
    public async Task A_redirect_carries_the_forbidden_list_that_is_its_durable_half()
    {
        // The reason is one sentence of advice; the list is the mechanism, and it is what reaches
        // the pinned block. Advice is not a mechanism.
        FakeChatClient client = new(FakeChatClient.Text(
            """{"verdict":"REDIRECT","reason":"That edit has been made three times.","forbid":["src/Pager.cs","a3f10c22"]}"""));

        SupervisorVerdict verdict = (await Supervisor(client).DeliberateAsync(Request(), default)).ShouldNotBeNull();

        verdict.Kind.ShouldBe(SupervisorVerdictKind.Redirect);
        verdict.Reason.ShouldBe("That edit has been made three times.");
        verdict.Forbid.ShouldBe(["src/Pager.cs", "a3f10c22"]);
    }

    [Fact]
    public async Task Continue_is_an_answer_and_the_ordinary_one()
    {
        // Interrupting a run that was about to succeed costs more than staying quiet, so the
        // supervisor must be able to say nothing needs saying - and be recorded as having said it,
        // which is what makes a quiet supervisor distinguishable from a broken one.
        FakeChatClient client = new(FakeChatClient.Text(
            """{"verdict":"CONTINUE","reason":"The last edit moved the verdict."}"""));

        SupervisorVerdict verdict = (await Supervisor(client).DeliberateAsync(Request(), default)).ShouldNotBeNull();

        verdict.Kind.ShouldBe(SupervisorVerdictKind.Continue);
        verdict.Forbid.ShouldBeNull();
    }

    [Fact]
    public async Task An_answer_outside_the_schema_is_no_answer()
    {
        // Released without injection rather than retried: the barrier's budget is the run's, and a
        // second attempt spends it on a guess about why the first was malformed.
        FakeChatClient client = new(FakeChatClient.Text("I think it should try something else."));

        (await Supervisor(client).DeliberateAsync(Request(), default)).ShouldBeNull();
    }

    [Fact]
    public async Task A_verdict_word_nobody_defined_is_no_answer_either()
    {
        FakeChatClient client = new(FakeChatClient.Text("""{"verdict":"ABORT","reason":"stop this"}"""));

        (await Supervisor(client).DeliberateAsync(Request(), default)).ShouldBeNull();
    }

    [Fact]
    public async Task The_request_is_constrained_and_given_room_to_think()
    {
        // 256 is what a forty-token schema invites, and it is wrong: reasoning tokens count against
        // the output budget, so a supervisor that thinks and then answers is truncated mid-schema -
        // which presents as a schema violation and reads as a model-quality problem.
        FakeChatClient client = new(FakeChatClient.Text("""{"verdict":"CONTINUE","reason":"fine"}"""));

        await Supervisor(client).DeliberateAsync(Request(), default);

        ChatOptions options = client.Requests[0].Options.ShouldNotBeNull();
        options.MaxOutputTokens.ShouldBe(1024);
        options.Temperature.ShouldBe(0f);
        options.ResponseFormat.ShouldBeOfType<ChatResponseFormatJson>();
        options.AdditionalProperties.ShouldNotBeNull().ShouldContainKey("guided_json");
    }

    [Fact]
    public async Task The_prompt_forbids_the_thing_the_ledger_already_prevents()
    {
        // Said twice on purpose: the projection is what makes a code claim impossible, and the
        // prompt is what stops the model reaching for one and inventing it.
        FakeChatClient client = new(FakeChatClient.Text("""{"verdict":"CONTINUE","reason":"fine"}"""));

        await Supervisor(client).DeliberateAsync(Request(), default);

        string system = client.Requests[0].Messages.First(m => m.Role == ChatRole.System).Text.ShouldNotBeNull();
        system.ShouldContain("cannot see the source code");
        system.ShouldContain("or the contents of any file");
        system.ShouldContain("CONTINUE when the run is making progress");
    }

    [Fact]
    public async Task The_checkpoint_that_answered_is_recorded_rather_than_the_alias()
    {
        // An alias is indirection: repoint it on the server and every supervised/unsupervised
        // comparison silently changes meaning while the configuration still reads "supervisor".
        FakeChatClient client = new(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, """{"verdict":"CONTINUE","reason":"fine"}"""))
        {
            ModelId = "gittensor-model-hub/Qwen3.8-27B-NVFP4-RTX5090",
        });

        SupervisorVerdict verdict = (await Supervisor(client).DeliberateAsync(Request(), default)).ShouldNotBeNull();

        verdict.Model.ShouldBe("gittensor-model-hub/Qwen3.8-27B-NVFP4-RTX5090");
    }

    [Fact]
    public async Task A_role_that_is_not_configured_is_not_a_supervisor()
    {
        ModelSupervisor supervisor = new(new NoRoles(new FakeChatClient(FakeChatClient.Text("{}"))));

        supervisor.Enabled.ShouldBeFalse();
        (await supervisor.DeliberateAsync(Request(), default)).ShouldBeNull();
    }

    private static ModelSupervisor Supervisor(FakeChatClient client) =>
        new(new FakeChatClientFactory(
            client,
            new ModelRoleOptions { Endpoint = "http://localhost/v1", ModelAlias = ModelRoles.Supervisor }));

    private static SupervisorRequest Request() =>
        new("run-1", 12, SupervisionTrigger.SameError, "step  call\n11    edit_file  src/Pager.cs  did not succeed");

    /// <summary>A factory that serves the worker and nothing else, which is the ordinary setup.</summary>
    private sealed class NoRoles(IChatClient client) : IChatClientFactory
    {
        public IReadOnlyList<string> Roles => [ModelRoles.Worker];

        public string DefaultRole => ModelRoles.Worker;

        public bool ContainsRole(string role) => string.Equals(role, ModelRoles.Worker, StringComparison.Ordinal);

        public IChatClient GetClient(string? role = null) => client;

        public ModelRoleOptions GetRoleOptions(string? role = null) =>
            new() { Endpoint = "http://localhost/v1", ModelAlias = "worker" };
    }
}
