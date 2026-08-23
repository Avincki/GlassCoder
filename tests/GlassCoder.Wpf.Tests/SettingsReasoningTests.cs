using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GlassCoder.Core.Configuration;
using GlassCoder.Models;
using GlassCoder.Models.Configuration;
using GlassCoder.TestSupport;
using GlassCoder.Wpf.ViewModels;
using GlassCoder.Wpf.Views;
using Microsoft.Extensions.Configuration;

namespace GlassCoder.Wpf.Tests;

/// <summary>
/// The reasoning level on the role card (HISTORY 2026-08-23): offered in the dialog, saved with
/// the role, and actually bound in the rendered window - a wrong binding path fails silently in
/// WPF, so the control is read, not the view model.
/// </summary>
public sealed class SettingsReasoningTests
{
    [Fact]
    public void The_dialog_offers_every_level_with_server_default_first()
    {
        using Fixture fixture = new(Configured());

        fixture.ViewModel.ReasoningLevels.ShouldBe(
            [ReasoningLevel.ServerDefault, ReasoningLevel.Off, ReasoningLevel.Low, ReasoningLevel.Medium, ReasoningLevel.High]);
    }

    [Fact]
    public void A_level_and_its_wire_words_are_saved_with_the_role()
    {
        using Fixture fixture = new(Configured());
        RoleSettingsViewModel worker = fixture.ViewModel.SelectedRole!;

        worker.Options.Reasoning.Level = ReasoningLevel.High;
        worker.Options.Reasoning.HighValue = "xhigh";
        fixture.ViewModel.SaveCommand.Execute(null);

        ReasoningLevelOptions saved = fixture.Reload().Models.Roles["worker"].Reasoning;
        saved.Level.ShouldBe(ReasoningLevel.High);
        saved.HighValue.ShouldBe("xhigh");
        saved.LowValue.ShouldBe("low");
    }

    [Fact]
    public void The_role_card_shows_the_level_in_a_bound_combo()
    {
        using Fixture fixture = new(Configured(("GlassCoder:Models:Roles:worker:Reasoning:Level", "Off")));

        (bool Found, object? Selected, int Offered) combo = UiThread.RunOnApplicationThread(_ =>
        {
            TestApplication.Ensure();
            SettingsWindow window = new(fixture.ViewModel);
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -32000;
            window.Top = -32000;
            window.Show();
            window.UpdateLayout();

            try
            {
                // The Models tab is the first and selected one; the role card is realised with it.
                ComboBox? picker = Descendants<ComboBox>(window)
                    .FirstOrDefault(candidate => candidate.SelectedItem is ReasoningLevel);

                return picker is null
                    ? (false, null, 0)
                    : (true, picker.SelectedItem, picker.Items.Count);
            }
            finally
            {
                window.Close();
            }
        });

        combo.Found.ShouldBeTrue("no ComboBox in the settings window is bound to a reasoning level");
        combo.Selected.ShouldBe(ReasoningLevel.Off);
        combo.Offered.ShouldBe(5);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T nested in Descendants<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static IEnumerable<KeyValuePair<string, string?>> Configured(
        params (string Key, string Value)[] settings)
    {
        yield return new KeyValuePair<string, string?>(
            "GlassCoder:Models:Roles:worker:Endpoint", "http://localhost:8002/v1");
        yield return new KeyValuePair<string, string?>(
            "GlassCoder:Models:Roles:worker:ModelAlias", "worker");
        yield return new KeyValuePair<string, string?>("GlassCoder:Models:DefaultRole", "worker");
        yield return new KeyValuePair<string, string?>("GlassCoder:Agent:Role", "worker");

        foreach ((string key, string value) in settings)
        {
            yield return new KeyValuePair<string, string?>(key, value);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly TempWorkspace _workspace = new();

        public Fixture(IEnumerable<KeyValuePair<string, string?>> configuration)
        {
            Store = new UserSettingsStore(new DpapiSecretProtector(), _workspace.Root);

            ViewModel = new SettingsViewModel(
                new ConfigurationBuilder().AddInMemoryCollection(configuration).Build(),
                Store,
                new ProjectSettingsStore(),
                new SettingsTransfer(),
                new SilentProbe(),
                new FakeShell());
        }

        public UserSettingsStore Store { get; }

        public SettingsViewModel ViewModel { get; }

        public GlassCoderSettings Reload() =>
            GlassCoderSettings.ReadFrom(new ConfigurationBuilder().AddGlassCoderUserSettings(Store).Build());

        public void Dispose() => _workspace.Dispose();
    }

    private sealed class SilentProbe : IModelConnectionProbe
    {
        public Task<ConnectionCheckResult> CheckAsync(
            string role,
            ModelRoleOptions settings,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("No test here presses Test.");
    }
}
