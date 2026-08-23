using System.ClientModel;
using System.Collections.Concurrent;
using Anthropic;
using GlassCoder.Models.Configuration;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;

namespace GlassCoder.Models;

/// <summary>
/// Builds one OpenAI-compatible <see cref="IChatClient"/> pipeline per served role
/// (CLAUDE.md §6, workplan task 4).
/// <para>
/// The pipeline is, from outermost to innermost: role defaults → constrained decoding →
/// OpenTelemetry → the transport client. Tracing sits innermost on purpose, so a span records
/// the request as it actually goes over the wire rather than as the caller wrote it.
/// </para>
/// <para>
/// Deliberately absent: <c>UseFunctionInvocation()</c>. The controller loop is the agent
/// (CLAUDE.md §3.1); a framework auto-invoker would take the loop away from us and with it
/// the ability to interrupt, budget and log every step.
/// </para>
/// </summary>
public sealed class ChatClientFactory : IChatClientFactory, IDisposable
{
    private readonly ModelsOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ConcurrentDictionary<string, IChatClient> _clients =
        new(StringComparer.OrdinalIgnoreCase);

    private bool _disposed;

    /// <summary>Creates the factory from bound configuration.</summary>
    public ChatClientFactory(IOptions<ModelsOptions> options, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options.Value;
        _loggerFactory = loggerFactory ?? Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance;
        Roles = [.. _options.Roles.Keys];
        DefaultRole = string.IsNullOrWhiteSpace(_options.DefaultRole) ? ModelRoles.Worker : _options.DefaultRole;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Roles { get; }

    /// <inheritdoc />
    public string DefaultRole { get; }

    /// <inheritdoc />
    public bool ContainsRole(string role) => _options.Roles.ContainsKey(role);

    /// <inheritdoc />
    public IChatClient GetClient(string? role = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string resolved = Resolve(role);
        return _clients.GetOrAdd(resolved, BuildClient);
    }

    /// <inheritdoc />
    public ModelRoleOptions GetRoleOptions(string? role = null) => _options.Roles[Resolve(role)];

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (IChatClient client in _clients.Values)
        {
            client.Dispose();
        }

        _clients.Clear();
    }

    private string Resolve(string? role)
    {
        string resolved = string.IsNullOrWhiteSpace(role) ? DefaultRole : role;
        if (!_options.Roles.ContainsKey(resolved))
        {
            throw new ArgumentException(
                $"Model role '{resolved}' is not configured. Configured roles: {string.Join(", ", Roles)}.",
                nameof(role));
        }

        return resolved;
    }

    private IChatClient BuildClient(string role)
    {
        ModelRoleOptions settings = _options.Roles[role];

        return settings.Transport == ModelTransport.Anthropic
            ? BuildAnthropicClient(settings)
            : BuildOpenAiClient(role, settings);
    }

    private IChatClient BuildOpenAiClient(string role, ModelRoleOptions settings)
    {
        OpenAIClientOptions clientOptions = new()
        {
            Endpoint = new Uri(settings.Endpoint),
            NetworkTimeout = TimeSpan.FromSeconds(settings.TimeoutSeconds),
            UserAgentApplicationId = "GlassCoder",
        };

        // Local servers ignore the credential but the client requires a non-empty one.
        ApiKeyCredential credential = new(settings.ResolveApiKey() ?? "local-no-auth");

        IChatClient transport = new OpenAIClient(credential, clientOptions)
            .GetChatClient(settings.ModelAlias)
            .AsIChatClient();

        ILogger constrainedDecodingLogger = _loggerFactory.CreateLogger(
            $"{typeof(ConstrainedDecodingChatClient).FullName}.{role}");

        // First stage added is the outermost, so this reads in call order: fill in role
        // defaults, constrain the decoding, say the reasoning level, then trace whatever came out
        // of that. The last two
        // are innermost - nearest the transport - because they work on the raw request and the
        // raw response: one carries the request properties the stages above decided on into
        // the body the OpenAI client would otherwise drop them from, the other reads the
        // model's thinking back out of the completion under whichever name the server gave it.
        // The strict-schema key is the one property the client reads itself, so it stays out of
        // the body.
        return transport
            .AsBuilder()
            .ConfigureOptions(options => ApplyRoleDefaults(options, settings))
            .Use(inner => new ConstrainedDecodingChatClient(inner, settings, constrainedDecodingLogger))
            .Use(inner => new ReasoningChatClient(inner, settings))
            .UseOpenTelemetry(
                _loggerFactory,
                _options.TelemetrySourceName,
                client => client.EnableSensitiveData = _options.EnableSensitiveTelemetryData)
            .Use(inner => new ReasoningContentChatClient(inner))
            .Use(inner => new RequestPropertiesChatClient(
                inner, [settings.ConstrainedDecoding.StrictToolSchemasPropertyName]))
            .Build();
    }

    /// <summary>
    /// Builds the pipeline for a role whose endpoint speaks Anthropic's <c>/v1/messages</c>
    /// (workplan task 37) - the second opinion's transport, typically.
    /// <para>
    /// Deliberately absent: the constrained-decoding stage. Its guided-decoding properties are
    /// a local-server contract that this wire format does not carry, and the critic that rides
    /// this transport returns JSON by prompt with a text-heuristic fallback.
    /// </para>
    /// </summary>
    private IChatClient BuildAnthropicClient(ModelRoleOptions settings)
    {
        AnthropicClient anthropic = new()
        {
            // Gateways that speak this wire format may not check the credential, but the
            // client requires one - same convention as the OpenAI transport.
            ApiKey = settings.ResolveApiKey() ?? "local-no-auth",
            BaseUrl = settings.Endpoint,
            Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds),
        };

        IChatClient transport = anthropic.AsIChatClient(
            settings.ModelAlias,
            settings.MaxOutputTokens ?? DefaultAnthropicMaxOutputTokens);

        return transport
            .AsBuilder()
            .ConfigureOptions(options => ApplyAnthropicRoleDefaults(options, settings))
            .UseOpenTelemetry(
                _loggerFactory,
                _options.TelemetrySourceName,
                client => client.EnableSensitiveData = _options.EnableSensitiveTelemetryData)
            .Build();
    }

    /// <summary>
    /// A ceiling the wire format requires: <c>max_tokens</c> is mandatory on every request.
    /// Generous for a critique verdict, which is a sentence or two of JSON.
    /// </summary>
    private const int DefaultAnthropicMaxOutputTokens = 4096;

    /// <summary>
    /// Fills in sampling settings the caller left unspecified. Caller-supplied values always
    /// win: an ablation arm that pins a temperature must not be silently overridden.
    /// </summary>
    private static void ApplyRoleDefaults(ChatOptions options, ModelRoleOptions settings)
    {
        options.ModelId ??= settings.ModelAlias;
        options.MaxOutputTokens ??= settings.MaxOutputTokens;
        options.Temperature ??= settings.Temperature;
        options.TopP ??= settings.TopP;
        options.Seed ??= settings.Seed;
    }

    /// <summary>
    /// Role defaults for the Anthropic transport.
    /// <para>
    /// Sampling parameters are dropped rather than forwarded: current Anthropic models reject
    /// <c>temperature</c>, <c>top_p</c> and seeds with a 400 rather than ignoring them, so a
    /// caller's "temperature 0" - the critic panel's habit, and the right one for a local
    /// critic - would otherwise turn a working role into one that cannot answer at all.
    /// </para>
    /// </summary>
    private static void ApplyAnthropicRoleDefaults(ChatOptions options, ModelRoleOptions settings)
    {
        options.ModelId ??= settings.ModelAlias;
        options.MaxOutputTokens ??= settings.MaxOutputTokens ?? DefaultAnthropicMaxOutputTokens;
        options.Temperature = null;
        options.TopP = null;
        options.Seed = null;
    }
}
