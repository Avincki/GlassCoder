using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GlassCoder.Core.Diagnostics;
using GlassCoder.Tools.Changes;
using GlassCoder.Tools.Guardrails;
using GlassCoder.Tools.Processes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GlassCoder.Core.Verification;

/// <summary>
/// The look back at a finished run (workplan task 67).
/// <para>
/// The expensive, on-demand sibling of <see cref="IRunReviewer"/>. That one is the cheap local
/// second opinion that advises a retry; this reads the code, the process and the harness, and
/// advises GlassCoder's own backlog. Neither replaces the other and neither runs the other.
/// </para>
/// </summary>
public interface IRetrospectiveReviewer
{
    /// <summary>Whether the feature is switched on. Configuration only - no subprocess.</summary>
    bool Enabled { get; }

    /// <summary>Whether the CLI can be reached, probed once and remembered.</summary>
    Task<ReviewerAvailability> ProbeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs the three stages in order. Failures come back inside the
    /// <see cref="Retrospective"/>, never as exceptions.
    /// </summary>
    /// <param name="request">Which run to look back at.</param>
    /// <param name="progress">Where to send the work as it happens. Null runs it silently.</param>
    /// <param name="cancellationToken">Cancels the stage in flight; finished stages are kept.</param>
    Task<Retrospective> ReviewAsync(
        RetrospectiveRequest request,
        IProgress<RetrospectiveActivity>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Reads a retrospective already on disk for this run, if there is one.</summary>
    /// <param name="runId">The run to look for.</param>
    Retrospective? Load(string runId);

    /// <summary>
    /// Reads one retrospective's own folder, whichever run it turns out to have judged.
    /// <para>
    /// <see cref="Load"/>'s sibling, and the one that answers "show me <em>this</em> one". Load is
    /// given a run and finds its newest folder, so it can never reach the older ones sitting
    /// beside it - and every retrospective after the first of a run is one of those. Null when the
    /// directory holds no retrospective, so recognising one is answered by reading it rather than
    /// by a second rule kept in step with this one.
    /// </para>
    /// </summary>
    /// <param name="directory">The folder to read, absolute.</param>
    SavedRetrospective? LoadFrom(string directory);
}

/// <summary>
/// <see cref="IRetrospectiveReviewer"/> over headless Claude Code, three staged sessions deep.
/// <para>
/// Three sessions rather than one, because the three questions have three subjects in three
/// places: the produced code is in the workspace, the process is in the transcript, and the
/// harness is a different repository altogether. One session pointed at any of them could not
/// honestly answer about the other two.
/// </para>
/// <para>
/// They are staged rather than parallel for the reason the second question is worth asking at
/// all: "how did the run go, given what it produced" needs what it produced to have been judged
/// first. Stage 2 is handed stage 1's report, and stage 3 is handed both.
/// </para>
/// </summary>
public sealed class ClaudeCodeRetrospectiveReviewer : IRetrospectiveReviewer
{
    /// <summary>The shape stages 1 and 2 answer in: prose, and nothing to tick.</summary>
    private const string ReportSchema =
        """{"type":"object","additionalProperties":false,"required":["report"],"properties":{"report":{"type":"string","description":"The review, as Markdown."}}}""";


    /// <summary>
    /// The shape stage 3 answers in. The item shape is task 43's, deliberately: a recommendation
    /// and a review action are the same thing seen from two distances, and one shape means one
    /// renderer, one parser and one row template.
    /// </summary>
    private const string RecommendationSchema =
        """{"type":"object","additionalProperties":false,"required":["report","recommendations"],"properties":{"report":{"type":"string","description":"What the harness should learn, as Markdown."},"recommendations":{"type":"array","description":"Improvements to GlassCoder and its tools, most important first.","items":{"type":"object","additionalProperties":false,"required":["id","title","detail","priority"],"properties":{"id":{"type":"string","description":"Short kebab-case slug."},"title":{"type":"string","description":"What to do, in a few words."},"detail":{"type":"string","description":"Why, where, and how it would be verified."},"priority":{"enum":["High","Medium","Low","Optional"]}}}}}}""";


    /// <summary>
    /// How far into a stage report the front matter can possibly reach. Bounds the scan that
    /// reads a stage's header, so listing the folder never reads a report body. Comfortably above
    /// the block's own length, because the cost of the slack is a few lines that are not there and
    /// the cost of being one short is a field that silently stops being read.
    /// </summary>
    private const int FrontMatterLines = 24;

    /// <summary>
    /// Shortest thing that can be a stage's review. Below this a report is a placeholder standing
    /// in for one, and the stage is failed rather than passed on as evidence - see
    /// <see cref="IsAReview"/>.
    /// </summary>
    private const int MinimumReviewCharacters = 400;

    private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The three stages, in the order they run, read and persist.</summary>
    private static readonly RetrospectiveStageKind[] Kinds =
    [
        RetrospectiveStageKind.Code,
        RetrospectiveStageKind.Process,
        RetrospectiveStageKind.Harness,
    ];

    private readonly ClaudeCliSession _cli;
    private readonly IPathGuard _guard;
    private readonly IChangeLog _changes;
    private readonly ITranscriptBus? _transcript;
    private readonly IStepLogger? _steps;
    private readonly RetrospectiveOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<ClaudeCodeRetrospectiveReviewer> _logger;

    /// <summary>Creates the reviewer.</summary>
    public ClaudeCodeRetrospectiveReviewer(
        IProcessRunner processes,
        IPathGuard guard,
        IChangeLog changes,
        IOptions<RetrospectiveOptions> options,
        ILogger<ClaudeCodeRetrospectiveReviewer>? logger = null,
        ITranscriptBus? transcript = null,
        IStepLogger? steps = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        _guard = guard;
        _changes = changes;
        _transcript = transcript;
        _steps = steps;
        _options = options.Value;
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ClaudeCodeRetrospectiveReviewer>.Instance;
        _cli = new ClaudeCliSession(
            processes,
            new ClaudeCliProfile(
                _options.CliPath,
                _options.Model,
                _options.PermissionMode,
                [.. _options.EffectiveAllowedTools],
                _options.Bare,
                _options.ApiKeyEnvironmentVariable),
            _logger);
    }

    /// <inheritdoc />
    public bool Enabled => _options.Enabled;

    /// <inheritdoc />
    public Task<ReviewerAvailability> ProbeAsync(CancellationToken cancellationToken = default) =>
        _options.Enabled
            ? _cli.ProbeAsync(cancellationToken)
            : Task.FromResult(ReviewerAvailability.Unavailable("The retrospective is switched off in settings."));

    /// <inheritdoc />
    public async Task<Retrospective> ReviewAsync(
        RetrospectiveRequest request,
        IProgress<RetrospectiveActivity>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        DateTimeOffset takenAt = _time.GetUtcNow();

        if (!_options.Enabled)
        {
            return Retrospective.NotTaken(request.RunId, "The retrospective is switched off in settings.", takenAt);
        }

        ReviewerAvailability availability = await ProbeAsync(cancellationToken).ConfigureAwait(false);
        if (!availability.IsAvailable)
        {
            return Retrospective.NotTaken(
                request.RunId, availability.Reason ?? "The reviewer is not available.", takenAt);
        }

        // Read off the steps once, here, so every stage directive and every stage file says the
        // same thing about which models produced the run. Done before the first stage rather than
        // per stage: the answer cannot change while the review is running, and a stage that
        // disagreed with its sibling about what it reviewed would be worse than one that is silent.
        request = request with
        {
            Models = RetrospectiveTranscript.ModelsInUse(_transcript?.Steps ?? [], request.RunId),
        };

        string directory = Directory(takenAt);
        List<RetrospectiveStage> stages = [];
        IReadOnlyList<ReviewAction> recommendations = [];
        string? unexpected = null;

        // Written before the first stage runs, because it is stage 2's material and it is
        // useful to a person on its own even if every stage after this fails.
        string transcript = WriteTranscript(directory, request);

        try
        {
            RetrospectiveStage code = await RunStageAsync(
                RetrospectiveStageKind.Code,
                CodeDirective(request),
                CodeSystemPrompt,
                ReportSchema,
                _guard.RepoRoot,
                [],
                progress,
                cancellationToken).ConfigureAwait(false);
            stages.Add(Announce(progress, Persist(directory, request, code)));

            RetrospectiveStage process = await RunStageAsync(
                RetrospectiveStageKind.Process,
                ProcessDirective(request, code, transcript),
                ProcessSystemPrompt,
                ReportSchema,
                _guard.RepoRoot,
                [],
                progress,
                cancellationToken).ConfigureAwait(false);
            stages.Add(Announce(progress, Persist(directory, request, process)));

            // The only stage that reads outside the workspace, and only if it was told where
            // GlassCoder's own source is. Without that it still runs, on the two reports alone,
            // and its report says so rather than pretending it read the code.
            string[] roots = string.IsNullOrWhiteSpace(_options.HarnessRepoPath)
                ? []
                : [_options.HarnessRepoPath];

            RetrospectiveStage harness = await RunStageAsync(
                RetrospectiveStageKind.Harness,
                HarnessDirective(request, code, process, roots.Length > 0),
                HarnessSystemPrompt,
                RecommendationSchema,
                _guard.RepoRoot,
                roots,
                progress,
                cancellationToken).ConfigureAwait(false);

            (harness, recommendations) = ReadRecommendations(harness);

            // Persisted as the ranked list rather than the raw one, so what a restart reads back
            // is what this session showed - a proposal dropped here for having no title must not
            // reappear tomorrow.
            stages.Add(Announce(
                progress, Persist(directory, request, harness with { Recommendations = recommendations })));
        }
        catch (OperationCanceledException)
        {
            // Everything finished before the cancellation is kept. A retrospective stopped after
            // two stages is two stages of answer, not nothing.
            _logger.LogInformation("The retrospective was cancelled after {Count} stage(s)", stages.Count);
        }
        catch (Exception ex)
        {
            // The interface promises failures come back inside the result. This is reached from a
            // button on a surface, and an exception crossing that boundary takes the application
            // with it (CLAUDE.md §7). Whatever finished is still returned.
            _logger.LogError(ex, "The retrospective failed after {Count} stage(s)", stages.Count);
            unexpected = $"The retrospective stopped unexpectedly: {ClaudeCliSession.Scrub(ex.Message)}";
        }

        Retrospective result = new()
        {
            RunId = request.RunId,
            Goal = request.Goal,
            TakenAt = takenAt,
            Stages = stages,
            Recommendations = recommendations,
            Directory = directory,
            Failure = unexpected ?? (stages.Count == 0 ? "No stage completed." : null),
        };

        Record(request, result);
        return result;
    }

    /// <inheritdoc />
    public Retrospective? Load(string runId)
    {
        ArgumentNullException.ThrowIfNull(runId);

        return FindDirectory(runId) is { } directory ? LoadFrom(directory)?.Result : null;
    }

    /// <inheritdoc />
    public SavedRetrospective? LoadFrom(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        List<RetrospectiveStage> stages = [];
        IReadOnlyList<ReviewAction> recommendations = [];
        StageFrontMatter? first = null;
        string? firstPath = null;

        foreach (RetrospectiveStageKind kind in Kinds)
        {
            string path = Path.Combine(directory, FileName(kind));
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                StageFrontMatter matter = ReadFrontMatter(path);

                // The marker, not the file name, is what makes this a retrospective. A folder that
                // happens to hold a `1-code.md` is somebody else's folder.
                if (!matter.IsRetrospective)
                {
                    continue;
                }

                string text = File.ReadAllText(path);
                first ??= matter;
                firstPath ??= path;

                stages.Add(new RetrospectiveStage
                {
                    Kind = kind,
                    Reviewed = true,
                    Report = StripFrontMatter(text),

                    // Read back rather than assumed. The stage was answered by whichever model was
                    // configured the day it ran, which is not necessarily the one configured now -
                    // and a report attributed to the wrong model is worse than one attributed to
                    // none. The options model stays the answer for files written before it was kept.
                    Model = matter.Model ?? _options.Model,
                    CostUsd = matter.CostUsd,
                    DurationMs = matter.DurationMs,
                    Path = path,
                });

                if (kind == RetrospectiveStageKind.Harness)
                {
                    recommendations = ReadRecommendationsFile(directory);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A report that cannot be read is a report that is not there, as far as
                // rehydration is concerned. Nothing here is worth failing a window over.
                _logger.LogWarning(ex, "Could not read {Path}", path);
            }
        }

        if (stages.Count == 0 || first is null || firstPath is null)
        {
            return null;
        }

        // Folders written before the name became a timestamp were named for the run itself, and
        // their front matter predates the `runId` field - so the name is the answer for exactly
        // the files that have no other one.
        string runId = first.RunId ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));

        return new SavedRetrospective(
            new RetrospectiveRequest(runId)
            {
                Goal = first.Goal,
                StopReason = first.StopReason,
                Steps = first.Steps,
                Models = first.RunModels,
            },
            new Retrospective
            {
                RunId = runId,
                Goal = first.Goal,
                TakenAt = first.TakenAt ?? File.GetLastWriteTimeUtc(firstPath),
                Stages = stages,
                Recommendations = recommendations,
                Directory = directory,
            });
    }

    private async Task<RetrospectiveStage> RunStageAsync(
        RetrospectiveStageKind kind,
        string directive,
        string systemPrompt,
        string schema,
        string workingDirectory,
        IReadOnlyList<string> addDirectories,
        IProgress<RetrospectiveActivity>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ClaudeCliResult answer = await _cli.RunAsync(
            new ClaudeCliRequest(directive)
            {
                WorkingDirectory = workingDirectory,
                AddDirectories = addDirectories,
                SystemPrompt = systemPrompt,
                ResponseSchema = schema,
                MaxBudgetUsd = _options.MaxBudgetUsd,
                Timeout = TimeSpan.FromSeconds(_options.TimeoutSeconds),

                // Only wired when somebody is watching. A retrospective run headlessly asks for
                // the buffered call, which is one less thing that can go wrong for no gain.
                OnEvent = progress is null
                    ? null
                    : e => progress.Report(new RetrospectiveActivity(kind, e.Kind, e.Text)),
            },
            cancellationToken).ConfigureAwait(false);

        if (!answer.Succeeded)
        {
            return RetrospectiveStage.NotReviewed(kind, answer.Failure ?? "The stage failed.") with
            {
                DurationMs = answer.DurationMs,
                Model = _options.Model,

                // Carried even though the stage produced nothing: a session cut off after four
                // minutes of paid work was recorded as costing $0 with no session to go and read,
                // which is how the first retrospective's failure became so hard to diagnose.
                SessionId = answer.SessionId,
                CostUsd = answer.CostUsd,
            };
        }

        ReportPayload? payload =
            Deserialise(answer.StructuredOutput) ?? Deserialise(ClaudeCliSession.ExtractJson(answer.Result));
        string report = payload?.Report ?? answer.Result?.Trim() ?? string.Empty;

        // A report is a review or it is not, and length alone cannot tell the difference - but a
        // placeholder can be told from a review, and that is the failure this exists for. Stage 1
        // of run 60f02f2c read the source, the tests and the whole transcript, wrote its review as
        // prose the harness never reads, and called `StructuredOutput` with
        // `{"report":"Report follows."}`. Fifteen characters, 94 seconds and $0.8298, persisted as
        // a green stage under this harness's own heading and handed verbatim to stages 2 and 3 -
        // which were told they had a code review and reasoned from a stub. The honest-failure
        // wording those two directives already carry never fired, because `Reviewed` asked only
        // whether anything came back.
        bool substantial = IsAReview(report);

        return new RetrospectiveStage
        {
            Kind = kind,
            Reviewed = substantial,
            Report = report.Length > 0 ? report : "The reviewer returned nothing.",
            Model = _options.Model,
            SessionId = answer.SessionId,
            DurationMs = answer.DurationMs,
            CostUsd = answer.CostUsd,

            // A stage that hit its spend ceiling after answering keeps its report and carries the
            // caveat, which is the whole of workplan task 68: the surface renders `Failure` beside
            // the report rather than instead of it. A stub keeps its text on the same terms - the
            // fifteen characters are the evidence that the stage went wrong, and throwing them
            // away is what made the original diagnosis a hunt through session files.
            Failure = report.Length == 0
                ? "The reviewer returned nothing."
                : substantial
                    ? answer.Caveat
                    : "The reviewer returned a placeholder rather than a report.",
            Recommendations = payload?.Recommendations ?? [],
        };
    }

    /// <summary>
    /// Whether what came back is a review rather than a pointer to one.
    /// <para>
    /// Two tests, both about shape rather than content, because content is what the stage was
    /// asked for and cannot be checked here. A review of a run's code, process or harness does not
    /// fit in a few hundred characters, and it does not arrive as a single line: every directive
    /// asks for Markdown with cited locations. <c>Report follows.</c>, <c>See above.</c> and
    /// <c>(the review is in my reply)</c> all fail both.
    /// </para>
    /// <para>
    /// Deliberately generous. The floor is not a quality bar - a short review is still a review,
    /// and this must never refuse one - it is the smallest thing that separates a report from a
    /// placeholder standing in for one.
    /// </para>
    /// </summary>
    private static bool IsAReview(string report) =>
        report.Length >= MinimumReviewCharacters && report.Contains('\n', StringComparison.Ordinal);

    /// <summary>
    /// Pulls the harness stage's proposals out and ranks them. A stage that answered in prose
    /// keeps its report and loses only the tickable list, which is the same concession task 43
    /// makes for the same version-dependent reason.
    /// </summary>
    private (RetrospectiveStage Stage, IReadOnlyList<ReviewAction> Recommendations) ReadRecommendations(
        RetrospectiveStage stage)
    {
        if (!stage.Reviewed)
        {
            return (stage, []);
        }

        List<ReviewAction> ranked =
        [
            .. stage.Recommendations
                .Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Title))
                .OrderBy(a => a.Priority)
                .Take(Math.Max(1, _options.MaxRecommendations))
        ];

        if (ranked.Count == 0)
        {
            const string nothingToTick =
                "The reviewer wrote a report but proposed nothing to tick. Its findings " +
                "are below; there is no work order to write from them.";

            // A stage that was cut off at its ceiling proposed nothing *because* it was cut off,
            // and that is the more useful half of the sentence. Both are kept rather than one
            // overwriting the other.
            return (
                stage with
                {
                    Failure = stage.Failure is { Length: > 0 } caveat
                        ? $"{caveat} {nothingToTick}"
                        : nothingToTick,
                },
                []);
        }

        return (stage, ranked);
    }

    private static string StripFrontMatter(string text)
    {
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length == 0 || lines[0].Trim() != "---")
        {
            return text;
        }

        int at = 1;
        while (at < lines.Length && lines[at].Trim() != "---")
        {
            at++;
        }

        return at >= lines.Length ? text : string.Join(Environment.NewLine, lines[(at + 1)..]).Trim();
    }

    /// <summary>The retrospectives folder itself, which holds one directory per retrospective.</summary>
    private string Root() =>
        Path.Combine(
            Path.GetFullPath(_guard.RepoRoot),
            _options.OutputDirectory.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Where one retrospective's reports go: a timestamp, matching the work order's own file
    /// naming. A run id told a reader nothing they could order or date, and a folder listing sorted
    /// by hexadecimal accident; <c>yyyyMMdd-HHmmss</c> sorts chronologically as text and says when.
    /// It also stops a second look at the same run overwriting the first.
    /// </summary>
    private string Directory(DateTimeOffset takenAt) =>
        Path.Combine(Root(), FolderName(takenAt));

    /// <summary>
    /// Local, like <c>ReviewActionFile.SuggestRetrospectiveFileName</c>, so a work order and the
    /// reports it came out of carry the same timestamp - and so both match the clock the person
    /// who took the retrospective was looking at. Through <c>TimeProvider.LocalTimeZone</c> rather
    /// than <c>ToLocalTime()</c>, because the zone is part of what a test gets to control.
    /// <para>
    /// The cost of a local name is that text order stops being instant order across a
    /// daylight-saving fall-back, and that folders written in UTC before this changed sort
    /// against local ones as if they were the offset later. <c>Load</c> reads the run id out of
    /// the front matter and only uses the name to prefer the newer of two matches, so the worst
    /// either can do is offer the wrong one of two retrospectives of the same run taken within
    /// the offset of each other.
    /// </para>
    /// </summary>
    private string FolderName(DateTimeOffset takenAt) =>
        TimeZoneInfo.ConvertTime(takenAt, _time.LocalTimeZone)
            .ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    /// <summary>
    /// The directory holding a run's most recent retrospective, or null when it has none.
    /// <para>
    /// Once the folder is a timestamp it can no longer be computed from the run id, so the run id
    /// is written into every stage's front matter and read back here. Newest first, which
    /// timestamp names give for free by sorting as text. Folders named after a run id - every
    /// retrospective taken before this changed - are matched by name, because a rehydration that
    /// works only for retrospectives taken after the change is a rehydration that quietly loses
    /// the history somebody kept.
    /// </para>
    /// </summary>
    private string? FindDirectory(string runId)
    {
        string root = Root();
        if (!System.IO.Directory.Exists(root))
        {
            return null;
        }

        string legacy = Sanitise(runId);

        foreach (string directory in System.IO.Directory.EnumerateDirectories(root)
            .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(Path.GetFileName(directory), legacy, StringComparison.OrdinalIgnoreCase) ||
                DeclaresRun(directory, runId))
            {
                return directory;
            }
        }

        return null;
    }

    /// <summary>Whether any stage in this directory says it judged <paramref name="runId"/>.</summary>
    private static bool DeclaresRun(string directory, string runId)
    {
        foreach (RetrospectiveStageKind kind in Kinds)
        {
            string path = Path.Combine(directory, FileName(kind));
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                if (string.Equals(ReadFrontMatter(path).RunId, runId, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A report that cannot be read cannot claim a run either.
                continue;
            }
        }

        return false;
    }

    /// <summary>
    /// A stage file's header, as far as it was written and can be read.
    /// <para>
    /// Every field is optional on purpose. The block has gained fields twice, and a folder written
    /// before a field existed is still a retrospective somebody kept - so what is missing reads as
    /// unknown, and never as zero.
    /// </para>
    /// </summary>
    private sealed record StageFrontMatter
    {
        /// <summary>Whether the marker line is there, which is what makes the file one of ours.</summary>
        public bool IsRetrospective { get; init; }

        /// <summary>The run the stage judged. Absent in folders named for the run itself.</summary>
        public string? RunId { get; init; }

        /// <summary>The goal that run was given, flattened to one line.</summary>
        public string? Goal { get; init; }

        /// <summary>Why that run's loop stopped.</summary>
        public string? StopReason { get; init; }

        /// <summary>How many steps it took.</summary>
        public int Steps { get; init; }

        /// <summary>Which models produced the run this stage judged.</summary>
        public IReadOnlyList<ModelInUse> RunModels { get; init; } = [];

        /// <summary>The model that answered this stage.</summary>
        public string? Model { get; init; }

        /// <summary>What the stage cost.</summary>
        public decimal CostUsd { get; init; }

        /// <summary>How long it took.</summary>
        public double DurationMs { get; init; }

        /// <summary>When the retrospective was taken, as the writer recorded it.</summary>
        public DateTimeOffset? TakenAt { get; init; }
    }

    /// <summary>
    /// Reads one stage file's front matter without reading the report under it.
    /// <para>
    /// The report can be tens of thousands of characters and this is called once per stage per
    /// folder while looking for one; the block itself is a dozen lines at the top.
    /// </para>
    /// </summary>
    private static StageFrontMatter ReadFrontMatter(string path)
    {
        Dictionary<string, string> fields = new(StringComparer.Ordinal);

        foreach (string line in File.ReadLines(path).Take(FrontMatterLines))
        {
            // The fence closes the block. Opening and closing are the same three characters, so
            // the one that ends it is the one found after at least one field.
            if (line.Trim() == "---" && fields.Count > 0)
            {
                break;
            }

            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                fields[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        return new StageFrontMatter
        {
            IsRetrospective =
                fields.TryGetValue("glasscoder", out string? marker) &&
                string.Equals(marker, "retrospective", StringComparison.Ordinal),
            RunId = Text(fields, "runId"),
            Goal = Text(fields, "goal"),
            StopReason = Text(fields, "stopReason"),
            Steps = Number<int>(fields, "steps"),
            RunModels = ParseModels(Text(fields, "runModels")),
            Model = Text(fields, "model"),
            CostUsd = Number<decimal>(fields, "costUsd"),
            DurationMs = Number<double>(fields, "durationMs"),
            TakenAt = fields.TryGetValue("takenAt", out string? taken) &&
                DateTimeOffset.TryParse(
                    taken, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out DateTimeOffset at)
                    ? at
                    : null,
        };

        static string? Text(Dictionary<string, string> fields, string key) =>
            fields.TryGetValue(key, out string? value) && value.Length > 0 ? value : null;

        // Generic math rather than three near-identical lookups: a field that is absent, empty or
        // unparseable is the same answer in all three cases, and that answer is "unknown".
        static T Number<T>(Dictionary<string, string> fields, string key)
            where T : struct, INumberBase<T> =>
            fields.TryGetValue(key, out string? value) &&
            T.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out T parsed)
                ? parsed
                : default;
    }

    /// <summary>
    /// Renders the models for one front-matter line, or null when there are none to render.
    /// <para>
    /// Deliberately not the record's own <c>ToString</c>, which separates role from model with a
    /// colon: this line is read back by splitting on the first colon, so a value that carries more
    /// of them parses into something that only looks right. Each entry is
    /// <c>role=alias|checkpoint</c>, and <c>=</c>, <c>;</c> and <c>|</c> are picked for appearing
    /// in no model id or checkpoint path anyone serves.
    /// </para>
    /// </summary>
    private static string? FormatModels(IReadOnlyList<ModelInUse> models) =>
        models.Count == 0
            ? null
            : string.Join(
                "; ",
                models.Select(m => string.IsNullOrWhiteSpace(m.Checkpoint)
                    ? $"{m.Role}={m.ModelId ?? string.Empty}"
                    : $"{m.Role}={m.ModelId ?? string.Empty}|{m.Checkpoint}"));

    /// <summary>Reads back what <see cref="FormatModels"/> wrote, skipping anything malformed.</summary>
    private static IReadOnlyList<ModelInUse> ParseModels(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return [];
        }

        List<ModelInUse> models = [];

        foreach (string entry in line.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int split = entry.IndexOf('=', StringComparison.Ordinal);
            if (split <= 0)
            {
                continue;
            }

            string role = entry[..split].Trim();
            string rest = entry[(split + 1)..].Trim();

            // The alias, then the checkpoint behind it. A line written before checkpoints were
            // recorded carries no bar, and reads as an alias with none - which is what it was.
            int bar = rest.IndexOf('|', StringComparison.Ordinal);
            string model = bar < 0 ? rest : rest[..bar].Trim();
            string checkpoint = bar < 0 ? string.Empty : rest[(bar + 1)..].Trim();

            models.Add(new ModelInUse(
                role,
                model.Length > 0 ? model : null,
                checkpoint.Length > 0 ? checkpoint : null));
        }

        return models;
    }

    private static string Sanitise(string runId)
    {
        string name = runId.Trim();
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '-');
        }

        return name.Length == 0 ? "run" : name;
    }

    /// <summary>
    /// One line, or nothing. A goal is free text the operator typed and can run to paragraphs; the
    /// front matter is a block of <c>key: value</c> lines, so a value with a newline in it would
    /// end the block early and take every field under it with it.
    /// </summary>
    private static string? Flatten(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return string.Join(' ', value.Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries));
    }

    private static string FileName(RetrospectiveStageKind kind) => kind switch
    {
        RetrospectiveStageKind.Code => "1-code.md",
        RetrospectiveStageKind.Process => "2-process.md",
        _ => "3-harness.md",
    };

    /// <summary>
    /// Hands a finished stage to whoever is watching, and returns it unchanged.
    /// <para>
    /// The three sessions take minutes each, and until this existed none of their answers were
    /// readable until all three were over - an operator watched a scrolling tool log for the best
    /// part of a quarter of an hour with nothing to read at the end of the first two thirds of it.
    /// Reported after <see cref="Persist"/> on purpose: what the surface is shown is the same
    /// stage that is on disk, so what it displays and what a restart rehydrates cannot disagree.
    /// </para>
    /// </summary>
    private static RetrospectiveStage Announce(
        IProgress<RetrospectiveActivity>? progress, RetrospectiveStage stage)
    {
        progress?.Report(new RetrospectiveActivity(
            stage.Kind,
            ClaudeCliEventKind.Note,
            stage.Reviewed ? $"{stage.Title} - done." : $"{stage.Title} - not reviewed.")
        {
            Completed = stage,
        });

        return stage;
    }

    /// <summary>
    /// Writes a finished stage beside its siblings, so a crash in stage three does not cost the
    /// two that already answered and the surface can rehydrate after a restart.
    /// </summary>
    private RetrospectiveStage Persist(string directory, RetrospectiveRequest request, RetrospectiveStage stage)
    {
        if (!stage.Reviewed)
        {
            return stage;
        }

        try
        {
            System.IO.Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, FileName(stage.Kind));

            StringBuilder text = new();
            text.AppendLine("---");
            text.AppendLine("glasscoder: retrospective");

            // The one field the folder name no longer carries. Rehydration reads it back, and a
            // person who opens the file learns which run it judged without going up a level.
            text.AppendLine(CultureInfo.InvariantCulture, $"runId: {request.RunId}");

            // What the surface's header says about the run, written down so a folder reopened
            // later can say it too. Everything above this line describes the report; these three
            // describe the run it is about, and without them a retrospective read back off disk
            // knew the run's id and nothing else about it.
            if (Flatten(request.Goal) is { } goal)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"goal: {goal}");
            }

            if (Flatten(request.StopReason) is { } stopReason)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"stopReason: {stopReason}");
            }

            text.AppendLine(CultureInfo.InvariantCulture, $"steps: {request.Steps}");

            // Which models produced the run, as against `model` below, which is the one that
            // reviewed it. Two different questions that were one word apart from being confused,
            // so the names are not.
            if (FormatModels(request.Models) is { } runModels)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"runModels: {runModels}");
            }

            text.AppendLine(CultureInfo.InvariantCulture, $"stage: {stage.Kind}");
            text.AppendLine(CultureInfo.InvariantCulture, $"model: {stage.Model}");
            text.AppendLine(CultureInfo.InvariantCulture,
                $"costUsd: {stage.CostUsd.ToString("0.0000", CultureInfo.InvariantCulture)}");
            text.AppendLine(CultureInfo.InvariantCulture,
                $"durationMs: {stage.DurationMs.ToString("F0", CultureInfo.InvariantCulture)}");
            text.AppendLine(CultureInfo.InvariantCulture,
                $"takenAt: {_time.GetUtcNow().UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}");
            text.AppendLine("---");
            text.AppendLine();
            text.AppendLine(CultureInfo.InvariantCulture, $"# {stage.Title}");
            text.AppendLine();
            text.AppendLine(stage.Report.TrimEnd());

            File.WriteAllText(path, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            if (stage.Kind == RetrospectiveStageKind.Harness && stage.Recommendations.Count > 0)
            {
                // The proposals as data as well as prose, so a rehydrated window can offer the
                // same tickboxes rather than a report with nothing to do about it.
                File.WriteAllText(
                    Path.Combine(directory, "recommendations.json"),
                    JsonSerializer.Serialize(stage.Recommendations, PayloadOptions));
            }

            return stage with { Path = path };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write the {Stage} report", stage.Kind);
            return stage;
        }
    }

    private IReadOnlyList<ReviewAction> ReadRecommendationsFile(string directory)
    {
        string path = Path.Combine(directory, "recommendations.json");
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<ReviewAction>>(File.ReadAllText(path), PayloadOptions) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read the recorded recommendations");
            return [];
        }
    }

    private string WriteTranscript(string directory, RetrospectiveRequest request)
    {
        string digest = RetrospectiveTranscript.Render(
            _transcript?.Steps ?? [], request, _options.MaxTranscriptCharacters, _transcript?.Runs);

        try
        {
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(
                Path.Combine(directory, "transcript.md"),
                digest,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The digest goes into the directive either way; the file is a convenience for a
            // person reading afterwards, not the mechanism.
            _logger.LogWarning(ex, "Could not write the transcript digest");
        }

        return digest;
    }

    /// <summary>
    /// The session's own footprint, as the code stage is told about it: which files its runs
    /// touched, and the diffs, capped. Reviewing the whole workspace instead would spend the budget
    /// on scaffold nobody wrote.
    /// <para>
    /// Every run of the session, not only the one the retrospective was taken on, and for the same
    /// reason the digest carries them all: an operator who ran three times produced one body of
    /// code, and a run that repaired what an earlier one wrote leaves the earlier file untouched in
    /// the last run's footprint. Scoped to the runs this session actually saw rather than to
    /// everything the change log holds, because that log outlives the session.
    /// </para>
    /// </summary>
    private string DescribeChanges(string runId)
    {
        HashSet<string> session = [.. (_transcript?.Steps ?? []).Select(s => s.RunId), runId];

        List<CodeChange> mine =
        [
            .. _changes.All()
                .Where(c => session.Contains(c.RunId))
                .Where(c => c.Status is ChangeStatus.Applied or ChangeStatus.Proposed)
        ];

        if (mine.Count == 0)
        {
            return "_This session recorded no file changes._";
        }

        StringBuilder text = new();
        foreach (string path in mine.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- `{path}`");
        }

        text.AppendLine();
        text.AppendLine("The diffs, most recent last:");
        text.AppendLine();

        int budget = _options.MaxChangeCharacters;
        int shown = 0;
        foreach (CodeChange change in mine)
        {
            string diff = string.Join(
                Environment.NewLine,
                change.Diff().Select(line => $"{Marker(line)}{line.Text}"));

            if (diff.Length > budget)
            {
                break;
            }

            budget -= diff.Length;
            shown++;
            text.AppendLine(CultureInfo.InvariantCulture, $"#### {change.Path} ({change.Tool}, {change.Status})");
            text.AppendLine("```diff");
            text.AppendLine(diff);
            text.AppendLine("```");
            text.AppendLine();
        }

        if (shown < mine.Count)
        {
            // Said, not silently dropped: a reviewer that thinks it saw everything will judge
            // the run's completeness on a fraction of it.
            text.AppendLine(CultureInfo.InvariantCulture,
                $"_{mine.Count - shown} further change(s) are not shown here; open the files to read them._");
        }

        return text.ToString();
    }

    private static string Marker(DiffLine line) => line.Kind switch
    {
        DiffKind.Added => "+",
        DiffKind.Removed => "-",
        _ => " ",
    };

    private const string CodeSystemPrompt =
        "You are reviewing code an autonomous coding agent just wrote, for the engineer who owns " +
        "the agent. You have read-only tools. Read the files before judging them, and read enough " +
        "around them - callers, tests, project files - to judge them in context. Prefer one " +
        "specific finding with a line number over three general observations. Say plainly where " +
        "the code is sound; inventing work here is worse than finding nothing.";

    /// <summary>
    /// Stage 2 diagnoses and does not prescribe (workplan task 75).
    /// <para>
    /// It has the transcript and the code review; it does not have <c>WORKPLAN.md</c> or
    /// <c>HISTORY.md</c>, and no <c>--add-dir</c> on the harness. Asked for recommendations
    /// anyway, the 2026-08-08 stage 2 produced five, of which three were already shipped - the
    /// 0-test label, the <c>edit_file</c> diagnostics from task 45, and task 65's runtime launch -
    /// and its diagnosis of the <c>edit_file</c> cause contradicted what HISTORY records for the
    /// identical incident. Stage 3 caught all three, because it had the files.
    /// </para>
    /// <para>
    /// So recommending happens once, in the stage that can check whether the thing is already
    /// built. What stage 2 is uniquely able to see - where steps went without progress, and
    /// whether the verification it got was the verification it needed - is what it is now asked
    /// for and nothing else.
    /// </para>
    /// </summary>
    private const string ProcessSystemPrompt =
        "You are reviewing how an autonomous coding agent worked, not only what it produced. Your " +
        "reader is the engineer who builds the agent, and what they need is where effort went " +
        "that did not have to. You have read-only tools and the run's own transcript digest. " +
        "Ground every claim in a step number. Do not repeat the code review you have been given - " +
        "use it, by connecting what the run did to what the code turned out to be. " +
        "Diagnose; do not prescribe. You cannot see the harness's source, its workplan or its " +
        "history, so you cannot tell a missing capability from one that shipped last week - a " +
        "later stage has those files and does the recommending. Describe what happened and what " +
        "the agent was missing at that moment, and stop there.";

    private const string HarnessSystemPrompt =
        "You are advising on GlassCoder itself - the harness that ran this agent - not on the code " +
        "it produced. Your reader maintains that harness. You have read-only tools. Recommend " +
        "changes to the harness, its tools, its prompts, its verification or its interface, each " +
        "one small enough to accept on its own. Read WORKPLAN.md and HISTORY.md before proposing " +
        "anything, so you neither re-propose what is done nor re-propose what is already planned.";

    /// <summary>
    /// Names the models the run was produced by, for a directive to open with.
    /// <para>
    /// Worth its own paragraph rather than a field in a table, because of what it is for. This
    /// harness frames capability as model x harness x context, and a review that cannot see the
    /// first term spends its recommendations on the other two - which is how "the agent kept
    /// re-reading the same file" becomes a proposal to change the tool rather than an observation
    /// about the model that was behind the alias that day.
    /// </para>
    /// </summary>
    private static string DescribeModels(RetrospectiveRequest request) =>
        request.Models.Count == 0
            ? "Nothing recorded which model answered during this run, so treat any conclusion " +
              "about the model itself as unfounded."
            : $"The run was produced by {string.Join(", ", request.Models)}. That is one of the " +
              "three things capability depends on here - model, harness, context - so before " +
              "attributing anything to the harness or the prompt, ask whether the model explains " +
              "it, and say which you mean.";

    private string CodeDirective(RetrospectiveRequest request)
    {
        string extra = string.IsNullOrWhiteSpace(request.Instructions)
            ? string.Empty
            : $"\n\nThe engineer asked specifically about this:\n{request.Instructions}\n";

        return $"""
            Review the code this session produced in this workspace. It may have taken more than
            one run to get here; the diffs below are every run's, and run `{request.RunId}` - the
            last of them, and the one this review is named for - is where it ended up.

            {DescribeModels(request)}

            The goal that last run was given:

            ```
            {request.Goal ?? "(not recorded)"}
            ```

            The files the session changed, and the diffs:

            {DescribeChanges(request.RunId)}
            {extra}
            Open those files and read them as they now stand, plus enough around them to judge
            them: their callers, the types they use, the project files that build them, and the
            tests that claim to cover them.

            `report` is the review, as Markdown, along the usual code-quality lines: correctness,
            error handling, misuse of the APIs it calls, threading, naming and structure, and
            anything the code claims but does not do. Cite locations as `path:line`.

            Two questions matter more here than in an ordinary review, because an agent wrote this.
            Do the tests actually exercise the product, or do they assert over literals and never
            call it? And is the result complete against the goal above, or does it merely compile
            and pass?

            Do not change anything. Report; do not fix.
            """;
    }

    private static string ProcessDirective(RetrospectiveRequest request, RetrospectiveStage code, string transcript)
    {
        string codeReport = code.Reviewed
            ? code.Report
            : $"(The code review did not complete: {code.Failure})";

        return $"""
            Review how this session went - the process, not the product.

            {DescribeModels(request)}

            The retrospective was taken on run `{request.RunId}`, which stopped as
            `{request.StopReason ?? "unknown"}` after {request.Steps} steps and
            {request.TotalTokens:N0} tokens. That run names this report, but it may not be the whole
            of the work: the session below holds every run the operator started before it as well,
            and a session that took three runs to get somewhere is a fact about the process rather
            than an accident. Read all of them.

            ## The code review of what it produced

            {codeReport}

            ## The session, run by run

            {transcript}

            ## What to answer

            `report` is your review of the session, as Markdown. Ground every claim in a step
            number, and where the session held more than one run, say which run the step is in.
            Cover, at least:

            - Where steps were spent without progress - repeated edits, thrash, retried failures,
              refusal loops - and what the agent was missing at that moment.
            - Whether the verification it got was the verification it needed: did a green result
              mean what the agent took it to mean, and did a failure tell it enough to recover?
            - Where the defects in the code review above first became possible, and whether
              anything in the session could have caught them.
            - Where one run repeated, undid or repaired what an earlier one did, and what the
              operator had to supply between them for the next run to get further.
            - What the session did well, plainly. A process review that only finds fault is not
              usable as evidence.

            Do not recommend changes to GlassCoder, and do not write a list of improvements for
            its owner. You cannot see its source, its workplan or its history from here, so you
            cannot tell a capability that is missing from one that shipped last week - and a
            later stage, which has those files, does the recommending from this report. Your value
            is the diagnosis: what happened, in which step, and what the agent could not see at
            the time.

            Do not change anything, and do not restate the code review - use it.
            """;
    }

    private static string HarnessDirective(
        RetrospectiveRequest request,
        RetrospectiveStage code,
        RetrospectiveStage process,
        bool hasSource) =>
        $"""
            Two reviews of run `{request.RunId}` follow: one of the code it produced, one of how it
            worked. Say what GlassCoder - the harness that ran it - should learn from them.

            {DescribeModels(request)} A recommendation that would only help the model that happened
            to answer today is worth less than one that holds whichever model does, so where a
            finding is really about the model, name it as that and propose accordingly - or do not
            propose at all.

            ## The code review

            {(code.Reviewed ? code.Report : $"(did not complete: {code.Failure})")}

            ## The process review

            {(process.Reviewed ? process.Report : $"(did not complete: {process.Failure})")}

            ## What to answer

            {(hasSource
                ? "GlassCoder's own source tree is available to you as an additional directory. " +
                  "Read `WORKPLAN.md` and `HISTORY.md` first - they record what is built and what " +
                  "is already planned - and read the code you are proposing to change before you " +
                  "propose changing it."
                : "GlassCoder's source tree was NOT made available to you, so you are working from " +
                  "the two reviews alone. Say so in your report, and keep your recommendations to " +
                  "what the evidence above actually supports.")}

            `report` is your reasoning, as Markdown: what these two reviews reveal about the
            harness rather than about this one run, and which of it is a pattern rather than an
            accident.

            `recommendations` are concrete improvements to GlassCoder, its tools, its prompts, its
            verification ladder or its interface. Each one must be small enough to accept on its
            own and be implemented independently of the others, because a person will tick a
            subset of them and an agent will implement exactly what was ticked. In `detail`, say
            where in the harness the change goes and how anyone would know it worked. Use priority
            High for defects in the harness, Medium for real risks, Low for maintainability,
            Optional for taste. Order them High first.

            Do not propose changes to the workspace code the run produced - that is the first
            review's business, and somebody else's decision.
            """;

    /// <summary>
    /// Puts each stage in the transcript as a human-initiated step, the way the file review and
    /// the operator's rating put theirs there. A paid model call that left no trace would be the
    /// one thing on this surface that cannot be reconstructed afterwards (CLAUDE.md §9).
    /// </summary>
    private void Record(RetrospectiveRequest request, Retrospective result)
    {
        if (_steps is null)
        {
            return;
        }

        foreach (RetrospectiveStage stage in result.Stages)
        {
            try
            {
                _steps.LogStep(new StepRecord
                {
                    RunId = request.RunId,
                    TaskId = request.TaskId,

                    // One past whatever the run reached, which is what every other human step
                    // does. The caller cannot know that number; the bus saw every step.
                    StepIndex = _transcript?.NextStepIndex(request.RunId) ?? 0,
                    Role = "human",
                    ModelId = stage.Model,
                    StartedAt = _time.GetUtcNow(),
                    Prompt = [new TranscriptMessage("user", $"Retrospective: {stage.Title}")],
                    ResponseText = SecretRedactor.Truncate(stage.Report, 4000),
                    ToolCalls =
                    [
                        new ToolCallRecord(
                            Guid.NewGuid().ToString("n")[..12],
                            ToolName(stage.Kind),
                            new Dictionary<string, object?>(StringComparer.Ordinal)
                            {
                                ["runId"] = request.RunId,
                                ["stage"] = stage.Kind.ToString(),
                                ["sessionId"] = stage.SessionId,
                                ["costUsd"] = stage.CostUsd,
                            },
                            stage.Reviewed ? "Succeeded" : "Failed",
                            Parsed: true,
                            stage.DurationMs,
                            null,
                            stage.Failure,
                            stage.Reviewed
                                ? $"{stage.Title} - reviewed in {stage.DurationMs / 1000:F0}s."
                                : $"{stage.Title} - not reviewed."),
                    ],
                    ModelLatencyMs = stage.DurationMs,
                    StepLatencyMs = stage.DurationMs,
                    Outcome = stage.Reviewed ? "reviewed" : "not_reviewed",
                    Error = stage.Failure,
                });
            }
            catch (Exception ex)
            {
                // Failing to write the transcript must not lose the review the operator paid for.
                _logger.LogWarning(ex, "Could not record the {Stage} stage in the transcript", stage.Kind);
            }
        }
    }

    private static string ToolName(RetrospectiveStageKind kind) => kind switch
    {
        RetrospectiveStageKind.Code => "retrospective_code",
        RetrospectiveStageKind.Process => "retrospective_process",
        _ => "retrospective_harness",
    };

    private static ReportPayload? Deserialise(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            ReportPayload? payload = JsonSerializer.Deserialize<ReportPayload>(json, PayloadOptions);
            return payload?.Report is null && payload?.Recommendations is null or [] ? null : payload;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The schema-validated answer. Stages 1 and 2 fill only the report.</summary>
    private sealed record ReportPayload
    {
        [JsonPropertyName("report")]
        public string? Report { get; init; }

        [JsonPropertyName("recommendations")]
        public IReadOnlyList<ReviewAction> Recommendations { get; init; } = [];
    }
}
