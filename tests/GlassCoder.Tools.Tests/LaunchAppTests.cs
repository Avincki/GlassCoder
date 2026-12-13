using GlassCoder.Tools.Build;
using GlassCoder.Tools.Changes;
using GlassCoder.Tools.Processes;
using GlassCoder.Tools.Registry;
using GlassCoder.TestSupport;

namespace GlassCoder.Tools.Tests;

/// <summary>
/// The runtime evidence a completion critique keeps asking for (workplan task 71).
/// <para>
/// Twice a panel has refused finished work for want of proof that the application runs, and twice
/// the model had no way to produce any. The property that matters here is the inversion: for a
/// desktop application, <em>still running</em> at the timeout is the success case, and exiting
/// immediately is the failure. A tool that read those the usual way round would report every
/// working WPF app as a failure and every instant crash as a pass.
/// </para>
/// </summary>
public sealed class LaunchAppTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();

    public LaunchAppTests() => _workspace.WriteFile("src/App/App.csproj", "<Project />");

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task An_app_still_running_at_the_timeout_counts_as_started()
    {
        // A WPF application does not exit on its own. Surviving the window is the evidence.
        FakeProcessRunner runner = new();
        runner.EnqueueTimedOut();

        ToolObservation<LaunchAppResult> observation = await Tool(runner)
            .LaunchAsync("src/App/App.csproj", timeoutSeconds: 3);

        observation.Ok.ShouldBeTrue();
        observation.Data!.Started.ShouldBeTrue();
        observation.Data.StayedUp.ShouldBeTrue();
        observation.Summary.ShouldContain("still running");

        // And it does not claim more than it saw: the window is the operator's to judge.
        observation.Summary.ShouldContain("operator's Run app");
    }

    [Fact]
    public async Task An_app_that_crashes_on_startup_is_reported_as_a_failure()
    {
        FakeProcessRunner runner = new();
        runner.Enqueue(134, standardError: "Unhandled exception. System.NullReferenceException");

        ToolObservation<LaunchAppResult> observation = await Tool(runner)
            .LaunchAsync("src/App/App.csproj");

        observation.Data!.Started.ShouldBeFalse();
        observation.Summary.ShouldContain("exited 134");
        observation.Summary.ShouldContain("NullReferenceException");

        // The observation is ok - this is information, like a red suite - but the outcome is not.
        observation.Ok.ShouldBeTrue();
        observation.OutcomeOk.ShouldBeFalse();
    }

    [Fact]
    public async Task A_console_app_that_exits_cleanly_is_started_too()
    {
        FakeProcessRunner runner = new();
        runner.Enqueue(0);

        ToolObservation<LaunchAppResult> observation = await Tool(runner)
            .LaunchAsync("src/App/App.csproj");

        observation.Data!.Started.ShouldBeTrue();
        observation.Data.StayedUp.ShouldBeFalse();
        observation.Summary.ShouldContain("exited 0");
    }

    [Fact]
    public async Task A_directory_holding_one_runnable_project_is_launched()
    {
        // Occurrence four of a one-step refusal: ae72c5ad step 10, dd11ef7c step 19, 457867c7
        // step 24, and the same shape as MSB1011 in dbaa0580's build. A directory with exactly one
        // executable project in it is not ambiguous.
        _workspace.WriteFile(
            "src/App/App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>");

        FakeProcessRunner runner = new();
        runner.EnqueueTimedOut();

        ToolObservation<LaunchAppResult> observation = await Tool(runner).LaunchAsync("src/App");

        observation.Ok.ShouldBeTrue();
        observation.Data!.Path.ShouldEndWith("App.csproj", Case.Insensitive);
        runner.Requests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_directory_holding_several_runnable_projects_still_refuses_and_names_them()
    {
        _workspace.WriteFile(
            "src/App/One.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>");
        _workspace.WriteFile(
            "src/App/Two.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>");

        ToolObservation<LaunchAppResult> observation = await Tool(new FakeProcessRunner())
            .LaunchAsync("src/App");

        observation.Ok.ShouldBeFalse();
        observation.Error!.Hint.ShouldNotBeNull().ShouldContain("One.csproj");
        observation.Error.Hint.ShouldContain("Two.csproj");
    }

    [Fact]
    public async Task A_directory_with_nothing_runnable_says_that_rather_than_naming_a_tool()
    {
        // The library case. Pointing at list_projects here sends the model to a tool that will
        // list projects none of which can be launched - the answer belongs in this message.
        _workspace.WriteFile("src/App/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        ToolObservation<LaunchAppResult> observation = await Tool(new FakeProcessRunner())
            .LaunchAsync("src/App");

        observation.Ok.ShouldBeFalse();
        observation.Error!.Hint.ShouldNotBeNull().ShouldContain("no project that produces an executable");
    }

    [Fact]
    public async Task The_timeout_is_bounded_however_it_is_asked_for()
    {
        // A hung application must cost one step, never a run.
        FakeProcessRunner runner = new();
        runner.EnqueueTimedOut();

        await Tool(runner).LaunchAsync("src/App/App.csproj", timeoutSeconds: 99_999);

        TimeSpan timeout = runner.Requests.Single().Timeout.ShouldNotBeNull();
        timeout.ShouldBeLessThanOrEqualTo(TimeSpan.FromSeconds(120));
    }

    /// <summary>
    /// The last step that makes this task worth building: the panel that asked for runtime
    /// evidence reads the verification summary, not tool observations, so a launch that stopped at
    /// the transcript would answer the refutation everywhere except where it is made.
    /// </summary>
    [Fact]
    public async Task What_the_launch_showed_is_kept_for_the_completion_critique()
    {
        RuntimeEvidence evidence = new();
        FakeProcessRunner runner = new();
        runner.EnqueueTimedOut();

        evidence.Latest.ShouldBeNull();

        await new LaunchAppTool(runner, _workspace.Guard("src"), evidence)
            .LaunchAsync("src/App/App.csproj", timeoutSeconds: 2);

        evidence.Latest.ShouldNotBeNull().ShouldContain("Runtime: ok");
    }

    [Fact]
    public async Task A_failed_launch_is_kept_as_a_failure()
    {
        RuntimeEvidence evidence = new();
        FakeProcessRunner runner = new();
        runner.Enqueue(1, standardError: "boom");

        await new LaunchAppTool(runner, _workspace.Guard("src"), evidence)
            .LaunchAsync("src/App/App.csproj");

        evidence.Latest.ShouldNotBeNull().ShouldContain("Runtime: FAILED");
    }

    /// <summary>
    /// The saving this is for: a desktop application draws its window in a second or two, and the
    /// tool used to sit out the whole ten regardless. Ten seconds a launch, every launch.
    /// </summary>
    [Fact]
    public async Task A_window_is_better_evidence_than_surviving_the_clock_and_arrives_sooner()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady(TimeSpan.FromSeconds(1.4));

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true))
            .LaunchAsync("src/App/App.csproj", timeoutSeconds: 10);

        observation.Data!.ShowedWindow.ShouldBeTrue();
        observation.Data.Started.ShouldBeTrue();
        observation.Data.StayedUp.ShouldBeTrue();
        observation.OutcomeOk.ShouldBeTrue();
        observation.Summary.ShouldContain("drew a window");

        // And it still refuses to claim the window is correct - only that there is one.
        observation.Summary.ShouldContain("needs eyes on it");
    }

    [Fact]
    public async Task The_built_executable_is_launched_directly_so_the_window_has_an_owner()
    {
        // Under `dotnet run` the window belongs to a grandchild and MainWindowHandle stays zero,
        // so the polling would report "no window" for an application that drew one immediately.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        await Tool(runner, new StubWindows(true)).LaunchAsync("src/App/App.csproj");

        ProcessRunRequest request = runner.Requests.Single();
        request.FileName.ShouldEndWith("App.exe");
        request.Arguments.ShouldBeEmpty();
        request.ReadyWhen.ShouldNotBeNull();
    }

    [Fact]
    public async Task An_app_that_stays_up_without_ever_drawing_anything_says_exactly_that()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueTimedOut();

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(false))
            .LaunchAsync("src/App/App.csproj", timeoutSeconds: 4);

        observation.Data!.ShowedWindow.ShouldBeFalse();
        observation.Data.StayedUp.ShouldBeTrue();
        observation.Summary.ShouldContain("never drew a window");
    }

    /// <summary>
    /// Watched-and-saw-nothing and never-looked are different facts, and only one of them is
    /// evidence against the change. With no executable to launch there is nothing to watch, so
    /// the tool falls back to what task 71 shipped and says no more than it did.
    /// </summary>
    [Fact]
    public async Task With_no_executable_to_find_it_neither_watches_nor_claims_to_have()
    {
        FakeProcessRunner runner = new();
        runner.EnqueueTimedOut();

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true))
            .LaunchAsync("src/App/App.csproj", timeoutSeconds: 4);

        runner.Requests.Single().ReadyWhen.ShouldBeNull();
        observation.Summary.ShouldNotContain("never drew a window");
        observation.Summary.ShouldContain("still running");
    }

    // ── The probe (the rung above "a window drew") ──

    [Fact]
    public async Task What_the_probe_reads_out_of_the_window_reaches_the_summary()
    {
        // The whole point of the rung: run ae72c5ad shipped a converter whose arithmetic nothing
        // had ever exercised, and three critics refuted it for exactly that. A readback of the
        // other box after typing into the first is the evidence they were asking for.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady(TimeSpan.FromSeconds(0.7));
        StubProbe probe = new(readsBack: "212");

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true), probe)
            .LaunchAsync("src/App/App.csproj", timeoutSeconds: 10, probe: "Celsius=100; Convert!; Fahrenheit?");

        probe.Steps.Count.ShouldBe(3);
        probe.ProcessId.ShouldBe(runner.ReadyProcessId, "the probe must look at the process that drew the window");
        observation.Summary.ShouldContain("Fahrenheit? → \"212\"");

        // And the hedge stands down: it is true of a launch that only watched, and an understatement
        // over a readback of the very field the refutation was about.
        observation.Summary.ShouldNotContain("needs eyes on it");
    }

    [Fact]
    public async Task A_probe_that_reads_nothing_leaves_the_hedge_where_it_was()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true), new StubProbe(null))
            .LaunchAsync("src/App/App.csproj", probe: "Missing?");

        observation.Summary.ShouldContain("needs eyes on it");
        observation.Summary.ShouldContain("no element by that name");
    }

    [Fact]
    public async Task A_host_with_no_probe_says_so_rather_than_implying_there_was_nothing_to_see()
    {
        // Watched-and-saw-nothing against never-looked, one level up: the console host has no UI
        // Automation to offer, and a silent launch would read as a window with nothing in it.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true))
            .LaunchAsync("src/App/App.csproj", probe: "Fahrenheit?");

        observation.Summary.ShouldContain("No UI probe is available");
        observation.Summary.ShouldContain("needs eyes on it");
    }

    [Fact]
    public async Task A_launch_that_asked_for_nothing_reads_the_window_anyway()
    {
        // Run dd11ef7c: the probe existed, the goal was two values agreeing, and launch_app was
        // called with two arguments - so the harness said a window drew while the window said 0
        // beside 0. A capability the model must elect is advice; this is the mechanism.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();
        StubProbe probe = new("0");

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true), probe)
            .LaunchAsync("src/App/App.csproj");

        probe.Steps.ShouldBeEmpty("nothing was typed and nothing was clicked");
        probe.SweptProcessId.ShouldBe(runner.ReadyProcessId);
        observation.Summary.ShouldContain("Window: CelsiusTextBox? → \"0\"");
    }

    [Fact]
    public async Task A_capped_sweep_says_how_much_of_the_window_it_left_out()
    {
        // Run a043c983: a calculator with twenty controls, a sweep that printed ten, and three
        // critics refuting 3/3 that the window "does not include the required buttons" - which
        // is what a list that does not declare its own cap shows.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> observation =
            await Tool(runner, new StubWindows(true), new StubProbe("0") { WindowHolds = 20 })
                .LaunchAsync("src/App/App.csproj");

        observation.Summary.ShouldContain("Window: CelsiusTextBox? → \"0\" (1 of 20 shown).");
    }

    [Fact]
    public async Task A_sweep_that_read_the_whole_window_adds_nothing()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true), new StubProbe("0"))
            .LaunchAsync("src/App/App.csproj");

        observation.Summary.ShouldContain("Window: CelsiusTextBox? → \"0\".");
        observation.Summary.ShouldNotContain("shown)");
    }

    [Fact]
    public void A_sweep_whose_count_stopped_early_says_at_least()
    {
        UiSweep sweep = new([new UiProbeReading("A?", Ok: true, Saw: "1", Problem: null)], 200, FoundIsFloor: true);

        sweep.Dropped().ShouldBe(" (1 of at least 200 shown)");
    }

    [Fact]
    public void A_button_is_stated_as_a_button_and_not_as_something_typed_or_read()
    {
        // The same run: <Button Content="7"/> reached the report as `Text#4 → "7"`, a label. A
        // button is reported as what it is, once, and never in the words of a step that typed.
        UiProbeReading button = new("the \"7\" button", Ok: true, Saw: null, Problem: null) { Stated = true };
        UiProbeReading clipped = button with { Note = "outside the window" };

        button.Describe().ShouldBe("the \"7\" button");
        clipped.Describe().ShouldBe("the \"7\" button (outside the window)");
    }

    [Fact]
    public async Task Asking_a_question_does_not_switch_the_sweep_off()
    {
        // Run 457867c7 typed into one box at steps 35-37 and never looked at the rest of a window
        // it had rewritten twice, because asking suppressed the sweep. The launches where the
        // window had changed most were the launches that read least of it.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();
        StubProbe probe = new("212");

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true), probe)
            .LaunchAsync("src/App/App.csproj", probe: "Celsius=100; Fahrenheit?");

        probe.Steps.Count.ShouldBe(2, "the asked-for script still runs");
        probe.SweptProcessId.ShouldBe(runner.ReadyProcessId, "and the window is read as well");

        observation.Summary.ShouldContain("Probe: Celsius=100");
        observation.Summary.ShouldContain("Window: CelsiusTextBox?");
        observation.Summary.ShouldContain("the whole window after that input");
    }

    [Fact]
    public async Task A_step_that_typed_does_not_report_as_a_reading()
    {
        // Step 35 of run 457867c7 read "CelsiusTextBox=0 ok; FahrenheitTextBox=32 ok" - two writes,
        // no evidence, in the same shape as a readback that proved something.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true), new StubProbe("212"))
            .LaunchAsync("src/App/App.csproj", probe: "Celsius=100");

        observation.Summary.ShouldContain("typed, not read back");
        observation.Summary.ShouldNotContain("Celsius=100 ok");
    }

    [Fact]
    public async Task A_window_read_at_rest_does_not_claim_the_window_is_right()
    {
        // The overclaim this repository keeps paying for, one step ahead of it. A sweep says what
        // the boxes hold before anything was typed; that is the defect on dd11ef7c, not evidence
        // against it. The hedge narrows to what is actually missing, which is answerable in one
        // step with a probe.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> swept = await Tool(runner, new StubWindows(true), new StubProbe("0"))
            .LaunchAsync("src/App/App.csproj");

        swept.Summary.ShouldContain("nothing was typed into it");
        swept.Summary.ShouldNotContain("needs eyes on it");

        // And an asked-for probe, which did type, drops the hedge entirely.
        FakeProcessRunner second = new();
        second.EnqueueReady();

        ToolObservation<LaunchAppResult> driven = await Tool(second, new StubWindows(true), new StubProbe("212"))
            .LaunchAsync("src/App/App.csproj", probe: "Celsius=100; Fahrenheit?");

        driven.Summary.ShouldNotContain("nothing was typed into it");
        driven.Summary.ShouldNotContain("needs eyes on it");
    }

    /// <summary>
    /// The refusal names the way out (workplan task 70) - and so does an observation that
    /// succeeded (workplan task 88).
    /// <para>
    /// Six launches across the five runs of 2026-08-26 read the hedge above. It states the gap and
    /// withholds the remedy, and the capability to close it had shipped 33 steps earlier; the
    /// window was finally driven only after the operator typed the words "with random numbers".
    /// The example stays in placeholders on purpose: run 457867c7 was sent <c>Box=0</c>, got
    /// nothing back, and wrote two x:Name attributes into shipped markup to make the harness's
    /// example true.
    /// </para>
    /// </summary>
    [Fact]
    public async Task The_no_input_hedge_names_the_probe_that_would_answer_it()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> swept = await Tool(runner, new StubWindows(true), new StubProbe("0"))
            .LaunchAsync("src/App/App.csproj");

        string summary = swept.Summary.ShouldNotBeNull();
        summary.ShouldContain("nothing was typed into it");
        summary.ShouldContain("probe:");
        summary.ShouldContain("<name>=12");
        summary.ShouldContain("<name>!");
        summary.ShouldContain("<name>?");

        // Named as an invitation to a second launch, not as an apology for this one.
        summary.ShouldContain("launch it again");
    }

    /// <summary>
    /// Whether a launch drove the window, on the payload rather than only in its prose - the run
    /// ledger counts it, and a count read out of a sentence is keyed on wording the sentence is
    /// free to change.
    /// </summary>
    [Fact]
    public async Task The_payload_says_whether_this_launch_drove_the_window()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> watched = await Tool(runner, new StubWindows(true), new StubProbe("0"))
            .LaunchAsync("src/App/App.csproj");

        watched.Data.ShouldNotBeNull().DroveInput.ShouldBeFalse();

        FakeProcessRunner second = new();
        second.EnqueueReady();

        ToolObservation<LaunchAppResult> driven = await Tool(second, new StubWindows(true), new StubProbe("212"))
            .LaunchAsync("src/App/App.csproj", probe: "Celsius=100; Fahrenheit?");

        driven.Data.ShouldNotBeNull().DroveInput.ShouldBeTrue();
    }

    [Fact]
    public async Task A_host_with_no_probe_still_launches_and_still_says_it_read_nothing()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true))
            .LaunchAsync("src/App/App.csproj");

        runner.Requests.Single().OnReady.ShouldBeNull("there is nothing to attach");
        observation.Data!.Started.ShouldBeTrue();
        observation.Summary.ShouldContain("No UI probe is available");
        observation.Summary.ShouldContain("needs eyes on it");
    }

    [Fact]
    public async Task A_probe_that_throws_does_not_turn_a_launch_that_worked_into_a_failure()
    {
        // The tool is holding a live application it is about to kill. A probe that falls over is a
        // piece of missing evidence, never a failed launch - and the process still gets stopped.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true), new ThrowingProbe())
            .LaunchAsync("src/App/App.csproj", probe: "Fahrenheit?");

        observation.Ok.ShouldBeTrue();
        observation.Data!.Started.ShouldBeTrue();
        observation.Summary.ShouldContain("drew a window");
    }

    [Fact]
    public async Task The_probe_is_kept_for_the_completion_critique_with_everything_else()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        RuntimeEvidence evidence = new();
        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        await new LaunchAppTool(runner, _workspace.Guard("src"), evidence, new StubWindows(true), new StubProbe("212"))
            .LaunchAsync("src/App/App.csproj", probe: "Fahrenheit?");

        evidence.Latest.ShouldNotBeNull().ShouldContain("→ \"212\"");
    }

    [Fact]
    public async Task Every_launch_is_kept_for_the_panel_and_a_repeat_is_kept_once()
    {
        // Run 457867c7 demonstrated three input/output pairs at steps 35-37 and the panel that
        // judged it was handed the last one, because this was a slot rather than a list.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        RuntimeEvidence evidence = new();
        ChangeLog changes = new();
        FakeProcessRunner runner = new();
        runner.EnqueueReady().EnqueueReady().EnqueueReady();

        LaunchAppTool tool = new(
            runner, _workspace.Guard("src"), evidence, new StubWindows(true), new StubProbe("212"), changes);

        await tool.LaunchAsync("src/App/App.csproj", probe: "Celsius=100; Fahrenheit?");
        await tool.LaunchAsync("src/App/App.csproj", probe: "Fahrenheit=212; Celsius?");

        // The same launch again, over an unchanged tree: served from the memo, and it must not
        // arrive in the evidence a second time.
        await tool.LaunchAsync("src/App/App.csproj", probe: "Fahrenheit=212; Celsius?");

        string kept = evidence.Latest.ShouldNotBeNull();
        kept.ShouldContain("Celsius=100");
        kept.ShouldContain("Fahrenheit=212");
        kept.Split(Environment.NewLine).Length.ShouldBe(2, "two launches, and the repeat is not a third");
    }

    // ── A launch that cannot show anything new ──

    [Fact]
    public async Task The_same_launch_over_an_unchanged_tree_is_answered_rather_than_re_run()
    {
        // Run ae72c5ad, step 15: refuted at step 14, the model re-issued step 12's launch and got
        // a byte-identical string back. The launch was not wrong, it was spent - and nothing said so.
        ChangeLog changes = new();
        RuntimeEvidence evidence = new();
        FakeProcessRunner runner = new();
        runner.EnqueueTimedOut();

        LaunchAppTool tool = new(runner, _workspace.Guard("src"), evidence, null, null, changes);

        await tool.LaunchAsync("src/App/App.csproj", timeoutSeconds: 2);
        ToolObservation<LaunchAppResult> second = await tool.LaunchAsync("src/App/App.csproj", timeoutSeconds: 2);

        runner.Requests.Count.ShouldBe(1, "the second launch had nothing new to find out");
        second.Reused.ShouldBeTrue("the sentry counts this flag, and it is how a repeat becomes visible");
        second.Summary.ShouldContain("cannot show anything new");
        second.Data!.Started.ShouldBeTrue("a reused answer is still the answer");
    }

    [Fact]
    public async Task A_launch_after_an_applied_change_runs_for_real()
    {
        ChangeLog changes = new();
        FakeProcessRunner runner = new();
        runner.EnqueueTimedOut().EnqueueTimedOut();

        LaunchAppTool tool = new(runner, _workspace.Guard("src"), new RuntimeEvidence(), null, null, changes);

        await tool.LaunchAsync("src/App/App.csproj", timeoutSeconds: 2);

        CodeChange change = changes.Propose("src/App/MainWindow.xaml", "edit_file", "before", "after");
        changes.Update(change.Id, ChangeStatus.Applied);

        ToolObservation<LaunchAppResult> second = await tool.LaunchAsync("src/App/App.csproj", timeoutSeconds: 2);

        runner.Requests.Count.ShouldBe(2);
        second.Reused.ShouldBeFalse();
    }

    [Fact]
    public async Task Asking_the_window_a_different_question_is_a_different_launch()
    {
        // The tree is unchanged, but a probe that reads a different field reads a different fact -
        // and reusing the previous answer would report on a control nobody asked about.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady().EnqueueReady();

        LaunchAppTool tool = new(
            runner, _workspace.Guard("src"), new RuntimeEvidence(), new StubWindows(true), new StubProbe("212"), new ChangeLog());

        await tool.LaunchAsync("src/App/App.csproj", probe: "Celsius=100; Fahrenheit?");
        ToolObservation<LaunchAppResult> second = await tool.LaunchAsync("src/App/App.csproj", probe: "Celsius=0; Fahrenheit?");

        runner.Requests.Count.ShouldBe(2);
        second.Reused.ShouldBeFalse();
    }

    /// <summary>
    /// A window nobody typed into is a fact the completion panel needs and could not previously
    /// see (run 31983adb, where a bare sweep was accepted 3/3 as proof the button worked).
    /// </summary>
    [Fact]
    public async Task A_launch_that_only_swept_leaves_the_window_untouched()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();
        RuntimeEvidence evidence = new();

        LaunchAppTool tool = new(
            runner, _workspace.Guard("src"), evidence, new StubWindows(true), new StubProbe("212"), new ChangeLog());

        await tool.LaunchAsync("src/App/App.csproj");

        evidence.WindowWentUntouched.ShouldBeTrue();
    }

    [Fact]
    public async Task A_probe_that_only_reads_leaves_the_window_untouched_too()
    {
        // The distinction the panel is about: a read left the window exactly as it found it, which
        // is the same evidence about the product as never having asked.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();
        RuntimeEvidence evidence = new();

        LaunchAppTool tool = new(
            runner, _workspace.Guard("src"), evidence, new StubWindows(true), new StubProbe("212"), new ChangeLog());

        await tool.LaunchAsync("src/App/App.csproj", probe: "Fahrenheit?");

        evidence.WindowWentUntouched.ShouldBeTrue();
    }

    [Theory]
    [InlineData("Celsius=100")]
    [InlineData("Multiply!")]
    public async Task A_probe_that_typed_or_pressed_counts_as_touching_it(string probe)
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();
        RuntimeEvidence evidence = new();

        LaunchAppTool tool = new(
            runner, _workspace.Guard("src"), evidence, new StubWindows(true), new StubProbe("212"), new ChangeLog());

        await tool.LaunchAsync("src/App/App.csproj", probe: probe);

        evidence.WindowWentUntouched.ShouldBeFalse();
    }

    /// <summary>
    /// The same two facts as counts, for the run ledger (workplan task 88). The flags above answer
    /// "did this run ever", which is what the completion panel needs; a report claiming a trial
    /// table over three at-rest launches needs "how many of them".
    /// </summary>
    [Fact]
    public async Task Every_launch_is_counted_and_so_is_every_one_that_typed()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");
        RunContext.Set(new RunContext("run-tally", "task"));

        FakeProcessRunner runner = new();
        runner.EnqueueReady();
        runner.EnqueueReady();
        RuntimeEvidence evidence = new();

        LaunchAppTool tool = new(
            runner, _workspace.Guard("src"), evidence, new StubWindows(true), new StubProbe("212"), new ChangeLog());

        await tool.LaunchAsync("src/App/App.csproj");
        await tool.LaunchAsync("src/App/App.csproj", probe: "Celsius=100");

        LaunchTally tally = evidence.Launches("run-tally");
        tally.Executed.ShouldBe(2);
        tally.DroveInput.ShouldBe(1);
        tally.Reused.ShouldBe(0);

        RunContext.Clear();
    }

    [Fact]
    public async Task A_reused_answer_is_a_launch_that_started_nothing_and_typed_nothing()
    {
        // The distinction the ledger exists to keep. A remembered answer is handed back because
        // nothing has changed; inheriting the earlier launch's input flag would put a keystroke in
        // this run that this run never sent.
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");
        RunContext.Set(new RunContext("run-reuse-tally", "task"));

        FakeProcessRunner runner = new();
        runner.EnqueueReady();
        runner.EnqueueReady();
        RuntimeEvidence evidence = new();

        LaunchAppTool tool = new(
            runner, _workspace.Guard("src"), evidence, new StubWindows(true), new StubProbe("212"), new ChangeLog());

        await tool.LaunchAsync("src/App/App.csproj", probe: "Celsius=100");
        ToolObservation<LaunchAppResult> second =
            await tool.LaunchAsync("src/App/App.csproj", probe: "Celsius=100");

        second.Reused.ShouldBeTrue();

        LaunchTally tally = evidence.Launches("run-reuse-tally");
        tally.Executed.ShouldBe(2);
        tally.DroveInput.ShouldBe(1);
        tally.Reused.ShouldBe(1);

        RunContext.Clear();
    }

    /// <summary>
    /// A launch nobody is watching is killed the moment the probe stops learning from it, and is
    /// given exactly the clock the caller asked for. Both are what makes a launch cost a second
    /// rather than a timeout, and neither may move because presentation exists.
    /// </summary>
    [Fact]
    public async Task An_ordinary_launch_is_stopped_as_soon_as_there_is_nothing_left_to_learn()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        await Tool(runner, new StubWindows(true), new StubProbe("212"), new PresentationMode())
            .LaunchAsync("src/App/App.csproj", timeoutSeconds: 7);

        ProcessRunRequest request = runner.Requests.ShouldHaveSingleItem();
        request.Linger.ShouldBe(TimeSpan.Zero);
        request.Timeout.ShouldBe(TimeSpan.FromSeconds(7));
    }

    /// <summary>
    /// The ask presentation exists for (workplan task 85): a window that draws, gets driven, and
    /// is then killed between two frames is a window nobody in the room saw. It stays up.
    /// </summary>
    [Fact]
    public async Task A_presented_launch_holds_the_window_up_after_it_has_finished_with_it()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        await Tool(runner, new StubWindows(true), new StubProbe("212"), new PresentationMode { Enabled = true })
            .LaunchAsync("src/App/App.csproj", timeoutSeconds: 7);

        ProcessRunRequest request = runner.Requests.ShouldHaveSingleItem();
        request.Linger.ShouldBe(PresentationMode.Linger);
        request.Linger.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(2));

        // And room for the pacing, because a beat on either side of every step and a value typed
        // a character at a time do not fit in the clock the model asked for. Bounded, though: the
        // tree is still killed on a timeout, which is the only promise this tool makes about a
        // window that hangs.
        request.Timeout!.Value.ShouldBe(TimeSpan.FromSeconds(7) + PresentationMode.Allowance);
    }

    /// <summary>
    /// The ask (workplan task 86): on more than one monitor the audience is watching exactly one
    /// of them, and nothing in the launch ever said which. The window goes over the shell, which
    /// is the window the operator already put on the screen they are sharing.
    /// <para>
    /// Before the first cue, and that is the half worth asserting. The probe rings a control at
    /// the coordinates UI Automation reports for it, so a window moved after that would leave the
    /// highlight where the window used to be.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_presented_launch_puts_the_window_over_the_shell_before_it_touches_it()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        List<string> journal = [];
        StubPlacement placement = new(journal);

        await Tool(
                runner,
                new StubWindows(true),
                new StubProbe("212", journal),
                new PresentationMode { Enabled = true, Anchor = 4321 },
                placement)
            .LaunchAsync("src/App/App.csproj", probe: "Celsius=100; Fahrenheit?");

        journal.ShouldBe(new[] { "placed", "drove", "swept" });

        // The window that was moved is the one that was launched, and it was centred on the
        // handle the shell published rather than on whatever had the foreground.
        placement.ProcessId.ShouldBe(runner.ReadyProcessId);
        placement.Anchor.ShouldBe((IntPtr)4321);
        placement.Calls.ShouldBe(1);
    }

    /// <summary>
    /// The summary says the window was moved, because everything after it was read off a window
    /// this tool had just relocated - and the sweep carries a clipping oracle whose verdict a
    /// reader would otherwise attribute entirely to the application.
    /// </summary>
    [Fact]
    public async Task A_window_that_was_moved_says_so_in_the_summary()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady().EnqueueReady();

        ToolObservation<LaunchAppResult> moved = await Tool(
                runner,
                new StubWindows(true),
                new StubProbe("212"),
                new PresentationMode { Enabled = true, Anchor = 4321 },
                new StubPlacement())
            .LaunchAsync("src/App/App.csproj");

        moved.Summary.ShouldContain("moved over GlassCoder");

        // And a window that would not move says nothing, rather than claiming a move that never
        // happened - the report has to be true of the machine it ran on.
        ToolObservation<LaunchAppResult> refused = await Tool(
                runner,
                new StubWindows(true),
                new StubProbe("212"),
                new PresentationMode { Enabled = true, Anchor = 4321 },
                new StubPlacement(moves: false))
            .LaunchAsync("src/App/App.csproj");

        refused.Summary.ShouldNotContain("moved over GlassCoder");
    }

    /// <summary>
    /// A run does many launches and nobody is watching any of them, so rearranging the operator's
    /// desktop is a liberty an unpresented launch has no reason to take. The same holds when
    /// there is no shell to centre on: the anchor is zero, and the window stays where the
    /// operating system put it.
    /// </summary>
    [Theory]
    [InlineData(false, 4321)]
    [InlineData(true, 0)]
    public async Task The_window_is_left_alone_with_nobody_watching_or_nowhere_to_put_it(
        bool presenting, int anchor)
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        StubPlacement placement = new();

        await Tool(
                runner,
                new StubWindows(true),
                new StubProbe("212"),
                new PresentationMode { Enabled = presenting, Anchor = anchor },
                placement)
            .LaunchAsync("src/App/App.csproj");

        placement.Calls.ShouldBe(0);
    }

    /// <summary>
    /// Reuse answers a reader who has already been told what the window showed. An audience has
    /// not - so a demonstration whose second launch prints "the previous result was reused" over
    /// a screen where nothing happened is the flash-and-vanish defect one layer up.
    /// </summary>
    [Fact]
    public async Task A_presented_launch_runs_again_rather_than_reusing_what_it_last_saw()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady().EnqueueReady();

        PresentationMode presentation = new() { Enabled = true };
        LaunchAppTool tool = new(
            runner,
            _workspace.Guard("src"),
            new RuntimeEvidence(),
            new StubWindows(true),
            new StubProbe("212"),
            changes: null,
            presentation);

        await tool.LaunchAsync("src/App/App.csproj");
        ToolObservation<LaunchAppResult> second = await tool.LaunchAsync("src/App/App.csproj");

        second.Reused.ShouldBeFalse();
        runner.Requests.Count.ShouldBe(2);

        // And with the switch off it is the shortcut it always was: the identical call over an
        // unchanged tree cannot show anything new.
        presentation.Enabled = false;
        ToolObservation<LaunchAppResult> third = await tool.LaunchAsync("src/App/App.csproj");

        third.Reused.ShouldBeTrue();
        runner.Requests.Count.ShouldBe(2);
    }

    /// <summary>
    /// A probe that types and presses without asking a question drove the window, and the summary
    /// has to say so. It said the opposite - "nothing was typed into it" over a launch that had
    /// just filled a box and pressed a button - because the test for having driven something was
    /// a value read back, which such a probe never asks for.
    /// </summary>
    [Fact]
    public async Task A_probe_that_typed_without_reading_is_not_described_as_untouched()
    {
        _workspace.WriteFile("src/App/bin/Debug/net10.0/App.exe", "not really an executable");

        FakeProcessRunner runner = new();
        runner.EnqueueReady();

        ToolObservation<LaunchAppResult> observation = await Tool(runner, new StubWindows(true), new StubProbe("212"))
            .LaunchAsync("src/App/App.csproj", probe: "Answer=Alex; Ok!");

        observation.Summary.ShouldNotContain("nothing was typed into it");
        observation.Summary.ShouldContain("after that input");
    }

    private LaunchAppTool Tool(
        IProcessRunner runner,
        IWindowPresence? windows = null,
        IUiProbe? probe = null,
        PresentationMode? presentation = null,
        IWindowPlacement? placement = null) =>
        new(
            runner,
            _workspace.Guard("src"),
            new RuntimeEvidence(),
            windows,
            probe,
            changes: null,
            presentation,
            placement);

    private sealed class StubWindows(bool answer) : IWindowPresence
    {
        public bool HasVisibleWindow(int processId) => answer;
    }

    /// <summary>
    /// Remembers that it was asked to move a window, and what it was asked to centre on. Writes to
    /// the shared journal so that a test can say the move happened <em>before</em> the first cue,
    /// which is the ordering the whole thing depends on.
    /// </summary>
    private sealed class StubPlacement(List<string>? journal = null, bool moves = true) : IWindowPlacement
    {
        public int ProcessId { get; private set; }

        public IntPtr Anchor { get; private set; }

        public int Calls { get; private set; }

        public bool Centre(int processId, IntPtr anchorWindow)
        {
            ProcessId = processId;
            Anchor = anchorWindow;
            Calls++;
            journal?.Add("placed");
            return moves;
        }
    }

    /// <summary>Answers every read with the same text, and remembers what it was asked to do.</summary>
    private sealed class StubProbe(string? readsBack, List<string>? journal = null) : IUiProbe
    {
        public List<UiProbeStep> Steps { get; } = [];

        public int ProcessId { get; private set; }

        /// <summary>The process an unasked-for sweep was pointed at, or zero if none happened.</summary>
        public int SweptProcessId { get; private set; }

        /// <summary>How many controls the window is said to have; the sweep reports only its one.</summary>
        public int WindowHolds { get; init; } = 1;

        public Task<UiSweep> ReadAllAsync(
            int processId, CancellationToken cancellationToken = default)
        {
            SweptProcessId = processId;
            journal?.Add("swept");

            return Task.FromResult(
                readsBack is null
                    ? UiSweep.Empty
                    : new UiSweep(
                        [new UiProbeReading("CelsiusTextBox?", Ok: true, Saw: readsBack, Problem: null)],
                        WindowHolds));
        }

        public Task<IReadOnlyList<UiProbeReading>> RunAsync(
            int processId, IReadOnlyList<UiProbeStep> steps, CancellationToken cancellationToken = default)
        {
            ProcessId = processId;
            Steps.AddRange(steps);
            journal?.Add("drove");

            // The step is echoed in the notation the real probe uses - "Celsius=100", "Convert!",
            // "Fahrenheit?" - because that string is what the summary shows and what a critic reads.
            return Task.FromResult<IReadOnlyList<UiProbeReading>>(
            [
                .. steps.Select(step => step.Action switch
                {
                    UiProbeAction.Read when readsBack is null =>
                        new UiProbeReading($"{step.Element}?", Ok: false, Saw: null, Problem: "no element by that name"),
                    UiProbeAction.Read =>
                        new UiProbeReading($"{step.Element}?", Ok: true, Saw: readsBack, Problem: null),
                    UiProbeAction.Invoke =>
                        new UiProbeReading($"{step.Element}!", Ok: true, Saw: null, Problem: null),
                    _ => new UiProbeReading($"{step.Element}={step.Value}", Ok: true, Saw: null, Problem: null),
                }),
            ]);
        }
    }

    private sealed class ThrowingProbe : IUiProbe
    {
        public Task<IReadOnlyList<UiProbeReading>> RunAsync(
            int processId, IReadOnlyList<UiProbeStep> steps, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("the automation client fell over");

        public Task<UiSweep> ReadAllAsync(
            int processId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("the automation client fell over");
    }
}
