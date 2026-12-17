using System.Reflection;
using System.Text;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using Testumgebung.Persistence.Releases;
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

    private static Task Start(StationViewModel station, TestProject project, ReleaseInfo? release = null)
        => (Task)typeof(StationViewModel).GetMethod("RunProjectAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(station, [project, release, null, null, null, false, false, null])!;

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
            var entry = Assert.Single(audit);
            Assert.Equal("Dani", entry.User);
            Assert.Equal(entry.Path, station.LastTraceFile);
            var result = Assert.Single(results);
            Assert.False(result.IsDevelopmentRun);
            Assert.Contains(result.Events, e => e.Kind == ResultEventKind.Diagnostic && e.Message!.Contains(entry.Path, StringComparison.Ordinal));
            var json = File.ReadAllText(entry.Path);
            Assert.Contains("release-id", json);
            Assert.Contains("hash", json);
            Assert.Contains("footer", json);
            var second = Start(station, project, release);
            await ui.Until(() => second.IsCompleted, "zweiter Lauf beendet");
            await second;
            Assert.Null(station.Run!.Options.Trace);
            Assert.Single(Directory.GetFiles(directory.FullName, "*.jsonl"));
            Assert.Single(audit);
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
            viewer.ResourceFilter = "meter";
            await viewer.ApplyFilterAsync();
            Assert.Equal("Meter", Assert.IsType<TraceRow>(Assert.Single(viewer.Rows!)).Resource);
            viewer.ResourceFilter = "";
            await viewer.ApplyFilterAsync();
            viewer.Selected = Assert.IsType<TraceRow>(viewer.Rows![1]);
            Assert.Equal("1000 ms", viewer.Selected.Delta);
            await viewer.VariableHistoryAsync();
            Assert.Equal(2, viewer.Rows!.Count);
            Assert.All(viewer.Rows!.Cast<TraceRow>(), row => Assert.Equal("Spannung", row.Variable));
            Assert.Contains("New", viewer.Rows![1] is TraceRow last ? last.Json : "");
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
        }
        finally { directory.Delete(recursive: true); }
    }
}
