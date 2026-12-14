using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Code;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Reports;
using Testumgebung.Persistence.Results;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class ReferenceCheckTests
{
    [Theory]
    [InlineData(false, ResultRunKind.GoodReference)]
    [InlineData(false, ResultRunKind.BadReference)]
    [InlineData(true, ResultRunKind.GoodReference)]
    [InlineData(true, ResultRunKind.BadReference)]
    public async Task Emergency_invalidates_qualification_and_the_interrupted_samples_previous_acceptance(bool qualified, ResultRunKind kind)
    {
        var dut = Group("dut").Var("Kennung", VarType.String, "PRODUCT");
        dut.IsDutRun = true;
        dut.Add(BlockCatalog.Default.Create(BlockCatalog.Code, "sample", "sample", new Dictionary<string, string>
        { ["Sprache"] = "C#", ["Quelltext"] = "return Kennung == \"BAD\" ? Fail() : Pass();", ["Timeout"] = "120" }));
        var project = new TestProject(Test(Group("loop").Add(dut)));
        var setup = StationSetup.Default(project, 1);
        var config = Settings(); config.DutInterval = 100;
        setup.Stations[0].ReferenceCheck = config;
        setup.Sicherheit.Notabschaltung = new() { JeGeraet = 1, Gesamtbudget = 3, GnadenfristProzesse = 0 };
        var ui = new QueueDispatcher();
        var runtime = new ReferenceRuntime();
        var shell = new ShellViewModel(ui, project: project, clock: new VirtualClock(), codeRuntime: runtime,
            stations: new StationCoordinator(setup, new ResourceManager()));
        var station = shell.SelectedStation;
        var sample = kind == ResultRunKind.GoodReference ? "GOOD" : "BAD";
        var other = sample == "GOOD" ? "BAD" : "GOOD";
        await Check(sample);
        if (qualified) await Check(other);
        var priorRun = station.Run;
        if (qualified)
        {
            await station.StartAsync().Within(); ui.Pump();
            Assert.NotSame(priorRun, station.Run);
        }

        runtime.Hold = true;
        station.ReferenceScan = sample;
        var interrupted = station.StartReferenceAsync();
        try
        {
            await ui.Until(() => runtime.Entered.Task.IsCompleted, "Referenzprüfung wartet");
            var stoppedRun = station.Run;
            shell.Emergency.Trigger(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, station.Name, "Referenzprüfung unterbrochen"));
            await interrupted.WaitAsync(TimeSpan.FromSeconds(2)); ui.Pump();
            Assert.False(runtime.Release.Task.IsCompleted);
            Assert.Contains(station.Protocol, row => row.Text == "Referenzprüfung nicht bestätigt" && row.Value == sample);
            await shell.Emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.True(shell.Emergency.Acknowledge("Werker", "Geräte geprüft"));
            ui.Pump();
            await station.StartAsync().Within(); ui.Pump();
            Assert.Same(stoppedRun, station.Run);
            Assert.Contains("gesperrt", station.Error);

            runtime.Hold = false;
            await Check(other);
            var otherRun = station.Run;
            await station.StartAsync().Within(); ui.Pump();
            Assert.Same(otherRun, station.Run);
            Assert.Contains("gesperrt", station.Error);
            await Check(sample);
            var restored = station.Run;
            await station.StartAsync().Within(); ui.Pump();
            Assert.NotSame(restored, station.Run);
        }
        finally { runtime.Release.TrySetResult(); }

        async Task Check(string id)
        {
            station.ReferenceScan = id;
            await station.StartReferenceAsync().Within(); ui.Pump();
            Assert.Contains(station.Protocol, row => row.Text == "Referenzprüfung bestätigt");
        }
    }

    private sealed class ReferenceRuntime : ICodeRuntime
    {
        public bool Hold;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string> GetRuntimeInfoAsync(CodeLanguage language, CancellationToken cancellationToken) => Task.FromResult("fixture");
        public Task<CompileResult> CompileAsync(CodeRequest request, CancellationToken cancellationToken) => Task.FromResult(new CompileResult(true, [], "fixture"));
        public async Task<CodeResult> InvokeAsync(CodeRequest request, IReadOnlyDictionary<string, object?> values, ICodeHost host, TimeSpan abortTimeout, CancellationToken cancellationToken)
        {
            if (Hold) { Entered.TrySetResult(); await Release.Task; }
            return new(values["Kennung"] as string == "BAD" ? ResultRating.Fail : ResultRating.Pass, values);
        }
    }

    private static ReferenceCheckConfig Settings() => new() { Enabled = true, GoodId = "GOOD", BadId = "BAD" };

    [Theory]
    [InlineData("time")]
    [InlineData("shift")]
    [InlineData("count")]
    public void Both_samples_must_pass_with_expected_ratings_before_production_is_released(string trigger)
    {
        var config = Settings();
        var now = new DateTimeOffset(2026, 1, 15, 8, 0, 0, TimeSpan.Zero).ToLocalTime();
        var start = TimeOnly.FromDateTime(now.LocalDateTime);
        config.ShiftStarts = $"{start:HH:mm};{start.AddHours(4):HH:mm}";
        if (trigger == "time") config.HoursInterval = 1;
        if (trigger == "count") config.DutInterval = 2;
        var state = new ReferenceCheckState();

        Assert.True(state.IsDue(config, now));
        Assert.True(state.RecordReference(config, ResultRunKind.GoodReference, new(ResultRating.Pass, false), now));
        Assert.False(state.RecordReference(config, ResultRunKind.BadReference, new(ResultRating.Pass, false), now));
        Assert.False(state.RecordReference(config, ResultRunKind.BadReference, new(ResultRating.Fail, true), now));
        Assert.True(state.IsDue(config, now));
        Assert.True(state.RecordReference(config, ResultRunKind.BadReference, new(ResultRating.Fail, false), now));
        Assert.False(state.IsDue(config, now));
        if (trigger == "count")
        {
            state.RecordProduction();
            Assert.False(state.IsDue(config, now));
            state.RecordProduction();
        }
        else
        {
            var interval = trigger == "time" ? 1 : 4;
            Assert.False(state.IsDue(config, now.AddHours(interval).AddSeconds(-1)));
            now = now.AddHours(interval);
        }
        Assert.True(state.IsDue(config, now));
        Assert.True(state.RecordReference(config, ResultRunKind.GoodReference, new(ResultRating.Pass, false), now));
        Assert.True(state.IsDue(config, now));
    }

    [Fact]
    public async Task Station_rejects_production_until_references_pass_then_stops_after_the_configured_count()
    {
        var dut = Group("dut").Var("Kennung", VarType.String, "PRODUCT");
        dut.IsDutRun = true;
        dut.Add(new GroupDefinition("good", "Gut") { EntryCondition = "Kennung != \"BAD\"" }
            .Add(Rating("pass", "PASS")));
        dut.Add(new GroupDefinition("bad", "Schlecht") { EntryCondition = "Kennung == \"BAD\"" }
            .Add(Rating("fail", "FAIL")));
        var loop = Group("loop").Add(dut);
        loop.Repetition = Repetition.Endless;
        var project = new TestProject(Test(loop, finalization: Group("fin").Add(Rating("end", "NRESULT"))));
        var setup = StationSetup.Default(project);
        var config = Settings();
        config.DutInterval = 2;
        setup.Stations[0].ReferenceCheck = config;
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: project, clock: new VirtualClock(),
            stations: new StationCoordinator(setup, new ResourceManager()));
        var station = shell.SelectedStation;

        await station.StartAsync().Within();
        Assert.Null(station.Run);
        Assert.Contains("gesperrt", station.Error);
        station.ReferenceScan = "GOOD";
        await station.StartReferenceAsync().Within();
        ui.Pump();
        Assert.Equal(1, station.Run!.DutsCompleted);
        Assert.Contains(station.Protocol, row => row.Text == "Referenzprüfung bestätigt");
        await station.StartAsync().Within();
        Assert.Contains("gesperrt", station.Error);

        station.ReferenceScan = "BAD";
        await station.StartReferenceAsync().Within();
        ui.Pump();
        Assert.Contains(station.Protocol, row => row.Status == "Produktion freigegeben");
        await station.StartAsync().Within();
        ui.Pump();
        Assert.Equal(2, station.Run!.DutsCompleted);
        Assert.Single(station.Run.Steps("end"));
        Assert.False(station.Run.OperatorAborted);
        await station.StartAsync().Within();
        Assert.Contains("gesperrt", station.Error);

        static StepDefinition Rating(string id, string rating)
            => BlockCatalog.Default.Create(BlockCatalog.SetRating, id, id, new Dictionary<string, string> { ["Bewertung"] = rating });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fixed_program_reference_checks_run_the_selected_program_with_one_dut(bool orderSession)
    {
        var editor = ReferenceProgram("Editor", false);
        var fixedProject = ReferenceProgram("Festes Programm", true);
        var setup = StationSetup.Default(editor, 1);
        setup.ExampleProjects = [editor, fixedProject];
        setup.Stations[0].Selection = new SelectionConfig
        {
            FixedTest = fixedProject.Definition.Name, OrderSession = orderSession,
            UseManual = false, UseRules = false, UseCustom = false
        };
        var config = Settings(); config.DutInterval = 100;
        setup.Stations[0].ReferenceCheck = config;
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: editor, clock: new VirtualClock(),
            stations: new StationCoordinator(setup, new ResourceManager()));
        var station = shell.SelectedStation;

        await station.StartAsync().Within();
        Assert.Null(station.Run);
        foreach (var sample in new[] { "GOOD", "BAD" })
        {
            station.ReferenceScan = sample;
            await station.StartReferenceAsync().Within();
            ui.Pump();
            Assert.Equal(fixedProject.Definition.Name, station.Run!.Definition.Name);
            Assert.Equal(1, station.Run.DutsCompleted);
            Assert.Equal(1, station.Run.Options.DutLimit);
            Assert.False(station.Run.Options.ContinuousLoop);
            Assert.Single(station.Run.Steps(sample == "GOOD" ? "fixed-pass" : "fixed-fail"));
            Assert.Empty(station.Run.Steps("editor-pass"));
            Assert.Contains(station.Protocol, row => row.Text == "Referenzprüfung bestätigt" && row.Value == sample);
        }
        Assert.Contains(station.Protocol, row => row.Status == "Produktion freigegeben");
        if (!orderSession)
        {
            await station.StartAsync().Within(); ui.Pump();
            Assert.Equal(fixedProject.Definition.Name, station.Run!.Definition.Name);
            Assert.Equal(2, station.Run.DutsCompleted);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("Fehlt")]
    public async Task Missing_fixed_program_cannot_qualify_the_editor_program(string fixedName)
    {
        var editor = ReferenceProgram("Editor", false);
        var setup = StationSetup.Default(editor, 1);
        setup.Stations[0].Selection = new SelectionConfig { FixedTest = fixedName, OrderSession = false };
        setup.Stations[0].ReferenceCheck = Settings();
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: editor, clock: new VirtualClock(),
            stations: new StationCoordinator(setup, new ResourceManager()));
        var station = shell.SelectedStation;
        station.ReferenceScan = "GOOD";
        await station.StartReferenceAsync().Within(); ui.Pump();
        Assert.Null(station.Run);
        Assert.Contains("nicht verfügbar", station.Error);
        Assert.DoesNotContain(station.Protocol, row => row.Text == "Referenzprüfung bestätigt");
        await station.StartAsync().Within();
        Assert.Null(station.Run);
        Assert.Contains("gesperrt", station.Error);
    }

    private static TestProject ReferenceProgram(string name, bool fixedProgram)
    {
        var dut = Group("dut").Var("Kennung", VarType.String, "PRODUCT");
        dut.IsDutRun = true;
        if (fixedProgram)
        {
            dut.Add(new GroupDefinition("good", "Gut") { EntryCondition = "Kennung != \"BAD\"" }.Add(Rating("fixed-pass", "PASS")),
                new GroupDefinition("bad", "Schlecht") { EntryCondition = "Kennung == \"BAD\"" }.Add(Rating("fixed-fail", "FAIL")));
        }
        else dut.Add(Rating("editor-pass", "PASS"));
        var loop = Group("loop").Add(dut);
        loop.Repetition = Repetition.Times(2);
        return new TestProject(new TestDefinition(name, "1", Group("init"), loop, Group("end")));

        static StepDefinition Rating(string id, string rating)
            => BlockCatalog.Default.Create(BlockCatalog.SetRating, id, id, new Dictionary<string, string> { ["Bewertung"] = rating });
    }

    [Theory]
    [InlineData(ResultRunKind.GoodReference)]
    [InlineData(ResultRunKind.BadReference)]
    public void References_round_trip_in_result_files_and_do_not_change_production_metrics(ResultRunKind kind)
    {
        var reference = new ResultRun { RunId = "ref", DutId = "ref", Kind = kind, Rating = ResultRating.Fail };
        using var stream = new MemoryStream();
        ResultFile.Write(stream, reference);
        var saved = ResultFile.Read(stream.ToArray());
        Assert.True(saved.IsIntact);
        Assert.Equal(kind, saved.Run.Kind);
        Assert.Equal(kind, saved.Run.CopyWith("Datenbank", [], [], []).Kind);

        var production = new ResultRun { RunId = "prod", DutId = "prod", Rating = ResultRating.Pass };
        var stats = ResultAnalysis.Compute([production, saved.Run], new());
        Assert.Equal(1, stats.Runs);
        Assert.Equal(1d, stats.FirstPassYield);
        Assert.Equal(1d, stats.FinalYield);
    }
}
