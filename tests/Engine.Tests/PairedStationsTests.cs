using System.Collections.ObjectModel;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Releases;
using Testumgebung.Presentation.Releases;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class PairedStationsTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Handover_is_alternating_owned_and_cancellable(int first)
    {
        var gate = new StationHandover(); var other = 3-first;
        using var stop = new CancellationTokenSource();
        var waiting = gate.WaitAsync(other, "Pruefung", first, stop.Token);
        Assert.False(waiting.IsCompleted);
        await gate.WaitAsync(first, "Pruefung", first, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.WaitAsync(first, "Pruefung", first, CancellationToken.None));
        Assert.Throws<InvalidOperationException>(() => gate.Release(other, "Pruefung"));
        gate.Release(first, "Pruefung"); await waiting.Within();
        var next = gate.WaitAsync(first, "Pruefung", first, stop.Token);
        Assert.False(next.IsCompleted);
        gate.Release(other, "Pruefung"); await next.Within();
        await gate.WaitAsync(other, "Separat", other, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.WaitAsync(first, "Pruefung", other, CancellationToken.None));
        var cancelled = gate.WaitAsync(other, "Pruefung", first, stop.Token);
        stop.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        await Assert.ThrowsAsync<ArgumentException>(() => gate.WaitAsync(0, "Pruefung", 1, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => gate.WaitAsync(1, "", 1, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => gate.WaitAsync(1, "Pruefung", 0, CancellationToken.None));
        Assert.Throws<InvalidOperationException>(() => gate.Release(first, "missing"));
    }

    private static StepDefinition Block(string type, string id, params (string Key, string Value)[] values)
        => BlockCatalog.Default.Create(type, id, id, values.ToDictionary(v => v.Key, v => v.Value));

    private static TestProject Program()
    {
        var dut = Group("dut").Var("Kennung", VarType.String);
        dut.IsDutRun = true;
        dut.Add(Block(BlockCatalog.Operator, "serial", ("Art", "Eingabe"), ("Text", "Seriennummer scannen"), ("Datentyp", "Text"), ("Ziel", "Kennung"), ("Pflicht", "true")),
            Block(BlockCatalog.HandoverWait, "wait"),
            Block(BlockCatalog.Evaluate, "check", ("Bedingung", "true"), ("Wert", "Kennung")),
            Block(BlockCatalog.Operator, "remove", ("Art", "Anweisung"), ("Text", "Prüfling entnommen"), ("Warten", "true")),
            Block(BlockCatalog.HandoverRelease, "release"));
        var loop = Group("loop").Add(dut); loop.Repetition = Repetition.Endless;
        var definition = Test(loop); definition.Root.Var("Auftrag", VarType.String).Var("Pruefseite", VarType.Int);
        return new TestProject(definition);
    }

    [Theory]
    [InlineData("order")]
    [InlineData("dut")]
    [InlineData("serial")]
    [InlineData("invalid")]
    [InlineData("type")]
    [InlineData("required")]
    [InlineData("no-match")]
    [InlineData("single-manual")]
    public async Task Invalid_program_or_order_does_not_leave_one_side_running(string damage)
    {
        var project = Program();
        var dut = (GroupDefinition)project.Definition.Loop.Children[0];
        if (damage == "order") project.Definition.Root.Variables.Clear();
        if (damage == "dut") project.Definition.Loop.Children.Clear();
        if (damage == "serial") dut.Variables.Clear();
        if (damage == "invalid") dut.Children.Add(dut.Children[0]);
        if (damage == "type") ((StepDefinition)dut.Children[0]).Parameters["Datentyp"] = "Zahl";
        if (damage == "required") ((StepDefinition)dut.Children[0]).Parameters["Pflicht"] = "false";
        var setup = StationSetup.Default(project, 2);
        setup.Stations[0].Selection = damage switch
        {
            "no-match" => new SelectionConfig { UseManual = false, UseRules = true },
            "single-manual" => new SelectionConfig { UseManual = true, UseRules = false },
            _ => new SelectionConfig { Rules = [new SelectionRule { Pattern = "*", Test = project.Definition.Name }] },
        };
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: project, stations: new StationCoordinator(setup, new ResourceManager()));
        var pair = shell.PairedStations; pair.Enabled = true; pair.Order = "A123";
        var running = pair.StartAsync();
        if (damage == "single-manual")
        {
            await ui.Until(() => pair.First!.IsRunning && pair.Second!.IsRunning, "Einzelprogramm manuell eindeutig");
            pair.Abort();
        }
        await ui.Until(() => running.IsCompleted, "Fehler beendet beide Seiten"); await running;
        Assert.False(pair.IsBusy); Assert.False(pair.First!.IsRunning); Assert.False(pair.Second!.IsRunning);
        Assert.True(pair.CanStart);
        if (damage != "single-manual") Assert.Contains(damage == "no-match" ? "Zuordnung" : "konnte", pair.Status);
    }

    [Fact]
    public async Task Incompatible_selected_release_prevents_both_paired_stations_from_starting()
    {
        var folder = Path.Combine(Path.GetTempPath(), "paired-release-" + Guid.NewGuid().ToString("N"));
        var project = Program();
        var store = new FolderReleaseStore(folder);
        try
        {
            var time = DateTimeOffset.UtcNow;
            var bytes = ReleaseProgramIsolationTests.FuturePackage(project, time);
            var info = new ReleaseInfo(Guid.NewGuid().ToString("N"), project.Definition.Name, project.Definition.Version,
                ReleaseState.Released, ReleasePackage.Sha256(bytes), bytes.Length, "fixture", time, ReleasedAt: time);
            await store.CreateAsync(info, bytes, new AuditDraft(time, "fixture", "fixture", "", info.ReleaseId));
            await using var hub = new ReleaseHub(new ReleaseService(store));
            await hub.RefreshAsync();
            var setup = StationSetup.Default(project, 2);
            setup.Stations[0].Selection = new SelectionConfig { Rules = [new SelectionRule { Pattern = "*", Test = project.Definition.Name }] };
            var ui = new QueueDispatcher();
            var shell = new ShellViewModel(ui, project: project, releases: hub, stations: new StationCoordinator(setup, new ResourceManager()));
            var pair = shell.PairedStations; pair.Enabled = true; pair.Order = "A123";
            var running = pair.StartAsync();
            await ui.Until(() => running.IsCompleted, "Inkompatible Freigabe beendet beide Seiten");
            await running;
            Assert.Contains("Formatversion", pair.Status);
            Assert.False(pair.First!.IsRunning);
            Assert.False(pair.Second!.IsRunning);
            Assert.Null(pair.First.Run);
            Assert.Null(pair.Second.Run);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Paired_program_can_qualify_both_stations_in_standalone_reference_runs()
    {
        var project = Program();
        var dut = (GroupDefinition)project.Definition.Loop.Children[0];
        dut.Children[2] = Block(BlockCatalog.Evaluate, "check", ("Bedingung", "Kennung != \"BAD\""), ("Wert", "Kennung"));
        var setup = StationSetup.Default(project, 2);
        foreach (var station in setup.Stations)
        {
            station.ReferenceCheck = new() { Enabled = true, GoodId = "GOOD", BadId = "BAD" };
            station.Selection = new SelectionConfig { Rules = [new SelectionRule { Pattern = "A*", Test = project.Definition.Name }] };
        }
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: project, clock: SystemClock.Instance,
            stations: new StationCoordinator(setup, new ResourceManager()));
        var pair = shell.PairedStations;
        pair.Enabled = true;
        pair.Order = "A123";
        await pair.StartAsync().Within();
        Assert.Contains("gesperrt", pair.Status);

        foreach (var station in shell.Stations)
        {
            await CheckSample(station, "GOOD");
            await CheckSample(station, "BAD");
            Assert.Contains(station.Protocol, row => row.Status == "Produktion freigegeben");
        }

        var production = pair.StartAsync();
        await ui.Until(() => pair.First!.Run?.Options.PairedStation is not null && pair.Second!.Run?.Options.PairedStation is not null,
            "Produktion nach Referenzprüfung");
        pair.Abort();
        await ui.Until(() => production.IsCompleted, "Produktionsabbruch");
        await production;

        async Task CheckSample(StationViewModel station, string id)
        {
            station.ReferenceScan = id;
            var reference = station.StartReferenceAsync();
            await ui.Until(() => station.ActiveContent is { IsAwaiting: true, Text: "Prüfling entnommen" }, "Referenzmuster entnommen");
            station.ActiveContent!.ConfirmCommand.Execute(null);
            await ui.Until(() => reference.IsCompleted, "Referenzlauf abgeschlossen");
            await reference;
            Assert.Contains(station.Protocol, row => row.Text == "Referenzprüfung bestätigt");
            var run = Assert.IsType<TestRun>(station.Run);
            var completed = Assert.Single(run.Events.OfType<DutRunCompleted>());
            Assert.Equal(id, completed.DutId);
            Assert.Equal(id == "GOOD" ? ResultRating.Pass : ResultRating.Fail, completed.Status.Rating);
            Assert.Equal(ResultRating.NResult, Assert.Single(run.Steps("wait")).Rating);
            Assert.Equal(ResultRating.NResult, Assert.Single(run.Steps("release")).Rating);
        }
    }

    [Fact]
    public async Task Shared_trace_arm_creates_two_order_named_files_once()
    {
        var directory = Directory.CreateTempSubdirectory("a2-pair-");
        try
        {
            var project = Program();
            var setup = StationSetup.Default(project, 2);
            foreach (var station in setup.Stations)
                station.Selection = new SelectionConfig { Rules = [new SelectionRule { Pattern = "A*", Test = project.Definition.Name }] };
            var ui = new QueueDispatcher();
            var resources = new ResourceManager();
            var coordinator = new StationCoordinator(setup, resources);
            var stations = new ObservableCollection<StationViewModel>(setup.Stations.Select(config =>
                new StationViewModel(config.Name, () => project, resources, ui, clock: SystemClock.Instance,
                    currentUser: () => "Dani", coordinator: coordinator, canRecordTrace: () => true) { TraceDirectory = directory.FullName }));
            var pair = new PairedStationsViewModel(stations, () => true);
            pair.Enabled = true;
            pair.Order = "A123";
            pair.RecordNextRun = true;
            var run = pair.StartAsync();
            await ui.Until(() => stations.All(station => station.IsRecording && station.ActiveContent?.IsAwaiting == true), "beide Aufzeichnungen aktiv");
            Assert.False(pair.RecordNextRun);
            Assert.False(pair.CanArmTrace);
            Assert.Equal("wird aufgezeichnet", pair.TraceToggleText);
            pair.Abort();
            await ui.Until(() => run.IsCompleted && stations.All(station => station.LastTraceFile is not null), "beide Dateien gespeichert");
            await run;
            var files = Directory.GetFiles(directory.FullName, "*.jsonl");
            Assert.Equal(2, files.Length);
            Assert.All(files, file => Assert.Contains("A123", Path.GetFileName(file)));
            Assert.All(stations, station => Assert.False(station.RecordNextRun));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Shared_order_separate_serials_and_removal_controls_partner()
    {
        var project = Program(); var setup = StationSetup.Default(project, 2);
        foreach (var station in setup.Stations)
            station.Selection = new SelectionConfig { Rules = [new SelectionRule { Pattern = "A*", Test = project.Definition.Name }] };
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: project, clock: SystemClock.Instance,
            stations: new StationCoordinator(setup, new ResourceManager()));
        var pair = shell.PairedStations; pair.Enabled = true; pair.Order = "A123";
        var running = pair.StartAsync();
        await ui.Until(() => pair.First!.ActiveContent?.IsAwaiting == true && pair.Second!.ActiveContent?.IsAwaiting == true, "beide Seriennummern");
        Assert.Equal("A123", pair.First!.CurrentOrder); Assert.Equal("A123", pair.Second!.CurrentOrder);
        Assert.Equal(1, pair.First.Run!.Options.PairedStation!.Side); Assert.Equal(2, pair.Second.Run!.Options.PairedStation!.Side);
        Assert.Null(pair.First.Run.Options.VersionSource);
        Assert.Null(pair.Second.Run.Options.VersionSource);
        pair.First.ActiveContent!.Input = "A-SN1"; pair.First.ActiveContent.ConfirmCommand.Execute(null);
        pair.Second.ActiveContent!.Input = "B-SN1"; pair.Second.ActiveContent.ConfirmCommand.Execute(null);
        await ui.Until(() => pair.First.ActiveContent is { IsAwaiting: true, Text: "Prüfling entnommen" }, "Entnahme erste Seite");
        Assert.Empty(pair.Second.Run!.Steps("check"));
        Assert.Equal("A-SN1", Assert.Single(pair.First.Run!.Steps("check")).Value);
        pair.First.ActiveContent!.ConfirmCommand.Execute(null);
        await ui.Until(() => pair.Second.ActiveContent is { IsAwaiting: true, Text: "Prüfling entnommen" }, "Entnahme zweite Seite");
        Assert.Equal("B-SN1", Assert.Single(pair.Second.Run!.Steps("check")).Value);
        Assert.Single(pair.First.Contents, c => c.IsAwaiting);
        Assert.Single(pair.Second.Contents, c => c.IsAwaiting);
        pair.Order = "Unzulässig"; Assert.Equal("A123", pair.Order);
        pair.First = pair.Second; Assert.NotSame(pair.First, pair.Second);
        pair.Enabled = false; Assert.True(pair.Enabled);
        pair.Abort(); await ui.Until(() => running.IsCompleted, "gemeinsamer Abbruch"); await running;
        Assert.False(pair.First.IsRunning); Assert.False(pair.Second.IsRunning); Assert.False(pair.IsBusy);
        Assert.True(pair.CanStart);
        // Neue Sitzung bekommt frische Freigaben und beginnt wieder mit Seite 1.
        var restart = pair.StartAsync();
        await ui.Until(() => pair.First.IsRunning && pair.Second.IsRunning, "Neustart");
        pair.First.RequestAbort(); await ui.Until(() => restart.IsCompleted, "einseitiger Abbruch stoppt beide"); await restart;
        Assert.False(pair.Second.IsRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fixed_program_in_pair_still_requires_shared_order_and_preserves_both_sides(bool missingProgram)
    {
        var project = Program();
        var setup = StationSetup.Default(project, 2);
        foreach (var station in setup.Stations)
            station.Selection = new SelectionConfig
            {
                FixedTest = missingProgram ? "Unbekannt" : project.Definition.Name,
                UseManual = false, UseRules = false, UseCustom = false, OrderSession = false
            };
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: project, clock: SystemClock.Instance,
            stations: new StationCoordinator(setup, new ResourceManager()));
        var pair = shell.PairedStations; pair.Enabled = true;
        Assert.False(pair.CanStart);
        await pair.StartAsync();
        Assert.Null(pair.First!.Run);
        Assert.Null(pair.Second!.Run);
        pair.Order = "FA-GEMEINSAM";
        var running = pair.StartAsync();
        if (!missingProgram)
        {
            await ui.Until(() => pair.First.ActiveContent?.IsAwaiting == true && pair.Second.ActiveContent?.IsAwaiting == true, "beide Seriennummern");
            Assert.Equal("FA-GEMEINSAM", pair.First.CurrentOrder);
            Assert.Equal("FA-GEMEINSAM", pair.Second.CurrentOrder);
            Assert.Equal(1, pair.First.Run!.Options.PairedStation!.Side);
            Assert.Equal(2, pair.Second.Run!.Options.PairedStation!.Side);
            Assert.True(pair.First.Run.Options.ContinuousLoop);
            Assert.True(pair.Second.Run.Options.ContinuousLoop);
            pair.Abort();
        }
        await ui.Until(() => running.IsCompleted, "gemeinsamer Auftrag beendet");
        await running;
        Assert.False(pair.First.IsRunning);
        Assert.False(pair.Second.IsRunning);
        Assert.False(pair.IsBusy);
        if (missingProgram)
        {
            Assert.Null(pair.First.Run);
            Assert.Null(pair.Second.Run);
            Assert.Contains("nicht verfügbar", pair.Status);
        }
    }

    [Fact]
    public async Task Inputs_on_same_side_are_queued_and_cancellation_releases_gate()
    {
        var project = Program(); var station = new StationViewModel("Test", () => project, new ResourceManager());
        var host = (IOperatorInterface)station;
        using var cancel = new CancellationTokenSource();
        var first = host.AskAsync("run", new OperatorPrompt(OperatorPromptKind.Input, "eins") { DisplayId = "one" }, CancellationToken.None);
        var second = host.AskAsync("run", new OperatorPrompt(OperatorPromptKind.Input, "zwei") { DisplayId = "two" }, cancel.Token);
        Assert.Single(station.Contents, c => c.IsAwaiting);
        cancel.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        station.ActiveContent!.Input = "1"; station.ActiveContent.ConfirmCommand.Execute(null); await first;
        var third = host.AskAsync("run", new OperatorPrompt(OperatorPromptKind.Input, "drei") { DisplayId = "three" }, CancellationToken.None);
        await Task.Delay(10);
        station.ActiveContent!.Input = "3"; station.ActiveContent.ConfirmCommand.Execute(null);
        Assert.Equal("3", await third.Within());
    }

    [Theory]
    [InlineData("same")]
    [InlineData("missing")]
    [InlineData("no-order")]
    public async Task Pair_guard_refuses_invalid_start(string mode)
    {
        var project = Program();
        var first = new StationViewModel("eins", () => project, new ResourceManager());
        var second = new StationViewModel("zwei", () => project, new ResourceManager());
        var stations = new ObservableCollection<StationViewModel> { first, second };
        var pair = new PairedStationsViewModel(stations) { Enabled = true, Order = "A123" };
        if (mode == "same") pair.Second = first;
        if (mode == "missing") stations.Remove(second);
        if (mode == "no-order") pair.Order = "";
        Assert.False(pair.CanStart); await pair.StartAsync(); Assert.False(first.IsRunning); Assert.False(pair.IsBusy);
    }

    [Fact]
    public async Task Program_missing_on_second_side_and_abort_during_selection_are_handled()
    {
        var project = Program();
        var first = new StationViewModel("eins", () => project, new ResourceManager());
        var second = new StationViewModel("zwei", () => SampleProjects.AcPruefung(), new ResourceManager());
        var pair = new PairedStationsViewModel(new ObservableCollection<StationViewModel> { first, second }) { Enabled = true, Order = "A123" };
        await pair.StartAsync(); Assert.Contains("nicht verfügbar", pair.Status); Assert.False(pair.IsBusy);
        var path = Path.Combine(Path.GetTempPath(), "tu-pair-selection-" + Guid.NewGuid().ToString("N") + ".tproj.json");
        try
        {
            new ProjectSerializer().Save(new TestProject(Test(Group("loop").Add(Block(BlockCatalog.Wait, "pause", ("Dauer", "60000"))))), path);
            var setup = StationSetup.Default(project, 2);
            setup.Stations[0].Selection = new SelectionConfig { UseCustom = true, CustomProject = path };
            var ui = new QueueDispatcher();
            var shell = new ShellViewModel(ui, project: project, stations: new StationCoordinator(setup, new ResourceManager()));
            var selectedPair = shell.PairedStations; selectedPair.Enabled = true; selectedPair.Order = "A123";
            var selecting = selectedPair.StartAsync();
            await ui.Until(() => selectedPair.First!.Selection.IsActive, "gemeinsame Auftragsauswertung");
            selectedPair.Abort(); await ui.Until(() => selecting.IsCompleted, "Abbruch der Auftragsauswertung"); await selecting;
            Assert.False(selectedPair.IsBusy); Assert.False(selectedPair.First!.IsRunning); Assert.False(selectedPair.Second!.IsRunning);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(BlockCatalog.HandoverWait)]
    [InlineData(BlockCatalog.HandoverRelease)]
    public async Task Handover_block_refuses_standalone_run(string type)
    {
        var run = new TestRun(Test(Group("loop").Add(Block(type, "step"))));
        await run.RunAsync();
        Assert.Equal(ResultRating.Error, Assert.Single(run.Steps("step")).Rating);
    }

    [Fact]
    public async Task Automatic_partner_stop_preserves_awaited_finalization()
    {
        var project = Program();
        project.Definition.Finalization.Add(Block(BlockCatalog.Operator, "cleanup", ("Art", "Anweisung"), ("Text", "End bestätigen"), ("Warten", "true")));
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: project,
            stations: new StationCoordinator(StationSetup.Default(project, 2), new ResourceManager()));
        var pair = shell.PairedStations; pair.Enabled = true; pair.Order = "A123";
        var running = pair.StartAsync();
        await ui.Until(() => pair.First!.ActiveContent?.IsAwaiting == true && pair.Second!.ActiveContent?.IsAwaiting == true, "Seriennummern");
        pair.Abort();
        await ui.Until(() => pair.First!.ActiveContent is { IsAwaiting: true, Text: "End bestätigen" }
            && pair.Second!.ActiveContent is { IsAwaiting: true, Text: "End bestätigen" }, "End auf beiden Seiten");
        pair.First!.ActiveContent!.ConfirmCommand.Execute(null);
        await ui.Until(() => !pair.First.IsRunning, "erste Seite beendet");
        ui.Pump();
        Assert.True(pair.Second!.ActiveContent!.IsAwaiting);
        Assert.False(running.IsCompleted);
        pair.Second.ActiveContent.ConfirmCommand.Execute(null);
        await ui.Until(() => running.IsCompleted, "zweite Seite beendet"); await running;
        Assert.False(pair.IsBusy);
    }
}
