using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Views;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyPcEmergencyAcknowledgement(Dispatcher dispatcher)
    {
        var setup = new StationSetup
        {
            Stations = [new() { Name = "A" }, new() { Name = "B" }],
            Sicherheit = new() { Notabschaltung = new() { JeGeraet = 1, Gesamtbudget = 3, GnadenfristProzesse = 0 } }
        };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var shell = new ShellViewModel(new WpfUiDispatcher(dispatcher), project: SampleProjects.AcPruefung(), stations: coordinator);
        shell.PairedStations.Enabled = true;
        var view = new PairedStationsView { DataContext = shell, Width = 1280, Height = 900 };
        var window = Sta.ShowHost(view);
        window.Width = 1280; window.Height = 900;
        try
        {
            Assert.False(shell.CanManage);
            Assert.True(shell.TriggerEmergencyCommand.CanExecute(null));
            shell.TriggerEmergencyCommand.Execute(null);
            Wait(() => shell.Emergency.Completion?.IsCompleted == true, dispatcher);
            Sta.Flush(dispatcher);
            Assert.All(shell.Stations, station => Assert.False(station.CanStart));
            var panels = Descendants(view).OfType<StartupSafetyPanel>().ToArray();
            Assert.Equal(2, panels.Length);
            Assert.All(shell.Stations, station => Assert.Contains("PC-weite Notabschaltung", station.EmergencyText));
            var first = panels[0];
            var station = (StationViewModel)first.DataContext;
            var reason = Descendants(first).OfType<TextBox>().Single(box => box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == nameof(StationViewModel.EmergencyReason));
            var acknowledge = Descendants(first).OfType<Button>().Single(button => ReferenceEquals(button.Command, station.AcknowledgeEmergencyCommand));
            Assert.True(reason.IsVisible);
            Assert.False(acknowledge.IsEnabled);
            reason.Text = "Beide Prüfplätze und gemeinsame Geräte geprüft";
            reason.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Sta.Flush(dispatcher);
            Assert.True(acknowledge.IsEnabled);
            typeof(Button).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(acknowledge, []);
            Sta.Flush(dispatcher);
            Assert.All(shell.Stations, item => { Assert.True(item.CanStart); Assert.False(item.EmergencyBlocked); });
            Assert.False(coordinator.Pool.EmergencyLocked);
        }
        finally { window.Close(); }
    }
}
