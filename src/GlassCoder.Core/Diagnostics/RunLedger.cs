using System.Globalization;
using System.Text;

namespace GlassCoder.Core.Diagnostics;

/// <summary>
/// A factual account of what a run actually executed, for the sentence a person reads at the end
/// of it.
/// <para>
/// Every consequence in this harness is keyed to the loop and none to the report. The critics
/// judge the diff, the ladder judges the tree, and nothing at all judges the sentence the operator
/// is left with - so run <c>60f02f2c</c> ended two of its five runs on a report contradicted by
/// facts the harness was holding at that moment. Step 2 reported "3 trials" over one execution,
/// one cache hit and a <c>build</c>; step 3 of the run after it reported a trial table and "the
/// app is stable" over three launches that typed nothing into the window. Both contradicting facts
/// existed: <c>ToolInvocation.ServedFromCache</c>, whose only reader was the progress sentry's
/// streak counter, and <c>RuntimeEvidence</c>'s typed-into-it flag, which reached the completion
/// panel and stopped. Each cost the operator a whole run to discover.
/// </para>
/// <para>
/// <strong>A statement of record, never a gate.</strong> This does not refuse a claim, contradict
/// one, or reach the model mid-run: it counts three things and says what they were. This
/// repository has twice paid for gates that would not concede, and a ledger that argued would be
/// a third.
/// </para>
/// <para>
/// Counted from both doors, on <c>RunProgressSentry</c>'s precedent: the model's own
/// <c>run_tests</c> call and the ladder's climb after an applied change are the same event, and
/// the prompt tells the model not to make the first, so a ledger keyed to tool calls alone would
/// report zero executions for a run whose tests ran a dozen times.
/// </para>
/// </summary>
public sealed class RunLedger
{
    /// <summary>The tool whose calls run a suite. The ladder's climbs arrive by the other door.</summary>
    private const string RunTestsTool = "run_tests";

    private int _testsExecuted;
    private int _testsReused;
    private int _launches;
    private int _launchesDrivingInput;
    private int _launchesReused;
    private int _editsApplied;

    /// <summary>Test suites this run set going, cache hits included.</summary>
    public int TestsExecuted => _testsExecuted;

    /// <summary>How many of those were the previous execution's result, repeated.</summary>
    public int TestsServedFromCache => _testsReused;

    /// <summary>Applications this run started, reused answers included.</summary>
    public int Launches => _launches;

    /// <summary>How many of those typed into a control or pressed one.</summary>
    public int LaunchesDrivingInput => _launchesDrivingInput;

    /// <summary>How many were the previous launch's answer, repeated.</summary>
    public int LaunchesServedFromCache => _launchesReused;

    /// <summary>Edits this run wrote to the tree and kept.</summary>
    public int EditsApplied => _editsApplied;

    /// <summary>
    /// Counts one <c>run_tests</c> call the model made.
    /// </summary>
    /// <param name="servedFromCache">Whether the answer was the last execution's, repeated.</param>
    public void ObserveTestCall(bool servedFromCache)
    {
        _testsExecuted++;
        if (servedFromCache)
        {
            _testsReused++;
        }
    }

    /// <summary>
    /// Counts one climb of the ladder that reached a rung which ran a suite. A climb that skipped
    /// the rung, or ran it over a workspace with no test to run, executed nothing and is not
    /// counted - the same distinction <c>VerificationReport.TestRun</c> already draws.
    /// </summary>
    /// <param name="servedFromCache">Whether the suite's result was reused rather than re-run.</param>
    public void ObserveClimb(bool servedFromCache) => ObserveTestCall(servedFromCache);

    /// <summary>
    /// Takes the launch tally from <c>RuntimeEvidence</c>, which is the organ that sees every
    /// launch this run made - the reused answers included, since it is what serves them.
    /// </summary>
    /// <param name="launches">Launches the run asked for.</param>
    /// <param name="drivingInput">How many typed into a control or pressed one.</param>
    /// <param name="servedFromCache">How many were a remembered answer rather than a new start.</param>
    public void RecordLaunches(int launches, int drivingInput, int servedFromCache)
    {
        _launches = launches;
        _launchesDrivingInput = drivingInput;
        _launchesReused = servedFromCache;
    }

    /// <summary>How many changes the run wrote and kept, read from the change log at the end.</summary>
    public void RecordEditsApplied(int applied) => _editsApplied = applied;

    /// <summary>Whether this tool call is a suite execution rather than a listing of one.</summary>
    /// <param name="toolName">The tool as called.</param>
    /// <param name="arguments">The arguments the model sent, for the discovery flag.</param>
    public static bool IsTestExecution(string toolName, IReadOnlyDictionary<string, object?>? arguments) =>
        string.Equals(toolName, RunTestsTool, StringComparison.Ordinal) && !IsTrue(arguments, "listOnly");

    /// <summary>
    /// The ledger as one line, or null when the run did none of these things - a run that read
    /// files and answered a question has nothing to declare, and three zeroes would be noise
    /// rather than record.
    /// </summary>
    public string? Describe()
    {
        List<string> parts = [];

        if (_testsExecuted > 0)
        {
            parts.Add(_testsReused == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{_testsExecuted} test {Runs(_testsExecuted)}")
                : string.Create(CultureInfo.InvariantCulture,
                    $"{_testsExecuted} test {Runs(_testsExecuted)} ({_testsReused} served from cache, " +
                    $"{_testsExecuted - _testsReused} new)"));
        }

        if (_launches > 0)
        {
            StringBuilder launches = new();
            launches.Append(CultureInfo.InvariantCulture, $"{_launches} launch{(_launches == 1 ? string.Empty : "es")}");
            launches.Append(_launchesDrivingInput == 0
                ? ", none of which typed into the window"
                : string.Create(CultureInfo.InvariantCulture,
                    $", {_launchesDrivingInput} of which typed into the window"));

            if (_launchesReused > 0)
            {
                launches.Append(CultureInfo.InvariantCulture,
                    $" ({_launchesReused} served from cache)");
            }

            parts.Add(launches.ToString());
        }

        if (_editsApplied > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture,
                $"{_editsApplied} edit{(_editsApplied == 1 ? string.Empty : "s")} applied"));
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private static string Runs(int count) => count == 1 ? "execution" : "executions";

    /// <summary>
    /// Whether a boolean argument the model sent is set. Models send these as a JSON boolean, as
    /// the string "true", and as a <see cref="bool"/> when a test calls the tool directly, and all
    /// three have been seen in this repository's own logs.
    /// </summary>
    private static bool IsTrue(IReadOnlyDictionary<string, object?>? arguments, string name) =>
        arguments is not null &&
        arguments.TryGetValue(name, out object? value) &&
        value switch
        {
            bool flag => flag,
            string text => bool.TryParse(text, out bool parsed) && parsed,
            System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.True } => true,
            _ => false,
        };
}
