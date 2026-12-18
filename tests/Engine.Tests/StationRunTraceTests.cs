using System.Reflection;
using System.Text;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Scopes;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using Testumgebung.Persistence.Releases;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class StationRunTraceTests
{
    private static TestProject Project()
    {
        var dut = Group("dut").Var("Kennung", VarType.String, "SN").Add(Steps.Rate("pass", ResultRating.Pass));
        dut.IsDutRun = true;
        return new TestProject(Test(Group("loop").Add(dut)));
    }

    private static Task Start(StationViewModel station, TestProject project, ReleaseInfo? release = null, int? dutLimit = null, bool orderSession = false)
        => (Task)typeof(StationViewModel).GetMethod("RunProjectAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(station, [project, release, null, dutLimit, null, false, orderSession, null])!;

    [Fact]
    public async Task Developer_arms_only_one_production_run_and_audit_and_result_diagnostic_are_independent()
    {
        var directory = Directory.CreateTempSubdirectory("a2-station-");
        try
        {
            var project = Project();
            var ui = new QueueDispatcher();
            var station = new StationViewModel("P1", () => project, new ResourceManager(), ui, clock: new VirtualClock(),
                currentUser: () => "Dani", canRecordTrace: () => true) { TraceDirectory = directory.FullName };
            var audit = new List<TraceStartedInfo>();
            var results = new List<ResultRun>();
            station.TraceStarted += item =>
            {
                audit.Add(item);
                var recorder = new ResultRecorder(station.Run!);
                recorder.RunRecorded += results.Add;
            };
            var release = new ReleaseInfo("release-id", project.Definition.Name, project.Definition.Version,
                ReleaseState.Released, "hash", 0, "Dani", DateTimeOffset.UtcNow);
            station.RecordNextRun = true;
            var first = Start(station, project, release);
            await ui.Until(() => first.IsCompleted && station.LastTraceFile is not null, "Aufzeichnung abgeschlossen");
            await first;
            Assert.False(station.RecordNextRun);
            Assert.False(station.IsRecording);
            Assert.False(station.Run!.IsDevelopmentRun);
            Assert.Null(station.Run.Options.FlightRecorder);
            var entry = Assert.Single(audit);
            Assert.Equal("Dani", entry.User);
            Assert.Equal(entry.Path, station.LastTraceFile);
            var result = Assert.Single(results);
            Assert.False(result.IsDevelopmentRun);
            Assert.Equal(entry.Path, RunTraceFiles.FindLocalResultTrace(result, directory.FullName));
            Assert.Null(RunTraceFiles.FindLocalResultTrace(result, Path.Combine(directory.FullName, "other")));
            Assert.Contains(result.Events, e => e.Kind == ResultEventKind.Diagnostic && e.Message!.Contains(entry.Path, StringComparison.Ordinal));
            var json = File.ReadAllText(entry.Path);
            Assert.Contains("release-id", json);
            Assert.Contains("hash", json);
            Assert.Contains("footer", json);
            var second = Start(station, project, release);
            await ui.Until(() => second.IsCompleted, "zweiter Lauf beendet");
            await second;
            Assert.NotNull(station.Run!.Options.FlightRecorder);
            Assert.Same(station.Run.Options.FlightRecorder, station.Run.Options.Trace);
            Assert.Null(station.Run.Options.TraceFile);
            Assert.Single(Directory.GetFiles(directory.FullName, "*.jsonl"));
            Assert.Single(audit);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Disabled_flight_recorder_has_no_sink_and_no_files()
    {
        var directory = Directory.CreateTempSubdirectory("a3-disabled-");
        try
        {
            var project = Project();
            var dut = (GroupDefinition)project.Definition.Loop.Children[0];
            dut.Children[0] = BlockCatalog.Default.Create(BlockCatalog.SetRating, "error", parameters: new Dictionary<string, string> { ["Bewertung"] = "ERROR" });
            var setup = StationSetup.Default(project, ["P1"]);
            setup.Diagnose.Flugschreiber.Eintraege = 0;
            var resources = new ResourceManager();
            var ui = new QueueDispatcher();
            var station = new StationViewModel("P1", () => project, resources, ui, clock: new VirtualClock(),
                coordinator: new StationCoordinator(setup, resources)) { FlightRecorderDirectory = directory.FullName };
            var task = Start(station, project);
            await ui.Until(() => task.IsCompleted && station.LastStatus is not null, "Prüfung abgeschlossen");
            await task;
            Assert.Equal(ResultRating.Error, station.LastStatus!.Value.Rating);
            Assert.Null(station.Run!.Options.FlightRecorder);
            Assert.Null(station.Run.Options.Trace);
            Assert.Empty(Directory.GetFiles(directory.FullName));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Size_limit_stops_trace_links_for_subsequent_duts_in_same_order()
    {
        var directory = Directory.CreateTempSubdirectory("a2-size-limit-");
        try
        {
            var project = Project();
            var dut = (GroupDefinition)project.Definition.Loop.Children[0];
            dut.Children[0] = BlockCatalog.Default.Create(BlockCatalog.SetRating, "pass", parameters: new Dictionary<string, string> { ["Bewertung"] = "PASS" });
            dut.Children.Insert(0, BlockCatalog.Default.Create(BlockCatalog.Operator, "wait", "Weiter",
                new Dictionary<string, string> { ["Art"] = "Anweisung", ["Text"] = "Weiter", ["Warten"] = "true" }));
            var setup = StationSetup.Default(project, ["P1"]);
            setup.Diagnose.Ablaufaufzeichnung.MaxDateiMB = 1;
            var resources = new ResourceManager();
            var ui = new QueueDispatcher();
            var station = new StationViewModel("P1", () => project, resources, ui, clock: new VirtualClock(),
                coordinator: new StationCoordinator(setup, resources), canRecordTrace: () => true) { TraceDirectory = directory.FullName };
            var results = new List<ResultRun>();
            station.TraceStarted += _ =>
            {
                var recorder = new ResultRecorder(station.Run!);
                recorder.RunRecorded += results.Add;
            };
            station.RecordNextRun = true;
            var task = Start(station, project, dutLimit: 2, orderSession: true);
            try
            {
                await ui.Until(() => station.ActiveContent?.IsAwaiting == true, "erster Prüfling wartet");
                var first = station.ActiveContent!;
                var options = station.Run!.Options;
                Assert.True(options.TraceIsAvailable!());
                var payload = new string('x', 2000);
                for (var i = 0; i < 1000; i++) RunTrace.Record(options.Trace!, "note", payload);
                await ui.Until(() => !station.IsRecording && station.LastTraceFile is not null, "Dateigrenze erreicht");
                Assert.Contains("Grenze erreicht", File.ReadAllText(station.LastTraceFile!));
                Assert.False(options.TraceIsAvailable!());
                first.ConfirmCommand.Execute(null);
                await ui.Until(() => station.ActiveContent is { IsAwaiting: true } next && !ReferenceEquals(next, first),
                    "zweiter Prüfling wartet");
                station.ActiveContent!.ConfirmCommand.Execute(null);
                await ui.Until(() => task.IsCompleted && station.LastStatus is not null, "Auftrag abgeschlossen");
                await task;
                Assert.Equal(2, results.Count);
                Assert.Equal(station.LastTraceFile, RunTraceFiles.FindLocalResultTrace(results[0], directory.FullName));
                Assert.Null(RunTraceFiles.FindLocalResultTrace(results[1], directory.FullName));
                Assert.DoesNotContain(results[1].Events, e => e.Kind == ResultEventKind.Diagnostic &&
                    e.Message?.StartsWith("Ablaufaufzeichnung aktiv:", StringComparison.Ordinal) == true);
                Assert.Equal(ResultRating.Pass, station.LastStatus!.Value.Rating);
            }
            finally
            {
                if (!task.IsCompleted)
                {
                    station.RequestAbort();
                    await ui.Until(() => task.IsCompleted, "Auftrag abgebrochen");
                    await task;
                }
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Invalid_start_does_not_consume_arm_and_ordinary_user_cannot_arm()
    {
        var directory = Directory.CreateTempSubdirectory("a2-refusal-");
        try
        {
            var project = Project();
            var grant = false;
            var station = new StationViewModel("P1", () => project, new ResourceManager(), canRecordTrace: () => grant)
                { TraceDirectory = directory.FullName };
            station.RecordNextRun = true;
            Assert.False(station.RecordNextRun);
            Assert.False(station.CanArmTrace);
            grant = true;
            station.RecordNextRun = true;
            project.Definition.Loop.Children.Add(project.Definition.Loop.Children[0]);
            await Start(station, project);
            Assert.True(station.RecordNextRun);
            Assert.Null(station.Run);
            Assert.Empty(Directory.GetFiles(directory.FullName));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unwritable_recording_does_not_change_production_result(bool invalidPath)
    {
        var directory = Directory.CreateTempSubdirectory("a2-error-");
        try
        {
            var blocked = Path.Combine(directory.FullName, "not-directory");
            File.WriteAllText(blocked, "file");
            var project = Project();
            var ui = new QueueDispatcher();
            var station = new StationViewModel("P1", () => project, new ResourceManager(), ui,
                clock: new VirtualClock(), canRecordTrace: () => true)
                { TraceDirectory = invalidPath ? blocked + "\0" : blocked };
            station.RecordNextRun = true;
            var run = Start(station, project);
            await ui.Until(() => run.IsCompleted && !station.IsRecording && station.LastStatus is not null, "Aufzeichnung verweigert, Prüfung beendet");
            await run;
            Assert.False(station.RecordNextRun);
            Assert.Null(station.LastTraceFile);
            Assert.False(station.Run!.IsDevelopmentRun);
            Assert.Equal(ResultRating.Pass, station.LastStatus!.Value.Rating);
            Assert.Contains(station.Run.Events.OfType<Diagnostic>(), e => e.Message.Contains("Ablaufaufzeichnung abgebrochen", StringComparison.Ordinal));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void Changing_developer_identity_invalidates_a_pending_arm()
    {
        var user = "Dani";
        var project = Project();
        var station = new StationViewModel("P1", () => project, new ResourceManager(), currentUser: () => user, canRecordTrace: () => true);
        var pair = new PairedStationsViewModel(new System.Collections.ObjectModel.ObservableCollection<StationViewModel> { station },
            () => true, () => user);
        station.RecordNextRun = pair.RecordNextRun = true;
        Assert.True(station.RecordNextRun);
        Assert.True(pair.RecordNextRun);
        user = "Other developer";
        Assert.False(station.RecordNextRun);
        Assert.False(pair.RecordNextRun);
        typeof(StationViewModel).GetMethod("RefreshTraceRights", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(station, null);
        typeof(PairedStationsViewModel).GetMethod("RefreshTraceRights", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(pair, [true]);
        user = "Dani";
        Assert.False(station.RecordNextRun);
        Assert.False(pair.RecordNextRun);
    }

    [Fact]
    public async Task Logoff_removes_single_station_and_pair_arms()
    {
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: Project());
        await shell.LoginAsync(false);
        ui.Pump();
        Assert.True(shell.IsDeveloper);
        shell.SelectedStation.RecordNextRun = true;
        shell.PairedStations.RecordNextRun = true;
        Assert.True(shell.SelectedStation.RecordNextRun);
        Assert.True(shell.PairedStations.RecordNextRun);
        await shell.LogoutAsync();
        ui.Pump();
        Assert.False(shell.SelectedStation.RecordNextRun);
        Assert.False(shell.PairedStations.RecordNextRun);
        shell.SelectedStation.RecordNextRun = true;
        Assert.False(shell.SelectedStation.RecordNextRun);
    }

    [Fact]
    public async Task Shell_audit_contains_trace_for_actually_released_run()
    {
        var directory = Directory.CreateTempSubdirectory("a2-audit-");
        try
        {
            var project = Project();
            var dut = (GroupDefinition)project.Definition.Loop.Children[0];
            dut.Children[0] = BlockCatalog.Default.Create(BlockCatalog.SetRating, "pass", parameters: new Dictionary<string, string> { ["Bewertung"] = "PASS" });
            var store = new FolderReleaseStore(Path.Combine(directory.FullName, "releases"));
            var service = new ReleaseService(store);
            var actor = new Actor("Dani", UserRights.Develop | UserRights.Release);
            var draft = await service.CreateDraftAsync(project, "1.0", actor);
            Assert.All(await service.ReviewAsync(draft, actor), check => Assert.True(check.Passed, check.Detail));
            await service.ReleaseAsync((await service.ListAsync()).Single(release => release.ReleaseId == draft.ReleaseId), actor, true);
            var (release, released) = (await service.LoadReleasedAsync(project.Definition.Name))!.Value;
            await using var hub = new Testumgebung.Presentation.Releases.ReleaseHub(service);
            await hub.RefreshAsync();
            var ui = new QueueDispatcher();
            var shell = new ShellViewModel(ui, project: project, releases: hub, clock: new VirtualClock());
            await shell.LoginAsync(false);
            ui.Pump();
            var station = shell.SelectedStation;
            station.TraceDirectory = Path.Combine(directory.FullName, "trace");
            station.RecordNextRun = true;
            var run = Start(station, released, release);
            await ui.Until(() => run.IsCompleted && station.LastTraceFile is not null, "Freigabe aufgezeichnet");
            await run;
            Assert.False(station.Run!.IsDevelopmentRun);
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            IReadOnlyList<AuditEntry> audit;
            do
            {
                audit = await store.ReadAuditAsync();
                if (audit.Any(entry => entry.Action == "Ablaufaufzeichnung eingeschaltet")) break;
                await Task.Delay(20);
            } while (timeout.Elapsed < TimeSpan.FromSeconds(5));
            var record = Assert.Single(audit, entry => entry.Action == "Ablaufaufzeichnung eingeschaltet");
            Assert.Contains(station.Name, record.Details);
            Assert.Contains(station.LastTraceFile!, record.Details);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Viewer_filters_variable_history_and_jumps_to_errors()
    {
        var directory = Directory.CreateTempSubdirectory("a2-view-");
        try
        {
            var path = Path.Combine(directory.FullName, "trace.jsonl");
            await File.WriteAllLinesAsync(path,
            [
                """{"k":"header","t":"2026-12-17T10:00:00+01:00"}""",
                """{"k":"variable","node":"s1","path":"Gruppe > Schritt","t":"2026-12-17T10:00:01+01:00","data":{"Name":"Spannung","Old":0,"New":10}}""",
                """{"k":"device","node":"s1","path":"Gruppe > Schritt","t":"2026-12-17T10:00:02+01:00","data":{"Resource":"Meter","Text":"MEAS?"}}""",
                """{"k":"StepCompleted","node":"s2","path":"Gruppe > Messung","t":"2026-12-17T10:00:03+01:00","data":{"Rating":"Error","Message":"Fehler"}}""",
                """{"k":"variable","node":"s2","path":"Gruppe > Messung","t":"2026-12-17T10:00:04+01:00","data":{"Name":"Spannung","Old":10,"New":20}}"""
            ], new UTF8Encoding(false));
            using var viewer = new RunTraceViewerViewModel(path);
            await viewer.LoadAsync();
            Assert.Equal(5, viewer.Rows!.Count);
            Assert.Equal(3, await viewer.NextProblemAsync(0));
            Assert.Equal(-1, await viewer.NextProblemAsync(3));
            viewer.TextFilter = "Fehler";
            await viewer.ApplyFilterAsync();
            Assert.Single(viewer.Rows!);
            viewer.TextFilter = "";
            viewer.PathFilter = "Messung";
            await viewer.ApplyFilterAsync();
            Assert.Equal(2, viewer.Rows!.Count);
            viewer.PathFilter = "";
            viewer.Kinds.Single(kind => kind.Name == "device").Selected = true;
            await viewer.ApplyFilterAsync();
            Assert.Single(viewer.Rows!);
            Assert.Equal(0, viewer.Rows!.IndexOf(viewer.Rows[0]));
            Assert.True(viewer.Rows!.Contains(viewer.Rows[0]));
            viewer.Kinds.Single(kind => kind.Name == "device").Selected = false;
            viewer.ResourceFilter = "meter";
            await viewer.ApplyFilterAsync();
            Assert.Equal("Meter", Assert.IsType<TraceRow>(Assert.Single(viewer.Rows!)).Resource);
            viewer.ResourceFilter = "";
            await viewer.ApplyFilterAsync();
            viewer.Selected = Assert.IsType<TraceRow>(viewer.Rows![1]);
            Assert.Equal("1000 ms", viewer.Selected.Delta);
            await viewer.OnlyStepAsync();
            Assert.Equal(2, viewer.Rows!.Count);
            viewer.Selected = Assert.IsType<TraceRow>(viewer.Rows![0]);
            await viewer.VariableHistoryAsync();
            Assert.Equal(2, viewer.Rows!.Count);
            Assert.All(viewer.Rows!.Cast<TraceRow>(), row => Assert.Equal("Spannung", row.Variable));
            Assert.Contains("New", viewer.Rows![1] is TraceRow last ? last.Json : "");
            await File.AppendAllTextAsync(path, """{"k":"footer"}""" + "\n");
            viewer.VariableFilter = "";
            await viewer.LoadAsync();
            Assert.Equal(6, viewer.Rows!.Count);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Variable_history_keeps_same_named_variables_in_other_groups_separate()
    {
        var directory = Directory.CreateTempSubdirectory("a2-variable-");
        try
        {
            var path = Path.Combine(directory.FullName, "trace.jsonl");
            await File.WriteAllLinesAsync(path,
            [
                """{"k":"variable","data":{"Group":"first","Name":"x","Old":0,"New":1}}""",
                """{"k":"variable","data":{"Group":"second","Name":"x","Old":3,"New":4}}""",
                """{"k":"variable","data":{"Group":"first","GroupId":null,"Name":"x","Old":1,"New":2}}""",
                """{"k":"condition","data":{"Values":{"x":2}}}"""
            ]);
            using var viewer = new RunTraceViewerViewModel(path);
            await viewer.LoadAsync();
            viewer.VariableFilter = "x";
            await viewer.ApplyFilterAsync();
            Assert.Equal(4, viewer.Rows!.Count);
            viewer.VariableFilter = "unbekannt";
            await viewer.ApplyFilterAsync();
            Assert.Empty(viewer.Rows!);
            viewer.VariableFilter = "";
            await viewer.ApplyFilterAsync();
            viewer.Selected = Assert.IsType<TraceRow>(viewer.Rows![0]);
            await viewer.VariableHistoryAsync();
            Assert.Equal(2, viewer.Rows!.Count);
            Assert.All(viewer.Rows!.Cast<TraceRow>(), row => Assert.Equal("first", row.VariableGroup));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Variable_history_uses_definition_id_for_duplicate_group_names_and_reentered_scopes()
    {
        var directory = Directory.CreateTempSubdirectory("a2-variable-id-");
        try
        {
            var path = Path.Combine(directory.FullName, "trace.jsonl");
            using (var recorder = new RunTraceRecorder(() => File.Create(path), new { Program = "duplicate groups" }))
            {
                using (RunTrace.Enter(recorder))
                {
                    var first = new Scope("Messung", null, groupId: "first-id");
                    var second = new Scope("Messung", null, groupId: "second-id");
                    first.Define("x", VarType.Int, 0).Set(1);
                    second.Define("x", VarType.Int, 0).Set(9);
                    // Re-entering or renaming a definition preserves its variable identity.
                    var reentered = new Scope("Messung umbenannt", null, groupId: "first-id");
                    reentered.Define("x", VarType.Int, 0).Set(2);
                }
                recorder.Complete("PASS");
                Assert.True(recorder.WaitForClose(Kit.Timeout));
            }
            await File.AppendAllTextAsync(path, """{"k":"variable","data":{"Group":"Messung","Name":"x","New":42}}""" + "\n");
            using var viewer = new RunTraceViewerViewModel(path);
            await viewer.LoadAsync();
            viewer.VariableFilter = "x";
            await viewer.ApplyFilterAsync();
            Assert.Equal(4, viewer.Rows!.Count);
            viewer.Selected = Assert.IsType<TraceRow>(viewer.Rows[0]);
            await viewer.VariableHistoryAsync();
            Assert.Equal(2, viewer.Rows!.Count);
            Assert.All(viewer.Rows!.Cast<TraceRow>(), row => Assert.Equal("first-id", row.VariableGroupId));

            viewer.VariableFilter = "";
            await viewer.ApplyFilterAsync();
            viewer.Selected = Assert.IsType<TraceRow>(viewer.Rows!.Cast<TraceRow>().Single(row => row.VariableGroupId == "second-id"));
            await viewer.VariableHistoryAsync();
            Assert.Equal("second-id", Assert.IsType<TraceRow>(Assert.Single(viewer.Rows!)).VariableGroupId);

            viewer.VariableFilter = "";
            await viewer.ApplyFilterAsync();
            viewer.Selected = viewer.Rows!.Cast<TraceRow>().Single(row => row.Kind == "variable" && row.VariableGroupId == "");
            await viewer.VariableHistoryAsync();
            var legacy = Assert.IsType<TraceRow>(Assert.Single(viewer.Rows!));
            Assert.Equal("", legacy.VariableGroupId);
            Assert.Contains("42", legacy.Json);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Variable_history_is_case_sensitive_while_general_search_is_not()
    {
        var directory = Directory.CreateTempSubdirectory("a2-variable-case-");
        try
        {
            var path = Path.Combine(directory.FullName, "trace.jsonl");
            await File.WriteAllLinesAsync(path,
            [
                """{"k":"variable","data":{"Group":"dut","Name":"x","Old":0,"New":1}}""",
                """{"k":"variable","data":{"Group":"dut","Name":"X","Old":5,"New":6}}""",
                """{"k":"variable","data":{"Group":"dut","Name":"x","Old":1,"New":2}}"""
            ]);
            using var viewer = new RunTraceViewerViewModel(path);
            await viewer.LoadAsync();
            viewer.VariableFilter = "x";
            await viewer.ApplyFilterAsync();
            Assert.Equal(3, viewer.Rows!.Count);
            viewer.Selected = Assert.IsType<TraceRow>(viewer.Rows[1]);
            await viewer.VariableHistoryAsync();
            Assert.Equal("X", Assert.IsType<TraceRow>(Assert.Single(viewer.Rows!)).Variable);
            viewer.VariableFilter = "";
            await viewer.ApplyFilterAsync();
            viewer.Selected = Assert.IsType<TraceRow>(viewer.Rows![0]);
            await viewer.VariableHistoryAsync();
            Assert.Equal(2, viewer.Rows!.Count);
            Assert.All(viewer.Rows!.Cast<TraceRow>(), row => Assert.Equal("x", row.Variable));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Viewer_reports_file_deleted_after_indexing_without_throwing_on_lazy_row_access(bool filtered)
    {
        var directory = Directory.CreateTempSubdirectory("a2-view-removed-");
        try
        {
            var path = Path.Combine(directory.FullName, "trace.jsonl");
            var lines = new[] { """{"k":"header"}""", """{"k":"note","data":{"Text":"later"}}""" };
            await File.WriteAllLinesAsync(path, lines);
            using var viewer = new RunTraceViewerViewModel(path);
            if (filtered) viewer.TextFilter = "later";
            await viewer.LoadAsync();
            var oldRows = viewer.Rows!;
            Assert.Null(viewer.Error);
            Assert.Equal(filtered ? 1 : 2, oldRows.Count);
            File.Delete(path);
            var row = Assert.IsType<TraceRow>(oldRows[oldRows.Count - 1]);
            Assert.Equal("Datei nicht verfügbar", row.Kind);
            Assert.Equal(1, row.Index);
            Assert.Contains("Aufzeichnungsdatei nicht verfügbar", viewer.Error);
            Assert.Empty(row.Json);
            Assert.Same(oldRows, viewer.Rows);
            await viewer.LoadAsync();
            Assert.NotNull(viewer.Error);
            await File.WriteAllLinesAsync(path, lines);
            await viewer.LoadAsync();
            Assert.Null(viewer.Error);
            Assert.Equal("note", Assert.IsType<TraceRow>(viewer.Rows![viewer.Rows!.Count - 1]).Kind);
            File.Delete(path);
            _ = oldRows[0]; // A replaced list no longer reports errors to the viewer.
            Assert.Null(viewer.Error);
            viewer.Dispose();
            _ = viewer.Rows![0]; // A closed viewer is detached too.
            Assert.Null(viewer.Error);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Viewer_reports_unavailable_file_and_can_cancel_indexing()
    {
        var directory = Directory.CreateTempSubdirectory("a2-view-errors-");
        try
        {
            using var missing = new RunTraceViewerViewModel(Path.Combine(directory.FullName, "missing.jsonl"));
            await missing.LoadAsync();
            Assert.NotNull(missing.Error);
            Assert.False(missing.Busy);
            Assert.Equal(-1, await missing.NextProblemAsync(-1));
            missing.Cancel();
            var path = Path.Combine(directory.FullName, "bad.jsonl");
            await File.WriteAllTextAsync(path, "not json\n");
            var index = RunTraceIndex.Build(path);
            Assert.Equal("Ungültige Zeile", index.Row(0).Kind);
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            Assert.Throws<OperationCanceledException>(() => RunTraceIndex.Build(path, canceled.Token));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Export_snapshot_contains_only_complete_lines()
    {
        var directory = Directory.CreateTempSubdirectory("a2-export-");
        try
        {
            var path = Path.Combine(directory.FullName, "trace.jsonl");
            File.WriteAllText(path, "{\"k\":\"header\"}\n{\"k\":\"partial", new UTF8Encoding(false));
            using var output = new MemoryStream();
            RunTraceIndex.CopyCompletePrefix(path, output);
            Assert.Equal("{\"k\":\"header\"}\n", Encoding.UTF8.GetString(output.ToArray()));
            var zipPath = Path.Combine(directory.FullName, "trace.zip");
            using var viewer = new RunTraceViewerViewModel(path);
            await viewer.ExportZipAsync(zipPath);
            Assert.Null(viewer.Error);
            using var zip = System.IO.Compression.ZipFile.OpenRead(zipPath);
            using var reader = new StreamReader(Assert.Single(zip.Entries).Open());
            Assert.Equal("{\"k\":\"header\"}\n", await reader.ReadToEndAsync());
            await viewer.ExportZipAsync(path);
            Assert.Contains("Quelldatei", viewer.Error);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void Index_handles_million_lines_without_materializing_rows_and_skips_partial_tail()
    {
        var directory = Directory.CreateTempSubdirectory("a2-million-");
        try
        {
            var path = Path.Combine(directory.FullName, "trace.jsonl");
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                for (var i = 0; i < 1_000_000; i++) writer.WriteLine("""{"k":"note","data":{"Text":"sample"}}""");
                writer.Write("""{"k":"partial""");
            }
            var index = RunTraceIndex.Build(path);
            Assert.Equal(1_000_000, index.Count);
            var rows = index.Filter(new());
            Assert.Equal(1_000_000, rows.Count);
            Assert.Equal("sample", Assert.IsType<TraceRow>(rows[999_999]).Text);
            Assert.Equal(999_999, rows.IndexOf(rows[999_999]));
            Assert.Equal(-1, rows.IndexOf(null));
        }
        finally { directory.Delete(recursive: true); }
    }
}
