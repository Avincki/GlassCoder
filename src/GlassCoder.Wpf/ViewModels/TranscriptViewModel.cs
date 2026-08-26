using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Data;
using System.Windows.Threading;
using GlassCoder.Core.Diagnostics;
using GlassCoder.Core.Verification;
using GlassCoder.Tools.Retrieval;
using GlassCoder.Wpf.Mvvm;
using Microsoft.Extensions.Options;

namespace GlassCoder.Wpf.ViewModels;

/// <summary>One step, shaped for the transcript list.</summary>
public sealed class StepRowViewModel
{
    private readonly DateTimeOffset _runStartedAt;

    /// <summary>Creates the row from a step record.</summary>
    /// <param name="record">The step to show.</param>
    /// <param name="runStartedAt">
    /// When the run this step belongs to began - the origin the elapsed column counts from.
    /// </param>
    /// <param name="retrievalTools">
    /// The registered names of the retrieval tools, so a step that reached outside the machine
    /// can be told apart at a glance. Empty when retrieval is configured with none.
    /// </param>
    public StepRowViewModel(
        StepRecord record, DateTimeOffset runStartedAt, IReadOnlySet<string>? retrievalTools = null)
    {
        Record = record;
        _runStartedAt = runStartedAt;

        // A retrieval call is the only thing in a transcript that left this machine, and that is
        // worth seeing without reading the row. Keyed on the configured names rather than on a
        // prefix, because what the tools are called is a configuration choice - a guess at
        // "learn_*" would stop being true the first time somebody renamed one.
        IsRetrieval = retrievalTools is { Count: > 0 } &&
            record.ToolCalls.Any(call => retrievalTools.Contains(call.Name));

        // Every entry names its actor. The prefix looks redundant while the worker is the only
        // one calling tools, but this column also carries the actors that never call any - the
        // critique panel, the verification ladder - and rows from different actors have to be
        // tellable apart at a glance (and filterable by name).
        List<string> entries = [.. record.ToolCalls.Select(c => $"{record.Role}.{c.Name}")];
        if (record.Verification is { } verification)
        {
            entries.Add(verification.Critique is { } critique
                ? $"critic.refute {critique.RefutingVotes}/{critique.RespondingVotes}"
                : $"harness.verify→{verification.FailedRung ?? verification.HighestRungReached}");
        }

        // A supervisor calls no tool, so without this it is an actor the transcript cannot show -
        // exactly the gap the critic row above fills. Named by its own role, so the column can be
        // filtered and a supervisor-only trace exported.
        if (record.Supervision is { } supervision)
        {
            IsSupervised = supervision.Verdict is not null;
            entries.Add(supervision.Verdict is { } verdict
                ? $"supervisor.{verdict.ToLowerInvariant()} on {supervision.TriggerId}"
                : $"supervisor.released {supervision.Release} on {supervision.TriggerId}");
        }

        _tools = entries.Count == 0 ? "-" : string.Join(", ", entries);

        // A failed climb or a refuting panel colours the row, so the transcript can be scanned
        // for the steps where an oracle pushed back.
        Severity = record.Error is not null ? "error"
            : record.ToolCalls.Any(c => !c.Parsed) ? "warning"
            : record.Verification is { } pushback && (!pushback.Passed || pushback.Critique?.Refuted == true) ? "warning"
            : "info";

        Summary = record.ToolCalls.Count == 0
            ? record.ResponseText ?? record.Outcome
            : string.Join(" · ", record.ToolCalls.Select(c => $"{c.Name}:{c.Status}"));
    }

    /// <summary>
    /// The post-run review as a transcript row, so the transcript is the one complete record of
    /// a run - the banner above it is dismissable, and an opinion that vanished on dismissal was
    /// the only part of a run the transcript could not show.
    /// </summary>
    /// <param name="review">The recorded review.</param>
    /// <param name="index">Index to display, one past the run's last step.</param>
    /// <param name="runStartedAt">When the reviewed run began, for the elapsed column.</param>
    public static StepRowViewModel ForReview(ReviewRecord review, int index, DateTimeOffset runStartedAt)
    {
        // A display-only shape: this record is never logged - the durable ReviewRecord already
        // was - it only lets the review ride the same row, detail pane and filters as a step.
        StepRecord record = new()
        {
            RunId = review.RunId,
            TaskId = review.TaskId,
            StepIndex = index,
            Role = review.CriticRole,
            StartedAt = review.RecordedAt - TimeSpan.FromMilliseconds(review.DurationMs),
            Prompt = [],
            ResponseText = review.Summary,
            ToolCalls = [],
            InputTokens = review.InputTokens,
            OutputTokens = review.OutputTokens,
            TotalTokens = review.InputTokens + review.OutputTokens,
            ModelLatencyMs = review.DurationMs,
            StepLatencyMs = review.DurationMs,
            Outcome = review.Inconclusive ? "review: inconclusive" : review.Refuted ? "review: refuted" : "review: accepted",
            Verification = new StepVerificationRecord(
                !review.Refuted,
                "Critique",
                review.Refuted ? "Critique" : null,
                review.DurationMs,
                review.Summary,
                review.EstimatedCostUsd)
            {
                Critique = new StepCritiqueRecord(
                    review.CriticRole,
                    review.Refuted,
                    review.Inconclusive,
                    review.Votes.Count(v => v.Available && v.Refuted),
                    review.RespondingVotes,
                    review.UnavailableVotes,
                    review.Votes),
            },
        };

        return new StepRowViewModel(record, runStartedAt) { ToolsOverride = "critic.review" };
    }

    /// <summary>Replaces the synthesized tool entries, for rows that are not steps.</summary>
    private string? ToolsOverride { get; init; }

    private readonly string _tools;

    /// <summary>The underlying record.</summary>
    public StepRecord Record { get; }

    /// <summary>Step index.</summary>
    public int Index => Record.StepIndex;

    /// <summary>Who did what in this step, each entry prefixed with its actor.</summary>
    public string Tools => ToolsOverride ?? _tools;

    /// <summary>info, warning or error - what the severity filter matches on.</summary>
    public string Severity { get; }

    /// <summary>
    /// Whether a supervisor spoke on this step (workplan task 95).
    /// <para>
    /// A flag of its own rather than a severity, on the terms <see cref="IsRetrieval"/> already
    /// uses: an intervention is a fact about the step, not a complaint about it, so it must not
    /// move the severity filter. And a distinct colour rather than green, because green already
    /// means a passing build in this pane and an intervention is not a success - the row also
    /// carries the word in its actor column, because colour on its own is a weak channel and the
    /// pane is meant to be filterable and exportable by actor.
    /// </para>
    /// </summary>
    public bool IsSupervised { get; }

    /// <summary>
    /// Whether this step called a retrieval tool - the one thing in a transcript that reached a
    /// server outside this machine. Colours the row and its detail, and does not affect the
    /// severity filter: reaching outside is a fact about the step, not a complaint about it.
    /// </summary>
    public bool IsRetrieval { get; }

    /// <summary>One line describing the step.</summary>
    public string Summary { get; }

    /// <summary>Tokens for this step.</summary>
    public long Tokens => Record.TotalTokens ?? 0;

    /// <summary>
    /// How much the model thought before this step's answer, as recorded: a dash for none, the
    /// reasoning's length otherwise, and "cut" when the output ceiling stopped it. The column that
    /// explains a 70-second step whose tools column says nothing.
    /// </summary>
    public string Thinking
    {
        get
        {
            int length = Record.ResponseReasoning?.Length ?? 0;
            bool cut = string.Equals(Record.FinishReason, "length", StringComparison.OrdinalIgnoreCase);
            if (length == 0)
            {
                return cut ? "cut" : "-";
            }

            string size = length < 1000
                ? length.ToString(CultureInfo.InvariantCulture)
                : string.Create(CultureInfo.InvariantCulture, $"{length / 1000.0:F1}k");
            return cut ? $"{size} cut" : size;
        }
    }

    /// <summary>Model latency for this step.</summary>
    public string Latency => Record.ModelLatencyMs.ToString("F0", CultureInfo.InvariantCulture) + " ms";

    /// <summary>
    /// How far into the run this step finished. Latency answers "how long did this step take";
    /// this reads the run's clock as the step's outcome landed - the start offset plus the whole
    /// step, tool and verification included, because a row appears when its step completes and a
    /// clock that stopped at the step's start would lag the run by exactly the action it just
    /// watched.
    /// </summary>
    public string Elapsed => FormatElapsed(
        Record.StartedAt + TimeSpan.FromMilliseconds(Record.StepLatencyMs) - _runStartedAt);

    /// <summary>
    /// <c>m:ss</c> up to an hour, <c>h:mm:ss</c> past it. Clamped at zero: a clock that moved
    /// between steps should read 0:00 rather than a negative offset.
    /// </summary>
    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        return elapsed.TotalHours >= 1
            ? elapsed.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : elapsed.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>Outcome.</summary>
    public string Outcome => Record.Outcome;

    /// <summary>The full prompt and response, for the detail pane.</summary>
    public string Detail
    {
        get
        {
            System.Text.StringBuilder text = new();
            foreach (TranscriptMessage message in Record.Prompt)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"[{message.Role}] {Describe(message)}");
            }

            // The thinking before the answer, when the server sent it. A reasoning model's visible
            // answer can be empty while this is thousands of tokens, and the step's 70 seconds
            // are unexplained without it.
            if (Record.ResponseReasoning is not null)
            {
                text.AppendLine();
                text.AppendLine(CultureInfo.InvariantCulture, $"[reasoning] {Record.ResponseReasoning}");
            }

            if (Record.ResponseText is not null)
            {
                text.AppendLine();
                text.AppendLine(CultureInfo.InvariantCulture, $"[assistant] {Record.ResponseText}");
            }

            foreach (ToolCallRecord call in Record.ToolCalls)
            {
                text.AppendLine();
                text.AppendLine(CultureInfo.InvariantCulture, $"[tool {call.Name} → {call.Status}] {call.Result}");
            }

            if (Record.Verification is { } verification)
            {
                text.AppendLine();
                // The operator's copy of the verdict, through the same renderer as the log and the
                // retrospective. It had the same defect they had, and nobody had looked: a climb
                // that verified nothing read here as a clean pass.
                text.AppendLine(CultureInfo.InvariantCulture,
                    $"[verification {VerificationVerdict.Describe(verification.Passed, verification.Unverified, verification.Noticed)} at " +
                    $"{verification.FailedRung ?? verification.HighestRungReached} · {verification.DurationMs:F0} ms]");
                text.AppendLine(verification.Summary);

                // One block per critic, dissent and unreachable included - the tally alone hid
                // the one reason a human would actually want to read.
                if (verification.Critique is { } critique)
                {
                    foreach (ReviewVoteRecord vote in critique.Votes)
                    {
                        string verdict = !vote.Available ? "unreachable"
                            : vote.Refuted ? $"REFUTED {vote.Confidence:F2}"
                            : $"accepted {vote.Confidence:F2}";

                        text.AppendLine();
                        text.AppendLine(CultureInfo.InvariantCulture,
                            $"[{critique.CriticRole} · {vote.Lens ?? "no lens"} · {verdict}] {vote.Reason}");
                    }

                    if (verification.CritiqueCostUsd > 0m)
                    {
                        text.AppendLine();
                        text.AppendLine(CultureInfo.InvariantCulture,
                            $"[critique cost ${verification.CritiqueCostUsd:F4}]");
                    }
                }
            }

            return text.ToString();
        }
    }

    /// <summary>
    /// What to show for one replayed message.
    /// <para>
    /// An assistant turn that only called a tool has no text at all - which is the ordinary shape
    /// of a tool-using step, so the pane used to show a column of bare <c>[assistant]</c> labels
    /// with nothing beside them. The names were being recorded all along in
    /// <see cref="TranscriptMessage.ToolCallNames"/> and only the formatter dropped them, so this
    /// reads them back out of transcripts already on disk as well as new ones.
    /// </para>
    /// </summary>
    private static string Describe(TranscriptMessage message)
    {
        string names = message.ToolCallNames is { Count: > 0 } calls
            ? $"→ {string.Join(", ", calls)}"
            : string.Empty;

        if (string.IsNullOrWhiteSpace(message.Text))
        {
            // Never an empty line: a message with neither text nor a call name is a real thing to
            // know about - it means the content was of a kind nothing here reads yet.
            return names.Length > 0 ? names : "(no text)";
        }

        return names.Length > 0 ? $"{names} {message.Text}" : message.Text;
    }
}

/// <summary>
/// The live transcript (CLAUDE.md §9, workplan task 26): scrolling, filterable by step, tool and
/// severity, fed by the in-process bus as the run happens.
/// </summary>
public sealed class TranscriptViewModel : ViewModelBase
{
    private readonly ITranscriptBus _bus;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, DateTimeOffset> _runStarts = [];
    private readonly IReadOnlySet<string> _retrievalTools;
    private string _toolFilter = "All";
    private string _severityFilter = "All";
    private string _search = string.Empty;
    private int _minimumStep;
    private StepRowViewModel? _selected;

    /// <summary>Creates the view model and subscribes to the bus.</summary>
    /// <param name="retrieval">
    /// Configured retrieval, for the names that mark a step as having reached outside this
    /// machine. Taken from configuration rather than from the registry so the colouring is right
    /// for a replayed transcript too - a log read back after the switch was turned off still
    /// describes a run in which those calls happened.
    /// </param>
    public TranscriptViewModel(
        ITranscriptBus bus,
        Dispatcher? dispatcher = null,
        IOptions<RetrievalOptions>? retrieval = null)
    {
        _bus = bus;
        _dispatcher = dispatcher ?? Dispatcher.CurrentDispatcher;
        _retrievalTools = RetrievalToolNames(retrieval?.Value);

        foreach (StepRecord record in bus.Steps)
        {
            Steps.Add(CreateRow(record));
        }

        // Replayed reviews slot in after their run's last step, not at the tail of the whole
        // list - a session holds several runs, and run one's review does not follow run three.
        foreach (ReviewRecord review in bus.Reviews)
        {
            InsertReviewRow(review);
        }

        View = CollectionViewSource.GetDefaultView(Steps);
        View.Filter = Matches;

        _bus.StepRecorded += OnStepRecorded;
        _bus.ReviewRecorded += OnReviewRecorded;
        ClearCommand = new RelayCommand(() =>
        {
            _bus.Clear();
            Steps.Clear();
            _runStarts.Clear();
        });
    }

    /// <summary>The registered names of every configured retrieval tool, enabled or not.</summary>
    private static IReadOnlySet<string> RetrievalToolNames(RetrievalOptions? options)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        if (options is null)
        {
            return names;
        }

        foreach (RetrievalServer server in Enum.GetValues<RetrievalServer>())
        {
            foreach (RetrievalToolOptions tool in options.For(server).Tools)
            {
                if (!string.IsNullOrWhiteSpace(tool.Name))
                {
                    names.Add(tool.Name);
                }
            }
        }

        return names;
    }

    /// <summary>Every step, newest last.</summary>
    public ObservableCollection<StepRowViewModel> Steps { get; } = [];

    /// <summary>The filtered view bound to the list.</summary>
    public ICollectionView View { get; }

    /// <summary>Tool names to filter by, plus "All" - and the actors that never call a tool.</summary>
    public IReadOnlyList<string> ToolFilters { get; } =
    [
        "All", "update_todos", "read_file", "grep", "glob", "create_file", "edit_file", "build", "run_tests", "bash",
        "git_status", "git_commit", "git_sync", "git_push", "create_pull_request", "critic", "harness.verify",
    ];

    /// <summary>Severities to filter by.</summary>
    public IReadOnlyList<string> SeverityFilters { get; } = ["All", "info", "warning", "error"];

    /// <summary>Selected tool filter.</summary>
    public string ToolFilter
    {
        get => _toolFilter;
        set { if (SetProperty(ref _toolFilter, value)) { View.Refresh(); } }
    }

    /// <summary>Selected severity filter.</summary>
    public string SeverityFilter
    {
        get => _severityFilter;
        set { if (SetProperty(ref _severityFilter, value)) { View.Refresh(); } }
    }

    /// <summary>Free-text search across the step summary and detail.</summary>
    public string Search
    {
        get => _search;
        set { if (SetProperty(ref _search, value)) { View.Refresh(); } }
    }

    /// <summary>Lowest step index to show.</summary>
    public int MinimumStep
    {
        get => _minimumStep;
        set { if (SetProperty(ref _minimumStep, value)) { View.Refresh(); } }
    }

    /// <summary>The selected step, shown in the detail pane.</summary>
    public StepRowViewModel? Selected
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    /// <summary>Clears the transcript.</summary>
    public RelayCommand ClearCommand { get; }

    private bool Matches(object item)
    {
        if (item is not StepRowViewModel row)
        {
            return false;
        }

        if (row.Index < MinimumStep)
        {
            return false;
        }

        // Matched against the rendered column rather than the raw calls, so "read_file" still
        // matches "worker.read_file" and the synthesized actors - critic, harness - are
        // filterable like any tool.
        if (ToolFilter != "All" && !row.Tools.Contains(ToolFilter, System.StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (SeverityFilter != "All" && row.Severity != SeverityFilter)
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(Search) ||
               row.Summary.Contains(Search, System.StringComparison.OrdinalIgnoreCase) ||
               row.Detail.Contains(Search, System.StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds a row, anchoring its elapsed time to the first step seen for that run.
    /// <para>
    /// Keyed by run rather than taken from row zero because the bus is session-scoped: two runs
    /// without a Clear in between share one list, and the second one's clock has to restart. The
    /// anchor is the earliest step still held - if the bus has already evicted the opening steps
    /// of a long run, elapsed is measured from the oldest one that survived.
    /// </para>
    /// </summary>
    private StepRowViewModel CreateRow(StepRecord record)
    {
        if (!_runStarts.TryGetValue(record.RunId, out DateTimeOffset runStartedAt))
        {
            runStartedAt = record.StartedAt;
            _runStarts[record.RunId] = runStartedAt;
        }

        return new StepRowViewModel(record, runStartedAt, _retrievalTools);
    }

    private void OnStepRecorded(object? sender, StepRecord record)
    {
        // The loop runs on a background thread; the collection is bound to the UI. Building the
        // row inside the callback keeps _runStarts single-threaded, and dispatcher operations of
        // equal priority run in the order they were posted, so the first step of a run still
        // arrives first and still wins the anchor.
        _dispatcher.BeginInvoke(() => Steps.Add(CreateRow(record)));
    }

    private void OnReviewRecorded(object? sender, ReviewRecord record) =>
        _dispatcher.BeginInvoke(() => InsertReviewRow(record));

    /// <summary>
    /// Adds the review after the last row of the run it judges, numbered one past that run's
    /// last step. Live it lands at the tail anyway; on replay the position is what keeps a
    /// multi-run session reading in order.
    /// </summary>
    private void InsertReviewRow(ReviewRecord review)
    {
        int position = Steps.Count;
        int lastIndex = -1;
        for (int i = 0; i < Steps.Count; i++)
        {
            if (string.Equals(Steps[i].Record.RunId, review.RunId, System.StringComparison.Ordinal))
            {
                position = i + 1;
                lastIndex = Steps[i].Index;
            }
        }

        if (!_runStarts.TryGetValue(review.RunId, out DateTimeOffset runStartedAt))
        {
            runStartedAt = review.RecordedAt;
        }

        Steps.Insert(position, StepRowViewModel.ForReview(review, lastIndex + 1, runStartedAt));
    }
}
