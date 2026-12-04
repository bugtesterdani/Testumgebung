using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Testumgebung.Desktop.Views;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyPairedStartupAcknowledgement(Dispatcher dispatcher)
    {
        var setup = new StationSetup
        {
            Devices = [new DeviceConfig { Id = "a", Name = "Quelle A", Adapter = "Fehlender Treiber A", Resource = "fixture" },
                new DeviceConfig { Id = "b", Name = "Quelle B", Adapter = "Fehlender Treiber B", Resource = "fixture" }],
            Stations = [new StationConfig { Name = "A", Resources = [new ResourceAssignment { Name = "OUT", Device = "a", Channel = "OUT" }] },
                new StationConfig { Name = "B", Resources = [new ResourceAssignment { Name = "OUT", Device = "b", Channel = "OUT" }] }]
        };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        coordinator.BeginStartupSafety();
        var shell = new ShellViewModel(project: SampleProjects.AcPruefung(), stations: coordinator);
        shell.PairedStations.Enabled = true;
        Assert.False(shell.CanManage);
        var safety = coordinator.InitializeSafeStateAsync(shell.Editor.Project);
        Wait(() => safety.IsCompleted, dispatcher);
        foreach (var station in shell.Stations) station.RefreshStartupSafety();
        var view = new PairedStationsView { DataContext = shell, Width = 1280, Height = 900 };
        var window = Sta.ShowHost(view);
        window.Width = 1280; window.Height = 900;
        try
        {
            view.UpdateLayout(); Sta.Flush(dispatcher);
            var panes = Descendants(view).OfType<PairedStationPane>().ToArray();
            Assert.Equal(2, panes.Length);
            Assert.All(shell.Stations, station => Assert.False(station.CanStart));
            for (var index = 0; index < panes.Length; index++)
            {
                var pane = panes[index];
                var station = Assert.IsType<StationViewModel>(pane.DataContext);
                var panel = Assert.Single(Descendants(pane).OfType<StartupSafetyPanel>());
                Assert.True(panel.IsVisible);
                var reason = Descendants(panel).OfType<TextBox>().Single(box => box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == nameof(StationViewModel.StartupReason));
                var acknowledge = Descendants(panel).OfType<Button>().Single(button => ReferenceEquals(button.Command, station.AcknowledgeStartupCommand));
                Assert.False(acknowledge.IsEnabled);
                Assert.Contains(Descendants(panel).OfType<TextBlock>(), text => text.Text.Contains("Start gesperrt"));
                reason.Text = "Ausgang " + station.Name + " manuell geprüft";
                reason.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
                Sta.Flush(dispatcher);
                Assert.True(acknowledge.IsEnabled);
                typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(acknowledge, []);
                Sta.Flush(dispatcher);
                Assert.True(station.CanStart);
                Assert.Contains("keine Abschaltbestätigung", station.StartupSafetyStatus);
                if (index == 0) Assert.False(((StationViewModel)panes[1].DataContext).CanStart);
            }
        }
        finally { window.Close(); }
    }
}
