using Testumgebung.Contracts;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class ShutdownEditorTests
{
    private static (TestProject Project, StationCoordinator Coordinator) Fixture()
    {
        var project = new TestProject(Kit.Test(Kit.Group("loop")));
        var setup = new StationSetup
        {
            Sicherheit = new() { Notabschaltung = new() { Gesamtbudget = 30, JeGeraet = 2 } },
            Devices = [new() { Id = "d", Name = "Quelle", Adapter = StationSetup.SimulationAdapter }],
            Stations = [new() { Name = "A", Resources = [
                new() { Name = "Quelle", Device = "d", Channel = "OUT" },
                new() { Name = "Entladung", Device = "d", Channel = "D" },
                new() { Name = "Spannung", Device = "d", Channel = "V" },
                new() { Name = "Trennrelais", Device = "d", Channel = "R" }] }]
        };
        return (project, new(setup, new ResourceManager()));
    }

    [Fact]
    public void Editor_orders_duplicates_removes_validates_and_creates_template()
    {
        var (project, coordinator) = Fixture();
        var page = new StationsViewModel(coordinator, new(project), null, new ImmediateDispatcher(), () => false);
        page.ShutdownEnabled = true;
        page.AddShutdownStepCommand.Execute(null);
        var first = Assert.Single(page.ShutdownSteps);
        first.Gruppe = "2";
        page.DuplicateShutdownStepCommand.Execute(null);
        var copy = page.SelectedShutdownStep!;
        Assert.NotSame(first.Step, copy.Step);
        copy.Gruppe = "1";
        page.MoveShutdownUpCommand.Execute(null);
        Assert.Same(copy, page.ShutdownSteps[0]);
        page.MoveShutdownDownCommand.Execute(null);
        page.SortShutdownCommand.Execute(null);
        Assert.Same(copy, page.ShutdownSteps[0]);
        page.RemoveShutdownStepCommand.Execute(null);
        Assert.Single(page.ShutdownSteps);
        first.Zeitbudget = "0";
        Assert.NotNull(first.Error);
        page.Save();
        Assert.Null(coordinator.Setup.Stations[0].Abschaltsequenz);
        first.Zeitbudget = "100";
        Assert.True(page.ShutdownBudgetExceeded);
        Assert.Contains("höchstens", page.ShutdownBudgetText);
        page.ShutdownTemplateCommand.Execute(null);
        Assert.Equal(4, page.ShutdownSteps.Count);
        Assert.Equal(new[] { "d", "Entladung", "Spannung", "Trennrelais" }, page.ShutdownSteps.Select(row => row.Target));
        Assert.All(page.ShutdownSteps, row => Assert.Null(row.Error));
        Assert.False(page.ShutdownBudgetExceeded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Editing_requires_admin_and_successful_saved_test_clears_hint_and_audits(bool emergency)
    {
        var (project, coordinator) = Fixture();
        var manager = false;
        var page = new StationsViewModel(coordinator, new(project), null, new ImmediateDispatcher(), () => false, canManage: () => manager);
        var audit = new List<string>(); page.ShutdownAudited += (_, action, details) => audit.Add(action + " " + details);
        page.ShutdownEnabled = true; Assert.False(page.ShutdownEnabled);
        manager = true;
        page.ShutdownEnabled = true; page.ShutdownFinalSafety = false;
        page.AddShutdownStepCommand.Execute(null);
        var row = Assert.Single(page.ShutdownSteps); row.Art = ShutdownStepKind.Setzen; row.Target = "Entladung"; row.Wert = "1";
        manager = false; page.Save(); Assert.Null(coordinator.Setup.Stations[0].Abschaltsequenz);
        row.Wert = "2"; Assert.Equal(1, row.Step.Wert);
        manager = true; page.Save(); Assert.False(page.IsDirty);
        var station = new StationViewModel("A", () => project, coordinator.Resources, coordinator: coordinator);
        Assert.NotNull(station.ShutdownUntestedHint); Assert.True(station.CanStart);
        Assert.True(page.CanTestShutdown);
        page.ShutdownEmergencyTest = emergency;
        await page.TestShutdownAsync();
        Assert.Null(station.ShutdownUntestedHint); Assert.False(page.ShutdownNeedsTest);
        Assert.Equal(1d, Assert.IsType<SimulationAdapter>(coordinator.Pool.Adapters["A/d"]).GetOutput("D"));
        Assert.True(Assert.Single(page.ShutdownResults).Confirmed);
        Assert.Contains(audit, text => text.Contains("Abschaltsequenz geändert A"));
        Assert.Contains(audit, text => text.Contains("Abschaltsequenz getestet A"));
        row.Wert = "3"; page.Save();
        Assert.NotNull(station.ShutdownUntestedHint);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Test_mode_never_escalates_and_obeys_running_and_safety_locks(bool emergency)
    {
        var (project, coordinator) = Fixture();
        coordinator.Setup.Stations[0].Abschaltsequenz = new() { AbschliessendAlleGeraete = false, Schritte =
            [new() { Art = ShutdownStepKind.Pruefen, Ressource = "Spannung", Bedingung = ">", Wert = 5, Zeitbudget = 1, BeiFehler = ShutdownFailureAction.Notabschaltung }] };
        var count = 0; coordinator.ShutdownEmergencyRequested += _ => count++;
        Assert.Null(coordinator.TryBeginRun("A", project.Definition));
        Assert.NotNull(coordinator.ShutdownTestRefusal("A"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.TestShutdownAsync("A", project, emergency, false));
        coordinator.EndRun("A");
        var report = await coordinator.TestShutdownAsync("A", project, emergency, false);
        Assert.False(report.Success); Assert.True(Assert.Single(report.Steps).WouldEscalate);
        Assert.Equal(0, count); Assert.False(coordinator.EmergencyBlocked);
        Assert.Null(coordinator.Setup.Stations[0].AbschaltsequenzTestHash);
        coordinator.BeginStartupSafety(); Assert.NotNull(coordinator.ShutdownTestRefusal("A"));
    }

    [Fact]
    public async Task Real_devices_need_confirmation_before_any_access_and_channel_validation_rejects_read_only_writes()
    {
        var (project, coordinator) = Fixture();
        var device = coordinator.Setup.Devices[0];
        device.Adapter = KeysightAc6800Source.AdapterName; device.Model = "AC6802B"; device.Resource = "TCPIP::localhost::5025::SOCKET";
        var station = coordinator.Setup.Stations[0];
        station.Resources[0].Channel = "POW";
        var step = new ShutdownStep { Art = ShutdownStepKind.Setzen, Ressource = "Quelle", Wert = 1, Zeitbudget = 1 };
        station.Abschaltsequenz = new() { AbschliessendAlleGeraete = false, Schritte = [step] };
        Assert.Contains("nicht schreibbar", ShutdownSequenceEditorValidation.StepError(coordinator.Setup, station, step, project));
        station.Resources[0].Channel = "OUT"; step.Wert = 2;
        Assert.Contains("Kanalbereich", ShutdownSequenceEditorValidation.StepError(coordinator.Setup, station, step, project));
        step.Wert = 0;
        Assert.Null(ShutdownSequenceEditorValidation.StepError(coordinator.Setup, station, step, project));
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.TestShutdownAsync("A", project, false, false));
        Assert.Empty(coordinator.Pool.Adapters);
    }
    [Fact]
    public async Task Successful_test_stamp_survives_save_reload_and_mapping_changes_invalidate_it()
    {
        var (project, coordinator) = Fixture();
        var config = coordinator.Setup.Stations[0];
        config.Abschaltsequenz = new() { AbschliessendAlleGeraete = true, Schritte =
            [new() { Art = ShutdownStepKind.Setzen, Ressource = "Entladung", Wert = 1, Zeitbudget = 1 }] };
        var folder = Path.Combine(Path.GetTempPath(), "tu-shutdown-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new StationSetupStore(Path.Combine(folder, "stations.json"));
            var report = await coordinator.TestShutdownAsync("A", project, true, false, store.Save);
            Assert.True(report.Success);
            Assert.Equal(2, report.Steps.Count);
            Assert.All(report.Steps, step => Assert.True(step.Duration >= TimeSpan.Zero));
            var reloaded = store.Load()!;
            var station = reloaded.Stations[0];
            Assert.False(ShutdownSequenceEditorValidation.NeedsTest(reloaded, station, project));
            station.Resources[1].Channel = "D2";
            Assert.True(ShutdownSequenceEditorValidation.NeedsTest(reloaded, station, project));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task Emergency_test_wait_timeout_reports_measurement_and_continues_without_real_escalation()
    {
        var (project, coordinator) = Fixture();
        coordinator.Setup.Stations[0].Abschaltsequenz = new() { AbschliessendAlleGeraete = false, Schritte =
            [new() { Art = ShutdownStepKind.WartenBis, Ressource = "Spannung", Bedingung = ">", Wert = 5, Zeitbudget = 0.2,
                Intervall = 0.1, BeiFehler = ShutdownFailureAction.Notabschaltung },
             new() { Art = ShutdownStepKind.Setzen, Gruppe = 1, Ressource = "Entladung", Wert = 1, Zeitbudget = 1 }] };
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var report = await coordinator.TestShutdownAsync("A", project, true, false);
        Assert.False(report.Success);
        Assert.Equal(ShutdownStepStatus.Zeitlimit, report.Steps[0].Status);
        Assert.Equal(0d, report.Steps[0].Messwert);
        Assert.True(report.Steps[0].WouldEscalate);
        Assert.True(report.Steps[1].Confirmed);
        Assert.False(coordinator.EmergencyBlocked);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(3));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Test_refuses_devices_in_use_by_other_station(bool shared)
    {
        var (project, coordinator) = Fixture();
        var device = coordinator.Setup.Devices[0];
        device.Shared = shared;
        if (!shared) { device.Adapter = KeysightAc6800Source.AdapterName; device.Model = "AC6802B"; }
        var config = coordinator.Setup.Stations[0];
        config.Abschaltsequenz = new() { Schritte = [new() { Geraet = "d" }] };
        coordinator.Setup.Stations.Add(new() { Name = "B", Resources = [new() { Name = "Quelle", Device = "d", Channel = "OUT" }] });
        Assert.Null(coordinator.TryBeginRun("B", project.Definition));
        Assert.Contains("Gemeinsames Gerät", coordinator.ShutdownTestRefusal("A"));
        coordinator.EndRun("B");
        Assert.Null(coordinator.ShutdownTestRefusal("A"));
    }
    [Fact]
    public async Task Custom_profile_changes_invalidate_test_stamp_and_refresh_both_hints()
    {
        var (project, coordinator) = Fixture();
        var profile = new CustomDeviceProfile { Id = "custom", Name = "Testgerät", SafeCommands = "*CLS",
            Channels = [new() { Name = "OUT", Min = 0, Max = 1, WriteCommand = "OUTP {value}" }] };
        project.DeviceProfiles.Add(profile);
        await using var server = new ScpiSimulatorServer(new DmmSimulator("34465A", new SimulatedBench()));
        var device = coordinator.Setup.Devices[0];
        device.Adapter = profile.Adapter;
        device.Resource = server.Resource;
        var config = coordinator.Setup.Stations[0];
        config.Resources.RemoveRange(1, config.Resources.Count - 1);
        config.Abschaltsequenz = new() { AbschliessendAlleGeraete = false, Schritte = [new() { Geraet = "d", Zeitbudget = 2 }] };
        var report = await coordinator.TestShutdownAsync("A", project, false, true);
        Assert.True(report.Success);
        var shell = new ShellViewModel(project: project, stations: coordinator);
        var station = Assert.Single(shell.Stations);
        Assert.Null(station.ShutdownUntestedHint);
        Assert.False(shell.StationsPage.ShutdownNeedsTest);
        var stationNotifications = 0; var pageNotifications = 0;
        station.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(station.ShutdownUntestedHint)) stationNotifications++; };
        shell.StationsPage.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(shell.StationsPage.ShutdownNeedsTest)) pageNotifications++; };
        var unrelated = profile.Clone(); unrelated.Id = "unrelated";
        project.DeviceProfiles.Add(unrelated);
        Assert.False(ShutdownSequenceEditorValidation.NeedsTest(coordinator.Setup, config, project));
        profile.SafeCommands = "*RST";
        shell.Editor.MarkChanged();
        Assert.NotNull(station.ShutdownUntestedHint);
        Assert.True(shell.StationsPage.ShutdownNeedsTest);
        Assert.True(stationNotifications > 0);
        Assert.True(pageNotifications > 0);
        // An existing adapter still contains the old profile; it must not certify the new commands.
        var stale = await coordinator.TestShutdownAsync("A", project, false, true);
        Assert.False(stale.Success);
        Assert.True(ShutdownSequenceEditorValidation.NeedsTest(coordinator.Setup, config, project));
        coordinator.Pool.Reset();
        Assert.True((await coordinator.TestShutdownAsync("A", project, false, true)).Success);
        Assert.False(ShutdownSequenceEditorValidation.NeedsTest(coordinator.Setup, config, project));
        profile.Channels[0].WriteCommand = "NEW {value}";
        Assert.True(ShutdownSequenceEditorValidation.NeedsTest(coordinator.Setup, config, project));
        coordinator.Pool.Reset();
    }
}
