using GlassCoder.Core.Agent;
using GlassCoder.Core.Configuration;
using GlassCoder.Core.Context;
using GlassCoder.Core.Diagnostics;
using GlassCoder.Core.Metrics;
using GlassCoder.Core.Orchestration;
using GlassCoder.Core.Provenance;
using GlassCoder.Core.Supervision;
using GlassCoder.Core.Verification;
using GlassCoder.Models.Configuration;
using GlassCoder.Models.DependencyInjection;
using GlassCoder.Tools.DependencyInjection;
using GlassCoder.Tools.Retrieval;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Core;

namespace GlassCoder.Core.DependencyInjection;

/// <summary>
/// The shared service bootstrap (CLAUDE.md §4, workplan task 3). The WPF app and the console
/// host register exactly the same services through this one entry point - anything else and
/// the two front ends would slowly diverge into different agents.
/// </summary>
public static class GlassCoderServiceCollectionExtensions
{
    /// <summary>Registers models, tools, the controller loop, logging and telemetry.</summary>
    public static IServiceCollection AddGlassCoder(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddGlassCoderModels(configuration);
        services.AddGlassCoderTools(configuration);

        // The retrieval corpus is harness-owned output, so it anchors where logs and metrics do
        // rather than wherever the process was launched (workplan task 56). Resolved here
        // because AppPaths lives in Core and Tools cannot see it - the dependency runs the other
        // way. A Tools-only host degrades to a working-directory path rather than failing.
        services.PostConfigure<RetrievalOptions>(options =>
            options.CacheDirectory = AppPaths.ResolveDataDirectory(
                string.IsNullOrWhiteSpace(options.CacheDirectory)
                    ? RetrievalOptions.DefaultCacheDirectory
                    : options.CacheDirectory));

        services.AddOptions<AgentOptions>()
            .Bind(configuration.GetSection(AgentOptions.SectionName))
            .ValidateOnStart();

        services.AddOptions<ContextOptions>()
            .Bind(configuration.GetSection(ContextOptions.SectionName));

        services.AddOptions<SupervisionOptions>()
            .Bind(configuration.GetSection(SupervisionOptions.SectionName));

        // A supervisor with no endpoint of its own answers from the critic's (workplan task 93).
        // The job is small-input, small-output and bursty, so the cheap arrangement is a second
        // system prompt against weights already served - and defaulting this way makes the cheap
        // arrangement zero-config while moving to dedicated weights stays one line. Before the
        // Required validator runs, so a blank endpoint is filled rather than fatal.
        services.PostConfigure<ModelsOptions>(models =>
        {
            if (models.Roles.TryGetValue(GlassCoder.Models.ModelRoles.Supervisor, out ModelRoleOptions? supervisor) &&
                supervisor is not null &&
                string.IsNullOrWhiteSpace(supervisor.Endpoint) &&
                models.Roles.TryGetValue(GlassCoder.Models.ModelRoles.Critic, out ModelRoleOptions? critic) &&
                critic is not null)
            {
                supervisor.Endpoint = critic.Endpoint;
                supervisor.Transport = critic.Transport;
                supervisor.RequiresApiKey = critic.RequiresApiKey;
                supervisor.ApiKey ??= critic.ApiKey;
                supervisor.ApiKeyEnvironmentVariable ??= critic.ApiKeyEnvironmentVariable;

                if (string.IsNullOrWhiteSpace(supervisor.ModelAlias))
                {
                    supervisor.ModelAlias = critic.ModelAlias;
                }
            }
        });

        services.AddOptions<LoggingOptions>()
            .Bind(configuration.GetSection(LoggingOptions.SectionName));

        services.AddOptions<TelemetryOptions>()
            .Bind(configuration.GetSection(TelemetryOptions.SectionName));

        services.AddOptions<MetricsOptions>()
            .Bind(configuration.GetSection(MetricsOptions.SectionName));

        services.AddOptions<VerificationLadderOptions>()
            .Bind(configuration.GetSection(VerificationLadderOptions.SectionName));

        services.AddOptions<CritiqueOptions>()
            .Bind(configuration.GetSection(CritiqueOptions.SectionName));

        services.AddOptions<RunReviewOptions>()
            .Bind(configuration.GetSection(RunReviewOptions.SectionName));

        services.AddOptions<FileReviewOptions>()
            .Bind(configuration.GetSection(FileReviewOptions.SectionName));

        services.AddOptions<RetrospectiveOptions>()
            .Bind(configuration.GetSection(RetrospectiveOptions.SectionName));

        services.AddOptions<OrchestrationOptions>()
            .Bind(configuration.GetSection(OrchestrationOptions.SectionName));

        services.AddOptions<ProvenanceOptions>()
            .Bind(configuration.GetSection(ProvenanceOptions.SectionName));

        services.TryAddSingleton(TimeProvider.System);
        // Defaults for a host that builds its own configuration rather than going through
        // GlassCoderHost - the settings dialog needs a store either way.
        services.TryAddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.TryAddSingleton<IUserSettingsStore>(provider =>
            new UserSettingsStore(provider.GetRequiredService<ISecretProtector>()));
        services.TryAddSingleton<IProjectSettingsStore, ProjectSettingsStore>();
        services.TryAddSingleton<ISettingsTransfer, SettingsTransfer>();
        // The bus wraps the durable logger so the UI can watch a run live without re-parsing
        // what was just written (workplan task 26).
        services.TryAddSingleton<StepLogger>();
        services.TryAddSingleton<TranscriptBus>(provider => new TranscriptBus(provider.GetRequiredService<StepLogger>()));
        services.TryAddSingleton<IStepLogger>(provider => provider.GetRequiredService<TranscriptBus>());
        services.TryAddSingleton<ITranscriptBus>(provider => provider.GetRequiredService<TranscriptBus>());
        services.TryAddSingleton<ITokenEstimator, HeuristicTokenEstimator>();
        services.TryAddSingleton<IConversationCompactor, DigestCompactor>();
        services.TryAddSingleton<IContextAssembler, ContextAssembler>();
        services.TryAddSingleton<IMetricsRecorder, JsonlMetricsRecorder>();
        services.TryAddSingleton<IVerificationLadder, VerificationLadder>();
        services.TryAddSingleton<ICriticPanel, CriticPanel>();
        services.TryAddSingleton<IRunReviewer, RunReviewer>();
        services.TryAddSingleton<IFileReviewer, ClaudeCodeFileReviewer>();
        services.TryAddSingleton<IReviewActionWriter, ReviewActionWriter>();
        services.TryAddSingleton<IRetrospectiveReviewer, ClaudeCodeRetrospectiveReviewer>();
        services.TryAddSingleton<IRetrospectiveWriter, RetrospectiveWriter>();
        services.TryAddSingleton<IProvenanceStamper, ProvenanceStamper>();
        services.TryAddSingleton<ISupervisor, ModelSupervisor>();

        // Shared, so the shell can show the pause the loop is holding (workplan task 95).
        services.TryAddSingleton<SupervisionPresence>();
        services.TryAddSingleton<Func<IAgentLoop>>(provider => provider.GetRequiredService<IAgentLoop>);
        services.TryAddSingleton<IOrchestrator, Orchestrator>();
        services.TryAddTransient<IAgentLoop, AgentLoop>();

        services.AddGlassCoderTelemetry(configuration);

        return services;
    }

    /// <summary>
    /// Replaces the logging providers with the Serilog pipeline from
    /// <see cref="SerilogBootstrap"/>: JSONL for machines, text for people (CLAUDE.md §9).
    /// </summary>
    public static IServiceCollection AddGlassCoderLogging(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        LoggingOptions options = configuration.GetSection(LoggingOptions.SectionName).Get<LoggingOptions>()
            ?? new LoggingOptions();
        Logger logger = SerilogBootstrap.CreateLogger(options);

        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddSerilog(logger, dispose: true);
        });

        return services;
    }

    /// <summary>
    /// Subscribes a tracer provider to the harness source and the model-client source, so every
    /// model call is traced without a call site having to remember to do it (CLAUDE.md §9).
    /// </summary>
    public static IServiceCollection AddGlassCoderTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        TelemetryOptions telemetry = configuration.GetSection(TelemetryOptions.SectionName).Get<TelemetryOptions>()
            ?? new TelemetryOptions();
        if (!telemetry.Enabled)
        {
            return services;
        }

        ModelsOptions models = configuration.GetSection(ModelsOptions.SectionName).Get<ModelsOptions>()
            ?? new ModelsOptions();

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(telemetry.ServiceName))
            .WithTracing(tracing =>
            {
                tracing.AddSource(GlassCoderActivity.SourceName);
                tracing.AddSource(models.TelemetrySourceName);
                foreach (string source in telemetry.AdditionalSources)
                {
                    tracing.AddSource(source);
                }

                if (telemetry.ConsoleExporter)
                {
                    tracing.AddConsoleExporter();
                }

                if (!string.IsNullOrWhiteSpace(telemetry.OtlpEndpoint))
                {
                    tracing.AddOtlpExporter(exporter => exporter.Endpoint = new Uri(telemetry.OtlpEndpoint));
                }
            });

        return services;
    }
}
