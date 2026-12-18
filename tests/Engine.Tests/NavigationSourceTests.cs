using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;
using Testumgebung.Persistence.Stations;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class NavigationSourceTests
{
    [Fact]
    public void Diff_keeps_origin_of_added_removed_and_changed_nodes()
    {
        var before = SampleProjects.AcPruefung();
        var after = new ProjectSerializer().Clone(before);
        before.Definition.Version = "1";
        after.Definition.Version = "2";
        var changed = after.Definition.Init.Children[0];
        changed.Name += " geändert";
        var removed = after.Definition.Init.Children[1];
        after.Definition.Init.Children.Remove(removed);
        after.Definition.Init.Children.Add(new GroupDefinition("new-group", "Neu"));
        after.Description = "Neu";
        var differences = ProjectDiff.Compare(before, after);
        Assert.Contains(differences, entry => entry.NodeId == changed.Id && entry.Version == "2" && entry.Program == after.Definition.Name && entry.NodePath!.Contains(changed.Name));
        Assert.Contains(differences, entry => entry.NodeId == removed.Id && entry.Version == "1" && entry.Kind == DiffKind.Removed);
        Assert.Contains(differences, entry => entry.NodeId == "new-group" && entry.Version == "2" && entry.Kind == DiffKind.Added);
        Assert.Contains(differences, entry => entry.Area == "Projekt" && entry.NodeId == null);
    }

    [Fact]
    public void Validation_keeps_group_identity_and_general_messages()
    {
        var project = SampleProjects.AcPruefung();
        var group = new GroupDefinition("bad-group", "Ungültige Gruppe") { Repetition = new(RepeatMode.Count, Count: 0) };
        project.Definition.Loop.Children.Add(group);
        var editor = new EditorViewModel(project);
        editor.Validate();
        Assert.Contains(editor.DiagnosticRows, row => row.NodeId == group.Id && row.Text.Contains("Anzahl"));
        Assert.Equal(editor.Diagnostics.ToArray(), editor.DiagnosticRows.Select(row => row.Text).ToArray());
        Assert.Equal(project.Definition.Validate().ToArray(), project.Definition.ValidateDetailed().Select(row => row.Text).ToArray());
        project.Definition.Loop.Children.Add(new GroupDefinition(group.Id, "Doppelt"));
        editor.Validate();
        Assert.Contains(editor.DiagnosticRows, row => row.Text.Contains("Knoten-Id") && row.NodeId == null);
        Assert.DoesNotContain(editor.DiagnosticRows, row => row.NodeId == group.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Trace_origin_uses_header_and_version_activation(bool flight)
    {
        var file = Path.GetTempFileName();
        try
        {
            var metadata = flight ? """{"Lauf":{"Program":"P","Version":"0"},"VersionBeforeSnapshot":"1"}""" : """{"Program":"P","Version":"1"}""";
            File.WriteAllLines(file, ["{\"k\":\"header\",\"metadata\":" + metadata + "}",
                """{"k":"StepCompleted","node":"s1","path":"G > S"}""",
                """{"k":"VersionActivated","data":{"ToVersion":"2"}}""",
                """{"k":"StepCompleted","node":"s2","path":"G > T"}"""]);
            var index = RunTraceIndex.Build(file);
            Assert.Equal("P", index.Row(1).Program);
            Assert.Equal("1", index.Row(1).Version);
            Assert.Equal("2", index.Row(3).Version);
            Assert.Equal("s2", index.Row(3).Node);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task Flight_capture_roundtrip_preserves_evicted_version_and_later_activation()
    {
        var directory = Directory.CreateTempSubdirectory("navigation-flight-");
        try
        {
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var flight = new FlightRecorder(4, new(), new StationSetup(), directory.FullName, "run",
                new { Program = "P", Version = "1" }, completed: () => completed.TrySetResult());
            flight.RecordEvent(new VersionActivated("1", "2") { Time = DateTimeOffset.UnixEpoch, RunId = "run" });
            flight.Record(new(DateTimeOffset.UnixEpoch, "step", "s1", "G > S", 1, new { }));
            flight.RecordEvent(new VersionActivated("2", "3") { Time = DateTimeOffset.UnixEpoch, RunId = "run" });
            flight.Record(new(DateTimeOffset.UnixEpoch, "step", "s2", "G > T", 1, new { }));
            var path = flight.Capture("ERROR", new { });
            Assert.NotNull(path);
            flight.Close();
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var index = RunTraceIndex.Build(path);
            var rows = Enumerable.Range(0, index.Count).Select(index.Row).ToArray();
            Assert.Contains(rows, row => row.Node == "s1" && row.Program == "P" && row.Version == "2");
            Assert.Contains(rows, row => row.Node == "s2" && row.Program == "P" && row.Version == "3");
            Assert.Empty(Assert.Single(rows, row => row.Kind == "VersionActivated").Node);
            Assert.Empty(Assert.Single(rows, row => row.Kind == "flight-trigger").Node);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void Trace_node_and_path_require_json_strings(string value)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(file, ["""{"k":"header","metadata":{"Program":"P","Version":"1"}}""",
                "{\"k\":\"general\",\"node\":" + value + ",\"path\":" + value + "}",
                """{"k":"step","node":"s1","path":"G > S"}"""]);
            var index = RunTraceIndex.Build(file);
            var general = index.Row(1);
            Assert.Empty(general.Node);
            Assert.Empty(general.Path);
            Assert.Equal("P", general.Program);
            Assert.Equal("1", general.Version);
            Assert.Empty(index.Filter(new TraceFilter(Node: value)));
            Assert.Equal("s1", index.Row(2).Node);
            Assert.Equal("G > S", index.Row(2).Path);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Trace_without_origin_does_not_invent_program()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(file, ["""{"k":"header","metadata":{}}""", """{"k":"StepCompleted","node":"s"}"""]);
            var row = RunTraceIndex.Build(file).Row(1);
            Assert.Empty(row.Program);
            Assert.Empty(row.Version);
        }
        finally { File.Delete(file); }
    }
}
