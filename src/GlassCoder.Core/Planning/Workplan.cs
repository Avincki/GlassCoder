using System.Text;
using System.Text.RegularExpressions;

namespace GlassCoder.Core.Planning;

/// <summary>
/// What the two levels of a workplan have in common - everything a <em>runner</em> needs.
/// <para>
/// An identity to record outcomes against, an oracle that decides completion, the files a change
/// is expected to touch, and a budget in the unit a run is billed in. The human hour estimate is
/// deliberately absent: it belongs to <see cref="WorkplanTask"/> alone, because it prices a
/// developer's day and a run is not priced that way.
/// </para>
/// </summary>
public interface IWorkplanUnit
{
    /// <summary>The heading text, without its number.</summary>
    string Title { get; }

    /// <summary>Everything under the unit that is not one of the recognised fields.</summary>
    string Description { get; }

    /// <summary>The stable identifier from <c>&lt;!-- task:slug --&gt;</c>.</summary>
    string Slug { get; }

    /// <summary>Files the unit is expected to change. Advisory - the runner never enforces them.</summary>
    IList<string> TargetFiles { get; }

    /// <summary>The command that decides completion.</summary>
    string Oracle { get; }

    /// <summary>Rough size in agent steps, when the plan says.</summary>
    int? Steps { get; }

    /// <summary>Checkbox state, as read from the plan.</summary>
    bool IsComplete { get; }

    /// <summary>The slug to run under and join metrics on: explicit, else derived from the title.</summary>
    string EffectiveSlug { get; }

    /// <summary>The <c>--filter</c> expression from <see cref="Oracle"/>, when it carries one.</summary>
    string? TestFilter { get; }
}

/// <summary>
/// One task in a workplan, in the format GlassContext emits (workplan task 78).
/// <para>
/// The mirror image of GlassContext's own <c>WorkplanTask</c>, deliberately field for field. Two
/// programs that disagree about this format disagree about which task a run's metrics belong to,
/// and the disagreement is silent - so the fixtures in <c>WorkplanReaderTests</c> are ported from
/// its <c>WorkplanFormatV2Tests</c> rather than written afresh.
/// </para>
/// <para>
/// Format v2.1 adds <see cref="Subtasks"/>. A task is the human unit and keeps the hour estimate;
/// a subtask is what one run accomplishes and carries the step budget, the slug and the oracle. A
/// task with subtasks is therefore not something this harness runs - its subtasks are. See
/// <see cref="Workplan.RunnableUnits"/>, which is what the runner iterates.
/// </para>
/// </summary>
public sealed class WorkplanTask : IWorkplanUnit
{
    /// <summary>The heading text, without its number.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Everything under the task that is not one of the recognised fields, up to its first
    /// subtask.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// The human estimate, as written - <c>2h</c>, <c>0.5d</c>.
    /// <para>
    /// The unit a developer and a ticket tracker read, and the one unit this harness cannot use.
    /// It does not convert into <see cref="Steps"/>: hours price a day, steps price a run.
    /// </para>
    /// </summary>
    public string EstimatedTime { get; set; } = string.Empty;

    /// <summary>
    /// The stable identifier from <c>&lt;!-- task:slug --&gt;</c>.
    /// <para>
    /// The join key for run metrics, and the one thing in this format that cannot be got wrong.
    /// Position cannot serve: a plan is renumbered whenever it is reordered, so joining on "task
    /// 7" silently re-points every historical outcome at whatever is seventh today. Empty on a v1
    /// plan, where <see cref="EffectiveSlug"/> derives one from the title instead.
    /// </para>
    /// </summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>Files the task is expected to change. Advisory - the runner never enforces them.</summary>
    public IList<string> TargetFiles { get; set; } = [];

    /// <summary>
    /// The command that decides completion - in practice a <c>dotnet test --filter</c> expression.
    /// Empty when the task has no machine-checkable oracle, and the runner then refuses to tick
    /// the box on the model's own judgement.
    /// </summary>
    public string Oracle { get; set; } = string.Empty;

    /// <summary>Rough size in agent steps, when the plan says. Human hours and steps do not convert.</summary>
    public int? Steps { get; set; }

    /// <summary>
    /// The agent-sized units this task decomposes into, in plan order.
    /// <para>
    /// Empty when the task is already one run's worth of work, in which case the task is itself
    /// the runnable unit and format v2 applies unchanged.
    /// </para>
    /// </summary>
    public IList<WorkplanSubtask> Subtasks { get; set; } = [];

    /// <summary>Checkbox state, as read from the plan.</summary>
    public bool IsComplete { get; set; }

    /// <summary>
    /// The number on the heading, when it had one.
    /// <para>
    /// Kept so a plan numbered 77 to 84 - which this repository's own is - renders back as itself
    /// rather than as 1 to 8. GlassContext renumbers from one because it generates the document
    /// and owns it; this reader is handed documents it did not write, and a renderer that quietly
    /// renumbered them would make its round trip a claim it cannot support.
    /// </para>
    /// </summary>
    public int? Number { get; set; }

    /// <summary>Whether this task delegates its runnable work to subtasks.</summary>
    public bool HasSubtasks => Subtasks.Count > 0;

    /// <summary>The slug to run under and join metrics on: explicit, else derived from the title.</summary>
    public string EffectiveSlug =>
        string.IsNullOrWhiteSpace(Slug) ? Workplan.Slugify(Title) : Slug.Trim();

    /// <summary>
    /// The <c>--filter</c> expression from <see cref="Oracle"/>, when it carries one.
    /// <para>
    /// Only the filter is taken, never the whole command. The oracle names which tests decide the
    /// task; <em>how</em> tests run is the ladder's business, and a runner that shelled out to the
    /// oracle verbatim would be running an arbitrary command line out of a file the agent it
    /// supervises can edit.
    /// </para>
    /// </summary>
    public string? TestFilter => Workplan.FilterFrom(Oracle);
}

/// <summary>
/// One agent-sized slice of a task - the unit this harness actually runs (format v2.1).
/// <para>
/// A subtask carries no hour estimate, and the omission is the point. It is budgeted in steps
/// against one run's ceiling, and it carries its own slug and its own oracle so the run can be
/// joined to its metrics and its checkbox gated on ground truth rather than on the model's
/// opinion of its own work.
/// </para>
/// </summary>
public sealed class WorkplanSubtask : IWorkplanUnit
{
    /// <summary>The heading text, without its number.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Everything under the subtask that is not one of the recognised fields.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// The stable identifier from <c>&lt;!-- task:slug --&gt;</c>, unique across the whole plan.
    /// <para>
    /// Across the plan and not merely within the parent: it is the metrics join key, and two units
    /// sharing one would merge their run histories into a record of neither.
    /// </para>
    /// </summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>Files the subtask is expected to change. Advisory - the runner never enforces them.</summary>
    public IList<string> TargetFiles { get; set; } = [];

    /// <summary>The test filter that decides this subtask. Empty when nothing machine-checkable does.</summary>
    public string Oracle { get; set; } = string.Empty;

    /// <summary>The run budget, in agent steps. The only size unit a subtask has.</summary>
    public int? Steps { get; set; }

    /// <summary>Checkbox state, as read from the plan.</summary>
    public bool IsComplete { get; set; }

    /// <summary>
    /// The number on the heading as written - <c>1.1</c> - or empty when it had none.
    /// <para>
    /// Kept verbatim for the same reason <see cref="WorkplanTask.Number"/> is: this reader is a
    /// guest in a file somebody else numbered.
    /// </para>
    /// </summary>
    public string Number { get; set; } = string.Empty;

    /// <summary>The slug to run under and join metrics on: explicit, else derived from the title.</summary>
    public string EffectiveSlug =>
        string.IsNullOrWhiteSpace(Slug) ? Workplan.Slugify(Title) : Slug.Trim();

    /// <summary>The <c>--filter</c> expression from <see cref="Oracle"/>, when it carries one.</summary>
    public string? TestFilter => Workplan.FilterFrom(Oracle);
}

/// <summary>One thing this harness runs, with the task it came from.</summary>
/// <param name="Unit">The runnable unit: the subtask, or the task when it has none.</param>
/// <param name="Task">The owning task. The same object as <paramref name="Unit"/> for an undecomposed task.</param>
/// <param name="Subtask">Null when the task is itself the runnable unit.</param>
public sealed record RunnableUnit(IWorkplanUnit Unit, WorkplanTask Task, WorkplanSubtask? Subtask)
{
    /// <summary>The key this unit's metrics are recorded against.</summary>
    public string Slug => Unit.EffectiveSlug;

    /// <summary>Whether this unit's checkbox is already ticked.</summary>
    public bool IsComplete => Unit.IsComplete;

    /// <summary>"Task title - subtask title" for a subtask; the plain title for a task.</summary>
    public string DisplayTitle => Subtask is null ? Task.Title : $"{Task.Title} - {Subtask.Title}";
}

/// <summary>
/// A workplan, read from and written back to its Markdown form (workplan task 78).
/// <para>
/// Reading is separated from executing on purpose: this type knows the format and nothing about
/// agents, so the format can be tested against GlassContext's fixtures without a model in the
/// loop. <see cref="WorkplanRunner"/> is what executes.
/// </para>
/// <para>
/// Tolerant of v1 - no slug, no oracle, no target files - because every plan in this repository is
/// v1 today, and anything unrecognised stays in the description rather than being dropped. A v2
/// plan with no subtasks reads exactly as it did before v2.1 was added.
/// </para>
/// </summary>
public sealed partial class Workplan
{
    /// <summary>
    /// The step ceiling of one agent run, and therefore the size of one <see cref="WorkplanSubtask"/>.
    /// <para>
    /// Stated here so the reader and the plans it reads agree on what "too big" means. It is never
    /// the size of a task: a task is the human unit and is routinely several runs.
    /// </para>
    /// </summary>
    public const int MaxStepsPerRun = 30;

    /// <summary>The tasks, in the order the plan lists them.</summary>
    public IList<WorkplanTask> Tasks { get; } = [];

    /// <summary>
    /// Everything above the first task heading, kept verbatim.
    /// <para>
    /// Kept rather than regenerated, which is where this reader deliberately differs from
    /// GlassContext's writer. GlassContext owns the document it generates and re-emits its own
    /// header; this harness is a guest in a file a developer edits by hand, and a round trip that
    /// silently dropped their notes, their totals or their contract table would be a worse bug
    /// than any it was added to fix.
    /// </para>
    /// </summary>
    public string Preamble { get; set; } = string.Empty;

    /// <summary>
    /// The line ending the source used, so a plan written with one convention is not rewritten in
    /// the other the first time a checkbox is ticked.
    /// </summary>
    public string NewLine { get; set; } = Environment.NewLine;

    /// <summary>
    /// Whether the source ended on a blank line, which the canonical format does and a
    /// hand-trimmed file often does not.
    /// <para>
    /// One newline, remembered for the same reason the preamble and the heading numbers are: a
    /// round trip that is faithful except for a byte is not a round trip, and the whole value of
    /// this reader to a file it does not own is being able to put back exactly what it was given.
    /// </para>
    /// </summary>
    public bool EndsWithBlankLine { get; set; } = true;

    /// <summary>
    /// What this harness would execute, in plan order: each task's subtasks where it has them,
    /// else the task itself.
    /// <para>
    /// The level a run happens at is the level its metrics describe and the level a checkbox
    /// records. Iterating <see cref="Tasks"/> instead would run a whole human-sized task under its
    /// first subtask's oracle, which is the failure this level was added to prevent.
    /// </para>
    /// </summary>
    public IReadOnlyList<RunnableUnit> RunnableUnits()
    {
        List<RunnableUnit> units = [];

        foreach (WorkplanTask task in Tasks)
        {
            if (task.HasSubtasks)
            {
                foreach (WorkplanSubtask subtask in task.Subtasks)
                {
                    units.Add(new RunnableUnit(subtask, task, subtask));
                }
            }
            else
            {
                units.Add(new RunnableUnit(task, task, null));
            }
        }

        return units;
    }

    /// <summary>Reads a workplan from Markdown. Never throws on shape; unknown text is description.</summary>
    /// <param name="markdown">The plan's text.</param>
    public static Workplan Parse(string markdown)
    {
        Workplan plan = new();
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return plan;
        }

        plan.NewLine = markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        plan.EndsWithBlankLine = markdown.EndsWith(plan.NewLine + plan.NewLine, StringComparison.Ordinal);

        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        List<string> preamble = [];
        List<string> description = [];
        WorkplanTask? current = null;
        WorkplanSubtask? currentSubtask = null;

        // Give the accumulated description to whichever block is open, and close a subtask into
        // its parent. A task's own description is assigned when its first subtask opens, so
        // closing a subtask afterwards can never overwrite it.
        void CloseOpenBlock()
        {
            string text = string.Join(plan.NewLine, TrimBlankEdges(description)).Trim();
            description.Clear();

            if (currentSubtask is not null)
            {
                currentSubtask.Description = text;
                current!.Subtasks.Add(currentSubtask);
                currentSubtask = null;
            }
            else if (current is not null)
            {
                current.Description = text;
            }
        }

        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];

            // `###` is tested first. The task pattern requires whitespace after `##` and so cannot
            // match a `###` line, but reading in this order makes that a stated rule rather than a
            // property of the regex that a later edit could take away.
            Match subHeading = SubtaskHeadingPattern().Match(line);
            if (subHeading.Success && current is not null && OpensSubtask(lines, index))
            {
                CloseOpenBlock();
                currentSubtask = new WorkplanSubtask
                {
                    Title = subHeading.Groups["title"].Value.Trim(),
                    Number = subHeading.Groups["number"].Value.Trim(),
                };
                continue;
            }

            Match heading = TaskHeadingPattern().Match(line);
            if (heading.Success)
            {
                if (current is null)
                {
                    plan.Preamble = string.Join(plan.NewLine, TrimTrailingBlanks(preamble));
                }

                CloseOpenBlock();
                if (current is not null)
                {
                    plan.Tasks.Add(current);
                }

                current = new WorkplanTask
                {
                    Title = heading.Groups["title"].Value.Trim(),
                    Number = int.TryParse(heading.Groups["number"].Value, out int number) ? number : null,
                };
                continue;
            }

            if (current is null)
            {
                preamble.Add(line);
                continue;
            }

            // Field lines belong to the innermost open block.
            IWorkplanUnit active = currentSubtask ?? (IWorkplanUnit)current;

            Match slug = SlugCommentPattern().Match(line);
            if (slug.Success)
            {
                // First wins. The declaring comment sits directly under the heading; a later match
                // is prose quoting the marker - and letting that win would repoint the unit's whole
                // run history, which is the one thing the slug exists to prevent. GlassContext
                // learned this in its own commit f2e5531; the rule is copied, not re-derived.
                if (active.Slug.Length == 0)
                {
                    if (currentSubtask is not null)
                    {
                        currentSubtask.Slug = slug.Groups["slug"].Value.Trim();
                    }
                    else
                    {
                        current.Slug = slug.Groups["slug"].Value.Trim();
                    }
                }

                continue;
            }

            if (currentSubtask is null)
            {
                Match estimate = EstimatePattern().Match(line);
                if (estimate.Success)
                {
                    current.IsComplete = estimate.Groups["mark"].Value.Trim().Length > 0;
                    current.EstimatedTime = estimate.Groups["estimate"].Value.Trim();
                    if (int.TryParse(estimate.Groups["steps"].Value, out int steps))
                    {
                        current.Steps = steps;
                    }

                    continue;
                }
            }
            else
            {
                // Only in the header block, before any description has accumulated. A bare `- [ ]`
                // further down is a list item in the prose, and consuming it would both lose the
                // line and misreport whether the subtask is done.
                Match budget = SubtaskBudgetPattern().Match(line);
                if (budget.Success && description.TrueForAll(string.IsNullOrWhiteSpace))
                {
                    currentSubtask.IsComplete = budget.Groups["mark"].Value.Trim().Length > 0;
                    if (int.TryParse(budget.Groups["steps"].Value, out int subSteps))
                    {
                        currentSubtask.Steps = subSteps;
                    }

                    continue;
                }
            }

            Match oracle = OraclePattern().Match(line);
            if (oracle.Success)
            {
                string value = oracle.Groups["oracle"].Value.Trim().Trim('`').Trim();
                if (currentSubtask is not null)
                {
                    currentSubtask.Oracle = value;
                }
                else
                {
                    current.Oracle = value;
                }

                continue;
            }

            Match targets = TargetFilesPattern().Match(line);
            if (targets.Success)
            {
                List<string> files =
                [
                    .. targets.Groups["files"].Value
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(file => file.Trim().Trim('`').Trim())
                        .Where(file => file.Length > 0),
                ];

                if (currentSubtask is not null)
                {
                    currentSubtask.TargetFiles = files;
                }
                else
                {
                    current.TargetFiles = files;
                }

                continue;
            }

            description.Add(line);
        }

        if (current is null)
        {
            plan.Preamble = string.Join(plan.NewLine, TrimTrailingBlanks(preamble));
        }

        CloseOpenBlock();
        if (current is not null)
        {
            plan.Tasks.Add(current);
        }

        return plan;
    }

    /// <summary>
    /// Renders the plan back to Markdown, field for field as GlassContext writes it, under
    /// whatever preamble the source carried.
    /// </summary>
    public string ToMarkdown()
    {
        StringBuilder text = new();

        if (Preamble.Length > 0)
        {
            text.Append(Preamble).Append(NewLine).Append(NewLine);
        }

        for (int index = 0; index < Tasks.Count; index++)
        {
            WorkplanTask task = Tasks[index];

            Line(text, task.Number is { } number ? $"## {number}. {task.Title}" : $"## {task.Title}");
            Line(text, string.Empty);

            string slug = task.EffectiveSlug;
            if (slug.Length > 0)
            {
                Line(text, $"<!-- task:{slug} -->");
                Line(text, string.Empty);
            }

            string estimate = $"{(task.IsComplete ? "- [x]" : "- [ ]")} **Estimated time:** {task.EstimatedTime}";
            if (task.Steps is { } steps)
            {
                estimate += $" · **Steps:** ~{steps}";
            }

            Line(text, estimate);
            Line(text, string.Empty);

            AppendTargetsAndOracle(text, task);

            Line(text, task.Description);
            Line(text, string.Empty);

            foreach (WorkplanSubtask subtask in task.Subtasks)
            {
                Line(text, subtask.Number.Length > 0
                    ? $"### {subtask.Number} {subtask.Title}"
                    : $"### {subtask.Title}");
                Line(text, string.Empty);

                string subSlug = subtask.EffectiveSlug;
                if (subSlug.Length > 0)
                {
                    Line(text, $"<!-- task:{subSlug} -->");
                    Line(text, string.Empty);
                }

                // No hour estimate. A subtask is priced in steps and in nothing else.
                string box = subtask.IsComplete ? "- [x]" : "- [ ]";
                Line(text, subtask.Steps is { } subSteps ? $"{box} **Steps:** ~{subSteps}" : box);
                Line(text, string.Empty);

                AppendTargetsAndOracle(text, subtask);

                if (!string.IsNullOrWhiteSpace(subtask.Description))
                {
                    Line(text, subtask.Description);
                    Line(text, string.Empty);
                }
            }
        }

        // The last block's closing blank line, dropped when the source did not carry one.
        if (!EndsWithBlankLine && Tasks.Count > 0 && text.Length >= NewLine.Length)
        {
            text.Length -= NewLine.Length;
        }

        return text.ToString();

        void Line(StringBuilder builder, string value) => builder.Append(value).Append(NewLine);

        void AppendTargetsAndOracle(StringBuilder builder, IWorkplanUnit unit)
        {
            if (unit.TargetFiles.Count > 0)
            {
                Line(builder, $"**Target files:** {string.Join(", ", unit.TargetFiles.Select(file => $"`{file}`"))}");
                Line(builder, string.Empty);
            }

            if (!string.IsNullOrWhiteSpace(unit.Oracle))
            {
                Line(builder, $"**Oracle:** `{unit.Oracle.Trim()}`");
                Line(builder, string.Empty);
            }
        }
    }

    /// <summary>
    /// Ticks one unit's checkbox in the plan's own text, changing nothing else.
    /// <para>
    /// A line edit rather than a re-render, and the distinction is the whole reason this method
    /// exists beside <see cref="ToMarkdown"/>. Re-rendering would renumber headings, normalise
    /// spacing and rewrite the developer's own formatting every time the harness ticked a box -
    /// a diff nobody asked for, on a file somebody else owns. Ticking touches one character.
    /// </para>
    /// <para>
    /// The slug may name either level. A task's box is the <c>**Estimated time:**</c> line and a
    /// subtask's is its <c>**Steps:**</c> line, so the two are found by different patterns and a
    /// subtask can never tick its parent by accident.
    /// </para>
    /// </summary>
    /// <param name="markdown">The plan's current text.</param>
    /// <param name="slug">The unit to tick, by effective slug.</param>
    /// <returns>The updated text, or the original when the unit was not found or already ticked.</returns>
    public static string Tick(string markdown, string slug)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        string newLine = markdown.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        // Walk the same way Parse does, so "which unit is this line in" cannot answer differently
        // in the two places. Tracking the heading rather than searching for the slug means a plan
        // whose body quotes another unit's marker still ticks the right box.
        int checkboxLine = -1;

        string taskTitle = string.Empty;
        string taskSlug = string.Empty;
        int taskCheckbox = -1;

        string subtaskTitle = string.Empty;
        string subtaskSlug = string.Empty;
        int subtaskCheckbox = -1;
        bool inSubtask = false;
        bool subtaskBodyStarted = false;

        void CloseSubtask()
        {
            if (inSubtask && checkboxLine < 0 && Matches(subtaskSlug, subtaskTitle, slug))
            {
                checkboxLine = subtaskCheckbox;
            }

            inSubtask = false;
            subtaskBodyStarted = false;
            subtaskSlug = string.Empty;
            subtaskTitle = string.Empty;
            subtaskCheckbox = -1;
        }

        void CloseTask()
        {
            CloseSubtask();

            if (taskTitle.Length > 0 && checkboxLine < 0 && Matches(taskSlug, taskTitle, slug))
            {
                checkboxLine = taskCheckbox;
            }

            taskSlug = string.Empty;
            taskTitle = string.Empty;
            taskCheckbox = -1;
        }

        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];

            if (SubtaskHeadingPattern().Match(line) is { Success: true } subHeading &&
                taskTitle.Length > 0 &&
                OpensSubtask(lines, index))
            {
                CloseSubtask();
                inSubtask = true;
                subtaskTitle = subHeading.Groups["title"].Value.Trim();
                continue;
            }

            if (TaskHeadingPattern().Match(line) is { Success: true } heading)
            {
                CloseTask();
                taskTitle = heading.Groups["title"].Value.Trim();
                continue;
            }

            if (taskTitle.Length == 0)
            {
                continue;
            }

            if (SlugCommentPattern().Match(line) is { Success: true } marker)
            {
                if (inSubtask)
                {
                    if (subtaskSlug.Length == 0)
                    {
                        subtaskSlug = marker.Groups["slug"].Value.Trim();
                    }
                }
                else if (taskSlug.Length == 0)
                {
                    taskSlug = marker.Groups["slug"].Value.Trim();
                }

                continue;
            }

            if (inSubtask)
            {
                if (subtaskCheckbox < 0 && !subtaskBodyStarted && SubtaskBudgetPattern().IsMatch(line))
                {
                    subtaskCheckbox = index;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    subtaskBodyStarted = true;
                }

                continue;
            }

            if (taskCheckbox < 0 && EstimatePattern().IsMatch(line))
            {
                taskCheckbox = index;
            }
        }

        CloseTask();

        if (checkboxLine < 0)
        {
            return markdown;
        }

        lines[checkboxLine] = TickPattern().Replace(lines[checkboxLine], "${lead}[x]", 1);
        return string.Join(newLine, lines);

        static bool Matches(string unitSlug, string title, string wanted) =>
            string.Equals(
                unitSlug.Length > 0 ? unitSlug : Slugify(title),
                wanted,
                StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The <c>--filter</c> expression inside an oracle command line, or null when it carries none.
    /// <para>
    /// Only the filter is taken, never the whole command. Shared by both levels so a subtask's
    /// oracle cannot be interpreted more loosely than a task's.
    /// </para>
    /// </summary>
    /// <param name="oracle">The oracle line's value.</param>
    internal static string? FilterFrom(string oracle)
    {
        if (string.IsNullOrWhiteSpace(oracle))
        {
            return null;
        }

        Match match = FilterPattern().Match(oracle);
        if (!match.Success)
        {
            return null;
        }

        string value = match.Groups["filter"].Value.Trim().Trim('"', '\'').Trim();
        return value.Length > 0 ? value : null;
    }

    /// <summary>
    /// A kebab-case identifier derived from a title - the fallback slug for a plan written before
    /// the marker existed. Character for character what GlassContext's <c>Slugify</c> does, so a
    /// v1 plan gets the same key on both sides.
    /// </summary>
    /// <param name="title">The task title.</param>
    public static string Slugify(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        StringBuilder text = new(title.Length);
        foreach (char character in title.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character))
            {
                text.Append(character);
            }
            else if (text.Length > 0 && text[^1] != '-')
            {
                text.Append('-');
            }
        }

        string slug = text.ToString().Trim('-');
        const int MaxLength = 48;

        return slug.Length > MaxLength ? slug[..MaxLength].TrimEnd('-') : slug;
    }

    /// <summary>
    /// Whether a <c>###</c> heading opens a subtask, or is just a section heading in a document
    /// that happens to use one.
    /// <para>
    /// A subtask always carries a checkbox line and usually a slug marker; a prose section
    /// ("### Acceptance", "### The contract") carries neither, and a checklist item under one
    /// does not match either — the budget line is a checkbox and nothing else, so
    /// <c>- [ ] the tests pass</c> is prose while <c>- [ ]</c> is a subtask's box.
    /// </para>
    /// <para>
    /// Worth the lookahead: promoting a prose heading to a subtask hands a runner a unit with no
    /// oracle, which it would then run and report as needing a human decision. Under-detecting
    /// costs nothing — the heading stays in the description and round-trips as what it is.
    /// </para>
    /// </summary>
    private static bool OpensSubtask(string[] lines, int index)
    {
        for (int i = index + 1; i < lines.Length; i++)
        {
            if (lines[i].StartsWith('#'))
            {
                return false;   // the next heading, having found nothing
            }

            if (SlugCommentPattern().IsMatch(lines[i]) || SubtaskBudgetPattern().IsMatch(lines[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> TrimBlankEdges(List<string> lines)
    {
        int start = 0;
        int end = lines.Count - 1;

        while (start <= end && string.IsNullOrWhiteSpace(lines[start]))
        {
            start++;
        }

        while (end >= start && string.IsNullOrWhiteSpace(lines[end]))
        {
            end--;
        }

        return start > end ? [] : lines.GetRange(start, end - start + 1);
    }

    private static List<string> TrimTrailingBlanks(List<string> lines)
    {
        int end = lines.Count - 1;
        while (end >= 0 && string.IsNullOrWhiteSpace(lines[end]))
        {
            end--;
        }

        return end < 0 ? [] : lines.GetRange(0, end + 1);
    }

    /// <summary>`## 7. Title` - the number is optional, so a hand-written plan still parses.</summary>
    [GeneratedRegex(@"^##\s+(?:(?<number>\d+)\.\s*)?(?<title>.+?)\s*$")]
    private static partial Regex TaskHeadingPattern();

    /// <summary>`### 7.2 Title` - the `N.M` number is optional, like the task number.</summary>
    [GeneratedRegex(@"^###\s+(?:(?<number>\d+(?:\.\d+)*)\.?\s+)?(?<title>.+?)\s*$")]
    private static partial Regex SubtaskHeadingPattern();

    [GeneratedRegex(@"<!--\s*task:(?<slug>[A-Za-z0-9._-]+)\s*-->")]
    private static partial Regex SlugCommentPattern();

    /// <summary>`- [x] **Estimated time:** 2h · **Steps:** ~12`</summary>
    [GeneratedRegex(
        @"^\s*[-*]\s*\[(?<mark>[^\]]?)\]\s*\*\*Estimated time:\*\*\s*(?<estimate>[^·|]*?)\s*(?:[·|]\s*\*\*Steps:\*\*\s*~?(?<steps>\d+)\s*)?$",
        RegexOptions.IgnoreCase)]
    private static partial Regex EstimatePattern();

    /// <summary>`- [x] **Steps:** ~8` - a subtask's checkbox, priced in steps and never in hours.</summary>
    [GeneratedRegex(
        @"^\s*[-*]\s*\[(?<mark>[^\]]?)\]\s*(?:\*\*Steps:\*\*\s*~?(?<steps>\d+)\s*)?$",
        RegexOptions.IgnoreCase)]
    private static partial Regex SubtaskBudgetPattern();

    [GeneratedRegex(@"^\s*\*\*Oracle:\*\*\s*(?<oracle>.+?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex OraclePattern();

    [GeneratedRegex(@"^\s*\*\*Target files:\*\*\s*(?<files>.+?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TargetFilesPattern();

    /// <summary>The checkbox itself, so ticking replaces one bracketed character and nothing else.</summary>
    [GeneratedRegex(@"(?<lead>^\s*[-*]\s*)\[[^\]]?\]")]
    private static partial Regex TickPattern();

    /// <summary>`--filter X` or `--filter "A|B"` inside an oracle command line.</summary>
    [GeneratedRegex(@"--filter[=\s]+(?<filter>""[^""]+""|'[^']+'|\S+)", RegexOptions.IgnoreCase)]
    internal static partial Regex FilterPattern();
}
