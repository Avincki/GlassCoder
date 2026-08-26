using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using GlassCoder.Core.Agent;
using GlassCoder.Core.DependencyInjection;
using GlassCoder.Core.Supervision;
using GlassCoder.TestSupport;
using GlassCoder.Wpf.DependencyInjection;
using GlassCoder.Wpf.ViewModels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GlassCoder.Wpf.Tests;

/// <summary>
/// The Supervision box on the shell header (workplan task 94).
/// <para>
/// It sits between the second opinion and Presentation, and is read like the first rather than the
/// second: supervision changes what the run <em>does</em>, so a box swapped mid-flight would make
/// one run two arms and its metrics unattributable. Presentation is the opposite kind of switch and
/// is deliberately live.
/// </para>
/// </summary>
public sealed class SupervisionSwitchTests
{
    [Fact]
    public void The_box_reaches_the_request_and_is_read_when_run_is_pressed()
    {
        using TempWorkspace workspace = new();

        AgentRunRequest request = UiThread.Run(dispatcher =>
        {
            using ServiceProvider provider = Build(dispatcher, workspace.Root, new AlwaysSupervisor());
            MainWindowViewModel shell = provider.GetRequiredService<MainWindowViewModel>();
            RecordingLoop loop = (RecordingLoop)provider.GetRequiredService<IAgentLoop>();

            shell.Goal = "multiply two numbers";
            shell.Supervising = true;
            shell.RunCommand.Execute(null);
            UiThread.Pump(dispatcher, () => !shell.IsRunning).ShouldBeTrue("the stub run never finished");

            return loop.Last.ShouldNotBeNull();
        });

        request.Supervised.ShouldBeTrue();
    }

    [Fact]
    public void It_starts_unticked_however_the_last_session_left_it()
    {
        // The second opinion's terms rather than Presentation's: a demonstration is a session, and
        // an experiment is a run. A run silently supervised because of a box ticked last week is an
        // arm nobody chose.
        using TempWorkspace workspace = new();

        bool ticked = UiThread.Run(dispatcher =>
        {
            using ServiceProvider provider = Build(dispatcher, workspace.Root, new AlwaysSupervisor());
            return provider.GetRequiredService<MainWindowViewModel>().Supervising;
        });

        ticked.ShouldBeFalse();
    }

    [Fact]
    public void An_unticked_box_leaves_the_run_exactly_the_run_it_was()
    {
        using TempWorkspace workspace = new();

        AgentRunRequest request = UiThread.Run(dispatcher =>
        {
            using ServiceProvider provider = Build(dispatcher, workspace.Root, new AlwaysSupervisor());
            MainWindowViewModel shell = provider.GetRequiredService<MainWindowViewModel>();
            RecordingLoop loop = (RecordingLoop)provider.GetRequiredService<IAgentLoop>();

            shell.Goal = "what does this project do?";
            shell.RunCommand.Execute(null);
            UiThread.Pump(dispatcher, () => !shell.IsRunning).ShouldBeTrue();

            return loop.Last.ShouldNotBeNull();
        });

        request.Supervised.ShouldBeFalse();
    }

    [Fact]
    public void With_no_supervisor_configured_the_box_is_disabled_and_says_why()
    {
        // A tickable box for a role that is not served is a control that fails at iteration one.
        using TempWorkspace workspace = new();

        (bool available, string tooltip) = UiThread.Run(dispatcher =>
        {
            using ServiceProvider provider = Build(dispatcher, workspace.Root, new NoSupervisor());
            MainWindowViewModel shell = provider.GetRequiredService<MainWindowViewModel>();
            return (shell.SupervisionAvailable, shell.SupervisionTooltip);
        });

        available.ShouldBeFalse();
        tooltip.ShouldContain("No supervisor is configured");
        tooltip.ShouldContain("points it at the critic's");
    }

    [Fact]
    public void A_box_ticked_over_a_supervisor_that_is_not_there_still_leaves_the_run_unsupervised()
    {
        // Belt and braces: the checkbox is disabled, and the value is filtered again when it is
        // read. A run's arm may not depend on whether a control was reachable.
        using TempWorkspace workspace = new();

        AgentRunRequest request = UiThread.Run(dispatcher =>
        {
            using ServiceProvider provider = Build(dispatcher, workspace.Root, new NoSupervisor());
            MainWindowViewModel shell = provider.GetRequiredService<MainWindowViewModel>();
            RecordingLoop loop = (RecordingLoop)provider.GetRequiredService<IAgentLoop>();

            shell.Goal = "anything";
            shell.Supervising = true;
            shell.RunCommand.Execute(null);
            UiThread.Pump(dispatcher, () => !shell.IsRunning).ShouldBeTrue();

            return loop.Last.ShouldNotBeNull();
        });

        request.Supervised.ShouldBeFalse();
    }

    private static ServiceProvider Build(Dispatcher dispatcher, string repoRoot, ISupervisor supervisor)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["GlassCoder:Workspace:RepoRoot"] = repoRoot,
                ["GlassCoder:Workspace:WritablePaths:0"] = "src",
                ["GlassCoder:Models:Roles:worker:Endpoint"] = "http://localhost:8001/v1",
                ["GlassCoder:Models:Roles:worker:ModelAlias"] = "worker",
                ["GlassCoder:Telemetry:Enabled"] = "false",
                ["GlassCoder:Metrics:Directory"] = System.IO.Path.Combine(repoRoot, "metrics"),
            })
            .Build();

        ServiceCollection services = new();
        services.AddSingleton(configuration);
        services.AddLogging();
        services.AddGlassCoder(configuration);
        services.AddGlassCoderDesktop(dispatcher);
        services.Replace(ServiceDescriptor.Singleton<IAgentLoop>(new RecordingLoop()));
        services.Replace(ServiceDescriptor.Singleton(supervisor));

        return services.BuildServiceProvider();
    }

    /// <summary>Keeps the request it was handed, and finishes at once.</summary>
    private sealed class RecordingLoop : IAgentLoop
    {
        public AgentRunRequest? Last { get; private set; }

        public Task<AgentRunResult> RunAsync(AgentRunRequest request, CancellationToken cancellationToken = default)
        {
            Last = request;
            return Task.FromResult(new AgentRunResult
            {
                RunId = request.RunId,
                TaskId = request.TaskId,
                StopReason = AgentStopReason.Completed,
                Steps = 0,
                Elapsed = TimeSpan.Zero,
                Messages = [],
            });
        }
    }

    private sealed class AlwaysSupervisor : ISupervisor
    {
        public bool Enabled => true;

        public Task<SupervisorVerdict?> DeliberateAsync(SupervisorRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<SupervisorVerdict?>(null);
    }

    private sealed class NoSupervisor : ISupervisor
    {
        public bool Enabled => false;

        public Task<SupervisorVerdict?> DeliberateAsync(SupervisorRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<SupervisorVerdict?>(null);
    }
}
