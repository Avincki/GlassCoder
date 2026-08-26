using System.Text.Json;
using GlassCoder.Models;
using GlassCoder.Models.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace GlassCoder.Core.Supervision;

/// <summary>
/// The supervisor, as a served role answering in a closed set (workplan task 93).
/// <para>
/// It is handed <see cref="SupervisorLedger"/>'s projection of the run and nothing else: paths,
/// outcomes, cache flags and failure signatures, and no line of source. That boundary is enforced
/// in the projection rather than here, because a rule that lives only in a prompt is a rule the
/// first surprising input breaks.
/// </para>
/// <para>
/// <strong>Three verdicts, and a schema the server enforces.</strong> A closed set cannot
/// hallucinate a tool name, is trivially loggable, and makes intervention quality measurable;
/// free-form advice appended to a worker's context looks busy in the transcript and cannot be
/// scored. The schema goes through the role's own constrained decoding, which this harness has had
/// since workplan task 6, rather than through parse-and-retry.
/// </para>
/// <para>
/// <strong>The durable half of a redirect is the forbidden list, not the sentence.</strong> A
/// reason the worker may read is advice, and advice is not a mechanism; the list is written into
/// the pinned block, where compaction cannot take it (workplan task 89).
/// </para>
/// </summary>
public sealed class ModelSupervisor : ISupervisor
{
    /// <summary>
    /// The whole of what may come back. <c>forbid</c> is optional because <c>CONTINUE</c> has
    /// nothing to forbid, and <c>additionalProperties</c> is false so a model that wants to explain
    /// itself has to do so inside <c>reason</c>.
    /// </summary>
    private const string VerdictSchema = """
        {
          "type": "object",
          "properties": {
            "verdict": { "type": "string", "enum": ["CONTINUE", "REDIRECT", "ENRICH_CONTEXT"] },
            "reason": { "type": "string" },
            "forbid": { "type": "array", "items": { "type": "string" } }
          },
          "required": ["verdict", "reason"],
          "additionalProperties": false
        }
        """;

    private const string SystemPrompt = """
        You supervise an autonomous coding run. You judge its trajectory - whether it is going
        anywhere - and nothing else.

        You cannot see the source code, and you must not write as though you could. Never name a
        symbol, a type, a member, an API, or the contents of any file. You have not read them. A
        separate reviewer judges the code with far better evidence than you have; saying anything
        about it here is guessing dressed as a finding.

        What you are given is a ledger of what the run has executed: which tools it called, which
        paths they named, whether each achieved its purpose, which answers were repeats of earlier
        ones rather than new work, and an opaque signature that identifies a recurring failure
        without describing it. Reason about repetition, about work that produced no new evidence,
        and about effort spent without the verification verdict moving.

        Answer with:

        - CONTINUE when the run is making progress, or when the evidence does not support saying
          otherwise. This is the right answer whenever you are unsure. Interrupting a run that was
          about to succeed costs more than staying quiet.
        - REDIRECT when the run has tried the same thing repeatedly without it working. Put what
          has been tried in `forbid`, using the identities the ledger gave them - a path, a rung, a
          failure signature. That list is what the worker actually keeps; `reason` is one sentence
          of context for the person reading the record.
        - ENRICH_CONTEXT when the run is missing something it cannot work out from the tree in
          front of it, and more attempts will not supply it.

        `reason` is one short sentence. No code identifiers.
        """;

    private readonly IChatClientFactory _clients;
    private readonly ILogger<ModelSupervisor> _logger;

    /// <summary>Creates the supervisor.</summary>
    public ModelSupervisor(IChatClientFactory clients, ILogger<ModelSupervisor>? logger = null)
    {
        _clients = clients;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ModelSupervisor>.Instance;
    }

    /// <inheritdoc />
    public bool Enabled =>
        _clients.ContainsRole(ModelRoles.Supervisor) &&
        _clients.GetRoleOptions(ModelRoles.Supervisor).IsUsable;

    /// <inheritdoc />
    public async Task<SupervisorVerdict?> DeliberateAsync(
        SupervisorRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!Enabled)
        {
            return null;
        }

        ModelRoleOptions role = _clients.GetRoleOptions(ModelRoles.Supervisor);

        List<ChatMessage> messages =
        [
            new(ChatRole.System, SystemPrompt),
            new(ChatRole.User,
                $"The run stopped at a tool boundary because this condition holds: {request.TriggerId}.\n\n" +
                $"{request.Ledger}\n\nIs this run going anywhere?"),
        ];

        ChatOptions options = new()
        {
            Temperature = 0f,

            // Not 256, which is what a forty-token schema invites. Reasoning tokens count against
            // the output budget, so a supervisor that thinks for several hundred tokens and then
            // emits the verdict is truncated mid-schema - and the truncation presents as a schema
            // violation, which reads as a model-quality problem. The worker's own cap is 4096 for
            // this reason. Lower it against measured completion counts, never against a guess.
            MaxOutputTokens = role.MaxOutputTokens ?? 1024,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(
                JsonDocument.Parse(VerdictSchema).RootElement.Clone(), "glasscoder_supervisor"),
        };

        // Beside the standard response format, for a server that honours the vLLM knob instead.
        // The property name comes from the role's own settings so an operator who has had to
        // rename it once does not have to rename it twice.
        (options.AdditionalProperties ??= [])[role.ConstrainedDecoding.GuidedJsonSchemaPropertyName] =
            JsonDocument.Parse(VerdictSchema).RootElement.Clone();

        ChatResponse response = await _clients.GetClient(ModelRoles.Supervisor)
            .GetResponseAsync(messages, options, cancellationToken)
            .ConfigureAwait(false);

        return Parse(response, request);
    }

    /// <summary>
    /// Reads the answer, or reports that there was not one. A violation releases the worker without
    /// injection rather than being retried: the barrier's budget is the run's, and a second attempt
    /// spends it on a guess about why the first was malformed.
    /// </summary>
    private SupervisorVerdict? Parse(ChatResponse response, SupervisorRequest request)
    {
        string? text = response.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            _logger.LogWarning(
                "The supervisor returned nothing for {Trigger} at step {Step} of run {RunId}",
                request.TriggerId, request.Step, request.RunId);
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;

            if (!root.TryGetProperty("verdict", out JsonElement verdict) ||
                verdict.GetString() is not { Length: > 0 } word)
            {
                return NotASchema(text, request);
            }

            SupervisorVerdictKind kind = word.ToUpperInvariant() switch
            {
                "REDIRECT" => SupervisorVerdictKind.Redirect,
                "ENRICH_CONTEXT" => SupervisorVerdictKind.EnrichContext,
                "CONTINUE" => SupervisorVerdictKind.Continue,
                _ => (SupervisorVerdictKind)(-1),
            };

            if ((int)kind < 0)
            {
                return NotASchema(text, request);
            }

            // Nothing to say is a legitimate answer and the common one. It costs a call and no
            // context, and the outcome record still says the condition was judged - which is what
            // makes a quiet supervisor distinguishable from a broken one.
            if (kind == SupervisorVerdictKind.Continue)
            {
                return new SupervisorVerdict(kind, Reason(root), Forbid(root)) { Model = response.ModelId };
            }

            return new SupervisorVerdict(kind, Reason(root), Forbid(root)) { Model = response.ModelId };
        }
        catch (JsonException)
        {
            return NotASchema(text, request);
        }
    }

    private SupervisorVerdict? NotASchema(string text, SupervisorRequest request)
    {
        _logger.LogWarning(
            "The supervisor answered outside its schema for {Trigger} at step {Step} of run {RunId}: {Text}",
            request.TriggerId, request.Step, request.RunId, text.Length > 200 ? text[..200] : text);
        return null;
    }

    private static string Reason(JsonElement root) =>
        root.TryGetProperty("reason", out JsonElement reason) && reason.GetString() is { Length: > 0 } text
            ? text
            : "No reason was given.";

    private static IReadOnlyList<string>? Forbid(JsonElement root)
    {
        if (!root.TryGetProperty("forbid", out JsonElement forbid) || forbid.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        List<string> items = [];
        foreach (JsonElement element in forbid.EnumerateArray())
        {
            if (element.GetString() is { Length: > 0 } item)
            {
                items.Add(item);
            }
        }

        return items.Count == 0 ? null : items;
    }
}
