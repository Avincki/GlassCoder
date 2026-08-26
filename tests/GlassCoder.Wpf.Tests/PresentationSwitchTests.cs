using System.Reflection;
using System.Windows.Threading;
using GlassCoder.Core.DependencyInjection;
using GlassCoder.TestSupport;
using GlassCoder.Tools.Build;
using GlassCoder.Tools.Processes;
using GlassCoder.Wpf.DependencyInjection;
using GlassCoder.Wpf.Services;
using GlassCoder.Wpf.ViewModels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GlassCoder.Wpf.Tests;

/// <summary>
/// The Presentation box on the shell (workplan task 85): that ticking it reaches the harness that
/// actually paces a launch, and that the box is still ticked next time.
/// <para>
/// Asserted at the composition root rather than on the view model alone, because the failure this
/// guards against is not a wrong property - it is a switch wired to nothing. The shell would show
/// a ticked box, <c>launch_app</c> would read its own separate instance, and a demonstration
/// would run at full speed with the operator believing they had slowed it down. That is the same
/// class of defect as the stale hand-built registration in <see cref="DesktopCompositionTests"/>,
/// and it is invisible to any test that builds the view model by hand.
/// </para>
/// </summary>
public sealed class PresentationSwitchTests
{
    [Fact]
    public void Ticking_the_box_turns_on_the_switch_the_launch_reads()
    {
        (bool Enabled, bool Remembered) after = Resolve(store: new FakeUiStateStore(), select: (provider, store) =>
        {
            MainWindowViewModel shell = provider.GetRequiredService<MainWindowViewModel>();
            shell.Presenting.ShouldBeFalse();

            shell.Presenting = true;

            return (provider.GetRequiredService<PresentationMode>().Enabled, store.PresentationMode);
        });

        after.Enabled.ShouldBeTrue();
        after.Remembered.ShouldBeTrue();
    }

    /// <summary>
    /// One instance, not two. The shell writes it and the tool reads it, and a container that
    /// handed each of them their own would fail nothing and do nothing.
    /// </summary>
    [Fact]
    public void The_shell_and_the_launch_tool_share_one_switch()
    {
        bool shared = Resolve(store: new FakeUiStateStore(), select: (provider, _) =>
        {
            provider.GetRequiredService<MainWindowViewModel>().Presenting = true;

            LaunchAppTool tool = provider.GetRequiredService<LaunchAppTool>();
            object? held = tool.GetType()
                .GetField("_presentation", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(tool);

            return ReferenceEquals(held, provider.GetRequiredService<PresentationMode>());
        });

        shared.ShouldBeTrue();
    }

    /// <summary>
    /// The probe is the half that paces the steps and asks for the highlight, so it needs both the
    /// switch and somewhere to draw. A probe with no spotlight still paces - which is why the
    /// dependency is optional - but on the desktop, where there is a screen, it must not be null.
    /// </summary>
    [Fact]
    public void The_probe_is_given_the_switch_and_somewhere_to_draw()
    {
        (bool SameSwitch, bool HasSpotlight) wired = Resolve(store: new FakeUiStateStore(), select: (provider, _) =>
        {
            IUiProbe probe = provider.GetRequiredService<IUiProbe>();

            object? held = Field(probe, "_presentation");
            object? spotlight = Field(probe, "_spotlight");

            return (ReferenceEquals(held, provider.GetRequiredService<PresentationMode>()), spotlight is not null);
        });

        wired.SameSwitch.ShouldBeTrue();
        wired.HasSpotlight.ShouldBeTrue();
    }

    /// <summary>
    /// The launch is also the half that puts the window where the audience is looking (workplan
    /// task 86), and on the desktop - where there is a screen and a shell to centre on - it must
    /// not be null. The dependency is optional so a console host still resolves the tool; this is
    /// the assertion that the optional half is actually supplied where it exists.
    /// </summary>
    [Fact]
    public void The_launch_is_given_somewhere_to_put_the_window_it_starts()
    {
        (bool HasPlacement, bool SameSwitch) wired = Resolve(store: new FakeUiStateStore(), select: (provider, _) =>
        {
            LaunchAppTool tool = provider.GetRequiredService<LaunchAppTool>();

            return (
                Field(tool, "_placement") is not null,
                ReferenceEquals(Field(tool, "_presentation"), provider.GetRequiredService<PresentationMode>()));
        });

        wired.HasPlacement.ShouldBeTrue();

        // And on the same instance the shell publishes its handle to, or the launch would look for
        // an anchor on a switch nobody wrote to and leave every window where it found it.
        wired.SameSwitch.ShouldBeTrue();
    }

    /// <summary>
    /// A demonstration is a session rather than one run, and re-ticking a box after every restart
    /// is how a presenter ends up giving the talk with it off. The switch itself is turned on at
    /// startup too, not merely the box - showing a ticked box over an unpaced launch would be
    /// worse than opening unticked.
    /// </summary>
    [Fact]
    public void A_restart_opens_with_the_switch_as_it_was_left()
    {
        (bool Ticked, bool Enabled) opened = Resolve(
            store: new FakeUiStateStore { PresentationMode = true },
            select: (provider, _) => (
                provider.GetRequiredService<MainWindowViewModel>().Presenting,
                provider.GetRequiredService<PresentationMode>().Enabled));

        opened.Ticked.ShouldBeTrue();
        opened.Enabled.ShouldBeTrue();
    }

    private static object? Field(object instance, string name) =>
        instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(instance);

    /// <summary>
    /// Builds the same graph the window is built from, over a throwaway root and a remembered-state
    /// store this test owns. The fake store is the point of the parameter: the real one writes to
    /// <c>HKCU</c>, and a test that ticked the box would leave the developer's own application in
    /// presentation mode.
    /// </summary>
    private static T Resolve<T>(FakeUiStateStore store, Func<IServiceProvider, FakeUiStateStore, T> select)
    {
        using TempWorkspace workspace = new();

        return UiThread.Run(dispatcher =>
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["GlassCoder:Workspace:RepoRoot"] = workspace.Root,
                    ["GlassCoder:Models:Roles:worker:Endpoint"] = "http://localhost:8001/v1",
                    ["GlassCoder:Models:Roles:worker:ModelAlias"] = "worker",
                    ["GlassCoder:Telemetry:Enabled"] = "false",
                    ["GlassCoder:Metrics:Directory"] = System.IO.Path.Combine(workspace.Root, "metrics"),
                })
                .Build();

            ServiceCollection services = new();
            services.AddSingleton(configuration);
            services.AddLogging();
            services.AddGlassCoder(configuration);
            services.AddGlassCoderDesktop(dispatcher);
            services.AddSingleton<IUiStateStore>(store);

            using ServiceProvider provider = services.BuildServiceProvider();
            return select(provider, store);
        });
    }

    /// <summary>The remembered state without a registry: what was written is what is read.</summary>
    private sealed class FakeUiStateStore : IUiStateStore
    {
        public IReadOnlyList<string> RecentGoals => [];

        public bool PresentationMode { get; set; }

        public void RememberGoal(string goal)
        {
            // Nothing here asks what was remembered.
        }
    }
}
